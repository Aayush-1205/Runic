using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Redesigned horizontal thumbnail File Shelf storing path references only (zero copying).
/// Includes type filter chips (All, Images, Docs, Media, Archives), collapsible search toggle,
/// native File / Folder picker menu, two-click Clear confirmation, smooth horizontal scrolling
/// with overflow chevrons, real image thumbnails (&lt;= 512 KB lazy cache), color-coded vector
/// type badges, hover Open / Reveal / Remove actions, dashed drop-zone border, and OLE drag-out.
/// </summary>
public sealed class FileShelfPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 620f;
    private const float HeaderHeightDip = 28f;
    private const float FilterRowHeightDip = 24f;
    private const float SearchHeightDip = 26f;
    private const float CardWidthDip = 90f;
    private const float CardHeightDip = 112f;
    private const float CardGapDip = 8f;
    private const float EmptyHeightDip = 86f;
    private const long MaxThumbnailBytes = 524_288;
    private const int MaxThumbnailCacheEntries = 32;
    private const int VkBack = 0x08;
    private const int VkEscape = 0x1B;

    private readonly IFileShelfService _fileShelfService;
    private readonly Action<string> _openPath;
    private readonly Action<string> _revealPath;
    private readonly Action _requestAddFile;
    private readonly Action? _requestAddFolder;
    private readonly Action<string[]>? _beginFileDrag;
    private readonly Action? _requestPopoverInvalidate;
    private readonly Action? _requestPopoverRelayout;
    private readonly bool _showThumbnails;
    private readonly FileShelfSortMode _sortMode;
    private readonly Lock _thumbGate = new();
    private readonly Dictionary<string, byte[]?> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _thumbOrder = new();
    private readonly HashSet<string> _thumbInFlight = new(StringComparer.OrdinalIgnoreCase);

    private FileShelfFilterKind _activeFilter;
    private string _searchQuery = string.Empty;
    private bool _searchExpanded;
    private bool _addMenuOpen;
    private DateTimeOffset _clearConfirmUntilUtc = DateTimeOffset.MinValue;
    private int _scrollIndex;
    private string? _hoveredKey;
    private int _hoveredCardIndex = -1;
    private string? _dragPath;
    private float _dragStartX;
    private float _dragStartY;
    private bool _dragStarted;
    private bool _lastWasEmpty;
    private float _lastDpi = 1f;

    private RectF _addBtnPx = RectF.Empty;
    private RectF _addFilesOptPx = RectF.Empty;
    private RectF _addFolderOptPx = RectF.Empty;
    private RectF _clearBtnPx = RectF.Empty;
    private RectF _searchTogglePx = RectF.Empty;
    private RectF _searchBoxPx = RectF.Empty;
    private RectF _prevChevronPx = RectF.Empty;
    private RectF _nextChevronPx = RectF.Empty;
    private RectF _shelfAreaPx = RectF.Empty;
    private readonly List<(RectF Bounds, FileShelfFilterKind Filter)> _filterChips = [];
    private readonly List<ShelfCardHit> _cards = [];

    public string Id => FileShelfModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;
    public bool RequestTemporaryFocusOnOpen => false;
    public bool WantsTemporaryFocus => _searchExpanded;

    public FileShelfPopoverContent(
        IFileShelfService fileShelfService,
        Action<string> openPath,
        Action<string> revealPath,
        Action requestAddFile,
        Action<string[]>? beginFileDrag = null,
        Action? requestPopoverInvalidate = null,
        bool showThumbnails = true,
        FileShelfSortMode defaultSort = FileShelfSortMode.DateAdded,
        FileShelfFilterKind defaultFilter = FileShelfFilterKind.All,
        Action? requestAddFolder = null,
        Action? requestPopoverRelayout = null)
    {
        ArgumentNullException.ThrowIfNull(fileShelfService);
        ArgumentNullException.ThrowIfNull(openPath);
        ArgumentNullException.ThrowIfNull(revealPath);
        ArgumentNullException.ThrowIfNull(requestAddFile);

        _fileShelfService = fileShelfService;
        _openPath = openPath;
        _revealPath = revealPath;
        _requestAddFile = requestAddFile;
        _requestAddFolder = requestAddFolder;
        _beginFileDrag = beginFileDrag;
        _requestPopoverInvalidate = requestPopoverInvalidate;
        _requestPopoverRelayout = requestPopoverRelayout;
        _showThumbnails = showThumbnails;
        _sortMode = defaultSort;
        _activeFilter = defaultFilter;
        _lastWasEmpty = GetFilteredSortedItems().Count == 0;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        List<FileShelfItem> filtered = GetFilteredSortedItems();
        float bodyH = filtered.Count == 0 ? EmptyHeightDip : CardHeightDip + 8f;
        float height = HeaderHeightDip + 6f + FilterRowHeightDip + 8f + (_searchExpanded ? SearchHeightDip + 8f : 0f) + bodyH;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _filterChips.Clear();
        _cards.Clear();
        _addFilesOptPx = RectF.Empty;
        _addFolderOptPx = RectF.Empty;
        _searchBoxPx = RectF.Empty;
        _prevChevronPx = RectF.Empty;
        _nextChevronPx = RectF.Empty;

        float dpi = context.DpiScale;
        _lastDpi = dpi;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<FileShelfItem> allItems = _fileShelfService.Items;
        List<FileShelfItem> items = GetFilteredSortedItems();

        // Header toolbar
        string title = allItems.Count switch
        {
            0 => "Shelf",
            1 => "Shelf · 1 file",
            _ => string.Create(CultureInfo.InvariantCulture, $"Shelf · {allItems.Count} files"),
        };
        context.DrawText(title, contentBoundsPx.X, y + (HeaderHeightDip * 0.44f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12.5f, font + 0.8f), 600, true);

        float right = contentBoundsPx.Right;
        float btnH = 22f * dpi;
        float btnY = y + (1f * dpi);

        // Clear button (two-click confirm state)
        if (allItems.Count > 0)
        {
            bool confirming = DateTimeOffset.UtcNow < _clearConfirmUntilUtc;
            string clearLabel = confirming ? "Confirm?" : "Clear";
            float clearW = confirming ? 60f * dpi : 48f * dpi;
            _clearBtnPx = new RectF(right - clearW, btnY, clearW, btnH);
            bool clearHot = string.Equals(_hoveredKey, "clear", StringComparison.Ordinal);
            DrawActionPill(
                context,
                _clearBtnPx,
                clearLabel,
                confirming ? tokens.AlertCriticalHex : (clearHot ? tokens.AlertCriticalHex : tokens.BorderColorHex),
                confirming ? 0.34f : (clearHot ? 0.24f : 0.12f),
                confirming || clearHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex,
                Math.Max(9.5f, font - 1.8f));
            right -= clearW + (6f * dpi);
        }
        else
        {
            _clearBtnPx = RectF.Empty;
        }

        // + Add button
        float addW = 56f * dpi;
        _addBtnPx = new RectF(right - addW, btnY, addW, btnH);
        bool addHot = string.Equals(_hoveredKey, "add", StringComparison.Ordinal) || _addMenuOpen;
        DrawActionPill(context, _addBtnPx, "+ Add", tokens.AccentHex, addHot ? 0.34f : 0.22f, tokens.AccentHex, Math.Max(9.5f, font - 1.8f));
        right -= addW + (6f * dpi);

        // Search toggle button
        float searchW = 24f * dpi;
        _searchTogglePx = new RectF(right - searchW, btnY, searchW, btnH);
        bool searchHot = string.Equals(_hoveredKey, "searchToggle", StringComparison.Ordinal) || _searchExpanded;
        context.DrawRoundedRect(_searchTogglePx, 6f * dpi, searchHot ? tokens.AccentHex : tokens.BorderColorHex, searchHot ? 0.22f : 0.12f);
        ModuleVectorIcons.DrawSearch(
            context,
            _searchTogglePx.X + (searchW * 0.5f),
            _searchTogglePx.Y + (btnH * 0.5f),
            12f * dpi,
            searchHot ? tokens.AccentHex : tokens.TextSecondaryHex,
            0.96f);

        y += (HeaderHeightDip + 6f) * dpi;

        // Compact type filter chips row
        (FileShelfFilterKind Filter, string Label)[] filters =
        [
            (FileShelfFilterKind.All, "All"),
            (FileShelfFilterKind.Images, "Images"),
            (FileShelfFilterKind.Docs, "Docs"),
            (FileShelfFilterKind.Media, "Media"),
            (FileShelfFilterKind.Archives, "Archives"),
        ];
        float fx = contentBoundsPx.X;
        float fh = FilterRowHeightDip * dpi;
        for (int i = 0; i < filters.Length; i++)
        {
            var f = filters[i];
            bool active = _activeFilter == f.Filter;
            float lw = context.MeasureTextWidth(f.Label, Math.Max(9.5f, font - 2f), active ? 600 : 500, false);
            float cw = lw + (16f * dpi);
            RectF chip = new(fx, y, cw, fh - (2f * dpi));
            context.DrawRoundedRect(chip, chip.Height * 0.5f, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.26f : 0.10f);
            if (active)
            {
                context.DrawRoundedRectStroke(chip, chip.Height * 0.5f, Math.Max(1f, dpi), tokens.AccentHex, 0.46f);
            }

            context.DrawText(f.Label, chip.X + ((cw - lw) * 0.5f), chip.Y + (chip.Height * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.82f, Math.Max(9.5f, font - 2f), active ? 600 : 500, false);
            _filterChips.Add((chip, f.Filter));
            fx += cw + (5f * dpi);
        }

        // Right-aligned hint
        string hint = "Drop files or folders";
        float hw = context.MeasureTextWidth(hint, Math.Max(9f, font - 2.6f), 400, false);
        if (fx + hw + (12f * dpi) < contentBoundsPx.Right)
        {
            context.DrawText(hint, contentBoundsPx.Right - hw, y + ((fh - (2f * dpi)) * 0.5f), tokens.TextSecondaryHex, 0.52f, Math.Max(9f, font - 2.6f), 400, false);
        }

        y += fh + (6f * dpi);

        // Collapsible search box
        if (_searchExpanded)
        {
            _searchBoxPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, SearchHeightDip * dpi);
            context.DrawRoundedRect(_searchBoxPx, 7f * dpi, tokens.BorderColorHex, 0.14f);
            context.DrawRoundedRectStroke(_searchBoxPx, 7f * dpi, Math.Max(1f, dpi), tokens.AccentHex, 0.46f);
            string display = string.IsNullOrEmpty(_searchQuery) ? "Filter by filename…" : _searchQuery;
            context.DrawText(display, _searchBoxPx.X + (10f * dpi), _searchBoxPx.Y + (_searchBoxPx.Height * 0.5f), string.IsNullOrEmpty(_searchQuery) ? tokens.TextSecondaryHex : tokens.TextPrimaryHex, string.IsNullOrEmpty(_searchQuery) ? 0.62f : 0.96f, font - 1f, 400, false);
            y += (SearchHeightDip + 8f) * dpi;
        }

        // Shelf horizontal area — strictly bounded by contentBoundsPx so it can never overshoot the card border
        float shelfH = Math.Max(0f, contentBoundsPx.Bottom - y);
        _shelfAreaPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, shelfH);

        if (items.Count == 0)
        {
            FileShelfModule.DrawDashedRoundedRect(context, new RectF(_shelfAreaPx.X + dpi, _shelfAreaPx.Y + dpi, _shelfAreaPx.Width - (2f * dpi), _shelfAreaPx.Height - (2f * dpi)), 10f * dpi, Math.Max(1.2f, 1.3f * dpi), tokens.BorderColorHex, 0.42f);
            string emptyMsg = allItems.Count == 0
                ? "Drop files or folders here — paths only, zero copying"
                : "No items match this filter";
            float ew = context.MeasureTextWidth(emptyMsg, font - 1f, 500, false);
            context.DrawText(emptyMsg, _shelfAreaPx.X + ((_shelfAreaPx.Width - ew) * 0.5f), _shelfAreaPx.Y + (_shelfAreaPx.Height * 0.5f), tokens.TextSecondaryHex, 0.72f, font - 1f, 500, false);
        }
        else
        {
            RenderHorizontalCards(context, _shelfAreaPx, items);
        }

        // Mini Add dropdown menu (Files... / Folder...) rendered on top
        if (_addMenuOpen && !_addBtnPx.IsEmpty)
        {
            float menuW = 108f * dpi;
            float rowH = 26f * dpi;
            float menuX = Math.Max(contentBoundsPx.X, _addBtnPx.Right - menuW);
            float menuY = _addBtnPx.Bottom + (4f * dpi);
            RectF menuRect = new(menuX, menuY, menuW, rowH * 2f + (6f * dpi));
            context.DrawRoundedRect(menuRect, 8f * dpi, tokens.SurfaceTintHex, 0.96f);
            context.DrawRoundedRectStroke(menuRect, 8f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.34f);

            _addFilesOptPx = new RectF(menuX + (3f * dpi), menuY + (3f * dpi), menuW - (6f * dpi), rowH);
            bool fHot = string.Equals(_hoveredKey, "addFiles", StringComparison.Ordinal);
            if (fHot) context.DrawRoundedRect(_addFilesOptPx, 6f * dpi, tokens.AccentHex, 0.22f);
            context.DrawText("Add Files…", _addFilesOptPx.X + (9f * dpi), _addFilesOptPx.Y + (rowH * 0.5f), tokens.TextPrimaryHex, 0.96f, Math.Max(9.5f, font - 1.6f), 500, false);

            _addFolderOptPx = new RectF(menuX + (3f * dpi), _addFilesOptPx.Bottom, menuW - (6f * dpi), rowH);
            bool dHot = string.Equals(_hoveredKey, "addFolder", StringComparison.Ordinal);
            if (dHot) context.DrawRoundedRect(_addFolderOptPx, 6f * dpi, tokens.AccentHex, 0.22f);
            context.DrawText("Add Folder…", _addFolderOptPx.X + (9f * dpi), _addFolderOptPx.Y + (rowH * 0.5f), tokens.TextPrimaryHex, 0.96f, Math.Max(9.5f, font - 1.6f), 500, false);
        }
    }

    private void RenderHorizontalCards(IRenderContext context, RectF area, List<FileShelfItem> items)
    {
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;

        float cardW = CardWidthDip * dpi;
        float cardH = CardHeightDip * dpi;
        float gap = CardGapDip * dpi;
        int fitCount = Math.Max(1, (int)Math.Floor((area.Width + gap) / (cardW + gap)));
        int maxScroll = Math.Max(0, items.Count - fitCount);
        _scrollIndex = Math.Clamp(_scrollIndex, 0, maxScroll);

        float x = area.X;
        float cardY = area.Y + (2f * dpi);

        for (int i = _scrollIndex; i < items.Count && i < _scrollIndex + fitCount; i++)
        {
            FileShelfItem item = items[i];
            RectF card = new(x, cardY, cardW, cardH);
            bool cardHot = _hoveredCardIndex == i;

            context.DrawRoundedRect(card, 10f * dpi, cardHot ? tokens.BorderColorHex : tokens.BorderColorHex, cardHot ? 0.18f : 0.10f);
            context.DrawRoundedRectStroke(card, 10f * dpi, Math.Max(1f, dpi), cardHot ? tokens.AccentHex : tokens.BorderColorHex, cardHot ? 0.55f : 0.18f);

            // Thumbnail / vector badge preview area
            RectF thumbRect = new(card.X + (6f * dpi), card.Y + (6f * dpi), card.Width - (12f * dpi), 62f * dpi);
            bool drewImage = false;
            if (_showThumbnails && !item.IsDirectory && IsImageExtension(item.Extension))
            {
                byte[]? bytes = TryGetOrQueueThumbnail(item.FullPath);
                if (bytes is { Length: > 0 })
                {
                    context.DrawImageFitRounded("shelf:" + item.FullPath, bytes, thumbRect, 7f * dpi, 1f);
                    drewImage = true;
                }
            }

            if (!drewImage)
            {
                DrawTypeBadgeCard(context, thumbRect, item, tokens);
            }

            // Filename + subtle meta below thumbnail
            string clipped = ClipText(context, item.FileName, card.Width - (12f * dpi), Math.Max(9f, font - 2f), 500);
            float nameW = context.MeasureTextWidth(clipped, Math.Max(9f, font - 2f), 500, false);
            context.DrawText(clipped, card.X + ((card.Width - nameW) * 0.5f), thumbRect.Bottom + (13f * dpi), tokens.TextPrimaryHex, 0.96f, Math.Max(9f, font - 2f), 500, false);

            string meta = item.IsDirectory ? "Folder" : FormatFileSize(item.FileSizeBytes);
            float mw = context.MeasureTextWidth(meta, Math.Max(8.5f, font - 2.8f), 400, true);
            context.DrawText(meta, card.X + ((card.Width - mw) * 0.5f), thumbRect.Bottom + (27f * dpi), tokens.TextSecondaryHex, 0.65f, Math.Max(8.5f, font - 2.8f), 400, true);

            // Hover overlay actions: Open, Reveal, Remove (×)
            RectF openRect = RectF.Empty;
            RectF revealRect = RectF.Empty;
            RectF removeRect = RectF.Empty;
            if (cardHot)
            {
                float pillH = 20f * dpi;
                float barY = card.Y + (9f * dpi);
                removeRect = new RectF(card.Right - (22f * dpi), barY, 18f * dpi, pillH);
                context.DrawRoundedRect(removeRect, 5f * dpi, tokens.AlertCriticalHex, 0.85f);
                ModuleVectorIcons.DrawClose(
                    context,
                    removeRect.X + (removeRect.Width * 0.5f),
                    removeRect.Y + (pillH * 0.5f),
                    9f * dpi,
                    "#FFFFFF",
                    1f);

                float actY = thumbRect.Bottom - (22f * dpi);
                float halfW = (thumbRect.Width - (4f * dpi)) * 0.5f;
                openRect = new RectF(thumbRect.X, actY, halfW, 19f * dpi);
                revealRect = new RectF(openRect.Right + (4f * dpi), actY, halfW, 19f * dpi);

                context.DrawRoundedRect(openRect, 5f * dpi, tokens.SurfaceTintHex, 0.86f);
                context.DrawRoundedRect(revealRect, 5f * dpi, tokens.SurfaceTintHex, 0.86f);

                float ow = context.MeasureTextWidth("Open", 8.5f, 600, false);
                context.DrawText("Open", openRect.X + ((halfW - ow) * 0.5f), openRect.Y + (9.5f * dpi), tokens.TextPrimaryHex, 0.98f, 8.5f, 600, false);
                float rw = context.MeasureTextWidth("Show", 8.5f, 600, false);
                context.DrawText("Show", revealRect.X + ((halfW - rw) * 0.5f), revealRect.Y + (9.5f * dpi), tokens.TextSecondaryHex, 0.96f, 8.5f, 600, false);
            }

            _cards.Add(new ShelfCardHit(i, card, item.FullPath, openRect, revealRect, removeRect));
            x += cardW + gap;
        }

        // Scroll chevrons (< and >)
        if (_scrollIndex > 0)
        {
            _prevChevronPx = new RectF(area.X + (2f * dpi), cardY + ((cardH - (34f * dpi)) * 0.5f), 22f * dpi, 34f * dpi);
            context.DrawRoundedRect(_prevChevronPx, 8f * dpi, tokens.SurfaceTintHex, 0.84f);
            context.DrawRoundedRectStroke(_prevChevronPx, 8f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.35f);
            ModuleVectorIcons.DrawChevronLeft(context, _prevChevronPx.X + (_prevChevronPx.Width * 0.5f), _prevChevronPx.Y + (_prevChevronPx.Height * 0.5f), 11f * dpi, tokens.TextPrimaryHex, 0.96f);
        }

        if (_scrollIndex < maxScroll)
        {
            _nextChevronPx = new RectF(area.Right - (24f * dpi), cardY + ((cardH - (34f * dpi)) * 0.5f), 22f * dpi, 34f * dpi);
            context.DrawRoundedRect(_nextChevronPx, 8f * dpi, tokens.SurfaceTintHex, 0.84f);
            context.DrawRoundedRectStroke(_nextChevronPx, 8f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.35f);
            ModuleVectorIcons.DrawChevronRight(context, _nextChevronPx.X + (_nextChevronPx.Width * 0.5f), _nextChevronPx.Y + (_nextChevronPx.Height * 0.5f), 11f * dpi, tokens.TextPrimaryHex, 0.96f);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && Math.Abs(input.WheelDelta) > 0.1f)
        {
            int dir = input.WheelDelta > 0f ? -1 : 1;
            int next = Math.Max(0, _scrollIndex + dir);
            if (next != _scrollIndex)
            {
                _scrollIndex = next;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (input.Kind == PointerEventKind.Move)
        {
            if (_dragPath is not null && !_dragStarted && _beginFileDrag is not null)
            {
                float dx = input.X - _dragStartX;
                float dy = input.Y - _dragStartY;
                if ((dx * dx) + (dy * dy) >= (6f * _lastDpi) * (6f * _lastDpi))
                {
                    _dragStarted = true;
                    string path = _dragPath;
                    _dragPath = null;
                    _beginFileDrag([path]);
                    return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                }
            }

            string? hitKey = FindHoverKey(input.X, input.Y);
            int cardIdx = -1;
            for (int i = 0; i < _cards.Count; i++)
            {
                if (Contains(_cards[i].CardRect, input.X, input.Y))
                {
                    cardIdx = _cards[i].ItemIndex;
                    break;
                }
            }

            if (!string.Equals(hitKey, _hoveredKey, StringComparison.Ordinal) || cardIdx != _hoveredCardIndex)
            {
                _hoveredKey = hitKey;
                _hoveredCardIndex = cardIdx;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            _dragPath = null;
            _dragStarted = false;
            if (_hoveredKey is not null || _hoveredCardIndex != -1)
            {
                _hoveredKey = null;
                _hoveredCardIndex = -1;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            _dragPath = null;
            _dragStarted = false;
            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        // Mini Add dropdown menu hits take precedence
        if (_addMenuOpen)
        {
            if (Contains(_addFilesOptPx, input.X, input.Y))
            {
                _addMenuOpen = false;
                _requestAddFile();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_addFolderOptPx, input.X, input.Y))
            {
                _addMenuOpen = false;
                if (_requestAddFolder is not null)
                {
                    _requestAddFolder();
                }
                else
                {
                    _requestAddFile();
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            _addMenuOpen = false;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_addBtnPx, input.X, input.Y))
        {
            if (_requestAddFolder is not null)
            {
                _addMenuOpen = true;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            _requestAddFile();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_clearBtnPx, input.X, input.Y))
        {
            if (DateTimeOffset.UtcNow < _clearConfirmUntilUtc)
            {
                _clearConfirmUntilUtc = DateTimeOffset.MinValue;
                _fileShelfService.Clear();
                _scrollIndex = 0;
                NotifyIfEmptyTransition();
            }
            else
            {
                _clearConfirmUntilUtc = DateTimeOffset.UtcNow.AddSeconds(4);
            }

            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_searchTogglePx, input.X, input.Y))
        {
            _searchExpanded = !_searchExpanded;
            if (!_searchExpanded)
            {
                _searchQuery = string.Empty;
            }

            RequestRelayoutOrInvalidate();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: _searchExpanded);
        }

        if (Contains(_searchBoxPx, input.X, input.Y))
        {
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        for (int i = 0; i < _filterChips.Count; i++)
        {
            if (Contains(_filterChips[i].Bounds, input.X, input.Y))
            {
                _activeFilter = _filterChips[i].Filter;
                _scrollIndex = 0;
                NotifyIfEmptyTransition();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (Contains(_prevChevronPx, input.X, input.Y))
        {
            _scrollIndex = Math.Max(0, _scrollIndex - 1);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_nextChevronPx, input.X, input.Y))
        {
            _scrollIndex++;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _cards.Count; i++)
        {
            ShelfCardHit card = _cards[i];
            if (Contains(card.RemoveRect, input.X, input.Y))
            {
                _ = _fileShelfService.RemovePath(card.FullPath);
                NotifyIfEmptyTransition();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(card.RevealRect, input.X, input.Y))
            {
                _revealPath(card.FullPath);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(card.OpenRect, input.X, input.Y))
            {
                _openPath(card.FullPath);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(card.CardRect, input.X, input.Y))
            {
                _dragPath = card.FullPath;
                _dragStartX = input.X;
                _dragStartY = input.Y;
                _dragStarted = false;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    public bool IsInteractiveAt(float x, float y)
    {
        if (_addMenuOpen && (Contains(_addFilesOptPx, x, y) || Contains(_addFolderOptPx, x, y)))
        {
            return true;
        }

        if (Contains(_addBtnPx, x, y) ||
            Contains(_clearBtnPx, x, y) ||
            Contains(_searchTogglePx, x, y) ||
            Contains(_prevChevronPx, x, y) ||
            Contains(_nextChevronPx, x, y))
        {
            return true;
        }

        for (int i = 0; i < _filterChips.Count; i++)
        {
            if (Contains(_filterChips[i].Bounds, x, y))
            {
                return true;
            }
        }

        for (int i = 0; i < _cards.Count; i++)
        {
            if (Contains(_cards[i].CardRect, x, y))
            {
                return true;
            }
        }

        return false;
    }

    public bool OnTextInput(char ch)
    {
        if (!_searchExpanded || char.IsControl(ch) || _searchQuery.Length >= 48)
        {
            return false;
        }

        _searchQuery += ch;
        _scrollIndex = 0;
        NotifyIfEmptyTransition();
        return true;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (!_searchExpanded)
        {
            return false;
        }

        if (virtualKey == VkEscape)
        {
            _searchQuery = string.Empty;
            _searchExpanded = false;
            _scrollIndex = 0;
            RequestRelayoutOrInvalidate();
            return true;
        }

        if (virtualKey == VkBack)
        {
            if (_searchQuery.Length > 0)
            {
                int removeCount = _searchQuery.Length >= 2
                    && char.IsLowSurrogate(_searchQuery[^1])
                    && char.IsHighSurrogate(_searchQuery[^2])
                    ? 2
                    : 1;
                _searchQuery = _searchQuery[..^removeCount];
                _scrollIndex = 0;
                NotifyIfEmptyTransition();
            }

            return true;
        }

        return false;
    }

    private void NotifyIfEmptyTransition()
    {
        bool isEmpty = GetFilteredSortedItems().Count == 0;
        if (isEmpty != _lastWasEmpty)
        {
            _lastWasEmpty = isEmpty;
            RequestRelayoutOrInvalidate();
        }
    }

    private void RequestRelayoutOrInvalidate()
    {
        _lastWasEmpty = GetFilteredSortedItems().Count == 0;
        if (_requestPopoverRelayout is not null)
        {
            _requestPopoverRelayout();
        }
        else
        {
            _requestPopoverInvalidate?.Invoke();
        }
    }

    private List<FileShelfItem> GetFilteredSortedItems()
    {
        IReadOnlyList<FileShelfItem> all = _fileShelfService.Items;
        List<FileShelfItem> list = new(all.Count);
        string q = _searchQuery.Trim();

        for (int i = 0; i < all.Count; i++)
        {
            FileShelfItem item = all[i];
            if (_activeFilter != FileShelfFilterKind.All && !MatchesFilter(item, _activeFilter))
            {
                continue;
            }

            if (q.Length > 0 && !item.FileName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(item);
        }

        switch (_sortMode)
        {
            case FileShelfSortMode.Name:
                list.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
                break;
            case FileShelfSortMode.Type:
                list.Sort((a, b) =>
                {
                    if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                    int extCmp = string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase);
                    return extCmp != 0 ? extCmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
                });
                break;
            default:
                list.Sort((a, b) => b.AddedAtUtc.CompareTo(a.AddedAtUtc));
                break;
        }

        return list;
    }

    private static bool MatchesFilter(FileShelfItem item, FileShelfFilterKind filter)
    {
        if (item.IsDirectory)
        {
            return filter == FileShelfFilterKind.All;
        }

        string ext = item.Extension;
        return filter switch
        {
            FileShelfFilterKind.Images => IsImageExtension(ext),
            FileShelfFilterKind.Docs => ext is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".md" or ".csv" or ".rtf",
            FileShelfFilterKind.Media => ext is ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg",
            FileShelfFilterKind.Archives => ext is ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".xz",
            _ => true,
        };
    }

    private static bool IsImageExtension(string ext) =>
        ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    private byte[]? TryGetOrQueueThumbnail(string fullPath)
    {
        lock (_thumbGate)
        {
            if (_thumbCache.TryGetValue(fullPath, out byte[]? cached))
            {
                return cached;
            }

            if (!_thumbInFlight.Add(fullPath))
            {
                return null;
            }
        }

        _ = Task.Run(() =>
        {
            byte[]? loaded = null;
            try
            {
                FileInfo fi = new(fullPath);
                if (fi.Exists && fi.Length is > 0 and <= MaxThumbnailBytes)
                {
                    loaded = File.ReadAllBytes(fullPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                loaded = null;
            }

            lock (_thumbGate)
            {
                _thumbInFlight.Remove(fullPath);
                if (!_thumbCache.ContainsKey(fullPath))
                {
                    while (_thumbCache.Count >= MaxThumbnailCacheEntries && _thumbOrder.TryDequeue(out string? evicted))
                    {
                        _ = _thumbCache.Remove(evicted);
                    }

                    _thumbOrder.Enqueue(fullPath);
                }

                _thumbCache[fullPath] = loaded;
            }

            if (loaded is not null)
            {
                _requestPopoverInvalidate?.Invoke();
            }
        });

        return null;
    }

    private static void DrawTypeBadgeCard(IRenderContext context, RectF rect, FileShelfItem item, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        (string Label, string Tint) = item.IsDirectory
            ? ("DIR", tokens.AlertWarningHex)
            : item.Extension switch
            {
                ".pdf" => ("PDF", "#F87171"),
                ".doc" or ".docx" or ".rtf" or ".txt" or ".md" => ("DOC", isStoneCore ? "#A3AAA2" : "#60A5FA"),
                ".xls" or ".xlsx" or ".csv" => ("XLS", isStoneCore ? "#65A30D" : "#34D399"),
                ".ppt" or ".pptx" => ("PPT", "#FB923C"),
                ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => ("VID", isStoneCore ? "#D97706" : "#C084FC"),
                ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => ("AUD", isStoneCore ? "#84CC16" : "#F472B6"),
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => ("ZIP", "#FBBF24"),
                ".cs" or ".ts" or ".tsx" or ".js" or ".py" or ".json" or ".xml" or ".html" or ".css" => ("CODE", isStoneCore ? "#F59E0B" : "#38BDF8"),
                _ => (item.Extension.Length > 1 ? item.Extension[1..Math.Min(4, item.Extension.Length)].ToUpperInvariant() : "FILE", tokens.AccentHex),
            };

        context.DrawRoundedRect(rect, 7f * dpi, Tint, 0.16f);
        context.DrawRoundedRectStroke(rect, 7f * dpi, Math.Max(1f, dpi), Tint, 0.34f);

        float cx = rect.X + (rect.Width * 0.5f);
        float cy = rect.Y + (rect.Height * 0.5f);
        float tw = context.MeasureTextWidth(Label, 11f, 700, true);
        context.DrawText(Label, cx - (tw * 0.5f), cy, Tint, 0.98f, 11f, 700, true);
    }

    private string? FindHoverKey(float x, float y)
    {
        if (_addMenuOpen)
        {
            if (Contains(_addFilesOptPx, x, y)) return "addFiles";
            if (Contains(_addFolderOptPx, x, y)) return "addFolder";
        }

        if (Contains(_addBtnPx, x, y)) return "add";
        if (Contains(_clearBtnPx, x, y)) return "clear";
        if (Contains(_searchTogglePx, x, y)) return "searchToggle";
        return null;
    }

    internal static string FormatFileSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        if (bytes < 1_048_576) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:0.#} KB");
        if (bytes < 1_073_741_824) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_048_576d:0.#} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_073_741_824d:0.##} GB");
    }

    private static void DrawActionPill(IRenderContext context, RectF rect, string label, string bgHex, float bgOpacity, string textHex, float fontSizeDip)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, 6f * dpi, bgHex, bgOpacity);
        float textW = context.MeasureTextWidth(label, fontSizeDip, 600, false);
        context.DrawText(label, rect.X + ((rect.Width - textW) * 0.5f), rect.Y + (rect.Height * 0.5f), textHex, 0.96f, fontSizeDip, 600, false);
    }

    internal static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "…";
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

    private readonly record struct ShelfCardHit(int ItemIndex, RectF CardRect, string FullPath, RectF OpenRect, RectF RevealRect, RectF RemoveRect);
}
