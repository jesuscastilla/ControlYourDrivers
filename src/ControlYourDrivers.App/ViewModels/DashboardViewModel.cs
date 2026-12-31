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
        IsSelected = device.IsSelectedForUpdate;
        SelectedCandidate = device.BestCandidate;
    }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial DriverCandidate? SelectedCandidate { get; set; }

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

    [ObservableProperty] public partial string SystemTitle { get; set; } = "Analizando equipo...";
    [ObservableProperty] public partial string SystemDetails { get; set; } = string.Empty;
    [ObservableProperty] public partial string StatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial bool IsInstalling { get; set; }
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial bool IsProgressIndeterminate { get; set; } = true;
    [ObservableProperty] public partial string ProgressPercentText { get; set; } = string.Empty;
    [ObservableProperty] public partial int UpdatesCount { get; set; }
    [ObservableProperty] public partial int MissingCount { get; set; }
    [ObservableProperty] public partial int FirmwareCount { get; set; }
    [ObservableProperty] public partial int TotalCount { get; set; }
    [ObservableProperty] public partial bool HasScanResult { get; set; }
    [ObservableProperty] public partial bool RebootRecommended { get; set; }
    [ObservableProperty] public partial int SelectedToUpdateCount { get; set; }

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

    private IProgress<OperationProgress> CreateOperationProgress() =>
        new Progress<OperationProgress>(p =>
        {
            StatusText = p.Message;
            IsProgressIndeterminate = p.IsIndeterminate;
            ProgressValue = p.Percent ?? 0;
            ProgressPercentText = p.PercentText;
            State.ReportGlobalProgress(p);
        });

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
                IsProgressIndeterminate = true;
                ProgressValue = 0;
                ProgressPercentText = string.Empty;
                OnPropertyChanged(nameof(IsBusy));
                StatusText = "Primera ejecución: descargando índices SDIO (~110 DriverPacks)...";
                State.BeginGlobalOperation(StatusText, indeterminate: true);
                try
                {
                    var opProgress = CreateOperationProgress();
                    var res = await State.EnsureFirstRunSdioBootstrapAsync(null, _cts.Token, opProgress);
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
                    State.EndGlobalOperation();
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
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressPercentText = string.Empty;
        OnPropertyChanged(nameof(IsBusy));
        State.BeginGlobalOperation("Escaneando hardware e índices...", indeterminate: true);
        var opProgress = CreateOperationProgress();

        try
        {
            var result = await State.Orchestrator.ScanSystemAsync(State.Settings, null, _cts.Token, opProgress);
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
            State.EndGlobalOperation();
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
        IsProgressIndeterminate = false;
        ProgressValue = 0;
        ProgressPercentText = "0%";
        OnPropertyChanged(nameof(IsBusy));
        State.BeginGlobalOperation($"Preparando instalación de {selected.Count} controladores...", indeterminate: false);
        var opProgress = CreateOperationProgress();

        try
        {
            var report = await State.InstallerService.InstallSelectedAsync(selected, State.Settings, null, _cts.Token, opProgress);
            if (report.RebootRequired)
            {
                State.RebootRecommended = true;
                RebootRecommended = true;
            }
            State.ApplyInstallReport(report);
            RefreshCounters();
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
            State.EndGlobalOperation();
            IsInstalling = false;
            OnPropertyChanged(nameof(IsBusy));
            _cts?.Dispose();
            _cts = null;
        }
    }
}
