using System.Windows;
using System.Windows.Media;

namespace UPCD.App.Models;

public sealed class MetricHistorySeries
{
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public string CurrentValue { get; init; } = "";
    public string RangeLabel { get; init; } = "";
    public PointCollection PlotPoints { get; init; } = [];
}
