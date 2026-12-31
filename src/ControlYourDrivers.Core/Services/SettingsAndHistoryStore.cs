using System.Text.Json;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Services;

public sealed class SettingsAndHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string BaseDirectory { get; }
    public string SettingsPath { get; }
    public string HistoryPath { get; }
    public string IgnoredPath { get; }
    public string CustomCommandsPath { get; }
    public string BackupsDirectory { get; }
    public string TechnicianBackupsDirectory { get; }
    public string QuarantineDirectory { get; }
    public string TechnicianReportsDirectory { get; }
    public string TempDownloadsDirectory { get; }
    public string OfflineCacheDirectory { get; }
    public string EnginesDirectory { get; }

    public SettingsAndHistoryStore(string? customBaseDir = null)
    {
        BaseDirectory = customBaseDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ControlYourDrivers");

        SettingsPath = Path.Combine(BaseDirectory, "settings.json");
        HistoryPath = Path.Combine(BaseDirectory, "history.json");
        IgnoredPath = Path.Combine(BaseDirectory, "ignored.json");
        CustomCommandsPath = Path.Combine(BaseDirectory, "custom-commands.json");
        BackupsDirectory = Path.Combine(BaseDirectory, "Backups");
        TechnicianBackupsDirectory = Path.Combine(BaseDirectory, "TechnicianBackups");
        QuarantineDirectory = Path.Combine(BaseDirectory, "Quarantine");
        TechnicianReportsDirectory = Path.Combine(BaseDirectory, "TechnicianReports");
        TempDownloadsDirectory = Path.Combine(BaseDirectory, "TempDownloads");
        OfflineCacheDirectory = Path.Combine(BaseDirectory, "OfflineCache");
        EnginesDirectory = Path.Combine(BaseDirectory, "Engines");

        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(BackupsDirectory);
        Directory.CreateDirectory(TechnicianBackupsDirectory);
        Directory.CreateDirectory(QuarantineDirectory);
        Directory.CreateDirectory(TechnicianReportsDirectory);
        Directory.CreateDirectory(TempDownloadsDirectory);
        Directory.CreateDirectory(OfflineCacheDirectory);
        Directory.CreateDirectory(EnginesDirectory);
    }

    public AppSettings LoadSettings() => LoadOrDefault(SettingsPath, () => new AppSettings());
    public void SaveSettings(AppSettings settings) => Save(SettingsPath, settings);

    public List<UpdateHistoryEntry> LoadHistory() => LoadOrDefault(HistoryPath, () => new List<UpdateHistoryEntry>());
    public void SaveHistory(IReadOnlyList<UpdateHistoryEntry> entries) => Save(HistoryPath, entries);

    public List<IgnoredDriverRule> LoadIgnoredRules() => LoadOrDefault(IgnoredPath, () => new List<IgnoredDriverRule>());
    public void SaveIgnoredRules(IReadOnlyList<IgnoredDriverRule> rules) => Save(IgnoredPath, rules);

    public List<CustomTechCommand> LoadCustomCommands() => LoadOrDefault(CustomCommandsPath, () => new List<CustomTechCommand>());
    public void SaveCustomCommands(IReadOnlyList<CustomTechCommand> commands) => Save(CustomCommandsPath, commands);

    public long CalculateCacheSizeBytes()
    {
        return GetDirectorySize(TempDownloadsDirectory) + GetDirectorySize(OfflineCacheDirectory);
    }

    public void ClearCache(bool includeOfflineCache = true)
    {
        TryCleanDirectory(TempDownloadsDirectory);
        if (includeOfflineCache)
            TryCleanDirectory(OfflineCacheDirectory);
    }

    private static T LoadOrDefault<T>(string path, Func<T> fallback)
    {
        try
        {
            if (!File.Exists(path))
                return fallback();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? fallback();
        }
        catch
        {
            return fallback();
        }
    }

    private static void Save<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(path, json);
    }

    internal static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static void TryCleanDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.Delete(file); } catch { }
        }
        foreach (var dir in Directory.EnumerateDirectories(path))
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
