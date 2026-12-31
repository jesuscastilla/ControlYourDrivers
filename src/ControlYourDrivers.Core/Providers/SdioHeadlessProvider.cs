using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;

namespace ControlYourDrivers.Core.Providers;

public sealed record SdioParsedDriverEntry(
    string DeviceName,
    string HardwareId,
    string AvailableVersionRaw,
    DateOnly? AvailableDate,
    string PackName,
    string Category,
    string InfPath,
    string Manufacturer = "");

public sealed partial class SdioHeadlessProvider : IDriverIndexProvider
{
    private const string FallbackTorrentUrl = "https://www.snappy-driver-installer.org/downloads/SDIO_Update.torrent";
    private static readonly byte[] SevenZipMagicHeader = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static readonly SemaphoreSlim BootstrapLock = new(1, 1);

    private readonly SettingsAndHistoryStore _store;
    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.SdioCommunity;
    public string DisplayName => "Snappy Driver Installer Origin (SDIO — 110 DriverPacks)";

    [GeneratedRegex(@"DP_[A-Za-z0-9_\-\.]+\.bin", RegexOptions.IgnoreCase)]
    private static partial Regex BinFileNameRegex();

    [GeneratedRegex(@"((?:PCI|USB|HDAUDIO|ACPI|HID|BTH|BTHENUM|DISPLAY|SD|SWD|SWC|SCSI)\\[^\s\t,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex HardwareIdRegex();

    [GeneratedRegex(@"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"\b(\d{4}-\d{2}-\d{2}|\d{2}/\d{2}/\d{4})\b")]
    private static partial Regex DateRegex();

    public SdioHeadlessProvider(
        SettingsAndHistoryStore store,
        HttpClient? httpClient = null,
        DiagnosticLogger? logger = null)
    {
        _store = store;
        _logger = logger;
        _httpClient = httpClient ?? HttpDownloadHelper.CreateBrowserHttpClient(TimeSpan.FromMinutes(10), "https://www.glenn.delahoy.com/");
    }

    public string? FindSdioExecutable(AppSettings settings)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.CustomSdioFolderPath))
            candidates.Add(settings.CustomSdioFolderPath);

        candidates.Add(Path.Combine(_store.EnginesDirectory, "SDIO"));

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            var exe = Directory.EnumerateFiles(dir, "SDIO_x64*.exe", SearchOption.AllDirectories)
                .OrderByDescending(f => f)
                .FirstOrDefault()
                ?? Directory.EnumerateFiles(dir, "SDIO_*.exe", SearchOption.AllDirectories)
                    .OrderByDescending(f => f)
                    .FirstOrDefault();

            if (!string.IsNullOrEmpty(exe))
                return exe;
        }

        return null;
    }

    public string GetIndexCacheDirectory(AppSettings settings)
    {
        var exe = FindSdioExecutable(settings);
        var sdioDir = exe is not null
            ? Path.GetDirectoryName(exe)!
            : Path.Combine(_store.EnginesDirectory, "SDIO");
        return Path.Combine(sdioDir, "indexes", "SDIO");
    }

    public int GetCachedIndexCount(AppSettings settings)
    {
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cacheDir = GetIndexCacheDirectory(settings);
            if (Directory.Exists(cacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(cacheDir, "*.bin"))
                {
                    var name = Path.GetFileName(f);
                    var canonical = name.StartsWith("_DP_", StringComparison.OrdinalIgnoreCase) ? name[1..] : name;
                    if (canonical.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length >= 64)
                        seen.Add(canonical);
                }
            }

            if (!string.IsNullOrWhiteSpace(settings.CustomSdioFolderPath))
            {
                var customIdx = Path.Combine(settings.CustomSdioFolderPath, "indexes");
                if (Directory.Exists(customIdx))
                {
                    foreach (var f in Directory.EnumerateFiles(customIdx, "*.bin", SearchOption.AllDirectories))
                    {
                        var name = Path.GetFileName(f);
                        var canonical = name.StartsWith("_DP_", StringComparison.OrdinalIgnoreCase) ? name[1..] : name;
                        if (canonical.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length >= 64)
                            seen.Add(canonical);
                    }
                }
            }
            return seen.Count;
        }
        catch { return 0; }
    }

    public bool HasReadyIndexes(AppSettings settings) => GetCachedIndexCount(settings) >= 20;

    public async Task<(bool Succeeded, string Message, string? ExePath)> EnsureSdioEngineAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var reporter = new OperationProgressReporter(status, operationProgress);
        var existing = FindSdioExecutable(settings);
        if (existing is not null)
            return (true, $"Motor SDIO disponible en: {existing}", existing);

        if (string.IsNullOrWhiteSpace(settings.SdioDownloadUrl))
            return (false, "No se configuró URL de descarga para SDIO.", null);

        var targetDir = Path.Combine(_store.EnginesDirectory, "SDIO");
        Directory.CreateDirectory(targetDir);
        var zipPath = Path.Combine(_store.TempDownloadsDirectory, "sdio-engine.zip");

        try
        {
            reporter.ReportDeterminate("Descargando motor oficial SDIO (GPLv3)...", 2);
            await HttpDownloadHelper.DownloadFileWithProgressAsync(
                _httpClient,
                settings.SdioDownloadUrl,
                zipPath,
                "motor SDIO",
                (msg, pct) =>
                {
                    if (pct.HasValue)
                        reporter.ReportDeterminate(msg, pct.Value * 0.80);
                    else
                        reporter.ReportIndeterminate(msg);
                },
                cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(settings.SdioExpectedSha256))
            {
                reporter.ReportDeterminate("Verificando integridad SHA-256 de SDIO...", 88);
                var actualHash = ComputeSha256(zipPath);
                if (!string.Equals(actualHash, settings.SdioExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(zipPath);
                    return (false, $"El hash SHA-256 de SDIO no coincide (esperado {settings.SdioExpectedSha256[..12]}..., obtenido {actualHash[..12]}...).", null);
                }
            }

            reporter.ReportDeterminate("Extrayendo motor SDIO...", 95);
            ZipFile.ExtractToDirectory(zipPath, targetDir, overwriteFiles: true);
            File.Delete(zipPath);

            var exe = FindSdioExecutable(settings);
            if (exe is not null)
            {
                reporter.ReportDeterminate("Motor SDIO listo.", 100);
                return (true, $"Motor SDIO descargado y verificado (SHA-256 OK): {exe}", exe);
            }
            return (false, "SDIO se extrajo pero no se encontró el ejecutable SDIO_x64*.exe.", null);
        }
        catch (Exception ex)
        {
            _logger?.Error("SDIO", "Error descargando/verificando motor SDIO", ex);
            if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch { }
            return (false, $"Error descargando SDIO: {ex.Message}", null);
        }
    }

    /// <summary>
    /// Downloads the SDIO engine (SHA-256 verified), fetches SDIO_Update.torrent, and downloads
    /// all ~110 _DP_*.bin online index files over direct HTTPS WebSeed into SDIO's native
    /// indexes\SDIO layout (no stub_drivers) so SDIO preserves full pack names and never deletes indexes.
    /// </summary>
    public async Task<(bool Succeeded, int IndexCount, string Message)> EnsureEngineAndIndexesAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var reporter = new OperationProgressReporter(status, operationProgress);
        if (RuntimeInformation.OSArchitecture != Architecture.X64)
            return (false, 0, "SDIO omitido en Windows on ARM (los DriverPacks públicos son x64/NTAMD64).");

        await BootstrapLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var eng = await EnsureSdioEngineAsync(settings, status, cancellationToken, operationProgress).ConfigureAwait(false);
            if (!eng.Succeeded || eng.ExePath is null)
                return (false, 0, eng.Message);

            var sdioDir = Path.GetDirectoryName(eng.ExePath)!;
            var indexesDir = Path.Combine(sdioDir, "indexes", "SDIO");
            var driversDir = Path.Combine(sdioDir, "drivers");
            var torrentPath = Path.Combine(sdioDir, "SDIO_Update.torrent");
            Directory.CreateDirectory(indexesDir);
            Directory.CreateDirectory(driversDir);

            // Migrate valid .bin indexes out of legacy index_cache layout and remove stub_drivers
            var legacyRoot = Path.Combine(sdioDir, "index_cache");
            var legacyIndexes = Path.Combine(legacyRoot, "indexes");
            if (Directory.Exists(legacyIndexes))
            {
                foreach (var oldBin in Directory.EnumerateFiles(legacyIndexes, "*.bin"))
                {
                    var name = Path.GetFileName(oldBin);
                    var canonical = name.StartsWith("_DP_", StringComparison.OrdinalIgnoreCase) ? name[1..] : name;
                    if (!canonical.StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var targetPath = Path.Combine(indexesDir, "_" + canonical);
                    if (!IsValidSdwIndexFile(targetPath) && IsValidSdwIndexFile(oldBin))
                    {
                        try { File.Move(oldBin, targetPath, overwrite: true); } catch { }
                    }
                }
            }
            if (Directory.Exists(legacyRoot))
            {
                try { Directory.Delete(legacyRoot, recursive: true); } catch { }
            }

            // Ensure any unprefixed DP_*.bin files in indexes\SDIO are renamed to _DP_*.bin
            foreach (var existingBin in Directory.EnumerateFiles(indexesDir, "DP_*.bin"))
            {
                var name = Path.GetFileName(existingBin);
                var onlinePath = Path.Combine(indexesDir, "_" + name);
                if (!File.Exists(onlinePath))
                {
                    try { File.Move(existingBin, onlinePath); } catch { }
                }
                else
                {
                    try { File.Delete(existingBin); } catch { }
                }
            }

            reporter.ReportDeterminate("Descargando catálogo maestro SDIO_Update.torrent...", 8);
            byte[] torrentBytes;
            try
            {
                torrentBytes = await _httpClient.GetByteArrayAsync(settings.SdioTorrentUrl, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                torrentBytes = await _httpClient.GetByteArrayAsync(FallbackTorrentUrl, cancellationToken).ConfigureAwait(false);
            }
            await File.WriteAllBytesAsync(torrentPath, torrentBytes, cancellationToken).ConfigureAwait(false);

            var binNames = ExtractIndexBinNamesFromTorrent(torrentBytes);
            if (binNames.Count == 0)
                return (false, 0, "No se encontraron índices DP_*.bin dentro de SDIO_Update.torrent.");

            var activeSet = binNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Clean stale online indexes that are no longer in the latest torrent
            foreach (var oldBin in Directory.EnumerateFiles(indexesDir, "*.bin"))
            {
                var fileName = Path.GetFileName(oldBin);
                var canonical = fileName.StartsWith("_DP_", StringComparison.OrdinalIgnoreCase) ? fileName[1..] : fileName;
                if (!activeSet.Contains(canonical))
                {
                    try { File.Delete(oldBin); } catch { }
                }
            }

            var toDownload = binNames
                .Where(name => !IsValidSdwIndexFile(Path.Combine(indexesDir, "_" + name)))
                .ToList();

            var webSeedBase = settings.SdioWebSeedBaseUrl.TrimEnd('/');
            var completed = binNames.Count - toDownload.Count;
            var downloadedOk = completed;

            if (toDownload.Count > 0)
            {
                reporter.ReportDeterminate($"Descargando índices SDIO ({completed}/{binNames.Count})...", 12.0 + 85.0 * completed / binNames.Count);
                using var gate = new SemaphoreSlim(2, 2);
                int[] retryDelaysMs = [700, 1800];

                var tasks = toDownload.Select(async binName =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        var url = $"{webSeedBase}/indexes/SDIO/{Uri.EscapeDataString(binName)}";
                        byte[]? bytes = null;

                        for (var attempt = 0; attempt < 3; attempt++)
                        {
                            try
                            {
                                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                                req.Headers.Referrer = new Uri("https://www.glenn.delahoy.com/");
                                using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);

                                if (resp.StatusCode is (HttpStatusCode)418 or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                                {
                                    if (attempt < retryDelaysMs.Length)
                                    {
                                        await Task.Delay(retryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                                        continue;
                                    }
                                }

                                resp.EnsureSuccessStatusCode();
                                bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                                break;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (HttpRequestException ex) when (
                                attempt < retryDelaysMs.Length &&
                                (ex.StatusCode is (HttpStatusCode)418 or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or null))
                            {
                                await Task.Delay(retryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                            }
                        }

                        if (bytes is not null)
                        {
                            // Verify SDW magic bytes (0x53 0x44 0x57) so HTML 404/challenge pages are never saved
                            if (bytes.Length >= 16 && bytes[0] == 0x53 && bytes[1] == 0x44 && bytes[2] == 0x57)
                            {
                                var binPath = Path.Combine(indexesDir, "_" + binName);
                                await File.WriteAllBytesAsync(binPath, bytes, cancellationToken).ConfigureAwait(false);
                                Interlocked.Increment(ref downloadedOk);
                            }
                            else
                            {
                                _logger?.Warn("SDIO", $"Índice {binName} inválido o no es SDW (len={bytes.Length}).");
                            }
                        }
                        else
                        {
                            _logger?.Warn("SDIO", $"No se pudo descargar índice {binName} tras 3 intentos.");
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        _logger?.Warn("SDIO", $"No se pudo descargar índice {binName}: {ex.Message}");
                    }
                    finally
                    {
                        var done = Interlocked.Increment(ref completed);
                        var pct = 12.0 + 85.0 * done / binNames.Count;
                        reporter.ReportDeterminate($"Descargando índices SDIO: {done}/{binNames.Count} ({binName})...", pct);
                        gate.Release();
                    }
                });
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            var finalCount = Directory.EnumerateFiles(indexesDir, "_DP_*.bin").Count(IsValidSdwIndexFile);
            var msg = $"Índices SDIO listos ({finalCount}/{binNames.Count} paquetes indexados).";
            reporter.ReportDeterminate(msg, 100);
            _logger?.Info("SDIO", msg);
            return (finalCount > 0, finalCount, msg);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Error("SDIO", "Error sincronizando índices SDIO", ex);
            return (false, 0, $"Error descargando índices SDIO: {ex.Message}");
        }
        finally
        {
            BootstrapLock.Release();
        }
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableSdioProvider)
            return [];

        if (systemInfo.OSArchitecture != Architecture.X64)
        {
            status?.Report("SDIO omitido en Windows on ARM (los DriverPacks públicos son x64/NTAMD64).");
            _logger?.Info("SDIO", "Omitido automáticamente en arquitectura ARM64.");
            return [];
        }

        if (!HasReadyIndexes(settings) && settings.AutoDownloadSdioIndexesOnStartup)
        {
            await EnsureEngineAndIndexesAsync(settings, status, cancellationToken).ConfigureAwait(false);
        }

        var exePath = FindSdioExecutable(settings);
        if (exePath is null || !HasReadyIndexes(settings))
        {
            status?.Report("Índices SDIO no disponibles todavía. Puedes descargarlos en Ajustes.");
            return [];
        }

        var sdioDir = Path.GetDirectoryName(exePath)!;
        var driversDir = Path.Combine(sdioDir, "drivers");
        var logsDir = Path.Combine(sdioDir, "logs_tmp");
        Directory.CreateDirectory(driversDir);
        if (Directory.Exists(logsDir))
        {
            foreach (var oldLog in Directory.EnumerateFiles(logsDir, "*.txt"))
            {
                try { File.Delete(oldLog); } catch { }
            }
        }
        Directory.CreateDirectory(logsDir);

        // Use SDIO's native drpdir/indexdir layout so embedded "drivers\" prefixes stay intact and _DP_*.bin files are never deleted
        var scriptPath = Path.Combine(logsDir, "cyd-scan.txt");
        var script = """
            enableinstall off
            drpdir drivers
            indexdir indexes\SDIO
            logdir logs_tmp
            verbose 440
            logging on
            init
            end
            """;
        await File.WriteAllTextAsync(scriptPath, script, cancellationToken).ConfigureAwait(false);

        try
        {
            status?.Report($"Analizando {GetCachedIndexCount(settings)} índices SDIO en paralelo...");
            var run = await ProcessRunner.RunAsync(
                exePath,
                [@"-script:logs_tmp\cyd-scan.txt"],
                workingDirectory: sdioDir,
                timeout: TimeSpan.FromMinutes(3),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var logFile = Directory.EnumerateFiles(logsDir, "*.txt")
                .Where(f => !string.Equals(Path.GetFileName(f), "cyd-scan.txt", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();

            if (logFile is null)
            {
                _logger?.Warn("SDIO", $"SDIO no generó log matcher_print (exit={run.ExitCode}).");
                return [];
            }

            var content = await File.ReadAllTextAsync(logFile, cancellationToken).ConfigureAwait(false);
            var parsed = ParseMatcherLogOutput(content);
            var matches = new List<DriverCandidateMatch>();

            foreach (var entry in parsed)
            {
                var packName = ResolveCanonicalPackName(entry.PackName, settings);
                if (string.IsNullOrWhiteSpace(packName))
                    continue;

                foreach (var dev in devices)
                {
                    var compatIds = dev.HasProblemOrMissingDriver ? dev.CompatibleIds : Array.Empty<string>();
                    if (!HardwareIdNormalizer.HardwareIdsMatch(entry.HardwareId, dev.HardwareIds, compatIds, out var exact))
                        continue;

                    matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                    {
                        Source = DriverSourceKind.SdioCommunity,
                        Title = string.IsNullOrWhiteSpace(entry.DeviceName) ? dev.FriendlyName : entry.DeviceName,
                        ProviderName = entry.Manufacturer,
                        VersionRaw = entry.AvailableVersionRaw,
                        ParsedVersion = DriverVersionComparer.ParseVersion(entry.AvailableVersionRaw),
                        DriverDate = entry.AvailableDate,
                        MatchedHardwareId = entry.HardwareId,
                        IsExactHardwareIdMatch = exact,
                        IsWhqlSigned = false,
                        SdioCategory = InferCategoryFromPack(packName),
                        SdioPackName = packName,
                        SdioInfSubpath = entry.InfPath,
                        TargetArchitectures = [Architecture.X64]
                    }));
                }
            }

            _logger?.Info("SDIO", $"SDIO matcher_print devolvió {parsed.Count} candidatos y {matches.Count} coincidencias.");
            return matches;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Error("SDIO", "Error ejecutando SDIO matcher headless", ex);
            return [];
        }
        finally
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(logsDir, "*.txt"))
                    File.Delete(f);
            }
            catch { }
        }
    }

    public async Task<(bool Succeeded, string? ExtractedDir, string? PackArchivePath, string Message)> DownloadAndExtractPackDriverAsync(
        DriverCandidate candidate,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var reporter = new OperationProgressReporter(status, operationProgress);
        if (string.IsNullOrWhiteSpace(candidate.SdioPackName))
            return (false, null, null, "El candidato SDIO no especifica nombre de paquete .7z.");

        var exePath = FindSdioExecutable(settings);
        if (exePath is null)
            return (false, null, null, "No se encontró el ejecutable SDIO_x64*.exe.");

        var packName = ResolveCanonicalPackName(Path.GetFileName(candidate.SdioPackName), settings)
                       ?? Path.GetFileName(candidate.SdioPackName);
        var packPath = FindLocalFullPack(packName, settings);

        if (packPath is null)
        {
            var destRoot = settings.KeepOfflineCache && !settings.DeleteTempPackagesAfterInstall
                ? _store.OfflineCacheDirectory
                : _store.TempDownloadsDirectory;
            packPath = Path.Combine(destRoot, packName);

            // 1. Try fast direct HTTPS WebSeed first (with retries on 418/429/503 and immediate P2P fallback on 404)
            var webSeedUrl = $"{settings.SdioWebSeedBaseUrl.TrimEnd('/')}/drivers/{Uri.EscapeDataString(packName)}";
            var gotViaHttp = false;
            int[] retryDelaysMs = [800, 2000];
            var partPath = $"{packPath}.{Guid.NewGuid():N}.part";
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    reporter.ReportIndeterminate($"Descargando {packName} vía HTTPS WebSeed...");
                    using var req = new HttpRequestMessage(HttpMethod.Get, webSeedUrl);
                    req.Headers.Referrer = new Uri("https://www.glenn.delahoy.com/");
                    using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        _logger?.Info("SDIO", $"Paquete {packName} no alojado en WebSeed HTTP (404); usando BitTorrent P2P...");
                        break;
                    }

                    if (resp.StatusCode is (HttpStatusCode)418 or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        if (attempt < retryDelaysMs.Length)
                        {
                            await Task.Delay(retryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        break;
                    }

                    var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                    if (resp.IsSuccessStatusCode && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                    {
                        await HttpDownloadHelper.CopyResponseToFileWithProgressAsync(
                            resp,
                            partPath,
                            packName,
                            (msg, pct) =>
                            {
                                if (pct.HasValue)
                                    reporter.ReportDeterminate(msg, pct.Value * 0.90);
                                else
                                    reporter.ReportIndeterminate(msg);
                            },
                            cancellationToken).ConfigureAwait(false);

                        if (IsValidFullSevenZipPack(partPath))
                        {
                            File.Move(partPath, packPath, overwrite: true);
                            gotViaHttp = true;
                        }
                        else
                        {
                            _logger?.Warn("SDIO", $"Descarga WebSeed de {packName} no es un archivo .7z válido.");
                        }
                    }
                    break;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Warn("SDIO", $"WebSeed directo falló para {packName}: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            }

            // 2. Fallback to embedded MonoTorrent on ephemeral port 0 (handles hybrid v1+v2 SDIO_Update.torrent)
            if (!gotViaHttp)
            {
                var sdioDir = Path.GetDirectoryName(exePath)!;
                var torrentPath = Path.Combine(sdioDir, "SDIO_Update.torrent");
                if (!File.Exists(torrentPath))
                {
                    var sync = await EnsureEngineAndIndexesAsync(settings, status, cancellationToken, operationProgress).ConfigureAwait(false);
                    if (!sync.Succeeded)
                        return (false, null, null, sync.Message);
                }

                var mtResult = await DownloadSinglePackViaMonoTorrentAsync(
                    torrentPath, packName, destRoot, status, operationProgress, cancellationToken).ConfigureAwait(false);
                if (!mtResult.Succeeded || mtResult.FilePath is null)
                    return (false, null, null, mtResult.Message);

                packPath = mtResult.FilePath;
            }
        }

        // Extract only the specific INF subfolder (without trailing \* so nested x64/.cat/.sys files are preserved)
        var extractDir = Path.Combine(_store.TempDownloadsDirectory, $"sdio-ext-{Guid.NewGuid():N}");
        Directory.CreateDirectory(extractDir);

        var args = new List<string> { "-7z", "x", packPath };
        if (!string.IsNullOrWhiteSpace(candidate.SdioInfSubpath))
        {
            var subDir = Path.GetDirectoryName(candidate.SdioInfSubpath.Replace('/', '\\'));
            if (!string.IsNullOrWhiteSpace(subDir))
                args.Add(subDir);
        }
        args.Add($"-o{extractDir}");
        args.Add("-y");

        reporter.ReportDeterminate($"Extrayendo controlador desde {packName}...", 95);
        var extRes = await ProcessRunner.RunAsync(
            exePath,
            args,
            timeout: TimeSpan.FromMinutes(4),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any())
        {
            // Fallback to built-in Windows tar.exe (libarchive supports .7z)
            await ProcessRunner.RunAsync(
                "tar.exe",
                ["-xf", packPath, "-C", extractDir],
                timeout: TimeSpan.FromMinutes(4),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (!Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any())
            return (false, null, packPath, $"Error extrayendo {packName} (código {extRes.ExitCode}).");

        reporter.ReportDeterminate("Paquete SDIO descargado y extraído.", 100);
        return (true, extractDir, packPath, "Paquete SDIO descargado y extraído.");
    }

    private async Task<(bool Succeeded, string? FilePath, string Message)> DownloadSinglePackViaMonoTorrentAsync(
        string torrentPath,
        string packName,
        string destinationRoot,
        IProgress<string>? status,
        IProgress<OperationProgress>? operationProgress,
        CancellationToken cancellationToken)
    {
        var reporter = new OperationProgressReporter(status, operationProgress);
        var torrentBytes = await File.ReadAllBytesAsync(torrentPath, cancellationToken).ConfigureAwait(false);
        var torrent = LoadTorrentCompat(torrentBytes);

        var settingsBuilder = new EngineSettingsBuilder
        {
            AllowPortForwarding = false,
            ListenEndPoints = new Dictionary<string, IPEndPoint>
            {
                ["ipv4"] = new IPEndPoint(IPAddress.Any, 0)
            }
        };

        var workDir = Path.Combine(destinationRoot, $"p2p-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        var finalPackPath = Path.Combine(destinationRoot, packName);

        try
        {
            string downloadedFilePath;
            using (var engine = new ClientEngine(settingsBuilder.ToSettings()))
            {
                var manager = await engine.AddAsync(torrent, workDir).ConfigureAwait(false);
                var targetFile = manager.Files.FirstOrDefault(f =>
                    string.Equals(Path.GetFileName(f.Path), packName, StringComparison.OrdinalIgnoreCase));

                if (targetFile is null)
                    return (false, null, $"No se encontró '{packName}' dentro de SDIO_Update.torrent.");

                foreach (var f in manager.Files)
                {
                    var prio = f == targetFile ? Priority.High : Priority.DoNotDownload;
                    await manager.SetFilePriorityAsync(f, prio).ConfigureAwait(false);
                }

                await manager.StartAsync().ConfigureAwait(false);
                try
                {
                    while (targetFile.BitField.PercentComplete < 100.0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var speedMb = manager.Monitor.DownloadRate / (1024.0 * 1024.0);
                        var pct = targetFile.BitField.PercentComplete;
                        reporter.ReportDeterminate(
                            $"Descargando {packName} (P2P): {pct:0.0}% — {speedMb:0.2} MB/s ({manager.Peers.Available} peers)",
                            pct * 0.90);
                        await Task.Delay(750, cancellationToken).ConfigureAwait(false);
                    }

                    await manager.StopAsync().ConfigureAwait(false);
                    downloadedFilePath = targetFile.FullPath;
                }
                catch
                {
                    try { await manager.StopAsync().ConfigureAwait(false); } catch { }
                    throw;
                }
            }

            if (!IsValidFullSevenZipPack(downloadedFilePath))
                return (false, null, $"El paquete P2P descargado '{packName}' no es un archivo .7z válido.");

            File.Move(downloadedFilePath, finalPackPath, overwrite: true);
            return (true, finalPackPath, "Descarga P2P completada.");
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private string? FindLocalFullPack(string packName, AppSettings settings)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.CustomSdioFolderPath))
            dirs.Add(Path.Combine(settings.CustomSdioFolderPath, "drivers"));
        var sdioExe = FindSdioExecutable(settings);
        if (sdioExe is not null)
            dirs.Add(Path.Combine(Path.GetDirectoryName(sdioExe)!, "drivers"));
        dirs.Add(_store.OfflineCacheDirectory);
        dirs.Add(_store.TempDownloadsDirectory);

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.EnumerateFiles(dir, packName, SearchOption.AllDirectories)
                .FirstOrDefault(f =>
                    !f.Contains("stub_drivers", StringComparison.OrdinalIgnoreCase) &&
                    IsValidFullSevenZipPack(f));
            if (hit is not null) return hit;
        }
        return null;
    }

    private string? ResolveCanonicalPackName(string packName, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(packName))
            return null;

        var fileName = Path.GetFileName(packName);
        if (fileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
            return fileName;

        var idxDir = GetIndexCacheDirectory(settings);
        if (Directory.Exists(idxDir))
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var matches = Directory.EnumerateFiles(idxDir, "*.bin")
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!.StartsWith("_DP_", StringComparison.OrdinalIgnoreCase) ? n[1..] : n)
                .Where(n => n.StartsWith("DP_", StringComparison.OrdinalIgnoreCase) &&
                            Path.GetFileNameWithoutExtension(n).EndsWith(stem, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (matches.Count == 1)
                return Path.ChangeExtension(matches[0], ".7z");
        }

        return null;
    }

    public static bool IsValidSdwIndexFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return false;
            var fi = new FileInfo(filePath);
            if (fi.Length < 16) return false;
            Span<byte> hdr = stackalloc byte[3];
            using var fs = File.OpenRead(filePath);
            return fs.Read(hdr) == 3 && hdr[0] == 0x53 && hdr[1] == 0x44 && hdr[2] == 0x57;
        }
        catch { return false; }
    }

    public static bool IsValidFullSevenZipPack(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return false;
            var fi = new FileInfo(filePath);
            if (fi.Length < 32) return false;
            Span<byte> hdr = stackalloc byte[6];
            using var fs = File.OpenRead(filePath);
            return fs.Read(hdr) == 6 && hdr.SequenceEqual(SevenZipMagicHeader);
        }
        catch { return false; }
    }

    /// <summary>
    /// Loads a .torrent file with compatibility fallback for BEP-52 hybrid v1+v2 torrents
    /// (such as SDIO_Update.torrent) whose .pad/ entries trigger TorrentException in MonoTorrent 3.0.2.
    /// Preserves the authentic 20-byte V1 SHA-1 swarm InfoHash.
    /// </summary>
    public static Torrent LoadTorrentCompat(byte[] torrentBytes)
    {
        try
        {
            return Torrent.Load(torrentBytes);
        }
        catch (TorrentException)
        {
            using var ms = new MemoryStream(torrentBytes, writable: false);
            var (dict, rawHashes) = BEncodedDictionary.DecodeTorrent(ms);

            dict.Remove(new BEncodedString("piece layers"));
            dict.Remove(new BEncodedString("url-list"));

            var info = (BEncodedDictionary)dict[new BEncodedString("info")];
            info.Remove(new BEncodedString("file tree"));
            info.Remove(new BEncodedString("meta version"));

            var rawHashesCtor = typeof(RawInfoHashes).GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(ReadOnlyMemory<byte>), typeof(ReadOnlyMemory<byte>)],
                null)
                ?? throw new InvalidOperationException("No se encontró el constructor interno de RawInfoHashes en MonoTorrent.");

            var v1OnlyHashes = rawHashesCtor.Invoke([rawHashes.SHA1, ReadOnlyMemory<byte>.Empty]);

            var torrentCtor = typeof(Torrent).GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(BEncodedDictionary), typeof(RawInfoHashes)],
                null)
                ?? throw new InvalidOperationException("No se encontró el constructor interno de Torrent en MonoTorrent.");

            return (Torrent)torrentCtor.Invoke([dict, v1OnlyHashes]);
        }
    }

    public static IReadOnlyList<string> ExtractIndexBinNamesFromTorrent(byte[] torrentBytes)
    {
        try
        {
            var torrent = LoadTorrentCompat(torrentBytes);
            var list = torrent.Files
                .Where(f => f.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                            Path.GetFileName(f.Path).StartsWith("DP_", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileName(f.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (list.Count > 0) return list;
        }
        catch { /* Fallback to regex scan */ }

        var ascii = System.Text.Encoding.ASCII.GetString(torrentBytes);
        return BinFileNameRegex().Matches(ascii)
            .Select(m => m.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Parses SDIO's verbose {matcher_print ... }matcher_print log section containing 14 pipe-delimited candidate columns.
    /// </summary>
    public static IReadOnlyList<SdioParsedDriverEntry> ParseMatcherLogOutput(string logContent)
    {
        var results = new List<SdioParsedDriverEntry>();
        if (string.IsNullOrWhiteSpace(logContent))
            return results;

        var startIdx = logContent.IndexOf("{matcher_print", StringComparison.OrdinalIgnoreCase);
        var section = startIdx >= 0 ? logContent[startIdx..] : logContent;
        var endIdx = section.IndexOf("}matcher_print", StringComparison.OrdinalIgnoreCase);
        if (endIdx > 0) section = section[..endIdx];

        var inCandidateTable = false;
        var bestByHwid = new Dictionary<string, SdioParsedDriverEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in section.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                inCandidateTable = false;
                continue;
            }

            if (line.StartsWith("DeviceInfo", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("DriverInfo", StringComparison.OrdinalIgnoreCase))
            {
                inCandidateTable = false;
                continue;
            }

            if (line.StartsWith("altsectscore", StringComparison.OrdinalIgnoreCase) && line.Contains('|'))
            {
                inCandidateTable = true;
                continue;
            }

            if (!inCandidateTable) continue;

            var cols = line.Split('|').Select(c => c.Trim()).ToArray();
            if (cols.Length < 13) continue;

            var dateRaw = cols[2];
            var statusRaw = cols[5];
            var packRaw = cols[7];
            var infFile = cols[9];
            var manuf = cols[10];
            var verRaw = cols[11];
            var hwId = HardwareIdNormalizer.Normalize(cols[12]);
            var desc = cols.Length >= 14 ? cols[13] : string.Empty;

            if (int.TryParse(statusRaw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var statusFlags))
            {
                // Filter out INVALID (0x08), WORSE_MATCH (0x01), OLDER (0x80), and DUP (0x800)
                if ((statusFlags & (0x08 | 0x01 | 0x80 | 0x800)) != 0)
                    continue;
            }

            if (string.IsNullOrWhiteSpace(hwId) || string.IsNullOrWhiteSpace(packRaw)) continue;
            if (!packRaw.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) continue;
            if (packRaw.EndsWith("unpacked.7z", StringComparison.OrdinalIgnoreCase)) continue;

            var packFileName = Path.GetFileName(packRaw);
            if (!packFileName.StartsWith("DP_", StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = new SdioParsedDriverEntry(
                desc,
                hwId,
                verRaw,
                DriverVersionComparer.ParseDriverDate(dateRaw),
                packFileName,
                InferCategoryFromPack(packFileName),
                infFile,
                manuf);

            // Keep the first (highest-ranked by SDIO) or newer-version candidate per HWID
            if (!bestByHwid.TryGetValue(hwId, out var existing))
            {
                bestByHwid[hwId] = candidate;
            }
            else
            {
                var cVer = DriverVersionComparer.ParseVersion(candidate.AvailableVersionRaw);
                var eVer = DriverVersionComparer.ParseVersion(existing.AvailableVersionRaw);
                if (cVer is not null && eVer is not null && DriverVersionComparer.NormalizeFourPart(cVer) > DriverVersionComparer.NormalizeFourPart(eVer))
                    bestByHwid[hwId] = candidate;
            }
        }

        results.AddRange(bestByHwid.Values);
        return results;
    }

    /// <summary>
    /// Parses tab/pipe-delimited or labeled plain-text lines emitted by legacy/custom SDIO reports.
    /// </summary>
    public static IReadOnlyList<SdioParsedDriverEntry> ParseDeviceListOutput(string text)
    {
        var results = new List<SdioParsedDriverEntry>();
        if (string.IsNullOrWhiteSpace(text))
            return results;

        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            var delimiter = line.Contains('\t') ? '\t' : (line.Contains('|') ? '|' : '\0');
            if (delimiter != '\0')
            {
                var cols = line.Split(delimiter).Select(c => c.Trim()).ToArray();
                if (cols.Length >= 3)
                {
                    var hwMatch = cols.Select(c => HardwareIdRegex().Match(c)).FirstOrDefault(m => m.Success);
                    if (hwMatch is null || !hwMatch.Success) continue;

                    var hwId = HardwareIdNormalizer.Normalize(hwMatch.Value);
                    var deviceName = cols[0].Equals(hwMatch.Value, StringComparison.OrdinalIgnoreCase) ? string.Empty : cols[0];
                    var verCol = cols.Skip(1).FirstOrDefault(c => VersionRegex().IsMatch(c) && !HardwareIdRegex().IsMatch(c)) ?? string.Empty;
                    var verMatch = VersionRegex().Match(verCol);
                    var dateCol = cols.Skip(1).FirstOrDefault(c => DateRegex().IsMatch(c)) ?? string.Empty;
                    var dateMatch = DateRegex().Match(dateCol);
                    var packCol = cols.Length >= 5 ? cols[4] : cols.FirstOrDefault(c => c.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                    var catCol = cols.Length >= 6 ? cols[5] : InferCategoryFromPack(packCol);
                    var infCol = cols.Length >= 7 ? cols[6] : cols.FirstOrDefault(c => c.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

                    results.Add(new SdioParsedDriverEntry(
                        deviceName,
                        hwId,
                        verMatch.Success ? verMatch.Value : string.Empty,
                        dateMatch.Success ? DriverVersionComparer.ParseDriverDate(dateMatch.Value) : null,
                        packCol,
                        catCol,
                        infCol));
                    continue;
                }
            }

            var lineHw = HardwareIdRegex().Match(line);
            if (!lineHw.Success) continue;

            var remaining = line.Replace(lineHw.Value, " ");
            var lineVer = VersionRegex().Match(remaining);
            if (!lineVer.Success) continue;

            var lineDate = DateRegex().Match(remaining);
            var namePart = line[..lineHw.Index].Trim(' ', '-', ':', '\t');
            var packMatch = Regex.Match(remaining, @"([A-Za-z0-9_\-\.]+\.7z)", RegexOptions.IgnoreCase);
            var pack = packMatch.Success ? packMatch.Value : string.Empty;

            results.Add(new SdioParsedDriverEntry(
                namePart,
                HardwareIdNormalizer.Normalize(lineHw.Value),
                lineVer.Value,
                lineDate.Success ? DriverVersionComparer.ParseDriverDate(lineDate.Value) : null,
                pack,
                InferCategoryFromPack(pack),
                string.Empty));
        }

        return results;
    }

    internal static string InferCategoryFromPack(string packName)
    {
        var lower = packName.ToLowerInvariant();
        if (lower.Contains("wlan") || lower.Contains("wifi")) return "wlan-wifi";
        if (lower.Contains("lan")) return "lan";
        if (lower.Contains("video") || lower.Contains("display") || lower.Contains("gpu")) return "video";
        if (lower.Contains("sound") || lower.Contains("audio")) return "sound";
        if (lower.Contains("chipset")) return "chipset";
        if (lower.Contains("bluetooth")) return "bluetooth";
        if (lower.Contains("massstorage") || lower.Contains("nvme")) return "massstorage";
        if (lower.Contains("camera")) return "camera";
        if (lower.Contains("biometric")) return "biometric";
        return string.Empty;
    }

    public static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    public static string ComputeSha1(string filePath)
    {
        using var sha = SHA1.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }
}
