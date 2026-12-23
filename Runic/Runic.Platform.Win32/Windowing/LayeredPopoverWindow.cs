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
using Runic.Platform.Win32.Diagnostics;

namespace Runic.Platform.Win32.Windowing;

/// <summary>
/// Dedicated native Win32 layered popover HWND (zero WPF Window backing) supporting:
/// - WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST (WS_EX_NOACTIVATE by default)
/// - UpdateLayeredWindowIndirect with prcDirty unioned on shrink/move
/// - Temporary WH_MOUSE_LL outside-click hook installed STRICTLY while open
/// - Esc dismissal and controlled RequestTemporaryFocus(bool) restoring prior foreground HWND
/// </summary>
public sealed partial class LayeredPopoverWindow : IOverlaySurface
{
    private const string WindowClassName = "Runic.PopoverWindow";
    private const uint AcSrcOver = 0x00;
    private const uint AcSrcAlpha = 0x01;
    private const uint BiRgb = 0;
    private const int WhMouseLl = 14;
    private const uint WmSetCursor = 0x0020;
    private const uint WmKillFocus = 0x0008;
    private const uint WmCancelMode = 0x001F;
    private const uint WmKeyDown = 0x0100;
    private const uint WmChar = 0x0102;
    private const uint WmNcLButtonDown = 0x00A1;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmCaptureChanged = 0x0215;
    private const uint WmMouseLeave = 0x02A3;
    private const uint WmDropFiles = 0x0233;
    private const uint VkEscape = 0x1B;
    private const nint HtTransparent = -1;
    private const nint HtClient = 1;
    private const nint MaNoActivate = 3;
    private const nint IdcArrow = 32512;
    private const nint IdcHand = 32649;

    private static readonly HWND HwndTopmost = new((nint)(-1));
    private static readonly Lock s_classGate = new();
    private static readonly Dictionary<nint, LayeredPopoverWindow> s_windows = [];
    private static LayeredPopoverWindow? s_hookOwner;
    private static int s_classRefCount;
    private static HMODULE s_module;
    private static nint s_arrowCursor;
    private static nint s_handCursor;

    private readonly Lock _hitGate = new();

    private HWND _hwnd;
    private HWND _previousForeground;
    private HHOOK _mouseHook;
    private HDC _memDc;
    private HBITMAP _dibBitmap;
    private HGDIOBJ _previousBitmap;
    private unsafe void* _dibBits;
    private int _dibWidth;
    private int _dibHeight;
    private int _dibStride;

    private MonitorSnapshot _monitor;
    private RectI _windowBounds = RectI.Empty;
    private RectI _anchorScreenRect = RectI.Empty;
    private RectI _previousDirtyRect = RectI.Empty;
    private RectI[] _interactiveRegions = [];
    private bool _hasPresented;
    private bool _hasTemporaryFocus;
    private bool _visible;
    private bool _isMouseInside;
    private volatile bool _cursorIsHand;
    private bool _hasMouseCapture;
    private bool _disposed;

    public nint Handle => ToNint(_hwnd);
    public MonitorSnapshot Monitor => _monitor;
    public RectI WindowBounds => _windowBounds;
    public bool HasTemporaryFocus => _hasTemporaryFocus;

    public event Action<OverlaySystemEvent>? SystemEvent;
    public event Action<PointerInput>? PointerEvent;
    public event Action? CaptureLost;
    public event Action? OutsideClicked;
    public event Action? EscapePressed;
    public event Action<char>? TextInput;
    public event Func<int, bool>? KeyDown;
    public event Action<IReadOnlyList<string>>? FilesDropped;

    public LayeredPopoverWindow(MonitorSnapshot monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        _monitor = monitor;

        EnsureClassRegistered();
        CreateNativeWindow();
    }

    public void ConfigureMode(BarAnchorMode mode, int thicknessPx)
    {
        // Popovers always float above work area and never reserve AppBar space.
        _ = mode;
        _ = thicknessPx;
    }

    public void UpdateMonitor(MonitorSnapshot monitor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(monitor);
        _monitor = monitor;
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
            | SET_WINDOW_POS_FLAGS.SWP_NOREDRAW;

        _ = PInvoke.SetWindowPos(
            _hwnd,
            HwndTopmost,
            physicalBounds.X,
            physicalBounds.Y,
            Math.Max(1, physicalBounds.Width),
            Math.Max(1, physicalBounds.Height),
            flags);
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

    public static unsafe RectI GetMonitorWorkAreaForPoint(int screenX, int screenY)
    {
        Point pt = new(screenX, screenY);
        HMONITOR hMonitor = PInvoke.MonitorFromPoint(pt, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMonitor.IsNull)
        {
            return RectI.Empty;
        }

        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&info))
        {
            return RectI.Empty;
        }

        RECT rcWork = info.monitorInfo.rcWork;
        return new RectI(rcWork.left, rcWork.top, Math.Max(0, rcWork.right - rcWork.left), Math.Max(0, rcWork.bottom - rcWork.top));
    }

    public static unsafe bool TryGetMonitorBoundsForWindow(nint hwnd, out RectI workArea, out RectI monitorBounds)
    {
        workArea = RectI.Empty;
        monitorBounds = RectI.Empty;
        if (hwnd == 0)
        {
            return false;
        }

        HMONITOR hMonitor = PInvoke.MonitorFromWindow(new HWND((void*)hwnd), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMonitor.IsNull)
        {
            return false;
        }

        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&info))
        {
            return false;
        }

        RECT rcWork = info.monitorInfo.rcWork;
        RECT rcMonitor = info.monitorInfo.rcMonitor;
        workArea = new RectI(rcWork.left, rcWork.top, Math.Max(0, rcWork.right - rcWork.left), Math.Max(0, rcWork.bottom - rcWork.top));
        monitorBounds = new RectI(rcMonitor.left, rcMonitor.top, Math.Max(0, rcMonitor.right - rcMonitor.left), Math.Max(0, rcMonitor.bottom - rcMonitor.top));
        return true;
    }

    private void ReleaseMouseCaptureSafe()
    {
        if (_hasMouseCapture)
        {
            _hasMouseCapture = false;
            _ = ReleaseCapture();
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
        RectI clampedRequested = dirtyRect.IsEmpty ? fullBounds : dirtyRect.Intersect(fullBounds);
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
        _hasPresented = true;
    }

    public void SetVisibility(bool visible, bool allowFocus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _visible = visible;
        if (!visible)
        {
            _isMouseInside = false;
            _cursorIsHand = false;
            ReleaseMouseCaptureSafe();
            SetOutsideClickHook(enabled: false, RectI.Empty);
            if (_hasTemporaryFocus)
            {
                SetTemporaryFocus(enable: false);
            }

            _ = PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            return;
        }

        _ = PInvoke.ShowWindow(_hwnd, allowFocus ? SHOW_WINDOW_CMD.SW_SHOW : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        _ = PInvoke.SetWindowPos(
            _hwnd,
            HwndTopmost,
            _windowBounds.X,
            _windowBounds.Y,
            Math.Max(1, _windowBounds.Width),
            Math.Max(1, _windowBounds.Height),
            (allowFocus ? 0 : SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE)
            | SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);

        if (allowFocus)
        {
            SetTemporaryFocus(enable: true);
        }
    }

    public void SetOutsideClickHook(bool enabled, RectI anchorScreenRectPx)
    {
        _anchorScreenRect = anchorScreenRectPx;

        if (!enabled || _disposed)
        {
            UnhookOutsideClick();
            return;
        }

        if (!_mouseHook.IsNull)
        {
            return;
        }

        unsafe
        {
            s_hookOwner = this;
            _mouseHook = PInvoke.SetWindowsHookEx(
                (WINDOWS_HOOK_ID)WhMouseLl,
                &MouseHookProc,
                new HINSTANCE(s_module.Value),
                0);

            if (_mouseHook.IsNull && ReferenceEquals(s_hookOwner, this))
            {
                s_hookOwner = null;
            }
        }
    }

    public void SetTemporaryFocus(bool enable)
    {
        if (_disposed || _hwnd.IsNull)
        {
            return;
        }

        if (enable)
        {
            if (!_hasTemporaryFocus)
            {
                HWND fg = PInvoke.GetForegroundWindow();
                if (!fg.IsNull && fg != _hwnd)
                {
                    _previousForeground = fg;
                }

                _hasTemporaryFocus = true;
                UpdateNoActivateStyle(allowFocus: true);
            }

            _ = PInvoke.SetForegroundWindow(_hwnd);
            _ = PInvoke.SetFocus(_hwnd);
        }
        else if (_hasTemporaryFocus)
        {
            _hasTemporaryFocus = false;
            UpdateNoActivateStyle(allowFocus: false);

            HWND restore = _previousForeground;
            _previousForeground = HWND.Null;
            if (!restore.IsNull && PInvoke.IsWindow(restore))
            {
                _ = PInvoke.SetForegroundWindow(restore);
            }
        }
    }

    private void UnhookOutsideClick()
    {
        if (!_mouseHook.IsNull)
        {
            _ = PInvoke.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = default;
        }

        if (ReferenceEquals(s_hookOwner, this))
        {
            s_hookOwner = null;
        }
    }

    private void UpdateNoActivateStyle(bool allowFocus)
    {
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
                bmi.bmiHeader.biHeight = -height;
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
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to allocate popover DIB section.");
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
                    _monitor.WorkAreaBounds.X,
                    _monitor.WorkAreaBounds.Y,
                    1,
                    1,
                    HWND.Null,
                    HMENU.Null,
                    s_module,
                    null);
            }

            if (_hwnd.IsNull)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Runic native popover window.");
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
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to register Runic popover window class.");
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
    private static LRESULT MouseHookProc(int nCode, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                LayeredPopoverWindow? owner = s_hookOwner;
                if (owner is not null && owner._visible && !owner._disposed)
                {
                    uint msg = (uint)wParam.Value;
                    if (msg is PInvoke.WM_LBUTTONDOWN or PInvoke.WM_RBUTTONDOWN or WmMButtonDown or WmNcLButtonDown)
                    {
                        unsafe
                        {
                            MSLLHOOKSTRUCT* hookData = (MSLLHOOKSTRUCT*)lParam.Value;
                            if (hookData is not null)
                            {
                                int sx = hookData->pt.X;
                                int sy = hookData->pt.Y;
                                bool insidePopover = owner._windowBounds.Contains(sx, sy);
                                bool insideAnchor = !owner._anchorScreenRect.IsEmpty && owner._anchorScreenRect.Contains(sx, sy);
                                if (!insidePopover && !insideAnchor)
                                {
                                    owner.OutsideClicked?.Invoke();
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("LayeredPopoverWindow.MouseHookProc", "Unhandled exception in WH_MOUSE_LL callback.", ex);
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            LayeredPopoverWindow? self;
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
                        int localX = GetXLParam(lParam) - self._windowBounds.X;
                        int localY = GetYLParam(lParam) - self._windowBounds.Y;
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
                        return self._hasTemporaryFocus
                            ? PInvoke.DefWindowProc(hWnd, msg, wParam, lParam)
                            : new LRESULT(MaNoActivate);

                    case WmKeyDown:
                    {
                        int vk = (int)(uint)wParam.Value;
                        if (self.KeyDown?.Invoke(vk) == true)
                        {
                            return new LRESULT(0);
                        }

                        if ((uint)vk == VkEscape)
                        {
                            self.EscapePressed?.Invoke();
                            return new LRESULT(0);
                        }

                        break;
                    }

                    case WmChar:
                        self.TextInput?.Invoke((char)(uint)wParam.Value);
                        return new LRESULT(0);

                    case PInvoke.WM_LBUTTONDOWN:
                        if (!self._hasMouseCapture)
                        {
                            _ = SetCapture(ToNint(hWnd));
                            self._hasMouseCapture = true;
                        }

                        self.RaisePointer(PointerEventKind.Down, lParam, button: 0);
                        return new LRESULT(0);

                    case PInvoke.WM_LBUTTONUP:
                        self.ReleaseMouseCaptureSafe();
                        self.RaisePointer(PointerEventKind.Up, lParam, button: 0);
                        return new LRESULT(0);

                    case WmCaptureChanged:
                        self._hasMouseCapture = false;
                        self.CaptureLost?.Invoke();
                        return new LRESULT(0);

                    case WmKillFocus:
                    case WmCancelMode:
                        self.ReleaseMouseCaptureSafe();
                        self.CaptureLost?.Invoke();
                        break;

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

                    case WmDropFiles:
                        self.HandleDropFiles(wParam);
                        return new LRESULT(0);

                    case PInvoke.WM_DISPLAYCHANGE:
                        self.SystemEvent?.Invoke(new OverlaySystemEvent(OverlaySystemEventKind.DisplayChanged, ToNint(hWnd)));
                        break;

                    case PInvoke.WM_CLOSE:
                        self.EscapePressed?.Invoke();
                        return new LRESULT(0);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("LayeredPopoverWindow.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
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

        PointerEvent?.Invoke(new PointerInput(kind, GetXLParam(lParam), GetYLParam(lParam), button, 0f, false, false, false));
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
        ReleaseMouseCaptureSafe();
        UnhookOutsideClick();

        if (_hasTemporaryFocus)
        {
            SetTemporaryFocus(enable: false);
        }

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

    [LibraryImport("user32.dll", EntryPoint = "SetCapture")]
    private static partial nint SetCapture(nint hWnd);

    [LibraryImport("user32.dll", EntryPoint = "ReleaseCapture")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();
}
