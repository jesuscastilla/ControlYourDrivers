using System.Runtime.InteropServices;

namespace ControlYourDrivers.Core.Models;

public sealed class DriverCandidate
{
    public DriverSourceKind Source { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public string VersionRaw { get; set; } = string.Empty;
    public Version? ParsedVersion { get; set; }
    public DateOnly? DriverDate { get; set; }
    public string MatchedHardwareId { get; set; } = string.Empty;
    public bool IsExactHardwareIdMatch { get; set; }
    public bool IsWhqlSigned { get; set; }
    public string? DownloadUrl { get; set; }
    public string? LocalArchiveOrInfPath { get; set; }
    public string? UpdateIdentityId { get; set; }
    public string? ExpectedSha256 { get; set; }
    public string? ExpectedSha1 { get; set; }
    public long? EstimatedSizeBytes { get; set; }
    public IReadOnlyList<Architecture> TargetArchitectures { get; set; } = Array.Empty<Architecture>();
    public string? SdioCategory { get; set; }
    public string? SdioPackName { get; set; }
    public string? SdioInfSubpath { get; set; }
    public string? SilentInstallArgs { get; set; }
    public string? Notes { get; set; }
    public bool IsManualBiosArchive { get; set; }

    public bool HasViableDownload =>
        !string.IsNullOrWhiteSpace(DownloadUrl) ||
        !string.IsNullOrWhiteSpace(UpdateIdentityId) ||
        !string.IsNullOrWhiteSpace(SdioPackName) ||
        (!string.IsNullOrWhiteSpace(LocalArchiveOrInfPath) && File.Exists(LocalArchiveOrInfPath));

    public string VersionDisplay =>
        !string.IsNullOrWhiteSpace(VersionRaw)
            ? VersionRaw
            : ParsedVersion?.ToString() ?? "—";

    public string DateDisplay =>
        DriverDate?.ToString("yyyy-MM-dd") ?? "—";

    public string SourceBadgeLabel => Source switch
    {
        DriverSourceKind.WindowsUpdate => "Windows Update",
        DriverSourceKind.OemOfficial => "OEM Oficial",
        DriverSourceKind.IntelOfficial => "Intel DSA",
        DriverSourceKind.NvidiaOfficial => "NVIDIA Oficial",
        DriverSourceKind.MicrosoftCatalog => "Update Catalog",
        DriverSourceKind.SdioCommunity => "SDIO",
        DriverSourceKind.LocalOrCustom => "Local / JSON",
        _ => Source.ToString()
    };

    public string SizeDisplay => EstimatedSizeBytes switch
    {
        null or <= 0 => "—",
        < 1024 * 1024 => $"{EstimatedSizeBytes.Value / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{EstimatedSizeBytes.Value / (1024.0 * 1024.0):0.#} MB",
        _ => $"{EstimatedSizeBytes.Value / (1024.0 * 1024.0 * 1024.0):0.##} GB"
    };
}

public sealed record DriverCandidateMatch(string DeviceInstanceId, DriverCandidate Candidate);
