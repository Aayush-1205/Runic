using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.ClipboardModule;

/// <summary>
/// Wide split Clipboard History popover with top filter toolbar (All, Text, Links, Images,
/// Files, Snippets, Colors), live search, two-click Clear confirmation, smooth mouse-wheel
/// scrolling card browser on the left (with pin/copy/remove hover actions and stacked file cards),
/// and a rich deep preview pane on the right (aspect-preserved image preview, scrollable full
/// text/code viewer with monospace toggle, link open/copy actions, color HEX/RGB/HSL swatch chips,
/// file explorer actions, and primary Copy to Clipboard button with brief feedback).
/// </summary>
public sealed class ClipboardPopoverContent : IPopoverContent, IDisposable
{
    private const float SplitPreferredMaxWidthDip = 668f;
    private const float CompactPreferredMaxWidthDip = 384f;
    private const float LeftPaneWidthDip = 286f;
    private const float PaneGutterDip = 14f;
    private const float RightPaneWidthDip = 340f;

    private const float HeaderRowHeightDip = 28f;
    private const float FilterRowHeightDip = 24f;
    private const float BodyHeightDip = 336f;
    private const float CardHeightDip = 52f;
    private const float CardGapDip = 6f;

    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;

    private static readonly (FilterKind Kind, string Label)[] FilterDefs =
    [
        (FilterKind.All, "All"),
        (FilterKind.Text, "Text"),
        (FilterKind.Links, "Links"),
        (FilterKind.Images, "Images"),
        (FilterKind.Files, "Files"),
        (FilterKind.Snippets, "Snippets"),
        (FilterKind.Colors, "Colors"),
    ];

    private readonly IClipboardService _clipboardService;
    private readonly Action _closePopover;
    private bool _showPreviewPane;
    private readonly Action<string>? _beginTextDrag;
    private readonly Action<string[]>? _beginFileDrag;
    private readonly Action<string>? _openUrl;
    private readonly Action<string>? _openFile;
    private readonly Action<string>? _revealFile;
    private readonly Action? _onRequestRelayout;
    private readonly Action? _onRequestInvalidate;
    private readonly Lock _gate = new();

    private readonly List<ClipboardRowHit> _itemRows = [];
    private readonly List<(RectF Bounds, FilterKind Kind)> _filterChips = [];
    private readonly List<(RectF Bounds, string Value, string Key)> _previewCopyChips = [];
    private readonly List<(RectF OpenBtn, RectF RevealBtn, string Path)> _fileActionRows = [];

    private RectF _clearButtonPx = RectF.Empty;
    private RectF _searchBoxPx = RectF.Empty;
    private RectF _leftPanePx = RectF.Empty;
    private RectF _rightPanePx = RectF.Empty;
    private RectF _primaryCopyBtnPx = RectF.Empty;
    private RectF _monoToggleBtnPx = RectF.Empty;
    private RectF _openUrlBtnPx = RectF.Empty;
    private RectF _copyUrlBtnPx = RectF.Empty;
    private RectF _previewOpenFileBtnPx = RectF.Empty;
    private RectF _previewRevealFileBtnPx = RectF.Empty;
    private RectF _previewToggleBtnPx = RectF.Empty;

    private FilterKind _activeFilter = FilterKind.All;
    private string _searchQuery = string.Empty;
    private bool _searchFocused;
    private bool _monoMode;
    private bool _clearConfirmActive;
    private Guid? _selectedEntryId;
    private string? _copiedFeedbackText;
    private string? _hoveredKey;
    private float _listScrollPx;
    private float _listMaxScrollPx;
    private int _previewTextScrollLine;
    private int _previewTextMaxScrollLine;
    private float _lastDpi = 1f;

    private ClipboardEntry? _dragCandidate;
    private float _dragStartX;
    private float _dragStartY;
    private bool _dragStarted;

    private Timer? _oneShotTimer;
    private DateTimeOffset _clearConfirmExpiresUtc;
    private DateTimeOffset _copiedExpiresUtc;
    private bool _disposed;

    // Lightweight render-frame caches to avoid repeated list scans and word wrapping during hover/scroll.
    private int _cachedHistoryCount = -1;
    private Guid _cachedFirstId;
    private Guid _cachedLastId;
    private FilterKind _cachedFilterKind;
    private string _cachedFilterQuery = string.Empty;
    private List<ClipboardEntry> _cachedFiltered = [];
    private int _cachedCountHistoryCount = -1;
    private Guid _cachedCountFirstId;
    private Guid _cachedCountLastId;
    private readonly int[] _cachedFilterCounts = new int[7];

    private Guid _cachedWrapEntryId;
    private int _cachedWrapWidthPx;
    private int _cachedWrapFontTenths;
    private bool _cachedWrapMono;
    private int _cachedWrapTextLength;
    private List<string> _cachedWrappedLines = [];

    public string Id => ClipboardModule.PopoverId;

    public float? PreferredMaxWidthDip =>
        _showPreviewPane ? SplitPreferredMaxWidthDip : CompactPreferredMaxWidthDip;

    public ClipboardPopoverContent(
        IClipboardService clipboardService,
        Action closePopover,
        bool showPreviewPane = true,
        Action<string>? beginTextDrag = null,
        Action<string[]>? beginFileDrag = null,
        Action<string>? openUrl = null,
        Action<string>? openFile = null,
        Action<string>? revealFile = null,
        Action? onRequestRelayout = null,
        Action? onRequestInvalidate = null)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _clipboardService = clipboardService;
        _closePopover = closePopover;
        _showPreviewPane = showPreviewPane;
        _beginTextDrag = beginTextDrag;
        _beginFileDrag = beginFileDrag;
        _openUrl = openUrl;
        _openFile = openFile;
        _revealFile = revealFile;
        _onRequestRelayout = onRequestRelayout;
        _onRequestInvalidate = onRequestInvalidate;
    }

    public void OnClosed()
    {
        _dragCandidate = null;
        _dragStarted = false;
        _hoveredKey = null;
        _clearConfirmActive = false;
        _searchFocused = false;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float desiredW = _showPreviewPane
            ? LeftPaneWidthDip + PaneGutterDip + RightPaneWidthDip
            : CompactPreferredMaxWidthDip - 28f;
        float desiredH = HeaderRowHeightDip + 8f + FilterRowHeightDip + 10f + BodyHeightDip;
        return new ModuleSize(Math.Min(maxWidthDip, desiredW), Math.Min(maxHeightDip, desiredH));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        ResetHitBoxes();

        float dpi = context.DpiScale;
        _lastDpi = dpi;
        ThemeTokens tokens = context.Tokens;
        float fontDip = tokens.BaseFontSizeDip;

        IReadOnlyList<ClipboardEntry> allHistory = _clipboardService.History;
        List<ClipboardEntry> filtered = GetFilteredEntries(allHistory);
        ClipboardEntry? selected = ResolveSelectedEntry(filtered);

        float y = contentBoundsPx.Y;

        // 1. Top Header Toolbar (Title + Search Input + Clear Confirm Guard)
        RenderHeaderRow(context, contentBoundsPx.X, y, contentBoundsPx.Width, allHistory.Count, tokens, fontDip);
        y += (HeaderRowHeightDip + 8f) * dpi;

        // 2. Category Filter Chips Row
        RenderFilterRow(context, contentBoundsPx.X, y, contentBoundsPx.Width, allHistory, tokens, fontDip);
        y += (FilterRowHeightDip + 10f) * dpi;

        // 3. Main Split Body
        float bodyH = Math.Max(80f * dpi, contentBoundsPx.Bottom - y);
        bool split = _showPreviewPane && contentBoundsPx.Width >= (LeftPaneWidthDip + PaneGutterDip + 220f) * dpi;

        _leftPanePx = split
            ? new RectF(contentBoundsPx.X, y, LeftPaneWidthDip * dpi, bodyH)
            : new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, bodyH);

        RenderItemBrowser(context, _leftPanePx, filtered, selected, tokens, fontDip);

        if (split)
        {
            float divX = _leftPanePx.Right + (PaneGutterDip * 0.5f * dpi);
            context.DrawLine(divX, y + (2f * dpi), divX, contentBoundsPx.Bottom - (2f * dpi), Math.Max(1f, dpi), tokens.BorderColorHex, 0.14f);

            float rightX = _leftPanePx.Right + (PaneGutterDip * dpi);
            _rightPanePx = new RectF(rightX, y, Math.Max(0f, contentBoundsPx.Right - rightX), bodyH);
            RenderPreviewPane(context, _rightPanePx, selected, tokens, fontDip);
        }
        else
        {
            _rightPanePx = RectF.Empty;
        }
    }

    private void RenderHeaderRow(
        IRenderContext context,
        float x,
        float y,
        float width,
        int totalCount,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        float rowH = HeaderRowHeightDip * dpi;
        float midY = y + (rowH * 0.5f);

        // Title + count badge
        string title = "Clipboard";
        float titleFont = Math.Max(12.5f, fontDip + 1f);
        context.DrawText(title, x, midY, tokens.TextPrimaryHex, 1f, titleFont, 700, false);
        float titleW = context.MeasureTextWidth(title, titleFont, 700, false);

        if (totalCount > 0)
        {
            string countStr = totalCount.ToString(CultureInfo.InvariantCulture);
            float cntFont = Math.Max(9f, fontDip - 2.4f);
            float cntW = context.MeasureTextWidth(countStr, cntFont, 600, tabularNumerals: true);
            RectF badge = new(x + titleW + (8f * dpi), midY - (9f * dpi), Math.Max(20f * dpi, cntW + (10f * dpi)), 18f * dpi);
            context.DrawRoundedRect(badge, 9f * dpi, tokens.AccentHex, 0.20f);
            DrawCenteredText(context, badge, countStr, tokens.AccentHex, 0.98f, cntFont, 600, tabularNumerals: true);
        }

        // Right-aligned Clear button (two-click confirm guard)
        float rightEdge = x + width;
        if (totalCount > 0)
        {
            bool confirming = IsClearConfirmActive();
            string clearLabel = confirming ? "Confirm?" : "Clear";
            float clearW = (confirming ? 68f : 52f) * dpi;
            float clearH = 24f * dpi;
            _clearButtonPx = new RectF(rightEdge - clearW, midY - (clearH * 0.5f), clearW, clearH);
            bool hot = string.Equals(_hoveredKey, "clear", StringComparison.Ordinal);

            context.DrawRoundedRect(
                _clearButtonPx,
                7f * dpi,
                confirming || hot ? tokens.AlertCriticalHex : tokens.BorderColorHex,
                confirming ? 0.30f : (hot ? 0.22f : 0.12f));
            context.DrawRoundedRectStroke(
                _clearButtonPx,
                7f * dpi,
                Math.Max(1f, dpi),
                confirming ? tokens.AlertCriticalHex : tokens.BorderColorHex,
                confirming ? 0.65f : 0.18f);
            DrawCenteredText(
                context,
                _clearButtonPx,
                clearLabel,
                confirming || hot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex,
                1f,
                Math.Max(9.5f, fontDip - 1.8f),
                600);
            rightEdge = _clearButtonPx.X - (8f * dpi);
        }

        // Compact Search box between title and Clear button
        float searchLeft = x + titleW + (totalCount > 0 ? 40f * dpi : 14f * dpi);
        float searchW = Math.Clamp(rightEdge - searchLeft, 96f * dpi, 240f * dpi);
        float searchH = 24f * dpi;
        float searchX = rightEdge - searchW;
        _searchBoxPx = new RectF(searchX, midY - (searchH * 0.5f), searchW, searchH);

        context.DrawRoundedRect(_searchBoxPx, 7f * dpi, tokens.BorderColorHex, _searchFocused ? 0.18f : 0.10f);
        context.DrawRoundedRectStroke(
            _searchBoxPx,
            7f * dpi,
            Math.Max(1f, dpi),
            _searchFocused ? tokens.AccentHex : tokens.BorderColorHex,
            _searchFocused ? 0.72f : 0.18f);

        // Minimal magnifying glass icon
        float mgX = _searchBoxPx.X + (11f * dpi);
        float mgY = midY - (0.5f * dpi);
        context.DrawCircle(mgX, mgY, 3.6f * dpi, _searchFocused ? tokens.AccentHex : tokens.TextSecondaryHex, 0.75f);
        context.DrawCircle(mgX, mgY, 2.2f * dpi, tokens.SurfaceTintHex, 0.90f);
        context.DrawLine(mgX + (2.5f * dpi), mgY + (2.5f * dpi), mgX + (5f * dpi), mgY + (5f * dpi), Math.Max(1.2f, 1.3f * dpi), _searchFocused ? tokens.AccentHex : tokens.TextSecondaryHex, 0.75f);

        float textX = _searchBoxPx.X + (22f * dpi);
        float textW = Math.Max(20f * dpi, _searchBoxPx.Right - textX - (8f * dpi));
        float searchFont = Math.Max(9.5f, fontDip - 1.6f);
        if (_searchQuery.Length == 0)
        {
            context.DrawText("Search clipboard...", textX, midY, tokens.TextSecondaryHex, 0.55f, searchFont, 400, false);
        }
        else
        {
            string shown = ClipText(context, _searchQuery, textW - (6f * dpi), searchFont, 500);
            context.DrawText(shown, textX, midY, tokens.TextPrimaryHex, 0.98f, searchFont, 500, false);
            if (_searchFocused)
            {
                float cursorX = textX + context.MeasureTextWidth(shown, searchFont, 500, false) + (1.5f * dpi);
                context.DrawLine(cursorX, midY - (6f * dpi), cursorX, midY + (6f * dpi), Math.Max(1f, dpi), tokens.AccentHex, 0.92f);
            }
        }
    }

    private void RenderFilterRow(
        IRenderContext context,
        float x,
        float y,
        float width,
        IReadOnlyList<ClipboardEntry> allHistory,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        float chipH = FilterRowHeightDip * dpi;
        float chipGap = 6f * dpi;
        float chipFont = Math.Max(9.2f, fontDip - 2f);
        float cx = x;
        float previewChipW = 58f * dpi;
        float filterRightLimit = x + width - previewChipW - (8f * dpi);

        // Right-aligned live Preview pane toggle chip
        _previewToggleBtnPx = new RectF(x + width - previewChipW, y, previewChipW, chipH);
        bool previewHot = string.Equals(_hoveredKey, "previewToggle", StringComparison.Ordinal);
        context.DrawRoundedRect(
            _previewToggleBtnPx,
            chipH * 0.5f,
            _showPreviewPane ? tokens.AccentHex : tokens.BorderColorHex,
            _showPreviewPane ? (previewHot ? 0.34f : 0.24f) : (previewHot ? 0.22f : 0.10f));
        context.DrawRoundedRectStroke(
            _previewToggleBtnPx,
            chipH * 0.5f,
            Math.Max(1f, dpi),
            _showPreviewPane ? tokens.AccentHex : tokens.BorderColorHex,
            _showPreviewPane ? 0.52f : 0.16f);
        DrawCenteredText(
            context,
            _previewToggleBtnPx,
            "Preview",
            _showPreviewPane ? tokens.AccentHex : tokens.TextSecondaryHex,
            _showPreviewPane ? 1f : 0.85f,
            chipFont,
            600);

        EnsureFilterCountsCached(allHistory);
        for (int i = 0; i < FilterDefs.Length; i++)
        {
            (FilterKind kind, string label) = FilterDefs[i];
            int count = kind == FilterKind.All ? allHistory.Count : _cachedFilterCounts[(int)kind];
            string display = count > 0 && kind != FilterKind.All
                ? string.Create(CultureInfo.InvariantCulture, $"{label} {count}")
                : label;

            float textW = context.MeasureTextWidth(display, chipFont, 600, tabularNumerals: true);
            float chipW = Math.Max(38f * dpi, textW + (16f * dpi));
            if (cx + chipW > filterRightLimit)
            {
                // Fall back to compact label without count when narrow
                textW = context.MeasureTextWidth(label, chipFont, 600, false);
                chipW = Math.Max(34f * dpi, textW + (12f * dpi));
                display = label;
                if (cx + chipW > filterRightLimit)
                {
                    break;
                }
            }

            RectF chip = new(cx, y, chipW, chipH);
            bool active = _activeFilter == kind;
            bool hot = string.Equals(_hoveredKey, string.Concat("flt:", label), StringComparison.Ordinal);

            context.DrawRoundedRect(
                chip,
                chipH * 0.5f,
                active ? tokens.AccentHex : tokens.BorderColorHex,
                active ? 0.28f : (hot ? 0.20f : 0.09f));
            context.DrawRoundedRectStroke(
                chip,
                chipH * 0.5f,
                Math.Max(1f, dpi),
                active ? tokens.AccentHex : tokens.BorderColorHex,
                active ? 0.58f : 0.14f);
            DrawCenteredText(
                context,
                chip,
                display,
                active ? tokens.AccentHex : tokens.TextSecondaryHex,
                active ? 1f : (hot ? 0.96f : 0.80f),
                chipFont,
                active ? 600 : 500,
                tabularNumerals: true);

            _filterChips.Add((chip, kind));
            cx += chipW + chipGap;
        }
    }

    private void RenderItemBrowser(
        IRenderContext context,
        RectF pane,
        List<ClipboardEntry> filtered,
        ClipboardEntry? selected,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        if (filtered.Count == 0)
        {
            string msg = _searchQuery.Length > 0
                ? "No matches found"
                : (_activeFilter == FilterKind.All ? "Clipboard is empty" : "No items in this category");
            string sub = _searchQuery.Length > 0
                ? "Try a different keyword or filter."
                : "Copy text, links, images, or files to capture them here.";
            float midY = pane.Y + (pane.Height * 0.46f);
            DrawCenteredText(context, new RectF(pane.X, midY - (12f * dpi), pane.Width, 20f * dpi), msg, tokens.TextPrimaryHex, 0.80f, Math.Max(11f, fontDip - 0.5f), 600);
            DrawCenteredText(context, new RectF(pane.X, midY + (10f * dpi), pane.Width, 18f * dpi), sub, tokens.TextSecondaryHex, 0.56f, Math.Max(9.5f, fontDip - 2f), 400);
            _listMaxScrollPx = 0f;
            _listScrollPx = 0f;
            return;
        }

        float cardH = CardHeightDip * dpi;
        float gap = CardGapDip * dpi;
        float totalContentH = (filtered.Count * cardH) + ((filtered.Count - 1) * gap);
        _listMaxScrollPx = Math.Max(0f, totalContentH - pane.Height);
        _listScrollPx = Math.Clamp(_listScrollPx, 0f, _listMaxScrollPx);

        bool hasScrollbar = _listMaxScrollPx > 1f;
        float cardW = hasScrollbar ? pane.Width - (8f * dpi) : pane.Width;

        for (int i = 0; i < filtered.Count; i++)
        {
            ClipboardEntry entry = filtered[i];
            float cardY = pane.Y + (i * (cardH + gap)) - _listScrollPx;
            if (cardY + cardH < pane.Y - (2f * dpi) || cardY > pane.Bottom + (2f * dpi))
            {
                continue;
            }

            // Clamp visibility cleanly inside the left browser viewport (avoid spilling over header/footer)
            if (cardY < pane.Y - (1f * dpi) || cardY + cardH > pane.Bottom + (1f * dpi))
            {
                continue;
            }

            RectF cardRect = new(pane.X, cardY, cardW, cardH);
            bool isSelected = selected is not null && selected.Id == entry.Id;
            bool isHovered = string.Equals(_hoveredKey, entry.Id.ToString("N"), StringComparison.Ordinal)
                || string.Equals(_hoveredKey, string.Concat("pin:", entry.Id.ToString("N")), StringComparison.Ordinal)
                || string.Equals(_hoveredKey, string.Concat("cpy:", entry.Id.ToString("N")), StringComparison.Ordinal)
                || string.Equals(_hoveredKey, string.Concat("del:", entry.Id.ToString("N")), StringComparison.Ordinal);

            RenderEntryCard(context, cardRect, entry, isSelected, isHovered, tokens, fontDip);
        }

        // Minimal sleek scrollbar indicator when scrollable
        if (hasScrollbar)
        {
            float barW = 3.5f * dpi;
            float barX = pane.Right - barW;
            context.DrawRoundedRect(new RectF(barX, pane.Y, barW, pane.Height), barW * 0.5f, tokens.BorderColorHex, 0.08f);

            float thumbRatio = Math.Clamp(pane.Height / totalContentH, 0.14f, 1f);
            float thumbH = Math.Max(22f * dpi, pane.Height * thumbRatio);
            float trackAvail = Math.Max(1f, pane.Height - thumbH);
            float thumbY = pane.Y + (trackAvail * (_listScrollPx / _listMaxScrollPx));
            context.DrawRoundedRect(new RectF(barX, thumbY, barW, thumbH), barW * 0.5f, tokens.TextSecondaryHex, 0.40f);
        }
    }

    private void RenderEntryCard(
        IRenderContext context,
        RectF card,
        ClipboardEntry entry,
        bool isSelected,
        bool isHovered,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        float radius = 9f * dpi;
        string idKey = entry.Id.ToString("N");

        context.DrawRoundedRect(
            card,
            radius,
            isSelected ? tokens.AccentHex : tokens.BorderColorHex,
            isSelected ? 0.18f : (isHovered ? 0.14f : 0.08f));
        context.DrawRoundedRectStroke(
            card,
            radius,
            Math.Max(1f, dpi),
            isSelected ? tokens.AccentHex : tokens.BorderColorHex,
            isSelected ? 0.55f : (isHovered ? 0.24f : 0.12f));

        if (isSelected)
        {
            context.DrawRoundedRect(
                new RectF(card.X + (1.5f * dpi), card.Y + (10f * dpi), 2.8f * dpi, card.Height - (20f * dpi)),
                1.4f * dpi,
                tokens.AccentHex,
                0.98f);
        }

        // Left thumbnail / icon / swatch / stacked file card
        float thumbSize = 34f * dpi;
        RectF thumbRect = new(card.X + (9f * dpi), card.Y + ((card.Height - thumbSize) * 0.5f), thumbSize, thumbSize);
        DrawEntryVisualBadge(context, thumbRect, entry, tokens);

        // Hover action pills (Pin, Copy, Remove) on the right
        float btnSize = 20f * dpi;
        float btnGap = 3f * dpi;
        float midY = card.Y + (card.Height * 0.5f);
        RectF removeBtn = RectF.Empty;
        RectF copyBtn = RectF.Empty;
        RectF pinBtn = RectF.Empty;

        float rightLimit = card.Right - (8f * dpi);
        string relTime = FormatRelativeTime(entry.CapturedAtUtc);
        float timeFont = Math.Max(8.4f, fontDip - 3f);

        if (isHovered)
        {
            removeBtn = new RectF(rightLimit - btnSize, midY - (btnSize * 0.5f), btnSize, btnSize);
            copyBtn = new RectF(removeBtn.X - btnGap - btnSize, midY - (btnSize * 0.5f), btnSize, btnSize);
            pinBtn = new RectF(copyBtn.X - btnGap - btnSize, midY - (btnSize * 0.5f), btnSize, btnSize);

            bool pinHot = string.Equals(_hoveredKey, string.Concat("pin:", idKey), StringComparison.Ordinal);
            bool cpyHot = string.Equals(_hoveredKey, string.Concat("cpy:", idKey), StringComparison.Ordinal);
            bool delHot = string.Equals(_hoveredKey, string.Concat("del:", idKey), StringComparison.Ordinal);

            context.DrawRoundedRect(pinBtn, 6f * dpi, entry.IsPinned || pinHot ? tokens.AccentHex : tokens.BorderColorHex, entry.IsPinned ? 0.24f : (pinHot ? 0.22f : 0.12f));
            ModuleVectorIcons.DrawPin(context, pinBtn.X + (pinBtn.Width * 0.5f), pinBtn.Y + (pinBtn.Height * 0.5f), 11f * dpi, entry.IsPinned || pinHot ? tokens.AccentHex : tokens.TextSecondaryHex, entry.IsPinned, 0.96f);

            context.DrawRoundedRect(copyBtn, 6f * dpi, cpyHot ? tokens.AccentHex : tokens.BorderColorHex, cpyHot ? 0.24f : 0.12f);
            ModuleVectorIcons.DrawCopy(context, copyBtn.X + (copyBtn.Width * 0.5f), copyBtn.Y + (copyBtn.Height * 0.5f), 11f * dpi, cpyHot ? tokens.AccentHex : tokens.TextPrimaryHex, 0.96f);

            DrawMiniActionButton(context, removeBtn, "×", delHot ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, delHot ? 0.28f : 0.12f);

            rightLimit = pinBtn.X - (6f * dpi);
        }
        else
        {
            float timeW = context.MeasureTextWidth(relTime, timeFont, 500, tabularNumerals: true);
            context.DrawText(relTime, rightLimit - timeW, card.Y + (14f * dpi), tokens.TextSecondaryHex, 0.56f, timeFont, 500, tabularNumerals: true);
            if (entry.IsPinned)
            {
                context.DrawCircle(rightLimit - (4f * dpi), card.Y + (34f * dpi), 3f * dpi, tokens.AccentHex, 0.92f);
            }

            rightLimit -= Math.Max(timeW, 20f * dpi) + (6f * dpi);
        }

        // Card primary + secondary text
        float textX = thumbRect.Right + (10f * dpi);
        float textMaxW = Math.Max(36f * dpi, rightLimit - textX);
        (string line1, string line2) = BuildCardLines(entry);
        float l1Font = Math.Max(10f, fontDip - 0.8f);
        float l2Font = Math.Max(8.8f, fontDip - 2.3f);

        context.DrawText(ClipText(context, line1, textMaxW, l1Font, 600), textX, card.Y + (18f * dpi), tokens.TextPrimaryHex, 0.96f, l1Font, 600, false);
        context.DrawText(ClipText(context, line2, textMaxW, l2Font, 400), textX, card.Y + (35f * dpi), tokens.TextSecondaryHex, 0.68f, l2Font, 400, false);

        _itemRows.Add(new ClipboardRowHit(card, pinBtn, copyBtn, removeBtn, entry));
    }

    private void RenderPreviewPane(
        IRenderContext context,
        RectF pane,
        ClipboardEntry? entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(pane, 10f * dpi, tokens.BorderColorHex, 0.07f);
        context.DrawRoundedRectStroke(pane, 10f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.14f);

        if (entry is null)
        {
            DrawCenteredText(
                context,
                pane,
                "Select an item to preview",
                tokens.TextSecondaryHex,
                0.56f,
                Math.Max(10.5f, fontDip - 0.8f),
                500);
            return;
        }

        float pad = 12f * dpi;
        float innerX = pane.X + pad;
        float innerW = Math.Max(60f * dpi, pane.Width - (pad * 2f));
        float topY = pane.Y + pad;

        // Top metadata bar: Kind chip + relative timestamp + optional Mono toggle for text/snippets
        string kindBadge = entry.Kind switch
        {
            ClipboardEntryKind.Image => "IMAGE",
            ClipboardEntryKind.Link => "LINK",
            ClipboardEntryKind.ColorHex => "COLOR",
            ClipboardEntryKind.Files => entry.FilePaths is { Count: > 1 }
                ? string.Create(CultureInfo.InvariantCulture, $"{entry.FilePaths.Count} FILES")
                : "FILE",
            _ => IsSnippet(entry) ? "SNIPPET" : "TEXT",
        };
        float badgeFont = Math.Max(8.4f, fontDip - 3.2f);
        float badgeTextW = context.MeasureTextWidth(kindBadge, badgeFont, 700, false);
        RectF badgeRect = new(innerX, topY, badgeTextW + (14f * dpi), 19f * dpi);
        context.DrawRoundedRect(badgeRect, 6f * dpi, tokens.AccentHex, 0.20f);
        DrawCenteredText(context, badgeRect, kindBadge, tokens.AccentHex, 0.96f, badgeFont, 700);

        string timeLabel = FormatRelativeTime(entry.CapturedAtUtc);
        float timeFont = Math.Max(8.8f, fontDip - 2.6f);
        float timeW = context.MeasureTextWidth(timeLabel, timeFont, 500, tabularNumerals: true);
        float rightEdge = innerX + innerW;
        context.DrawText(timeLabel, rightEdge - timeW, topY + (9.5f * dpi), tokens.TextSecondaryHex, 0.62f, timeFont, 500, tabularNumerals: true);

        if (entry.Kind == ClipboardEntryKind.Text)
        {
            float monoW = 46f * dpi;
            _monoToggleBtnPx = new RectF(rightEdge - timeW - (8f * dpi) - monoW, topY, monoW, 19f * dpi);
            bool monoHot = string.Equals(_hoveredKey, "mono", StringComparison.Ordinal);
            context.DrawRoundedRect(
                _monoToggleBtnPx,
                6f * dpi,
                _monoMode ? tokens.AccentHex : tokens.BorderColorHex,
                _monoMode ? 0.26f : (monoHot ? 0.20f : 0.12f));
            DrawCenteredText(
                context,
                _monoToggleBtnPx,
                "Mono",
                _monoMode ? tokens.AccentHex : tokens.TextSecondaryHex,
                0.95f,
                Math.Max(8.4f, fontDip - 3f),
                600);
        }

        // Bottom primary "Copy to Clipboard" button area
        float copyBtnH = 32f * dpi;
        float copyBtnY = pane.Bottom - pad - copyBtnH;
        _primaryCopyBtnPx = new RectF(innerX, copyBtnY, innerW, copyBtnH);

        float contentTop = topY + (28f * dpi);
        float contentH = Math.Max(60f * dpi, copyBtnY - contentTop - (10f * dpi));
        RectF previewArea = new(innerX, contentTop, innerW, contentH);

        switch (entry.Kind)
        {
            case ClipboardEntryKind.Image:
                RenderImagePreview(context, previewArea, entry, tokens, fontDip);
                break;

            case ClipboardEntryKind.ColorHex:
                RenderColorPreview(context, previewArea, entry, tokens, fontDip);
                break;

            case ClipboardEntryKind.Link:
                RenderLinkPreview(context, previewArea, entry, tokens, fontDip);
                break;

            case ClipboardEntryKind.Files:
                RenderFilesPreview(context, previewArea, entry, tokens, fontDip);
                break;

            default:
                RenderTextPreview(context, previewArea, entry, tokens, fontDip);
                break;
        }

        // Primary Copy to Clipboard button with brief feedback
        bool showingCopied = IsCopiedFeedbackActive();
        bool copyHot = string.Equals(_hoveredKey, "primaryCopy", StringComparison.Ordinal);
        string btnLabel = showingCopied ? (_copiedFeedbackText ?? "Copied!") : "Copy to Clipboard";
        string btnBg = showingCopied ? "#22C55E" : tokens.AccentHex;
        context.DrawRoundedRect(_primaryCopyBtnPx, 8f * dpi, btnBg, copyHot ? 0.96f : (showingCopied ? 0.88f : 0.82f));
        string fgHex = IsColorBright(btnBg) ? "#0F1117" : "#FFFFFF";
        DrawCenteredText(context, _primaryCopyBtnPx, btnLabel, fgHex, 1f, Math.Max(10.5f, fontDip - 0.6f), 700);
    }

    private static void RenderImagePreview(
        IRenderContext context,
        RectF area,
        ClipboardEntry entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        float metaH = 24f * dpi;
        RectF imgBox = new(area.X, area.Y, area.Width, Math.Max(60f * dpi, area.Height - metaH - (8f * dpi)));

        context.DrawRoundedRect(imgBox, 8f * dpi, "#090B10", 0.55f);
        context.DrawRoundedRectStroke(imgBox, 8f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.18f);

        if (entry.ImageBytes is { Length: > 0 })
        {
            RectF innerImg = new(imgBox.X + (4f * dpi), imgBox.Y + (4f * dpi), Math.Max(1f, imgBox.Width - (8f * dpi)), Math.Max(1f, imgBox.Height - (8f * dpi)));
            context.DrawImageFitRounded($"clipprev:{entry.Id:N}", entry.ImageBytes, innerImg, 6f * dpi, 1f);
        }

        string metaText = BuildImageMetaSummary(entry);
        float metaY = imgBox.Bottom + (16f * dpi);
        context.DrawText(ClipText(context, metaText, area.Width, Math.Max(9.2f, fontDip - 2f), 500), area.X, metaY, tokens.TextSecondaryHex, 0.80f, Math.Max(9.2f, fontDip - 2f), 500, tabularNumerals: true);
    }

    private void RenderColorPreview(
        IRenderContext context,
        RectF area,
        ClipboardEntry entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        string normalizedHex = NormalizeHexColor(entry.Text);
        float swatchH = Math.Min(116f * dpi, area.Height * 0.52f);
        RectF swatch = new(area.X, area.Y, area.Width, swatchH);

        context.DrawRoundedRect(swatch, 10f * dpi, normalizedHex, 1f);
        context.DrawRoundedRectStroke(swatch, 10f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.28f);

        string overlayTextColor = IsColorBright(normalizedHex) ? "#111318" : "#F5F7FA";
        DrawCenteredText(context, swatch, normalizedHex.ToUpperInvariant(), overlayTextColor, 0.94f, Math.Max(16f, fontDip + 4f), 700, tabularNumerals: true);

        string rgbText = "RGB(—)";
        string hslText = "HSL(—)";
        if (TryParseRgb(normalizedHex, out byte r, out byte g, out byte b))
        {
            rgbText = string.Create(CultureInfo.InvariantCulture, $"rgb({r}, {g}, {b})");
            (int h, int s, int l) = RgbToHsl(r, g, b);
            hslText = string.Create(CultureInfo.InvariantCulture, $"hsl({h}°, {s}%, {l}%)");
        }

        float rowY = swatch.Bottom + (12f * dpi);
        float chipH = 26f * dpi;
        (string Key, string Label, string Value)[] chips =
        [
            ("hex", "HEX", normalizedHex.ToUpperInvariant()),
            ("rgb", "RGB", rgbText),
            ("hsl", "HSL", hslText),
        ];

        for (int i = 0; i < chips.Length; i++)
        {
            (string key, string label, string val) = chips[i];
            if (rowY + chipH > area.Bottom)
            {
                break;
            }

            RectF row = new(area.X, rowY, area.Width, chipH);
            bool hot = string.Equals(_hoveredKey, string.Concat("cc:", key), StringComparison.Ordinal);
            context.DrawRoundedRect(row, 7f * dpi, tokens.BorderColorHex, hot ? 0.22f : 0.10f);
            context.DrawRoundedRectStroke(row, 7f * dpi, Math.Max(1f, dpi), hot ? tokens.AccentHex : tokens.BorderColorHex, hot ? 0.55f : 0.16f);

            float f = Math.Max(9.5f, fontDip - 1.6f);
            context.DrawText(label, row.X + (10f * dpi), row.Y + (chipH * 0.5f), tokens.TextSecondaryHex, 0.72f, Math.Max(8.4f, f - 1f), 700, false);
            context.DrawText(val, row.X + (44f * dpi), row.Y + (chipH * 0.5f), tokens.TextPrimaryHex, 0.96f, f, 600, tabularNumerals: true);
            string copyHint = "Copy";
            float hintW = context.MeasureTextWidth(copyHint, Math.Max(8.4f, f - 1f), 600, false);
            context.DrawText(copyHint, row.Right - hintW - (10f * dpi), row.Y + (chipH * 0.5f), hot ? tokens.AccentHex : tokens.TextSecondaryHex, hot ? 1f : 0.55f, Math.Max(8.4f, f - 1f), 600, false);

            _previewCopyChips.Add((row, val, string.Concat("cc:", key)));
            rowY += chipH + (6f * dpi);
        }
    }

    private void RenderLinkPreview(
        IRenderContext context,
        RectF area,
        ClipboardEntry entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        string url = entry.Text.Trim();
        string domain = ExtractDomain(url);

        RectF card = new(area.X, area.Y, area.Width, Math.Min(138f * dpi, area.Height - (42f * dpi)));
        context.DrawRoundedRect(card, 9f * dpi, tokens.BorderColorHex, 0.10f);
        context.DrawRoundedRectStroke(card, 9f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.16f);

        // Domain header line
        context.DrawCircle(card.X + (18f * dpi), card.Y + (22f * dpi), 8f * dpi, tokens.AccentHex, 0.22f);
        DrawLinkGlyph(context, card.X + (18f * dpi), card.Y + (22f * dpi), dpi, tokens.AccentHex);
        context.DrawText(
            ClipText(context, domain, card.Width - (44f * dpi), Math.Max(11.5f, fontDip + 0.2f), 700),
            card.X + (32f * dpi),
            card.Y + (22f * dpi),
            tokens.TextPrimaryHex,
            0.98f,
            Math.Max(11.5f, fontDip + 0.2f),
            700,
            false);

        // Wrapped full URL lines
        float urlFont = Math.Max(9.6f, fontDip - 1.6f);
        List<string> lines = WrapHardLines(context, url, card.Width - (24f * dpi), urlFont, 400, 4);
        float ly = card.Y + (46f * dpi);
        for (int i = 0; i < lines.Count; i++)
        {
            context.DrawText(lines[i], card.X + (12f * dpi), ly, tokens.TextSecondaryHex, 0.85f, urlFont, 400, false);
            ly += 17f * dpi;
        }

        // Open in Browser + Copy URL buttons
        float btnY = card.Bottom + (12f * dpi);
        float btnH = 28f * dpi;
        float btnGap = 8f * dpi;
        float halfW = (area.Width - btnGap) * 0.5f;

        _openUrlBtnPx = new RectF(area.X, btnY, halfW, btnH);
        _copyUrlBtnPx = new RectF(area.X + halfW + btnGap, btnY, halfW, btnH);

        bool openHot = string.Equals(_hoveredKey, "openUrl", StringComparison.Ordinal);
        bool copyHot = string.Equals(_hoveredKey, "copyUrl", StringComparison.Ordinal);

        context.DrawRoundedRect(_openUrlBtnPx, 7f * dpi, tokens.AccentHex, openHot ? 0.34f : 0.22f);
        context.DrawRoundedRectStroke(_openUrlBtnPx, 7f * dpi, Math.Max(1f, dpi), tokens.AccentHex, 0.52f);
        DrawCenteredText(context, _openUrlBtnPx, "Open in Browser", tokens.AccentHex, 1f, Math.Max(9.5f, fontDip - 1.8f), 600);

        context.DrawRoundedRect(_copyUrlBtnPx, 7f * dpi, tokens.BorderColorHex, copyHot ? 0.24f : 0.12f);
        context.DrawRoundedRectStroke(_copyUrlBtnPx, 7f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.18f);
        DrawCenteredText(context, _copyUrlBtnPx, "Copy URL", tokens.TextPrimaryHex, 0.94f, Math.Max(9.5f, fontDip - 1.8f), 600);
    }

    private void RenderFilesPreview(
        IRenderContext context,
        RectF area,
        ClipboardEntry entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        IReadOnlyList<string> paths = entry.FilePaths ?? [];
        if (paths.Count == 0)
        {
            DrawCenteredText(context, area, "No file paths available", tokens.TextSecondaryHex, 0.6f, Math.Max(10f, fontDip - 1.2f), 400);
            return;
        }

        float actionRowH = 28f * dpi;
        float listH = Math.Max(56f * dpi, area.Height - actionRowH - (10f * dpi));
        float rowH = 38f * dpi;
        float gap = 5f * dpi;
        float ry = area.Y;
        int maxRows = Math.Max(1, (int)((listH + gap) / (rowH + gap)));

        for (int i = 0; i < Math.Min(paths.Count, maxRows); i++)
        {
            string fullPath = paths[i];
            string fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrEmpty(fileName)) fileName = fullPath;
            string dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
            string ext = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
            if (ext.Length == 0) ext = "FILE";
            if (ext.Length > 4) ext = ext[..4];

            long sizeBytes = TryGetFileSize(fullPath);
            string sub = sizeBytes >= 0
                ? string.Create(CultureInfo.InvariantCulture, $"{FormatByteSize(sizeBytes)} · {dir}")
                : dir;

            RectF row = new(area.X, ry, area.Width, rowH);
            context.DrawRoundedRect(row, 7f * dpi, tokens.BorderColorHex, 0.10f);
            context.DrawRoundedRectStroke(row, 7f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.14f);

            RectF extBox = new(row.X + (6f * dpi), row.Y + (6f * dpi), 32f * dpi, rowH - (12f * dpi));
            context.DrawRoundedRect(extBox, 5f * dpi, tokens.AccentHex, 0.18f);
            DrawCenteredText(context, extBox, ext, tokens.AccentHex, 0.96f, Math.Max(7.8f, fontDip - 3.6f), 700);

            float textX = extBox.Right + (8f * dpi);
            float textW = Math.Max(40f * dpi, row.Right - textX - (8f * dpi));
            context.DrawText(ClipText(context, fileName, textW, Math.Max(9.8f, fontDip - 1.2f), 600), textX, row.Y + (13f * dpi), tokens.TextPrimaryHex, 0.96f, Math.Max(9.8f, fontDip - 1.2f), 600, false);
            context.DrawText(ClipText(context, sub, textW, Math.Max(8.4f, fontDip - 2.8f), 400), textX, row.Y + (27f * dpi), tokens.TextSecondaryHex, 0.62f, Math.Max(8.4f, fontDip - 2.8f), 400, false);

            _fileActionRows.Add((row, RectF.Empty, fullPath));
            ry += rowH + gap;
        }

        if (paths.Count > maxRows)
        {
            string more = string.Create(CultureInfo.InvariantCulture, $"+ {paths.Count - maxRows} more file(s)");
            context.DrawText(more, area.X, ry + (6f * dpi), tokens.TextSecondaryHex, 0.62f, Math.Max(8.8f, fontDip - 2.4f), 500, tabularNumerals: true);
        }

        // Bottom Open / Reveal in Explorer actions for the primary file
        float btnY = area.Bottom - actionRowH;
        float btnGap = 8f * dpi;
        float halfW = (area.Width - btnGap) * 0.5f;
        _previewOpenFileBtnPx = new RectF(area.X, btnY, halfW, actionRowH);
        _previewRevealFileBtnPx = new RectF(area.X + halfW + btnGap, btnY, halfW, actionRowH);

        bool openHot = string.Equals(_hoveredKey, "openFile", StringComparison.Ordinal);
        bool revealHot = string.Equals(_hoveredKey, "revealFile", StringComparison.Ordinal);

        context.DrawRoundedRect(_previewOpenFileBtnPx, 7f * dpi, tokens.AccentHex, openHot ? 0.34f : 0.22f);
        context.DrawRoundedRectStroke(_previewOpenFileBtnPx, 7f * dpi, Math.Max(1f, dpi), tokens.AccentHex, 0.48f);
        DrawCenteredText(context, _previewOpenFileBtnPx, "Open File", tokens.AccentHex, 1f, Math.Max(9.5f, fontDip - 1.8f), 600);

        context.DrawRoundedRect(_previewRevealFileBtnPx, 7f * dpi, tokens.BorderColorHex, revealHot ? 0.24f : 0.12f);
        context.DrawRoundedRectStroke(_previewRevealFileBtnPx, 7f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.18f);
        DrawCenteredText(context, _previewRevealFileBtnPx, "Reveal in Explorer", tokens.TextPrimaryHex, 0.92f, Math.Max(9.5f, fontDip - 1.8f), 600);
    }

    private void RenderTextPreview(
        IRenderContext context,
        RectF area,
        ClipboardEntry entry,
        ThemeTokens tokens,
        float fontDip)
    {
        float dpi = context.DpiScale;
        string fullText = entry.Text;
        float statsH = 18f * dpi;
        RectF textBox = new(area.X, area.Y, area.Width, Math.Max(60f * dpi, area.Height - statsH - (6f * dpi)));

        context.DrawRoundedRect(textBox, 8f * dpi, _monoMode ? "#090C12" : tokens.BorderColorHex, _monoMode ? 0.46f : 0.08f);
        context.DrawRoundedRectStroke(textBox, 8f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, _monoMode ? 0.22f : 0.12f);

        float textFont = _monoMode ? Math.Max(9.2f, fontDip - 2f) : Math.Max(10f, fontDip - 1.2f);
        float lineH = (_monoMode ? 15.5f : 16.5f) * dpi;
        float padX = 10f * dpi;
        float padY = 10f * dpi;
        float gutterW = _monoMode ? 24f * dpi : 0f;
        float wrapW = Math.Max(40f * dpi, textBox.Width - (padX * 2f) - gutterW);

        int wrapWidthKey = (int)MathF.Round(wrapW);
        int fontKey = (int)MathF.Round(textFont * 10f);
        List<string> wrappedLines;
        if (_cachedWrapEntryId == entry.Id
            && _cachedWrapWidthPx == wrapWidthKey
            && _cachedWrapFontTenths == fontKey
            && _cachedWrapMono == _monoMode
            && _cachedWrapTextLength == fullText.Length)
        {
            wrappedLines = _cachedWrappedLines;
        }
        else
        {
            wrappedLines = WrapMultilineText(context, fullText, wrapW, textFont, 400, 140);
            _cachedWrapEntryId = entry.Id;
            _cachedWrapWidthPx = wrapWidthKey;
            _cachedWrapFontTenths = fontKey;
            _cachedWrapMono = _monoMode;
            _cachedWrapTextLength = fullText.Length;
            _cachedWrappedLines = wrappedLines;
        }

        int visibleLines = Math.Max(1, (int)((textBox.Height - (padY * 2f)) / lineH));
        _previewTextMaxScrollLine = Math.Max(0, wrappedLines.Count - visibleLines);
        _previewTextScrollLine = Math.Clamp(_previewTextScrollLine, 0, _previewTextMaxScrollLine);

        for (int i = 0; i < visibleLines; i++)
        {
            int idx = _previewTextScrollLine + i;
            if (idx >= wrappedLines.Count)
            {
                break;
            }

            float ly = textBox.Y + padY + (i * lineH) + (lineH * 0.42f);
            if (_monoMode)
            {
                string ln = (idx + 1).ToString(CultureInfo.InvariantCulture);
                context.DrawText(ln, textBox.X + (6f * dpi), ly, tokens.TextSecondaryHex, 0.38f, Math.Max(8f, textFont - 1f), 500, tabularNumerals: true);
            }

            context.DrawText(
                wrappedLines[idx],
                textBox.X + padX + gutterW,
                ly,
                tokens.TextPrimaryHex,
                0.92f,
                textFont,
                400,
                tabularNumerals: _monoMode);
        }

        // Scrollbar indicator if overflowing
        if (_previewTextMaxScrollLine > 0)
        {
            float sbW = 3f * dpi;
            float sbX = textBox.Right - sbW - (3f * dpi);
            float thumbRatio = Math.Clamp((float)visibleLines / wrappedLines.Count, 0.14f, 1f);
            float thumbH = Math.Max(18f * dpi, (textBox.Height - (8f * dpi)) * thumbRatio);
            float avail = Math.Max(1f, (textBox.Height - (8f * dpi)) - thumbH);
            float thumbY = textBox.Y + (4f * dpi) + (avail * ((float)_previewTextScrollLine / _previewTextMaxScrollLine));
            context.DrawRoundedRect(new RectF(sbX, thumbY, sbW, thumbH), sbW * 0.5f, tokens.TextSecondaryHex, 0.40f);
        }

        // Line / char count stats row
        int lineCount = CountLogicalLines(fullText);
        string stats = string.Create(
            CultureInfo.InvariantCulture,
            $"{lineCount} {(lineCount == 1 ? "line" : "lines")} · {fullText.Length} chars");
        context.DrawText(stats, area.X, textBox.Bottom + (12f * dpi), tokens.TextSecondaryHex, 0.65f, Math.Max(8.8f, fontDip - 2.6f), 500, tabularNumerals: true);
    }

    private static void DrawEntryVisualBadge(IRenderContext context, RectF rect, ClipboardEntry entry, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float radius = 6f * dpi;

        if (entry.Kind == ClipboardEntryKind.Image && entry.ImageBytes is { Length: > 0 })
        {
            context.DrawImageRounded($"clipthumb:{entry.Id:N}", entry.ImageBytes, rect, radius, 1f);
            context.DrawRoundedRectStroke(rect, radius, Math.Max(1f, dpi), tokens.BorderColorHex, 0.24f);
            return;
        }

        if (entry.Kind == ClipboardEntryKind.ColorHex)
        {
            string hex = NormalizeHexColor(entry.Text);
            context.DrawRoundedRect(rect, radius, hex, 1f);
            context.DrawRoundedRectStroke(rect, radius, Math.Max(1f, dpi), tokens.BorderColorHex, 0.34f);
            return;
        }

        if (entry.Kind == ClipboardEntryKind.Link)
        {
            context.DrawRoundedRect(rect, radius, tokens.AccentHex, 0.16f);
            DrawLinkGlyph(context, rect.X + (rect.Width * 0.5f), rect.Y + (rect.Height * 0.5f), dpi, tokens.AccentHex);
            return;
        }

        if (entry.Kind == ClipboardEntryKind.Files)
        {
            int fileCount = entry.FilePaths?.Count ?? 0;
            if (fileCount > 1)
            {
                // Stacked offset preview cards for multi-file drops
                RectF back = new(rect.X + (4f * dpi), rect.Y + (2f * dpi), rect.Width - (4f * dpi), rect.Height - (4f * dpi));
                context.DrawRoundedRect(back, radius, tokens.BorderColorHex, 0.22f);
                RectF front = new(rect.X, rect.Y + (5f * dpi), rect.Width - (5f * dpi), rect.Height - (6f * dpi));
                context.DrawRoundedRect(front, radius, tokens.AccentHex, 0.22f);
                context.DrawRoundedRectStroke(front, radius, Math.Max(1f, dpi), tokens.AccentHex, 0.52f);
                DrawCenteredText(context, front, fileCount.ToString(CultureInfo.InvariantCulture), tokens.AccentHex, 1f, Math.Max(9.5f, tokens.BaseFontSizeDip - 2f), 700, tabularNumerals: true);
            }
            else
            {
                string ext = fileCount == 1
                    ? Path.GetExtension(entry.FilePaths![0]).TrimStart('.').ToUpperInvariant()
                    : "FILE";
                if (ext.Length == 0) ext = "FILE";
                if (ext.Length > 4) ext = ext[..4];
                context.DrawRoundedRect(rect, radius, tokens.AccentHex, 0.16f);
                context.DrawRoundedRectStroke(rect, radius, Math.Max(1f, dpi), tokens.AccentHex, 0.34f);
                DrawCenteredText(context, rect, ext, tokens.AccentHex, 0.96f, Math.Max(7.6f, tokens.BaseFontSizeDip - 3.8f), 700);
            }

            return;
        }

        // Text or Snippet badge
        bool snippet = IsSnippet(entry);
        context.DrawRoundedRect(rect, radius, tokens.BorderColorHex, snippet ? 0.18f : 0.12f);
        DrawCenteredText(context, rect, snippet ? "{}" : "Aa", snippet ? tokens.AccentHex : tokens.TextSecondaryHex, snippet ? 0.94f : 0.80f, Math.Max(9.5f, tokens.BaseFontSizeDip - 2f), 700);
    }

    private static void DrawLinkGlyph(IRenderContext context, float cx, float cy, float dpi, string colorHex)
    {
        float stroke = Math.Max(1.3f, 1.4f * dpi);
        context.DrawLine(cx - (4f * dpi), cy + (2f * dpi), cx + (2f * dpi), cy - (4f * dpi), stroke, colorHex, 0.95f);
        context.DrawLine(cx - (1.5f * dpi), cy - (4f * dpi), cx + (2f * dpi), cy - (4f * dpi), stroke, colorHex, 0.95f);
        context.DrawLine(cx + (2f * dpi), cy - (4f * dpi), cx + (2f * dpi), cy - (0.5f * dpi), stroke, colorHex, 0.95f);
    }

    private static void DrawMiniActionButton(IRenderContext context, RectF rect, string glyph, string colorHex, float bgOpacity)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, 5f * dpi, colorHex, bgOpacity);
        DrawCenteredText(context, rect, glyph, colorHex, 0.96f, 10f, 600);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Leave)
        {
            _dragCandidate = null;
            _dragStarted = false;
            if (_hoveredKey is not null)
            {
                _hoveredKey = null;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Wheel)
        {
            if (Contains(_rightPanePx, input.X, input.Y) && _previewTextMaxScrollLine > 0)
            {
                int delta = input.WheelDelta > 0 ? -2 : 2;
                int next = Math.Clamp(_previewTextScrollLine + delta, 0, _previewTextMaxScrollLine);
                if (next != _previewTextScrollLine)
                {
                    _previewTextScrollLine = next;
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }

                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (_listMaxScrollPx > 0f)
            {
                float step = (CardHeightDip + CardGapDip) * 0.75f * _lastDpi;
                float next = Math.Clamp(_listScrollPx + (input.WheelDelta > 0 ? -step : step), 0f, _listMaxScrollPx);
                if (MathF.Abs(next - _listScrollPx) > 0.5f)
                {
                    _listScrollPx = next;
                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }

                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            if (_dragCandidate is not null && !_dragStarted)
            {
                float dx = input.X - _dragStartX;
                float dy = input.Y - _dragStartY;
                float threshold = 6f * _lastDpi;
                if ((dx * dx) + (dy * dy) >= threshold * threshold)
                {
                    ClipboardEntry dragItem = _dragCandidate;
                    _dragCandidate = null;
                    _dragStarted = true;
                    if (dragItem.Kind == ClipboardEntryKind.Files && dragItem.FilePaths is { Count: > 0 } && _beginFileDrag is not null)
                    {
                        _beginFileDrag([.. dragItem.FilePaths]);
                        return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                    }

                    if (!string.IsNullOrEmpty(dragItem.Text) && dragItem.Kind != ClipboardEntryKind.Image && _beginTextDrag is not null)
                    {
                        _beginTextDrag(dragItem.Text);
                        return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                    }
                }
            }

            string? nextHover = HitTestHoverKey(input.X, input.Y);
            if (!string.Equals(nextHover, _hoveredKey, StringComparison.Ordinal))
            {
                _hoveredKey = nextHover;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            _dragCandidate = null;
            _dragStarted = false;
            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        // Search box focus
        if (Contains(_searchBoxPx, input.X, input.Y))
        {
            _searchFocused = true;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        bool focusWasActive = _searchFocused;
        _searchFocused = false;

        // Clear button with 4s two-click confirm guard (preserves pinned items)
        if (Contains(_clearButtonPx, input.X, input.Y))
        {
            if (IsClearConfirmActive())
            {
                _clearConfirmActive = false;
                _clipboardService.Clear(includePinned: false);
                _listScrollPx = 0f;
                _selectedEntryId = null;
            }
            else
            {
                _clearConfirmActive = true;
                _clearConfirmExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(4);
                ScheduleOneShotTimer();
            }

            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        // Live Preview pane toggle chip
        if (Contains(_previewToggleBtnPx, input.X, input.Y))
        {
            _showPreviewPane = !_showPreviewPane;
            _onRequestRelayout?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        // Category filter chips
        for (int i = 0; i < _filterChips.Count; i++)
        {
            if (Contains(_filterChips[i].Bounds, input.X, input.Y))
            {
                _activeFilter = _filterChips[i].Kind;
                _listScrollPx = 0f;
                _previewTextScrollLine = 0;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        // Preview pane buttons
        if (Contains(_monoToggleBtnPx, input.X, input.Y))
        {
            _monoMode = !_monoMode;
            _previewTextScrollLine = 0;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        ClipboardEntry? activeEntry = ResolveSelectedEntry(GetFilteredEntries(_clipboardService.History));
        if (activeEntry is not null)
        {
            if (Contains(_primaryCopyBtnPx, input.X, input.Y))
            {
                if (_clipboardService.CopyEntryToClipboard(activeEntry.Id))
                {
                    TriggerCopiedFeedback("✓ Copied to Clipboard");
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_openUrlBtnPx, input.X, input.Y) && activeEntry.Kind == ClipboardEntryKind.Link)
            {
                _openUrl?.Invoke(activeEntry.Text.Trim());
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(_copyUrlBtnPx, input.X, input.Y) && activeEntry.Kind == ClipboardEntryKind.Link)
            {
                if (_clipboardService.CopyToClipboard(activeEntry.Text.Trim()))
                {
                    TriggerCopiedFeedback("✓ URL Copied");
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_previewOpenFileBtnPx, input.X, input.Y) && activeEntry.FilePaths is { Count: > 0 })
            {
                _openFile?.Invoke(activeEntry.FilePaths[0]);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            if (Contains(_previewRevealFileBtnPx, input.X, input.Y) && activeEntry.FilePaths is { Count: > 0 })
            {
                _revealFile?.Invoke(activeEntry.FilePaths[0]);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }

            for (int i = 0; i < _previewCopyChips.Count; i++)
            {
                if (Contains(_previewCopyChips[i].Bounds, input.X, input.Y))
                {
                    if (_clipboardService.CopyToClipboard(_previewCopyChips[i].Value))
                    {
                        TriggerCopiedFeedback(string.Concat("✓ Copied ", _previewCopyChips[i].Value));
                    }

                    return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
                }
            }

            for (int i = 0; i < _fileActionRows.Count; i++)
            {
                if (Contains(_fileActionRows[i].OpenBtn, input.X, input.Y))
                {
                    _revealFile?.Invoke(_fileActionRows[i].Path);
                    return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
                }
            }
        }

        // Left browser item cards
        for (int i = 0; i < _itemRows.Count; i++)
        {
            ClipboardRowHit hit = _itemRows[i];
            if (!Contains(hit.Bounds, input.X, input.Y))
            {
                continue;
            }

            if (Contains(hit.PinBounds, input.X, input.Y))
            {
                _ = _clipboardService.TogglePin(hit.Entry.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(hit.CopyBounds, input.X, input.Y))
            {
                if (_clipboardService.CopyEntryToClipboard(hit.Entry.Id))
                {
                    TriggerCopiedFeedback("✓ Copied");
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(hit.RemoveBounds, input.X, input.Y))
            {
                if (_selectedEntryId == hit.Entry.Id)
                {
                    _selectedEntryId = null;
                }

                _ = _clipboardService.RemoveEntry(hit.Entry.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            // Select card for deep preview (or copy immediately in compact single-column mode)
            if (_showPreviewPane)
            {
                _selectedEntryId = hit.Entry.Id;
                _previewTextScrollLine = 0;
                _monoMode = IsSnippet(hit.Entry);
                _dragCandidate = hit.Entry;
                _dragStartX = input.X;
                _dragStartY = input.Y;
                _dragStarted = false;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            _ = _clipboardService.CopyEntryToClipboard(hit.Entry.Id);
            _closePopover();
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        return focusWasActive
            ? new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false)
            : default;
    }

    public bool OnTextInput(char ch)
    {
        if (!_searchFocused || char.IsControl(ch))
        {
            return false;
        }

        if (_searchQuery.Length < 48)
        {
            _searchQuery += ch;
            _listScrollPx = 0f;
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
                _listScrollPx = 0f;
                return true;
            }

            return false;
        }

        if (virtualKey == VkEscape)
        {
            if (_searchQuery.Length > 0)
            {
                _searchQuery = string.Empty;
                _listScrollPx = 0f;
                return true;
            }

            _searchFocused = false;
            return false;
        }

        if (virtualKey == VkReturn)
        {
            List<ClipboardEntry> filtered = GetFilteredEntries(_clipboardService.History);
            if (filtered.Count > 0)
            {
                _ = _clipboardService.CopyEntryToClipboard(filtered[0].Id);
                TriggerCopiedFeedback("✓ Copied");
                _searchFocused = false;
                return true;
            }
        }

        return false;
    }

    private void TriggerCopiedFeedback(string message)
    {
        _copiedFeedbackText = message;
        _copiedExpiresUtc = DateTimeOffset.UtcNow.AddMilliseconds(1600);
        ScheduleOneShotTimer();
    }

    private bool IsClearConfirmActive()
    {
        if (_clearConfirmActive && DateTimeOffset.UtcNow >= _clearConfirmExpiresUtc)
        {
            _clearConfirmActive = false;
        }

        return _clearConfirmActive;
    }

    private bool IsCopiedFeedbackActive()
    {
        if (_copiedFeedbackText is not null && DateTimeOffset.UtcNow >= _copiedExpiresUtc)
        {
            _copiedFeedbackText = null;
        }

        return _copiedFeedbackText is not null;
    }

    private void ScheduleOneShotTimer()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _oneShotTimer ??= new Timer(OnOneShotTimer, null, Timeout.Infinite, Timeout.Infinite);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            TimeSpan? nextDue = null;

            if (_clearConfirmActive && _clearConfirmExpiresUtc > now)
            {
                nextDue = _clearConfirmExpiresUtc - now;
            }

            if (_copiedFeedbackText is not null && _copiedExpiresUtc > now)
            {
                TimeSpan diff = _copiedExpiresUtc - now;
                nextDue = nextDue.HasValue ? (diff < nextDue.Value ? diff : nextDue) : diff;
            }

            int ms = nextDue.HasValue ? Math.Max(50, (int)Math.Ceiling(nextDue.Value.TotalMilliseconds) + 25) : Timeout.Infinite;
            _ = _oneShotTimer.Change(ms, Timeout.Infinite);
        }
    }

    private void OnOneShotTimer(object? state)
    {
        bool changed = false;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_clearConfirmActive && now >= _clearConfirmExpiresUtc)
            {
                _clearConfirmActive = false;
                changed = true;
            }

            if (_copiedFeedbackText is not null && now >= _copiedExpiresUtc)
            {
                _copiedFeedbackText = null;
                changed = true;
            }
        }

        if (changed)
        {
            _onRequestInvalidate?.Invoke();
            ScheduleOneShotTimer();
        }
    }

    private string? HitTestHoverKey(float x, float y)
    {
        if (Contains(_clearButtonPx, x, y)) return "clear";
        if (Contains(_previewToggleBtnPx, x, y)) return "previewToggle";
        if (Contains(_monoToggleBtnPx, x, y)) return "mono";
        if (Contains(_primaryCopyBtnPx, x, y)) return "primaryCopy";
        if (Contains(_openUrlBtnPx, x, y)) return "openUrl";
        if (Contains(_copyUrlBtnPx, x, y)) return "copyUrl";
        if (Contains(_previewOpenFileBtnPx, x, y)) return "openFile";
        if (Contains(_previewRevealFileBtnPx, x, y)) return "revealFile";

        for (int i = 0; i < _previewCopyChips.Count; i++)
        {
            if (Contains(_previewCopyChips[i].Bounds, x, y))
            {
                return _previewCopyChips[i].Key;
            }
        }

        for (int i = 0; i < _filterChips.Count; i++)
        {
            if (Contains(_filterChips[i].Bounds, x, y))
            {
                for (int j = 0; j < FilterDefs.Length; j++)
                {
                    if (FilterDefs[j].Kind == _filterChips[i].Kind)
                    {
                        return string.Concat("flt:", FilterDefs[j].Label);
                    }
                }
            }
        }

        for (int i = 0; i < _itemRows.Count; i++)
        {
            ClipboardRowHit hit = _itemRows[i];
            if (!Contains(hit.Bounds, x, y))
            {
                continue;
            }

            string idKey = hit.Entry.Id.ToString("N");
            if (Contains(hit.PinBounds, x, y)) return string.Concat("pin:", idKey);
            if (Contains(hit.CopyBounds, x, y)) return string.Concat("cpy:", idKey);
            if (Contains(hit.RemoveBounds, x, y)) return string.Concat("del:", idKey);
            return idKey;
        }

        return null;
    }

    private ClipboardEntry? ResolveSelectedEntry(List<ClipboardEntry> filtered)
    {
        if (filtered.Count == 0)
        {
            _selectedEntryId = null;
            return null;
        }

        if (_selectedEntryId.HasValue)
        {
            for (int i = 0; i < filtered.Count; i++)
            {
                if (filtered[i].Id == _selectedEntryId.Value)
                {
                    return filtered[i];
                }
            }
        }

        _selectedEntryId = filtered[0].Id;
        return filtered[0];
    }

    private void EnsureFilterCountsCached(IReadOnlyList<ClipboardEntry> all)
    {
        Guid firstId = all.Count > 0 ? all[0].Id : Guid.Empty;
        Guid lastId = all.Count > 0 ? all[^1].Id : Guid.Empty;
        if (_cachedCountHistoryCount == all.Count && _cachedCountFirstId == firstId && _cachedCountLastId == lastId)
        {
            return;
        }

        Array.Clear(_cachedFilterCounts, 0, _cachedFilterCounts.Length);
        for (int i = 0; i < all.Count; i++)
        {
            ClipboardEntry entry = all[i];
            for (int f = 1; f < FilterDefs.Length; f++)
            {
                FilterKind kind = FilterDefs[f].Kind;
                if ((int)kind < _cachedFilterCounts.Length && MatchesFilter(entry, kind))
                {
                    _cachedFilterCounts[(int)kind]++;
                }
            }
        }

        _cachedCountHistoryCount = all.Count;
        _cachedCountFirstId = firstId;
        _cachedCountLastId = lastId;
    }

    private List<ClipboardEntry> GetFilteredEntries(IReadOnlyList<ClipboardEntry> all)
    {
        Guid firstId = all.Count > 0 ? all[0].Id : Guid.Empty;
        Guid lastId = all.Count > 0 ? all[^1].Id : Guid.Empty;
        string q = _searchQuery.Trim();

        if (_cachedHistoryCount == all.Count
            && _cachedFirstId == firstId
            && _cachedLastId == lastId
            && _cachedFilterKind == _activeFilter
            && string.Equals(_cachedFilterQuery, q, StringComparison.Ordinal))
        {
            return _cachedFiltered;
        }

        List<ClipboardEntry> result = new(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            ClipboardEntry e = all[i];
            if (!MatchesFilter(e, _activeFilter))
            {
                continue;
            }

            if (q.Length > 0 && !MatchesQuery(e, q))
            {
                continue;
            }

            result.Add(e);
        }

        _cachedHistoryCount = all.Count;
        _cachedFirstId = firstId;
        _cachedLastId = lastId;
        _cachedFilterKind = _activeFilter;
        _cachedFilterQuery = q;
        _cachedFiltered = result;
        return result;
    }

    private static bool MatchesFilter(ClipboardEntry entry, FilterKind filter) => filter switch
    {
        FilterKind.Text => entry.Kind == ClipboardEntryKind.Text && !IsSnippet(entry),
        FilterKind.Links => entry.Kind == ClipboardEntryKind.Link,
        FilterKind.Images => entry.Kind == ClipboardEntryKind.Image,
        FilterKind.Files => entry.Kind == ClipboardEntryKind.Files,
        FilterKind.Snippets => entry.Kind == ClipboardEntryKind.Text && IsSnippet(entry),
        FilterKind.Colors => entry.Kind == ClipboardEntryKind.ColorHex,
        _ => true,
    };

    private static bool MatchesQuery(ClipboardEntry entry, string query)
    {
        if (entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (entry.FilePaths is { Count: > 0 })
        {
            for (int i = 0; i < entry.FilePaths.Count; i++)
            {
                if (entry.FilePaths[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSnippet(ClipboardEntry entry)
    {
        if (entry.Kind != ClipboardEntryKind.Text || string.IsNullOrEmpty(entry.Text))
        {
            return false;
        }

        string t = entry.Text;
        if (t.Contains('\n', StringComparison.Ordinal) && t.Length >= 24)
        {
            return true;
        }

        return t.Contains("=>", StringComparison.Ordinal)
            || t.Contains("function ", StringComparison.Ordinal)
            || t.Contains("class ", StringComparison.Ordinal)
            || t.Contains("import ", StringComparison.Ordinal)
            || t.Contains("const ", StringComparison.Ordinal)
            || t.Contains("SELECT ", StringComparison.OrdinalIgnoreCase)
            || t.Contains("</", StringComparison.Ordinal)
            || (t.Contains('{', StringComparison.Ordinal) && t.Contains('}', StringComparison.Ordinal));
    }

    private static (string Line1, string Line2) BuildCardLines(ClipboardEntry entry)
    {
        switch (entry.Kind)
        {
            case ClipboardEntryKind.Link:
                return (ExtractDomain(entry.Text), entry.Text.Trim());

            case ClipboardEntryKind.ColorHex:
            {
                string hex = NormalizeHexColor(entry.Text).ToUpperInvariant();
                string rgb = TryParseRgb(hex, out byte r, out byte g, out byte b)
                    ? string.Create(CultureInfo.InvariantCulture, $"RGB {r}, {g}, {b}")
                    : "Color swatch";
                return (hex, rgb);
            }

            case ClipboardEntryKind.Image:
                return ("Screenshot / Image", BuildImageMetaSummary(entry));

            case ClipboardEntryKind.Files:
            {
                IReadOnlyList<string> paths = entry.FilePaths ?? [];
                if (paths.Count == 0)
                {
                    return ("File", "Path unavailable");
                }

                if (paths.Count == 1)
                {
                    string name = Path.GetFileName(paths[0]);
                    string dir = Path.GetDirectoryName(paths[0]) ?? string.Empty;
                    return (string.IsNullOrEmpty(name) ? paths[0] : name, dir);
                }

                string first = Path.GetFileName(paths[0]);
                return (
                    string.Create(CultureInfo.InvariantCulture, $"{paths.Count} files"),
                    string.Create(CultureInfo.InvariantCulture, $"{first} +{paths.Count - 1} more"));
            }

            default:
            {
                string[] lines = entry.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length == 0)
                {
                    return ("Empty text", string.Empty);
                }

                if (lines.Length == 1)
                {
                    return (lines[0], IsSnippet(entry) ? string.Create(CultureInfo.InvariantCulture, $"Code · {entry.Text.Length} chars") : string.Create(CultureInfo.InvariantCulture, $"{entry.Text.Length} chars"));
                }

                return (lines[0], lines[1]);
            }
        }
    }

    private static string BuildImageMetaSummary(ClipboardEntry entry)
    {
        byte[]? bytes = entry.ImageBytes;
        if (bytes is null || bytes.Length == 0)
        {
            return entry.Text;
        }

        string sizeStr = FormatByteSize(bytes.Length);
        if (TryReadImageDimensions(bytes, out int w, out int h, out string format))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{w}×{h} · {sizeStr} · {format}");
        }

        return sizeStr;
    }

    private static bool TryReadImageDimensions(byte[] bytes, out int width, out int height, out string format)
    {
        width = 0;
        height = 0;
        format = "IMG";

        // BMP file header ('BM' + 14-byte file header + BITMAPINFOHEADER)
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            width = BitConverter.ToInt32(bytes, 18);
            height = Math.Abs(BitConverter.ToInt32(bytes, 22));
            format = "BMP";
            return width > 0 && height > 0;
        }

        // PNG signature + IHDR
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            format = "PNG";
            return width > 0 && height > 0;
        }

        return false;
    }

    private static string FormatByteSize(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        double kb = bytes / 1024d;
        if (kb < 1024d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{kb:0.#} KB");
        }

        double mb = kb / 1024d;
        return string.Create(CultureInfo.InvariantCulture, $"{mb:0.0} MB");
    }

    private static long TryGetFileSize(string fullPath)
    {
        try
        {
            return File.Exists(fullPath) ? new FileInfo(fullPath).Length : -1;
        }
        catch (IOException)
        {
            return -1;
        }
        catch (UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static string FormatRelativeTime(DateTimeOffset timestampUtc)
    {
        TimeSpan diff = DateTimeOffset.UtcNow - timestampUtc;
        if (diff.TotalSeconds < 45d) return "now";
        if (diff.TotalMinutes < 60d) return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)diff.TotalMinutes)}m");
        if (diff.TotalHours < 24d) return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)diff.TotalHours)}h");
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)diff.TotalDays)}d");
    }

    private static string ExtractDomain(string rawUrl)
    {
        if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri) && !string.IsNullOrEmpty(uri.Host))
        {
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host[4..]
                : uri.Host;
        }

        return "Link";
    }

    private static string NormalizeHexColor(string raw)
    {
        string clean = raw.Trim();
        return clean.StartsWith('#') ? clean : string.Concat("#", clean);
    }

    private static bool TryParseRgb(string hex, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;
        string clean = hex.TrimStart('#');
        if (clean.Length == 3)
        {
            clean = string.Concat(clean[0], clean[0], clean[1], clean[1], clean[2], clean[2]);
        }

        if (clean.Length >= 6)
        {
            string rgb = clean.Length == 8 ? clean[2..] : clean[..6];
            return byte.TryParse(rgb.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && byte.TryParse(rgb.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && byte.TryParse(rgb.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        return false;
    }

    private static (int H, int S, int L) RgbToHsl(byte r, byte g, byte b)
    {
        double rd = r / 255d;
        double gd = g / 255d;
        double bd = b / 255d;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double l = (max + min) * 0.5d;
        double h = 0d;
        double s = 0d;

        if (Math.Abs(max - min) > 0.0001d)
        {
            double d = max - min;
            s = l > 0.5d ? d / (2d - max - min) : d / (max + min);
            if (max == rd)
            {
                h = ((gd - bd) / d) + (gd < bd ? 6d : 0d);
            }
            else if (max == gd)
            {
                h = ((bd - rd) / d) + 2d;
            }
            else
            {
                h = ((rd - gd) / d) + 4d;
            }

            h *= 60d;
        }

        return ((int)Math.Round(h), (int)Math.Round(s * 100d), (int)Math.Round(l * 100d));
    }

    private static bool IsColorBright(string hex)
    {
        if (TryParseRgb(hex, out byte r, out byte g, out byte b))
        {
            double luma = (0.299d * r) + (0.587d * g) + (0.114d * b);
            return luma > 168d;
        }

        return false;
    }

    private static int CountLogicalLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines++;
            }
        }

        return lines;
    }

    private static List<string> WrapMultilineText(
        IRenderContext context,
        string text,
        float maxWidthPx,
        float fontSizeDip,
        int weight,
        int maxLines)
    {
        List<string> result = [];
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\t', ' ');
        string[] rawLines = normalized.Split('\n');

        for (int i = 0; i < rawLines.Length && result.Count < maxLines; i++)
        {
            string line = rawLines[i];
            if (line.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            List<string> wrapped = WrapHardLines(context, line, maxWidthPx, fontSizeDip, weight, maxLines - result.Count);
            result.AddRange(wrapped);
        }

        return result;
    }

    private static List<string> WrapHardLines(
        IRenderContext context,
        string line,
        float maxWidthPx,
        float fontSizeDip,
        int weight,
        int maxLines)
    {
        List<string> output = [];
        int start = 0;
        while (start < line.Length && output.Count < maxLines)
        {
            int len = line.Length - start;
            string remaining = line.Substring(start, len);
            if (context.MeasureTextWidth(remaining, fontSizeDip, weight, false) <= maxWidthPx)
            {
                output.Add(remaining);
                break;
            }

            int high = Math.Min(len, 180);
            int low = 1;
            int best = 1;
            while (low <= high)
            {
                int mid = (low + high) / 2;
                if (context.MeasureTextWidth(line.Substring(start, mid), fontSizeDip, weight, false) <= maxWidthPx)
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            int breakAt = best;
            int lastSpace = line.LastIndexOf(' ', start + best - 1, Math.Min(best, best));
            if (lastSpace > start + (best / 2))
            {
                breakAt = lastSpace - start + 1;
            }

            output.Add(line.Substring(start, breakAt).TrimEnd());
            start += breakAt;
        }

        return output;
    }

    private static void DrawCenteredText(
        IRenderContext context,
        RectF box,
        string text,
        string hex,
        float opacity,
        float fontDip,
        int weight,
        bool tabularNumerals = false)
    {
        float w = context.MeasureTextWidth(text, fontDip, weight, tabularNumerals);
        context.DrawText(text, box.X + ((box.Width - w) * 0.5f), box.Y + (box.Height * 0.5f), hex, opacity, fontDip, weight, tabularNumerals);
    }

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 3)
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

    private void ResetHitBoxes()
    {
        _itemRows.Clear();
        _filterChips.Clear();
        _previewCopyChips.Clear();
        _fileActionRows.Clear();
        _clearButtonPx = RectF.Empty;
        _searchBoxPx = RectF.Empty;
        _leftPanePx = RectF.Empty;
        _rightPanePx = RectF.Empty;
        _primaryCopyBtnPx = RectF.Empty;
        _monoToggleBtnPx = RectF.Empty;
        _openUrlBtnPx = RectF.Empty;
        _copyUrlBtnPx = RectF.Empty;
        _previewOpenFileBtnPx = RectF.Empty;
        _previewRevealFileBtnPx = RectF.Empty;
        _previewToggleBtnPx = RectF.Empty;
    }

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timer = _oneShotTimer;
            _oneShotTimer = null;
        }

        timer?.Dispose();
    }

    private enum FilterKind
    {
        All = 0,
        Text = 1,
        Links = 2,
        Images = 3,
        Files = 4,
        Snippets = 5,
        Colors = 6,
    }

    private sealed record ClipboardRowHit(
        RectF Bounds,
        RectF PinBounds,
        RectF CopyBounds,
        RectF RemoveBounds,
        ClipboardEntry Entry);
}
