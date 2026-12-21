using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Pure net10.0 System Status &amp; Quick Controls Rune showing compact icons for
/// Audio (with wheel scroll), Network, Battery (auto-hidden on desktops), and Privacy Dot (only when active).
/// Clicking toggles QuickControlsPopoverContent.
/// </summary>
public sealed class SystemStatusModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.system";

    private const float IconSizeDip = 14f;
    private const float IconGapDip = 10f;
    private const float PrivacyDotDip = 7f;

    private readonly IAudioService _audioService;
    private readonly INetworkService _networkService;
    private readonly IBatteryService _batteryService;
    private readonly IPrivacyIndicatorService _privacyService;

    private IModuleContext? _context;
    private int _scrollStepPercent = 2;
    private RectF _volumeHitBoundsPx = RectF.Empty;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 0;
    public string PopoverOwnerId => "runic.system.quickcontrols";

    public SystemStatusModule(
        IAudioService audioService,
        INetworkService networkService,
        IBatteryService batteryService,
        IPrivacyIndicatorService privacyService)
    {
        ArgumentNullException.ThrowIfNull(audioService);
        ArgumentNullException.ThrowIfNull(networkService);
        ArgumentNullException.ThrowIfNull(batteryService);
        ArgumentNullException.ThrowIfNull(privacyService);

        _audioService = audioService;
        _networkService = networkService;
        _batteryService = batteryService;
        _privacyService = privacyService;
    }

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        if (context.Settings.TryGetValue("volumeScrollStepPercent", out string? rawStep)
            && int.TryParse(rawStep, NumberStyles.Integer, CultureInfo.InvariantCulture, out int step))
        {
            _scrollStepPercent = Math.Clamp(step, 1, 20);
        }

        _audioService.Changed += OnAudioChanged;
        _networkService.Changed += OnNetworkChanged;
        _batteryService.Changed += OnBatteryChanged;
        _privacyService.Changed += OnPrivacyChanged;
    }

    public IPopoverContent CreatePopoverContent() =>
        new QuickControlsPopoverContent(_audioService, _networkService, _batteryService, _privacyService);

    public void OnSuspended()
    {
        // Event-driven services handle their own low-power/suspension posture.
    }

    public void OnResumed()
    {
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        BatterySnapshot battery = _batteryService.Current;
        PrivacySnapshot privacy = _privacyService.Current;
        bool showPrivacy = privacy.IsMicrophoneInUse || privacy.IsCameraInUse;

        // Volume + Network are always shown; Battery only when HasBattery; Privacy dot only when active.
        float width = IconSizeDip + IconGapDip + IconSizeDip;
        if (battery.HasBattery)
        {
            width += IconGapDip + (IconSizeDip + 4f);
        }

        if (showPrivacy)
        {
            width += IconGapDip + PrivacyDotDip;
        }

        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float iconPx = IconSizeDip * dpi;
        float gapPx = IconGapDip * dpi;
        float x = bounds.X;

        // 1. Audio / Volume icon (saves generous hit rect for wheel adjustment)
        AudioSnapshot audio = _audioService.Current;
        _volumeHitBoundsPx = new RectF(x - (4f * dpi), bounds.Y, iconPx + (8f * dpi), bounds.Height);
        DrawVolumeIcon(context, x, midY, iconPx, audio, tokens);
        x += iconPx + gapPx;

        // 2. Network icon
        NetworkSnapshot network = _networkService.Current;
        DrawNetworkIcon(context, x, midY, iconPx, network, tokens);
        x += iconPx + gapPx;

        // 3. Battery icon (auto-hidden when HasBattery == false)
        BatterySnapshot battery = _batteryService.Current;
        if (battery.HasBattery)
        {
            float batW = (IconSizeDip + 4f) * dpi;
            DrawBatteryIcon(context, x, midY, batW, iconPx * 0.72f, battery, tokens);
            x += batW + gapPx;
        }

        // 4. Privacy Dot (shown only when mic or camera is actively in use)
        PrivacySnapshot privacy = _privacyService.Current;
        if (privacy.IsMicrophoneInUse || privacy.IsCameraInUse)
        {
            float dotR = (PrivacyDotDip * 0.5f) * dpi;
            string dotHex = privacy.IsCameraInUse ? tokens.AlertCriticalHex : tokens.AlertWarningHex;
            context.DrawCircle(x + dotR, midY, dotR, dotHex, 1f);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel)
        {
            // Adjust master volume cleanly on wheel scroll over volume icon (or fallback if inside module).
            bool overVolume = !_volumeHitBoundsPx.IsEmpty
                && input.X >= _volumeHitBoundsPx.X
                && input.X <= _volumeHitBoundsPx.Right;

            if (overVolume || _volumeHitBoundsPx.IsEmpty)
            {
                AudioSnapshot current = _audioService.Current;
                if (current.IsAvailable && Math.Abs(input.WheelDelta) > 0.1f)
                {
                    float direction = input.WheelDelta > 0f ? 1f : -1f;
                    float step = _scrollStepPercent / 100f;
                    _audioService.SetVolume(Math.Clamp(current.VolumeScalar + (direction * step), 0f, 1f));
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }
        }

        if (input.Kind == PointerEventKind.Down && input.Button == 0)
        {
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        return default;
    }

    private static void DrawVolumeIcon(IRenderContext context, float x, float midY, float sizePx, AudioSnapshot audio, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        string color = audio.IsAvailable ? tokens.TextPrimaryHex : tokens.TextSecondaryHex;
        float opacity = audio.IsMuted ? 0.55f : 0.95f;
        float stroke = Math.Max(1.2f, 1.3f * dpi);

        // Speaker cone polygon
        float cx = x + (sizePx * 0.12f);
        float coneW = sizePx * 0.42f;
        Span<float> cone =
        [
            cx, midY - (sizePx * 0.18f),
            cx + (coneW * 0.45f), midY - (sizePx * 0.18f),
            cx + coneW, midY - (sizePx * 0.42f),
            cx + coneW, midY + (sizePx * 0.42f),
            cx + (coneW * 0.45f), midY + (sizePx * 0.18f),
            cx, midY + (sizePx * 0.18f),
        ];
        context.DrawPolygon(cone, color, opacity, fill: true);

        if (audio.IsMuted || audio.VolumeScalar <= 0.01f)
        {
            float sx = cx + coneW + (2.5f * dpi);
            float ex = x + sizePx;
            float dy = sizePx * 0.22f;
            context.DrawLine(sx, midY - dy, ex, midY + dy, stroke, tokens.AlertWarningHex, 0.95f);
            context.DrawLine(ex, midY - dy, sx, midY + dy, stroke, tokens.AlertWarningHex, 0.95f);
            return;
        }

        float w1X = cx + coneW + (2.2f * dpi);
        context.DrawLine(w1X, midY - (sizePx * 0.16f), w1X, midY + (sizePx * 0.16f), stroke, color, 0.85f);
        if (audio.VolumeScalar > 0.45f)
        {
            float w2X = w1X + (2.6f * dpi);
            context.DrawLine(w2X, midY - (sizePx * 0.30f), w2X, midY + (sizePx * 0.30f), stroke, color, 0.72f);
        }
    }

    private static void DrawNetworkIcon(IRenderContext context, float x, float midY, float sizePx, NetworkSnapshot net, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float stroke = Math.Max(1.2f, 1.35f * dpi);

        if (net.State == NetworkConnectionState.Disconnected)
        {
            context.DrawCircle(x + (sizePx * 0.5f), midY, sizePx * 0.22f, tokens.AlertWarningHex, 0.65f);
            context.DrawLine(x + (sizePx * 0.18f), midY + (sizePx * 0.32f), x + (sizePx * 0.82f), midY - (sizePx * 0.32f), stroke, tokens.AlertWarningHex, 0.95f);
            return;
        }

        if (net.State == NetworkConnectionState.Ethernet)
        {
            string color = net.HasInternetAccess ? tokens.TextPrimaryHex : tokens.AlertWarningHex;
            float w = sizePx * 0.78f;
            float h = sizePx * 0.58f;
            float rx = x + ((sizePx - w) * 0.5f);
            context.DrawRoundedRectStroke(new RectF(rx, midY - (h * 0.5f), w, h), 2f * dpi, stroke, color, 0.95f);
            context.DrawRoundedRect(new RectF(rx + (w * 0.28f), midY - (h * 0.14f), w * 0.44f, h * 0.35f), 1f * dpi, color, 0.85f);
            return;
        }

        // Wi-Fi 3-bar signal glyph (clean geometric representation scaled by signal strength).
        int bars = net.SignalStrength.HasValue
            ? Math.Clamp((int)Math.Ceiling(net.SignalStrength.Value / 33.3f), 1, 3)
            : 3;
        float barW = Math.Max(2f, 2.2f * dpi);
        float barGap = (sizePx - (3f * barW)) * 0.5f;
        float bottom = midY + (sizePx * 0.34f);

        for (int i = 0; i < 3; i++)
        {
            float bh = sizePx * (i == 0 ? 0.26f : (i == 1 ? 0.48f : 0.70f));
            bool active = i < bars;
            string col = active ? (net.HasInternetAccess ? tokens.TextPrimaryHex : tokens.AlertWarningHex) : tokens.TextSecondaryHex;
            context.DrawRoundedRect(new RectF(x + (i * (barW + barGap)), bottom - bh, barW, bh), 1f * dpi, col, active ? 0.95f : 0.30f);
        }
    }

    private static void DrawBatteryIcon(IRenderContext context, float x, float midY, float widthPx, float heightPx, BatterySnapshot battery, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float stroke = Math.Max(1.1f, 1.2f * dpi);
        float bodyW = widthPx - (2.8f * dpi);
        RectF body = new(x, midY - (heightPx * 0.5f), bodyW, heightPx);
        context.DrawRoundedRectStroke(body, 2.2f * dpi, stroke, tokens.TextPrimaryHex, 0.90f);

        // Terminal nub
        float nubH = heightPx * 0.42f;
        context.DrawRoundedRect(new RectF(body.Right + (0.6f * dpi), midY - (nubH * 0.5f), 2f * dpi, nubH), 0.8f * dpi, tokens.TextPrimaryHex, 0.80f);

        float pct = Math.Clamp(battery.Percentage / 100f, 0f, 1f);
        float pad = stroke + (1f * dpi);
        float maxFillW = Math.Max(0f, body.Width - (pad * 2f));
        float fillW = maxFillW * pct;
        if (fillW > 0.5f)
        {
            string fillHex = battery.IsCharging
                ? tokens.AccentHex
                : (battery.Percentage <= 20 ? tokens.AlertCriticalHex : tokens.TextPrimaryHex);
            context.DrawRoundedRect(new RectF(body.X + pad, body.Y + pad, fillW, Math.Max(1f, body.Height - (pad * 2f))), 1f * dpi, fillHex, 0.95f);
        }
    }

    private void OnAudioChanged(object? sender, AudioSnapshot snapshot) => _context?.RequestInvalidate();
    private void OnNetworkChanged(object? sender, NetworkSnapshot snapshot) => _context?.RequestInvalidate();
    private void OnBatteryChanged(object? sender, BatterySnapshot snapshot) => _context?.RequestInvalidate();
    private void OnPrivacyChanged(object? sender, PrivacySnapshot snapshot) => _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _audioService.Changed -= OnAudioChanged;
            _networkService.Changed -= OnNetworkChanged;
            _batteryService.Changed -= OnBatteryChanged;
            _privacyService.Changed -= OnPrivacyChanged;
        }

        return ValueTask.CompletedTask;
    }
}
