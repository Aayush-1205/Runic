using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.NotesModule;

/// <summary>
/// Pure net10.0 quick-scratchpad Rune persisted with debounced writes to %APPDATA%\Runic\notes.md.
/// </summary>
public sealed class NotesModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.notes";
    public const string PopoverId = "runic.notes.popover";

    private readonly INotesService _notesService;
    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 4;
    public string PopoverOwnerId => PopoverId;

    public NotesModule(INotesService notesService)
    {
        ArgumentNullException.ThrowIfNull(notesService);
        _notesService = notesService;
    }

    public IPopoverContent CreatePopoverContent() => new NotesPopoverContent(_notesService);

    public void Initialize(IModuleContext context) { }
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
        float midY = bounds.Y + (bounds.Height * 0.5f);
        RectF page = new(bounds.X + (5f * dpi), midY - (6.5f * dpi), 13f * dpi, 13f * dpi);
        context.DrawRoundedRect(page, 2.5f * dpi, tokens.BorderColorHex, 0.20f);
        float strokeW = Math.Max(1.1f, 1.1f * dpi);
        context.DrawLine(page.X + (2.5f * dpi), page.Y + (4f * dpi), page.Right - (2.5f * dpi), page.Y + (4f * dpi), strokeW, tokens.TextPrimaryHex, 0.85f);
        context.DrawLine(page.X + (2.5f * dpi), page.Y + (7f * dpi), page.Right - (2.5f * dpi), page.Y + (7f * dpi), strokeW, tokens.TextPrimaryHex, 0.72f);
        context.DrawLine(page.X + (2.5f * dpi), page.Y + (10f * dpi), page.Right - (5f * dpi), page.Y + (10f * dpi), strokeW, tokens.AccentHex, 0.90f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class NotesPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 328f;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;

    private readonly INotesService _notesService;
    private RectF _clearBtnPx = RectF.Empty;
    private RectF _padRectPx = RectF.Empty;

    public string Id => NotesModule.PopoverId;
    public bool RequestTemporaryFocusOnOpen => true;

    public NotesPopoverContent(INotesService notesService)
    {
        ArgumentNullException.ThrowIfNull(notesService);
        _notesService = notesService;
    }

    public void OnClosed() => _notesService.SaveNow();

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 224f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        context.DrawText("Quick Notes", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        float cw = 48f * dpi;
        _clearBtnPx = new RectF(contentBoundsPx.Right - cw, y, cw, 20f * dpi);
        context.DrawRoundedRect(_clearBtnPx, 5f * dpi, tokens.BorderColorHex, 0.12f);
        float clw = context.MeasureTextWidth("Clear", font - 2f, 500, false);
        context.DrawText("Clear", _clearBtnPx.X + ((cw - clw) * 0.5f), _clearBtnPx.Y + (10f * dpi), tokens.TextSecondaryHex, 0.90f, font - 2f, 500, false);
        y += 28f * dpi;

        _padRectPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, contentBoundsPx.Bottom - y - (18f * dpi));
        context.DrawRoundedRect(_padRectPx, 8f * dpi, tokens.BorderColorHex, 0.10f);

        string text = _notesService.Content;
        if (string.IsNullOrEmpty(text))
        {
            context.DrawText("Type notes here... (auto-saved to notes.md)", _padRectPx.X + (10f * dpi), _padRectPx.Y + (18f * dpi), tokens.TextSecondaryHex, 0.65f, font - 1f, 400, false);
        }
        else
        {
            string[] lines = text.Split('\n');
            float lineH = 16.5f * dpi;
            float maxLines = Math.Max(1, (int)((_padRectPx.Height - (16f * dpi)) / lineH));
            int start = Math.Max(0, lines.Length - (int)maxLines);
            float ly = _padRectPx.Y + (14f * dpi);
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length > 48)
                {
                    line = line[..48];
                }

                context.DrawText(line, _padRectPx.X + (10f * dpi), ly, tokens.TextPrimaryHex, 0.95f, font - 1f, 400, false);
                if (i == lines.Length - 1)
                {
                    float caretX = _padRectPx.X + (10f * dpi) + context.MeasureTextWidth(line, font - 1f, 400, false) + (1.5f * dpi);
                    context.DrawLine(caretX, ly - (6f * dpi), caretX, ly + (6f * dpi), Math.Max(1.2f, 1.3f * dpi), tokens.AccentHex, 0.95f);
                }

                ly += lineH;
            }
        }

        context.DrawText("Saved to %APPDATA%\\Runic\\notes.md", contentBoundsPx.X, contentBoundsPx.Bottom - (8f * dpi), tokens.TextSecondaryHex, 0.62f, Math.Max(9f, font - 2.5f), 400, false);
    }

    public bool OnTextInput(char ch)
    {
        if (char.IsControl(ch))
        {
            return false;
        }

        _notesService.UpdateContent(_notesService.Content + ch);
        return true;
    }

    public bool OnKeyDown(int virtualKey)
    {
        string current = _notesService.Content;
        if (virtualKey == VkBack && current.Length > 0)
        {
            _notesService.UpdateContent(current[..^1]);
            return true;
        }

        if (virtualKey == VkReturn)
        {
            _notesService.UpdateContent(current + "\n");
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

        if (Contains(_clearBtnPx, input.X, input.Y))
        {
            _notesService.UpdateContent(string.Empty);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        if (Contains(_padRectPx, input.X, input.Y))
        {
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: true);
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
