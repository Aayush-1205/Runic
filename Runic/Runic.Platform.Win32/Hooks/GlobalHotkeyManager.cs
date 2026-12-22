using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Runic.Platform.Win32.Hooks;

/// <summary>
/// Manages multiple configurable global hotkeys on a single lightweight message-only HWND thread.
/// Uses LibraryImport directly for RegisterHotKey/UnregisterHotKey to keep NativeMethods.txt minimal.
/// </summary>
public sealed partial class GlobalHotkeyManager : IDisposable
{
    private const string WindowClassName = "Runic.GlobalHotkeyWindow";
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint WmAppSync = 0x8000 + 51;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private static readonly HWND HwndMessage = new((nint)(-3));
    private static GlobalHotkeyManager? s_instance;

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _threadStarted = new(false);

    private Dictionary<string, string> _desiredBindings = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, string> _activeIds = [];
    private Dictionary<string, string> _conflicts = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _thread;
    private uint _threadId;
    private HWND _hwnd;
    private bool _started;
    private bool _disposed;

    public event Action<string>? HotkeyPressed;
    public event Action<IReadOnlyDictionary<string, string>>? ConflictsChanged;

    public IReadOnlyDictionary<string, string> CurrentConflicts
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, string>(_conflicts, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            s_instance = this;
        }

        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "Runic.GlobalHotkeyThread",
        };
        _thread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    public void ConfigureBindings(IReadOnlyDictionary<string, string> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        if (_disposed)
        {
            return;
        }

        HWND hwndCopy;
        lock (_gate)
        {
            _desiredBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kvp in bindings)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    _desiredBindings[kvp.Key.Trim()] = kvp.Value.Trim();
                }
            }

            hwndCopy = _hwnd;
        }

        if (!hwndCopy.IsNull)
        {
            _ = PInvoke.PostMessage(hwndCopy, WmAppSync, default, default);
        }
    }

    public static bool TryParseHotkey(string gesture, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        string[] parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].ToUpperInvariant();
            switch (token)
            {
                case "CTRL" or "CONTROL":
                    modifiers |= ModControl;
                    break;
                case "ALT":
                    modifiers |= ModAlt;
                    break;
                case "SHIFT":
                    modifiers |= ModShift;
                    break;
                case "WIN" or "META":
                    modifiers |= ModWin;
                    break;
                case "SPACE":
                    virtualKey = 0x20;
                    break;
                case "TAB":
                    virtualKey = 0x09;
                    break;
                case "ENTER" or "RETURN":
                    virtualKey = 0x0D;
                    break;
                case "ESC" or "ESCAPE":
                    virtualKey = 0x1B;
                    break;
                case "UP":
                    virtualKey = 0x26;
                    break;
                case "DOWN":
                    virtualKey = 0x28;
                    break;
                case "LEFT":
                    virtualKey = 0x25;
                    break;
                case "RIGHT":
                    virtualKey = 0x27;
                    break;
                default:
                    if (token.Length == 1 && char.IsAsciiLetterOrDigit(token[0]))
                    {
                        virtualKey = token[0];
                    }
                    else if (token.Length is >= 2 and <= 3 && token[0] == 'F'
                        && int.TryParse(token.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fNum)
                        && fNum is >= 1 and <= 24)
                    {
                        virtualKey = (uint)(0x70 + fNum - 1);
                    }
                    break;
            }
        }

        return virtualKey != 0;
    }

    private void ThreadMain()
    {
        _threadId = PInvoke.GetCurrentThreadId();
        bool classRegistered = false;
        HMODULE module = PInvoke.GetModuleHandle((PCWSTR)null);

        try
        {
            unsafe
            {
                fixed (char* className = WindowClassName)
                {
                    WNDCLASSEXW wc = new()
                    {
                        cbSize = (uint)sizeof(WNDCLASSEXW),
                        lpfnWndProc = &WndProc,
                        hInstance = module,
                        lpszClassName = new PCWSTR(className),
                    };

                    if (PInvoke.RegisterClassEx(&wc) != 0)
                    {
                        classRegistered = true;
                        _hwnd = PInvoke.CreateWindowEx(
                            0,
                            new PCWSTR(className),
                            new PCWSTR(className),
                            0, 0, 0, 0, 0,
                            HwndMessage,
                            HMENU.Null,
                            module,
                            null);
                    }
                }
            }

            if (!_hwnd.IsNull)
            {
                SyncRegistrations();
            }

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
            UnregisterAll();
            if (!_hwnd.IsNull)
            {
                if (PInvoke.IsWindow(_hwnd))
                {
                    _ = PInvoke.DestroyWindow(_hwnd);
                }

                _hwnd = HWND.Null;
            }

            if (classRegistered)
            {
                unsafe
                {
                    fixed (char* className = WindowClassName)
                    {
                        _ = PInvoke.UnregisterClass(new PCWSTR(className), module);
                    }
                }
            }

            _threadStarted.Set();
        }
    }

    private unsafe void SyncRegistrations()
    {
        UnregisterAll();
        if (_hwnd.IsNull)
        {
            return;
        }

        Dictionary<string, string> copy;
        lock (_gate)
        {
            copy = new Dictionary<string, string>(_desiredBindings, StringComparer.OrdinalIgnoreCase);
        }

        Dictionary<int, string> registered = [];
        Dictionary<string, string> conflicts = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> seenChords = new(StringComparer.OrdinalIgnoreCase);

        int nextId = 0x6001;
        foreach (KeyValuePair<string, string> kvp in copy)
        {
            string moduleId = kvp.Key;
            string gesture = kvp.Value;

            if (!TryParseHotkey(gesture, out uint mods, out uint vk))
            {
                conflicts[moduleId] = $"Invalid shortcut '{gesture}'";
                continue;
            }

            string chordKey = string.Create(CultureInfo.InvariantCulture, $"{mods}:{vk}");
            if (seenChords.TryGetValue(chordKey, out string? existingOwner))
            {
                conflicts[moduleId] = $"Conflicts with {existingOwner}";
                continue;
            }

            seenChords[chordKey] = moduleId;
            bool ok = NativeMethods.RegisterHotKey((nint)_hwnd.Value, nextId, mods | ModNoRepeat, vk);
            if (ok)
            {
                registered[nextId] = moduleId;
                nextId++;
            }
            else
            {
                conflicts[moduleId] = $"In use by Windows or another app ({gesture})";
            }
        }

        lock (_gate)
        {
            _activeIds = registered;
            _conflicts = conflicts;
        }

        ConflictsChanged?.Invoke(new Dictionary<string, string>(conflicts, StringComparer.OrdinalIgnoreCase));
    }

    private unsafe void UnregisterAll()
    {
        Dictionary<int, string> snapshot;
        lock (_gate)
        {
            snapshot = _activeIds;
            _activeIds = [];
        }

        if (_hwnd.IsNull)
        {
            return;
        }

        foreach (int id in snapshot.Keys)
        {
            _ = NativeMethods.UnregisterHotKey((nint)_hwnd.Value, id);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            GlobalHotkeyManager? self = s_instance;
            if (self is not null && !self._disposed)
            {
                if (msg == WmHotkey)
                {
                    int id = (int)wParam.Value;
                    string? moduleId;
                    lock (self._gate)
                    {
                        _ = self._activeIds.TryGetValue(id, out moduleId);
                    }

                    if (!string.IsNullOrEmpty(moduleId))
                    {
                        self.HotkeyPressed?.Invoke(moduleId);
                    }

                    return new LRESULT(0);
                }

                if (msg == WmAppSync)
                {
                    self.SyncRegistrations();
                    return new LRESULT(0);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("GlobalHotkeyManager.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        uint threadId;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            threadId = _threadId;
        }

        if (threadId != 0)
        {
            _ = PInvoke.PostThreadMessage(threadId, WmQuit, default, default);
        }

        if (_thread is not null && _thread.IsAlive)
        {
            _ = _thread.Join(TimeSpan.FromSeconds(1));
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }

        _threadStarted.Dispose();
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool UnregisterHotKey(nint hWnd, int id);
    }
}
