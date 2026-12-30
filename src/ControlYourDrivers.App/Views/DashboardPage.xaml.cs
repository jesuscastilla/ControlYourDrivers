using System.ComponentModel;
using System.Diagnostics;
using ControlYourDrivers.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlYourDrivers.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel Vm { get; } = new();
    private bool _initializing = true;

    public DashboardPage()
    {
        InitializeComponent();
        Vm.PropertyChanged += OnVmPropertyChanged;
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        App.State.ScanCompleted += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            Vm.RefreshCounters();
            SyncUiFromVm();
        });
        Loaded += async (_, _) =>
        {
            ApplyLabels();
            SyncTogglesFromVm();
            _initializing = false;
            await Vm.InitializeAsync();
            SyncUiFromVm();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        HeroTitle.Text = loc["Dash_HeroTitleReady"];
        ScanBtnLabel.Text = Vm.IsScanning ? loc["Dash_Scanning"] : loc["Dash_ScanNow"];
        UpdateBtn.Content = loc["Dash_UpdateSelected"];
        CancelBtn.Content = loc["Dash_Cancel"];
        LblUpdates.Text = loc["Dash_CardUpdates"];
        LblMissing.Text = loc["Dash_CardMissing"];
        LblFirmware.Text = loc["Dash_CardFirmware"];
        LblTotal.Text = loc["Dash_CardTotal"];
        RestorePointToggle.Header = loc["Dash_RestorePoint"];
        ViewDriversBtn.Content = loc["Dash_ViewDrivers"];
        SourcesHeading.Text = loc["Dash_SourcesTitle"];
        RebootBar.Title = loc["Dash_RebootBannerTitle"];
        RebootBar.Message = loc["Dash_RebootBannerMsg"];
        RestartNowBtn.Content = loc["Dash_RestartNow"];
    }

    private void SyncTogglesFromVm()
    {
        ChkWua.IsChecked = Vm.EnableWindowsUpdate;
        ChkCatalog.IsChecked = Vm.EnableMicrosoftCatalog;
        ChkSdio.IsChecked = Vm.EnableSdio;
        ChkIntel.IsChecked = Vm.EnableIntelDsa;
        ChkNvidia.IsChecked = Vm.EnableNvidiaOfficial;
        ChkOem.IsChecked = Vm.EnableOemCatalog;
        ChkLocal.IsChecked = Vm.EnableLocalCustom;
        RestorePointToggle.IsOn = Vm.CreateRestorePoint;
    }

    private void SyncUiFromVm()
    {
        var loc = App.State.Loc;
        SystemTitleText.Text = Vm.SystemTitle;
        SystemDetailsText.Text = Vm.SystemDetails;
        StatusText.Text = Vm.StatusText;
        ValUpdates.Text = Vm.UpdatesCount.ToString();
        ValMissing.Text = Vm.MissingCount.ToString();
        ValFirmware.Text = Vm.FirmwareCount.ToString();
        ValTotal.Text = Vm.TotalCount.ToString();

        ScanRing.IsActive = Vm.IsScanning || Vm.IsInstalling;
        ScanRing.Visibility = (Vm.IsScanning || Vm.IsInstalling) ? Visibility.Visible : Visibility.Collapsed;
        ScanIcon.Visibility = (Vm.IsScanning || Vm.IsInstalling) ? Visibility.Collapsed : Visibility.Visible;
        ScanBtn.IsEnabled = !Vm.IsBusy;
        ScanBtnLabel.Text = Vm.IsScanning ? loc["Dash_Scanning"] : loc["Dash_ScanNow"];
        UpdateBtn.IsEnabled = !Vm.IsBusy && Vm.SelectedToUpdateCount > 0;
        UpdateBtn.Content = Vm.SelectedToUpdateCount > 0
            ? $"{loc["Dash_UpdateSelected"]} ({Vm.SelectedToUpdateCount})"
            : loc["Dash_UpdateSelected"];
        CancelBtn.Visibility = Vm.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        HeroProgressPanel.Visibility = Vm.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        HeroProgressBar.IsIndeterminate = Vm.IsProgressIndeterminate;
        HeroProgressBar.Value = Vm.ProgressValue;
        HeroProgressPct.Text = Vm.ProgressPercentText;
        RebootBar.IsOpen = Vm.RebootRecommended;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(SyncUiFromVm);

    private async void ScanBtn_Click(object sender, RoutedEventArgs e) => await Vm.ScanAsync();
    private async void UpdateBtn_Click(object sender, RoutedEventArgs e) => await Vm.UpdateSelectedAsync();
    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Vm.CancelOperation();
    private void ViewDriversBtn_Click(object sender, RoutedEventArgs e) => App.State.RequestNavigateToDrivers();

    private void SourceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Vm.EnableWindowsUpdate = ChkWua.IsChecked == true;
        Vm.EnableMicrosoftCatalog = ChkCatalog.IsChecked == true;
        Vm.EnableSdio = ChkSdio.IsChecked == true;
        Vm.EnableIntelDsa = ChkIntel.IsChecked == true;
        Vm.EnableNvidiaOfficial = ChkNvidia.IsChecked == true;
        Vm.EnableOemCatalog = ChkOem.IsChecked == true;
        Vm.EnableLocalCustom = ChkLocal.IsChecked == true;
    }

    private void RestorePointToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Vm.CreateRestorePoint = RestorePointToggle.IsOn;
    }

    private void RestartNowBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 10") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch { }
    }
}
