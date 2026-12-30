using ControlYourDrivers.Core.Providers;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class SdioOutputParserTests
{
    [Fact]
    public void ParseMatcherLogOutput_ParsesReal14ColumnSdioMatcherBlock()
    {
        const string realLog = """
            {matcher_print[devices=231,hwids=599]
            DeviceInfo
              Name:         Intel(R) Dynamic Application Loader Host Interface
              Status:       Driver is running
            DriverInfo
              Name:     Intel(R) Dynamic Application Loader Host Interface
              Provider: Intel
              Date:     24/11/2025
              Version:  1.46.2024.221
              HWID:     SWC\3C4852D6-D47B-4F46-B05E-B5EDC1AA440E
              altsectscore | score | date | decorscore | markerscore | status | drvsection | packname | infcrc | inffile | manuf | version | HWID | drvdesc
              2 | 00FF0000 | 04/19/2026 | 164 | 21 |  22 | intel.ntamd64.10.0...16299 | drivers\DP_Chipset_26111.7z |    34F23| Intel\FORCED\DAL\10x64\1.48.2026.0223\DAL.inf | Intel | 1.48.2026.223 | SWC\3C4852D6-D47B-4F46-B05E-B5EDC1AA440E | Intel(R) Dynamic Application Loader Host Interface
              2 | 00FF0000 | 07/11/2023 | 164 | 21 |  82 | intel.ntamd64.10.0...16299 | drivers\DP_Chipset_26111.7z |    12A11| Intel\FORCED\DAL\10x64\1.44.2023.0711\DAL.inf | Intel | 1.44.2023.711 | SWC\3C4852D6-D47B-4F46-B05E-B5EDC1AA440E | Intel(R) Dynamic Application Loader Host Interface
            }matcher_print
            """;

        var entries = SdioHeadlessProvider.ParseMatcherLogOutput(realLog);
        Assert.Single(entries);
        Assert.Equal("SWC\\3C4852D6-D47B-4F46-B05E-B5EDC1AA440E", entries[0].HardwareId);
        Assert.Equal("1.48.2026.223", entries[0].AvailableVersionRaw);
        Assert.Equal("DP_Chipset_26111.7z", entries[0].PackName);
        Assert.Equal("Intel\\FORCED\\DAL\\10x64\\1.48.2026.0223\\DAL.inf", entries[0].InfPath);
        Assert.Equal("Intel", entries[0].Manufacturer);
        Assert.Equal("chipset", entries[0].Category);
    }

    [Fact]
    public void ParseDeviceListOutput_ParsesTabDelimitedAndPlainLines()
    {
        const string output = """
            # SDIO device list
            Realtek Gaming 2.5GbE Family Controller	PCI\VEN_10EC&DEV_8125&SUBSYS_123410EC	1125.25.101.2026	2026-08-20	DP_LAN_Realtek_26080.7z	lan	rt640x64.inf
            NVIDIA GeForce RTX 4080 PCI\VEN_10DE&DEV_2704 32.0.15.6636 2026-10-01 DP_Video_nVIDIA-NT_26100.7z
            """;

        var entries = SdioHeadlessProvider.ParseDeviceListOutput(output);
        Assert.Equal(2, entries.Count);
        Assert.Equal("DP_LAN_Realtek_26080.7z", entries[0].PackName);
        Assert.Equal("video", entries[1].Category);
    }
}
