using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class SoftwareUpdateServiceTests
{
    [Fact]
    public void ParseWingetUpgradeOutput_ParsesSpanishMultiTableAndExplicitTargeting()
    {
        const string output = """
            -\|/ 
            Nombre            Id                        Versión Disponible Origen
            ---------------------------------------------------------------------
            DiskGenius V6.0.1 Eassos.DiskGenius         Unknown 6.3.0      winget
            Epson Scan 2      EPSON.EpsonScan2          Unknown 6.7.89.1   winget
            OpenAL            CreativeTechnology.OpenAL Unknown 1.1        winget
            4 actualizaciones disponibles.

            Los siguientes paquetes tienen una actualización disponible, pero requieren un destino explícito para la actualización:
            Nombre         Id                   Versión Disponible Origen
            -------------------------------------------------------------
            Android Studio Google.AndroidStudio 2026.2  2026.2.3.7 winget
            """;

        var items = SoftwareUpdateService.ParseWingetUpgradeOutput(output);
        Assert.Equal(4, items.Count);

        var windowsLineEndingItems = SoftwareUpdateService.ParseWingetUpgradeOutput(
            output.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(items.Select(i => i.PackageId), windowsLineEndingItems.Select(i => i.PackageId));

        var dg = items.Single(i => i.PackageId == "Eassos.DiskGenius");
        Assert.True(dg.IsUnknownInstalledVersion);
        Assert.False(dg.IsSelectedForUpdate);
        Assert.False(dg.RequiresExplicitTargeting);
        Assert.Equal(SoftwarePackageSource.Winget, dg.SourceKind);

        var studio = items.Single(i => i.PackageId == "Google.AndroidStudio");
        Assert.True(studio.RequiresExplicitTargeting);
        Assert.False(studio.IsUnknownInstalledVersion);
        Assert.True(studio.IsSelectedForUpdate);
        Assert.Equal("2026.2", studio.InstalledVersion);
        Assert.Equal("2026.2.3.7", studio.AvailableVersion);
    }

    [Fact]
    public void ParseWingetUpgradeOutput_ParsesEnglishAndMsStorePackages()
    {
        const string output = "   \rName             Id            Version      Available     Source\n" +
                              "----------------------------------------------------------------\n" +
                              "WhatsApp         9NKSQGP7F2NH  2.2649.103.0 2.2650.10.0   msstore\n" +
                              "7-Zip 24.09      7zip.7zip     24.09        26.00         winget\n" +
                              "2 upgrades available.\n";

        var items = SoftwareUpdateService.ParseWingetUpgradeOutput(output);
        Assert.Equal(2, items.Count);

        var wa = items.Single(i => i.PackageId == "9NKSQGP7F2NH");
        Assert.Equal(SoftwarePackageSource.MicrosoftStore, wa.SourceKind);
        Assert.Equal("Microsoft Store", wa.SourceBadgeLabel);

        var sz = items.Single(i => i.PackageId == "7zip.7zip");
        Assert.Equal(SoftwarePackageSource.Winget, sz.SourceKind);
        Assert.Equal("24.09 → 26.00", sz.VersionTransitionDisplay);
    }

    [Fact]
    public void ClassifyHardwareCompanion_DetectsDriverCompanionUwpApps()
    {
        Assert.True(SoftwareUpdateService.ClassifyHardwareCompanion("Realtek Audio Control", "RealtekSemiconductorCorp.RealtekAudioControl_dt26b99r8h520"));
        Assert.True(SoftwareUpdateService.ClassifyHardwareCompanion("Samsung Magician", "XPDDT99J9GKB5C"));
        Assert.True(SoftwareUpdateService.ClassifyHardwareCompanion("Intel Graphics Command Center", "AppUp.IntelGraphicsExperience_8j3eq9eme6ctt"));
        Assert.False(SoftwareUpdateService.ClassifyHardwareCompanion("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm"));
    }

    [Fact]
    public async Task SoftwareUpdateService_EnumeratesLiveUwpStoreAppsAndResolvesWinget()
    {
        var winget = SoftwareUpdateService.ResolveWingetExecutable();
        Assert.False(string.IsNullOrWhiteSpace(winget));

        var service = new SoftwareUpdateService();
        var apps = await service.EnumerateInstalledStoreUwpAppsAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(apps);
        Assert.NotEmpty(apps);
    }
}
