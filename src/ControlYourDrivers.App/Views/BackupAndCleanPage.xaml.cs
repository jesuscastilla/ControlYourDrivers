using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ControlYourDrivers.App.Views;

public sealed class DriverStoreRowModel
{
    public DriverStorePackage Package { get; }
    public DriverStoreRowModel(DriverStorePackage pkg) => Package = pkg;

    public string PublishedName => Package.PublishedName;
    public string OriginalInfName => string.IsNullOrWhiteSpace(Package.OriginalInfName) ? Package.ClassName : Package.OriginalInfName;
    public string TitleLine => $"{(string.IsNullOrWhiteSpace(Package.Provider) ? "OEM" : Package.Provider)}  •  {Package.DriverVersion}";
    public string SizeDisplay => Package.SizeDisplay;
    public bool CanRemove => !Package.IsCurrentlyInUse;
    public string StatusLabel => Package.IsCurrentlyInUse ? App.State.Loc["Cleaner_InUse"] : App.State.Loc["Cleaner_Orphan"];
    public bool IsSelectedForRemoval
    {
        get => Package.IsSelectedForRemoval;
        set => Package.IsSelectedForRemoval = value;
    }
}

public sealed partial class BackupAndCleanPage : Page
{
    private List<DriverStoreRowModel> _storeRows = [];

    public BackupAndCleanPage()
    {
        InitializeComponent();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        Loaded += (_, _) =>
        {
            ApplyLabels();
            RefreshBackups();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        PageTitle.Text = loc["Backup_Title"];
        BackupHeading.Text = loc["Backup_SectionTitle"];
        CreateRpBtn.Content = loc["Backup_CreateRp"];
        ExportAllBtn.Content = loc["Backup_ExportAll"];
        RestoreFolderBtn.Content = loc["Backup_RestoreFolder"];
        SavedListHeading.Text = loc["Backup_SavedList"];
        CleanerHeading.Text = loc["Cleaner_SectionTitle"];
        CleanerDesc.Text = loc["Cleaner_Desc"];
        AnalyzeStoreBtn.Content = loc["Cleaner_Analyze"];
        DeleteOrphansBtn.Content = loc["Cleaner_DeleteOrphans"];
    }

    private void RefreshBackups()
    {
        BackupsList.ItemsSource = App.State.BackupService.ListSavedBackups();
    }

    private async void CreateRpBtn_Click(object sender, RoutedEventArgs e)
    {
        var res = await Task.Run(() => SystemRestoreInterop.CreateRestorePoint("ControlYourDrivers (Manual)"));
        ShowStatus(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private async void ExportAllBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        ExportAllBtn.IsEnabled = false;
        var res = await App.State.BackupService.ExportAllDriversAsync(folder.Path);
        ShowStatus(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        RefreshBackups();
        ExportAllBtn.IsEnabled = true;
    }

    private async void RestoreFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        var res = await App.State.BackupService.RestoreBackupAsync(folder.Path);
        if (res.RebootRequired) App.State.RebootRecommended = true;
        ShowStatus(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async void RestoreItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            var res = await App.State.BackupService.RestoreBackupAsync(path);
            if (res.RebootRequired) App.State.RebootRecommended = true;
            ShowStatus(res.Message, res.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        }
    }

    private async void AnalyzeStoreBtn_Click(object sender, RoutedEventArgs e)
    {
        AnalyzeStoreBtn.IsEnabled = false;
        var packages = await App.State.CleanerService.AnalyzeDriverStoreAsync();
        _storeRows = packages.Select(p => new DriverStoreRowModel(p)).ToList();
        StoreList.ItemsSource = _storeRows;

        var orphanBytes = packages.Where(p => !p.IsCurrentlyInUse).Sum(p => p.SizeBytes);
        var orphanCount = packages.Count(p => !p.IsCurrentlyInUse);
        ReclaimableText.Text = $"{orphanCount} huérfanos • {orphanBytes / (1024.0 * 1024.0):0.#} MB recuperables";
        DeleteOrphansBtn.IsEnabled = orphanCount > 0;
        AnalyzeStoreBtn.IsEnabled = true;
    }

    private async void DeleteOrphansBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _storeRows.Where(r => r.Package.IsSelectedForRemoval && !r.Package.IsCurrentlyInUse).Select(r => r.Package).ToList();
        if (selected.Count == 0) return;

        DeleteOrphansBtn.IsEnabled = false;
        var res = await App.State.CleanerService.DeleteOrphanedPackagesAsync(selected);
        ShowStatus(
            $"Eliminados {res.RemovedCount} paquetes ({res.FreedBytes / (1024.0 * 1024.0):0.#} MB liberados). Fallos: {res.FailedCount}.",
            res.FailedCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);

        AnalyzeStoreBtn_Click(sender, e);
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusBar.Message = message;
        StatusBar.Severity = severity;
        StatusBar.IsOpen = true;
    }
}
