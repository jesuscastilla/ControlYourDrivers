using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using ControlYourDrivers.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ControlYourDrivers.App.Views;

public sealed partial class TechToolRowModel : ObservableObject
{
    public TechToolDefinition Tool { get; }
    private readonly Action _onSelectionChanged;

    public TechToolRowModel(TechToolDefinition tool, Action onSelectionChanged)
    {
        Tool = tool;
        _onSelectionChanged = onSelectionChanged;
    }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();

    public string Id => Tool.Id;
    public string CustomCommandId => Tool.CustomCommandId ?? string.Empty;
    public string Title => App.State.Loc.CurrentLanguage == "en-US" ? Tool.TitleEn : Tool.TitleEs;
    public string Description => App.State.Loc.CurrentLanguage == "en-US" ? Tool.DescriptionEn : Tool.DescriptionEs;
    public string CommandPreview => Tool.CommandPreview;
    public string RunButtonText => App.State.Loc["Swiss_RunOne"];
    public Visibility DeleteVisibility => Tool.IsCustom ? Visibility.Visible : Visibility.Collapsed;

    public string CategoryLabel => Tool.Category switch
    {
        TechToolCategory.FullPresets => "Pack 1-Clic",
        TechToolCategory.SafetyAndBackup => "Backup",
        TechToolCategory.SystemRepair => "Reparación",
        TechToolCategory.CleanupAndSpace => "Limpieza",
        TechToolCategory.DisksAndSmart => "Discos / SMART",
        TechToolCategory.DevicesTasksAndNet => "Inicio / Red",
        TechToolCategory.DevAndEnvironment => "PATH / Dev",
        TechToolCategory.CustomCommands => "Personalizado",
        _ => Tool.Category.ToString()
    };

    public string MetaBadge
    {
        get
        {
            var risk = Tool.RiskLevel switch
            {
                TechToolRiskLevel.ReadOnlyAudit => "Solo lectura",
                TechToolRiskLevel.SafeReversible => "Reversible",
                _ => "Sistema"
            };
            return string.IsNullOrWhiteSpace(Tool.EstimatedTime) ? risk : $"{risk} • {Tool.EstimatedTime}";
        }
    }
}

public sealed partial class SwissKnifePage : Page
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private List<TechToolRowModel> _allRows = [];
    private string _activeCategory = "all";
    private readonly StringBuilder _consoleBuffer = new();
    private CancellationTokenSource? _cts;
    private bool _isBusy;

    public SwissKnifePage()
    {
        InitializeComponent();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLabels();
            ReloadTools();
        });
        Loaded += (_, _) =>
        {
            ApplyLabels();
            ReloadTools();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        HeroTitle.Text = loc["Swiss_Title"];
        HeroSubtitle.Text = loc["Swiss_Subtitle"];
        DryRunToggle.Header = loc["Swiss_DryRun"];
        RunFullPresetBtn.Content = loc["Swiss_RunFullPreset"];
        BasicKitBtn.Content = loc["Swiss_SelectBasicKit"];
        ClearSelBtn.Content = loc["Swiss_ClearSel"];
        CancelBtn.Content = loc["Dash_Cancel"];
        SearchBox.PlaceholderText = loc["Swiss_SearchPlaceholder"];
        NewCmdBtn.Content = loc["Swiss_NewCmd"];
        ImportScriptBtn.Content = loc["Swiss_ImportScript"];
        ExportJsonBtn.Content = loc["Swiss_ExportJson"];
        ImportJsonBtn.Content = loc["Swiss_ImportJson"];
        OpenBackupsBtn.Content = loc["Swiss_OpenBackups"];
        ConsoleHeading.Text = loc["Swiss_ConsoleTitle"];
        CopyLogBtn.Content = loc["Swiss_CopyLog"];
        SaveReportBtn.Content = loc["Swiss_SaveReport"];
        ClearLogBtn.Content = loc["Swiss_ClearLog"];
        RefreshSelectedCounter();
    }

    private void ReloadTools()
    {
        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _allRows = App.State.SwissKnifeService.GetAllTools()
            .Select(t => new TechToolRowModel(t, RefreshSelectedCounter) { IsSelected = selectedIds.Contains(t.Id) })
            .ToList();
        ApplyFilter();
        RefreshSelectedCounter();
    }

    private void ApplyFilter()
    {
        var query = (SearchBox.Text ?? string.Empty).Trim();
        IEnumerable<TechToolRowModel> filtered = _activeCategory == "all"
            ? _allRows
            : _allRows.Where(r => r.Tool.Category.ToString().Equals(_activeCategory, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(r =>
                r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.CommandPreview.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.CategoryLabel.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        ToolsList.ItemsSource = filtered.ToList();
    }

    private void RefreshSelectedCounter()
    {
        var count = _allRows.Count(r => r.IsSelected);
        RunSelectedBtn.IsEnabled = !_isBusy && count > 0;
        RunSelectedBtn.Content = count > 0
            ? $"{App.State.Loc["Swiss_RunSelected"]} ({count})"
            : App.State.Loc["Swiss_RunSelected"];
        RunFullPresetBtn.IsEnabled = !_isBusy;
        CancelBtn.Visibility = _isBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetBusy(bool busy, string initialMessage = "")
    {
        _isBusy = busy;
        SwissProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            SwissProgressBar.IsIndeterminate = true;
            SwissProgressBar.Value = 0;
            SwissProgressPct.Text = string.Empty;
            App.State.BeginGlobalOperation(initialMessage, indeterminate: true);
        }
        else
        {
            App.State.EndGlobalOperation();
        }
        RefreshSelectedCounter();
    }

    private void AppendConsoleLine(string line)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_consoleBuffer.Length > 200_000)
                _consoleBuffer.Remove(0, 50_000);

            _consoleBuffer.AppendLine(line);
            ConsoleOutputText.Text = _consoleBuffer.ToString();
            ConsoleScroller.UpdateLayout();
            ConsoleScroller.ChangeView(null, ConsoleScroller.ScrollableHeight, null, true);
        });
    }

    private async Task ExecuteToolsAsync(IReadOnlyList<string> toolIds)
    {
        if (_isBusy || toolIds.Count == 0) return;

        var dryRun = DryRunToggle.IsOn;
        _cts = new CancellationTokenSource();
        SetBusy(true, $"Ejecutando {toolIds.Count} herramienta(s)...");

        var opProgress = new Progress<OperationProgress>(p => DispatcherQueue.TryEnqueue(() =>
        {
            SwissProgressBar.IsIndeterminate = p.IsIndeterminate;
            SwissProgressBar.Value = p.Percent ?? 0;
            SwissProgressPct.Text = p.PercentText;
            App.State.ReportGlobalProgress(p);
        }));

        try
        {
            var results = await App.State.SwissKnifeService.ExecuteToolsBatchAsync(
                toolIds,
                dryRun,
                AppendConsoleLine,
                opProgress,
                _cts.Token);

            var okCount = results.Count(r => r.Succeeded);
            var failCount = results.Count - okCount;
            var totalFreedMb = results.Sum(r => r.FreedBytes) / (1024.0 * 1024.0);
            var needsReboot = results.Any(r => r.RebootRecommended);
            if (needsReboot) App.State.RebootRecommended = true;

            var msg = $"Completado: {okCount} correctas, {failCount} errores.";
            if (totalFreedMb >= 1.0) msg += $" Espacio: {totalFreedMb:0.#} MB.";
            if (needsReboot) msg += " Se recomienda reiniciar el equipo.";

            ShowFeedback(msg, failCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException)
        {
            AppendConsoleLine("[CANCELADO] Operación cancelada por el usuario.");
            ShowFeedback("Operación cancelada por el usuario.", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[ERROR] {ex.Message}");
            ShowFeedback(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void RunFullPresetBtn_Click(object sender, RoutedEventArgs e) =>
        await ExecuteToolsAsync(new[] { "preset_mantenimiento_integral" });

    private async void RunSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        var ids = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        await ExecuteToolsAsync(ids);
    }

    private async void RunSingleToolBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id && !string.IsNullOrWhiteSpace(id))
            await ExecuteToolsAsync(new[] { id });
    }

    private void BasicKitBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _allRows)
            r.IsSelected = r.Tool.IsBasicKitDefault;
        RefreshSelectedCounter();
    }

    private void ClearSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _allRows)
            r.IsSelected = false;
        RefreshSelectedCounter();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void CategoryChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;
        ToggleButton[] chips = [ChipAll, ChipPresets, ChipBackups, ChipRepair, ChipCleanup, ChipDisks, ChipNet, ChipDev, ChipCustom];
        foreach (var c in chips) c.IsChecked = c == clicked;
        _activeCategory = clicked.Tag as string ?? "all";
        ApplyFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void NewCmdBtn_Click(object sender, RoutedEventArgs e)
    {
        var titleBox = new TextBox { Header = "Nombre del comando", PlaceholderText = "Ej: Reparar Spooler de impresión" };
        var descBox = new TextBox { Header = "Descripción", PlaceholderText = "Qué hace este comando..." };
        var shellCombo = new ComboBox { Header = "Intérprete", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        shellCombo.Items.Add("PowerShell (.ps1)");
        shellCombo.Items.Add("CMD / Batch (.bat)");
        var scriptBox = new TextBox
        {
            Header = "Script / Comandos",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 140,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Code, Consolas"),
            PlaceholderText = "net stop spooler\ndel /Q /F %systemroot%\\System32\\spool\\PRINTERS\\*.*\nnet start spooler"
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };
        panel.Children.Add(titleBox);
        panel.Children.Add(descBox);
        panel.Children.Add(shellCombo);
        panel.Children.Add(scriptBox);

        var dialog = new ContentDialog
        {
            Title = "Nuevo comando personalizado — DiploTech",
            Content = panel,
            PrimaryButtonText = "Guardar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        if (string.IsNullOrWhiteSpace(titleBox.Text) || string.IsNullOrWhiteSpace(scriptBox.Text))
        {
            ShowFeedback("Debes indicar un nombre y al menos una línea de comando.", InfoBarSeverity.Warning);
            return;
        }

        App.State.SwissKnifeService.SaveCustomCommand(new CustomTechCommand
        {
            Title = titleBox.Text.Trim(),
            Description = descBox.Text.Trim(),
            Shell = shellCombo.SelectedIndex == 1 ? CustomCommandShellKind.CmdBatch : CustomCommandShellKind.PowerShell,
            ScriptContent = scriptBox.Text
        });

        ReloadTools();
        ShowFeedback($"Comando '{titleBox.Text.Trim()}' guardado en Mis Comandos.", InfoBarSeverity.Success);
    }

    private async void ImportScriptBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".bat");
        picker.FileTypeFilter.Add(".cmd");
        picker.FileTypeFilter.Add(".ps1");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        try
        {
            var cmd = App.State.SwissKnifeService.ImportScriptFile(file.Path);
            ReloadTools();
            ShowFeedback($"Script importado en Mis Comandos: '{cmd.Title}' ({cmd.Shell}).", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowFeedback($"Error importando script: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ExportJsonBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = $"DiploTech-Comandos-{DateTime.Now:yyyyMMdd}" };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        var customs = App.State.Store.LoadCustomCommands();
        await File.WriteAllTextAsync(file.Path, JsonSerializer.Serialize(customs, JsonOptions), Encoding.UTF8);
        ShowFeedback($"Exportados {customs.Count} comandos personalizados a {file.Path}.", InfoBarSeverity.Success);
    }

    private async void ImportJsonBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        try
        {
            var json = await File.ReadAllTextAsync(file.Path, Encoding.UTF8);
            var incoming = JsonSerializer.Deserialize<List<CustomTechCommand>>(json, JsonOptions) ?? [];
            foreach (var c in incoming)
            {
                if (string.IsNullOrWhiteSpace(c.Id)) c.Id = Guid.NewGuid().ToString("N");
                App.State.SwissKnifeService.SaveCustomCommand(c);
            }
            ReloadTools();
            ShowFeedback($"Importados {incoming.Count} comandos desde JSON.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowFeedback($"Error importando JSON: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void DeleteCustomCmdBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cmdId && !string.IsNullOrWhiteSpace(cmdId))
        {
            App.State.SwissKnifeService.DeleteCustomCommand(cmdId);
            ReloadTools();
            ShowFeedback("Comando personalizado eliminado.", InfoBarSeverity.Informational);
        }
    }

    private void OpenBackupsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(App.State.Store.TechnicianBackupsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", App.State.Store.TechnicianBackupsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Warning);
        }
    }

    private void CopyLogBtn_Click(object sender, RoutedEventArgs e)
    {
        var dp = new DataPackage();
        dp.SetText(ConsoleOutputText.Text);
        Clipboard.SetContent(dp);
        ShowFeedback("Salida de consola copiada al portapapeles.", InfoBarSeverity.Informational);
    }

    private async void SaveReportBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = $"DiploTech-Informe-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}"
        };
        picker.FileTypeChoices.Add("Texto", [".txt"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        var header = $"""
            ===============================================================================
            DiploTech | jesuscastilla — https://www.diplotech.es
            Informe de Mantenimiento y Reparación — {Environment.MachineName}
            Fecha: {DateTime.Now:dd/MM/yyyy HH:mm:ss}
            ===============================================================================

            """;
        await File.WriteAllTextAsync(file.Path, header + ConsoleOutputText.Text, Encoding.UTF8);
        ShowFeedback($"Informe técnico guardado en {file.Path}.", InfoBarSeverity.Success);
    }

    private void ClearLogBtn_Click(object sender, RoutedEventArgs e)
    {
        _consoleBuffer.Clear();
        ConsoleOutputText.Text = string.Empty;
    }

    private void ShowFeedback(string message, InfoBarSeverity severity)
    {
        FeedbackBar.Message = message;
        FeedbackBar.Severity = severity;
        FeedbackBar.IsOpen = true;
    }
}
