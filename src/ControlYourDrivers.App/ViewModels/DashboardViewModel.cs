using CommunityToolkit.Mvvm.ComponentModel;
using ControlYourDrivers.App.Services;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.App.ViewModels;

public sealed partial class DeviceItemViewModel : ObservableObject
{
    public HardwareDevice Device { get; }

    public DeviceItemViewModel(HardwareDevice device)
    {
        Device = device;
        _isSelected = device.IsSelectedForUpdate;
        _selectedCandidate = device.BestCandidate;
    }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private DriverCandidate? _selectedCandidate;

    partial void OnIsSelectedChanged(bool value) => Device.IsSelectedForUpdate = value;

    partial void OnSelectedCandidateChanged(DriverCandidate? value)
    {
        if (value is not null)
        {
            Device.BestCandidate = value;
            OnPropertyChanged(nameof(CandidateVersionDisplay));
            OnPropertyChanged(nameof(CandidateDateDisplay));
            OnPropertyChanged(nameof(CandidateSourceLabel));
            OnPropertyChanged(nameof(CandidateSizeDisplay));
            OnPropertyChanged(nameof(HasCandidate));
        }
    }

    public string FriendlyName => Device.FriendlyName;
    public string DeviceClass => string.IsNullOrWhiteSpace(Device.DeviceClass) ? "System" : Device.DeviceClass;
    public string Manufacturer => Device.Manufacturer;
    public string InstalledVersionDisplay => Device.InstalledVersionDisplay;
    public string InstalledDateDisplay => Device.InstalledDateDisplay;
    public string PrimaryHardwareId => Device.PrimaryHardwareId;
    public string InfName => string.IsNullOrWhiteSpace(Device.InfName) ? "—" : Device.InfName;
    public bool HasCandidate => SelectedCandidate is not null;
    public string CandidateVersionDisplay => SelectedCandidate?.VersionDisplay ?? "—";
    public string CandidateDateDisplay => SelectedCandidate?.DateDisplay ?? "—";
    public string CandidateSourceLabel => SelectedCandidate?.SourceBadgeLabel ?? string.Empty;
    public string CandidateSizeDisplay => SelectedCandidate?.SizeDisplay ?? "—";
    public bool IsFirmware => Device.IsFirmwareCapsule;
    public bool IsDedicatedGpu => Device.IsDedicatedGpu;
    public bool HasMultipleCandidates => Device.AllCandidates.Count > 1;
    public IReadOnlyList<DriverCandidate> AllCandidates => Device.AllCandidates;
    public string StateBadgeText => Device.State switch
    {
        DriverUpdateState.UpdateAvailable => "Update",
        DriverUpdateState.MissingOrProblem => "Missing / Err",
        DriverUpdateState.FirmwareUpdateAvailable => "UEFI / BIOS",
        DriverUpdateState.Ignored => "Ignored",
        _ => "OK"
    };
}

public sealed partial class DashboardViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private AppStateService State => App.State;

    [ObservableProperty] private string _systemTitle = "Analizando equipo...";
    [ObservableProperty] private string _systemDetails = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isInstalling;
    [ObservableProperty] private int _updatesCount;
    [ObservableProperty] private int _missingCount;
    [ObservableProperty] private int _firmwareCount;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private bool _hasScanResult;
    [ObservableProperty] private bool _rebootRecommended;
    [ObservableProperty] private int _selectedToUpdateCount;

    public bool EnableWindowsUpdate
    {
        get => State.Settings.EnableWindowsUpdateProvider;
        set { State.Settings.EnableWindowsUpdateProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableMicrosoftCatalog
    {
        get => State.Settings.EnableMicrosoftCatalogProvider;
        set { State.Settings.EnableMicrosoftCatalogProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableSdio
    {
        get => State.Settings.EnableSdioProvider;
        set { State.Settings.EnableSdioProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableIntelDsa
    {
        get => State.Settings.EnableIntelDsaProvider;
        set { State.Settings.EnableIntelDsaProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableNvidiaOfficial
    {
        get => State.Settings.EnableNvidiaOfficialProvider;
        set { State.Settings.EnableNvidiaOfficialProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableOemCatalog
    {
        get => State.Settings.EnableOemCatalogProvider;
        set { State.Settings.EnableOemCatalogProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool EnableLocalCustom
    {
        get => State.Settings.EnableLocalAndCustomIndexProvider;
        set { State.Settings.EnableLocalAndCustomIndexProvider = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool CreateRestorePoint
    {
        get => State.Settings.CreateRestorePointBeforeInstall;
        set { State.Settings.CreateRestorePointBeforeInstall = value; State.SaveSettings(); OnPropertyChanged(); }
    }

    public bool IsBusy => IsScanning || IsInstalling;

    private bool _bootstrapStarted;

    public async Task InitializeAsync()
    {
        try
        {
            var info = await State.Enumerator.GetSystemInfoAsync();
            SystemTitle = string.IsNullOrWhiteSpace(info.EffectiveManufacturer)
                ? info.ComputerName
                : $"{info.EffectiveManufacturer} {info.EffectiveModel}".Trim();
            SystemDetails = $"{info.OsName} (Build {info.OsBuild})  •  {info.ArchitectureDisplay}";
            RefreshCounters();

            // First-run automatic SDIO index bootstrap (runs once without blocking UI)
            if (!_bootstrapStarted &&
                State.Settings.EnableSdioProvider &&
                State.Settings.AutoDownloadSdioIndexesOnStartup &&
                !State.SdioProvider.HasReadyIndexes(State.Settings))
            {
                _bootstrapStarted = true;
                _cts = new CancellationTokenSource();
                IsScanning = true;
                OnPropertyChanged(nameof(IsBusy));
                StatusText = "Primera ejecución: descargando índices SDIO (~110 DriverPacks)...";
                try
                {
                    var progress = new Progress<string>(msg => StatusText = msg);
                    var res = await State.EnsureFirstRunSdioBootstrapAsync(progress, _cts.Token);
                    StatusText = res.Message;
                }
                catch (OperationCanceledException)
                {
                    StatusText = "Descarga inicial de índices SDIO cancelada.";
                }
                catch (Exception ex)
                {
                    StatusText = $"Aviso SDIO: {ex.Message}";
                }
                finally
                {
                    IsScanning = false;
                    OnPropertyChanged(nameof(IsBusy));
                    _cts?.Dispose();
                    _cts = null;
                }
            }
        }
        catch (Exception ex)
        {
            SystemTitle = Environment.MachineName;
            SystemDetails = ex.Message;
        }
    }

    public void RefreshCounters()
    {
        var scan = State.LastScanResult;
        if (scan is null) return;
        HasScanResult = true;
        UpdatesCount = scan.UpdatesAvailableCount;
        MissingCount = scan.MissingOrProblemCount;
        FirmwareCount = scan.FirmwareUpdatesCount;
        TotalCount = scan.TotalDevices;
        SelectedToUpdateCount = scan.Devices.Count(d => d.IsSelectedForUpdate && d.BestCandidate is not null);
        RebootRecommended = State.RebootRecommended;
    }

    public async Task ScanAsync()
    {
        if (IsBusy) return;
        _cts = new CancellationTokenSource();
        IsScanning = true;
        OnPropertyChanged(nameof(IsBusy));
        var progress = new Progress<string>(msg => StatusText = msg);

        try
        {
            var result = await State.Orchestrator.ScanSystemAsync(State.Settings, progress, _cts.Token);
            State.NotifyScanCompleted(result);
            RefreshCounters();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Escaneo cancelado por el usuario.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error en escaneo: {ex.Message}";
            State.Logger.Error("Dashboard", "Error en escaneo", ex);
        }
        finally
        {
            IsScanning = false;
            OnPropertyChanged(nameof(IsBusy));
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelOperation() => _cts?.Cancel();

    public async Task UpdateSelectedAsync()
    {
        if (IsBusy || State.LastScanResult is null) return;
        var selected = State.LastScanResult.Devices
            .Where(d => d.IsSelectedForUpdate && d.BestCandidate is not null)
            .ToList();

        if (selected.Count == 0)
        {
            StatusText = "No hay controladores seleccionados para actualizar.";
            return;
        }

        _cts = new CancellationTokenSource();
        IsInstalling = true;
        OnPropertyChanged(nameof(IsBusy));
        var progress = new Progress<string>(msg => StatusText = msg);

        try
        {
            var report = await State.InstallerService.InstallSelectedAsync(selected, State.Settings, progress, _cts.Token);
            if (report.RebootRequired)
            {
                State.RebootRecommended = true;
                RebootRecommended = true;
            }
            StatusText = $"Completado: {report.SucceededCount} instalados, {report.FailedCount} errores." +
                         (State.Settings.CreateRestorePointBeforeInstall && !report.RestorePointCreated ? $" (Aviso RP: {report.RestorePointMessage})" : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Instalación cancelada.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error instalando: {ex.Message}";
        }
        finally
        {
            IsInstalling = false;
            OnPropertyChanged(nameof(IsBusy));
            _cts?.Dispose();
            _cts = null;
        }
    }
}
