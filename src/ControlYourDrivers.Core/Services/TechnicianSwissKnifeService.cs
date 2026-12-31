using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ControlYourDrivers.Core.Models;
using ControlYourDrivers.Core.Native;
using Microsoft.Win32;

namespace ControlYourDrivers.Core.Services;

public sealed partial class TechnicianSwissKnifeService
{
    private const uint HWND_BROADCAST = 0xffff;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly SettingsAndHistoryStore _store;
    private readonly DiagnosticLogger? _logger;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    public TechnicianSwissKnifeService(SettingsAndHistoryStore store, DiagnosticLogger? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    public IReadOnlyList<TechToolDefinition> GetAllTools(IReadOnlyList<CustomTechCommand>? customCommands = null)
    {
        var list = GetBuiltInTools().ToList();
        var customs = customCommands ?? _store.LoadCustomCommands();
        foreach (var cmd in customs)
        {
            list.Add(new TechToolDefinition
            {
                Id = $"custom_{cmd.Id}",
                TitleEs = cmd.Title,
                TitleEn = cmd.Title,
                DescriptionEs = string.IsNullOrWhiteSpace(cmd.Description) ? "Comando personalizado guardado." : cmd.Description,
                DescriptionEn = string.IsNullOrWhiteSpace(cmd.Description) ? "Saved custom command." : cmd.Description,
                Category = TechToolCategory.CustomCommands,
                RiskLevel = TechToolRiskLevel.SystemModification,
                CommandPreview = cmd.Shell == CustomCommandShellKind.CmdBatch ? "CMD / BAT" : "PowerShell",
                EstimatedTime = "Personalizado",
                SupportsDryRun = false,
                IsBasicKitDefault = false,
                IsCustom = true,
                CustomCommandId = cmd.Id
            });
        }
        return list;
    }

    private static IReadOnlyList<TechToolDefinition> GetBuiltInTools() =>
    [
        new()
        {
            Id = "preset_mantenimiento_integral",
            TitleEs = "Mantenimiento Integral DiploTech (4 Fases — Todo en 1)",
            TitleEn = "DiploTech Full Maintenance (4 Phases — All-in-One)",
            DescriptionEs = "Ejecuta en secuencia: Liberador de espacio (sagerun:64) + Temporales → TRIM/Optimización de discos → DISM RestoreHealth + WinSxS + SFC → Escaneo online CHKDSK.",
            DescriptionEn = "Runs in sequence: Disk Cleanup (sagerun:64) + Temp → TRIM/Optimize drives → DISM RestoreHealth + WinSxS + SFC → Online CHKDSK scan.",
            Category = TechToolCategory.FullPresets,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "cleanmgr /sagerun:64 → defrag /C /O → DISM + SFC → Repair-Volume",
            EstimatedTime = "15–30 min",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "backup_pre_repair_pack",
            TitleEs = "Paso 0: Pack de Respaldo Pre-Reparación",
            TitleEn = "Step 0: Pre-Repair Safety Backup Pack",
            DescriptionEs = "Crea Punto de Restauración en C:, exporta variables PATH/JAVA_HOME (.reg + .json sin expandir), claves Run, tareas programadas no-Microsoft, drivers OEM y PnP fantasma.",
            DescriptionEn = "Creates a Restore Point on C:, exports unexpanded PATH/JAVA_HOME (.reg + .json), Run keys, non-Microsoft scheduled tasks, OEM drivers, and ghost PnP list.",
            Category = TechToolCategory.SafetyAndBackup,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "SRSetRestorePointW + reg export + pnputil /enum-drivers",
            EstimatedTime = "1–3 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "clean_disk_cleanup_sagerun",
            TitleEs = "Liberador de Espacio Completo (cleanmgr /sagerun:64)",
            TitleEn = "Full Disk Cleanup (cleanmgr /sagerun:64)",
            DescriptionEs = "Habilita todas las casillas de VolumeCaches en el perfil 64 y ejecuta el Liberador de espacio de Windows de forma automática.",
            DescriptionEn = "Enables all VolumeCaches cleanup categories under profile 64 and executes Windows Disk Cleanup silently.",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "StateFlags0064=2 → cleanmgr.exe /sagerun:64",
            EstimatedTime = "2–10 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "clean_temp_dumps_caches",
            TitleEs = "Purgar Temporales, CrashDumps, WER y Cachés DirectX",
            TitleEn = "Purge Temp, CrashDumps, WER & DirectX Caches",
            DescriptionEs = "Vacía %TEMP%, Windows\\Temp, CrashDumps, D3DSCache e informes WER antiguos omitiendo archivos en uso.",
            DescriptionEn = "Empties %TEMP%, Windows\\Temp, CrashDumps, D3DSCache, and old WER reports while safely skipping locked files.",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "Remove-Item Temp, CrashDumps, D3DSCache, WER",
            EstimatedTime = "10–60 s",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "clean_quarantine_remnants_lnk",
            TitleEs = "Cuarentena Reversible de Restos de Windows y Accesos .lnk Rotos",
            TitleEn = "Reversible Quarantine: Windows Remnants & Broken .lnk Shortcuts",
            DescriptionEs = "Mueve (NO borra) $Windows.~WS, $Windows.~BT, $SysReset, found.000..009 y accesos directos rotos a Cuarentena con manifiesto y script restaurador automático.",
            DescriptionEn = "Moves (never deletes) $Windows.~WS, $Windows.~BT, $SysReset, found.000..009, and broken .lnk shortcuts into Quarantine with manifest and restore script.",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "robocopy /MOVE → Quarantine\\<fecha>\\ + Restaurar_Cuarentena.ps1",
            EstimatedTime = "10–60 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "clean_restore_quarantine",
            TitleEs = "Restaurar Última Cuarentena",
            TitleEn = "Restore Latest Quarantine",
            DescriptionEs = "Devuelve todos los elementos de la cuarentena más reciente a sus rutas originales exactas leyendo manifiesto.json.",
            DescriptionEn = "Restores all items from the newest Quarantine folder back to their exact original paths using manifiesto.json.",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "manifiesto.json → Restaurar a ruta original",
            EstimatedTime = "10–60 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "clean_large_files_and_onedrive_audit",
            TitleEs = "Auditoría de Archivos Gigantes (Top 25) y Espacio OneDrive",
            TitleEn = "Large Files Audit (Top 25) & OneDrive Disk Usage",
            DescriptionEs = "Solo lectura: muestra los 25 archivos más pesados en Descargas/Perfil de usuario y el espacio local real en disco de las subcarpetas de OneDrive.",
            DescriptionEn = "Read-only: lists the 25 largest files in Downloads/User profile and real local on-disk GB used by OneDrive subfolders.",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.ReadOnlyAudit,
            CommandPreview = "Get-ChildItem | Sort Length -Desc | Select -First 25",
            EstimatedTime = "5–30 s",
            SupportsDryRun = false,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "clean_onedrive_free_space",
            TitleEs = "Liberar Espacio Local de OneDrive (Solo en la nube)",
            TitleEn = "Free OneDrive Local Space (Files On-Demand)",
            DescriptionEs = "Aplica attrib +U -P a la carpeta OneDrive detectada sin borrar ningún archivo de la nube (pasa archivos locales a petición).",
            DescriptionEn = "Applies attrib +U -P to the detected OneDrive folder without deleting anything from the cloud (Files On-Demand).",
            Category = TechToolCategory.CleanupAndSpace,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "attrib +U -P \"%OneDrive%\\*\" /S /D",
            EstimatedTime = "1–5 min",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "repair_dism_restorehealth",
            TitleEs = "Reparar Imagen de Windows (DISM /RestoreHealth)",
            TitleEn = "Repair Windows Image (DISM /RestoreHealth)",
            DescriptionEs = "Analiza y repara el almacén de componentes de Windows (en modo Simulación ejecuta /CheckHealth).",
            DescriptionEn = "Scans and repairs the Windows component store (runs /CheckHealth in Simulation mode).",
            Category = TechToolCategory.SystemRepair,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "DISM.exe /Online /Cleanup-Image /RestoreHealth",
            EstimatedTime = "5–15 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "repair_dism_component_cleanup",
            TitleEs = "Limpiar Componentes Obsoletos WinSxS (DISM)",
            TitleEn = "Clean Obsolete WinSxS Components (DISM)",
            DescriptionEs = "Elimina versiones antiguas de actualizaciones acumulativas en WinSxS (en Simulación ejecuta /AnalyzeComponentStore).",
            DescriptionEn = "Removes superseded Windows update components from WinSxS (runs /AnalyzeComponentStore in Simulation mode).",
            Category = TechToolCategory.SystemRepair,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "DISM.exe /Online /Cleanup-Image /StartComponentCleanup",
            EstimatedTime = "2–8 min",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "repair_sfc_scannow",
            TitleEs = "Comprobar y Reparar Archivos del Sistema (SFC)",
            TitleEn = "Check & Repair System Files (SFC)",
            DescriptionEs = "Verifica la integridad de todos los archivos protegidos de Windows y reemplaza corruptos (en Simulación usa /verifyonly).",
            DescriptionEn = "Verifies all protected Windows system files and repairs corrupted ones (uses /verifyonly in Simulation mode).",
            Category = TechToolCategory.SystemRepair,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "sfc.exe /scannow",
            EstimatedTime = "3–10 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "repair_windows_update_reset",
            TitleEs = "Restablecer Servicios y Caché de Windows Update",
            TitleEn = "Reset Windows Update Services & Download Cache",
            DescriptionEs = "Detiene wuauserv/bits/cryptsvc, limpia SoftwareDistribution\\Download y reinicia los servicios para desbloquear actualizaciones atascadas.",
            DescriptionEn = "Stops wuauserv/bits/cryptsvc, clears SoftwareDistribution\\Download, and restarts services to unstick updates.",
            Category = TechToolCategory.SystemRepair,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "net stop wuauserv/bits → limpiar Download → net start",
            EstimatedTime = "30–90 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "disk_smart_health",
            TitleEs = "Salud SMART, Temperatura y Desgaste (SSD / NVMe / HDD)",
            TitleEn = "SMART Health, Temperature & Wear (SSD / NVMe / HDD)",
            DescriptionEs = "Muestra modelo, firmware, estado de salud, temperatura, desgaste (%) y horas de uso de todos los discos físicos.",
            DescriptionEn = "Reports model, firmware, health status, temperature, wear (%), and power-on hours for all physical disks.",
            Category = TechToolCategory.DisksAndSmart,
            RiskLevel = TechToolRiskLevel.ReadOnlyAudit,
            CommandPreview = "Get-PhysicalDisk | Get-StorageReliabilityCounter",
            EstimatedTime = "5–15 s",
            SupportsDryRun = false,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "disk_trim_defrag",
            TitleEs = "Optimización y TRIM en Todas las Unidades",
            TitleEn = "Optimize & TRIM All Drives",
            DescriptionEs = "Ejecuta ReTrim en SSDs y desfragmentación inteligente en HDDs (en Simulación solo analiza con /A).",
            DescriptionEn = "Runs ReTrim on SSDs and smart optimization on HDDs (analyze-only /A in Simulation mode).",
            Category = TechToolCategory.DisksAndSmart,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "defrag.exe /C /O /V",
            EstimatedTime = "1–5 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "disk_chkdsk_scan",
            TitleEs = "Análisis Online de Errores de Disco (CHKDSK / Repair-Volume)",
            TitleEn = "Online Disk Error Scan (CHKDSK / Repair-Volume)",
            DescriptionEs = "Escanea online todas las unidades fijas. Si detecta errores y no está en Simulación, programa reparación sin conexión al reiniciar.",
            DescriptionEn = "Scans all fixed volumes online. Schedules offline repair on next reboot if inconsistencies are found.",
            Category = TechToolCategory.DisksAndSmart,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "Repair-Volume -Scan / -OfflineScanAndFix",
            EstimatedTime = "1–5 min",
            SupportsDryRun = true,
            IsBasicKitDefault = true
        },
        new()
        {
            Id = "disk_pagefile_optimize",
            TitleEs = "Auditoría y Optimización de pagefile.sys (4–8 GB)",
            TitleEn = "Audit & Optimize pagefile.sys (4–8 GB)",
            DescriptionEs = "Compara RAM física, tamaño actual de pagefile.sys y uso pico. En PCs con >= 16 GB RAM y pagefile > 12 GB lo ajusta a 4096–8192 MB.",
            DescriptionEn = "Checks physical RAM, allocated pagefile, and peak usage. Adjusts oversized (> 12 GB) pagefile on >= 16 GB RAM PCs to 4096–8192 MB.",
            Category = TechToolCategory.DisksAndSmart,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "Win32_PageFileSetting → 4096–8192 MB",
            EstimatedTime = "5–15 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "disk_wsl_vhdx_compact",
            TitleEs = "Compactar Discos Virtuales WSL (ext4.vhdx)",
            TitleEn = "Compact WSL Virtual Disks (ext4.vhdx)",
            DescriptionEs = "Detecta automáticamente discos ext4.vhdx bajo %LOCALAPPDATA%\\wsl, cierra WSL y compacta con Optimize-VHD o diskpart.",
            DescriptionEn = "Auto-discovers ext4.vhdx under %LOCALAPPDATA%\\wsl, shuts down WSL, and compacts via Optimize-VHD or diskpart.",
            Category = TechToolCategory.DisksAndSmart,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "wsl --shutdown → Optimize-VHD / diskpart compact vdisk",
            EstimatedTime = "1–5 min",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "dev_ghost_pnp_cleanup",
            TitleEs = "Eliminar Dispositivos PnP Fantasma Seguros",
            TitleEn = "Remove Safe Ghost PnP Devices",
            DescriptionEs = "Elimina nodos desconectados de tipo WPD, VolumeSnapshot, USBSTOR DiskDrive y Generic Monitor. Protege impresoras, SmartCard/DNIe, Image y Biometric.",
            DescriptionEn = "Removes disconnected WPD, VolumeSnapshot, USBSTOR DiskDrive, and Generic Monitor nodes. Protects printers, SmartCard, Image, and Biometric devices.",
            Category = TechToolCategory.DevicesTasksAndNet,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "Get-PnpDevice (!Present) → pnputil /remove-device",
            EstimatedTime = "10–60 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "dev_orphan_tasks_and_startup",
            TitleEs = "Limpiar Tareas Huérfanas, Telemetría y Run Rotos",
            TitleEn = "Clean Orphan Tasks, Telemetry & Dead Run Entries",
            DescriptionEs = "Quita tareas OneDrive de SIDs borrados, Driver Booster SkipUAC, Intel Telemetry, deshabilita SoftLanding y respalda/limpia entradas Run con rutas muertas.",
            DescriptionEn = "Removes stale-SID OneDrive tasks, Driver Booster SkipUAC, Intel Telemetry, disables SoftLanding, and backs up/cleans Run keys pointing to missing EXEs.",
            Category = TechToolCategory.DevicesTasksAndNet,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "Unregister-ScheduledTask + Disable SoftLanding + Run cleanup",
            EstimatedTime = "15–45 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "net_reset_and_flushdns",
            TitleEs = "Reparación de Red y Caché DNS (flushdns + winsock + IP)",
            TitleEn = "Network Stack Reset & Flush DNS (flushdns + winsock + IP)",
            DescriptionEs = "Vacía caché DNS y tabla ARP, y restablece Winsock y TCP/IP para resolver cortes o problemas de conexión en equipos de clientes.",
            DescriptionEn = "Flushes DNS cache and ARP table, and resets Winsock and TCP/IP stack to resolve client connectivity issues.",
            Category = TechToolCategory.DevicesTasksAndNet,
            RiskLevel = TechToolRiskLevel.SystemModification,
            CommandPreview = "ipconfig /flushdns → arp -d * → netsh winsock/ip reset",
            EstimatedTime = "10–30 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "env_sanitize_path_javahome",
            TitleEs = "Sanear PATH y JAVA_HOME (preservando REG_EXPAND_SZ)",
            TitleEn = "Sanitize PATH & JAVA_HOME (preserving REG_EXPAND_SZ)",
            DescriptionEs = "Elimina rutas muertas/duplicadas en PATH y comillas/barras finales en JAVA_HOME con respaldo .json/.reg previo y señal WM_SETTINGCHANGE.",
            DescriptionEn = "Removes dead/duplicate PATH entries and trailing slashes/quotes on JAVA_HOME with prior .json/.reg backup and WM_SETTINGCHANGE broadcast.",
            Category = TechToolCategory.DevAndEnvironment,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "Registry (REG_EXPAND_SZ) + WM_SETTINGCHANGE",
            EstimatedTime = "5–15 s",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        },
        new()
        {
            Id = "env_clean_dev_caches",
            TitleEs = "Purgar Cachés de Desarrollo (pip, npm, Gradle, Go, NuGet, Choco)",
            TitleEn = "Purge Dev Caches (pip, npm, Gradle, Go, NuGet, Choco)",
            DescriptionEs = "Escanea y limpia cachés temporales de pip, npm, Gradle, Go, ChocolateyHttpCache, NuGet y temporales del SDK de Android (si existen en el equipo).",
            DescriptionEn = "Scans and purges temp caches for pip, npm, Gradle, Go, ChocolateyHttpCache, NuGet, and Android SDK temp folders when present.",
            Category = TechToolCategory.DevAndEnvironment,
            RiskLevel = TechToolRiskLevel.SafeReversible,
            CommandPreview = "pip/npm/go/dotnet nuget cache clean + Android temp",
            EstimatedTime = "30 s–3 min",
            SupportsDryRun = true,
            IsBasicKitDefault = false
        }
    ];

    public CustomTechCommand ImportScriptFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("No se encontró el script a importar.", filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var shell = ext is ".bat" or ".cmd" ? CustomCommandShellKind.CmdBatch : CustomCommandShellKind.PowerShell;
        var content = File.ReadAllText(filePath, Encoding.UTF8);

        var cmd = new CustomTechCommand
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = Path.GetFileNameWithoutExtension(filePath),
            Description = $"Importado desde {Path.GetFileName(filePath)}",
            Shell = shell,
            ScriptContent = content,
            CreatedAt = DateTimeOffset.Now
        };

        var existing = _store.LoadCustomCommands();
        existing.Add(cmd);
        _store.SaveCustomCommands(existing);
        return cmd;
    }

    public void SaveCustomCommand(CustomTechCommand command)
    {
        var list = _store.LoadCustomCommands();
        var idx = list.FindIndex(c => string.Equals(c.Id, command.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = command;
        else list.Add(command);
        _store.SaveCustomCommands(list);
    }

    public void DeleteCustomCommand(string commandId)
    {
        var list = _store.LoadCustomCommands()
            .Where(c => !string.Equals(c.Id, commandId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _store.SaveCustomCommands(list);
    }

    public static PathSanitizeResult AnalyzePathVariable(
        string scope,
        string rawPath,
        string? rawJavaHome,
        Func<string, bool>? directoryExists = null)
    {
        var existsFn = directoryExists ?? Directory.Exists;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keep = new List<string>();
        var removed = new List<(string PathEntry, string Reason)>();

        foreach (var segment in (rawPath ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(segment))
                continue;

            var clean = segment.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(clean))
                continue;

            var expanded = Environment.ExpandEnvironmentVariables(clean);
            if (!existsFn(expanded))
            {
                removed.Add((segment, "No existe en disco"));
            }
            else if (!seen.Add(clean.TrimEnd('\\')))
            {
                removed.Add((segment, "Duplicada"));
            }
            else
            {
                keep.Add(clean);
            }
        }

        string? cleanedJava = rawJavaHome;
        var javaChanged = false;
        if (!string.IsNullOrEmpty(rawJavaHome))
        {
            cleanedJava = rawJavaHome.Trim().Trim('"');
            if (cleanedJava.Length > 3 && cleanedJava.EndsWith('\\'))
                cleanedJava = cleanedJava.TrimEnd('\\');
            javaChanged = !string.Equals(cleanedJava, rawJavaHome, StringComparison.Ordinal);
        }

        var cleanedRaw = string.Join(";", keep);
        var pathChanged = removed.Count > 0 || (rawPath ?? string.Empty).Contains('"');

        return new PathSanitizeResult(
            scope,
            rawPath ?? string.Empty,
            cleanedRaw,
            removed,
            rawJavaHome,
            cleanedJava,
            pathChanged || javaChanged);
    }

    public async Task<IReadOnlyList<TechToolExecutionResult>> ExecuteToolsBatchAsync(
        IReadOnlyList<string> toolIds,
        bool dryRun,
        Action<string>? onConsoleLine = null,
        IProgress<OperationProgress>? operationProgress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<TechToolExecutionResult>();
        var allTools = GetAllTools().ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var validIds = toolIds.Where(id => allTools.ContainsKey(id)).ToList();
        if (validIds.Count == 0) return results;

        for (var i = 0; i < validIds.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tool = allTools[validIds[i]];
            var sliceStart = i * 100.0 / validIds.Count;
            var sliceSpan = 100.0 / validIds.Count;

            void Emit(string line) => onConsoleLine?.Invoke(line);
            void ReportSub(string msg, double fraction)
            {
                var pct = sliceStart + sliceSpan * Math.Clamp(fraction, 0.0, 1.0);
                operationProgress?.Report(OperationProgress.Determinate(msg, pct));
            }

            var modeTag = dryRun && tool.SupportsDryRun ? "[SIMULACIÓN] " : string.Empty;
            Emit($"===============================================================================");
            Emit($"[{i + 1}/{validIds.Count}] {modeTag}{tool.TitleEs}");
            Emit($"===============================================================================");
            ReportSub($"{modeTag}{tool.TitleEs}...", 0.02);

            var sw = Stopwatch.StartNew();
            var sb = new StringBuilder();
            void CaptureAndEmit(string line)
            {
                sb.AppendLine(line);
                Emit(line);
                if (ProcessRunner.TryExtractProgressPercent(line, out var subPct))
                    ReportSub($"{modeTag}{tool.TitleEs} ({subPct:0}%)", 0.05 + (subPct / 100.0) * 0.90);
            }

            TechToolExecutionResult result;
            try
            {
                result = tool.IsCustom && !string.IsNullOrWhiteSpace(tool.CustomCommandId)
                    ? await ExecuteCustomCommandAsync(tool, CaptureAndEmit, cancellationToken).ConfigureAwait(false)
                    : await ExecuteBuiltInToolAsync(tool, dryRun && tool.SupportsDryRun, CaptureAndEmit, ReportSub, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger?.Error("SwissKnife", $"Error ejecutando {tool.Id}", ex);
                CaptureAndEmit($"[ERROR] {ex.Message}");
                result = new TechToolExecutionResult
                {
                    ToolId = tool.Id,
                    Title = tool.TitleEs,
                    Succeeded = false,
                    WasDryRun = dryRun && tool.SupportsDryRun,
                    Summary = ex.Message
                };
            }

            sw.Stop();
            result.Duration = sw.Elapsed;
            result.OutputLog = sb.ToString();
            results.Add(result);

            CaptureAndEmit($"[{(result.Succeeded ? "OK" : "ERROR")}] {result.Summary} ({sw.Elapsed.TotalSeconds:0.1} s)");
            Emit(string.Empty);
            ReportSub($"Completado: {tool.TitleEs}", 1.0);
        }

        var okCount = results.Count(r => r.Succeeded);
        var failCount = results.Count - okCount;
        operationProgress?.Report(OperationProgress.Determinate($"Finalizado: {okCount} correctas, {failCount} con error.", 100));
        return results;
    }

    private async Task<TechToolExecutionResult> ExecuteCustomCommandAsync(
        TechToolDefinition tool,
        Action<string> emit,
        CancellationToken cancellationToken)
    {
        var cmd = _store.LoadCustomCommands().FirstOrDefault(c => c.Id == tool.CustomCommandId);
        if (cmd is null)
            return Fail(tool, false, "No se encontró el comando personalizado.");

        var ext = cmd.Shell == CustomCommandShellKind.CmdBatch ? ".bat" : ".ps1";
        var tempScript = Path.Combine(_store.TempDownloadsDirectory, $"cyd-custom-{Guid.NewGuid():N}{ext}");
        await File.WriteAllTextAsync(
            tempScript,
            cmd.ScriptContent,
            cmd.Shell == CustomCommandShellKind.CmdBatch ? Encoding.Default : Encoding.UTF8,
            cancellationToken).ConfigureAwait(false);

        try
        {
            var exe = cmd.Shell == CustomCommandShellKind.CmdBatch ? "cmd.exe" : ResolvePowerShellExe();
            IReadOnlyList<string> args = cmd.Shell == CustomCommandShellKind.CmdBatch
                ? ["/c", tempScript]
                : ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", tempScript];

            var run = await ProcessRunner.RunStreamingAsync(
                exe,
                args,
                onLine: emit,
                timeout: TimeSpan.FromMinutes(30),
                closeStandardInput: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new TechToolExecutionResult
            {
                ToolId = tool.Id,
                Title = tool.TitleEs,
                Succeeded = run.ExitCode == 0,
                Summary = run.ExitCode == 0 ? "Comando personalizado ejecutado correctamente." : $"Finalizó con código {run.ExitCode}."
            };
        }
        finally
        {
            try { if (File.Exists(tempScript)) File.Delete(tempScript); } catch { }
        }
    }

    private async Task<TechToolExecutionResult> ExecuteBuiltInToolAsync(
        TechToolDefinition tool,
        bool dryRun,
        Action<string> emit,
        Action<string, double> reportSub,
        CancellationToken cancellationToken)
    {
        switch (tool.Id)
        {
            case "preset_mantenimiento_integral":
            {
                long freed = 0;
                var reboot = false;
                reportSub("Fase 1/4: Liberador de espacio y temporales...", 0.05);
                var r1 = await RunDiskCleanupSagerunAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);
                var r1b = await RunTempDumpsCleanupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);
                freed += r1.FreedBytes + r1b.FreedBytes;

                reportSub("Fase 2/4: Optimización y TRIM de unidades...", 0.25);
                await RunTrimDefragAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

                reportSub("Fase 3/4: DISM RestoreHealth + WinSxS + SFC...", 0.45);
                var r3a = await RunDismRestoreHealthAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);
                var r3b = await RunDismComponentCleanupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);
                var r3c = await RunSfcAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

                reportSub("Fase 4/4: Escaneo online de discos (CHKDSK)...", 0.85);
                var r4 = await RunChkdskScanAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);
                reboot |= r4.RebootRecommended;

                var allOk = r1.Succeeded && r1b.Succeeded && r3a.Succeeded && r3b.Succeeded && r3c.Succeeded && r4.Succeeded;
                return new TechToolExecutionResult
                {
                    ToolId = tool.Id,
                    Title = tool.TitleEs,
                    Succeeded = allOk,
                    WasDryRun = dryRun,
                    RebootRecommended = reboot,
                    FreedBytes = freed,
                    Summary = dryRun
                        ? "Simulación de Mantenimiento Integral completada."
                        : (reboot
                            ? "Mantenimiento completado. Se recomienda reiniciar para reparar discos."
                            : $"Mantenimiento Integral completado ({FormatBytes(freed)} liberados).")
                };
            }

            case "backup_pre_repair_pack":
                return await RunPreRepairBackupPackAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "clean_disk_cleanup_sagerun":
                return await RunDiskCleanupSagerunAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "clean_temp_dumps_caches":
                return await RunTempDumpsCleanupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "clean_quarantine_remnants_lnk":
                return await RunQuarantineRemnantsAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "clean_restore_quarantine":
                return await RunRestoreLatestQuarantineAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "clean_large_files_and_onedrive_audit":
                return await RunLargeFilesAndOneDriveAuditAsync(tool, emit, cancellationToken).ConfigureAwait(false);

            case "clean_onedrive_free_space":
                return await RunOneDriveFreeSpaceAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "repair_dism_restorehealth":
                return await RunDismRestoreHealthAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "repair_dism_component_cleanup":
                return await RunDismComponentCleanupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "repair_sfc_scannow":
                return await RunSfcAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "repair_windows_update_reset":
                return await RunWindowsUpdateResetAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "disk_smart_health":
                return await RunSmartHealthAsync(tool, emit, cancellationToken).ConfigureAwait(false);

            case "disk_trim_defrag":
                return await RunTrimDefragAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "disk_chkdsk_scan":
                return await RunChkdskScanAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "disk_pagefile_optimize":
                return await RunPagefileOptimizeAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "disk_wsl_vhdx_compact":
                return await RunWslCompactAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "dev_ghost_pnp_cleanup":
                return await RunGhostPnpCleanupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "dev_orphan_tasks_and_startup":
                return await RunOrphanTasksAndStartupAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "net_reset_and_flushdns":
                return await RunNetworkResetAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "env_sanitize_path_javahome":
                return await RunSanitizePathAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            case "env_clean_dev_caches":
                return await RunCleanDevCachesAsync(tool, dryRun, emit, cancellationToken).ConfigureAwait(false);

            default:
                return Fail(tool, dryRun, $"Herramienta desconocida: {tool.Id}");
        }
    }

    private async Task<TechToolExecutionResult> RunPreRepairBackupPackAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var outDir = Path.Combine(_store.TechnicianBackupsDirectory, stamp);
        if (dryRun)
        {
            emit($"[SIMULACIÓN] Se crearía el respaldo completo en: {outDir}");
            emit("[SIMULACIÓN] Incluiría: Punto de restauración, Environment (.reg + .json sin expandir), Run (.reg), Tareas (.csv), Drivers OEM y PnP fantasma.");
            return Ok(tool, true, $"Simulación completada ({outDir}).");
        }

        Directory.CreateDirectory(outDir);
        emit($"Carpeta de respaldo: {outDir}");

        emit("1/4 Creando Punto de Restauración del Sistema...");
        var rp = await Task.Run(() => SystemRestoreInterop.CreateRestorePoint("DiploTech Pre-Reparacion"), ct).ConfigureAwait(false);
        emit(rp.Succeeded ? $"  [OK] {rp.Message}" : $"  [AVISO] {rp.Message}");

        emit("2/4 Exportando variables de entorno (Sistema y Usuario)...");
        await ProcessRunner.RunStreamingAsync("reg.exe", ["export", @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", Path.Combine(outDir, "env_sistema.reg"), "/y"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("reg.exe", ["export", @"HKCU\Environment", Path.Combine(outDir, "env_usuario.reg"), "/y"], emit, cancellationToken: ct).ConfigureAwait(false);
        SaveEnvironmentJsonBackup(Path.Combine(outDir, "PATH_y_JAVA_HOME.json"));

        emit("3/4 Exportando claves Run y tareas programadas no-Microsoft...");
        await ProcessRunner.RunStreamingAsync("reg.exe", ["export", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Path.Combine(outDir, "inicio_HKLM_Run.reg"), "/y"], null, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("reg.exe", ["export", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Path.Combine(outDir, "inicio_HKCU_Run.reg"), "/y"], null, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("reg.exe", ["export", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Path.Combine(outDir, "inicio_WOW64_Run.reg"), "/y"], null, cancellationToken: ct).ConfigureAwait(false);
        await RunPsAsync($"Get-ScheduledTask | Where-Object {{ $_.TaskPath -notlike '\\Microsoft*' }} | Select-Object TaskPath, TaskName, State, Author | Export-Csv -Path '{EscapePs(Path.Combine(outDir, "tareas_no_microsoft.csv"))}' -Encoding UTF8", emit, ct).ConfigureAwait(false);

        emit("4/4 Exportando inventario de drivers OEM y dispositivos PnP fantasma...");
        var drvRes = await ProcessRunner.RunAsync("pnputil.exe", ["/enum-drivers"], cancellationToken: ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "drivers_listado.txt"), drvRes.StandardOutput, Encoding.UTF8, ct).ConfigureAwait(false);
        await RunPsAsync($"Get-PnpDevice | Where-Object {{ -not $_.Present }} | Sort-Object Class, FriendlyName | Format-Table Class, FriendlyName, Status, InstanceId -AutoSize | Out-String -Width 400 | Out-File -FilePath '{EscapePs(Path.Combine(outDir, "dispositivos_fantasma.txt"))}' -Encoding UTF8", emit, ct).ConfigureAwait(false);

        return Ok(tool, false, $"Respaldo guardado en {outDir}");
    }

    private async Task<TechToolExecutionResult> RunDiskCleanupSagerunAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        if (dryRun)
        {
            emit("[SIMULACIÓN] Configuraría StateFlags0064=2 en HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\VolumeCaches\\* y ejecutaría cleanmgr.exe /sagerun:64.");
            return Ok(tool, true, "Simulación de cleanmgr /sagerun:64 completada.");
        }

        emit("Habilitando todas las categorías de limpieza en el perfil 64...");
        await RunPsAsync("Get-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\VolumeCaches\\*' -ErrorAction SilentlyContinue | ForEach-Object { New-ItemProperty -Path $_.PSPath -Name StateFlags0064 -Value 2 -PropertyType DWord -Force | Out-Null }", emit, ct).ConfigureAwait(false);

        emit("Ejecutando cleanmgr.exe /sagerun:64...");
        var run = await ProcessRunner.RunStreamingAsync("cleanmgr.exe", ["/sagerun:64"], emit, timeout: TimeSpan.FromMinutes(15), cancellationToken: ct).ConfigureAwait(false);
        return run.ExitCode == 0
            ? Ok(tool, false, "Liberador de espacio (sagerun:64) completado.")
            : Fail(tool, false, $"cleanmgr devolvió código {run.ExitCode}.");
    }

    private Task<TechToolExecutionResult> RunTempDumpsCleanupAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            (string Label, string Dir)[] targets =
            [
                ("Temp usuario", Path.GetTempPath()),
                ("Windows Temp", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")),
                ("CrashDumps", Path.Combine(localAppData, "CrashDumps")),
                ("D3DSCache", Path.Combine(localAppData, "D3DSCache")),
                ("WER ReportArchive", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "WER", "ReportArchive"))
            ];

            long totalBytes = 0;
            foreach (var (label, dir) in targets)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(dir)) continue;

                var bytes = MeasureDirBytesSafe(dir);
                if (dryRun)
                {
                    emit($"[SIMULACIÓN] {label} ({dir}): ~{FormatBytes(bytes)}");
                    totalBytes += bytes;
                    continue;
                }

                var freed = EmptyDirectoryContentsSafe(dir);
                totalBytes += freed;
                emit($"  [OK] {label}: liberados {FormatBytes(freed)} (archivos en uso omitidos).");
            }

            return Ok(tool, dryRun, dryRun
                ? $"Simulación: ~{FormatBytes(totalBytes)} limpiables."
                : $"Limpieza completada: {FormatBytes(totalBytes)} liberados.", freedBytes: totalBytes);
        }, ct);
    }

    private async Task<TechToolExecutionResult> RunQuarantineRemnantsAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var candidates = new List<string>();
        string[] rootRemnants = ["$Windows.~WS", "$Windows.~BT", "$SysReset"];
        foreach (var name in rootRemnants)
            candidates.Add(Path.Combine(sysDrive, name));
        for (var i = 0; i <= 9; i++)
            candidates.Add(Path.Combine(sysDrive, $"found.00{i}"));

        var presentDirs = candidates.Where(Directory.Exists).ToList();
        var brokenLnks = FindBrokenShortcuts();

        if (presentDirs.Count == 0 && brokenLnks.Count == 0)
        {
            emit("No se detectaron restos de actualización de Windows ni accesos directos .lnk rotos.");
            return Ok(tool, dryRun, "Equipo limpio de restos y accesos rotos.");
        }

        foreach (var d in presentDirs)
            emit($"  Resto detectado: {d} ({FormatBytes(MeasureDirBytesSafe(d))})");
        foreach (var (lnk, target) in brokenLnks)
            emit($"  Acceso roto: {lnk} → {target}");

        if (dryRun)
            return Ok(tool, true, $"Simulación: {presentDirs.Count} carpetas y {brokenLnks.Count} accesos rotos se moverían a Cuarentena.");

        var qDir = Path.Combine(_store.QuarantineDirectory, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(qDir);
        var manifest = new List<QuarantineItemRecord>();
        long totalBytes = 0;

        foreach (var dir in presentDirs)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = MeasureDirBytesSafe(dir);
            var rel = dir.Replace(":", string.Empty).TrimStart('\\');
            var dest = Path.Combine(qDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var rc = await ProcessRunner.RunAsync("robocopy.exe", [dir, dest, "/MOVE", "/E", "/R:1", "/W:1", "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS"], cancellationToken: ct).ConfigureAwait(false);
            if (rc.ExitCode < 8)
            {
                totalBytes += bytes;
                manifest.Add(new QuarantineItemRecord
                {
                    Categoria = "Restos Windows",
                    RutaOriginal = dir,
                    RutaCuarentena = dest,
                    EsCarpeta = true,
                    TamanoMB = Math.Round(bytes / (1024.0 * 1024.0), 2)
                });
                emit($"  [CUARENTENA] {dir}");
            }
            else
            {
                emit($"  [AVISO] robocopy {rc.ExitCode} en {dir}");
            }
        }

        foreach (var (lnk, _) in brokenLnks)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var rel = lnk.Replace(":", string.Empty).TrimStart('\\');
                var dest = Path.Combine(qDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var len = new FileInfo(lnk).Length;
                File.Move(lnk, dest, overwrite: true);
                totalBytes += len;
                manifest.Add(new QuarantineItemRecord
                {
                    Categoria = "Acceso .lnk roto",
                    RutaOriginal = lnk,
                    RutaCuarentena = dest,
                    EsCarpeta = false,
                    TamanoMB = Math.Round(len / (1024.0 * 1024.0), 4)
                });
                emit($"  [CUARENTENA] {lnk}");
            }
            catch (Exception ex)
            {
                emit($"  [AVISO] No se pudo mover {lnk}: {ex.Message}");
            }
        }

        await File.WriteAllTextAsync(Path.Combine(qDir, "manifiesto.json"), JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(qDir, "Restaurar_Cuarentena.ps1"), BuildRestoreQuarantineScript(), Encoding.UTF8, ct).ConfigureAwait(false);

        return Ok(tool, false, $"Movidos {manifest.Count} elementos ({FormatBytes(totalBytes)}) a {qDir}.", freedBytes: totalBytes);
    }

    private async Task<TechToolExecutionResult> RunRestoreLatestQuarantineAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var latest = Directory.EnumerateDirectories(_store.QuarantineDirectory)
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "manifiesto.json")));

        if (latest is null)
        {
            emit("No hay ninguna cuarentena guardada en este equipo.");
            return Ok(tool, dryRun, "Sin cuarentenas para restaurar.");
        }

        var items = JsonSerializer.Deserialize<List<QuarantineItemRecord>>(await File.ReadAllTextAsync(Path.Combine(latest, "manifiesto.json"), ct).ConfigureAwait(false), JsonOptions) ?? [];
        emit($"Cuarentena más reciente: {latest} ({items.Count} elementos).");
        if (dryRun)
        {
            foreach (var it in items) emit($"[SIMULACIÓN] Restauraría: {it.RutaOriginal}");
            return Ok(tool, true, $"Simulación: se restaurarían {items.Count} elementos.");
        }

        var restored = 0;
        foreach (var it in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(it.RutaCuarentena) && !Directory.Exists(it.RutaCuarentena)) continue;
            var parent = Path.GetDirectoryName(it.RutaOriginal);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (it.EsCarpeta)
            {
                Directory.CreateDirectory(it.RutaOriginal);
                var rc = await ProcessRunner.RunAsync("robocopy.exe", [it.RutaCuarentena, it.RutaOriginal, "/MOVE", "/E", "/R:1", "/W:1", "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS"], cancellationToken: ct).ConfigureAwait(false);
                if (rc.ExitCode < 8) { restored++; emit($"  [RESTAURADO] {it.RutaOriginal}"); }
            }
            else
            {
                File.Move(it.RutaCuarentena, it.RutaOriginal, overwrite: true);
                restored++;
                emit($"  [RESTAURADO] {it.RutaOriginal}");
            }
        }

        return Ok(tool, false, $"Restaurados {restored}/{items.Count} elementos desde cuarentena.");
    }

    private async Task<TechToolExecutionResult> RunLargeFilesAndOneDriveAuditAsync(TechToolDefinition tool, Action<string> emit, CancellationToken ct)
    {
        var script = """
            $downloads = Join-Path $env:USERPROFILE 'Downloads'
            if (Test-Path $downloads) {
              Write-Host '--- TOP 25 ARCHIVOS MAS PESADOS (Descargas) ---'
              Get-ChildItem -LiteralPath $downloads -Recurse -File -ErrorAction SilentlyContinue |
                Sort-Object Length -Descending | Select-Object -First 25 |
                Select-Object @{N='GB';E={[math]::Round($_.Length/1GB,2)}}, @{N='MB';E={[math]::Round($_.Length/1MB,0)}}, Name, LastWriteTime |
                Format-Table -AutoSize | Out-String -Width 180 | Write-Host
            }
            $od = $env:OneDrive
            if ($od -and (Test-Path -LiteralPath $od)) {
              Write-Host "--- ESPACIO REAL EN DISCO DE ONEDRIVE ($od) ---"
              Get-ChildItem -LiteralPath $od -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object {
                $files = Get-ChildItem -LiteralPath $_.FullName -Recurse -Force -File -ErrorAction SilentlyContinue |
                  Where-Object { ($_.Attributes -band 0x00400000) -eq 0 }
                $gb = [math]::Round((($files | Measure-Object Length -Sum).Sum / 1GB), 2)
                if ($gb -gt 0.05) { [PSCustomObject]@{ Carpeta = $_.Name; EnDiscoGB = $gb } }
              } | Sort-Object EnDiscoGB -Descending | Format-Table -AutoSize | Out-String -Width 140 | Write-Host
            } else {
              Write-Host 'No se detectó carpeta local %OneDrive%.'
            }
            """;
        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        return res.ExitCode == 0 ? Ok(tool, false, "Auditoría completada (solo lectura).") : Fail(tool, false, $"Código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunOneDriveFreeSpaceAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var od = Environment.GetEnvironmentVariable("OneDrive");
        if (string.IsNullOrWhiteSpace(od) || !Directory.Exists(od))
        {
            emit("No se detectó una carpeta %OneDrive% activa en este equipo.");
            return Ok(tool, dryRun, "Sin carpeta OneDrive detectada.");
        }

        if (dryRun)
        {
            emit($"[SIMULACIÓN] Ejecutaría: attrib.exe +U -P \"{od}\\*\" /S /D (no borra nada de la nube).");
            return Ok(tool, true, $"Simulación OneDrive completada ({od}).");
        }

        var run = await ProcessRunner.RunStreamingAsync("attrib.exe", ["+U", "-P", Path.Combine(od, "*"), "/S", "/D"], emit, timeout: TimeSpan.FromMinutes(15), cancellationToken: ct).ConfigureAwait(false);
        return run.ExitCode == 0
            ? Ok(tool, false, "OneDrive liberará el espacio local en segundo plano (Files On-Demand).")
            : Fail(tool, false, $"attrib devolvió código {run.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunDismRestoreHealthAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var arg = dryRun ? "/CheckHealth" : "/RestoreHealth";
        var res = await ProcessRunner.RunStreamingAsync("DISM.exe", ["/Online", "/Cleanup-Image", arg], emit, timeout: TimeSpan.FromMinutes(30), cancellationToken: ct).ConfigureAwait(false);
        return res.ExitCode == 0
            ? Ok(tool, dryRun, dryRun ? "DISM /CheckHealth completado." : "DISM /RestoreHealth completado.")
            : Fail(tool, dryRun, $"DISM devolvió código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunDismComponentCleanupAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var arg = dryRun ? "/AnalyzeComponentStore" : "/StartComponentCleanup";
        var res = await ProcessRunner.RunStreamingAsync("DISM.exe", ["/Online", "/Cleanup-Image", arg], emit, timeout: TimeSpan.FromMinutes(20), cancellationToken: ct).ConfigureAwait(false);
        return res.ExitCode == 0
            ? Ok(tool, dryRun, dryRun ? "Análisis WinSxS completado." : "Limpieza de WinSxS completada.")
            : Fail(tool, dryRun, $"DISM devolvió código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunSfcAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var arg = dryRun ? "/verifyonly" : "/scannow";
        var res = await ProcessRunner.RunStreamingAsync("sfc.exe", [arg], emit, timeout: TimeSpan.FromMinutes(25), cancellationToken: ct).ConfigureAwait(false);
        return res.ExitCode == 0
            ? Ok(tool, dryRun, dryRun ? "SFC /verifyonly completado." : "SFC /scannow completado.")
            : Fail(tool, dryRun, $"SFC devolvió código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunWindowsUpdateResetAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");
        var size = Directory.Exists(dlDir) ? MeasureDirBytesSafe(dlDir) : 0;
        if (dryRun)
        {
            emit($"[SIMULACIÓN] Detendría wuauserv/bits/cryptsvc, limpiaría {dlDir} (~{FormatBytes(size)}) y reiniciaría los servicios.");
            return Ok(tool, true, $"Simulación completada (~{FormatBytes(size)} en caché WU).", freedBytes: size);
        }

        await ProcessRunner.RunStreamingAsync("net.exe", ["stop", "wuauserv"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("net.exe", ["stop", "bits"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("net.exe", ["stop", "cryptsvc"], emit, cancellationToken: ct).ConfigureAwait(false);
        var freed = Directory.Exists(dlDir) ? EmptyDirectoryContentsSafe(dlDir) : 0;
        emit($"  [OK] SoftwareDistribution\\Download vaciada ({FormatBytes(freed)}).");
        await ProcessRunner.RunStreamingAsync("net.exe", ["start", "cryptsvc"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("net.exe", ["start", "bits"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("net.exe", ["start", "wuauserv"], emit, cancellationToken: ct).ConfigureAwait(false);
        return Ok(tool, false, $"Servicios de Windows Update restablecidos ({FormatBytes(freed)} liberados).", freedBytes: freed);
    }

    private async Task<TechToolExecutionResult> RunSmartHealthAsync(TechToolDefinition tool, Action<string> emit, CancellationToken ct)
    {
        var script = """
            Get-PhysicalDisk | Where-Object { $_.BusType -ne 'USB' } | ForEach-Object {
              $rc = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue
              [PSCustomObject]@{
                Disco       = $_.FriendlyName
                Bus         = $_.BusType
                FW          = $_.FirmwareVersion
                GB          = [math]::Round($_.Size/1GB, 1)
                Estado      = $_.HealthStatus
                TempC       = $rc.Temperature
                DesgastePct = $rc.Wear
                HorasUso    = $rc.PowerOnHours
              }
            } | Format-Table -AutoSize | Out-String -Width 180 | Write-Host
            """;
        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        return res.ExitCode == 0 ? Ok(tool, false, "Auditoría SMART completada.") : Fail(tool, false, $"Código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunTrimDefragAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        string[] args = dryRun ? ["/C", "/A", "/V"] : ["/C", "/O", "/V"];
        var res = await ProcessRunner.RunStreamingAsync("defrag.exe", args, emit, timeout: TimeSpan.FromMinutes(20), cancellationToken: ct).ConfigureAwait(false);
        return res.ExitCode == 0
            ? Ok(tool, dryRun, dryRun ? "Análisis de optimización completado." : "TRIM / Optimización completados.")
            : Fail(tool, dryRun, $"defrag devolvió código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunChkdskScanAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var script = dryRun
            ? """
              $vols = Get-Volume | Where-Object { $_.DriveType -eq 'Fixed' -and $_.DriveLetter }
              foreach ($v in $vols) {
                $dl = "$($v.DriveLetter):"
                Write-Host "-> Analizando online $dl ..."
                $scan = Repair-Volume -DriveLetter $v.DriveLetter -Scan
                Write-Host "   Resultado $dl : $scan"
              }
              """
            : """
              $needsReboot = $false
              $vols = Get-Volume | Where-Object { $_.DriveType -eq 'Fixed' -and $_.DriveLetter }
              foreach ($v in $vols) {
                $dl = "$($v.DriveLetter):"
                Write-Host "-> Analizando online $dl ..."
                $scan = Repair-Volume -DriveLetter $v.DriveLetter -Scan
                if ($scan -eq 'NoErrorsFound') {
                  Write-Host "   [OK] $dl limpio y sin errores."
                } else {
                  Write-Host "   [ALERTA] Inconsistencias en $dl ($scan). Programando reparación al reiniciar..."
                  Repair-Volume -DriveLetter $v.DriveLetter -OfflineScanAndFix
                  $needsReboot = $true
                }
              }
              if ($needsReboot) { exit 10 } else { exit 0 }
              """;

        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        var reboot = res.ExitCode == 10;
        var ok = res.ExitCode == 0 || reboot;
        return new TechToolExecutionResult
        {
            ToolId = tool.Id,
            Title = tool.TitleEs,
            Succeeded = ok,
            WasDryRun = dryRun,
            RebootRecommended = reboot,
            Summary = reboot
                ? "Se detectaron errores y se programó reparación en el próximo reinicio."
                : (ok ? "Todos los discos están sanos." : $"Error analizando discos (código {res.ExitCode}).")
        };
    }

    private async Task<TechToolExecutionResult> RunPagefileOptimizeAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var script = dryRun
            ? """
              $ramGB = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
              $pf = Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue | Select-Object -First 1
              if ($pf) {
                Write-Host "RAM física: $ramGB GB | Pagefile: $($pf.AllocatedBaseSize) MB | Uso pico: $($pf.PeakUsage) MB"
                if ($ramGB -ge 16 -and $pf.AllocatedBaseSize -gt 12288) {
                  Write-Host "[SIMULACIÓN] Ajustaría C:\pagefile.sys a 4096–8192 MB."
                } else {
                  Write-Host "[OK] Tamaño de pagefile adecuado para este equipo."
                }
              }
              """
            : """
              $ramGB = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
              $pf = Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue | Select-Object -First 1
              if ($pf) {
                Write-Host "RAM física: $ramGB GB | Pagefile actual: $($pf.AllocatedBaseSize) MB | Uso pico: $($pf.PeakUsage) MB"
                if ($ramGB -ge 16 -and $pf.AllocatedBaseSize -gt 12288) {
                  $cs = Get-CimInstance Win32_ComputerSystem
                  if ($cs.AutomaticManagedPagefile) { Set-CimInstance -InputObject $cs -Property @{ AutomaticManagedPagefile = $false } -ErrorAction Stop }
                  $pfSet = Get-CimInstance Win32_PageFileSetting -Filter "Name='C:\\pagefile.sys'" -ErrorAction SilentlyContinue
                  if ($pfSet) { Set-CimInstance -InputObject $pfSet -Property @{ InitialSize = 4096; MaximumSize = 8192 } -ErrorAction Stop }
                  else { New-CimInstance -ClassName Win32_PageFileSetting -Property @{ Name = 'C:\pagefile.sys'; InitialSize = 4096; MaximumSize = 8192 } -ErrorAction Stop | Out-Null }
                  Write-Host '[OK] Pagefile configurado a 4096–8192 MB (requiere reiniciar).'
                  exit 10
                } else {
                  Write-Host '[OK] No requiere ajuste.'
                }
              }
              """;
        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        var reboot = res.ExitCode == 10;
        return new TechToolExecutionResult
        {
            ToolId = tool.Id,
            Title = tool.TitleEs,
            Succeeded = res.ExitCode == 0 || reboot,
            WasDryRun = dryRun,
            RebootRecommended = reboot,
            Summary = reboot ? "pagefile.sys ajustado a 4096–8192 MB (requiere reiniciar)." : "Auditoría de pagefile.sys completada."
        };
    }

    private async Task<TechToolExecutionResult> RunWslCompactAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var wslRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wsl");
        var vhdxFiles = Directory.Exists(wslRoot)
            ? Directory.EnumerateFiles(wslRoot, "ext4.vhdx", SearchOption.AllDirectories).ToList()
            : [];

        if (vhdxFiles.Count == 0)
        {
            emit("No se detectaron discos virtuales ext4.vhdx de WSL en este equipo.");
            return Ok(tool, dryRun, "Sin discos WSL encontrados.");
        }

        long freedTotal = 0;
        if (dryRun)
        {
            foreach (var v in vhdxFiles)
                emit($"[SIMULACIÓN] Compactaría: {v} ({FormatBytes(new FileInfo(v).Length)})");
            return Ok(tool, true, $"Simulación WSL: {vhdxFiles.Count} disco(s) VHDX detectados.");
        }

        await ProcessRunner.RunStreamingAsync("wsl.exe", ["--shutdown"], emit, cancellationToken: ct).ConfigureAwait(false);
        await Task.Delay(2000, ct).ConfigureAwait(false);

        foreach (var v in vhdxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var before = new FileInfo(v).Length;
            emit($"Compactando {v} ({FormatBytes(before)})...");
            var dpScript = Path.Combine(_store.TempDownloadsDirectory, $"compact-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(dpScript, $"select vdisk file=\"{v}\"\r\nattach vdisk readonly\r\ncompact vdisk\r\ndetach vdisk\r\nexit\r\n", Encoding.ASCII, ct).ConfigureAwait(false);
            try
            {
                await ProcessRunner.RunStreamingAsync("diskpart.exe", ["/s", dpScript], emit, timeout: TimeSpan.FromMinutes(15), cancellationToken: ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(dpScript)) File.Delete(dpScript); } catch { }
            }
            var after = new FileInfo(v).Length;
            var diff = Math.Max(0, before - after);
            freedTotal += diff;
            emit($"  [OK] {FormatBytes(before)} → {FormatBytes(after)} (ahorrados {FormatBytes(diff)})");
        }

        return Ok(tool, false, $"Compactación WSL completada ({FormatBytes(freedTotal)} liberados).", freedBytes: freedTotal);
    }

    private async Task<TechToolExecutionResult> RunGhostPnpCleanupAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var dryFlag = dryRun ? "$true" : "$false";
        var script = $$"""
            $dry = {{dryFlag}}
            $fantasmas = Get-PnpDevice | Where-Object { -not $_.Present } | Where-Object {
              $id = [string]$_.InstanceId
              $name = [string]$_.FriendlyName
              $cls = [string]$_.Class
              if ($cls -in @('SmartCard','SmartCardReader','Printer','Image','Biometric','Display')) { return $false }
              if ($cls -in @('WPD','VolumeSnapshot')) { return $true }
              if ($cls -eq 'DiskDrive' -and $id -like 'USBSTOR\*') { return $true }
              if ($cls -eq 'Monitor' -and $name -like '*Generic Monitor*') { return $true }
              return $false
            } | Sort-Object Class, FriendlyName
            if (-not $fantasmas -or @($fantasmas).Count -eq 0) {
              Write-Host '[OK] No hay nodos PnP fantasma seguros pendientes.'
              exit 0
            }
            Write-Host "Nodos PnP fantasma seguros encontrados: $(@($fantasmas).Count)"
            foreach ($f in $fantasmas) {
              if ($dry) {
                Write-Host "  [SIMULACIÓN] Quitaría: $($f.FriendlyName) [$($f.Class)] $($f.InstanceId)"
              } else {
                Write-Host "  Quitando: $($f.FriendlyName) [$($f.Class)]"
                pnputil.exe /remove-device "$($f.InstanceId)" | Out-Null
              }
            }
            """;
        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        return res.ExitCode == 0 ? Ok(tool, dryRun, "Limpieza de dispositivos PnP fantasma completada.") : Fail(tool, dryRun, $"Código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunOrphanTasksAndStartupAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var dryFlag = dryRun ? "$true" : "$false";
        var bkDir = EscapePs(Path.Combine(_store.TechnicianBackupsDirectory, $"Run_{DateTime.Now:yyyyMMdd_HHmmss}"));
        var script = $$"""
            $dry = {{dryFlag}}
            $sidActual = ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
            $todas = Get-ScheduledTask | Where-Object { $_.TaskPath -notlike '\Microsoft*' }
            $eliminar = @()
            $eliminar += $todas | Where-Object { $_.TaskName -match '^OneDrive (Reporting|Startup) Task-(S-1-5-[\d-]+)$' -and $matches[2] -ne $sidActual }
            $eliminar += $todas | Where-Object { $_.TaskName -like 'Driver Booster SkipUAC*' -or ($_.TaskPath -eq '\Intel\' -and $_.TaskName -like 'Intel Telemetry*') }
            foreach ($t in $eliminar) {
              if ($dry) { Write-Host "  [SIMULACIÓN] Eliminaría tarea: $($t.TaskPath)$($t.TaskName)" }
              else { Unregister-ScheduledTask -TaskPath $t.TaskPath -TaskName $t.TaskName -Confirm:$false -ErrorAction SilentlyContinue; Write-Host "  [OK] Eliminada tarea: $($t.TaskName)" }
            }
            $soft = @($todas | Where-Object { $_.TaskPath -like '\SoftLanding*' -and $_.State -ne 'Disabled' })
            foreach ($s in $soft) {
              if ($dry) { Write-Host "  [SIMULACIÓN] Deshabilitaría SoftLanding: $($s.TaskName)" }
              else { Disable-ScheduledTask -TaskPath $s.TaskPath -TaskName $s.TaskName -ErrorAction SilentlyContinue | Out-Null; Write-Host "  [OK] Deshabilitada: $($s.TaskName)" }
            }
            $runKeys = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run')
            $dead = @()
            foreach ($rk in $runKeys) {
              $props = Get-ItemProperty -Path $rk -ErrorAction SilentlyContinue
              if (-not $props) { continue }
              foreach ($p in $props.PSObject.Properties) {
                if ($p.Name -in @('PSPath','PSParentPath','PSChildName','PSDrive','PSProvider')) { continue }
                $val = [string]$p.Value
                $exe = if ($val -match '^"([^"]+)"') { $matches[1] } else { ($val -split ' ')[0] }
                $exp = [Environment]::ExpandEnvironmentVariables($exe)
                if ($exp -match '^[A-Za-z]:\\.*\.exe$' -and -not (Test-Path -LiteralPath $exp)) {
                  $dead += [PSCustomObject]@{ Key = $rk; Name = $p.Name; Target = $exp }
                }
              }
            }
            if ($dead.Count -gt 0 -and -not $dry) {
              New-Item -ItemType Directory -Path '{{bkDir}}' -Force | Out-Null
              reg.exe export "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" '{{bkDir}}\HKLM_Run.reg' /y 2>$null | Out-Null
              reg.exe export "HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" '{{bkDir}}\HKCU_Run.reg' /y 2>$null | Out-Null
            }
            foreach ($d in $dead) {
              if ($dry) { Write-Host "  [SIMULACIÓN] Quitaría entrada Run muerta: $($d.Name) -> $($d.Target)" }
              else { Remove-ItemProperty -Path $d.Key -Name $d.Name -ErrorAction SilentlyContinue; Write-Host "  [OK] Quitada Run muerta: $($d.Name)" }
            }
            if ($eliminar.Count -eq 0 -and $soft.Count -eq 0 -and $dead.Count -eq 0) {
              Write-Host '[OK] No se detectaron tareas huérfanas ni entradas Run rotas.'
            }
            """;
        var res = await RunPsAsync(script, emit, ct).ConfigureAwait(false);
        return res.ExitCode == 0 ? Ok(tool, dryRun, "Revisión de tareas e inicio completada.") : Fail(tool, dryRun, $"Código {res.ExitCode}.");
    }

    private async Task<TechToolExecutionResult> RunNetworkResetAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        if (dryRun)
        {
            emit("[SIMULACIÓN] Ejecutaría: ipconfig /flushdns, arp -d *, netsh winsock reset y netsh int ip reset.");
            return Ok(tool, true, "Simulación de reparación de red completada.");
        }

        await ProcessRunner.RunStreamingAsync("ipconfig.exe", ["/flushdns"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("arp.exe", ["-d", "*"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("netsh.exe", ["winsock", "reset"], emit, cancellationToken: ct).ConfigureAwait(false);
        await ProcessRunner.RunStreamingAsync("netsh.exe", ["int", "ip", "reset"], emit, cancellationToken: ct).ConfigureAwait(false);
        return new TechToolExecutionResult
        {
            ToolId = tool.Id,
            Title = tool.TitleEs,
            Succeeded = true,
            RebootRecommended = true,
            Summary = "Red y DNS restablecidos (se recomienda reiniciar)."
        };
    }

    private Task<TechToolExecutionResult> RunSanitizePathAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            const string sysSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
            using var kSys = Registry.LocalMachine.OpenSubKey(sysSubKey, writable: false);
            using var kUsr = Registry.CurrentUser.OpenSubKey("Environment", writable: false);

            var sysPathRaw = kSys?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
            var sysJavaRaw = kSys?.GetValue("JAVA_HOME", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
            var usrPathRaw = kUsr?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
            var usrJavaRaw = kUsr?.GetValue("JAVA_HOME", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();

            var sysPlan = AnalyzePathVariable("Sistema", sysPathRaw, sysJavaRaw);
            var usrPlan = AnalyzePathVariable("Usuario", usrPathRaw, usrJavaRaw);

            foreach (var r in sysPlan.RemovedEntries) emit($"  [Sistema] Quitar ({r.Reason}): {r.PathEntry}");
            foreach (var r in usrPlan.RemovedEntries) emit($"  [Usuario] Quitar ({r.Reason}): {r.PathEntry}");
            if (!string.Equals(sysPlan.OriginalJavaHome, sysPlan.CleanedJavaHome, StringComparison.Ordinal))
                emit($"  [Sistema] JAVA_HOME: {sysPlan.OriginalJavaHome} → {sysPlan.CleanedJavaHome}");
            if (!string.Equals(usrPlan.OriginalJavaHome, usrPlan.CleanedJavaHome, StringComparison.Ordinal))
                emit($"  [Usuario] JAVA_HOME: {usrPlan.OriginalJavaHome} → {usrPlan.CleanedJavaHome}");

            if (!sysPlan.HasChanges && !usrPlan.HasChanges)
            {
                emit("PATH y JAVA_HOME están limpios (sin rutas muertas ni duplicadas).");
                return Ok(tool, dryRun, "PATH y JAVA_HOME ya están saneados.");
            }

            if (dryRun)
                return Ok(tool, true, $"Simulación: {sysPlan.RemovedEntries.Count + usrPlan.RemovedEntries.Count} rutas se limpiarían preservando REG_EXPAND_SZ.");

            var bkPath = Path.Combine(_store.TechnicianBackupsDirectory, $"PATH_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            SaveEnvironmentJsonBackup(bkPath);
            emit($"  [OK] Respaldo previo guardado en {bkPath}");

            if (sysPlan.HasChanges)
            {
                using var kSysW = Registry.LocalMachine.OpenSubKey(sysSubKey, writable: true)!;
                kSysW.SetValue("Path", sysPlan.CleanedRaw, RegistryValueKind.ExpandString);
                if (!string.Equals(sysPlan.OriginalJavaHome, sysPlan.CleanedJavaHome, StringComparison.Ordinal) && sysPlan.CleanedJavaHome is not null)
                    kSysW.SetValue("JAVA_HOME", sysPlan.CleanedJavaHome, RegistryValueKind.String);
            }

            if (usrPlan.HasChanges)
            {
                using var kUsrW = Registry.CurrentUser.OpenSubKey("Environment", writable: true)!;
                kUsrW.SetValue("Path", usrPlan.CleanedRaw, RegistryValueKind.ExpandString);
                if (!string.Equals(usrPlan.OriginalJavaHome, usrPlan.CleanedJavaHome, StringComparison.Ordinal) && usrPlan.CleanedJavaHome is not null)
                    kUsrW.SetValue("JAVA_HOME", usrPlan.CleanedJavaHome, RegistryValueKind.String);
            }

            SendMessageTimeout(new IntPtr(HWND_BROADCAST), WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 5000, out _);
            emit("  [OK] Señal WM_SETTINGCHANGE enviada a Windows.");
            return Ok(tool, false, $"Saneadas {sysPlan.RemovedEntries.Count + usrPlan.RemovedEntries.Count} rutas preservando REG_EXPAND_SZ.");
        }, ct);
    }

    private async Task<TechToolExecutionResult> RunCleanDevCachesAsync(TechToolDefinition tool, bool dryRun, Action<string> emit, CancellationToken ct)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        (string Label, string Dir)[] dirs =
        [
            ("pip cache", Path.Combine(localAppData, "pip", "cache")),
            ("npm cache", Path.Combine(localAppData, "npm-cache")),
            ("Gradle caches", Path.Combine(userProfile, ".gradle", "caches")),
            ("Go build cache", Path.Combine(localAppData, "go-build")),
            ("ChocolateyHttpCache", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ChocolateyHttpCache")),
            ("Android SDK .downloadIntermediates", Path.Combine(localAppData, "Android", "Sdk", ".downloadIntermediates")),
            ("Android SDK .temp", Path.Combine(localAppData, "Android", "Sdk", ".temp")),
            ("Android cache", Path.Combine(userProfile, ".android", "cache"))
        ];

        long totalBytes = 0;
        foreach (var (label, dir) in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(dir)) continue;
            var bytes = MeasureDirBytesSafe(dir);
            if (bytes <= 0) continue;
            if (dryRun)
            {
                emit($"  [SIMULACIÓN] {label}: {FormatBytes(bytes)} ({dir})");
                totalBytes += bytes;
            }
            else
            {
                var freed = EmptyDirectoryContentsSafe(dir);
                totalBytes += freed;
                emit($"  [OK] {label}: {FormatBytes(freed)} liberados.");
            }
        }

        if (!dryRun)
        {
            try
            {
                await ProcessRunner.RunStreamingAsync("dotnet", ["nuget", "locals", "http-cache", "--clear"], emit, timeout: TimeSpan.FromMinutes(2), cancellationToken: ct).ConfigureAwait(false);
            }
            catch { /* dotnet SDK may not be installed on client PCs */ }
        }

        return Ok(tool, dryRun, dryRun
            ? $"Simulación cachés dev: ~{FormatBytes(totalBytes)} limpiables."
            : $"Cachés de desarrollo purgadas ({FormatBytes(totalBytes)} liberados).", freedBytes: totalBytes);
    }

    private static Task<ProcessExecutionResult> RunPsAsync(string script, Action<string> emit, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes($"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8;\n{script}"));
        return ProcessRunner.RunStreamingAsync(
            ResolvePowerShellExe(),
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded],
            onLine: emit,
            timeout: TimeSpan.FromMinutes(25),
            encoding: Encoding.UTF8,
            closeStandardInput: true,
            cancellationToken: ct);
    }

    private static string ResolvePowerShellExe()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pwsh = Path.Combine(dir.Trim(), "pwsh.exe");
            if (File.Exists(pwsh)) return pwsh;
        }
        return "powershell.exe";
    }

    private static void SaveEnvironmentJsonBackup(string jsonPath)
    {
        using var kSys = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false);
        using var kUsr = Registry.CurrentUser.OpenSubKey("Environment", false);
        var obj = new
        {
            Fecha = DateTimeOffset.Now.ToString("o"),
            Machine_Path = kSys?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString(),
            Machine_PathKind = kSys?.GetValueKind("Path").ToString(),
            Machine_JavaHome = kSys?.GetValue("JAVA_HOME", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString(),
            User_Path = kUsr?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString(),
            User_PathKind = kUsr?.GetValueKind("Path").ToString(),
            User_JavaHome = kUsr?.GetValue("JAVA_HOME", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()
        };
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(obj, JsonOptions), Encoding.UTF8);
    }

    private static List<(string ShortcutPath, string MissingTarget)> FindBrokenShortcuts()
    {
        var results = new List<(string, string)>();
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        }.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);

        try
        {
            var wshType = Type.GetTypeFromProgID("WScript.Shell");
            if (wshType is null) return results;
            dynamic? wsh = Activator.CreateInstance(wshType);
            if (wsh is null) return results;

            foreach (var dir in dirs)
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    try
                    {
                        dynamic sc = wsh.CreateShortcut(lnk);
                        string target = sc.TargetPath?.ToString() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(target)) continue;
                        if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                            target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                            target.StartsWith("ms-", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var exp = Environment.ExpandEnvironmentVariables(target);
                        if (exp.Length >= 3 && exp[1] == ':' && exp[2] == '\\' && !File.Exists(exp) && !Directory.Exists(exp))
                            results.Add((lnk, exp));
                    }
                    catch { }
                }
            }
        }
        catch { }

        return results;
    }

    private static long MeasureDirBytesSafe(string rootDir)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static long EmptyDirectoryContentsSafe(string rootDir)
    {
        long freed = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    freed += len;
                }
                catch { /* Locked file skipped */ }
            }

            foreach (var sub in Directory.EnumerateDirectories(rootDir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(sub, recursive: false); } catch { }
            }
        }
        catch { }
        return freed;
    }

    private static string BuildRestoreQuarantineScript() =>
        """
        $ErrorActionPreference = 'Continue'
        $man = Join-Path $PSScriptRoot 'manifiesto.json'
        if (-not (Test-Path $man)) { Write-Host 'No se encontró manifiesto.json'; exit }
        $items = @(Get-Content $man -Raw -Encoding UTF8 | ConvertFrom-Json)
        foreach ($it in $items) {
          if (-not (Test-Path -LiteralPath $it.RutaCuarentena)) { continue }
          $padre = Split-Path -Path $it.RutaOriginal -Parent
          if ($padre -and -not (Test-Path -LiteralPath $padre)) { New-Item -ItemType Directory -Path $padre -Force | Out-Null }
          if ($it.EsCarpeta) {
            New-Item -ItemType Directory -Path $it.RutaOriginal -Force | Out-Null
            robocopy.exe "$($it.RutaCuarentena)" "$($it.RutaOriginal)" /MOVE /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NC /NS | Out-Null
          } else {
            Move-Item -LiteralPath $it.RutaCuarentena -Destination $it.RutaOriginal -Force
          }
          Write-Host "[RESTAURADO] $($it.RutaOriginal)" -ForegroundColor Green
        }
        """;

    private static TechToolExecutionResult Ok(TechToolDefinition tool, bool dryRun, string summary, long freedBytes = 0) =>
        new() { ToolId = tool.Id, Title = tool.TitleEs, Succeeded = true, WasDryRun = dryRun, Summary = summary, FreedBytes = freedBytes };

    private static TechToolExecutionResult Fail(TechToolDefinition tool, bool dryRun, string summary) =>
        new() { ToolId = tool.Id, Title = tool.TitleEs, Succeeded = false, WasDryRun = dryRun, Summary = summary };

    private static string EscapePs(string raw) => raw.Replace("'", "''");

    private static string FormatBytes(long bytes) => bytes switch
    {
        <= 0 => "0 MB",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB"
    };
}
