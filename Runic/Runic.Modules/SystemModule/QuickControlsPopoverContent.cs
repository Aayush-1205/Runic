using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Interactive Quick Controls popover: master volume slider, mute toggle,
/// output device switcher, network summary, optional battery row, and active privacy apps.
/// </summary>
public sealed class QuickControlsPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 300f;
    private const float HeaderHeightDip = 24f;
    private const float SliderRowHeightDip = 34f;
    private const float DeviceRowHeightDip = 24f;
    private const float InfoRowHeightDip = 24f;
    private const int MaxVisibleDevices = 4;

    private readonly IAudioService _audioService;
    private readonly INetworkService _networkService;
    private readonly IBatteryService _batteryService;
    private readonly IPrivacyIndicatorService _privacyService;

    private RectF _sliderTrackPx = RectF.Empty;
    private RectF _muteButtonPx = RectF.Empty;
    private readonly List<(RectF Bounds, string DeviceId)> _deviceRows = [];
    private bool _isDraggingSlider;

    public string Id => "runic.system.quickcontrols";

    public QuickControlsPopoverContent(
        IAudioService audioService,
        INetworkService networkService,
        IBatteryService batteryService,
        IPrivacyIndicatorService privacyService)
    {
        _audioService = audioService;
        _networkService = networkService;
        _batteryService = batteryService;
        _privacyService = privacyService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        AudioSnapshot audio = _audioService.Current;
        BatterySnapshot battery = _batteryService.Current;
        int deviceCount = Math.Min(MaxVisibleDevices, audio.OutputDevices.Count);

        float height = HeaderHeightDip + SliderRowHeightDip + 8f;
        if (deviceCount > 0)
        {
            height += 20f + (deviceCount * DeviceRowHeightDip) + 8f;
        }

        // Network + Privacy (+ Battery if present)
        height += InfoRowHeightDip * (battery.HasBattery ? 3f : 2f) + 6f;

        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _deviceRows.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float y = contentBoundsPx.Y;
        float fontDip = tokens.BaseFontSizeDip;

        context.DrawText("Quick Controls", contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, false);
        y += HeaderHeightDip * dpi;

        // Volume slider + Mute button
        AudioSnapshot audio = _audioService.Current;
        float sliderRowH = SliderRowHeightDip * dpi;
        float muteW = 54f * dpi;
        float muteH = 24f * dpi;
        float rowMidY = y + (sliderRowH * 0.5f);

        _muteButtonPx = new RectF(contentBoundsPx.Right - muteW, rowMidY - (muteH * 0.5f), muteW, muteH);
        string muteBg = audio.IsMuted ? tokens.AlertWarningHex : tokens.BorderColorHex;
        context.DrawRoundedRect(_muteButtonPx, 6f * dpi, muteBg, audio.IsMuted ? 0.25f : 0.10f);
        string muteLabel = audio.IsMuted ? "Muted" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(audio.VolumeScalar * 100f):0}%");
        float muteLabelW = context.MeasureTextWidth(muteLabel, fontDip - 0.5f, 500, true);
        context.DrawText(muteLabel, _muteButtonPx.X + ((muteW - muteLabelW) * 0.5f), rowMidY, audio.IsMuted ? tokens.AlertWarningHex : tokens.TextPrimaryHex, 1f, fontDip - 0.5f, 500, true);

        float trackH = 6f * dpi;
        float trackW = Math.Max(40f * dpi, _muteButtonPx.X - contentBoundsPx.X - (12f * dpi));
        _sliderTrackPx = new RectF(contentBoundsPx.X, rowMidY - (trackH * 0.5f), trackW, trackH);
        context.DrawRoundedRect(_sliderTrackPx, trackH * 0.5f, tokens.BorderColorHex, 0.18f);

        float vol = Math.Clamp(audio.VolumeScalar, 0f, 1f);
        if (vol > 0.005f)
        {
            RectF fill = new(_sliderTrackPx.X, _sliderTrackPx.Y, trackW * vol, trackH);
            context.DrawRoundedRect(fill, trackH * 0.5f, audio.IsMuted ? tokens.TextSecondaryHex : tokens.AccentHex, 0.95f);
        }

        float thumbX = _sliderTrackPx.X + (trackW * vol);
        context.DrawCircle(thumbX, rowMidY, 6.5f * dpi, tokens.TextPrimaryHex, 1f);
        y += sliderRowH + (8f * dpi);

        // Output device switcher
        int deviceCount = Math.Min(MaxVisibleDevices, audio.OutputDevices.Count);
        if (deviceCount > 0)
        {
            float labelH = 20f * dpi;
            context.DrawText("Output", contentBoundsPx.X, y + (labelH * 0.45f), tokens.TextSecondaryHex, 0.80f, Math.Max(10.5f, fontDip - 1.5f), 500, false);
            y += labelH;

            float devRowH = DeviceRowHeightDip * dpi;
            for (int i = 0; i < deviceCount; i++)
            {
                AudioDeviceInfo dev = audio.OutputDevices[i];
                RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, devRowH);
                _deviceRows.Add((rowRect, dev.Id));

                if (dev.IsDefault)
                {
                    context.DrawRoundedRect(rowRect, 6f * dpi, tokens.AccentHex, 0.16f);
                }

                float dotR = 2.8f * dpi;
                context.DrawCircle(rowRect.X + (8f * dpi), y + (devRowH * 0.5f), dotR, dev.IsDefault ? tokens.AccentHex : tokens.TextSecondaryHex, dev.IsDefault ? 1f : 0.45f);

                string name = ClipText(context, dev.Name, rowRect.Width - (24f * dpi), fontDip - 0.5f, tokens.FontWeight, false);
                context.DrawText(name, rowRect.X + (18f * dpi), y + (devRowH * 0.5f), dev.IsDefault ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, dev.IsDefault ? 1f : 0.88f, fontDip - 0.5f, dev.IsDefault ? 600 : tokens.FontWeight, false);
                y += devRowH;
            }

            y += 8f * dpi;
        }

        // Network row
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

        DrawInfoRow(context, contentBoundsPx, y, "Network", netText, net.HasInternetAccess ? tokens.AccentHex : tokens.AlertWarningHex, fontDip);
        y += InfoRowHeightDip * dpi;

        // Battery row (only when present)
        BatterySnapshot battery = _batteryService.Current;
        if (battery.HasBattery)
        {
            string batState = battery.IsCharging ? "Charging" : (battery.IsOnAcPower ? "Plugged in" : "On battery");
            string batText = string.Create(CultureInfo.InvariantCulture, $"{battery.Percentage}% · {batState}");
            string batHex = battery.Percentage <= 20 && !battery.IsCharging ? tokens.AlertCriticalHex : tokens.AccentHex;
            DrawInfoRow(context, contentBoundsPx, y, "Battery", batText, batHex, fontDip);
            y += InfoRowHeightDip * dpi;
        }

        // Privacy row
        PrivacySnapshot privacy = _privacyService.Current;
        string privacyText = !privacy.IsMicrophoneInUse && !privacy.IsCameraInUse
            ? "Idle"
            : (privacy.ActiveApps.Count == 0
                ? (privacy.IsCameraInUse ? "Cam active" : "Mic active")
                : string.Join(", ", privacy.ActiveApps));
        DrawInfoRow(context, contentBoundsPx, y, "Privacy", privacyText, (privacy.IsMicrophoneInUse || privacy.IsCameraInUse) ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Up)
        {
            _isDraggingSlider = false;
            return default;
        }

        if (input.Kind == PointerEventKind.Move && _isDraggingSlider)
        {
            SetVolumeFromX(input.X);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_muteButtonPx, input.X, input.Y))
        {
            _audioService.ToggleMute();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        RectF expandedSlider = new(_sliderTrackPx.X - 6f, _sliderTrackPx.Y - 12f, _sliderTrackPx.Width + 12f, _sliderTrackPx.Height + 24f);
        if (Contains(expandedSlider, input.X, input.Y))
        {
            _isDraggingSlider = true;
            SetVolumeFromX(input.X);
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

        return default;
    }

    private void SetVolumeFromX(float x)
    {
        if (_sliderTrackPx.Width <= 0f)
        {
            return;
        }

        float ratio = Math.Clamp((x - _sliderTrackPx.X) / _sliderTrackPx.Width, 0f, 1f);
        _audioService.SetVolume(ratio);
    }

    private static void DrawInfoRow(IRenderContext context, RectF bounds, float y, string label, string value, string dotHex, float fontDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float rowH = InfoRowHeightDip * dpi;
        float midY = y + (rowH * 0.5f);

        context.DrawCircle(bounds.X + (3f * dpi), midY, 2.8f * dpi, dotHex, 1f);
        context.DrawText(label, bounds.X + (12f * dpi), midY, tokens.TextSecondaryHex, 0.88f, fontDip - 0.5f, 500, false);

        float maxValW = Math.Max(40f * dpi, bounds.Width - (82f * dpi));
        string clipped = ClipText(context, value, maxValW, fontDip - 0.5f, tokens.FontWeight, true);
        float valW = context.MeasureTextWidth(clipped, fontDip - 0.5f, tokens.FontWeight, true);
        context.DrawText(clipped, bounds.Right - valW, midY, tokens.TextPrimaryHex, 0.96f, fontDip - 0.5f, tokens.FontWeight, true);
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
}
