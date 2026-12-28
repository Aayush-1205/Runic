using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.WebDrawerModule;

/// <summary>
/// Pure net10.0 pinned bookmarks &amp; dev-links Rune with horizontal tinted site tiles,
/// cached favicons, category filters, inline add/edit form, and hover actions.
/// </summary>
public sealed class WebDrawerModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.webdrawer";
    public const string PopoverId = "runic.webdrawer.popover";

    private readonly IWebDrawerService _service;
    private readonly Action<IReadOnlyList<BookmarkEntry>>? _onBookmarksPersisted;
    private string _tintMode = "Auto";

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 4;
    public string PopoverOwnerId => PopoverId;

    public WebDrawerModule(IWebDrawerService service, Action<IReadOnlyList<BookmarkEntry>>? onBookmarksPersisted = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _onBookmarksPersisted = onBookmarksPersisted;
    }

    public IPopoverContent CreatePopoverContent() => new WebDrawerPopoverContent(_service, _tintMode, _onBookmarksPersisted);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Settings.TryGetValue("tintMode", out string? mode) && !string.IsNullOrWhiteSpace(mode))
        {
            _tintMode = mode.Trim();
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
    private const float PreferredWidthDip = 620f;
    private const int Columns = 4;

    private static readonly string[] DeterministicPalette =
    [
        "#38BDF8",
        "#34D399",
        "#A78BFA",
        "#F59E0B",
        "#F472B6",
        "#60A5FA",
        "#2DD4BF",
        "#FB923C",
    ];

    private static readonly string[] StoneCorePalette =
    [
        "#F59E0B",
        "#84CC16",
        "#D97706",
        "#65A30D",
        "#EA580C",
        "#FBBF24",
        "#A3AAA2",
        "#FB923C",
    ];

    private readonly IWebDrawerService _service;
    private readonly string _tintMode;
    private readonly Action<IReadOnlyList<BookmarkEntry>>? _onBookmarksPersisted;
    private const int MaxFaviconCacheEntries = 64;
    private readonly Dictionary<string, byte[]> _faviconBytesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _faviconCacheOrder = new();

    private readonly List<(string Category, RectF Bounds)> _filterHits = [];
    private readonly List<TileHit> _tileHits = [];
    private readonly List<(int FieldIndex, RectF Bounds)> _formFieldHits = [];

    private RectF _openDrawerBtnPx = RectF.Empty;
    private RectF _addTilePx = RectF.Empty;
    private RectF _saveBtnPx = RectF.Empty;
    private RectF _cancelBtnPx = RectF.Empty;

    private string _activeCategory = "All";
    private string? _hoveredTileId;

    private bool _isEditingForm;
    private string? _editingBookmarkId;
    private int _focusedField; // 0=Title, 1=URL, 2=Category, 3=Color
    private string _formTitle = string.Empty;
    private string _formUrl = string.Empty;
    private string _formCategory = "Dev";
    private string _formColor = string.Empty;
    private string? _formError;

    public string Id => WebDrawerModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;
    public bool RequestTemporaryFocusOnOpen => _isEditingForm;

    public WebDrawerPopoverContent(
        IWebDrawerService service,
        string tintMode = "Auto",
        Action<IReadOnlyList<BookmarkEntry>>? onBookmarksPersisted = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _tintMode = tintMode;
        _onBookmarksPersisted = onBookmarksPersisted;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        List<BookmarkEntry> filtered = GetFilteredBookmarks();
        int totalTiles = filtered.Count + 1; // + "+ Add a site"
        int rows = Math.Max(1, (int)Math.Ceiling(totalTiles / (double)Columns));
        float gridH = Math.Min(3, rows) * 86f;
        float formH = _isEditingForm ? 108f : 0f;
        float h = 66f + gridH + formH;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _filterHits.Clear();
        _tileHits.Clear();
        _formFieldHits.Clear();
        _addTilePx = RectF.Empty;
        _saveBtnPx = RectF.Empty;
        _cancelBtnPx = RectF.Empty;

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float x = contentBoundsPx.X;
        float y = contentBoundsPx.Y;
        float w = contentBoundsPx.Width;

        // Header + category filter chips + Mini Window button
        float dw = 84f * dpi;
        _openDrawerBtnPx = new RectF(contentBoundsPx.Right - dw, y, dw, 22f * dpi);
        context.DrawRoundedRect(_openDrawerBtnPx, 6f * dpi, tokens.AccentHex, 0.22f);
        float dtw = context.MeasureTextWidth("Mini Window", Math.Max(9.5f, font - 2f), 600, false);
        context.DrawText("Mini Window", _openDrawerBtnPx.X + ((dw - dtw) * 0.5f), _openDrawerBtnPx.Y + (11f * dpi), tokens.AccentHex, 0.98f, Math.Max(9.5f, font - 2f), 600, false);

        List<string> categories = BuildCategories();
        float chipX = x;
        float chipFs = Math.Max(9.5f, font - 2f);
        float chipH = 22f * dpi;
        for (int i = 0; i < categories.Count; i++)
        {
            string cat = categories[i];
            float cw = context.MeasureTextWidth(cat, chipFs, 600, false) + (16f * dpi);
            if (chipX + cw > _openDrawerBtnPx.X - (48f * dpi))
            {
                break;
            }

            RectF chip = new(chipX, y, cw, chipH);
            bool active = string.Equals(cat, _activeCategory, StringComparison.OrdinalIgnoreCase);
            context.DrawRoundedRect(chip, 6f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.26f : 0.10f);
            if (active)
            {
                context.DrawRoundedRectStroke(chip, 6f * dpi, Math.Max(1f, dpi * 0.8f), tokens.AccentHex, 0.55f);
            }

            context.DrawText(cat, chip.X + (8f * dpi), chip.Y + (chipH * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.88f, chipFs, 600, false);
            _filterHits.Add((cat, chip));
            chipX += cw + (6f * dpi);
        }

        List<BookmarkEntry> filtered = GetFilteredBookmarks();
        string countText = string.Create(CultureInfo.InvariantCulture, $"{filtered.Count} sites");
        float cntW = context.MeasureTextWidth(countText, chipFs, 500, true);
        context.DrawText(countText, _openDrawerBtnPx.X - (10f * dpi) - cntW, y + (11f * dpi), tokens.TextSecondaryHex, 0.68f, chipFs, 500, true);

        y += 32f * dpi;

        // Horizontal site tile grid
        float gap = 10f * dpi;
        float tileW = (w - (gap * (Columns - 1))) / Columns;
        float tileH = 76f * dpi;
        int maxShown = Math.Min(filtered.Count, 11);

        int slot = 0;
        for (int i = 0; i < maxShown; i++, slot++)
        {
            int col = slot % Columns;
            int row = slot / Columns;
            float tx = x + (col * (tileW + gap));
            float ty = y + (row * (tileH + gap));
            RectF tile = new(tx, ty, tileW, tileH);

            BookmarkEntry b = filtered[i];
            bool hovered = string.Equals(_hoveredTileId, b.Id, StringComparison.OrdinalIgnoreCase);
            string accentHex = ResolveCardTint(b, tokens);
            float tintOpacity = _tintMode.Equals("Muted", StringComparison.OrdinalIgnoreCase)
                ? (hovered ? 0.16f : 0.10f)
                : _tintMode.Equals("Vibrant", StringComparison.OrdinalIgnoreCase)
                    ? (hovered ? 0.30f : 0.21f)
                    : (hovered ? 0.22f : 0.14f);

            context.DrawRoundedRect(tile, 9f * dpi, accentHex, tintOpacity);
            context.DrawRoundedRectStroke(tile, 9f * dpi, Math.Max(1f, dpi * (hovered ? 1.15f : 0.8f)), hovered ? accentHex : tokens.BorderColorHex, hovered ? 0.65f : 0.18f);

            // Favicon badge
            RectF iconBox = new(tile.X + (10f * dpi), tile.Y + (10f * dpi), 28f * dpi, 28f * dpi);
            DrawFaviconOrFallback(context, b, iconBox, accentHex, tokens);

            // Hover actions: Edit & Remove (vector close)
            RectF removeBtn = RectF.Empty;
            RectF editBtn = RectF.Empty;
            if (hovered)
            {
                removeBtn = new RectF(tile.Right - (22f * dpi), tile.Y + (8f * dpi), 16f * dpi, 16f * dpi);
                editBtn = new RectF(removeBtn.X - (20f * dpi), tile.Y + (8f * dpi), 16f * dpi, 16f * dpi);

                context.DrawRoundedRect(editBtn, 4f * dpi, tokens.BorderColorHex, 0.28f);
                ModuleVectorIcons.DrawEdit(context, editBtn.X + (editBtn.Width * 0.5f), editBtn.Y + (editBtn.Height * 0.5f), 9.5f * dpi, tokens.TextPrimaryHex, 0.94f);

                context.DrawRoundedRect(removeBtn, 4f * dpi, tokens.AlertCriticalHex, 0.30f);
                ModuleVectorIcons.DrawClose(context, removeBtn.X + (removeBtn.Width * 0.5f), removeBtn.Y + (removeBtn.Height * 0.5f), 9f * dpi, "#FFFFFF", 0.96f);
            }

            // Title & truncated domain subtitle
            string title = Truncate(b.Title, 17);
            context.DrawText(title, tile.X + (10f * dpi), tile.Y + (48f * dpi), tokens.TextPrimaryHex, 0.98f, Math.Max(11f, font - 0.8f), 600, false);
            string domain = Truncate(ExtractDomain(b.Url), 20);
            context.DrawText(domain, tile.X + (10f * dpi), tile.Y + (62f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(9f, font - 2.5f), 400, false);

            _tileHits.Add(new TileHit(b, tile, editBtn, removeBtn));
        }

        // Dashed "+ Add a site" card
        int addCol = slot % Columns;
        int addRow = slot / Columns;
        _addTilePx = new RectF(x + (addCol * (tileW + gap)), y + (addRow * (tileH + gap)), tileW, tileH);
        context.DrawRoundedRect(_addTilePx, 9f * dpi, tokens.BorderColorHex, 0.05f);
        DrawDashedRect(context, _addTilePx, 9f * dpi, tokens.BorderColorHex, 0.32f, dpi);
        float plusFs = Math.Max(14f, font + 2f);
        float plusW = context.MeasureTextWidth("+", plusFs, 500, false);
        context.DrawText("+", _addTilePx.X + ((tileW - plusW) * 0.5f), _addTilePx.Y + (28f * dpi), tokens.TextSecondaryHex, 0.88f, plusFs, 500, false);
        float addFs = Math.Max(10f, font - 1.8f);
        float addW = context.MeasureTextWidth("Add a site", addFs, 500, false);
        context.DrawText("Add a site", _addTilePx.X + ((tileW - addW) * 0.5f), _addTilePx.Y + (48f * dpi), tokens.TextSecondaryHex, 0.82f, addFs, 500, false);

        if (_isEditingForm)
        {
            float formTop = y + (((addRow + 1) * (tileH + gap)) + (2f * dpi));
            RenderInlineForm(context, new RectF(x, formTop, w, 98f * dpi), tokens);
        }
    }

    private void RenderInlineForm(IRenderContext context, RectF formBounds, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float font = tokens.BaseFontSizeDip;
        context.DrawRoundedRect(formBounds, 9f * dpi, tokens.BorderColorHex, 0.10f);
        context.DrawRoundedRectStroke(formBounds, 9f * dpi, Math.Max(1f, dpi * 0.9f), tokens.AccentHex, 0.36f);

        float pad = 10f * dpi;
        float innerW = formBounds.Width - (pad * 2f);
        float halfGap = 8f * dpi;
        float fieldW = (innerW - halfGap) * 0.5f;
        float fieldH = 24f * dpi;
        float r1 = formBounds.Y + (10f * dpi);
        float r2 = r1 + fieldH + (8f * dpi);

        DrawField(context, 0, new RectF(formBounds.X + pad, r1, fieldW, fieldH), "Title", _formTitle, tokens);
        DrawField(context, 1, new RectF(formBounds.X + pad + fieldW + halfGap, r1, fieldW, fieldH), "URL (https://...)", _formUrl, tokens);
        DrawField(context, 2, new RectF(formBounds.X + pad, r2, fieldW * 0.62f, fieldH), "Category", _formCategory, tokens);
        DrawField(context, 3, new RectF(formBounds.X + pad + (fieldW * 0.62f) + halfGap, r2, fieldW * 0.38f, fieldH), "Color #hex", _formColor, tokens);

        float btnY = r2;
        float btnW = 58f * dpi;
        _saveBtnPx = new RectF(formBounds.Right - pad - btnW, btnY, btnW, fieldH);
        _cancelBtnPx = new RectF(_saveBtnPx.X - (6f * dpi) - btnW, btnY, btnW, fieldH);

        context.DrawRoundedRect(_cancelBtnPx, 6f * dpi, tokens.BorderColorHex, 0.14f);
        float ctw = context.MeasureTextWidth("Cancel", Math.Max(9.5f, font - 2f), 600, false);
        context.DrawText("Cancel", _cancelBtnPx.X + ((btnW - ctw) * 0.5f), _cancelBtnPx.Y + (fieldH * 0.5f), tokens.TextSecondaryHex, 0.92f, Math.Max(9.5f, font - 2f), 600, false);

        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        context.DrawRoundedRect(_saveBtnPx, 6f * dpi, tokens.AccentHex, isStoneCore ? 0.94f : 0.85f);
        float stw = context.MeasureTextWidth("Save", Math.Max(9.5f, font - 2f), 600, false);
        context.DrawText("Save", _saveBtnPx.X + ((btnW - stw) * 0.5f), _saveBtnPx.Y + (fieldH * 0.5f), isStoneCore ? "#14120C" : "#FFFFFF", 1f, Math.Max(9.5f, font - 2f), 600, false);

        if (!string.IsNullOrEmpty(_formError))
        {
            context.DrawText(_formError, formBounds.X + pad, formBounds.Bottom - (10f * dpi), tokens.AlertCriticalHex, 0.95f, Math.Max(9f, font - 2.5f), 500, false);
        }
        else
        {
            string hint = _editingBookmarkId is null ? "Add a site (Tab switches fields, Enter saves)" : "Editing site (Tab switches fields, Enter saves)";
            context.DrawText(hint, formBounds.X + pad, formBounds.Bottom - (10f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(9f, font - 2.8f), 400, false);
        }
    }

    private void DrawField(IRenderContext context, int index, RectF bounds, string placeholder, string value, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float fs = Math.Max(9.5f, tokens.BaseFontSizeDip - 2f);
        bool focused = _focusedField == index;
        context.DrawRoundedRect(bounds, 5f * dpi, tokens.SurfaceTintHex, 0.45f);
        context.DrawRoundedRectStroke(bounds, 5f * dpi, Math.Max(1f, dpi * (focused ? 1.2f : 0.7f)), focused ? tokens.AccentHex : tokens.BorderColorHex, focused ? 0.80f : 0.25f);

        string display = string.IsNullOrEmpty(value) ? placeholder : value;
        if (focused && !string.IsNullOrEmpty(value))
        {
            display = value + "|";
        }

        context.DrawText(Truncate(display, 26), bounds.X + (7f * dpi), bounds.Y + (bounds.Height * 0.5f), string.IsNullOrEmpty(value) ? tokens.TextSecondaryHex : tokens.TextPrimaryHex, string.IsNullOrEmpty(value) ? 0.58f : 0.96f, fs, 500, false);
        _formFieldHits.Add((index, bounds));
    }

    private void DrawFaviconOrFallback(IRenderContext context, BookmarkEntry b, RectF iconBox, string accentHex, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        string? favPath = _service.GetFaviconPath(b.Url);
        if (!string.IsNullOrEmpty(favPath))
        {
            byte[]? bytes = LoadCachedFaviconBytes(favPath);
            if (bytes is { Length: > 0 })
            {
                context.DrawRoundedRect(iconBox, 7f * dpi, "#FFFFFF", 0.08f);
                context.DrawImageFitRounded("fav:" + favPath, bytes, iconBox, 7f * dpi, 1f);
                return;
            }
        }

        context.DrawRoundedRect(iconBox, 7f * dpi, accentHex, 0.30f);
        string initial = !string.IsNullOrWhiteSpace(b.Title) ? b.Title[..1].ToUpperInvariant() : "W";
        float ifs = Math.Max(12f, tokens.BaseFontSizeDip + 1f);
        float iw = context.MeasureTextWidth(initial, ifs, 700, false);
        context.DrawText(initial, iconBox.X + ((iconBox.Width - iw) * 0.5f), iconBox.Y + (iconBox.Height * 0.5f), "#FFFFFF", 0.96f, ifs, 700, false);
    }

    private byte[]? LoadCachedFaviconBytes(string diskPath)
    {
        if (_faviconBytesCache.TryGetValue(diskPath, out byte[]? cached))
        {
            return cached;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(diskPath);
            if (bytes.Length > 0 && bytes.Length <= 65_536)
            {
                if (!_faviconBytesCache.ContainsKey(diskPath))
                {
                    while (_faviconBytesCache.Count >= MaxFaviconCacheEntries && _faviconCacheOrder.TryDequeue(out string? evicted))
                    {
                        _ = _faviconBytesCache.Remove(evicted);
                    }

                    _faviconCacheOrder.Enqueue(diskPath);
                }

                _faviconBytesCache[diskPath] = bytes;
                return bytes;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Graceful fallback to initial tile.
        }

        return null;
    }

    private string ResolveCardTint(BookmarkEntry b, ThemeTokens tokens)
    {
        if (!string.IsNullOrWhiteSpace(b.ColorHex) && b.ColorHex.Trim().StartsWith('#'))
        {
            return b.ColorHex.Trim();
        }

        string? extracted = _service.GetFaviconTintHex(b.Url);
        if (!string.IsNullOrWhiteSpace(extracted))
        {
            return extracted;
        }

        string domain = ExtractDomain(b.Url);
        int hash = 17;
        for (int i = 0; i < domain.Length; i++)
        {
            hash = unchecked((hash * 31) + char.ToLowerInvariant(domain[i]));
        }

        string[] palette = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase)
            ? StoneCorePalette
            : DeterministicPalette;
        int idx = Math.Abs(hash) % palette.Length;
        return palette[idx];
    }

    private List<string> BuildCategories()
    {
        List<string> cats = ["All", "Dev", "Docs", "Media"];
        IReadOnlyList<BookmarkEntry> all = _service.Bookmarks;
        for (int i = 0; i < all.Count; i++)
        {
            string cat = all[i].Category;
            if (!string.IsNullOrWhiteSpace(cat) && !cats.Exists(c => string.Equals(c, cat, StringComparison.OrdinalIgnoreCase)))
            {
                cats.Add(cat);
            }
        }

        return cats;
    }

    private List<BookmarkEntry> GetFilteredBookmarks()
    {
        IReadOnlyList<BookmarkEntry> all = _service.Bookmarks;
        if (string.Equals(_activeCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            return [.. all];
        }

        List<BookmarkEntry> filtered = [];
        for (int i = 0; i < all.Count; i++)
        {
            if (string.Equals(all[i].Category, _activeCategory, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(all[i]);
            }
        }

        return filtered;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            string? nextHover = null;
            for (int i = 0; i < _tileHits.Count; i++)
            {
                if (Contains(_tileHits[i].TileBounds, input.X, input.Y))
                {
                    nextHover = _tileHits[i].Entry.Id;
                    break;
                }
            }

            if (!string.Equals(nextHover, _hoveredTileId, StringComparison.OrdinalIgnoreCase))
            {
                _hoveredTileId = nextHover;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_openDrawerBtnPx, input.X, input.Y))
        {
            _service.RequestOpenDrawer(null);
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        for (int i = 0; i < _filterHits.Count; i++)
        {
            if (Contains(_filterHits[i].Bounds, input.X, input.Y))
            {
                _activeCategory = _filterHits[i].Category;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (_isEditingForm)
        {
            for (int i = 0; i < _formFieldHits.Count; i++)
            {
                if (Contains(_formFieldHits[i].Bounds, input.X, input.Y))
                {
                    _focusedField = _formFieldHits[i].FieldIndex;
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
                }
            }

            if (Contains(_cancelBtnPx, input.X, input.Y))
            {
                CloseForm();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_saveBtnPx, input.X, input.Y))
            {
                CommitForm();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (Contains(_addTilePx, input.X, input.Y))
        {
            _isEditingForm = true;
            _editingBookmarkId = null;
            _focusedField = 0;
            _formTitle = string.Empty;
            _formUrl = "https://";
            _formCategory = string.Equals(_activeCategory, "All", StringComparison.OrdinalIgnoreCase) ? "Dev" : _activeCategory;
            _formColor = string.Empty;
            _formError = null;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        for (int i = 0; i < _tileHits.Count; i++)
        {
            TileHit t = _tileHits[i];
            if (Contains(t.RemoveBounds, input.X, input.Y))
            {
                _service.RemoveBookmark(t.Entry.Id);
                _onBookmarksPersisted?.Invoke(_service.Bookmarks);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(t.EditBounds, input.X, input.Y))
            {
                _isEditingForm = true;
                _editingBookmarkId = t.Entry.Id;
                _focusedField = 0;
                _formTitle = t.Entry.Title;
                _formUrl = t.Entry.Url;
                _formCategory = t.Entry.Category;
                _formColor = t.Entry.ColorHex ?? string.Empty;
                _formError = null;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
            }

            if (Contains(t.TileBounds, input.X, input.Y))
            {
                _ = _service.OpenUrl(t.Entry.Url, out _);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
    }

    public bool OnTextInput(char ch)
    {
        if (!_isEditingForm || char.IsControl(ch))
        {
            return false;
        }

        switch (_focusedField)
        {
            case 0:
                if (_formTitle.Length < 40) _formTitle += ch;
                break;
            case 1:
                if (_formUrl.Length < 128) _formUrl += ch;
                break;
            case 2:
                if (_formCategory.Length < 20) _formCategory += ch;
                break;
            case 3:
                if (_formColor.Length < 7) _formColor += ch;
                break;
        }

        _formError = null;
        return true;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (!_isEditingForm)
        {
            return false;
        }

        const int VkBack = 0x08;
        const int VkTab = 0x09;
        const int VkReturn = 0x0D;
        const int VkEscape = 0x1B;

        if (virtualKey == VkTab)
        {
            _focusedField = (_focusedField + 1) % 4;
            return true;
        }

        if (virtualKey == VkEscape)
        {
            CloseForm();
            return true;
        }

        if (virtualKey == VkReturn)
        {
            CommitForm();
            return true;
        }

        if (virtualKey == VkBack)
        {
            switch (_focusedField)
            {
                case 0:
                    if (_formTitle.Length > 0) _formTitle = _formTitle[..^1];
                    break;
                case 1:
                    if (_formUrl.Length > 0) _formUrl = _formUrl[..^1];
                    break;
                case 2:
                    if (_formCategory.Length > 0) _formCategory = _formCategory[..^1];
                    break;
                case 3:
                    if (_formColor.Length > 0) _formColor = _formColor[..^1];
                    break;
            }

            return true;
        }

        return false;
    }

    private void CommitForm()
    {
        if (string.IsNullOrWhiteSpace(_formUrl) || string.Equals(_formUrl.Trim(), "https://", StringComparison.OrdinalIgnoreCase))
        {
            _formError = "Enter a valid URL.";
            return;
        }

        string title = string.IsNullOrWhiteSpace(_formTitle) ? ExtractDomain(_formUrl) : _formTitle.Trim();
        string category = string.IsNullOrWhiteSpace(_formCategory) ? "General" : _formCategory.Trim();
        string? color = string.IsNullOrWhiteSpace(_formColor) ? null : _formColor.Trim();
        if (color is not null && !color.StartsWith('#'))
        {
            color = "#" + color;
        }

        if (_editingBookmarkId is null)
        {
            _service.AddBookmark(new BookmarkEntry(Guid.NewGuid().ToString("N")[..10], title, _formUrl.Trim(), category, color));
        }
        else
        {
            _service.UpdateBookmark(new BookmarkEntry(_editingBookmarkId, title, _formUrl.Trim(), category, color));
        }

        _onBookmarksPersisted?.Invoke(_service.Bookmarks);
        CloseForm();
    }

    private void CloseForm()
    {
        _isEditingForm = false;
        _editingBookmarkId = null;
        _formError = null;
    }

    private static void DrawDashedRect(IRenderContext context, RectF rect, float radius, string colorHex, float opacity, float dpi)
    {
        float seg = 6f * dpi;
        float gap = 5f * dpi;
        float sw = Math.Max(1f, dpi * 0.9f);
        float inset = radius * 0.35f;

        for (float x = rect.X + inset; x < rect.Right - inset; x += seg + gap)
        {
            float end = Math.Min(x + seg, rect.Right - inset);
            context.DrawLine(x, rect.Y, end, rect.Y, sw, colorHex, opacity);
            context.DrawLine(x, rect.Bottom, end, rect.Bottom, sw, colorHex, opacity);
        }

        for (float y = rect.Y + inset; y < rect.Bottom - inset; y += seg + gap)
        {
            float end = Math.Min(y + seg, rect.Bottom - inset);
            context.DrawLine(rect.X, y, rect.X, end, sw, colorHex, opacity);
            context.DrawLine(rect.Right, y, rect.Right, end, sw, colorHex, opacity);
        }
    }

    private static string ExtractDomain(string url)
    {
        string trimmed = url.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            return uri.IsDefaultPort ? host : string.Create(CultureInfo.InvariantCulture, $"{host}:{uri.Port}");
        }

        return url;
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length > maxLen ? text[..(maxLen - 1)] + "…" : text;

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private readonly record struct TileHit(BookmarkEntry Entry, RectF TileBounds, RectF EditBounds, RectF RemoveBounds);
}
