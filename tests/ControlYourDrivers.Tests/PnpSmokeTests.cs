using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class PnpSmokeTests
{
    [Fact]
    public async Task PnpDeviceEnumerator_ReadsLiveSystemAndDevicesWithoutElevation()
    {
        var ct = TestContext.Current.CancellationToken;
        var enumerator = new PnpDeviceEnumerator();
        var sysInfo = await enumerator.GetSystemInfoAsync(ct);
        var devices = await enumerator.EnumerateDevicesAsync(ct);

        Assert.False(string.IsNullOrWhiteSpace(sysInfo.ComputerName));
        Assert.NotEmpty(devices);
    }
}
