using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Upgraded File Shelf popover storing path references only (zero copying), with live search,
/// sort chips (Date, Name, Type), geometric file-type icons, lazy cached image thumbnails (&lt;= 512 KB),
/// Open / Reveal / Remove actions, and OLE drag-out past a 6 DIP threshold.
/// </summary>
public sealed class FileShelfPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 368f;
    private const float HeaderHeightDip = 26f;
    private const float SearchHeightDip = 26f;
    private const float SortRowHeightDip = 22f;
    private const float RowHeightDip = 36f;
    private const float EmptyHeightDip = 54f;
    private const int MaxVisibleItems = 8;
    private const long MaxThumbnailBytes = 524_288;
    private const int VkBack = 0x08;
    private const int VkEscape = 0x1B;

    private readonly IFileShelfService _fileShelfService;
    private readonly Action<string> _openPath;
    private readonly Action<string> _revealPath;
    private readonly Action _requestAddFile;
    private readonly Action<string[]>? _beginFileDrag;
    private readonly Action? _requestPopoverInvalidate;
    private readonly bool _showThumbnails;
    private readonly Lock _thumbGate = new();
    private readonly Dictionary<string, byte[]?> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _thumbInFlight = new(StringComparer.OrdinalIgnoreCase);

    private RectF _addButtonPx = RectF.Empty;
    private RectF _clearButtonPx = RectF.Empty;
    private RectF _searchBoxPx = RectF.Empty;
    private readonly List<ShelfRowHit> _rows = [];
    private readonly List<(RectF Bounds, FileShelfSortMode Mode)> _sortChips = [];

    private FileShelfSortMode _sortMode;
    private string _searchQuery = string.Empty;
    private bool _searchFocused;
    private string? _hoveredControlKey;
    private string? _dragPath;
    private float _dragStartX;
    private float _dragStartY;
    private bool _dragStarted;
    private float _lastDpi = 1f;

    public string Id => FileShelfModule.PopoverId;

    public FileShelfPopoverContent(
        IFileShelfService fileShelfService,
        Action<string> openPath,
        Action<string> revealPath,
        Action requestAddFile,
        Action<string[]>? beginFileDrag = null,
        Action? requestPopoverInvalidate = null,
        bool showThumbnails = true,
        FileShelfSortMode defaultSort = FileShelfSortMode.DateAdded)
    {
        ArgumentNullException.ThrowIfNull(fileShelfService);
        ArgumentNullException.ThrowIfNull(openPath);
        ArgumentNullException.ThrowIfNull(revealPath);
        ArgumentNullException.ThrowIfNull(requestAddFile);
        _fileShelfService = fileShelfService;
        _openPath = openPath;
        _revealPath = revealPath;
        _requestAddFile = requestAddFile;
        _beginFileDrag = beginFileDrag;
        _requestPopoverInvalidate = requestPopoverInvalidate;
        _showThumbnails = showThumbnails;
        _sortMode = defaultSort;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxVisibleItems, GetFilteredSortedItems().Count);
        float height = HeaderHeightDip + 4f + SearchHeightDip + 6f + SortRowHeightDip + 6f
            + (visible == 0 ? EmptyHeightDip : visible * (RowHeightDip + 3f));
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rows.Clear();
        _sortChips.Clear();

        float dpi = context.DpiScale;
        _lastDpi = dpi;
        ThemeTokens tokens = context.Tokens;
        float fontDip = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<FileShelfItem> allItems = _fileShelfService.Items;
        string title = allItems.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"File Shelf ({allItems.Count})")
            : "File Shelf";
        context.DrawText(title, contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, tabularNumerals: true);

        float btnH = 22f * dpi;
        float rightCursor = contentBoundsPx.Right;

        if (allItems.Count > 0)
        {
            float clearW = 46f * dpi;
            _clearButtonPx = new RectF(rightCursor - clearW, y + (1f * dpi), clearW, btnH);
            bool clearHot = string.Equals(_hoveredControlKey, "clear", StringComparison.Ordinal);
            DrawActionPill(context, _clearButtonPx, "Clear", clearHot ? tokens.AlertCriticalHex : tokens.BorderColorHex, clearHot ? 0.24f : 0.12f, clearHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip - 1.5f);
            rightCursor -= clearW + (6f * dpi);
        }
        else
        {
            _clearButtonPx = RectF.Empty;
        }

        float addW = 68f * dpi;
        _addButtonPx = new RectF(rightCursor - addW, y + (1f * dpi), addW, btnH);
        bool addHot = string.Equals(_hoveredControlKey, "add", StringComparison.Ordinal);
        DrawActionPill(context, _addButtonPx, "Add File...", tokens.AccentHex, addHot ? 0.30f : 0.18f, tokens.AccentHex, fontDip - 1.5f);

        y += (HeaderHeightDip + 4f) * dpi;

        // Search bar
        float searchH = SearchHeightDip * dpi;
        _searchBoxPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, searchH);
        context.DrawRoundedRect(_searchBoxPx, 6f * dpi, tokens.BorderColorHex, _searchFocused ? 0.14f : 0.08f);
        context.DrawRoundedRectStroke(_searchBoxPx, 6f * dpi, Math.Max(1f, dpi), _searchFocused ? tokens.AccentHex : tokens.BorderColorHex, _searchFocused ? 0.70f : 0.18f);

        string searchText = _searchQuery.Length > 0
            ? (_searchFocused ? $"{_searchQuery}|" : _searchQuery)
            : "Search files...";
        context.DrawText(
            ClipText(context, searchText, _searchBoxPx.Width - (16f * dpi), fontDip - 1f, 400),
            _searchBoxPx.X + (8f * dpi),
            _searchBoxPx.Y + (searchH * 0.5f),
            _searchQuery.Length > 0 ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
            _searchQuery.Length > 0 ? 0.96f : 0.60f,
            fontDip - 1f,
            400,
            false);

        y += searchH + (6f * dpi);

        // Sort mode chips
        (FileShelfSortMode Mode, string Label)[] sorts =
        [
            (FileShelfSortMode.DateAdded, "Date"),
            (FileShelfSortMode.Name, "Name"),
            (FileShelfSortMode.Type, "Type"),
        ];
        float sortLabelW = context.MeasureTextWidth("Sort:", Math.Max(9.5f, fontDip - 2f), 500, false) + (8f * dpi);
        float sortH = SortRowHeightDip * dpi;
        context.DrawText("Sort:", contentBoundsPx.X, y + (sortH * 0.5f), tokens.TextSecondaryHex, 0.75f, Math.Max(9.5f, fontDip - 2f), 500, false);

        float sx = contentBoundsPx.X + sortLabelW;
        float chipW = 48f * dpi;
        float chipGap = 5f * dpi;
        for (int i = 0; i < sorts.Length; i++)
        {
            (FileShelfSortMode mode, string label) = sorts[i];
            RectF chip = new(sx, y, chipW, sortH);
            _sortChips.Add((chip, mode));
            bool active = _sortMode == mode;
            DrawActionPill(context, chip, label, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.22f : 0.08f, active ? tokens.AccentHex : tokens.TextSecondaryHex, Math.Max(9.5f, fontDip - 2f));
            sx += chipW + chipGap;
        }

        y += sortH + (6f * dpi);

        List<FileShelfItem> items = GetFilteredSortedItems();
        if (items.Count == 0)
        {
            string emptyMsg = allItems.Count == 0
                ? "Drop files onto the bar or click Add File..."
                : "No shelf items match your search.";
            context.DrawText(
                emptyMsg,
                contentBoundsPx.X,
                y + (EmptyHeightDip * 0.42f * dpi),
                tokens.TextSecondaryHex,
                0.78f,
                fontDip - 0.5f,
                tokens.FontWeight,
                tabularNumerals: false);
            return;
        }

        int count = Math.Min(MaxVisibleItems, items.Count);
        float rowH = RowHeightDip * dpi;
        float miniH = 21f * dpi;

        for (int i = 0; i < count; i++)
        {
            FileShelfItem item = items[i];
            RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rowH);
            context.DrawRoundedRect(rowRect, 6f * dpi, tokens.BorderColorHex, 0.08f);

            float rowMidY = rowRect.Y + (rowRect.Height * 0.5f);
            float ctrlRight = rowRect.Right - (6f * dpi);

            RectF removeRect = new(ctrlRight - (22f * dpi), rowMidY - (miniH * 0.5f), 22f * dpi, miniH);
            ctrlRight = removeRect.X - (4f * dpi);

            RectF revealRect = new(ctrlRight - (46f * dpi), rowMidY - (miniH * 0.5f), 46f * dpi, miniH);
            ctrlRight = revealRect.X - (4f * dpi);

            RectF openRect = new(ctrlRight - (40f * dpi), rowMidY - (miniH * 0.5f), 40f * dpi, miniH);
            _rows.Add(new ShelfRowHit(rowRect, item.FullPath, openRect, revealRect, removeRect));

            bool openHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"open:{i}"), StringComparison.Ordinal);
            bool revealHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"reveal:{i}"), StringComparison.Ordinal);
            bool removeHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"remove:{i}"), StringComparison.Ordinal);

            DrawActionPill(context, openRect, "Open", tokens.AccentHex, openHot ? 0.28f : 0.14f, tokens.TextPrimaryHex, fontDip - 2f);
            DrawActionPill(context, revealRect, "Reveal", tokens.BorderColorHex, revealHot ? 0.24f : 0.12f, tokens.TextSecondaryHex, fontDip - 2f);
            DrawActionPill(context, removeRect, "×", removeHot ? tokens.AlertCriticalHex : tokens.BorderColorHex, removeHot ? 0.28f : 0.10f, removeHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip - 1f);

            // Leading icon or lazy cached image thumbnail (zero file copying)
            float iconSize = 24f * dpi;
            RectF iconRect = new(rowRect.X + (6f * dpi), rowMidY - (iconSize * 0.5f), iconSize, iconSize);
            byte[]? thumb = _showThumbnails && IsImageExtension(item.Extension) ? GetOrQueueThumbnail(item) : null;
            if (thumb is { Length: > 0 })
            {
                context.DrawImageRounded($"shelf:{item.FullPath}", thumb, iconRect, 4f * dpi, 1f);
                context.DrawRoundedRectStroke(iconRect, 4f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.22f);
            }
            else
            {
                DrawFileTypeIcon(context, iconRect, item, tokens);
            }

            float textX = iconRect.Right + (8f * dpi);
            float maxTextW = Math.Max(32f * dpi, openRect.X - textX - (6f * dpi));
            string clipped = ClipText(context, item.FileName, maxTextW, fontDip - 1f, tokens.FontWeight);
            context.DrawText(clipped, textX, rowRect.Y + (12.5f * dpi), tokens.TextPrimaryHex, 0.96f, fontDip - 1f, tokens.FontWeight, tabularNumerals: false);

            string meta = item.IsDirectory
                ? "Folder"
                : string.IsNullOrEmpty(item.Extension)
                    ? FormatFileSize(item.FileSizeBytes)
                    : $"{item.Extension.TrimStart('.').ToUpperInvariant()} · {FormatFileSize(item.FileSizeBytes)}";
            context.DrawText(ClipText(context, meta, maxTextW, Math.Max(9f, fontDip - 2.5f), 400), textX, rowRect.Y + (25f * dpi), tokens.TextSecondaryHex, 0.70f, Math.Max(9f, fontDip - 2.5f), 400, true);

            y += rowH + (3f * dpi);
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

        if (virtualKey == VkBack && _searchQuery.Length > 0)
        {
            _searchQuery = _searchQuery[..^1];
            return true;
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

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            if (_dragPath is not null && !_dragStarted && _beginFileDrag is not null)
            {
                float dx = input.X - _dragStartX;
                float dy = input.Y - _dragStartY;
                float threshold = 6f * Math.Max(0.5f, _lastDpi);
                if ((dx * dx) + (dy * dy) >= threshold * threshold)
                {
                    string path = _dragPath;
                    _dragStarted = true;
                    _dragPath = null;
                    _beginFileDrag([path]);
                    return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                }
            }

            string? nextKey = FindHitKey(input.X, input.Y);
            if (!string.Equals(nextKey, _hoveredControlKey, StringComparison.Ordinal))
            {
                _hoveredControlKey = nextKey;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            _dragPath = null;
            _dragStarted = false;
            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredControlKey is not null)
            {
                _hoveredControlKey = null;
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

        if (Contains(_addButtonPx, input.X, input.Y))
        {
            _requestAddFile();
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        if (Contains(_clearButtonPx, input.X, input.Y))
        {
            _fileShelfService.Clear();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _sortChips.Count; i++)
        {
            if (Contains(_sortChips[i].Bounds, input.X, input.Y))
            {
                _sortMode = _sortChips[i].Mode;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            ShelfRowHit row = _rows[i];
            if (Contains(row.OpenRect, input.X, input.Y))
            {
                _openPath(row.FullPath);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(row.RevealRect, input.X, input.Y))
            {
                _revealPath(row.FullPath);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(row.RemoveRect, input.X, input.Y))
            {
                _ = _fileShelfService.RemovePath(row.FullPath);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(row.RowRect, input.X, input.Y))
            {
                _dragPath = row.FullPath;
                _dragStartX = input.X;
                _dragStartY = input.Y;
                _dragStarted = false;
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
    }

    private List<FileShelfItem> GetFilteredSortedItems()
    {
        IReadOnlyList<FileShelfItem> all = _fileShelfService.Items;
        string query = _searchQuery.Trim();
        List<FileShelfItem> list = new(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            FileShelfItem item = all[i];
            if (query.Length > 0 && !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(item);
        }

        switch (_sortMode)
        {
            case FileShelfSortMode.Name:
                list.Sort(static (a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
                break;

            case FileShelfSortMode.Type:
                list.Sort(static (a, b) =>
                {
                    int dirCmp = b.IsDirectory.CompareTo(a.IsDirectory);
                    if (dirCmp != 0)
                    {
                        return dirCmp;
                    }

                    int extCmp = string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase);
                    return extCmp != 0 ? extCmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
                });
                break;

            default:
                list.Sort(static (a, b) => b.AddedAtUtc.CompareTo(a.AddedAtUtc));
                break;
        }

        return list;
    }

    private byte[]? GetOrQueueThumbnail(FileShelfItem item)
    {
        if (item.IsDirectory || item.FileSizeBytes <= 0 || item.FileSizeBytes > MaxThumbnailBytes)
        {
            return null;
        }

        lock (_thumbGate)
        {
            if (_thumbCache.TryGetValue(item.FullPath, out byte[]? cached))
            {
                return cached;
            }

            if (!_thumbInFlight.Add(item.FullPath))
            {
                return null;
            }
        }

        string path = item.FullPath;
        _ = Task.Run(() =>
        {
            byte[]? bytes = null;
            try
            {
                FileInfo info = new(path);
                if (info.Exists && info.Length > 0 && info.Length <= MaxThumbnailBytes)
                {
                    bytes = File.ReadAllBytes(path);
                }
            }
            catch (IOException)
            {
                bytes = null;
            }
            catch (UnauthorizedAccessException)
            {
                bytes = null;
            }

            lock (_thumbGate)
            {
                _ = _thumbInFlight.Remove(path);
                _thumbCache[path] = bytes;
            }

            if (bytes is { Length: > 0 })
            {
                _requestPopoverInvalidate?.Invoke();
            }
        });

        return null;
    }

    private static bool IsImageExtension(string ext) =>
        ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";

    private static void DrawFileTypeIcon(IRenderContext context, RectF rect, FileShelfItem item, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        string tintHex = item.IsDirectory
            ? tokens.AlertWarningHex
            : item.Extension switch
            {
                ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" => "#38BDF8",
                ".cs" or ".ts" or ".js" or ".py" or ".json" or ".xml" or ".rs" => "#A78BFA",
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "#F59E0B",
                ".pdf" or ".docx" or ".txt" or ".md" => "#34D399",
                _ => tokens.AccentHex,
            };

        context.DrawRoundedRect(rect, 4f * dpi, tintHex, 0.16f);
        string glyph = item.IsDirectory
            ? "DIR"
            : item.Extension switch
            {
                ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" => "IMG",
                ".cs" or ".ts" or ".js" or ".py" or ".json" or ".xml" or ".rs" => "DEV",
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "ZIP",
                ".pdf" => "PDF",
                ".md" or ".txt" or ".docx" => "DOC",
                _ => "FILE",
            };
        float font = Math.Max(7.5f, 8f);
        float tw = context.MeasureTextWidth(glyph, font, 700, true);
        context.DrawText(glyph, rect.X + ((rect.Width - tw) * 0.5f), rect.Y + (rect.Height * 0.5f), tintHex, 0.96f, font, 700, true);
    }

    internal static string FormatFileSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        if (bytes < 1_048_576)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:0.#} KB");
        }

        if (bytes < 1_073_741_824)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_048_576d:0.#} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_073_741_824d:0.##} GB");
    }

    private string? FindHitKey(float x, float y)
    {
        if (Contains(_addButtonPx, x, y))
        {
            return "add";
        }

        if (Contains(_clearButtonPx, x, y))
        {
            return "clear";
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            if (Contains(_rows[i].OpenRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"open:{i}");
            }

            if (Contains(_rows[i].RevealRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"reveal:{i}");
            }

            if (Contains(_rows[i].RemoveRect, x, y))
            {
                return string.Create(CultureInfo.InvariantCulture, $"remove:{i}");
            }
        }

        return null;
    }

    private static void DrawActionPill(
        IRenderContext context,
        RectF rect,
        string label,
        string bgHex,
        float bgOpacity,
        string textHex,
        float fontSizeDip)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, 5f * dpi, bgHex, bgOpacity);
        float textW = context.MeasureTextWidth(label, fontSizeDip, 500, false);
        context.DrawText(label, rect.X + ((rect.Width - textW) * 0.5f), rect.Y + (rect.Height * 0.5f), textHex, 0.96f, fontSizeDip, 500, tabularNumerals: false);
    }

    internal static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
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

    private readonly record struct ShelfRowHit(RectF RowRect, string FullPath, RectF OpenRect, RectF RevealRect, RectF RemoveRect);
}
