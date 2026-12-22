namespace Runic.Core.Contracts;

public sealed record BrightnessSnapshot(
    bool IsSupported,
    int Percentage,
    string Source)
{
    public static readonly BrightnessSnapshot Unsupported = new(false, 0, "None");
}

public interface IBrightnessService : IDisposable
{
    BrightnessSnapshot Current { get; }
    event EventHandler<BrightnessSnapshot>? Changed;

    void Start();
    void Refresh();
    void SetBrightness(int percentage);
}

public sealed record MicSnapshot(
    bool IsAvailable,
    float VolumeScalar,
    bool IsMuted,
    string ActiveDeviceName,
    string HotkeyGesture)
{
    public static readonly MicSnapshot Empty = new(false, 0f, false, string.Empty, "Ctrl+Alt+M");
}

public interface IMicService : IDisposable
{
    MicSnapshot Current { get; }
    event EventHandler<MicSnapshot>? Changed;
    event Action<bool>? HotkeyToggled;

    void Start();
    void ConfigureHotkey(string gesture);
    void SetVolume(float scalar);
    void ToggleMute();
}

public sealed record BluetoothBatteryDevice(
    string Id,
    string Name,
    int BatteryPercent,
    bool IsConnected,
    string Category);

public sealed record BluetoothBatterySnapshot(
    IReadOnlyList<BluetoothBatteryDevice> Devices,
    DateTimeOffset UpdatedAtUtc)
{
    public static readonly BluetoothBatterySnapshot Empty = new([], DateTimeOffset.MinValue);
}

public interface IBluetoothBatteryService : IDisposable
{
    BluetoothBatterySnapshot Current { get; }
    int LowBatteryThresholdPercent { get; set; }
    event EventHandler<BluetoothBatterySnapshot>? Changed;
    event Action<BluetoothBatteryDevice, string>? DeviceAlert;

    void Start();
    void Refresh();
    void SetSuspended(bool suspended);
}

public enum PowerActionKind
{
    Lock = 0,
    Sleep = 1,
    Restart = 2,
    ShutDown = 3,
    ToggleSystemTheme = 4,
    OpenNightLightSettings = 5,
    Hibernate = 6,
    SignOut = 7,
}

public interface IPowerActionService
{
    bool Execute(PowerActionKind action, out string? errorMessage);
}

public sealed record SystemInfoSnapshot(
    string OsDisplayName,
    string OsBuild,
    TimeSpan Uptime,
    int LogicalCpuCount,
    float MemoryUsedPercent,
    float MemoryUsedGb,
    float MemoryTotalGb)
{
    public static readonly SystemInfoSnapshot Empty = new(
        "Windows",
        string.Empty,
        TimeSpan.Zero,
        Environment.ProcessorCount,
        0f,
        0f,
        0f);
}

public interface ISystemInfoService : IDisposable
{
    SystemInfoSnapshot Current { get; }
    SystemInfoSnapshot Sample();
}

public enum AudioEffectPreset
{
    Flat = 0,
    BassBoost = 1,
    VocalClarity = 2,
    Balanced = 3,
}

public sealed record AudioEffectsSnapshot(
    bool IsBackendAvailable,
    string BackendName,
    AudioEffectPreset ActivePreset);

public interface IAudioEffectsService
{
    AudioEffectsSnapshot Current { get; }
    IReadOnlyList<AudioEffectPreset> AvailablePresets { get; }
    event EventHandler<AudioEffectsSnapshot>? Changed;

    void SetPreset(AudioEffectPreset preset);
}

public sealed record LyricLine(TimeSpan Timestamp, string Text);

public sealed record LyricsSnapshot(
    string TrackKey,
    bool IsLoading,
    bool IsSynced,
    IReadOnlyList<LyricLine> Lines,
    string? PlainText,
    string? ErrorMessage)
{
    public static readonly LyricsSnapshot Empty = new(string.Empty, false, false, [], null, null);
}

public interface ILyricsService : IDisposable
{
    Task<LyricsSnapshot> GetLyricsAsync(
        string trackKey,
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken cancellationToken = default);
}
