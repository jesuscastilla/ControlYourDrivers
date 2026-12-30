using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Providers;

namespace ControlYourDrivers.Core.Services;

public sealed class ScanSummaryResult
{
    public SystemInfoSummary SystemInfo { get; init; } = new();
    public IReadOnlyList<HardwareDevice> Devices { get; init; } = [];
    public int TotalDevices => Devices.Count;
    public int UpdatesAvailableCount => Devices.Count(d => d.State == DriverUpdateState.UpdateAvailable);
    public int FirmwareUpdatesCount => Devices.Count(d => d.State == DriverUpdateState.FirmwareUpdateAvailable);
    public int MissingOrProblemCount => Devices.Count(d => d.State == DriverUpdateState.MissingOrProblem);
    public int IgnoredCount => Devices.Count(d => d.State == DriverUpdateState.Ignored);
    public TimeSpan Duration { get; init; }
}

public sealed class DriverUpdateOrchestrator
{
    private readonly IPnpDeviceEnumerator _enumerator;
    private readonly IReadOnlyList<IDriverIndexProvider> _providers;
    private readonly SettingsAndHistoryStore _store;
    private readonly DiagnosticLogger? _logger;

    public DriverUpdateOrchestrator(
        IPnpDeviceEnumerator enumerator,
        IEnumerable<IDriverIndexProvider> providers,
        SettingsAndHistoryStore store,
        DiagnosticLogger? logger = null)
    {
        _enumerator = enumerator;
        _providers = providers.ToList();
        _store = store;
        _logger = logger;
    }

    public async Task<ScanSummaryResult> ScanSystemAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        status?.Report("Analizando hardware y dispositivos Plug-and-Play...");
        var sysInfoTask = _enumerator.GetSystemInfoAsync(cancellationToken);
        var devicesTask = _enumerator.EnumerateDevicesAsync(cancellationToken);
        await Task.WhenAll(sysInfoTask, devicesTask).ConfigureAwait(false);

        var sysInfo = sysInfoTask.Result;
        var devices = devicesTask.Result.ToList();
        var ignoredRules = _store.LoadIgnoredRules();

        status?.Report($"Consultando {_providers.Count} motores de índices en paralelo ({sysInfo.ArchitectureDisplay})...");

        var providerTasks = _providers.Select(async provider =>
        {
            try
            {
                return await provider.SearchUpdatesAsync(devices, sysInfo, settings, status, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Error("Orchestrator", $"Fallo en proveedor {provider.DisplayName}", ex);
                return Array.Empty<DriverCandidateMatch>();
            }
        });

        var allProviderMatches = await Task.WhenAll(providerTasks).ConfigureAwait(false);
        var byDevice = allProviderMatches
            .SelectMany(m => m)
            .GroupBy(m => m.DeviceInstanceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Candidate).ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var dev in devices)
        {
            DeviceSpecialClassifier.Classify(dev);

            if (IsDeviceIgnored(dev, ignoredRules))
            {
                dev.State = DriverUpdateState.Ignored;
                dev.IsSelectedForUpdate = false;
                continue;
            }

            if (byDevice.TryGetValue(dev.InstanceId, out var rawCandidates))
            {
                var eligible = rawCandidates
                    .Where(c => c.HasViableDownload)
                    .Where(c => !IsCandidateVersionIgnored(dev, c, ignoredRules))
                    .Where(c => DriverVersionComparer.IsCandidateNewerThanInstalled(dev, c))
                    .ToList();

                eligible.Sort((a, b) => DriverVersionComparer.CompareCandidates(b, a));
                dev.AllCandidates = eligible;
                dev.BestCandidate = eligible.FirstOrDefault();
            }

            if (dev.BestCandidate is not null)
            {
                if (dev.IsFirmwareCapsule)
                {
                    dev.State = DriverUpdateState.FirmwareUpdateAvailable;
                    // CRITICAL SAFETY RULE: Never auto-check BIOS/UEFI firmware capsules
                    dev.IsSelectedForUpdate = false;
                }
                else
                {
                    dev.State = dev.HasProblemOrMissingDriver
                        ? DriverUpdateState.MissingOrProblem
                        : DriverUpdateState.UpdateAvailable;
                    dev.IsSelectedForUpdate = true;
                }
            }
            else if (dev.HasProblemOrMissingDriver)
            {
                dev.State = DriverUpdateState.MissingOrProblem;
                dev.IsSelectedForUpdate = false;
            }
            else
            {
                dev.State = DriverUpdateState.UpToDate;
                dev.IsSelectedForUpdate = false;
            }
        }

        var ordered = devices
            .OrderBy(d => d.State switch
            {
                DriverUpdateState.MissingOrProblem when d.BestCandidate is not null => 0,
                DriverUpdateState.UpdateAvailable => 1,
                DriverUpdateState.MissingOrProblem => 2,
                DriverUpdateState.FirmwareUpdateAvailable => 3,
                DriverUpdateState.Ignored => 4,
                _ => 5
            })
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        sw.Stop();
        var summary = new ScanSummaryResult
        {
            SystemInfo = sysInfo,
            Devices = ordered,
            Duration = sw.Elapsed
        };

        status?.Report($"Escaneo completado en {sw.Elapsed.TotalSeconds:0.1} s — {summary.UpdatesAvailableCount} actualizaciones listas.");
        return summary;
    }

    private static bool IsDeviceIgnored(HardwareDevice device, IReadOnlyList<IgnoredDriverRule> rules) =>
        rules.Any(r => r.IgnoreEntireDevice &&
            (string.Equals(r.DeviceInstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase) ||
             (!string.IsNullOrEmpty(r.HardwareId) && device.HardwareIds.Any(h => string.Equals(h, r.HardwareId, StringComparison.OrdinalIgnoreCase)))));

    private static bool IsCandidateVersionIgnored(HardwareDevice device, DriverCandidate candidate, IReadOnlyList<IgnoredDriverRule> rules) =>
        rules.Any(r => !r.IgnoreEntireDevice &&
            string.Equals(r.DeviceInstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.IgnoredVersion, candidate.VersionDisplay, StringComparison.OrdinalIgnoreCase));
}
