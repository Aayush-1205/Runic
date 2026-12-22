using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Compact File Shelf / Drop Zone Rune storing references to file and folder paths only (zero copying).
/// Accepts drops onto the overlay/popover via WM_DROPFILES and exposes an Add File fallback button.
/// </summary>
public sealed class FileShelfModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.fileshelf";
    public const string PopoverId = "runic.fileshelf.popover";

    private readonly IFileShelfService _fileShelfService;
    private readonly Action<string> _openPath;
    private readonly Action<string> _revealPath;
    private readonly Action _requestAddFile;
    private IModuleContext? _context;
    private int _count;
    private bool _hovered;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 6;
    public string PopoverOwnerId => PopoverId;

    public FileShelfModule(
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

    public IPopoverContent CreatePopoverContent() =>
        new FileShelfPopoverContent(_fileShelfService, _openPath, _revealPath, _requestAddFile);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _count = _fileShelfService.Items.Count;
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
        float width = _count > 0 ? 35f : 23f;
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

        // Geometric tray / drop-shelf icon
        float x = bounds.X + (5f * dpi);
        float w = 13f * dpi;
        float trayTop = midY - (1f * dpi);
        float trayBottom = midY + (5.5f * dpi);
        float strokeW = Math.Max(1.2f, 1.3f * dpi);
        string strokeHex = _hovered ? tokens.AccentHex : tokens.TextPrimaryHex;

        context.DrawLine(x, trayTop, x, trayBottom, strokeW, strokeHex, 0.92f);
        context.DrawLine(x, trayBottom, x + w, trayBottom, strokeW, strokeHex, 0.92f);
        context.DrawLine(x + w, trayTop, x + w, trayBottom, strokeW, strokeHex, 0.92f);

        // Down arrow into tray
        float arrowCx = x + (w * 0.5f);
        context.DrawLine(arrowCx, midY - (6.2f * dpi), arrowCx, midY + (2.0f * dpi), strokeW, strokeHex, 0.92f);
        context.DrawLine(arrowCx - (3.0f * dpi), midY - (0.6f * dpi), arrowCx, midY + (2.2f * dpi), strokeW, strokeHex, 0.92f);
        context.DrawLine(arrowCx + (3.0f * dpi), midY - (0.6f * dpi), arrowCx, midY + (2.2f * dpi), strokeW, strokeHex, 0.92f);

        if (_count > 0)
        {
            string countText = _count > 99 ? "99" : _count.ToString(CultureInfo.InvariantCulture);
            context.DrawText(countText, x + w + (4f * dpi), midY, tokens.TextSecondaryHex, 0.92f, Math.Max(9.5f, tokens.BaseFontSizeDip - 2f), 600, tabularNumerals: true);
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
