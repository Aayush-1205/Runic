using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.PowerModule;

/// <summary>
/// Pure net10.0 dedicated Power icon pill reusing IPowerActionService:
/// Lock, Sign Out, Shut Down, Restart, Hibernate, and Cancel in a modern 3x2 rounded icon-tile grid
/// with two-click confirm guard (4 s auto-reset) and compact Sleep access.
/// </summary>
public sealed class PowerModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.power";
    public const string PopoverId = "runic.power.popover";

    private readonly IPowerActionService _powerService;
    private readonly Action? _closePopover;
    private bool _showHibernate = true;
    private bool _showSignOut = true;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 0;
    public string PopoverOwnerId => PopoverId;

    public PowerModule(IPowerActionService powerService, Action? closePopover = null)
    {
        ArgumentNullException.ThrowIfNull(powerService);
        _powerService = powerService;
        _closePopover = closePopover;
    }

    public IPopoverContent CreatePopoverContent() =>
        new PowerPopoverContent(_powerService, _showHibernate, _showSignOut, _closePopover);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Settings.TryGetValue("showHibernate", out string? h) && bool.TryParse(h, out bool sh))
        {
            _showHibernate = sh;
        }

        if (context.Settings.TryGetValue("showSignOut", out string? s) && bool.TryParse(s, out bool ss))
        {
            _showSignOut = ss;
        }
    }

    public void OnSuspended() { }
    public void OnResumed() { }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidth, 26f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float cx = bounds.X + (bounds.Width * 0.5f);
        float cy = bounds.Y + (bounds.Height * 0.5f);
        context.DrawCircle(cx, cy, 5.2f * dpi, tokens.TextPrimaryHex, 0.24f);
        context.DrawLine(cx, cy - (6.4f * dpi), cx, cy - (0.5f * dpi), Math.Max(1.5f, 1.6f * dpi), tokens.TextPrimaryHex, 0.96f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class PowerPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 300f;
    private const float HeaderHeightDip = 26f;
    private const float TileHeightDip = 68f;
    private const float TileGapDip = 8f;
    private const float FooterHeightDip = 28f;

    private enum TileKind
    {
        Lock = 0,
        SignOut = 1,
        ShutDown = 2,
        Restart = 3,
        Hibernate = 4,
        Cancel = 5,
        Sleep = 6,
    }

    private sealed record TileSpec(string Label, TileKind Kind, PowerActionKind? PowerAction, bool RequiresConfirm);

    private readonly IPowerActionService _powerService;
    private readonly bool _showHibernate;
    private readonly bool _showSignOut;
    private readonly Action? _closePopover;
    private readonly List<(RectF Bounds, TileSpec Spec)> _hitTargets = [];

    private TileKind? _hoveredTile;
    private PowerActionKind? _confirmAction;
    private DateTimeOffset _confirmExpiresUtc;
    private string? _statusText;

    public string Id => PowerModule.PopoverId;

    public PowerPopoverContent(
        IPowerActionService powerService,
        bool showHibernate = true,
        bool showSignOut = true,
        Action? closePopover = null)
    {
        ArgumentNullException.ThrowIfNull(powerService);
        _powerService = powerService;
        _showHibernate = showHibernate;
        _showSignOut = showSignOut;
        _closePopover = closePopover;
    }

    public void OnOpened()
    {
        _hoveredTile = null;
        _confirmAction = null;
        _statusText = null;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int tileCount = BuildGridTiles().Count;
        int rows = Math.Max(1, (int)Math.Ceiling(tileCount / 3d));
        float h = HeaderHeightDip + 4f + (rows * TileHeightDip) + ((rows - 1) * TileGapDip) + 10f + FooterHeightDip;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _hitTargets.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;

        if (_confirmAction.HasValue && DateTimeOffset.UtcNow > _confirmExpiresUtc)
        {
            _confirmAction = null;
            _statusText = null;
        }

        // Header: "Power" left, confirm hint right.
        float headerH = HeaderHeightDip * dpi;
        float headerMidY = contentBoundsPx.Y + (headerH * 0.44f);
        context.DrawText("Power", contentBoundsPx.X + (2f * dpi), headerMidY, tokens.TextPrimaryHex, 1f, Math.Max(12.5f, font + 1f), 600, false);

        bool hasArmed = _confirmAction.HasValue;
        string hint = hasArmed ? "Click again to confirm" : "Click twice to confirm";
        string hintHex = hasArmed ? GetConfirmAccentHex(_confirmAction!.Value, tokens) : tokens.TextSecondaryHex;
        float hintFont = Math.Max(9.5f, font - 2.5f);
        float hintW = context.MeasureTextWidth(hint, hintFont, hasArmed ? 600 : 400, false);
        context.DrawText(hint, contentBoundsPx.Right - hintW - (2f * dpi), headerMidY, hintHex, hasArmed ? 0.96f : 0.72f, hintFont, hasArmed ? 600 : 400, false);

        // 3x2 rounded icon-tile grid.
        List<TileSpec> tiles = BuildGridTiles();
        float y = contentBoundsPx.Y + headerH + (4f * dpi);
        float gap = TileGapDip * dpi;
        float tileW = (contentBoundsPx.Width - (gap * 2f)) / 3f;
        float tileH = TileHeightDip * dpi;
        float radius = 11f * dpi;
        float strokeW = Math.Max(1f, 1.15f * dpi);

        for (int i = 0; i < tiles.Count; i++)
        {
            TileSpec spec = tiles[i];
            int col = i % 3;
            int row = i / 3;
            RectF rect = new(
                contentBoundsPx.X + (col * (tileW + gap)),
                y + (row * (tileH + gap)),
                tileW,
                tileH);
            _hitTargets.Add((rect, spec));

            bool hovered = _hoveredTile == spec.Kind;
            bool confirming = spec.PowerAction.HasValue && _confirmAction == spec.PowerAction.Value;

            ResolveTilePalette(spec.Kind, confirming, hovered, tokens, out string bgHex, out float bgAlpha, out string borderHex, out float borderAlpha, out string fgHex);

            context.DrawRoundedRect(rect, radius, bgHex, bgAlpha);
            context.DrawRoundedRectStroke(rect, radius, strokeW, borderHex, borderAlpha);

            float cx = rect.X + (rect.Width * 0.5f);
            float iconCy = rect.Y + (rect.Height * 0.39f);
            DrawTileIcon(context, spec.Kind, cx, iconCy, dpi, confirming ? "#FFFFFF" : fgHex);

            string label = confirming ? "Confirm?" : spec.Label;
            float labelFont = Math.Max(10f, font - 1.5f);
            float lw = context.MeasureTextWidth(label, labelFont, confirming ? 600 : 500, false);
            context.DrawText(label, cx - (lw * 0.5f), rect.Y + (rect.Height * 0.74f), confirming ? "#FFFFFF" : fgHex, 0.96f, labelFont, confirming ? 600 : 500, false);
        }

        // Subtle footer with Sleep quick chip on the left and status/error readout on the right.
        int rows = Math.Max(1, (int)Math.Ceiling(tiles.Count / 3d));
        float footerY = y + (rows * tileH) + ((rows - 1) * gap) + (10f * dpi);
        float footerH = 24f * dpi;
        float footerMidY = footerY + (footerH * 0.5f);

        TileSpec sleepSpec = new("Sleep", TileKind.Sleep, PowerActionKind.Sleep, RequiresConfirm: false);
        bool sleepHover = _hoveredTile == TileKind.Sleep;
        RectF sleepRect = new(contentBoundsPx.X, footerY, 74f * dpi, footerH);
        _hitTargets.Add((sleepRect, sleepSpec));
        context.DrawRoundedRect(sleepRect, 7f * dpi, tokens.BorderColorHex, sleepHover ? 0.16f : 0.08f);
        context.DrawRoundedRectStroke(sleepRect, 7f * dpi, Math.Max(1f, dpi * 0.9f), tokens.BorderColorHex, sleepHover ? 0.28f : 0.14f);
        DrawSleepMiniIcon(context, sleepRect.X + (14f * dpi), footerMidY, dpi, tokens.TextPrimaryHex);
        context.DrawText("Sleep", sleepRect.X + (25f * dpi), footerMidY, tokens.TextPrimaryHex, 0.90f, Math.Max(10f, font - 1.5f), 500, false);

        if (!string.IsNullOrEmpty(_statusText))
        {
            float stFont = Math.Max(9.5f, font - 2.5f);
            float maxStatusW = Math.Max(60f * dpi, contentBoundsPx.Right - sleepRect.Right - (10f * dpi));
            string clipped = ClipText(context, _statusText, maxStatusW, stFont, 400);
            float sw = context.MeasureTextWidth(clipped, stFont, 400, false);
            context.DrawText(clipped, contentBoundsPx.Right - sw, footerMidY, tokens.TextSecondaryHex, 0.86f, stFont, 400, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredTile.HasValue)
            {
                _hoveredTile = null;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            TileKind? next = HitTest(input.X, input.Y)?.Kind;
            if (next != _hoveredTile)
            {
                _hoveredTile = next;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        TileSpec? hit = HitTest(input.X, input.Y);
        if (hit is null)
        {
            return default;
        }

        if (hit.Kind == TileKind.Cancel)
        {
            _confirmAction = null;
            _statusText = null;
            _closePopover?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        if (!hit.PowerAction.HasValue)
        {
            return default;
        }

        PowerActionKind action = hit.PowerAction.Value;
        if (hit.RequiresConfirm)
        {
            if (_confirmAction == action && DateTimeOffset.UtcNow <= _confirmExpiresUtc)
            {
                _confirmAction = null;
                _statusText = null;
                _ = _powerService.Execute(action, out string? err);
                _statusText = err;
            }
            else
            {
                _confirmAction = action;
                _confirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                _statusText = $"{hit.Label} armed (4s)";
            }
        }
        else
        {
            _confirmAction = null;
            _ = _powerService.Execute(action, out string? err);
            _statusText = err;
        }

        return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
    }

    private TileSpec? HitTest(float x, float y)
    {
        for (int i = 0; i < _hitTargets.Count; i++)
        {
            (RectF bounds, TileSpec spec) = _hitTargets[i];
            if (x >= bounds.X && x < bounds.Right && y >= bounds.Y && y < bounds.Bottom)
            {
                return spec;
            }
        }

        return null;
    }

    private List<TileSpec> BuildGridTiles()
    {
        List<TileSpec> list =
        [
            new("Lock", TileKind.Lock, PowerActionKind.Lock, RequiresConfirm: false),
        ];

        if (_showSignOut)
        {
            list.Add(new("Sign Out", TileKind.SignOut, PowerActionKind.SignOut, RequiresConfirm: true));
        }

        list.Add(new("Shut Down", TileKind.ShutDown, PowerActionKind.ShutDown, RequiresConfirm: true));
        list.Add(new("Restart", TileKind.Restart, PowerActionKind.Restart, RequiresConfirm: true));

        if (_showHibernate)
        {
            list.Add(new("Hibernate", TileKind.Hibernate, PowerActionKind.Hibernate, RequiresConfirm: true));
        }

        list.Add(new("Cancel", TileKind.Cancel, null, RequiresConfirm: false));
        return list;
    }

    private static void ResolveTilePalette(
        TileKind kind,
        bool confirming,
        bool hovered,
        ThemeTokens tokens,
        out string bgHex,
        out float bgAlpha,
        out string borderHex,
        out float borderAlpha,
        out string fgHex)
    {
        if (confirming)
        {
            string accent = kind is TileKind.Restart or TileKind.Hibernate ? tokens.AlertWarningHex : tokens.AlertCriticalHex;
            bgHex = accent;
            bgAlpha = 0.88f;
            borderHex = accent;
            borderAlpha = 1f;
            fgHex = "#FFFFFF";
            return;
        }

        switch (kind)
        {
            case TileKind.ShutDown:
                bgHex = tokens.AlertCriticalHex;
                bgAlpha = hovered ? 0.24f : 0.14f;
                borderHex = tokens.AlertCriticalHex;
                borderAlpha = hovered ? 0.48f : 0.28f;
                fgHex = tokens.AlertCriticalHex;
                break;

            case TileKind.Cancel:
                bgHex = tokens.AlertCriticalHex;
                bgAlpha = hovered ? 0.18f : 0.09f;
                borderHex = tokens.AlertCriticalHex;
                borderAlpha = hovered ? 0.36f : 0.20f;
                fgHex = tokens.AlertCriticalHex;
                break;

            case TileKind.Restart:
                bgHex = hovered ? tokens.AlertWarningHex : tokens.BorderColorHex;
                bgAlpha = hovered ? 0.16f : 0.08f;
                borderHex = hovered ? tokens.AlertWarningHex : tokens.BorderColorHex;
                borderAlpha = hovered ? 0.38f : 0.14f;
                fgHex = hovered ? tokens.AlertWarningHex : tokens.TextPrimaryHex;
                break;

            default:
                bgHex = tokens.BorderColorHex;
                bgAlpha = hovered ? 0.16f : 0.08f;
                borderHex = tokens.BorderColorHex;
                borderAlpha = hovered ? 0.30f : 0.14f;
                fgHex = tokens.TextPrimaryHex;
                break;
        }
    }

    private static string GetConfirmAccentHex(PowerActionKind action, ThemeTokens tokens) =>
        action is PowerActionKind.Restart or PowerActionKind.Hibernate
            ? tokens.AlertWarningHex
            : tokens.AlertCriticalHex;

    private static void DrawTileIcon(IRenderContext ctx, TileKind kind, float cx, float cy, float dpi, string hex)
    {
        float sw = Math.Max(1.3f, 1.65f * dpi);
        switch (kind)
        {
            case TileKind.Lock:
            {
                RectF body = new(cx - (6f * dpi), cy - (1.2f * dpi), 12f * dpi, 9f * dpi);
                ctx.DrawRoundedRectStroke(body, 2.2f * dpi, sw, hex, 0.96f);
                RectF shackle = new(cx - (3.6f * dpi), cy - (7.2f * dpi), 7.2f * dpi, 7.2f * dpi);
                ctx.DrawRoundedRectStroke(shackle, 3.6f * dpi, sw, hex, 0.92f);
                ctx.DrawCircle(cx, cy + (3.2f * dpi), 1.3f * dpi, hex, 0.96f);
                break;
            }

            case TileKind.SignOut:
            {
                RectF door = new(cx - (7f * dpi), cy - (6.8f * dpi), 8f * dpi, 13.6f * dpi);
                ctx.DrawRoundedRectStroke(door, 1.8f * dpi, sw, hex, 0.92f);
                ctx.DrawLine(cx - (2f * dpi), cy, cx + (7f * dpi), cy, sw, hex, 0.98f);
                Span<float> arrow = [cx + (3.6f * dpi), cy - (3.6f * dpi), cx + (7.2f * dpi), cy, cx + (3.6f * dpi), cy + (3.6f * dpi)];
                ctx.DrawPolygon(arrow, hex, 0.98f, fill: false, strokeWidthPx: sw);
                break;
            }

            case TileKind.ShutDown:
            {
                ctx.DrawCircle(cx, cy + (0.6f * dpi), 6.2f * dpi, hex, 0.20f);
                ctx.DrawRoundedRectStroke(new RectF(cx - (6.2f * dpi), cy - (5.6f * dpi), 12.4f * dpi, 12.4f * dpi), 6.2f * dpi, sw, hex, 0.96f);
                ctx.DrawLine(cx, cy - (8.2f * dpi), cx, cy - (0.6f * dpi), sw, hex, 1f);
                break;
            }

            case TileKind.Restart:
            {
                ctx.DrawRoundedRectStroke(new RectF(cx - (6f * dpi), cy - (6f * dpi), 12f * dpi, 12f * dpi), 6f * dpi, sw, hex, 0.95f);
                Span<float> tip = [cx + (2.5f * dpi), cy - (7.6f * dpi), cx + (6.6f * dpi), cy - (5.2f * dpi), cx + (3.2f * dpi), cy - (2.4f * dpi)];
                ctx.DrawPolygon(tip, hex, 0.98f, fill: true, strokeWidthPx: 0f);
                break;
            }

            case TileKind.Hibernate:
            {
                ctx.DrawRoundedRectStroke(new RectF(cx - (6f * dpi), cy - (6f * dpi), 12f * dpi, 12f * dpi), 6f * dpi, sw, hex, 0.90f);
                ctx.DrawLine(cx, cy - (3.8f * dpi), cx, cy + (3.8f * dpi), sw * 0.85f, hex, 0.90f);
                ctx.DrawLine(cx - (3.8f * dpi), cy, cx + (3.8f * dpi), cy, sw * 0.85f, hex, 0.90f);
                ctx.DrawCircle(cx, cy, 1.5f * dpi, hex, 0.95f);
                break;
            }

            case TileKind.Cancel:
            {
                float r = 5.4f * dpi;
                ctx.DrawLine(cx - r, cy - r, cx + r, cy + r, sw, hex, 0.96f);
                ctx.DrawLine(cx + r, cy - r, cx - r, cy + r, sw, hex, 0.96f);
                break;
            }
        }
    }

    private static void DrawSleepMiniIcon(IRenderContext ctx, float cx, float cy, float dpi, string hex)
    {
        float r = 4.2f * dpi;
        ctx.DrawRoundedRectStroke(new RectF(cx - r, cy - r, r * 2f, r * 2f), r, Math.Max(1.1f, 1.3f * dpi), hex, 0.88f);
        ctx.DrawCircle(cx + (1.4f * dpi), cy - (1.2f * dpi), 1.4f * dpi, hex, 0.55f);
    }

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "...";
        for (int len = text.Length - 1; len > 2; len--)
        {
            string candidate = string.Concat(text.AsSpan(0, len), ellipsis);
            if (context.MeasureTextWidth(candidate, fontSizeDip, weight, false) <= maxWidthPx)
            {
                return candidate;
            }
        }

        return ellipsis;
    }
}
