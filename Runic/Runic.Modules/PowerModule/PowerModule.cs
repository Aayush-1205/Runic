using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.PowerModule;

/// <summary>
/// Pure net10.0 dedicated Power icon pill reusing IPowerActionService:
/// Lock, Sleep, Hibernate, Sign Out, Restart, and Shut Down (with two-click confirm guard).
/// </summary>
public sealed class PowerModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.power";
    public const string PopoverId = "runic.power.popover";

    private readonly IPowerActionService _powerService;
    private bool _showHibernate = true;
    private bool _showSignOut = true;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 0;
    public string PopoverOwnerId => PopoverId;

    public PowerModule(IPowerActionService powerService)
    {
        ArgumentNullException.ThrowIfNull(powerService);
        _powerService = powerService;
    }

    public IPopoverContent CreatePopoverContent() => new PowerPopoverContent(_powerService, _showHibernate, _showSignOut);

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
        return new ModuleSize(Math.Min(maxWidth, 24f), Math.Min(maxHeight, 24f));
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
    private const float PreferredWidthDip = 256f;
    private readonly IPowerActionService _powerService;
    private readonly bool _showHibernate;
    private readonly bool _showSignOut;
    private readonly List<(RectF Bounds, PowerActionKind Action)> _tiles = [];
    private PowerActionKind? _confirmAction;
    private DateTimeOffset _confirmExpiresUtc;
    private string? _statusText;

    public string Id => PowerModule.PopoverId;

    public PowerPopoverContent(IPowerActionService powerService, bool showHibernate = true, bool showSignOut = true)
    {
        ArgumentNullException.ThrowIfNull(powerService);
        _powerService = powerService;
        _showHibernate = showHibernate;
        _showSignOut = showSignOut;
    }

    public void OnOpened()
    {
        _confirmAction = null;
        _statusText = null;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        List<(string Label, PowerActionKind Action, bool Destructive)> actions = BuildActions();
        int rows = (int)Math.Ceiling(actions.Count / 2d);
        float h = 30f + (rows * 34f) + 18f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _tiles.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        if (_confirmAction.HasValue && DateTimeOffset.UtcNow > _confirmExpiresUtc)
        {
            _confirmAction = null;
        }

        context.DrawText("Power", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 28f * dpi;

        List<(string Label, PowerActionKind Action, bool Destructive)> actions = BuildActions();
        float gap = 8f * dpi;
        float tileW = (contentBoundsPx.Width - gap) * 0.5f;
        float tileH = 28f * dpi;

        for (int i = 0; i < actions.Count; i++)
        {
            (string label, PowerActionKind kind, bool destructive) = actions[i];
            int col = i % 2;
            int row = i / 2;
            RectF tile = new(contentBoundsPx.X + (col * (tileW + gap)), y + (row * (tileH + (6f * dpi))), tileW, tileH);
            _tiles.Add((tile, kind));

            bool confirming = _confirmAction == kind;
            string bgHex = destructive ? tokens.AlertCriticalHex : tokens.BorderColorHex;
            float bgAlpha = confirming ? 0.85f : (destructive ? 0.18f : 0.14f);
            string textHex = confirming ? "#FFFFFF" : (destructive ? tokens.AlertCriticalHex : tokens.TextPrimaryHex);
            string display = confirming ? $"Confirm?" : label;

            context.DrawRoundedRect(tile, 6f * dpi, bgHex, bgAlpha);
            float tw = context.MeasureTextWidth(display, font - 1f, 600, false);
            context.DrawText(display, tile.X + ((tileW - tw) * 0.5f), tile.Y + (tileH * 0.5f), textHex, 0.96f, font - 1f, 600, false);
        }

        if (!string.IsNullOrEmpty(_statusText))
        {
            context.DrawText(_statusText, contentBoundsPx.X, contentBoundsPx.Bottom - (8f * dpi), tokens.TextSecondaryHex, 0.82f, Math.Max(9.5f, font - 2f), 400, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        for (int i = 0; i < _tiles.Count; i++)
        {
            (RectF bounds, PowerActionKind action) = _tiles[i];
            if (input.X >= bounds.X && input.X < bounds.Right && input.Y >= bounds.Y && input.Y < bounds.Bottom)
            {
                bool destructive = action is PowerActionKind.Restart or PowerActionKind.ShutDown or PowerActionKind.SignOut;
                if (destructive)
                {
                    if (_confirmAction == action && DateTimeOffset.UtcNow <= _confirmExpiresUtc)
                    {
                        _confirmAction = null;
                        _ = _powerService.Execute(action, out string? err);
                        _statusText = err;
                    }
                    else
                    {
                        _confirmAction = action;
                        _confirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                        _statusText = "Click again within 4s to confirm.";
                    }
                }
                else
                {
                    _ = _powerService.Execute(action, out string? err);
                    _statusText = err;
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private List<(string Label, PowerActionKind Action, bool Destructive)> BuildActions()
    {
        List<(string Label, PowerActionKind Action, bool Destructive)> list =
        [
            ("Lock", PowerActionKind.Lock, false),
            ("Sleep", PowerActionKind.Sleep, false),
        ];

        if (_showHibernate)
        {
            list.Add(("Hibernate", PowerActionKind.Hibernate, false));
        }

        if (_showSignOut)
        {
            list.Add(("Sign Out", PowerActionKind.SignOut, true));
        }

        list.Add(("Restart", PowerActionKind.Restart, true));
        list.Add(("Shut Down", PowerActionKind.ShutDown, true));
        return list;
    }
}
