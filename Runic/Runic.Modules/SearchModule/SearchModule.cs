using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.SearchModule;

/// <summary>
/// Pure net10.0 Universal Search Rune with keyboard navigation (↑/↓/Enter/Esc)
/// searching Start Menu apps, Runic quick actions, and recent File Shelf / Clipboard items.
/// </summary>
public sealed class SearchModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.search";
    public const string PopoverId = "runic.search.popover";

    private readonly ISearchService _searchService;
    private readonly Action _closePopover;
    private int _maxResults = 8;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 2;
    public string PopoverOwnerId => PopoverId;

    public SearchModule(ISearchService searchService, Action closePopover)
    {
        ArgumentNullException.ThrowIfNull(searchService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _searchService = searchService;
        _closePopover = closePopover;
    }

    public IPopoverContent CreatePopoverContent() => new SearchPopoverContent(_searchService, _closePopover, _maxResults);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Settings.TryGetValue("maxResults", out string? raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
        {
            _maxResults = Math.Clamp(m, 3, 20);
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
        float cx = bounds.X + (bounds.Width * 0.45f);
        float cy = bounds.Y + (bounds.Height * 0.47f);
        float r = 4.6f * dpi;
        context.DrawCircle(cx, cy, r, tokens.TextPrimaryHex, 0.22f);
        context.DrawLine(cx + (r * 0.72f), cy + (r * 0.72f), cx + (r * 1.45f), cy + (r * 1.45f), Math.Max(1.4f, 1.5f * dpi), tokens.TextPrimaryHex, 0.92f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class SearchPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 368f;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;
    private const int VkUp = 0x26;
    private const int VkDown = 0x28;

    private readonly ISearchService _searchService;
    private readonly Action _closePopover;
    private readonly int _maxResults;
    private string _query = string.Empty;
    private List<SearchResultItem> _results = [];
    private int _selectedIndex;
    private readonly List<RectF> _rowRects = [];

    public string Id => SearchModule.PopoverId;
    public bool RequestTemporaryFocusOnOpen => true;

    public SearchPopoverContent(ISearchService searchService, Action closePopover, int maxResults = 8)
    {
        ArgumentNullException.ThrowIfNull(searchService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _searchService = searchService;
        _closePopover = closePopover;
        _maxResults = Math.Clamp(maxResults, 3, 20);
        _results = _searchService.Search(string.Empty, _maxResults);
    }

    public void OnOpened()
    {
        _query = string.Empty;
        _selectedIndex = 0;
        _results = _searchService.Search(string.Empty, _maxResults);
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int rows = Math.Max(1, Math.Min(_maxResults, _results.Count));
        float h = 38f + (rows * 34f) + 18f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rowRects.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        RectF searchBox = new(contentBoundsPx.X, y, contentBoundsPx.Width, 30f * dpi);
        context.DrawRoundedRect(searchBox, 8f * dpi, tokens.BorderColorHex, 0.14f);
        string text = _query.Length == 0 ? "Search apps, actions, files... (↑/↓ Enter)" : _query + "▏";
        context.DrawText(text, searchBox.X + (10f * dpi), searchBox.Y + (15f * dpi), _query.Length == 0 ? tokens.TextSecondaryHex : tokens.TextPrimaryHex, _query.Length == 0 ? 0.68f : 0.98f, font, 500, false);
        y += 38f * dpi;

        if (_results.Count == 0)
        {
            context.DrawText("No matching results.", contentBoundsPx.X + (4f * dpi), y + (14f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < _results.Count && i < _maxResults; i++)
        {
            SearchResultItem item = _results[i];
            RectF row = new(contentBoundsPx.X, y, contentBoundsPx.Width, 30f * dpi);
            _rowRects.Add(row);

            bool selected = i == _selectedIndex;
            if (selected)
            {
                context.DrawRoundedRect(row, 6f * dpi, tokens.AccentHex, 0.22f);
            }

            string badge = item.Kind switch
            {
                SearchResultKind.Action => "ACT",
                SearchResultKind.App => "APP",
                SearchResultKind.RecentFile => "FILE",
                _ => "CLIP",
            };
            RectF bRect = new(row.X + (6f * dpi), row.Y + (7f * dpi), 32f * dpi, 16f * dpi);
            context.DrawRoundedRect(bRect, 4f * dpi, tokens.BorderColorHex, 0.16f);
            float bw = context.MeasureTextWidth(badge, 8f, 700, true);
            context.DrawText(badge, bRect.X + ((bRect.Width - bw) * 0.5f), row.Y + (15f * dpi), selected ? tokens.AccentHex : tokens.TextSecondaryHex, 0.92f, 8f, 700, true);

            string title = item.Title.Length > 34 ? item.Title[..34] + "…" : item.Title;
            context.DrawText(title, bRect.Right + (8f * dpi), row.Y + (11f * dpi), tokens.TextPrimaryHex, 0.96f, font - 1f, 500, false);
            context.DrawText(item.Subtitle, bRect.Right + (8f * dpi), row.Y + (23f * dpi), tokens.TextSecondaryHex, 0.70f, Math.Max(9f, font - 2.5f), 400, false);
            y += 34f * dpi;
        }
    }

    public bool OnTextInput(char ch)
    {
        if (char.IsControl(ch) || _query.Length >= 80)
        {
            return false;
        }

        _query += ch;
        RefreshResults();
        return true;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (virtualKey == VkBack && _query.Length > 0)
        {
            _query = _query[..^1];
            RefreshResults();
            return true;
        }

        if (virtualKey == VkDown && _results.Count > 0)
        {
            _selectedIndex = (_selectedIndex + 1) % _results.Count;
            return true;
        }

        if (virtualKey == VkUp && _results.Count > 0)
        {
            _selectedIndex = (_selectedIndex - 1 + _results.Count) % _results.Count;
            return true;
        }

        if (virtualKey == VkReturn && _results.Count > 0 && _selectedIndex < _results.Count)
        {
            _ = _searchService.Execute(_results[_selectedIndex], out _);
            _closePopover();
            return true;
        }

        if (virtualKey == VkEscape && _query.Length > 0)
        {
            _query = string.Empty;
            RefreshResults();
            return true;
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        for (int i = 0; i < _rowRects.Count && i < _results.Count; i++)
        {
            RectF r = _rowRects[i];
            if (input.X >= r.X && input.X < r.Right && input.Y >= r.Y && input.Y < r.Bottom)
            {
                _ = _searchService.Execute(_results[i], out _);
                _closePopover();
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: true);
    }

    private void RefreshResults()
    {
        _results = _searchService.Search(_query, _maxResults);
        _selectedIndex = 0;
    }
}
