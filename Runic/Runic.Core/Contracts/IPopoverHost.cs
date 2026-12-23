using Runic.Core.Models;

namespace Runic.Core.Contracts;

/// <summary>
/// Pure widget content contract rendered inside Runic's native Win32 popover host
/// without leaking SkiaSharp, Win32, or WPF types into Runic.Core or Runic.Modules.
/// </summary>
public interface IPopoverContent
{
    string Id { get; }
    bool RequestTemporaryFocusOnOpen => false;
    bool WantsTemporaryFocus => RequestTemporaryFocusOnOpen;
    float? PreferredMaxWidthDip => null;
    string? PopoverTintHex => null;
    float PopoverTintOpacity => 0f;

    ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale);
    void Render(IRenderContext context, RectF contentBoundsPx);
    PointerResult OnPointerEvent(PointerInput input) => default;
    bool IsInteractiveAt(float x, float y) => false;
    bool OnTextInput(char ch) => false;
    bool OnKeyDown(int virtualKey) => false;
    void OnOpened() { }
    void OnClosed() { }
}

/// <summary>
/// Optional interface for popover content that can detach into a persistent,
/// independently pinned and draggable floating mini-window.
/// </summary>
public interface IDetachablePopoverContent
{
    void BindPinCallbacks(Func<bool> isPinned, Action<bool> setPinned);
    bool IsHeaderControlAt(float x, float y) => false;
}

/// <summary>
/// Options supplied when opening a popover anchored beneath a physical screen rectangle.
/// </summary>
public sealed record PopoverOpenRequest(
    string OwnerId,
    RectI AnchorScreenRectPx,
    MonitorSnapshot Monitor,
    IPopoverContent Content,
    bool RequestTemporaryFocus = false);

/// <summary>
/// Single-active native popover panel host with monitor work-area clamping,
/// spring open/close transitions, outside-click &amp; Esc dismissal, and controlled focus elevation.
/// </summary>
public interface IPopoverHost : IDisposable
{
    bool IsOpen { get; }
    bool IsPinned => false;
    string? ActiveOwnerId { get; }

    event EventHandler<string?>? ActivePopoverChanged;

    void Open(PopoverOpenRequest request);
    void Toggle(PopoverOpenRequest request);
    void Close(string? ownerId = null);
    void Invalidate();
    void RequestTemporaryFocus(bool enable);
    void SetPinned(bool pinned) { }
}
