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
