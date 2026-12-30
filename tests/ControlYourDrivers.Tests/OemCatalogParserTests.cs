using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Providers;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class OemCatalogParserTests
{
    [Fact]
    public void ParseLenovoCatalogXml_FiltersByMachineTypeAndOs()
    {
        const string xml = """
            <ModelList>
              <Model name="ThinkPad T14s Gen 6 ARM64">
                <Types><Type>21N1</Type><Type>21N2</Type></Types>
                <SCCM os="win11" version="1.0.2.0" date="2026-09-01">https://download.lenovo.com/tp_t14s_arm64_win11.exe</SCCM>
              </Model>
              <Model name="ThinkPad X1 Carbon">
                <Types><Type>21KC</Type></Types>
                <SCCM os="win11" version="2.0.0.0" date="2026-09-01">https://download.lenovo.com/tp_x1_win11.exe</SCCM>
              </Model>
            </ModelList>
            """;

        var list = OemCatalogProvider.ParseLenovoCatalogXml(xml, "21N1", isWindows11: true);
        Assert.Single(list);
        Assert.Equal("Lenovo", list[0].Vendor);
        Assert.Equal("ARM64", list[0].ArchitectureToken);
    }

    [Fact]
    public void ParseDellCatalogXml_FiltersByModelAndArchitecture()
    {
        const string xml = """
            <Manifest baseLocation="downloads.dell.com">
              <SoftwareComponent path="FOLDER1/Intel-WiFi-x64.exe" vendorVersion="23.90.0.8" releaseDate="2026-08-10" size="50000000">
                <Name><Display>Intel Wi-Fi Driver</Display></Name>
                <ComponentType value="DRVR" />
                <Category value="Network" />
                <SupportedSystems><Brand><Model systemID="0A25">Latitude 7450</Model></Brand></SupportedSystems>
              </SoftwareComponent>
              <SoftwareComponent path="FOLDER2/Qualcomm-WLAN-ARM64.exe" vendorVersion="3.0.1.9" releaseDate="2026-09-10" size="25000000">
                <Name><Display>Qualcomm WLAN ARM64 Driver</Display></Name>
                <ComponentType value="DRVR" />
                <Category value="Network" />
                <SupportedSystems><Brand><Model systemID="0C99">XPS 13 ARM64</Model></Brand></SupportedSystems>
              </SoftwareComponent>
            </Manifest>
            """;

        var x64 = OemCatalogProvider.ParseDellCatalogXml(xml, "Latitude 7450", Architecture.X64);
        Assert.Single(x64);
        Assert.Equal("23.90.0.8", x64[0].VersionRaw);

        var arm = OemCatalogProvider.ParseDellCatalogXml(xml, "XPS 13", Architecture.Arm64);
        Assert.Single(arm);
        Assert.Equal("ARM64", arm[0].ArchitectureToken);
    }

    [Fact]
    public void ParseHpCatalogXml_ExtractsSoftPaqEntries()
    {
        const string xml = """
            <HPClientCatalog>
              <SoftPaq>
                <Name>HP Audio Driver</Name>
                <Version>6.0.9700.1</Version>
                <Category>Audio</Category>
                <DateReleased>2026-07-12</DateReleased>
                <Size>12345678</Size>
                <Url>https://ftp.hp.com/pub/softpaq/sp123456.exe</Url>
                <SystemId>8C12</SystemId>
              </SoftPaq>
            </HPClientCatalog>
            """;

        var hp = OemCatalogProvider.ParseHpCatalogXml(xml, "8C12", Architecture.X64);
        Assert.Single(hp);
        Assert.Equal("6.0.9700.1", hp[0].VersionRaw);
    }

    [Fact]
    public void ParseAsusDriversJson_ExtractsDirectZipAndSha256()
    {
        const string json = """
            {
              "Result": {
                "Count": 1,
                "Obj": [
                  {
                    "Name": "LAN",
                    "Files": [
                      {
                        "Title": "RTL 8125 LAN driver 1125.31.50.603 for Windows 11 64-bit.",
                        "Version": "1125.31.50.603",
                        "FileSize": "7.59 MB",
                        "ReleaseDate": "2026/12/18",
                        "IsRelease": "1",
                        "sha256": "E10D2CEA0405574299E80CB5E11E9FE6F7170C047688AF19637C7D2802CDC480",
                        "DownloadUrl": { "Global": "https://dlcdnets.asus.com/pub/ASUS/mb/04LAN/DRV_LAN.zip" }
                      }
                    ]
                  }
                ]
              }
            }
            """;

        var list = OemCatalogProvider.ParseAsusDriversJson(json);
        Assert.Single(list);
        Assert.Equal("ASUS", list[0].Vendor);
        Assert.Equal("1125.31.50.603", list[0].VersionRaw);
        Assert.Equal("E10D2CEA0405574299E80CB5E11E9FE6F7170C047688AF19637C7D2802CDC480", list[0].ExpectedSha256);
        Assert.StartsWith("https://dlcdnets.asus.com/", list[0].DownloadUrl);
    }
}
