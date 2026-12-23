namespace Runic.Core.Contracts;

public enum MediaPlaybackState
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5,
}

public sealed record MediaSnapshot(
    bool IsAvailable,
    bool HasSession,
    string Title,
    string Artist,
    string AlbumTitle,
    MediaPlaybackState PlaybackState,
    TimeSpan Position,
    TimeSpan Duration,
    string AppId,
    string? TrackCacheKey = null)
{
    public static readonly MediaSnapshot Empty = new(
        IsAvailable: false,
        HasSession: false,
        Title: string.Empty,
        Artist: string.Empty,
        AlbumTitle: string.Empty,
        PlaybackState: MediaPlaybackState.Closed,
        Position: TimeSpan.Zero,
        Duration: TimeSpan.Zero,
        AppId: string.Empty);
}

public interface IMediaService : IDisposable
{
    MediaSnapshot Current { get; }
    event EventHandler<MediaSnapshot>? Changed;

    void Start();
    Task<byte[]?> GetAlbumArtBytesAsync(CancellationToken cancellationToken = default);
    Task<bool> PlayPauseAsync(CancellationToken cancellationToken = default);
    Task<bool> NextAsync(CancellationToken cancellationToken = default);
    Task<bool> PreviousAsync(CancellationToken cancellationToken = default);
    Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken = default);
}

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public sealed record AudioSnapshot(
    bool IsAvailable,
    float VolumeScalar,
    bool IsMuted,
    string ActiveDeviceId,
    string ActiveDeviceName,
    IReadOnlyList<AudioDeviceInfo> OutputDevices)
{
    public static readonly AudioSnapshot Empty = new(
        IsAvailable: false,
        VolumeScalar: 0f,
        IsMuted: false,
        ActiveDeviceId: string.Empty,
        ActiveDeviceName: string.Empty,
        OutputDevices: []);
}

public interface IAudioService : IDisposable
{
    AudioSnapshot Current { get; }
    event EventHandler<AudioSnapshot>? Changed;

    void Start();
    void SetVolume(float scalar);
    void ToggleMute();
    bool SetDefaultOutputDevice(string deviceId);
}

public sealed record BatterySnapshot(
    bool HasBattery,
    int Percentage,
    bool IsCharging,
    bool IsOnAcPower,
    TimeSpan? EstimatedRemaining)
{
    public static readonly BatterySnapshot None = new(
        HasBattery: false,
        Percentage: 0,
        IsCharging: false,
        IsOnAcPower: true,
        EstimatedRemaining: null);
}

public interface IBatteryService : IDisposable
{
    BatterySnapshot Current { get; }
    event EventHandler<BatterySnapshot>? Changed;

    void Start();
    void Refresh();
}

public enum NetworkConnectionState
{
    Disconnected = 0,
    Ethernet = 1,
    Wifi = 2,
    Other = 3,
}

public sealed record NetworkSnapshot(
    NetworkConnectionState State,
    bool HasInternetAccess,
    string InterfaceName,
    string? Ssid,
    int? SignalStrength)
{
    public static readonly NetworkSnapshot Disconnected = new(
        State: NetworkConnectionState.Disconnected,
        HasInternetAccess: false,
        InterfaceName: string.Empty,
        Ssid: null,
        SignalStrength: null);
}

public interface INetworkService : IDisposable
{
    NetworkSnapshot Current { get; }
    event EventHandler<NetworkSnapshot>? Changed;

    void Start();
    void Refresh();
}

public sealed record PrivacySnapshot(
    bool IsMicrophoneInUse,
    bool IsCameraInUse,
    IReadOnlyList<string> ActiveApps)
{
    public static readonly PrivacySnapshot Clear = new(
        IsMicrophoneInUse: false,
        IsCameraInUse: false,
        ActiveApps: []);
}

public interface IPrivacyIndicatorService : IDisposable
{
    PrivacySnapshot Current { get; }
    event EventHandler<PrivacySnapshot>? Changed;

    void Start();
    void SetSuspended(bool suspended);
}

public sealed record ActiveWindowSnapshot(
    bool HasWindow,
    nint WindowHandle,
    string AppName,
    string Title,
    bool IsDesktopOrShell)
{
    public static readonly ActiveWindowSnapshot Empty = new(
        HasWindow: false,
        WindowHandle: 0,
        AppName: string.Empty,
        Title: string.Empty,
        IsDesktopOrShell: true);
}

public interface IActiveWindowService : IDisposable
{
    ActiveWindowSnapshot Current { get; }
    event EventHandler<ActiveWindowSnapshot>? Changed;

    void Start();
}

public enum ClipboardEntryKind
{
    Text = 0,
    ColorHex = 1,
    Link = 2,
    Image = 3,
    Files = 4,
}

public sealed record ClipboardEntry(
    Guid Id,
    string Text,
    ClipboardEntryKind Kind,
    DateTimeOffset CapturedAtUtc,
    bool IsPinned = false,
    byte[]? ImageBytes = null,
    IReadOnlyList<string>? FilePaths = null);

public interface IClipboardService : IDisposable
{
    IReadOnlyList<ClipboardEntry> History { get; }
    int MaxItems { get; set; }
    bool PersistToDisk { get; set; }
    bool CaptureImages { get; set; }
    bool CaptureFiles { get; set; }
    int MaxImageEntries { get; set; }
    int MaxImageBytes { get; set; }
    event EventHandler<IReadOnlyList<ClipboardEntry>>? Changed;

    void Start();
    bool CopyToClipboard(string text);
    bool CopyEntryToClipboard(Guid entryId);
    bool TogglePin(Guid entryId);
    bool RemoveEntry(Guid entryId);
    void Clear(bool includePinned = false);
}

public enum FileShelfSortMode
{
    DateAdded = 0,
    Name = 1,
    Type = 2,
}

public enum FileShelfFilterKind
{
    All = 0,
    Images = 1,
    Docs = 2,
    Media = 3,
    Archives = 4,
}

public sealed record FileShelfItem(
    string FullPath,
    string FileName,
    bool IsDirectory,
    DateTimeOffset AddedAtUtc,
    string Extension = "",
    long FileSizeBytes = 0);

public interface IFileShelfService : IDisposable
{
    IReadOnlyList<FileShelfItem> Items { get; }
    event EventHandler<IReadOnlyList<FileShelfItem>>? Changed;

    bool AddPath(string path);
    int AddPaths(IEnumerable<string> paths);
    bool RemovePath(string fullPath);
    void Clear();
}

