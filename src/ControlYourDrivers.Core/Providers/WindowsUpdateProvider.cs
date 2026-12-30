using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.Core.Providers;

public sealed partial class WindowsUpdateProvider : IDriverIndexProvider
{
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.WindowsUpdate;
    public string DisplayName => "Windows Update (WUA)";

    [GeneratedRegex(@"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b")]
    private static partial Regex VersionInTitleRegex();

    public WindowsUpdateProvider(DiagnosticLogger? logger = null)
    {
        _logger = logger;
    }

    public Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DriverCandidateMatch>>(() =>
        {
            var matches = new List<DriverCandidateMatch>();
            if (!settings.EnableWindowsUpdateProvider)
                return matches;

            status?.Report("Consultando Windows Update (controladores automáticos y opcionales)...");

            try
            {
                var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType is null)
                {
                    _logger?.Warn("WUA", "Microsoft.Update.Session COM no está disponible.");
                    return matches;
                }

                dynamic session = Activator.CreateInstance(sessionType)
                    ?? throw new InvalidOperationException("No se pudo instanciar Microsoft.Update.Session.");
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.Online = true;

                // Search for all uninstalled driver updates (includes optional drivers)
                dynamic result = searcher.Search("IsInstalled=0 and Type='Driver'");
                int count = result.Updates.Count;
                _logger?.Info("WUA", $"Windows Update devolvió {count} controladores pendientes.");

                for (var i = 0; i < count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    dynamic update = result.Updates.Item(i);

                    string title = SafeString(() => update.Title);
                    string driverHwId = SafeString(() => update.DriverHardwareID);
                    string driverProvider = SafeString(() => update.DriverProvider);
                    string updateId = SafeString(() => update.Identity.UpdateID);
                    long maxSize = SafeLong(() => update.MaxDownloadSize);
                    DateOnly? verDate = SafeDate(() => update.DriverVerDate);

                    var versionMatch = VersionInTitleRegex().Match(title);
                    var versionRaw = versionMatch.Success ? versionMatch.Groups[1].Value : string.Empty;
                    var parsedVer = DriverVersionComparer.ParseVersion(versionRaw);

                    // Match update against local devices
                    foreach (var dev in devices)
                    {
                        var matched = false;
                        var isExact = false;

                        if (!string.IsNullOrWhiteSpace(driverHwId))
                        {
                            matched = HardwareIdNormalizer.HardwareIdsMatch(
                                driverHwId, dev.HardwareIds, dev.CompatibleIds, out isExact);
                        }

                        if (!matched) continue;

                        matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                        {
                            Source = DriverSourceKind.WindowsUpdate,
                            Title = title,
                            ProviderName = driverProvider,
                            VersionRaw = versionRaw,
                            ParsedVersion = parsedVer,
                            DriverDate = verDate,
                            MatchedHardwareId = driverHwId,
                            IsExactHardwareIdMatch = isExact,
                            IsWhqlSigned = true,
                            UpdateIdentityId = updateId,
                            EstimatedSizeBytes = maxSize > 0 ? maxSize : null,
                            TargetArchitectures = [systemInfo.OSArchitecture]
                        }));
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Error("WUA", "Error consultando Windows Update", ex);
                status?.Report($"Aviso WUA: {ex.Message}");
            }

            return matches;
        }, cancellationToken);
    }

    public static (bool Succeeded, bool RebootRequired, int ResultCode, string Message) InstallByUpdateId(
        string updateIdentityId,
        DiagnosticLogger? logger = null)
    {
        try
        {
            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (sessionType is null)
                return (false, false, -1, "COM Microsoft.Update.Session no disponible.");

            dynamic session = Activator.CreateInstance(sessionType)!;
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic searchResult = searcher.Search("IsInstalled=0 and Type='Driver'");

            dynamic? targetUpdate = null;
            int count = searchResult.Updates.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic item = searchResult.Updates.Item(i);
                if (string.Equals(SafeString(() => item.Identity.UpdateID), updateIdentityId, StringComparison.OrdinalIgnoreCase))
                {
                    targetUpdate = item;
                    break;
                }
            }

            if (targetUpdate is null)
                return (false, false, -2, $"No se encontró el paquete WUA {updateIdentityId}.");

            if (!targetUpdate.EulaAccepted)
                targetUpdate.AcceptEula();

            var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!;
            dynamic updatesToProcess = Activator.CreateInstance(collType)!;
            updatesToProcess.Add(targetUpdate);

            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = updatesToProcess;
            dynamic dlResult = downloader.Download();

            int dlCode = dlResult.ResultCode;
            if (dlCode != 2 && dlCode != 3) // 2 = Succeeded, 3 = SucceededWithErrors
                return (false, false, dlCode, $"Error al descargar desde Windows Update (código {dlCode}).");

            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = updatesToProcess;
            dynamic instResult = installer.Install();

            int resCode = instResult.ResultCode;
            bool reboot = instResult.RebootRequired;
            bool ok = resCode == 2;

            logger?.Info("WUA", $"Instalación WUA {updateIdentityId}: código={resCode}, reinicio={reboot}");
            return (ok, reboot, resCode, ok
                ? (reboot ? "Instalado vía Windows Update (requiere reinicio)." : "Instalado correctamente vía Windows Update.")
                : $"Windows Update devolvió el código {resCode}.");
        }
        catch (Exception ex)
        {
            logger?.Error("WUA", $"Excepción instalando WUA {updateIdentityId}", ex);
            return (false, false, ex.HResult, ex.Message);
        }
    }

    private static string SafeString(Func<object?> getter)
    {
        try { return getter()?.ToString()?.Trim() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static long SafeLong(Func<object?> getter)
    {
        try { return Convert.ToInt64(getter()); }
        catch { return 0; }
    }

    private static DateOnly? SafeDate(Func<object?> getter)
    {
        try
        {
            var val = getter();
            if (val is DateTime dt) return DateOnly.FromDateTime(dt);
            return DriverVersionComparer.ParseDriverDate(val?.ToString());
        }
        catch { return null; }
    }
}
