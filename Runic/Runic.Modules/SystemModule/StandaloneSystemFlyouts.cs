using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Standalone Volume &amp; Output Device flyout kept outside the Control Center tile panel.
/// Includes mute toggle, smooth volume slider, wheel adjustment, mic mute row (Ctrl+Alt+M),
/// and audio output device switcher.
/// </summary>
public sealed class VolumeFlyoutPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 288f;

    private readonly IAudioService _audioService;
    private readonly IMicService? _micService;

    private RectF _muteBtnPx = RectF.Empty;
    private RectF _sliderTrackPx = RectF.Empty;
    private RectF _micTogglePx = RectF.Empty;
    private readonly List<(RectF Bounds, string DeviceId)> _deviceRows = [];
    private bool _draggingVolume;
    private float _lastDpi = 1f;

    public string Id => SystemStatusModule.VolumePopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public VolumeFlyoutPopoverContent(IAudioService audioService, IMicService? micService = null)
    {
        ArgumentNullException.ThrowIfNull(audioService);
        _audioService = audioService;
        _micService = micService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int devices = Math.Min(4, _audioService.Current.OutputDevices.Count);
        float height = 74f;
        if (_micService?.Current.IsAvailable == true)
        {
            height += 34f;
        }

        if (devices > 0)
        {
            height += 22f + (devices * 30f);
        }

        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _deviceRows.Clear();
        _micTogglePx = RectF.Empty;

        float dpi = context.DpiScale;
        _lastDpi = dpi;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;
        AudioSnapshot audio = _audioService.Current;

        // Header
        context.DrawText("Volume", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        string pctLabel = audio.IsMuted
            ? "Muted"
            : string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(audio.VolumeScalar * 100f)}%");
        float pctW = context.MeasureTextWidth(pctLabel, font - 0.5f, 600, true);
        context.DrawText(pctLabel, contentBoundsPx.Right - pctW, y + (10f * dpi), audio.IsMuted ? tokens.AlertWarningHex : tokens.AccentHex, 0.96f, font - 0.5f, 600, true);
        y += 28f * dpi;

        // Mute button + slider
        float btnSize = 28f * dpi;
        _muteBtnPx = new RectF(contentBoundsPx.X, y, btnSize, btnSize);
        context.DrawRoundedRect(_muteBtnPx, 8f * dpi, audio.IsMuted ? tokens.AlertWarningHex : tokens.BorderColorHex, audio.IsMuted ? 0.24f : 0.14f);
        DrawSpeakerGlyph(context, _muteBtnPx, audio.IsMuted, audio.IsMuted ? tokens.AlertWarningHex : tokens.TextPrimaryHex);

        float trackX = _muteBtnPx.Right + (10f * dpi);
        float trackW = Math.Max(60f * dpi, contentBoundsPx.Right - trackX - (2f * dpi));
        float trackH = 6f * dpi;
        float trackY = y + ((btnSize - trackH) * 0.5f);
        _sliderTrackPx = new RectF(trackX, y, trackW, btnSize);

        context.DrawRoundedRect(new RectF(trackX, trackY, trackW, trackH), trackH * 0.5f, tokens.BorderColorHex, 0.24f);
        float frac = Math.Clamp(audio.VolumeScalar, 0f, 1f);
        float fillW = Math.Max(0f, trackW * frac);
        if (fillW > 1f)
        {
            context.DrawRoundedRect(new RectF(trackX, trackY, fillW, trackH), trackH * 0.5f, audio.IsMuted ? tokens.TextSecondaryHex : tokens.AccentHex, audio.IsMuted ? 0.50f : 0.98f);
        }

        float thumbX = trackX + fillW;
        context.DrawCircle(thumbX, y + (btnSize * 0.5f), 7f * dpi, tokens.TextPrimaryHex, 1f);
        y += btnSize + (12f * dpi);

        // Microphone mute row
        MicSnapshot? mic = _micService?.Current;
        if (mic is { IsAvailable: true })
        {
            _micTogglePx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, 28f * dpi);
            context.DrawRoundedRect(_micTogglePx, 7f * dpi, mic.IsMuted ? tokens.AlertWarningHex : tokens.BorderColorHex, mic.IsMuted ? 0.18f : 0.10f);
            string micLabel = mic.IsMuted ? "Microphone muted" : "Microphone live";
            context.DrawText(micLabel, _micTogglePx.X + (10f * dpi), _micTogglePx.Y + (14f * dpi), mic.IsMuted ? tokens.AlertWarningHex : tokens.TextPrimaryHex, 0.95f, font - 1f, 500, false);

            string hotkey = string.IsNullOrWhiteSpace(mic.HotkeyGesture) ? "Ctrl+Alt+M" : mic.HotkeyGesture;
            float hkW = context.MeasureTextWidth(hotkey, Math.Max(9f, font - 2.5f), 500, true);
            context.DrawText(hotkey, _micTogglePx.Right - hkW - (10f * dpi), _micTogglePx.Y + (14f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(9f, font - 2.5f), 500, true);
            y += 34f * dpi;
        }

        // Output devices
        IReadOnlyList<AudioDeviceInfo> devices = audio.OutputDevices;
        if (devices.Count > 0)
        {
            context.DrawText("OUTPUT", contentBoundsPx.X, y + (7f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(9f, font - 2.5f), 600, false);
            y += 18f * dpi;

            int count = Math.Min(4, devices.Count);
            for (int i = 0; i < count; i++)
            {
                AudioDeviceInfo dev = devices[i];
                RectF row = new(contentBoundsPx.X, y, contentBoundsPx.Width, 26f * dpi);
                context.DrawRoundedRect(row, 6f * dpi, dev.IsDefault ? tokens.AccentHex : tokens.BorderColorHex, dev.IsDefault ? 0.20f : 0.06f);
                if (dev.IsDefault)
                {
                    context.DrawCircle(row.X + (9f * dpi), row.Y + (13f * dpi), 2.5f * dpi, tokens.AccentHex, 1f);
                }

                string name = ClipText(context, dev.Name, row.Width - (28f * dpi), font - 1.2f, dev.IsDefault ? 600 : 400);
                context.DrawText(name, row.X + (18f * dpi), row.Y + (13f * dpi), dev.IsDefault ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, dev.IsDefault ? 0.98f : 0.84f, font - 1.2f, dev.IsDefault ? 600 : 400, false);
                _deviceRows.Add((row, dev.Id));
                y += 30f * dpi;
            }
        }
    }

    public bool IsInteractiveAt(float x, float y)
    {
        if (Contains(_muteBtnPx, x, y) || Contains(_sliderTrackPx, x, y) || Contains(_micTogglePx, x, y))
        {
            return true;
        }

        for (int i = 0; i < _deviceRows.Count; i++)
        {
            if (Contains(_deviceRows[i].Bounds, x, y))
            {
                return true;
            }
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && Math.Abs(input.WheelDelta) > 0.1f)
        {
            AudioSnapshot cur = _audioService.Current;
            if (cur.IsAvailable)
            {
                float dir = input.WheelDelta > 0f ? 1f : -1f;
                _audioService.SetVolume(Math.Clamp(cur.VolumeScalar + (dir * 0.04f), 0f, 1f));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (input.Kind == PointerEventKind.Down && input.Button == 0)
        {
            if (Contains(_muteBtnPx, input.X, input.Y))
            {
                _audioService.ToggleMute();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_sliderTrackPx, input.X, input.Y))
            {
                _draggingVolume = true;
                ApplyVolumeFromX(input.X);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_micTogglePx, input.X, input.Y) && _micService is not null)
            {
                _micService.ToggleMute();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            for (int i = 0; i < _deviceRows.Count; i++)
            {
                if (Contains(_deviceRows[i].Bounds, input.X, input.Y))
                {
                    _ = _audioService.SetDefaultOutputDevice(_deviceRows[i].DeviceId);
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }
        }
        else if (input.Kind == PointerEventKind.Move && _draggingVolume)
        {
            ApplyVolumeFromX(input.X);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }
        else if (input.Kind is PointerEventKind.Up or PointerEventKind.Leave && _draggingVolume)
        {
            _draggingVolume = false;
        }

        return default;
    }

    private void ApplyVolumeFromX(float x)
    {
        if (_sliderTrackPx.IsEmpty || _sliderTrackPx.Width <= 1f)
        {
            return;
        }

        float pct = Math.Clamp((x - _sliderTrackPx.X) / Math.Max(1f, _sliderTrackPx.Width - (2f * _lastDpi)), 0f, 1f);
        _audioService.SetVolume(pct);
    }

    private static void DrawSpeakerGlyph(IRenderContext context, RectF box, bool muted, string colorHex)
    {
        float dpi = context.DpiScale;
        float cx = box.X + (box.Width * 0.5f);
        float cy = box.Y + (box.Height * 0.5f);
        float s = 12f * dpi;
        Span<float> cone =
        [
            cx - (s * 0.42f), cy - (s * 0.16f),
            cx - (s * 0.18f), cy - (s * 0.16f),
            cx + (s * 0.08f), cy - (s * 0.38f),
            cx + (s * 0.08f), cy + (s * 0.38f),
            cx - (s * 0.18f), cy + (s * 0.16f),
            cx - (s * 0.42f), cy + (s * 0.16f),
        ];
        context.DrawPolygon(cone, colorHex, 0.95f, fill: true);
        float stroke = Math.Max(1.2f, 1.3f * dpi);
        if (muted)
        {
            context.DrawLine(cx + (2.5f * dpi), cy - (3f * dpi), cx + (6.5f * dpi), cy + (3f * dpi), stroke, colorHex, 0.95f);
            context.DrawLine(cx + (6.5f * dpi), cy - (3f * dpi), cx + (2.5f * dpi), cy + (3f * dpi), stroke, colorHex, 0.95f);
        }
        else
        {
            context.DrawLine(cx + (3f * dpi), cy - (2.2f * dpi), cx + (3f * dpi), cy + (2.2f * dpi), stroke, colorHex, 0.85f);
            context.DrawLine(cx + (5.5f * dpi), cy - (3.8f * dpi), cx + (5.5f * dpi), cy + (3.8f * dpi), stroke, colorHex, 0.65f);
        }
    }

    private static string ClipText(IRenderContext context, string text, float maxW, float fontDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontDip, weight, false) <= maxW || text.Length <= 4)
        {
            return text;
        }

        int len = Math.Min(text.Length - 1, 48);
        while (len > 2)
        {
            string candidate = string.Concat(text.AsSpan(0, len), "…");
            if (context.MeasureTextWidth(candidate, fontDip, weight, false) <= maxW)
            {
                return candidate;
            }

            len--;
        }

        return "…";
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}

/// <summary>
/// Standalone Battery flyout kept outside the Control Center tile panel.
/// Displays live percentage, charging/AC state, remaining time estimate,
/// and a direct shortcut to Windows Battery Saver settings.
/// </summary>
public sealed class BatteryFlyoutPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 256f;

    private readonly IBatteryService _batteryService;
    private readonly IControlCenterService? _controlCenterService;
    private RectF _saverBtnPx = RectF.Empty;
    private RectF _settingsBtnPx = RectF.Empty;

    public string Id => SystemStatusModule.BatteryPopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public BatteryFlyoutPopoverContent(IBatteryService batteryService, IControlCenterService? controlCenterService = null)
    {
        ArgumentNullException.ThrowIfNull(batteryService);
        _batteryService = batteryService;
        _controlCenterService = controlCenterService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 118f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;
        BatterySnapshot bat = _batteryService.Current;
        bool saverOn = _controlCenterService?.Current.BatterySaverEnabled == true;
        string semanticHex = BatteryModule.ResolveBatteryColorHex(bat, saverOn, tokens);

        context.DrawText("Battery", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        string status = saverOn
            ? "Battery Saver"
            : (bat.IsCharging ? "Charging" : (bat.IsOnAcPower ? "Plugged in" : "On battery"));
        float statusW = context.MeasureTextWidth(status, font - 1.5f, 500, false);
        context.DrawText(status, contentBoundsPx.Right - statusW, y + (10f * dpi), semanticHex, 0.92f, font - 1.5f, 500, false);
        y += 28f * dpi;

        // Large percentage + remaining estimate
        string pct = bat.HasBattery ? string.Create(CultureInfo.InvariantCulture, $"{bat.Percentage}%") : "AC";
        context.DrawText(pct, contentBoundsPx.X, y + (14f * dpi), semanticHex, 1f, 22f, 700, true);

        if (bat.EstimatedRemaining is { TotalMinutes: > 0 } rem && !bat.IsCharging)
        {
            int hrs = (int)rem.TotalHours;
            int mins = rem.Minutes;
            string est = hrs > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{hrs}h {mins}m remaining")
                : string.Create(CultureInfo.InvariantCulture, $"{mins}m remaining");
            float ew = context.MeasureTextWidth(est, font - 1.5f, 400, true);
            context.DrawText(est, contentBoundsPx.Right - ew, y + (14f * dpi), tokens.TextSecondaryHex, 0.80f, font - 1.5f, 400, true);
        }

        y += 30f * dpi;

        // Charge bar
        float barH = 8f * dpi;
        context.DrawRoundedRect(new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, barH), barH * 0.5f, tokens.BorderColorHex, 0.22f);
        float fillFrac = bat.HasBattery ? Math.Clamp(bat.Percentage / 100f, 0f, 1f) : 1f;
        context.DrawRoundedRect(new RectF(contentBoundsPx.X, y, Math.Max(4f * dpi, contentBoundsPx.Width * fillFrac), barH), barH * 0.5f, semanticHex, 0.96f);
        y += barH + (14f * dpi);

        // Quick action pills
        float gap = 8f * dpi;
        float halfW = (contentBoundsPx.Width - gap) * 0.5f;
        _saverBtnPx = new RectF(contentBoundsPx.X, y, halfW, 28f * dpi);
        context.DrawRoundedRect(_saverBtnPx, 7f * dpi, saverOn ? tokens.AccentHex : tokens.BorderColorHex, saverOn ? 0.28f : 0.14f);
        string saverLabel = saverOn ? "Saver: On" : "Battery Saver";
        float sw = context.MeasureTextWidth(saverLabel, font - 1.5f, 600, false);
        context.DrawText(saverLabel, _saverBtnPx.X + ((halfW - sw) * 0.5f), _saverBtnPx.Y + (14f * dpi), saverOn ? tokens.AccentHex : tokens.TextPrimaryHex, 0.95f, font - 1.5f, 600, false);

        _settingsBtnPx = new RectF(_saverBtnPx.Right + gap, y, halfW, 28f * dpi);
        context.DrawRoundedRect(_settingsBtnPx, 7f * dpi, tokens.BorderColorHex, 0.12f);
        const string setLabel = "Power Settings";
        float setw = context.MeasureTextWidth(setLabel, font - 1.5f, 500, false);
        context.DrawText(setLabel, _settingsBtnPx.X + ((halfW - setw) * 0.5f), _settingsBtnPx.Y + (14f * dpi), tokens.TextSecondaryHex, 0.92f, font - 1.5f, 500, false);
    }

    public bool IsInteractiveAt(float x, float y) =>
        Contains(_saverBtnPx, x, y) || Contains(_settingsBtnPx, x, y);

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_saverBtnPx, input.X, input.Y) && _controlCenterService is not null)
        {
            bool next = !_controlCenterService.Current.BatterySaverEnabled;
            _ = _controlCenterService.SetBatterySaverEnabled(next, out _);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_settingsBtnPx, input.X, input.Y) && _controlCenterService is not null)
        {
            _ = _controlCenterService.OpenSettingsPage(ControlCenterPageKind.BatterySaver, out _);
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
