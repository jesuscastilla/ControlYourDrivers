namespace ControlYourDrivers.Core.Models;

public readonly record struct OperationProgress(
    string Message,
    double? Percent = null,
    bool IsIndeterminate = true)
{
    public static OperationProgress Indeterminate(string message) => new(message, null, true);

    public static OperationProgress Determinate(string message, double percent) =>
        new(message, Math.Clamp(percent, 0.0, 100.0), false);

    public string PercentText => (!IsIndeterminate && Percent.HasValue) ? $"{Percent.Value:0}%" : string.Empty;
}

public sealed class OperationProgressReporter
{
    private readonly IProgress<string>? _status;
    private readonly IProgress<OperationProgress>? _progress;

    public OperationProgressReporter(IProgress<string>? status, IProgress<OperationProgress>? progress)
    {
        _status = status;
        _progress = progress;
    }

    public void ReportIndeterminate(string message)
    {
        _status?.Report(message);
        _progress?.Report(OperationProgress.Indeterminate(message));
    }

    public void ReportDeterminate(string message, double percent)
    {
        _status?.Report(message);
        _progress?.Report(OperationProgress.Determinate(message, percent));
    }
}
