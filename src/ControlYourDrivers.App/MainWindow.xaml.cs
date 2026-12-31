using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ControlYourDrivers.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace ControlYourDrivers.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try
        {
            AppWindow.Resize(new SizeInt32(1280, 820));
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
                AppWindow.SetIcon(iconPath);
        }
        catch { /* Non-fatal on older windowing hosts */ }

        TitleArchText.Text = $"•  {RuntimeInformation.OSArchitecture}  •  GPLv3";

        App.State.Accent.Attach(this, RootGrid, App.State.Settings.Theme);
        RootGrid.ActualThemeChanged += (_, _) => App.State.Accent.ApplyLiveAccentResources();

        ApplyLocalizedLabels();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLocalizedLabels);
        App.State.PropertyChanged += OnStatePropertyChanged;
        App.State.NavigateToDriversRequested += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            NavView.SelectedItem = NavDrivers;
        });

        NavigateToTag("dashboard");
    }

    private void ApplyLocalizedLabels()
    {
        var loc = App.State.Loc;
        NavDashboard.Content = loc["Nav_Dashboard"];
        NavDrivers.Content = loc["Nav_Drivers"];
        NavApps.Content = loc["Nav_Apps"];
        NavSwissKnife.Content = loc["Nav_SwissKnife"];
        NavBackup.Content = loc["Nav_Backup"];
        NavHistory.Content = loc["Nav_History"];
        NavSettings.Content = loc["Nav_Settings"];
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(App.State.PendingUpdatesBadgeCount))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var count = App.State.PendingUpdatesBadgeCount;
                UpdatesBadge.Value = count;
                UpdatesBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        else if (e.PropertyName == nameof(App.State.PendingAppUpdatesBadgeCount))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var count = App.State.PendingAppUpdatesBadgeCount;
                AppUpdatesBadge.Value = count;
                AppUpdatesBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        else if (e.PropertyName is nameof(App.State.IsGlobalOperationActive)
                 or nameof(App.State.GlobalOperationMessage)
                 or nameof(App.State.GlobalProgressValue)
                 or nameof(App.State.IsGlobalProgressIndeterminate)
                 or nameof(App.State.GlobalProgressPercentText))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var active = App.State.IsGlobalOperationActive;
                GlobalProgressBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                GlobalProgressRing.IsActive = active;
                GlobalProgressMsgText.Text = App.State.GlobalOperationMessage;
                GlobalProgressPctText.Text = App.State.GlobalProgressPercentText;
                GlobalProgressBar.IsIndeterminate = App.State.IsGlobalProgressIndeterminate;
                GlobalProgressBar.Value = App.State.GlobalProgressValue;
            });
        }
    }

    private void TitleWebBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.diplotech.es") { UseShellExecute = true });
        }
        catch { }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateToTag(tag);
        }
    }

    private void NavView_PaneOpening(NavigationView sender, object args) =>
        PaneDiploTechLink.Visibility = Visibility.Visible;

    private void NavView_PaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args) =>
        PaneDiploTechLink.Visibility = Visibility.Collapsed;

    private void NavigateToTag(string tag)
    {
        var pageType = tag switch
        {
            "drivers" => typeof(DriversPage),
            "apps" => typeof(AppsAndUwpPage),
            "swissknife" => typeof(SwissKnifePage),
            "backup" => typeof(BackupAndCleanPage),
            "history" => typeof(HistoryAndIgnoredPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(DashboardPage)
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType, null, new EntranceNavigationTransitionInfo());
        }
    }
}
