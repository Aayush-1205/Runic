using Runic.Core.Models;

namespace Runic.Core.Contracts;

/// <summary>
/// Abstracts the native Win32 layered HWND (UpdateLayeredWindowIndirect with prcDirty)
/// and future D3D fallback presenter away from Runic.Rendering.
/// </summary>
public interface IOverlaySurface : IDisposable
{
    nint Handle { get; }
    MonitorSnapshot Monitor { get; }

    void ConfigureMode(BarAnchorMode mode, int thicknessPx);
    void UpdateMonitor(MonitorSnapshot monitor);
    void SetWindowBounds(RectI physicalBounds);
    void SetInteractiveRegions(ReadOnlySpan<RectI> hitRects);
    void PresentBuffer(nint bgraPixels, int width, int height, int stride, RectI dirtyRect);
    void SetVisibility(bool visible, bool allowFocus);

    event Action<OverlaySystemEvent>? SystemEvent;
    event Action<PointerInput>? PointerEvent;
}
