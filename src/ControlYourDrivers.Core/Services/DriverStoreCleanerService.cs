using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Matching;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Services;

public sealed partial class DriverStoreCleanerService
{
    private readonly IPnpDeviceEnumerator _enumerator;
    private readonly DiagnosticLogger? _logger;

    [GeneratedRegex(@"\b(oem\d+\.inf)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OemInfRegex();

    public DriverStoreCleanerService(IPnpDeviceEnumerator enumerator, DiagnosticLogger? logger = null)
    {
        _enumerator = enumerator;
        _logger = logger;
    }

    public async Task<IReadOnlyList<DriverStorePackage>> AnalyzeDriverStoreAsync(CancellationToken cancellationToken = default)
    {
        var activeDevices = await _enumerator.EnumerateDevicesAsync(cancellationToken).ConfigureAwait(false);
        var activeInfs = activeDevices
            .Where(d => !string.IsNullOrWhiteSpace(d.InfName))
            .Select(d => d.InfName.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Also capture extension and software component INFs bound to present devices via pnputil
        try
        {
            var devDrivers = await ProcessRunner.RunAsync(
                "pnputil.exe",
                ["/enum-devices", "/drivers"],
                timeout: TimeSpan.FromMinutes(1),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var oem in ParseOemInfNames(devDrivers.StandardOutput))
                activeInfs.Add(oem);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Cleaner", $"No se pudo leer pnputil /enum-devices /drivers: {ex.Message}");
        }

        var enumResult = await ProcessRunner.RunAsync(
            "pnputil.exe",
            ["/enum-drivers"],
            timeout: TimeSpan.FromMinutes(1),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var fileRepoDir = Path.Combine(systemRoot, "System32", "DriverStore", "FileRepository");
        var infDir = Path.Combine(systemRoot, "INF");

        return await Task.Run(() =>
            BuildDriverStorePackages(enumResult.StandardOutput, activeInfs, infDir, fileRepoDir),
            cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyList<DriverStorePackage> BuildDriverStorePackages(
        string pnpUtilOutput,
        IReadOnlySet<string> activeInfNames,
        string windowsInfDirectory,
        string fileRepositoryDirectory)
    {
        var oemNames = ParseOemInfNames(pnpUtilOutput);

        var repoFoldersByOriginalInf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(fileRepositoryDirectory))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(fileRepositoryDirectory))
                {
                    var folderName = Path.GetFileName(dir);
                    var infIdx = folderName.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
                    if (infIdx <= 0) continue;

                    var origInf = folderName[..(infIdx + 4)];
                    if (!repoFoldersByOriginalInf.TryGetValue(origInf, out var list))
                    {
                        list = [];
                        repoFoldersByOriginalInf[origInf] = list;
                    }
                    list.Add(dir);
                }
            }
            catch { }
        }

        var packages = new List<DriverStorePackage>();
        foreach (var oemInf in oemNames)
        {
            var isInUse = activeInfNames.Contains(oemInf);
            var pkg = new DriverStorePackage
            {
                PublishedName = oemInf.ToLowerInvariant(),
                IsCurrentlyInUse = isInUse,
                IsSelectedForRemoval = false
            };

            var publishedInfPath = Path.Combine(windowsInfDirectory, oemInf);
            if (File.Exists(publishedInfPath))
            {
                try
                {
                    var meta = InfParserAndValidator.ParseFile(publishedInfPath);
                    pkg.Provider = meta.Provider;
                    pkg.ClassName = meta.ClassName;
                    pkg.DriverVersion = meta.VersionRaw;
                    pkg.DriverDate = meta.DriverDate;
                }
                catch { }
            }

            var origFromOutput = TryFindOriginalInfNear(pnpUtilOutput, oemInf);
            if (!string.IsNullOrEmpty(origFromOutput))
            {
                pkg.OriginalInfName = origFromOutput;
                if (repoFoldersByOriginalInf.TryGetValue(origFromOutput, out var dirs) && dirs.Count > 0)
                {
                    pkg.RepositoryFolderPath = dirs[0];
                    pkg.SizeBytes = SettingsAndHistoryStore.GetDirectorySize(dirs[0]);
                }
            }

            if (!pkg.IsCurrentlyInUse)
                pkg.IsSelectedForRemoval = true;

            packages.Add(pkg);
        }

        return packages
            .OrderBy(p => p.IsCurrentlyInUse)
            .ThenByDescending(p => p.SizeBytes)
            .ThenBy(p => p.PublishedName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<string> ParseOemInfNames(string pnpUtilOutput)
    {
        if (string.IsNullOrWhiteSpace(pnpUtilOutput))
            return [];

        return OemInfRegex().Matches(pnpUtilOutput)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<(int RemovedCount, int FailedCount, long FreedBytes, List<string> Errors)> DeleteOrphanedPackagesAsync(
        IEnumerable<DriverStorePackage> selectedPackages,
        CancellationToken cancellationToken = default)
    {
        var removed = 0;
        var failed = 0;
        long freed = 0;
        var errors = new List<string>();

        foreach (var pkg in selectedPackages.Where(p => !p.IsCurrentlyInUse))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // SAFETY: Never pass /force so Windows refuses if the driver became active
            var res = await ProcessRunner.RunAsync(
                "pnputil.exe",
                ["/delete-driver", pkg.PublishedName],
                timeout: TimeSpan.FromSeconds(45),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (res.ExitCode == 0)
            {
                removed++;
                freed += pkg.SizeBytes;
                _logger?.Info("Cleaner", $"Eliminado paquete huérfano {pkg.PublishedName} ({pkg.SizeDisplay}).");
            }
            else
            {
                failed++;
                errors.Add($"{pkg.PublishedName}: código {res.ExitCode}");
                _logger?.Warn("Cleaner", $"No se eliminó {pkg.PublishedName}: {res.StandardOutput.Trim()}");
            }
        }

        return (removed, failed, freed, errors);
    }

    private static string TryFindOriginalInfNear(string output, string oemInf)
    {
        var idx = output.IndexOf(oemInf, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return string.Empty;

        var snippetLen = Math.Min(350, output.Length - idx);
        var snippet = output.Substring(idx, snippetLen);
        var matches = Regex.Matches(snippet, @"\b([a-z0-9_\-\.]+\.inf)\b", RegexOptions.IgnoreCase);
        foreach (Match m in matches)
        {
            var val = m.Groups[1].Value;
            if (!val.Equals(oemInf, StringComparison.OrdinalIgnoreCase))
                return val;
        }
        return string.Empty;
    }
}
