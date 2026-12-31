using CommunityToolkit.Mvvm.ComponentModel;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Providers;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.App.Services;

public sealed partial class AppStateService : ObservableObject
{
    public DiagnosticLogger Logger { get; }
    public SettingsAndHistoryStore Store { get; }
    public PnpDeviceEnumerator Enumerator { get; }
    public WindowsUpdateProvider WindowsUpdateProvider { get; }
    public MicrosoftCatalogProvider MicrosoftCatalogProvider { get; }
    public SdioHeadlessProvider SdioProvider { get; }
    public IntelDsaProvider IntelDsaProvider { get; }
    public NvidiaOfficialProvider NvidiaOfficialProvider { get; }
    public OemCatalogProvider OemCatalogProvider { get; }
    public LocalCustomIndexProvider LocalIndexProvider { get; }
    public DriverUpdateOrchestrator Orchestrator { get; }
    public DriverBackupService BackupService { get; }
    public DriverRollbackService RollbackService { get; }
    public DriverInstallerService InstallerService { get; }
    public DriverStoreCleanerService CleanerService { get; }
    public SoftwareUpdateService SoftwareService { get; }
    public TechnicianSwissKnifeService SwissKnifeService { get; }
    public GitHubReleaseChecker ReleaseChecker { get; }
    public LocalizationService Loc { get; }
    public AccentBackdropService Accent { get; }

    [ObservableProperty] public partial AppSettings Settings { get; set; } = null!;
    [ObservableProperty] public partial ScanSummaryResult? LastScanResult { get; set; }
    [ObservableProperty] public partial SoftwareScanResult? LastSoftwareScan { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool RebootRecommended { get; set; }
    [ObservableProperty] public partial int PendingUpdatesBadgeCount { get; set; }
    [ObservableProperty] public partial int PendingAppUpdatesBadgeCount { get; set; }
    [ObservableProperty] public partial bool IsGlobalOperationActive { get; set; }
    [ObservableProperty] public partial string GlobalOperationMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial double GlobalProgressValue { get; set; }
    [ObservableProperty] public partial bool IsGlobalProgressIndeterminate { get; set; } = true;
    [ObservableProperty] public partial string GlobalProgressPercentText { get; set; } = string.Empty;

    public event EventHandler? ScanCompleted;
    public event EventHandler? SoftwareScanCompleted;
    public event EventHandler? NavigateToDriversRequested;

    public AppStateService()
    {
        Logger = new DiagnosticLogger();
        Store = new SettingsAndHistoryStore();
        Settings = Store.LoadSettings();

        Loc = new LocalizationService { CurrentLanguage = Settings.Language };
        Accent = new AccentBackdropService();

        Enumerator = new PnpDeviceEnumerator(Logger);
        WindowsUpdateProvider = new WindowsUpdateProvider(Logger);
        MicrosoftCatalogProvider = new MicrosoftCatalogProvider(logger: Logger);
        SdioProvider = new SdioHeadlessProvider(Store, logger: Logger);
        IntelDsaProvider = new IntelDsaProvider(logger: Logger);
        NvidiaOfficialProvider = new NvidiaOfficialProvider(logger: Logger);
        OemCatalogProvider = new OemCatalogProvider(Store, logger: Logger);
        LocalIndexProvider = new LocalCustomIndexProvider(logger: Logger);

        var providers = new IDriverIndexProvider[]
        {
            WindowsUpdateProvider,
            MicrosoftCatalogProvider,
            SdioProvider,
            IntelDsaProvider,
            NvidiaOfficialProvider,
            OemCatalogProvider,
            LocalIndexProvider
        };

        Orchestrator = new DriverUpdateOrchestrator(Enumerator, providers, Store, Logger);
        BackupService = new DriverBackupService(Store, Logger);
        RollbackService = new DriverRollbackService(BackupService, Logger, Store);
        InstallerService = new DriverInstallerService(Store, BackupService, MicrosoftCatalogProvider, SdioProvider, logger: Logger);
        CleanerService = new DriverStoreCleanerService(Enumerator, Logger);
        SoftwareService = new SoftwareUpdateService(Logger);
        SwissKnifeService = new TechnicianSwissKnifeService(Store, Logger);
        ReleaseChecker = new GitHubReleaseChecker();
    }

    public void SaveSettings() => Store.SaveSettings(Settings);

    public void NotifyScanCompleted(ScanSummaryResult result)
    {
        LastScanResult = result;
        PendingUpdatesBadgeCount = result.UpdatesAvailableCount +
            result.Devices.Count(d => d.State == DriverUpdateState.MissingOrProblem && d.BestCandidate is not null);
        ScanCompleted?.Invoke(this, EventArgs.Empty);
    }

    public Task<(bool Succeeded, int IndexCount, string Message)> EnsureFirstRunSdioBootstrapAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        if (!Settings.EnableSdioProvider ||
            !Settings.AutoDownloadSdioIndexesOnStartup ||
            SdioProvider.HasReadyIndexes(Settings))
        {
            var count = SdioProvider.GetCachedIndexCount(Settings);
            return Task.FromResult((true, count, count > 0 ? $"Índices SDIO listos ({count} paquetes)." : string.Empty));
        }

        return SdioProvider.EnsureEngineAndIndexesAsync(Settings, progress, cancellationToken, operationProgress);
    }

    public void ApplyInstallReport(BatchInstallReport report)
    {
        if (LastScanResult is null) return;

        foreach (var entry in report.Entries.Where(e => e.Succeeded))
        {
            var dev = LastScanResult.Devices.FirstOrDefault(d =>
                string.Equals(d.InstanceId, entry.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
            if (dev is null) continue;

            var installedDate = dev.BestCandidate?.DriverDate ?? DateOnly.FromDateTime(DateTime.Now);
            if (dev.BestCandidate?.IsManualBiosArchive != true)
            {
                dev.InstalledVersionRaw = entry.NewVersion;
                dev.InstalledVersion = ControlYourDrivers.Core.Matching.DriverVersionComparer.ParseVersion(entry.NewVersion);
                dev.InstalledDate = installedDate;
            }

            dev.AllCandidates.Clear();
            dev.BestCandidate = null;
            dev.IsSelectedForUpdate = false;
            dev.State = DriverUpdateState.UpToDate;
        }

        PendingUpdatesBadgeCount = LastScanResult.UpdatesAvailableCount +
            LastScanResult.Devices.Count(d => d.State == DriverUpdateState.MissingOrProblem && d.BestCandidate is not null);
        ScanCompleted?.Invoke(this, EventArgs.Empty);
    }

    public void NotifySoftwareScanCompleted(SoftwareScanResult result)
    {
        LastSoftwareScan = result;
        PendingAppUpdatesBadgeCount = result.TotalUpdatesCount;
        SoftwareScanCompleted?.Invoke(this, EventArgs.Empty);
    }

    public void RequestNavigateToDrivers() => NavigateToDriversRequested?.Invoke(this, EventArgs.Empty);

    public void BeginGlobalOperation(string message, bool indeterminate = true)
    {
        GlobalOperationMessage = message;
        IsGlobalProgressIndeterminate = indeterminate;
        GlobalProgressValue = 0;
        GlobalProgressPercentText = indeterminate ? string.Empty : "0%";
        IsGlobalOperationActive = true;
    }

    public void ReportGlobalProgress(OperationProgress progress)
    {
        GlobalOperationMessage = progress.Message;
        IsGlobalProgressIndeterminate = progress.IsIndeterminate;
        GlobalProgressValue = progress.Percent ?? 0;
        GlobalProgressPercentText = progress.PercentText;
        if (!IsGlobalOperationActive)
            IsGlobalOperationActive = true;
    }

    public void EndGlobalOperation()
    {
        IsGlobalOperationActive = false;
        GlobalProgressPercentText = string.Empty;
    }
}
