using System.Runtime.InteropServices;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Providers;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class OrchestratorAndProgressTests
{
    private sealed class FakeEnumerator(
        SystemInfoSummary systemInfo,
        IReadOnlyList<HardwareDevice> devices) : IPnpDeviceEnumerator
    {
        public Task<SystemInfoSummary> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(systemInfo);

        public Task<IReadOnlyList<HardwareDevice>> EnumerateDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(devices);
    }

    private sealed class FakeProvider(
        string name,
        IReadOnlyList<DriverCandidateMatch> matches) : IDriverIndexProvider
    {
        public DriverSourceKind SourceKind => DriverSourceKind.MicrosoftCatalog;
        public string DisplayName => name;

        public Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
            IReadOnlyList<HardwareDevice> devices,
            SystemInfoSummary systemInfo,
            AppSettings settings,
            IProgress<string>? status = null,
            CancellationToken cancellationToken = default)
        {
            status?.Report($"Consultando {name}...");
            return Task.FromResult(matches);
        }
    }

    private static SettingsAndHistoryStore CreateTempStore(out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"cyd-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        return new SettingsAndHistoryStore(tempDir);
    }

    [Fact]
    public async Task ScanSystemAsync_SuppressesAlreadyUpdatedCandidateFromHistory_UntilRollback()
    {
        var store = CreateTempStore(out var tempDir);
        try
        {
            const string instanceId = @"PCI\VEN_8086&DEV_43C8&SUBSYS_88141043\3&11583659&0&FB";
            var dev = new HardwareDevice
            {
                InstanceId = instanceId,
                FriendlyName = "Controladora de High Definition Audio",
                DeviceClass = "System",
                HardwareIds = [@"PCI\VEN_8086&DEV_43C8&SUBSYS_88141043"],
                InstalledVersionRaw = "10.0.29728.1002",
                InstalledVersion = new Version(10, 0, 29728, 1002),
                ConfigManagerErrorCode = 0
            };

            var candidate = new DriverCandidate
            {
                Source = DriverSourceKind.MicrosoftCatalog,
                Title = "Intel SST Audio",
                VersionRaw = "10.29.0.12635",
                ParsedVersion = new Version(10, 29, 0, 12635),
                UpdateIdentityId = "11111111-1111-1111-1111-111111111111",
                TargetArchitectures = [Architecture.X64]
            };

            var sys = new SystemInfoSummary { OSArchitecture = Architecture.X64 };
            var orchestrator = new DriverUpdateOrchestrator(
                new FakeEnumerator(sys, [dev]),
                [new FakeProvider("FakeCatalog", [new DriverCandidateMatch(instanceId, candidate)])],
                store);

            // 1. Initial scan sees the update
            var scan1 = await orchestrator.ScanSystemAsync(new AppSettings(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(1, scan1.UpdatesAvailableCount);
            Assert.Equal(DriverUpdateState.UpdateAvailable, scan1.Devices[0].State);

            // 2. Record successful install in history (even though WMI still reports previous version)
            var tInstall = DateTimeOffset.UtcNow;
            store.SaveHistory([
                new UpdateHistoryEntry
                {
                    Timestamp = tInstall,
                    DeviceName = dev.FriendlyName,
                    DeviceInstanceId = instanceId,
                    PreviousVersion = "10.0.29728.1002",
                    NewVersion = "10.29.0.12635",
                    Source = DriverSourceKind.MicrosoftCatalog,
                    Succeeded = true,
                    IsRollback = false,
                    ExitCode = 259
                }
            ]);

            var devForScan2 = new HardwareDevice
            {
                InstanceId = instanceId,
                FriendlyName = dev.FriendlyName,
                DeviceClass = dev.DeviceClass,
                HardwareIds = dev.HardwareIds,
                InstalledVersionRaw = "10.0.29728.1002",
                InstalledVersion = new Version(10, 0, 29728, 1002),
                ConfigManagerErrorCode = 0
            };
            var orchestrator2 = new DriverUpdateOrchestrator(
                new FakeEnumerator(sys, [devForScan2]),
                [new FakeProvider("FakeCatalog", [new DriverCandidateMatch(instanceId, candidate)])],
                store);

            var scan2 = await orchestrator2.ScanSystemAsync(new AppSettings(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, scan2.UpdatesAvailableCount);
            Assert.Null(scan2.Devices[0].BestCandidate);
            Assert.Equal(DriverUpdateState.UpToDate, scan2.Devices[0].State);

            // 3. Record rollback newer than the install -> update is offered again
            var history = store.LoadHistory();
            history.Insert(0, new UpdateHistoryEntry
            {
                Timestamp = tInstall.AddSeconds(5),
                DeviceName = dev.FriendlyName,
                DeviceInstanceId = instanceId,
                PreviousVersion = "10.0.29728.1002",
                NewVersion = "Rollback",
                Succeeded = true,
                IsRollback = true
            });
            store.SaveHistory(history);

            var devForScan3 = new HardwareDevice
            {
                InstanceId = instanceId,
                FriendlyName = dev.FriendlyName,
                DeviceClass = dev.DeviceClass,
                HardwareIds = dev.HardwareIds,
                InstalledVersionRaw = "10.0.29728.1002",
                InstalledVersion = new Version(10, 0, 29728, 1002),
                ConfigManagerErrorCode = 0
            };
            var orchestrator3 = new DriverUpdateOrchestrator(
                new FakeEnumerator(sys, [devForScan3]),
                [new FakeProvider("FakeCatalog", [new DriverCandidateMatch(instanceId, candidate)])],
                store);

            var scan3 = await orchestrator3.ScanSystemAsync(new AppSettings(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(1, scan3.UpdatesAvailableCount);
            Assert.NotNull(scan3.Devices[0].BestCandidate);
            Assert.Equal(DriverUpdateState.UpdateAvailable, scan3.Devices[0].State);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ScanSystemAsync_FirmwareWithoutNewerCandidate_StaysUpToDate_NotFirmwareUpdateAvailable()
    {
        var store = CreateTempStore(out var tempDir);
        try
        {
            const string fwId = @"UEFI\RES_{12345678-1234-1234-1234-1234567890AB}\0";
            var fwDev = new HardwareDevice
            {
                InstanceId = fwId,
                FriendlyName = "System Firmware",
                DeviceClass = "Firmware",
                HardwareIds = [@"UEFI\RES_{12345678-1234-1234-1234-1234567890AB}"],
                InstalledVersionRaw = "2803",
                ConfigManagerErrorCode = 0
            };

            var sameBiosCandidate = new DriverCandidate
            {
                Source = DriverSourceKind.OemOfficial,
                Title = "ASUS PRIME Z590-P WIFI BIOS 2803",
                VersionRaw = "2803",
                DownloadUrl = "https://dlcdnets.asus.com/pub/ASUS/mb/BIOS/2803.zip",
                IsManualBiosArchive = true,
                TargetArchitectures = [Architecture.X64]
            };

            var sys = new SystemInfoSummary
            {
                OSArchitecture = Architecture.X64,
                SmBiosVersion = "2803",
                BaseBoardManufacturer = "ASUSTeK COMPUTER INC.",
                BaseBoardProduct = "PRIME Z590-P WIFI"
            };

            var orchestrator = new DriverUpdateOrchestrator(
                new FakeEnumerator(sys, [fwDev]),
                [new FakeProvider("FakeOem", [new DriverCandidateMatch(fwId, sameBiosCandidate)])],
                store);

            var scan = await orchestrator.ScanSystemAsync(new AppSettings(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, scan.FirmwareUpdatesCount);
            Assert.True(scan.Devices[0].IsFirmwareCapsule);
            Assert.Null(scan.Devices[0].BestCandidate);
            Assert.Equal(DriverUpdateState.UpToDate, scan.Devices[0].State);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ScanSystemAsync_ReportsDeterminateProgressFromZeroToHundred()
    {
        var store = CreateTempStore(out var tempDir);
        try
        {
            var reports = new List<OperationProgress>();
            var reportsLock = new object();
            var syncProgress = new SynchronousProgress<OperationProgress>(p =>
            {
                lock (reportsLock) reports.Add(p);
            });

            var sys = new SystemInfoSummary { OSArchitecture = Architecture.X64 };
            var orchestrator = new DriverUpdateOrchestrator(
                new FakeEnumerator(sys, []),
                [new FakeProvider("ProviderA", []), new FakeProvider("ProviderB", [])],
                store);

            await orchestrator.ScanSystemAsync(new AppSettings(), null, TestContext.Current.CancellationToken, syncProgress);

            Assert.NotEmpty(reports);
            Assert.All(reports, r =>
            {
                Assert.False(r.IsIndeterminate);
                Assert.NotNull(r.Percent);
                Assert.InRange(r.Percent!.Value, 0.0, 100.0);
            });
            Assert.Equal(100.0, reports[^1].Percent);
            Assert.Contains(reports, r => r.Percent > 6.0 && r.Percent < 100.0);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
