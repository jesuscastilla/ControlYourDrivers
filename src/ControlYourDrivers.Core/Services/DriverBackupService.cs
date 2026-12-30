using System.Runtime.InteropServices;
using System.Text.Json;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Services;

public sealed class DriverBackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SettingsAndHistoryStore _store;
    private readonly DiagnosticLogger? _logger;

    public DriverBackupService(SettingsAndHistoryStore store, DiagnosticLogger? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    public IReadOnlyList<DriverBackupEntry> ListSavedBackups()
    {
        var entries = new List<DriverBackupEntry>();
        if (!Directory.Exists(_store.BackupsDirectory))
            return entries;

        foreach (var manifest in Directory.EnumerateFiles(_store.BackupsDirectory, "backup-manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var json = File.ReadAllText(manifest);
                var entry = JsonSerializer.Deserialize<DriverBackupEntry>(json, JsonOptions);
                if (entry is not null && Directory.Exists(entry.DirectoryPath))
                {
                    entry.TotalSizeBytes = SettingsAndHistoryStore.GetDirectorySize(entry.DirectoryPath);
                    entries.Add(entry);
                }
            }
            catch { }
        }

        return entries.OrderByDescending(e => e.CreatedAt).ToList();
    }

    public async Task<(bool Succeeded, DriverBackupEntry? Entry, string Message)> BackupDeviceDriverAsync(
        HardwareDevice device,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(device.InfName) ||
            !device.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, "El dispositivo utiliza un controlador integrado de Windows (inbox) que no requiere exportación oemXX.inf.");
        }

        var safeInf = Path.GetFileNameWithoutExtension(device.InfName);
        var folderName = $"{DateTime.Now:yyyyMMdd-HHmmss}_{safeInf}";
        var targetDir = Path.Combine(_store.BackupsDirectory, folderName);
        Directory.CreateDirectory(targetDir);

        var res = await ProcessRunner.RunAsync(
            "pnputil.exe",
            ["/export-driver", device.InfName, targetDir],
            timeout: TimeSpan.FromMinutes(2),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger?.Warn("Backup", $"pnputil /export-driver {device.InfName} falló ({res.ExitCode}): {res.StandardOutput}");
            try { Directory.Delete(targetDir, true); } catch { }
            return (false, null, $"Error exportando {device.InfName} (código {res.ExitCode}).");
        }

        var entry = new DriverBackupEntry
        {
            CreatedAt = DateTimeOffset.Now,
            Label = $"{device.FriendlyName} ({device.InstalledVersionDisplay})",
            DirectoryPath = targetDir,
            DeviceName = device.FriendlyName,
            DeviceInstanceId = device.InstanceId,
            InfName = device.InfName,
            DriverVersion = device.InstalledVersionDisplay,
            TotalSizeBytes = SettingsAndHistoryStore.GetDirectorySize(targetDir),
            IsFullSystemBackup = false
        };

        var manifestPath = Path.Combine(targetDir, "backup-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(entry, JsonOptions), cancellationToken).ConfigureAwait(false);
        _logger?.Info("Backup", $"Copia creada para {device.FriendlyName} en {targetDir}");
        return (true, entry, $"Copia de seguridad guardada ({entry.SizeDisplay}).");
    }

    public async Task<(bool Succeeded, DriverBackupEntry? Entry, string Message)> ExportAllDriversAsync(
        string? customDestinationDir = null,
        CancellationToken cancellationToken = default)
    {
        var targetDir = string.IsNullOrWhiteSpace(customDestinationDir)
            ? Path.Combine(_store.BackupsDirectory, $"FullBackup_{DateTime.Now:yyyyMMdd-HHmmss}")
            : customDestinationDir;

        Directory.CreateDirectory(targetDir);

        var res = await ProcessRunner.RunAsync(
            "pnputil.exe",
            ["/export-driver", "*", targetDir],
            timeout: TimeSpan.FromMinutes(10),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var size = SettingsAndHistoryStore.GetDirectorySize(targetDir);
        if (res.ExitCode != 0 && size == 0)
        {
            return (false, null, $"Error exportando controladores (código {res.ExitCode}): {res.StandardOutput}");
        }

        var entry = new DriverBackupEntry
        {
            CreatedAt = DateTimeOffset.Now,
            Label = $"Copia completa del sistema ({Environment.MachineName})",
            DirectoryPath = targetDir,
            DeviceName = "Todos los controladores de terceros",
            InfName = "*.inf",
            DriverVersion = DateTime.Now.ToString("yyyy-MM-dd"),
            TotalSizeBytes = size,
            IsFullSystemBackup = true
        };

        var manifestPath = Path.Combine(targetDir, "backup-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(entry, JsonOptions), cancellationToken).ConfigureAwait(false);
        _logger?.Info("Backup", $"Copia completa exportada en {targetDir} ({entry.SizeDisplay})");
        return (true, entry, $"Copia completa exportada en {targetDir} ({entry.SizeDisplay}).");
    }

    public async Task<(bool Succeeded, bool RebootRequired, string Message)> RestoreBackupAsync(
        string backupDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(backupDirectory))
            return (false, false, "La carpeta de copia de seguridad no existe.");

        var currentArch = RuntimeInformation.OSArchitecture;
        var infFiles = Directory.EnumerateFiles(backupDirectory, "*.inf", SearchOption.AllDirectories).ToList();
        if (infFiles.Count == 0)
            return (false, false, "No se encontraron archivos .inf en la copia de seguridad.");

        foreach (var inf in infFiles)
        {
            var validation = InfParserAndValidator.ValidateFileForArchitecture(inf, currentArch);
            if (!validation.IsCompatible)
                return (false, false, $"Restauración bloqueada por seguridad: {Path.GetFileName(inf)} — {validation.Reason}");
        }

        var pattern = Path.Combine(backupDirectory, "*.inf");
        var res = await ProcessRunner.RunAsync(
            "pnputil.exe",
            ["/add-driver", pattern, "/subdirs", "/install"],
            timeout: TimeSpan.FromMinutes(10),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var reboot = res.ExitCode == 3010;
        var ok = res.ExitCode == 0 || res.ExitCode == 3010 || res.ExitCode == 259;
        _logger?.Info("Backup", $"Restauración desde {backupDirectory}: exit={res.ExitCode}");
        return (ok, reboot, ok
            ? (reboot ? "Copia restaurada. Se recomienda reiniciar Windows." : "Copia de seguridad restaurada correctamente.")
            : $"pnputil devolvió código {res.ExitCode}: {res.StandardOutput}");
    }
}
