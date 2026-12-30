using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Matching;

public static partial class BiosVersionComparer
{
    [GeneratedRegex(@"&REV_([^&\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex HwIdRevRegex();

    [GeneratedRegex(@"^([A-Za-z]*)(\d+)([A-Za-z0-9]*)$")]
    private static partial Regex AlphaNumVersionRegex();

    public static string NormalizeBiosToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim().Trim('"', '\'', ' ');
        var biosIdx = trimmed.LastIndexOf("BIOS ", StringComparison.OrdinalIgnoreCase);
        if (biosIdx >= 0)
        {
            var afterBios = trimmed[(biosIdx + 5)..].Trim();
            if (!string.IsNullOrWhiteSpace(afterBios))
                trimmed = afterBios;
        }

        return trimmed;
    }

    public static bool IsBiosCandidateNewer(
        string? installedSmBiosVersion,
        HardwareDevice firmwareDevice,
        string? candidateBiosVersion)
    {
        if (string.IsNullOrWhiteSpace(candidateBiosVersion))
            return false;

        var candToken = NormalizeBiosToken(candidateBiosVersion);
        if (string.IsNullOrWhiteSpace(candToken))
            return false;

        // If any Firmware HWID explicitly reports &REV_<candToken>, that exact BIOS revision is already flashed.
        foreach (var hwId in firmwareDevice.HardwareIds)
        {
            var revMatch = HwIdRevRegex().Match(hwId);
            if (!revMatch.Success) continue;
            var hwRev = revMatch.Groups[1].Value.Trim();
            if (string.Equals(hwRev, candToken, StringComparison.OrdinalIgnoreCase))
                return false;
            if (long.TryParse(hwRev, out var hwRevNum) && long.TryParse(candToken, out var candNum) && hwRevNum == candNum)
                return false;
        }

        var instToken = !string.IsNullOrWhiteSpace(installedSmBiosVersion)
            ? NormalizeBiosToken(installedSmBiosVersion)
            : NormalizeBiosToken(firmwareDevice.InstalledVersionRaw);

        if (string.IsNullOrWhiteSpace(instToken))
            return false;

        if (string.Equals(instToken, candToken, StringComparison.OrdinalIgnoreCase))
            return false;

        // Case 1: both pure integers (e.g. ASUS "1801" vs "2803")
        if (long.TryParse(instToken, out var instInt) && long.TryParse(candToken, out var candInt))
            return candInt > instInt;

        // Case 2: both dotted versions (e.g. Dell/HP "1.24.0" vs "1.25.0")
        if (instToken.Contains('.') && candToken.Contains('.'))
        {
            var instVer = DriverVersionComparer.ParseVersion(instToken);
            var candVer = DriverVersionComparer.ParseVersion(candToken);
            if (instVer is not null && candVer is not null)
                return DriverVersionComparer.NormalizeFourPart(candVer) > DriverVersionComparer.NormalizeFourPart(instVer);
        }

        // Case 3: alphanumeric with matching leading alpha prefix (e.g. "F31" vs "F32", "A12" vs "A14")
        var instMatch = AlphaNumVersionRegex().Match(instToken);
        var candMatch = AlphaNumVersionRegex().Match(candToken);
        if (instMatch.Success && candMatch.Success &&
            string.Equals(instMatch.Groups[1].Value, candMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(instMatch.Groups[2].Value, out var iNum) &&
                long.TryParse(candMatch.Groups[2].Value, out var cNum))
            {
                if (cNum != iNum)
                    return cNum > iNum;

                return StringComparer.OrdinalIgnoreCase.Compare(candMatch.Groups[3].Value, instMatch.Groups[3].Value) > 0;
            }
        }

        // Never guess across incompatible BIOS version branches
        return false;
    }
}
