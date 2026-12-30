using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.Core.Providers;

public sealed record IntelDsaPackage(
    string Title,
    string PackageVersion,
    string ComponentVersion,
    DateOnly? ReleaseDate,
    string DownloadUrl,
    string? Sha1Hash,
    long? SizeBytes,
    string Category,
    IReadOnlyList<string> DetectionValues);

public sealed class IntelDsaProvider : IDriverIndexProvider
{
    public const string IntelDsaFeedUrl = "https://dsadata.intel.com/data/en.json";

    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.IntelOfficial;
    public string DisplayName => "Intel® Driver & Support Assistant (Oficial)";

    public IntelDsaProvider(HttpClient? httpClient = null, DiagnosticLogger? logger = null)
    {
        _logger = logger;
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _httpClient = httpClient ?? new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableIntelDsaProvider || systemInfo.OSArchitecture != Architecture.X64)
            return [];

        var hasIntelHardware = devices.Any(d => d.HardwareIds.Any(h =>
            h.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
            h.Contains("VID_8087", StringComparison.OrdinalIgnoreCase)));
        if (!hasIntelHardware)
            return [];

        status?.Report("Consultando índice oficial Intel® DSA...");
        var matches = new List<DriverCandidateMatch>();

        try
        {
            var zipBytes = await _httpClient.GetByteArrayAsync(IntelDsaFeedUrl, cancellationToken).ConfigureAwait(false);
            using var ms = new MemoryStream(zipBytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var configEntry = zip.GetEntry("software-configurations.json");
            if (configEntry is null)
                return [];

            using var reader = new StreamReader(configEntry.Open());
            var json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var packages = ParseSoftwareConfigurationsJson(json, systemInfo.IsWindows11);

            foreach (var dev in devices)
            {
                var normHwIds = dev.HardwareIds.Select(HardwareIdNormalizer.Normalize).ToList();
                if (!normHwIds.Any(h => h.Contains("VEN_8086") || h.Contains("VID_8087")))
                    continue;

                foreach (var pkg in packages)
                {
                    var matchedPattern = pkg.DetectionValues.FirstOrDefault(pattern =>
                        normHwIds.Any(h => WildcardMatches(h, pattern)));

                    if (matchedPattern is null)
                        continue;

                    var effectiveVer = !string.IsNullOrWhiteSpace(pkg.ComponentVersion)
                        ? pkg.ComponentVersion
                        : pkg.PackageVersion;

                    matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                    {
                        Source = DriverSourceKind.IntelOfficial,
                        Title = pkg.Title,
                        ProviderName = "Intel",
                        VersionRaw = effectiveVer,
                        ParsedVersion = DriverVersionComparer.ParseVersion(effectiveVer),
                        DriverDate = pkg.ReleaseDate,
                        MatchedHardwareId = matchedPattern,
                        IsExactHardwareIdMatch = !matchedPattern.Contains('*'),
                        IsWhqlSigned = true,
                        DownloadUrl = pkg.DownloadUrl,
                        ExpectedSha1 = pkg.Sha1Hash,
                        EstimatedSizeBytes = pkg.SizeBytes,
                        TargetArchitectures = [Architecture.X64],
                        SilentInstallArgs = "/quiet /norestart",
                        Notes = "Descarga directa oficial desde Intel Download Center."
                    }));
                }
            }

            _logger?.Info("IntelDSA", $"Intel DSA analizó {packages.Count} paquetes y halló {matches.Count} coincidencias.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Warn("IntelDSA", $"Error consultando Intel DSA: {ex.Message}");
        }

        return matches;
    }

    public static IReadOnlyList<IntelDsaPackage> ParseSoftwareConfigurationsJson(string json, bool isWindows11)
    {
        var results = new List<IntelDsaPackage>();
        if (string.IsNullOrWhiteSpace(json))
            return results;

        var osPrefix = isWindows11 ? "windows-11" : "windows-10";
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("IsBeta", out var betaEl) && betaEl.ValueKind == JsonValueKind.True)
                continue;

            var name = item.TryGetProperty("Name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
            var pkgVer = item.TryGetProperty("Version", out var vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
            DateOnly? releaseDate = null;
            if (item.TryGetProperty("DisplayReleaseDate", out var dEl) && dEl.GetString() is string ds)
                releaseDate = DriverVersionComparer.ParseDriverDate(ds);

            // Pick matching 64-bit file for the running Windows version
            string? dlUrl = null;
            string? sha1 = null;
            long? sizeBytes = null;

            if (item.TryGetProperty("Files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var file in filesEl.EnumerateArray())
                {
                    var supportsOs = false;
                    if (file.TryGetProperty("OperatingSystems", out var osArr) && osArr.ValueKind == JsonValueKind.Array)
                    {
                        supportsOs = osArr.EnumerateArray()
                            .Select(o => o.GetString() ?? string.Empty)
                            .Any(os => os.EndsWith("-64", StringComparison.OrdinalIgnoreCase) &&
                                       (os.StartsWith(osPrefix, StringComparison.OrdinalIgnoreCase) ||
                                        os.StartsWith("windows-10", StringComparison.OrdinalIgnoreCase) ||
                                        os.StartsWith("windows-11", StringComparison.OrdinalIgnoreCase)));
                    }

                    if (!supportsOs) continue;

                    dlUrl = file.TryGetProperty("Url", out var uEl) ? uEl.GetString() : null;
                    sha1 = file.TryGetProperty("Hash", out var hEl) ? hEl.GetString() : null;
                    if (file.TryGetProperty("Size", out var sEl) && sEl.TryGetInt64(out var s))
                        sizeBytes = s;

                    if (!string.IsNullOrWhiteSpace(dlUrl))
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(dlUrl))
                continue;

            if (!item.TryGetProperty("Components", out var compsEl) || compsEl.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var comp in compsEl.EnumerateArray())
            {
                var cat = comp.TryGetProperty("Category", out var cEl) ? cEl.GetString() ?? string.Empty : string.Empty;
                var compVer = comp.TryGetProperty("Version", out var cvEl) ? cvEl.GetString() ?? string.Empty : string.Empty;
                var detValues = new List<string>();

                if (comp.TryGetProperty("DetectionValues", out var dvEl) && dvEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var dv in dvEl.EnumerateArray())
                    {
                        var val = dv.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            detValues.Add(HardwareIdNormalizer.Normalize(val));
                    }
                }

                if (detValues.Count == 0)
                    continue;

                results.Add(new IntelDsaPackage(
                    name,
                    pkgVer,
                    compVer,
                    releaseDate,
                    dlUrl,
                    sha1,
                    sizeBytes,
                    cat,
                    detValues));
            }
        }

        return results;
    }

    public static bool WildcardMatches(string hardwareId, string pattern)
    {
        if (string.IsNullOrWhiteSpace(hardwareId) || string.IsNullOrWhiteSpace(pattern))
            return false;

        var normHw = HardwareIdNormalizer.Normalize(hardwareId);
        var normPat = HardwareIdNormalizer.Normalize(pattern);

        if (!normPat.Contains('*'))
            return normHw.Contains(normPat, StringComparison.OrdinalIgnoreCase);

        var regexPattern = Regex.Escape(normPat).Replace("\\*", ".*");
        return Regex.IsMatch(normHw, regexPattern, RegexOptions.IgnoreCase);
    }
}
