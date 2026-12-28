using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.SystemModule;

/// <summary>
/// Redesigned Windows 11-inspired Control Center panel featuring a 3×2 rounded tile grid
/// (Wi-Fi, Bluetooth, Night Light, Battery Saver, Cast, Project) with smooth nested sub-pages
/// (← Back, title, refresh). Volume and Battery are intentionally excluded from this panel
/// and kept as standalone controls/flyouts.
/// </summary>
public sealed class QuickControlsPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 352f;
    private const float TileHeightDip = 58f;
    private const float TileGapDip = 8f;
    private const float HeaderHeightDip = 28f;
    private const float RowHeightDip = 38f;
    private const float RowGapDip = 5f;

    private readonly IControlCenterService? _controlCenter;
    private readonly INetworkService _networkService;
    private readonly IBluetoothBatteryService? _bluetoothBatteryService;
    private readonly IPowerActionService? _powerActionService;
    private readonly bool _showBluetoothBattery;
    private readonly Action? _requestPopoverInvalidate;

    private ControlCenterPageKind _activePage = ControlCenterPageKind.Home;
    private bool _refreshing;
    private bool _draggingWarmth;
    private string? _hoveredKey;

    private RectF _backBtnPx = RectF.Empty;
    private RectF _refreshBtnPx = RectF.Empty;
    private RectF _settingsLinkPx = RectF.Empty;
    private RectF _subTogglePx = RectF.Empty;
    private RectF _warmthTrackPx = RectF.Empty;
    private readonly List<TileHit> _tiles = [];
    private readonly List<RowHit> _rows = [];
    private readonly List<(RectF Bounds, PowerModeKind Mode)> _powerModes = [];

    public string Id => SystemStatusModule.ControlCenterPopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public QuickControlsPopoverContent(
        IControlCenterService? controlCenter,
        INetworkService networkService,
        IBatteryService batteryService,
        IBluetoothBatteryService? bluetoothBatteryService = null,
        IPowerActionService? powerActionService = null,
        bool showBluetoothBattery = true,
        Action? requestPopoverInvalidate = null)
    {
        ArgumentNullException.ThrowIfNull(networkService);
        ArgumentNullException.ThrowIfNull(batteryService);

        _ = batteryService;
        _controlCenter = controlCenter;
        _networkService = networkService;
        _bluetoothBatteryService = bluetoothBatteryService;
        _powerActionService = powerActionService;
        _showBluetoothBattery = showBluetoothBattery;
        _requestPopoverInvalidate = requestPopoverInvalidate;
    }

    public void OnOpened()
    {
        _activePage = ControlCenterPageKind.Home;
        TriggerRefresh(ControlCenterPageKind.Home);
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float height = _activePage switch
        {
            ControlCenterPageKind.Home => (TileHeightDip * 3f) + (TileGapDip * 2f) + (HasStatusMessage() ? 22f : 4f),
            ControlCenterPageKind.Wifi => HeaderHeightDip + 8f + (Math.Max(2, Math.Min(6, GetWifiNetworks().Count)) * (RowHeightDip + RowGapDip)) + 30f,
            ControlCenterPageKind.Bluetooth => HeaderHeightDip + 8f + (Math.Max(2, Math.Min(6, GetBluetoothDevices().Count)) * (RowHeightDip + RowGapDip)) + 30f,
            ControlCenterPageKind.NightLight => HeaderHeightDip + 126f,
            ControlCenterPageKind.BatterySaver => HeaderHeightDip + 132f,
            ControlCenterPageKind.Cast => HeaderHeightDip + 8f + (Math.Max(2, Math.Min(4, GetCastTargets().Count)) * (RowHeightDip + RowGapDip)) + 30f,
            ControlCenterPageKind.Project => HeaderHeightDip + 10f + (4 * (RowHeightDip + RowGapDip)) + 6f,
            _ => 210f,
        };

        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _tiles.Clear();
        _rows.Clear();
        _powerModes.Clear();
        _backBtnPx = RectF.Empty;
        _refreshBtnPx = RectF.Empty;
        _settingsLinkPx = RectF.Empty;
        _subTogglePx = RectF.Empty;
        _warmthTrackPx = RectF.Empty;

        if (_activePage == ControlCenterPageKind.Home)
        {
            RenderHomeGrid(context, contentBoundsPx);
            return;
        }

        float bodyY = RenderSubHeader(context, contentBoundsPx);
        RectF body = new(contentBoundsPx.X, bodyY, contentBoundsPx.Width, Math.Max(0f, contentBoundsPx.Bottom - bodyY));

        switch (_activePage)
        {
            case ControlCenterPageKind.Wifi:
                RenderWifiPage(context, body);
                break;
            case ControlCenterPageKind.Bluetooth:
                RenderBluetoothPage(context, body);
                break;
            case ControlCenterPageKind.NightLight:
                RenderNightLightPage(context, body);
                break;
            case ControlCenterPageKind.BatterySaver:
                RenderBatterySaverPage(context, body);
                break;
            case ControlCenterPageKind.Cast:
                RenderCastPage(context, body);
                break;
            case ControlCenterPageKind.Project:
                RenderProjectPage(context, body);
                break;
        }
    }

    private void RenderHomeGrid(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        ControlCenterSnapshot snap = _controlCenter?.Current ?? ControlCenterSnapshot.Empty;
        NetworkSnapshot net = _networkService.Current;

        float gap = TileGapDip * dpi;
        float tileW = (bounds.Width - gap) * 0.5f;
        float tileH = TileHeightDip * dpi;

        bool wifiOn = _controlCenter is not null ? snap.WifiEnabled : net.State == NetworkConnectionState.Wifi;
        string wifiSub = wifiOn
            ? (string.IsNullOrWhiteSpace(net.Ssid) ? (net.State == NetworkConnectionState.Ethernet ? "Ethernet" : "On") : net.Ssid)
            : (net.State == NetworkConnectionState.Ethernet ? "Ethernet" : "Off");

        int btCount = Math.Max(snap.ConnectedBluetoothCount, _showBluetoothBattery ? (_bluetoothBatteryService?.Current.Devices.Count ?? 0) : 0);
        bool btOn = snap.BluetoothEnabled || btCount > 0;
        string btSub = btOn
            ? (btCount > 0 ? string.Create(CultureInfo.InvariantCulture, $"{btCount} connected") : "Ready")
            : "Off";

        string nightSub = snap.NightLightEnabled
            ? string.Create(CultureInfo.InvariantCulture, $"Warmth {snap.NightLightWarmthPercent}%")
            : "Off";

        string saverSub = snap.BatterySaverEnabled
            ? "Power saver"
            : snap.PowerMode switch
            {
                PowerModeKind.Battery => "Best battery",
                PowerModeKind.Performance => "Performance",
                _ => "Balanced",
            };

        string castSub = snap.CastTargets.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{snap.CastTargets.Count} displays")
            : "Wireless display";

        string projectSub = snap.ProjectMode switch
        {
            ProjectModeKind.Duplicate => "Duplicate",
            ProjectModeKind.Extend => "Extend",
            ProjectModeKind.SecondScreenOnly => "Second only",
            _ => "PC only",
        };

        DrawControlTile(context, new RectF(bounds.X, bounds.Y, tileW, tileH), ControlCenterPageKind.Wifi, "Wi-Fi", wifiSub, wifiOn, toggleable: true, hasChevron: true);
        DrawControlTile(context, new RectF(bounds.X + tileW + gap, bounds.Y, tileW, tileH), ControlCenterPageKind.Bluetooth, "Bluetooth", btSub, btOn, toggleable: true, hasChevron: true);

        float r2Y = bounds.Y + tileH + gap;
        DrawControlTile(context, new RectF(bounds.X, r2Y, tileW, tileH), ControlCenterPageKind.NightLight, "Night Light", nightSub, snap.NightLightEnabled, toggleable: true, hasChevron: true);
        DrawControlTile(context, new RectF(bounds.X + tileW + gap, r2Y, tileW, tileH), ControlCenterPageKind.BatterySaver, "Battery Saver", saverSub, snap.BatterySaverEnabled, toggleable: true, hasChevron: true);

        float r3Y = r2Y + tileH + gap;
        DrawControlTile(context, new RectF(bounds.X, r3Y, tileW, tileH), ControlCenterPageKind.Cast, "Cast", castSub, false, toggleable: false, hasChevron: true);
        DrawControlTile(context, new RectF(bounds.X + tileW + gap, r3Y, tileW, tileH), ControlCenterPageKind.Project, "Project", projectSub, snap.ProjectMode != ProjectModeKind.PcScreenOnly, toggleable: false, hasChevron: true);

        if (!string.IsNullOrWhiteSpace(snap.StatusMessage))
        {
            float msgY = r3Y + tileH + (11f * dpi);
            string clipped = ClipText(context, snap.StatusMessage, bounds.Width, Math.Max(9f, tokens.BaseFontSizeDip - 2.5f), 500);
            context.DrawText(clipped, bounds.X + (2f * dpi), msgY, tokens.TextSecondaryHex, 0.78f, Math.Max(9f, tokens.BaseFontSizeDip - 2.5f), 500, false);
        }
    }

    private void DrawControlTile(
        IRenderContext context,
        RectF rect,
        ControlCenterPageKind kind,
        string title,
        string subtitle,
        bool isActive,
        bool toggleable,
        bool hasChevron)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;

        string tileKey = string.Create(CultureInfo.InvariantCulture, $"tile:{kind}");
        string chevKey = string.Create(CultureInfo.InvariantCulture, $"chev:{kind}");
        bool hotTile = string.Equals(_hoveredKey, tileKey, StringComparison.Ordinal);
        bool hotChev = string.Equals(_hoveredKey, chevKey, StringComparison.Ordinal);

        string bgHex = isActive ? tokens.AccentHex : tokens.BorderColorHex;
        float bgAlpha = isActive
            ? (hotTile ? 0.34f : 0.24f)
            : (hotTile ? 0.17f : 0.11f);
        context.DrawRoundedRect(rect, 11f * dpi, bgHex, bgAlpha);
        context.DrawRoundedRectStroke(rect, 11f * dpi, Math.Max(1f, dpi), isActive ? tokens.AccentHex : tokens.BorderColorHex, isActive ? 0.52f : 0.18f);

        // Right chevron split zone
        RectF chevronRect = RectF.Empty;
        float textRight = rect.Right - (10f * dpi);
        if (hasChevron)
        {
            float chevW = 28f * dpi;
            chevronRect = new RectF(rect.Right - chevW, rect.Y, chevW, rect.Height);
            if (toggleable)
            {
                context.DrawLine(chevronRect.X, rect.Y + (12f * dpi), chevronRect.X, rect.Bottom - (12f * dpi), Math.Max(1f, dpi), isActive ? tokens.AccentHex : tokens.BorderColorHex, isActive ? 0.35f : 0.18f);
            }

            if (hotChev)
            {
                context.DrawRoundedRect(new RectF(chevronRect.X + (2f * dpi), rect.Y + (4f * dpi), chevW - (6f * dpi), rect.Height - (8f * dpi)), 7f * dpi, tokens.BorderColorHex, 0.18f);
            }

            ModuleVectorIcons.DrawChevronRight(
                context,
                chevronRect.X + (chevW * 0.5f),
                rect.Y + (rect.Height * 0.5f),
                11f * dpi,
                isActive ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
                isActive ? 0.94f : 0.78f);
            textRight = chevronRect.X - (4f * dpi);
        }

        // Geometric icon circle
        float iconR = 12f * dpi;
        float iconCx = rect.X + (20f * dpi);
        float iconCy = rect.Y + (rect.Height * 0.5f);
        context.DrawCircle(iconCx, iconCy, iconR, isActive ? tokens.AccentHex : tokens.BorderColorHex, isActive ? 0.92f : 0.22f);
        string activeIconHex = IsBrightHex(tokens.AccentHex) ? "#14120C" : "#FFFFFF";
        DrawTileIcon(context, kind, iconCx, iconCy, 11f * dpi, isActive ? activeIconHex : tokens.TextPrimaryHex);

        // Title + subtitle
        float textX = iconCx + iconR + (9f * dpi);
        float maxTextW = Math.Max(20f * dpi, textRight - textX);
        string titleClip = ClipText(context, title, maxTextW, font - 0.8f, 600);
        string subClip = ClipText(context, subtitle, maxTextW, Math.Max(9f, font - 2.6f), 400);

        context.DrawText(titleClip, textX, rect.Y + (rect.Height * 0.36f), tokens.TextPrimaryHex, 0.98f, font - 0.8f, 600, false);
        context.DrawText(subClip, textX, rect.Y + (rect.Height * 0.67f), isActive ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, isActive ? 0.82f : 0.70f, Math.Max(9f, font - 2.6f), 400, false);

        RectF mainHit = toggleable && !chevronRect.IsEmpty
            ? new RectF(rect.X, rect.Y, chevronRect.X - rect.X, rect.Height)
            : rect;
        _tiles.Add(new TileHit(mainHit, chevronRect, kind, toggleable));
    }

    private float RenderSubHeader(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float h = HeaderHeightDip * dpi;

        _backBtnPx = new RectF(bounds.X, bounds.Y, 26f * dpi, h - (2f * dpi));
        bool backHot = string.Equals(_hoveredKey, "back", StringComparison.Ordinal);
        context.DrawRoundedRect(_backBtnPx, 7f * dpi, tokens.BorderColorHex, backHot ? 0.24f : 0.12f);
        ModuleVectorIcons.DrawArrowLeft(context, _backBtnPx.X + (_backBtnPx.Width * 0.5f), _backBtnPx.Y + (_backBtnPx.Height * 0.5f), 12f * dpi, tokens.TextPrimaryHex, 0.96f);

        string title = _activePage switch
        {
            ControlCenterPageKind.Wifi => "Wi-Fi",
            ControlCenterPageKind.Bluetooth => "Bluetooth",
            ControlCenterPageKind.NightLight => "Night Light",
            ControlCenterPageKind.BatterySaver => "Battery Saver",
            ControlCenterPageKind.Cast => "Cast",
            ControlCenterPageKind.Project => "Project",
            _ => "Control Center",
        };
        context.DrawText(title, _backBtnPx.Right + (9f * dpi), _backBtnPx.Y + (_backBtnPx.Height * 0.5f), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        bool canRefresh = _activePage is ControlCenterPageKind.Wifi or ControlCenterPageKind.Bluetooth or ControlCenterPageKind.Cast;
        if (canRefresh)
        {
            _refreshBtnPx = new RectF(bounds.Right - (26f * dpi), bounds.Y, 26f * dpi, h - (2f * dpi));
            bool refHot = string.Equals(_hoveredKey, "refresh", StringComparison.Ordinal);
            context.DrawRoundedRect(_refreshBtnPx, 7f * dpi, tokens.BorderColorHex, refHot ? 0.24f : 0.12f);
            ModuleVectorIcons.DrawRefresh(context, _refreshBtnPx.X + (_refreshBtnPx.Width * 0.5f), _refreshBtnPx.Y + (_refreshBtnPx.Height * 0.5f), 12f * dpi, _refreshing ? tokens.AccentHex : tokens.TextSecondaryHex, 0.95f);
        }

        context.DrawLine(bounds.X, bounds.Y + h + (2f * dpi), bounds.Right, bounds.Y + h + (2f * dpi), Math.Max(1f, dpi), tokens.BorderColorHex, 0.16f);
        return bounds.Y + h + (8f * dpi);
    }

    private void RenderWifiPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = bounds.Y;

        List<WifiNetworkInfo> nets = GetWifiNetworks();
        if (nets.Count == 0)
        {
            string msg = _refreshing ? "Scanning Wi-Fi networks…" : "No Wi-Fi networks found";
            context.DrawText(msg, bounds.X + (4f * dpi), y + (22f * dpi), tokens.TextSecondaryHex, 0.78f, font - 1f, 400, false);
            y += (RowHeightDip + RowGapDip) * 1.5f * dpi;
        }
        else
        {
            int count = Math.Min(6, nets.Count);
            for (int i = 0; i < count; i++)
            {
                WifiNetworkInfo net = nets[i];
                RectF row = new(bounds.X, y, bounds.Width, RowHeightDip * dpi);
                bool hot = string.Equals(_hoveredKey, string.Create(CultureInfo.InvariantCulture, $"row:{i}"), StringComparison.Ordinal);
                context.DrawRoundedRect(row, 8f * dpi, net.IsConnected ? tokens.AccentHex : tokens.BorderColorHex, net.IsConnected ? 0.22f : (hot ? 0.16f : 0.08f));

                DrawSignalBars(context, row.X + (10f * dpi), row.Y + (row.Height * 0.5f), 12f * dpi, net.SignalStrength, net.IsConnected ? tokens.AccentHex : tokens.TextPrimaryHex);
                float nameX = row.X + (30f * dpi);
                string badge = net.IsConnected ? "Disconnect" : "Connect";
                float btnW = 68f * dpi;
                RectF actionRect = new(row.Right - btnW - (6f * dpi), row.Y + (7f * dpi), btnW, row.Height - (14f * dpi));
                context.DrawRoundedRect(actionRect, 6f * dpi, net.IsConnected ? tokens.BorderColorHex : tokens.AccentHex, net.IsConnected ? 0.20f : 0.26f);
                float bw = context.MeasureTextWidth(badge, Math.Max(9f, font - 2.4f), 600, false);
                context.DrawText(badge, actionRect.X + ((btnW - bw) * 0.5f), actionRect.Y + (actionRect.Height * 0.5f), net.IsConnected ? tokens.TextPrimaryHex : tokens.AccentHex, 0.96f, Math.Max(9f, font - 2.4f), 600, false);

                float maxW = Math.Max(32f * dpi, actionRect.X - nameX - (8f * dpi));
                string ssid = ClipText(context, net.Ssid, maxW, font - 0.8f, net.IsConnected ? 600 : 500);
                context.DrawText(ssid, nameX, row.Y + (row.Height * 0.36f), tokens.TextPrimaryHex, 0.96f, font - 0.8f, net.IsConnected ? 600 : 500, false);
                string sub = net.IsConnected
                    ? "Connected"
                    : string.Create(CultureInfo.InvariantCulture, $"{(net.IsSecured ? "Secured" : "Open")} · {net.SignalStrength}%");
                context.DrawText(sub, nameX, row.Y + (row.Height * 0.69f), net.IsConnected ? tokens.AccentHex : tokens.TextSecondaryHex, net.IsConnected ? 0.90f : 0.72f, Math.Max(9f, font - 2.6f), 400, true);

                _rows.Add(new RowHit(row, actionRect, net.Ssid, net.IsConnected));
                y += (RowHeightDip + RowGapDip) * dpi;
            }
        }

        RenderSettingsFooter(context, bounds.X, Math.Min(bounds.Bottom - (22f * dpi), y + (2f * dpi)), bounds.Width, "Open Wi-Fi Settings");
    }

    private void RenderBluetoothPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = bounds.Y;

        List<BluetoothDeviceInfo> devices = GetBluetoothDevices();
        if (devices.Count == 0)
        {
            string msg = _refreshing ? "Loading paired devices…" : "No paired Bluetooth devices";
            context.DrawText(msg, bounds.X + (4f * dpi), y + (22f * dpi), tokens.TextSecondaryHex, 0.78f, font - 1f, 400, false);
            y += (RowHeightDip + RowGapDip) * 1.5f * dpi;
        }
        else
        {
            int count = Math.Min(6, devices.Count);
            for (int i = 0; i < count; i++)
            {
                BluetoothDeviceInfo dev = devices[i];
                RectF row = new(bounds.X, y, bounds.Width, RowHeightDip * dpi);
                bool hot = string.Equals(_hoveredKey, string.Create(CultureInfo.InvariantCulture, $"row:{i}"), StringComparison.Ordinal);
                context.DrawRoundedRect(row, 8f * dpi, dev.IsConnected ? tokens.AccentHex : tokens.BorderColorHex, dev.IsConnected ? 0.20f : (hot ? 0.16f : 0.08f));

                float dotCx = row.X + (15f * dpi);
                float dotCy = row.Y + (row.Height * 0.5f);
                context.DrawCircle(dotCx, dotCy, 9f * dpi, dev.IsConnected ? tokens.AccentHex : tokens.BorderColorHex, dev.IsConnected ? 0.30f : 0.16f);
                string btColor = dev.IsConnected ? tokens.AccentHex : tokens.TextSecondaryHex;
                switch (dev.Category)
                {
                    case "Audio":
                        ModuleVectorIcons.DrawAudioDevice(context, dotCx, dotCy, 11f * dpi, btColor, 0.96f);
                        break;
                    case "Input":
                        ModuleVectorIcons.DrawInputDevice(context, dotCx, dotCy, 11f * dpi, btColor, 0.96f);
                        break;
                    case "Controller":
                        ModuleVectorIcons.DrawControllerDevice(context, dotCx, dotCy, 11f * dpi, btColor, 0.96f);
                        break;
                    default:
                        context.DrawCircle(dotCx, dotCy, 3f * dpi, btColor, 0.92f);
                        break;
                }

                string btnText = dev.IsConnected ? "Disconnect" : "Connect";
                float btnW = 68f * dpi;
                RectF actionRect = new(row.Right - btnW - (6f * dpi), row.Y + (7f * dpi), btnW, row.Height - (14f * dpi));
                context.DrawRoundedRect(actionRect, 6f * dpi, tokens.BorderColorHex, 0.18f);
                float bw = context.MeasureTextWidth(btnText, Math.Max(9f, font - 2.4f), 600, false);
                context.DrawText(btnText, actionRect.X + ((btnW - bw) * 0.5f), actionRect.Y + (actionRect.Height * 0.5f), tokens.TextPrimaryHex, 0.90f, Math.Max(9f, font - 2.4f), 600, false);

                float nameX = row.X + (31f * dpi);
                float maxW = Math.Max(32f * dpi, actionRect.X - nameX - (8f * dpi));
                string name = ClipText(context, dev.Name, maxW, font - 0.8f, dev.IsConnected ? 600 : 500);
                context.DrawText(name, nameX, row.Y + (row.Height * 0.36f), tokens.TextPrimaryHex, 0.96f, font - 0.8f, dev.IsConnected ? 600 : 500, false);

                string sub = dev.BatteryPercent.HasValue
                    ? string.Create(CultureInfo.InvariantCulture, $"{(dev.IsConnected ? "Connected" : "Paired")} · {dev.BatteryPercent.Value}%")
                    : (dev.IsConnected ? "Connected" : "Paired");
                context.DrawText(sub, nameX, row.Y + (row.Height * 0.69f), dev.IsConnected ? tokens.AccentHex : tokens.TextSecondaryHex, dev.IsConnected ? 0.88f : 0.70f, Math.Max(9f, font - 2.6f), 400, true);

                _rows.Add(new RowHit(row, actionRect, dev.Id, dev.IsConnected));
                y += (RowHeightDip + RowGapDip) * dpi;
            }
        }

        RenderSettingsFooter(context, bounds.X, Math.Min(bounds.Bottom - (22f * dpi), y + (2f * dpi)), bounds.Width, "Open Bluetooth Settings");
    }

    private void RenderNightLightPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        ControlCenterSnapshot snap = _controlCenter?.Current ?? ControlCenterSnapshot.Empty;
        float y = bounds.Y;

        _subTogglePx = RenderToggleCard(context, new RectF(bounds.X, y, bounds.Width, 38f * dpi), "Night Light", snap.NightLightEnabled ? "Enabled" : "Off", snap.NightLightEnabled);
        y += 50f * dpi;

        context.DrawText("Warmth strength", bounds.X, y + (8f * dpi), tokens.TextPrimaryHex, 0.92f, font - 1f, 500, false);
        string pct = string.Create(CultureInfo.InvariantCulture, $"{snap.NightLightWarmthPercent}%");
        float pw = context.MeasureTextWidth(pct, font - 1f, 600, true);
        context.DrawText(pct, bounds.Right - pw, y + (8f * dpi), tokens.AlertWarningHex, 0.95f, font - 1f, 600, true);
        y += 22f * dpi;

        _warmthTrackPx = new RectF(bounds.X, y, bounds.Width, 24f * dpi);
        float trackH = 6f * dpi;
        float trackY = y + ((_warmthTrackPx.Height - trackH) * 0.5f);
        context.DrawRoundedRect(new RectF(bounds.X, trackY, bounds.Width, trackH), trackH * 0.5f, tokens.BorderColorHex, 0.24f);
        float fillW = bounds.Width * Math.Clamp(snap.NightLightWarmthPercent / 100f, 0f, 1f);
        if (fillW > 1f)
        {
            context.DrawRoundedRect(new RectF(bounds.X, trackY, fillW, trackH), trackH * 0.5f, tokens.AlertWarningHex, snap.NightLightEnabled ? 0.96f : 0.45f);
        }

        context.DrawCircle(bounds.X + fillW, y + (_warmthTrackPx.Height * 0.5f), 7f * dpi, tokens.TextPrimaryHex, 1f);
        y += 32f * dpi;

        RenderSettingsFooter(context, bounds.X, y, bounds.Width, "Schedule in Settings (ms-settings:nightlight)");
    }

    private void RenderBatterySaverPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        ControlCenterSnapshot snap = _controlCenter?.Current ?? ControlCenterSnapshot.Empty;
        float y = bounds.Y;

        _subTogglePx = RenderToggleCard(context, new RectF(bounds.X, y, bounds.Width, 38f * dpi), "Battery Saver", snap.BatterySaverEnabled ? "On" : "Off", snap.BatterySaverEnabled);
        y += 50f * dpi;

        context.DrawText("POWER MODE", bounds.X, y + (6f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(9f, font - 2.6f), 600, false);
        y += 18f * dpi;

        float segGap = 6f * dpi;
        float segW = (bounds.Width - (segGap * 2f)) / 3f;
        PowerModeKind[] modes = [PowerModeKind.Battery, PowerModeKind.Balanced, PowerModeKind.Performance];
        string[] labels = ["Battery", "Balanced", "Performance"];

        for (int i = 0; i < 3; i++)
        {
            RectF seg = new(bounds.X + (i * (segW + segGap)), y, segW, 30f * dpi);
            bool active = snap.PowerMode == modes[i];
            context.DrawRoundedRect(seg, 8f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.28f : 0.12f);
            context.DrawRoundedRectStroke(seg, 8f * dpi, Math.Max(1f, dpi), active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.56f : 0.18f);
            float lw = context.MeasureTextWidth(labels[i], Math.Max(9f, font - 2f), active ? 600 : 500, false);
            context.DrawText(labels[i], seg.X + ((segW - lw) * 0.5f), seg.Y + (seg.Height * 0.5f), active ? tokens.AccentHex : tokens.TextPrimaryHex, active ? 1f : 0.85f, Math.Max(9f, font - 2f), active ? 600 : 500, false);
            _powerModes.Add((seg, modes[i]));
        }

        y += 40f * dpi;
        RenderSettingsFooter(context, bounds.X, y, bounds.Width, "Open Power & Battery Settings");
    }

    private void RenderCastPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = bounds.Y;

        List<CastTargetInfo> targets = GetCastTargets();
        if (targets.Count == 0)
        {
            string msg = _refreshing ? "Looking for wireless displays…" : "No nearby cast displays found";
            context.DrawText(msg, bounds.X + (4f * dpi), y + (22f * dpi), tokens.TextSecondaryHex, 0.78f, font - 1f, 400, false);
            y += (RowHeightDip + RowGapDip) * 1.5f * dpi;
        }
        else
        {
            int count = Math.Min(4, targets.Count);
            for (int i = 0; i < count; i++)
            {
                CastTargetInfo t = targets[i];
                RectF row = new(bounds.X, y, bounds.Width, RowHeightDip * dpi);
                context.DrawRoundedRect(row, 8f * dpi, t.IsConnected ? tokens.AccentHex : tokens.BorderColorHex, t.IsConnected ? 0.18f : 0.08f);
                string name = ClipText(context, t.Name, row.Width - (88f * dpi), font - 0.8f, 500);
                context.DrawText(name, row.X + (12f * dpi), row.Y + (row.Height * 0.38f), tokens.TextPrimaryHex, 0.96f, font - 0.8f, 500, false);
                context.DrawText(t.Kind, row.X + (12f * dpi), row.Y + (row.Height * 0.70f), tokens.TextSecondaryHex, 0.70f, Math.Max(9f, font - 2.6f), 400, false);

                float btnW = 60f * dpi;
                RectF actionRect = new(row.Right - btnW - (6f * dpi), row.Y + (7f * dpi), btnW, row.Height - (14f * dpi));
                context.DrawRoundedRect(actionRect, 6f * dpi, tokens.AccentHex, 0.22f);
                float cw = context.MeasureTextWidth("Cast", Math.Max(9f, font - 2.4f), 600, false);
                context.DrawText("Cast", actionRect.X + ((btnW - cw) * 0.5f), actionRect.Y + (actionRect.Height * 0.5f), tokens.AccentHex, 0.98f, Math.Max(9f, font - 2.4f), 600, false);
                _rows.Add(new RowHit(row, actionRect, t.Id, t.IsConnected));
                y += (RowHeightDip + RowGapDip) * dpi;
            }
        }

        RenderSettingsFooter(context, bounds.X, Math.Min(bounds.Bottom - (22f * dpi), y + (2f * dpi)), bounds.Width, "Open Cast & Connected Devices");
    }

    private void RenderProjectPage(IRenderContext context, RectF bounds)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        ControlCenterSnapshot snap = _controlCenter?.Current ?? ControlCenterSnapshot.Empty;
        float y = bounds.Y;

        (ProjectModeKind Mode, string Title, string Desc)[] options =
        [
            (ProjectModeKind.PcScreenOnly, "PC screen only", "Show only on primary display"),
            (ProjectModeKind.Duplicate, "Duplicate", "Mirror primary screen"),
            (ProjectModeKind.Extend, "Extend", "Span desktop across displays"),
            (ProjectModeKind.SecondScreenOnly, "Second screen only", "Show only on external display"),
        ];

        for (int i = 0; i < options.Length; i++)
        {
            var opt = options[i];
            bool active = snap.ProjectMode == opt.Mode;
            RectF row = new(bounds.X, y, bounds.Width, RowHeightDip * dpi);
            context.DrawRoundedRect(row, 8f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.24f : 0.08f);
            context.DrawRoundedRectStroke(row, 8f * dpi, Math.Max(1f, dpi), active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.52f : 0.14f);

            DrawProjectIcon(context, row.X + (12f * dpi), row.Y + (row.Height * 0.5f), opt.Mode, active ? tokens.AccentHex : tokens.TextSecondaryHex);
            context.DrawText(opt.Title, row.X + (36f * dpi), row.Y + (row.Height * 0.36f), tokens.TextPrimaryHex, 0.98f, font - 0.8f, active ? 600 : 500, false);
            context.DrawText(opt.Desc, row.X + (36f * dpi), row.Y + (row.Height * 0.69f), tokens.TextSecondaryHex, 0.72f, Math.Max(9f, font - 2.6f), 400, false);

            if (active)
            {
                context.DrawCircle(row.Right - (14f * dpi), row.Y + (row.Height * 0.5f), 3.5f * dpi, tokens.AccentHex, 1f);
            }

            _rows.Add(new RowHit(row, row, ((int)opt.Mode).ToString(CultureInfo.InvariantCulture), active));
            y += (RowHeightDip + RowGapDip) * dpi;
        }
    }

    private static RectF RenderToggleCard(IRenderContext context, RectF rect, string label, string state, bool enabled)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);

        if (isStoneCore)
        {
            context.DrawRoundedRect(rect, 9f * dpi, enabled ? "#4D7C0F" : tokens.BorderColorHex, enabled ? 0.26f : 0.12f);
            context.DrawRoundedRectStroke(rect, 9f * dpi, Math.Max(1f, dpi), enabled ? "#65A30D" : "#4A524C", enabled ? 0.62f : 0.36f);
        }
        else
        {
            context.DrawRoundedRect(rect, 9f * dpi, enabled ? tokens.AccentHex : tokens.BorderColorHex, enabled ? 0.22f : 0.10f);
        }

        context.DrawText(label, rect.X + (12f * dpi), rect.Y + (rect.Height * 0.5f), tokens.TextPrimaryHex, 0.98f, font - 0.5f, 600, false);

        float pillW = 36f * dpi;
        float pillH = 20f * dpi;
        RectF pill = new(rect.Right - pillW - (10f * dpi), rect.Y + ((rect.Height - pillH) * 0.5f), pillW, pillH);
        if (isStoneCore)
        {
            context.DrawRoundedRect(pill, pillH * 0.5f, enabled ? "#65A30D" : "#0F1110", enabled ? 0.96f : 0.90f);
            context.DrawRoundedRectStroke(pill, pillH * 0.5f, Math.Max(1f, dpi), enabled ? "#84CC16" : "#4E5650", enabled ? 0.72f : 0.90f);
        }
        else
        {
            context.DrawRoundedRect(pill, pillH * 0.5f, enabled ? tokens.AccentHex : tokens.BorderColorHex, enabled ? 0.92f : 0.30f);
        }

        float knobX = enabled ? pill.Right - (pillH * 0.5f) : pill.X + (pillH * 0.5f);
        string knobHex = isStoneCore ? (enabled ? "#E5E7E3" : "#A3AAA2") : "#FFFFFF";
        context.DrawCircle(knobX, pill.Y + (pillH * 0.5f), pillH * 0.34f, knobHex, 0.98f);

        float sw = context.MeasureTextWidth(state, Math.Max(9f, font - 2.2f), 500, false);
        string stateHex = isStoneCore
            ? (enabled ? "#84CC16" : tokens.TextSecondaryHex)
            : (enabled ? tokens.AccentHex : tokens.TextSecondaryHex);
        context.DrawText(state, pill.X - sw - (8f * dpi), rect.Y + (rect.Height * 0.5f), stateHex, 0.92f, Math.Max(9f, font - 2.2f), 500, false);
        return rect;
    }

    private void RenderSettingsFooter(IRenderContext context, float x, float y, float width, string label)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = Math.Max(9.5f, tokens.BaseFontSizeDip - 2f);
        _settingsLinkPx = new RectF(x, y, width, 24f * dpi);
        bool hot = string.Equals(_hoveredKey, "settings", StringComparison.Ordinal);
        context.DrawRoundedRect(_settingsLinkPx, 7f * dpi, tokens.BorderColorHex, hot ? 0.16f : 0.08f);
        float lw = context.MeasureTextWidth(label, font, 500, false);
        context.DrawText(label, x + ((width - lw) * 0.5f), y + (12f * dpi), hot ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, 0.88f, font, 500, false);
    }

    public bool IsInteractiveAt(float x, float y)
    {
        if (Contains(_backBtnPx, x, y)
            || Contains(_refreshBtnPx, x, y)
            || Contains(_settingsLinkPx, x, y)
            || Contains(_subTogglePx, x, y)
            || Contains(_warmthTrackPx, x, y))
        {
            return true;
        }

        for (int i = 0; i < _tiles.Count; i++)
        {
            if (Contains(_tiles[i].MainRect, x, y) || Contains(_tiles[i].ChevronRect, x, y))
            {
                return true;
            }
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            if (Contains(_rows[i].RowRect, x, y) || Contains(_rows[i].ActionRect, x, y))
            {
                return true;
            }
        }

        for (int i = 0; i < _powerModes.Count; i++)
        {
            if (Contains(_powerModes[i].Bounds, x, y))
            {
                return true;
            }
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            if (_draggingWarmth && _activePage == ControlCenterPageKind.NightLight)
            {
                ApplyWarmthFromX(input.X);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            string? hit = FindHoverKey(input.X, input.Y);
            if (!string.Equals(hit, _hoveredKey, StringComparison.Ordinal))
            {
                _hoveredKey = hit;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            _draggingWarmth = false;
            if (_hoveredKey is not null)
            {
                _hoveredKey = null;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            _draggingWarmth = false;
            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (_activePage == ControlCenterPageKind.Home)
        {
            for (int i = 0; i < _tiles.Count; i++)
            {
                TileHit tile = _tiles[i];
                if (Contains(tile.ChevronRect, input.X, input.Y) || (!tile.Toggleable && Contains(tile.MainRect, input.X, input.Y)))
                {
                    NavigateTo(tile.Kind);
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }

                if (tile.Toggleable && Contains(tile.MainRect, input.X, input.Y))
                {
                    ToggleTile(tile.Kind);
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }

            return default;
        }

        if (Contains(_backBtnPx, input.X, input.Y))
        {
            _activePage = ControlCenterPageKind.Home;
            _hoveredKey = null;
            _requestPopoverInvalidate?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_refreshBtnPx, input.X, input.Y))
        {
            TriggerRefresh(_activePage);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_settingsLinkPx, input.X, input.Y))
        {
            if (_controlCenter is not null)
            {
                _ = _controlCenter.OpenSettingsPage(_activePage, out _);
            }
            else if (_activePage == ControlCenterPageKind.NightLight)
            {
                _ = _powerActionService?.Execute(PowerActionKind.OpenNightLightSettings, out _);
            }

            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        if (_activePage == ControlCenterPageKind.NightLight)
        {
            if (Contains(_subTogglePx, input.X, input.Y) && _controlCenter is not null)
            {
                _ = _controlCenter.SetNightLightEnabled(!_controlCenter.Current.NightLightEnabled, out _);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_warmthTrackPx, input.X, input.Y))
            {
                _draggingWarmth = true;
                ApplyWarmthFromX(input.X);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }
        else if (_activePage == ControlCenterPageKind.BatterySaver)
        {
            if (Contains(_subTogglePx, input.X, input.Y) && _controlCenter is not null)
            {
                _ = _controlCenter.SetBatterySaverEnabled(!_controlCenter.Current.BatterySaverEnabled, out _);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            for (int i = 0; i < _powerModes.Count; i++)
            {
                if (Contains(_powerModes[i].Bounds, input.X, input.Y) && _controlCenter is not null)
                {
                    _ = _controlCenter.SetPowerMode(_powerModes[i].Mode, out _);
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }
        }
        else
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                RowHit row = _rows[i];
                if (!Contains(row.RowRect, input.X, input.Y))
                {
                    continue;
                }

                HandleRowClick(row);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private void NavigateTo(ControlCenterPageKind page)
    {
        _activePage = page;
        _hoveredKey = null;
        TriggerRefresh(page);
        _requestPopoverInvalidate?.Invoke();
    }

    private void ToggleTile(ControlCenterPageKind kind)
    {
        if (_controlCenter is null)
        {
            if (kind == ControlCenterPageKind.NightLight)
            {
                _ = _powerActionService?.Execute(PowerActionKind.OpenNightLightSettings, out _);
            }

            return;
        }

        ControlCenterSnapshot cur = _controlCenter.Current;
        switch (kind)
        {
            case ControlCenterPageKind.Wifi:
                _ = Task.Run(async () =>
                {
                    _ = await _controlCenter.SetWifiEnabledAsync(!cur.WifiEnabled).ConfigureAwait(false);
                    _requestPopoverInvalidate?.Invoke();
                });
                break;
            case ControlCenterPageKind.Bluetooth:
                _ = Task.Run(async () =>
                {
                    _ = await _controlCenter.SetBluetoothEnabledAsync(!cur.BluetoothEnabled).ConfigureAwait(false);
                    _requestPopoverInvalidate?.Invoke();
                });
                break;
            case ControlCenterPageKind.NightLight:
                _ = _controlCenter.SetNightLightEnabled(!cur.NightLightEnabled, out _);
                break;
            case ControlCenterPageKind.BatterySaver:
                _ = _controlCenter.SetBatterySaverEnabled(!cur.BatterySaverEnabled, out _);
                break;
        }
    }

    private void HandleRowClick(RowHit row)
    {
        if (_controlCenter is null)
        {
            return;
        }

        switch (_activePage)
        {
            case ControlCenterPageKind.Wifi:
                if (row.IsActive)
                {
                    _ = _controlCenter.DisconnectWifi(out _);
                }
                else
                {
                    _ = Task.Run(async () =>
                    {
                        _ = await _controlCenter.ConnectWifiAsync(row.Id).ConfigureAwait(false);
                        _requestPopoverInvalidate?.Invoke();
                    });
                }

                break;

            case ControlCenterPageKind.Bluetooth:
                _ = _controlCenter.ToggleBluetoothDevice(row.Id, row.IsActive, out _);
                break;

            case ControlCenterPageKind.Cast:
                _ = _controlCenter.ConnectCastTarget(row.Id, out _);
                break;

            case ControlCenterPageKind.Project:
                if (int.TryParse(row.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int modeVal)
                    && Enum.IsDefined((ProjectModeKind)modeVal))
                {
                    _ = _controlCenter.SetProjectMode((ProjectModeKind)modeVal, out _);
                }

                break;
        }
    }

    private void ApplyWarmthFromX(float x)
    {
        if (_controlCenter is null || _warmthTrackPx.IsEmpty || _warmthTrackPx.Width <= 1f)
        {
            return;
        }

        float pct = Math.Clamp((x - _warmthTrackPx.X) / _warmthTrackPx.Width, 0f, 1f);
        _controlCenter.SetNightLightWarmth((int)Math.Round(pct * 100f));
    }

    private void TriggerRefresh(ControlCenterPageKind page)
    {
        if (_controlCenter is null || _refreshing)
        {
            return;
        }

        _refreshing = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await _controlCenter.RefreshAsync(page).ConfigureAwait(false);
            }
            finally
            {
                _refreshing = false;
                _requestPopoverInvalidate?.Invoke();
            }
        });
    }

    private bool HasStatusMessage() =>
        !string.IsNullOrWhiteSpace(_controlCenter?.Current.StatusMessage);

    private List<WifiNetworkInfo> GetWifiNetworks()
    {
        if (_controlCenter is { Current.WifiNetworks.Count: > 0 } cc)
        {
            return [.. cc.Current.WifiNetworks];
        }

        NetworkSnapshot net = _networkService.Current;
        if (net.State == NetworkConnectionState.Wifi && !string.IsNullOrWhiteSpace(net.Ssid))
        {
            return [new WifiNetworkInfo(net.Ssid, net.SignalStrength ?? 80, IsSecured: true, IsConnected: true)];
        }

        return [];
    }

    private List<BluetoothDeviceInfo> GetBluetoothDevices()
    {
        if (_controlCenter is { Current.BluetoothDevices.Count: > 0 } cc)
        {
            return [.. cc.Current.BluetoothDevices];
        }

        if (_showBluetoothBattery && _bluetoothBatteryService is not null)
        {
            IReadOnlyList<BluetoothBatteryDevice> bat = _bluetoothBatteryService.Current.Devices;
            List<BluetoothDeviceInfo> fallback = new(bat.Count);
            for (int i = 0; i < bat.Count; i++)
            {
                fallback.Add(new BluetoothDeviceInfo(bat[i].Id, bat[i].Name, bat[i].Category, bat[i].IsConnected, bat[i].BatteryPercent));
            }

            return fallback;
        }

        return [];
    }

    private List<CastTargetInfo> GetCastTargets() =>
        _controlCenter is { Current.CastTargets.Count: > 0 } cc ? [.. cc.Current.CastTargets] : [];

    private string? FindHoverKey(float x, float y)
    {
        if (_activePage == ControlCenterPageKind.Home)
        {
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (Contains(_tiles[i].ChevronRect, x, y))
                {
                    return string.Create(CultureInfo.InvariantCulture, $"chev:{_tiles[i].Kind}");
                }

                if (Contains(_tiles[i].MainRect, x, y))
                {
                    return string.Create(CultureInfo.InvariantCulture, $"tile:{_tiles[i].Kind}");
                }
            }

            return null;
        }

        if (Contains(_backBtnPx, x, y)) return "back";
        if (Contains(_refreshBtnPx, x, y)) return "refresh";
        if (Contains(_settingsLinkPx, x, y)) return "settings";

        for (int i = 0; i < _rows.Count; i++)
        {
            if (Contains(_rows[i].RowRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"row:{i}");
            }
        }

        return null;
    }

    private static void DrawTileIcon(IRenderContext context, ControlCenterPageKind kind, float cx, float cy, float sizePx, string colorHex)
    {
        float dpi = context.DpiScale;
        float stroke = Math.Max(1.2f, 1.3f * dpi);

        switch (kind)
        {
            case ControlCenterPageKind.Wifi:
                DrawSignalBars(context, cx - (sizePx * 0.45f), cy, sizePx * 0.9f, 100, colorHex);
                break;

            case ControlCenterPageKind.Bluetooth:
                context.DrawLine(cx, cy - (sizePx * 0.45f), cx, cy + (sizePx * 0.45f), stroke, colorHex, 0.96f);
                context.DrawLine(cx, cy - (sizePx * 0.45f), cx + (sizePx * 0.34f), cy - (sizePx * 0.16f), stroke, colorHex, 0.96f);
                context.DrawLine(cx + (sizePx * 0.34f), cy - (sizePx * 0.16f), cx - (sizePx * 0.28f), cy + (sizePx * 0.24f), stroke, colorHex, 0.96f);
                context.DrawLine(cx, cy + (sizePx * 0.45f), cx + (sizePx * 0.34f), cy + (sizePx * 0.16f), stroke, colorHex, 0.96f);
                context.DrawLine(cx + (sizePx * 0.34f), cy + (sizePx * 0.16f), cx - (sizePx * 0.28f), cy - (sizePx * 0.24f), stroke, colorHex, 0.96f);
                break;

            case ControlCenterPageKind.NightLight:
                context.DrawCircle(cx, cy, sizePx * 0.30f, colorHex, 0.96f);
                context.DrawLine(cx, cy - (sizePx * 0.50f), cx, cy - (sizePx * 0.40f), stroke, colorHex, 0.85f);
                context.DrawLine(cx, cy + (sizePx * 0.40f), cx, cy + (sizePx * 0.50f), stroke, colorHex, 0.85f);
                context.DrawLine(cx - (sizePx * 0.50f), cy, cx - (sizePx * 0.40f), cy, stroke, colorHex, 0.85f);
                context.DrawLine(cx + (sizePx * 0.40f), cy, cx + (sizePx * 0.50f), cy, stroke, colorHex, 0.85f);
                break;

            case ControlCenterPageKind.BatterySaver:
                context.DrawCircle(cx, cy, sizePx * 0.36f, colorHex, 0.30f);
                context.DrawLine(cx - (sizePx * 0.22f), cy + (sizePx * 0.24f), cx + (sizePx * 0.26f), cy - (sizePx * 0.26f), stroke, colorHex, 0.98f);
                context.DrawCircle(cx + (sizePx * 0.14f), cy - (sizePx * 0.14f), 2.2f * dpi, colorHex, 0.98f);
                break;

            case ControlCenterPageKind.Cast:
                context.DrawRoundedRectStroke(new RectF(cx - (sizePx * 0.48f), cy - (sizePx * 0.34f), sizePx * 0.96f, sizePx * 0.68f), 2f * dpi, stroke, colorHex, 0.94f);
                context.DrawCircle(cx - (sizePx * 0.26f), cy + (sizePx * 0.16f), 1.8f * dpi, colorHex, 0.98f);
                break;

            case ControlCenterPageKind.Project:
                context.DrawRoundedRectStroke(new RectF(cx - (sizePx * 0.52f), cy - (sizePx * 0.28f), sizePx * 0.50f, sizePx * 0.56f), 1.6f * dpi, stroke, colorHex, 0.95f);
                context.DrawRoundedRectStroke(new RectF(cx + (sizePx * 0.04f), cy - (sizePx * 0.28f), sizePx * 0.48f, sizePx * 0.56f), 1.6f * dpi, stroke, colorHex, 0.72f);
                break;
        }
    }

    private static void DrawSignalBars(IRenderContext context, float x, float midY, float sizePx, int signalPct, string colorHex)
    {
        float dpi = context.DpiScale;
        int activeBars = Math.Clamp((int)Math.Ceiling(signalPct / 33.3f), 1, 3);
        float barW = Math.Max(2f, 2.1f * dpi);
        float gap = (sizePx - (3f * barW)) * 0.5f;
        float bottom = midY + (sizePx * 0.38f);
        for (int i = 0; i < 3; i++)
        {
            float bh = sizePx * (i == 0 ? 0.30f : (i == 1 ? 0.54f : 0.78f));
            context.DrawRoundedRect(new RectF(x + (i * (barW + gap)), bottom - bh, barW, bh), 1f * dpi, colorHex, i < activeBars ? 0.96f : 0.28f);
        }
    }

    private static void DrawProjectIcon(IRenderContext context, float x, float midY, ProjectModeKind mode, string colorHex)
    {
        float dpi = context.DpiScale;
        float stroke = Math.Max(1.1f, 1.2f * dpi);
        RectF left = new(x, midY - (6f * dpi), 8f * dpi, 12f * dpi);
        RectF right = new(x + (10f * dpi), midY - (6f * dpi), 8f * dpi, 12f * dpi);
        bool leftFill = mode is ProjectModeKind.PcScreenOnly or ProjectModeKind.Duplicate or ProjectModeKind.Extend;
        bool rightFill = mode is ProjectModeKind.SecondScreenOnly or ProjectModeKind.Duplicate or ProjectModeKind.Extend;

        if (leftFill) context.DrawRoundedRect(left, 1.6f * dpi, colorHex, 0.32f);
        context.DrawRoundedRectStroke(left, 1.6f * dpi, stroke, colorHex, leftFill ? 0.96f : 0.40f);
        if (rightFill) context.DrawRoundedRect(right, 1.6f * dpi, colorHex, 0.32f);
        context.DrawRoundedRectStroke(right, 1.6f * dpi, stroke, colorHex, rightFill ? 0.96f : 0.40f);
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

    private static bool IsBrightHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        ReadOnlySpan<char> s = hex.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#')
        {
            s = s[1..];
        }

        if (s.Length == 8)
        {
            s = s[2..];
        }

        if (s.Length != 6)
        {
            return false;
        }

        if (!byte.TryParse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
            || !byte.TryParse(s.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
            || !byte.TryParse(s.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return false;
        }

        return ((0.299 * r) + (0.587 * g) + (0.114 * b)) > 140.0;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private readonly record struct TileHit(RectF MainRect, RectF ChevronRect, ControlCenterPageKind Kind, bool Toggleable);
    private readonly record struct RowHit(RectF RowRect, RectF ActionRect, string Id, bool IsActive);
}
