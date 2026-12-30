using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.Core.Providers;

public sealed record OemPackageEntry(
    string Vendor,
    string Title,
    string VersionRaw,
    DateOnly? ReleaseDate,
    string DownloadUrl,
    string Category,
    long? SizeBytes,
    string SupportedModels,
    string ArchitectureToken,
    string? ExpectedSha256 = null);

public sealed partial class OemCatalogProvider : IDriverIndexProvider
{
    public const string LenovoCatalogUrl = "https://download.lenovo.com/cdrt/td/catalogv2.xml";
    public const string DellCatalogCabUrl = "https://downloads.dell.com/catalog/CatalogPC.cab";
    public const string HpCatalogCabUrl = "https://hpia.hpcloud.hp.com/downloads/sccmcatalog/HpCatalogForSms.latest.cab";
    public const string AsusDriversApiBase = "https://www.asus.com/support/api/product.asmx/GetPDDrivers";
    public const string AsusBiosApiBase = "https://www.asus.com/support/api/product.asmx/GetPDBIOS";

    private readonly SettingsAndHistoryStore _store;
    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.OemOfficial;
    public string DisplayName => "Catálogos Oficiales OEM (ASUS / Lenovo / Dell / HP)";

    [GeneratedRegex(@"([\d\.,]+)\s*(KB|MB|GB|B)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    public OemCatalogProvider(
        SettingsAndHistoryStore store,
        HttpClient? httpClient = null,
        DiagnosticLogger? logger = null)
    {
        _store = store;
        _logger = logger;
        _httpClient = httpClient ?? HttpDownloadHelper.CreateBrowserHttpClient(TimeSpan.FromSeconds(45));
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableOemCatalogProvider)
            return [];

        var mfg = systemInfo.EffectiveManufacturer.ToUpperInvariant();
        var modelKey = systemInfo.EffectiveModel;

        if (string.IsNullOrWhiteSpace(mfg) || string.IsNullOrWhiteSpace(modelKey))
            return [];

        IReadOnlyList<OemPackageEntry> packages = [];
        try
        {
            if (mfg.Contains("ASUS"))
            {
                status?.Report($"Consultando soporte oficial ASUS ({modelKey})...");
                var osId = systemInfo.IsWindows11 ? 52 : 45;
                var driversUrl = $"{AsusDriversApiBase}?cpu=&osid={osId}&website=global&model={Uri.EscapeDataString(modelKey)}";
                var biosUrl = $"{AsusBiosApiBase}?website=global&model={Uri.EscapeDataString(modelKey)}";

                var driversTask = _httpClient.GetStringAsync(driversUrl, cancellationToken);
                var biosTask = FetchAsusBiosJsonSafeAsync(biosUrl, cancellationToken);
                await Task.WhenAll((Task)driversTask, biosTask).ConfigureAwait(false);

                var combined = ParseAsusDriversJson(driversTask.Result).ToList();
                var biosJson = biosTask.Result;
                if (!string.IsNullOrWhiteSpace(biosJson))
                    combined.AddRange(ParseAsusBiosJson(biosJson));

                packages = combined;
            }
            else if (mfg.Contains("LENOVO"))
            {
                status?.Report("Consultando catálogo oficial Lenovo CDRT...");
                var xml = await _httpClient.GetStringAsync(LenovoCatalogUrl, cancellationToken).ConfigureAwait(false);
                var machineType = modelKey.Length >= 4 ? modelKey[..4] : modelKey;
                packages = ParseLenovoCatalogXml(xml, machineType, systemInfo.IsWindows11);
            }
            else if (mfg.Contains("DELL"))
            {
                status?.Report("Consultando catálogo oficial Dell CatalogPC...");
                var xml = await DownloadAndExtractCatalogXmlAsync(DellCatalogCabUrl, "CatalogPC", cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(xml))
                    packages = ParseDellCatalogXml(xml, modelKey, systemInfo.OSArchitecture);
            }
            else if (mfg.Contains("HP") || mfg.Contains("HEWLETT"))
            {
                status?.Report("Consultando catálogo oficial HP Client Management...");
                var xml = await DownloadAndExtractCatalogXmlAsync(HpCatalogCabUrl, "HpCatalog", cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(xml))
                    packages = ParseHpCatalogXml(xml, modelKey, systemInfo.OSArchitecture);
            }
            else
            {
                return [];
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Warn("OEM", $"No se pudo consultar el catálogo OEM ({mfg} / {modelKey}): {ex.Message}");
            return [];
        }

        var matches = new List<DriverCandidateMatch>();
        foreach (var pkg in packages.Take(30))
        {
            var isBios = pkg.Category.Contains("BIOS", StringComparison.OrdinalIgnoreCase) ||
                         pkg.Title.Contains("BIOS", StringComparison.OrdinalIgnoreCase) ||
                         pkg.Title.Contains("UEFI", StringComparison.OrdinalIgnoreCase);

            var targetDevices = devices.Where(d =>
                (isBios && d.IsFirmwareCapsule) ||
                (!isBios && CategoryAndVendorMatchDevice(pkg.Category, pkg.Title, d)));

            foreach (var dev in targetDevices.Take(3))
            {
                var isManualBiosZip = false;
                if (isBios)
                {
                    if (!BiosVersionComparer.IsBiosCandidateNewer(systemInfo.SmBiosVersion, dev, pkg.VersionRaw))
                        continue;

                    if (Uri.TryCreate(pkg.DownloadUrl, UriKind.Absolute, out var dlUri))
                    {
                        var dlExt = Path.GetExtension(dlUri.AbsolutePath);
                        isManualBiosZip = dlExt.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                                          dlExt.Equals(".cap", StringComparison.OrdinalIgnoreCase);
                    }
                }

                matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                {
                    Source = DriverSourceKind.OemOfficial,
                    Title = $"[{pkg.Vendor}] {pkg.Title}",
                    ProviderName = pkg.Vendor,
                    VersionRaw = pkg.VersionRaw,
                    ParsedVersion = DriverVersionComparer.ParseVersion(pkg.VersionRaw),
                    DriverDate = pkg.ReleaseDate,
                    MatchedHardwareId = $"{pkg.Vendor}:{modelKey}",
                    IsExactHardwareIdMatch = true,
                    IsWhqlSigned = true,
                    DownloadUrl = pkg.DownloadUrl,
                    ExpectedSha256 = pkg.ExpectedSha256,
                    EstimatedSizeBytes = pkg.SizeBytes,
                    TargetArchitectures = InferArchitectures(pkg.ArchitectureToken, systemInfo.OSArchitecture),
                    SilentInstallArgs = "/quiet /norestart",
                    IsManualBiosArchive = isManualBiosZip,
                    Notes = isManualBiosZip
                        ? "Archivo oficial BIOS (.ZIP/.CAP) para actualizar desde UEFI EZ Flash."
                        : $"Paquete oficial de {pkg.Vendor} para {modelKey}."
                }));
            }
        }

        _logger?.Info("OEM", $"Catálogo OEM ({mfg} / {modelKey}) devolvió {packages.Count} paquetes y {matches.Count} coincidencias.");
        return matches;
    }

    public static IReadOnlyList<OemPackageEntry> ParseAsusDriversJson(string json)
    {
        var results = new List<OemPackageEntry>();
        if (string.IsNullOrWhiteSpace(json))
            return results;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Result", out var resultEl) ||
            !resultEl.TryGetProperty("Obj", out var objArr) ||
            objArr.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        string[] allowedCategories = ["LAN", "Wireless", "Bluetooth", "Audio", "Chipset", "SATA", "VGA"];

        foreach (var group in objArr.EnumerateArray())
        {
            var catName = group.TryGetProperty("Name", out var cn) ? cn.GetString()?.Trim() ?? string.Empty : string.Empty;
            if (!allowedCategories.Any(a => a.Equals(catName, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (!group.TryGetProperty("Files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
                continue;

            // Keep latest released file per distinct vendor/prefix inside each category
            var seenSubgroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in filesArr.EnumerateArray())
            {
                var isRelease = file.TryGetProperty("IsRelease", out var relEl) ? relEl.GetString() : "1";
                if (isRelease == "0") continue;

                var dlUrl = string.Empty;
                if (file.TryGetProperty("DownloadUrl", out var urlObj) && urlObj.ValueKind == JsonValueKind.Object)
                {
                    if (urlObj.TryGetProperty("Global", out var gEl))
                        dlUrl = gEl.GetString()?.Trim() ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                var title = file.TryGetProperty("Title", out var tEl) ? tEl.GetString()?.Trim() ?? catName : catName;
                var version = file.TryGetProperty("Version", out var vEl) ? vEl.GetString()?.Trim() ?? string.Empty : string.Empty;
                var dateRaw = file.TryGetProperty("ReleaseDate", out var dEl) ? dEl.GetString() : null;
                var sizeRaw = file.TryGetProperty("FileSize", out var sEl) ? sEl.GetString() : null;
                var sha256 = file.TryGetProperty("sha256", out var shEl) ? shEl.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(sha256)) sha256 = null;

                var subgroupKey = $"{catName}:{ExtractSubgroupToken(title)}";
                if (!seenSubgroups.Add(subgroupKey))
                    continue;

                var archToken = title.Contains("ARM64", StringComparison.OrdinalIgnoreCase) ? "ARM64" : "x64";

                results.Add(new OemPackageEntry(
                    "ASUS",
                    title,
                    version,
                    DriverVersionComparer.ParseDriverDate(dateRaw),
                    dlUrl,
                    catName,
                    ParseSizeBytes(sizeRaw),
                    "ASUS",
                    archToken,
                    sha256));
            }
        }

        return results;
    }

    private async Task<string?> FetchAsusBiosJsonSafeAsync(string biosUrl, CancellationToken cancellationToken)
    {
        try
        {
            return await _httpClient.GetStringAsync(biosUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger?.Warn("OEM", $"No se pudo consultar GetPDBIOS de ASUS: {ex.Message}");
            return null;
        }
    }

    public static IReadOnlyList<OemPackageEntry> ParseAsusBiosJson(string json)
    {
        var results = new List<OemPackageEntry>();
        if (string.IsNullOrWhiteSpace(json))
            return results;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Result", out var resultEl) ||
            !resultEl.TryGetProperty("Obj", out var objArr) ||
            objArr.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (var group in objArr.EnumerateArray())
        {
            var catName = group.TryGetProperty("Name", out var cn) ? cn.GetString()?.Trim() ?? string.Empty : string.Empty;
            if (!catName.Equals("BIOS", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!group.TryGetProperty("Files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var file in filesArr.EnumerateArray())
            {
                var isRelease = file.TryGetProperty("IsRelease", out var relEl) ? relEl.GetString() : "1";
                if (isRelease == "0") continue;

                var dlUrl = string.Empty;
                if (file.TryGetProperty("DownloadUrl", out var urlObj) && urlObj.ValueKind == JsonValueKind.Object &&
                    urlObj.TryGetProperty("Global", out var gEl))
                {
                    dlUrl = gEl.GetString()?.Trim() ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                var version = file.TryGetProperty("Version", out var vEl) ? vEl.GetString()?.Trim() ?? string.Empty : string.Empty;
                var title = file.TryGetProperty("Title", out var tEl) ? tEl.GetString()?.Trim() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                    title = string.IsNullOrWhiteSpace(version) ? "ASUS BIOS" : $"ASUS BIOS {version}";

                var dateRaw = file.TryGetProperty("ReleaseDate", out var dEl) ? dEl.GetString() : null;
                var sizeRaw = file.TryGetProperty("FileSize", out var sEl) ? sEl.GetString() : null;
                var sha256 = file.TryGetProperty("sha256", out var shEl) ? shEl.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(sha256)) sha256 = null;

                results.Add(new OemPackageEntry(
                    "ASUS",
                    title,
                    version,
                    DriverVersionComparer.ParseDriverDate(dateRaw),
                    dlUrl,
                    "BIOS",
                    ParseSizeBytes(sizeRaw),
                    "ASUS",
                    "x64",
                    sha256));

                // Only surface the newest released BIOS entry
                break;
            }
        }

        return results;
    }

    private static string ExtractSubgroupToken(string title)
    {
        var lower = title.ToLowerInvariant();
        if (lower.Contains("mei") || lower.Contains("management engine")) return "mei";
        if (lower.Contains("rapid") || lower.Contains("irst") || lower.Contains("vmd")) return "irst";
        if (lower.Contains("realtek") || lower.Contains("rtl")) return "realtek";
        if (lower.Contains("intel")) return "intel";
        if (lower.Contains("amd")) return "amd";
        if (lower.Contains("nvidia")) return "nvidia";
        if (lower.Contains("qualcomm")) return "qualcomm";
        if (lower.Contains("mediatek")) return "mediatek";
        return "default";
    }

    private async Task<string?> DownloadAndExtractCatalogXmlAsync(string cabUrl, string cacheName, CancellationToken cancellationToken)
    {
        var cacheDir = Path.Combine(_store.TempDownloadsDirectory, $"oem-{cacheName}");
        Directory.CreateDirectory(cacheDir);
        var cabPath = Path.Combine(cacheDir, $"{cacheName}.cab");

        using (var resp = await _httpClient.GetAsync(cabUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = new FileStream(cabPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await resp.Content.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
        }

        var expand = await ProcessRunner.RunAsync(
            "expand.exe",
            [cabPath, "-F:*.xml", cacheDir],
            timeout: TimeSpan.FromSeconds(45),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (expand.ExitCode != 0)
            return null;

        var xmlFile = Directory.EnumerateFiles(cacheDir, "*.xml").FirstOrDefault();
        return xmlFile is null ? null : await File.ReadAllTextAsync(xmlFile, cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyList<OemPackageEntry> ParseLenovoCatalogXml(string xmlContent, string machineType, bool isWindows11)
    {
        var results = new List<OemPackageEntry>();
        if (string.IsNullOrWhiteSpace(xmlContent)) return results;

        var doc = XDocument.Parse(xmlContent);
        var targetOs = isWindows11 ? "win11" : "win10";

        foreach (var model in doc.Descendants("Model"))
        {
            var types = model.Element("Types")?.Elements("Type").Select(e => e.Value.Trim()).ToList() ?? [];
            if (!string.IsNullOrWhiteSpace(machineType) &&
                types.Count > 0 &&
                !types.Any(t => t.Equals(machineType, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var modelName = model.Attribute("name")?.Value ?? machineType;
            foreach (var sccm in model.Elements("SCCM"))
            {
                var os = sccm.Attribute("os")?.Value ?? string.Empty;
                if (!string.IsNullOrEmpty(os) &&
                    !os.Equals(targetOs, StringComparison.OrdinalIgnoreCase) &&
                    !os.Equals("win10", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var url = sccm.Value.Trim();
                if (string.IsNullOrWhiteSpace(url)) continue;

                results.Add(new OemPackageEntry(
                    "Lenovo",
                    $"Lenovo {modelName} Driver Pack ({os})",
                    sccm.Attribute("version")?.Value ?? string.Empty,
                    DriverVersionComparer.ParseDriverDate(sccm.Attribute("date")?.Value),
                    url,
                    "DriverPack",
                    null,
                    string.Join(",", types),
                    url.Contains("arm64", StringComparison.OrdinalIgnoreCase) ? "ARM64" : "x64"));
            }
        }

        return results;
    }

    public static IReadOnlyList<OemPackageEntry> ParseDellCatalogXml(string xmlContent, string systemModelOrId, Architecture targetArch)
    {
        var results = new List<OemPackageEntry>();
        if (string.IsNullOrWhiteSpace(xmlContent)) return results;

        var doc = XDocument.Parse(xmlContent);
        var baseUrl = doc.Root?.Attribute("baseLocation")?.Value?.TrimEnd('/') ?? "downloads.dell.com";
        if (!baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            baseUrl = "https://" + baseUrl;

        foreach (var comp in doc.Descendants().Where(e => e.Name.LocalName == "SoftwareComponent"))
        {
            var pkgType = comp.Elements().FirstOrDefault(e => e.Name.LocalName == "ComponentType")?.Attribute("value")?.Value ?? string.Empty;
            if (!pkgType.Equals("DRVR", StringComparison.OrdinalIgnoreCase) &&
                !pkgType.Equals("BIOS", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var supportedModels = comp.Descendants()
                .Where(e => e.Name.LocalName == "Model")
                .Select(e => $"{e.Attribute("systemID")?.Value} {e.Value}")
                .ToList();

            if (!string.IsNullOrWhiteSpace(systemModelOrId) &&
                supportedModels.Count > 0 &&
                !supportedModels.Any(m => m.Contains(systemModelOrId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var path = comp.Attribute("path")?.Value?.TrimStart('/') ?? string.Empty;
            if (string.IsNullOrEmpty(path)) continue;

            var nameEl = comp.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Display")?.Value?.Trim() ?? Path.GetFileName(path);
            var catEl = comp.Elements().FirstOrDefault(e => e.Name.LocalName == "Category")?.Attribute("value")?.Value ?? pkgType;
            var ver = comp.Attribute("vendorVersion")?.Value ?? comp.Attribute("dellVersion")?.Value ?? string.Empty;
            var dateStr = comp.Attribute("releaseDate")?.Value ?? comp.Attribute("dateTime")?.Value;
            long.TryParse(comp.Attribute("size")?.Value, out var size);

            var archToken = path.Contains("arm64", StringComparison.OrdinalIgnoreCase) || nameEl.Contains("ARM64", StringComparison.OrdinalIgnoreCase)
                ? "ARM64"
                : "x64";

            if (targetArch == Architecture.Arm64 && archToken != "ARM64") continue;
            if (targetArch == Architecture.X64 && archToken == "ARM64") continue;

            results.Add(new OemPackageEntry(
                "Dell",
                nameEl,
                ver,
                DriverVersionComparer.ParseDriverDate(dateStr),
                $"{baseUrl}/{path}",
                catEl,
                size > 0 ? size : null,
                string.Join(",", supportedModels),
                archToken));
        }

        return results;
    }

    public static IReadOnlyList<OemPackageEntry> ParseHpCatalogXml(string xmlContent, string systemIdOrModel, Architecture targetArch)
    {
        var results = new List<OemPackageEntry>();
        if (string.IsNullOrWhiteSpace(xmlContent)) return results;

        var doc = XDocument.Parse(xmlContent);
        foreach (var sp in doc.Descendants().Where(e => e.Name.LocalName is "SoftPaq" or "Package"))
        {
            var title = sp.Elements().FirstOrDefault(e => e.Name.LocalName is "Name" or "Title")?.Value?.Trim() ?? string.Empty;
            var url = sp.Elements().FirstOrDefault(e => e.Name.LocalName is "Url" or "DownloadUrl")?.Value?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(url)) continue;

            var modelsText = string.Join(" ", sp.Descendants().Where(e => e.Name.LocalName is "SystemId" or "Model").Select(e => e.Value));
            if (!string.IsNullOrWhiteSpace(systemIdOrModel) &&
                !string.IsNullOrWhiteSpace(modelsText) &&
                !modelsText.Contains(systemIdOrModel, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var ver = sp.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value?.Trim() ?? string.Empty;
            var cat = sp.Elements().FirstOrDefault(e => e.Name.LocalName == "Category")?.Value?.Trim() ?? "Driver";
            var dateStr = sp.Elements().FirstOrDefault(e => e.Name.LocalName is "DateReleased" or "ReleaseDate")?.Value;
            long.TryParse(sp.Elements().FirstOrDefault(e => e.Name.LocalName == "Size")?.Value, out var size);

            var archToken = title.Contains("ARM64", StringComparison.OrdinalIgnoreCase) || url.Contains("arm64", StringComparison.OrdinalIgnoreCase)
                ? "ARM64"
                : "x64";

            if (targetArch == Architecture.Arm64 && archToken != "ARM64") continue;
            if (targetArch == Architecture.X64 && archToken == "ARM64") continue;

            results.Add(new OemPackageEntry(
                "HP",
                string.IsNullOrWhiteSpace(title) ? Path.GetFileName(url) : title,
                ver,
                DriverVersionComparer.ParseDriverDate(dateStr),
                url,
                cat,
                size > 0 ? size : null,
                modelsText,
                archToken));
        }

        return results;
    }

    private static bool CategoryAndVendorMatchDevice(string category, string title, HardwareDevice device)
    {
        var combined = $"{category} {title}".ToLowerInvariant();
        var cls = device.DeviceClass.ToLowerInvariant();
        var devText = $"{device.FriendlyName} {device.Manufacturer} {device.ProviderName} {string.Join(' ', device.HardwareIds)}".ToLowerInvariant();

        // Check vendor consistency when package title names a specific silicon vendor
        if ((combined.Contains("realtek") || combined.Contains("rtl ")) &&
            !(devText.Contains("realtek") || devText.Contains("ven_10ec")))
            return false;
        if (combined.Contains("intel") && !(devText.Contains("intel") || devText.Contains("ven_8086") || devText.Contains("vid_8087")))
            return false;
        if (combined.Contains("nvidia") && !(devText.Contains("nvidia") || devText.Contains("ven_10de")))
            return false;
        if (combined.Contains("amd") && !(devText.Contains("amd") || devText.Contains("ven_1002") || devText.Contains("ven_1022")))
            return false;
        if (combined.Contains("qualcomm") && !(devText.Contains("qualcomm") || devText.Contains("ven_17cb")))
            return false;

        // Specific ME / Management Engine match
        if ((combined.Contains("mei") || combined.Contains("management engine")) &&
            !devText.Contains("management engine"))
            return false;

        if ((combined.Contains("lan") || combined.Contains("ethernet")) && cls == "net" &&
            !devText.Contains("wi-fi") && !devText.Contains("wifi") && !devText.Contains("wireless") && !devText.Contains("wan miniport"))
            return true;

        if ((combined.Contains("wireless") || combined.Contains("wifi") || combined.Contains("wi-fi") || combined.Contains("wlan")) &&
            cls == "net" && (devText.Contains("wi-fi") || devText.Contains("wifi") || devText.Contains("wireless")))
            return true;

        if ((combined.Contains("video") || combined.Contains("graphics") || combined.Contains("vga")) && cls == "display")
            return true;

        if ((combined.Contains("audio") || combined.Contains("sound")) && cls == "media" && !devText.Contains("streaming"))
            return true;

        if (combined.Contains("bluetooth") && cls == "bluetooth" && !devText.Contains("enumerador") && !devText.Contains("enumerator"))
            return true;

        if (combined.Contains("sata") && (cls == "hdc" || cls == "scsiadapter"))
            return true;

        if (combined.Contains("chipset") && cls == "system" && devText.Contains("management engine"))
            return true;

        return false;
    }

    private static IReadOnlyList<Architecture> InferArchitectures(string token, Architecture fallback) =>
        token.Equals("ARM64", StringComparison.OrdinalIgnoreCase)
            ? [Architecture.Arm64]
            : token.Equals("x64", StringComparison.OrdinalIgnoreCase)
                ? [Architecture.X64]
                : [fallback];

    private static long? ParseSizeBytes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = SizeRegex().Match(raw);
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
