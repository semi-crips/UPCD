using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UPCD.App.Services;

public sealed record MonitoringHistorySample(
    DateTimeOffset Timestamp,
    string Category,
    string Name,
    double Value,
    string Unit);

public sealed class MonitoringHistoryService
{
    private const int MaxSamples = 50000;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UniversalPCDoctor", "monitoring-history.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<MonitoringHistorySample> _samples = [];
    private bool _loaded;

    public async Task<IReadOnlyList<MonitoringHistorySample>> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            return _samples.ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task AppendAsync(IReadOnlyCollection<MonitoringHistorySample> samples)
    {
        if (samples.Count == 0) return;
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            var cutoff = DateTimeOffset.Now - Retention;
            _samples.RemoveAll(x => x.Timestamp < cutoff);
            _samples.AddRange(samples.Where(x => double.IsFinite(x.Value)));
            if (_samples.Count > MaxSamples)
                _samples.RemoveRange(0, _samples.Count - MaxSamples);
            await SaveAtomicallyAsync();
        }
        finally { _gate.Release(); }
    }

    public Task<int> ExportCsvAsync(string filePath, IReadOnlyCollection<MonitoringHistorySample> samples)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var ordered = samples.OrderBy(x => x.Timestamp).ToArray();
        var builder = new StringBuilder();
        builder.AppendLine("Timestamp,Category,Name,Value,Unit");
        foreach (var sample in ordered)
        {
            builder.Append(Escape(sample.Timestamp.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                .Append(Escape(sample.Category)).Append(',')
                .Append(Escape(sample.Name)).Append(',')
                .Append(sample.Value.ToString("0.########", CultureInfo.InvariantCulture)).Append(',')
                .Append(Escape(sample.Unit)).AppendLine();
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return WriteCsvAsync(filePath, builder.ToString(), encoding, ordered.Length);
    }

    private static async Task<int> WriteCsvAsync(string path, string content, Encoding encoding, int count)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(fullPath, content, encoding);
        return count;
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        if (!File.Exists(_path)) return;

        try
        {
            await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 8192, useAsync: true);
            _samples = await JsonSerializer.DeserializeAsync<List<MonitoringHistorySample>>(stream, JsonOptions) ?? [];
            var cutoff = DateTimeOffset.Now - Retention;
            _samples.RemoveAll(x => x.Timestamp < cutoff || !double.IsFinite(x.Value));
            if (_samples.Count > MaxSamples)
                _samples.RemoveRange(0, _samples.Count - MaxSamples);
        }
        catch (JsonException)
        {
            // A damaged history file must not prevent UPCD from starting.
            _samples = [];
        }
        catch (IOException)
        {
            _samples = [];
        }
    }

    private async Task SaveAtomicallyAsync()
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var tempPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 8192, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, _samples, JsonOptions);
                await stream.FlushAsync();
            }
            File.Move(tempPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static string Escape(string value) =>
        "\"" + value.Replace("\"", "\"\"") + "\"";
}
