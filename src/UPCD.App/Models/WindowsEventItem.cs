namespace UPCD.App.Models;

public sealed record WindowsEventItem(DateTime Time, string Level, string Provider, int EventId, string Message, string Title, string Explanation, string Category)
{
    public string TimeLabel => Time == DateTime.MinValue ? "Time unavailable" : Time.ToString("yyyy-MM-dd HH:mm:ss");
    public string EventLabel => $"{Provider} · ID {EventId} · {Level}";
}