using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using UPCD.App.Models;
using UPCD.App.Services;

namespace UPCD.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly SettingsService _settingsService = new();
    private readonly UpdateService _updateService = new();
    private readonly HardwareInventoryService _hardwareInventory = new();
    private readonly WindowsEventLogService _windowsEventLog = new();
    private readonly HardwareMonitoringService _hardwareMonitoring = new();
    private readonly MonitoringHistoryService _monitoringHistoryService = new();
    private bool _isReadingSensors;
    private CancellationTokenSource? _monitoringCts;
    private Task? _monitoringLoopTask;
    private readonly Dictionary<string, HistoryBuffer> _history = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxHistorySamples = 120;
    private const int MaxHistorySeries = 8;
    private bool _isReadingWindowsEvents;
    private bool _isScanning;
    private bool _hasScannedHardware;
    private bool _hasAnalyzedWindowsEvents;
    private AppSettings _settings = new();
    private string _selectedSection = "Главная";
    private string _status = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<HardwareItem> HardwareItems { get; } = [];
    public ObservableCollection<HardwareMetric> HardwareMetrics { get; } = [];
    public ObservableCollection<MetricHistorySeries> HistorySeries { get; } = [];
    public string HistoryTitle => IsEnglish ? "Live history" : "История показателей";
    public string HistoryDescription => IsEnglish ? "Charts show recent readings. History is saved locally for up to 7 days and can be exported to CSV." : "Графики показывают последние показания. История сохраняется локально до 7 дней и экспортируется в CSV.";
    public string HistoryEmptyLabel => HistorySeries.Count == 0 ? (IsEnglish ? "No numeric sensor history yet. Start monitoring and wait for a few updates." : "Истории числовых датчиков пока нет. Запустите мониторинг и дождитесь нескольких обновлений.") : string.Empty;
    public string HistoryExportLabel => IsEnglish ? "Export CSV" : "Экспорт CSV";
    public string HistoryStorageLabel => IsEnglish ? "History is saved locally for up to 7 days." : "История сохраняется локально на срок до 7 дней.";
    public bool CanExportHistory => _historySamples.Count > 0;
    private readonly List<MonitoringHistorySample> _historySamples = [];
    public ObservableCollection<WindowsEventItem> WindowsEvents { get; } = [];
    public ObservableCollection<WindowsEventCorrelation> WindowsCorrelations { get; } = [];
    public ObservableCollection<PcHealthFinding> HealthFindings { get; } = [];
    public PcHealthAssessment? HealthAssessment { get; private set; }
    public string MonitoringTitle => IsEnglish ? "Hardware monitoring" : "Мониторинг оборудования";
    public string MonitoringDescription => IsEnglish
        ? "Live read-only monitoring of available temperatures, fan speeds, clocks and loads. SMART prediction is a legacy Windows signal, not a full drive-health report. Readings update about every 5 seconds while monitoring is running."
        : "Непрерывный мониторинг доступных температур, оборотов вентиляторов, частот и нагрузок в режиме только чтения. Прогноз SMART — старый сигнал Windows, а не полный отчёт о состоянии диска. При включённом мониторинге показатели обновляются примерно раз в 5 секунд.";
    public string MonitoringScanLabel => IsReadingSensors ? (IsEnglish ? "Reading…" : "Считывание…") : (IsEnglish ? "Refresh now" : "Обновить сейчас");
    public string MonitoringStartLabel => IsMonitoring ? (IsEnglish ? "Monitoring is running" : "Мониторинг запущен") : (IsEnglish ? "Start monitoring" : "Запустить мониторинг");
    public string MonitoringStopLabel => IsEnglish ? "Stop" : "Остановить";
    public string MonitoringStatus { get; private set; } = "";
    public string MonitoringEmptyLabel => HardwareMetrics.Count == 0
        ? (IsEnglish ? "No readings collected yet. Start monitoring or refresh now." : "Показатели ещё не собраны. Запустите мониторинг или обновите их вручную.")
        : string.Empty;
    public bool IsMonitoring { get; private set; }
    public bool CanStartMonitoring => !IsMonitoring;
    public bool CanRefreshMonitoring => !IsReadingSensors;
    public bool IsReadingSensors { get => _isReadingSensors; private set { if (_isReadingSensors == value) return; _isReadingSensors = value; OnPropertyChanged(); OnPropertyChanged(nameof(MonitoringScanLabel)); OnPropertyChanged(nameof(CanRefreshMonitoring)); } }
    public string HealthTitle => IsEnglish ? "PC health assessment" : "Оценка состояния ПК";
    public string HealthDescription => IsEnglish ? "A cautious overview based on collected Windows events. Run the event analysis to calculate the indicator." : "Осторожная оценка по собранным событиям Windows. Запустите анализ журнала, чтобы рассчитать показатель.";
    public string HealthAnalyzeLabel => IsEnglish ? "Analyze Windows events" : "Анализировать события Windows";
    public string HealthScoreLabel => HealthAssessment?.Score is int score ? $"{score}/100" : "—";
    public string HealthStatusLabel => HealthAssessment?.Status ?? (IsEnglish ? "Insufficient data" : "Недостаточно данных");
    public string HealthSummaryLabel => HealthAssessment?.Summary ?? (IsEnglish ? "No assessment has been calculated yet." : "Оценка ещё не рассчитана.");
    public string HealthCoverageLabel => HealthAssessment?.Coverage ?? (IsEnglish ? "No data collected yet." : "Данные ещё не собраны.");
    public string HealthDisclaimerLabel => HealthAssessment?.Disclaimer ?? (IsEnglish ? "This is not a full hardware diagnosis." : "Это не полная аппаратная диагностика.");
    public string HealthFindingsTitle => IsEnglish ? "Priorities to check" : "Что проверить в первую очередь";
    public string HealthNoFindingsLabel => HealthAssessment is { Findings.Count: 0 } ? (IsEnglish ? "No notable event indicators were found in the analyzed period." : "За анализируемый период выраженных событийных признаков не найдено.") : string.Empty;
    public string HealthScoreCaption => IsEnglish ? "Event-based indicator" : "Индикатор по событиям";
    public bool IsReadingWindowsEvents { get => _isReadingWindowsEvents; private set { if (_isReadingWindowsEvents == value) return; _isReadingWindowsEvents = value; OnPropertyChanged(); OnPropertyChanged(nameof(WindowsEventsScanLabel)); } }
    // Labels for the Windows event log page follow the selected UI language.
    public string WindowsErrorsTitle => IsEnglish ? "Windows event log" : "Журнал событий Windows";
    public string WindowsEventsScanLabel => IsReadingWindowsEvents ? (IsEnglish ? "Analyzing…" : "Анализ…") : (IsEnglish ? "Analyze last 7 days" : "Анализировать за 7 дней");
    public string WindowsEventsDescription => IsEnglish ? "Reads the Windows System event log for the last 7 days, groups repeats, provides event-specific checks and looks for related events close together in time. No system settings or logs are changed." : "Читает системный журнал Windows за последние 7 дней, группирует повторы, подсказывает проверки и ищет связанные события, произошедшие рядом по времени. Настройки и журналы не изменяются.";
    public string WindowsEventsEmptyLabel => WindowsEvents.Count > 0 ? string.Empty : (IsEnglish ? "No matching events found in the last 7 days. This does not guarantee that the system has no issues." : "Подходящих событий за последние 7 дней не найдено. Это не гарантирует отсутствие проблем в системе.");
    public string WindowsEventsDisclaimer => IsEnglish ? "Important: event records are evidence, not a confirmed diagnosis. Check the event time and details against the symptoms." : "Важно: записи журнала — это свидетельства, а не подтверждённый диагноз. Сопоставляйте время и подробности событий с симптомами.";
    public string WindowsRecommendationLabel => IsEnglish ? "What to check" : "Что проверить";
    public string WindowsSeverityLabel => IsEnglish ? "Priority" : "Важность";
    public string WindowsCorrelationsTitle => IsEnglish ? "Possible event relationships" : "Возможные связи между событиями";
    public string WindowsCorrelationsDescription => IsEnglish
        ? "UPCD looks for events recorded close together, especially before an unexpected shutdown. Timing is a clue, not proof of cause."
        : "ПК-Лекарь ищет события, зарегистрированные рядом по времени, особенно перед неожиданным выключением. Совпадение по времени — подсказка, а не доказательство причины.";
    public string WindowsCorrelationsEmptyLabel => WindowsCorrelations.Count == 0
        ? (IsEnglish ? "No notable time-based event patterns were found. This does not rule out a problem." : "Выраженных временных совпадений не найдено. Это не исключает наличие проблемы.")
        : string.Empty;
    public bool IsScanning { get => _isScanning; private set { if (_isScanning == value) return; _isScanning = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScanLabel)); } }
    public string HardwareSummary => HardwareItems.Count == 0 ? (IsEnglish ? "No inventory entries" : "Сведения об оборудовании не получены") : (IsEnglish ? $"Found {HardwareItems.Count} hardware and system entries" : $"Получено записей об оборудовании и системе: {HardwareItems.Count}");
    public string CpuSummary => GetCategorySummary("CPU");
    public string GpuSummary => GetCategorySummary("GPU");
    public string MemorySummary => GetMemorySummary();

    private string GetCategorySummary(string category)
    {
        if (IsScanning) return IsEnglish ? "Scanning…" : "Сканирование…";
        if (!_hasScannedHardware) return IsEnglish ? "Not scanned" : "Не проверено";
        var item = HardwareItems.FirstOrDefault(x => x.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        return item?.Name ?? (IsEnglish ? "Not detected" : "Не обнаружено");
    }

    private string GetMemorySummary()
    {
        if (IsScanning) return IsEnglish ? "Scanning…" : "Сканирование…";
        if (!_hasScannedHardware) return IsEnglish ? "Not scanned" : "Не проверено";
        var count = HardwareItems.Count(x => x.Category.Equals("RAM", StringComparison.OrdinalIgnoreCase));
        if (count == 0) return IsEnglish ? "Not detected" : "Не обнаружено";
        var totalMemory = HardwareItems.FirstOrDefault(x =>
            x.Category.Equals("RAM", StringComparison.OrdinalIgnoreCase) &&
            x.Name.Equals("Installed memory (total)", StringComparison.OrdinalIgnoreCase));
        if (totalMemory is not null)
            return totalMemory.Details;
        return IsEnglish ? $"{count} module(s) detected" : $"Обнаружено модулей: {count}";
    }

    public string Language
    {
        get => _settings.Language;
        set
        {
            if (_settings.Language == value) return;
            _settings.Language = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEnglish));
            RefreshLabels();
            UpdateHealthAssessment();
        }
    }

    public string Theme { get => _settings.Theme; set { if (_settings.Theme == value) return; _settings.Theme = value; OnPropertyChanged(); } }
    public string ExperienceMode { get => _settings.ExperienceMode; set { if (_settings.ExperienceMode == value) return; _settings.ExperienceMode = value; OnPropertyChanged(); } }
    public string AccentHex { get => _settings.AccentHex; set { if (_settings.AccentHex == value) return; _settings.AccentHex = value; OnPropertyChanged(); } }
    public bool AutoCheckUpdates { get => _settings.AutoCheckUpdates; set { if (_settings.AutoCheckUpdates == value) return; _settings.AutoCheckUpdates = value; OnPropertyChanged(); } }
    public bool DownloadUpdatesOnWifi { get => _settings.DownloadUpdatesOnWifi; set { if (_settings.DownloadUpdatesOnWifi == value) return; _settings.DownloadUpdatesOnWifi = value; OnPropertyChanged(); } }
    public bool NotifyAboutUpdates { get => _settings.NotifyAboutUpdates; set { if (_settings.NotifyAboutUpdates == value) return; _settings.NotifyAboutUpdates = value; OnPropertyChanged(); } }
    public bool InstallAfterConfirmation { get => _settings.InstallAfterConfirmation; set { if (_settings.InstallAfterConfirmation == value) return; _settings.InstallAfterConfirmation = value; OnPropertyChanged(); } }

    public bool IsEnglish => Language == "en";
    public string SelectedSection { get => _selectedSection; set { if (_selectedSection == value) return; _selectedSection = value; OnPropertyChanged(); } }
    public string Status { get => _status; set { if (_status == value) return; _status = value; OnPropertyChanged(); } }
    public string UpdateStatus => _updateService.GetReadinessMessage(IsEnglish);
    public bool UpdateOptionsEnabled => _updateService.IsUpdateFeedConfigured;
    public bool ShouldOpenGitHubOnFirstLaunch => !_settings.HasOpenedGitHubOnFirstLaunch;

    public async Task MarkGitHubOpenedAsync()
    {
        _settings.HasOpenedGitHubOnFirstLaunch = true;
        await _settingsService.SaveAsync(_settings);
    }

    public string[] Navigation => IsEnglish
        ? ["Home", "PC health", "Hardware", "Diagnostics", "Monitoring", "Windows errors", "BIOS guide", "History", "Settings", "Feedback"]
        : ["Главная", "Оценка ПК", "Комплектующие", "Диагностика", "Мониторинг", "Ошибки Windows", "Помощь с BIOS", "История", "Настройки", "Обратная связь"];

    public string[] AccentOptions => ["#398BFA", "#9567E8", "#32B889", "#E45D70", "#E6A548", "#35BBD0", "#DC78A8", "#D9E0EA"];
    public string Subtitle => "Diagnose. Understand. Repair.";
    public string WelcomeLabel => IsEnglish ? "Welcome to Universal PC Doctor" : "Добро пожаловать в Universal PC Doctor";
    public string StatusLabel => IsEnglish ? "BETA PREVIEW" : "БЕТА-ПРЕДВАРИТЕЛЬНАЯ ВЕРСИЯ";
    public string ScanLabel => IsScanning ? (IsEnglish ? "Scanning…" : "Сканирование…") : (IsEnglish ? "Scan hardware" : "Определить оборудование");
    public string SettingsHint => IsEnglish
        ? "Hardware inventory and on-demand sensor snapshots are available in read-only mode. Diagnostic tests are still being developed."
        : "Сбор сведений об оборудовании и разовые снимки показаний датчиков доступны в режиме чтения. Диагностические тесты ещё разрабатываются.";
    public string SettingsLabel => IsEnglish ? "Settings" : "Настройки";
    public string LanguageLabel => IsEnglish ? "Language" : "Язык";
    public string ThemeLabel => IsEnglish ? "Theme" : "Тема";
    public string ModeLabel => IsEnglish ? "Experience mode" : "Режим интерфейса";
    public string AccentLabel => IsEnglish ? "Accent color" : "Цвет акцента";
    public string UpdatesLabel => IsEnglish ? "Updates" : "Обновления";
    public string AutoCheckLabel => IsEnglish ? "Check for updates automatically" : "Автоматически проверять обновления";
    public string WifiDownloadLabel => IsEnglish ? "Download updates over Wi-Fi" : "Загружать обновления по Wi-Fi";
    public string NotifyUpdatesLabel => IsEnglish ? "Notify when updates are available" : "Уведомлять о новых обновлениях";
    public string ConfirmInstallLabel => IsEnglish ? "Install only after my confirmation" : "Устанавливать только после моего подтверждения";
    public string SaveLabel => IsEnglish ? "Save settings" : "Сохранить настройки";

    public async Task InitializeAsync()
    {
        _settings = await _settingsService.LoadAsync();
        try
        {
            var savedSamples = await _monitoringHistoryService.LoadAsync();
            _historySamples.AddRange(savedSamples);
            foreach (var sample in savedSamples)
                AddHistoryValue(sample);
            RebuildHistoryCharts();
        }
        catch (Exception ex)
        {
            MonitoringStatus = (IsEnglish ? "Saved monitoring history could not be loaded: " : "Не удалось загрузить сохранённую историю мониторинга: ") + ex.Message;
        }
        OnPropertyChanged(string.Empty);
    }

    public async Task ExportMonitoringHistoryAsync(string filePath)
    {
        try
        {
            var count = await _monitoringHistoryService.ExportCsvAsync(filePath, _historySamples);
            MonitoringStatus = IsEnglish
                ? $"Exported {count} monitoring sample(s)."
                : $"Экспортировано записей показателей: {count}.";
            Status = MonitoringStatus;
        }
        catch (Exception ex)
        {
            MonitoringStatus = (IsEnglish ? "CSV export failed: " : "Не удалось экспортировать CSV: ") + ex.Message;
            Status = MonitoringStatus;
        }
        OnPropertyChanged(nameof(MonitoringStatus));
    }

    public async Task ScanHardwareAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        Status = IsEnglish ? "Reading hardware information from Windows…" : "Получаем сведения об оборудовании из Windows…";
        HardwareItems.Clear();
        _hasScannedHardware = false;
        OnPropertyChanged(nameof(HardwareSummary));
        OnPropertyChanged(nameof(CpuSummary));
        OnPropertyChanged(nameof(GpuSummary));
        OnPropertyChanged(nameof(MemorySummary));
        try
        {
            var found = await _hardwareInventory.ScanAsync();
            foreach (var item in found) HardwareItems.Add(item);
            _hasScannedHardware = true;
            UpdateHealthAssessment();
            OnPropertyChanged(nameof(CpuSummary));
            OnPropertyChanged(nameof(GpuSummary));
            OnPropertyChanged(nameof(MemorySummary));
            Status = IsEnglish ? "Read-only hardware inventory completed. Check the detected values before relying on them." : "Сбор сведений завершён в режиме только чтения. Проверьте определённые значения.";
        }
        catch (Exception ex)
        {
            Status = (IsEnglish ? "Hardware scan failed: " : "Ошибка сканирования: ") + ex.Message;
        }
        finally
        {
            IsScanning = false;
            OnPropertyChanged(nameof(HardwareSummary));
            OnPropertyChanged(nameof(CpuSummary));
            OnPropertyChanged(nameof(GpuSummary));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }

    public async Task StartMonitoringAsync()
    {
        if (IsMonitoring) return;
        _monitoringCts = new CancellationTokenSource();
        IsMonitoring = true;
        OnPropertyChanged(nameof(IsMonitoring));
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(MonitoringStartLabel));
        MonitoringStatus = IsEnglish
            ? "Live monitoring started. Updating about every 5 seconds…"
            : "Непрерывный мониторинг запущен. Обновление примерно раз в 5 секунд…";
        OnPropertyChanged(nameof(MonitoringStatus));
        _monitoringLoopTask = RunMonitoringLoopAsync(_monitoringCts.Token);
        await Task.Yield();
    }

    public async Task StopMonitoringAsync()
    {
        var cts = _monitoringCts;
        if (cts is null) return;
        _monitoringCts = null;
        cts.Cancel();
        try
        {
            if (_monitoringLoopTask is not null)
                await _monitoringLoopTask;
        }
        catch (OperationCanceledException) { }
        finally
        {
            cts.Dispose();
            _monitoringLoopTask = null;
            IsMonitoring = false;
            OnPropertyChanged(nameof(IsMonitoring));
            OnPropertyChanged(nameof(CanStartMonitoring));
            OnPropertyChanged(nameof(MonitoringStartLabel));
            MonitoringStatus = IsEnglish ? "Live monitoring stopped." : "Непрерывный мониторинг остановлен.";
            OnPropertyChanged(nameof(MonitoringStatus));
        }
    }

    private async Task RunMonitoringLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await RefreshMonitoringAsync(cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async Task RefreshMonitoringAsync(CancellationToken cancellationToken = default)
    {
        if (IsReadingSensors) return;
        IsReadingSensors = true;
        OnPropertyChanged(nameof(MonitoringEmptyLabel));
        MonitoringStatus = IsEnglish
            ? "Reading available hardware sensors and drive SMART status…"
            : "Считываем доступные датчики оборудования и состояние SMART накопителей…";
        OnPropertyChanged(nameof(MonitoringStatus));
        try
        {
            var result = await _hardwareMonitoring.ReadAsync(cancellationToken, IsEnglish);
            cancellationToken.ThrowIfCancellationRequested();
            HardwareMetrics.Clear();
            foreach (var metric in result.Metrics) HardwareMetrics.Add(metric);
            var newSamples = RecordHistory(result.Metrics);
            if (newSamples.Count > 0)
            {
                try
                {
                    await _monitoringHistoryService.AppendAsync(newSamples);
                }
                catch (Exception historyException)
                {
                    MonitoringStatus = (IsEnglish ? "Live readings are available, but history could not be saved: " : "Текущие показатели доступны, но историю не удалось сохранить: ") + historyException.Message;
                }
            }
            var updatedAt = DateTime.Now.ToString("HH:mm:ss");
            var saveWarning = MonitoringStatus.Contains(IsEnglish ? "could not be saved" : "не удалось сохранить", StringComparison.OrdinalIgnoreCase)
                ? MonitoringStatus
                : string.Empty;
            MonitoringStatus = result.Status + (IsEnglish
                ? $" Last updated: {updatedAt}."
                : $" Последнее обновление: {updatedAt}.") + (string.IsNullOrEmpty(saveWarning) ? string.Empty : " " + saveWarning);
            Status = MonitoringStatus;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            MonitoringStatus = (IsEnglish ? "Monitoring read failed: " : "Не удалось получить показатели: ") + ex.Message;
            Status = MonitoringStatus;
        }
        finally
        {
            IsReadingSensors = false;
            OnPropertyChanged(nameof(MonitoringStatus));
            OnPropertyChanged(nameof(MonitoringEmptyLabel));
        }
    }

    private List<MonitoringHistorySample> RecordHistory(IReadOnlyList<HardwareMetric> metrics)
    {
        var timestamp = DateTimeOffset.Now;
        var added = new List<MonitoringHistorySample>();
        foreach (var metric in metrics)
        {
            if (metric.Category is not ("Temperature" or "Load" or "Clock" or "Fan" or "Voltage"))
                continue;

            var firstSpace = metric.Value.IndexOf(' ');
            var numericPart = firstSpace >= 0 ? metric.Value[..firstSpace] : metric.Value;
            if (!double.TryParse(numericPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value))
                continue;

            var key = $"{metric.Category}|{metric.Name}";
            if (!_history.ContainsKey(key) && _history.Count >= MaxHistorySeries)
                continue;

            var unit = metric.Value[(firstSpace >= 0 ? firstSpace : metric.Value.Length)..].Trim();
            var sample = new MonitoringHistorySample(timestamp, metric.Category, metric.Name, value, unit);
            added.Add(sample);
            AddHistoryValue(sample);
        }

        _historySamples.AddRange(added);
        var cutoff = DateTimeOffset.Now.AddDays(-7);
        _historySamples.RemoveAll(x => x.Timestamp < cutoff);
        if (_historySamples.Count > 50000)
            _historySamples.RemoveRange(0, _historySamples.Count - 50000);
        RebuildHistoryCharts();
        OnPropertyChanged(nameof(CanExportHistory));
        return added;
    }

    private void AddHistoryValue(MonitoringHistorySample sample)
    {
        var key = $"{sample.Category}|{sample.Name}";
        if (!_history.TryGetValue(key, out var buffer))
        {
            if (_history.Count >= MaxHistorySeries)
                return;
            buffer = new HistoryBuffer(sample.Category, sample.Name, sample.Unit);
            _history.Add(key, buffer);
        }

        buffer.Unit = sample.Unit;
        buffer.Values.Add(sample.Value);
        if (buffer.Values.Count > MaxHistorySamples)
            buffer.Values.RemoveAt(0);
    }

    private void RebuildHistoryCharts()
    {
        HistorySeries.Clear();
        foreach (var buffer in _history.Values)
        {
            if (buffer.Values.Count == 0) continue;
            var min = buffer.Values.Min();
            var max = buffer.Values.Max();
            var span = Math.Max(max - min, Math.Max(Math.Abs(max) * 0.02, 1));
            var points = new PointCollection();
            for (var i = 0; i < buffer.Values.Count; i++)
            {
                var x = buffer.Values.Count == 1 ? 4 : 4 + 492d * i / (buffer.Values.Count - 1);
                var y = 78 - ((buffer.Values[i] - min) / span * 64);
                points.Add(new System.Windows.Point(x, y));
            }

            var unit = buffer.Unit;
            HistorySeries.Add(new MetricHistorySeries
            {
                Category = buffer.Category,
                Name = buffer.Name,
                CurrentValue = $"{buffer.Values[^1]:0.#} {unit}".Trim(),
                RangeLabel = IsEnglish
                    ? $"Min {min:0.#} · Max {max:0.#} {unit}".Trim()
                    : $"Мин. {min:0.#} · Макс. {max:0.#} {unit}".Trim(),
                PlotPoints = points
            });
        }
        OnPropertyChanged(nameof(HistoryEmptyLabel));
    }

    private sealed class HistoryBuffer(string category, string name, string unit)
    {
        public string Category { get; } = category;
        public string Name { get; } = name;
        public string Unit { get; set; } = unit;
        public List<double> Values { get; } = [];
    }

    public async Task AnalyzeWindowsEventsAsync()
    {
        if (IsReadingWindowsEvents) return;
        IsReadingWindowsEvents = true;
        WindowsEvents.Clear();
        WindowsCorrelations.Clear();
        _hasAnalyzedWindowsEvents = false;
        UpdateHealthAssessment();
        OnPropertyChanged(nameof(WindowsEventsEmptyLabel));
        OnPropertyChanged(nameof(WindowsCorrelationsEmptyLabel));
        Status = IsEnglish ? "Reading the Windows System event log…" : "Читаем системный журнал Windows…";
        try
        {
            var events = await _windowsEventLog.ReadRecentAsync(IsEnglish);
            foreach (var item in events) WindowsEvents.Add(item);
            foreach (var finding in WindowsEventLogService.AnalyzeCorrelations(events, IsEnglish)) WindowsCorrelations.Add(finding);
            _hasAnalyzedWindowsEvents = true;
            UpdateHealthAssessment();
            OnPropertyChanged(nameof(WindowsEventsEmptyLabel));
            OnPropertyChanged(nameof(WindowsCorrelationsEmptyLabel));
            var totalOccurrences = events.Sum(item => item.Count);
            Status = totalOccurrences == 0
                ? (IsEnglish ? "Analysis completed. No matching events were found." : "Анализ завершён. Подходящих событий не найдено.")
                : (IsEnglish
                    ? $"Analysis completed: {totalOccurrences} event(s) grouped into {events.Count} type(s)."
                    : $"Анализ завершён: событий — {totalOccurrences}, групп — {events.Count}.");
        }
        catch (UnauthorizedAccessException)
        {
            _hasAnalyzedWindowsEvents = false;
            UpdateHealthAssessment();
            Status = IsEnglish ? "Access to the Windows event log was denied. Check your account permissions." : "Нет доступа к системному журналу Windows. Проверьте права учётной записи.";
        }
        catch (Exception ex)
        {
            _hasAnalyzedWindowsEvents = false;
            UpdateHealthAssessment();
            Status = (IsEnglish ? "Could not read the Windows event log: " : "Не удалось прочитать системный журнал Windows: ") + ex.Message;
        }
        finally { IsReadingWindowsEvents = false; }
    }

    private void UpdateHealthAssessment()
    {
        HealthAssessment = PcHealthAssessmentService.Evaluate(
            WindowsEvents, _hasAnalyzedWindowsEvents, _hasScannedHardware, IsEnglish);
        HealthFindings.Clear();
        foreach (var finding in HealthAssessment.Findings)
            HealthFindings.Add(finding);

        OnPropertyChanged(nameof(HealthAssessment));
        OnPropertyChanged(nameof(HealthScoreLabel));
        OnPropertyChanged(nameof(HealthStatusLabel));
        OnPropertyChanged(nameof(HealthSummaryLabel));
        OnPropertyChanged(nameof(HealthCoverageLabel));
        OnPropertyChanged(nameof(HealthDisclaimerLabel));
        OnPropertyChanged(nameof(HealthNoFindingsLabel));
    }

    public async Task SaveSettingsAsync()
    {
        try
        {
            await _settingsService.SaveAsync(_settings);
            Status = IsEnglish ? "Settings saved." : "Настройки сохранены.";
        }
        catch (Exception ex)
        {
            Status = (IsEnglish ? "Could not save settings: " : "Не удалось сохранить настройки: ") + ex.Message;
        }
    }

    public void ApplyTheme()
    {
        var app = Application.Current;
        if (app is null) return;

        var dark = Theme == "dark" || (Theme == "system" && IsSystemDark());
        app.Resources["WindowBackground"] = Brush(dark ? "#10151D" : "#EEF2F7");
        app.Resources["PanelBackground"] = Brush(dark ? "#B51D2734" : "#DDFBFDFF");
        app.Resources["PanelBorder"] = Brush(dark ? "#45FFFFFF" : "#8093A4B8");
        app.Resources["PrimaryText"] = Brush(dark ? "#F3F6FA" : "#172333");
        app.Resources["SecondaryText"] = Brush(dark ? "#AAB5C3" : "#59697A");
        app.Resources["AccentBrush"] = Brush(AccentHex);
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private static bool IsSystemDark()
    {
        try
        {
            return Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")
                ?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return true;
        }
    }

    private void RefreshLabels()
    {
        foreach (var property in new[]
        {
            nameof(Navigation), nameof(IsEnglish), nameof(MonitoringTitle), nameof(MonitoringDescription), nameof(MonitoringScanLabel), nameof(MonitoringStartLabel), nameof(MonitoringStopLabel), nameof(MonitoringEmptyLabel), nameof(HistoryTitle), nameof(HistoryDescription), nameof(HistoryEmptyLabel), nameof(HistoryExportLabel), nameof(HistoryStorageLabel), nameof(WindowsErrorsTitle), nameof(WindowsEventsScanLabel), nameof(WindowsEventsDescription), nameof(WindowsEventsEmptyLabel), nameof(WindowsEventsDisclaimer), nameof(WindowsRecommendationLabel), nameof(WindowsSeverityLabel), nameof(WindowsCorrelationsTitle), nameof(WindowsCorrelationsDescription), nameof(WindowsCorrelationsEmptyLabel), nameof(UpdateStatus), nameof(UpdateOptionsEnabled), nameof(HardwareSummary), nameof(CpuSummary), nameof(GpuSummary), nameof(MemorySummary), nameof(WelcomeLabel),
            nameof(StatusLabel), nameof(ScanLabel), nameof(SettingsHint), nameof(SettingsLabel),
            nameof(LanguageLabel), nameof(ThemeLabel), nameof(ModeLabel), nameof(AccentLabel),
            nameof(UpdatesLabel), nameof(AutoCheckLabel), nameof(WifiDownloadLabel), nameof(HealthTitle), nameof(HealthDescription), nameof(HealthAnalyzeLabel), nameof(HealthStatusLabel), nameof(HealthSummaryLabel), nameof(HealthCoverageLabel), nameof(HealthDisclaimerLabel), nameof(HealthFindingsTitle), nameof(HealthNoFindingsLabel), nameof(HealthScoreCaption),
            nameof(NotifyUpdatesLabel), nameof(ConfirmInstallLabel), nameof(SaveLabel), nameof(HealthScoreLabel)
        })
            OnPropertyChanged(property);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
