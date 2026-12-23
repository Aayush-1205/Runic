using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.MediaModule;

/// <summary>
/// Pure net10.0 Live Media Pill Rune displaying rounded lazy-cached album art,
/// optional cover-glow dominant accent border/tint, 2px bottom progress hairline,
/// optional live Call Timer when the microphone is actively in use, and playback state indicator.
/// Uses a 1s tick timer strictly while playing (with hairline enabled) or during an active call (0 FPS when idle).
/// </summary>
public sealed class MediaPillModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.media";
    public const string PopoverOwnerKey = "runic.media.nowplaying";

    private const float ArtSizeDip = 18f;
    private const float ArtGapDip = 6f;
    private const float IndicatorGapDip = 6f;
    private const float IndicatorWidthDip = 8f;

    private readonly IMediaService _mediaService;
    private readonly Action _requestPopoverInvalidate;
    private readonly IAudioService? _audioService;
    private readonly IAudioSpectrumProvider? _spectrumProvider;
    private readonly IAudioEffectsService? _audioEffectsService;
    private readonly ILyricsService? _lyricsService;
    private readonly IPrivacyIndicatorService? _privacyService;
    private readonly IMicService? _micService;
    private readonly Func<byte[], (string AccentHex, string SurfaceTintHex)?>? _extractArtAccent;
    private readonly Action? _onPopoverRelayout;
    private readonly Lock _gate = new();

    private IModuleContext? _context;
    private Timer? _tickTimer;
    private float _maxWidthDip = 220f;
    private float _fontSizeDip = 12f;
    private bool _notifyOnTrackChange;
    private bool _enableCoverGlow = true;
    private bool _showProgressHairline = true;
    private bool _enableLyrics = true;
    private bool _enableVisualizer = true;
    private bool _enableArtworkTint = true;
    private bool _showCallTimer = true;
    private bool _suspended;

    private string? _lastTrackKey;
    private string? _cachedArtKey;
    private byte[]? _cachedArtBytes;
    private string? _cachedCoverAccentHex;
    private string? _cachedSurfaceTintHex;
    private string? _inFlightArtKey;
    private TimeSpan _lastSyncPosition;
    private DateTimeOffset _lastSyncUtc;
    private DateTimeOffset? _callStartedUtc;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Center;
    public int Order => 0;
    public string PopoverOwnerId => PopoverOwnerKey;

    public MediaPillModule(
        IMediaService mediaService,
        Action? requestPopoverInvalidate = null,
        IAudioService? audioService = null,
        IAudioSpectrumProvider? spectrumProvider = null,
        IAudioEffectsService? audioEffectsService = null,
        ILyricsService? lyricsService = null,
        IPrivacyIndicatorService? privacyService = null,
        IMicService? micService = null,
        Func<byte[], (string AccentHex, string SurfaceTintHex)?>? extractArtAccent = null,
        Action? onPopoverRelayout = null)
    {
        ArgumentNullException.ThrowIfNull(mediaService);
        _mediaService = mediaService;
        _requestPopoverInvalidate = requestPopoverInvalidate ?? (() => { });
        _audioService = audioService;
        _spectrumProvider = spectrumProvider;
        _audioEffectsService = audioEffectsService;
        _lyricsService = lyricsService;
        _privacyService = privacyService;
        _micService = micService;
        _extractArtAccent = extractArtAccent;
        _onPopoverRelayout = onPopoverRelayout;
    }

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        MediaSnapshot initial;
        lock (_gate)
        {
            _context = context;
            _maxWidthDip = Math.Clamp(ParseFloat(context.Settings, "maxWidthDip", 220f), 100f, 480f);
            _notifyOnTrackChange = ParseBool(context.Settings, "notifyOnTrackChange", false);
            _enableCoverGlow = ParseBool(context.Settings, "enableCoverGlow", true);
            _showProgressHairline = ParseBool(context.Settings, "showProgressHairline", true);
            _enableLyrics = ParseBool(context.Settings, "enableLyrics", true);
            _enableVisualizer = ParseBool(context.Settings, "enableVisualizer", true);
            _enableArtworkTint = ParseBool(context.Settings, "enableArtworkTint", true);
            _showCallTimer = ParseBool(context.Settings, "showCallTimer", true);
            _fontSizeDip = Math.Clamp(ParseFloat(context.Settings, "baseFontSizeDip", context.Theme.ActiveTokens.BaseFontSizeDip), 9f, 22f);

            initial = _mediaService.Current;
            SyncMediaLocked(initial);
            SyncPrivacyLocked(_privacyService?.Current ?? PrivacySnapshot.Clear);

            _mediaService.Changed += OnMediaChanged;
            if (_privacyService is not null)
            {
                _privacyService.Changed += OnPrivacyChanged;
            }

            UpdateTickTimerLocked();
        }

        if (initial.HasSession && !string.IsNullOrEmpty(initial.TrackCacheKey))
        {
            StartArtFetchIfNeeded(initial.TrackCacheKey);
        }
    }

    public IPopoverContent CreatePopoverContent() =>
        new NowPlayingPopoverContent(
            _mediaService,
            GetCachedArtBytes,
            GetCachedCoverAccent,
            GetCachedSurfaceTint,
            _requestPopoverInvalidate,
            _onPopoverRelayout,
            _audioService,
            _spectrumProvider,
            _audioEffectsService,
            _lyricsService,
            _privacyService,
            _micService,
            GetCallStartedUtc,
            _enableCoverGlow,
            _enableLyrics,
            _enableVisualizer,
            _enableArtworkTint,
            _showCallTimer);

    public void OnSuspended()
    {
        lock (_gate)
        {
            _suspended = true;
            UpdateTickTimerLocked();
        }
    }

    public void OnResumed()
    {
        IModuleContext? ctx;
        lock (_gate)
        {
            _suspended = false;
            UpdateTickTimerLocked();
            ctx = _context;
        }

        ctx?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        MediaSnapshot snapshot = _mediaService.Current;
        bool callActive;
        bool showCallTimer;
        float maxAllowedDip;
        float fontDip;
        lock (_gate)
        {
            callActive = _callStartedUtc.HasValue;
            showCallTimer = _showCallTimer;
            maxAllowedDip = Math.Min(maxWidth, _maxWidthDip);
            fontDip = _fontSizeDip;
        }

        if (!snapshot.HasSession)
        {
            if (showCallTimer && callActive)
            {
                return new ModuleSize(Math.Min(maxWidth, 68f), Math.Min(maxHeight, 24f));
            }

            return ModuleSize.Zero;
        }

        string label = BuildLabel(snapshot);
        float textEstDip = EstimateWidthDip(label, fontDip);
        float callExtra = (showCallTimer && callActive) ? 46f : 0f;
        float desiredDip = ArtSizeDip + ArtGapDip + textEstDip + IndicatorGapDip + IndicatorWidthDip + callExtra;
        return new ModuleSize(Math.Clamp(desiredDip, ArtSizeDip + IndicatorWidthDip + 16f, maxAllowedDip), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        MediaSnapshot snapshot = _mediaService.Current;
        if (bounds.Width <= 0f)
        {
            return;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        float fontDip;
        bool enableGlow;
        bool showHairline;
        bool showCallTimer;
        string? coverAccent;
        DateTimeOffset? callStartedUtc;
        TimeSpan effectivePos;
        lock (_gate)
        {
            fontDip = _fontSizeDip;
            enableGlow = _enableCoverGlow;
            showHairline = _showProgressHairline;
            showCallTimer = _showCallTimer;
            coverAccent = _cachedCoverAccentHex;
            callStartedUtc = _callStartedUtc;
            effectivePos = ComputeEffectivePositionLocked(snapshot);
        }

        bool callActive = showCallTimer && callStartedUtc.HasValue;
        string glowHex = (enableGlow && !string.IsNullOrWhiteSpace(coverAccent)) ? coverAccent : tokens.AccentHex;

        if (!snapshot.HasSession)
        {
            if (callActive)
            {
                DrawCallTimerChip(context, bounds.X, midY, callStartedUtc!.Value, tokens, fontDip);
            }

            return;
        }

        // Subtle cover-glow tinted halo beneath pill content
        if (enableGlow && !string.IsNullOrWhiteSpace(coverAccent))
        {
            RectF glowRect = new(bounds.X - (4f * dpi), bounds.Y, bounds.Width + (8f * dpi), bounds.Height);
            context.DrawRoundedRect(glowRect, bounds.Height * 0.5f, glowHex, 0.14f);
            context.DrawRoundedRectStroke(glowRect, bounds.Height * 0.5f, Math.Max(1f, dpi), glowHex, 0.28f);
        }

        // 1. Rounded album art thumbnail (18x18 DIP)
        float artPx = ArtSizeDip * dpi;
        RectF artRect = new(bounds.X, midY - (artPx * 0.5f), artPx, artPx);
        float artRadiusPx = 4f * dpi;
        string artKey = snapshot.TrackCacheKey ?? string.Empty;
        byte[]? artBytes = artKey.Length > 0 ? GetCachedArtBytes(artKey) : null;

        if (artBytes is { Length: > 0 })
        {
            context.DrawImageRounded(artKey, artBytes, artRect, artRadiusPx, 1f);
            if (enableGlow && !string.IsNullOrWhiteSpace(coverAccent))
            {
                context.DrawRoundedRectStroke(artRect, artRadiusPx, Math.Max(1f, 1.2f * dpi), glowHex, 0.55f);
            }
        }
        else
        {
            context.DrawRoundedRect(artRect, artRadiusPx, tokens.BorderColorHex, 0.16f);
            context.DrawCircle(artRect.X + (artPx * 0.5f), midY, 2.6f * dpi, glowHex, 0.85f);
        }

        // 2. Right edge: optional call timer chip + playback state indicator
        float rightCursor = bounds.Right;
        float indicatorPx = IndicatorWidthDip * dpi;
        float indicatorLeft = rightCursor - indicatorPx;
        bool isPlaying = snapshot.PlaybackState == MediaPlaybackState.Playing;
        if (isPlaying)
        {
            context.DrawCircle(indicatorLeft + (indicatorPx * 0.5f), midY, 2.8f * dpi, glowHex, 0.95f);
        }
        else
        {
            float barW = Math.Max(1.6f, 2f * dpi);
            float barH = 7.5f * dpi;
            float barGap = 2.2f * dpi;
            float startX = indicatorLeft + ((indicatorPx - (barW * 2f) - barGap) * 0.5f);
            context.DrawRoundedRect(new RectF(startX, midY - (barH * 0.5f), barW, barH), 0.8f * dpi, tokens.TextSecondaryHex, 0.78f);
            context.DrawRoundedRect(new RectF(startX + barW + barGap, midY - (barH * 0.5f), barW, barH), 0.8f * dpi, tokens.TextSecondaryHex, 0.78f);
        }

        rightCursor = indicatorLeft - (IndicatorGapDip * dpi);
        if (callActive && bounds.Width > 110f * dpi)
        {
            float callW = DrawCallTimerChip(context, rightCursor - (42f * dpi), midY, callStartedUtc!.Value, tokens, fontDip);
            rightCursor -= callW + (6f * dpi);
        }

        // 3. Truncated Title / Artist text
        float textX = artRect.Right + (ArtGapDip * dpi);
        float maxTextPx = Math.Max(0f, rightCursor - textX);
        if (maxTextPx > 12f * dpi)
        {
            string label = BuildLabel(snapshot);
            string clipped = ClipText(context, label, maxTextPx, fontDip, 500, false);
            context.DrawText(clipped, textX, midY, tokens.TextPrimaryHex, isPlaying ? 1f : 0.82f, fontDip, 500, false);
        }

        // 4. 2px inline progress hairline at the bottom edge of the pill
        if (showHairline && snapshot.Duration > TimeSpan.Zero)
        {
            float ratio = Math.Clamp((float)(effectivePos.TotalSeconds / snapshot.Duration.TotalSeconds), 0f, 1f);
            float lineH = Math.Max(1.5f, 2f * dpi);
            float lineY = bounds.Bottom - lineH + (0.5f * dpi);
            RectF track = new(bounds.X, lineY, bounds.Width, lineH);
            context.DrawRoundedRect(track, lineH * 0.5f, tokens.BorderColorHex, 0.16f);
            if (ratio > 0.005f)
            {
                context.DrawRoundedRect(new RectF(track.X, track.Y, track.Width * ratio, lineH), lineH * 0.5f, glowHex, 0.85f);
            }
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private static float DrawCallTimerChip(
        IRenderContext context,
        float x,
        float midY,
        DateTimeOffset startedUtc,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        TimeSpan elapsed = DateTimeOffset.UtcNow - startedUtc;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        string text = elapsed.TotalHours >= 1d
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{elapsed.Minutes:00}:{elapsed.Seconds:00}");

        float chipFont = Math.Max(9f, fontDip - 2.2f);
        float textW = context.MeasureTextWidth(text, chipFont, 600, true);
        float chipW = textW + (16f * dpi);
        float chipH = 15f * dpi;
        context.DrawRoundedRect(new RectF(x, midY - (chipH * 0.5f), chipW, chipH), chipH * 0.5f, tokens.AlertWarningHex, 0.20f);
        context.DrawCircle(x + (6f * dpi), midY, 2.2f * dpi, tokens.AlertWarningHex, 1f);
        context.DrawText(text, x + (11f * dpi), midY, tokens.AlertWarningHex, 0.98f, chipFont, 600, true);
        return chipW;
    }

    private byte[]? GetCachedArtBytes(string trackKey)
    {
        if (string.IsNullOrEmpty(trackKey))
        {
            return null;
        }

        lock (_gate)
        {
            return string.Equals(_cachedArtKey, trackKey, StringComparison.Ordinal)
                ? _cachedArtBytes
                : null;
        }
    }

    private string? GetCachedCoverAccent(string trackKey)
    {
        if (string.IsNullOrEmpty(trackKey))
        {
            return null;
        }

        lock (_gate)
        {
            return string.Equals(_cachedArtKey, trackKey, StringComparison.Ordinal)
                ? _cachedCoverAccentHex
                : null;
        }
    }

    private string? GetCachedSurfaceTint(string trackKey)
    {
        if (string.IsNullOrEmpty(trackKey))
        {
            return null;
        }

        lock (_gate)
        {
            return string.Equals(_cachedArtKey, trackKey, StringComparison.Ordinal)
                ? _cachedSurfaceTintHex
                : null;
        }
    }

    private DateTimeOffset? GetCallStartedUtc()
    {
        lock (_gate)
        {
            return _callStartedUtc;
        }
    }

    private void OnPrivacyChanged(object? sender, PrivacySnapshot snapshot)
    {
        IModuleContext? ctx;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            SyncPrivacyLocked(snapshot);
            UpdateTickTimerLocked();
            ctx = _context;
        }

        ctx?.RequestInvalidate();
    }

    private void SyncPrivacyLocked(PrivacySnapshot snapshot)
    {
        if (snapshot.IsMicrophoneInUse)
        {
            _callStartedUtc ??= DateTimeOffset.UtcNow;
        }
        else
        {
            _callStartedUtc = null;
        }
    }

    private void OnMediaChanged(object? sender, MediaSnapshot snapshot)
    {
        IModuleContext? ctx;
        bool shouldNotifyTrack;
        string? trackKey = snapshot.TrackCacheKey;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ctx = _context;
            bool trackChanged = !string.Equals(_lastTrackKey, trackKey, StringComparison.Ordinal);
            bool hadPreviousTrack = !string.IsNullOrEmpty(_lastTrackKey);
            shouldNotifyTrack = _notifyOnTrackChange
                && trackChanged
                && hadPreviousTrack
                && snapshot.HasSession
                && !string.IsNullOrWhiteSpace(snapshot.Title);

            SyncMediaLocked(snapshot);
            if (!snapshot.HasSession)
            {
                _cachedArtKey = null;
                _cachedArtBytes = null;
                _cachedCoverAccentHex = null;
                _cachedSurfaceTintHex = null;
                _inFlightArtKey = null;
            }

            UpdateTickTimerLocked();
        }

        if (snapshot.HasSession && !string.IsNullOrEmpty(trackKey))
        {
            StartArtFetchIfNeeded(trackKey);
        }

        if (shouldNotifyTrack && ctx is not null)
        {
            AlertItem alert = new(
                Guid.NewGuid(),
                SourceId: ModuleId,
                Title: snapshot.Title,
                Subtitle: string.IsNullOrWhiteSpace(snapshot.Artist) ? null : snapshot.Artist,
                Priority: AlertPriority.Low,
                EnqueuedAt: DateTimeOffset.UtcNow,
                Duration: TimeSpan.FromSeconds(3),
                ReplaceKey: "runic.media.track");
            _ = ctx.EnqueueAlert(alert);
        }

        ctx?.RequestInvalidate();
    }

    private void SyncMediaLocked(MediaSnapshot snapshot)
    {
        _lastTrackKey = snapshot.TrackCacheKey;
        _lastSyncPosition = snapshot.Position < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Position;
        _lastSyncUtc = DateTimeOffset.UtcNow;
    }

    private TimeSpan ComputeEffectivePositionLocked(MediaSnapshot snapshot)
    {
        TimeSpan pos = _lastSyncPosition;
        if (snapshot.PlaybackState == MediaPlaybackState.Playing)
        {
            TimeSpan elapsed = DateTimeOffset.UtcNow - _lastSyncUtc;
            if (elapsed > TimeSpan.Zero)
            {
                pos += elapsed;
            }
        }

        if (snapshot.Duration > TimeSpan.Zero && pos > snapshot.Duration)
        {
            pos = snapshot.Duration;
        }

        return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
    }

    private void UpdateTickTimerLocked()
    {
        MediaSnapshot snap = _mediaService.Current;
        bool needHairlineTick = _showProgressHairline
            && snap.HasSession
            && snap.PlaybackState == MediaPlaybackState.Playing
            && snap.Duration > TimeSpan.Zero;
        bool needCallTick = _showCallTimer && _callStartedUtc.HasValue;
        bool shouldTick = !_disposed && !_suspended && (needHairlineTick || needCallTick);

        if (shouldTick)
        {
            _tickTimer ??= new Timer(OnTick, null, Timeout.Infinite, Timeout.Infinite);
            _ = _tickTimer.Change(1000, 1000);
        }
        else if (_tickTimer is not null)
        {
            _ = _tickTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void OnTick(object? state)
    {
        IModuleContext? ctx;
        lock (_gate)
        {
            if (_disposed || _suspended)
            {
                return;
            }

            ctx = _context;
        }

        ctx?.RequestInvalidate();
    }

    private void StartArtFetchIfNeeded(string trackKey)
    {
        lock (_gate)
        {
            if (_disposed
                || string.Equals(_cachedArtKey, trackKey, StringComparison.Ordinal)
                || string.Equals(_inFlightArtKey, trackKey, StringComparison.Ordinal))
            {
                return;
            }

            _inFlightArtKey = trackKey;
        }

        _ = FetchArtAsync(trackKey);
    }

    private async Task FetchArtAsync(string trackKey)
    {
        byte[]? bytes;
        try
        {
            bytes = await _mediaService.GetAlbumArtBytesAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException)
        {
            bytes = null;
        }

        string? accentHex = null;
        string? surfaceTintHex = null;
        if (bytes is { Length: > 0 } && _extractArtAccent is not null)
        {
            (string AccentHex, string SurfaceTintHex)? extracted = _extractArtAccent(bytes);
            if (extracted.HasValue)
            {
                accentHex = extracted.Value.AccentHex;
                surfaceTintHex = extracted.Value.SurfaceTintHex;
            }
        }

        IModuleContext? ctx;
        bool updated;
        lock (_gate)
        {
            if (_disposed || !string.Equals(_lastTrackKey, trackKey, StringComparison.Ordinal))
            {
                if (string.Equals(_inFlightArtKey, trackKey, StringComparison.Ordinal))
                {
                    _inFlightArtKey = null;
                }

                return;
            }

            _inFlightArtKey = null;
            _cachedArtKey = trackKey;
            _cachedArtBytes = bytes;
            _cachedCoverAccentHex = accentHex;
            _cachedSurfaceTintHex = surfaceTintHex;
            updated = bytes is { Length: > 0 };
            ctx = _context;
        }

        if (updated)
        {
            ctx?.RequestInvalidate();
            _requestPopoverInvalidate();
        }
    }

    private static string BuildLabel(MediaSnapshot snapshot)
    {
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Playing" : snapshot.Title;
        return string.IsNullOrWhiteSpace(snapshot.Artist)
            ? title
            : $"{title} · {snapshot.Artist}";
    }

    private static float EstimateWidthDip(string text, float fontSizeDip)
    {
        float total = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            total += text[i] switch
            {
                'i' or 'l' or 'I' or '!' or '.' or ':' or ',' => fontSizeDip * 0.28f,
                ' ' => fontSizeDip * 0.26f,
                'M' or 'W' or 'm' or 'w' => fontSizeDip * 0.78f,
                _ => fontSizeDip * 0.54f,
            };
        }

        return total + 4f;
    }

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight, bool tabular)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, tabular) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "...";
        int len = text.Length - 1;
        while (len > 2)
        {
            string candidate = string.Concat(text.AsSpan(0, len), ellipsis);
            if (context.MeasureTextWidth(candidate, fontSizeDip, weight, tabular) <= maxWidthPx)
            {
                return candidate;
            }

            len--;
        }

        return ellipsis;
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    private static float ParseFloat(IReadOnlyDictionary<string, string> settings, string key, float fallback) =>
        settings.TryGetValue(key, out string? raw) && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value
            : fallback;

    public ValueTask DisposeAsync()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            _mediaService.Changed -= OnMediaChanged;
            if (_privacyService is not null)
            {
                _privacyService.Changed -= OnPrivacyChanged;
            }

            _cachedArtKey = null;
            _cachedArtBytes = null;
            _cachedCoverAccentHex = null;
            _cachedSurfaceTintHex = null;
            _inFlightArtKey = null;
            timer = _tickTimer;
            _tickTimer = null;
        }

        timer?.Dispose();
        return ValueTask.CompletedTask;
    }
}
