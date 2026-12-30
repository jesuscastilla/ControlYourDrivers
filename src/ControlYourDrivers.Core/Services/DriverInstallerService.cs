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
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _logger = logger;
    }

    public async Task<BatchInstallReport> InstallSelectedAsync(
        IReadOnlyList<HardwareDevice> selectedDevices,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        var report = new BatchInstallReport();
        var targets = selectedDevices.Where(d => d.BestCandidate is not null).ToList();
        if (targets.Count == 0)
            return report;

        if (settings.CreateRestorePointBeforeInstall)
        {
            status?.Report("Creando Punto de Restauración del Sistema...");
            var rp = await Task.Run(() =>
                SystemRestoreInterop.CreateRestorePoint($"ControlYourDrivers ({targets.Count} controladores)"),
                cancellationToken).ConfigureAwait(false);

            report.RestorePointCreated = rp.Succeeded;
            report.RestorePointMessage = rp.Message;
            if (!rp.Succeeded)
                _logger?.Warn("Installer", $"No se creó punto de restauración: {rp.Message}");
        }

        var history = _store.LoadHistory();
        var currentArch = RuntimeInformation.OSArchitecture;

        for (var idx = 0; idx < targets.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dev = targets[idx];
            var candidate = dev.BestCandidate!;

            status?.Report($"[{idx + 1}/{targets.Count}] Preparando {dev.FriendlyName} ({candidate.VersionDisplay})...");

            if (settings.BackupDriversBeforeInstall &&
                !string.IsNullOrWhiteSpace(dev.InfName) &&
                dev.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            {
                await _backupService.BackupDeviceDriverAsync(dev, cancellationToken).ConfigureAwait(false);
            }

            var (ok, reboot, code, msg) = await InstallSingleCandidateAsync(
                dev, candidate, currentArch, settings, status, cancellationToken).ConfigureAwait(false);

            if (ok) report.SucceededCount++;
            else report.FailedCount++;
            if (reboot) report.RebootRequired = true;

            var entry = new UpdateHistoryEntry
            {
                Timestamp = DateTimeOffset.Now,
                DeviceName = dev.FriendlyName,
                DeviceInstanceId = dev.InstanceId,
                PreviousVersion = dev.InstalledVersionDisplay,
                NewVersion = candidate.VersionDisplay,
                Source = candidate.Source,
                Succeeded = ok,
                RebootRequired = reboot,
                ExitCode = code,
                Message = msg
            };

            report.Entries.Add(entry);
            history.Insert(0, entry);
        }

        _store.SaveHistory(history.Take(300).ToList());
        status?.Report($"Instalación finalizada: {report.SucceededCount} correctos, {report.FailedCount} con error.");
        return report;
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> InstallSingleCandidateAsync(
        HardwareDevice device,
        DriverCandidate candidate,
        Architecture hostArchitecture,
        AppSettings settings,
        IProgress<string>? status,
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
                        return await ValidateAndInstallInfDirectoryAsync(
                            Path.GetDirectoryName(candidate.LocalArchiveOrInfPath)!,
                            hostArchitecture,
                            cancellationToken).ConfigureAwait(false);
                    }

                    var sdioExt = await _sdioProvider.DownloadAndExtractPackDriverAsync(
                        candidate, settings, status, cancellationToken).ConfigureAwait(false);

                    if (!sdioExt.Succeeded || string.IsNullOrWhiteSpace(sdioExt.ExtractedDir))
                        return (false, false, -11, sdioExt.Message);

                    try
                    {
                        return await ValidateAndInstallInfDirectoryAsync(
                            sdioExt.ExtractedDir,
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
                            try { if (File.Exists(sdioExt.PackArchivePath)) File.Delete(sdioExt.PackArchivePath); } catch { }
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
                        if (candidate.LocalArchiveOrInfPath.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = InfParserAndValidator.ValidateFileForArchitecture(candidate.LocalArchiveOrInfPath, hostArchitecture);
                            if (!val.IsCompatible)
                                return (false, false, -20, val.Reason);

                            return await RunPnPUtilInstallAsync(candidate.LocalArchiveOrInfPath, subdirs: false, cancellationToken)
                                .ConfigureAwait(false);
                        }

                        return await ExtractValidateAndInstallArchiveAsync(
                            candidate.LocalArchiveOrInfPath,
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
                    using (var resp = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        await using var fs = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None);
                        await resp.Content.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha256))
                    {
                        var actualSha = SdioHeadlessProvider.ComputeSha256(archivePath);
                        if (!string.Equals(actualSha, candidate.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(archivePath); } catch { }
                            return (false, false, -4, "Verificación SHA-256 fallida en el archivo descargado.");
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha1))
                    {
                        var actualSha1 = SdioHeadlessProvider.ComputeSha1(archivePath);
                        if (!string.Equals(actualSha1, candidate.ExpectedSha1.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(archivePath); } catch { }
                            return (false, false, -4, "Verificación SHA-1 fallida en el archivo descargado.");
                        }
                    }

                    return await ExtractValidateAndInstallArchiveAsync(
                        archivePath,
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
                    // Official signed vendor installer fallback (Intel DSA / NVIDIA WHQL / OEM)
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

            return await ValidateAndInstallInfDirectoryAsync(extractDir, hostArchitecture, cancellationToken)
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

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> ValidateAndInstallInfDirectoryAsync(
        string directory,
        Architecture hostArchitecture,
        CancellationToken cancellationToken)
    {
        var infFiles = Directory.EnumerateFiles(directory, "*.inf", SearchOption.AllDirectories).ToList();
        if (infFiles.Count == 0)
            return (false, false, -6, "El paquete extraído no contiene ningún archivo .inf.");

        var compatibleInfs = new List<string>();
        var lastIncompatReason = string.Empty;

        foreach (var inf in infFiles)
        {
            var check = InfParserAndValidator.ValidateFileForArchitecture(inf, hostArchitecture);
            if (check.IsCompatible)
                compatibleInfs.Add(inf);
            else
                lastIncompatReason = check.Reason;
        }

        if (compatibleInfs.Count == 0)
        {
            _logger?.Warn("ArchGuard", $"Bloqueado paquete incompatible con {hostArchitecture}: {lastIncompatReason}");
            return (false, false, -20, lastIncompatReason);
        }

        var pattern = Path.Combine(directory, "*.inf");
        return await RunPnPUtilInstallAsync(pattern, subdirs: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(bool Succeeded, bool RebootRequired, int ExitCode, string Message)> RunPnPUtilInstallAsync(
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

        var reboot = res.ExitCode == 3010;
        var ok = res.ExitCode == 0 || res.ExitCode == 3010 || res.ExitCode == 259;
        _logger?.Info("PnPUtil", $"pnputil /add-driver {infTarget}: exit={res.ExitCode}");

        return (ok, reboot, res.ExitCode, ok
            ? (reboot ? "Controlador instalado (requiere reiniciar el equipo)." : "Controlador instalado correctamente.")
            : $"pnputil devolvió código {res.ExitCode}: {res.StandardOutput.Trim()}");
    }
}
