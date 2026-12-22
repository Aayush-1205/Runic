using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven Win32 active window tracker running on a dedicated non-UI message-loop thread.
/// Listens strictly to EVENT_SYSTEM_FOREGROUND and EVENT_OBJECT_NAMECHANGE (filtered to the
/// current foreground HWND) with zero polling. Collapses cleanly on desktop, shell, or Runic focus.
/// </summary>
public sealed class Win32ActiveWindowService : IActiveWindowService
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectNameChange = 0x800C;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const int ObjIdWindow = 0;
    private const uint WmQuit = 0x0012;

    private static readonly uint s_ownProcessId = (uint)Environment.ProcessId;
    private static Win32ActiveWindowService? s_instance;

    private readonly Lock _stateGate = new();
    private readonly Dictionary<uint, string> _processNameCache = [];
    private readonly ManualResetEventSlim _threadStarted = new(false);

    private ActiveWindowSnapshot _current = ActiveWindowSnapshot.Empty;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private HWND _currentForeground;
    private bool _started;
    private bool _disposed;

    public event EventHandler<ActiveWindowSnapshot>? Changed;

    public ActiveWindowSnapshot Current
    {
        get
        {
            lock (_stateGate)
            {
                return _current;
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
            Name = "Runic.ActiveWindowHookThread",
        };
        _hookThread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    private void HookThreadMain()
    {
        _hookThreadId = PInvoke.GetCurrentThreadId();
        HWINEVENTHOOK fgHook = default;
        HWINEVENTHOOK nameHook = default;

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

                nameHook = PInvoke.SetWinEventHook(
                    EventObjectNameChange,
                    EventObjectNameChange,
                    HMODULE.Null,
                    &WinEventCallback,
                    0,
                    0,
                    flags);
            }

            _currentForeground = PInvoke.GetForegroundWindow();
            EvaluateAndPublish(_currentForeground);
            _threadStarted.Set();

            unsafe
            {
                MSG msg = default;
                while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0).Value > 0)
                {
                    _ = PInvoke.TranslateMessage(&msg);
                    _ = PInvoke.DispatchMessage(&msg);
                }
            }
        }
        finally
        {
            if (!fgHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(fgHook);
            }

            if (!nameHook.IsNull)
            {
                _ = PInvoke.UnhookWinEvent(nameHook);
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
            Win32ActiveWindowService? self = s_instance;
            if (self is null || self._disposed)
            {
                return;
            }

            if (eventType == EventSystemForeground)
            {
                self._currentForeground = hwnd;
                self.EvaluateAndPublish(hwnd);
                return;
            }

            if (eventType == EventObjectNameChange
                && idObject == ObjIdWindow
                && idChild == 0
                && !hwnd.IsNull
                && hwnd == self._currentForeground)
            {
                self.EvaluateAndPublish(hwnd);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("Win32ActiveWindowService.WinEventCallback", $"Unhandled exception (eventType=0x{eventType:X4}).", ex);
        }
    }

    private void EvaluateAndPublish(HWND hwnd)
    {
        ActiveWindowSnapshot next = CaptureSnapshot(hwnd);

        bool changed;
        lock (_stateGate)
        {
            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private unsafe ActiveWindowSnapshot CaptureSnapshot(HWND hwnd)
    {
        if (hwnd.IsNull || !PInvoke.IsWindow(hwnd) || !PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd))
        {
            return ActiveWindowSnapshot.Empty;
        }

        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0 || pid == s_ownProcessId)
        {
            return ActiveWindowSnapshot.Empty;
        }

        string className = ReadClassName(hwnd);
        if (IsShellOrDesktopClass(className))
        {
            return ActiveWindowSnapshot.Empty;
        }

        int cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded
            && cloaked != 0)
        {
            return ActiveWindowSnapshot.Empty;
        }

        string title = ReadWindowTitle(hwnd);
        string appName = ResolveAppName(pid, className);

        if (string.IsNullOrWhiteSpace(appName) && string.IsNullOrWhiteSpace(title))
        {
            return ActiveWindowSnapshot.Empty;
        }

        return new ActiveWindowSnapshot(
            HasWindow: true,
            WindowHandle: (nint)hwnd.Value,
            AppName: appName,
            Title: title,
            IsDesktopOrShell: false);
    }

    private string ResolveAppName(uint pid, string fallbackClassName)
    {
        lock (_stateGate)
        {
            if (_processNameCache.TryGetValue(pid, out string? cached))
            {
                return cached;
            }
        }

        string resolved = fallbackClassName;
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            string procName = process.ProcessName;
            if (!string.IsNullOrWhiteSpace(procName))
            {
                resolved = procName;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Process may have exited or denied access; keep fallback class name.
        }

        lock (_stateGate)
        {
            if (_processNameCache.Count > 128)
            {
                _processNameCache.Clear();
            }

            _processNameCache[pid] = resolved;
        }

        return resolved;
    }

    private static unsafe string ReadWindowTitle(HWND hwnd)
    {
        int length = PInvoke.GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        int cap = Math.Min(length + 1, 512);
        char[] buffer = new char[cap];
        fixed (char* ptr = buffer)
        {
            int read = PInvoke.GetWindowText(hwnd, new PWSTR(ptr), cap);
            return read > 0 ? new string(ptr, 0, read).Trim() : string.Empty;
        }
    }

    private static unsafe string ReadClassName(HWND hwnd)
    {
        char* buffer = stackalloc char[128];
        int length = PInvoke.GetClassName(hwnd, new PWSTR(buffer), 128);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    private static bool IsShellOrDesktopClass(string className) =>
        string.Equals(className, "Shell_TrayWnd", StringComparison.Ordinal)
        || string.Equals(className, "Shell_SecondaryTrayWnd", StringComparison.Ordinal)
        || string.Equals(className, "Progman", StringComparison.Ordinal)
        || string.Equals(className, "WorkerW", StringComparison.Ordinal);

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

        lock (_stateGate)
        {
            _processNameCache.Clear();
        }

        _threadStarted.Dispose();
    }
}
