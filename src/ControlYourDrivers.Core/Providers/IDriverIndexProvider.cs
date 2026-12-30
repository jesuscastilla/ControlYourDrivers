using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Providers;

public interface IDriverIndexProvider
{
    DriverSourceKind SourceKind { get; }
    string DisplayName { get; }

    Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default);
}
