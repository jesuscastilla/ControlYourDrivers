using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;
using HtmlAgilityPack;

namespace ControlYourDrivers.Core.Providers;

public sealed record CatalogSearchItem(
    string UpdateId,
    string Title,
    string Products,
    string Classification,
    DateOnly? LastUpdated,
    string VersionRaw,
    long? SizeBytes);

public sealed partial class MicrosoftCatalogProvider : IDriverIndexProvider
{
    private const string SearchBaseUrl = "https://www.catalog.update.microsoft.com/Search.aspx?q=";
    private const string DownloadDialogUrl = "https://www.catalog.update.microsoft.com/DownloadDialog.aspx";

    private static readonly HashSet<string> PriorityClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Net", "MEDIA", "Bluetooth", "USB", "HIDClass", "HDC",
        "SCSIAdapter", "Camera", "Image", "Biometric", "Monitor", "Ports",
        "Sensor", "SmartCardReader", "Firmware", "AudioEndpoint", "System"
    };

    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.MicrosoftCatalog;
    public string DisplayName => "Microsoft Update Catalog";

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase)]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"https?://[a-z0-9\-\.]*download\.windowsupdate\.com/[^\s'""<>]+\.(?:cab|exe|msu)", RegexOptions.IgnoreCase)]
    private static partial Regex DownloadCabUrlRegex();

    [GeneratedRegex(@"([\d\.,]+)\s*(KB|MB|GB|B)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SizeTextRegex();

    [GeneratedRegex(@"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b")]
    private static partial Regex VersionInTextRegex();

    [GeneratedRegex(@"\b(Extension|SoftwareComponent)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExtensionOrSwComponentRegex();

    public MicrosoftCatalogProvider(HttpClient? httpClient = null, DiagnosticLogger? logger = null)
    {
        _logger = logger;
        _httpClient = httpClient ?? CreateDefaultClient();
    }

    private static HttpClient CreateDefaultClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ControlYourDrivers/1.0");
        return client;
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableMicrosoftCatalogProvider)
            return [];

        // Prioritize real hardware & problem devices first so virtual nodes never crowd out the budget
        var prioritizedDevices = devices
            .OrderByDescending(d => d.HasProblemOrMissingDriver)
            .ThenByDescending(d => PriorityClasses.Contains(d.DeviceClass))
            .ThenByDescending(d => d.HardwareIds.Any(h =>
                h.StartsWith("PCI\\VEN_", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("USB\\VID_", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("UEFI\\", StringComparison.OrdinalIgnoreCase)))
            .ThenBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var keyToEntry = new Dictionary<string, (List<HardwareDevice> Devices, string? FallbackBaseKey)>(StringComparer.OrdinalIgnoreCase);
        var orderedKeys = new List<string>();

        foreach (var dev in prioritizedDevices)
        {
            var keys = HardwareIdNormalizer.BuildProgressiveSearchKeys(dev.HardwareIds);
            if (keys.Count == 0) continue;

            var primaryKey = keys[0];
            var fallbackKey = keys.Count > 1 ? keys[1] : null;

            if (!keyToEntry.TryGetValue(primaryKey, out var bucket))
            {
                if (orderedKeys.Count >= 140)
                    continue;

                bucket = ([], fallbackKey);
                keyToEntry[primaryKey] = bucket;
                orderedKeys.Add(primaryKey);
            }

            if (bucket.Devices.All(x => !string.Equals(x.InstanceId, dev.InstanceId, StringComparison.OrdinalIgnoreCase)))
                bucket.Devices.Add(dev);
        }

        status?.Report($"Consultando Microsoft Update Catalog ({orderedKeys.Count} Hardware IDs)...");

        var results = new List<DriverCandidateMatch>();
        var resultLock = new object();
        var queriedCache = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<CatalogSearchItem>>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(6, 6);
        var completed = 0;

        async Task<IReadOnlyList<CatalogSearchItem>> QueryCatalogAsync(string hwId)
        {
            if (queriedCache.TryGetValue(hwId, out var cached))
                return cached;

            var url = SearchBaseUrl + Uri.EscapeDataString(hwId);
            var html = await _httpClient.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            var parsed = ParseSearchResultsHtml(html)
                .Where(item => IsCompatibleWithOsAndArch(item, systemInfo.OSArchitecture, systemInfo.IsWindows11))
                .OrderByDescending(i => DriverVersionComparer.ParseVersion(i.VersionRaw) ?? new Version(0, 0, 0, 0))
                .ThenByDescending(i => i.LastUpdated ?? DateOnly.MinValue)
                .Take(3)
                .ToList();

            queriedCache[hwId] = parsed;
            return parsed;
        }

        var tasks = orderedKeys.Select(async hwId =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var entry = keyToEntry[hwId];
                var matchedKey = hwId;
                var isExact = true;

                var filtered = await QueryCatalogAsync(hwId).ConfigureAwait(false);
                var allowFallback = !string.IsNullOrWhiteSpace(entry.FallbackBaseKey) &&
                                    entry.Devices.Any(d => d.HasProblemOrMissingDriver || !hwId.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase));
                if (filtered.Count == 0 && allowFallback)
                {
                    filtered = await QueryCatalogAsync(entry.FallbackBaseKey!).ConfigureAwait(false);
                    if (filtered.Count > 0)
                    {
                        matchedKey = entry.FallbackBaseKey!;
                        isExact = false;
                    }
                }

                if (filtered.Count > 0)
                {
                    var isSubsysFallback = !isExact && hwId.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase);
                    lock (resultLock)
                    {
                        foreach (var item in filtered)
                        {
                            foreach (var device in entry.Devices)
                            {
                                if (isSubsysFallback && !device.HasProblemOrMissingDriver)
                                    continue;

                                if (IsExtensionOrSwComponentMismatch(item, device))
                                    continue;

                                results.Add(new DriverCandidateMatch(device.InstanceId, new DriverCandidate
                                {
                                    Source = DriverSourceKind.MicrosoftCatalog,
                                    Title = item.Title,
                                    VersionRaw = item.VersionRaw,
                                    ParsedVersion = DriverVersionComparer.ParseVersion(item.VersionRaw),
                                    DriverDate = item.LastUpdated,
                                    MatchedHardwareId = matchedKey,
                                    IsExactHardwareIdMatch = isExact,
                                    IsWhqlSigned = true,
                                    UpdateIdentityId = item.UpdateId,
                                    EstimatedSizeBytes = item.SizeBytes,
                                    TargetArchitectures = InferArchitectures(item.Title, systemInfo.OSArchitecture)
                                }));
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Warn("MSCatalog", $"Error consultando '{hwId}': {ex.Message}");
            }
            finally
            {
                var done = Interlocked.Increment(ref completed);
                if (done % 15 == 0 || done == orderedKeys.Count)
                    status?.Report($"Microsoft Update Catalog: {done}/{orderedKeys.Count} IDs analizados...");
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        _logger?.Info("MSCatalog", $"Microsoft Update Catalog encontró {results.Count} coincidencias candidatas en {orderedKeys.Count} consultas.");
        return results;
    }

    public async Task<IReadOnlyList<string>> ResolveCabDownloadUrlsAsync(string updateId, CancellationToken cancellationToken = default)
    {
        var payload = $"[{{\"size\":0,\"languages\":\"\",\"uidInfo\":\"{updateId}\",\"updateID\":\"{updateId}\"}}]";
        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("updateIDs", payload)]);
        using var response = await _httpClient.PostAsync(DownloadDialogUrl, content, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseDownloadDialogUrls(body);
    }

    public static IReadOnlyList<CatalogSearchItem> ParseSearchResultsHtml(string html)
    {
        var items = new List<CatalogSearchItem>();
        if (string.IsNullOrWhiteSpace(html))
            return items;

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // Live Microsoft Update Catalog uses ctl00_catalogBody_updateMatches (legacy used updateList)
        var rows = doc.DocumentNode.SelectNodes("//table[@id='ctl00_catalogBody_updateMatches' or @id='ctl00_catalogBody_updateList']//tr");
        if (rows is null)
            return items;

        foreach (var row in rows)
        {
            var cells = row.SelectNodes("./td");
            if (cells is null || cells.Count < 6)
                continue;

            var linkNode = cells[1].SelectSingleNode(".//a[@id]") ?? cells[1].SelectSingleNode(".//a");
            if (linkNode is null)
                continue;

            var idAttr = linkNode.GetAttributeValue("id", string.Empty);
            var onclick = linkNode.GetAttributeValue("onclick", string.Empty);
            var guidMatch = GuidRegex().Match(idAttr + " " + onclick);
            if (!guidMatch.Success)
                continue;

            var updateId = guidMatch.Value.ToLowerInvariant();
            var title = HtmlEntity.DeEntitize(linkNode.InnerText).Trim();
            var products = HtmlEntity.DeEntitize(cells[2].InnerText).Trim();
            var classification = HtmlEntity.DeEntitize(cells[3].InnerText).Trim();
            var lastUpdatedRaw = HtmlEntity.DeEntitize(cells[4].InnerText).Trim();
            var versionCell = HtmlEntity.DeEntitize(cells[5].InnerText).Trim();

            if (!string.IsNullOrEmpty(classification) &&
                !classification.Contains("Driver", StringComparison.OrdinalIgnoreCase) &&
                !classification.Contains("Controlador", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long? sizeBytes = null;
            if (cells.Count >= 7)
            {
                var origSizeNode = cells[6].SelectSingleNode(".//span[contains(@id,'_originalSize')]");
                if (origSizeNode is not null && long.TryParse(origSizeNode.InnerText.Trim(), out var exactBytes) && exactBytes > 0)
                {
                    sizeBytes = exactBytes;
                }
                else
                {
                    sizeBytes = ParseSizeBytes(HtmlEntity.DeEntitize(cells[6].InnerText).Trim());
                }
            }

            var verRaw = string.Empty;
            if (!string.Equals(versionCell, "n/a", StringComparison.OrdinalIgnoreCase))
            {
                var verMatch = VersionInTextRegex().Match(versionCell);
                if (verMatch.Success) verRaw = verMatch.Value;
            }
            if (string.IsNullOrEmpty(verRaw))
            {
                var titleVer = VersionInTextRegex().Match(title);
                if (titleVer.Success) verRaw = titleVer.Value;
            }

            items.Add(new CatalogSearchItem(
                updateId,
                title,
                products,
                classification,
                DriverVersionComparer.ParseDriverDate(lastUpdatedRaw),
                verRaw,
                sizeBytes));
        }

        return items;
    }

    public static IReadOnlyList<string> ParseDownloadDialogUrls(string dialogHtml)
    {
        if (string.IsNullOrWhiteSpace(dialogHtml))
            return [];

        var matches = DownloadCabUrlRegex().Matches(dialogHtml);
        return matches
            .Select(m => m.Value.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsExtensionOrSwComponentMismatch(CatalogSearchItem item, HardwareDevice device)
    {
        if (!ExtensionOrSwComponentRegex().IsMatch(item.Title))
            return false;

        if (string.Equals(device.DeviceClass, "Extension", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(device.DeviceClass, "SoftwareComponent", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (device.InstanceId.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase) ||
            device.InstanceId.StartsWith("SWC\\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    internal static bool IsCompatibleWithOsAndArch(CatalogSearchItem item, Architecture targetArch, bool isWindows11)
    {
        var combined = $"{item.Title} {item.Products}";

        var mentionsWin = combined.Contains("Windows", StringComparison.OrdinalIgnoreCase);
        if (mentionsWin)
        {
            var matchesWin10Or11 = combined.Contains("Windows 11", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Windows 10", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Windows 10, version", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Windows 10 and later", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Windows 11 and later", StringComparison.OrdinalIgnoreCase);
            if (!matchesWin10Or11 &&
                (combined.Contains("Windows 7", StringComparison.OrdinalIgnoreCase) ||
                 combined.Contains("Windows 8", StringComparison.OrdinalIgnoreCase) ||
                 combined.Contains("Windows XP", StringComparison.OrdinalIgnoreCase) ||
                 combined.Contains("Windows Server 200", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        var mentionsArm64 = combined.Contains("ARM64", StringComparison.OrdinalIgnoreCase);
        var mentionsX64 = combined.Contains("AMD64", StringComparison.OrdinalIgnoreCase) ||
                          combined.Contains("x64", StringComparison.OrdinalIgnoreCase);
        var mentionsX86 = Regex.IsMatch(combined, @"\b(x86|32-bit)\b", RegexOptions.IgnoreCase) && !mentionsX64;

        if (targetArch == Architecture.Arm64)
        {
            if (mentionsX64 && !mentionsArm64) return false;
            if (mentionsX86) return false;
            return true;
        }

        if (targetArch == Architecture.X64)
        {
            if (mentionsArm64 && !mentionsX64) return false;
            if (mentionsX86) return false;
            return true;
        }

        return true;
    }

    private static IReadOnlyList<Architecture> InferArchitectures(string title, Architecture fallback)
    {
        var list = new List<Architecture>();
        if (title.Contains("ARM64", StringComparison.OrdinalIgnoreCase)) list.Add(Architecture.Arm64);
        if (title.Contains("AMD64", StringComparison.OrdinalIgnoreCase) || title.Contains("x64", StringComparison.OrdinalIgnoreCase)) list.Add(Architecture.X64);
        if (list.Count == 0) list.Add(fallback);
        return list;
    }

    private static long? ParseSizeBytes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = SizeTextRegex().Match(raw);
        if (!match.Success) return null;

        var numStr = match.Groups[1].Value.Replace(',', '.');
        if (!double.TryParse(numStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val))
            return null;

        return match.Groups[2].Value.ToUpperInvariant() switch
        {
            "KB" => (long)(val * 1024),
            "MB" => (long)(val * 1024 * 1024),
            "GB" => (long)(val * 1024L * 1024 * 1024),
            _ => (long)val
        };
    }
}
