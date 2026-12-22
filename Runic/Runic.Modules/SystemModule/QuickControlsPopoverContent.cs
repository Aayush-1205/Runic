using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Upgraded Quick Controls popover: master volume slider, optional display brightness slider,
/// microphone gain + mute toggle with hotkey hint, output device switcher, connected Bluetooth
/// battery devices, network/battery/privacy info rows, guarded power action tiles, and system details footer.
/// </summary>
public sealed class QuickControlsPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 324f;
    private const float HeaderHeightDip = 24f;
    private const float SliderRowHeightDip = 30f;
    private const float DeviceRowHeightDip = 22f;
    private const float InfoRowHeightDip = 20f;
    private const float PowerGridHeightDip = 58f;
    private const float DetailsFooterHeightDip = 34f;
    private const int MaxVisibleDevices = 4;
    private const int MaxVisibleBluetooth = 3;

    private readonly IAudioService _audioService;
    private readonly INetworkService _networkService;
    private readonly IBatteryService _batteryService;
    private readonly IPrivacyIndicatorService _privacyService;
    private readonly IBrightnessService? _brightnessService;
    private readonly IMicService? _micService;
    private readonly IBluetoothBatteryService? _bluetoothBatteryService;
    private readonly IPowerActionService? _powerActionService;
    private readonly ISystemInfoService? _systemInfoService;
    private readonly bool _showBrightnessControl;
    private readonly bool _showBluetoothBattery;
    private readonly bool _showSystemDetails;
    private readonly bool _showPowerActions;

    private RectF _volTrackPx = RectF.Empty;
    private RectF _volMuteBtnPx = RectF.Empty;
    private RectF _brightTrackPx = RectF.Empty;
    private RectF _micTrackPx = RectF.Empty;
    private RectF _micMuteBtnPx = RectF.Empty;
    private readonly List<(RectF Bounds, string DeviceId)> _deviceRows = [];
    private readonly List<(RectF Bounds, PowerActionKind Action)> _powerTiles = [];

    private SliderDragTarget _dragTarget;
    private PowerActionKind? _confirmPendingAction;
    private DateTimeOffset _confirmExpiresUtc;
    private string? _statusMessage;
    private bool _statusIsError;
    private SystemInfoSnapshot? _sampledInfo;

    public string Id => "runic.system.quickcontrols";

    public QuickControlsPopoverContent(
        IAudioService audioService,
        INetworkService networkService,
        IBatteryService batteryService,
        IPrivacyIndicatorService privacyService,
        IBrightnessService? brightnessService = null,
        IMicService? micService = null,
        IBluetoothBatteryService? bluetoothBatteryService = null,
        IPowerActionService? powerActionService = null,
        ISystemInfoService? systemInfoService = null,
        bool showBrightnessControl = true,
        bool showBluetoothBattery = true,
        bool showSystemDetails = true,
        bool showPowerActions = true)
    {
        _audioService = audioService;
        _networkService = networkService;
        _batteryService = batteryService;
        _privacyService = privacyService;
        _brightnessService = brightnessService;
        _micService = micService;
        _bluetoothBatteryService = bluetoothBatteryService;
        _powerActionService = powerActionService;
        _systemInfoService = systemInfoService;
        _showBrightnessControl = showBrightnessControl;
        _showBluetoothBattery = showBluetoothBattery;
        _showSystemDetails = showSystemDetails;
        _showPowerActions = showPowerActions;
    }

    public void OnOpened()
    {
        _confirmPendingAction = null;
        _statusMessage = null;
        _statusIsError = false;
        _sampledInfo = _showSystemDetails ? _systemInfoService?.Sample() : null;
        _bluetoothBatteryService?.Refresh();
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        AudioSnapshot audio = _audioService.Current;
        BatterySnapshot battery = _batteryService.Current;
        bool hasBrightness = _showBrightnessControl && _brightnessService?.Current.IsSupported == true;
        bool hasMic = _micService?.Current.IsAvailable == true;
        int btCount = GetVisibleBluetoothDevices().Count;
        int deviceCount = Math.Min(MaxVisibleDevices, audio.OutputDevices.Count);

        float height = HeaderHeightDip + SliderRowHeightDip + 4f;
        if (hasBrightness)
        {
            height += SliderRowHeightDip + 4f;
        }

        if (hasMic)
        {
            height += SliderRowHeightDip + 4f;
        }

        height += 4f;
        if (deviceCount > 0)
        {
            height += 18f + (deviceCount * DeviceRowHeightDip) + 6f;
        }

        if (btCount > 0)
        {
            height += 18f + (btCount * InfoRowHeightDip) + 6f;
        }

        height += InfoRowHeightDip * (battery.HasBattery ? 3f : 2f) + 8f;

        if (_showPowerActions && _powerActionService is not null)
        {
            height += PowerGridHeightDip + 8f;
        }

        if (_showSystemDetails && _systemInfoService is not null)
        {
            height += DetailsFooterHeightDip + 4f;
        }

        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _deviceRows.Clear();
        _powerTiles.Clear();

        if (_confirmPendingAction.HasValue && DateTimeOffset.UtcNow > _confirmExpiresUtc)
        {
            _confirmPendingAction = null;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float y = contentBoundsPx.Y;
        float fontDip = tokens.BaseFontSizeDip;

        context.DrawText("Quick Controls", contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, false);
        if (!string.IsNullOrWhiteSpace(_statusMessage))
        {
            float statusW = context.MeasureTextWidth(_statusMessage, Math.Max(9.5f, fontDip - 2f), 500, false);
            context.DrawText(
                _statusMessage,
                contentBoundsPx.Right - statusW,
                y + (HeaderHeightDip * 0.42f * dpi),
                _statusIsError ? tokens.AlertCriticalHex : tokens.AccentHex,
                0.95f,
                Math.Max(9.5f, fontDip - 2f),
                500,
                false);
        }

        y += HeaderHeightDip * dpi;

        // 1. Volume slider
        AudioSnapshot audio = _audioService.Current;
        string volLabel = audio.IsMuted ? "Muted" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(audio.VolumeScalar * 100f):0}%");
        (_volTrackPx, _volMuteBtnPx) = DrawSliderRow(
            context,
            contentBoundsPx,
            y,
            "Vol",
            Math.Clamp(audio.VolumeScalar, 0f, 1f),
            audio.IsMuted,
            volLabel,
            fontDip,
            tokens.AccentHex,
            showButton: true);
        y += (SliderRowHeightDip + 4f) * dpi;

        // 2. Display brightness slider (only when supported)
        if (_showBrightnessControl && _brightnessService?.Current is { IsSupported: true } bright)
        {
            string bLabel = string.Create(CultureInfo.InvariantCulture, $"{bright.Percentage}%");
            (_brightTrackPx, _) = DrawSliderRow(
                context,
                contentBoundsPx,
                y,
                "Bri",
                Math.Clamp(bright.Percentage / 100f, 0f, 1f),
                isMuted: false,
                bLabel,
                fontDip,
                tokens.AccentHex,
                showButton: true,
                buttonInteractive: false);
            y += (SliderRowHeightDip + 4f) * dpi;
        }
        else
        {
            _brightTrackPx = RectF.Empty;
        }

        // 3. Microphone slider + mute toggle
        if (_micService?.Current is { IsAvailable: true } mic)
        {
            string mLabel = mic.IsMuted ? "Off" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(mic.VolumeScalar * 100f):0}%");
            (_micTrackPx, _micMuteBtnPx) = DrawSliderRow(
                context,
                contentBoundsPx,
                y,
                "Mic",
                Math.Clamp(mic.VolumeScalar, 0f, 1f),
                mic.IsMuted,
                mLabel,
                fontDip,
                tokens.AlertWarningHex,
                showButton: true);
            y += (SliderRowHeightDip + 4f) * dpi;
        }
        else
        {
            _micTrackPx = RectF.Empty;
            _micMuteBtnPx = RectF.Empty;
        }

        y += 4f * dpi;

        // 4. Output device switcher
        int deviceCount = Math.Min(MaxVisibleDevices, audio.OutputDevices.Count);
        if (deviceCount > 0)
        {
            float labelH = 18f * dpi;
            context.DrawText("Output", contentBoundsPx.X, y + (labelH * 0.45f), tokens.TextSecondaryHex, 0.80f, Math.Max(10f, fontDip - 2f), 500, false);
            y += labelH;

            float devRowH = DeviceRowHeightDip * dpi;
            for (int i = 0; i < deviceCount; i++)
            {
                AudioDeviceInfo dev = audio.OutputDevices[i];
                RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, devRowH);
                _deviceRows.Add((rowRect, dev.Id));

                if (dev.IsDefault)
                {
                    context.DrawRoundedRect(rowRect, 5f * dpi, tokens.AccentHex, 0.16f);
                }

                context.DrawCircle(rowRect.X + (8f * dpi), y + (devRowH * 0.5f), 2.5f * dpi, dev.IsDefault ? tokens.AccentHex : tokens.TextSecondaryHex, dev.IsDefault ? 1f : 0.45f);
                string name = ClipText(context, dev.Name, rowRect.Width - (24f * dpi), fontDip - 1f, tokens.FontWeight, false);
                context.DrawText(name, rowRect.X + (18f * dpi), y + (devRowH * 0.5f), dev.IsDefault ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, dev.IsDefault ? 1f : 0.88f, fontDip - 1f, dev.IsDefault ? 600 : tokens.FontWeight, false);
                y += devRowH;
            }

            y += 6f * dpi;
        }

        // 5. Connected Bluetooth device batteries
        IReadOnlyList<BluetoothBatteryDevice> btDevices = GetVisibleBluetoothDevices();
        if (btDevices.Count > 0)
        {
            float labelH = 18f * dpi;
            context.DrawText("Bluetooth", contentBoundsPx.X, y + (labelH * 0.45f), tokens.TextSecondaryHex, 0.80f, Math.Max(10f, fontDip - 2f), 500, false);
            y += labelH;

            for (int i = 0; i < btDevices.Count; i++)
            {
                BluetoothBatteryDevice bt = btDevices[i];
                string dotHex = bt.BatteryPercent <= 20 ? tokens.AlertCriticalHex : tokens.AccentHex;
                string val = string.Create(CultureInfo.InvariantCulture, $"{bt.BatteryPercent}%");
                DrawInfoRow(context, contentBoundsPx, y, bt.Name, val, dotHex, fontDip - 0.5f);
                y += InfoRowHeightDip * dpi;
            }

            y += 6f * dpi;
        }

        // 6. Network / Battery / Privacy rows
        NetworkSnapshot net = _networkService.Current;
        string netText = net.State switch
        {
            NetworkConnectionState.Disconnected => "Disconnected",
            NetworkConnectionState.Wifi => string.IsNullOrWhiteSpace(net.Ssid) ? "Wi-Fi" : $"Wi-Fi · {net.Ssid}",
            NetworkConnectionState.Ethernet => "Ethernet",
            _ => string.IsNullOrWhiteSpace(net.InterfaceName) ? "Connected" : net.InterfaceName,
        };
        if (net.SignalStrength.HasValue)
        {
            netText = string.Create(CultureInfo.InvariantCulture, $"{netText} ({net.SignalStrength.Value}%)");
        }

        DrawInfoRow(context, contentBoundsPx, y, "Network", netText, net.HasInternetAccess ? tokens.AccentHex : tokens.AlertWarningHex, fontDip - 0.5f);
        y += InfoRowHeightDip * dpi;

        BatterySnapshot battery = _batteryService.Current;
        if (battery.HasBattery)
        {
            string batState = battery.IsCharging ? "Charging" : (battery.IsOnAcPower ? "Plugged in" : "On battery");
            string batText = string.Create(CultureInfo.InvariantCulture, $"{battery.Percentage}% · {batState}");
            string batHex = battery.Percentage <= 20 && !battery.IsCharging ? tokens.AlertCriticalHex : tokens.AccentHex;
            DrawInfoRow(context, contentBoundsPx, y, "Battery", batText, batHex, fontDip - 0.5f);
            y += InfoRowHeightDip * dpi;
        }

        PrivacySnapshot privacy = _privacyService.Current;
        string privacyText = !privacy.IsMicrophoneInUse && !privacy.IsCameraInUse
            ? "Idle"
            : (privacy.ActiveApps.Count == 0
                ? (privacy.IsCameraInUse ? "Cam active" : "Mic active")
                : string.Join(", ", privacy.ActiveApps));
        DrawInfoRow(context, contentBoundsPx, y, "Privacy", privacyText, (privacy.IsMicrophoneInUse || privacy.IsCameraInUse) ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip - 0.5f);
        y += (InfoRowHeightDip + 8f) * dpi;

        // 7. Power Action Tiles (Restart / Shut Down have a 2-click confirm guard)
        if (_showPowerActions && _powerActionService is not null)
        {
            float gap = 6f * dpi;
            float tileW = (contentBoundsPx.Width - (gap * 2f)) / 3f;
            float tileH = 26f * dpi;
            (PowerActionKind Action, string Label)[] row1 =
            [
                (PowerActionKind.Lock, "Lock"),
                (PowerActionKind.Sleep, "Sleep"),
                (PowerActionKind.ToggleSystemTheme, "Theme"),
            ];
            (PowerActionKind Action, string Label)[] row2 =
            [
                (PowerActionKind.OpenNightLightSettings, "Night Light"),
                (PowerActionKind.Restart, _confirmPendingAction == PowerActionKind.Restart ? "Confirm?" : "Restart"),
                (PowerActionKind.ShutDown, _confirmPendingAction == PowerActionKind.ShutDown ? "Confirm?" : "Shut Down"),
            ];

            DrawPowerRow(context, contentBoundsPx.X, y, tileW, tileH, gap, row1, fontDip - 1.5f);
            y += tileH + gap;
            DrawPowerRow(context, contentBoundsPx.X, y, tileW, tileH, gap, row2, fontDip - 1.5f);
            y += tileH + (8f * dpi);
        }

        // 8. System Details Footer
        if (_showSystemDetails && _systemInfoService is not null)
        {
            SystemInfoSnapshot info = _sampledInfo ?? _systemInfoService.Current;
            context.DrawLine(contentBoundsPx.X, y, contentBoundsPx.Right, y, Math.Max(1f, dpi), tokens.BorderColorHex, 0.14f);
            y += 6f * dpi;

            float footFont = Math.Max(9.5f, fontDip - 2f);
            string osLine = string.IsNullOrWhiteSpace(info.OsBuild)
                ? info.OsDisplayName
                : $"{info.OsDisplayName} · Build {info.OsBuild}";
            string clippedOs = ClipText(context, osLine, contentBoundsPx.Width, footFont, 500, true);
            context.DrawText(clippedOs, contentBoundsPx.X, y + (6f * dpi), tokens.TextSecondaryHex, 0.85f, footFont, 500, true);

            string statsLine = string.Create(
                CultureInfo.InvariantCulture,
                $"Up {FormatUptime(info.Uptime)} · {info.LogicalCpuCount}C · RAM {info.MemoryUsedGb:0.0}/{info.MemoryTotalGb:0.0} GB ({info.MemoryUsedPercent:0}%)");
            string clippedStats = ClipText(context, statsLine, contentBoundsPx.Width, footFont, 400, true);
            context.DrawText(clippedStats, contentBoundsPx.X, y + (20f * dpi), tokens.TextSecondaryHex, 0.72f, footFont, 400, true);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Up)
        {
            _dragTarget = SliderDragTarget.None;
            return default;
        }

        if (input.Kind == PointerEventKind.Move && _dragTarget != SliderDragTarget.None)
        {
            ApplyDragX(input.X);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_volMuteBtnPx, input.X, input.Y))
        {
            _audioService.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (ContainsExpanded(_volTrackPx, input.X, input.Y))
        {
            _dragTarget = SliderDragTarget.Volume;
            ApplyDragX(input.X);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (ContainsExpanded(_brightTrackPx, input.X, input.Y))
        {
            _dragTarget = SliderDragTarget.Brightness;
            ApplyDragX(input.X);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_micMuteBtnPx, input.X, input.Y))
        {
            _micService?.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (ContainsExpanded(_micTrackPx, input.X, input.Y))
        {
            _dragTarget = SliderDragTarget.Mic;
            ApplyDragX(input.X);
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

        for (int i = 0; i < _powerTiles.Count; i++)
        {
            if (Contains(_powerTiles[i].Bounds, input.X, input.Y))
            {
                HandlePowerTileClick(_powerTiles[i].Action);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private void HandlePowerTileClick(PowerActionKind action)
    {
        if (_powerActionService is null)
        {
            return;
        }

        if (action is PowerActionKind.Restart or PowerActionKind.ShutDown)
        {
            bool confirmed = _confirmPendingAction == action && DateTimeOffset.UtcNow <= _confirmExpiresUtc;
            if (!confirmed)
            {
                _confirmPendingAction = action;
                _confirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                _statusMessage = action == PowerActionKind.Restart ? "Click again to restart" : "Click again to shut down";
                _statusIsError = false;
                return;
            }
        }

        _confirmPendingAction = null;
        bool ok = _powerActionService.Execute(action, out string? error);
        if (!ok)
        {
            _statusMessage = error ?? "Action failed";
            _statusIsError = true;
        }
        else if (action == PowerActionKind.ToggleSystemTheme)
        {
            _statusMessage = "Theme toggled";
            _statusIsError = false;
        }
        else
        {
            _statusMessage = null;
            _statusIsError = false;
        }
    }

    private void ApplyDragX(float x)
    {
        switch (_dragTarget)
        {
            case SliderDragTarget.Volume when _volTrackPx.Width > 0f:
                _audioService.SetVolume(Math.Clamp((x - _volTrackPx.X) / _volTrackPx.Width, 0f, 1f));
                break;

            case SliderDragTarget.Brightness when _brightTrackPx.Width > 0f && _brightnessService is not null:
                float bRatio = Math.Clamp((x - _brightTrackPx.X) / _brightTrackPx.Width, 0f, 1f);
                _brightnessService.SetBrightness((int)Math.Round(bRatio * 100f));
                break;

            case SliderDragTarget.Mic when _micTrackPx.Width > 0f && _micService is not null:
                _micService.SetVolume(Math.Clamp((x - _micTrackPx.X) / _micTrackPx.Width, 0f, 1f));
                break;
        }
    }

    private (RectF TrackPx, RectF ButtonPx) DrawSliderRow(
        IRenderContext context,
        RectF bounds,
        float y,
        string label,
        float ratio,
        bool isMuted,
        string valueText,
        float fontDip,
        string fillHex,
        bool showButton,
        bool buttonInteractive = true)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float rowH = SliderRowHeightDip * dpi;
        float rowMidY = y + (rowH * 0.5f);
        float labelW = 30f * dpi;

        context.DrawText(label, bounds.X, rowMidY, tokens.TextSecondaryHex, 0.88f, Math.Max(10f, fontDip - 1.5f), 600, false);

        RectF btnRect = RectF.Empty;
        float trackRight = bounds.Right;
        if (showButton)
        {
            float btnW = 48f * dpi;
            float btnH = 21f * dpi;
            btnRect = new RectF(bounds.Right - btnW, rowMidY - (btnH * 0.5f), btnW, btnH);
            string bgHex = isMuted ? tokens.AlertWarningHex : tokens.BorderColorHex;
            context.DrawRoundedRect(btnRect, 5f * dpi, bgHex, isMuted ? 0.25f : (buttonInteractive ? 0.12f : 0.06f));
            float tw = context.MeasureTextWidth(valueText, Math.Max(9.5f, fontDip - 1.5f), 500, true);
            context.DrawText(valueText, btnRect.X + ((btnW - tw) * 0.5f), rowMidY, isMuted ? tokens.AlertWarningHex : tokens.TextPrimaryHex, 0.96f, Math.Max(9.5f, fontDip - 1.5f), 500, true);
            trackRight = btnRect.X - (10f * dpi);
        }

        float trackX = bounds.X + labelW;
        float trackH = 5.5f * dpi;
        float trackW = Math.Max(40f * dpi, trackRight - trackX);
        RectF trackRect = new(trackX, rowMidY - (trackH * 0.5f), trackW, trackH);
        context.DrawRoundedRect(trackRect, trackH * 0.5f, tokens.BorderColorHex, 0.18f);

        if (ratio > 0.005f)
        {
            context.DrawRoundedRect(
                new RectF(trackRect.X, trackRect.Y, trackW * ratio, trackH),
                trackH * 0.5f,
                isMuted ? tokens.TextSecondaryHex : fillHex,
                0.95f);
        }

        context.DrawCircle(trackRect.X + (trackW * ratio), rowMidY, 5.8f * dpi, tokens.TextPrimaryHex, 1f);
        return (trackRect, buttonInteractive ? btnRect : RectF.Empty);
    }

    private void DrawPowerRow(
        IRenderContext context,
        float startX,
        float y,
        float tileW,
        float tileH,
        float gap,
        (PowerActionKind Action, string Label)[] items,
        float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        for (int i = 0; i < items.Length; i++)
        {
            (PowerActionKind action, string label) = items[i];
            RectF rect = new(startX + (i * (tileW + gap)), y, tileW, tileH);
            _powerTiles.Add((rect, action));

            bool isConfirm = _confirmPendingAction == action;
            string bgHex = isConfirm ? tokens.AlertCriticalHex : tokens.BorderColorHex;
            float bgAlpha = isConfirm ? 0.30f : 0.11f;
            string fgHex = isConfirm ? tokens.AlertCriticalHex : tokens.TextPrimaryHex;

            context.DrawRoundedRect(rect, 6f * dpi, bgHex, bgAlpha);
            if (isConfirm)
            {
                context.DrawRoundedRectStroke(rect, 6f * dpi, Math.Max(1f, dpi), tokens.AlertCriticalHex, 0.65f);
            }

            float tw = context.MeasureTextWidth(label, fontDip, 500, false);
            context.DrawText(label, rect.X + ((tileW - tw) * 0.5f), rect.Y + (tileH * 0.5f), fgHex, 0.95f, fontDip, 500, false);
        }
    }

    private IReadOnlyList<BluetoothBatteryDevice> GetVisibleBluetoothDevices()
    {
        if (!_showBluetoothBattery || _bluetoothBatteryService is null)
        {
            return [];
        }

        IReadOnlyList<BluetoothBatteryDevice> all = _bluetoothBatteryService.Current.Devices;
        if (all.Count == 0)
        {
            return [];
        }

        List<BluetoothBatteryDevice> list = [];
        for (int i = 0; i < all.Count && list.Count < MaxVisibleBluetooth; i++)
        {
            if (all[i].IsConnected)
            {
                list.Add(all[i]);
            }
        }

        return list;
    }

    private static void DrawInfoRow(IRenderContext context, RectF bounds, float y, string label, string value, string dotHex, float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float rowH = InfoRowHeightDip * dpi;
        float midY = y + (rowH * 0.5f);

        context.DrawCircle(bounds.X + (3f * dpi), midY, 2.5f * dpi, dotHex, 1f);
        float maxLabelW = Math.Min(bounds.Width * 0.52f, 140f * dpi);
        string clippedLabel = ClipText(context, label, maxLabelW, fontDip, 500, false);
        context.DrawText(clippedLabel, bounds.X + (11f * dpi), midY, tokens.TextSecondaryHex, 0.88f, fontDip, 500, false);

        float maxValW = Math.Max(36f * dpi, bounds.Width - maxLabelW - (24f * dpi));
        string clipped = ClipText(context, value, maxValW, fontDip, tokens.FontWeight, true);
        float valW = context.MeasureTextWidth(clipped, fontDip, tokens.FontWeight, true);
        context.DrawText(clipped, bounds.Right - valW, midY, tokens.TextPrimaryHex, 0.96f, fontDip, tokens.FontWeight, true);
    }

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m");
        }

        return uptime.TotalHours >= 1d
            ? string.Create(CultureInfo.InvariantCulture, $"{uptime.Hours}h {uptime.Minutes}m")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, uptime.Minutes)}m");
    }

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight, bool tabular)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, tabular) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "...";
        int len = Math.Min(text.Length - 1, 64);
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

    private static bool ContainsExpanded(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X - 6f && x < rect.Right + 6f && y >= rect.Y - 10f && y < rect.Bottom + 10f;

    private enum SliderDragTarget
    {
        None = 0,
        Volume = 1,
        Brightness = 2,
        Mic = 3,
    }
}
