using System.Diagnostics.Eventing.Reader;
using UPCD.App.Models;

namespace UPCD.App.Services;

public sealed class WindowsEventLogService
{
    private const int MaximumEvents = 100;
    private const int MaximumRecordsToInspect = 500;

    public Task<IReadOnlyList<WindowsEventItem>> ReadRecentAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<WindowsEventItem>>(() => ReadRecent(cancellationToken), cancellationToken);

    private static IReadOnlyList<WindowsEventItem> ReadRecent(CancellationToken cancellationToken)
    {
        // Keep the native Event Log query simple. Date filtering is performed in managed
        // code to avoid provider-specific XPath/timediff parsing differences.
        const string xpath = "*[System[(Level=1 or Level=2 or Level=3)]]";
        var query = new EventLogQuery("System", PathType.LogName, xpath)
        {
            ReverseDirection = true,
            TolerateQueryErrors = true
        };

        using var reader = new EventLogReader(query);
        var results = new List<WindowsEventItem>();
        var cutoff = DateTime.Now.AddDays(-7);

        for (var index = 0; index < MaximumRecordsToInspect; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var record = reader.ReadEvent();
            if (record is null) break;

            var eventTime = record.TimeCreated?.ToLocalTime() ?? DateTime.MinValue;
            if (eventTime != DateTime.MinValue && eventTime < cutoff)
                break;

            var provider = record.ProviderName ?? "Windows";
            var classification = Classify(provider, record.Id, record.Level ?? 0);
            results.Add(new WindowsEventItem(
                eventTime,
                record.LevelDisplayName ?? "Unknown",
                provider,
                record.Id,
                SafeFormat(record),
                classification.Title,
                classification.Explanation,
                classification.Category));
        }

        return GroupEvents(results).Take(MaximumEvents).ToArray();
    }

    public static IReadOnlyList<WindowsEventItem> GroupEvents(IEnumerable<WindowsEventItem> events) =>
        events
            .GroupBy(item => new
            {
                item.Provider,
                item.EventId,
                item.Level,
                item.Title,
                item.Explanation,
                item.Category
            })
            .Select(group =>
            {
                var occurrences = group
                    .SelectMany(item => item.Occurrences)
                    .OrderByDescending(item => item.Time)
                    .ToArray();
                var first = group.First();
                return first with
                {
                    Time = occurrences.FirstOrDefault()?.Time ?? first.Time,
                    Message = occurrences.FirstOrDefault()?.Message ?? first.Message,
                    Occurrences = occurrences
                };
            })
            .OrderByDescending(item => item.Time)
            .ToArray();

    private static string SafeFormat(EventRecord record)
    {
        try { return record.FormatDescription() ?? "Windows did not provide an event description."; }
        catch { return "The event description is unavailable on this system. Provider and event ID are still available."; }
    }

    public static (string Category, string Title, string Explanation) Classify(string provider, int id, byte level)
    {
        if ((provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41) ||
            (provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && id == 6008))
            return ("Power", "Unexpected shutdown", "Windows recorded an unclean shutdown. This event does not identify the root cause by itself.");
        if (provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase) && id is 17 or 18 or 19 or 20 or 46)
            return ("Hardware", "Hardware error report (WHEA)", "Windows hardware error reporting recorded an issue. Review the event details; this record alone may not identify the faulty component.");
        if ((provider.Equals("Display", StringComparison.OrdinalIgnoreCase) && id == 4101) ||
            (provider.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) && id == 153))
            return ("Graphics", "Graphics driver / GPU event", "A graphics subsystem event was recorded. It may relate to a driver reset or GPU communication, but is not proof of a defective graphics card.");
        if ((provider.Contains("Disk", StringComparison.OrdinalIgnoreCase) || provider.Contains("stor", StringComparison.OrdinalIgnoreCase) || provider.Contains("iaStor", StringComparison.OrdinalIgnoreCase)) &&
            id is 7 or 11 or 51 or 55 or 129 or 153)
            return ("Storage", "Storage or controller event", "Windows reported a disk or storage-controller issue. Check the event details and drive health before drawing conclusions.");
        return level switch
        {
            1 => ("Critical", "Critical Windows event", "Windows marked this event as critical. The description below contains the available details."),
            2 => ("Error", "Windows error", "Windows recorded an error. It may be isolated; correlate its time with symptoms and other events."),
            _ => ("Warning", "Windows warning", "Windows recorded a warning. A warning does not necessarily indicate a fault.")
        };
    }
}
