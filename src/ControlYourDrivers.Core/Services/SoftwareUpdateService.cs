using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ControlYourDrivers.Core.Services;

public sealed record SoftwareUpgradeBatchResult(int SucceededCount, int FailedCount, List<string> Details);

public sealed partial class SoftwareUpdateService
{
    private readonly DiagnosticLogger? _logger;

    private static readonly string[] HardwareCompanionKeywords =
    [
        "realtek", "nvidia", "intel", "amd", "radeon", "dolby", "thunderbolt",
        "waves", "nahimic", "dts", "asus", "myasus", "armoury", "lenovo",
        "vantage", "dell", "hewlett", "hp.", "hpinc", "samsung magician",
        "samsung.magician", "logitech", "razer", "corsair", "steelseries",
        "killer", "qualcomm", "synaptics", "elan", "asrock", "gigabyte", "msi"
    ];

    [GeneratedRegex(@"^\s*-{10,}\s*$")]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"\S+")]
    private static partial Regex NonWhitespaceTokenRegex();

    public SoftwareUpdateService(DiagnosticLogger? logger = null)
    {
        _logger = logger;
    }

    public static string ResolveWingetExecutable()
    {
        var aliasPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(aliasPath))
            return aliasPath;

        try
        {
            var winAppsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(winAppsDir))
            {
                var hostToken = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
                var candidates = Directory.EnumerateDirectories(winAppsDir, "Microsoft.DesktopAppInstaller_*")
                    .OrderByDescending(d => d.Contains(hostToken, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase);

                foreach (var dir in candidates)
                {
                    var exe = Path.Combine(dir, "winget.exe");
                    if (File.Exists(exe))
                        return exe;
                }
            }
        }
        catch { /* WindowsApps may deny listing when unelevated */ }

        return "winget.exe";
    }

    public async Task<SoftwareScanResult> ScanSoftwareAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var sw = Stopwatch.StartNew();
        var reporter = new OperationProgressReporter(status, operationProgress);
        reporter.ReportDeterminate("Analizando programas Win32 (WinGet) y aplicaciones UWP (Microsoft Store)...", 10);

        var wingetExe = ResolveWingetExecutable();
        var wingetAvailable = false;
        var wingetVersion = string.Empty;
        List<SoftwareUpdateItem> upgrades = [];

        var uwpTask = EnumerateInstalledStoreUwpAppsAsync(cancellationToken);

        try
        {
            var verRes = await ProcessRunner.RunAsync(
                wingetExe,
                ["--version"],
                timeout: TimeSpan.FromSeconds(15),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (verRes.ExitCode == 0 && !string.IsNullOrWhiteSpace(verRes.StandardOutput))
            {
                wingetAvailable = true;
                wingetVersion = verRes.StandardOutput.Trim();
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("Apps", $"WinGet no disponible: {ex.Message}");
        }

        if (wingetAvailable)
        {
            var args = new List<string>
            {
                "upgrade",
                "--accept-source-agreements",
                "--disable-interactivity"
            };
            if (settings.WingetIncludeUnknown) args.Add("--include-unknown");
            if (settings.WingetIncludePinned) args.Add("--include-pinned");

            try
            {
                reporter.ReportDeterminate($"Consultando WinGet {wingetVersion}...", 35);
                var upgRes = await ProcessRunner.RunAsync(
                    wingetExe,
                    args,
                    timeout: TimeSpan.FromMinutes(2),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                upgrades = ParseWingetUpgradeOutput(upgRes.StandardOutput).ToList();
                _logger?.Info("Apps", $"WinGet detectó {upgrades.Count} actualizaciones pendientes.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Error("Apps", "Error ejecutando winget upgrade", ex);
            }
        }

        reporter.ReportDeterminate("Enumerando aplicaciones UWP y Microsoft Store...", 85);
        var uwpApps = await uwpTask.ConfigureAwait(false);
        sw.Stop();

        var msg = wingetAvailable
            ? $"Análisis completado en {sw.Elapsed.TotalSeconds:0.1} s — {upgrades.Count} actualizaciones y {uwpApps.Count} apps UWP/Store."
            : $"WinGet no detectado; {uwpApps.Count} apps UWP/Store inventariadas.";

        reporter.ReportDeterminate(msg, 100);
        return new SoftwareScanResult
        {
            UpgradablePackages = upgrades,
            InstalledUwpApps = uwpApps,
            IsWingetAvailable = wingetAvailable,
            WingetVersion = wingetVersion,
            StatusMessage = msg,
            Duration = sw.Elapsed
        };
    }

    public async Task<SoftwareUpgradeBatchResult> UpgradeSelectedPackagesAsync(
        IReadOnlyList<SoftwareUpdateItem> selected,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? operationProgress = null)
    {
        var reporter = new OperationProgressReporter(status, operationProgress);
        var wingetExe = ResolveWingetExecutable();
        var succeeded = 0;
        var failed = 0;
        var details = new List<string>();

        for (var i = 0; i < selected.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = selected[i];
            var startPct = Math.Max(4.0, i * 100.0 / Math.Max(1, selected.Count));
            reporter.ReportDeterminate($"[{i + 1}/{selected.Count}] Actualizando {item.Name} ({item.AvailableVersion})...", startPct);

            var args = new List<string>
            {
                "upgrade",
                "--id", item.PackageId,
                "--exact",
                "--silent",
                "--accept-package-agreements",
                "--accept-source-agreements",
                "--disable-interactivity"
            };

            if (item.IsUnknownInstalledVersion)
                args.Add("--include-unknown");

            if (string.Equals(item.RawSource, "msstore", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--source");
                args.Add("msstore");
            }
            else if (string.Equals(item.RawSource, "winget", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--source");
                args.Add("winget");
            }

            try
            {
                var res = await ProcessRunner.RunAsync(
                    wingetExe,
                    args,
                    timeout: TimeSpan.FromMinutes(10),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (res.ExitCode == 0)
                {
                    succeeded++;
                    details.Add($"OK: {item.Name} → {item.AvailableVersion}");
                    _logger?.Info("Apps", $"Actualizado {item.PackageId} → {item.AvailableVersion}");
                }
                else
                {
                    failed++;
                    var summary = $"ERR ({res.ExitCode}): {item.Name}";
                    details.Add(summary);
                    _logger?.Warn("Apps", $"Error actualizando {item.PackageId}: exit={res.ExitCode} {res.StandardOutput.Trim()}");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                details.Add($"ERR: {item.Name} ({ex.Message})");
                _logger?.Error("Apps", $"Excepción actualizando {item.PackageId}", ex);
            }

            var endPct = (i + 1) * 100.0 / Math.Max(1, selected.Count);
            reporter.ReportDeterminate($"[{i + 1}/{selected.Count}] {item.Name} procesado.", endPct);
        }

        reporter.ReportDeterminate($"Actualización de programas finalizada: {succeeded} correctos, {failed} errores.", 100);
        return new SoftwareUpgradeBatchResult(succeeded, failed, details);
    }

    public Task<IReadOnlyList<InstalledUwpAppItem>> EnumerateInstalledStoreUwpAppsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<InstalledUwpAppItem>>(() =>
        {
            var items = new List<InstalledUwpAppItem>();
            try
            {
                var pm = new PackageManager();
                foreach (var pkg in pm.FindPackagesForUser(string.Empty))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        if (pkg.IsFramework || pkg.IsResourcePackage ||
                            (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && pkg.IsStub))
                            continue;
                        if (pkg.SignatureKind != PackageSignatureKind.Store)
                            continue;

                        var pkgName = pkg.Id.Name ?? string.Empty;
                        var displayName = pkgName;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(pkg.DisplayName))
                                displayName = pkg.DisplayName;
                        }
                        catch { /* Some system packages lack DisplayName metadata */ }

                        var ver = pkg.Id.Version;
                        var family = pkg.Id.FamilyName ?? string.Empty;
                        var pub = pkg.PublisherDisplayName ?? string.Empty;
                        var isCompanion = ClassifyHardwareCompanion(displayName, $"{pkgName} {family}");

                        items.Add(new InstalledUwpAppItem
                        {
                            DisplayName = displayName,
                            PackageName = pkgName,
                            PackageFamilyName = family,
                            Publisher = pub,
                            Version = $"{ver.Major}.{ver.Minor}.{ver.Build}.{ver.Revision}",
                            Architecture = pkg.Id.Architecture.ToString(),
                            IsHardwareCompanionApp = isCompanion
                        });
                    }
                    catch { /* Skip inaccessible Appx entry */ }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("UWP", $"Error enumerando apps Store/UWP con PackageManager: {ex.Message}");
            }

            return items
                .OrderByDescending(i => i.IsHardwareCompanionApp)
                .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    /// <summary>
    /// Invokes Windows MDM EnterpriseModernAppManagement UpdateScanMethod to trigger the native
    /// Microsoft Store InstallService to scan and install updates for all installed UWP/MSIX apps.
    /// </summary>
    public Task<(bool Succeeded, string Message)> TriggerMicrosoftStoreUwpUpdateScanAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var scope = new ManagementScope(@"\\.\root\cimv2\mdm\dmmap");
                scope.Connect();

                using var searcher = new ManagementObjectSearcher(
                    scope,
                    new ObjectQuery("SELECT * FROM MDM_EnterpriseModernAppManagement_AppManagement01"));

                var invoked = false;
                uint returnCode = 0;

                foreach (ManagementObject obj in searcher.Get())
                {
                    var res = obj.InvokeMethod("UpdateScanMethod", null);
                    if (res is not null)
                        returnCode = Convert.ToUInt32(res);
                    invoked = true;
                    break;
                }

                if (!invoked)
                    return (false, "No se encontró la instancia MDM_EnterpriseModernAppManagement_AppManagement01 en este equipo.");

                _logger?.Info("UWP", $"UpdateScanMethod invocado en Microsoft Store InstallService (código={returnCode}).");
                return returnCode == 0
                    ? (true, "Escaneo de actualizaciones UWP iniciado en Microsoft Store (InstallService). Windows descargará e instalará las apps pendientes en segundo plano.")
                    : (false, $"Microsoft Store InstallService devolvió el código {returnCode}.");
            }
            catch (Exception ex)
            {
                _logger?.Warn("UWP", $"Error invocando UpdateScanMethod: {ex.Message}");
                return (false, $"No se pudo iniciar el escaneo nativo de Microsoft Store: {ex.Message}");
            }
        }, cancellationToken);
    }

    public static bool ClassifyHardwareCompanion(string name, string idOrFamily)
    {
        var combined = $"{name} {idOrFamily}".ToLowerInvariant();
        return HardwareCompanionKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Language-independent parser for single or multi-table `winget upgrade` stdout (ES/EN),
    /// stripping spinner carriage returns and detecting explicit-target and pinned tables.
    /// </summary>
    public static IReadOnlyList<SoftwareUpdateItem> ParseWingetUpgradeOutput(string rawOutput)
    {
        var results = new List<SoftwareUpdateItem>();
        if (string.IsNullOrWhiteSpace(rawOutput))
            return results;

        var rawLines = rawOutput.Split('\n');
        var lines = new List<string>(rawLines.Length);
        foreach (var rawLine in rawLines)
        {
            // Split('\n') leaves the CR from Windows line endings at the end of each line.
            // Remove that terminator first, then discard any earlier spinner updates.
            var withoutLineEnding = rawLine.TrimEnd('\r');
            var crIdx = withoutLineEnding.LastIndexOf('\r');
            var clean = crIdx >= 0 ? withoutLineEnding[(crIdx + 1)..] : withoutLineEnding;
            lines.Add(clean);
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sectionContext = string.Empty;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!TableSeparatorRegex().IsMatch(line))
            {
                if (!string.IsNullOrWhiteSpace(line))
                    sectionContext += " " + line.Trim();
                continue;
            }

            if (i == 0) continue;
            var headerLine = lines[i - 1];
            var colStarts = NonWhitespaceTokenRegex().Matches(headerLine)
                .Select(m => m.Index)
                .ToList();

            if (colStarts.Count < 4)
                continue;

            var ctxBeforeHeader = sectionContext;
            var explicitTable = ctxBeforeHeader.Contains("explícit", StringComparison.OrdinalIgnoreCase) ||
                                ctxBeforeHeader.Contains("explicit", StringComparison.OrdinalIgnoreCase);
            var pinnedTable = ctxBeforeHeader.Contains("anclaje", StringComparison.OrdinalIgnoreCase) ||
                              ctxBeforeHeader.Contains("pinned", StringComparison.OrdinalIgnoreCase);
            sectionContext = string.Empty;

            // Parse data rows until blank line, new separator, or summary footer line
            for (var r = i + 1; r < lines.Count; r++)
            {
                var row = lines[r];
                if (string.IsNullOrWhiteSpace(row) || TableSeparatorRegex().IsMatch(row))
                {
                    i = r - 1;
                    break;
                }

                // Footer lines (e.g. "4 actualizaciones disponibles.") are shorter than column 3 start
                if (row.Length <= colStarts[2])
                {
                    i = r - 1;
                    break;
                }

                var parsed = ParseTableRow(row, colStarts, explicitTable, pinnedTable);
                if (parsed is null)
                {
                    i = r - 1;
                    break;
                }

                if (seenIds.Add(parsed.PackageId))
                    results.Add(parsed);

                i = r;
            }
        }

        return results;
    }

    private static SoftwareUpdateItem? ParseTableRow(string row, IReadOnlyList<int> colStarts, bool explicitTable, bool pinnedTable)
    {
        string SliceColumn(int index)
        {
            if (index >= colStarts.Count) return string.Empty;
            var start = colStarts[index];
            if (start >= row.Length) return string.Empty;
            var end = index + 1 < colStarts.Count ? Math.Min(colStarts[index + 1], row.Length) : row.Length;
            return end > start ? row[start..end].Trim().TrimEnd('…') : string.Empty;
        }

        var name = SliceColumn(0);
        var id = SliceColumn(1);
        var installed = SliceColumn(2);
        var available = SliceColumn(3);
        var source = colStarts.Count >= 5 ? SliceColumn(4) : "winget";

        // Fallback right-to-left whitespace tokenization when long app names shift column boundaries
        if (string.IsNullOrWhiteSpace(id) || id.Contains(' ') || string.IsNullOrWhiteSpace(available))
        {
            var tokens = row.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var minTokens = colStarts.Count >= 5 ? 5 : 4;
            if (tokens.Length < minTokens)
                return null;

            var tIdx = tokens.Length - 1;
            if (colStarts.Count >= 5)
                source = tokens[tIdx--];
            else
                source = "winget";

            available = tokens[tIdx--];
            installed = tokens[tIdx--];
            id = tokens[tIdx--];
            name = string.Join(' ', tokens[..(tIdx + 1)]).TrimEnd('…');
        }

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(available))
            return null;

        if (string.IsNullOrWhiteSpace(source))
            source = "winget";

        var isUnknown = installed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                        installed.Equals("Desconocido", StringComparison.OrdinalIgnoreCase) ||
                        installed.StartsWith("<", StringComparison.Ordinal);

        var sourceKind = source.Equals("msstore", StringComparison.OrdinalIgnoreCase)
            ? SoftwarePackageSource.MicrosoftStore
            : SoftwarePackageSource.Winget;

        return new SoftwareUpdateItem
        {
            Name = name,
            PackageId = id,
            InstalledVersion = installed,
            AvailableVersion = available,
            RawSource = source.ToLowerInvariant(),
            SourceKind = sourceKind,
            RequiresExplicitTargeting = explicitTable,
            IsUnknownInstalledVersion = isUnknown,
            IsPinned = pinnedTable,
            IsHardwareCompanionApp = ClassifyHardwareCompanion(name, id),
            IsSelectedForUpdate = !isUnknown && !pinnedTable
        };
    }
}
