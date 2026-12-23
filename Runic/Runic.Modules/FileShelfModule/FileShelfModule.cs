using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Compact File Shelf / Drop Zone Rune storing path references only (zero copying).
/// Displays a count badge, supports hover peek preview, type filtering, horizontal thumbnail
/// shelf, native file/folder picker, and OLE drag-out.
/// </summary>
public sealed class FileShelfModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.fileshelf";
    public const string PopoverId = "runic.fileshelf.popover";
    public const string PeekPopoverId = "runic.fileshelf.peek";

    private readonly IFileShelfService _fileShelfService;
    private readonly Action<string> _openPath;
    private readonly Action<string> _revealPath;
    private readonly Action _requestAddFile;
    private readonly Action? _requestAddFolder;
    private readonly Action<string[]>? _beginFileDrag;
    private readonly Action<bool>? _hoverPreviewChanged;
    private readonly Action? _requestPopoverInvalidate;
    private readonly Action? _requestPopoverRelayout;

    private IModuleContext? _context;
    private int _count;
    private bool _hovered;
    private bool _isDragOver;
    private bool _suspended;
    private bool _enableHoverPreview = true;
    private bool _showThumbnails = true;
    private FileShelfSortMode _defaultSort = FileShelfSortMode.DateAdded;
    private FileShelfFilterKind _defaultFilter = FileShelfFilterKind.All;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 6;
    public string PopoverOwnerId => PopoverId;

    public FileShelfModule(
        IFileShelfService fileShelfService,
        Action<string> openPath,
        Action<string> revealPath,
        Action requestAddFile,
        Action<string[]>? beginFileDrag = null,
        Action<bool>? hoverPreviewChanged = null,
        Action? requestPopoverInvalidate = null,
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
        _hoverPreviewChanged = hoverPreviewChanged;
        _requestPopoverInvalidate = requestPopoverInvalidate;
        _requestPopoverRelayout = requestPopoverRelayout;
    }

    public void SetDragOver(bool dragOver)
    {
        if (_isDragOver == dragOver)
        {
            return;
        }

        _isDragOver = dragOver;
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public IPopoverContent CreatePopoverContent() =>
        new FileShelfPopoverContent(
            _fileShelfService,
            _openPath,
            _revealPath,
            _requestAddFile,
            _beginFileDrag,
            _requestPopoverInvalidate,
            _showThumbnails,
            _defaultSort,
            _defaultFilter,
            _requestAddFolder,
            _requestPopoverRelayout);

    public IPopoverContent CreatePeekPopoverContent() =>
        new FileShelfPeekPopoverContent(_fileShelfService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _count = _fileShelfService.Items.Count;

        if (context.Settings.TryGetValue("enableHoverPreview", out string? rawPeek) && bool.TryParse(rawPeek, out bool peek))
        {
            _enableHoverPreview = peek;
        }

        if (context.Settings.TryGetValue("showThumbnails", out string? rawThumb) && bool.TryParse(rawThumb, out bool thumb))
        {
            _showThumbnails = thumb;
        }

        if (context.Settings.TryGetValue("defaultSort", out string? rawSort) && Enum.TryParse(rawSort, ignoreCase: true, out FileShelfSortMode parsedSort))
        {
            _defaultSort = parsedSort;
        }

        if (context.Settings.TryGetValue("defaultFilter", out string? rawFilter) && Enum.TryParse(rawFilter, ignoreCase: true, out FileShelfFilterKind parsedFilter))
        {
            _defaultFilter = parsedFilter;
        }

        _fileShelfService.Changed += OnShelfChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        int latest = _fileShelfService.Items.Count;
        if (latest != _count)
        {
            _count = latest;
            _context?.RequestInvalidate();
        }
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        float width = _count >= 10 ? 49f : (_count > 0 ? 44f : 25f);
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 26f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        if (_isDragOver)
        {
            context.DrawRoundedRect(bounds, 6f * dpi, tokens.AccentHex, 0.22f);
            DrawDashedRoundedRect(context, bounds, 6f * dpi, Math.Max(1.2f, 1.3f * dpi), tokens.AccentHex, 0.95f);
        }
        else if (_hovered)
        {
            context.DrawRoundedRect(bounds, 6f * dpi, tokens.BorderColorHex, 0.14f);
        }

        float x = bounds.X + (6f * dpi);
        float w = 13f * dpi;
        float trayTop = midY - (1f * dpi);
        float trayBottom = midY + (5.5f * dpi);
        float strokeW = Math.Max(1.2f, 1.3f * dpi);
        string strokeHex = (_hovered || _isDragOver) ? tokens.AccentHex : tokens.TextPrimaryHex;

        context.DrawLine(x, trayTop, x, trayBottom, strokeW, strokeHex, 0.92f);
        context.DrawLine(x, trayBottom, x + w, trayBottom, strokeW, strokeHex, 0.92f);
        context.DrawLine(x + w, trayTop, x + w, trayBottom, strokeW, strokeHex, 0.92f);

        float arrowCx = x + (w * 0.5f);
        context.DrawLine(arrowCx, midY - (6.2f * dpi), arrowCx, midY + (2.0f * dpi), strokeW, strokeHex, 0.92f);
        context.DrawLine(arrowCx - (3.0f * dpi), midY - (0.6f * dpi), arrowCx, midY + (2.2f * dpi), strokeW, strokeHex, 0.92f);
        context.DrawLine(arrowCx + (3.0f * dpi), midY - (0.6f * dpi), arrowCx, midY + (2.2f * dpi), strokeW, strokeHex, 0.92f);

        if (_count > 0)
        {
            string countText = _count > 99 ? "99" : _count.ToString(CultureInfo.InvariantCulture);
            float badgeFont = Math.Max(8.5f, tokens.BaseFontSizeDip - 3f);
            float textW = context.MeasureTextWidth(countText, badgeFont, 600, tabularNumerals: true);
            float badgeW = Math.Max(14f * dpi, textW + (6f * dpi));
            float badgeH = 14f * dpi;
            RectF badgeRect = new(x + w + (3f * dpi), midY - (badgeH * 0.5f), badgeW, badgeH);
            context.DrawRoundedRect(badgeRect, badgeH * 0.5f, tokens.AccentHex, 0.22f);
            context.DrawText(countText, badgeRect.X + ((badgeW - textW) * 0.5f), midY, tokens.AccentHex, 0.98f, badgeFont, 600, tabularNumerals: true);
        }
    }

    internal static void DrawDashedRoundedRect(IRenderContext context, RectF bounds, float radius, float strokePx, string colorHex, float opacity)
    {
        float dpi = context.DpiScale;
        float dash = 5f * dpi;
        float gap = 4f * dpi;
        float step = dash + gap;

        for (float x = bounds.X + radius; x < bounds.Right - radius; x += step)
        {
            float endX = Math.Min(x + dash, bounds.Right - radius);
            context.DrawLine(x, bounds.Y, endX, bounds.Y, strokePx, colorHex, opacity);
            context.DrawLine(x, bounds.Bottom, endX, bounds.Bottom, strokePx, colorHex, opacity);
        }

        for (float y = bounds.Y + radius; y < bounds.Bottom - radius; y += step)
        {
            float endY = Math.Min(y + dash, bounds.Bottom - radius);
            context.DrawLine(bounds.X, y, bounds.X, endY, strokePx, colorHex, opacity);
            context.DrawLine(bounds.Right, y, bounds.Right, endY, strokePx, colorHex, opacity);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Enter && !_hovered)
        {
            _hovered = true;
            if (_enableHoverPreview && _count > 0)
            {
                _hoverPreviewChanged?.Invoke(true);
            }

            return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
        }

        if (input.Kind == PointerEventKind.Leave && _hovered)
        {
            _hovered = false;
            if (_enableHoverPreview)
            {
                _hoverPreviewChanged?.Invoke(false);
            }

            return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private void OnShelfChanged(object? sender, IReadOnlyList<FileShelfItem> items)
    {
        _count = items.Count;
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public ValueTask DisposeAsync()
    {
        _fileShelfService.Changed -= OnShelfChanged;
        return ValueTask.CompletedTask;
    }
}
