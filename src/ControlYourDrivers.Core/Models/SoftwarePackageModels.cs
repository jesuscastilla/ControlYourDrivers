namespace ControlYourDrivers.Core.Models;

public enum SoftwarePackageSource
{
    Winget = 0,
    MicrosoftStore = 1,
    UwpSystemStore = 2
}

public sealed class SoftwareUpdateItem
{
    public string Name { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string InstalledVersion { get; set; } = string.Empty;
    public string AvailableVersion { get; set; } = string.Empty;
    public string RawSource { get; set; } = "winget";
    public SoftwarePackageSource SourceKind { get; set; } = SoftwarePackageSource.Winget;
    public bool RequiresExplicitTargeting { get; set; }
    public bool IsUnknownInstalledVersion { get; set; }
    public bool IsPinned { get; set; }
    public bool IsHardwareCompanionApp { get; set; }
    public bool IsSelectedForUpdate { get; set; }

    public string SourceBadgeLabel => SourceKind switch
    {
        SoftwarePackageSource.MicrosoftStore => "Microsoft Store",
        SoftwarePackageSource.UwpSystemStore => "UWP Store",
        _ => "WinGet (Win32)"
    };

    public string VersionTransitionDisplay =>
        $"{(string.IsNullOrWhiteSpace(InstalledVersion) ? "—" : InstalledVersion)} → {(string.IsNullOrWhiteSpace(AvailableVersion) ? "—" : AvailableVersion)}";
}

public sealed class InstalledUwpAppItem
{
    public string DisplayName { get; set; } = string.Empty;
    public string PackageName { get; set; } = string.Empty;
    public string PackageFamilyName { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public bool IsHardwareCompanionApp { get; set; }
}

public sealed class SoftwareScanResult
{
    public IReadOnlyList<SoftwareUpdateItem> UpgradablePackages { get; init; } = [];
    public IReadOnlyList<InstalledUwpAppItem> InstalledUwpApps { get; init; } = [];
    public bool IsWingetAvailable { get; init; }
    public string WingetVersion { get; init; } = string.Empty;
    public string StatusMessage { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }

    public int Win32UpdatesCount => UpgradablePackages.Count(p => p.SourceKind == SoftwarePackageSource.Winget);
    public int StoreUpdatesCount => UpgradablePackages.Count(p => p.SourceKind == SoftwarePackageSource.MicrosoftStore);
    public int TotalUpdatesCount => UpgradablePackages.Count;
    public int HardwareCompanionUwpCount => InstalledUwpApps.Count(a => a.IsHardwareCompanionApp);
}
