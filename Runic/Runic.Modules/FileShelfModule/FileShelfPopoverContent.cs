using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Interactive File Shelf popover listing pinned file/folder paths with
/// Open, Reveal in Explorer, Remove, Add File..., and Clear actions.
/// Pure net10.0 (delegates OS actions through host callbacks).
/// </summary>
public sealed class FileShelfPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 340f;
    private const float HeaderHeightDip = 26f;
    private const float RowHeightDip = 32f;
    private const float EmptyHeightDip = 54f;
    private const int MaxVisibleItems = 8;

    private readonly IFileShelfService _fileShelfService;
    private readonly Action<string> _openPath;
    private readonly Action<string> _revealPath;
    private readonly Action _requestAddFile;

    private RectF _addButtonPx = RectF.Empty;
    private RectF _clearButtonPx = RectF.Empty;
    private readonly List<ShelfRowHit> _rows = [];
    private string? _hoveredControlKey;

    public string Id => FileShelfModule.PopoverId;

    public FileShelfPopoverContent(
        IFileShelfService fileShelfService,
        Action<string> openPath,
        Action<string> revealPath,
        Action requestAddFile)
    {
        ArgumentNullException.ThrowIfNull(fileShelfService);
        ArgumentNullException.ThrowIfNull(openPath);
        ArgumentNullException.ThrowIfNull(revealPath);
        ArgumentNullException.ThrowIfNull(requestAddFile);
        _fileShelfService = fileShelfService;
        _openPath = openPath;
        _revealPath = revealPath;
        _requestAddFile = requestAddFile;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxVisibleItems, _fileShelfService.Items.Count);
        float height = HeaderHeightDip + 8f + (visible == 0 ? EmptyHeightDip : visible * (RowHeightDip + 3f));
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rows.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float fontDip = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<FileShelfItem> items = _fileShelfService.Items;
        string title = items.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"File Shelf ({items.Count})")
            : "File Shelf";
        context.DrawText(title, contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, tabularNumerals: true);

        float btnH = 22f * dpi;
        float rightCursor = contentBoundsPx.Right;

        if (items.Count > 0)
        {
            float clearW = 46f * dpi;
            _clearButtonPx = new RectF(rightCursor - clearW, y + (1f * dpi), clearW, btnH);
            bool clearHot = string.Equals(_hoveredControlKey, "clear", StringComparison.Ordinal);
            DrawActionPill(context, _clearButtonPx, "Clear", clearHot ? tokens.AlertCriticalHex : tokens.BorderColorHex, clearHot ? 0.24f : 0.12f, clearHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip - 1f);
            rightCursor -= clearW + (6f * dpi);
        }
        else
        {
            _clearButtonPx = RectF.Empty;
        }

        float addW = 68f * dpi;
        _addButtonPx = new RectF(rightCursor - addW, y + (1f * dpi), addW, btnH);
        bool addHot = string.Equals(_hoveredControlKey, "add", StringComparison.Ordinal);
        DrawActionPill(context, _addButtonPx, "Add File...", tokens.AccentHex, addHot ? 0.30f : 0.18f, tokens.AccentHex, fontDip - 1f);

        y += (HeaderHeightDip + 6f) * dpi;

        if (items.Count == 0)
        {
            float emptyMidY = y + (EmptyHeightDip * 0.42f * dpi);
            context.DrawText(
                "Drop files onto the bar or click Add File...",
                contentBoundsPx.X,
                emptyMidY,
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

            RectF revealRect = new(ctrlRight - (48f * dpi), rowMidY - (miniH * 0.5f), 48f * dpi, miniH);
            ctrlRight = revealRect.X - (4f * dpi);

            RectF openRect = new(ctrlRight - (42f * dpi), rowMidY - (miniH * 0.5f), 42f * dpi, miniH);
            _rows.Add(new ShelfRowHit(item.FullPath, openRect, revealRect, removeRect));

            bool openHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"open:{i}"), StringComparison.Ordinal);
            bool revealHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"reveal:{i}"), StringComparison.Ordinal);
            bool removeHot = string.Equals(_hoveredControlKey, string.Create(CultureInfo.InvariantCulture, $"remove:{i}"), StringComparison.Ordinal);

            DrawActionPill(context, openRect, "Open", tokens.AccentHex, openHot ? 0.28f : 0.14f, tokens.TextPrimaryHex, fontDip - 1.5f);
            DrawActionPill(context, revealRect, "Reveal", tokens.BorderColorHex, revealHot ? 0.24f : 0.12f, tokens.TextSecondaryHex, fontDip - 1.5f);
            DrawActionPill(context, removeRect, "×", removeHot ? tokens.AlertCriticalHex : tokens.BorderColorHex, removeHot ? 0.28f : 0.10f, removeHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, fontDip - 0.5f);

            // File / folder dot indicator
            float dotX = rowRect.X + (10f * dpi);
            context.DrawCircle(dotX, rowMidY, 2.8f * dpi, item.IsDirectory ? tokens.AlertWarningHex : tokens.AccentHex, 0.90f);

            float textX = dotX + (8f * dpi);
            float maxTextW = Math.Max(32f * dpi, openRect.X - textX - (8f * dpi));
            string clipped = ClipText(context, item.FileName, maxTextW, fontDip - 0.5f, tokens.FontWeight);
            context.DrawText(clipped, textX, rowMidY, tokens.TextPrimaryHex, 0.95f, fontDip - 0.5f, tokens.FontWeight, tabularNumerals: false);

            y += rowH + (3f * dpi);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            string? nextKey = FindHitKey(input.X, input.Y);
            if (!string.Equals(nextKey, _hoveredControlKey, StringComparison.Ordinal))
            {
                _hoveredControlKey = nextKey;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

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
        }

        return default;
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

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 4)
        {
            return text;
        }

        const string ellipsis = "...";
        int len = text.Length - 1;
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

    private readonly record struct ShelfRowHit(string FullPath, RectF OpenRect, RectF RevealRect, RectF RemoveRect);
}
