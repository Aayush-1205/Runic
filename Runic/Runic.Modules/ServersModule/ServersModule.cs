using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.ServersModule;

/// <summary>
/// Pure net10.0 local dev-server listener inspector Rune.
/// Refreshes strictly when its popover opens (zero background polling by default).
/// </summary>
public sealed class ServersModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.servers";
    public const string PopoverId = "runic.servers.popover";

    private readonly ILocalServerService _serverService;
    private readonly Action<string>? _copyUrl;
    private IModuleContext? _context;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 5;
    public string PopoverOwnerId => PopoverId;

    public ServersModule(ILocalServerService serverService, Action<string>? copyUrl = null)
    {
        ArgumentNullException.ThrowIfNull(serverService);
        _serverService = serverService;
        _copyUrl = copyUrl;
    }

    public IPopoverContent CreatePopoverContent() => new ServersPopoverContent(_serverService, _copyUrl);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _serverService.Changed += OnServersChanged;
    }

    public void OnSuspended() { }
    public void OnResumed() { }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        int count = _serverService.Servers.Count;
        return new ModuleSize(Math.Min(maxWidth, count > 0 ? 40f : 24f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float x = bounds.X + (5f * dpi);
        int count = _serverService.Servers.Count;
        string color = count > 0 ? "#34D399" : tokens.TextSecondaryHex;

        context.DrawRoundedRect(new RectF(x, midY - (5.5f * dpi), 12f * dpi, 4.5f * dpi), 1.5f * dpi, color, 0.85f);
        context.DrawRoundedRect(new RectF(x, midY + (1f * dpi), 12f * dpi, 4.5f * dpi), 1.5f * dpi, color, 0.65f);

        if (count > 0)
        {
            context.DrawText(count.ToString(CultureInfo.InvariantCulture), x + (16f * dpi), midY, tokens.TextPrimaryHex, 0.94f, Math.Max(10f, tokens.BaseFontSizeDip - 2f), 600, true);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnServersChanged(object? sender, IReadOnlyList<LocalServerInfo> servers) =>
        _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        _serverService.Changed -= OnServersChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class ServersPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 396f;
    private readonly ILocalServerService _serverService;
    private readonly Action<string>? _copyUrl;
    private readonly List<(ServerFilter Filter, RectF Bounds)> _filterHits = [];
    private readonly List<ServerRowHit> _rows = [];

    private List<LocalServerInfo> _servers = [];
    private RectF _refreshBtnPx = RectF.Empty;
    private ServerFilter _activeFilter = ServerFilter.All;
    private int _hoveredPort = -1;
    private int _confirmStopPid = -1;
    private DateTimeOffset _confirmExpiresUtc;
    private string? _statusText;

    public string Id => ServersModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public ServersPopoverContent(ILocalServerService serverService, Action<string>? copyUrl = null)
    {
        ArgumentNullException.ThrowIfNull(serverService);
        _serverService = serverService;
        _copyUrl = copyUrl;
    }

    public void OnOpened()
    {
        _confirmStopPid = -1;
        _statusText = null;
        _serverService.Changed += OnServiceChanged;
        _servers = _serverService.Refresh();
    }

    public void OnClosed()
    {
        _serverService.Changed -= OnServiceChanged;
    }

    private void OnServiceChanged(object? sender, IReadOnlyList<LocalServerInfo> next)
    {
        _servers = [.. next];
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        List<LocalServerInfo> visibleList = GetFilteredServers();
        int visible = Math.Min(7, visibleList.Count);
        float h = 62f + (visible == 0 ? 52f : visible * 48f) + (!string.IsNullOrEmpty(_statusText) ? 20f : 6f);
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rows.Clear();
        _filterHits.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float x = contentBoundsPx.X;
        float y = contentBoundsPx.Y;

        context.DrawText("Running Servers", x, y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, font + 1f), 600, false);

        float rw = 26f * dpi;
        _refreshBtnPx = new RectF(contentBoundsPx.Right - rw, y, rw, 22f * dpi);
        context.DrawRoundedRect(_refreshBtnPx, 6f * dpi, tokens.BorderColorHex, 0.12f);
        ModuleVectorIcons.DrawRefresh(context, _refreshBtnPx.X + (rw * 0.5f), _refreshBtnPx.Y + (11f * dpi), 11f * dpi, tokens.TextSecondaryHex, 0.94f);
        y += 28f * dpi;

        // Compact status filter chips
        float chipX = x;
        float chipH = 21f * dpi;
        float chipFs = Math.Max(9.5f, font - 2.2f);
        ServerFilter[] filters = [ServerFilter.All, ServerFilter.Listening, ServerFilter.Error];
        for (int i = 0; i < filters.Length; i++)
        {
            ServerFilter f = filters[i];
            string label = f switch
            {
                ServerFilter.All => string.Create(CultureInfo.InvariantCulture, $"All ({_servers.Count})"),
                ServerFilter.Listening => "Listening",
                ServerFilter.Error => "Error",
                _ => "All",
            };
            float cw = context.MeasureTextWidth(label, chipFs, 600, false) + (14f * dpi);
            RectF chip = new(chipX, y, cw, chipH);
            bool active = _activeFilter == f;
            context.DrawRoundedRect(chip, 6f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.26f : 0.10f);
            context.DrawText(label, chip.X + (7f * dpi), chip.Y + (chipH * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.88f, chipFs, 600, false);
            _filterHits.Add((f, chip));
            chipX += cw + (6f * dpi);
        }

        y += 29f * dpi;

        if (_confirmStopPid > 0 && DateTimeOffset.UtcNow > _confirmExpiresUtc)
        {
            _confirmStopPid = -1;
        }

        List<LocalServerInfo> list = GetFilteredServers();
        if (list.Count == 0)
        {
            string msg = _activeFilter == ServerFilter.All
                ? "No active listeners on configured dev ports."
                : "No servers match the selected filter.";
            context.DrawText(msg, x, y + (20f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < list.Count && i < 7; i++)
        {
            LocalServerInfo s = list[i];
            RectF row = new(x, y, contentBoundsPx.Width, 42f * dpi);
            bool hovered = _hoveredPort == s.Port || (_confirmStopPid == s.ProcessId && s.ProcessId > 0);
            context.DrawRoundedRect(row, 8f * dpi, tokens.BorderColorHex, hovered ? 0.13f : 0.08f);
            context.DrawRoundedRectStroke(row, 8f * dpi, Math.Max(1f, dpi * 0.7f), tokens.BorderColorHex, hovered ? 0.26f : 0.14f);

            // Runtime icon badge
            (string badgeText, string badgeHex) = RuntimeBadge(s.RuntimeKind, tokens);
            RectF badge = new(row.X + (8f * dpi), row.Y + (7f * dpi), 28f * dpi, 28f * dpi);
            context.DrawRoundedRect(badge, 7f * dpi, badgeHex, 0.22f);
            context.DrawRoundedRectStroke(badge, 7f * dpi, Math.Max(1f, dpi * 0.75f), badgeHex, 0.45f);
            float bfs = Math.Max(8.5f, font - 3f);
            float btw = context.MeasureTextWidth(badgeText, bfs, 700, false);
            context.DrawText(badgeText, badge.X + ((badge.Width - btw) * 0.5f), badge.Y + (badge.Height * 0.5f), badgeHex, 1f, bfs, 700, false);

            // Port + process/project name
            float textX = badge.Right + (10f * dpi);
            string title = string.Create(CultureInfo.InvariantCulture, $":{s.Port} · {s.ProcessName}");
            context.DrawText(title.Length > 26 ? title[..25] + "…" : title, textX, row.Y + (14f * dpi), tokens.TextPrimaryHex, 0.96f, Math.Max(11f, font - 0.8f), 600, true);

            // Status dot + label (HTTP 200 green, Listening accent blue, Error soft red)
            string statusHex = StatusColor(s, tokens);
            context.DrawCircle(textX + (3f * dpi), row.Y + (29f * dpi), 2.8f * dpi, statusHex, 1f);
            string sub = string.IsNullOrWhiteSpace(s.StatusLabel) ? "Listening" : s.StatusLabel;
            context.DrawText(sub, textX + (10f * dpi), row.Y + (29f * dpi), statusHex, 0.92f, Math.Max(9f, font - 2.4f), 500, true);

            // Hover-revealed actions: Open, Copy URL, two-click confirm Stop
            RectF stopRect = RectF.Empty;
            RectF copyRect = RectF.Empty;
            RectF openRect = RectF.Empty;

            if (hovered)
            {
                bool confirming = _confirmStopPid == s.ProcessId && s.ProcessId > 0;
                float stopW = confirming ? 56f * dpi : 42f * dpi;
                stopRect = new RectF(row.Right - (8f * dpi) - stopW, row.Y + (10f * dpi), stopW, 22f * dpi);
                copyRect = new RectF(stopRect.X - (5f * dpi) - (42f * dpi), row.Y + (10f * dpi), 42f * dpi, 22f * dpi);
                openRect = new RectF(copyRect.X - (5f * dpi) - (42f * dpi), row.Y + (10f * dpi), 42f * dpi, 22f * dpi);

                float afs = Math.Max(9f, font - 2.5f);
                context.DrawRoundedRect(openRect, 5f * dpi, tokens.AccentHex, 0.24f);
                float ow = context.MeasureTextWidth("Open", afs, 600, false);
                context.DrawText("Open", openRect.X + ((openRect.Width - ow) * 0.5f), openRect.Y + (11f * dpi), tokens.AccentHex, 0.98f, afs, 600, false);

                context.DrawRoundedRect(copyRect, 5f * dpi, tokens.BorderColorHex, 0.18f);
                float cw = context.MeasureTextWidth("Copy", afs, 600, false);
                context.DrawText("Copy", copyRect.X + ((copyRect.Width - cw) * 0.5f), copyRect.Y + (11f * dpi), tokens.TextPrimaryHex, 0.90f, afs, 600, false);

                string stopLabel = confirming ? "Confirm" : "Stop";
                context.DrawRoundedRect(stopRect, 5f * dpi, tokens.AlertCriticalHex, confirming ? 0.85f : 0.20f);
                float sw = context.MeasureTextWidth(stopLabel, afs, 600, false);
                context.DrawText(stopLabel, stopRect.X + ((stopRect.Width - sw) * 0.5f), stopRect.Y + (11f * dpi), confirming ? "#FFFFFF" : tokens.AlertCriticalHex, 0.98f, afs, 600, false);
            }

            _rows.Add(new ServerRowHit(s, row, openRect, copyRect, stopRect));
            y += 48f * dpi;
        }

        if (!string.IsNullOrEmpty(_statusText))
        {
            context.DrawText(_statusText, x, contentBoundsPx.Bottom - (8f * dpi), tokens.TextSecondaryHex, 0.82f, Math.Max(9f, font - 2.2f), 500, false);
        }
    }

    private List<LocalServerInfo> GetFilteredServers()
    {
        if (_activeFilter == ServerFilter.All)
        {
            return _servers;
        }

        List<LocalServerInfo> filtered = [];
        for (int i = 0; i < _servers.Count; i++)
        {
            LocalServerInfo s = _servers[i];
            bool isErr = s.HttpStatusCode is >= 400 || !string.IsNullOrEmpty(s.ErrorDetail);
            if (_activeFilter == ServerFilter.Error && isErr)
            {
                filtered.Add(s);
            }
            else if (_activeFilter == ServerFilter.Listening && !isErr)
            {
                filtered.Add(s);
            }
        }

        return filtered;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            int nextHover = -1;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (Contains(_rows[i].RowRect, input.X, input.Y))
                {
                    nextHover = _rows[i].Server.Port;
                    break;
                }
            }

            if (nextHover != _hoveredPort)
            {
                _hoveredPort = nextHover;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_refreshBtnPx, input.X, input.Y))
        {
            _confirmStopPid = -1;
            _statusText = "Refreshing...";
            _servers = _serverService.Refresh();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _filterHits.Count; i++)
        {
            if (Contains(_filterHits[i].Bounds, input.X, input.Y))
            {
                _activeFilter = _filterHits[i].Filter;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            ServerRowHit r = _rows[i];
            if (Contains(r.OpenRect, input.X, input.Y))
            {
                _ = _serverService.OpenInBrowser(r.Server.Port, out string? err);
                _statusText = err;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(r.CopyRect, input.X, input.Y))
            {
                string scheme = r.Server.Port is 443 or 8443 ? "https" : "http";
                string url = string.Create(CultureInfo.InvariantCulture, $"{scheme}://localhost:{r.Server.Port}");
                _copyUrl?.Invoke(url);
                _statusText = $"Copied {url}";
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(r.StopRect, input.X, input.Y) && r.Server.ProcessId > 0)
            {
                if (_confirmStopPid == r.Server.ProcessId && DateTimeOffset.UtcNow <= _confirmExpiresUtc)
                {
                    _confirmStopPid = -1;
                    bool ok = _serverService.StopProcess(r.Server.ProcessId, out string? err);
                    _statusText = ok ? string.Create(CultureInfo.InvariantCulture, $"Stopped PID {r.Server.ProcessId}") : err;
                    _servers = _serverService.Refresh();
                }
                else
                {
                    _confirmStopPid = r.Server.ProcessId;
                    _confirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                    _statusText = string.Create(CultureInfo.InvariantCulture, $"Click Confirm to stop PID {r.Server.ProcessId}.");
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static (string Label, string ColorHex) RuntimeBadge(string runtimeKind, ThemeTokens tokens)
    {
        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        return runtimeKind switch
        {
            "Node" => ("JS", isStoneCore ? "#84CC16" : "#34D399"),
            ".NET" => (".NET", isStoneCore ? "#FBBF24" : "#A78BFA"),
            "Python" => ("PY", "#F59E0B"),
            "Docker" => ("DK", isStoneCore ? "#A3AAA2" : "#38BDF8"),
            "Go" => ("GO", isStoneCore ? "#65A30D" : "#2DD4BF"),
            _ => ("SV", "#94A3B8"),
        };
    }

    private static string StatusColor(LocalServerInfo s, ThemeTokens tokens)
    {
        if (s.HttpStatusCode is >= 200 and < 400)
        {
            return "#34D399";
        }

        if (s.HttpStatusCode is >= 400 || !string.IsNullOrEmpty(s.ErrorDetail))
        {
            return tokens.AlertCriticalHex;
        }

        return tokens.AccentHex;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private enum ServerFilter
    {
        All,
        Listening,
        Error,
    }

    private readonly record struct ServerRowHit(LocalServerInfo Server, RectF RowRect, RectF OpenRect, RectF CopyRect, RectF StopRect);
}
