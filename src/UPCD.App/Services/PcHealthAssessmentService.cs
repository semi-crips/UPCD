using UPCD.App.Models;

namespace UPCD.App.Services;

/// <summary>
/// Produces a cautious event-based risk indicator. It is not a hardware-health
/// certification: only sources actually collected by UPCD are considered.
/// </summary>
public static class PcHealthAssessmentService
{
    public static PcHealthAssessment Evaluate(
        IEnumerable<WindowsEventItem> events,
        bool eventLogAnalyzed,
        bool hardwareInventoryScanned,
        bool isEnglish = false)
    {
        string S(string ru, string en) => isEnglish ? en : ru;

        if (!eventLogAnalyzed)
        {
            return new PcHealthAssessment(
                null,
                S("Недостаточно данных", "Insufficient data"),
                S("Сначала запустите анализ журнала событий Windows за последние 7 дней.",
                  "Run the 7-day Windows event log analysis first."),
                Coverage(hardwareInventoryScanned, isEnglish, false),
                S("Оценка отражает только собранные UPCD сведения и не является гарантией исправности ПК.",
                  "This assessment reflects only the data collected by UPCD and does not certify that the PC is healthy."),
                []);
        }

        var grouped = events.ToArray();
        var findings = grouped
            .Select(item => new
            {
                Item = item,
                Count = Math.Max(1, item.Count),
                Weight = Weight(item.Severity)
            })
            .Where(x => x.Weight > 0)
            .ToArray();

        // Cap each severity band so repeated benign or noisy records cannot
        // overwhelm the indicator. Repeated high-severity records still matter.
        var highPenalty = Math.Min(45, findings.Where(x => x.Weight == 3).Sum(x => x.Count * 18));
        var mediumPenalty = Math.Min(25, findings.Where(x => x.Weight == 2).Sum(x => x.Count * 7));
        var lowPenalty = Math.Min(10, findings.Where(x => x.Weight == 1).Sum(x => x.Count));
        var score = Math.Clamp(100 - highPenalty - mediumPenalty - lowPenalty, 0, 100);

        var status = score >= 90
            ? S("Нет выраженных признаков серьёзных проблем", "No strong indicators of serious issues")
            : score >= 70
                ? S("Требует внимания", "Needs attention")
                : S("Высокий уровень риска", "Elevated risk");

        var summary = grouped.Length == 0
            ? S("За выбранный период подходящих событий не обнаружено. Это хороший знак, но не доказательство полной исправности.",
                "No matching events were found in the selected period. This is encouraging, but does not prove the PC is fully healthy.")
            : S($"Найдено групп событий: {grouped.Length}; записей: {grouped.Sum(x => x.Count)}. Оценка учитывает важность и повторяемость, а не только общее число.",
                $"Found {grouped.Length} event groups and {grouped.Sum(x => x.Count)} records. The indicator considers severity and repetition, not just the total count.");

        var prioritized = findings
            .OrderByDescending(x => x.Weight)
            .ThenByDescending(x => x.Count)
            .Take(8)
            .Select(x => new PcHealthFinding(
                x.Item.Title,
                x.Item.Severity,
                x.Item.Explanation,
                x.Item.Recommendation,
                x.Count))
            .ToArray();

        return new PcHealthAssessment(
            score,
            status,
            summary,
            Coverage(hardwareInventoryScanned, isEnglish, true),
            S("Это предварительный индикатор по журналу Windows, а не вероятность поломки и не полная диагностика. Температуры, SMART накопителей, тесты памяти/CPU/GPU и датчики в этой версии ещё не входят в оценку. Совпадение событий по времени не доказывает причинную связь.",
              "This is a preliminary Windows-event indicator, not a failure probability or a complete diagnosis. Temperatures, drive SMART, memory/CPU/GPU tests and live sensors are not included yet. Events occurring close together do not prove causation."),
            prioritized);
    }

    private static int Weight(string severity) =>
        severity.Equals("Высокая", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("High", StringComparison.OrdinalIgnoreCase) ? 3 :
        severity.Equals("Средняя", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("Medium", StringComparison.OrdinalIgnoreCase) ? 2 :
        severity.Equals("Низкая", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("Low", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    private static string Coverage(bool hardwareScanned, bool isEnglish, bool analyzed)
    {
        string S(string ru, string en) => isEnglish ? en : ru;
        var parts = new List<string>
        {
            analyzed
                ? S("Журнал Windows: последние 7 дней — получен", "Windows event log: last 7 days — collected")
                : S("Журнал Windows: ещё не анализировался", "Windows event log: not analyzed yet"),
            hardwareScanned
                ? S("Оборудование: сведения WMI получены (это инвентаризация, не проверка исправности)", "Hardware: WMI inventory collected (inventory, not a health test)")
                : S("Оборудование: инвентаризация ещё не запускалась", "Hardware: inventory not run yet"),
            S("Датчики и SMART: пока не подключены", "Sensors and SMART: not available yet")
        };
        return string.Join(" · ", parts);
    }
}
