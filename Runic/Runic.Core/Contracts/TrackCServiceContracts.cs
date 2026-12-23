using Runic.Core.Models;

namespace Runic.Core.Contracts;

// ---------------------------------------------------------------------------
// Telemetry (runic.stats)
// ---------------------------------------------------------------------------

public sealed record SystemStatsSnapshot(
    float CpuPercent,
    float RamPercent,
    float RamUsedGb,
    float RamTotalGb,
    float DiskUsedPercent,
    float DiskFreeGb,
    float NetDownBps,
    float NetUpBps,
    float? GpuPercent,
    float? CpuTempCelsius,
    float? GpuTempCelsius,
    DateTimeOffset SampledAtUtc,
    float CpuFreqMhz = 0f,
    float CpuMaxFreqMhz = 0f,
    int PhysicalCores = 0,
    int LogicalCores = 0,
    float RamCachedGb = 0f,
    float RamAvailableGb = 0f,
    float SwapUsedGb = 0f,
    float SwapTotalGb = 0f,
    float? GpuVramUsedGb = null,
    float? GpuVramTotalGb = null,
    float? GpuSharedUsedGb = null,
    float? GpuSharedTotalGb = null,
    string NetworkInterfaceName = "Auto",
    bool IsInternetConnected = true,
    ulong SessionRxBytes = 0,
    ulong SessionTxBytes = 0,
    double SessionDurationSeconds = 0,
    ulong TodayRxBytes = 0,
    ulong TodayTxBytes = 0,
    ulong AllTimeRxBytes = 0,
    ulong AllTimeTxBytes = 0)
{
    public static readonly SystemStatsSnapshot Empty = new(
        0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, null, null, null, DateTimeOffset.MinValue);
}

public interface ISystemStatsService : IDisposable
{
    SystemStatsSnapshot Current { get; }
    IReadOnlyList<float> CpuHistory { get; }
    IReadOnlyList<float> RamHistory { get; }
    IReadOnlyList<float> GpuHistory => [];
    IReadOnlyList<float> NetDownHistory { get; }
    IReadOnlyList<float> NetUpHistory { get; }
    int SampleIntervalMs { get; set; }
    event EventHandler<SystemStatsSnapshot>? Changed;

    void Start();
    void SetSuspended(bool suspended);
    void SampleNow();
    void ResetTrafficTotals() { }
}

// ---------------------------------------------------------------------------
// Weather (runic.weather)
// ---------------------------------------------------------------------------

public sealed record WeatherForecastDay(
    DateOnly Date,
    int WeatherCode,
    float TempMin,
    float TempMax);

public sealed record WeatherSnapshot(
    bool HasData,
    string LocationName,
    float Temperature,
    float FeelsLike,
    int HumidityPercent,
    float WindSpeedKmh,
    int WeatherCode,
    bool IsCelsius,
    IReadOnlyList<WeatherForecastDay> DailyForecast,
    DateTimeOffset UpdatedAtUtc,
    string? ErrorMessage)
{
    public static readonly WeatherSnapshot Empty = new(
        false, string.Empty, 0f, 0f, 0, 0f, 0, true, [], DateTimeOffset.MinValue, null);
}

public interface IWeatherService : IDisposable
{
    WeatherSnapshot Current { get; }
    event EventHandler<WeatherSnapshot>? Changed;

    void Start();
    void SetSuspended(bool suspended);
    void Configure(string locationName, double latitude, double longitude, bool useCelsius, int refreshMinutes);
    Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default);
}

// ---------------------------------------------------------------------------
// Tasks & Reminders (runic.tasks)
// ---------------------------------------------------------------------------

public sealed record TaskEntry(
    Guid Id,
    string Title,
    bool IsCompleted,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DueAtUtc,
    bool ReminderFired);

public interface ITaskStoreService : IDisposable
{
    IReadOnlyList<TaskEntry> Tasks { get; }
    event EventHandler<IReadOnlyList<TaskEntry>>? Changed;
    event Action<TaskEntry>? ReminderDue;

    void Start();
    TaskEntry AddTask(string title, DateTimeOffset? dueAtUtc = null);
    bool ToggleComplete(Guid taskId);
    bool RemoveTask(Guid taskId);
    bool SnoozeTask(Guid taskId, TimeSpan duration);
    void ClearCompleted();
}

// ---------------------------------------------------------------------------
// Quick Notes (runic.notes)
// ---------------------------------------------------------------------------

public interface INotesService : IDisposable
{
    string Content { get; }
    string FilePath { get; }
    int MaxLength { get; set; }
    event EventHandler<string>? Changed;

    void Start();
    void UpdateContent(string text);
    void SaveNow();
}

// ---------------------------------------------------------------------------
// AI Agent Status (runic.aiagent)
// ---------------------------------------------------------------------------

public enum AiAgentStatusKind
{
    Idle = 0,
    Running = 1,
    Waiting = 2,
    Done = 3,
    Error = 4,
}

public sealed record AiAgentTaskEntry(
    string Id,
    string Title,
    string ActionText,
    string WorkspaceFolder,
    string ToolName,
    AiAgentStatusKind Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record AiAgentStatusSnapshot(
    AiAgentStatusKind Status,
    string Label,
    string Detail,
    string SourceName,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<AiAgentTaskEntry>? Tasks = null)
{
    public static readonly AiAgentStatusSnapshot Idle = new(
        AiAgentStatusKind.Idle, "Idle", "No active agent task", string.Empty, DateTimeOffset.MinValue, []);

    public IReadOnlyList<AiAgentTaskEntry> TaskItems => Tasks ?? [];
}

public interface IAiAgentStatusService : IDisposable
{
    AiAgentStatusSnapshot Current { get; }
    string StatusFilePath { get; }
    bool AutoDetectEnabled { get => true; set { } }
    event EventHandler<AiAgentStatusSnapshot>? Changed;

    void Start();
    void ConfigurePath(string? customFilePath);
    void ClearCompleted() { }
    void RefreshDetected() { }
}

// ---------------------------------------------------------------------------
// Local Dev Servers (runic.servers)
// ---------------------------------------------------------------------------

public sealed record LocalServerInfo(
    int Port,
    string Address,
    int ProcessId,
    string ProcessName,
    string RuntimeKind = "Generic",
    int? HttpStatusCode = null,
    string StatusLabel = "Listening",
    string? ErrorDetail = null);

public interface ILocalServerService : IDisposable
{
    IReadOnlyList<LocalServerInfo> Servers { get; }
    event EventHandler<IReadOnlyList<LocalServerInfo>>? Changed;

    void ConfigurePorts(string portsCsv);
    List<LocalServerInfo> Refresh();
    bool OpenInBrowser(int port, out string? errorMessage);
    bool StopProcess(int processId, out string? errorMessage);
}

// ---------------------------------------------------------------------------
// Capture / Recording (runic.capture)
// ---------------------------------------------------------------------------

public sealed record CaptureStateSnapshot(
    bool IsRecording,
    DateTimeOffset? RecordingStartedUtc,
    string RecordHotkeyGesture)
{
    public static readonly CaptureStateSnapshot Idle = new(false, null, "Win+Alt+R");
}

public interface ICaptureController
{
    CaptureStateSnapshot Current { get; }
    event EventHandler<CaptureStateSnapshot>? Changed;

    void ConfigureHotkey(string gesture);
    bool TriggerScreenshot(out string? errorMessage);
    bool TriggerRecordingToggle(out string? errorMessage);
    void SetRecordingIndicator(bool isRecording);
}

// ---------------------------------------------------------------------------
// Notifications Inbox (runic.notifications)
// ---------------------------------------------------------------------------

public sealed record InboxNotification(
    Guid Id,
    string Title,
    string? Subtitle,
    AlertPriority Priority,
    string Source,
    DateTimeOffset CreatedAtUtc,
    bool IsRead,
    string? Details = null);

public interface INotificationInboxService : IDisposable
{
    IReadOnlyList<InboxNotification> Items { get; }
    int UnreadCount { get; }
    int MaxItems { get; set; }
    string WindowsSyncStatus => string.Empty;
    event EventHandler<IReadOnlyList<InboxNotification>>? Changed;
    event Action<InboxNotification>? SnoozeExpired;

    void Start();
    void SetSuspended(bool suspended);
    void RequestWindowsSync() { }
    void Add(string title, string? subtitle, AlertPriority priority, string source = "Runic");
    void MarkRead(Guid id) { }
    void MarkAllRead();
    bool Dismiss(Guid id);
    bool Snooze(Guid id, TimeSpan duration);
    void ClearAll();
}

// ---------------------------------------------------------------------------
// Web Drawer (runic.webdrawer)
// ---------------------------------------------------------------------------

public sealed record BookmarkEntry(
    string Id,
    string Title,
    string Url,
    string Category,
    string? ColorHex = null);

public interface IWebDrawerService
{
    IReadOnlyList<BookmarkEntry> Bookmarks { get; }
    event EventHandler<IReadOnlyList<BookmarkEntry>>? Changed;
    event Action<string?>? DrawerOpenRequested;

    void Configure(IReadOnlyList<BookmarkEntry> bookmarks);
    void AddBookmark(BookmarkEntry entry) { }
    void UpdateBookmark(BookmarkEntry entry) { }
    void RemoveBookmark(string id) { }
    string? GetFaviconPath(string url) => null;
    string? GetFaviconTintHex(string url) => null;
    bool OpenUrl(string url, out string? errorMessage);
    void RequestOpenDrawer(string? url = null);
}

// ---------------------------------------------------------------------------
// App Launcher (runic.launcher)
// ---------------------------------------------------------------------------

public sealed record LauncherEntry(
    string Id,
    string Label,
    string Target,
    string Kind);

public sealed record LauncherPreset(
    string Id,
    string Name,
    IReadOnlyList<LauncherEntry> Entries);

public interface IAppLauncherService
{
    IReadOnlyList<LauncherPreset> Presets { get; }
    string ActivePresetId { get; }
    event EventHandler<string>? ActivePresetChanged;
    event EventHandler<IReadOnlyList<LauncherPreset>>? PresetsChanged;

    void Configure(IReadOnlyList<LauncherPreset> presets, string? activePresetId);
    void SelectPreset(string presetId);
    bool Launch(LauncherEntry entry, out string? errorMessage);
}
