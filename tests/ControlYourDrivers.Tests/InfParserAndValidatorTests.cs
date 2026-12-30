using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class InfParserAndValidatorTests
{
    private const string X64OnlyInf = """
        [Version]
        Signature="$WINDOWS NT$"
        Class=Net
        Provider=%Intel%
        DriverVer=09/15/2026,12.19.2.60

        [Manufacturer]
        %Intel%=IntelModels,NTamd64.10.0

        [IntelModels.NTamd64.10.0]
        %NIC.Desc%=InstallSection, PCI\VEN_8086&DEV_15F3&SUBSYS_00008086

        [Strings]
        Intel="Intel Corporation"
        NIC.Desc="Intel Ethernet Controller I225-V"
        """;

    private const string Arm64Inf = """
        [Version]
        Signature="$WINDOWS NT$"
        Class=Display
        Provider=%Qualcomm%
        DriverVer=11/02/2026,31.0.82.0

        [Manufacturer]
        %Qualcomm%=QcModels,NTarm64.10.0

        [QcModels.NTarm64.10.0]
        %GPU.Desc%=InstallSection, ACPI\QCOM0C11

        [Strings]
        Qualcomm="Qualcomm Incorporated"
        GPU.Desc="Qualcomm Adreno GPU"
        """;

    [Fact]
    public void ParseContent_ExtractsProviderVersionDateAndHardwareId()
    {
        var meta = InfParserAndValidator.ParseContent(X64OnlyInf);

        Assert.Equal("Intel Corporation", meta.Provider);
        Assert.Equal("Net", meta.ClassName);
        Assert.Equal("12.19.2.60", meta.VersionRaw);
        Assert.Equal(new DateOnly(2026, 9, 15), meta.DriverDate);
        Assert.Contains("PCI\\VEN_8086&DEV_15F3&SUBSYS_00008086", meta.HardwareIds);
    }

    [Fact]
    public void ValidateForArchitecture_BlocksCrossArchitectureMismatch()
    {
        // x64 INF must be rejected on ARM64
        var x64OnArm = InfParserAndValidator.ValidateForArchitecture(X64OnlyInf, Architecture.Arm64);
        Assert.False(x64OnArm.IsCompatible);

        // x64 INF must pass on X64
        var x64OnX64 = InfParserAndValidator.ValidateForArchitecture(X64OnlyInf, Architecture.X64);
        Assert.True(x64OnX64.IsCompatible);

        // ARM64 INF must pass on ARM64 and be blocked on X64
        Assert.True(InfParserAndValidator.ValidateForArchitecture(Arm64Inf, Architecture.Arm64).IsCompatible);
        Assert.False(InfParserAndValidator.ValidateForArchitecture(Arm64Inf, Architecture.X64).IsCompatible);
    }

    [Fact]
    public void HasValidAuthenticodeCertificate_AcceptsSignedBinaryAndRejectsUnsignedOrMissingFile()
    {
        var signedRuntimeBinary = typeof(object).Assembly.Location;
        Assert.True(DriverInstallerService.HasValidAuthenticodeCertificate(signedRuntimeBinary));

        var tempUnsigned = Path.Combine(Path.GetTempPath(), $"cyd-unsigned-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(tempUnsigned, [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00]);
            Assert.False(DriverInstallerService.HasValidAuthenticodeCertificate(tempUnsigned));
        }
        finally
        {
            if (File.Exists(tempUnsigned))
                File.Delete(tempUnsigned);
        }

        Assert.False(DriverInstallerService.HasValidAuthenticodeCertificate(tempUnsigned));
    }
}
