using System.Diagnostics;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ControlYourDrivers.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _initializing = true;

    public SettingsPage()
    {
        InitializeComponent();
        App.State.Accent.AccentChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateAccentHex);
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        Loaded += (_, _) =>
        {
            ApplyLabels();
            SyncFromSettings();
            UpdateAccentHex();
            _initializing = false;
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        PageTitle.Text = loc["Settings_Title"];
        SecAppearance.Text = loc["Settings_Appearance"];
        CardTheme.Header = loc["Settings_Theme"];
        CardTheme.Description = loc["Settings_ThemeDesc"];
        CardAccent.Header = loc["Settings_AccentPreview"];
        CardAccent.Description = $"{loc["Settings_AccentPreviewDesc"]} ({App.State.Accent.BackdropName})";
        CardLanguage.Header = loc["Settings_Language"];

        SecSources.Text = loc["Settings_Sources"];
        SdioTitle.Text = loc["Settings_SdioSection"];
        SdioDownloadBtn.Content = loc["Settings_SdioDownload"];
        SdioBrowseBtn.Content = loc["Settings_SdioBrowse"];
        LocalFoldersTitle.Text = loc["Settings_LocalFolders"];
        AddFolderBtn.Content = loc["Settings_AddFolder"];
        JsonFeedsTitle.Text = loc["Settings_JsonFeeds"];
        AddJsonUrlBtn.Content = loc["Settings_AddUrl"];

        SecCache.Text = loc["Settings_Cache"];
        CardDeleteTemp.Header = loc["Settings_DeleteTemp"];
        CardKeepOffline.Header = loc["Settings_KeepOffline"];
        CardClearCache.Header = loc["Settings_ClearCache"];
        ClearCacheBtn.Content = loc["Settings_ClearCache"];

        SecReports.Text = loc["Settings_Reports"];
        ExportHtmlBtn.Content = loc["Settings_ExportHtml"];
        ExportJsonBtn.Content = loc["Settings_ExportJson"];
        ExportTxtBtn.Content = loc["Settings_ExportTxt"];
        ExportDiagBtn.Content = loc["Settings_ExportDiag"];

        SecUpdates.Text = loc["Settings_Updates"];
        CardCheckUpdates.Header = loc["Settings_Updates"];
        CardCheckUpdates.Description = loc["Settings_UpdatesDesc"];
        CheckUpdatesBtn.Content = loc["Settings_CheckUpdates"];
        AboutTitle.Text = loc["Settings_About"];
        AboutBody.Text = loc["Settings_AboutBody"];
        CreditsAuthorText.Text = loc["Settings_CreditsAuthor"];
        DiploTechLinkLabel.Text = loc["Settings_VisitWebsite"];
        GitHubLinkLabel.Text = loc["Settings_ViewGitHub"];
    }

    private void SyncFromSettings()
    {
        var s = App.State.Settings;
        ThemeCombo.SelectedIndex = s.Theme switch
        {
            AppThemePreference.Light => 1,
            AppThemePreference.Dark => 2,
            _ => 0
        };
        LangCombo.SelectedIndex = string.Equals(s.Language, "en-US", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        DeleteTempToggle.IsOn = s.DeleteTempPackagesAfterInstall;
        KeepOfflineToggle.IsOn = s.KeepOfflineCache;

        var sdioExe = App.State.SdioProvider.FindSdioExecutable(s);
        var idxCount = App.State.SdioProvider.GetCachedIndexCount(s);
        SdioAutoDownloadToggle.IsOn = s.AutoDownloadSdioIndexesOnStartup;
        SdioPathText.Text = sdioExe is not null
            ? $"SDIO activo: {sdioExe}  •  Índices en caché: {idxCount} archivos .bin"
            : (!string.IsNullOrWhiteSpace(s.CustomSdioFolderPath) ? $"Carpeta configurada: {s.CustomSdioFolderPath} ({idxCount} índices)" : "SDIO no descargado aún.");

        LocalFoldersSummary.Text = s.LocalDriverFolders.Count > 0
            ? string.Join(" | ", s.LocalDriverFolders)
            : "0 carpetas locales configuradas";

        JsonFeedsSummary.Text = s.CustomJsonIndexUrls.Count > 0
            ? string.Join(Environment.NewLine, s.CustomJsonIndexUrls)
            : "0 URLs configuradas";

        var cacheBytes = App.State.Store.CalculateCacheSizeBytes();
        CardClearCache.Description = $"Espacio actual en caché: {cacheBytes / (1024.0 * 1024.0):0.#} MB";
    }

    private void UpdateAccentHex() => AccentHexText.Text = App.State.Accent.CurrentAccentHex;

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        var pref = ThemeCombo.SelectedIndex switch
        {
            1 => AppThemePreference.Light,
            2 => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };
        App.State.Settings.Theme = pref;
        App.State.SaveSettings();
        App.State.Accent.ApplyTheme(pref);
    }

    private void LangCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        var lang = LangCombo.SelectedIndex == 1 ? "en-US" : "es-ES";
        App.State.Settings.Language = lang;
        App.State.SaveSettings();
        App.State.Loc.CurrentLanguage = lang;
    }

    private void SdioAutoDownloadToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.State.Settings.AutoDownloadSdioIndexesOnStartup = SdioAutoDownloadToggle.IsOn;
        App.State.SaveSettings();
    }

    private async void SdioDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        SdioDownloadBtn.IsEnabled = false;
        SdioSyncProgressTrack.Visibility = Visibility.Visible;
        SdioSyncProgressBar.IsIndeterminate = true;
        SdioSyncProgressBar.Value = 0;
        App.State.BeginGlobalOperation("Sincronizando motor e índices SDIO...", indeterminate: true);

        var opProgress = new Progress<OperationProgress>(p => DispatcherQueue.TryEnqueue(() =>
        {
            SdioSyncProgressBar.IsIndeterminate = p.IsIndeterminate;
            SdioSyncProgressBar.Value = p.Percent ?? 0;
            App.State.ReportGlobalProgress(p);
            ShowStatus(string.IsNullOrEmpty(p.PercentText) ? p.Message : $"{p.Message} ({p.PercentText})", InfoBarSeverity.Informational);
        }));

        try
        {
            var res = await App.State.SdioProvider.EnsureEngineAndIndexesAsync(
                App.State.Settings,
                null,
                default,
                opProgress);
            ShowStatus(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            SyncFromSettings();
        }
        finally
        {
            App.State.EndGlobalOperation();
            SdioSyncProgressTrack.Visibility = Visibility.Collapsed;
            SdioDownloadBtn.IsEnabled = true;
        }
    }

    private async void SdioBrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        App.State.Settings.CustomSdioFolderPath = folder.Path;
        App.State.SaveSettings();
        SyncFromSettings();
    }

    private async void AddFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        if (!App.State.Settings.LocalDriverFolders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase))
        {
            App.State.Settings.LocalDriverFolders.Add(folder.Path);
            App.State.SaveSettings();
        }
        SyncFromSettings();
    }

    private void AddJsonUrlBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = (JsonUrlBox.Text ?? string.Empty).Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            ShowStatus("Introduce una URL HTTP/HTTPS válida.", InfoBarSeverity.Warning);
            return;
        }
        if (!App.State.Settings.CustomJsonIndexUrls.Contains(url, StringComparer.OrdinalIgnoreCase))
        {
            App.State.Settings.CustomJsonIndexUrls.Add(url);
            App.State.SaveSettings();
        }
        JsonUrlBox.Text = string.Empty;
        SyncFromSettings();
    }

    private void CacheToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.State.Settings.DeleteTempPackagesAfterInstall = DeleteTempToggle.IsOn;
        App.State.Settings.KeepOfflineCache = KeepOfflineToggle.IsOn;
        App.State.SaveSettings();
    }

    private void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
    {
        App.State.Store.ClearCache(includeOfflineCache: true);
        SyncFromSettings();
        ShowStatus("Caché temporal y offline vaciada.", InfoBarSeverity.Success);
    }

    private async void ExportHtmlBtn_Click(object sender, RoutedEventArgs e) => await ExportReportAsync(ReportExportFormat.Html, ".html", "HTML");
    private async void ExportJsonBtn_Click(object sender, RoutedEventArgs e) => await ExportReportAsync(ReportExportFormat.Json, ".json", "JSON");
    private async void ExportTxtBtn_Click(object sender, RoutedEventArgs e) => await ExportReportAsync(ReportExportFormat.Txt, ".txt", "Text");

    private async Task ExportReportAsync(ReportExportFormat format, string ext, string label)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = $"ControlYourDrivers-Report-{DateTime.Now:yyyyMMdd}"
        };
        picker.FileTypeChoices.Add(label, [ext]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        var sys = App.State.LastScanResult?.SystemInfo ?? await App.State.Enumerator.GetSystemInfoAsync();
        var devs = App.State.LastScanResult?.Devices ?? await App.State.Enumerator.EnumerateDevicesAsync();
        await ReportExportService.SaveReportAsync(file.Path, sys, devs, format, App.State.Accent.CurrentAccentHex);
        ShowStatus($"Informe exportado en {file.Path}", InfoBarSeverity.Success);
    }

    private async void ExportDiagBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = $"ControlYourDrivers-Logs-{DateTime.Now:yyyyMMdd}" };
        picker.FileTypeChoices.Add("ZIP", [".zip"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        var sys = App.State.LastScanResult?.SystemInfo ?? await App.State.Enumerator.GetSystemInfoAsync();
        var summary = $"{sys.ComputerName} | {sys.OsName} ({sys.OsBuild}) | {sys.ArchitectureDisplay} | {sys.OemManufacturer} {sys.OemModel}";
        await App.State.Logger.ExportDiagnosticsZipAsync(file.Path, summary);
        ShowStatus($"Logs exportados en {file.Path}", InfoBarSeverity.Success);
    }

    private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        var res = await App.State.ReleaseChecker.CheckLatestReleaseAsync(App.State.Settings.GitHubRepository, "1.0.0");
        ShowStatus(res.Message, res.CheckedSuccessfully ? (res.IsUpdateAvailable ? InfoBarSeverity.Informational : InfoBarSeverity.Success) : InfoBarSeverity.Warning);
        if (res.IsUpdateAvailable && !string.IsNullOrWhiteSpace(res.ReleaseUrl))
        {
            try { Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true }); } catch { }
        }
        CheckUpdatesBtn.IsEnabled = true;
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusBar.Message = message;
        StatusBar.Severity = severity;
        StatusBar.IsOpen = true;
    }
}
