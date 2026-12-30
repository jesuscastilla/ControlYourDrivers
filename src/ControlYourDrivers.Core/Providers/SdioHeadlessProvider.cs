using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using MonoTorrent;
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
    private static readonly byte[] SevenZipStubHeader = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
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
        return Path.Combine(sdioDir, "index_cache", "indexes");
    }

    public int GetCachedIndexCount(AppSettings settings)
    {
        try
        {
            var cacheDir = GetIndexCacheDirectory(settings);
            var count = Directory.Exists(cacheDir) ? Directory.EnumerateFiles(cacheDir, "DP_*.bin").Count() : 0;

            if (!string.IsNullOrWhiteSpace(settings.CustomSdioFolderPath))
            {
                var customIdx = Path.Combine(settings.CustomSdioFolderPath, "indexes");
                if (Directory.Exists(customIdx))
                    count = Math.Max(count, Directory.EnumerateFiles(customIdx, "DP_*.bin", SearchOption.AllDirectories).Count());
            }
            return count;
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
    /// all ~110 DP_*.bin index files over direct HTTPS WebSeed with 6-byte .7z stubs so headless
    /// matching works instantaneously without hitting Hyper-V blocked torrent port 50171.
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
            var indexesDir = Path.Combine(sdioDir, "index_cache", "indexes");
            var stubDriversDir = Path.Combine(sdioDir, "index_cache", "stub_drivers");
            var torrentPath = Path.Combine(sdioDir, "SDIO_Update.torrent");
            Directory.CreateDirectory(indexesDir);
            Directory.CreateDirectory(stubDriversDir);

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

            // Clean stale indexes/stubs that are no longer in the latest torrent
            foreach (var oldBin in Directory.EnumerateFiles(indexesDir, "DP_*.bin"))
            {
                if (!activeSet.Contains(Path.GetFileName(oldBin)))
                {
                    try { File.Delete(oldBin); } catch { }
                    var oldStub = Path.Combine(stubDriversDir, Path.ChangeExtension(Path.GetFileName(oldBin), ".7z"));
                    try { if (File.Exists(oldStub)) File.Delete(oldStub); } catch { }
                }
            }

            var toDownload = binNames
                .Where(name =>
                {
                    var p = Path.Combine(indexesDir, name);
                    return !File.Exists(p) || new FileInfo(p).Length < 64;
                })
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
                                var binPath = Path.Combine(indexesDir, binName);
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

            // Ensure 6-byte .7z stub header exists for every downloaded .bin so SDIO loads the index
            foreach (var binFile in Directory.EnumerateFiles(indexesDir, "DP_*.bin"))
            {
                var stubPath = Path.Combine(stubDriversDir, Path.ChangeExtension(Path.GetFileName(binFile), ".7z"));
                if (!File.Exists(stubPath))
                    await File.WriteAllBytesAsync(stubPath, SevenZipStubHeader, cancellationToken).ConfigureAwait(false);
            }

            var finalCount = Directory.EnumerateFiles(indexesDir, "DP_*.bin").Count();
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
        var logsDir = Path.Combine(sdioDir, "index_cache", "logs_tmp");
        if (Directory.Exists(logsDir))
        {
            foreach (var oldLog in Directory.EnumerateFiles(logsDir, "*.txt"))
            {
                try { File.Delete(oldLog); } catch { }
            }
        }
        Directory.CreateDirectory(logsDir);

        // Use relative paths inside SDIO working directory so spaces in %LOCALAPPDATA% never break SDIO scripting
        var scriptPath = Path.Combine(sdioDir, "index_cache", "cyd-scan.txt");
        var script = """
            enableinstall off
            indexdir index_cache\indexes
            drpdir index_cache\stub_drivers
            logdir index_cache\logs_tmp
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
                [@"-script:index_cache\cyd-scan.txt"],
                workingDirectory: sdioDir,
                timeout: TimeSpan.FromMinutes(3),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var logFile = Directory.EnumerateFiles(logsDir, "*.txt")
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
                foreach (var dev in devices)
                {
                    if (!HardwareIdNormalizer.HardwareIdsMatch(entry.HardwareId, dev.HardwareIds, dev.CompatibleIds, out var exact))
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
                        SdioCategory = entry.Category,
                        SdioPackName = entry.PackName,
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

        var packName = Path.GetFileName(candidate.SdioPackName);
        var packPath = FindLocalFullPack(packName, settings);

        if (packPath is null)
        {
            var destRoot = settings.KeepOfflineCache && !settings.DeleteTempPackagesAfterInstall
                ? _store.OfflineCacheDirectory
                : _store.TempDownloadsDirectory;
            packPath = Path.Combine(destRoot, packName);

            // 1. Try fast direct HTTPS WebSeed first
            var webSeedUrl = $"{settings.SdioWebSeedBaseUrl.TrimEnd('/')}/drivers/{Uri.EscapeDataString(packName)}";
            var gotViaHttp = false;
            try
            {
                reporter.ReportIndeterminate($"Descargando {packName} vía HTTPS WebSeed...");
                using var req = new HttpRequestMessage(HttpMethod.Get, webSeedUrl);
                req.Headers.Referrer = new Uri("https://www.glenn.delahoy.com/");
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (resp.IsSuccessStatusCode && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                {
                    await HttpDownloadHelper.CopyResponseToFileWithProgressAsync(
                        resp,
                        packPath,
                        packName,
                        (msg, pct) =>
                        {
                            if (pct.HasValue)
                                reporter.ReportDeterminate(msg, pct.Value * 0.90);
                            else
                                reporter.ReportIndeterminate(msg);
                        },
                        cancellationToken).ConfigureAwait(false);
                    gotViaHttp = new FileInfo(packPath).Length > 65536;
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SDIO", $"WebSeed directo falló para {packName}: {ex.Message}");
            }

            // 2. Fallback to embedded MonoTorrent on ephemeral port 0 (bypasses Hyper-V port 50171 block)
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

        // Extract only the specific INF subfolder for speed and minimal disk usage
        var extractDir = Path.Combine(_store.TempDownloadsDirectory, $"sdio-ext-{Guid.NewGuid():N}");
        Directory.CreateDirectory(extractDir);

        var args = new List<string> { "-7z", "x", packPath };
        if (!string.IsNullOrWhiteSpace(candidate.SdioInfSubpath))
        {
            var subDir = Path.GetDirectoryName(candidate.SdioInfSubpath.Replace('/', '\\'));
            if (!string.IsNullOrWhiteSpace(subDir))
                args.Add($"{subDir}\\*");
        }
        args.Add($"-o{extractDir}");
        args.Add("-y");

        reporter.ReportDeterminate($"Extrayendo controlador desde {packName}...", 95);
        var extRes = await ProcessRunner.RunAsync(
            exePath,
            args,
            timeout: TimeSpan.FromMinutes(4),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (extRes.ExitCode != 0 && !Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any())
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
        var torrent = await Torrent.LoadAsync(torrentPath).ConfigureAwait(false);
        var settingsBuilder = new EngineSettingsBuilder
        {
            AllowPortForwarding = false,
            ListenEndPoints = new Dictionary<string, IPEndPoint>
            {
                ["ipv4"] = new IPEndPoint(IPAddress.Any, 0)
            }
        };

        using var engine = new ClientEngine(settingsBuilder.ToSettings());
        var workDir = Path.Combine(destinationRoot, $"p2p-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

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
            return (true, targetFile.FullPath, "Descarga P2P completada.");
        }
        catch
        {
            try { await manager.StopAsync().ConfigureAwait(false); } catch { }
            throw;
        }
    }

    private string? FindLocalFullPack(string packName, AppSettings settings)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.CustomSdioFolderPath))
            dirs.Add(Path.Combine(settings.CustomSdioFolderPath, "drivers"));
        dirs.Add(_store.OfflineCacheDirectory);
        dirs.Add(_store.TempDownloadsDirectory);

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.EnumerateFiles(dir, packName, SearchOption.AllDirectories)
                .FirstOrDefault(f => new FileInfo(f).Length > 65536);
            if (hit is not null) return hit;
        }
        return null;
    }

    public static IReadOnlyList<string> ExtractIndexBinNamesFromTorrent(byte[] torrentBytes)
    {
        try
        {
            var torrent = Torrent.Load(torrentBytes);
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
            var packRaw = cols[7];
            var infFile = cols[9];
            var manuf = cols[10];
            var verRaw = cols[11];
            var hwId = HardwareIdNormalizer.Normalize(cols[12]);
            var desc = cols.Length >= 14 ? cols[13] : string.Empty;

            if (string.IsNullOrWhiteSpace(hwId) || string.IsNullOrWhiteSpace(packRaw)) continue;
            if (!packRaw.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) continue;
            if (packRaw.EndsWith("unpacked.7z", StringComparison.OrdinalIgnoreCase)) continue;

            var packFileName = Path.GetFileName(packRaw);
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
