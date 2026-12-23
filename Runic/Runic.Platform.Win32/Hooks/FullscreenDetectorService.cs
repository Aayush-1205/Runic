using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;
using Runic.Platform.Win32.Diagnostics;

namespace Runic.Platform.Win32.Hooks;

/// <summary>
/// Dedicated non-UI Win32 message-loop thread running SetWinEventHook to detect
/// fullscreen games and videos accurately with zero blocking calls inside hook callbacks
/// and a 120 ms stability debounce via a native thread timer.
/// </summary>
public sealed class FullscreenDetectorService : IFullscreenDetector
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const int ObjIdWindow = 0;

    private const uint WmQuit = 0x0012;
    private const uint WmTimer = 0x0113;
    private const uint DebounceMs = 120;
    private const int BoundsTolerancePx = 2;

    private const uint WsCaption = 0x00C00000;
    private const uint WsThickFrame = 0x00040000;

    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int QunsPresentationMode = 4;

    private static readonly uint s_ownProcessId = (uint)Environment.ProcessId;
    private static FullscreenDetectorService? s_instance;

    private readonly Lock _stateGate = new();
    private readonly ManualResetEventSlim _threadStarted = new(false);

    private FullscreenState _currentState = new(false, 0, 0, "Initial");
    private Thread? _hookThread;
    private uint _hookThreadId;
    private nuint _debounceTimerId;
    private HWND _currentForeground;
    private bool _pendingForegroundActivity;
    private bool _started;
    private bool _disposed;

    public event EventHandler<FullscreenState>? FullscreenChanged;
    public event Action? ForegroundActivityDetected;

    public FullscreenState CurrentState
    {
        get
        {
            lock (_stateGate)
            {
                return _currentState;
            }
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_started)
        {
            return;
        }

        _started = true;
        s_instance = this;

        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "Runic.WinEventHookThread",
        };
        _hookThread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    private void HookThreadMain()
    {
        _hookThreadId = PInvoke.GetCurrentThreadId();
        HWINEVENTHOOK fgHook = default;
        HWINEVENTHOOK moveSizeHook = default;
        HWINEVENTHOOK minEndHook = default;
        HWINEVENTHOOK locHook = default;

        try
        {
            unsafe
            {
                const uint flags = WinEventOutOfContext | WinEventSkipOwnProcess;
                fgHook = PInvoke.SetWinEventHook(
                    EventSystemForeground,
                    EventSystemForeground,
                    HMODULE.Null,
                    &WinEventCallback,
                    0,
                    0,
                    flags);

                moveSizeHook = PInvoke.SetWinEventHook(
                    EventSystemMoveSizeEnd,
                    EventSystemMoveSizeEnd,
                    HMODULE.Null,
                    &WinEventCallback,
                    0,
                    0,
                    flags);

                minEndHook = PInvoke.SetWinEventHook(
                    EventSystemMinimizeEnd,
                    EventSystemMinimizeEnd,
                    HMODULE.Null,
                    &WinEventCallback,
                    0,
                    0,
                    flags);

                locHook = PInvoke.SetWinEventHook(
                    EventObjectLocationChange,
                    EventObjectLocationChange,
                    HMODULE.Null,
                    &WinEventCallback,
                    0,
                    0,
                    flags);
            }

            _currentForeground = PInvoke.GetForegroundWindow();
            ScheduleDebounceEvaluation();
            _threadStarted.Set();

            unsafe
            {
                MSG msg = default;
                while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0).Value > 0)
                {
                    if (msg.message == WmTimer && msg.wParam.Value == _debounceTimerId)
                    {
                        KillDebounceTimer();
                        EvaluateAndPublish();
                        continue;
                    }

                    _ = PInvoke.TranslateMessage(&msg);
                    _ = PInvoke.DispatchMessage(&msg);
                }
            }
        }
        finally
        {
            KillDebounceTimer();

            if (!fgHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(fgHook);
            }

            if (!moveSizeHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(moveSizeHook);
            }

            if (!minEndHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(minEndHook);
            }

            if (!locHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(locHook);
            }

            _threadStarted.Set();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void WinEventCallback(
        HWINEVENTHOOK hWinEventHook,
        uint eventType,
        HWND hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        try
        {
            FullscreenDetectorService? self = s_instance;
            if (self is null || self._disposed)
            {
                return;
            }

            if (eventType == EventSystemForeground)
            {
                self._currentForeground = hwnd;
                self._pendingForegroundActivity = true;
                self.ScheduleDebounceEvaluation();
                return;
            }

            if (eventType is EventSystemMinimizeEnd or EventSystemMoveSizeEnd)
            {
                self._currentForeground = PInvoke.GetForegroundWindow();
                self._pendingForegroundActivity = true;
                self.ScheduleDebounceEvaluation();
                return;
            }

            if (eventType == EventObjectLocationChange
                && idObject == ObjIdWindow
                && idChild == 0
                && !hwnd.IsNull
                && hwnd == self._currentForeground)
            {
                self._pendingForegroundActivity = true;
                self.ScheduleDebounceEvaluation();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("FullscreenDetectorService.WinEventCallback", $"WinEvent callback failed (eventType=0x{eventType:X4}).", ex);
        }
    }

    private void ScheduleDebounceEvaluation()
    {
        unsafe
        {
            _debounceTimerId = PInvoke.SetTimer(HWND.Null, _debounceTimerId, DebounceMs, null);
        }
    }

    private void KillDebounceTimer()
    {
        if (_debounceTimerId != 0)
        {
            _ = PInvoke.KillTimer(HWND.Null, _debounceTimerId);
            _debounceTimerId = 0;
        }
    }

    private void EvaluateAndPublish()
    {
        FullscreenState previous;
        lock (_stateGate)
        {
            previous = _currentState;
        }

        FullscreenState next = EvaluateForegroundState(previous);
        bool notifyForeground = _pendingForegroundActivity;
        _pendingForegroundActivity = false;

        bool changed;
        lock (_stateGate)
        {
            changed = next != _currentState;
            _currentState = next;
        }

        if (changed)
        {
            FullscreenChanged?.Invoke(this, next);
        }

        if (notifyForeground && !next.IsFullscreen)
        {
            ForegroundActivityDetected?.Invoke();
        }
    }

    private static unsafe FullscreenState EvaluateForegroundState(FullscreenState previousState)
    {
        HWND hwnd = PInvoke.GetForegroundWindow();
        if (hwnd.IsNull || !PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd))
        {
            return new FullscreenState(false, 0, (nint)hwnd.Value, "NoVisibleForeground");
        }

        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == s_ownProcessId)
        {
            return new FullscreenState(false, 0, (nint)hwnd.Value, "OwnProcess");
        }

        if (IsTransientCaptureOverlay(hwnd, pid))
        {
            // Keep prior fullscreen state untouched so Win+Shift+S / Snipping Tool never flaps the bar
            // when triggered either on the desktop or over an active fullscreen game/video.
            return previousState;
        }

        if (IsShellOrDesktopWindow(hwnd, pid))
        {
            return new FullscreenState(false, 0, (nint)hwnd.Value, "ShellOrDesktop");
        }

        int cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded
            && cloaked != 0)
        {
            return new FullscreenState(false, 0, (nint)hwnd.Value, "Cloaked");
        }

        HMONITOR hMonitor = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMonitor.IsNull)
        {
            return new FullscreenState(false, 0, (nint)hwnd.Value, "NoMonitor");
        }

        MONITORINFOEXW monInfo = default;
        monInfo.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&monInfo))
        {
            return new FullscreenState(false, (nint)hMonitor.Value, (nint)hwnd.Value, "MonitorInfoUnavailable");
        }

        RECT winRect = default;
        if (!PInvoke.GetWindowRect(hwnd, &winRect))
        {
            return new FullscreenState(false, (nint)hMonitor.Value, (nint)hwnd.Value, "WindowRectUnavailable");
        }

        RECT rcMon = monInfo.monitorInfo.rcMonitor;
        bool coversMonitor =
            Math.Abs(winRect.left - rcMon.left) <= BoundsTolerancePx
            && Math.Abs(winRect.top - rcMon.top) <= BoundsTolerancePx
            && Math.Abs(winRect.right - rcMon.right) <= BoundsTolerancePx
            && Math.Abs(winRect.bottom - rcMon.bottom) <= BoundsTolerancePx;

        uint style = (uint)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        bool isZoomed = PInvoke.IsZoomed(hwnd);
        bool isFramedMaximized = isZoomed && ((style & (WsCaption | WsThickFrame)) != 0);

        int qunsValue = -1;
        QUERY_USER_NOTIFICATION_STATE quns = default;
        if (PInvoke.SHQueryUserNotificationState(&quns).Succeeded)
        {
            qunsValue = (int)quns;
        }

        if (qunsValue == QunsRunningD3dFullScreen)
        {
            return new FullscreenState(true, (nint)hMonitor.Value, (nint)hwnd.Value, "D3DFullscreen");
        }

        // Do not misclassify maximized borderless apps (Chrome, VS Code, Electron) on auto-hide taskbar setups as fullscreen.
        if (coversMonitor && !isZoomed && !isFramedMaximized)
        {
            string reason = qunsValue is QunsBusy or QunsPresentationMode
                ? "BorderlessFullscreenQuns"
                : "CoversMonitorBounds";
            return new FullscreenState(true, (nint)hMonitor.Value, (nint)hwnd.Value, reason);
        }

        return new FullscreenState(false, (nint)hMonitor.Value, (nint)hwnd.Value, isZoomed ? "MaximizedWindow" : "Normal");
    }

    private static unsafe bool IsTransientCaptureOverlay(HWND hwnd, uint pid)
    {
        if (IsTransientCaptureProcess(pid))
        {
            return true;
        }

        char* buffer = stackalloc char[128];
        int length = PInvoke.GetClassName(hwnd, new PWSTR(buffer), 128);
        if (length <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> className = new(buffer, length);
        return className.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Microsoft.ScreenSketch", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Microsoft-Windows-SnipperToolbar", StringComparison.OrdinalIgnoreCase);
    }

    private static unsafe bool IsShellOrDesktopWindow(HWND hwnd, uint pid)
    {
        if (IsTransientShellProcess(pid))
        {
            return true;
        }

        char* buffer = stackalloc char[128];
        int length = PInvoke.GetClassName(hwnd, new PWSTR(buffer), 128);
        if (length <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> className = new(buffer, length);
        return className.Equals("Shell_TrayWnd", StringComparison.Ordinal)
            || className.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal)
            || className.Equals("Progman", StringComparison.Ordinal)
            || className.Equals("WorkerW", StringComparison.Ordinal)
            || className.Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal)
            || className.Equals("XamlExplorerHostIslandWindow", StringComparison.Ordinal)
            || className.Equals("ForegroundStaging", StringComparison.Ordinal)
            || className.Equals("MultitaskingViewFrame", StringComparison.Ordinal)
            || className.Equals("NotifyIconOverflowWindow", StringComparison.Ordinal)
            || className.Equals("TaskListThumbnailWnd", StringComparison.Ordinal)
            || className.Equals("Shell_InputSwitchTopLevelWindow", StringComparison.Ordinal)
            || className.Equals("Windows.UI.Input.InputSite.WindowClass", StringComparison.Ordinal);
    }

    private static bool IsTransientCaptureProcess(uint pid)
    {
        if (pid == 0)
        {
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)pid);
            string name = process.ProcessName;
            return name.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
                || name.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase)
                || name.Equals("ScreenSketch", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static bool IsTransientShellProcess(uint pid)
    {
        if (pid == 0)
        {
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)pid);
            string name = process.ProcessName;
            return name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
                || name.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                || name.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hookThreadId != 0)
        {
            _ = PInvoke.PostThreadMessage(_hookThreadId, WmQuit, default, default);
        }

        if (_hookThread is not null && _hookThread.IsAlive)
        {
            _ = _hookThread.Join(TimeSpan.FromSeconds(1));
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }

        _threadStarted.Dispose();
    }
}
