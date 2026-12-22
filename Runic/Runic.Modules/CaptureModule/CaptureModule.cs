using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.CaptureModule;

/// <summary>
/// Pure net10.0 Screenshot / Screen Recording trigger Rune with active recording indicator.
/// </summary>
public sealed class CaptureModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.capture";
    public const string PopoverId = "runic.capture.popover";

    private readonly ICaptureController _captureController;
    private IModuleContext? _context;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 3;
    public string PopoverOwnerId => PopoverId;

    public CaptureModule(ICaptureController captureController)
    {
        ArgumentNullException.ThrowIfNull(captureController);
        _captureController = captureController;
    }

    public IPopoverContent CreatePopoverContent() => new CapturePopoverContent(_captureController);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _captureController.Changed += OnCaptureChanged;
    }

    public void OnSuspended() { }
    public void OnResumed() { }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidth, _captureController.Current.IsRecording ? 44f : 24f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        bool recording = _captureController.Current.IsRecording;

        if (recording)
        {
            context.DrawCircle(bounds.X + (8f * dpi), midY, 4.2f * dpi, tokens.AlertCriticalHex, 1f);
            context.DrawText("REC", bounds.X + (16f * dpi), midY, tokens.AlertCriticalHex, 0.98f, Math.Max(9.5f, tokens.BaseFontSizeDip - 2f), 700, true);
            return;
        }

        RectF frame = new(bounds.X + (4.5f * dpi), midY - (5f * dpi), 14f * dpi, 10f * dpi);
        context.DrawRoundedRect(frame, 2.5f * dpi, tokens.BorderColorHex, 0.24f);
        context.DrawCircle(frame.X + (frame.Width * 0.5f), midY, 2.6f * dpi, tokens.TextPrimaryHex, 0.92f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnCaptureChanged(object? sender, CaptureStateSnapshot snapshot) =>
        _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        _captureController.Changed -= OnCaptureChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class CapturePopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 236f;
    private readonly ICaptureController _captureController;
    private RectF _snipBtnPx = RectF.Empty;
    private RectF _recBtnPx = RectF.Empty;

    public string Id => CaptureModule.PopoverId;

    public CapturePopoverContent(ICaptureController captureController)
    {
        ArgumentNullException.ThrowIfNull(captureController);
        _captureController = captureController;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 104f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;
        CaptureStateSnapshot s = _captureController.Current;

        context.DrawText("Screen Capture", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 28f * dpi;

        _snipBtnPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, 28f * dpi);
        context.DrawRoundedRect(_snipBtnPx, 6f * dpi, tokens.AccentHex, 0.22f);
        context.DrawText("Snipping Tool (Screenshot)", _snipBtnPx.X + (10f * dpi), _snipBtnPx.Y + (14f * dpi), tokens.TextPrimaryHex, 0.96f, font - 1f, 500, false);
        y += 34f * dpi;

        _recBtnPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, 28f * dpi);
        string recLabel = s.IsRecording
            ? $"Stop Recording ({s.RecordHotkeyGesture})"
            : $"Record Screen ({s.RecordHotkeyGesture})";
        context.DrawRoundedRect(_recBtnPx, 6f * dpi, s.IsRecording ? tokens.AlertCriticalHex : tokens.BorderColorHex, s.IsRecording ? 0.32f : 0.14f);
        context.DrawText(recLabel, _recBtnPx.X + (10f * dpi), _recBtnPx.Y + (14f * dpi), s.IsRecording ? tokens.AlertCriticalHex : tokens.TextPrimaryHex, 0.96f, font - 1f, 500, false);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_snipBtnPx, input.X, input.Y))
        {
            _ = _captureController.TriggerScreenshot(out _);
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        if (Contains(_recBtnPx, input.X, input.Y))
        {
            _ = _captureController.TriggerRecordingToggle(out _);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
