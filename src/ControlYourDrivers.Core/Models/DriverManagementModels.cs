using System.Runtime.InteropServices;

namespace ControlYourDrivers.Core.Models;

public sealed class DriverBackupEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string Label { get; set; } = string.Empty;
    public string DirectoryPath { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceInstanceId { get; set; } = string.Empty;
    public string InfName { get; set; } = string.Empty;
    public string DriverVersion { get; set; } = string.Empty;
    public long TotalSizeBytes { get; set; }
    public bool IsFullSystemBackup { get; set; }

    public string SizeDisplay => TotalSizeBytes switch
    {
        <= 0 => "—",
        < 1024 * 1024 => $"{TotalSizeBytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{TotalSizeBytes / (1024.0 * 1024.0):0.#} MB",
        _ => $"{TotalSizeBytes / (1024.0 * 1024.0 * 1024.0):0.##} GB"
    };
}

public sealed class DriverStorePackage
{
    public string PublishedName { get; set; } = string.Empty; // oemXX.inf
    public string OriginalInfName { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public DateOnly? DriverDate { get; set; }
    public string DriverVersion { get; set; } = string.Empty;
    public string RepositoryFolderPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool IsCurrentlyInUse { get; set; }
    public bool IsSelectedForRemoval { get; set; }

    public string SizeDisplay => SizeBytes switch
    {
        <= 0 => "—",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:0.#} KB",
        _ => $"{SizeBytes / (1024.0 * 1024.0):0.#} MB"
    };
}

public sealed class UpdateHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceInstanceId { get; set; } = string.Empty;
    public string PreviousVersion { get; set; } = string.Empty;
    public string NewVersion { get; set; } = string.Empty;
    public DriverSourceKind Source { get; set; }
    public bool Succeeded { get; set; }
    public bool RebootRequired { get; set; }
    public int ExitCode { get; set; }
    public bool IsRollback { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class IgnoredDriverRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DeviceInstanceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string HardwareId { get; set; } = string.Empty;
    public string? IgnoredVersion { get; set; } // null => ignore entire device
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public bool IgnoreEntireDevice => string.IsNullOrWhiteSpace(IgnoredVersion);
}

public sealed class SystemInfoSummary
{
    public string ComputerName { get; set; } = Environment.MachineName;
    public string OsName { get; set; } = "Windows";
    public string OsBuild { get; set; } = Environment.OSVersion.Version.ToString();
    public Architecture OSArchitecture { get; set; } = RuntimeInformation.OSArchitecture;
    public string OemManufacturer { get; set; } = string.Empty;
    public string OemModel { get; set; } = string.Empty;
    public string SystemSku { get; set; } = string.Empty;
    public string BaseBoardManufacturer { get; set; } = string.Empty;
    public string BaseBoardProduct { get; set; } = string.Empty;
    public string BiosManufacturer { get; set; } = string.Empty;
    public string SmBiosVersion { get; set; } = string.Empty;
    public DateOnly? BiosReleaseDate { get; set; }

    private static readonly string[] GenericPlaceholders =
    [
        "system product name",
        "to be filled by o.e.m.",
        "default string",
        "sku",
        "all series",
        "system manufacturer",
        "none",
        "not specified"
    ];

    private static bool IsGenericPlaceholder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var lower = value.Trim().ToLowerInvariant();
        return GenericPlaceholders.Any(p => lower == p);
    }

    public string EffectiveManufacturer =>
        !IsGenericPlaceholder(OemManufacturer)
            ? OemManufacturer.Trim()
            : (!IsGenericPlaceholder(BaseBoardManufacturer) ? BaseBoardManufacturer.Trim() : OemManufacturer.Trim());

    public string EffectiveModel
    {
        get
        {
            if (!IsGenericPlaceholder(OemModel)) return OemModel.Trim();
            if (!IsGenericPlaceholder(BaseBoardProduct)) return BaseBoardProduct.Trim();
            if (!IsGenericPlaceholder(SystemSku)) return SystemSku.Trim();
            return OemModel.Trim();
        }
    }

    public bool IsWindows11 =>
        Environment.OSVersion.Version.Build >= 22000;

    public string ArchitectureDisplay => OSArchitecture switch
    {
        Architecture.Arm64 => "ARM64 (Windows on ARM)",
        Architecture.X64 => "x64 (AMD64)",
        _ => OSArchitecture.ToString()
    };
}
