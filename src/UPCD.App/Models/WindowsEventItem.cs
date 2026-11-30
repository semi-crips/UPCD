namespace UPCD.App.Models;

public sealed record WindowsEventOccurrence(DateTime Time, string Message)
{
    public string TimeLabel => Time == DateTime.MinValue ? "Time unavailable" : Time.ToString("yyyy-MM-dd HH:mm:ss");
}

public sealed record WindowsEventItem(DateTime Time, string Level, string Provider, int EventId, string Message, string Title, string Explanation, string Category)
{
    public IReadOnlyList<WindowsEventOccurrence> Occurrences { get; init; } = [new(Time, Message)];
    public int Count => Occurrences.Count;
    public string TimeLabel => Time == DateTime.MinValue ? "Time unavailable" : Time.ToString("yyyy-MM-dd HH:mm:ss");
    public string EventLabel => $"{Provider} · ID {EventId} · {Level}";
    public string Severity { get; init; } = "Низкая";
    public string Recommendation { get; init; } = "Сопоставьте событие со временем появления проблемы.";
}

public sealed record WindowsEventCorrelation(
    string Title,
    string Explanation,
    string Recommendation,
    string TimeLabel,
    string RelatedEventsLabel);
