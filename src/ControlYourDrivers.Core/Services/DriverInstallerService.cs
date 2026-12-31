using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Native;
using ControlYourDrivers.Core.Providers;

namespace ControlYourDrivers.Core.Services;

public sealed class BatchInstallReport
{
    public bool RestorePointCreated { get; set; }
    public string RestorePointMessage { get; set; } = string.Empty;
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public bool RebootRequired { get; set; }
    public List<UpdateHistoryEntry> Entries { get; } = [];
}

public sealed class DriverInstallerService
{
    private readonly SettingsAndHistoryStore _store;
    private readonly DriverBackupService _backupService;
    private readonly MicrosoftCatalogProvider _catalogProvider;
    private readonly SdioHeadlessProvider _sdioProvider;
    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverInstallerService(
        SettingsAndHistoryStore store,
        DriverBackupService backupService,
        MicrosoftCatalogProvider catalogProvider,
        SdioHeadlessProvider sdioProvider,
        HttpClient? httpClient = null,
        DiagnosticLogger? logger = null)
    {
        _store = store;
        _backupService = backupService;
        _catalogProvider = catalogProvider;
        _sdioProvider = sdioProvider;
        _httpClient = httpClient ?? HttpDownloadHelper.CreateBrowserHttpClient(TimeSpan.FromMinutes(10));
        _logger = logger;
    }

    public async Task<BatchInstallReport> InstallSelectedAsync(
        IReadOnlyList<HardwareDevice> selectedDevices,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var report = new BatchInstallReport();
        var reporter = new OperationProgressReporter(status, operationProgress);
        var targets = selectedDevices.Where(d => d.BestCandidate is not null).ToList();
        if (targets.Count == 0)
            return report;

        double basePct = 0.0;
        if (settings.CreateRestorePointBeforeInstall)
        {
            reporter.ReportDeterminate("Creando Punto de Restauración del Sistema...", 3);
            var rp = await Task.Run(() =>
                SystemRestoreInterop.CreateRestorePoint($"ControlYourDrivers ({targets.Count} controladores)"),
                cancellationToken).ConfigureAwait(false);

            report.RestorePointCreated = rp.Succeeded;
            report.RestorePointMessage = rp.Message;
            if (!rp.Succeeded)
                _logger?.Warn("Installer", $"No se creó punto de restauración: {rp.Message}");
            basePct = 10.0;
        }

        var history = _store.LoadHistory();
        var currentArch = RuntimeInformation.OSArchitecture;
        var tempPacksToCleanup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            for (var idx = 0; idx < targets.Count; idx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dev = targets[idx];
                var candidate = dev.BestCandidate!;
                var sliceStart = basePct + (100.0 - basePct) * idx / targets.Count;
                var sliceSpan = (100.0 - basePct) / targets.Count;

                void ReportSlice(string msg, double fraction)
                {
                    var pct = sliceStart + sliceSpan * Math.Clamp(fraction, 0.0, 1.0);
                    reporter.ReportDeterminate(msg, pct);
                }

                var sliceProgress = new CallbackProgress<OperationProgress>(p =>
                {
                    if (!p.IsIndeterminate && p.Percent.HasValue)
                        ReportSlice(p.Message, p.Percent.Value / 100.0);
                    else
                        reporter.ReportDeterminate(p.Message, sliceStart + sliceSpan * 0.15);
                });

                ReportSlice($"[{idx + 1}/{targets.Count}] Preparando {dev.FriendlyName} ({candidate.VersionDisplay})...", 0.05);

                if (settings.BackupDriversBeforeInstall &&
                    !candidate.IsManualBiosArchive &&
                    !string.IsNullOrWhiteSpace(dev.InfName) &&
                    dev.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
                {
                    ReportSlice($"[{idx + 1}/{targets.Count}] Creando copia de seguridad de {dev.FriendlyName}...", 0.10);
                    await _backupService.BackupDeviceDriverAsync(dev, cancellationToken).ConfigureAwait(false);
                }

                var (ok, reboot, code, msg) = await InstallSingleCandidateAsync(
                    dev, candidate, currentArch, settings, status, sliceProgress, tempPacksToCleanup, cancellationToken).ConfigureAwait(false);

                var effectiveNewVersion = candidate.VersionDisplay;
                if (ok && !reboot && !candidate.IsManualBiosArchive)
                {
                    var liveVer = PnpDeviceEnumerator.TryQueryLiveDriverVersion(dev.InstanceId);
                    if (!string.IsNullOrWhiteSpace(liveVer))
                    {
                        _logger?.Info("Installer", $"Versión activa verificada en Windows para {dev.FriendlyName}: {liveVer}");
                        effectiveNewVersion = liveVer;
                    }
                }

                if (ok) report.SucceededCount++;
                else report.FailedCount++;
                if (reboot) report.RebootRequired = true;

                var entry = new UpdateHistoryEntry
                {
                    Timestamp = DateTimeOffset.Now,
                    DeviceName = dev.FriendlyName,
                    DeviceInstanceId = dev.InstanceId,
                    PreviousVersion = dev.InstalledVersionDisplay,
                    NewVersion = effectiveNewVersion,
                    Source = candidate.Source,
                    Succeeded = ok,
                    RebootRequired = reboot,
                    ExitCode = code,
                    Message = msg
                };

                report.Entries.Add(entry);
                history.Insert(0, entry);
                ReportSlice($"[{idx + 1}/{targets.Count}] {dev.FriendlyName}: {(ok ? "completado" : "error")}", 1.0);
            }
        }
        finally
        {
            foreach (var tempPack in tempPacksToCleanup)
            {
                try { if (File.Exists(tempPack)) File.Delete(tempPack); } catch { }
            }
        }

        _store.SaveHistory(history.Take(300).ToList());
        reporter.ReportDeterminate($"Instalación finalizada: {report.SucceededCount} correctos, {report.FailedCount} con error.", 100);
        return report;
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> InstallSingleCandidateAsync(
        HardwareDevice device,
        DriverCandidate candidate,
        Architecture hostArchitecture,
        AppSettings settings,
        IProgress<string>? status,
        IProgress<OperationProgress>? sliceProgress,
        ISet<string> tempPacksToCleanup,
        CancellationToken cancellationToken)
    {
        try
        {
            switch (candidate.Source)
            {
                case DriverSourceKind.WindowsUpdate:
                {
                    if (string.IsNullOrWhiteSpace(candidate.UpdateIdentityId))
                        return (false, false, -1, "Falta UpdateIdentityId de Windows Update.");

                    sliceProgress?.Report(OperationProgress.Determinate($"Descargando e instalando desde Windows Update: {device.FriendlyName}...", 35));
                    status?.Report($"Descargando e instalando desde Windows Update: {device.FriendlyName}...");
                    return await Task.Run(() =>
                        WindowsUpdateProvider.InstallByUpdateId(candidate.UpdateIdentityId, _logger),
                        cancellationToken).ConfigureAwait(false);
                }

                case DriverSourceKind.SdioCommunity:
                {
                    if (hostArchitecture != Architecture.X64)
                        return (false, false, -10, "Bloqueado por seguridad: paquetes SDIO x64 no pueden instalarse en Windows on ARM.");

                    if (!string.IsNullOrWhiteSpace(candidate.LocalArchiveOrInfPath) &&
                        File.Exists(candidate.LocalArchiveOrInfPath) &&
                        candidate.LocalArchiveOrInfPath.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Instalando {device.FriendlyName}...", 85));
                        return await ValidateAndInstallInfDirectoryAsync(
                            Path.GetDirectoryName(candidate.LocalArchiveOrInfPath)!,
                            device,
                            hostArchitecture,
                            cancellationToken).ConfigureAwait(false);
                    }

                    var sdioSlice = new CallbackProgress<OperationProgress>(p =>
                    {
                        if (!p.IsIndeterminate && p.Percent.HasValue)
                            sliceProgress?.Report(OperationProgress.Determinate(p.Message, 10.0 + p.Percent.Value * 0.75));
                        else
                            sliceProgress?.Report(OperationProgress.Determinate(p.Message, 20.0));
                    });

                    var sdioExt = await _sdioProvider.DownloadAndExtractPackDriverAsync(
                        candidate, settings, status, cancellationToken, sdioSlice).ConfigureAwait(false);

                    if (!sdioExt.Succeeded || string.IsNullOrWhiteSpace(sdioExt.ExtractedDir))
                        return (false, false, -11, sdioExt.Message);

                    try
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Instalando controlador {device.FriendlyName}...", 90));

                        if (!string.IsNullOrWhiteSpace(candidate.SdioInfSubpath))
                        {
                            var normalizedSub = candidate.SdioInfSubpath.Replace('/', '\\').TrimStart('\\');
                            var exactInf = Path.Combine(sdioExt.ExtractedDir, normalizedSub);
                            if (!File.Exists(exactInf))
                            {
                                var infName = Path.GetFileName(normalizedSub);
                                var matches = Directory.EnumerateFiles(sdioExt.ExtractedDir, infName, SearchOption.AllDirectories).ToList();
                                if (matches.Count == 1)
                                    exactInf = matches[0];
                            }

                            if (File.Exists(exactInf))
                            {
                                var val = InfParserAndValidator.ValidateFileForArchitecture(exactInf, hostArchitecture);
                                if (!val.IsCompatible)
                                    return (false, false, -20, val.Reason);

                                var matchedHwId = FindBestMatchedDeviceHardwareId(exactInf, device);
                                return await RunPnPUtilAndBindAsync(
                                    [exactInf],
                                    useSubdirsPattern: null,
                                    device,
                                    exactInf,
                                    matchedHwId,
                                    cancellationToken).ConfigureAwait(false);
                            }
                        }

                        return await ValidateAndInstallInfDirectoryAsync(
                            sdioExt.ExtractedDir,
                            device,
                            hostArchitecture,
                            cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { if (Directory.Exists(sdioExt.ExtractedDir)) Directory.Delete(sdioExt.ExtractedDir, true); } catch { }
                        if (settings.DeleteTempPackagesAfterInstall &&
                            !settings.KeepOfflineCache &&
                            !string.IsNullOrWhiteSpace(sdioExt.PackArchivePath) &&
                            sdioExt.PackArchivePath.StartsWith(_store.TempDownloadsDirectory, StringComparison.OrdinalIgnoreCase))
                        {
                            tempPacksToCleanup.Add(sdioExt.PackArchivePath);
                        }
                    }
                }

                case DriverSourceKind.MicrosoftCatalog:
                case DriverSourceKind.OemOfficial:
                case DriverSourceKind.IntelOfficial:
                case DriverSourceKind.NvidiaOfficial:
                case DriverSourceKind.LocalOrCustom:
                default:
                {
                    if (!string.IsNullOrWhiteSpace(candidate.LocalArchiveOrInfPath) &&
                        File.Exists(candidate.LocalArchiveOrInfPath))
                    {
                        if (candidate.IsManualBiosArchive)
                        {
                            return await SaveManualBiosArchiveAsync(candidate.LocalArchiveOrInfPath, candidate, deleteSourceAfter: false, cancellationToken)
                                .ConfigureAwait(false);
                        }

                        if (candidate.LocalArchiveOrInfPath.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = InfParserAndValidator.ValidateFileForArchitecture(candidate.LocalArchiveOrInfPath, hostArchitecture);
                            if (!val.IsCompatible)
                                return (false, false, -20, val.Reason);

                            sliceProgress?.Report(OperationProgress.Determinate($"Instalando {device.FriendlyName}...", 85));
                            var matchedHwId = FindBestMatchedDeviceHardwareId(candidate.LocalArchiveOrInfPath, device);
                            return await RunPnPUtilAndBindAsync(
                                [candidate.LocalArchiveOrInfPath],
                                useSubdirsPattern: null,
                                device,
                                candidate.LocalArchiveOrInfPath,
                                matchedHwId,
                                cancellationToken).ConfigureAwait(false);
                        }

                        sliceProgress?.Report(OperationProgress.Determinate($"Extrayendo e instalando {device.FriendlyName}...", 82));
                        return await ExtractValidateAndInstallArchiveAsync(
                            candidate.LocalArchiveOrInfPath,
                            device,
                            candidate,
                            settings,
                            hostArchitecture,
                            deleteArchiveAfter: false,
                            cancellationToken).ConfigureAwait(false);
                    }

                    var downloadUrl = candidate.DownloadUrl;
                    if (string.IsNullOrWhiteSpace(downloadUrl) &&
                        candidate.Source == DriverSourceKind.MicrosoftCatalog &&
                        !string.IsNullOrWhiteSpace(candidate.UpdateIdentityId))
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Resolviendo enlace .cab en Update Catalog para {device.FriendlyName}...", 12));
                        status?.Report($"Resolviendo enlace .cab en Update Catalog para {device.FriendlyName}...");
                        var urls = await _catalogProvider.ResolveCabDownloadUrlsAsync(candidate.UpdateIdentityId, cancellationToken)
                            .ConfigureAwait(false);
                        downloadUrl = urls.FirstOrDefault(u => u.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
                                      ?? urls.FirstOrDefault();
                    }

                    if (string.IsNullOrWhiteSpace(downloadUrl))
                        return (false, false, -3, "No se encontró URL de descarga válida para el paquete.");

                    var targetRoot = settings.KeepOfflineCache && !settings.DeleteTempPackagesAfterInstall
                        ? _store.OfflineCacheDirectory
                        : _store.TempDownloadsDirectory;

                    var ext = Path.GetExtension(new Uri(downloadUrl).AbsolutePath);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".cab";
                    var archivePath = Path.Combine(targetRoot, $"pkg-{Guid.NewGuid():N}{ext}");

                    status?.Report($"Descargando paquete ({ext}) para {device.FriendlyName}...");
                    await HttpDownloadHelper.DownloadFileWithProgressAsync(
                        _httpClient,
                        downloadUrl,
                        archivePath,
                        device.FriendlyName,
                        (dlMsg, dlPct) =>
                        {
                            status?.Report(dlMsg);
                            if (dlPct.HasValue)
                                sliceProgress?.Report(OperationProgress.Determinate(dlMsg, 15.0 + dlPct.Value * 0.65));
                            else
                                sliceProgress?.Report(OperationProgress.Determinate(dlMsg, 35.0));
                        },
                        cancellationToken).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha256))
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Verificando firma SHA-256 de {device.FriendlyName}...", 82));
                        var actualSha = SdioHeadlessProvider.ComputeSha256(archivePath);
                        if (!string.Equals(actualSha, candidate.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(archivePath); } catch { }
                            return (false, false, -4, "Verificación SHA-256 fallida en el archivo descargado.");
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha1))
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Verificando firma SHA-1 de {device.FriendlyName}...", 82));
                        var actualSha1 = SdioHeadlessProvider.ComputeSha1(archivePath);
                        if (!string.Equals(actualSha1, candidate.ExpectedSha1.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(archivePath); } catch { }
                            return (false, false, -4, "Verificación SHA-1 fallida en el archivo descargado.");
                        }
                    }

                    if (candidate.IsManualBiosArchive)
                    {
                        sliceProgress?.Report(OperationProgress.Determinate($"Guardando archivo oficial de BIOS ({candidate.VersionDisplay})...", 92));
                        return await SaveManualBiosArchiveAsync(
                            archivePath,
                            candidate,
                            deleteSourceAfter: settings.DeleteTempPackagesAfterInstall && !settings.KeepOfflineCache,
                            cancellationToken).ConfigureAwait(false);
                    }

                    sliceProgress?.Report(OperationProgress.Determinate($"Instalando {device.FriendlyName}...", 88));
                    return await ExtractValidateAndInstallArchiveAsync(
                        archivePath,
                        device,
                        candidate,
                        settings,
                        hostArchitecture,
                        deleteArchiveAfter: settings.DeleteTempPackagesAfterInstall && !settings.KeepOfflineCache,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Error("Installer", $"Fallo instalando {device.FriendlyName}", ex);
            return (false, false, ex.HResult, ex.Message);
        }
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> ExtractValidateAndInstallArchiveAsync(
        string archivePath,
        HardwareDevice device,
        DriverCandidate candidate,
        AppSettings settings,
        Architecture hostArchitecture,
        bool deleteArchiveAfter,
        CancellationToken cancellationToken)
    {
        var extractDir = Path.Combine(_store.TempDownloadsDirectory, $"extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(extractDir);

        try
        {
            var ext = Path.GetExtension(archivePath).ToLowerInvariant();
            if (ext == ".cab")
            {
                var exp = await ProcessRunner.RunAsync(
                    "expand.exe",
                    [archivePath, "-F:*", extractDir],
                    timeout: TimeSpan.FromMinutes(3),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (exp.ExitCode != 0)
                    return (false, false, exp.ExitCode, $"Error extrayendo CAB: {exp.StandardOutput}");
            }
            else if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true);
            }
            else if (ext == ".exe" && candidate.Source == DriverSourceKind.NvidiaOfficial)
            {
                if (!HasValidAuthenticodeCertificate(archivePath))
                    return (false, false, -21, "Instalación bloqueada: el instalador de NVIDIA carece de firma digital Authenticode válida.");

                var rawArgs = candidate.SilentInstallArgs ?? "-s -noreboot";
                var argTokens = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var run = await ProcessRunner.RunAsync(
                    archivePath,
                    argTokens,
                    timeout: TimeSpan.FromMinutes(15),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                var nvReboot = run.ExitCode == 3010;
                var nvOk = run.ExitCode == 0 || run.ExitCode == 3010;
                return (nvOk, nvReboot, run.ExitCode, nvOk
                    ? (nvReboot ? "Instalador oficial NVIDIA completado (requiere reiniciar)." : "Instalador oficial NVIDIA completado correctamente.")
                    : $"El instalador oficial NVIDIA finalizó con código {run.ExitCode}.");
            }
            else if (ext is ".7z" or ".exe")
            {
                var sdioExe = _sdioProvider.FindSdioExecutable(settings);
                if (sdioExe is not null)
                {
                    await ProcessRunner.RunAsync(
                        sdioExe,
                        ["-7z", "x", archivePath, $"-o{extractDir}", "-y"],
                        timeout: TimeSpan.FromMinutes(4),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }

                var hasInfs = Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any();
                if (!hasInfs && ext == ".exe")
                {
                    if (candidate.Source is not (DriverSourceKind.IntelOfficial or DriverSourceKind.NvidiaOfficial or DriverSourceKind.OemOfficial))
                        return (false, false, -5, "El ejecutable no contiene archivos .inf extraíbles ni pertenece a un proveedor oficial firmado.");

                    if (!HasValidAuthenticodeCertificate(archivePath))
                        return (false, false, -21, "Instalación bloqueada: el ejecutable descargado carece de firma digital Authenticode válida.");

                    var rawArgs = candidate.SilentInstallArgs ?? "/quiet /norestart";
                    var argTokens = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var run = await ProcessRunner.RunAsync(
                        archivePath,
                        argTokens,
                        timeout: TimeSpan.FromMinutes(15),
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    var exeReboot = run.ExitCode == 3010;
                    var exeOk = run.ExitCode == 0 || run.ExitCode == 3010;
                    return (exeOk, exeReboot, run.ExitCode, exeOk
                        ? (exeReboot ? "Instalador oficial completado (requiere reiniciar)." : "Instalador oficial completado correctamente.")
                        : $"El instalador oficial finalizó con código {run.ExitCode}.");
                }
            }
            else
            {
                return (false, false, -5, $"Formato de paquete '{ext}' no admitido para instalación directa.");
            }

            if (!Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any())
            {
                if (candidate.IsManualBiosArchive)
                {
                    return await SaveManualBiosArchiveAsync(archivePath, candidate, deleteArchiveAfter, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (candidate.Source is DriverSourceKind.OemOfficial or DriverSourceKind.IntelOfficial or DriverSourceKind.NvidiaOfficial)
                {
                    var vendorRes = await TryRunExtractedVendorInstallerAsync(extractDir, candidate, cancellationToken)
                        .ConfigureAwait(false);
                    if (vendorRes.HasValue)
                        return vendorRes.Value;
                }
            }

            return await ValidateAndInstallInfDirectoryAsync(extractDir, device, hostArchitecture, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
            if (deleteArchiveAfter)
            {
                try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
            }
        }
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)?> TryRunExtractedVendorInstallerAsync(
        string extractDir,
        DriverCandidate candidate,
        CancellationToken cancellationToken)
    {
        // 1. Check AsusSetup.ini for an explicit SilentInstallRun command pointing to a signed .exe
        var asusIni = Directory.EnumerateFiles(extractDir, "AsusSetup.ini", SearchOption.AllDirectories).FirstOrDefault();
        if (asusIni is not null)
        {
            try
            {
                var iniDir = Path.GetDirectoryName(asusIni)!;
                foreach (var line in await File.ReadAllLinesAsync(asusIni, cancellationToken).ConfigureAwait(false))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith(";") || !trimmed.StartsWith("SilentInstallRun", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var eqIdx = trimmed.IndexOf('=');
                    if (eqIdx < 0) continue;

                    var cmdLine = trimmed[(eqIdx + 1)..].Trim();
                    if (string.IsNullOrWhiteSpace(cmdLine)) continue;

                    var parts = cmdLine.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    var targetExeName = parts[0].Trim('"');
                    if (!targetExeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var targetExePath = Path.Combine(iniDir, targetExeName);
                    if (!File.Exists(targetExePath) || !HasValidAuthenticodeCertificate(targetExePath))
                        continue;

                    var rawArgs = parts.Length > 1 ? parts[1] : (candidate.SilentInstallArgs ?? "/quiet /norestart");
                    var argTokens = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    _logger?.Info("Installer", $"Ejecutando instalador OEM (AsusSetup.ini): {targetExePath} {rawArgs}");
                    var run = await ProcessRunner.RunAsync(
                        targetExePath,
                        argTokens,
                        workingDirectory: iniDir,
                        timeout: TimeSpan.FromMinutes(15),
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    var reboot = run.ExitCode == 3010;
                    var ok = run.ExitCode == 0 || run.ExitCode == 3010;
                    return (ok, reboot, run.ExitCode, ok
                        ? (reboot ? "Instalador oficial completado (requiere reiniciar)." : "Instalador oficial completado correctamente.")
                        : $"El instalador oficial finalizó con código {run.ExitCode}.");
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("Installer", $"Error leyendo AsusSetup.ini: {ex.Message}");
            }
        }

        // 2. Fallback: locate signed Setup*.exe / *Setup*.exe / Install*.exe (prefer inner Setup.exe over AsusSetup.exe wrapper)
        var signedExes = Directory.EnumerateFiles(extractDir, "*.exe", SearchOption.AllDirectories)
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return (name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("install", StringComparison.OrdinalIgnoreCase)) &&
                       !name.Contains("uninstall", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(f => string.Equals(Path.GetFileName(f), "AsusSetup.exe", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(f => f.Length)
            .ToList();

        foreach (var exe in signedExes)
        {
            if (!HasValidAuthenticodeCertificate(exe))
                continue;

            var rawArgs = candidate.SilentInstallArgs ?? "/quiet /norestart";
            var argTokens = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _logger?.Info("Installer", $"Ejecutando instalador oficial firmado: {exe} {rawArgs}");
            var run = await ProcessRunner.RunAsync(
                exe,
                argTokens,
                workingDirectory: Path.GetDirectoryName(exe),
                timeout: TimeSpan.FromMinutes(15),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var reboot = run.ExitCode == 3010;
            var ok = run.ExitCode == 0 || run.ExitCode == 3010;
            return (ok, reboot, run.ExitCode, ok
                ? (reboot ? "Instalador oficial completado (requiere reiniciar)." : "Instalador oficial completado correctamente.")
                : $"El instalador oficial finalizó con código {run.ExitCode}.");
        }

        return null;
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> SaveManualBiosArchiveAsync(
        string archivePath,
        DriverCandidate candidate,
        bool deleteSourceAfter,
        CancellationToken cancellationToken)
    {
        var versionFolder = SanitizeFolderToken(candidate.VersionDisplay);
        var biosDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "ControlYourDrivers-BIOS",
            versionFolder);
        Directory.CreateDirectory(biosDir);

        var fileName = Path.GetFileName(archivePath);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = $"BIOS-{versionFolder}.zip";

        var destArchivePath = Path.Combine(biosDir, fileName);
        if (!string.Equals(Path.GetFullPath(archivePath), Path.GetFullPath(destArchivePath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(archivePath, destArchivePath, overwrite: true);
        }

        if (destArchivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var tempExtract = Path.Combine(_store.TempDownloadsDirectory, $"bios-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempExtract);
            try
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(destArchivePath, tempExtract, overwriteFiles: true), cancellationToken)
                    .ConfigureAwait(false);

                string[] biosExts = [".cap", ".rom", ".bin", ".bio"];
                foreach (var f in Directory.EnumerateFiles(tempExtract, "*", SearchOption.AllDirectories))
                {
                    var fExt = Path.GetExtension(f).ToLowerInvariant();
                    if (biosExts.Contains(fExt))
                    {
                        var outFile = Path.Combine(biosDir, Path.GetFileName(f));
                        File.Copy(f, outFile, overwrite: true);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("Installer", $"No se pudo extraer contenido de BIOS ZIP: {ex.Message}");
            }
            finally
            {
                try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch { }
            }
        }

        if (deleteSourceAfter &&
            !string.Equals(Path.GetFullPath(archivePath), Path.GetFullPath(destArchivePath), StringComparison.OrdinalIgnoreCase))
        {
            try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
        }

        return (true, false, 0,
            $"Archivo oficial de BIOS ({candidate.VersionDisplay}) descargado y verificado en: {biosDir}. Aplícalo desde UEFI EZ Flash / BIOS FlashBack.");
    }

    private static string SanitizeFolderToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "—")
            return "latest";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private sealed class CallbackProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private const int CertQueryObjectFile = 0x00000001;
    private const int CertQueryContentFlagCert = 1 << 1;
    private const int CertQueryContentFlagPkcs7Signed = 1 << 8;
    private const int CertQueryContentFlagPkcs7SignedEmbed = 1 << 10;
    private const int CertQueryContentFlagAllSignatures =
        CertQueryContentFlagCert | CertQueryContentFlagPkcs7Signed | CertQueryContentFlagPkcs7SignedEmbed;
    private const int CertQueryFormatFlagAll = (1 << 1) | (1 << 2) | (1 << 3);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptQueryObject(
        int dwObjectType,
        [MarshalAs(UnmanagedType.LPWStr)] string pvObject,
        int dwExpectedContentTypeFlags,
        int dwExpectedFormatTypeFlags,
        int dwFlags,
        out int pdwMsgAndCertEncodingType,
        out int pdwContentType,
        out int pdwFormatType,
        out IntPtr phCertStore,
        out IntPtr phMsg,
        out IntPtr ppvContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern IntPtr CertEnumCertificatesInStore(IntPtr hCertStore, IntPtr pPrevCertContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertFreeCertificateContext(IntPtr pCertContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCloseStore(IntPtr hCertStore, int dwFlags);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptMsgClose(IntPtr hCryptMsg);

    internal static bool HasValidAuthenticodeCertificate(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        IntPtr certStore = IntPtr.Zero;
        IntPtr cryptMsg = IntPtr.Zero;
        IntPtr context = IntPtr.Zero;
        try
        {
            var ok = CryptQueryObject(
                CertQueryObjectFile,
                filePath,
                CertQueryContentFlagAllSignatures,
                CertQueryFormatFlagAll,
                0,
                out _,
                out _,
                out _,
                out certStore,
                out cryptMsg,
                out context);

            if (!ok)
                return false;

            if (context != IntPtr.Zero)
            {
                using var directCert = new X509Certificate2(context);
                return !string.IsNullOrWhiteSpace(directCert.Subject);
            }

            if (certStore != IntPtr.Zero)
            {
                var certContext = CertEnumCertificatesInStore(certStore, IntPtr.Zero);
                if (certContext != IntPtr.Zero)
                {
                    try
                    {
                        using var signerCert = new X509Certificate2(certContext);
                        return !string.IsNullOrWhiteSpace(signerCert.Subject);
                    }
                    finally
                    {
                        CertFreeCertificateContext(certContext);
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (context != IntPtr.Zero)
                CertFreeCertificateContext(context);
            if (cryptMsg != IntPtr.Zero)
                CryptMsgClose(cryptMsg);
            if (certStore != IntPtr.Zero)
                CertCloseStore(certStore, 0);
        }
    }

    internal static (IReadOnlyList<string> InfPaths, string? PrimaryMatchedInf, string? MatchedDeviceHardwareId) FindMatchingInfsForDevice(
        string directory,
        HardwareDevice device,
        Architecture hostArchitecture)
    {
        var allInfs = Directory.EnumerateFiles(directory, "*.inf", SearchOption.AllDirectories).ToList();
        var compatibleInfs = allInfs
            .Where(inf => InfParserAndValidator.ValidateFileForArchitecture(inf, hostArchitecture).IsCompatible)
            .ToList();

        if (compatibleInfs.Count == 0)
            return ([], null, null);

        var standardInfs = compatibleInfs
            .Where(inf =>
            {
                var fileName = Path.GetFileName(inf);
                return !inf.Contains("Special Config", StringComparison.OrdinalIgnoreCase) &&
                       !fileName.Contains("Disable", StringComparison.OrdinalIgnoreCase) &&
                       !fileName.Contains("Uninstall", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        var searchPool = standardInfs.Count > 0 ? standardInfs : compatibleInfs;

        // Match exact device.HardwareIds (ordered most specific first) against INF content
        var matchedHwPairs = new List<(string InfPath, string RawHwId, int PriorityIndex)>();
        foreach (var inf in searchPool)
        {
            string text;
            try { text = File.ReadAllText(inf); } catch { continue; }

            for (var i = 0; i < device.HardwareIds.Count; i++)
            {
                var rawHwId = device.HardwareIds[i];
                var normHwId = HardwareIdNormalizer.Normalize(rawHwId);
                if (string.IsNullOrWhiteSpace(normHwId)) continue;

                if (text.Contains(rawHwId, StringComparison.OrdinalIgnoreCase) ||
                    text.Contains(normHwId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedHwPairs.Add((inf, rawHwId, i));
                    break;
                }
            }
        }

        if (matchedHwPairs.Count > 0)
        {
            var ordered = matchedHwPairs.OrderBy(p => p.PriorityIndex).ToList();
            return (
                ordered.Select(p => p.InfPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                ordered[0].InfPath,
                ordered[0].RawHwId);
        }

        // For missing-driver/problem devices only, filter by CompatibleIds without enabling ForceBind
        if (device.HasProblemOrMissingDriver && device.CompatibleIds.Count > 0)
        {
            var compatMatches = new List<string>();
            foreach (var inf in searchPool)
            {
                string text;
                try { text = File.ReadAllText(inf); } catch { continue; }
                if (device.CompatibleIds.Any(cid =>
                    !string.IsNullOrWhiteSpace(cid) &&
                    (text.Contains(cid, StringComparison.OrdinalIgnoreCase) ||
                     text.Contains(HardwareIdNormalizer.Normalize(cid), StringComparison.OrdinalIgnoreCase))))
                {
                    compatMatches.Add(inf);
                }
            }

            if (compatMatches.Count > 0)
                return (compatMatches, compatMatches[0], null);
        }

        return (searchPool, null, null);
    }

    private static string? FindBestMatchedDeviceHardwareId(string infPath, HardwareDevice device)
    {
        if (!File.Exists(infPath)) return null;
        string text;
        try { text = File.ReadAllText(infPath); } catch { return null; }

        foreach (var rawHwId in device.HardwareIds)
        {
            var normHwId = HardwareIdNormalizer.Normalize(rawHwId);
            if (!string.IsNullOrWhiteSpace(normHwId) &&
                (text.Contains(rawHwId, StringComparison.OrdinalIgnoreCase) ||
                 text.Contains(normHwId, StringComparison.OrdinalIgnoreCase)))
            {
                return rawHwId;
            }
        }
        return null;
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> ValidateAndInstallInfDirectoryAsync(
        string directory,
        HardwareDevice device,
        Architecture hostArchitecture,
        CancellationToken cancellationToken)
    {
        var infFiles = Directory.EnumerateFiles(directory, "*.inf", SearchOption.AllDirectories).ToList();
        if (infFiles.Count == 0)
            return (false, false, -6, "El paquete extraído no contiene ningún archivo .inf.");

        var matchResult = FindMatchingInfsForDevice(directory, device, hostArchitecture);
        if (matchResult.InfPaths.Count == 0)
        {
            var reason = InfParserAndValidator.ValidateFileForArchitecture(infFiles[0], hostArchitecture).Reason;
            _logger?.Warn("ArchGuard", $"Bloqueado paquete incompatible con {hostArchitecture}: {reason}");
            return (false, false, -20, reason);
        }

        string? subdirsPattern = matchResult.InfPaths.Count > 4
            ? Path.Combine(directory, "*.inf")
            : null;

        return await RunPnPUtilAndBindAsync(
            matchResult.InfPaths,
            subdirsPattern,
            device,
            matchResult.PrimaryMatchedInf,
            matchResult.MatchedDeviceHardwareId,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> RunPnPUtilAndBindAsync(
        IReadOnlyList<string> infPaths,
        string? useSubdirsPattern,
        HardwareDevice device,
        string? primaryMatchedInf,
        string? matchedDeviceHardwareId,
        CancellationToken cancellationToken)
    {
        var reboot = false;
        var lastExitCode = 0;
        var lastOutput = string.Empty;
        var anyZeroOrReboot = false;

        if (!string.IsNullOrWhiteSpace(useSubdirsPattern))
        {
            var single = await RunPnPUtilSingleAsync(useSubdirsPattern, subdirs: true, cancellationToken).ConfigureAwait(false);
            lastExitCode = single.ExitCode;
            lastOutput = single.Output;
            if (single.ExitCode == 3010) { reboot = true; anyZeroOrReboot = true; }
            else if (single.ExitCode == 0) { anyZeroOrReboot = true; }
        }
        else
        {
            foreach (var inf in infPaths)
            {
                var single = await RunPnPUtilSingleAsync(inf, subdirs: false, cancellationToken).ConfigureAwait(false);
                lastExitCode = single.ExitCode;
                lastOutput = single.Output;
                if (single.ExitCode == 3010) { reboot = true; anyZeroOrReboot = true; }
                else if (single.ExitCode == 0) { anyZeroOrReboot = true; }
                else if (single.ExitCode != 259)
                {
                    return (false, reboot, single.ExitCode, $"pnputil devolvió código {single.ExitCode}: {single.Output.Trim()}");
                }
            }
        }

        if (anyZeroOrReboot)
        {
            return (true, reboot, reboot ? 3010 : 0,
                reboot ? "Controlador instalado (requiere reiniciar el equipo)." : "Controlador instalado correctamente.");
        }

        // pnputil returned 259 (ERROR_NO_MORE_ITEMS): force-bind verified exact Hardware ID match via newdev.dll
        if (lastExitCode == 259)
        {
            if (!string.IsNullOrWhiteSpace(primaryMatchedInf) && !string.IsNullOrWhiteSpace(matchedDeviceHardwareId))
            {
                var bind = await Task.Run(
                    () => NewDevInterop.ForceBindDriverToHardwareId(matchedDeviceHardwareId, primaryMatchedInf),
                    cancellationToken).ConfigureAwait(false);
                _logger?.Info("Installer",
                    $"ForceBind ({matchedDeviceHardwareId} -> {Path.GetFileName(primaryMatchedInf)}): ok={bind.Succeeded} reboot={bind.RebootRequired} err={bind.ErrorCode}");

                if (bind.Succeeded)
                    return (true, bind.RebootRequired, bind.RebootRequired ? 3010 : 0, bind.Message);
            }

            var liveVer = PnpDeviceEnumerator.TryQueryLiveDriverVersion(device.InstanceId);
            if (!string.IsNullOrWhiteSpace(liveVer) &&
                !string.Equals(liveVer, device.InstalledVersionRaw, StringComparison.OrdinalIgnoreCase))
            {
                return (true, false, 0, $"Controlador actualizado a la versión {liveVer}.");
            }

            return (false, false, 259,
                "El paquete se añadió al almacén pero Windows mantuvo el controlador actual (prioridad OEM/SUBSYS superior; código 259).");
        }

        return (false, reboot, lastExitCode, $"pnputil devolvió código {lastExitCode}: {lastOutput.Trim()}");
    }

    private async Task<(int ExitCode, string Output)> RunPnPUtilSingleAsync(
        string infTarget,
        bool subdirs,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "/add-driver", infTarget };
        if (subdirs) args.Add("/subdirs");
        args.Add("/install");

        var res = await ProcessRunner.RunAsync(
            "pnputil.exe",
            args,
            timeout: TimeSpan.FromMinutes(5),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        _logger?.Info("PnPUtil", $"pnputil /add-driver {infTarget}: exit={res.ExitCode}");
        return (res.ExitCode, res.StandardOutput);
    }
}
