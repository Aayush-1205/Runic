using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.MediaModule;

/// <summary>
/// Wide horizontal split Now Playing popover featuring a large rounded album art card with
/// source app badge, prominent transport controls, inline volume slider, live sound-wave
/// audio visualizer (no zig-zag progress bar) paired with a thin linear seek bar, collapsible
/// side-by-side LRCLIB synced lyrics, artwork-driven tint scoped strictly to this popover,
/// and compact audio effect preset + output device controls.
/// Strictly 0 FPS when paused and settled (or closed).
/// </summary>
public sealed class NowPlayingPopoverContent : IPopoverContent, IDisposable
{
    private const float SplitPreferredMaxWidthDip = 648f;
    private const float CompactPreferredMaxWidthDip = 356f;
    private const float LeftPaneWidthDip = 316f;
    private const float PaneGutterDip = 18f;
    private const float RightPaneWidthDip = 286f;

    private const float ArtSizeDip = 96f;
    private const float CallBannerHeightDip = 26f;
    private const float VisualizerHeightDip = 30f;
    private const float SeekBarRowHeightDip = 16f;
    private const float MetaVolumeRowHeightDip = 24f;
    private const float ControlsRowHeightDip = 48f;
    private const float FooterRowHeightDip = 28f;
    private const int VisualizerBarCount = 32;
    private const int FastTickMs = 50;
    private const int SlowTickMs = 1000;
    private const float RestingBarLevel = 0.08f;

    private readonly IMediaService _mediaService;
    private readonly Func<string, byte[]?> _getCachedArtBytes;
    private readonly Func<string, string?>? _getCachedCoverAccent;
    private readonly Func<string, string?>? _getCachedSurfaceTint;
    private readonly Action _requestPopoverInvalidate;
    private readonly Action? _onRequestRelayout;
    private readonly IAudioService? _audioService;
    private readonly IAudioSpectrumProvider? _spectrumProvider;
    private readonly IAudioEffectsService? _audioEffectsService;
    private readonly ILyricsService? _lyricsService;
    private readonly IPrivacyIndicatorService? _privacyService;
    private readonly IMicService? _micService;
    private readonly Func<DateTimeOffset?>? _getCallStartedUtc;
    private readonly bool _enableCoverGlow;
    private readonly bool _enableLyrics;
    private readonly bool _enableVisualizer;
    private readonly bool _enableArtworkTint;
    private readonly bool _showCallTimer;
    private readonly Lock _gate = new();

    private readonly float[] _visLevels = new float[VisualizerBarCount];
    private readonly float[] _spectrumScratch = new float[VisualizerBarCount];

    private Timer? _tickTimer;
    private CancellationTokenSource? _lyricsCts;
    private LyricsSnapshot _lyrics = LyricsSnapshot.Empty;
    private string? _requestedLyricsKey;
    private bool _lyricsPaneExpanded = true;
    private bool _showRemainingTime = true;
    private bool _isOpen;
    private bool _isDecaying;
    private bool _disposed;
    private int _activeTickIntervalMs;
    private double _visPhase;
    private DateTimeOffset _lastAnimUtc = DateTimeOffset.UtcNow;

    private string? _lastTrackKey;
    private MediaPlaybackState _lastState;
    private TimeSpan _lastSyncPosition;
    private DateTimeOffset _lastSyncUtc;

    private string? _hoveredKey;
    private bool _isDraggingVolume;
    private bool _isDraggingSeek;
    private TimeSpan _renderedDuration = TimeSpan.Zero;

    private RectF _progressBarHitPx = RectF.Empty;
    private RectF _volumeMuteBtnPx = RectF.Empty;
    private RectF _volumeTrackHitPx = RectF.Empty;
    private RectF _timeToggleBtnPx = RectF.Empty;
    private RectF _prevButtonPx = RectF.Empty;
    private RectF _playPauseButtonPx = RectF.Empty;
    private RectF _nextButtonPx = RectF.Empty;
    private RectF _lyricsToggleBtnPx = RectF.Empty;
    private RectF _micMuteBtnPx = RectF.Empty;
    private RectF _outputCycleBtnPx = RectF.Empty;
    private readonly List<(RectF Bounds, AudioEffectPreset Preset)> _presetChips = [];

    public string Id => MediaPillModule.PopoverOwnerKey;

    public float? PreferredMaxWidthDip
    {
        get
        {
            MediaSnapshot snap = _mediaService.Current;
            return snap.HasSession && ShouldShowLyricsPane()
                ? SplitPreferredMaxWidthDip
                : CompactPreferredMaxWidthDip;
        }
    }

    public string? PopoverTintHex
    {
        get
        {
            if (!_enableArtworkTint)
            {
                return null;
            }

            MediaSnapshot snap = _mediaService.Current;
            if (!snap.HasSession || string.IsNullOrEmpty(snap.TrackCacheKey))
            {
                return null;
            }

            return _getCachedSurfaceTint?.Invoke(snap.TrackCacheKey)
                ?? _getCachedCoverAccent?.Invoke(snap.TrackCacheKey);
        }
    }

    public float PopoverTintOpacity => string.IsNullOrWhiteSpace(PopoverTintHex) ? 0f : 0.56f;

    public NowPlayingPopoverContent(
        IMediaService mediaService,
        Func<string, byte[]?> getCachedArtBytes,
        Func<string, string?>? getCachedCoverAccent,
        Func<string, string?>? getCachedSurfaceTint,
        Action requestPopoverInvalidate,
        Action? onRequestRelayout = null,
        IAudioService? audioService = null,
        IAudioSpectrumProvider? spectrumProvider = null,
        IAudioEffectsService? audioEffectsService = null,
        ILyricsService? lyricsService = null,
        IPrivacyIndicatorService? privacyService = null,
        IMicService? micService = null,
        Func<DateTimeOffset?>? getCallStartedUtc = null,
        bool enableCoverGlow = true,
        bool enableLyrics = true,
        bool enableVisualizer = true,
        bool enableArtworkTint = true,
        bool showCallTimer = true)
    {
        ArgumentNullException.ThrowIfNull(mediaService);
        ArgumentNullException.ThrowIfNull(getCachedArtBytes);
        ArgumentNullException.ThrowIfNull(requestPopoverInvalidate);

        _mediaService = mediaService;
        _getCachedArtBytes = getCachedArtBytes;
        _getCachedCoverAccent = getCachedCoverAccent;
        _getCachedSurfaceTint = getCachedSurfaceTint;
        _requestPopoverInvalidate = requestPopoverInvalidate;
        _onRequestRelayout = onRequestRelayout;
        _audioService = audioService;
        _spectrumProvider = spectrumProvider;
        _audioEffectsService = audioEffectsService;
        _lyricsService = lyricsService;
        _privacyService = privacyService;
        _micService = micService;
        _getCallStartedUtc = getCallStartedUtc;
        _enableCoverGlow = enableCoverGlow;
        _enableLyrics = enableLyrics;
        _enableVisualizer = enableVisualizer;
        _enableArtworkTint = enableArtworkTint;
        _showCallTimer = showCallTimer;

        for (int i = 0; i < _visLevels.Length; i++)
        {
            _visLevels[i] = RestingBarLevel;
        }
    }

    public void OnOpened()
    {
        MediaSnapshot snap;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _isOpen = true;
            _lastAnimUtc = DateTimeOffset.UtcNow;
            _mediaService.Changed += OnMediaChanged;
            snap = _mediaService.Current;
            SyncLocked(snap);
            UpdateTickTimerLocked();
        }

        TriggerLyricsFetchIfNeeded(snap);
    }

    public void OnClosed()
    {
        Timer? timerToDispose;
        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            _isOpen = false;
            _isDraggingVolume = false;
            _isDraggingSeek = false;
            _hoveredKey = null;
            _isDecaying = false;
            _activeTickIntervalMs = 0;
            _mediaService.Changed -= OnMediaChanged;
            timerToDispose = _tickTimer;
            _tickTimer = null;
            ctsToCancel = _lyricsCts;
            _lyricsCts = null;
        }

        timerToDispose?.Dispose();
        if (ctsToCancel is not null)
        {
            ctsToCancel.Cancel();
            ctsToCancel.Dispose();
        }
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        MediaSnapshot snap = _mediaService.Current;
        bool hasCall = IsCallActive();
        float callH = hasCall ? CallBannerHeightDip + 10f : 0f;

        if (!snap.HasSession)
        {
            float emptyW = Math.Min(maxWidthDip, 320f);
            float emptyH = Math.Min(maxHeightDip, Math.Max(78f, callH + 64f));
            return new ModuleSize(emptyW, emptyH);
        }

        bool showSplit = ShouldShowLyricsPane() && maxWidthDip >= LeftPaneWidthDip + PaneGutterDip + 200f;
        float width = showSplit
            ? Math.Min(maxWidthDip, LeftPaneWidthDip + PaneGutterDip + RightPaneWidthDip)
            : Math.Min(maxWidthDip, LeftPaneWidthDip);

        float visH = _enableVisualizer ? VisualizerHeightDip + 8f : 0f;
        float footerH = HasFooterControls() ? 8f + FooterRowHeightDip : 0f;
        float playerH = callH
            + ArtSizeDip
            + 12f
            + visH
            + SeekBarRowHeightDip
            + 4f
            + MetaVolumeRowHeightDip
            + 10f
            + ControlsRowHeightDip
            + footerH;

        return new ModuleSize(width, Math.Min(maxHeightDip, Math.Max(236f, playerH)));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        ResetHitBoxes();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        MediaSnapshot snap = _mediaService.Current;

        string? coverAccent;
        bool hasCall;
        DateTimeOffset? callStart;
        TimeSpan effectivePos;
        LyricsSnapshot lyrics;
        lock (_gate)
        {
            coverAccent = !string.IsNullOrEmpty(snap.TrackCacheKey) ? _getCachedCoverAccent?.Invoke(snap.TrackCacheKey) : null;
            hasCall = IsCallActive();
            callStart = _getCallStartedUtc?.Invoke();
            effectivePos = ComputeEffectivePositionLocked(snap);
            lyrics = _lyrics;
        }

        _renderedDuration = snap.Duration;
        string accentHex = (_enableCoverGlow && !string.IsNullOrWhiteSpace(coverAccent))
            ? coverAccent
            : tokens.AccentHex;

        bool showSplit = snap.HasSession
            && ShouldShowLyricsPane()
            && contentBoundsPx.Width >= (LeftPaneWidthDip + PaneGutterDip + 180f) * dpi;

        RectF leftPane = showSplit
            ? new RectF(contentBoundsPx.X, contentBoundsPx.Y, LeftPaneWidthDip * dpi, contentBoundsPx.Height)
            : contentBoundsPx;

        float y = leftPane.Y;
        if (hasCall)
        {
            y = RenderCallBanner(context, leftPane.X, y, leftPane.Width, callStart, tokens);
            y += 10f * dpi;
        }

        if (!snap.HasSession)
        {
            RenderEmptyState(context, new RectF(leftPane.X, y, leftPane.Width, Math.Max(48f * dpi, leftPane.Bottom - y)), tokens, accentHex);
            return;
        }

        RenderLeftPlayerPane(context, leftPane, y, snap, effectivePos, tokens, accentHex, showSplit);

        if (showSplit)
        {
            float dividerX = leftPane.Right + (PaneGutterDip * 0.5f * dpi);
            context.DrawLine(
                dividerX,
                contentBoundsPx.Y + (4f * dpi),
                dividerX,
                contentBoundsPx.Bottom - (4f * dpi),
                Math.Max(1f, dpi),
                tokens.BorderColorHex,
                0.16f);

            float rightX = leftPane.Right + (PaneGutterDip * dpi);
            RectF rightPane = new(rightX, contentBoundsPx.Y, Math.Max(0f, contentBoundsPx.Right - rightX), contentBoundsPx.Height);
            RenderLyricsPane(context, rightPane, lyrics, effectivePos, snap, tokens, accentHex);
        }
    }

    private void RenderLeftPlayerPane(
        IRenderContext context,
        RectF pane,
        float startY,
        MediaSnapshot snap,
        TimeSpan effectivePos,
        ThemeTokens tokens,
        string accentHex,
        bool isLyricsExpanded)
    {
        float dpi = context.DpiScale;
        float fontDip = tokens.BaseFontSizeDip;
        bool isPlaying = snap.PlaybackState == MediaPlaybackState.Playing;
        float y = startY;

        // 1. Hero Media Row: Large rounded art + source app badge + metadata
        float artPx = ArtSizeDip * dpi;
        float artRadiusPx = 12f * dpi;
        RectF artRect = new(pane.X, y, artPx, artPx);
        string artKey = snap.TrackCacheKey ?? string.Empty;
        byte[]? artBytes = artKey.Length > 0 ? _getCachedArtBytes(artKey) : null;

        if (_enableCoverGlow && !string.IsNullOrWhiteSpace(accentHex))
        {
            RectF halo = new(artRect.X - (3f * dpi), artRect.Y - (3f * dpi), artRect.Width + (6f * dpi), artRect.Height + (6f * dpi));
            context.DrawRoundedRect(halo, artRadiusPx + (3f * dpi), accentHex, isPlaying ? 0.22f : 0.12f);
        }

        if (artBytes is { Length: > 0 })
        {
            context.DrawImageRounded(artKey, artBytes, artRect, artRadiusPx, 1f);
            context.DrawRoundedRectStroke(artRect, artRadiusPx, Math.Max(1f, dpi), tokens.BorderColorHex, 0.24f);
        }
        else
        {
            DrawPlaceholderArt(context, artRect, artRadiusPx, tokens, accentHex);
        }

        // Source app badge anchored at bottom-right of album artwork
        string sourceLabel = FormatSourceAppName(snap.AppId);
        if (!string.IsNullOrEmpty(sourceLabel))
        {
            DrawSourceBadge(context, artRect, sourceLabel, tokens, accentHex);
        }

        // Track metadata column
        float metaX = artRect.Right + (14f * dpi);
        float metaW = Math.Max(40f * dpi, pane.Right - metaX);
        float eyebrowY = y + (10f * dpi);

        // Status eyebrow dot + state
        context.DrawCircle(metaX + (3.5f * dpi), eyebrowY, 2.8f * dpi, isPlaying ? accentHex : tokens.TextSecondaryHex, isPlaying ? 0.98f : 0.55f);
        string stateText = isPlaying ? "NOW PLAYING" : (snap.PlaybackState == MediaPlaybackState.Paused ? "PAUSED" : "READY");
        context.DrawText(stateText, metaX + (10f * dpi), eyebrowY, isPlaying ? accentHex : tokens.TextSecondaryHex, 0.90f, Math.Max(8.5f, fontDip - 3.2f), 700, false);

        // Lyrics collapse/expand chip (top-right corner of player metadata)
        if (_enableLyrics)
        {
            float chipW = 54f * dpi;
            float chipH = 20f * dpi;
            _lyricsToggleBtnPx = new RectF(pane.Right - chipW, y, chipW, chipH);
            bool chipHot = string.Equals(_hoveredKey, "lyrics", StringComparison.Ordinal);
            context.DrawRoundedRect(
                _lyricsToggleBtnPx,
                chipH * 0.5f,
                isLyricsExpanded ? accentHex : tokens.BorderColorHex,
                isLyricsExpanded ? (chipHot ? 0.34f : 0.24f) : (chipHot ? 0.22f : 0.12f));
            context.DrawRoundedRectStroke(
                _lyricsToggleBtnPx,
                chipH * 0.5f,
                Math.Max(1f, dpi),
                isLyricsExpanded ? accentHex : tokens.BorderColorHex,
                isLyricsExpanded ? 0.45f : 0.18f);
            DrawCenteredText(
                context,
                _lyricsToggleBtnPx,
                "Lyrics",
                isLyricsExpanded ? accentHex : tokens.TextSecondaryHex,
                0.96f,
                Math.Max(9f, fontDip - 2.6f),
                600);
        }

        // Track title (up to 2 crisp wrapped lines)
        string title = string.IsNullOrWhiteSpace(snap.Title) ? "Untitled Track" : snap.Title.Trim();
        float titleFont = Math.Max(13f, fontDip + 2.2f);
        (string titleLine1, string? titleLine2) = WrapTwoLines(context, title, metaW, titleFont, 700);
        float titleY1 = y + (32f * dpi);
        context.DrawText(titleLine1, metaX, titleY1, tokens.TextPrimaryHex, 1f, titleFont, 700, false);

        float nextMetaY;
        if (!string.IsNullOrEmpty(titleLine2))
        {
            context.DrawText(titleLine2, metaX, titleY1 + (17f * dpi), tokens.TextPrimaryHex, 0.96f, titleFont, 700, false);
            nextMetaY = titleY1 + (35f * dpi);
        }
        else
        {
            nextMetaY = titleY1 + (20f * dpi);
        }

        // Artist / channel
        string artist = string.IsNullOrWhiteSpace(snap.Artist) ? "Unknown artist" : snap.Artist.Trim();
        float artistFont = Math.Max(10.5f, fontDip - 0.2f);
        context.DrawText(ClipText(context, artist, metaW, artistFont, 500, false), metaX, nextMetaY, tokens.TextSecondaryHex, 0.88f, artistFont, 500, false);

        // Optional Album line if space allows and distinct
        if (string.IsNullOrEmpty(titleLine2)
            && !string.IsNullOrWhiteSpace(snap.AlbumTitle)
            && !string.Equals(snap.AlbumTitle.Trim(), title, StringComparison.OrdinalIgnoreCase))
        {
            float albumFont = Math.Max(9.5f, fontDip - 1.6f);
            context.DrawText(
                ClipText(context, snap.AlbumTitle.Trim(), metaW, albumFont, 400, false),
                metaX,
                nextMetaY + (16f * dpi),
                tokens.TextSecondaryHex,
                0.56f,
                albumFont,
                400,
                false);
        }

        y += artPx + (12f * dpi);

        // Progress ratio shared between visualizer highlight & linear seek bar
        float ratio = snap.Duration > TimeSpan.Zero
            ? Math.Clamp((float)(effectivePos.TotalSeconds / snap.Duration.TotalSeconds), 0f, 1f)
            : 0f;

        // 2. Live Sound-Wave Audio Visualizer (NO zig-zag progress bar!)
        if (_enableVisualizer)
        {
            RenderSoundWaveVisualizer(context, new RectF(pane.X, y, pane.Width, VisualizerHeightDip * dpi), ratio, isPlaying, tokens, accentHex);
            y += (VisualizerHeightDip + 8f) * dpi;
        }

        // 3. Clean thin standard linear seek/progress bar
        float seekRowH = SeekBarRowHeightDip * dpi;
        _progressBarHitPx = new RectF(pane.X, y, pane.Width, seekRowH);
        float trackH = Math.Max(3f, 4f * dpi);
        float trackY = y + ((seekRowH - trackH) * 0.5f);
        context.DrawRoundedRect(new RectF(pane.X, trackY, pane.Width, trackH), trackH * 0.5f, tokens.BorderColorHex, 0.20f);

        if (ratio > 0f)
        {
            float fillW = Math.Max(trackH, pane.Width * ratio);
            context.DrawRoundedRect(new RectF(pane.X, trackY, fillW, trackH), trackH * 0.5f, accentHex, 0.96f);

            bool seekHot = _isDraggingSeek || string.Equals(_hoveredKey, "seek", StringComparison.Ordinal);
            float thumbR = (seekHot ? 5.6f : 4.2f) * dpi;
            float thumbX = Math.Clamp(pane.X + (pane.Width * ratio), pane.X + thumbR, pane.Right - thumbR);
            context.DrawCircle(thumbX, trackY + (trackH * 0.5f), thumbR + (seekHot ? 2.5f * dpi : 0f), accentHex, seekHot ? 0.28f : 0f);
            context.DrawCircle(thumbX, trackY + (trackH * 0.5f), thumbR, tokens.TextPrimaryHex, 0.98f);
        }

        y += seekRowH + (4f * dpi);

        // 4. Timestamps + Inline Volume Slider Row
        RenderTimeAndVolumeRow(context, pane.X, y, pane.Width, effectivePos, snap.Duration, tokens, accentHex);
        y += (MetaVolumeRowHeightDip + 10f) * dpi;

        // 5. Prominent Transport Controls Row
        RenderTransportRow(context, pane.X, y, pane.Width, isPlaying, tokens, accentHex);
        y += ControlsRowHeightDip * dpi;

        // 6. Compact Footer Strip (Audio Effects Presets + Output Device Switcher)
        if (HasFooterControls())
        {
            y += 8f * dpi;
            RenderFooterStrip(context, pane.X, y, pane.Width, tokens, accentHex);
        }
    }

    private void RenderSoundWaveVisualizer(
        IRenderContext context,
        RectF bounds,
        float progressRatio,
        bool isPlaying,
        ThemeTokens tokens,
        string accentHex)
    {
        float dpi = context.DpiScale;
        float gap = 3f * dpi;
        float barW = Math.Max(2f * dpi, (bounds.Width - (gap * (VisualizerBarCount - 1))) / VisualizerBarCount);
        float maxBarH = Math.Max(6f * dpi, bounds.Height - (4f * dpi));
        float minBarH = Math.Max(2.5f * dpi, 3f * dpi);
        float midY = bounds.Y + (bounds.Height * 0.5f);

        float[] snapshot = new float[VisualizerBarCount];
        lock (_gate)
        {
            Array.Copy(_visLevels, snapshot, VisualizerBarCount);
        }

        for (int i = 0; i < VisualizerBarCount; i++)
        {
            float level = Math.Clamp(snapshot[i], RestingBarLevel, 1f);
            float barH = Math.Max(minBarH, minBarH + ((maxBarH - minBarH) * level));
            float x = bounds.X + (i * (barW + gap));
            float barFraction = (float)i / Math.Max(1, VisualizerBarCount - 1);
            bool passed = progressRatio > 0f && barFraction <= progressRatio;
            string hex = passed ? accentHex : tokens.TextSecondaryHex;
            float opacity = isPlaying
                ? (passed ? (0.62f + (0.36f * level)) : (0.20f + (0.26f * level)))
                : (passed ? 0.42f : 0.16f);

            context.DrawRoundedRect(
                new RectF(x, midY - (barH * 0.5f), barW, barH),
                barW * 0.5f,
                hex,
                opacity);
        }
    }

    private void RenderTimeAndVolumeRow(
        IRenderContext context,
        float x,
        float y,
        float width,
        TimeSpan effectivePos,
        TimeSpan duration,
        ThemeTokens tokens,
        string accentHex)
    {
        float dpi = context.DpiScale;
        float rowH = MetaVolumeRowHeightDip * dpi;
        float midY = y + (rowH * 0.5f);
        float timeFont = Math.Max(9.5f, tokens.BaseFontSizeDip - 1.8f);

        // Elapsed time (left)
        string elapsedText = FormatTimeSpan(effectivePos);
        context.DrawText(elapsedText, x, midY, tokens.TextSecondaryHex, 0.85f, timeFont, 500, tabularNumerals: true);

        // Remaining / total time toggle (right)
        string rightText;
        if (duration > TimeSpan.Zero)
        {
            if (_showRemainingTime)
            {
                TimeSpan remaining = duration > effectivePos ? duration - effectivePos : TimeSpan.Zero;
                rightText = string.Concat("-", FormatTimeSpan(remaining));
            }
            else
            {
                rightText = FormatTimeSpan(duration);
            }
        }
        else
        {
            rightText = "LIVE";
        }

        float rightW = context.MeasureTextWidth(rightText, timeFont, 500, tabularNumerals: true);
        _timeToggleBtnPx = new RectF(x + width - rightW - (6f * dpi), y, rightW + (6f * dpi), rowH);
        bool timeHot = string.Equals(_hoveredKey, "timetoggle", StringComparison.Ordinal);
        context.DrawText(
            rightText,
            x + width - rightW,
            midY,
            timeHot ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
            timeHot ? 1f : 0.85f,
            timeFont,
            500,
            tabularNumerals: true);

        // Inline Volume Slider centered between elapsed & remaining timestamps
        if (_audioService is not null)
        {
            AudioSnapshot audio = _audioService.Current;
            float volScalar = audio.IsMuted ? 0f : Math.Clamp(audio.VolumeScalar, 0f, 1f);
            float sliderBlockW = Math.Min(126f * dpi, Math.Max(78f * dpi, width - (124f * dpi)));
            float blockX = x + ((width - sliderBlockW) * 0.5f);

            float muteSize = 18f * dpi;
            _volumeMuteBtnPx = new RectF(blockX, midY - (muteSize * 0.5f), muteSize, muteSize);
            bool muteHot = string.Equals(_hoveredKey, "mute", StringComparison.Ordinal);
            DrawSpeakerGlyph(context, _volumeMuteBtnPx, audio.IsMuted, volScalar, muteHot ? accentHex : tokens.TextSecondaryHex);

            float trackX = _volumeMuteBtnPx.Right + (6f * dpi);
            float trackW = Math.Max(36f * dpi, (blockX + sliderBlockW) - trackX);
            float trackH = Math.Max(3f, 3.6f * dpi);
            float trackY = midY - (trackH * 0.5f);
            _volumeTrackHitPx = new RectF(trackX - (2f * dpi), y, trackW + (4f * dpi), rowH);

            context.DrawRoundedRect(new RectF(trackX, trackY, trackW, trackH), trackH * 0.5f, tokens.BorderColorHex, 0.24f);
            if (volScalar > 0.005f)
            {
                context.DrawRoundedRect(
                    new RectF(trackX, trackY, Math.Max(trackH, trackW * volScalar), trackH),
                    trackH * 0.5f,
                    audio.IsMuted ? tokens.TextSecondaryHex : accentHex,
                    0.92f);
            }

            bool volHot = _isDraggingVolume || string.Equals(_hoveredKey, "volume", StringComparison.Ordinal);
            float knobR = (volHot ? 5.2f : 4f) * dpi;
            float knobX = Math.Clamp(trackX + (trackW * volScalar), trackX + knobR, trackX + trackW - knobR);
            context.DrawCircle(knobX, midY, knobR, tokens.TextPrimaryHex, volHot ? 1f : 0.92f);
        }
    }

    private void RenderTransportRow(
        IRenderContext context,
        float x,
        float y,
        float width,
        bool isPlaying,
        ThemeTokens tokens,
        string accentHex)
    {
        float dpi = context.DpiScale;
        float midY = y + (ControlsRowHeightDip * 0.5f * dpi);
        float centerX = x + (width * 0.5f);

        float playSize = 44f * dpi;
        float sideSize = 36f * dpi;
        float gap = 18f * dpi;

        _playPauseButtonPx = new RectF(centerX - (playSize * 0.5f), midY - (playSize * 0.5f), playSize, playSize);
        _prevButtonPx = new RectF(_playPauseButtonPx.X - gap - sideSize, midY - (sideSize * 0.5f), sideSize, sideSize);
        _nextButtonPx = new RectF(_playPauseButtonPx.Right + gap, midY - (sideSize * 0.5f), sideSize, sideSize);

        bool prevHot = string.Equals(_hoveredKey, "prev", StringComparison.Ordinal);
        bool playHot = string.Equals(_hoveredKey, "play", StringComparison.Ordinal);
        bool nextHot = string.Equals(_hoveredKey, "next", StringComparison.Ordinal);

        // Previous button
        context.DrawRoundedRect(_prevButtonPx, sideSize * 0.5f, tokens.BorderColorHex, prevHot ? 0.24f : 0.10f);
        DrawPreviousGlyph(context, _prevButtonPx, prevHot ? tokens.TextPrimaryHex : tokens.TextSecondaryHex);

        // Primary elevated Play/Pause button
        if (playHot)
        {
            context.DrawCircle(centerX, midY, (playSize * 0.5f) + (3.5f * dpi), accentHex, 0.24f);
        }

        context.DrawRoundedRect(_playPauseButtonPx, playSize * 0.5f, accentHex, playHot ? 1f : 0.92f);
        string glyphHex = IsColorBright(accentHex) ? "#0F1117" : "#FFFFFF";
        DrawPlayPauseGlyph(context, _playPauseButtonPx, isPlaying, glyphHex);

        // Next button
        context.DrawRoundedRect(_nextButtonPx, sideSize * 0.5f, tokens.BorderColorHex, nextHot ? 0.24f : 0.10f);
        DrawNextGlyph(context, _nextButtonPx, nextHot ? tokens.TextPrimaryHex : tokens.TextSecondaryHex);
    }

    private void RenderFooterStrip(
        IRenderContext context,
        float x,
        float y,
        float width,
        ThemeTokens tokens,
        string accentHex)
    {
        float dpi = context.DpiScale;
        float rowH = FooterRowHeightDip * dpi;
        float chipH = 22f * dpi;
        float chipY = y + ((rowH - chipH) * 0.5f);
        float smallFont = Math.Max(8.8f, tokens.BaseFontSizeDip - 2.6f);

        context.DrawLine(x, y, x + width, y, Math.Max(1f, dpi), tokens.BorderColorHex, 0.12f);

        // Right-aligned output device switcher chip
        float rightLimit = x + width;
        if (_audioService is not null && _audioService.Current.OutputDevices.Count > 0)
        {
            AudioSnapshot audio = _audioService.Current;
            string devLabel = ShortenDeviceName(audio.ActiveDeviceName);
            float devTextW = context.MeasureTextWidth(devLabel, smallFont, 500, false);
            float devW = Math.Clamp(devTextW + (22f * dpi), 58f * dpi, 118f * dpi);
            _outputCycleBtnPx = new RectF(rightLimit - devW, chipY, devW, chipH);
            bool devHot = string.Equals(_hoveredKey, "output", StringComparison.Ordinal);

            context.DrawRoundedRect(_outputCycleBtnPx, chipH * 0.5f, tokens.BorderColorHex, devHot ? 0.22f : 0.10f);
            context.DrawRoundedRectStroke(_outputCycleBtnPx, chipH * 0.5f, Math.Max(1f, dpi), tokens.BorderColorHex, 0.18f);
            context.DrawCircle(_outputCycleBtnPx.X + (8f * dpi), _outputCycleBtnPx.Y + (chipH * 0.5f), 2.4f * dpi, accentHex, 0.90f);
            string clippedDev = ClipText(context, devLabel, devW - (18f * dpi), smallFont, 500, false);
            context.DrawText(clippedDev, _outputCycleBtnPx.X + (14f * dpi), _outputCycleBtnPx.Y + (chipH * 0.5f), tokens.TextSecondaryHex, devHot ? 1f : 0.88f, smallFont, 500, false);
            rightLimit = _outputCycleBtnPx.X - (6f * dpi);
        }

        // Left-aligned audio effect preset chips
        if (_audioEffectsService is not null)
        {
            AudioEffectsSnapshot fx = _audioEffectsService.Current;
            IReadOnlyList<AudioEffectPreset> presets = _audioEffectsService.AvailablePresets;
            float cx = x;
            float chipGap = 4f * dpi;

            for (int i = 0; i < presets.Count; i++)
            {
                AudioEffectPreset preset = presets[i];
                string label = preset switch
                {
                    AudioEffectPreset.Flat => "Flat",
                    AudioEffectPreset.BassBoost => "Bass",
                    AudioEffectPreset.VocalClarity => "Vocal",
                    AudioEffectPreset.Balanced => "Bal",
                    _ => preset.ToString(),
                };
                float labelW = context.MeasureTextWidth(label, smallFont, 600, false);
                float chipW = Math.Max(34f * dpi, labelW + (12f * dpi));
                if (cx + chipW > rightLimit)
                {
                    break;
                }

                RectF chip = new(cx, chipY, chipW, chipH);
                bool active = fx.ActivePreset == preset;
                bool hot = string.Equals(_hoveredKey, string.Concat("fx:", label), StringComparison.Ordinal);
                context.DrawRoundedRect(chip, chipH * 0.5f, active ? accentHex : tokens.BorderColorHex, active ? 0.28f : (hot ? 0.20f : 0.08f));
                if (active)
                {
                    context.DrawRoundedRectStroke(chip, chipH * 0.5f, Math.Max(1f, dpi), accentHex, 0.52f);
                }

                DrawCenteredText(context, chip, label, active ? accentHex : tokens.TextSecondaryHex, active ? 1f : 0.82f, smallFont, active ? 600 : 500);
                _presetChips.Add((chip, preset));
                cx += chipW + chipGap;
            }
        }
    }

    private void RenderLyricsPane(
        IRenderContext context,
        RectF pane,
        LyricsSnapshot lyrics,
        TimeSpan effectivePos,
        MediaSnapshot snap,
        ThemeTokens tokens,
        string accentHex)
    {
        float dpi = context.DpiScale;
        float fontDip = tokens.BaseFontSizeDip;

        // Pane header
        float headerY = pane.Y + (10f * dpi);
        context.DrawText("SYNCED LYRICS", pane.X, headerY, tokens.TextSecondaryHex, 0.72f, Math.Max(8.5f, fontDip - 3.2f), 700, false);

        string badge = lyrics.IsLoading
            ? "LOADING"
            : (lyrics.IsSynced ? "SYNCED" : (!string.IsNullOrWhiteSpace(lyrics.PlainText) ? "TEXT" : "LRCLIB"));
        float badgeFont = Math.Max(8f, fontDip - 3.6f);
        float badgeTextW = context.MeasureTextWidth(badge, badgeFont, 700, false);
        RectF badgeRect = new(pane.Right - badgeTextW - (12f * dpi), pane.Y + (2f * dpi), badgeTextW + (12f * dpi), 16f * dpi);
        context.DrawRoundedRect(badgeRect, 8f * dpi, lyrics.IsSynced ? accentHex : tokens.BorderColorHex, lyrics.IsSynced ? 0.20f : 0.12f);
        DrawCenteredText(context, badgeRect, badge, lyrics.IsSynced ? accentHex : tokens.TextSecondaryHex, 0.90f, badgeFont, 700);

        RectF surface = new(pane.X, pane.Y + (24f * dpi), pane.Width, Math.Max(60f * dpi, pane.Height - (24f * dpi)));
        context.DrawRoundedRect(surface, 10f * dpi, tokens.BorderColorHex, 0.08f);
        context.DrawRoundedRectStroke(surface, 10f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.14f);

        float padX = 12f * dpi;
        float innerW = Math.Max(40f * dpi, surface.Width - (padX * 2f));
        float smallFont = Math.Max(10f, fontDip - 1.2f);
        float activeFont = Math.Max(12.2f, fontDip + 1.0f);

        if (!snap.HasSession)
        {
            DrawCenteredText(context, surface, "Play a track to see lyrics", tokens.TextSecondaryHex, 0.62f, smallFont, 400);
            return;
        }

        if (lyrics.IsLoading)
        {
            DrawCenteredText(context, surface, "Loading synced lyrics...", tokens.TextSecondaryHex, 0.68f, smallFont, 500);
            return;
        }

        if (lyrics.IsSynced && lyrics.Lines.Count > 0)
        {
            int activeIdx = 0;
            for (int i = 0; i < lyrics.Lines.Count; i++)
            {
                if (lyrics.Lines[i].Timestamp <= effectivePos + TimeSpan.FromMilliseconds(250))
                {
                    activeIdx = i;
                }
                else
                {
                    break;
                }
            }

            float centerY = surface.Y + (surface.Height * 0.50f);
            float lineStep = Math.Clamp(surface.Height / 6.2f, 28f * dpi, 42f * dpi);

            for (int offset = -2; offset <= 2; offset++)
            {
                int idx = activeIdx + offset;
                if (idx < 0 || idx >= lyrics.Lines.Count)
                {
                    continue;
                }

                string lineText = lyrics.Lines[idx].Text.Trim();
                if (lineText.Length == 0)
                {
                    lineText = "· · ·";
                }

                float rowCenterY = centerY + (offset * lineStep);
                if (rowCenterY < surface.Y + (14f * dpi) || rowCenterY > surface.Bottom - (14f * dpi))
                {
                    continue;
                }

                if (offset == 0)
                {
                    // Soft highlighted pill backing + left accent bar for active lyric
                    RectF activePill = new(surface.X + (6f * dpi), rowCenterY - (18f * dpi), surface.Width - (12f * dpi), 36f * dpi);
                    context.DrawRoundedRect(activePill, 8f * dpi, accentHex, 0.14f);
                    context.DrawRoundedRect(new RectF(activePill.X, activePill.Y + (7f * dpi), 3f * dpi, activePill.Height - (14f * dpi)), 1.5f * dpi, accentHex, 0.96f);

                    (string l1, string? l2) = WrapTwoLines(context, lineText, innerW - (6f * dpi), activeFont, 700);
                    if (!string.IsNullOrEmpty(l2))
                    {
                        float wrapFont = Math.Max(10.8f, activeFont - 1.2f);
                        context.DrawText(l1, surface.X + padX + (4f * dpi), rowCenterY - (7f * dpi), tokens.TextPrimaryHex, 1f, wrapFont, 700, false);
                        context.DrawText(l2, surface.X + padX + (4f * dpi), rowCenterY + (8f * dpi), tokens.TextPrimaryHex, 0.98f, wrapFont, 700, false);
                    }
                    else
                    {
                        context.DrawText(l1, surface.X + padX + (4f * dpi), rowCenterY, tokens.TextPrimaryHex, 1f, activeFont, 700, false);
                    }
                }
                else
                {
                    float alpha = Math.Abs(offset) == 1 ? 0.56f : 0.28f;
                    float sz = Math.Abs(offset) == 1 ? Math.Max(10.5f, fontDip - 0.8f) : Math.Max(9.6f, fontDip - 1.7f);
                    int weight = Math.Abs(offset) == 1 ? 500 : 400;
                    string clipped = ClipText(context, lineText, innerW, sz, weight, false);
                    context.DrawText(clipped, surface.X + padX, rowCenterY, tokens.TextSecondaryHex, alpha, sz, weight, false);
                }
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(lyrics.PlainText))
        {
            string[] rawLines = lyrics.PlainText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int maxLines = Math.Max(1, Math.Min(rawLines.Length, (int)((surface.Height - (20f * dpi)) / (20f * dpi))));
            float ly = surface.Y + (18f * dpi);
            for (int i = 0; i < maxLines; i++)
            {
                string clipped = ClipText(context, rawLines[i], innerW, smallFont, i == 0 ? 600 : 400, false);
                context.DrawText(clipped, surface.X + padX, ly, i == 0 ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, i == 0 ? 0.92f : 0.65f, smallFont, i == 0 ? 600 : 400, false);
                ly += 20f * dpi;
            }

            return;
        }

        string fallback = string.IsNullOrWhiteSpace(lyrics.ErrorMessage)
            ? "Instrumental / No synced lyrics"
            : ClipText(context, lyrics.ErrorMessage, innerW, smallFont, 400, false);
        DrawCenteredText(context, surface, fallback, tokens.TextSecondaryHex, 0.58f, smallFont, 400);
    }

    private float RenderCallBanner(
        IRenderContext context,
        float x,
        float y,
        float width,
        DateTimeOffset? callStartedUtc,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float h = CallBannerHeightDip * dpi;
        RectF banner = new(x, y, width, h);
        context.DrawRoundedRect(banner, 8f * dpi, "#22C55E", 0.16f);
        context.DrawRoundedRectStroke(banner, 8f * dpi, Math.Max(1f, dpi), "#22C55E", 0.34f);

        float midY = y + (h * 0.5f);
        context.DrawCircle(x + (11f * dpi), midY, 3.2f * dpi, "#22C55E", 0.98f);

        TimeSpan elapsed = callStartedUtc.HasValue ? DateTimeOffset.UtcNow - callStartedUtc.Value : TimeSpan.Zero;
        string label = string.Concat("Active Call · ", FormatTimeSpan(elapsed));
        context.DrawText(label, x + (20f * dpi), midY, tokens.TextPrimaryHex, 0.96f, Math.Max(10f, tokens.BaseFontSizeDip - 1.2f), 600, tabularNumerals: true);

        if (_micService is not null)
        {
            bool muted = _micService.Current.IsMuted;
            float btnW = 54f * dpi;
            float btnH = 18f * dpi;
            _micMuteBtnPx = new RectF(banner.Right - btnW - (5f * dpi), midY - (btnH * 0.5f), btnW, btnH);
            context.DrawRoundedRect(_micMuteBtnPx, btnH * 0.5f, muted ? tokens.AlertCriticalHex : tokens.BorderColorHex, muted ? 0.28f : 0.16f);
            DrawCenteredText(context, _micMuteBtnPx, muted ? "Unmute" : "Mute", muted ? tokens.AlertCriticalHex : tokens.TextPrimaryHex, 0.96f, Math.Max(9f, tokens.BaseFontSizeDip - 2.4f), 600);
        }

        return y + h;
    }

    private static void RenderEmptyState(IRenderContext context, RectF bounds, ThemeTokens tokens, string accentHex)
    {
        float dpi = context.DpiScale;
        float iconSize = 36f * dpi;
        RectF iconBox = new(bounds.X, bounds.Y + ((bounds.Height - iconSize) * 0.5f), iconSize, iconSize);
        DrawPlaceholderArt(context, iconBox, 10f * dpi, tokens, accentHex);

        float textX = iconBox.Right + (12f * dpi);
        float midY = bounds.Y + (bounds.Height * 0.5f);
        context.DrawText("Nothing Playing", textX, midY - (8f * dpi), tokens.TextPrimaryHex, 0.92f, Math.Max(12f, tokens.BaseFontSizeDip + 0.5f), 600, false);
        context.DrawText("Start music, video, or media to control it here.", textX, midY + (9f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(10f, tokens.BaseFontSizeDip - 1.4f), 400, false);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Leave)
        {
            _isDraggingVolume = false;
            _isDraggingSeek = false;
            if (_hoveredKey is not null)
            {
                _hoveredKey = null;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            if (_isDraggingVolume && _audioService is not null && !_volumeTrackHitPx.IsEmpty)
            {
                float ratio = Math.Clamp((input.X - _volumeTrackHitPx.X) / Math.Max(1f, _volumeTrackHitPx.Width), 0f, 1f);
                _audioService.SetVolume(ratio);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (_isDraggingSeek && _renderedDuration > TimeSpan.Zero && !_progressBarHitPx.IsEmpty)
            {
                float ratio = Math.Clamp((input.X - _progressBarHitPx.X) / Math.Max(1f, _progressBarHitPx.Width), 0f, 1f);
                TimeSpan target = TimeSpan.FromSeconds(_renderedDuration.TotalSeconds * ratio);
                lock (_gate)
                {
                    _lastSyncPosition = target;
                    _lastSyncUtc = DateTimeOffset.UtcNow;
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            string? nextHover = HitTestHoverKey(input.X, input.Y);
            if (!string.Equals(nextHover, _hoveredKey, StringComparison.Ordinal))
            {
                _hoveredKey = nextHover;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            bool changed = _isDraggingVolume || _isDraggingSeek;
            if (_isDraggingSeek && _renderedDuration > TimeSpan.Zero && !_progressBarHitPx.IsEmpty)
            {
                float ratio = Math.Clamp((input.X - _progressBarHitPx.X) / Math.Max(1f, _progressBarHitPx.Width), 0f, 1f);
                TimeSpan target = TimeSpan.FromSeconds(_renderedDuration.TotalSeconds * ratio);
                _ = _mediaService.SeekAsync(target);
            }

            _isDraggingVolume = false;
            _isDraggingSeek = false;
            return new PointerResult(Handled: changed, RequestRepaint: changed, RequestFocus: false);
        }

        if (input.Kind == PointerEventKind.Wheel && _audioService is not null)
        {
            float delta = input.WheelDelta > 0 ? 0.04f : -0.04f;
            float next = Math.Clamp(_audioService.Current.VolumeScalar + delta, 0f, 1f);
            _audioService.SetVolume(next);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (input.Kind != PointerEventKind.Down || input.Button != PointerButton.Left)
        {
            return default;
        }

        if (Contains(_lyricsToggleBtnPx, input.X, input.Y))
        {
            _lyricsPaneExpanded = !_lyricsPaneExpanded;
            _onRequestRelayout?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_micMuteBtnPx, input.X, input.Y) && _micService is not null)
        {
            _micService.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_prevButtonPx, input.X, input.Y))
        {
            _ = _mediaService.PreviousAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_playPauseButtonPx, input.X, input.Y))
        {
            _ = _mediaService.PlayPauseAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_nextButtonPx, input.X, input.Y))
        {
            _ = _mediaService.NextAsync();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_volumeMuteBtnPx, input.X, input.Y) && _audioService is not null)
        {
            _audioService.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_volumeTrackHitPx, input.X, input.Y) && _audioService is not null)
        {
            _isDraggingVolume = true;
            float ratio = Math.Clamp((input.X - _volumeTrackHitPx.X) / Math.Max(1f, _volumeTrackHitPx.Width), 0f, 1f);
            _audioService.SetVolume(ratio);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_timeToggleBtnPx, input.X, input.Y))
        {
            _showRemainingTime = !_showRemainingTime;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_progressBarHitPx, input.X, input.Y) && _renderedDuration > TimeSpan.Zero)
        {
            _isDraggingSeek = true;
            float ratio = Math.Clamp((input.X - _progressBarHitPx.X) / Math.Max(1f, _progressBarHitPx.Width), 0f, 1f);
            TimeSpan target = TimeSpan.FromSeconds(_renderedDuration.TotalSeconds * ratio);
            lock (_gate)
            {
                _lastSyncPosition = target;
                _lastSyncUtc = DateTimeOffset.UtcNow;
            }

            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_outputCycleBtnPx, input.X, input.Y) && _audioService is not null)
        {
            IReadOnlyList<AudioDeviceInfo> devices = _audioService.Current.OutputDevices;
            if (devices.Count > 1)
            {
                int currentIdx = 0;
                for (int i = 0; i < devices.Count; i++)
                {
                    if (string.Equals(devices[i].Id, _audioService.Current.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIdx = i;
                        break;
                    }
                }

                AudioDeviceInfo next = devices[(currentIdx + 1) % devices.Count];
                _ = _audioService.SetDefaultOutputDevice(next.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (_audioEffectsService is not null)
        {
            for (int i = 0; i < _presetChips.Count; i++)
            {
                if (Contains(_presetChips[i].Bounds, input.X, input.Y))
                {
                    _audioEffectsService.SetPreset(_presetChips[i].Preset);
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }
        }

        return default;
    }

    private string? HitTestHoverKey(float x, float y)
    {
        if (Contains(_lyricsToggleBtnPx, x, y)) return "lyrics";
        if (Contains(_prevButtonPx, x, y)) return "prev";
        if (Contains(_playPauseButtonPx, x, y)) return "play";
        if (Contains(_nextButtonPx, x, y)) return "next";
        if (Contains(_volumeMuteBtnPx, x, y)) return "mute";
        if (Contains(_volumeTrackHitPx, x, y)) return "volume";
        if (Contains(_timeToggleBtnPx, x, y)) return "timetoggle";
        if (Contains(_progressBarHitPx, x, y)) return "seek";
        if (Contains(_outputCycleBtnPx, x, y)) return "output";

        for (int i = 0; i < _presetChips.Count; i++)
        {
            if (Contains(_presetChips[i].Bounds, x, y))
            {
                string lbl = _presetChips[i].Preset switch
                {
                    AudioEffectPreset.Flat => "Flat",
                    AudioEffectPreset.BassBoost => "Bass",
                    AudioEffectPreset.VocalClarity => "Vocal",
                    AudioEffectPreset.Balanced => "Bal",
                    _ => _presetChips[i].Preset.ToString(),
                };
                return string.Concat("fx:", lbl);
            }
        }

        return null;
    }

    private void ResetHitBoxes()
    {
        _progressBarHitPx = RectF.Empty;
        _volumeMuteBtnPx = RectF.Empty;
        _volumeTrackHitPx = RectF.Empty;
        _timeToggleBtnPx = RectF.Empty;
        _prevButtonPx = RectF.Empty;
        _playPauseButtonPx = RectF.Empty;
        _nextButtonPx = RectF.Empty;
        _lyricsToggleBtnPx = RectF.Empty;
        _micMuteBtnPx = RectF.Empty;
        _outputCycleBtnPx = RectF.Empty;
        _presetChips.Clear();
    }

    private bool ShouldShowLyricsPane() => _enableLyrics && _lyricsPaneExpanded;

    private bool HasFooterControls() =>
        _audioEffectsService is not null || (_audioService is not null && _audioService.Current.OutputDevices.Count > 0);

    private bool IsCallActive() =>
        _showCallTimer && (_privacyService?.Current.IsMicrophoneInUse == true);

    private void TriggerLyricsFetchIfNeeded(MediaSnapshot snapshot)
    {
        if (!_enableLyrics || _lyricsService is null || !snapshot.HasSession || string.IsNullOrWhiteSpace(snapshot.Title))
        {
            return;
        }

        string key = snapshot.TrackCacheKey ?? $"{snapshot.Title}|{snapshot.Artist}";
        CancellationTokenSource? oldCts;
        CancellationTokenSource newCts;
        lock (_gate)
        {
            if (_disposed || !_isOpen || string.Equals(_requestedLyricsKey, key, StringComparison.Ordinal))
            {
                return;
            }

            _requestedLyricsKey = key;
            _lyrics = new LyricsSnapshot(key, IsLoading: true, IsSynced: false, [], null, null);
            oldCts = _lyricsCts;
            newCts = new CancellationTokenSource();
            _lyricsCts = newCts;
        }

        if (oldCts is not null)
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        _ = FetchLyricsAsync(key, snapshot.Title, snapshot.Artist, snapshot.Duration, newCts.Token);
    }

    private async Task FetchLyricsAsync(string trackKey, string title, string artist, TimeSpan duration, CancellationToken ct)
    {
        LyricsSnapshot result;
        try
        {
            result = await _lyricsService!.GetLyricsAsync(trackKey, title, artist, duration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool shouldInvalidate;
        lock (_gate)
        {
            if (_disposed || !_isOpen || !string.Equals(_requestedLyricsKey, trackKey, StringComparison.Ordinal))
            {
                return;
            }

            _lyrics = result;
            shouldInvalidate = true;
        }

        if (shouldInvalidate)
        {
            _requestPopoverInvalidate();
        }
    }

    private void OnMediaChanged(object? sender, MediaSnapshot snapshot)
    {
        bool trackChanged;
        bool sessionToggled;
        lock (_gate)
        {
            if (_disposed || !_isOpen)
            {
                return;
            }

            bool wasEmpty = string.IsNullOrEmpty(_lastTrackKey);
            bool nowEmpty = !snapshot.HasSession;
            sessionToggled = wasEmpty != nowEmpty;
            trackChanged = !string.Equals(_lastTrackKey, snapshot.TrackCacheKey, StringComparison.Ordinal);
            SyncLocked(snapshot);
            UpdateTickTimerLocked();
        }

        if (sessionToggled)
        {
            _onRequestRelayout?.Invoke();
        }

        if (trackChanged)
        {
            TriggerLyricsFetchIfNeeded(snapshot);
        }
    }

    private void SyncLocked(MediaSnapshot snapshot)
    {
        MediaPlaybackState prevState = _lastState;
        _lastTrackKey = snapshot.TrackCacheKey;
        _lastState = snapshot.PlaybackState;
        _lastSyncPosition = snapshot.Position < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Position;
        _lastSyncUtc = DateTimeOffset.UtcNow;

        if (prevState == MediaPlaybackState.Playing && _lastState != MediaPlaybackState.Playing && _enableVisualizer)
        {
            _isDecaying = true;
        }
        else if (_lastState == MediaPlaybackState.Playing)
        {
            _isDecaying = false;
        }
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

    private void StepVisualizerLocked(float dtSeconds)
    {
        bool isPlaying = _lastState == MediaPlaybackState.Playing;
        if (isPlaying && _enableVisualizer)
        {
            bool hasRealBands = _spectrumProvider is not null
                && _spectrumProvider.IsAvailable
                && _spectrumProvider.Backend != EngineBackendKind.ManagedStub
                && _spectrumProvider.TryReadBands(_spectrumScratch, out _);

            _visPhase += dtSeconds * 4.4d;
            float smoothing = Math.Clamp(dtSeconds * 12f, 0.15f, 0.65f);

            for (int i = 0; i < VisualizerBarCount; i++)
            {
                float target;
                if (hasRealBands)
                {
                    target = Math.Clamp(_spectrumScratch[i], RestingBarLevel, 1f);
                }
                else
                {
                    double x = i * 0.42d;
                    double env = 0.45d + (0.55d * Math.Sin(((double)i / Math.Max(1, VisualizerBarCount - 1)) * Math.PI));
                    double wave = 0.50d
                        + (0.28d * Math.Sin((_visPhase * 1.15d) + x))
                        + (0.18d * Math.Sin((_visPhase * 2.05d) - (x * 1.6d)))
                        + (0.12d * Math.Cos((_visPhase * 3.10d) + (x * 2.3d)));
                    target = (float)Math.Clamp(RestingBarLevel + (wave * env * 0.90d), RestingBarLevel, 1f);
                }

                _visLevels[i] += (target - _visLevels[i]) * smoothing;
            }

            _isDecaying = false;
        }
        else
        {
            bool anyAboveFloor = false;
            float decay = MathF.Pow(0.08f, Math.Clamp(dtSeconds, 0.01f, 0.2f));
            for (int i = 0; i < VisualizerBarCount; i++)
            {
                float next = RestingBarLevel + ((_visLevels[i] - RestingBarLevel) * decay);
                if (next <= RestingBarLevel + 0.012f)
                {
                    _visLevels[i] = RestingBarLevel;
                }
                else
                {
                    _visLevels[i] = next;
                    anyAboveFloor = true;
                }
            }

            _isDecaying = anyAboveFloor;
        }
    }

    private void UpdateTickTimerLocked()
    {
        int desiredMs = 0;
        if (!_disposed && _isOpen)
        {
            bool fastPlaying = _enableVisualizer && _lastState == MediaPlaybackState.Playing;
            if (fastPlaying || _isDecaying)
            {
                desiredMs = FastTickMs;
            }
            else if (_lastState == MediaPlaybackState.Playing || IsCallActive())
            {
                desiredMs = SlowTickMs;
            }
        }

        if (desiredMs == _activeTickIntervalMs)
        {
            return;
        }

        _activeTickIntervalMs = desiredMs;
        if (desiredMs > 0)
        {
            _lastAnimUtc = DateTimeOffset.UtcNow;
            _tickTimer ??= new Timer(OnTick, null, Timeout.Infinite, Timeout.Infinite);
            _ = _tickTimer.Change(desiredMs, desiredMs);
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
            if (_disposed || !_isOpen)
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            float dt = Math.Clamp((float)(now - _lastAnimUtc).TotalSeconds, 0.016f, 0.15f);
            _lastAnimUtc = now;

            if (_activeTickIntervalMs == FastTickMs)
            {
                StepVisualizerLocked(dt);
                UpdateTickTimerLocked();
            }

            shouldInvalidate = _activeTickIntervalMs > 0 || _isDecaying;
        }

        if (shouldInvalidate)
        {
            _requestPopoverInvalidate();
        }
    }

    private static string FormatSourceAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return string.Empty;
        }

        string lower = appId.ToLowerInvariant();
        if (lower.Contains("spotify", StringComparison.Ordinal)) return "Spotify";
        if (lower.Contains("chrome", StringComparison.Ordinal)) return "Chrome";
        if (lower.Contains("msedge", StringComparison.Ordinal) || lower.Contains("edge", StringComparison.Ordinal)) return "Edge";
        if (lower.Contains("firefox", StringComparison.Ordinal)) return "Firefox";
        if (lower.Contains("brave", StringComparison.Ordinal)) return "Brave";
        if (lower.Contains("vlc", StringComparison.Ordinal)) return "VLC";
        if (lower.Contains("zunemusic", StringComparison.Ordinal) || lower.Contains("mediaplayer", StringComparison.Ordinal)) return "Media";
        if (lower.Contains("applemusic", StringComparison.Ordinal) || lower.Contains("itunes", StringComparison.Ordinal)) return "Music";
        if (lower.Contains("youtube", StringComparison.Ordinal)) return "YouTube";

        string trimmed = appId.Trim();
        int bang = trimmed.IndexOf('!');
        if (bang > 0)
        {
            trimmed = trimmed[..bang];
        }

        int dot = trimmed.LastIndexOf('.');
        if (dot >= 0 && dot < trimmed.Length - 1)
        {
            string tail = trimmed[(dot + 1)..];
            if (string.Equals(tail, "exe", StringComparison.OrdinalIgnoreCase) && dot > 0)
            {
                int prev = trimmed.LastIndexOf('.', dot - 1);
                trimmed = prev >= 0 ? trimmed[(prev + 1)..dot] : trimmed[..dot];
            }
            else
            {
                trimmed = tail;
            }
        }

        return trimmed.Length > 10 ? trimmed[..10] : trimmed;
    }

    private static string ShortenDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return "Output";
        }

        string name = deviceName.Trim();
        int paren = name.IndexOf('(');
        if (paren > 1)
        {
            name = name[..paren].Trim();
        }

        return name.Length > 14 ? string.Concat(name.AsSpan(0, 12), "…") : name;
    }

    private static void DrawSourceBadge(IRenderContext context, RectF artRect, string sourceName, ThemeTokens tokens, string accentHex)
    {
        float dpi = context.DpiScale;
        float badgeFont = Math.Max(7.8f, tokens.BaseFontSizeDip - 3.6f);
        float textW = context.MeasureTextWidth(sourceName, badgeFont, 700, false);
        float badgeH = 17f * dpi;
        float badgeW = Math.Min(artRect.Width - (8f * dpi), textW + (16f * dpi));
        RectF badge = new(
            artRect.Right - badgeW - (4f * dpi),
            artRect.Bottom - badgeH - (4f * dpi),
            badgeW,
            badgeH);

        context.DrawRoundedRect(badge, badgeH * 0.5f, "#0B0D13", 0.82f);
        context.DrawRoundedRectStroke(badge, badgeH * 0.5f, Math.Max(1f, dpi), tokens.BorderColorHex, 0.28f);
        context.DrawCircle(badge.X + (6.5f * dpi), badge.Y + (badgeH * 0.5f), 2.2f * dpi, accentHex, 0.96f);
        string clipped = ClipText(context, sourceName, badgeW - (13f * dpi), badgeFont, 700, false);
        context.DrawText(clipped, badge.X + (11.5f * dpi), badge.Y + (badgeH * 0.5f), "#F4F6FB", 0.96f, badgeFont, 700, false);
    }

    private static void DrawSpeakerGlyph(IRenderContext context, RectF box, bool isMuted, float volume, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = box.X + (box.Width * 0.5f);
        float cy = box.Y + (box.Height * 0.5f);

        Span<float> cone =
        [
            cx - (5.5f * dpi), cy - (2.2f * dpi),
            cx - (3f * dpi), cy - (2.2f * dpi),
            cx + (0.6f * dpi), cy - (5f * dpi),
            cx + (0.6f * dpi), cy + (5f * dpi),
            cx - (3f * dpi), cy + (2.2f * dpi),
            cx - (5.5f * dpi), cy + (2.2f * dpi),
        ];
        context.DrawPolygon(cone, colorHex, 0.92f, fill: true);

        float stroke = Math.Max(1.2f, 1.3f * dpi);
        if (isMuted || volume <= 0.005f)
        {
            context.DrawLine(cx + (2.6f * dpi), cy - (2.4f * dpi), cx + (6.2f * dpi), cy + (2.4f * dpi), stroke, "#EF4444", 0.95f);
            context.DrawLine(cx + (6.2f * dpi), cy - (2.4f * dpi), cx + (2.6f * dpi), cy + (2.4f * dpi), stroke, "#EF4444", 0.95f);
        }
        else
        {
            context.DrawLine(cx + (3.2f * dpi), cy - (2.2f * dpi), cx + (3.2f * dpi), cy + (2.2f * dpi), stroke, colorHex, 0.85f);
            if (volume > 0.45f)
            {
                context.DrawLine(cx + (5.6f * dpi), cy - (3.8f * dpi), cx + (5.6f * dpi), cy + (3.8f * dpi), stroke, colorHex, 0.65f);
            }
        }
    }

    private static void DrawCenteredText(IRenderContext context, RectF box, string text, string hex, float opacity, float fontDip, int weight)
    {
        float w = context.MeasureTextWidth(text, fontDip, weight, false);
        context.DrawText(text, box.X + ((box.Width - w) * 0.5f), box.Y + (box.Height * 0.5f), hex, opacity, fontDip, weight, false);
    }

    private static void DrawPlaceholderArt(IRenderContext context, RectF rect, float radiusPx, ThemeTokens tokens, string accentHex)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, radiusPx, tokens.BorderColorHex, 0.14f);
        context.DrawRoundedRectStroke(rect, radiusPx, Math.Max(1f, dpi), tokens.BorderColorHex, 0.22f);

        float cx = rect.X + (rect.Width * 0.5f);
        float cy = rect.Y + (rect.Height * 0.5f);
        float stroke = Math.Max(1.6f, 2f * dpi);
        context.DrawCircle(cx - (5f * dpi), cy + (7f * dpi), 5.2f * dpi, accentHex, 0.88f);
        context.DrawLine(cx - (0.5f * dpi), cy + (6f * dpi), cx - (0.5f * dpi), cy - (11f * dpi), stroke, accentHex, 0.88f);
        context.DrawLine(cx - (0.5f * dpi), cy - (11f * dpi), cx + (10f * dpi), cy - (7f * dpi), stroke, accentHex, 0.88f);
    }

    private static void DrawPreviousGlyph(IRenderContext context, RectF btn, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);
        float halfH = 5f * dpi;

        context.DrawLine(cx - (4.8f * dpi), cy - halfH, cx - (4.8f * dpi), cy + halfH, Math.Max(1.6f, 1.9f * dpi), colorHex, 0.94f);
        Span<float> tri =
        [
            cx - (3f * dpi), cy,
            cx + (4.8f * dpi), cy - halfH,
            cx + (4.8f * dpi), cy + halfH,
        ];
        context.DrawPolygon(tri, colorHex, 0.94f, fill: true);
    }

    private static void DrawNextGlyph(IRenderContext context, RectF btn, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);
        float halfH = 5f * dpi;

        Span<float> tri =
        [
            cx - (4.8f * dpi), cy - halfH,
            cx + (3f * dpi), cy,
            cx - (4.8f * dpi), cy + halfH,
        ];
        context.DrawPolygon(tri, colorHex, 0.94f, fill: true);
        context.DrawLine(cx + (4.8f * dpi), cy - halfH, cx + (4.8f * dpi), cy + halfH, Math.Max(1.6f, 1.9f * dpi), colorHex, 0.94f);
    }

    private static void DrawPlayPauseGlyph(IRenderContext context, RectF btn, bool isPlaying, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);

        if (isPlaying)
        {
            float barW = 3.2f * dpi;
            float barH = 12f * dpi;
            float gap = 3.6f * dpi;
            context.DrawRoundedRect(new RectF(cx - (gap * 0.5f) - barW, cy - (barH * 0.5f), barW, barH), 1.2f * dpi, colorHex, 0.98f);
            context.DrawRoundedRect(new RectF(cx + (gap * 0.5f), cy - (barH * 0.5f), barW, barH), 1.2f * dpi, colorHex, 0.98f);
        }
        else
        {
            float ox = cx + (1.4f * dpi);
            Span<float> tri =
            [
                ox - (5.2f * dpi), cy - (6.4f * dpi),
                ox + (6.4f * dpi), cy,
                ox - (5.2f * dpi), cy + (6.4f * dpi),
            ];
            context.DrawPolygon(tri, colorHex, 0.98f, fill: true);
        }
    }

    private static bool IsColorBright(string hex)
    {
        string clean = hex.TrimStart('#');
        if (clean.Length == 6
            && byte.TryParse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
            && byte.TryParse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
            && byte.TryParse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            double luma = (0.299d * r) + (0.587d * g) + (0.114d * b);
            return luma > 168d;
        }

        return false;
    }

    private static (string Line1, string? Line2) WrapTwoLines(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx)
        {
            return (text, null);
        }

        int splitIdx = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ')
            {
                string candidate = text[..i];
                if (context.MeasureTextWidth(candidate, fontSizeDip, weight, false) <= maxWidthPx)
                {
                    splitIdx = i;
                }
                else
                {
                    break;
                }
            }
        }

        if (splitIdx <= 0)
        {
            return (ClipText(context, text, maxWidthPx, fontSizeDip, weight, false), null);
        }

        string first = text[..splitIdx].TrimEnd();
        string rest = text[(splitIdx + 1)..].TrimStart();
        if (rest.Length == 0)
        {
            return (first, null);
        }

        return (first, ClipText(context, rest, maxWidthPx, fontSizeDip, weight, false));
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
        int len = Math.Min(text.Length - 1, 96);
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
        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isOpen = false;
            _activeTickIntervalMs = 0;
            _mediaService.Changed -= OnMediaChanged;
            timerToDispose = _tickTimer;
            _tickTimer = null;
            ctsToCancel = _lyricsCts;
            _lyricsCts = null;
        }

        timerToDispose?.Dispose();
        if (ctsToCancel is not null)
        {
            ctsToCancel.Cancel();
            ctsToCancel.Dispose();
        }
    }
}
