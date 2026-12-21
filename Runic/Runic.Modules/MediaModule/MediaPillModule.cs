using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.MediaModule;

/// <summary>
/// Pure net10.0 Live Media Pill Rune displaying rounded lazy-cached album art,
/// truncated title/artist, and playback state indicator. Auto-collapses to
/// <see cref="ModuleSize.Zero"/> when no SMTC session is active.
/// Clicking toggles <see cref="NowPlayingPopoverContent"/>.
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
    private readonly Lock _gate = new();

    private IModuleContext? _context;
    private float _maxWidthDip = 220f;
    private float _fontSizeDip = 12f;
    private bool _notifyOnTrackChange;

    private string? _lastTrackKey;
    private string? _cachedArtKey;
    private byte[]? _cachedArtBytes;
    private string? _inFlightArtKey;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Center;
    public int Order => 0;
    public string PopoverOwnerId => PopoverOwnerKey;

    public MediaPillModule(IMediaService mediaService, Action? requestPopoverInvalidate = null)
    {
        ArgumentNullException.ThrowIfNull(mediaService);
        _mediaService = mediaService;
        _requestPopoverInvalidate = requestPopoverInvalidate ?? static () => { };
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
            _fontSizeDip = Math.Clamp(ParseFloat(context.Settings, "baseFontSizeDip", context.Theme.ActiveTokens.BaseFontSizeDip), 9f, 22f);

            initial = _mediaService.Current;
            _lastTrackKey = initial.TrackCacheKey;
            _mediaService.Changed += OnMediaChanged;
        }

        if (initial.HasSession && !string.IsNullOrEmpty(initial.TrackCacheKey))
        {
            StartArtFetchIfNeeded(initial.TrackCacheKey);
        }
    }

    public IPopoverContent CreatePopoverContent() =>
        new NowPlayingPopoverContent(_mediaService, GetCachedArtBytes, _requestPopoverInvalidate);

    public void OnSuspended()
    {
        // SMTC service is purely event-driven with zero polling when suspended.
    }

    public void OnResumed()
    {
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        MediaSnapshot snapshot = _mediaService.Current;
        if (!snapshot.HasSession)
        {
            return ModuleSize.Zero;
        }

        float maxAllowedDip;
        float fontDip;
        lock (_gate)
        {
            maxAllowedDip = Math.Min(maxWidth, _maxWidthDip);
            fontDip = _fontSizeDip;
        }

        string label = BuildLabel(snapshot);
        float textEstDip = EstimateWidthDip(label, fontDip);
        float desiredDip = ArtSizeDip + ArtGapDip + textEstDip + IndicatorGapDip + IndicatorWidthDip;
        return new ModuleSize(Math.Clamp(desiredDip, ArtSizeDip + IndicatorWidthDip + 16f, maxAllowedDip), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        MediaSnapshot snapshot = _mediaService.Current;
        if (!snapshot.HasSession || bounds.Width <= 0f)
        {
            return;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float fontDip;
        lock (_gate)
        {
            fontDip = _fontSizeDip;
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
        }
        else
        {
            context.DrawRoundedRect(artRect, artRadiusPx, tokens.BorderColorHex, 0.16f);
            context.DrawCircle(artRect.X + (artPx * 0.5f), midY, 2.6f * dpi, tokens.AccentHex, 0.85f);
        }

        // 2. Playback state indicator anchored at the right edge
        float indicatorPx = IndicatorWidthDip * dpi;
        float indicatorLeft = bounds.Right - indicatorPx;
        bool isPlaying = snapshot.PlaybackState == MediaPlaybackState.Playing;
        if (isPlaying)
        {
            context.DrawCircle(indicatorLeft + (indicatorPx * 0.5f), midY, 2.8f * dpi, tokens.AccentHex, 0.95f);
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

        // 3. Truncated Title / Artist text
        float textX = artRect.Right + (ArtGapDip * dpi);
        float maxTextPx = Math.Max(0f, indicatorLeft - (IndicatorGapDip * dpi) - textX);
        if (maxTextPx > 12f * dpi)
        {
            string label = BuildLabel(snapshot);
            string clipped = ClipText(context, label, maxTextPx, fontDip, 500, false);
            context.DrawText(clipped, textX, midY, tokens.TextPrimaryHex, isPlaying ? 1f : 0.82f, fontDip, 500, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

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

            _lastTrackKey = trackKey;
            if (!snapshot.HasSession)
            {
                _cachedArtKey = null;
                _cachedArtBytes = null;
                _inFlightArtKey = null;
            }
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
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                _mediaService.Changed -= OnMediaChanged;
                _cachedArtKey = null;
                _cachedArtBytes = null;
                _inFlightArtKey = null;
            }
        }

        return ValueTask.CompletedTask;
    }
}
