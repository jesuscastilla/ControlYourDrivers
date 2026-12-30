using System.Text.Json;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class ReportExportServiceTests
{
    [Fact]
    public void GenerateReportContent_ExportsHtmlWithLiveAccentJsonAndTxt()
    {
        var sys = new SystemInfoSummary { ComputerName = "TEST-PC", OemManufacturer = "Contoso", OemModel = "Model X" };
        var devs = new List<HardwareDevice>
        {
            new()
            {
                InstanceId = "PCI\\VEN_10DE&DEV_2684\\1",
                FriendlyName = "RTX 4090",
                DeviceClass = "Display",
                InstalledVersionRaw = "32.0.15.6000",
                State = DriverUpdateState.UpdateAvailable,
                BestCandidate = new DriverCandidate
                {
                    Source = DriverSourceKind.WindowsUpdate,
                    VersionRaw = "32.0.15.6636",
                    DriverDate = new DateOnly(2026, 10, 1)
                }
            }
        };

        var html = ReportExportService.GenerateReportContent(sys, devs, ReportExportFormat.Html, "#E74856");
        Assert.Contains("--accent: #E74856", html);
        Assert.Contains("RTX 4090", html);

        var json = ReportExportService.GenerateReportContent(sys, devs, ReportExportFormat.Json, "#E74856");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("#E74856", doc.RootElement.GetProperty("AccentColor").GetString());

        var txt = ReportExportService.GenerateReportContent(sys, devs, ReportExportFormat.Txt);
        Assert.Contains("RTX 4090", txt);
        Assert.Contains("32.0.15.6636", txt);
    }
}
