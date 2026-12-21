using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Rendering.Surface;

/// <summary>
/// Inactive Direct3D swap-chain fallback seam behind IOverlaySurface.
/// Kept disabled by default so SoftwareLayered (UpdateLayeredWindowIndirect) remains primary
/// with zero dGPU wake-ups and zero DXGI device-lost risk.
/// </summary>
public sealed class D3DFallbackOverlaySeam : IOverlaySurface
{
    public static bool IsSupported => false;
    public static RenderBackendMode Backend => RenderBackendMode.D3DFallback;

    public nint Handle => 0;
    public MonitorSnapshot Monitor { get; private set; }

#pragma warning disable CS0067 // Reserved seam event invoked when D3D backend is implemented.
    public event Action<OverlaySystemEvent>? SystemEvent;
    public event Action<PointerInput>? PointerEvent;
#pragma warning restore CS0067

    public D3DFallbackOverlaySeam(MonitorSnapshot monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        Monitor = monitor;
    }

    public void ConfigureMode(BarAnchorMode mode, int thicknessPx) =>
        throw new NotSupportedException("D3D fallback backend is reserved and inactive by default.");

    public void UpdateMonitor(MonitorSnapshot monitor) => Monitor = monitor;

    public void SetWindowBounds(RectI physicalBounds) =>
        throw new NotSupportedException("D3D fallback backend is reserved and inactive by default.");

    public void SetInteractiveRegions(ReadOnlySpan<RectI> hitRects)
    {
        // Reserved for future D3D WM_NCHITTEST sync.
    }

    public void PresentBuffer(nint bgraPixels, int width, int height, int stride, RectI dirtyRect) =>
        throw new NotSupportedException("D3D fallback backend is reserved and inactive by default.");

    public void SetVisibility(bool visible, bool allowFocus)
    {
        // Reserved for future D3D presenter visibility control.
    }

    public void Dispose()
    {
        // Nothing allocated while seam is inactive.
    }
}
