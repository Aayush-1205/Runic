using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.MediaModule;

/// <summary>
/// Upgraded Now Playing popover with larger poster art &amp; cover glow, optional active call timer
/// with quick mic mute toggle, seek bar, transport controls, visualizer baseline (zero polling for stub),
/// audio effect preset chips, output device quick switcher, and lazy LRCLIB synced lyrics.
/// Runs a 1s client-side progress tick strictly while open AND actively playing or on a call (0 FPS when paused/closed).
/// </summary>
public sealed class NowPlayingPopoverContent : IPopoverContent, IDisposable
{
    private const float PreferredWidthDip = 336f;
    private const float ArtSizeDip = 78f;
    private const float ArtGapDip = 12f;
    private const float CallBannerHeightDip = 26f;
    private const float ProgressRowHeightDip = 26f;
    private const float ControlsRowHeightDip = 36f;
    private const float VisualizerHeightDip = 22f;
    private const float EffectsRowHeightDip = 26f;
    private const float LyricsHeightDip = 58f;
    private const float OutputRowHeightDip = 22f;

    private readonly IMediaService _mediaService;
    private readonly Func<string, byte[]?> _getCachedArtBytes;
    private readonly Func<string, string?>? _getCachedCoverAccent;
    private readonly Action _requestPopoverInvalidate;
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
    private readonly bool _showCallTimer;
    private readonly Lock _gate = new();

    private Timer? _tickTimer;
    private CancellationTokenSource? _lyricsCts;
    private LyricsSnapshot _lyrics = LyricsSnapshot.Empty;
    private string? _requestedLyricsKey;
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
    private RectF _micMuteBtnPx = RectF.Empty;
    private RectF _outputCycleBtnPx = RectF.Empty;
    private readonly List<(RectF Bounds, AudioEffectPreset Preset)> _presetChips = [];
    private TimeSpan _renderedDuration = TimeSpan.Zero;

    public string Id => MediaPillModule.PopoverOwnerKey;

    public NowPlayingPopoverContent(
        IMediaService mediaService,
        Func<string, byte[]?> getCachedArtBytes,
        Func<string, string?>? getCachedCoverAccent,
        Action requestPopoverInvalidate,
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
        bool showCallTimer = true)
    {
        ArgumentNullException.ThrowIfNull(mediaService);
        ArgumentNullException.ThrowIfNull(getCachedArtBytes);
        ArgumentNullException.ThrowIfNull(requestPopoverInvalidate);

        _mediaService = mediaService;
        _getCachedArtBytes = getCachedArtBytes;
        _getCachedCoverAccent = getCachedCoverAccent;
        _requestPopoverInvalidate = requestPopoverInvalidate;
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
        _showCallTimer = showCallTimer;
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
        float height = 0f;

        if (hasCall)
        {
            height += CallBannerHeightDip + 8f;
        }

        if (!snap.HasSession)
        {
            return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, Math.Max(64f, height + 40f)));
        }

        height += ArtSizeDip + 12f + ProgressRowHeightDip + 8f + ControlsRowHeightDip;
        if (_enableVisualizer && _spectrumProvider is not null)
        {
            height += 8f + VisualizerHeightDip;
        }

        if (_audioEffectsService is not null)
        {
            height += 8f + EffectsRowHeightDip;
        }

        if (_audioService is not null && _audioService.Current.OutputDevices.Count > 1)
        {
            height += 6f + OutputRowHeightDip;
        }

        if (_enableLyrics && _lyricsService is not null)
        {
            height += 8f + LyricsHeightDip;
        }

        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _presetChips.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        MediaSnapshot snapshot = _mediaService.Current;
        float fontDip = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        string artKey = snapshot.TrackCacheKey ?? string.Empty;
        string? coverAccent = _enableCoverGlow && _getCachedCoverAccent is not null && artKey.Length > 0
            ? _getCachedCoverAccent(artKey)
            : null;
        string accentHex = !string.IsNullOrWhiteSpace(coverAccent) ? coverAccent : tokens.AccentHex;

        // Optional Call Timer banner when microphone is actively in use
        if (IsCallActive())
        {
            DrawCallBanner(context, contentBoundsPx, y, tokens, fontDip);
            y += (CallBannerHeightDip + 8f) * dpi;
        }
        else
        {
            _micMuteBtnPx = RectF.Empty;
        }

        TimeSpan effectivePosition;
        LyricsSnapshot lyrics;
        lock (_gate)
        {
            effectivePosition = ComputeEffectivePositionLocked(snapshot);
            _renderedDuration = snapshot.Duration;
            lyrics = _lyrics;
        }

        if (!snapshot.HasSession)
        {
            _progressBarHitPx = RectF.Empty;
            _prevButtonPx = RectF.Empty;
            _playPauseButtonPx = RectF.Empty;
            _nextButtonPx = RectF.Empty;
            _outputCycleBtnPx = RectF.Empty;

            float emptyMidY = y + Math.Max(16f * dpi, (contentBoundsPx.Bottom - y) * 0.5f);
            string emptyMsg = "No active media session";
            float emptyW = context.MeasureTextWidth(emptyMsg, fontDip, tokens.FontWeight, false);
            context.DrawText(emptyMsg, contentBoundsPx.X + ((contentBoundsPx.Width - emptyW) * 0.5f), emptyMidY, tokens.TextSecondaryHex, 0.85f, fontDip, tokens.FontWeight, false);
            return;
        }

        // Top row: larger 78 DIP poster art + title / artist / album
        float artPx = ArtSizeDip * dpi;
        RectF artRect = new(contentBoundsPx.X, y, artPx, artPx);
        float artRadiusPx = 10f * dpi;
        byte[]? artBytes = artKey.Length > 0 ? _getCachedArtBytes(artKey) : null;

        if (_enableCoverGlow && !string.IsNullOrWhiteSpace(coverAccent))
        {
            RectF glow = new(artRect.X - (3f * dpi), artRect.Y - (3f * dpi), artRect.Width + (6f * dpi), artRect.Height + (6f * dpi));
            context.DrawRoundedRect(glow, artRadiusPx + (3f * dpi), accentHex, 0.20f);
        }

        if (artBytes is { Length: > 0 })
        {
            context.DrawImageRounded(artKey, artBytes, artRect, artRadiusPx, 1f);
            context.DrawRoundedRectStroke(artRect, artRadiusPx, Math.Max(1f, dpi), accentHex, _enableCoverGlow ? 0.42f : 0.16f);
        }
        else
        {
            DrawPlaceholderArt(context, artRect, artRadiusPx, tokens, accentHex);
        }

        float textX = artRect.Right + (ArtGapDip * dpi);
        float textMaxW = Math.Max(40f * dpi, contentBoundsPx.Right - textX);
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Untitled" : snapshot.Title;
        context.DrawText(ClipText(context, title, textMaxW, fontDip + 1f, 600, false), textX, artRect.Y + (20f * dpi), tokens.TextPrimaryHex, 1f, fontDip + 1f, 600, false);

        if (!string.IsNullOrWhiteSpace(snapshot.Artist))
        {
            context.DrawText(ClipText(context, snapshot.Artist, textMaxW, fontDip - 0.5f, tokens.FontWeight, false), textX, artRect.Y + (42f * dpi), tokens.TextSecondaryHex, 0.92f, fontDip - 0.5f, tokens.FontWeight, false);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.AlbumTitle))
        {
            context.DrawText(ClipText(context, snapshot.AlbumTitle, textMaxW, Math.Max(10f, fontDip - 1.5f), 400, false), textX, artRect.Y + (61f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(10f, fontDip - 1.5f), 400, false);
        }

        y = artRect.Bottom + (12f * dpi);

        // Progress bar + tabular time labels
        float trackH = Math.Max(4f, 5f * dpi);
        RectF trackRect = new(contentBoundsPx.X, y + (2f * dpi), contentBoundsPx.Width, trackH);
        _progressBarHitPx = new RectF(trackRect.X, trackRect.Y - (8f * dpi), trackRect.Width, trackRect.Height + (16f * dpi));
        context.DrawRoundedRect(trackRect, trackH * 0.5f, tokens.BorderColorHex, 0.18f);

        float progressRatio = snapshot.Duration > TimeSpan.Zero
            ? Math.Clamp((float)(effectivePosition.TotalSeconds / snapshot.Duration.TotalSeconds), 0f, 1f)
            : 0f;
        if (progressRatio > 0.004f)
        {
            context.DrawRoundedRect(new RectF(trackRect.X, trackRect.Y, trackRect.Width * progressRatio, trackH), trackH * 0.5f, accentHex, 0.95f);
        }

        if (snapshot.Duration > TimeSpan.Zero)
        {
            context.DrawCircle(trackRect.X + (trackRect.Width * progressRatio), trackRect.Y + (trackH * 0.5f), 4.5f * dpi, tokens.TextPrimaryHex, 0.95f);
        }

        float timeY = trackRect.Bottom + (11f * dpi);
        float timeFontDip = Math.Max(10f, fontDip - 1.5f);
        context.DrawText(FormatTimeSpan(effectivePosition), contentBoundsPx.X, timeY, tokens.TextSecondaryHex, 0.84f, timeFontDip, 500, true);
        if (snapshot.Duration > TimeSpan.Zero)
        {
            string durText = FormatTimeSpan(snapshot.Duration);
            float durW = context.MeasureTextWidth(durText, timeFontDip, 500, true);
            context.DrawText(durText, contentBoundsPx.Right - durW, timeY, tokens.TextSecondaryHex, 0.84f, timeFontDip, 500, true);
        }

        y += (ProgressRowHeightDip + 8f) * dpi;

        // Transport controls
        float controlsMidY = y + (ControlsRowHeightDip * 0.5f * dpi);
        float centerX = contentBoundsPx.X + (contentBoundsPx.Width * 0.5f);
        float playBtnSize = 34f * dpi;
        float sideBtnSize = 30f * dpi;
        float btnGap = 18f * dpi;

        _playPauseButtonPx = new RectF(centerX - (playBtnSize * 0.5f), controlsMidY - (playBtnSize * 0.5f), playBtnSize, playBtnSize);
        _prevButtonPx = new RectF(_playPauseButtonPx.X - btnGap - sideBtnSize, controlsMidY - (sideBtnSize * 0.5f), sideBtnSize, sideBtnSize);
        _nextButtonPx = new RectF(_playPauseButtonPx.Right + btnGap, controlsMidY - (sideBtnSize * 0.5f), sideBtnSize, sideBtnSize);

        context.DrawRoundedRect(_prevButtonPx, sideBtnSize * 0.5f, tokens.BorderColorHex, 0.10f);
        context.DrawRoundedRect(_playPauseButtonPx, playBtnSize * 0.5f, accentHex, 0.24f);
        context.DrawRoundedRectStroke(_playPauseButtonPx, playBtnSize * 0.5f, Math.Max(1f, dpi), accentHex, 0.55f);
        context.DrawRoundedRect(_nextButtonPx, sideBtnSize * 0.5f, tokens.BorderColorHex, 0.10f);

        DrawPreviousGlyph(context, _prevButtonPx, tokens.TextPrimaryHex);
        DrawPlayPauseGlyph(context, _playPauseButtonPx, snapshot.PlaybackState == MediaPlaybackState.Playing, tokens.TextPrimaryHex);
        DrawNextGlyph(context, _nextButtonPx, tokens.TextPrimaryHex);

        y += (ControlsRowHeightDip + 8f) * dpi;

        // Optional Visualizer baseline row (zero polling for ManagedStub)
        if (_enableVisualizer && _spectrumProvider is not null)
        {
            DrawVisualizerRow(context, contentBoundsPx, y, accentHex, fontDip);
            y += (VisualizerHeightDip + 8f) * dpi;
        }

        // Optional Audio Effect Preset chips
        if (_audioEffectsService is not null)
        {
            DrawEffectsRow(context, contentBoundsPx, y, accentHex, fontDip);
            y += (EffectsRowHeightDip + 6f) * dpi;
        }

        // Output device quick switcher
        if (_audioService is not null && _audioService.Current.OutputDevices.Count > 1)
        {
            DrawOutputSwitcherRow(context, contentBoundsPx, y, accentHex, fontDip);
            y += (OutputRowHeightDip + 8f) * dpi;
        }
        else
        {
            _outputCycleBtnPx = RectF.Empty;
        }

        // Optional Synced Lyrics section (lazy LRCLIB)
        if (_enableLyrics && _lyricsService is not null)
        {
            DrawLyricsSection(context, contentBoundsPx, y, lyrics, effectivePosition, accentHex, fontDip);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_micMuteBtnPx, input.X, input.Y))
        {
            _micService?.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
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

        for (int i = 0; i < _presetChips.Count; i++)
        {
            if (Contains(_presetChips[i].Bounds, input.X, input.Y))
            {
                _audioEffectsService?.SetPreset(_presetChips[i].Preset);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (Contains(_outputCycleBtnPx, input.X, input.Y) && _audioService is not null)
        {
            IReadOnlyList<AudioDeviceInfo> devices = _audioService.Current.OutputDevices;
            if (devices.Count > 1)
            {
                int currentIndex = 0;
                for (int i = 0; i < devices.Count; i++)
                {
                    if (devices[i].IsDefault)
                    {
                        currentIndex = i;
                        break;
                    }
                }

                int nextIndex = (currentIndex + 1) % devices.Count;
                _ = _audioService.SetDefaultOutputDevice(devices[nextIndex].Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private void DrawCallBanner(IRenderContext context, RectF bounds, float y, ThemeTokens tokens, float fontDip)
    {
        float dpi = context.DpiScale;
        float h = CallBannerHeightDip * dpi;
        RectF banner = new(bounds.X, y, bounds.Width, h);
        context.DrawRoundedRect(banner, 6f * dpi, tokens.AlertWarningHex, 0.14f);
        float midY = banner.Y + (h * 0.5f);

        DateTimeOffset started = _getCallStartedUtc?.Invoke() ?? DateTimeOffset.UtcNow;
        TimeSpan elapsed = DateTimeOffset.UtcNow - started;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        string timerText = string.Create(CultureInfo.InvariantCulture, $"Call · {FormatTimeSpan(elapsed)}");
        context.DrawCircle(banner.X + (9f * dpi), midY, 2.8f * dpi, tokens.AlertWarningHex, 1f);
        context.DrawText(timerText, banner.X + (17f * dpi), midY, tokens.AlertWarningHex, 0.98f, Math.Max(10f, fontDip - 1.5f), 600, true);

        if (_micService?.Current.IsAvailable == true)
        {
            bool muted = _micService.Current.IsMuted;
            float btnW = 62f * dpi;
            float btnH = 19f * dpi;
            _micMuteBtnPx = new RectF(banner.Right - btnW - (4f * dpi), midY - (btnH * 0.5f), btnW, btnH);
            context.DrawRoundedRect(_micMuteBtnPx, 5f * dpi, muted ? tokens.AlertCriticalHex : tokens.BorderColorHex, muted ? 0.30f : 0.16f);
            string label = muted ? "Unmute" : "Mute Mic";
            float lw = context.MeasureTextWidth(label, Math.Max(9.5f, fontDip - 2f), 600, false);
            context.DrawText(label, _micMuteBtnPx.X + ((btnW - lw) * 0.5f), midY, muted ? tokens.AlertCriticalHex : tokens.TextPrimaryHex, 1f, Math.Max(9.5f, fontDip - 2f), 600, false);
        }
        else
        {
            _micMuteBtnPx = RectF.Empty;
        }
    }

    private void DrawVisualizerRow(IRenderContext context, RectF bounds, float y, string accentHex, float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float h = VisualizerHeightDip * dpi;
        RectF row = new(bounds.X, y, bounds.Width, h);
        context.DrawRoundedRect(row, 6f * dpi, tokens.BorderColorHex, 0.08f);

        bool isStub = _spectrumProvider!.Backend == EngineBackendKind.ManagedStub || !_spectrumProvider.IsAvailable;
        const int barCount = 24;
        float padX = 8f * dpi;
        float usableW = row.Width - (padX * 2f) - (isStub ? 44f * dpi : 0f);
        float gap = 2.5f * dpi;
        float barW = Math.Max(2f, (usableW - ((barCount - 1) * gap)) / barCount);
        float baseBottom = row.Bottom - (4f * dpi);
        float maxBarH = row.Height - (8f * dpi);

        for (int i = 0; i < barCount; i++)
        {
            float level = isStub ? 0.14f + (0.06f * ((i % 3) == 0 ? 1f : 0f)) : 0.25f;
            float bh = Math.Max(2f * dpi, maxBarH * level);
            context.DrawRoundedRect(
                new RectF(row.X + padX + (i * (barW + gap)), baseBottom - bh, barW, bh),
                1f * dpi,
                isStub ? tokens.TextSecondaryHex : accentHex,
                isStub ? 0.32f : 0.85f);
        }

        if (isStub)
        {
            string tag = "Idle";
            float tw = context.MeasureTextWidth(tag, Math.Max(9f, fontDip - 2.5f), 500, false);
            context.DrawText(tag, row.Right - tw - (8f * dpi), row.Y + (h * 0.5f), tokens.TextSecondaryHex, 0.55f, Math.Max(9f, fontDip - 2.5f), 500, false);
        }
    }

    private void DrawEffectsRow(IRenderContext context, RectF bounds, float y, string accentHex, float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        AudioEffectsSnapshot snap = _audioEffectsService!.Current;
        IReadOnlyList<AudioEffectPreset> presets = _audioEffectsService.AvailablePresets;
        if (presets.Count == 0)
        {
            return;
        }

        float gap = 5f * dpi;
        float chipW = (bounds.Width - (gap * (presets.Count - 1))) / presets.Count;
        float chipH = EffectsRowHeightDip * dpi;
        float chipFont = Math.Max(9f, fontDip - 2.2f);

        for (int i = 0; i < presets.Count; i++)
        {
            AudioEffectPreset preset = presets[i];
            bool active = snap.ActivePreset == preset;
            RectF chip = new(bounds.X + (i * (chipW + gap)), y, chipW, chipH);
            _presetChips.Add((chip, preset));

            context.DrawRoundedRect(chip, 5f * dpi, active ? accentHex : tokens.BorderColorHex, active ? 0.22f : 0.09f);
            if (active)
            {
                context.DrawRoundedRectStroke(chip, 5f * dpi, Math.Max(1f, dpi), accentHex, 0.55f);
            }

            string label = preset switch
            {
                AudioEffectPreset.BassBoost => "Bass",
                AudioEffectPreset.VocalClarity => "Vocal",
                _ => preset.ToString(),
            };
            float tw = context.MeasureTextWidth(label, chipFont, active ? 600 : 500, false);
            context.DrawText(label, chip.X + ((chipW - tw) * 0.5f), chip.Y + (chipH * 0.5f), active ? accentHex : tokens.TextSecondaryHex, active ? 1f : 0.85f, chipFont, active ? 600 : 500, false);
        }
    }

    private void DrawOutputSwitcherRow(IRenderContext context, RectF bounds, float y, string accentHex, float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        AudioSnapshot audio = _audioService!.Current;
        float h = OutputRowHeightDip * dpi;
        _outputCycleBtnPx = new RectF(bounds.X, y, bounds.Width, h);
        context.DrawRoundedRect(_outputCycleBtnPx, 5f * dpi, tokens.BorderColorHex, 0.08f);

        float midY = y + (h * 0.5f);
        float smallFont = Math.Max(9.5f, fontDip - 2f);
        string switchLabel = "Switch";
        float sw = context.MeasureTextWidth(switchLabel, smallFont, 600, false);
        context.DrawText(switchLabel, bounds.Right - sw - (8f * dpi), midY, accentHex, 0.92f, smallFont, 600, false);

        string deviceName = string.IsNullOrWhiteSpace(audio.ActiveDeviceName) ? "Default Output" : audio.ActiveDeviceName;
        string clipped = ClipText(context, $"Out: {deviceName}", bounds.Width - sw - (24f * dpi), smallFont, 500, false);
        context.DrawText(clipped, bounds.X + (8f * dpi), midY, tokens.TextSecondaryHex, 0.88f, smallFont, 500, false);
    }

    private static void DrawLyricsSection(
        IRenderContext context,
        RectF bounds,
        float y,
        LyricsSnapshot lyrics,
        TimeSpan effectivePos,
        string accentHex,
        float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float h = LyricsHeightDip * dpi;
        RectF box = new(bounds.X, y, bounds.Width, h);
        context.DrawRoundedRect(box, 6f * dpi, tokens.BorderColorHex, 0.07f);

        float smallFont = Math.Max(9.5f, fontDip - 2f);
        if (lyrics.IsLoading)
        {
            DrawCenteredText(context, box, "Loading lyrics...", tokens.TextSecondaryHex, 0.65f, smallFont, 400);
            return;
        }

        if (lyrics.IsSynced && lyrics.Lines.Count > 0)
        {
            int activeIdx = 0;
            for (int i = 0; i < lyrics.Lines.Count; i++)
            {
                if (lyrics.Lines[i].Timestamp <= effectivePos)
                {
                    activeIdx = i;
                }
                else
                {
                    break;
                }
            }

            string prevLine = activeIdx > 0 ? lyrics.Lines[activeIdx - 1].Text : string.Empty;
            string curLine = lyrics.Lines[activeIdx].Text;
            string nextLine = activeIdx + 1 < lyrics.Lines.Count ? lyrics.Lines[activeIdx + 1].Text : string.Empty;
            float maxW = box.Width - (16f * dpi);

            if (!string.IsNullOrEmpty(prevLine))
            {
                context.DrawText(ClipText(context, prevLine, maxW, smallFont, 400, false), box.X + (8f * dpi), box.Y + (12f * dpi), tokens.TextSecondaryHex, 0.50f, smallFont, 400, false);
            }

            context.DrawText(ClipText(context, curLine, maxW, smallFont + 0.5f, 600, false), box.X + (8f * dpi), box.Y + (29f * dpi), accentHex, 0.98f, smallFont + 0.5f, 600, false);

            if (!string.IsNullOrEmpty(nextLine))
            {
                context.DrawText(ClipText(context, nextLine, maxW, smallFont, 400, false), box.X + (8f * dpi), box.Y + (46f * dpi), tokens.TextSecondaryHex, 0.55f, smallFont, 400, false);
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(lyrics.PlainText))
        {
            string[] plainLines = lyrics.PlainText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            float maxW = box.Width - (16f * dpi);
            for (int i = 0; i < Math.Min(3, plainLines.Length); i++)
            {
                context.DrawText(
                    ClipText(context, plainLines[i], maxW, smallFont, i == 0 ? 500 : 400, false),
                    box.X + (8f * dpi),
                    box.Y + ((12f + (i * 17f)) * dpi),
                    tokens.TextSecondaryHex,
                    i == 0 ? 0.90f : 0.60f,
                    smallFont,
                    i == 0 ? 500 : 400,
                    false);
            }

            return;
        }

        string fallback = string.IsNullOrWhiteSpace(lyrics.ErrorMessage) ? "No lyrics found" : lyrics.ErrorMessage;
        DrawCenteredText(context, box, fallback, tokens.TextSecondaryHex, 0.58f, smallFont, 400);
    }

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

    private bool IsCallActive() =>
        _showCallTimer && (_privacyService?.Current.IsMicrophoneInUse == true);

    private void OnMediaChanged(object? sender, MediaSnapshot snapshot)
    {
        bool trackChanged;
        lock (_gate)
        {
            if (_disposed || !_isOpen)
            {
                return;
            }

            trackChanged = !string.Equals(_lastTrackKey, snapshot.TrackCacheKey, StringComparison.Ordinal);
            SyncLocked(snapshot);
            UpdateTickTimerLocked();
        }

        if (trackChanged)
        {
            TriggerLyricsFetchIfNeeded(snapshot);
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
        bool shouldTick = !_disposed && _isOpen && (_lastState == MediaPlaybackState.Playing || IsCallActive());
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
            shouldInvalidate = !_disposed && _isOpen && (_lastState == MediaPlaybackState.Playing || IsCallActive());
        }

        if (shouldInvalidate)
        {
            _requestPopoverInvalidate();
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
        float stroke = Math.Max(1.4f, 1.8f * dpi);
        context.DrawCircle(cx - (4f * dpi), cy + (6f * dpi), 4.5f * dpi, accentHex, 0.85f);
        context.DrawLine(cx, cy + (5f * dpi), cx, cy - (10f * dpi), stroke, accentHex, 0.85f);
        context.DrawLine(cx, cy - (10f * dpi), cx + (9f * dpi), cy - (6f * dpi), stroke, accentHex, 0.85f);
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
