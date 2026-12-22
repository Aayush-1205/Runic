using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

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
    private IModuleContext? _context;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 5;
    public string PopoverOwnerId => PopoverId;

    public ServersModule(ILocalServerService serverService)
    {
        ArgumentNullException.ThrowIfNull(serverService);
        _serverService = serverService;
    }

    public IPopoverContent CreatePopoverContent() => new ServersPopoverContent(_serverService);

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
    private const float PreferredWidthDip = 338f;
    private readonly ILocalServerService _serverService;
    private List<LocalServerInfo> _servers = [];
    private RectF _refreshBtnPx = RectF.Empty;
    private readonly List<ServerRowHit> _rows = [];
    private int _confirmStopPid = -1;
    private DateTimeOffset _confirmExpiresUtc;
    private string? _statusText;

    public string Id => ServersModule.PopoverId;

    public ServersPopoverContent(ILocalServerService serverService)
    {
        ArgumentNullException.ThrowIfNull(serverService);
        _serverService = serverService;
    }

    public void OnOpened()
    {
        _confirmStopPid = -1;
        _statusText = null;
        _servers = _serverService.Refresh();
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(7, _servers.Count);
        float h = 30f + (visible == 0 ? 48f : visible * 34f) + 18f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rows.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        context.DrawText("Local Dev Servers", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        float rw = 54f * dpi;
        _refreshBtnPx = new RectF(contentBoundsPx.Right - rw, y, rw, 20f * dpi);
        context.DrawRoundedRect(_refreshBtnPx, 5f * dpi, tokens.BorderColorHex, 0.12f);
        float rtw = context.MeasureTextWidth("Refresh", font - 2f, 500, false);
        context.DrawText("Refresh", _refreshBtnPx.X + ((rw - rtw) * 0.5f), _refreshBtnPx.Y + (10f * dpi), tokens.TextSecondaryHex, 0.92f, font - 2f, 500, false);
        y += 28f * dpi;

        if (_confirmStopPid > 0 && DateTimeOffset.UtcNow > _confirmExpiresUtc)
        {
            _confirmStopPid = -1;
        }

        if (_servers.Count == 0)
        {
            context.DrawText("No active listeners on configured dev ports.", contentBoundsPx.X, y + (18f * dpi), tokens.TextSecondaryHex, 0.75f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < _servers.Count && i < 7; i++)
        {
            LocalServerInfo s = _servers[i];
            RectF row = new(contentBoundsPx.X, y, contentBoundsPx.Width, 30f * dpi);
            context.DrawRoundedRect(row, 6f * dpi, tokens.BorderColorHex, 0.08f);
            float midY = row.Y + (15f * dpi);

            string portText = string.Create(CultureInfo.InvariantCulture, $":{s.Port}");
            context.DrawText(portText, row.X + (8f * dpi), midY, "#34D399", 0.96f, font - 1f, 700, true);
            string procText = s.ProcessId > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{s.ProcessName} ({s.ProcessId})")
                : s.ProcessName;
            context.DrawText(procText, row.X + (56f * dpi), midY, tokens.TextPrimaryHex, 0.92f, font - 1.5f, 500, false);

            RectF stopRect = new(row.Right - (54f * dpi), row.Y + (5f * dpi), 48f * dpi, 20f * dpi);
            RectF openRect = new(stopRect.X - (48f * dpi), row.Y + (5f * dpi), 44f * dpi, 20f * dpi);

            context.DrawRoundedRect(openRect, 4f * dpi, tokens.AccentHex, 0.22f);
            float ow = context.MeasureTextWidth("Open", font - 2.5f, 600, false);
            context.DrawText("Open", openRect.X + ((openRect.Width - ow) * 0.5f), midY, tokens.AccentHex, 0.96f, font - 2.5f, 600, false);

            bool confirming = _confirmStopPid == s.ProcessId && s.ProcessId > 0;
            string stopLabel = confirming ? "Confirm" : "Stop";
            context.DrawRoundedRect(stopRect, 4f * dpi, tokens.AlertCriticalHex, confirming ? 0.80f : 0.18f);
            float sw = context.MeasureTextWidth(stopLabel, font - 2.5f, 600, false);
            context.DrawText(stopLabel, stopRect.X + ((stopRect.Width - sw) * 0.5f), midY, confirming ? "#FFFFFF" : tokens.AlertCriticalHex, 0.96f, font - 2.5f, 600, false);

            _rows.Add(new ServerRowHit(s, openRect, stopRect));
            y += 34f * dpi;
        }

        if (!string.IsNullOrEmpty(_statusText))
        {
            context.DrawText(_statusText, contentBoundsPx.X, contentBoundsPx.Bottom - (8f * dpi), tokens.TextSecondaryHex, 0.80f, Math.Max(9.5f, font - 2f), 400, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_refreshBtnPx, input.X, input.Y))
        {
            _confirmStopPid = -1;
            _servers = _serverService.Refresh();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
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

            if (Contains(r.StopRect, input.X, input.Y) && r.Server.ProcessId > 0)
            {
                if (_confirmStopPid == r.Server.ProcessId && DateTimeOffset.UtcNow <= _confirmExpiresUtc)
                {
                    _confirmStopPid = -1;
                    bool ok = _serverService.StopProcess(r.Server.ProcessId, out string? err);
                    _statusText = ok ? $"Stopped PID {r.Server.ProcessId}" : err;
                    _servers = _serverService.Refresh();
                }
                else
                {
                    _confirmStopPid = r.Server.ProcessId;
                    _confirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                    _statusText = $"Click Confirm to stop PID {r.Server.ProcessId}.";
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private readonly record struct ServerRowHit(LocalServerInfo Server, RectF OpenRect, RectF StopRect);
}
