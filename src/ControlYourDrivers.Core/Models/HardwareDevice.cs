namespace ControlYourDrivers.Core.Models;

public enum DriverSourceKind
{
    WindowsUpdate = 0,
    OemOfficial = 1,
    IntelOfficial = 2,
    NvidiaOfficial = 3,
    MicrosoftCatalog = 4,
    SdioCommunity = 5,
    LocalOrCustom = 6
}

public enum DriverUpdateState
{
    UpToDate = 0,
    UpdateAvailable = 1,
    MissingOrProblem = 2,
    FirmwareUpdateAvailable = 3,
    Ignored = 4
}

public sealed class HardwareDevice
{
    public string InstanceId { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string DeviceClass { get; set; } = string.Empty;
    public string ClassGuid { get; set; } = string.Empty;
    public IReadOnlyList<string> HardwareIds { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> CompatibleIds { get; set; } = Array.Empty<string>();
    public string InstalledVersionRaw { get; set; } = string.Empty;
    public Version? InstalledVersion { get; set; }
    public DateOnly? InstalledDate { get; set; }
    public string InfName { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public bool IsSigned { get; set; }
    public string Signer { get; set; } = string.Empty;
    public int ConfigManagerErrorCode { get; set; }
    public bool IsFirmwareCapsule { get; set; }
    public bool IsDedicatedGpu { get; set; }
    public string? GpuVendorName { get; set; }
    public string? GpuVendorSupportUrl { get; set; }

    public DriverCandidate? BestCandidate { get; set; }
    public List<DriverCandidate> AllCandidates { get; set; } = [];
    public DriverUpdateState State { get; set; } = DriverUpdateState.UpToDate;
    public bool IsSelectedForUpdate { get; set; }

    public bool IsDisabledDevice => ConfigManagerErrorCode == 22;

    public bool HasProblemOrMissingDriver =>
        ConfigManagerErrorCode != 0 && ConfigManagerErrorCode != 22;

    public string PrimaryHardwareId =>
        HardwareIds.Count > 0 ? HardwareIds[0] : InstanceId;

    public string InstalledVersionDisplay =>
        !string.IsNullOrWhiteSpace(InstalledVersionRaw)
            ? InstalledVersionRaw
            : InstalledVersion?.ToString() ?? "—";

    public string InstalledDateDisplay =>
        InstalledDate?.ToString("yyyy-MM-dd") ?? "—";
}
