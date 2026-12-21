using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.MediaModule;

/// <summary>
/// Interactive Now Playing popover rendered strictly via <see cref="IPopoverContent"/>.
/// Shows rounded album art, title/artist/album, clickable progress bar with seek,
/// and Previous / Play-Pause / Next transport controls.
/// Runs a 1s client-side progress tick strictly while open AND actively playing (0 FPS when paused/closed).
/// </summary>
public sealed class NowPlayingPopoverContent : IPopoverContent, IDisposable
{
    private const float PreferredWidthDip = 312f;
    private const float ArtSizeDip = 64f;
    private const float ArtGapDip = 12f;
    private const float ProgressRowHeightDip = 26f;
    private const float ControlsRowHeightDip = 36f;

    private readonly IMediaService _mediaService;
    private readonly Func<string, byte[]?> _getCachedArtBytes;
    private readonly Action _requestPopoverInvalidate;
    private readonly Lock _gate = new();

    private Timer? _tickTimer;
    private bool _isOpen;
    private bool _disposed;

    private string? _lastTrackKey;
    private MediaPlaybackState _lastState;
    private TimeSpan _lastSyncPosition;
    private DateTimeOffset _lastSyncUtc;

    private RectF _progressBarHitPx = RectF.Empty;
    private RectF _prevButtonPx = RectF.Empty;
    private RectF _playPauseButtonPx = RectF.Empty;
    private RectF _nextButtonPx = RectF.Empty;
    private TimeSpan _renderedDuration = TimeSpan.Zero;

    public string Id => "runic.media.nowplaying";

    public NowPlayingPopoverContent(
        IMediaService mediaService,
        Func<string, byte[]?> getCachedArtBytes,
        Action requestPopoverInvalidate)
    {
        ArgumentNullException.ThrowIfNull(mediaService);
        ArgumentNullException.ThrowIfNull(getCachedArtBytes);
        ArgumentNullException.ThrowIfNull(requestPopoverInvalidate);

        _mediaService = mediaService;
        _getCachedArtBytes = getCachedArtBytes;
        _requestPopoverInvalidate = requestPopoverInvalidate;
    }

    public void OnOpened()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _isOpen = true;
            _mediaService.Changed += OnMediaChanged;
            SyncLocked(_mediaService.Current);
            UpdateTickTimerLocked();
        }
    }

    public void OnClosed()
    {
        Timer? timerToDispose;
        lock (_gate)
        {
            _isOpen = false;
            _mediaService.Changed -= OnMediaChanged;
            timerToDispose = _tickTimer;
            _tickTimer = null;
        }

        timerToDispose?.Dispose();
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float height = ArtSizeDip + 12f + ProgressRowHeightDip + 8f + ControlsRowHeightDip;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        MediaSnapshot snapshot = _mediaService.Current;
        float fontDip = tokens.BaseFontSizeDip;

        TimeSpan effectivePosition;
        lock (_gate)
        {
            effectivePosition = ComputeEffectivePositionLocked(snapshot);
            _renderedDuration = snapshot.Duration;
        }

        if (!snapshot.HasSession)
        {
            _progressBarHitPx = RectF.Empty;
            _prevButtonPx = RectF.Empty;
            _playPauseButtonPx = RectF.Empty;
            _nextButtonPx = RectF.Empty;

            float emptyMidY = contentBoundsPx.Y + (contentBoundsPx.Height * 0.5f);
            string emptyMsg = "No active media session";
            float emptyW = context.MeasureTextWidth(emptyMsg, fontDip, tokens.FontWeight, false);
            context.DrawText(
                emptyMsg,
                contentBoundsPx.X + ((contentBoundsPx.Width - emptyW) * 0.5f),
                emptyMidY,
                tokens.TextSecondaryHex,
                0.85f,
                fontDip,
                tokens.FontWeight,
                false);
            return;
        }

        // Top row: rounded album art + title / artist / album
        float artPx = ArtSizeDip * dpi;
        RectF artRect = new(contentBoundsPx.X, contentBoundsPx.Y, artPx, artPx);
        float artRadiusPx = 8f * dpi;
        string artKey = snapshot.TrackCacheKey ?? string.Empty;
        byte[]? artBytes = artKey.Length > 0 ? _getCachedArtBytes(artKey) : null;

        if (artBytes is { Length: > 0 })
        {
            context.DrawImageRounded(artKey, artBytes, artRect, artRadiusPx, 1f);
            context.DrawRoundedRectStroke(artRect, artRadiusPx, Math.Max(1f, dpi), tokens.BorderColorHex, 0.16f);
        }
        else
        {
            DrawPlaceholderArt(context, artRect, artRadiusPx, tokens);
        }

        float textX = artRect.Right + (ArtGapDip * dpi);
        float textMaxW = Math.Max(40f * dpi, contentBoundsPx.Right - textX);
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Untitled" : snapshot.Title;
        string titleClip = ClipText(context, title, textMaxW, fontDip + 1f, 600, false);
        context.DrawText(titleClip, textX, artRect.Y + (16f * dpi), tokens.TextPrimaryHex, 1f, fontDip + 1f, 600, false);

        if (!string.IsNullOrWhiteSpace(snapshot.Artist))
        {
            string artistClip = ClipText(context, snapshot.Artist, textMaxW, fontDip - 0.5f, tokens.FontWeight, false);
            context.DrawText(artistClip, textX, artRect.Y + (35f * dpi), tokens.TextSecondaryHex, 0.92f, fontDip - 0.5f, tokens.FontWeight, false);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.AlbumTitle))
        {
            string albumClip = ClipText(context, snapshot.AlbumTitle, textMaxW, Math.Max(10f, fontDip - 1.5f), 400, false);
            context.DrawText(albumClip, textX, artRect.Y + (52f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(10f, fontDip - 1.5f), 400, false);
        }

        // Middle row: progress bar + tabular time labels
        float progressY = artRect.Bottom + (12f * dpi);
        float trackH = Math.Max(4f, 5f * dpi);
        RectF trackRect = new(contentBoundsPx.X, progressY + (2f * dpi), contentBoundsPx.Width, trackH);
        _progressBarHitPx = new RectF(trackRect.X, trackRect.Y - (8f * dpi), trackRect.Width, trackRect.Height + (16f * dpi));

        context.DrawRoundedRect(trackRect, trackH * 0.5f, tokens.BorderColorHex, 0.18f);

        float progressRatio = snapshot.Duration > TimeSpan.Zero
            ? Math.Clamp((float)(effectivePosition.TotalSeconds / snapshot.Duration.TotalSeconds), 0f, 1f)
            : 0f;
        if (progressRatio > 0.004f)
        {
            RectF fillRect = new(trackRect.X, trackRect.Y, trackRect.Width * progressRatio, trackH);
            context.DrawRoundedRect(fillRect, trackH * 0.5f, tokens.AccentHex, 0.95f);
        }

        if (snapshot.Duration > TimeSpan.Zero)
        {
            float thumbX = trackRect.X + (trackRect.Width * progressRatio);
            context.DrawCircle(thumbX, trackRect.Y + (trackH * 0.5f), 4.5f * dpi, tokens.TextPrimaryHex, 0.95f);
        }

        float timeY = trackRect.Bottom + (11f * dpi);
        float timeFontDip = Math.Max(10f, fontDip - 1.5f);
        string posText = FormatTimeSpan(effectivePosition);
        context.DrawText(posText, contentBoundsPx.X, timeY, tokens.TextSecondaryHex, 0.84f, timeFontDip, 500, true);

        if (snapshot.Duration > TimeSpan.Zero)
        {
            string durText = FormatTimeSpan(snapshot.Duration);
            float durW = context.MeasureTextWidth(durText, timeFontDip, 500, true);
            context.DrawText(durText, contentBoundsPx.Right - durW, timeY, tokens.TextSecondaryHex, 0.84f, timeFontDip, 500, true);
        }

        // Bottom row: Previous / Play-Pause / Next buttons
        float controlsY = progressY + (ProgressRowHeightDip * dpi) + (8f * dpi);
        float controlsMidY = controlsY + (ControlsRowHeightDip * 0.5f * dpi);
        float centerX = contentBoundsPx.X + (contentBoundsPx.Width * 0.5f);
        float playBtnSize = 34f * dpi;
        float sideBtnSize = 30f * dpi;
        float btnGap = 18f * dpi;

        _playPauseButtonPx = new RectF(centerX - (playBtnSize * 0.5f), controlsMidY - (playBtnSize * 0.5f), playBtnSize, playBtnSize);
        _prevButtonPx = new RectF(_playPauseButtonPx.X - btnGap - sideBtnSize, controlsMidY - (sideBtnSize * 0.5f), sideBtnSize, sideBtnSize);
        _nextButtonPx = new RectF(_playPauseButtonPx.Right + btnGap, controlsMidY - (sideBtnSize * 0.5f), sideBtnSize, sideBtnSize);

        context.DrawRoundedRect(_prevButtonPx, sideBtnSize * 0.5f, tokens.BorderColorHex, 0.10f);
        context.DrawRoundedRect(_playPauseButtonPx, playBtnSize * 0.5f, tokens.AccentHex, 0.24f);
        context.DrawRoundedRectStroke(_playPauseButtonPx, playBtnSize * 0.5f, Math.Max(1f, dpi), tokens.AccentHex, 0.55f);
        context.DrawRoundedRect(_nextButtonPx, sideBtnSize * 0.5f, tokens.BorderColorHex, 0.10f);

        DrawPreviousGlyph(context, _prevButtonPx, tokens.TextPrimaryHex);
        DrawPlayPauseGlyph(context, _playPauseButtonPx, snapshot.PlaybackState == MediaPlaybackState.Playing, tokens.TextPrimaryHex);
        DrawNextGlyph(context, _nextButtonPx, tokens.TextPrimaryHex);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_playPauseButtonPx, input.X, input.Y))
        {
            _ = _mediaService.PlayPauseAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_prevButtonPx, input.X, input.Y))
        {
            _ = _mediaService.PreviousAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_nextButtonPx, input.X, input.Y))
        {
            _ = _mediaService.NextAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_progressBarHitPx, input.X, input.Y) && _renderedDuration > TimeSpan.Zero && _progressBarHitPx.Width > 0f)
        {
            float ratio = Math.Clamp((input.X - _progressBarHitPx.X) / _progressBarHitPx.Width, 0f, 1f);
            TimeSpan target = TimeSpan.FromSeconds(_renderedDuration.TotalSeconds * ratio);

            lock (_gate)
            {
                _lastSyncPosition = target;
                _lastSyncUtc = DateTimeOffset.UtcNow;
            }

            _ = _mediaService.SeekAsync(target);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private void OnMediaChanged(object? sender, MediaSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed || !_isOpen)
            {
                return;
            }

            SyncLocked(snapshot);
            UpdateTickTimerLocked();
        }
    }

    private void SyncLocked(MediaSnapshot snapshot)
    {
        _lastTrackKey = snapshot.TrackCacheKey;
        _lastState = snapshot.PlaybackState;
        _lastSyncPosition = snapshot.Position < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Position;
        _lastSyncUtc = DateTimeOffset.UtcNow;
    }

    private TimeSpan ComputeEffectivePositionLocked(MediaSnapshot snapshot)
    {
        if (!string.Equals(_lastTrackKey, snapshot.TrackCacheKey, StringComparison.Ordinal)
            || _lastState != snapshot.PlaybackState)
        {
            SyncLocked(snapshot);
        }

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
        bool shouldTick = !_disposed && _isOpen && _lastState == MediaPlaybackState.Playing;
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
        bool shouldInvalidate;
        lock (_gate)
        {
            shouldInvalidate = !_disposed && _isOpen && _lastState == MediaPlaybackState.Playing;
        }

        if (shouldInvalidate)
        {
            _requestPopoverInvalidate();
        }
    }

    private static void DrawPlaceholderArt(IRenderContext context, RectF rect, float radiusPx, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, radiusPx, tokens.BorderColorHex, 0.14f);
        context.DrawRoundedRectStroke(rect, radiusPx, Math.Max(1f, dpi), tokens.BorderColorHex, 0.22f);

        float cx = rect.X + (rect.Width * 0.5f);
        float cy = rect.Y + (rect.Height * 0.5f);
        float stroke = Math.Max(1.4f, 1.8f * dpi);
        // Minimal music note glyph
        context.DrawCircle(cx - (4f * dpi), cy + (6f * dpi), 4f * dpi, tokens.AccentHex, 0.85f);
        context.DrawLine(cx, cy + (5f * dpi), cx, cy - (9f * dpi), stroke, tokens.AccentHex, 0.85f);
        context.DrawLine(cx, cy - (9f * dpi), cx + (8f * dpi), cy - (6f * dpi), stroke, tokens.AccentHex, 0.85f);
    }

    private static void DrawPreviousGlyph(IRenderContext context, RectF btn, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);
        float halfH = 4.5f * dpi;

        context.DrawLine(cx - (4.5f * dpi), cy - halfH, cx - (4.5f * dpi), cy + halfH, Math.Max(1.4f, 1.8f * dpi), colorHex, 0.92f);
        Span<float> tri =
        [
            cx - (2.8f * dpi), cy,
            cx + (4.5f * dpi), cy - halfH,
            cx + (4.5f * dpi), cy + halfH,
        ];
        context.DrawPolygon(tri, colorHex, 0.92f, fill: true);
    }

    private static void DrawNextGlyph(IRenderContext context, RectF btn, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);
        float halfH = 4.5f * dpi;

        Span<float> tri =
        [
            cx - (4.5f * dpi), cy - halfH,
            cx + (2.8f * dpi), cy,
            cx - (4.5f * dpi), cy + halfH,
        ];
        context.DrawPolygon(tri, colorHex, 0.92f, fill: true);
        context.DrawLine(cx + (4.5f * dpi), cy - halfH, cx + (4.5f * dpi), cy + halfH, Math.Max(1.4f, 1.8f * dpi), colorHex, 0.92f);
    }

    private static void DrawPlayPauseGlyph(IRenderContext context, RectF btn, bool isPlaying, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);

        if (isPlaying)
        {
            float barW = 2.8f * dpi;
            float barH = 10f * dpi;
            float gap = 3.2f * dpi;
            context.DrawRoundedRect(new RectF(cx - (gap * 0.5f) - barW, cy - (barH * 0.5f), barW, barH), 1f * dpi, colorHex, 0.98f);
            context.DrawRoundedRect(new RectF(cx + (gap * 0.5f), cy - (barH * 0.5f), barW, barH), 1f * dpi, colorHex, 0.98f);
        }
        else
        {
            float ox = cx + (1f * dpi);
            Span<float> tri =
            [
                ox - (4.5f * dpi), cy - (5.5f * dpi),
                ox + (5.5f * dpi), cy,
                ox - (4.5f * dpi), cy + (5.5f * dpi),
            ];
            context.DrawPolygon(tri, colorHex, 0.98f, fill: true);
        }
    }

    private static string FormatTimeSpan(TimeSpan value)
    {
        TimeSpan clamped = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        return clamped.TotalHours >= 1d
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)clamped.TotalHours}:{clamped.Minutes:00}:{clamped.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{clamped.Minutes}:{clamped.Seconds:00}");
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

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;

    public void Dispose()
    {
        Timer? timerToDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isOpen = false;
            _mediaService.Changed -= OnMediaChanged;
            timerToDispose = _tickTimer;
            _tickTimer = null;
        }

        timerToDispose?.Dispose();
    }
}
