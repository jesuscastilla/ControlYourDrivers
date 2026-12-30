using ControlYourDrivers.Core.Matching;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class HardwareIdNormalizerTests
{
    [Fact]
    public void BuildProgressiveSearchKeys_ExpandsPciAndStripsRev()
    {
        var keys = HardwareIdNormalizer.BuildProgressiveSearchKeys(
            ["pci\\ven_10de&dev_2684&subsys_16a110de&rev_a1"]);

        Assert.Equal("PCI\\VEN_10DE&DEV_2684&SUBSYS_16A110DE", keys[0]);
        Assert.Contains("PCI\\VEN_10DE&DEV_2684", keys);
    }

    [Fact]
    public void BuildProgressiveSearchKeys_ExpandsUsbMultiInterface()
    {
        var keys = HardwareIdNormalizer.BuildProgressiveSearchKeys(
            ["USB\\VID_046D&PID_C547&MI_00"]);

        Assert.Contains("USB\\VID_046D&PID_C547&MI_00", keys);
        Assert.Contains("USB\\VID_046D&PID_C547", keys);
    }

    [Fact]
    public void BuildProgressiveSearchKeys_SkipsPureVirtualRootIds()
    {
        var keys = HardwareIdNormalizer.BuildProgressiveSearchKeys(
            ["ROOT\\SYSTEM", "STORAGE\\VOLUME", "SWD\\PRINTENUM\\LOCAL"]);

        Assert.Empty(keys);
    }

    [Fact]
    public void HardwareIdsMatch_DistinguishesExactVsCompatible()
    {
        var devHw = new[] { "PCI\\VEN_8086&DEV_7A4C&SUBSYS_00018086&REV_11" };
        var devComp = new[] { "PCI\\VEN_8086&CC_020000" };

        Assert.True(HardwareIdNormalizer.HardwareIdsMatch("PCI\\VEN_8086&DEV_7A4C&SUBSYS_00018086", devHw, devComp, out var exact1));
        Assert.True(exact1);

        Assert.True(HardwareIdNormalizer.HardwareIdsMatch("PCI\\VEN_8086&DEV_7A4C", devHw, devComp, out var exact2));
        Assert.False(exact2);

        Assert.True(HardwareIdNormalizer.HardwareIdsMatch("PCI\\VEN_8086&CC_020000", devHw, devComp, out var exact3));
        Assert.False(exact3);
    }
}
