using System.Net;
using System.Text;
using System.Text.Json;
using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Services;

public enum ReportExportFormat
{
    Html = 0,
    Json = 1,
    Txt = 2
}

public static class ReportExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GenerateReportContent(
        SystemInfoSummary systemInfo,
        IReadOnlyList<HardwareDevice> devices,
        ReportExportFormat format,
        string accentHexColor = "#0078D4")
    {
        var safeAccent = NormalizeHexColor(accentHexColor);

        return format switch
        {
            ReportExportFormat.Json => JsonSerializer.Serialize(new
            {
                GeneratedAt = DateTimeOffset.Now,
                AccentColor = safeAccent,
                System = systemInfo,
                Summary = new
                {
                    TotalDevices = devices.Count,
                    UpdatesAvailable = devices.Count(d => d.State == DriverUpdateState.UpdateAvailable),
                    MissingOrProblem = devices.Count(d => d.State == DriverUpdateState.MissingOrProblem),
                    FirmwareUpdates = devices.Count(d => d.State == DriverUpdateState.FirmwareUpdateAvailable)
                },
                Devices = devices.Select(d => new
                {
                    d.InstanceId,
                    d.FriendlyName,
                    d.DeviceClass,
                    d.Manufacturer,
                    d.InstalledVersionDisplay,
                    d.InstalledDateDisplay,
                    d.InfName,
                    d.IsSigned,
                    State = d.State.ToString(),
                    d.HardwareIds,
                    AvailableUpdate = d.BestCandidate is null ? null : new
                    {
                        Source = d.BestCandidate.SourceBadgeLabel,
                        d.BestCandidate.Title,
                        Version = d.BestCandidate.VersionDisplay,
                        Date = d.BestCandidate.DateDisplay
                    }
                })
            }, JsonOptions),

            ReportExportFormat.Txt => GeneratePlainText(systemInfo, devices),
            _ => GenerateHtml(systemInfo, devices, safeAccent)
        };
    }

    public static async Task SaveReportAsync(
        string filePath,
        SystemInfoSummary systemInfo,
        IReadOnlyList<HardwareDevice> devices,
        ReportExportFormat format,
        string accentHexColor = "#0078D4",
        CancellationToken cancellationToken = default)
    {
        var content = GenerateReportContent(systemInfo, devices, format, accentHexColor);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(filePath, content, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    private static string GeneratePlainText(SystemInfoSummary sys, IReadOnlyList<HardwareDevice> devices)
    {
        var sb = new StringBuilder();
        sb.AppendLine("========================================================================");
        sb.AppendLine("  ControlYourDrivers — Informe de Hardware y Controladores");
        sb.AppendLine("========================================================================");
        sb.AppendLine($"Fecha:        {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Equipo:       {sys.ComputerName} ({sys.OemManufacturer} {sys.OemModel})");
        sb.AppendLine($"Sistema:      {sys.OsName} (Build {sys.OsBuild})");
        sb.AppendLine($"Arquitectura: {sys.ArchitectureDisplay}");
        sb.AppendLine($"Dispositivos: {devices.Count}");
        sb.AppendLine("------------------------------------------------------------------------");

        foreach (var d in devices)
        {
            sb.AppendLine($"[{d.State}] {d.FriendlyName}");
            sb.AppendLine($"  Clase:      {d.DeviceClass} | Fabricante: {d.Manufacturer}");
            sb.AppendLine($"  HWID:       {d.PrimaryHardwareId}");
            sb.AppendLine($"  Instalado:  {d.InstalledVersionDisplay} ({d.InstalledDateDisplay}) [{d.InfName}]");
            if (d.BestCandidate is not null)
            {
                sb.AppendLine($"  Disponible: {d.BestCandidate.VersionDisplay} ({d.BestCandidate.DateDisplay}) via {d.BestCandidate.SourceBadgeLabel}");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string GenerateHtml(SystemInfoSummary sys, IReadOnlyList<HardwareDevice> devices, string accentHex)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"es\"><head><meta charset=\"utf-8\"/>");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"/>");
        sb.AppendLine("<title>ControlYourDrivers — Informe de Controladores</title>");
        sb.AppendLine("<style>");
        sb.AppendLine($":root {{ --accent: {accentHex}; --bg: #0f1115; --card: #181b22; --text: #f3f4f6; --muted: #9ca3af; --border: #2a2f3a; }}");
        sb.AppendLine("body { font-family: 'Segoe UI Variable', 'Segoe UI', system-ui, sans-serif; background: var(--bg); color: var(--text); margin: 0; padding: 32px; }");
        sb.AppendLine(".hero { background: linear-gradient(135deg, color-mix(in srgb, var(--accent) 28%, var(--card)), var(--card)); border: 1px solid var(--accent); border-radius: 14px; padding: 24px; margin-bottom: 24px; }");
        sb.AppendLine("h1 { margin: 0 0 8px 0; font-size: 24px; }");
        sb.AppendLine(".meta { color: var(--muted); font-size: 14px; }");
        sb.AppendLine(".badge { display: inline-block; padding: 3px 10px; border-radius: 999px; font-size: 12px; font-weight: 600; background: var(--accent); color: #fff; }");
        sb.AppendLine("table { width: 100%; border-collapse: collapse; background: var(--card); border-radius: 12px; overflow: hidden; border: 1px solid var(--border); }");
        sb.AppendLine("th, td { text-align: left; padding: 12px 14px; border-bottom: 1px solid var(--border); font-size: 13px; }");
        sb.AppendLine("th { background: rgba(255,255,255,0.03); color: var(--muted); font-weight: 600; }");
        sb.AppendLine("code { font-family: 'Cascadia Code', Consolas, monospace; font-size: 12px; color: #d1d5db; }");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<div class=\"hero\">");
        sb.AppendLine("<h1>ControlYourDrivers — Informe del Sistema</h1>");
        sb.AppendLine($"<div class=\"meta\">{WebUtility.HtmlEncode(sys.ComputerName)} • {WebUtility.HtmlEncode(sys.OemManufacturer)} {WebUtility.HtmlEncode(sys.OemModel)} • {WebUtility.HtmlEncode(sys.OsName)} ({WebUtility.HtmlEncode(sys.ArchitectureDisplay)}) • Generado {DateTimeOffset.Now:yyyy-MM-dd HH:mm}</div>");
        sb.AppendLine("</div>");
        sb.AppendLine("<table><thead><tr><th>Dispositivo</th><th>Clase</th><th>Hardware ID</th><th>Instalado</th><th>Disponible</th><th>Estado</th></tr></thead><tbody>");

        foreach (var d in devices)
        {
            var avail = d.BestCandidate is null
                ? "—"
                : $"{WebUtility.HtmlEncode(d.BestCandidate.VersionDisplay)} ({WebUtility.HtmlEncode(d.BestCandidate.DateDisplay)}) <span class=\"badge\">{WebUtility.HtmlEncode(d.BestCandidate.SourceBadgeLabel)}</span>";

            sb.AppendLine("<tr>");
            sb.AppendLine($"<td><strong>{WebUtility.HtmlEncode(d.FriendlyName)}</strong><br/><span class=\"meta\">{WebUtility.HtmlEncode(d.Manufacturer)}</span></td>");
            sb.AppendLine($"<td>{WebUtility.HtmlEncode(d.DeviceClass)}</td>");
            sb.AppendLine($"<td><code>{WebUtility.HtmlEncode(d.PrimaryHardwareId)}</code></td>");
            sb.AppendLine($"<td>{WebUtility.HtmlEncode(d.InstalledVersionDisplay)}<br/><span class=\"meta\">{WebUtility.HtmlEncode(d.InstalledDateDisplay)}</span></td>");
            sb.AppendLine($"<td>{avail}</td>");
            sb.AppendLine($"<td>{WebUtility.HtmlEncode(d.State.ToString())}</td>");
            sb.AppendLine("</tr>");
        }

        sb.AppendLine("</tbody></table></body></html>");
        return sb.ToString();
    }

    private static string NormalizeHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "#0078D4";
        var clean = hex.Trim();
        if (!clean.StartsWith('#')) clean = "#" + clean;
        return System.Text.RegularExpressions.Regex.IsMatch(clean, @"^#[0-9A-Fa-f]{6}$")
            ? clean.ToUpperInvariant()
            : "#0078D4";
    }
}
