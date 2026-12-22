using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.WebDrawerModule;

/// <summary>
/// Pure net10.0 pinned bookmarks &amp; dev-links Rune with quick-open and lazy mini drawer window trigger.
/// </summary>
public sealed class WebDrawerModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.webdrawer";
    public const string PopoverId = "runic.webdrawer.popover";

    private readonly IWebDrawerService _service;
    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 4;
    public string PopoverOwnerId => PopoverId;

    public WebDrawerModule(IWebDrawerService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public IPopoverContent CreatePopoverContent() => new WebDrawerPopoverContent(_service);

    public void Initialize(IModuleContext context) { }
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
        float r = 6f * dpi;
        context.DrawCircle(cx, cy, r, tokens.AccentHex, 0.24f);
        context.DrawLine(cx - r, cy, cx + r, cy, Math.Max(1f, dpi), tokens.TextPrimaryHex, 0.85f);
        context.DrawLine(cx, cy - r, cx, cy + r, Math.Max(1f, dpi), tokens.TextPrimaryHex, 0.85f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class WebDrawerPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 288f;
    private readonly IWebDrawerService _service;
    private RectF _openDrawerBtnPx = RectF.Empty;
    private readonly List<(RectF Bounds, string Url)> _rows = [];

    public string Id => WebDrawerModule.PopoverId;

    public WebDrawerPopoverContent(IWebDrawerService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(8, _service.Bookmarks.Count);
        float h = 30f + (Math.Max(1, visible) * 32f);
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

        context.DrawText("Web Drawer", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        float dw = 78f * dpi;
        _openDrawerBtnPx = new RectF(contentBoundsPx.Right - dw, y, dw, 20f * dpi);
        context.DrawRoundedRect(_openDrawerBtnPx, 5f * dpi, tokens.AccentHex, 0.24f);
        float dtw = context.MeasureTextWidth("Mini Window", font - 2f, 600, false);
        context.DrawText("Mini Window", _openDrawerBtnPx.X + ((dw - dtw) * 0.5f), _openDrawerBtnPx.Y + (10f * dpi), tokens.AccentHex, 0.96f, font - 2f, 600, false);
        y += 28f * dpi;

        IReadOnlyList<BookmarkEntry> items = _service.Bookmarks;
        if (items.Count == 0)
        {
            context.DrawText("No pinned bookmarks.", contentBoundsPx.X, y + (14f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < items.Count && i < 8; i++)
        {
            BookmarkEntry b = items[i];
            RectF row = new(contentBoundsPx.X, y, contentBoundsPx.Width, 28f * dpi);
            context.DrawRoundedRect(row, 6f * dpi, tokens.BorderColorHex, 0.08f);
            context.DrawText(b.Title, row.X + (8f * dpi), row.Y + (10f * dpi), tokens.TextPrimaryHex, 0.95f, font - 1f, 500, false);
            context.DrawText(b.Category, row.Right - (40f * dpi), row.Y + (14f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(9f, font - 2.5f), 500, false);
            string urlPreview = b.Url.Length > 34 ? b.Url[..34] + "…" : b.Url;
            context.DrawText(urlPreview, row.X + (8f * dpi), row.Y + (21f * dpi), tokens.TextSecondaryHex, 0.65f, Math.Max(8.5f, font - 3f), 400, false);
            _rows.Add((row, b.Url));
            y += 32f * dpi;
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_openDrawerBtnPx, input.X, input.Y))
        {
            _service.RequestOpenDrawer(null);
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            if (Contains(_rows[i].Bounds, input.X, input.Y))
            {
                _ = _service.OpenUrl(_rows[i].Url, out _);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
