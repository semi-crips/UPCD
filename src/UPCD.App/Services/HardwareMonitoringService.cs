using System.Management;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.KernelDriver;
using LibreHardwareMonitor.KernelDriver.PawnIo;
using UPCD.App.Models;

namespace UPCD.App.Services;

/// <summary>
/// Collects a one-time, read-only snapshot of hardware sensors and Windows SMART
/// prediction status. Missing sensors are reported as unavailable, never as healthy.
/// </summary>
public sealed class HardwareMonitoringService
{
    public Task<HardwareMonitoringResult> ReadAsync(
        CancellationToken cancellationToken = default, bool isEnglish = false) =>
        Task.Run(() => Read(cancellationToken, isEnglish), cancellationToken);

    private static HardwareMonitoringResult Read(CancellationToken cancellationToken, bool isEnglish)
    {
        var metrics = new List<HardwareMetric>();
        ReadSensors(metrics, cancellationToken, isEnglish);
        cancellationToken.ThrowIfCancellationRequested();
        ReadCpuFrequencyFallback(metrics, isEnglish);
        ReadSmartStatus(metrics, isEnglish);

        var sensorCount = metrics.Count(x => x.Category != "SMART");
        var smartCount = metrics.Count(x => x.Category == "SMART");
        var status = isEnglish
            ? $"Sensor readings: {sensorCount}; SMART entries: {smartCount}. Snapshot only — this is not continuous monitoring."
            : $"Показателей датчиков: {sensorCount}; записей SMART: {smartCount}. Это разовый снимок, а не непрерывный мониторинг.";
        return new HardwareMonitoringResult(metrics, status);
    }

    private static void ReadSensors(
        List<HardwareMetric> metrics, CancellationToken cancellationToken, bool isEnglish)
    {
        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsMemoryEnabled = true,
                IsStorageEnabled = true,
                IsControllerEnabled = true,
                IsNetworkEnabled = false,
                IsPowerMonitorEnabled = true
            };
            // PawnIO exposes AMD SMU and other low-level sensor channels on supported systems.
            // Never install a kernel driver automatically; use it only when the user has installed it.
            if (PawnIo.IsInstalled)
                HardwareDriver.Kind = HardwareDriverKind.PawnIo;

            computer.Open();
            foreach (var hardware in computer.Hardware)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadHardware(hardware, metrics, isEnglish);
            }

            if (!metrics.Any(x => x.Category != "SMART"))
            {
                metrics.Add(new HardwareMetric("Sensors",
                    isEnglish ? "No sensor values exposed" : "Датчики не предоставили показания", "—",
                    isEnglish
                        ? "The platform exposed no supported readings. Some devices require administrator rights; other sensors may not be available through the motherboard or driver."
                        : "Платформа не предоставила поддерживаемые показания. Для некоторых устройств нужны права администратора; часть датчиков может быть недоступна через плату или драйвер.",
                    isEnglish ? "Unavailable" : "Нет данных"));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("Sensors",
                isEnglish ? "Sensor access unavailable" : "Доступ к датчикам недоступен", "—",
                $"{ex.GetType().Name}: {ex.Message}", isEnglish ? "Unavailable" : "Нет данных"));
        }
        finally
        {
            try { computer?.Close(); } catch { /* Provider cleanup must not crash the app. */ }
        }
    }

    private static void ReadHardware(IHardware hardware, List<HardwareMetric> metrics, bool isEnglish)
    {
        var isCpu = hardware.HardwareType == HardwareType.Cpu;
        var hasValidCpuTemperature = false;

        try
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.Value is not float value || !float.IsFinite(value))
                    continue;

                if (isCpu && sensor.SensorType == SensorType.Temperature)
                {
                    // LibreHardwareMonitor can expose an unsupported AMD CPU temperature
                    // channel as exactly 0 °C. A powered CPU cannot meaningfully report
                    // that as its operating temperature, so never present it as real data.
                    if (value <= 0)
                        continue;

                    hasValidCpuTemperature = true;
                }

                var category = sensor.SensorType switch
                {
                    SensorType.Temperature => "Temperature",
                    SensorType.Fan => "Fan",
                    SensorType.Clock => "Clock",
                    SensorType.Load => "Load",
                    SensorType.Voltage => "Voltage",
                    _ => null
                };
                if (category is null) continue;

                var unit = sensor.SensorType switch
                {
                    SensorType.Temperature => "°C",
                    SensorType.Fan => "RPM",
                    SensorType.Clock => "MHz",
                    SensorType.Load => "%",
                    SensorType.Voltage => "V",
                    _ => ""
                };

                // These are broad display hints, not hardware-specific safety limits.
                var status = sensor.SensorType == SensorType.Temperature && value >= 95
                    ? (isEnglish ? "High" : "Высокая")
                    : sensor.SensorType == SensorType.Temperature && value >= 85
                        ? (isEnglish ? "Check" : "Проверить")
                        : (isEnglish ? "Info" : "Справочно");

                metrics.Add(new HardwareMetric(category, $"{hardware.Name} · {sensor.Name}",
                    $"{value:0.#} {unit}",
                    isEnglish
                        ? $"Source: {hardware.HardwareType}; sensor: {sensor.SensorType}. Temperature labels are generic hints, not device-specific limits."
                        : $"Источник: {hardware.HardwareType}; тип датчика: {sensor.SensorType}. Температурные отметки ориентировочные, а не индивидуальные пределы устройства.",
                    status));
            }

            if (isCpu && !hasValidCpuTemperature)
            {
                var sensorDiagnostics = hardware.Sensors
                    .Where(x => x.SensorType == SensorType.Temperature)
                    .Take(8)
                    .Select(x => $"{x.Name}: {(x.Value is float reading && float.IsFinite(reading) ? $"{reading:0.#} °C" : "null")}")
                    .ToList();

                var reportLines = Array.Empty<string>();
                try
                {
                    reportLines = hardware.GetReport()
                        .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                        .Where(line =>
                            line.Contains("PawnIO", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("SMU", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("access", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("module", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("driver", StringComparison.OrdinalIgnoreCase))
                        .Take(8)
                        .Select(line => line.Trim())
                        .ToArray();
                }
                catch
                {
                    // Diagnostic reporting must never interrupt the hardware snapshot.
                }

                var diagnosticDetails = new List<string>();
                if (sensorDiagnostics.Count > 0)
                    diagnosticDetails.Add((isEnglish ? "CPU temperature channels: " : "Каналы температуры CPU: ") +
                        string.Join("; ", sensorDiagnostics));
                if (reportLines.Length > 0)
                    diagnosticDetails.Add((isEnglish ? "Hardware provider diagnostics: " : "Диагностика аппаратного модуля: ") +
                        string.Join(" | ", reportLines));

                var pawnIoHint = PawnIo.IsInstalled
                    ? string.Empty
                    : (isEnglish
                        ? " PawnIO is not installed. LibreHardwareMonitor needs a supported hardware driver to access AMD SMU CPU temperature channels. Install PawnIO only from its official project if you choose to enable low-level sensor access: https://github.com/namazso/PawnIO."
                        : " Драйвер PawnIO не установлен. Для доступа LibreHardwareMonitor к каналам температуры AMD SMU нужен поддерживаемый аппаратный драйвер. Если решите включить низкоуровневый доступ к датчикам, устанавливайте PawnIO только из официального проекта: https://github.com/namazso/PawnIO.");

                var baseMessage = isEnglish
                    ? "No valid CPU temperature was provided. Zero-degree readings are ignored rather than shown as real temperature. UPCD does not change BIOS settings."
                    : "Не удалось получить достоверную температуру процессора. Показания 0 °C скрываются, а не выдаются за реальные. UPCD не изменяет настройки BIOS.";
                baseMessage += pawnIoHint;
                if (diagnosticDetails.Count > 0)
                    baseMessage += " " + string.Join(" ", diagnosticDetails);

                metrics.Add(new HardwareMetric("Temperature",
                    isEnglish ? $"{hardware.Name} · CPU temperature" : $"{hardware.Name} · температура процессора",
                    "—", baseMessage, isEnglish ? "Unavailable" : "Нет данных"));
            }
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("Sensors", hardware.Name, "—",
                isEnglish ? $"Could not read this device: {ex.Message}" : $"Не удалось прочитать устройство: {ex.Message}",
                isEnglish ? "Unavailable" : "Нет данных"));
        }

        // A broken child device must not prevent readings from the remaining devices.
        try
        {
            foreach (var child in hardware.SubHardware)
                ReadHardware(child, metrics, isEnglish);
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("Sensors",
                isEnglish ? $"{hardware.Name} sub-devices" : $"{hardware.Name}: дочерние устройства", "—",
                isEnglish ? $"Could not enumerate sub-devices: {ex.Message}" : $"Не удалось получить дочерние устройства: {ex.Message}",
                isEnglish ? "Unavailable" : "Нет данных"));
        }
    }

    private static void ReadCpuFrequencyFallback(List<HardwareMetric> metrics, bool isEnglish)
    {
        // Prefer live per-processor clock sensors from LibreHardwareMonitor. Windows WMI
        // is a fallback only and is clearly labelled because some systems expose a
        // nominal/averaged frequency rather than each core's instantaneous boost clock.
        if (metrics.Any(x => x.Category == "Clock" &&
            (x.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
             x.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))))
            return;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\\CIMV2",
                "SELECT Name, ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (!double.TryParse(Convert.ToString(item["ProcessorFrequency"]),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var frequency) ||
                        !double.IsFinite(frequency) || frequency < 100 || frequency > 10000)
                        continue;

                    var cpuName = ReadCpuName();
                    metrics.Add(new HardwareMetric("Clock",
                        $"{cpuName} · {(isEnglish ? "Windows frequency estimate" : "частота по данным Windows")}",
                        $"{frequency:0} MHz",
                        isEnglish
                            ? "Source: Windows performance counters. This is a system-wide estimate and may not match instantaneous per-core boost clocks."
                            : "Источник: счётчики производительности Windows. Это общесистемная оценка; она может отличаться от мгновенной частоты отдельных ядер.",
                        isEnglish ? "Estimated" : "Оценка"));
                    return;
                }
            }
        }
        catch
        {
            // Some Windows installations do not expose this performance class.
        }

        // Last-resort fallback. CurrentClockSpeed is often nominal rather than live.
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\\CIMV2", "SELECT Name, CurrentClockSpeed FROM Win32_Processor");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (!double.TryParse(Convert.ToString(item["CurrentClockSpeed"]),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var frequency) ||
                        !double.IsFinite(frequency) || frequency < 100 || frequency > 10000)
                        continue;

                    var cpuName = Convert.ToString(item["Name"]) ?? "CPU";
                    metrics.Add(new HardwareMetric("Clock",
                        $"{cpuName} · {(isEnglish ? "Windows reported frequency" : "частота по данным Windows")}",
                        $"{frequency:0} MHz",
                        isEnglish
                            ? "Source: Win32_Processor.CurrentClockSpeed. Windows may report a nominal value; this is not a live per-core boost measurement."
                            : "Источник: Win32_Processor.CurrentClockSpeed. Windows может сообщать номинальное значение; это не измерение мгновенной частоты каждого ядра.",
                        isEnglish ? "Estimated" : "Оценка"));
                    return;
                }
            }
        }
        catch
        {
            // Keep monitoring available even when Windows WMI counters are unavailable.
        }
    }

    private static string ReadCpuName()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\\CIMV2", "SELECT Name FROM Win32_Processor");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                    return Convert.ToString(item["Name"]) ?? "CPU";
            }
        }
        catch
        {
            // A generic label is sufficient for the fallback metric.
        }

        return "CPU";
    }

    private static void ReadSmartStatus(List<HardwareMetric> metrics, bool isEnglish)
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT InstanceName, PredictFailure, Reason FROM MSStorageDriver_FailurePredictStatus"));
            using var results = searcher.Get();
            var found = 0;
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    found++;
                    var instance = Convert.ToString(item["InstanceName"]) ?? (isEnglish ? "Drive" : "Накопитель");
                    var predictsFailure = item["PredictFailure"] is bool flag && flag;
                    var reason = Convert.ToString(item["Reason"]) ?? (isEnglish ? "No additional reason supplied" : "Дополнительная причина не указана");
                    metrics.Add(new HardwareMetric("SMART", instance,
                        predictsFailure
                            ? (isEnglish ? "Failure predicted" : "Прогнозируется отказ")
                            : (isEnglish ? "No failure predicted" : "Прогноз отказа отсутствует"),
                        isEnglish
                            ? $"Windows legacy SMART prediction status (not a full SMART attribute report). {reason}"
                            : $"Устаревший интерфейс прогноза SMART в Windows (это не полный отчёт атрибутов SMART). {reason}",
                        predictsFailure ? (isEnglish ? "Warning" : "Внимание") : (isEnglish ? "Info" : "Справочно")));
                }
            }

            if (found == 0)
                metrics.Add(new HardwareMetric("SMART",
                    isEnglish ? "SMART prediction data unavailable" : "Данные прогноза SMART недоступны", "No data",
                    isEnglish
                        ? "Windows returned no compatible drive prediction records. NVMe and some storage drivers may not expose this legacy interface. This does not mean the drives are healthy."
                        : "Windows не вернула совместимые записи прогноза отказа. NVMe и некоторые драйверы накопителей могут не поддерживать этот старый интерфейс. Это не означает, что накопители исправны.",
                    isEnglish ? "Unavailable" : "Нет данных"));
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("SMART",
                isEnglish ? "SMART status unavailable" : "Состояние SMART недоступно", "No data",
                isEnglish
                    ? $"Windows did not provide legacy SMART prediction status: {ex.Message}"
                    : $"Windows не предоставила данные через старый интерфейс прогноза SMART: {ex.Message}",
                isEnglish ? "Unavailable" : "Нет данных"));
        }
    }
}
