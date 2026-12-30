using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ControlYourDrivers.Core.Matching;

public sealed class ParsedInfMetadata
{
    public string FilePath { get; init; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public string VersionRaw { get; set; } = string.Empty;
    public Version? ParsedVersion { get; set; }
    public DateOnly? DriverDate { get; set; }
    public HashSet<Architecture> DecoratedArchitectures { get; } = [];
    public bool HasUndecoratedNtSection { get; set; }
    public List<string> HardwareIds { get; } = [];
}

public readonly record struct InfArchitectureValidationResult(bool IsCompatible, string Reason);

public static partial class InfParserAndValidator
{
    [GeneratedRegex(@"^%([^%]+)%$")]
    private static partial Regex StringTokenRegex();

    [GeneratedRegex(@"\bNT(amd64|arm64|x86|arm)(?:\.[\d\.]*)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex NtDecorationRegex();

    public static ParsedInfMetadata ParseFile(string infFilePath)
    {
        var content = ReadInfText(infFilePath);
        return ParseContent(content, infFilePath);
    }

    public static string ReadInfText(string infFilePath)
    {
        var bytes = File.ReadAllBytes(infFilePath);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        // Heuristic for UTF-16 LE without BOM (common in Windows INF files)
        var nullCount = 0;
        var sampleLen = Math.Min(bytes.Length, 256);
        for (var i = 1; i < sampleLen; i += 2)
        {
            if (bytes[i] == 0) nullCount++;
        }
        if (sampleLen >= 16 && nullCount > sampleLen / 4)
            return Encoding.Unicode.GetString(bytes);

        return Encoding.UTF8.GetString(bytes);
    }

    public static ParsedInfMetadata ParseContent(string infContent, string filePath = "")
    {
        var meta = new ParsedInfMetadata { FilePath = filePath };
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var modelSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentSection = string.Empty;

        var lines = infContent.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

        // First pass: collect [Strings] and [Version] and [Manufacturer]
        foreach (var rawLine in lines)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            if (string.Equals(currentSection, "Strings", StringComparison.OrdinalIgnoreCase) ||
                currentSection.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                if (eq > 0)
                {
                    var key = line[..eq].Trim();
                    var val = line[(eq + 1)..].Trim().Trim('"');
                    strings.TryAdd(key, val);
                }
            }
            else if (string.Equals(currentSection, "Version", StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();

                if (string.Equals(key, "Class", StringComparison.OrdinalIgnoreCase))
                    meta.ClassName = val;
                else if (string.Equals(key, "Provider", StringComparison.OrdinalIgnoreCase))
                    meta.Provider = val;
                else if (string.Equals(key, "DriverVer", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = val.Split(',', 2);
                    if (parts.Length >= 1)
                        meta.DriverDate = DriverVersionComparer.ParseDriverDate(parts[0]);
                    if (parts.Length >= 2)
                    {
                        meta.VersionRaw = parts[1].Trim();
                        meta.ParsedVersion = DriverVersionComparer.ParseVersion(meta.VersionRaw);
                    }
                }
            }
            else if (string.Equals(currentSection, "Manufacturer", StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var rhs = line[(eq + 1)..].Trim();
                var parts = rhs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                var baseSection = parts[0];
                if (parts.Length == 1)
                {
                    meta.HasUndecoratedNtSection = true;
                    modelSections.Add(baseSection);
                }
                else
                {
                    for (var i = 1; i < parts.Length; i++)
                    {
                        var token = parts[i];
                        var match = NtDecorationRegex().Match(token);
                        if (match.Success)
                        {
                            var archToken = match.Groups[1].Value.ToLowerInvariant();
                            switch (archToken)
                            {
                                case "amd64":
                                    meta.DecoratedArchitectures.Add(Architecture.X64);
                                    break;
                                case "arm64":
                                    meta.DecoratedArchitectures.Add(Architecture.Arm64);
                                    break;
                                case "x86":
                                    meta.DecoratedArchitectures.Add(Architecture.X86);
                                    break;
                                case "arm":
                                    meta.DecoratedArchitectures.Add(Architecture.Arm);
                                    break;
                            }
                            modelSections.Add($"{baseSection}.{token}");
                        }
                        else if (string.Equals(token, "NT", StringComparison.OrdinalIgnoreCase))
                        {
                            meta.HasUndecoratedNtSection = true;
                            modelSections.Add($"{baseSection}.{token}");
                        }
                    }
                }
            }
        }

        // Resolve %String% tokens for provider
        if (!string.IsNullOrEmpty(meta.Provider))
        {
            var tokenMatch = StringTokenRegex().Match(meta.Provider);
            if (tokenMatch.Success && strings.TryGetValue(tokenMatch.Groups[1].Value, out var resolved))
                meta.Provider = resolved;
        }

        // Second pass: extract Hardware IDs from matched model sections
        var seenHwids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        currentSection = string.Empty;
        foreach (var rawLine in lines)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            if (!modelSections.Contains(currentSection))
                continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var rhs = line[(eq + 1)..].Trim();
            var parts = rhs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            for (var i = 1; i < parts.Length; i++)
            {
                var hwid = HardwareIdNormalizer.Normalize(parts[i]);
                if (hwid.Contains('\\') && seenHwids.Add(hwid))
                    meta.HardwareIds.Add(hwid);
            }
        }

        return meta;
    }

    public static InfArchitectureValidationResult ValidateForArchitecture(string infContent, Architecture targetArchitecture)
    {
        var meta = ParseContent(infContent);
        return ValidateMetadataForArchitecture(meta, targetArchitecture);
    }

    public static InfArchitectureValidationResult ValidateFileForArchitecture(string infFilePath, Architecture targetArchitecture)
    {
        var meta = ParseFile(infFilePath);
        return ValidateMetadataForArchitecture(meta, targetArchitecture);
    }

    public static InfArchitectureValidationResult ValidateMetadataForArchitecture(ParsedInfMetadata meta, Architecture targetArchitecture)
    {
        if (meta.DecoratedArchitectures.Count > 0)
        {
            if (meta.DecoratedArchitectures.Contains(targetArchitecture))
                return new InfArchitectureValidationResult(true, $"Compatible con {targetArchitecture}.");

            var found = string.Join(", ", meta.DecoratedArchitectures.OrderBy(a => a.ToString()));
            return new InfArchitectureValidationResult(
                false,
                $"Arquitectura incompatible: el archivo INF declara [{found}], pero este sistema es {targetArchitecture}.");
        }

        if (meta.HasUndecoratedNtSection)
        {
            return new InfArchitectureValidationResult(
                true,
                "INF genérico sin restricción de arquitectura (NT).");
        }

        return new InfArchitectureValidationResult(
            false,
            "No se encontraron secciones [Manufacturer] válidas en el archivo INF.");
    }

    private static string StripComment(string line)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuotes = !inQuotes;
            else if (line[i] == ';' && !inQuotes) return line[..i];
        }
        return line;
    }
}
