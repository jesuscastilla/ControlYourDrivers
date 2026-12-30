using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class DeviceSpecialClassifierTests
{
    [Fact]
    public void Classify_DetectsUefiFirmwareCapsule()
    {
        var fw = new HardwareDevice
        {
            DeviceClass = "Firmware",
            ClassGuid = DeviceSpecialClassifier.FirmwareClassGuid,
            HardwareIds = ["UEFI\\RES_{12345678-1234-1234-1234-1234567890AB}"]
        };

        DeviceSpecialClassifier.Classify(fw);
        Assert.True(fw.IsFirmwareCapsule);
        Assert.False(fw.IsDedicatedGpu);
    }

    [Fact]
    public void Classify_DetectsNvidiaAndAmdDedicatedGpus()
    {
        var nv = new HardwareDevice
        {
            DeviceClass = "Display",
            FriendlyName = "NVIDIA GeForce RTX 4080",
            HardwareIds = ["PCI\\VEN_10DE&DEV_2704&SUBSYS_000010DE"]
        };
        DeviceSpecialClassifier.Classify(nv);
        Assert.True(nv.IsDedicatedGpu);
        Assert.Equal("NVIDIA", nv.GpuVendorName);
        Assert.Equal(DeviceSpecialClassifier.NvidiaSupportUrl, nv.GpuVendorSupportUrl);

        var amd = new HardwareDevice
        {
            DeviceClass = "Display",
            FriendlyName = "AMD Radeon RX 7900 XTX",
            HardwareIds = ["PCI\\VEN_1002&DEV_744C"]
        };
        DeviceSpecialClassifier.Classify(amd);
        Assert.True(amd.IsDedicatedGpu);
        Assert.Equal("AMD", amd.GpuVendorName);
        Assert.Equal(DeviceSpecialClassifier.AmdSupportUrl, amd.GpuVendorSupportUrl);
    }
}
