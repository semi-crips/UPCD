using System.Management;
using LibreHardwareMonitor.Hardware;
using UPCD.App.Models;

namespace UPCD.App.Services;

/// <summary>
/// Collects a one-time, read-only snapshot of hardware sensors and Windows SMART
/// prediction status. Missing sensors are reported as unavailable, never as healthy.
/// </summary>
public sealed class HardwareMonitoringService
{
    public Task<HardwareMonitoringResult> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    private static HardwareMonitoringResult Read(CancellationToken cancellationToken)
    {
        var metrics = new List<HardwareMetric>();
        ReadSensors(metrics, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ReadSmartStatus(metrics);

        var sensorCount = metrics.Count(x => x.Category != "SMART");
        var smartCount = metrics.Count(x => x.Category == "SMART");
        var status = $"Sensor readings: {sensorCount}; SMART entries: {smartCount}. Values are a snapshot, not a continuous monitor.";
        return new HardwareMonitoringResult(metrics, status);
    }

    private static void ReadSensors(List<HardwareMetric> metrics, CancellationToken cancellationToken)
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
            computer.Open();
            foreach (var hardware in computer.Hardware)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadHardware(hardware, metrics);
            }
            if (metrics.Count == 0)
                metrics.Add(new HardwareMetric("Sensors", "No sensor values exposed", "—",
                    "The platform did not expose supported readings. Try running UPCD as administrator.", "Unavailable"));
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("Sensors", "Sensor access unavailable", "—",
                $"{ex.GetType().Name}: {ex.Message}", "Unavailable"));
        }
        finally
        {
            try { computer?.Close(); } catch { /* Sensor provider cleanup must not crash the app. */ }
        }
    }

    private static void ReadHardware(IHardware hardware, List<HardwareMetric> metrics)
    {
        try
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.Value is not float value || !float.IsFinite(value))
                    continue;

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
                var status = sensor.SensorType == SensorType.Temperature && value >= 95 ? "High"
                    : sensor.SensorType == SensorType.Temperature && value >= 85 ? "Warning" : "Informational";
                metrics.Add(new HardwareMetric(category, $"{hardware.Name} · {sensor.Name}",
                    $"{value:0.#} {unit}", $"Source: {hardware.HardwareType}; sensor: {sensor.SensorType}", status));
            }
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("Sensors", hardware.Name, "—",
                $"Could not read this device: {ex.Message}", "Unavailable"));
        }

        foreach (var child in hardware.SubHardware)
            ReadHardware(child, metrics);
    }

    private static void ReadSmartStatus(List<HardwareMetric> metrics)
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
                    var instance = Convert.ToString(item["InstanceName"]) ?? "Drive";
                    var predictsFailure = item["PredictFailure"] is bool flag && flag;
                    var reason = Convert.ToString(item["Reason"]) ?? "No additional reason supplied";
                    metrics.Add(new HardwareMetric("SMART", instance,
                        predictsFailure ? "Failure predicted" : "No failure predicted",
                        $"Windows SMART prediction status. {reason}",
                        predictsFailure ? "Warning" : "Informational"));
                }
            }

            if (found == 0)
                metrics.Add(new HardwareMetric("SMART", "SMART prediction status unavailable", "No data",
                    "Windows returned no compatible drive prediction records. This does not mean the drives are healthy.", "Unavailable"));
        }
        catch (Exception ex)
        {
            metrics.Add(new HardwareMetric("SMART", "SMART status unavailable", "No data",
                $"Windows did not provide SMART prediction status: {ex.Message}", "Unavailable"));
        }
    }
}
