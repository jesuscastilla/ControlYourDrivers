using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Services;

namespace ControlYourDrivers.Core.Providers;

public sealed class LocalCustomIndexProvider : IDriverIndexProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly DiagnosticLogger? _logger;

    public DriverSourceKind SourceKind => DriverSourceKind.LocalOrCustom;
    public string DisplayName => "Carpetas locales e índices JSON";

    public LocalCustomIndexProvider(HttpClient? httpClient = null, DiagnosticLogger? logger = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _logger = logger;
    }

    public async Task<IReadOnlyList<DriverCandidateMatch>> SearchUpdatesAsync(
        IReadOnlyList<HardwareDevice> devices,
        SystemInfoSummary systemInfo,
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!settings.EnableLocalAndCustomIndexProvider)
            return [];

        var matches = new List<DriverCandidateMatch>();

        // 1. Scan local folders for .inf / .zip / .cab
        foreach (var folder in settings.LocalDriverFolders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)))
        {
            status?.Report($"Escaneando repositorio local: {folder}");
            await Task.Run(() => ScanLocalFolder(folder, devices, systemInfo.OSArchitecture, matches, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }

        // 2. Fetch custom JSON index URLs
        foreach (var url in settings.CustomJsonIndexUrls.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            try
            {
                status?.Report($"Consultando índice JSON: {url}");
                var json = await _httpClient.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
                var doc = JsonSerializer.Deserialize<CustomJsonIndexDocument>(json, JsonOptions);
                if (doc?.Drivers is null) continue;

                foreach (var entry in doc.Drivers)
                {
                    if (!IsArchMatch(entry.Architecture, systemInfo.OSArchitecture))
                        continue;

                    foreach (var dev in devices)
                    {
                        foreach (var hw in entry.HardwareIds)
                        {
                            if (!HardwareIdNormalizer.HardwareIdsMatch(hw, dev.HardwareIds, dev.CompatibleIds, out var exact))
                                continue;

                            matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                            {
                                Source = DriverSourceKind.LocalOrCustom,
                                Title = string.IsNullOrWhiteSpace(entry.Title) ? $"{doc.IndexName} ({entry.Version})" : entry.Title,
                                ProviderName = entry.Provider,
                                VersionRaw = entry.Version,
                                ParsedVersion = DriverVersionComparer.ParseVersion(entry.Version),
                                DriverDate = DriverVersionComparer.ParseDriverDate(entry.DriverDate),
                                MatchedHardwareId = hw,
                                IsExactHardwareIdMatch = exact,
                                IsWhqlSigned = entry.IsWhql,
                                DownloadUrl = entry.DownloadUrl,
                                ExpectedSha256 = entry.Sha256,
                                EstimatedSizeBytes = entry.SizeBytes,
                                TargetArchitectures = ParseArchitectures(entry.Architecture)
                            }));
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Warn("CustomIndex", $"Error leyendo índice JSON '{url}': {ex.Message}");
            }
        }

        return matches;
    }

    private void ScanLocalFolder(
        string folder,
        IReadOnlyList<HardwareDevice> devices,
        Architecture targetArch,
        List<DriverCandidateMatch> matches,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var infFile in Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var meta = InfParserAndValidator.ParseFile(infFile);
                    var validation = InfParserAndValidator.ValidateMetadataForArchitecture(meta, targetArch);
                    if (!validation.IsCompatible) continue;

                    MatchInfMetadata(meta, infFile, devices, targetArch, matches);
                }
                catch { /* Skip unreadable INF */ }
            }

            foreach (var zipFile in Directory.EnumerateFiles(folder, "*.zip", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var archive = ZipFile.OpenRead(zipFile);
                    foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)))
                    {
                        using var reader = new StreamReader(entry.Open());
                        var content = reader.ReadToEnd();
                        var meta = InfParserAndValidator.ParseContent(content, entry.FullName);
                        if (!InfParserAndValidator.ValidateMetadataForArchitecture(meta, targetArch).IsCompatible)
                            continue;

                        MatchInfMetadata(meta, zipFile, devices, targetArch, matches);
                    }
                }
                catch { /* Skip corrupt zip */ }
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("LocalIndex", $"Error escaneando '{folder}': {ex.Message}");
        }
    }

    private static void MatchInfMetadata(
        ParsedInfMetadata meta,
        string sourcePath,
        IReadOnlyList<HardwareDevice> devices,
        Architecture targetArch,
        List<DriverCandidateMatch> matches)
    {
        foreach (var dev in devices)
        {
            foreach (var hw in meta.HardwareIds)
            {
                if (!HardwareIdNormalizer.HardwareIdsMatch(hw, dev.HardwareIds, dev.CompatibleIds, out var exact))
                    continue;

                matches.Add(new DriverCandidateMatch(dev.InstanceId, new DriverCandidate
                {
                    Source = DriverSourceKind.LocalOrCustom,
                    Title = $"{(string.IsNullOrWhiteSpace(meta.Provider) ? "Local" : meta.Provider)} — {Path.GetFileName(sourcePath)}",
                    ProviderName = meta.Provider,
                    VersionRaw = meta.VersionRaw,
                    ParsedVersion = meta.ParsedVersion,
                    DriverDate = meta.DriverDate,
                    MatchedHardwareId = hw,
                    IsExactHardwareIdMatch = exact,
                    IsWhqlSigned = false,
                    LocalArchiveOrInfPath = sourcePath,
                    TargetArchitectures = meta.DecoratedArchitectures.Count > 0
                        ? meta.DecoratedArchitectures.ToList()
                        : [targetArch]
                }));
                break;
            }
        }
    }

    private static bool IsArchMatch(string raw, Architecture target)
    {
        var lower = raw.Trim().ToLowerInvariant();
        if (lower is "any" or "all" or "universal") return true;
        if (lower is "arm64" or "ntarm64") return target == Architecture.Arm64;
        if (lower is "x64" or "amd64" or "ntamd64") return target == Architecture.X64;
        return false;
    }

    private static IReadOnlyList<Architecture> ParseArchitectures(string raw)
    {
        var lower = raw.Trim().ToLowerInvariant();
        return lower switch
        {
            "arm64" or "ntarm64" => [Architecture.Arm64],
            "any" or "all" => [Architecture.X64, Architecture.Arm64],
            _ => [Architecture.X64]
        };
    }
}
