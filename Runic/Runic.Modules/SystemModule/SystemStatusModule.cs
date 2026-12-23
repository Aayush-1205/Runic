using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Pure net10.0 System Status Rune with standalone Volume &amp; Battery bar pills/flyouts
/// plus a separate Control Center trigger (Wi-Fi, Bluetooth, Night Light, Battery Saver, Cast, Project).
/// Volume and Battery are intentionally kept OUTSIDE the Control Center panel.
/// </summary>
public sealed class SystemStatusModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.system";
    public const string ControlCenterPopoverId = "runic.system.quickcontrols";
    public const string VolumePopoverId = "runic.system.volume";
    public const string BatteryPopoverId = "runic.system.battery";

    private const float IconSizeDip = 14f;
    private const float IconGapDip = 9f;
    private const float DividerPadDip = 6f;
    private const float PrivacyDotDip = 7f;

    private readonly IAudioService _audioService;
    private readonly INetworkService _networkService;
    private readonly IBatteryService _batteryService;
    private readonly IPrivacyIndicatorService _privacyService;
    private readonly IMicService? _micService;
    private readonly IBluetoothBatteryService? _bluetoothBatteryService;
    private readonly IPowerActionService? _powerActionService;
    private readonly IControlCenterService? _controlCenterService;
    private readonly Action? _requestPopoverInvalidate;

    private IModuleContext? _context;
    private int _scrollStepPercent = 2;
    private bool _showVolumePill = true;
    private bool _showBatteryPill = true;
    private bool _showBluetoothBattery = true;

    private RectF _volumeHitBoundsPx = RectF.Empty;
    private RectF _batteryHitBoundsPx = RectF.Empty;
    private string _activePopoverTargetId = ControlCenterPopoverId;
    private bool _disposed;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 0;
    public string PopoverOwnerId => _activePopoverTargetId;

    public SystemStatusModule(
        IAudioService audioService,
        INetworkService networkService,
        IBatteryService batteryService,
        IPrivacyIndicatorService privacyService,
        IBrightnessService? brightnessService = null,
        IMicService? micService = null,
        IBluetoothBatteryService? bluetoothBatteryService = null,
        IPowerActionService? powerActionService = null,
        ISystemInfoService? systemInfoService = null,
        IControlCenterService? controlCenterService = null,
        Action? requestPopoverInvalidate = null)
    {
        ArgumentNullException.ThrowIfNull(audioService);
        ArgumentNullException.ThrowIfNull(networkService);
        ArgumentNullException.ThrowIfNull(batteryService);
        ArgumentNullException.ThrowIfNull(privacyService);

        _ = brightnessService;
        _ = systemInfoService;
        _audioService = audioService;
        _networkService = networkService;
        _batteryService = batteryService;
        _privacyService = privacyService;
        _micService = micService;
        _bluetoothBatteryService = bluetoothBatteryService;
        _powerActionService = powerActionService;
        _controlCenterService = controlCenterService;
        _requestPopoverInvalidate = requestPopoverInvalidate;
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

        _showVolumePill = ParseBool(context.Settings, "showVolumePill", true);
        _showBatteryPill = ParseBool(context.Settings, "showBatteryPill", true);
        _showBluetoothBattery = ParseBool(context.Settings, "showBluetoothBattery", true);

        _audioService.Changed += OnAudioChanged;
        _networkService.Changed += OnNetworkChanged;
        _batteryService.Changed += OnBatteryChanged;
        _privacyService.Changed += OnPrivacyChanged;
        if (_micService is not null)
        {
            _micService.Changed += OnMicChanged;
        }
    }

    public IPopoverContent CreatePopoverContent()
    {
        if (string.Equals(_activePopoverTargetId, VolumePopoverId, StringComparison.Ordinal))
        {
            return new VolumeFlyoutPopoverContent(_audioService, _micService);
        }

        if (string.Equals(_activePopoverTargetId, BatteryPopoverId, StringComparison.Ordinal))
        {
            return new BatteryFlyoutPopoverContent(_batteryService, _controlCenterService);
        }

        return new QuickControlsPopoverContent(
            _controlCenterService,
            _networkService,
            _batteryService,
            _bluetoothBatteryService,
            _powerActionService,
            _showBluetoothBattery,
            _requestPopoverInvalidate);
    }

    public void OnSuspended()
    {
        // Event-driven services handle their own low-power/suspension posture.
    }

    public void OnResumed() => _context?.RequestInvalidate();

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        BatterySnapshot battery = _batteryService.Current;
        PrivacySnapshot privacy = _privacyService.Current;
        MicSnapshot? mic = _micService?.Current;
        bool showPrivacy = privacy.IsMicrophoneInUse || privacy.IsCameraInUse;
        bool showMutedMic = mic is { IsAvailable: true, IsMuted: true };
        bool showBat = _showBatteryPill && battery.HasBattery;

        float width = IconSizeDip; // Control center / network icon
        if (_showVolumePill)
        {
            width += IconSizeDip + (DividerPadDip * 2f) + 1f;
        }

        if (showMutedMic)
        {
            width += IconGapDip + (IconSizeDip - 2f);
        }

        if (showBat)
        {
            width += (DividerPadDip * 2f) + 1f + (IconSizeDip + 4f);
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
        float divPadPx = DividerPadDip * dpi;
        float x = bounds.X;

        // 1. Standalone Volume control pill (wheel scroll + click opens standalone Volume flyout)
        if (_showVolumePill)
        {
            AudioSnapshot audio = _audioService.Current;
            _volumeHitBoundsPx = new RectF(x - (4f * dpi), bounds.Y, iconPx + divPadPx + (4f * dpi), bounds.Height);
            DrawVolumeIcon(context, x, midY, iconPx, audio, tokens);
            x += iconPx + divPadPx;
            DrawSubtleDivider(context, x, midY, tokens);
            x += (1f * dpi) + divPadPx;
        }
        else
        {
            _volumeHitBoundsPx = RectF.Empty;
        }

        // 2. Subtle muted microphone indicator when capture endpoint is muted
        MicSnapshot? mic = _micService?.Current;
        if (mic is { IsAvailable: true, IsMuted: true })
        {
            float micW = (IconSizeDip - 2f) * dpi;
            DrawMutedMicIcon(context, x, midY, micW, iconPx, tokens);
            x += micW + gapPx;
        }

        // 3. Control Center / Network trigger icon (opens 3×2 tile grid)
        NetworkSnapshot network = _networkService.Current;
        DrawNetworkIcon(context, x, midY, iconPx, network, tokens);
        x += iconPx;

        // 4. Privacy Dot (shown only when mic or camera is actively in use)
        PrivacySnapshot privacy = _privacyService.Current;
        if (privacy.IsMicrophoneInUse || privacy.IsCameraInUse)
        {
            x += gapPx;
            float dotR = (PrivacyDotDip * 0.5f) * dpi;
            string dotHex = privacy.IsCameraInUse ? tokens.AlertCriticalHex : tokens.AlertWarningHex;
            context.DrawCircle(x + dotR, midY, dotR, dotHex, 1f);
            x += dotR * 2f;
        }

        // 5. Standalone Battery pill (auto-hidden when HasBattery == false; click opens standalone Battery flyout)
        BatterySnapshot battery = _batteryService.Current;
        if (_showBatteryPill && battery.HasBattery)
        {
            x += divPadPx;
            DrawSubtleDivider(context, x, midY, tokens);
            x += (1f * dpi) + divPadPx;
            float batW = (IconSizeDip + 4f) * dpi;
            _batteryHitBoundsPx = new RectF(x - (4f * dpi), bounds.Y, batW + (8f * dpi), bounds.Height);
            DrawBatteryIcon(context, x, midY, batW, iconPx * 0.72f, battery, tokens);
        }
        else
        {
            _batteryHitBoundsPx = RectF.Empty;
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && _showVolumePill)
        {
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
            if (!_volumeHitBoundsPx.IsEmpty && input.X >= _volumeHitBoundsPx.X && input.X <= _volumeHitBoundsPx.Right)
            {
                _activePopoverTargetId = VolumePopoverId;
            }
            else if (!_batteryHitBoundsPx.IsEmpty && input.X >= _batteryHitBoundsPx.X && input.X <= _batteryHitBoundsPx.Right)
            {
                _activePopoverTargetId = BatteryPopoverId;
            }
            else
            {
                _activePopoverTargetId = ControlCenterPopoverId;
            }

            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        return default;
    }

    private static void DrawSubtleDivider(IRenderContext context, float x, float midY, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        context.DrawLine(x, midY - (6f * dpi), x, midY + (6f * dpi), Math.Max(1f, dpi), tokens.BorderColorHex, 0.24f);
    }

    private static void DrawMutedMicIcon(IRenderContext context, float x, float midY, float widthPx, float heightPx, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float cx = x + (widthPx * 0.5f);
        float stroke = Math.Max(1.1f, 1.25f * dpi);
        float capW = widthPx * 0.48f;
        float capH = heightPx * 0.48f;
        context.DrawRoundedRectStroke(
            new RectF(cx - (capW * 0.5f), midY - (heightPx * 0.34f), capW, capH),
            capW * 0.5f,
            stroke,
            tokens.AlertWarningHex,
            0.90f);
        context.DrawLine(cx, midY + (heightPx * 0.18f), cx, midY + (heightPx * 0.36f), stroke, tokens.AlertWarningHex, 0.90f);
        context.DrawLine(cx - (widthPx * 0.22f), midY + (heightPx * 0.36f), cx + (widthPx * 0.22f), midY + (heightPx * 0.36f), stroke, tokens.AlertWarningHex, 0.90f);
        context.DrawLine(x, midY + (heightPx * 0.34f), x + widthPx, midY - (heightPx * 0.34f), stroke, tokens.AlertCriticalHex, 0.95f);
    }

    private static void DrawVolumeIcon(IRenderContext context, float x, float midY, float sizePx, AudioSnapshot audio, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        string color = audio.IsAvailable ? tokens.TextPrimaryHex : tokens.TextSecondaryHex;
        float stroke = Math.Max(1.2f, 1.3f * dpi);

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
        context.DrawPolygon(cone, color, audio.IsMuted ? 0.55f : 0.95f, fill: true);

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

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    private void OnAudioChanged(object? sender, AudioSnapshot snapshot) => _context?.RequestInvalidate();
    private void OnNetworkChanged(object? sender, NetworkSnapshot snapshot) => _context?.RequestInvalidate();
    private void OnBatteryChanged(object? sender, BatterySnapshot snapshot) => _context?.RequestInvalidate();
    private void OnPrivacyChanged(object? sender, PrivacySnapshot snapshot) => _context?.RequestInvalidate();
    private void OnMicChanged(object? sender, MicSnapshot snapshot) => _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _audioService.Changed -= OnAudioChanged;
            _networkService.Changed -= OnNetworkChanged;
            _batteryService.Changed -= OnBatteryChanged;
            _privacyService.Changed -= OnPrivacyChanged;
            if (_micService is not null)
            {
                _micService.Changed -= OnMicChanged;
            }
        }

        return ValueTask.CompletedTask;
    }
}
