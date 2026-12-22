using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClipboardModule;

/// <summary>
/// Interactive Clipboard History popover listing recent in-memory text and hex-color snippets.
/// Clicking an item copies it back to the clipboard and dismisses the popover cleanly.
/// </summary>
public sealed class ClipboardPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 320f;
    private const float HeaderHeightDip = 26f;
    private const float RowHeightDip = 30f;
    private const float EmptyHeightDip = 52f;
    private const int MaxVisibleItems = 10;

    private readonly IClipboardService _clipboardService;
    private readonly Action _closePopover;
    private readonly List<(RectF Bounds, string Text)> _itemRows = [];
    private RectF _clearButtonPx = RectF.Empty;
    private int _hoveredIndex = -1;
    private bool _clearHovered;

    public string Id => ClipboardModule.PopoverId;

    public ClipboardPopoverContent(IClipboardService clipboardService, Action closePopover)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _clipboardService = clipboardService;
        _closePopover = closePopover;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxVisibleItems, _clipboardService.History.Count);
        float height = HeaderHeightDip + 6f + (visible == 0 ? EmptyHeightDip : visible * (RowHeightDip + 2f));
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _itemRows.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float fontDip = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<ClipboardEntry> history = _clipboardService.History;
        string title = history.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Clipboard ({history.Count})")
            : "Clipboard";
        context.DrawText(title, contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, fontDip + 0.5f), 600, tabularNumerals: true);

        if (history.Count > 0)
        {
            float clearW = 48f * dpi;
            float clearH = 22f * dpi;
            _clearButtonPx = new RectF(contentBoundsPx.Right - clearW, y + (1f * dpi), clearW, clearH);
            context.DrawRoundedRect(
                _clearButtonPx,
                6f * dpi,
                _clearHovered ? tokens.AlertCriticalHex : tokens.BorderColorHex,
                _clearHovered ? 0.24f : 0.12f);

            string clearLabel = "Clear";
            float clearLabelW = context.MeasureTextWidth(clearLabel, fontDip - 1f, 500, false);
            context.DrawText(
                clearLabel,
                _clearButtonPx.X + ((clearW - clearLabelW) * 0.5f),
                _clearButtonPx.Y + (clearH * 0.5f),
                _clearHovered ? tokens.AlertCriticalHex : tokens.TextSecondaryHex,
                1f,
                fontDip - 1f,
                500,
                tabularNumerals: false);
        }
        else
        {
            _clearButtonPx = RectF.Empty;
        }

        y += (HeaderHeightDip + 4f) * dpi;

        if (history.Count == 0)
        {
            float emptyMidY = y + (EmptyHeightDip * 0.42f * dpi);
            context.DrawText(
                "No snippets yet. Copy text or a hex color.",
                contentBoundsPx.X,
                emptyMidY,
                tokens.TextSecondaryHex,
                0.78f,
                fontDip - 0.5f,
                tokens.FontWeight,
                tabularNumerals: false);
            return;
        }

        int count = Math.Min(MaxVisibleItems, history.Count);
        float rowH = RowHeightDip * dpi;
        for (int i = 0; i < count; i++)
        {
            ClipboardEntry entry = history[i];
            RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rowH);
            _itemRows.Add((rowRect, entry.Text));

            bool isHovered = i == _hoveredIndex;
            context.DrawRoundedRect(
                rowRect,
                6f * dpi,
                isHovered ? tokens.AccentHex : tokens.BorderColorHex,
                isHovered ? 0.18f : 0.06f);

            float textX = rowRect.X + (10f * dpi);
            float midY = rowRect.Y + (rowRect.Height * 0.5f);

            if (entry.Kind == ClipboardEntryKind.ColorHex)
            {
                string swatchHex = entry.Text.Trim();
                float swatchSize = 14f * dpi;
                RectF swatchRect = new(textX, midY - (swatchSize * 0.5f), swatchSize, swatchSize);
                context.DrawRoundedRect(swatchRect, 4f * dpi, swatchHex, 1f);
                context.DrawRoundedRectStroke(swatchRect, 4f * dpi, Math.Max(1f, dpi), tokens.BorderColorHex, 0.35f);
                textX += swatchSize + (8f * dpi);
            }

            string preview = NormalizePreview(entry.Text);
            float maxTextW = Math.Max(32f * dpi, rowRect.Right - textX - (10f * dpi));
            string clipped = ClipText(context, preview, maxTextW, fontDip - 0.5f, entry.Kind == ClipboardEntryKind.ColorHex ? 600 : tokens.FontWeight);
            context.DrawText(
                clipped,
                textX,
                midY,
                isHovered ? tokens.TextPrimaryHex : tokens.TextSecondaryHex,
                isHovered ? 1f : 0.92f,
                fontDip - 0.5f,
                entry.Kind == ClipboardEntryKind.ColorHex ? 600 : tokens.FontWeight,
                tabularNumerals: entry.Kind == ClipboardEntryKind.ColorHex);

            y += rowH + (2f * dpi);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Move)
        {
            bool nextClear = Contains(_clearButtonPx, input.X, input.Y);
            int nextHover = -1;
            for (int i = 0; i < _itemRows.Count; i++)
            {
                if (Contains(_itemRows[i].Bounds, input.X, input.Y))
                {
                    nextHover = i;
                    break;
                }
            }

            if (nextClear != _clearHovered || nextHover != _hoveredIndex)
            {
                _clearHovered = nextClear;
                _hoveredIndex = nextHover;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredIndex != -1 || _clearHovered)
            {
                _hoveredIndex = -1;
                _clearHovered = false;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_clearButtonPx, input.X, input.Y))
        {
            _clipboardService.Clear();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _itemRows.Count; i++)
        {
            if (Contains(_itemRows[i].Bounds, input.X, input.Y))
            {
                _ = _clipboardService.CopyToClipboard(_itemRows[i].Text);
                _closePopover();
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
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
}
