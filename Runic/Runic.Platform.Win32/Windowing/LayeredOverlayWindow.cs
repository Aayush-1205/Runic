using System.ComponentModel;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Platform.Win32.AppBar;
using Runic.Platform.Win32.Diagnostics;

namespace Runic.Platform.Win32.Windowing;

/// <summary>
/// Native Win32 layered overlay HWND (zero WPF Window backing) supporting:
/// - WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
/// - UpdateLayeredWindowIndirect with prcDirty (unions previous + current bounds on shrink/move)
/// - Premultiplied alpha click-through + synced RectI[] WM_NCHITTEST fallback
/// - WM_MOUSEACTIVATE returning MA_NOACTIVATE to preserve foreground focus
/// - Optional SHAppBarMessage top-edge Docked AppBar reservation
/// </summary>
public sealed partial class LayeredOverlayWindow : IOverlaySurface
{
    private const string WindowClassName = "Runic.OverlayWindow";
    private const uint AcSrcOver = 0x00;
    private const uint AcSrcAlpha = 0x01;
    private const uint BiRgb = 0;
    private const nint HtTransparent = -1;
    private const nint HtClient = 1;
    private const nint MaNoActivate = 3;
    private const nint IdcArrow = 32512;
    private const nint IdcHand = 32649;
    private const uint SpiSetWorkArea = 0x002F;
    private const uint WmSetCursor = 0x0020;
    private const uint WmMouseLeave = 0x02A3;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmDropFiles = 0x0233;
    private const uint WmWindowPosChanging = 0x0046;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpHideWindow = 0x0080;
    private const int ErrorClassAlreadyExists = 1410;
    private static readonly HWND HwndTopmost = new((nint)(-1));
    private static readonly HWND HwndNoTopmost = new((nint)(-2));

    private static readonly Lock s_classGate = new();
    private static readonly Dictionary<nint, LayeredOverlayWindow> s_windows = [];
    private static int s_classRefCount;
    private static HMODULE s_module;
    private static nint s_arrowCursor;
    private static nint s_handCursor;

    private readonly AppBarController _appBarController;
    private readonly Lock _hitGate = new();

    private HWND _hwnd;
    private HDC _memDc;
    private HBITMAP _dibBitmap;
    private HGDIOBJ _previousBitmap;
    private unsafe void* _dibBits;
    private int _dibWidth;
    private int _dibHeight;
    private int _dibStride;

    private MonitorSnapshot _monitor;
    private BarAnchorMode _anchorMode = BarAnchorMode.FloatingPill;
    private int _thicknessPx = 34;
    private RectI _windowBounds = RectI.Empty;
    private RectI _previousDirtyRect = RectI.Empty;
    private RectI[] _interactiveRegions = [];
    private bool _hasPresented;
    private bool _allowFocus;
    private bool _alwaysOnTop = true;
    private bool _visible;
    private bool _isMouseInside;
    private volatile bool _cursorIsHand;
    private bool _disposed;

    private HWND TargetZOrder => _alwaysOnTop ? HwndTopmost : HwndNoTopmost;

    public nint Handle => ToNint(_hwnd);
    public MonitorSnapshot Monitor => _monitor;
    public RectI WindowBounds => _windowBounds;
    public RectI LastPresentedDirtyRect { get; private set; } = RectI.Empty;

    public event Action<OverlaySystemEvent>? SystemEvent;
    public event Action<PointerInput>? PointerEvent;
    public event Action<IReadOnlyList<string>>? FilesDropped;

    public LayeredOverlayWindow(MonitorSnapshot monitor, AppBarController appBarController)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(appBarController);

        _monitor = monitor;
        _appBarController = appBarController;

        EnsureClassRegistered();
        CreateNativeWindow();
    }

    public void ConfigureMode(BarAnchorMode mode, int thicknessPx)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _anchorMode = mode;
        _thicknessPx = Math.Max(1, thicknessPx);

        if (mode == BarAnchorMode.DockedAppBar)
        {
            RectI reserved = _appBarController.RegisterOrUpdateTopEdge(ToNint(_hwnd), _monitor, _thicknessPx);
            SetWindowBounds(reserved);
        }
        else
        {
            _appBarController.Unregister(ToNint(_hwnd));
        }
    }

    public void UpdateMonitor(MonitorSnapshot monitor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(monitor);

        _monitor = monitor;

        if (_anchorMode == BarAnchorMode.DockedAppBar && _visible)
        {
            RectI reserved = _appBarController.RegisterOrUpdateTopEdge(ToNint(_hwnd), _monitor, _thicknessPx);
            SetWindowBounds(reserved);
        }
    }

    public void SetWindowBounds(RectI physicalBounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool sizeChanged = physicalBounds.Width != _windowBounds.Width || physicalBounds.Height != _windowBounds.Height;
        _windowBounds = physicalBounds;

        if (sizeChanged)
        {
            _previousDirtyRect = RectI.Empty;
            _hasPresented = false;
        }

        const SET_WINDOW_POS_FLAGS flags =
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_NOREDRAW
            | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER;

        _ = PInvoke.SetWindowPos(
            _hwnd,
            TargetZOrder,
            physicalBounds.X,
            physicalBounds.Y,
            Math.Max(1, physicalBounds.Width),
            Math.Max(1, physicalBounds.Height),
            flags);
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _alwaysOnTop = alwaysOnTop;

        int exStyle = PInvoke.GetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int target = alwaysOnTop
            ? exStyle | (int)WINDOW_EX_STYLE.WS_EX_TOPMOST
            : exStyle & ~(int)WINDOW_EX_STYLE.WS_EX_TOPMOST;

        if (target != exStyle)
        {
            _ = PInvoke.SetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, target);
        }

        SET_WINDOW_POS_FLAGS flags =
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER;

        BOOL ok = PInvoke.SetWindowPos(_hwnd, TargetZOrder, 0, 0, 0, 0, flags);
        if (!ok)
        {
            NativeFaultLog.Report("LayeredOverlayWindow.SetAlwaysOnTop", $"SetWindowPos failed (AlwaysOnTop={alwaysOnTop}, Err={Marshal.GetLastWin32Error()}).");
        }
    }

    /// <summary>
    /// Re-asserts HWND_TOPMOST without stealing keyboard focus when visible (YASB-style z-order guard).
    /// When force is false, only invokes SetWindowPos if WS_EX_TOPMOST was dropped or another visible
    /// non-shell window actually sits above this overlay in the z-order chain.
    /// </summary>
    public void AssertAlwaysOnTop(bool force = false)
    {
        if (_disposed || !_alwaysOnTop || !_visible || _hwnd.IsNull)
        {
            return;
        }

        int exStyle = PInvoke.GetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        bool lostTopmostFlag = (exStyle & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) == 0;
        if (lostTopmostFlag)
        {
            _ = PInvoke.SetWindowLong(
                _hwnd,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_TOPMOST);
        }

        if (!force && !lostTopmostFlag && !IsOccludedByHigherWindow())
        {
            return;
        }

        BOOL ok = PInvoke.SetWindowPos(
            _hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

        if (!ok)
        {
            NativeFaultLog.Report("LayeredOverlayWindow.AssertAlwaysOnTop", $"SetWindowPos(HWND_TOPMOST) failed (Err={Marshal.GetLastWin32Error()}).");
        }
    }

    private unsafe bool IsOccludedByHigherWindow()
    {
        uint ownPid = (uint)Environment.ProcessId;
        char* cls = stackalloc char[64];
        HWND current = PInvoke.GetWindow(_hwnd, GET_WINDOW_CMD.GW_HWNDPREV);
        int inspected = 0;
        while (!current.IsNull && inspected < 48)
        {
            inspected++;
            if (PInvoke.IsWindowVisible(current))
            {
                uint pid = 0;
                _ = PInvoke.GetWindowThreadProcessId(current, &pid);
                if (pid != ownPid)
                {
                    RECT otherRect = default;
                    if (PInvoke.GetWindowRect(current, &otherRect))
                    {
                        bool overlaps =
                            otherRect.left < _windowBounds.Right
                            && otherRect.right > _windowBounds.X
                            && otherRect.top < _windowBounds.Bottom
                            && otherRect.bottom > _windowBounds.Y;
                        if (overlaps)
                        {
                            int len = PInvoke.GetClassName(current, new PWSTR(cls), 64);
                            ReadOnlySpan<char> className = len > 0 ? new(cls, len) : ReadOnlySpan<char>.Empty;
                            bool isShellChrome =
                                className.Equals("Shell_TrayWnd", StringComparison.Ordinal)
                                || className.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal)
                                || className.Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal)
                                || className.Equals("XamlExplorerHostIslandWindow", StringComparison.Ordinal)
                                || className.Equals("NotifyIconOverflowWindow", StringComparison.Ordinal)
                                || className.Equals("TaskListThumbnailWnd", StringComparison.Ordinal);
                            if (!isShellChrome)
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            current = PInvoke.GetWindow(current, GET_WINDOW_CMD.GW_HWNDPREV);
        }

        return false;
    }

    public void SetInteractiveRegions(ReadOnlySpan<RectI> hitRects)
    {
        RectI[] copy = hitRects.Length == 0 ? [] : hitRects.ToArray();
        lock (_hitGate)
        {
            _interactiveRegions = copy;
        }
    }

    public void SetPointerCursor(bool isHand)
    {
        if (_disposed || _cursorIsHand == isHand)
        {
            return;
        }

        _cursorIsHand = isHand;
        if (_visible && _isMouseInside && !_hwnd.IsNull)
        {
            ApplyCursor(isHand);
        }
    }

    private static void ApplyCursor(bool isHand)
    {
        nint cursor = isHand
            ? (s_handCursor != 0 ? s_handCursor : (s_handCursor = LoadCursorW(0, IdcHand)))
            : (s_arrowCursor != 0 ? s_arrowCursor : (s_arrowCursor = LoadCursorW(0, IdcArrow)));
        if (cursor != 0)
        {
            _ = SetCursor(cursor);
        }
    }

    public void PresentBuffer(nint bgraPixels, int width, int height, int stride, RectI dirtyRect)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (bgraPixels == 0 || width <= 0 || height <= 0 || stride < width * 4)
        {
            return;
        }

        bool fullBufferRequired = EnsureDibSection(width, height) || !_hasPresented;
        RectI fullBounds = new(0, 0, width, height);

        RectI clampedRequested = dirtyRect.IsEmpty
            ? fullBounds
            : dirtyRect.Intersect(fullBounds);

        // Union previous + current dirty bounds so shrinking or moving leaves zero ghost pixels.
        RectI effectiveDirty = fullBufferRequired
            ? fullBounds
            : clampedRequested.Union(_previousDirtyRect).Intersect(fullBounds);

        if (effectiveDirty.IsEmpty)
        {
            return;
        }

        unsafe
        {
            byte* srcBase = (byte*)bgraPixels;
            byte* dstBase = (byte*)_dibBits;
            int bytesPerRow = effectiveDirty.Width * 4;
            int srcOffsetX = effectiveDirty.X * 4;

            for (int y = effectiveDirty.Y; y < effectiveDirty.Bottom; y++)
            {
                byte* srcRow = srcBase + (y * stride) + srcOffsetX;
                byte* dstRow = dstBase + (y * _dibStride) + srcOffsetX;
                Buffer.MemoryCopy(srcRow, dstRow, bytesPerRow, bytesPerRow);
            }

            Point ptDst = new(_windowBounds.X, _windowBounds.Y);
            SIZE psize = new() { cx = width, cy = height };
            Point ptSrc = new(0, 0);
            BLENDFUNCTION blend = new()
            {
                BlendOp = (byte)AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = (byte)AcSrcAlpha,
            };

            RECT rcDirty = new()
            {
                left = effectiveDirty.X,
                top = effectiveDirty.Y,
                right = effectiveDirty.Right,
                bottom = effectiveDirty.Bottom,
            };

            UPDATELAYEREDWINDOWINFO info = new()
            {
                cbSize = (uint)sizeof(UPDATELAYEREDWINDOWINFO),
                hdcDst = HDC.Null,
                pptDst = &ptDst,
                psize = &psize,
                hdcSrc = _memDc,
                pptSrc = &ptSrc,
                crKey = default,
                pblend = &blend,
                dwFlags = UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA,
                prcDirty = fullBufferRequired ? null : &rcDirty,
            };

            _ = PInvoke.UpdateLayeredWindowIndirect(_hwnd, &info);
        }

        _previousDirtyRect = clampedRequested;
        LastPresentedDirtyRect = effectiveDirty;
        _hasPresented = true;
    }

    public void SetVisibility(bool visible, bool allowFocus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _visible = visible;
        UpdateNoActivateStyle(allowFocus);

        _ = PInvoke.ShowWindow(
            _hwnd,
            visible ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);

        if (visible)
        {
            _ = PInvoke.SetWindowPos(
                _hwnd,
                TargetZOrder,
                _windowBounds.X,
                _windowBounds.Y,
                Math.Max(1, _windowBounds.Width),
                Math.Max(1, _windowBounds.Height),
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER
                | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        }
    }

    private void UpdateNoActivateStyle(bool allowFocus)
    {
        _allowFocus = allowFocus;

        int exStyle = PInvoke.GetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int target = allowFocus
            ? exStyle & ~(int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE
            : exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;

        if (target != exStyle)
        {
            _ = PInvoke.SetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, target);
        }
    }

    private bool EnsureDibSection(int width, int height)
    {
        unsafe
        {
            if (!_dibBitmap.IsNull && _dibWidth == width && _dibHeight == height)
            {
                return false;
            }

            ReleaseDibResources();

            HDC screenDc = PInvoke.GetDC(HWND.Null);
            try
            {
                _memDc = PInvoke.CreateCompatibleDC(screenDc);

                BITMAPINFO bmi = default;
                bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
                bmi.bmiHeader.biWidth = width;
                bmi.bmiHeader.biHeight = -height; // Top-down DIB matches SkiaSharp row order.
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = BiRgb;

                void* bits = null;
                _dibBitmap = PInvoke.CreateDIBSection(
                    screenDc,
                    &bmi,
                    DIB_USAGE.DIB_RGB_COLORS,
                    &bits,
                    HANDLE.Null,
                    0);

                if (_dibBitmap.IsNull || bits is null)
                {
                    ReleaseDibResources();
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to allocate layered DIB section.");
                }

                _previousBitmap = PInvoke.SelectObject(_memDc, new HGDIOBJ(_dibBitmap.Value));
                _dibBits = bits;
                _dibWidth = width;
                _dibHeight = height;
                _dibStride = width * 4;
                return true;
            }
            finally
            {
                _ = PInvoke.ReleaseDC(HWND.Null, screenDc);
            }
        }
    }

    private void ReleaseDibResources()
    {
        unsafe
        {
            if (!_memDc.IsNull && !_previousBitmap.IsNull)
            {
                _ = PInvoke.SelectObject(_memDc, _previousBitmap);
                _previousBitmap = HGDIOBJ.Null;
            }

            if (!_dibBitmap.IsNull)
            {
                _ = PInvoke.DeleteObject(new HGDIOBJ(_dibBitmap.Value));
                _dibBitmap = HBITMAP.Null;
            }

            if (!_memDc.IsNull)
            {
                _ = PInvoke.DeleteDC(_memDc);
                _memDc = HDC.Null;
            }

            _dibBits = null;
            _dibWidth = 0;
            _dibHeight = 0;
            _dibStride = 0;
        }
    }

    private void CreateNativeWindow()
    {
        unsafe
        {
            const WINDOW_EX_STYLE exStyle =
                WINDOW_EX_STYLE.WS_EX_LAYERED
                | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW
                | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                | WINDOW_EX_STYLE.WS_EX_TOPMOST;

            fixed (char* className = WindowClassName)
            {
                _hwnd = PInvoke.CreateWindowEx(
                    exStyle,
                    new PCWSTR(className),
                    new PCWSTR(className),
                    WINDOW_STYLE.WS_POPUP,
                    _monitor.MonitorBounds.X,
                    _monitor.MonitorBounds.Y,
                    Math.Max(1, _monitor.MonitorBounds.Width),
                    Math.Max(1, _thicknessPx),
                    HWND.Null,
                    HMENU.Null,
                    s_module,
                    null);
            }

            if (_hwnd.IsNull)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Runic native overlay window.");
            }

            PInvoke.DragAcceptFiles(_hwnd, true);
        }

        lock (s_classGate)
        {
            s_windows[ToNint(_hwnd)] = this;
        }
    }

    private static void EnsureClassRegistered()
    {
        lock (s_classGate)
        {
            if (s_classRefCount > 0)
            {
                s_classRefCount++;
                return;
            }

            unsafe
            {
                s_module = PInvoke.GetModuleHandle((PCWSTR)null);

                fixed (char* className = WindowClassName)
                {
                    WNDCLASSEXW wc = new()
                    {
                        cbSize = (uint)sizeof(WNDCLASSEXW),
                        lpfnWndProc = &WndProc,
                        hInstance = s_module,
                        lpszClassName = new PCWSTR(className),
                    };

                    ushort atom = PInvoke.RegisterClassEx(&wc);
                    if (atom == 0)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ErrorClassAlreadyExists)
                        {
                            throw new Win32Exception(error, "Failed to register Runic overlay window class.");
                        }
                    }
                }
            }

            s_classRefCount = 1;
        }
    }

    private static void ReleaseClassRegistration()
    {
        lock (s_classGate)
        {
            if (s_classRefCount <= 0)
            {
                return;
            }

            s_classRefCount--;
            if (s_classRefCount == 0)
            {
                unsafe
                {
                    fixed (char* className = WindowClassName)
                    {
                        _ = PInvoke.UnregisterClass(new PCWSTR(className), s_module);
                    }
                }
            }
        }
    }

    private bool IsInsideInteractiveRegion(int localX, int localY)
    {
        lock (_hitGate)
        {
            RectI[] regions = _interactiveRegions;
            for (int i = 0; i < regions.Length; i++)
            {
                if (regions[i].Contains(localX, localY))
                {
                    return true;
                }
            }
        }

        return false;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            LayeredOverlayWindow? self;
            lock (s_classGate)
            {
                _ = s_windows.TryGetValue(ToNint(hWnd), out self);
            }

            if (self is not null && !self._disposed)
            {
                switch (msg)
                {
                    case PInvoke.WM_NCHITTEST:
                    {
                        int screenX = GetXLParam(lParam);
                        int screenY = GetYLParam(lParam);
                        int localX = screenX - self._windowBounds.X;
                        int localY = screenY - self._windowBounds.Y;
                        return new LRESULT(self.IsInsideInteractiveRegion(localX, localY) ? HtClient : HtTransparent);
                    }

                    case WmSetCursor:
                    {
                        int hitTest = unchecked((short)(lParam.Value & 0xFFFF));
                        if (hitTest == HtClient)
                        {
                            ApplyCursor(self._cursorIsHand);
                            return new LRESULT(1);
                        }

                        break;
                    }

                    case PInvoke.WM_MOUSEACTIVATE:
                        return self._allowFocus
                            ? PInvoke.DefWindowProc(hWnd, msg, wParam, lParam)
                            : new LRESULT(MaNoActivate);

                    case PInvoke.WM_LBUTTONDOWN:
                        self.RaisePointer(PointerEventKind.Down, lParam, button: 0);
                        return new LRESULT(0);

                    case PInvoke.WM_LBUTTONUP:
                        self.RaisePointer(PointerEventKind.Up, lParam, button: 0);
                        return new LRESULT(0);

                    case PInvoke.WM_RBUTTONDOWN:
                        self.RaisePointer(PointerEventKind.Down, lParam, button: 1);
                        return new LRESULT(0);

                    case PInvoke.WM_RBUTTONUP:
                        self.RaisePointer(PointerEventKind.Up, lParam, button: 1);
                        return new LRESULT(0);

                    case PInvoke.WM_MOUSEMOVE:
                        if (!self._isMouseInside)
                        {
                            self._isMouseInside = true;
                            self.EnsureMouseLeaveTracking();
                            self.RaisePointer(PointerEventKind.Enter, lParam, button: -1);
                        }

                        self.RaisePointer(PointerEventKind.Move, lParam, button: -1);
                        return new LRESULT(0);

                    case WmMouseLeave:
                        if (self._isMouseInside)
                        {
                            self._isMouseInside = false;
                            self._cursorIsHand = false;
                            self.RaisePointer(PointerEventKind.Leave, default, button: -1);
                        }

                        return new LRESULT(0);

                    case WmMouseWheel:
                    {
                        if (self._visible)
                        {
                            int delta = unchecked((short)((wParam.Value >> 16) & 0xFFFF));
                            int localX = GetXLParam(lParam) - self._windowBounds.X;
                            int localY = GetYLParam(lParam) - self._windowBounds.Y;
                            self.PointerEvent?.Invoke(new PointerInput(PointerEventKind.Wheel, localX, localY, -1, delta, false, false, false));
                        }

                        return new LRESULT(0);
                    }

                    case PInvoke.WM_DISPLAYCHANGE:
                        self.SystemEvent?.Invoke(new OverlaySystemEvent(OverlaySystemEventKind.DisplayChanged, ToNint(hWnd)));
                        break;

                    case PInvoke.WM_DPICHANGED:
                        self.SystemEvent?.Invoke(new OverlaySystemEvent(OverlaySystemEventKind.DpiChanged, ToNint(hWnd)));
                        return new LRESULT(0);

                    case PInvoke.WM_SETTINGCHANGE:
                        if ((uint)wParam.Value == SpiSetWorkArea)
                        {
                            self.SystemEvent?.Invoke(new OverlaySystemEvent(OverlaySystemEventKind.WorkAreaChanged, ToNint(hWnd)));
                        }

                        break;

                    case WmDropFiles:
                        self.HandleDropFiles(wParam);
                        return new LRESULT(0);

                    case PInvoke.WM_ENDSESSION:
                        self._appBarController.UnregisterAllSafe();
                        break;

                    case WmWindowPosChanging:
                    {
                        if (self._alwaysOnTop && self._visible)
                        {
                            unsafe
                            {
                                NativeWindowPos* wp = (NativeWindowPos*)lParam.Value;
                                if (wp is not null && (wp->Flags & SwpHideWindow) == 0)
                                {
                                    wp->HwndInsertAfter = HwndTopmost.Value;
                                    wp->Flags &= ~SwpNoZOrder;
                                }
                            }
                        }

                        break;
                    }

                    case PInvoke.WM_DESTROY:
                        self._appBarController.Unregister(ToNint(hWnd));
                        break;

                    case PInvoke.WM_CLOSE:
                        return new LRESULT(0);
                }

                uint appBarMsg = AppBarController.AppBarCallbackMessage;
                if (appBarMsg != 0 && msg == appBarMsg)
                {
                    if ((uint)wParam.Value == AppBarController.AbnPosChanged && self._anchorMode == BarAnchorMode.DockedAppBar)
                    {
                        RectI? updated = self._appBarController.HandlePositionChanged(ToNint(self._hwnd), self._monitor);
                        if (updated.HasValue && updated.Value != self._windowBounds)
                        {
                            self.SetWindowBounds(updated.Value);
                            self.SystemEvent?.Invoke(new OverlaySystemEvent(OverlaySystemEventKind.WorkAreaChanged, ToNint(hWnd)));
                        }
                    }

                    return new LRESULT(0);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("LayeredOverlayWindow.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void EnsureMouseLeaveTracking()
    {
        unsafe
        {
            TRACKMOUSEEVENT tme = new()
            {
                cbSize = (uint)sizeof(TRACKMOUSEEVENT),
                dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
                hwndTrack = _hwnd,
                dwHoverTime = 0,
            };

            _ = PInvoke.TrackMouseEvent(&tme);
        }
    }

    private void RaisePointer(PointerEventKind kind, LPARAM lParam, int button)
    {
        if (!_visible)
        {
            return;
        }

        int x = GetXLParam(lParam);
        int y = GetYLParam(lParam);
        PointerEvent?.Invoke(new PointerInput(kind, x, y, button, 0f, false, false, false));
    }

    private unsafe void HandleDropFiles(WPARAM wParam)
    {
        HDROP hDrop = new((void*)wParam.Value);
        try
        {
            uint count = PInvoke.DragQueryFile(hDrop, 0xFFFFFFFFu, default, 0);
            if (count == 0)
            {
                return;
            }

            List<string> paths = new((int)Math.Min(count, 64u));
            for (uint i = 0; i < count && paths.Count < 64; i++)
            {
                uint length = PInvoke.DragQueryFile(hDrop, i, default, 0);
                if (length == 0)
                {
                    continue;
                }

                char[] buffer = new char[length + 1];
                fixed (char* ptr = buffer)
                {
                    uint copied = PInvoke.DragQueryFile(hDrop, i, new PWSTR(ptr), (uint)buffer.Length);
                    if (copied > 0)
                    {
                        paths.Add(new string(ptr, 0, (int)copied));
                    }
                }
            }

            if (paths.Count > 0)
            {
                FilesDropped?.Invoke(paths);
            }
        }
        finally
        {
            PInvoke.DragFinish(hDrop);
        }
    }

    private static int GetXLParam(LPARAM lParam) => unchecked((short)(lParam.Value & 0xFFFF));
    private static int GetYLParam(LPARAM lParam) => unchecked((short)((lParam.Value >> 16) & 0xFFFF));

    private static unsafe nint ToNint(HWND handle) => (nint)handle.Value;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appBarController.Unregister(ToNint(_hwnd));

        if (!_hwnd.IsNull)
        {
            lock (s_classGate)
            {
                _ = s_windows.Remove(ToNint(_hwnd));
            }

            if (PInvoke.IsWindow(_hwnd))
            {
                _ = PInvoke.DestroyWindow(_hwnd);
            }

            _hwnd = HWND.Null;
        }

        ReleaseDibResources();
        ReleaseClassRegistration();
    }

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("user32.dll", EntryPoint = "SetCursor")]
    private static partial nint SetCursor(nint hCursor);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct NativeWindowPos
    {
        public void* Hwnd;
        public void* HwndInsertAfter;
        public int X;
        public int Y;
        public int Cx;
        public int Cy;
        public uint Flags;
    }
}
