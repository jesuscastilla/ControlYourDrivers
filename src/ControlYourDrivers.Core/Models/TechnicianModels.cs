namespace ControlYourDrivers.Core.Models;

public enum TechToolCategory
{
    FullPresets = 0,
    SafetyAndBackup = 1,
    SystemRepair = 2,
    CleanupAndSpace = 3,
    DisksAndSmart = 4,
    DevicesTasksAndNet = 5,
    DevAndEnvironment = 6,
    CustomCommands = 7
}

public enum TechToolRiskLevel
{
    ReadOnlyAudit = 0,
    SafeReversible = 1,
    SystemModification = 2
}

public enum CustomCommandShellKind
{
    PowerShell = 0,
    CmdBatch = 1
}

public sealed class TechToolDefinition
{
    public string Id { get; set; } = string.Empty;
    public string TitleEs { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string DescriptionEs { get; set; } = string.Empty;
    public string DescriptionEn { get; set; } = string.Empty;
    public TechToolCategory Category { get; set; }
    public TechToolRiskLevel RiskLevel { get; set; }
    public string CommandPreview { get; set; } = string.Empty;
    public string EstimatedTime { get; set; } = string.Empty;
    public bool SupportsDryRun { get; set; } = true;
    public bool IsBasicKitDefault { get; set; }
    public bool IsCustom { get; set; }
    public string? CustomCommandId { get; set; }
}

public sealed class CustomTechCommand
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public CustomCommandShellKind Shell { get; set; } = CustomCommandShellKind.PowerShell;
    public string ScriptContent { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class TechToolExecutionResult
{
    public string ToolId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool Succeeded { get; set; }
    public bool WasDryRun { get; set; }
    public bool RebootRecommended { get; set; }
    public long FreedBytes { get; set; }
    public TimeSpan Duration { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string OutputLog { get; set; } = string.Empty;
}

public sealed record PathSanitizeResult(
    string Scope,
    string OriginalRaw,
    string CleanedRaw,
    IReadOnlyList<(string PathEntry, string Reason)> RemovedEntries,
    string? OriginalJavaHome,
    string? CleanedJavaHome,
    bool HasChanges);

public sealed class QuarantineItemRecord
{
    public string Categoria { get; set; } = string.Empty;
    public string RutaOriginal { get; set; } = string.Empty;
    public string RutaCuarentena { get; set; } = string.Empty;
    public bool EsCarpeta { get; set; }
    public double TamanoMB { get; set; }
    public string Fecha { get; set; } = DateTimeOffset.Now.ToString("o");
}
