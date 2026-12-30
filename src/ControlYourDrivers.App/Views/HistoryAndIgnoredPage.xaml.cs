using ControlYourDrivers.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlYourDrivers.App.Views;

public sealed record HistoryRowModel(string DateText, string DeviceName, string DetailText, string StatusText);
public sealed record IgnoredRowModel(string Id, string DeviceName, string RuleSummary);

public sealed partial class HistoryAndIgnoredPage : Page
{
    public HistoryAndIgnoredPage()
    {
        InitializeComponent();
        App.State.Loc.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLabels);
        Loaded += (_, _) =>
        {
            ApplyLabels();
            Reload();
        };
    }

    private void ApplyLabels()
    {
        var loc = App.State.Loc;
        PageTitle.Text = loc["History_Title"];
        HistoryHeading.Text = loc["History_TabHistory"];
        IgnoredHeading.Text = loc["History_TabIgnored"];
        ClearHistoryBtn.Content = loc["History_ClearHistory"];
    }

    private void Reload()
    {
        var history = App.State.Store.LoadHistory();
        HistoryList.ItemsSource = history.Select(h => new HistoryRowModel(
            h.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            h.DeviceName,
            $"{h.PreviousVersion} → {h.NewVersion}  •  {h.Source}  •  {h.Message}",
            h.Succeeded ? "OK" : $"ERR {h.ExitCode}")).ToList();

        var rules = App.State.Store.LoadIgnoredRules();
        IgnoredList.ItemsSource = rules.Select(r => new IgnoredRowModel(
            r.Id,
            r.DeviceName,
            r.IgnoreEntireDevice ? $"Dispositivo completo ({r.HardwareId})" : $"Versión ignorada: {r.IgnoredVersion}")).ToList();
    }

    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        App.State.Store.SaveHistory([]);
        Reload();
    }

    private void RemoveRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            var rules = App.State.Store.LoadIgnoredRules().Where(r => r.Id != id).ToList();
            App.State.Store.SaveIgnoredRules(rules);
            Reload();
        }
    }
}
