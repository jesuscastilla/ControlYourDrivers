using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace ControlYourDrivers.Core.Services;

public sealed class DiagnosticLogger
{
    private readonly ConcurrentQueue<string> _recentLines = new();
    private readonly object _fileLock = new();
    private readonly string _logDir;
    private readonly string _logFilePath;
    private const int MaxRecentLines = 500;

    public DiagnosticLogger(string? baseAppDataDir = null)
    {
        var root = baseAppDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ControlYourDrivers");
        _logDir = Path.Combine(root, "Logs");
        Directory.CreateDirectory(_logDir);
        _logFilePath = Path.Combine(_logDir, $"cyd-{DateTime.UtcNow:yyyyMMdd}.log");
    }

    public string LogDirectory => _logDir;

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warn(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", category, full);
    }

    public IReadOnlyList<string> GetRecentEntries() => _recentLines.ToArray();

    public Task<string> ExportDiagnosticsZipAsync(string destinationZipPath, string? extraSummary = null)
    {
        return Task.Run(() =>
        {
            var destDir = Path.GetDirectoryName(destinationZipPath);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            if (File.Exists(destinationZipPath))
                File.Delete(destinationZipPath);

            using var archive = ZipFile.Open(destinationZipPath, ZipArchiveMode.Create);
            if (Directory.Exists(_logDir))
            {
                foreach (var file in Directory.GetFiles(_logDir, "*.log"))
                {
                    try
                    {
                        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        var entry = archive.CreateEntry($"logs/{Path.GetFileName(file)}", CompressionLevel.Optimal);
                        using var es = entry.Open();
                        fs.CopyTo(es);
                    }
                    catch { /* Skip locked log file */ }
                }
            }

            if (!string.IsNullOrWhiteSpace(extraSummary))
            {
                var summaryEntry = archive.CreateEntry("system-summary.txt", CompressionLevel.Optimal);
                using var sw = new StreamWriter(summaryEntry.Open(), Encoding.UTF8);
                sw.Write(extraSummary);
            }

            return destinationZipPath;
        });
    }

    private void Write(string level, string category, string message)
    {
        var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] [{level}] [{category}] {message}";
        _recentLines.Enqueue(line);
        while (_recentLines.Count > MaxRecentLines && _recentLines.TryDequeue(out _)) { }

        lock (_fileLock)
        {
            try
            {
                File.AppendAllText(_logFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* Never crash app on logging failure */ }
        }
    }
}
