using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClipboardModule;

/// <summary>
/// Upgraded Clipboard History popover with live search (temporary focus elevation),
/// category filter chips (All, Text, Links, Images, Files, Colors), pinned items that
/// survive Clear, inline image thumbnails, file count badges, remove buttons, and OLE drag-out.
/// </summary>
public sealed class ClipboardPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 352f;
    private const float HeaderHeightDip = 26f;
    private const float SearchHeightDip = 26f;
    private const float FilterRowHeightDip = 24f;
    private const float RowHeightDip = 32f;
    private const float EmptyHeightDip = 52f;
    private const int MaxVisibleItems = 9;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;

    private readonly IClipboardService _clipboardService;
    private readonly Action _closePopover;
    private readonly Action<string>? _beginTextDrag;
    private readonly Action<string[]>? _beginFileDrag;

    private readonly List<ClipboardRowHit> _itemRows = [];
    private readonly List<(RectF Bounds, FilterKind Kind)> _filterChips = [];
    private RectF _clearButtonPx = RectF.Empty;
    private RectF _searchBoxPx = RectF.Empty;

    private FilterKind _activeFilter = FilterKind.All;
    private string _searchQuery = string.Empty;
    private bool _searchFocused;
    private string? _hoveredKey;
    private ClipboardEntry? _dragCandidate;
    private float _dragStartX;
    private float _dragStartY;
    private bool _dragStarted;
    private float _lastDpi = 1f;

    public string Id => ClipboardModule.PopoverId;

    public ClipboardPopoverContent(
        IClipboardService clipboardService,
        Action closePopover,
        Action<string>? beginTextDrag = null,
        Action<string[]>? beginFileDrag = null)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _clipboardService = clipboardService;
        _closePopover = closePopover;
        _beginTextDrag = beginTextDrag;
        _beginFileDrag = beginFileDrag;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxVisibleItems, GetFilteredEntries().Count);
        float height = HeaderHeightDip + 4f + SearchHeightDip + 6f + FilterRowHeightDip + 6f
            + (visible == 0 ? EmptyHeightDip : visible * (RowHeightDip + 2f));
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _itemRows.Clear();
        _filterChips.Clear();

        float dpi = context.DpiScale;
        _lastDpi = dpi;
        ThemeTokens tokens = context.Tokens;
        float fontDip = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<ClipboardEntry> allHistory = _clipboardService.History;
        string title = allHistory.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Clipboard ({allHistory.Count})")
            : "Clipboard";
        context.DrawText(title, contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, tabularNumerals: true);

        if (allHistory.Count > 0)
        {
            float clearW = 48f * dpi;
            float clearH = 22f * dpi;
            _clearButtonPx = new RectF(contentBoundsPx.Right - clearW, y + (1f * dpi), clearW, clearH);
            bool clearHot = string.Equals(_hoveredKey, "clear", StringComparison.Ordinal);
            context.DrawRoundedRect(
                _clearButtonPx,
                6f * dpi,
                clearHot ? tokens.AlertCriticalHex : tokens.BorderColorHex,
                clearHot ? 0.24f : 0.12f);

            string clearLabel = "Clear";
            float clearLabelW = context.MeasureTextWidth(clearLabel, fontDip - 1.5f, 500, false);
            context.DrawText(
                clearLabel,
                _clearButtonPx.X + ((clearW - clearLabelW) * 0.5f),
                _clearButtonPx.Y + (clearH * 0.5f),
                clearHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex,
                1f,
                fontDip - 1.5f,
                500,
                tabularNumerals: false);
        }
        else
        {
            _clearButtonPx = RectF.Empty;
        }

        y += (HeaderHeightDip + 4f) * dpi;

        // Search input box
        float searchH = SearchHeightDip * dpi;
        _searchBoxPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, searchH);
        context.DrawRoundedRect(_searchBoxPx, 6f * dpi, tokens.BorderColorHex, _searchFocused ? 0.14f : 0.08f);
        context.DrawRoundedRectStroke(
            _searchBoxPx,
            6f * dpi,
            Math.Max(1f, dpi),
            _searchFocused ? tokens.AccentHex : tokens.BorderColorHex,
            _searchFocused ? 0.70f : 0.18f);

        float searchMidY = _searchBoxPx.Y + (searchH * 0.5f);
        string searchDisplay = _searchQuery.Length > 0
            ? (_searchFocused ? $"{_searchQuery}|" : _searchQuery)
            : "Search clipboard...";
        context.DrawText(
            ClipText(context, searchDisplay, _searchBoxPx.Width - (16f * dpi), fontDip - 1f, 400),
            _searchBoxPx.X + (8f * dpi),
            searchMidY,
            _searchQuery.Length > 0 ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
            _searchQuery.Length > 0 ? 0.96f : 0.60f,
            fontDip - 1f,
            400,
            false);

        y += searchH + (6f * dpi);

        // Category filter chips
        (FilterKind Kind, string Label)[] chips =
        [
            (FilterKind.All, "All"),
            (FilterKind.Text, "Text"),
            (FilterKind.Links, "Links"),
            (FilterKind.Images, "Images"),
            (FilterKind.Files, "Files"),
            (FilterKind.Colors, "Colors"),
        ];
        float chipGap = 4f * dpi;
        float chipH = FilterRowHeightDip * dpi;
        float chipW = (contentBoundsPx.Width - (chipGap * (chips.Length - 1))) / chips.Length;
        float chipFont = Math.Max(9f, fontDip - 2.2f);
        for (int i = 0; i < chips.Length; i++)
        {
            (FilterKind kind, string label) = chips[i];
            RectF chipRect = new(contentBoundsPx.X + (i * (chipW + chipGap)), y, chipW, chipH);
            _filterChips.Add((chipRect, kind));
            bool active = _activeFilter == kind;
            context.DrawRoundedRect(chipRect, 5f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.22f : 0.08f);
            float lw = context.MeasureTextWidth(label, chipFont, active ? 600 : 500, false);
            context.DrawText(label, chipRect.X + ((chipW - lw) * 0.5f), chipRect.Y + (chipH * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.82f, chipFont, active ? 600 : 500, false);
        }

        y += chipH + (6f * dpi);

        List<ClipboardEntry> filtered = GetFilteredEntries();
        if (filtered.Count == 0)
        {
            string emptyText = allHistory.Count == 0
                ? "No snippets yet. Copy text, links, images, or files."
                : "No items match your filter.";
            context.DrawText(
                emptyText,
                contentBoundsPx.X,
                y + (EmptyHeightDip * 0.42f * dpi),
                tokens.TextSecondaryHex,
                0.78f,
                fontDip - 0.5f,
                tokens.FontWeight,
                tabularNumerals: false);
            return;
        }

        int count = Math.Min(MaxVisibleItems, filtered.Count);
        float rowH = RowHeightDip * dpi;
        float btnSize = 20f * dpi;

        for (int i = 0; i < count; i++)
        {
            ClipboardEntry entry = filtered[i];
            RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rowH);
            float midY = rowRect.Y + (rowH * 0.5f);

            RectF removeRect = new(rowRect.Right - btnSize - (4f * dpi), midY - (btnSize * 0.5f), btnSize, btnSize);
            RectF pinRect = new(removeRect.X - btnSize - (3f * dpi), midY - (btnSize * 0.5f), btnSize, btnSize);
            _itemRows.Add(new ClipboardRowHit(rowRect, pinRect, removeRect, entry));

            bool rowHot = string.Equals(_hoveredKey, string.Create(CultureInfo.InvariantCulture, $"row:{i}"), StringComparison.Ordinal);
            bool pinHot = string.Equals(_hoveredKey, string.Create(CultureInfo.InvariantCulture, $"pin:{i}"), StringComparison.Ordinal);
            bool remHot = string.Equals(_hoveredKey, string.Create(CultureInfo.InvariantCulture, $"rem:{i}"), StringComparison.Ordinal);

            context.DrawRoundedRect(
                rowRect,
                6f * dpi,
                rowHot ? tokens.AccentHex : (entry.IsPinned ? tokens.AccentHex : tokens.BorderColorHex),
                rowHot ? 0.18f : (entry.IsPinned ? 0.10f : 0.06f));

            // Pin button
            context.DrawRoundedRect(pinRect, 4f * dpi, entry.IsPinned || pinHot ? tokens.AccentHex : tokens.BorderColorHex, entry.IsPinned ? 0.28f : (pinHot ? 0.18f : 0.08f));
            context.DrawCircle(pinRect.X + (btnSize * 0.5f), midY, 3f * dpi, entry.IsPinned ? tokens.AccentHex : tokens.TextSecondaryHex, entry.IsPinned ? 1f : 0.55f);

            // Remove button
            context.DrawRoundedRect(removeRect, 4f * dpi, remHot ? tokens.AlertCriticalHex : tokens.BorderColorHex, remHot ? 0.26f : 0.08f);
            float xw = context.MeasureTextWidth("×", fontDip - 1f, 500, false);
            context.DrawText("×", removeRect.X + ((btnSize - xw) * 0.5f), midY, remHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, 0.92f, fontDip - 1f, 500, false);

            // Leading preview thumbnail / swatch / badge
            float textX = rowRect.X + (8f * dpi);
            if (entry.Kind == ClipboardEntryKind.ColorHex)
            {
                float swatchSize = 16f * dpi;
                RectF swatchRect = new(textX, midY - (swatchSize * 0.5f), swatchSize, swatchSize);
                context.DrawRoundedRect(swatchRect, 4f * dpi, entry.Text.Trim(), 1f);
                context.DrawRoundedRectStroke(swatchRect, 4f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.35f);
                textX += swatchSize + (8f * dpi);
            }
            else if (entry.Kind == ClipboardEntryKind.Image && entry.ImageBytes is { Length: > 0 })
            {
                float thumbSize = 22f * dpi;
                RectF thumbRect = new(textX, midY - (thumbSize * 0.5f), thumbSize, thumbSize);
                context.DrawImageRounded($"clip:{entry.Id:N}", entry.ImageBytes, thumbRect, 4f * dpi, 1f);
                context.DrawRoundedRectStroke(thumbRect, 4f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.24f);
                textX += thumbSize + (8f * dpi);
            }
            else if (entry.Kind is ClipboardEntryKind.Link or ClipboardEntryKind.Files)
            {
                string tag = entry.Kind == ClipboardEntryKind.Link ? "URL" : "DIR";
                if (entry.Kind == ClipboardEntryKind.Files && entry.FilePaths is { Count: > 0 } fps)
                {
                    tag = fps.Count == 1 ? "FILE" : string.Create(CultureInfo.InvariantCulture, $"{fps.Count}F");
                }

                float tagFont = Math.Max(8.5f, fontDip - 3f);
                float tw = context.MeasureTextWidth(tag, tagFont, 600, true);
                float badgeW = Math.Max(26f * dpi, tw + (8f * dpi));
                RectF badge = new(textX, midY - (8f * dpi), badgeW, 16f * dpi);
                context.DrawRoundedRect(badge, 4f * dpi, tokens.AccentHex, 0.16f);
                context.DrawText(tag, badge.X + ((badgeW - tw) * 0.5f), midY, tokens.AccentHex, 0.95f, tagFont, 600, true);
                textX += badgeW + (7f * dpi);
            }

            string preview = NormalizePreview(entry.Text);
            float maxTextW = Math.Max(24f * dpi, pinRect.X - textX - (6f * dpi));
            string clipped = ClipText(context, preview, maxTextW, fontDip - 1f, entry.Kind == ClipboardEntryKind.ColorHex ? 600 : tokens.FontWeight);
            context.DrawText(
                clipped,
                textX,
                midY,
                rowHot || entry.IsPinned ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
                rowHot || entry.IsPinned ? 1f : 0.90f,
                fontDip - 1f,
                entry.Kind == ClipboardEntryKind.ColorHex ? 600 : tokens.FontWeight,
                tabularNumerals: entry.Kind == ClipboardEntryKind.ColorHex);

            y += rowH + (2f * dpi);
        }
    }

    public bool OnTextInput(char ch)
    {
        if (!_searchFocused || char.IsControl(ch))
        {
            return false;
        }

        if (_searchQuery.Length < 64)
        {
            _searchQuery += ch;
            return true;
        }

        return false;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (!_searchFocused)
        {
            return false;
        }

        if (virtualKey == VkBack)
        {
            if (_searchQuery.Length > 0)
            {
                _searchQuery = _searchQuery[..^1];
                return true;
            }

            return false;
        }

        if (virtualKey == VkEscape)
        {
            if (_searchQuery.Length > 0)
            {
                _searchQuery = string.Empty;
                return true;
            }

            _searchFocused = false;
            return false;
        }

        if (virtualKey == VkReturn)
        {
            List<ClipboardEntry> matches = GetFilteredEntries();
            if (matches.Count > 0)
            {
                _ = _clipboardService.CopyEntryToClipboard(matches[0].Id);
                _closePopover();
                return true;
            }
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            if (_dragCandidate is not null && !_dragStarted)
            {
                float dx = input.X - _dragStartX;
                float dy = input.Y - _dragStartY;
                float threshold = 6f * Math.Max(0.5f, _lastDpi);
                if ((dx * dx) + (dy * dy) >= threshold * threshold)
                {
                    ClipboardEntry candidate = _dragCandidate;
                    _dragStarted = true;
                    _dragCandidate = null;
                    if (candidate.Kind == ClipboardEntryKind.Files && candidate.FilePaths is { Count: > 0 } && _beginFileDrag is not null)
                    {
                        _beginFileDrag([.. candidate.FilePaths]);
                        return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                    }

                    if (candidate.Kind is ClipboardEntryKind.Text or ClipboardEntryKind.Link or ClipboardEntryKind.ColorHex && _beginTextDrag is not null)
                    {
                        _beginTextDrag(candidate.Text);
                        return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                    }
                }
            }

            string? nextKey = FindHitKey(input.X, input.Y);
            if (!string.Equals(nextKey, _hoveredKey, StringComparison.Ordinal))
            {
                _hoveredKey = nextKey;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            if (_dragCandidate is not null && !_dragStarted)
            {
                Guid id = _dragCandidate.Id;
                _dragCandidate = null;
                _ = _clipboardService.CopyEntryToClipboard(id);
                _closePopover();
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            _dragCandidate = null;
            _dragStarted = false;
            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredKey is not null)
            {
                _hoveredKey = null;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_searchBoxPx, input.X, input.Y))
        {
            _searchFocused = true;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        _searchFocused = false;

        if (Contains(_clearButtonPx, input.X, input.Y))
        {
            _clipboardService.Clear(includePinned: false);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _filterChips.Count; i++)
        {
            if (Contains(_filterChips[i].Bounds, input.X, input.Y))
            {
                _activeFilter = _filterChips[i].Kind;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        for (int i = 0; i < _itemRows.Count; i++)
        {
            ClipboardRowHit hit = _itemRows[i];
            if (Contains(hit.PinRect, input.X, input.Y))
            {
                _ = _clipboardService.TogglePin(hit.Entry.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(hit.RemoveRect, input.X, input.Y))
            {
                _ = _clipboardService.RemoveEntry(hit.Entry.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(hit.RowRect, input.X, input.Y))
            {
                _dragCandidate = hit.Entry;
                _dragStartX = input.X;
                _dragStartY = input.Y;
                _dragStarted = false;
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
    }

    private List<ClipboardEntry> GetFilteredEntries()
    {
        IReadOnlyList<ClipboardEntry> all = _clipboardService.History;
        string query = _searchQuery.Trim();
        List<ClipboardEntry> result = new(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            ClipboardEntry e = all[i];
            if (!MatchesFilter(e.Kind, _activeFilter))
            {
                continue;
            }

            if (query.Length > 0 && !e.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(e);
        }

        return result;
    }

    private static bool MatchesFilter(ClipboardEntryKind kind, FilterKind filter) => filter switch
    {
        FilterKind.Text => kind == ClipboardEntryKind.Text,
        FilterKind.Links => kind == ClipboardEntryKind.Link,
        FilterKind.Images => kind == ClipboardEntryKind.Image,
        FilterKind.Files => kind == ClipboardEntryKind.Files,
        FilterKind.Colors => kind == ClipboardEntryKind.ColorHex,
        _ => true,
    };

    private string? FindHitKey(float x, float y)
    {
        if (Contains(_clearButtonPx, x, y))
        {
            return "clear";
        }

        for (int i = 0; i < _itemRows.Count; i++)
        {
            if (Contains(_itemRows[i].PinRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"pin:{i}");
            }

            if (Contains(_itemRows[i].RemoveRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"rem:{i}");
            }

            if (Contains(_itemRows[i].RowRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"row:{i}");
            }
        }

        return null;
    }

    private static string NormalizePreview(string raw) =>
        raw.Replace("\r\n", " ", StringComparison.Ordinal)
           .Replace('\n', ' ')
           .Replace('\r', ' ')
           .Replace('\t', ' ')
           .Trim();

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "...";
        int len = Math.Min(text.Length - 1, 96);
        while (len > 2)
        {
            string candidate = string.Concat(text.AsSpan(0, len), ellipsis);
            if (context.MeasureTextWidth(candidate, fontSizeDip, weight, false) <= maxWidthPx)
            {
                return candidate;
            }

            len--;
        }

        return ellipsis;
    }

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;

    private enum FilterKind
    {
        All = 0,
        Text = 1,
        Links = 2,
        Images = 3,
        Files = 4,
        Colors = 5,
    }

    private readonly record struct ClipboardRowHit(RectF RowRect, RectF PinRect, RectF RemoveRect, ClipboardEntry Entry);
}
