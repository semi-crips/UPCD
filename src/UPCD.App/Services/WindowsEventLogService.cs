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

    public static IReadOnlyList<WindowsEventCorrelation> AnalyzeCorrelations(
        IEnumerable<WindowsEventItem> events, bool isEnglish = false)
    {
        string S(string ru, string en) => isEnglish ? en : ru;
        var records = events
            .SelectMany(item => item.Occurrences.Select(occurrence => new
            {
                Item = item,
                occurrence.Time
            }))
            .Where(x => x.Time != DateTime.MinValue)
            .OrderBy(x => x.Time)
            .ToArray();

        static bool IsShutdown(WindowsEventItem item) =>
            item.Category == "Power" && item.EventId is 41 or 6008;

        var findings = new List<WindowsEventCorrelation>();
        var shutdownMarkers = records.Where(x => IsShutdown(x.Item)).ToArray();
        DateTime? lastMarker = null;

        foreach (var marker in shutdownMarkers)
        {
            if (lastMarker.HasValue && marker.Time - lastMarker.Value < TimeSpan.FromMinutes(10))
                continue;
            lastMarker = marker.Time;

            var related = records
                .Where(x => !IsShutdown(x.Item) &&
                    x.Time >= marker.Time.AddMinutes(-15) &&
                    x.Time <= marker.Time &&
                    x.Item.Category is "Hardware" or "Graphics" or "Storage" or "Memory" or "Device")
                .ToArray();

            if (related.Length == 0)
                continue;

            var hasWhea = related.Any(x => x.Item.Category == "Hardware");
            var hasGraphics = related.Any(x => x.Item.Category == "Graphics");
            var hasStorage = related.Any(x => x.Item.Category == "Storage");
            var hasMemory = related.Any(x => x.Item.Category == "Memory");
            var title = hasWhea && hasGraphics
                ? S("WHEA и видеоподсистема отмечены перед выключением", "WHEA and graphics events appeared before shutdown")
                : hasWhea
                    ? S("Аппаратное событие перед неожиданным выключением", "Hardware event before an unexpected shutdown")
                    : hasGraphics
                        ? S("Событие видеоподсистемы перед выключением", "Graphics event before shutdown")
                        : hasStorage
                            ? S("Событие накопителя перед выключением", "Storage event before shutdown")
                            : hasMemory
                                ? S("Событие нехватки памяти перед выключением", "Memory-related event before shutdown")
                                : S("Системные события перед выключением", "System events before shutdown");

            var explanation = S(
                $"За 15 минут до записи о неожиданном выключении обнаружено связанных событий: {related.Length}. Совпадение по времени помогает сузить поиск, но не доказывает причинную связь.",
                $"{related.Length} related event(s) were recorded within 15 minutes before the unexpected-shutdown entry. The timing helps narrow the investigation but does not prove causation.");

            var checks = new List<string>();
            if (hasWhea) checks.Add(S("откройте подробности WHEA (Error Source и Component)", "inspect WHEA details (Error Source and Component)"));
            if (hasGraphics) checks.Add(S("сопоставьте видеособытия с зависаниями и вылетами игр", "correlate graphics events with freezes and game crashes"));
            if (hasStorage) checks.Add(S("сделайте резервную копию и проверьте состояние накопителя", "back up important data and check drive health"));
            if (hasMemory) checks.Add(S("проверьте потребление памяти и файл подкачки", "check memory usage and the paging file"));
            if (checks.Count == 0) checks.Add(S("изучите подробности событий и симптомы в это время", "inspect event details and symptoms at that time"));

            findings.Add(new WindowsEventCorrelation(
                title,
                explanation,
                S("Что проверить: ", "What to check: ") + string.Join("; ", checks) + ". " +
                    S("Не считайте Kernel-Power 41 доказательством неисправности блока питания.", "Do not treat Kernel-Power 41 as proof of a faulty power supply."),
                marker.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                string.Join(" · ", related.Select(x => x.Item.Provider + " · ID " + x.Item.EventId).Distinct().Take(5))));
        }

        // Also surface a close WHEA + graphics pair when no shutdown marker exists.
        if (findings.Count == 0)
        {
            var pair = records.FirstOrDefault(x => x.Item.Category == "Hardware" &&
                records.Any(y => y.Item.Category == "Graphics" &&
                    Math.Abs((y.Time - x.Time).TotalMinutes) <= 10));
            if (pair is not null)
            {
                var graphics = records.First(y => y.Item.Category == "Graphics" &&
                    Math.Abs((y.Time - pair.Time).TotalMinutes) <= 10);
                findings.Add(new WindowsEventCorrelation(
                    S("WHEA и видеоподсистема зарегистрировали события рядом по времени", "WHEA and graphics events occurred close together"),
                    S("Аппаратное и графическое события произошли в пределах 10 минут. Это временная связь, а не подтверждение общей причины или неисправности GPU.", "Hardware and graphics events occurred within 10 minutes. This is a timing correlation, not proof of a shared cause or a faulty GPU."),
                    S("Сравните подробности обеих записей и проверьте, совпадает ли время с зависанием или вылетом. Не меняйте напряжения и не заменяйте компоненты только на основании этой пары событий.", "Compare both event details and check whether their timestamps match a freeze or crash. Do not change voltages or replace components based only on this pair."),
                    pair.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                    pair.Item.Provider + " · ID " + pair.Item.EventId + " · " + graphics.Item.Provider + " · ID " + graphics.Item.EventId));
            }
        }

        return findings.OrderByDescending(x => x.TimeLabel, StringComparer.Ordinal).Take(5).ToArray();
    }

    public static (string Category, string Title, string Explanation, string Severity, string Recommendation) Classify(
        string provider, int id, byte level, bool isEnglish = false)
    {
        string S(string ru, string en) => isEnglish ? en : ru;

        if ((provider.Equals("BugCheck", StringComparison.OrdinalIgnoreCase) && id == 1001) ||
            (provider.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) && id == 1001))
            return (
                "Crash",
                S("Отчёт о синем экране (BSOD)", "Blue screen report (BSOD)"),
                S("Windows зарегистрировала сведения о системном сбое. Эта запись обычно появляется после перезагрузки и помогает найти код остановки; она не является первопричиной сама по себе.", "Windows recorded details about a system crash. This event usually appears after the restart and can help identify the stop code; it is not the root cause by itself."),
                S("Высокая", "High"),
                S("Откройте подробности и найдите код проверки ошибки (BugcheckCode). Проверьте файл дампа в C:\\Windows\\Minidump, если он создан, и сопоставьте время с WHEA, видеодрайвером и накопителями. Не переустанавливайте Windows только из-за этой записи.", "Open the event details and note the bug check code. Check C:\\Windows\\Minidump if a dump was created, then correlate the time with WHEA, graphics-driver and storage events. Do not reinstall Windows based on this event alone."));
        if (provider.Equals("Service Control Manager", StringComparison.OrdinalIgnoreCase) && id is 7031 or 7034)
            return (
                "Service",
                S("Служба Windows неожиданно завершилась", "A Windows service terminated unexpectedly"),
                S("Служба завершилась аварийно или была остановлена неожиданно. Это может затронуть отдельную функцию программы или Windows, но не обязательно указывает на проблему оборудования.", "A service stopped unexpectedly. This may affect a specific app or Windows feature, but does not necessarily indicate a hardware problem."),
                S("Средняя", "Medium"),
                S("В подробностях найдите имя службы и проверьте, повторяется ли событие. Если не работает связанная программа или функция, обновите её либо проверьте журналы самой программы. Не отключайте службу наугад.", "Find the service name in the event details and check whether it repeats. If a related app or feature is malfunctioning, update it or inspect that app's logs. Do not disable services at random."));
        if (provider.Contains("DistributedCOM", StringComparison.OrdinalIgnoreCase) && id == 10016)
            return (
                "Windows",
                S("Предупреждение DistributedCOM", "DistributedCOM warning"),
                S("Событие 10016 часто связано с ограничениями разрешений DCOM и само по себе обычно не доказывает неисправность или причину сбоев.", "Event 10016 is often related to DCOM permission restrictions and by itself usually does not prove a fault or explain crashes."),
                S("Низкая", "Low"),
                S("Если Windows и приложения работают нормально, обычно ничего менять не требуется. Не исправляйте это событие изменением разрешений или реестра по случайным инструкциям. Разбирайте его только при совпадающем сбое конкретной функции.", "If Windows and apps work normally, no action is usually needed. Do not change permissions or the registry using random guides. Investigate only if a specific feature fails at the same time."));
        if ((provider.Contains("Resource-Exhaustion-Detector", StringComparison.OrdinalIgnoreCase) && id == 2004) ||
            (provider.Contains("Resource Exhaustion", StringComparison.OrdinalIgnoreCase) && id == 2004))
            return (
                "Memory",
                S("Нехватка системных ресурсов или памяти", "System resource or memory exhaustion"),
                S("Windows зарегистрировала ситуацию, когда приложениям не хватало доступной виртуальной памяти или системных ресурсов. Важно проверить, какие процессы и в какой момент потребляли память.", "Windows recorded a situation where apps could not obtain enough virtual memory or system resources. Check which processes were using memory at that time."),
                S("Высокая", "High"),
                S("Откройте подробности события и посмотрите список процессов. При повторении проверьте Диспетчер задач во время нагрузки, объём потребления памяти и файл подкачки. Не отключайте файл подкачки для устранения этой ошибки.", "Open the event details and inspect the process list. If it repeats, check Task Manager during the workload, memory usage and the paging file. Do not disable the paging file to address this event."));
        if (provider.Contains("Kernel-PnP", StringComparison.OrdinalIgnoreCase) && id == 219)
            return (
                "Device",
                S("Не удалось загрузить драйвер устройства", "A device driver failed to load"),
                S("Windows сообщила, что драйвер конкретного устройства не был загружен. Иногда это происходит с необязательными или временно отсутствующими устройствами и не всегда заметно пользователю.", "Windows reported that a driver for a device did not load. This can happen with optional or temporarily absent devices and is not always user-visible."),
                S("Средняя", "Medium"),
                S("В подробностях найдите имя службы драйвера и сведения об устройстве. Если устройство не работает, подключите его заново и установите драйвер с сайта производителя ПК или устройства. Если симптомов нет, не удаляйте драйверы наугад.", "Find the driver service name and device details in the event. If the device does not work, reconnect it and install the driver from the PC or device manufacturer's website. If there are no symptoms, do not remove drivers at random."));
        if (provider.Contains("FilterManager", StringComparison.OrdinalIgnoreCase) && id == 11)
            return (
                "Driver",
                S("Событие файлового фильтра Windows", "Windows file-system filter event"),
                S("FilterManager взаимодействует с драйверами-фильтрами файловой системы, например антивирусами и средствами резервного копирования. По одному ID 11 нельзя определить, является ли запись проблемой.", "FilterManager interacts with file-system filter drivers, such as antivirus and backup tools. Event ID 11 alone is not enough to determine whether this is a problem."),
                S("Низкая", "Low"),
                S("Проверьте текст события и имя драйвера-фильтра. Если нет ошибок доступа к файлам, зависаний или проблем с конкретной программой, не удаляйте фильтр и не меняйте реестр. При наличии симптомов обновите соответствующую программу.", "Check the event text and filter-driver name. If there are no file-access errors, freezes or issues with a specific app, do not remove the filter or edit the registry. If symptoms occur, update the related app."));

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