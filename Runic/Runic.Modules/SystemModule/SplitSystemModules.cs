using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Standalone Volume Rune (<c>runic.volume</c>) displaying a crisp speaker icon plus live
/// percentage or <c>Muted</c> readout (<c>tabular-nums</c>), wheel volume scroll, and click flyout.
/// </summary>
public sealed class VolumeModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.volume";
    public const string PopoverId = "runic.volume.popover";

    private const float IconSizeDip = 14f;
    private const float GapDip = 5f;
    private const float PadXDip = 5f;

    private readonly IAudioService _audioService;
    private readonly IMicService? _micService;

    private IModuleContext? _context;
    private int _scrollStepPercent = 2;
    private float _fontSizeDip = 12f;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 0;
    public string PopoverOwnerId => PopoverId;

    public VolumeModule(IAudioService audioService, IMicService? micService = null)
    {
        ArgumentNullException.ThrowIfNull(audioService);
        _audioService = audioService;
        _micService = micService;
    }

    public IPopoverContent CreatePopoverContent() =>
        new VolumeFlyoutPopoverContent(_audioService, _micService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        if (context.Settings.TryGetValue("volumeScrollStepPercent", out string? rawStep)
            && int.TryParse(rawStep, NumberStyles.Integer, CultureInfo.InvariantCulture, out int step))
        {
            _scrollStepPercent = Math.Clamp(step, 1, 20);
        }

        if (context.Settings.TryGetValue("baseFontSizeDip", out string? rawFont)
            && float.TryParse(rawFont, NumberStyles.Float, CultureInfo.InvariantCulture, out float fs))
        {
            _fontSizeDip = Math.Clamp(fs, 9f, 20f);
        }

        _audioService.Changed += OnAudioChanged;
    }

    public void OnSuspended()
    {
        // Event-driven audio endpoint listener requires zero polling.
    }

    public void OnResumed() => _context?.RequestInvalidate();

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string label = FormatVolumeLabel(_audioService.Current);
        float labelFontDip = Math.Max(9.5f, _fontSizeDip - 1.2f);
        float textEstDip = EstimateLabelWidthDip(label, labelFontDip, minWidthDip: 28f);
        float width = (PadXDip * 2f) + IconSizeDip + GapDip + textEstDip;
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        AudioSnapshot audio = _audioService.Current;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float padPx = PadXDip * dpi;
        float iconPx = IconSizeDip * dpi;

        SystemStatusModule.DrawVolumeIcon(context, bounds.X + padPx, midY, iconPx, audio, tokens);

        string label = FormatVolumeLabel(audio);
        float fontDip = Math.Max(9.5f, tokens.BaseFontSizeDip - 1.2f);
        string textHex = audio.IsMuted ? tokens.AlertWarningHex : tokens.TextPrimaryHex;
        context.DrawText(
            label,
            bounds.X + padPx + iconPx + (GapDip * dpi),
            midY,
            textHex,
            audio.IsAvailable ? 0.96f : 0.58f,
            fontDip,
            600,
            tabularNumerals: true);
    }

    internal static float EstimateLabelWidthDip(string label, float fontSizeDip, float minWidthDip)
    {
        float total = 0f;
        for (int i = 0; i < label.Length; i++)
        {
            total += label[i] switch
            {
                >= '0' and <= '9' => fontSizeDip * 0.64f,
                '%' or 'M' or 'W' => fontSizeDip * 0.90f,
                '—' => fontSizeDip * 0.85f,
                >= 'A' and <= 'Z' => fontSizeDip * 0.66f,
                _ => fontSizeDip * 0.58f,
            };
        }

        return Math.Max(minWidthDip, total + 1f);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && Math.Abs(input.WheelDelta) > 0.1f)
        {
            AudioSnapshot current = _audioService.Current;
            if (current.IsAvailable)
            {
                float direction = input.WheelDelta > 0f ? 1f : -1f;
                float step = _scrollStepPercent / 100f;
                _audioService.SetVolume(Math.Clamp(current.VolumeScalar + (direction * step), 0f, 1f));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (input.Kind == PointerEventKind.Down && input.Button == 0)
        {
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        return default;
    }

    private static string FormatVolumeLabel(AudioSnapshot audio)
    {
        if (!audio.IsAvailable)
        {
            return "—";
        }

        if (audio.IsMuted || audio.VolumeScalar <= 0.004f)
        {
            return "Muted";
        }

        int pct = (int)Math.Round(Math.Clamp(audio.VolumeScalar, 0f, 1f) * 100f);
        return string.Create(CultureInfo.InvariantCulture, $"{pct}%");
    }

    private void OnAudioChanged(object? sender, AudioSnapshot snapshot) => _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _audioService.Changed -= OnAudioChanged;
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Standalone Battery Rune (<c>runic.battery</c>) displaying a semantic-colored battery icon
/// plus live percentage (<c>tabular-nums</c>). Auto-hides cleanly when <c>HasBattery == false</c>.
/// </summary>
public sealed class BatteryModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.battery";
    public const string PopoverId = "runic.battery.popover";

    public const string SaverAmberHex = "#F59E0B";
    public const string ChargingGreenHex = "#22C55E";
    public const string LowRoseHex = "#EF4444";
    public const string SaverAmberLightHex = "#B45309";
    public const string ChargingGreenLightHex = "#15803D";
    public const string LowRoseLightHex = "#B91C1C";

    private const float IconWidthDip = 18f;
    private const float IconHeightDip = 10.5f;
    private const float GapDip = 5f;
    private const float PadXDip = 5f;

    private readonly IBatteryService _batteryService;
    private readonly IControlCenterService? _controlCenterService;

    private IModuleContext? _context;
    private float _fontSizeDip = 12f;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 1;
    public string PopoverOwnerId => PopoverId;

    public BatteryModule(IBatteryService batteryService, IControlCenterService? controlCenterService = null)
    {
        ArgumentNullException.ThrowIfNull(batteryService);
        _batteryService = batteryService;
        _controlCenterService = controlCenterService;
    }

    public IPopoverContent CreatePopoverContent() =>
        new BatteryFlyoutPopoverContent(_batteryService, _controlCenterService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        if (context.Settings.TryGetValue("baseFontSizeDip", out string? rawFont)
            && float.TryParse(rawFont, NumberStyles.Float, CultureInfo.InvariantCulture, out float fs))
        {
            _fontSizeDip = Math.Clamp(fs, 9f, 20f);
        }

        _batteryService.Changed += OnBatteryChanged;
        if (_controlCenterService is not null)
        {
            _controlCenterService.Changed += OnControlCenterChanged;
        }
    }

    public void OnSuspended()
    {
        // Event-driven battery listener requires zero polling.
    }

    public void OnResumed() => _context?.RequestInvalidate();

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        BatterySnapshot battery = _batteryService.Current;
        if (!battery.HasBattery)
        {
            return ModuleSize.Zero;
        }

        string label = string.Create(CultureInfo.InvariantCulture, $"{battery.Percentage}%");
        float labelFontDip = Math.Max(9.5f, _fontSizeDip - 1.2f);
        float textEstDip = VolumeModule.EstimateLabelWidthDip(label, labelFontDip, minWidthDip: 26f);
        float width = (PadXDip * 2f) + IconWidthDip + GapDip + textEstDip;
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        BatterySnapshot battery = _batteryService.Current;
        if (!battery.HasBattery || bounds.Width <= 0f)
        {
            return;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        bool saverOn = _controlCenterService?.Current.BatterySaverEnabled == true;
        string semanticHex = ResolveBatteryColorHex(battery, saverOn, tokens);

        float midY = bounds.Y + (bounds.Height * 0.5f);
        float padPx = PadXDip * dpi;
        float iconW = IconWidthDip * dpi;
        float iconH = IconHeightDip * dpi;

        DrawColoredBatteryIcon(context, bounds.X + padPx, midY, iconW, iconH, battery, semanticHex, tokens);

        string label = string.Create(CultureInfo.InvariantCulture, $"{battery.Percentage}%");
        float fontDip = Math.Max(9.5f, tokens.BaseFontSizeDip - 1.2f);
        context.DrawText(
            label,
            bounds.X + padPx + iconW + (GapDip * dpi),
            midY,
            semanticHex,
            0.96f,
            fontDip,
            600,
            tabularNumerals: true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0 && _batteryService.Current.HasBattery
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public static string ResolveBatteryColorHex(BatterySnapshot battery, bool batterySaverOn, ThemeTokens tokens)
    {
        bool dark = tokens.IsDarkMode;
        if (batterySaverOn)
        {
            return dark ? SaverAmberHex : SaverAmberLightHex;
        }

        if (battery.IsCharging)
        {
            return dark ? ChargingGreenHex : ChargingGreenLightHex;
        }

        if (!battery.HasBattery)
        {
            return tokens.TextPrimaryHex;
        }

        if (battery.Percentage <= 20)
        {
            return dark ? LowRoseHex : LowRoseLightHex;
        }

        if (battery.Percentage <= 50)
        {
            return dark ? SaverAmberHex : SaverAmberLightHex;
        }

        return tokens.TextPrimaryHex;
    }

    private static void DrawColoredBatteryIcon(
        IRenderContext context,
        float x,
        float midY,
        float widthPx,
        float heightPx,
        BatterySnapshot battery,
        string semanticHex,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float stroke = Math.Max(1.1f, 1.2f * dpi);
        float bodyW = widthPx - (2.8f * dpi);
        RectF body = new(x, midY - (heightPx * 0.5f), bodyW, heightPx);
        bool useTintStroke = !string.Equals(semanticHex, tokens.TextPrimaryHex, StringComparison.OrdinalIgnoreCase);
        string outlineHex = useTintStroke ? semanticHex : tokens.TextPrimaryHex;

        context.DrawRoundedRectStroke(body, 2.2f * dpi, stroke, outlineHex, 0.90f);

        float nubH = heightPx * 0.42f;
        context.DrawRoundedRect(new RectF(body.Right + (0.6f * dpi), midY - (nubH * 0.5f), 2f * dpi, nubH), 0.8f * dpi, outlineHex, 0.82f);

        float pct = Math.Clamp(battery.Percentage / 100f, 0f, 1f);
        float pad = stroke + (1f * dpi);
        float maxFillW = Math.Max(0f, body.Width - (pad * 2f));
        float fillW = maxFillW * pct;
        if (fillW > 0.5f)
        {
            context.DrawRoundedRect(new RectF(body.X + pad, body.Y + pad, fillW, Math.Max(1f, body.Height - (pad * 2f))), 1f * dpi, semanticHex, 0.95f);
        }
    }

    private void OnBatteryChanged(object? sender, BatterySnapshot snapshot) => _context?.RequestInvalidate();
    private void OnControlCenterChanged(object? sender, ControlCenterSnapshot snapshot) => _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _batteryService.Changed -= OnBatteryChanged;
            if (_controlCenterService is not null)
            {
                _controlCenterService.Changed -= OnControlCenterChanged;
            }
        }

        return ValueTask.CompletedTask;
    }
}
