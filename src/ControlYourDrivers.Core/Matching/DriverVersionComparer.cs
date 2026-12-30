using System.Globalization;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Matching;

public static partial class DriverVersionComparer
{
    [GeneratedRegex(@"\d+(?:\.\d+){1,3}")]
    private static partial Regex VersionPatternRegex();

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var match = VersionPatternRegex().Match(raw.Trim());
        if (!match.Success)
            return null;

        var parts = match.Value.Split('.');
        var nums = new int[4];
        for (var i = 0; i < Math.Min(parts.Length, 4); i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out nums[i]) || nums[i] < 0)
                return null;
        }

        return new Version(nums[0], nums[1], nums[2], nums[3]);
    }

    public static Version NormalizeFourPart(Version version) =>
        new(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));

    public static DateOnly? ParseDriverDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        string[] formats =
        [
            "yyyy-MM-dd",
            "MM/dd/yyyy",
            "M/d/yyyy",
            "dd/MM/yyyy",
            "d/M/yyyy",
            "yyyyMMdd",
            "MM-dd-yyyy",
            "dd.MM.yyyy"
        ];

        if (DateOnly.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact;

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            return DateOnly.FromDateTime(dt);

        if (trimmed.Length >= 8 && DateOnly.TryParseExact(trimmed[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var wmiDate))
            return wmiDate;

        return null;
    }

    /// <summary>
    /// Compares two candidates under the absolute-latest policy:
    /// Version (4-part) -> DriverDate -> Source priority -> Exact Hardware ID match.
    /// Returns > 0 if left is strictly better than right.
    /// </summary>
    public static int CompareCandidates(DriverCandidate left, DriverCandidate right)
    {
        var leftVer = left.ParsedVersion ?? ParseVersion(left.VersionRaw);
        var rightVer = right.ParsedVersion ?? ParseVersion(right.VersionRaw);

        if (leftVer is not null && rightVer is not null)
        {
            var verCmp = NormalizeFourPart(leftVer).CompareTo(NormalizeFourPart(rightVer));
            if (verCmp != 0)
                return verCmp;
        }
        else if (left.DriverDate.HasValue && right.DriverDate.HasValue)
        {
            var dateCmp = left.DriverDate.Value.CompareTo(right.DriverDate.Value);
            if (dateCmp != 0)
                return dateCmp;
        }
        else if (leftVer is not null && rightVer is null)
        {
            return 1;
        }
        else if (leftVer is null && rightVer is not null)
        {
            return -1;
        }

        if (left.DriverDate.HasValue && right.DriverDate.HasValue)
        {
            var dateCmp = left.DriverDate.Value.CompareTo(right.DriverDate.Value);
            if (dateCmp != 0)
                return dateCmp;
        }
        else if (left.DriverDate.HasValue)
        {
            return 1;
        }
        else if (right.DriverDate.HasValue)
        {
            return -1;
        }

        // Source priority tie-breaker (lower enum value = higher trust)
        var sourceCmp = right.Source.CompareTo(left.Source);
        if (sourceCmp != 0)
            return sourceCmp;

        // Exact HWID match tie-breaker
        var exactCmp = left.IsExactHardwareIdMatch.CompareTo(right.IsExactHardwareIdMatch);
        if (exactCmp != 0)
            return exactCmp;

        // WHQL signed tie-breaker
        return left.IsWhqlSigned.CompareTo(right.IsWhqlSigned);
    }

    public static bool IsCandidateNewerThanInstalled(HardwareDevice device, DriverCandidate candidate)
    {
        if (device.HasProblemOrMissingDriver)
            return true;

        var candVer = candidate.ParsedVersion ?? ParseVersion(candidate.VersionRaw);
        var instVer = device.InstalledVersion ?? ParseVersion(device.InstalledVersionRaw);

        if (candVer is not null && instVer is not null)
        {
            var cmp = NormalizeFourPart(candVer).CompareTo(NormalizeFourPart(instVer));
            if (cmp > 0) return true;
            if (cmp < 0) return false;

            // Equal version: compare dates if both present
            if (candidate.DriverDate.HasValue && device.InstalledDate.HasValue)
                return candidate.DriverDate.Value > device.InstalledDate.Value;

            return false;
        }

        if (candidate.DriverDate.HasValue && device.InstalledDate.HasValue)
            return candidate.DriverDate.Value > device.InstalledDate.Value;

        if (candVer is not null && instVer is null)
            return true;

        return false;
    }

    public static DriverCandidate? SelectBestCandidate(HardwareDevice device, IEnumerable<DriverCandidate> candidates)
    {
        DriverCandidate? best = null;
        foreach (var candidate in candidates)
        {
            if (!IsCandidateNewerThanInstalled(device, candidate))
                continue;

            if (best is null || CompareCandidates(candidate, best) > 0)
                best = candidate;
        }
        return best;
    }
}
