using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Native;

namespace ControlYourDrivers.Core.Services;

public sealed class DriverRollbackService
{
    private readonly DriverBackupService _backupService;
    private readonly DiagnosticLogger? _logger;

    public DriverRollbackService(DriverBackupService backupService, DiagnosticLogger? logger = null)
    {
        _backupService = backupService;
        _logger = logger;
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

            return new RollbackDriverResult(
                restored.Succeeded,
                restored.RebootRequired,
                restored.Succeeded ? 0 : -2,
                restored.Message);
        }

        return nativeResult;
    }
}
