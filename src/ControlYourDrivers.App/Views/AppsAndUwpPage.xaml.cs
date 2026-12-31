using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using ControlYourDrivers.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ControlYourDrivers.App.Views;

public sealed partial class SoftwareUpdateRowModel : ObservableObject
{
    public SoftwareUpdateItem Item { get; }
    private readonly Action? _selectionChanged;

    public SoftwareUpdateRowModel(SoftwareUpdateItem item, Action selectionChanged)
    {
        Item = item;
        IsSelected = item.IsSelectedForUpdate;
        _selectionChanged = selectionChanged;
    }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        Item.IsSelectedForUpdate = value;
        _selectionChanged?.Invoke();
    }

    public string Name => Item.Name;
    public string PackageId => Item.PackageId;
    public string SourceBadge => Item.SourceBadgeLabel;
    public string SubtitleLine => $"{Item.PackageId}  •  {Item.VersionTransitionDisplay}";
    public string UpdateButtonText => App.State.Loc["Apps_UpdateOne"];

    public string ExtraTag
    {
        get
        {
            if (Item.RequiresExplicitTargeting) return "Explicit";
            if (Item.IsPinned) return "Pinned";
            if (Item.IsUnknownInstalledVersion) return "Unknown ver";
            if (Item.IsHardwareCompanionApp) return "Hardware";
            return string.Empty;
        }
    }

    public Visibility ExtraTagVisibility => string.IsNullOrEmpty(ExtraTag) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class InstalledUwpRowModel
{
    public InstalledUwpAppItem Item { get; }
    public InstalledUwpRowModel(InstalledUwpAppItem item) => Item = item;

    public string DisplayName => Item.DisplayName;
    public string DetailLine => $"{Item.Publisher}  •  {Item.PackageFamilyName}";
    public string VersionAndArch => $"{Item.Version}  ({Item.Architecture})";
    public Visibility CompanionBadgeVisibility => Item.IsHardwareCompanionApp ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class AppsAndUwpPage : Page
{
    private CancellationTokenSource? _cts;
    private List<SoftwareUpdateRowModel> _updateRows = [];
    private List<InstalledUwpRowModel> _uwpRows = [];
    private string _activeFilter = "pending";
    private bool _isBusy;
    private bool _initializing = true;

    public AppsAndUwpPage()
    {
        InitializeComponent();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        Loaded += (_, _) =>
        {
            ApplyLabels();
            ChkIncludeUnknown.IsChecked = App.State.Settings.WingetIncludeUnknown;
            _initializing = false;
            LoadFromState();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        PageTitle.Text = loc["Apps_Title"];
        HeroTitle.Text = loc["Apps_HeroTitle"];
        HeroSubtitle.Text = loc["Apps_HeroSubtitle"];
        ScanBtnLabel.Text = _isBusy ? loc["Apps_Scanning"] : loc["Apps_ScanBtn"];
        CancelBtn.Content = loc["Apps_Cancel"];
        LblTotal.Text = loc["Apps_CardTotal"];
        LblWin32.Text = loc["Apps_CardWin32"];
        LblStore.Text = loc["Apps_CardStore"];
        LblUwp.Text = loc["Apps_CardUwpInstalled"];
        StoreEngineTitle.Text = loc["Apps_StoreNativeTitle"];
        StoreEngineDesc.Text = loc["Apps_StoreNativeDesc"];
        StoreScanBtn.Content = loc["Apps_StoreScanBtn"];
        OpenStoreBtn.Content = loc["Apps_OpenStoreBtn"];
        SearchBox.PlaceholderText = loc["Apps_SearchPlaceholder"];
        ChipPending.Content = loc["Apps_FilterPending"];
        ChipWin32.Content = loc["Apps_FilterWin32"];
        ChipUwpAll.Content = loc["Apps_FilterUwpAll"];
        ChipUwpHw.Content = loc["Apps_FilterUwpHw"];
        ChkIncludeUnknown.Content = loc["Apps_IncludeUnknown"];
        SelectRecBtn.Content = loc["Apps_SelectRecommended"];
        ClearSelBtn.Content = loc["Apps_ClearSelection"];
        RefreshSelectedCounter();
    }

    private void LoadFromState()
    {
        var scan = App.State.LastSoftwareScan;
        if (scan is null)
        {
            ValTotal.Text = "0";
            ValWin32.Text = "0";
            ValStore.Text = "0";
            ValUwp.Text = "0";
            return;
        }

        _updateRows = scan.UpgradablePackages
            .Select(p => new SoftwareUpdateRowModel(p, RefreshSelectedCounter))
            .ToList();
        _uwpRows = scan.InstalledUwpApps
            .Select(a => new InstalledUwpRowModel(a))
            .ToList();

        ValTotal.Text = scan.TotalUpdatesCount.ToString();
        ValWin32.Text = scan.Win32UpdatesCount.ToString();
        ValStore.Text = scan.StoreUpdatesCount.ToString();
        ValUwp.Text = scan.InstalledUwpApps.Count.ToString();
        StatusText.Text = scan.StatusMessage;

        ApplyFilter();
        RefreshSelectedCounter();
    }

    private void ApplyFilter()
    {
        var query = (SearchBox.Text ?? string.Empty).Trim();
        var showingUwpInventory = _activeFilter is "uwp_all" or "uwp_hw";

        UpdatesList.Visibility = showingUwpInventory ? Visibility.Collapsed : Visibility.Visible;
        UwpList.Visibility = showingUwpInventory ? Visibility.Visible : Visibility.Collapsed;

        if (!showingUwpInventory)
        {
            IEnumerable<SoftwareUpdateRowModel> filtered = _activeFilter == "win32"
                ? _updateRows.Where(r => r.Item.SourceKind == SoftwarePackageSource.Winget)
                : _updateRows;

            if (!string.IsNullOrEmpty(query))
            {
                filtered = filtered.Where(r =>
                    r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    r.PackageId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    r.SourceBadge.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            UpdatesList.ItemsSource = filtered.ToList();
        }
        else
        {
            IEnumerable<InstalledUwpRowModel> filtered = _activeFilter == "uwp_hw"
                ? _uwpRows.Where(r => r.Item.IsHardwareCompanionApp)
                : _uwpRows;

            if (!string.IsNullOrEmpty(query))
            {
                filtered = filtered.Where(r =>
                    r.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    r.Item.PackageFamilyName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    r.Item.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            UwpList.ItemsSource = filtered.ToList();
        }
    }

    private void RefreshSelectedCounter()
    {
        var count = _updateRows.Count(r => r.IsSelected);
        UpdateSelectedBtn.IsEnabled = !_isBusy && count > 0;
        UpdateSelectedBtn.Content = count > 0
            ? $"{App.State.Loc["Apps_UpdateSelected"]} ({count})"
            : App.State.Loc["Apps_UpdateSelected"];
    }

    private IProgress<OperationProgress> CreateAppsOperationProgress() =>
        new Progress<OperationProgress>(p => DispatcherQueue.TryEnqueue(() =>
        {
            StatusText.Text = p.Message;
            AppsProgressBar.IsIndeterminate = p.IsIndeterminate;
            AppsProgressBar.Value = p.Percent ?? 0;
            AppsProgressPct.Text = p.PercentText;
            App.State.ReportGlobalProgress(p);
        }));

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        ScanBtn.IsEnabled = !busy;
        ScanRing.IsActive = busy;
        ScanRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ScanIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        ScanBtnLabel.Text = busy ? App.State.Loc["Apps_Scanning"] : App.State.Loc["Apps_ScanBtn"];
        CancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AppsProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            AppsProgressBar.IsIndeterminate = true;
            AppsProgressBar.Value = 0;
            AppsProgressPct.Text = string.Empty;
            App.State.BeginGlobalOperation("Procesando programas y aplicaciones UWP...", indeterminate: true);
        }
        else
        {
            App.State.EndGlobalOperation();
        }
        RefreshSelectedCounter();
    }

    private async void ScanBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _cts = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            var opProgress = CreateAppsOperationProgress();
            var res = await App.State.SoftwareService.ScanSoftwareAsync(App.State.Settings, null, _cts.Token, opProgress);
            App.State.NotifySoftwareScanCompleted(res);
            LoadFromState();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Análisis cancelado.";
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void UpdateSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _updateRows.Where(r => r.IsSelected).Select(r => r.Item).ToList();
        if (selected.Count == 0 || _isBusy) return;
        await RunUpgradeBatchAsync(selected);
    }

    private async void UpdateSingleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not string pkgId) return;
        var row = _updateRows.FirstOrDefault(r => string.Equals(r.PackageId, pkgId, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        await RunUpgradeBatchAsync(new[] { row.Item });
    }

    private async Task RunUpgradeBatchAsync(IReadOnlyList<SoftwareUpdateItem> items)
    {
        _cts = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            var opProgress = CreateAppsOperationProgress();
            var res = await App.State.SoftwareService.UpgradeSelectedPackagesAsync(items, null, _cts.Token, opProgress);
            ShowFeedback(
                $"Completado: {res.SucceededCount} actualizados, {res.FailedCount} errores. {string.Join(" | ", res.Details.Take(4))}",
                res.FailedCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);

            var refreshed = await App.State.SoftwareService.ScanSoftwareAsync(App.State.Settings, null, _cts.Token, opProgress);
            App.State.NotifySoftwareScanCompleted(refreshed);
            LoadFromState();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Actualización cancelada.";
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async void StoreScanBtn_Click(object sender, RoutedEventArgs e)
    {
        StoreScanBtn.IsEnabled = false;
        var res = await App.State.SoftwareService.TriggerMicrosoftStoreUwpUpdateScanAsync();
        ShowFeedback(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        StoreScanBtn.IsEnabled = true;
    }

    private void OpenStoreBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Warning);
        }
    }

    private void FilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;
        ChipPending.IsChecked = clicked == ChipPending;
        ChipWin32.IsChecked = clicked == ChipWin32;
        ChipUwpAll.IsChecked = clicked == ChipUwpAll;
        ChipUwpHw.IsChecked = clicked == ChipUwpHw;

        _activeFilter = clicked == ChipPending ? "pending"
            : clicked == ChipWin32 ? "win32"
            : clicked == ChipUwpAll ? "uwp_all"
            : "uwp_hw";

        ApplyFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ChkIncludeUnknown_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.State.Settings.WingetIncludeUnknown = ChkIncludeUnknown.IsChecked == true;
        App.State.SaveSettings();
    }

    private void SelectRecBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _updateRows)
            r.IsSelected = !r.Item.IsUnknownInstalledVersion && !r.Item.IsPinned;
    }

    private void ClearSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _updateRows)
            r.IsSelected = false;
    }

    private void ShowFeedback(string message, InfoBarSeverity severity)
    {
        FeedbackBar.Message = message;
        FeedbackBar.Severity = severity;
        FeedbackBar.IsOpen = true;
    }
}
