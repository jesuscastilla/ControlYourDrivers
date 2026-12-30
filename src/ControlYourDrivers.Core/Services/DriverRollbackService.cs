using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Native;

namespace ControlYourDrivers.Core.Services;

public sealed class DriverRollbackService
{
    private readonly DriverBackupService _backupService;
    private readonly DiagnosticLogger? _logger;
    private readonly SettingsAndHistoryStore? _store;

    public DriverRollbackService(
        DriverBackupService backupService,
        DiagnosticLogger? logger = null,
        SettingsAndHistoryStore? store = null)
    {
        _backupService = backupService;
        _logger = logger;
        _store = store;
    }

    public async Task<RollbackDriverResult> RollbackDeviceAsync(
        HardwareDevice device,
        CancellationToken cancellationToken = default)
    {
        _logger?.Info("Rollback", $"Intentando DiRollbackDriver para {device.FriendlyName} ({device.InstanceId})...");
        var nativeResult = await Task.Run(() => NewDevInterop.RollbackDeviceDriver(device.InstanceId), cancellationToken)
            .ConfigureAwait(false);

        if (nativeResult.Succeeded)
        {
            RecordRollbackHistory(device, nativeResult);
            _logger?.Info("Rollback", $"Rollback nativo completado para {device.FriendlyName}.");
            return nativeResult;
        }

        var matchingBackup = _backupService.ListSavedBackups()
            .FirstOrDefault(b => !b.IsFullSystemBackup &&
                string.Equals(b.DeviceInstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase));

        if (matchingBackup is not null)
        {
            _logger?.Info("Rollback", $"Restaurando desde copia local {matchingBackup.DirectoryPath}...");
            var restored = await _backupService.RestoreBackupAsync(matchingBackup.DirectoryPath, cancellationToken)
                .ConfigureAwait(false);

            var result = new RollbackDriverResult(
                restored.Succeeded,
                restored.RebootRequired,
                restored.Succeeded ? 0 : -2,
                restored.Message);

            if (result.Succeeded)
                RecordRollbackHistory(device, result);

            return result;
        }

        return nativeResult;
    }

    private void RecordRollbackHistory(HardwareDevice device, RollbackDriverResult result)
    {
        if (_store is null) return;
        try
        {
            var history = _store.LoadHistory();
            history.Insert(0, new UpdateHistoryEntry
            {
                Timestamp = DateTimeOffset.Now,
                DeviceName = device.FriendlyName,
                DeviceInstanceId = device.InstanceId,
                PreviousVersion = device.InstalledVersionDisplay,
                NewVersion = "Rollback",
                Source = DriverSourceKind.LocalOrCustom,
                Succeeded = true,
                RebootRequired = result.RebootRequired,
                ExitCode = result.ErrorCode,
                IsRollback = true,
                Message = result.Message
            });
            _store.SaveHistory(history.Take(300).ToList());
        }
        catch (Exception ex)
        {
            _logger?.Warn("Rollback", $"No se pudo registrar el rollback en el historial: {ex.Message}");
        }
    }
}
