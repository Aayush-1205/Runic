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
    DateTimeOffset SampledAtUtc)
{
    public static readonly SystemStatsSnapshot Empty = new(
        0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, null, null, null, DateTimeOffset.MinValue);
}

public interface ISystemStatsService : IDisposable
{
    SystemStatsSnapshot Current { get; }
    IReadOnlyList<float> CpuHistory { get; }
    IReadOnlyList<float> RamHistory { get; }
    IReadOnlyList<float> NetDownHistory { get; }
    IReadOnlyList<float> NetUpHistory { get; }
    int SampleIntervalMs { get; set; }
    event EventHandler<SystemStatsSnapshot>? Changed;

    void Start();
    void SetSuspended(bool suspended);
    void SampleNow();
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
// Universal Search (runic.search)
// ---------------------------------------------------------------------------

public enum SearchResultKind
{
    Action = 0,
    App = 1,
    RecentFile = 2,
    Clipboard = 3,
}

public sealed record SearchResultItem(
    string Id,
    string Title,
    string Subtitle,
    SearchResultKind Kind,
    string Target);

public interface ISearchService : IDisposable
{
    bool IncludeStartMenu { get; set; }
    bool IncludeRecentItems { get; set; }
    event Action? SearchHotkeyPressed;

    void Start();
    void ConfigureHotkey(string gesture);
    void RefreshIndex();
    List<SearchResultItem> Search(string query, int maxResults = 8);
    bool Execute(SearchResultItem item, out string? errorMessage);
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

public sealed record AiAgentStatusSnapshot(
    AiAgentStatusKind Status,
    string Label,
    string Detail,
    string SourceName,
    DateTimeOffset UpdatedAtUtc)
{
    public static readonly AiAgentStatusSnapshot Idle = new(
        AiAgentStatusKind.Idle, "Idle", "No active agent task", string.Empty, DateTimeOffset.MinValue);
}

public interface IAiAgentStatusService : IDisposable
{
    AiAgentStatusSnapshot Current { get; }
    string StatusFilePath { get; }
    event EventHandler<AiAgentStatusSnapshot>? Changed;

    void Start();
    void ConfigurePath(string? customFilePath);
}

// ---------------------------------------------------------------------------
// Local Dev Servers (runic.servers)
// ---------------------------------------------------------------------------

public sealed record LocalServerInfo(
    int Port,
    string Address,
    int ProcessId,
    string ProcessName);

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
    bool IsRead);

public interface INotificationInboxService : IDisposable
{
    IReadOnlyList<InboxNotification> Items { get; }
    int UnreadCount { get; }
    int MaxItems { get; set; }
    event EventHandler<IReadOnlyList<InboxNotification>>? Changed;
    event Action<InboxNotification>? SnoozeExpired;

    void Start();
    void SetSuspended(bool suspended);
    void Add(string title, string? subtitle, AlertPriority priority, string source = "Runic");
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
    string Category);

public interface IWebDrawerService
{
    IReadOnlyList<BookmarkEntry> Bookmarks { get; }
    event EventHandler<IReadOnlyList<BookmarkEntry>>? Changed;
    event Action<string?>? DrawerOpenRequested;

    void Configure(IReadOnlyList<BookmarkEntry> bookmarks);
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
