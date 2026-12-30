using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class PnpSmokeTests
{
    [Fact]
    public async Task PnpDeviceEnumerator_ReadsLiveSystemAndDevicesWithoutElevation()
    {
        var enumerator = new PnpDeviceEnumerator();
        var sysInfo = await enumerator.GetSystemInfoAsync();
        var devices = await enumerator.EnumerateDevicesAsync();

        Assert.False(string.IsNullOrWhiteSpace(sysInfo.ComputerName));
        Assert.NotEmpty(devices);
    }
}
