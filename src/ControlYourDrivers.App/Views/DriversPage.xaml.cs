using System.Diagnostics;
using ControlYourDrivers.App.ViewModels;
using ControlYourDrivers.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;

namespace ControlYourDrivers.App.Views;

public sealed partial class DriversPage : Page
{
    private List<DeviceItemViewModel> _allItems = [];
    private DeviceItemViewModel? _selectedItem;
    private string _activeFilter = "updates";
    private bool _suppressCombo;
    private CancellationTokenSource? _opCts;
    private bool _isOpBusy;

    public DriversPage()
    {
        InitializeComponent();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        App.State.ScanCompleted += (_, _) => DispatcherQueue.TryEnqueue(ReloadFromState);
        Loaded += (_, _) =>
        {
            ApplyLabels();
            ReloadFromState();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        PageTitle.Text = loc["Drivers_Title"];
        SearchBox.PlaceholderText = loc["Drivers_SearchPlaceholder"];
        ChipUpdates.Content = loc["Drivers_FilterUpdates"];
        ChipMissing.Content = loc["Drivers_FilterMissing"];
        ChipFirmware.Content = loc["Drivers_FilterFirmware"];
        ChipAll.Content = loc["Drivers_FilterAll"];
        SelectRecBtn.Content = loc["Drivers_SelectRecommended"];
        ClearSelBtn.Content = loc["Drivers_ClearSelection"];
        CancelDriversOpBtn.Content = loc["Dash_Cancel"];
        RefreshSelectionCount();
        InspectorEmptyText.Text = loc["Drivers_InspectorEmpty"];
        LblCurrent.Text = loc["Drivers_CurrentLabel"];
        LblAvail.Text = loc["Drivers_AvailableLabel"];
        LblAlternatives.Text = loc["Drivers_AlternativesLabel"];
        LblHwIds.Text = loc["Drivers_HardwareIdsLabel"];
        CopyHwIdBtn.Content = loc["Drivers_Copy"];
        UpdateThisBtn.Content = loc["Drivers_UpdateThis"];
        RollbackBtn.Content = loc["Drivers_Rollback"];
        IgnoreVerBtn.Content = loc["Drivers_IgnoreVersion"];
        IgnoreDevBtn.Content = loc["Drivers_IgnoreDevice"];
        FirmwareWarnBar.Title = loc["Drivers_FirmwareWarnTitle"];
        FirmwareWarnBar.Message = loc["Drivers_FirmwareWarnBody"];
        GpuInfoBar.Title = loc["Drivers_GpuInfoTitle"];
        GpuInfoBar.Message = loc["Drivers_GpuInfoBody"];
        OpenGpuSiteBtn.Content = loc["Drivers_OpenVendorSite"];
    }

    private void ReloadFromState()
    {
        var devices = App.State.LastScanResult?.Devices ?? [];
        _allItems = devices.Select(d =>
        {
            var vm = new DeviceItemViewModel(d);
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(DeviceItemViewModel.IsSelected))
                    DispatcherQueue.TryEnqueue(RefreshSelectionCount);
            };
            return vm;
        }).ToList();
        ApplyFilter();
        RefreshSelectionCount();
    }

    private void RefreshSelectionCount()
    {
        var count = _allItems.Count(i => i.IsSelected && i.HasCandidate);
        UpdateSelectedDriversBtn.IsEnabled = !_isOpBusy && count > 0;
        UpdateSelectedDriversBtn.Content = count > 0
            ? $"{App.State.Loc["Drivers_UpdateSelected"]} ({count})"
            : App.State.Loc["Drivers_UpdateSelected"];
        CancelDriversOpBtn.Visibility = _isOpBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyFilter()
    {
        var query = (SearchBox.Text ?? string.Empty).Trim();
        IEnumerable<DeviceItemViewModel> filtered = _activeFilter switch
        {
            "updates" => _allItems.Where(i => i.Device.State == DriverUpdateState.UpdateAvailable ||
                                              (i.Device.State == DriverUpdateState.MissingOrProblem && i.HasCandidate)),
            "missing" => _allItems.Where(i => i.Device.State == DriverUpdateState.MissingOrProblem),
            "firmware" => _allItems.Where(i => i.Device.State == DriverUpdateState.FirmwareUpdateAvailable && i.HasCandidate),
            _ => _allItems
        };

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(i =>
                i.FriendlyName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Manufacturer.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.DeviceClass.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Device.HardwareIds.Any(h => h.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        var filteredList = filtered.ToList();
        DevicesList.ItemsSource = filteredList;

        if (filteredList.Count == 0 && App.State.LastScanResult is not null && string.IsNullOrEmpty(query))
        {
            var loc = App.State.Loc;
            if (_activeFilter == "firmware")
            {
                var sysInfo = App.State.LastScanResult.SystemInfo;
                var boardLabel = !string.IsNullOrWhiteSpace(sysInfo.SmBiosVersion)
                    ? $"{sysInfo.EffectiveModel} — BIOS {sysInfo.SmBiosVersion}"
                    : sysInfo.EffectiveModel;
                ListEmptyBar.Severity = InfoBarSeverity.Success;
                ListEmptyBar.Title = loc["Drivers_EmptyFirmwareTitle"];
                ListEmptyBar.Message = string.Format(loc["Drivers_EmptyFirmwareBody"], boardLabel);
                ListEmptyBar.IsOpen = true;
            }
            else if (_activeFilter == "updates")
            {
                ListEmptyBar.Severity = InfoBarSeverity.Success;
                ListEmptyBar.Title = loc["Drivers_EmptyUpdatesTitle"];
                ListEmptyBar.Message = loc["Drivers_EmptyUpdatesBody"];
                ListEmptyBar.IsOpen = true;
            }
            else
            {
                ListEmptyBar.IsOpen = false;
            }
        }
        else
        {
            ListEmptyBar.IsOpen = false;
        }
    }

    private void FilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;
        ChipUpdates.IsChecked = clicked == ChipUpdates;
        ChipMissing.IsChecked = clicked == ChipMissing;
        ChipFirmware.IsChecked = clicked == ChipFirmware;
        ChipAll.IsChecked = clicked == ChipAll;

        _activeFilter = clicked == ChipUpdates ? "updates"
            : clicked == ChipMissing ? "missing"
            : clicked == ChipFirmware ? "firmware"
            : "all";
        ApplyFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void SelectRecBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allItems)
        {
            item.IsSelected = item.HasCandidate && !item.IsFirmware && item.Device.State != DriverUpdateState.Ignored;
        }
        RefreshSelectionCount();
    }

    private void ClearSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allItems) item.IsSelected = false;
        RefreshSelectionCount();
    }

    private async void UpdateSelectedDriversBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpBusy) return;
        var selected = _allItems
            .Where(i => i.IsSelected && i.HasCandidate && i.Device.BestCandidate is not null)
            .Select(i => i.Device)
            .ToList();
        if (selected.Count == 0) return;

        _isOpBusy = true;
        _opCts = new CancellationTokenSource();
        UpdateThisBtn.IsEnabled = false;
        RefreshSelectionCount();
        App.State.BeginGlobalOperation($"Preparando instalación de {selected.Count} controladores...", indeterminate: false);

        var opProgress = new Progress<OperationProgress>(p => DispatcherQueue.TryEnqueue(() =>
        {
            App.State.ReportGlobalProgress(p);
            PageFeedbackBar.Message = string.IsNullOrEmpty(p.PercentText) ? p.Message : $"{p.Message} ({p.PercentText})";
            PageFeedbackBar.Severity = InfoBarSeverity.Informational;
            PageFeedbackBar.IsOpen = true;
        }));

        try
        {
            var report = await App.State.InstallerService.InstallSelectedAsync(
                selected,
                App.State.Settings,
                null,
                _opCts.Token,
                opProgress);

            if (report.RebootRequired) App.State.RebootRecommended = true;
            if (report.SucceededCount > 0)
                App.State.ApplyInstallReport(report);

            var failedMsgs = report.Entries
                .Where(en => !en.Succeeded)
                .Select(en => $"{en.DeviceName}: {en.Message}")
                .Take(2)
                .ToList();

            var summary = $"Completado: {report.SucceededCount} instalados, {report.FailedCount} errores.";
            if (failedMsgs.Count > 0)
                summary += " " + string.Join(" | ", failedMsgs);

            PageFeedbackBar.Message = summary;
            PageFeedbackBar.Severity = report.FailedCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            PageFeedbackBar.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            PageFeedbackBar.Message = "Instalación cancelada por el usuario.";
            PageFeedbackBar.Severity = InfoBarSeverity.Warning;
            PageFeedbackBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            PageFeedbackBar.Message = $"Error instalando controladores: {ex.Message}";
            PageFeedbackBar.Severity = InfoBarSeverity.Error;
            PageFeedbackBar.IsOpen = true;
        }
        finally
        {
            App.State.EndGlobalOperation();
            _isOpBusy = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateThisBtn.IsEnabled = _selectedItem?.HasCandidate == true;
            RefreshSelectionCount();
        }
    }

    private void CancelDriversOpBtn_Click(object sender, RoutedEventArgs e) => _opCts?.Cancel();

    private void DevicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedItem = DevicesList.SelectedItem as DeviceItemViewModel;
        UpdateInspector();
    }

    private void UpdateInspector()
    {
        if (_selectedItem is null)
        {
            InspectorEmptyText.Visibility = Visibility.Visible;
            InspectorBody.Visibility = Visibility.Collapsed;
            return;
        }

        var d = _selectedItem.Device;
        InspectorEmptyText.Visibility = Visibility.Collapsed;
        InspectorBody.Visibility = Visibility.Visible;
        ActionStatusBar.IsOpen = false;

        var loc = App.State.Loc;
        InspName.Text = d.FriendlyName;
        InspMeta.Text = $"{d.DeviceClass}  •  {d.Manufacturer}  •  {d.InfName}" + (d.IsSigned ? "  •  WHQL/Firmado" : string.Empty);

        var biosVer = App.State.LastScanResult?.SystemInfo.SmBiosVersion;
        InspCurrentVer.Text = d.IsFirmwareCapsule && !string.IsNullOrWhiteSpace(biosVer) &&
                              !d.InstalledVersionDisplay.Contains(biosVer, StringComparison.OrdinalIgnoreCase)
            ? $"{d.InstalledVersionDisplay} (BIOS {biosVer})"
            : d.InstalledVersionDisplay;

        InspCurrentDate.Text = d.InstalledDateDisplay;
        InspAvailVer.Text = _selectedItem.CandidateVersionDisplay;
        InspAvailDate.Text = _selectedItem.HasCandidate
            ? $"{_selectedItem.CandidateDateDisplay} ({_selectedItem.CandidateSourceLabel})"
            : "—";

        if (d.IsFirmwareCapsule && _selectedItem.HasCandidate)
        {
            FirmwareWarnBar.Severity = InfoBarSeverity.Warning;
            FirmwareWarnBar.Title = loc["Drivers_FirmwareWarnTitle"];
            FirmwareWarnBar.Message = loc["Drivers_FirmwareWarnBody"];
            FirmwareWarnBar.IsOpen = true;
        }
        else if (d.IsFirmwareCapsule && !_selectedItem.HasCandidate)
        {
            FirmwareWarnBar.Severity = InfoBarSeverity.Success;
            FirmwareWarnBar.Title = loc["Drivers_FirmwareUpToDateTitle"];
            FirmwareWarnBar.Message = loc["Drivers_FirmwareUpToDateBody"];
            FirmwareWarnBar.IsOpen = true;
        }
        else
        {
            FirmwareWarnBar.IsOpen = false;
        }

        GpuInfoBar.IsOpen = d.IsDedicatedGpu && !string.IsNullOrWhiteSpace(d.GpuVendorSupportUrl);
        UpdateThisBtn.IsEnabled = _selectedItem.HasCandidate;
        IgnoreVerBtn.IsEnabled = _selectedItem.HasCandidate;

        _suppressCombo = true;
        if (d.AllCandidates.Count > 1)
        {
            AlternativesPanel.Visibility = Visibility.Visible;
            AlternativesCombo.ItemsSource = d.AllCandidates.Select(c => $"{c.VersionDisplay} — {c.DateDisplay} ({c.SourceBadgeLabel})").ToList();
            AlternativesCombo.SelectedIndex = Math.Max(0, d.AllCandidates.IndexOf(d.BestCandidate!));
        }
        else
        {
            AlternativesPanel.Visibility = Visibility.Collapsed;
        }
        _suppressCombo = false;

        InspHwIds.Text = d.HardwareIds.Count > 0 ? string.Join(Environment.NewLine, d.HardwareIds) : d.InstanceId;
    }

    private void AlternativesCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCombo || _selectedItem is null) return;
        var idx = AlternativesCombo.SelectedIndex;
        if (idx >= 0 && idx < _selectedItem.Device.AllCandidates.Count)
        {
            _selectedItem.SelectedCandidate = _selectedItem.Device.AllCandidates[idx];
            UpdateInspector();
        }
    }

    private void CopyHwIdBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        var dp = new DataPackage();
        dp.SetText(_selectedItem.PrimaryHardwareId);
        Clipboard.SetContent(dp);
        ShowFeedback("Hardware ID copiado al portapapeles.", InfoBarSeverity.Informational);
    }

    private void OpenGpuSiteBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = _selectedItem?.Device.GpuVendorSupportUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private async void UpdateThisBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpBusy || _selectedItem?.Device.BestCandidate is null) return;
        _isOpBusy = true;
        _opCts = new CancellationTokenSource();
        UpdateThisBtn.IsEnabled = false;
        RefreshSelectionCount();
        InspectorProgressPanel.Visibility = Visibility.Visible;
        InspectorProgressBar.IsIndeterminate = false;
        InspectorProgressBar.Value = 0;
        InspectorProgressPct.Text = "0%";
        App.State.BeginGlobalOperation($"Preparando {_selectedItem.FriendlyName}...", indeterminate: false);

        var opProgress = new Progress<OperationProgress>(p => DispatcherQueue.TryEnqueue(() =>
        {
            InspectorProgressBar.IsIndeterminate = p.IsIndeterminate;
            InspectorProgressBar.Value = p.Percent ?? 0;
            InspectorProgressPct.Text = p.PercentText;
            App.State.ReportGlobalProgress(p);
            ShowFeedback(p.Message, InfoBarSeverity.Informational);
        }));

        try
        {
            var report = await App.State.InstallerService.InstallSelectedAsync(
                new[] { _selectedItem.Device },
                App.State.Settings,
                null,
                _opCts.Token,
                opProgress);

            if (report.RebootRequired) App.State.RebootRecommended = true;
            var entry = report.Entries.FirstOrDefault();
            var message = entry?.Message ?? "Proceso finalizado.";
            var severity = entry?.Succeeded == true ? InfoBarSeverity.Success : InfoBarSeverity.Error;

            if (report.SucceededCount > 0)
            {
                App.State.ApplyInstallReport(report);
                PageFeedbackBar.Message = message;
                PageFeedbackBar.Severity = severity;
                PageFeedbackBar.IsOpen = true;
            }
            else
            {
                ShowFeedback(message, severity);
            }
        }
        catch (OperationCanceledException)
        {
            ShowFeedback("Instalación cancelada por el usuario.", InfoBarSeverity.Warning);
        }
        finally
        {
            App.State.EndGlobalOperation();
            _isOpBusy = false;
            _opCts?.Dispose();
            _opCts = null;
            InspectorProgressPanel.Visibility = Visibility.Collapsed;
            UpdateThisBtn.IsEnabled = _selectedItem?.HasCandidate == true;
            RefreshSelectionCount();
        }
    }

    private async void RollbackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        var res = await App.State.RollbackService.RollbackDeviceAsync(_selectedItem.Device);
        if (res.RebootRequired) App.State.RebootRecommended = true;
        ShowFeedback(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private void IgnoreVerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem?.Device.BestCandidate is null) return;
        var rules = App.State.Store.LoadIgnoredRules();
        rules.Add(new IgnoredDriverRule
        {
            DeviceInstanceId = _selectedItem.Device.InstanceId,
            DeviceName = _selectedItem.Device.FriendlyName,
            HardwareId = _selectedItem.PrimaryHardwareId,
            IgnoredVersion = _selectedItem.CandidateVersionDisplay
        });
        App.State.Store.SaveIgnoredRules(rules);
        _selectedItem.Device.State = DriverUpdateState.Ignored;
        _selectedItem.IsSelected = false;
        ApplyFilter();
        ShowFeedback("Versión añadida a la lista de ignorados.", InfoBarSeverity.Informational);
    }

    private void IgnoreDevBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        var rules = App.State.Store.LoadIgnoredRules();
        rules.Add(new IgnoredDriverRule
        {
            DeviceInstanceId = _selectedItem.Device.InstanceId,
            DeviceName = _selectedItem.Device.FriendlyName,
            HardwareId = _selectedItem.PrimaryHardwareId,
            IgnoredVersion = null
        });
        App.State.Store.SaveIgnoredRules(rules);
        _selectedItem.Device.State = DriverUpdateState.Ignored;
        _selectedItem.IsSelected = false;
        ApplyFilter();
        ShowFeedback("Dispositivo ignorado en futuros escaneos.", InfoBarSeverity.Informational);
    }

    private void ShowFeedback(string message, InfoBarSeverity severity)
    {
        ActionStatusBar.Message = message;
        ActionStatusBar.Severity = severity;
        ActionStatusBar.IsOpen = true;
    }
}
