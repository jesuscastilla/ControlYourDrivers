using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class DriverVersionComparerTests
{
    [Fact]
    public void ParseVersion_HandlesFourPartsAndThreeParts()
    {
        var v4 = DriverVersionComparer.ParseVersion("32.0.15.6636");
        var v3 = DriverVersionComparer.ParseVersion("10.0.26100");
        Assert.Equal(new Version(32, 0, 15, 6636), v4);
        Assert.Equal(new Version(10, 0, 26100, 0), v3);
    }

    [Fact]
    public void CompareCandidates_SelectsAbsoluteLatestAcrossAllSources()
    {
        var wua = new DriverCandidate { Source = DriverSourceKind.WindowsUpdate, VersionRaw = "31.0.10.1000", DriverDate = new DateOnly(2025, 1, 1) };
        var sdio = new DriverCandidate { Source = DriverSourceKind.SdioCommunity, VersionRaw = "32.0.15.6636", DriverDate = new DateOnly(2026, 5, 1) };
        var oem = new DriverCandidate { Source = DriverSourceKind.OemOfficial, VersionRaw = "32.0.15.6636", DriverDate = new DateOnly(2026, 5, 1) };

        Assert.True(DriverVersionComparer.CompareCandidates(sdio, wua) > 0);
        // Same version & date -> official OEM wins tie-breaker over SDIO
        Assert.True(DriverVersionComparer.CompareCandidates(oem, sdio) > 0);
    }

    [Fact]
    public void IsCandidateNewerThanInstalled_ReturnsTrueForMissingDriver()
    {
        var missing = new HardwareDevice { InstanceId = "PCI\\VEN_10DE&DEV_2684\\1", ConfigManagerErrorCode = 28 };
        var cand = new DriverCandidate { Source = DriverSourceKind.MicrosoftCatalog, VersionRaw = "1.0.0.1" };
        Assert.True(DriverVersionComparer.IsCandidateNewerThanInstalled(missing, cand));
    }

    [Fact]
    public void IsCandidateNewerThanInstalled_PrefersVersionOverDate()
    {
        var installed = new HardwareDevice
        {
            InstanceId = "PCI\\VEN_8086&DEV_7A4C\\1",
            InfName = "oem12.inf",
            InstalledVersionRaw = "10.1.1.5",
            InstalledVersion = new Version(10, 1, 1, 5),
            InstalledDate = new DateOnly(2025, 1, 10)
        };
        var sameVersionNewerDate = new DriverCandidate
        {
            Source = DriverSourceKind.WindowsUpdate,
            VersionRaw = "10.1.1.5",
            ParsedVersion = new Version(10, 1, 1, 5),
            DriverDate = new DateOnly(2026, 3, 15)
        };

        Assert.False(DriverVersionComparer.IsCandidateNewerThanInstalled(installed, sameVersionNewerDate));

        var higherVersionOlderDate = new DriverCandidate
        {
            Source = DriverSourceKind.WindowsUpdate,
            VersionRaw = "10.1.1.6",
            ParsedVersion = new Version(10, 1, 1, 6),
            DriverDate = new DateOnly(2024, 3, 15)
        };
        Assert.True(DriverVersionComparer.IsCandidateNewerThanInstalled(installed, higherVersionOlderDate));
    }

    [Fact]
    public void IsCandidateNewerThanInstalled_UsesDateWhenVersionsCannotBeCompared()
    {
        var installed = new HardwareDevice
        {
            InstanceId = "PCI\\VEN_8086&DEV_7A4C\\1",
            InfName = "oem12.inf",
            InstalledVersionRaw = "unknown",
            InstalledDate = new DateOnly(2025, 1, 10)
        };
        var candidate = new DriverCandidate
        {
            Source = DriverSourceKind.WindowsUpdate,
            VersionRaw = "unknown",
            DriverDate = new DateOnly(2026, 3, 15)
        };

        Assert.True(DriverVersionComparer.IsCandidateNewerThanInstalled(installed, candidate));
    }

    [Fact]
    public void SelectBestCandidate_RejectsOlderVersions()
    {
        var dev = new HardwareDevice
        {
            InstanceId = "PCI\\VEN_10EC&DEV_8125\\1",
            InfName = "oem5.inf",
            InstalledVersionRaw = "1125.21.903.2024",
            InstalledVersion = new Version(1125, 21, 903, 2024)
        };
        var older = new DriverCandidate { Source = DriverSourceKind.WindowsUpdate, VersionRaw = "1125.10.100.2023" };
        var newer = new DriverCandidate { Source = DriverSourceKind.MicrosoftCatalog, VersionRaw = "1125.25.101.2026" };

        var best = DriverVersionComparer.SelectBestCandidate(dev, [older, newer]);
        Assert.NotNull(best);
        Assert.Equal("1125.25.101.2026", best.VersionRaw);
    }
}
