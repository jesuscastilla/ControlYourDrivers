using System.Diagnostics;
using System.Net;

namespace ControlYourDrivers.Core.Services;

public static class HttpDownloadHelper
{
    public const string DefaultBrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static HttpClient CreateBrowserHttpClient(TimeSpan timeout, string? referer = null)
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultBrowserUserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        if (!string.IsNullOrWhiteSpace(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refererUri))
            client.DefaultRequestHeaders.Referrer = refererUri;
        return client;
    }

    public static async Task DownloadFileWithProgressAsync(
        HttpClient client,
        string url,
        string destinationPath,
        string label,
        Action<string, double?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await CopyResponseToFileWithProgressAsync(resp, destinationPath, label, onProgress, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task CopyResponseToFileWithProgressAsync(
        HttpResponseMessage response,
        string destinationPath,
        string label,
        Action<string, double?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var totalBytes = response.Content.Headers.ContentLength;
        var hasTotal = totalBytes.HasValue && totalBytes.Value > 0;
        var totalMb = hasTotal ? totalBytes!.Value / (1024.0 * 1024.0) : 0.0;

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var destStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long totalRead = 0;
        var sw = Stopwatch.StartNew();
        long lastReportMs = -1000;

        while (true)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readCts.CancelAfter(TimeSpan.FromSeconds(60));

            var bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token)
                .ConfigureAwait(false);
            if (bytesRead == 0)
                break;

            await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            totalRead += bytesRead;

            var nowMs = sw.ElapsedMilliseconds;
            if (onProgress is not null && nowMs - lastReportMs >= 120)
            {
                lastReportMs = nowMs;
                var doneMb = totalRead / (1024.0 * 1024.0);
                if (hasTotal)
                {
                    var pct = Math.Clamp(totalRead * 100.0 / totalBytes!.Value, 0.0, 100.0);
                    onProgress($"Descargando {label}: {doneMb:0.1} / {totalMb:0.1} MB ({pct:0}%)", pct);
                }
                else
                {
                    onProgress($"Descargando {label}: {doneMb:0.1} MB...", null);
                }
            }
        }

        await destStream.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (onProgress is not null)
        {
            var finalMb = totalRead / (1024.0 * 1024.0);
            if (hasTotal)
                onProgress($"Descargando {label}: {finalMb:0.1} / {totalMb:0.1} MB (100%)", 100.0);
            else
                onProgress($"Descarga de {label} completada ({finalMb:0.1} MB).", 100.0);
        }
    }
}
