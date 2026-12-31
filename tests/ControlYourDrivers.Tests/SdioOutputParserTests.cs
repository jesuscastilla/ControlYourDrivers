using System.Security.Cryptography;
using ControlYourDrivers.Core.Providers;
using MonoTorrent;
using MonoTorrent.BEncoding;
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
    public void ParseMatcherLogOutput_FiltersOutWorseMatchInvalidOlderAndDuplicateStatuses()
    {
        const string log = """
            {matcher_print
              altsectscore | score | date | decorscore | markerscore | status | drvsection | packname | infcrc | inffile | manuf | version | HWID | drvdesc
              2 | 00FF0001 | 08/20/2025 | 100 | 23 |  21 | amd_kmpfd.ntamd64 | drivers\DP_System_SDIO01_26124.7z | 218C9 | amd\allx64\AMDKMPFD\amdkmpfd.inf | AMD | 25.10.0.1 | ACPI\PNP0A08 | Pci Bus
              2 | 00FF0003 | 01/01/2025 | 100 | 23 |  21 | sam.ntamd64 | drivers\DP_HID_SDIO01_26124.7z | 11111 | samsung\7x64\radiohidmini.inf | Samsung | 20.57.1.735 | HID_DEVICE_UP:FF00_U:0001 | SS Radio Collection
              0 | 00FF0002 | 05/11/2017 | 161 | 21 |  29 | test.ntamd64 | drivers\DP_System_SDIO01_26124.7z | 22222 | intel\invalid.inf | Intel | 5.0.4.43 | PCI\VEN_8086&DEV_0001 | Invalid OS
              0 | 00FF0001 | 08/24/2021 |   0 | 23 |  4A | logi.ntx86 | drivers\DP_HID_SDIO01_26124.7z | 33333 | logitech\unifhid.inf | Logitech | 1.10.80.0 | USB\VID_046D&PID_C548 | Wrong Arch
              2 | 00FF2001 | 06/30/2026 | 164 | 21 |  82 | intel.ntamd64 | drivers\DP_System_SDIO01_26124.7z | 44444 | intel\old\heci.inf | Intel | 2627.10.5.0 | PCI\VEN_8086&DEV_43E0 | Older MEI
              2 | 00FF0001 | 08/20/2025 | 100 | 23 | 821 | amd.ntamd64 | drivers\DP_System_SDIO01_26124.7z | 55555 | amd\dup.inf | AMD | 25.10.0.1 | ACPI\PNP0A09 | Duplicate
              2 | 00FF2001 | 10/19/2026 | 164 | 21 |  22 | intel.ntamd64.10.0...17763 | drivers\DP_System_SDIO01_26124.7z | CBF3A | intel\10x64\heci.inf | Intel | 2643.10.7.0 | PCI\VEN_8086&DEV_43E0 | Intel(R) Management Engine Interface #1
              2 | 00FF0000 | 10/20/2026 | 164 | 21 |  24 | realtek.ntamd64 | drivers\DP_LAN_Realtek-NT_26111.7z | AAA11 | realtek\rt640x64.inf | Realtek | 1125.26.1.2026 | PCI\VEN_10EC&DEV_8125 | Realtek 2.5GbE
            }matcher_print
            """;

        var entries = SdioHeadlessProvider.ParseMatcherLogOutput(log);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.HardwareId == @"PCI\VEN_8086&DEV_43E0" && e.AvailableVersionRaw == "2643.10.7.0");
        Assert.Contains(entries, e => e.HardwareId == @"PCI\VEN_10EC&DEV_8125" && e.AvailableVersionRaw == "1125.26.1.2026");
    }

    [Fact]
    public void LoadTorrentCompat_LoadsHybridV1V2TorrentWithPaddingMismatch_PreservingAuthenticV1InfoHash()
    {
        var pieceRoot = new byte[32];
        pieceRoot[0] = 0xAB;
        var piecesV1 = new byte[20];
        piecesV1[0] = 0xCD;

        var fileEntry1 = new BEncodedDictionary
        {
            [new BEncodedString("length")] = new BEncodedNumber(100),
            [new BEncodedString("path")] = new BEncodedList { new BEncodedString("drivers"), new BEncodedString("DP_Test_26124.7z") }
        };
        // Deliberately wrong padding length (not aligned to piece length 1048576) to trigger MonoTorrent 3.0.2 hybrid check
        var padEntry = new BEncodedDictionary
        {
            [new BEncodedString("attr")] = new BEncodedString("p"),
            [new BEncodedString("length")] = new BEncodedNumber(1234),
            [new BEncodedString("path")] = new BEncodedList { new BEncodedString(".pad"), new BEncodedString("1234") }
        };

        var fileTreeFile = new BEncodedDictionary
        {
            [new BEncodedString("length")] = new BEncodedNumber(100),
            [new BEncodedString("pieces root")] = new BEncodedString(pieceRoot)
        };
        var fileTree = new BEncodedDictionary
        {
            [new BEncodedString("drivers")] = new BEncodedDictionary
            {
                [new BEncodedString("DP_Test_26124.7z")] = new BEncodedDictionary
                {
                    [new BEncodedString("")] = fileTreeFile
                }
            }
        };

        var infoDict = new BEncodedDictionary
        {
            [new BEncodedString("file tree")] = fileTree,
            [new BEncodedString("files")] = new BEncodedList { fileEntry1, padEntry },
            [new BEncodedString("meta version")] = new BEncodedNumber(2),
            [new BEncodedString("name")] = new BEncodedString("SDIO_Update"),
            [new BEncodedString("piece length")] = new BEncodedNumber(1048576),
            [new BEncodedString("pieces")] = new BEncodedString(piecesV1)
        };

        var expectedV1Hash = SHA1.HashData(infoDict.Encode());

        var torrentDict = new BEncodedDictionary
        {
            [new BEncodedString("announce")] = new BEncodedString("http://tracker.example.com/announce"),
            [new BEncodedString("info")] = infoDict,
            [new BEncodedString("piece layers")] = new BEncodedDictionary(),
            [new BEncodedString("url-list")] = new BEncodedString("http://www.example.com/webseed/")
        };

        var rawBytes = torrentDict.Encode();

        // Standard Torrent.Load rejects this hybrid padding mismatch
        Assert.Throws<TorrentException>(() => Torrent.Load(rawBytes));

        // LoadTorrentCompat succeeds and keeps the authentic V1 SHA-1 swarm InfoHash
        var loaded = SdioHeadlessProvider.LoadTorrentCompat(rawBytes);
        Assert.Equal("SDIO_Update", loaded.Name);
        Assert.Equal(expectedV1Hash, loaded.InfoHashes.V1!.Span.ToArray());
        Assert.Contains(loaded.Files, f => Path.GetFileName(f.Path) == "DP_Test_26124.7z");
    }

    [Fact]
    public void IsValidFullSevenZipPack_AcceptsSmallRealArchivesAndRejects6ByteStubs()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"cyd-7z-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var stubPath = Path.Combine(tmpDir, "stub.7z");
            File.WriteAllBytes(stubPath, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]);
            Assert.False(SdioHeadlessProvider.IsValidFullSevenZipPack(stubPath));

            var htmlPath = Path.Combine(tmpDir, "notfound.7z");
            File.WriteAllText(htmlPath, "<html><body>404 Not Found - nginx/1.24.0</body></html>");
            Assert.False(SdioHeadlessProvider.IsValidFullSevenZipPack(htmlPath));

            var smallRealPath = Path.Combine(tmpDir, "DP_Logicool_SDIO01_26105.7z");
            var fakeReal = new byte[48];
            byte[] magic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
            magic.CopyTo(fakeReal, 0);
            File.WriteAllBytes(smallRealPath, fakeReal);
            Assert.True(SdioHeadlessProvider.IsValidFullSevenZipPack(smallRealPath));
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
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
