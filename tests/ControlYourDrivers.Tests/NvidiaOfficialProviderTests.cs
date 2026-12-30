using ControlYourDrivers.Core.Providers;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class NvidiaOfficialProviderTests
{
    [Fact]
    public void NvidiaVersionHelper_ConvertsWddmAndPublicVersionsAccurately()
    {
        var installedWddm = new Version(32, 0, 15, 6636);
        var pub = NvidiaVersionHelper.ToPublicDriverVersion(installedWddm);
        Assert.Equal(566.36, pub!.Value, 2);

        var candidateWddm = NvidiaVersionHelper.ToComparableWddmVersion("621.47", installedWddm);
        Assert.Equal(new Version(32, 0, 16, 2147), candidateWddm);
        Assert.True(candidateWddm > installedWddm);
    }

    [Fact]
    public void ParseGpuLookupXml_MatchesDesktopAndLaptopGpusDistinctly()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <LookupValueSearch>
              <LookupValues>
                <LookupValue ParentID="107"><Name>GeForce GTX 970</Name><Value>748</Value></LookupValue>
                <LookupValue ParentID="127"><Name>GeForce RTX 4080</Name><Value>995</Value></LookupValue>
                <LookupValue ParentID="129"><Name>GeForce RTX 4080 Laptop GPU</Name><Value>1002</Value></LookupValue>
              </LookupValues>
            </LookupValueSearch>
            """;

        var list = NvidiaOfficialProvider.ParseGpuLookupXml(xml);
        Assert.Equal(3, list.Count);
        Assert.Equal("748", NvidiaOfficialProvider.FindBestGpuMatch("NVIDIA GeForce GTX 970", list)?.ProductFamilyId);
        Assert.Equal("995", NvidiaOfficialProvider.FindBestGpuMatch("NVIDIA GeForce RTX 4080", list)?.ProductFamilyId);
        Assert.Equal("1002", NvidiaOfficialProvider.FindBestGpuMatch("NVIDIA GeForce RTX 4080 Laptop GPU", list)?.ProductFamilyId);
    }
}
