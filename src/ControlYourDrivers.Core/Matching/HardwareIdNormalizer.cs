using System.Text.RegularExpressions;

namespace ControlYourDrivers.Core.Matching;

public static partial class HardwareIdNormalizer
{
    private static readonly string[] IgnoredPrefixes =
    [
        "ROOT\\",
        "STORAGE\\VOLUME",
        "SWD\\PRINTENUM",
        "SWD\\MMDEVAPI",
        "SWD\\RADIO",
        "SWD\\WPDBUSENUM",
        "HTREE\\ROOT",
        "TERMINPUT_BUS",
        "TS_USB_HUB_ENUMERATOR",
        "UMB\\",
        "SCSI\\DISK",
        "SCSI\\CDROM",
        "SCSI\\ENCLOSURE"
    ];

    private static readonly string[] IgnoredExactIds =
    [
        "COMPOSITEBUS",
        "PCI\\CC_0600",
        "PCI\\CC_0604",
        "PCI\\CC_060400",
        "PCI\\CC_0601",
        "PCI\\CC_060100",
        "USB\\COMPOSITE",
        "USB\\ROOT_HUB30"
    ];

    [GeneratedRegex(@"&REV_[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex RevSuffixRegex();

    [GeneratedRegex(@"&SUBSYS_[0-9A-F]+", RegexOptions.IgnoreCase)]
    private static partial Regex SubsysRegex();

    [GeneratedRegex(@"&MI_[0-9A-F]+", RegexOptions.IgnoreCase)]
    private static partial Regex MiSuffixRegex();

    public static string Normalize(string hardwareId)
    {
        if (string.IsNullOrWhiteSpace(hardwareId))
            return string.Empty;

        return hardwareId.Trim().Trim('"').ToUpperInvariant();
    }

    public static bool IsSearchableHardwareId(string? hardwareId)
    {
        if (string.IsNullOrWhiteSpace(hardwareId))
            return false;

        var id = Normalize(hardwareId);
        if (id.Length < 6 || !id.Contains('\\'))
            return false;

        foreach (var prefix in IgnoredPrefixes)
        {
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var exact in IgnoredExactIds)
        {
            if (string.Equals(id, exact, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Expands one or more device Hardware IDs into an ordered, deduplicated list
    /// from most specific (with SUBSYS / MI) to base vendor+device identifier.
    /// </summary>
    public static IReadOnlyList<string> BuildProgressiveSearchKeys(IEnumerable<string> hardwareIds)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        void AddIfValid(string raw)
        {
            var normalized = Normalize(raw);
            if (!IsSearchableHardwareId(normalized))
                return;
            if (seen.Add(normalized))
                ordered.Add(normalized);
        }

        foreach (var raw in hardwareIds)
        {
            var norm = Normalize(raw);
            if (!IsSearchableHardwareId(norm))
                continue;

            // Strip trailing &REV_xx first because catalogs almost never index exact silicon revision
            var withoutRev = RevSuffixRegex().Replace(norm, string.Empty);

            AddIfValid(withoutRev);

            // For PCI / HDAUDIO devices with SUBSYS, also add base VEN_xxxx&DEV_yyyy
            if (SubsysRegex().IsMatch(withoutRev))
            {
                var withoutSubsys = SubsysRegex().Replace(withoutRev, string.Empty);
                AddIfValid(withoutSubsys);
            }

            // For USB multi-interface devices, also add base VID_xxxx&PID_yyyy
            if (MiSuffixRegex().IsMatch(withoutRev))
            {
                var withoutMi = MiSuffixRegex().Replace(withoutRev, string.Empty);
                AddIfValid(withoutMi);
            }

            // For PCI class/func variants like PCI\VEN_8086&DEV_7A4C&CC_020000
            var ccIndex = withoutRev.IndexOf("&CC_", StringComparison.OrdinalIgnoreCase);
            if (ccIndex > 0)
            {
                AddIfValid(withoutRev[..ccIndex]);
            }
        }

        return ordered;
    }

    public static bool HardwareIdsMatch(string candidateHwId, IEnumerable<string> deviceHwIds, IEnumerable<string> deviceCompatibleIds, out bool isExactMatch)
    {
        var normCand = Normalize(candidateHwId);
        if (string.IsNullOrEmpty(normCand))
        {
            isExactMatch = false;
            return false;
        }

        var candNoRev = RevSuffixRegex().Replace(normCand, string.Empty);

        foreach (var hw in deviceHwIds)
        {
            var normHw = Normalize(hw);
            if (string.IsNullOrEmpty(normHw)) continue;
            var hwNoRev = RevSuffixRegex().Replace(normHw, string.Empty);

            if (string.Equals(normHw, normCand, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hwNoRev, candNoRev, StringComparison.OrdinalIgnoreCase))
            {
                isExactMatch = true;
                return true;
            }
        }

        // Prefix/base match on hardware IDs (e.g. candidate without SUBSYS matches device with SUBSYS)
        foreach (var hw in deviceHwIds)
        {
            var normHw = Normalize(hw);
            if (string.IsNullOrEmpty(normHw)) continue;
            var hwNoRev = RevSuffixRegex().Replace(normHw, string.Empty);

            if (hwNoRev.StartsWith(candNoRev, StringComparison.OrdinalIgnoreCase) &&
                candNoRev.Length >= 17 &&
                (hwNoRev.Length == candNoRev.Length || hwNoRev[candNoRev.Length] == '&'))
            {
                isExactMatch = false;
                return true;
            }
        }

        foreach (var comp in deviceCompatibleIds)
        {
            var normComp = Normalize(comp);
            if (string.IsNullOrEmpty(normComp)) continue;
            var compNoRev = RevSuffixRegex().Replace(normComp, string.Empty);

            if (string.Equals(normComp, normCand, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(compNoRev, candNoRev, StringComparison.OrdinalIgnoreCase))
            {
                isExactMatch = false;
                return true;
            }
        }

        isExactMatch = false;
        return false;
    }

    public static string? ExtractVendorId(IEnumerable<string> hardwareIds)
    {
        foreach (var raw in hardwareIds)
        {
            var norm = Normalize(raw);
            var match = Regex.Match(norm, @"(VEN|VID)_([0-9A-F]{4})", RegexOptions.IgnoreCase);
            if (match.Success)
                return match.Groups[2].Value.ToUpperInvariant();
        }
        return null;
    }
}
