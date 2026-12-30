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
    public GitHubReleaseChecker ReleaseChecker { get; }
    public LocalizationService Loc { get; }
    public AccentBackdropService Accent { get; }

    [ObservableProperty] private AppSettings _settings;
    [ObservableProperty] private ScanSummaryResult? _lastScanResult;
    [ObservableProperty] private SoftwareScanResult? _lastSoftwareScan;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _rebootRecommended;
    [ObservableProperty] private int _pendingUpdatesBadgeCount;
    [ObservableProperty] private int _pendingAppUpdatesBadgeCount;

    public event EventHandler? ScanCompleted;
    public event EventHandler? SoftwareScanCompleted;
    public event EventHandler? NavigateToDriversRequested;

    public AppStateService()
    {
        Logger = new DiagnosticLogger();
        Store = new SettingsAndHistoryStore();
        _settings = Store.LoadSettings();

        Loc = new LocalizationService { CurrentLanguage = _settings.Language };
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
        RollbackService = new DriverRollbackService(BackupService, Logger);
        InstallerService = new DriverInstallerService(Store, BackupService, MicrosoftCatalogProvider, SdioProvider, logger: Logger);
        CleanerService = new DriverStoreCleanerService(Enumerator, Logger);
        SoftwareService = new SoftwareUpdateService(Logger);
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
        CancellationToken cancellationToken = default)
    {
        if (!Settings.EnableSdioProvider ||
            !Settings.AutoDownloadSdioIndexesOnStartup ||
            SdioProvider.HasReadyIndexes(Settings))
        {
            var count = SdioProvider.GetCachedIndexCount(Settings);
            return Task.FromResult((true, count, count > 0 ? $"Índices SDIO listos ({count} paquetes)." : string.Empty));
        }

        return SdioProvider.EnsureEngineAndIndexesAsync(Settings, progress, cancellationToken);
    }

    public void NotifySoftwareScanCompleted(SoftwareScanResult result)
    {
        LastSoftwareScan = result;
        PendingAppUpdatesBadgeCount = result.TotalUpdatesCount;
        SoftwareScanCompleted?.Invoke(this, EventArgs.Empty);
    }

    public void RequestNavigateToDrivers() => NavigateToDriversRequested?.Invoke(this, EventArgs.Empty);
}
