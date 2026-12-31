using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class DriverInstallerMatchingTests
{
    private const string SampleX64InfHeader = """
        [Version]
        Signature="$WINDOWS NT$"
        Class=Net
        Provider=%Intel%

        [Manufacturer]
        %Intel% = Intel.NTamd64

        [Intel.NTamd64]
        """;

    [Fact]
    public void FindMatchingInfsForDevice_SelectsExactHardwareIdInf_AndSkipsDisableSpecialConfigs()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"cyd-inf-match-{Guid.NewGuid():N}");
        var driversDir = Path.Combine(tmpDir, "UWD", "Win64", "Drivers");
        var specialDir = Path.Combine(tmpDir, "UWD", "Win64", "Utilities", "Special Configs");
        Directory.CreateDirectory(driversDir);
        Directory.CreateDirectory(specialDir);

        try
        {
            var netwtw08 = Path.Combine(driversDir, "Netwtw08.inf");
            File.WriteAllText(netwtw08, SampleX64InfHeader + "\n%Dev% = Inst, PCI\\VEN_8086&DEV_2725\n");

            var netwtw6e = Path.Combine(driversDir, "Netwtw6e.inf");
            File.WriteAllText(netwtw6e, SampleX64InfHeader + "\n%Dev% = Inst, PCI\\VEN_8086&DEV_51F0\n");

            var disable11be = Path.Combine(specialDir, "WifiDrv16Disable11BE.inf");
            File.WriteAllText(disable11be, SampleX64InfHeader + "\n%Dev% = Inst, PCI\\VEN_8086&DEV_2725\n");

            var device = new HardwareDevice
            {
                InstanceId = @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086&REV_1A\4&1234&0&00E0",
                FriendlyName = "Intel(R) Wi-Fi 6E AX210 160MHz",
                DeviceClass = "Net",
                HardwareIds =
                [
                    @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086&REV_1A",
                    @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086",
                    @"PCI\VEN_8086&DEV_2725"
                ],
                ConfigManagerErrorCode = 0
            };

            var result = DriverInstallerService.FindMatchingInfsForDevice(tmpDir, device, Architecture.X64);

            Assert.Single(result.InfPaths);
            Assert.Equal(Path.GetFullPath(netwtw08), Path.GetFullPath(result.InfPaths[0]));
            Assert.Equal(Path.GetFullPath(netwtw08), Path.GetFullPath(result.PrimaryMatchedInf!));
            Assert.Equal(@"PCI\VEN_8086&DEV_2725", result.MatchedDeviceHardwareId);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void FindMatchingInfsForDevice_DoesNotReturnCompatibleIdForForceBind()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"cyd-inf-compat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);

        try
        {
            var compatInf = Path.Combine(tmpDir, "generic_usb.inf");
            File.WriteAllText(compatInf, SampleX64InfHeader + "\n%Dev% = Inst, USB\\CLASS_FF&SUBCLASS_01\n");

            var device = new HardwareDevice
            {
                InstanceId = @"USB\VID_1234&PID_5678\0001",
                FriendlyName = "Dispositivo desconocido",
                HardwareIds = [@"USB\VID_1234&PID_5678&REV_0100", @"USB\VID_1234&PID_5678"],
                CompatibleIds = [@"USB\CLASS_FF&SUBCLASS_01"],
                ConfigManagerErrorCode = 28 // Missing driver
            };

            var result = DriverInstallerService.FindMatchingInfsForDevice(tmpDir, device, Architecture.X64);

            Assert.Single(result.InfPaths);
            Assert.Equal(Path.GetFullPath(compatInf), Path.GetFullPath(result.InfPaths[0]));
            Assert.Null(result.MatchedDeviceHardwareId);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }
}
