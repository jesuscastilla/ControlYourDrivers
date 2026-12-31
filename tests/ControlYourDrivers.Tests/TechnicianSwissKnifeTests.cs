using System.Diagnostics;
using ControlYourDrivers.Core.Services;
using Xunit;

namespace ControlYourDrivers.Tests;

public sealed class TechnicianSwissKnifeTests
{
    private static SettingsAndHistoryStore CreateTempStore(out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"cyd-swiss-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        return new SettingsAndHistoryStore(tempDir);
    }

    [Fact]
    public void GetAllTools_ContainsAllBuiltInMaintenanceAndRepairTools()
    {
        var store = CreateTempStore(out var tempDir);
        try
        {
            var svc = new TechnicianSwissKnifeService(store);
            var tools = svc.GetAllTools();

            Assert.True(tools.Count >= 21);
            string[] expectedIds =
            [
                "preset_mantenimiento_integral",
                "backup_pre_repair_pack",
                "clean_disk_cleanup_sagerun",
                "clean_temp_dumps_caches",
                "clean_quarantine_remnants_lnk",
                "clean_restore_quarantine",
                "clean_large_files_and_onedrive_audit",
                "clean_onedrive_free_space",
                "repair_dism_restorehealth",
                "repair_dism_component_cleanup",
                "repair_sfc_scannow",
                "repair_windows_update_reset",
                "disk_smart_health",
                "disk_trim_defrag",
                "disk_chkdsk_scan",
                "disk_pagefile_optimize",
                "disk_wsl_vhdx_compact",
                "dev_ghost_pnp_cleanup",
                "dev_orphan_tasks_and_startup",
                "net_reset_and_flushdns",
                "env_sanitize_path_javahome",
                "env_clean_dev_caches"
            ];

            foreach (var id in expectedIds)
            {
                var tool = Assert.Single(tools, t => t.Id == id);
                Assert.False(string.IsNullOrWhiteSpace(tool.TitleEs));
                Assert.False(string.IsNullOrWhiteSpace(tool.TitleEn));
                Assert.False(string.IsNullOrWhiteSpace(tool.CommandPreview));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void AnalyzePathVariable_RemovesDeadAndDuplicatePaths_TrimsJavaHome_AndPreservesUnexpandedVars()
    {
        const string rawPath = @"%SystemRoot%\system32;""C:\Tools"";C:\DeadFolder;C:\tools\;C:\RealApp";
        const string rawJava = "\"C:\\Program Files\\Eclipse Adoptium\\jdk-21\\\"";

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Environment.ExpandEnvironmentVariables(@"%SystemRoot%\system32"),
            @"C:\Tools",
            @"C:\RealApp"
        };

        var result = TechnicianSwissKnifeService.AnalyzePathVariable(
            "Sistema",
            rawPath,
            rawJava,
            dir => existing.Contains(dir.TrimEnd('\\')));

        Assert.True(result.HasChanges);
        Assert.Equal(@"%SystemRoot%\system32;C:\Tools;C:\RealApp", result.CleanedRaw);
        Assert.Equal(@"C:\Program Files\Eclipse Adoptium\jdk-21", result.CleanedJavaHome);
        Assert.Equal(2, result.RemovedEntries.Count);
        Assert.Contains(result.RemovedEntries, r => r.PathEntry == @"C:\DeadFolder");
        Assert.Contains(result.RemovedEntries, r => r.PathEntry == @"C:\tools\" && r.Reason == "Duplicada");
    }

    [Fact]
    public void CleanConsoleLine_And_TryExtractProgressPercent_HandlesUtf16SfcAndDismOutput()
    {
        const string rawSfc = "V\0e\0r\0i\0f\0i\0c\0a\0c\0i\0ó\0n\0 74,5% completada.\0\r";
        var cleaned = ProcessRunner.CleanConsoleLine(rawSfc);

        Assert.Equal("Verificación 74,5% completada.", cleaned);
        Assert.True(ProcessRunner.TryExtractProgressPercent(cleaned, out var pct));
        Assert.Equal(74.5, pct, 2);

        Assert.True(ProcessRunner.TryExtractProgressPercent("[===========================70.0%========                  ]", out var dismPct));
        Assert.Equal(70.0, dismPct, 2);

        Assert.False(ProcessRunner.TryExtractProgressPercent("No percentage here", out _));
        Assert.False(ProcessRunner.TryExtractProgressPercent("Invalid 150% value", out _));
    }

    [Fact]
    public async Task ImportScriptFile_And_CustomCommandExecution_ClosesStdinOnPauseWithoutHanging()
    {
        var store = CreateTempStore(out var tempDir);
        try
        {
            var batPath = Path.Combine(tempDir, "test_diplotech.bat");
            await File.WriteAllTextAsync(batPath, "@echo off\r\necho Hola DiploTech\r\npause\r\nexit /b 0\r\n", TestContext.Current.CancellationToken);

            var svc = new TechnicianSwissKnifeService(store);
            var cmd = svc.ImportScriptFile(batPath);
            var lines = new List<string>();
            var sw = Stopwatch.StartNew();

            var results = await svc.ExecuteToolsBatchAsync(
                [$"custom_{cmd.Id}"],
                dryRun: false,
                onConsoleLine: lines.Add,
                cancellationToken: TestContext.Current.CancellationToken);

            sw.Stop();
            Assert.Single(results);
            Assert.True(results[0].Succeeded);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"El comando tardó demasiado ({sw.Elapsed.TotalSeconds:0.1} s); podría haberse bloqueado en 'pause'.");
            Assert.Contains(lines, l => l.Contains("Hola DiploTech", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
