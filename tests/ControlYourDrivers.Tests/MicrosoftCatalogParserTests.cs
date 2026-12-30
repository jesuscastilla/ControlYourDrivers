using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Providers;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class MicrosoftCatalogParserTests
{
    [Fact]
    public void ParseSearchResultsHtml_SupportsLiveUpdateMatchesTableAndOriginalSize()
    {
        const string html = """
            <html><body>
            <table id="ctl00_catalogBody_updateMatches">
              <tr><th>Check</th><th>Title</th><th>Products</th><th>Class</th><th>Updated</th><th>Version</th><th>Size</th></tr>
              <tr id="65031a51-6026-4e58-ae5c-31205ec1623f_R0">
                <td></td>
                <td><a id='65031a51-6026-4e58-ae5c-31205ec1623f_link' onclick='goToDetails("65031a51-6026-4e58-ae5c-31205ec1623f");'>Intel net Driver Update (24.40.0.4)</a></td>
                <td>Windows 11 Client, version 22H2 and later, Servicing Drivers</td>
                <td>Drivers (Networking)</td>
                <td>4/12/2026</td>
                <td>24.40.0.4</td>
                <td><span id="65031a51-6026-4e58-ae5c-31205ec1623f_size">23.3 MB</span><span class="noDisplay" id="65031a51-6026-4e58-ae5c-31205ec1623f_originalSize">24467933</span></td>
              </tr>
              <tr>
                <td></td>
                <td><a id="f1e2d3c4-1111-2222-3333-444455556666_link">Security Update KB500000</a></td>
                <td>Windows 11</td>
                <td>Security Updates</td>
                <td>9/15/2026</td>
                <td>n/a</td>
                <td>120 MB</td>
              </tr>
            </table>
            </body></html>
            """;

        var items = MicrosoftCatalogProvider.ParseSearchResultsHtml(html);
        Assert.Single(items);
        Assert.Equal("65031a51-6026-4e58-ae5c-31205ec1623f", items[0].UpdateId);
        Assert.Equal("24.40.0.4", items[0].VersionRaw);
        Assert.Equal(24467933, items[0].SizeBytes);
        Assert.True(MicrosoftCatalogProvider.IsCompatibleWithOsAndArch(items[0], Architecture.X64, isWindows11: true));
    }

    [Fact]
    public void ParseDownloadDialogUrls_ExtractsDirectCabLinks()
    {
        const string dialog = """
            <script>
            var downloadInformation = new Array();
            downloadInformation[0].files[0].url = 'http://catalog.s.download.windowsupdate.com/c/msdownload/update/driver/drvs/2026/09/intel_nic_abc123.cab';
            </script>
            """;

        var urls = MicrosoftCatalogProvider.ParseDownloadDialogUrls(dialog);
        Assert.Single(urls);
        Assert.StartsWith("https://", urls[0]);
        Assert.EndsWith(".cab", urls[0]);
    }
}
