using ControlYourDrivers.Core.Providers;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class IntelDsaProviderTests
{
    [Fact]
    public void ParseSoftwareConfigurationsJson_ExtractsDirectDownloadAndMatchesWildcard()
    {
        const string json = """
            [
              {
                "Id": 932855,
                "Version": "24.90.0",
                "DisplayReleaseDate": "2026-12-08T07:00:00Z",
                "Name": "Intel Wireless Wi-Fi Drivers for Windows 10 and Windows 11",
                "IsBeta": false,
                "Files": [
                  {
                    "Url": "https://downloadmirror.intel.com/932855/WiFi-24.90.0-Driver64-Win10-Win11.exe",
                    "Hash": "69c6d8d98950759bc141a3744641a13b8c182c75",
                    "Size": 66323056,
                    "OperatingSystems": ["windows-10-19h1-64", "windows-11-24h2-64"]
                  }
                ],
                "Components": [
                  {
                    "Category": "Wireless",
                    "Version": "24.90.0.3",
                    "DetectionValues": ["VEN_8086&DEV_43F0&SUBSYS_*8086"]
                  }
                ]
              },
              {
                "Id": 999999,
                "Version": "99.0.0",
                "Name": "Beta Package",
                "IsBeta": true,
                "Files": [],
                "Components": []
              }
            ]
            """;

        var pkgs = IntelDsaProvider.ParseSoftwareConfigurationsJson(json, isWindows11: true);
        Assert.Single(pkgs);
        Assert.Equal("24.90.0.3", pkgs[0].ComponentVersion);
        Assert.Equal("69c6d8d98950759bc141a3744641a13b8c182c75", pkgs[0].Sha1Hash);
        Assert.True(IntelDsaProvider.WildcardMatches("PCI\\VEN_8086&DEV_43F0&SUBSYS_00748086&REV_11", pkgs[0].DetectionValues[0]));
        Assert.False(IntelDsaProvider.WildcardMatches("PCI\\VEN_10EC&DEV_8125&SUBSYS_87D71043", pkgs[0].DetectionValues[0]));
    }
}
