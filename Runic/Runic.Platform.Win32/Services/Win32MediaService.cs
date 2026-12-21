using System.Runtime.InteropServices;
using Runic.Core.Contracts;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven Windows SMTC media service with lazy per-track album art caching
/// and graceful fallback when no media session is available.
/// </summary>
public sealed class Win32MediaService : IMediaService
{
    private readonly Lock _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private MediaSnapshot _current = MediaSnapshot.Empty;
    private string? _cachedArtKey;
    private byte[]? _cachedArtBytes;
    private bool _started;
    private bool _disposed;

    public MediaSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<MediaSnapshot>? Changed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        _ = InitializeAsync();
    }

    public async Task<byte[]?> GetAlbumArtBytesAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session;
        string? trackKey;

        lock (_gate)
        {
            if (_disposed || _session is null || string.IsNullOrEmpty(_current.TrackCacheKey))
            {
                return null;
            }

            if (string.Equals(_cachedArtKey, _current.TrackCacheKey, StringComparison.Ordinal))
            {
                return _cachedArtBytes;
            }

            session = _session;
            trackKey = _current.TrackCacheKey;
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionMediaProperties props =
                await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);

            IRandomAccessStreamReference? thumbnail = props?.Thumbnail;
            if (thumbnail is null)
            {
                CacheArt(trackKey, null);
                return null;
            }

            using IRandomAccessStreamWithContentType stream =
                await thumbnail.OpenReadAsync().AsTask(cancellationToken).ConfigureAwait(false);

            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
            {
                CacheArt(trackKey, null);
                return null;
            }

            uint length = (uint)stream.Size;
            byte[] buffer = new byte[length];
            using DataReader reader = new(stream);
            uint loaded = await reader.LoadAsync(length).AsTask(cancellationToken).ConfigureAwait(false);
            if (loaded == 0)
            {
                CacheArt(trackKey, null);
                return null;
            }

            if (loaded < length)
            {
                Array.Resize(ref buffer, (int)loaded);
            }

            reader.ReadBytes(buffer);
            CacheArt(trackKey, buffer);
            return buffer;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    public async Task<bool> PlayPauseAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = GetSession();
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TryTogglePlayPauseAsync().AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task<bool> NextAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = GetSession();
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipNextAsync().AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task<bool> PreviousAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = GetSession();
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipPreviousAsync().AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = GetSession();
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TryChangePlaybackPositionAsync(Math.Max(0, position.Ticks)).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _manager = manager;
                _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            }

            AttachSession(manager.GetCurrentSession());
            await RefreshSnapshotAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            PublishSnapshot(MediaSnapshot.Empty);
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        AttachSession(sender.GetCurrentSession());
        _ = RefreshSnapshotAsync();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (!_disposed)
        {
            _ = RefreshSnapshotAsync();
        }
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (!_disposed)
        {
            _ = RefreshSnapshotAsync();
        }
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (!_disposed)
        {
            _ = RefreshSnapshotAsync();
        }
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? nextSession)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_session, nextSession))
            {
                return;
            }

            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }

            _session = nextSession;
            _cachedArtKey = null;
            _cachedArtBytes = null;

            if (_session is not null && !_disposed)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
            }
        }
    }

    private async Task RefreshSnapshotAsync()
    {
        GlobalSystemMediaTransportControlsSession? session = GetSession();
        if (session is null)
        {
            PublishSnapshot(new MediaSnapshot(
                IsAvailable: _manager is not null,
                HasSession: false,
                Title: string.Empty,
                Artist: string.Empty,
                AlbumTitle: string.Empty,
                PlaybackState: MediaPlaybackState.Closed,
                Position: TimeSpan.Zero,
                Duration: TimeSpan.Zero,
                AppId: string.Empty));
            return;
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionMediaProperties? props =
                await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = session.GetPlaybackInfo();
            GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = session.GetTimelineProperties();

            string title = props?.Title ?? string.Empty;
            string artist = props?.Artist ?? string.Empty;
            string album = props?.AlbumTitle ?? string.Empty;
            string appId = session.SourceAppUserModelId ?? string.Empty;
            string cacheKey = $"{appId}|{title}|{artist}|{album}";

            MediaPlaybackState state = playback?.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => MediaPlaybackState.Changing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => MediaPlaybackState.Opened,
                _ => MediaPlaybackState.Closed,
            };

            TimeSpan position = timeline?.Position ?? TimeSpan.Zero;
            TimeSpan duration = timeline is not null && timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;

            MediaSnapshot snapshot = new(
                IsAvailable: true,
                HasSession: true,
                Title: title,
                Artist: artist,
                AlbumTitle: album,
                PlaybackState: state,
                Position: position,
                Duration: duration,
                AppId: appId,
                TrackCacheKey: cacheKey);

            lock (_gate)
            {
                if (!string.Equals(_cachedArtKey, cacheKey, StringComparison.Ordinal))
                {
                    _cachedArtKey = null;
                    _cachedArtBytes = null;
                }
            }

            PublishSnapshot(snapshot);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // Keep last valid snapshot or empty without spamming logs.
        }
    }

    private GlobalSystemMediaTransportControlsSession? GetSession()
    {
        lock (_gate)
        {
            return _disposed ? null : _session;
        }
    }

    private void CacheArt(string? key, byte[]? bytes)
    {
        lock (_gate)
        {
            if (string.Equals(_current.TrackCacheKey, key, StringComparison.Ordinal))
            {
                _cachedArtKey = key;
                _cachedArtBytes = bytes;
            }
        }
    }

    private void PublishSnapshot(MediaSnapshot next)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    public void Dispose()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        GlobalSystemMediaTransportControlsSession? session;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            manager = _manager;
            session = _session;
            _manager = null;
            _session = null;
            _cachedArtKey = null;
            _cachedArtBytes = null;
        }

        if (session is not null)
        {
            session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        if (manager is not null)
        {
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }
    }
}
