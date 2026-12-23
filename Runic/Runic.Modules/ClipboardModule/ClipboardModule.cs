using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClipboardModule;

/// <summary>
/// Compact Clipboard History Rune displaying a crisp geometric clipboard icon and item count pill badge.
/// Clicking opens the wide split ClipboardPopoverContent with category filter chips, live search,
/// rich right-pane previews, pin/remove actions, live system sync, and OLE drag-out.
/// </summary>
public sealed class ClipboardModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.clipboard";
    public const string PopoverId = "runic.clipboard.popover";

    private readonly IClipboardService _clipboardService;
    private readonly Action _closePopover;
    private readonly Action<string>? _beginTextDrag;
    private readonly Action<string[]>? _beginFileDrag;
    private readonly Action<string>? _openUrl;
    private readonly Action<string>? _openFile;
    private readonly Action<string>? _revealFile;
    private readonly Action? _onPopoverRelayout;
    private readonly Action? _onPopoverInvalidate;
    private IModuleContext? _context;
    private int _count;
    private bool _showPreviewPane = true;
    private bool _hovered;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 5;
    public string PopoverOwnerId => PopoverId;

    public ClipboardModule(
        IClipboardService clipboardService,
        Action closePopover,
        Action<string>? beginTextDrag = null,
        Action<string[]>? beginFileDrag = null,
        Action<string>? openUrl = null,
        Action<string>? openFile = null,
        Action<string>? revealFile = null,
        Action? onPopoverRelayout = null,
        Action? onPopoverInvalidate = null)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(closePopover);
        _clipboardService = clipboardService;
        _closePopover = closePopover;
        _beginTextDrag = beginTextDrag;
        _beginFileDrag = beginFileDrag;
        _openUrl = openUrl;
        _openFile = openFile;
        _revealFile = revealFile;
        _onPopoverRelayout = onPopoverRelayout;
        _onPopoverInvalidate = onPopoverInvalidate;
    }

    public IPopoverContent CreatePopoverContent() =>
        new ClipboardPopoverContent(
            _clipboardService,
            _closePopover,
            _showPreviewPane,
            _beginTextDrag,
            _beginFileDrag,
            _openUrl,
            _openFile,
            _revealFile,
            _onPopoverRelayout,
            _onPopoverInvalidate ?? (() => _context?.RequestInvalidate()));

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _showPreviewPane = !context.Settings.TryGetValue("showPreviewPane", out string? raw)
            || !bool.TryParse(raw, out bool parsed)
            || parsed;
        _count = _clipboardService.History.Count;
        _clipboardService.Changed += OnClipboardChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        int latest = _clipboardService.History.Count;
        if (latest != _count)
        {
            _count = latest;
            _context?.RequestInvalidate();
        }
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        float width = _count >= 10 ? 46f : (_count > 0 ? 41f : 23f);
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 26f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        if (_hovered)
        {
            context.DrawRoundedRect(bounds, 6f * dpi, tokens.BorderColorHex, 0.14f);
        }

        // Crisp geometric clipboard icon
        float iconW = 11f * dpi;
        float iconH = 13f * dpi;
        float iconX = bounds.X + (6f * dpi);
        float iconY = midY - (iconH * 0.5f) + (0.5f * dpi);
        string strokeHex = _hovered ? tokens.AccentHex : tokens.TextPrimaryHex;

        context.DrawRoundedRectStroke(
            new RectF(iconX, iconY, iconW, iconH),
            2f * dpi,
            Math.Max(1.2f, 1.25f * dpi),
            strokeHex,
            _hovered ? 1f : 0.90f);

        float clipW = 6f * dpi;
        float clipH = 2.6f * dpi;
        context.DrawRoundedRect(
            new RectF(iconX + ((iconW - clipW) * 0.5f), iconY - (1.4f * dpi), clipW, clipH),
            1f * dpi,
            strokeHex,
            0.95f);

        float lineX1 = iconX + (2.6f * dpi);
        float lineX2 = iconX + iconW - (2.6f * dpi);
        context.DrawLine(lineX1, iconY + (5.2f * dpi), lineX2, iconY + (5.2f * dpi), Math.Max(1f, 1f * dpi), strokeHex, 0.65f);
        context.DrawLine(lineX1, iconY + (8.4f * dpi), lineX2 - (2f * dpi), iconY + (8.4f * dpi), Math.Max(1f, 1f * dpi), strokeHex, 0.55f);

        if (_count > 0)
        {
            string countText = _count > 99 ? "99" : _count.ToString(CultureInfo.InvariantCulture);
            float badgeFont = Math.Max(8.5f, tokens.BaseFontSizeDip - 3f);
            float textW = context.MeasureTextWidth(countText, badgeFont, 600, tabularNumerals: true);
            float badgeW = Math.Max(14f * dpi, textW + (6f * dpi));
            float badgeH = 14f * dpi;
            RectF badgeRect = new(iconX + iconW + (3f * dpi), midY - (badgeH * 0.5f), badgeW, badgeH);
            context.DrawRoundedRect(badgeRect, badgeH * 0.5f, tokens.AccentHex, 0.22f);
            context.DrawText(
                countText,
                badgeRect.X + ((badgeW - textW) * 0.5f),
                midY,
                tokens.AccentHex,
                0.98f,
                badgeFont,
                600,
                tabularNumerals: true);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Enter && !_hovered)
        {
            _hovered = true;
            return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
        }

        if (input.Kind == PointerEventKind.Leave && _hovered)
        {
            _hovered = false;
            return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private void OnClipboardChanged(object? sender, IReadOnlyList<ClipboardEntry> entries)
    {
        _count = entries.Count;
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public ValueTask DisposeAsync()
    {
        _clipboardService.Changed -= OnClipboardChanged;
        return ValueTask.CompletedTask;
    }
}
