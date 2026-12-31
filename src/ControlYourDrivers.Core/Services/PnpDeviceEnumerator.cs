using System.Management;
using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Services;

public interface IPnpDeviceEnumerator
{
    Task<SystemInfoSummary> GetSystemInfoAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HardwareDevice>> EnumerateDevicesAsync(CancellationToken cancellationToken = default);
}

public sealed class PnpDeviceEnumerator : IPnpDeviceEnumerator
{
    private readonly DiagnosticLogger? _logger;

    public PnpDeviceEnumerator(DiagnosticLogger? logger = null)
    {
        _logger = logger;
    }

    public Task<SystemInfoSummary> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var info = new SystemInfoSummary
            {
                ComputerName = Environment.MachineName,
                OSArchitecture = RuntimeInformation.OSArchitecture,
                OsBuild = Environment.OSVersion.Version.ToString()
            };

            try
            {
                using var osSearcher = new ManagementObjectSearcher("SELECT Caption, BuildNumber, Version FROM Win32_OperatingSystem");
                foreach (ManagementObject obj in osSearcher.Get())
                {
                    info.OsName = obj["Caption"]?.ToString()?.Trim() ?? info.OsName;
                    info.OsBuild = obj["BuildNumber"]?.ToString()?.Trim() ?? info.OsBuild;
                    break;
                }
            }
            catch (Exception ex) { _logger?.Warn("PnP", $"Error leyendo Win32_OperatingSystem: {ex.Message}"); }

            try
            {
                using var csSearcher = new ManagementObjectSearcher("SELECT Manufacturer, Model, SystemSKUNumber FROM Win32_ComputerSystem");
                foreach (ManagementObject obj in csSearcher.Get())
                {
                    info.OemManufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? string.Empty;
                    info.OemModel = obj["Model"]?.ToString()?.Trim() ?? string.Empty;
                    info.SystemSku = obj["SystemSKUNumber"]?.ToString()?.Trim() ?? string.Empty;
                    break;
                }
            }
            catch (Exception ex) { _logger?.Warn("PnP", $"Error leyendo Win32_ComputerSystem: {ex.Message}"); }

            try
            {
                using var bbSearcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
                foreach (ManagementObject obj in bbSearcher.Get())
                {
                    info.BaseBoardManufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? string.Empty;
                    info.BaseBoardProduct = obj["Product"]?.ToString()?.Trim() ?? string.Empty;
                    break;
                }
            }
            catch (Exception ex) { _logger?.Warn("PnP", $"Error leyendo Win32_BaseBoard: {ex.Message}"); }

            return info;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<HardwareDevice>> EnumerateDevicesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<HardwareDevice>>(() =>
        {
            var devicesById = new Dictionary<string, HardwareDevice>(StringComparer.OrdinalIgnoreCase);

            // Step 1: Enumerate all present PnP entities (catches driverless/problem devices too)
            try
            {
                using var entitySearcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, Name, Manufacturer, PNPClass, ClassGuid, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity");

                foreach (ManagementObject obj in entitySearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var instanceId = obj["DeviceID"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(instanceId) ||
                        instanceId.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var hwIds = ReadStringArray(obj["HardwareID"]);
                    var compIds = ReadStringArray(obj["CompatibleID"]);
                    var errorCode = 0;
                    if (obj["ConfigManagerErrorCode"] is not null)
                        int.TryParse(obj["ConfigManagerErrorCode"].ToString(), out errorCode);

                    var dev = new HardwareDevice
                    {
                        InstanceId = instanceId,
                        FriendlyName = obj["Name"]?.ToString()?.Trim() ?? instanceId,
                        Manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? string.Empty,
                        DeviceClass = obj["PNPClass"]?.ToString()?.Trim() ?? string.Empty,
                        ClassGuid = obj["ClassGuid"]?.ToString()?.Trim() ?? string.Empty,
                        HardwareIds = hwIds,
                        CompatibleIds = compIds,
                        ConfigManagerErrorCode = errorCode
                    };

                    devicesById[instanceId] = dev;
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("PnP", "Error enumerando Win32_PnPEntity", ex);
            }

            // Step 2: Enrich with signed driver metadata (version, date, InfName, signer)
            try
            {
                using var driverSearcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, DeviceName, Manufacturer, DeviceClass, ClassGuid, HardWareID, CompatID, DriverVersion, DriverDate, InfName, DriverProviderName, IsSigned, Signer FROM Win32_PnPSignedDriver");

                foreach (ManagementObject obj in driverSearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var instanceId = obj["DeviceID"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(instanceId) ||
                        instanceId.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!devicesById.TryGetValue(instanceId, out var dev))
                    {
                        var hwIdSingle = obj["HardWareID"]?.ToString();
                        var compatSingle = obj["CompatID"]?.ToString();
                        dev = new HardwareDevice
                        {
                            InstanceId = instanceId,
                            FriendlyName = obj["DeviceName"]?.ToString()?.Trim() ?? instanceId,
                            HardwareIds = string.IsNullOrWhiteSpace(hwIdSingle) ? [] : [hwIdSingle],
                            CompatibleIds = string.IsNullOrWhiteSpace(compatSingle) ? [] : [compatSingle]
                        };
                        devicesById[instanceId] = dev;
                    }

                    if (string.IsNullOrWhiteSpace(dev.DeviceClass))
                        dev.DeviceClass = obj["DeviceClass"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(dev.ClassGuid))
                        dev.ClassGuid = obj["ClassGuid"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(dev.Manufacturer))
                        dev.Manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? string.Empty;

                    dev.InstalledVersionRaw = obj["DriverVersion"]?.ToString()?.Trim() ?? string.Empty;
                    dev.InstalledVersion = DriverVersionComparer.ParseVersion(dev.InstalledVersionRaw);
                    dev.InstalledDate = ParseWmiDate(obj["DriverDate"]?.ToString());
                    dev.InfName = obj["InfName"]?.ToString()?.Trim() ?? string.Empty;
                    dev.ProviderName = obj["DriverProviderName"]?.ToString()?.Trim() ?? string.Empty;
                    dev.Signer = obj["Signer"]?.ToString()?.Trim() ?? string.Empty;
                    if (obj["IsSigned"] is bool isSigned)
                        dev.IsSigned = isSigned;
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("PnP", "Error enumerando Win32_PnPSignedDriver", ex);
            }

            foreach (var dev in devicesById.Values)
            {
                DeviceSpecialClassifier.Classify(dev);
                if (dev.HasProblemOrMissingDriver)
                    dev.State = DriverUpdateState.MissingOrProblem;
            }

            var result = devicesById.Values
                .OrderByDescending(d => d.HasProblemOrMissingDriver)
                .ThenBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _logger?.Info("PnP", $"Enumerados {result.Count} dispositivos PnP.");
            return result;
        }, cancellationToken);
    }

    private static IReadOnlyList<string> ReadStringArray(object? raw)
    {
        if (raw is string[] arr)
            return arr.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (raw is string single && !string.IsNullOrWhiteSpace(single))
            return [single.Trim()];
        return Array.Empty<string>();
    }

    public static string? TryQueryLiveDriverVersion(string deviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
            return null;

        try
        {
            var escaped = deviceInstanceId.Replace(@"\", @"\\").Replace("'", @"\'");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT DriverVersion FROM Win32_PnPSignedDriver WHERE DeviceID = '{escaped}'");
            foreach (ManagementObject obj in searcher.Get())
            {
                var ver = obj["DriverVersion"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(ver))
                    return ver;
            }
        }
        catch { /* Non-fatal live verification helper */ }
        return null;
    }

    private static DateOnly? ParseWmiDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            var dt = ManagementDateTimeConverter.ToDateTime(raw);
            return DateOnly.FromDateTime(dt);
        }
        catch
        {
            return DriverVersionComparer.ParseDriverDate(raw);
        }
    }
}
