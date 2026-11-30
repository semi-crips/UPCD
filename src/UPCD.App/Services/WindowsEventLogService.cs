using System.Diagnostics.Eventing.Reader;
using UPCD.App.Models;

namespace UPCD.App.Services;

public sealed class WindowsEventLogService
{
    private const int MaximumEvents = 100;
    private const int MaximumRecordsToInspect = 500;

    public Task<IReadOnlyList<WindowsEventItem>> ReadRecentAsync(bool isEnglish = false, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<WindowsEventItem>>(() => ReadRecent(isEnglish, cancellationToken), cancellationToken);

    private static IReadOnlyList<WindowsEventItem> ReadRecent(bool isEnglish, CancellationToken cancellationToken)
    {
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
            var diagnosis = Classify(provider, record.Id, record.Level ?? 0, isEnglish);
            results.Add(new WindowsEventItem(
                eventTime,
                record.LevelDisplayName ?? "Unknown",
                provider,
                record.Id,
                SafeFormat(record),
                diagnosis.Title,
                diagnosis.Explanation,
                diagnosis.Category)
            {
                Severity = diagnosis.Severity,
                Recommendation = diagnosis.Recommendation
            });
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
                item.Category,
                item.Severity,
                item.Recommendation
            })
            .Select(group =>
            {
                var occurrences = group.SelectMany(item => item.Occurrences).OrderByDescending(item => item.Time).ToArray();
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

    public static (string Category, string Title, string Explanation, string Severity, string Recommendation) Classify(
        string provider, int id, byte level, bool isEnglish = false)
    {
        string S(string ru, string en) => isEnglish ? en : ru;

        if ((provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41) ||
            (provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && id == 6008))
            return (
                "Power",
                S("Неожиданное выключение", "Unexpected shutdown"),
                S("Windows зафиксировала некорректное завершение работы. Эта запись сама по себе не определяет причину.", "Windows recorded an unclean shutdown. This event does not identify the root cause by itself."),
                S("Высокая", "High"),
                S("Проверьте события за 1–2 минуты до выключения: WHEA, видеодрайвер, накопители. Если предшествующих ошибок нет, проверьте питание, температуры и стабильность системы. Не считайте эту запись доказательством неисправности блока питания.", "Inspect events from 1–2 minutes before shutdown, especially WHEA, graphics and storage. If there are no preceding errors, check power, temperatures and system stability. This event alone does not prove a PSU fault."));
        if (provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase) && id is 17 or 18 or 19 or 20 or 46)
            return (
                "Hardware",
                S("Сообщение об аппаратной ошибке (WHEA)", "Hardware error report (WHEA)"),
                S("Механизм Windows Hardware Error Architecture зарегистрировал аппаратное событие. Значение зависит от типа ошибки и подробностей записи; один ID не указывает однозначно на неисправную деталь.", "Windows Hardware Error Architecture recorded a hardware-related event. Meaning depends on the error type and event details; the ID alone does not identify a faulty part."),
                id == 18 ? S("Высокая", "High") : S("Средняя", "Medium"),
                S("Откройте подробности события и сохраните поля Error Source, Component и подробности ошибки. Сопоставьте время с зависаниями и перезагрузками; проверьте BIOS, частоты и стабильность памяти только при наличии соответствующих симптомов.", "Open the event details and note Error Source, Component and the error data. Correlate its timestamp with freezes or restarts; investigate BIOS, clocks and memory stability only when symptoms support it."));
        if ((provider.Equals("Display", StringComparison.OrdinalIgnoreCase) && id == 4101) ||
            (provider.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) && id == 153))
            return (
                "Graphics",
                S("Событие графической подсистемы", "Graphics subsystem event"),
                S("Зафиксировано событие видеодрайвера или взаимодействия с GPU. Оно может быть связано со сбросом драйвера, но не доказывает поломку видеокарты.", "A graphics driver or GPU communication event was recorded. It may relate to a driver reset, but does not prove the graphics card is defective."),
                S("Средняя", "Medium"),
                S("Сопоставьте время с вылетами игр и проверьте стабильность. При повторении обновите или чисто переустановите драйвер видеокарты; проверьте температуры и питание GPU. Не меняйте напряжения без отдельной диагностики.", "Correlate the timestamp with game crashes and check system stability. If it repeats, update or clean-install the GPU driver; check GPU temperatures and power. Avoid voltage changes without further diagnosis."));
        if ((provider.Contains("Disk", StringComparison.OrdinalIgnoreCase) || provider.Contains("stor", StringComparison.OrdinalIgnoreCase) || provider.Contains("iaStor", StringComparison.OrdinalIgnoreCase)) &&
            id is 7 or 11 or 51 or 55 or 129 or 153)
        {
            var high = id is 7 or 55;
            return (
                "Storage",
                S("Событие накопителя или контроллера", "Storage or controller event"),
                S("Windows сообщила о проблеме чтения/записи, файловой системы или сбросе контроллера. Причину нужно уточнить по тексту события и состоянию диска.", "Windows reported a read/write, file-system or controller-reset issue. The event text and drive health are needed to narrow down the cause."),
                high ? S("Высокая", "High") : S("Средняя", "Medium"),
                S("Сделайте резервную копию важных данных. Проверьте SMART/состояние диска и кабели подключения; затем изучите точный текст события. Не запускайте исправление файловой системы до резервного копирования.", "Back up important data first. Check drive SMART/health and connection cables, then inspect the exact event text. Do not run file-system repair before backing up."));
        }

        return level switch
        {
            1 => ("Critical", S("Критическое событие Windows", "Critical Windows event"),
                S("Windows отметила событие как критическое. Причина и последствия зависят от подробностей записи и соседних событий.", "Windows marked this event as critical. Cause and impact depend on its details and nearby events."),
                S("Высокая", "High"),
                S("Откройте подробности и проверьте события непосредственно перед ним. Сопоставьте время с тем, что происходило на ПК.", "Open the details and inspect events immediately before it. Correlate the timestamp with what was happening on the PC.")),
            2 => ("Error", S("Ошибка Windows", "Windows error"),
                S("Windows зарегистрировала ошибку. Она может быть единичной и не обязательно означает неисправность.", "Windows recorded an error. It may be isolated and does not necessarily indicate a fault."),
                S("Средняя", "Medium"),
                S("Проверьте источник, ID и текст события. Если ошибка повторяется или совпадает по времени с симптомами, изучите связанные события.", "Check the provider, event ID and message. If it repeats or coincides with symptoms, inspect related events.")),
            _ => ("Warning", S("Предупреждение Windows", "Windows warning"),
                S("Windows зарегистрировала предупреждение. Предупреждения часто бывают информационными и сами по себе не означают поломку.", "Windows recorded a warning. Warnings are often informational and do not by themselves indicate a fault."),
                S("Низкая", "Low"),
                S("Проверьте, повторяется ли событие и совпадает ли его время с проблемами. Если симптомов нет, не меняйте настройки только из-за этого предупреждения.", "Check whether the event repeats and coincides with problems. If there are no symptoms, do not change settings based on this warning alone."))
        };
    }
}