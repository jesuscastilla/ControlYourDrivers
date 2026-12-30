using ControlYourDrivers.Core.Models;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class HardwareDeviceStateTests
{
    [Fact]
    public void HasProblemOrMissingDriver_IgnoresHealthyVirtualBluetoothAndDisabledDevices()
    {
        var healthyVirtualBt = new HardwareDevice
        {
            InstanceId = "BTHENUM\\{DF21FE2C-2515-4FDB-8886-F12C4D67927C}\\8&1",
            FriendlyName = "GFPS RFCOMM",
            ConfigManagerErrorCode = 0,
            InfName = string.Empty
        };
        Assert.False(healthyVirtualBt.HasProblemOrMissingDriver);

        var disabledByUser = new HardwareDevice
        {
            InstanceId = "PCI\\VEN_8086&DEV_43F0\\1",
            ConfigManagerErrorCode = 22
        };
        Assert.True(disabledByUser.IsDisabledDevice);
        Assert.False(disabledByUser.HasProblemOrMissingDriver);

        var missingDriver = new HardwareDevice
        {
            InstanceId = "PCI\\VEN_1234&DEV_5678\\1",
            ConfigManagerErrorCode = 28
        };
        Assert.True(missingDriver.HasProblemOrMissingDriver);
    }

    [Fact]
    public void SystemInfoSummary_FallsBackToBaseBoardWhenOemModelIsGeneric()
    {
        var info = new SystemInfoSummary
        {
            OemManufacturer = "ASUS",
            OemModel = "System Product Name",
            SystemSku = "SKU",
            BaseBoardManufacturer = "ASUSTeK COMPUTER INC.",
            BaseBoardProduct = "PRIME Z590-P WIFI"
        };

        Assert.Equal("ASUS", info.EffectiveManufacturer);
        Assert.Equal("PRIME Z590-P WIFI", info.EffectiveModel);
    }
}
