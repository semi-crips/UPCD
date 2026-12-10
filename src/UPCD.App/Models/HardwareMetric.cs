namespace UPCD.App.Models;

public sealed record HardwareMetric(
    string Category,
    string Name,
    string Value,
    string Details,
    string Status);

public sealed record HardwareMonitoringResult(
    IReadOnlyList<HardwareMetric> Metrics,
    string Status);
