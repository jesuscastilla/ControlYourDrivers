using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.Core.Providers;

public sealed record NvidiaGpuLookupEntry(string Name, string ParentSeriesId, string ProductFamilyId);

public static class NvidiaVersionHelper
{
    /// <summary>
    /// Converts a Windows WDDM NVIDIA version (e.g. "32.0.15.6636") to NVIDIA's public version (566.36).
    /// </summary>
    public static double? ToPublicDriverVersion(Version? wddmVersion)
    {
        if (wddmVersion is null || wddmVersion.Build < 0 || wddmVersion.Revision < 0)
            return null;

        var majorHundreds = (wddmVersion.Build % 10) * 100;
        var minorInt = wddmVersion.Revision / 100;
        var hundredths = wddmVersion.Revision % 100;
        return majorHundreds + minorInt + (hundredths / 100.0);
    }

    /// <summary>
    /// Converts NVIDIA's public version string (e.g. "621.47") into a 4-part WDDM Version aligned
    /// with the installed Windows branch prefix (e.g. "32.0.16.2147") so DriverVersionComparer compares accurately.
    /// </summary>
    public static Version? ToComparableWddmVersion(string publicVersionRaw, Version? installedWddm)
    {
        if (string.IsNullOrWhiteSpace(publicVersionRaw))
            return null;

        if (!double.TryParse(publicVersionRaw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pub))
            return null;

        var scaled = (int)Math.Round(pub * 100.0);
        var buildUnits = scaled / 10000;
        var rev = scaled % 10000;

        var major = installedWddm is { Major: >= 20 } ? installedWddm.Major : 32;
        var minor = installedWddm is { Minor: >= 0 } ? installedWddm.Minor : 0;
        var buildTens = installedWddm is { Build: >= 10 } ? (installedWddm.Build / 10) * 10 : 10;

        return new Version(major, minor, buildTens + buildUnits, rev);
    }
}

public sealed class NvidiaOfficialProvider : IDriverIndexProvider
{
    public const string GpuLookupUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    private const string DriverApiUrl = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.NvidiaOfficial;
    public string DisplayName => "NVIDIA Oficial (GeForce / Studio WHQL)";

    public NvidiaOfficialProvider(HttpClient? httpClient = null, DiagnosticLogger? logger = null)
    {
        _logger = logger;
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _httpClient = httpClient ?? new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableNvidiaOfficialProvider || systemInfo.OSArchitecture != Architecture.X64)
            return [];

        var nvGpus = devices
            .Where(d => string.Equals(d.DeviceClass, "Display", StringComparison.OrdinalIgnoreCase) &&
                        d.HardwareIds.Any(h => h.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (nvGpus.Count == 0)
            return [];

        status?.Report("Consultando API oficial de controladores NVIDIA...");
        var matches = new List<DriverCandidateMatch>();

        try
        {
            var lookupXml = await _httpClient.GetStringAsync(GpuLookupUrl, cancellationToken).ConfigureAwait(false);
            var lookupEntries = ParseGpuLookupXml(lookupXml);
            var osId = systemInfo.IsWindows11 ? 135 : 57;

            foreach (var gpu in nvGpus)
            {
                var entry = FindBestGpuMatch(gpu.FriendlyName, lookupEntries);
                if (entry is null) continue;

                var candidate = await QueryLatestDriverAsync(entry, gpu, osId, dch: 1, cancellationToken).ConfigureAwait(false)
                                ?? await QueryLatestDriverAsync(entry, gpu, osId, dch: 0, cancellationToken).ConfigureAwait(false);

                if (candidate is not null)
                    matches.Add(new DriverCandidateMatch(gpu.InstanceId, candidate));
            }

            _logger?.Info("NVIDIA", $"NVIDIA Oficial devolvió {matches.Count} coincidencias.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Warn("NVIDIA", $"Error consultando NVIDIA Oficial: {ex.Message}");
        }

        return matches;
    }

    private async Task<DriverCandidate?> QueryLatestDriverAsync(
        NvidiaGpuLookupEntry entry,
        HardwareDevice gpu,
        int osId,
        int dch,
        CancellationToken cancellationToken)
    {
        var url = $"{DriverApiUrl}?func=DriverManualLookup&psid={entry.ParentSeriesId}&pfid={entry.ProductFamilyId}&osID={osId}&languageCode=1033&isWHQL=1&dch={dch}&sort1=0&numberOfResults=1";
        var json = await _httpClient.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("IDS", out var idsEl) ||
            idsEl.ValueKind != JsonValueKind.Array ||
            idsEl.GetArrayLength() == 0)
        {
            return null;
        }

        var info = idsEl[0].GetProperty("downloadInfo");
        var versionStr = info.TryGetProperty("Version", out var vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
        var dlUrl = info.TryGetProperty("DownloadURL", out var uEl) ? uEl.GetString() ?? string.Empty : string.Empty;
        var dateStr = info.TryGetProperty("ReleaseDateTime", out var dEl) ? dEl.GetString() : null;
        var rawName = info.TryGetProperty("Name", out var nEl) ? Uri.UnescapeDataString(nEl.GetString() ?? "NVIDIA GeForce Driver") : "NVIDIA Driver";

        if (string.IsNullOrWhiteSpace(dlUrl) || string.IsNullOrWhiteSpace(versionStr))
            return null;

        var comparableVer = NvidiaVersionHelper.ToComparableWddmVersion(versionStr, gpu.InstalledVersion);
        return new DriverCandidate
        {
            Source = DriverSourceKind.NvidiaOfficial,
            Title = $"{rawName} {versionStr} WHQL ({entry.Name})",
            ProviderName = "NVIDIA",
            VersionRaw = comparableVer is not null ? $"{versionStr} ({comparableVer})" : versionStr,
            ParsedVersion = comparableVer ?? DriverVersionComparer.ParseVersion(versionStr),
            DriverDate = DriverVersionComparer.ParseDriverDate(dateStr),
            MatchedHardwareId = gpu.PrimaryHardwareId,
            IsExactHardwareIdMatch = true,
            IsWhqlSigned = true,
            DownloadUrl = dlUrl,
            TargetArchitectures = [Architecture.X64],
            SilentInstallArgs = "-s -noreboot",
            Notes = "Instalador oficial completo WHQL de NVIDIA (incluye panel de control)."
        };
    }

    public static IReadOnlyList<NvidiaGpuLookupEntry> ParseGpuLookupXml(string xml)
    {
        var results = new List<NvidiaGpuLookupEntry>();
        if (string.IsNullOrWhiteSpace(xml))
            return results;

        var doc = XDocument.Parse(xml);
        foreach (var lv in doc.Descendants("LookupValue"))
        {
            var parentId = lv.Attribute("ParentID")?.Value?.Trim() ?? string.Empty;
            var name = lv.Element("Name")?.Value?.Trim() ?? string.Empty;
            var val = lv.Element("Value")?.Value?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(val) && !string.IsNullOrEmpty(parentId))
                results.Add(new NvidiaGpuLookupEntry(name, parentId, val));
        }

        return results;
    }

    public static NvidiaGpuLookupEntry? FindBestGpuMatch(string friendlyName, IReadOnlyList<NvidiaGpuLookupEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(friendlyName) || entries.Count == 0)
            return null;

        var clean = Regex.Replace(friendlyName, @"\bNVIDIA\b", "", RegexOptions.IgnoreCase).Trim();
        var isLaptop = clean.Contains("Laptop", StringComparison.OrdinalIgnoreCase) ||
                       clean.Contains("Notebook", StringComparison.OrdinalIgnoreCase) ||
                       clean.Contains("Max-Q", StringComparison.OrdinalIgnoreCase);

        var exact = entries.FirstOrDefault(e => e.Name.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        return entries
            .Where(e => isLaptop == (e.Name.Contains("Laptop", StringComparison.OrdinalIgnoreCase) ||
                                     e.Name.Contains("Notebook", StringComparison.OrdinalIgnoreCase)))
            .Where(e => clean.Contains(e.Name, StringComparison.OrdinalIgnoreCase) ||
                        e.Name.Contains(clean, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Name.Length)
            .FirstOrDefault();
    }
}
