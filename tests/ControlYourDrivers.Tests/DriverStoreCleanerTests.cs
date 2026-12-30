using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class DriverStoreCleanerTests
{
    [Fact]
    public void BuildDriverStorePackages_NeverMarksActiveInfAsOrphaned_LocalizedOutput()
    {
        // Simulated Spanish pnputil /enum-drivers output
        const string localizedOutput = """
            Utilidad PnP de Microsoft

            Nombre publicado:     oem10.inf
            Nombre original:      nv_dispi.inf
            Nombre de proveedor:  NVIDIA

            Nombre publicado:     oem22.inf
            Nombre original:      old_audio.inf
            Nombre de proveedor:  Realtek
            """;

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem10.inf" };
        var tempInfDir = Path.Combine(Path.GetTempPath(), $"cyd-test-inf-{Guid.NewGuid():N}");
        var tempRepoDir = Path.Combine(Path.GetTempPath(), $"cyd-test-repo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempInfDir);
        Directory.CreateDirectory(Path.Combine(tempRepoDir, "old_audio.inf_amd64_12345"));
        File.WriteAllBytes(Path.Combine(tempRepoDir, "old_audio.inf_amd64_12345", "audio.sys"), new byte[4096]);

        try
        {
            var pkgs = DriverStoreCleanerService.BuildDriverStorePackages(localizedOutput, active, tempInfDir, tempRepoDir);
            Assert.Equal(2, pkgs.Count);

            var activePkg = pkgs.Single(p => p.PublishedName == "oem10.inf");
            Assert.True(activePkg.IsCurrentlyInUse);
            Assert.False(activePkg.IsSelectedForRemoval);

            var orphanPkg = pkgs.Single(p => p.PublishedName == "oem22.inf");
            Assert.False(orphanPkg.IsCurrentlyInUse);
            Assert.True(orphanPkg.IsSelectedForRemoval);
            Assert.Equal(4096, orphanPkg.SizeBytes);
        }
        finally
        {
            if (Directory.Exists(tempInfDir)) Directory.Delete(tempInfDir, true);
            if (Directory.Exists(tempRepoDir)) Directory.Delete(tempRepoDir, true);
        }
    }
}
