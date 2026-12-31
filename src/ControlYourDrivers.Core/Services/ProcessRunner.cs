using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ControlYourDrivers.Core.Services;

public sealed record ProcessExecutionResult(int ExitCode, string StandardOutput, string StandardError);

public static partial class ProcessRunner
{
    static ProcessRunner()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    [GeneratedRegex(@"(\d{1,3}(?:[\.,]\d+)?)\s*%")]
    private static partial Regex ProgressPercentRegex();

    public static string CleanConsoleLine(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var cleaned = raw.Replace("\0", string.Empty).TrimEnd('\r');
        return cleaned;
    }

    public static bool TryExtractProgressPercent(string? line, out double percent)
    {
        percent = 0;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var matches = ProgressPercentRegex().Matches(line);
        if (matches.Count == 0)
            return false;

        var rawNum = matches[^1].Groups[1].Value.Replace(',', '.');
        if (!double.TryParse(rawNum, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return false;

        if (value < 0.0 || value > 100.0)
            return false;

        percent = value;
        return true;
    }

    public static async Task<ProcessExecutionResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        return await RunStreamingAsync(
            fileName,
            arguments,
            onLine: null,
            workingDirectory: workingDirectory,
            timeout: timeout,
            encoding: Encoding.UTF8,
            closeStandardInput: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProcessExecutionResult> RunStreamingAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onLine = null,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        Encoding? encoding = null,
        bool closeStandardInput = false,
        CancellationToken cancellationToken = default)
    {
        var effectiveEncoding = encoding ?? ResolveDefaultEncoding(fileName);

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = closeStandardInput,
            StandardOutputEncoding = effectiveEncoding,
            StandardErrorEncoding = effectiveEncoding
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            psi.WorkingDirectory = workingDirectory;

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var syncLock = new object();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var clean = CleanConsoleLine(e.Data);
            lock (syncLock) stdout.AppendLine(clean);
            if (!string.IsNullOrWhiteSpace(clean))
                onLine?.Invoke(clean);
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var clean = CleanConsoleLine(e.Data);
            lock (syncLock) stderr.AppendLine(clean);
            if (!string.IsNullOrWhiteSpace(clean))
                onLine?.Invoke(clean);
        };

        if (!process.Start())
            throw new InvalidOperationException($"No se pudo iniciar el proceso '{fileName}'.");

        if (closeStandardInput)
        {
            try
            {
                await process.StandardInput.WriteLineAsync().ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch { /* Ignore closed pipe */ }
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = timeout.HasValue
            ? new CancellationTokenSource(timeout.Value)
            : new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { /* Best effort */ }
            throw;
        }

        return new ProcessExecutionResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private static Encoding ResolveDefaultEncoding(string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        if (baseName is "pwsh" or "powershell")
            return Encoding.UTF8;

        try
        {
            var oemPage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            return Encoding.GetEncoding(oemPage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }
}
