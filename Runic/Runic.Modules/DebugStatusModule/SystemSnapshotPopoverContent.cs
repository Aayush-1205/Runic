using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Read-only Phase 5 proof-of-life popover content displaying live immutable snapshots
/// from Media, Audio, Battery, Network, and Privacy services without any Win32 or SkiaSharp references.
/// </summary>
public sealed class SystemSnapshotPopoverContent : IPopoverContent
{
    private const float RowHeightDip = 26f;
    private const float HeaderHeightDip = 26f;
    private const float RowGapDip = 4f;
    private const float PreferredWidthDip = 310f;

    private readonly Func<MediaSnapshot> _getMedia;
    private readonly Func<AudioSnapshot> _getAudio;
    private readonly Func<BatterySnapshot> _getBattery;
    private readonly Func<NetworkSnapshot> _getNetwork;
    private readonly Func<PrivacySnapshot> _getPrivacy;

    public string Id => "debug.status.popover";

    public SystemSnapshotPopoverContent(
        Func<MediaSnapshot> getMedia,
        Func<AudioSnapshot> getAudio,
        Func<BatterySnapshot> getBattery,
        Func<NetworkSnapshot> getNetwork,
        Func<PrivacySnapshot> getPrivacy)
    {
        ArgumentNullException.ThrowIfNull(getMedia);
        ArgumentNullException.ThrowIfNull(getAudio);
        ArgumentNullException.ThrowIfNull(getBattery);
        ArgumentNullException.ThrowIfNull(getNetwork);
        ArgumentNullException.ThrowIfNull(getPrivacy);

        _getMedia = getMedia;
        _getAudio = getAudio;
        _getBattery = getBattery;
        _getNetwork = getNetwork;
        _getPrivacy = getPrivacy;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float height = HeaderHeightDip + (5 * RowHeightDip) + (4 * RowGapDip) + 4f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float titleFontDip = Math.Max(12f, tokens.BaseFontSizeDip + 0.5f);
        float rowFontDip = tokens.BaseFontSizeDip;

        float y = contentBoundsPx.Y;
        float headerHeightPx = HeaderHeightDip * dpi;
        context.DrawText("System Snapshot", contentBoundsPx.X, y + (headerHeightPx * 0.42f), tokens.TextPrimaryHex, 1f, titleFontDip, 600, false);

        y += headerHeightPx;
        float rowHeightPx = RowHeightDip * dpi;
        float gapPx = RowGapDip * dpi;

        MediaSnapshot media = _getMedia();
        AudioSnapshot audio = _getAudio();
        BatterySnapshot battery = _getBattery();
        NetworkSnapshot network = _getNetwork();
        PrivacySnapshot privacy = _getPrivacy();

        DrawRow(context, contentBoundsPx, y, rowHeightPx, "Media", FormatMedia(media), media.PlaybackState == MediaPlaybackState.Playing ? tokens.AccentHex : tokens.TextSecondaryHex, rowFontDip);
        y += rowHeightPx + gapPx;

        DrawRow(context, contentBoundsPx, y, rowHeightPx, "Audio", FormatAudio(audio), audio.IsAvailable && !audio.IsMuted ? tokens.AccentHex : tokens.AlertWarningHex, rowFontDip);
        y += rowHeightPx + gapPx;

        DrawRow(context, contentBoundsPx, y, rowHeightPx, "Battery", FormatBattery(battery), battery.HasBattery && battery.Percentage <= 20 && !battery.IsCharging ? tokens.AlertCriticalHex : tokens.AccentHex, rowFontDip);
        y += rowHeightPx + gapPx;

        DrawRow(context, contentBoundsPx, y, rowHeightPx, "Network", FormatNetwork(network), network.HasInternetAccess ? tokens.AccentHex : tokens.AlertWarningHex, rowFontDip);
        y += rowHeightPx + gapPx;

        bool anyPrivacy = privacy.IsMicrophoneInUse || privacy.IsCameraInUse;
        DrawRow(context, contentBoundsPx, y, rowHeightPx, "Privacy", FormatPrivacy(privacy), anyPrivacy ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, rowFontDip);
    }

    private static void DrawRow(
        IRenderContext context,
        RectF bounds,
        float rowY,
        float rowHeightPx,
        string label,
        string value,
        string dotHex,
        float fontSizeDip)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = rowY + (rowHeightPx * 0.5f);

        float dotRadiusPx = 3f * dpi;
        context.DrawCircle(bounds.X + dotRadiusPx, midY, dotRadiusPx, dotHex, 1f);

        float labelX = bounds.X + (12f * dpi);
        context.DrawText(label, labelX, midY, tokens.TextSecondaryHex, 0.90f, fontSizeDip, 500, false);

        float maxValWidthPx = Math.Max(40f * dpi, bounds.Width - (80f * dpi));
        string clipped = ClipText(context, value, maxValWidthPx, fontSizeDip, tokens.FontWeight, tokens.UseTabularNumerals);
        float valueWidthPx = context.MeasureTextWidth(clipped, fontSizeDip, tokens.FontWeight, tokens.UseTabularNumerals);
        float valueX = Math.Max(labelX + (62f * dpi), bounds.Right - valueWidthPx);

        context.DrawText(clipped, valueX, midY, tokens.TextPrimaryHex, 1f, fontSizeDip, tokens.FontWeight, tokens.UseTabularNumerals);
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

    private static string FormatMedia(MediaSnapshot m)
    {
        if (!m.IsAvailable)
        {
            return "Unavailable";
        }

        if (!m.HasSession || (string.IsNullOrWhiteSpace(m.Title) && string.IsNullOrWhiteSpace(m.Artist)))
        {
            return "No active session";
        }

        string label = string.IsNullOrWhiteSpace(m.Artist) ? m.Title : $"{m.Title} - {m.Artist}";
        return m.PlaybackState == MediaPlaybackState.Playing ? label : $"[{m.PlaybackState}] {label}";
    }

    private static string FormatAudio(AudioSnapshot a)
    {
        if (!a.IsAvailable)
        {
            return "Unavailable";
        }

        int pct = (int)Math.Round(a.VolumeScalar * 100f);
        string status = a.IsMuted ? "Muted" : string.Create(CultureInfo.InvariantCulture, $"{pct}%");
        return string.IsNullOrWhiteSpace(a.ActiveDeviceName) ? status : $"{status} · {a.ActiveDeviceName}";
    }

    private static string FormatBattery(BatterySnapshot b)
    {
        if (!b.HasBattery)
        {
            return b.IsOnAcPower ? "AC / Desktop" : "No battery";
        }

        string state = b.IsCharging ? "Charging" : (b.IsOnAcPower ? "Plugged in" : "On battery");
        return string.Create(CultureInfo.InvariantCulture, $"{b.Percentage}% · {state}");
    }

    private static string FormatNetwork(NetworkSnapshot n)
    {
        if (n.State == NetworkConnectionState.Disconnected)
        {
            return "Disconnected";
        }

        string label = n.State switch
        {
            NetworkConnectionState.Wifi => string.IsNullOrWhiteSpace(n.Ssid) ? "Wi-Fi" : $"Wi-Fi · {n.Ssid}",
            NetworkConnectionState.Ethernet => "Ethernet",
            _ => string.IsNullOrWhiteSpace(n.InterfaceName) ? "Connected" : n.InterfaceName,
        };

        if (n.SignalStrength.HasValue)
        {
            label = string.Create(CultureInfo.InvariantCulture, $"{label} ({n.SignalStrength.Value}%)");
        }

        return n.HasInternetAccess ? label : $"{label} (No net)";
    }

    private static string FormatPrivacy(PrivacySnapshot p)
    {
        if (!p.IsMicrophoneInUse && !p.IsCameraInUse)
        {
            return "Idle";
        }

        string sensors = (p.IsMicrophoneInUse, p.IsCameraInUse) switch
        {
            (true, true) => "Mic + Cam",
            (true, false) => "Mic active",
            _ => "Cam active",
        };

        return p.ActiveApps.Count == 0
            ? sensors
            : $"{sensors} ({string.Join(", ", p.ActiveApps)})";
    }
}
