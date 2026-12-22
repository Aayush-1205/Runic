using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Universal search service indexing Start Menu shortcuts, Runic quick actions, and recent
/// file-shelf/clipboard items, with a configurable global hotkey (default Alt+Space) on a
/// lightweight message-only HWND.
/// </summary>
public sealed partial class Win32SearchService : ISearchService
{
    private const string HotkeyWindowClassName = "Runic.SearchHotkeyWindow";
    private const int HotkeyId = 0x5253; // "RS"
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint WmAppRebind = 0x8000 + 44;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private static readonly HWND HwndMessage = new((nint)(-3));
    private static Win32SearchService? s_instance;

    private readonly Lock _gate = new();
    private readonly IFileShelfService _fileShelfService;
    private readonly IClipboardService _clipboardService;
    private readonly IPowerActionService _powerActionService;
    private readonly ICaptureController _captureController;
    private readonly Action _openCustomizer;
    private readonly ManualResetEventSlim _threadStarted = new(false);

    private readonly List<SearchResultItem> _startMenuApps = [];
    private Thread? _hotkeyThread;
    private uint _hotkeyThreadId;
    private HWND _hwnd;
    private bool _hotkeyRegistered;
    private uint _hotkeyMods = ModAlt | ModNoRepeat;
    private uint _hotkeyVk = 0x20; // VK_SPACE
    private string _hotkeyGesture = "Alt+Space";
    private bool _includeStartMenu = true;
    private bool _includeRecentItems = true;
    private bool _indexLoaded;
    private bool _started;
    private bool _disposed;

    public bool IncludeStartMenu
    {
        get
        {
            lock (_gate)
            {
                return _includeStartMenu;
            }
        }
        set
        {
            lock (_gate)
            {
                _includeStartMenu = value;
            }
        }
    }

    public bool IncludeRecentItems
    {
        get
        {
            lock (_gate)
            {
                return _includeRecentItems;
            }
        }
        set
        {
            lock (_gate)
            {
                _includeRecentItems = value;
            }
        }
    }

    public event Action? SearchHotkeyPressed;

    public Win32SearchService(
        IFileShelfService fileShelfService,
        IClipboardService clipboardService,
        IPowerActionService powerActionService,
        ICaptureController captureController,
        Action openCustomizer)
    {
        _fileShelfService = fileShelfService;
        _clipboardService = clipboardService;
        _powerActionService = powerActionService;
        _captureController = captureController;
        _openCustomizer = openCustomizer;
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

        _hotkeyThread = new Thread(HotkeyThreadMain)
        {
            IsBackground = true,
            Name = "Runic.SearchHotkeyThread",
        };
        _hotkeyThread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    public void ConfigureHotkey(string gesture)
    {
        string normalized = string.IsNullOrWhiteSpace(gesture) ? "Alt+Space" : gesture.Trim();
        if (!TryParseHotkey(normalized, out uint mods, out uint vk))
        {
            return;
        }

        HWND hwndCopy;
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_hotkeyGesture, normalized, StringComparison.OrdinalIgnoreCase)
                || _hotkeyMods != (mods | ModNoRepeat)
                || _hotkeyVk != vk;
            _hotkeyGesture = normalized;
            _hotkeyMods = mods | ModNoRepeat;
            _hotkeyVk = vk;
            hwndCopy = _hwnd;
        }

        if (changed && !hwndCopy.IsNull)
        {
            _ = PInvoke.PostMessage(hwndCopy, WmAppRebind, default, default);
        }
    }

    public void RefreshIndex()
    {
        List<SearchResultItem> apps = ScanStartMenuShortcuts();
        lock (_gate)
        {
            _startMenuApps.Clear();
            _startMenuApps.AddRange(apps);
            _indexLoaded = true;
        }
    }

    public List<SearchResultItem> Search(string query, int maxResults = 8)
    {
        bool includeMenu;
        bool includeRecent;
        bool needLoad;
        lock (_gate)
        {
            includeMenu = _includeStartMenu;
            includeRecent = _includeRecentItems;
            needLoad = includeMenu && !_indexLoaded;
        }

        if (needLoad)
        {
            RefreshIndex();
        }

        string q = (query ?? string.Empty).Trim();
        List<SearchResultItem> candidates = BuildQuickActions();

        if (includeMenu)
        {
            lock (_gate)
            {
                candidates.AddRange(_startMenuApps);
            }
        }

        if (includeRecent)
        {
            IReadOnlyList<FileShelfItem> shelf = _fileShelfService.Items;
            for (int i = 0; i < shelf.Count && i < 10; i++)
            {
                candidates.Add(new SearchResultItem(
                    $"shelf:{shelf[i].FullPath}",
                    shelf[i].FileName,
                    "File Shelf",
                    SearchResultKind.RecentFile,
                    shelf[i].FullPath));
            }

            IReadOnlyList<ClipboardEntry> clips = _clipboardService.History;
            for (int i = 0; i < clips.Count && i < 8; i++)
            {
                if (clips[i].Kind is ClipboardEntryKind.Text or ClipboardEntryKind.Link or ClipboardEntryKind.ColorHex)
                {
                    string preview = clips[i].Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (preview.Length > 48)
                    {
                        preview = preview[..48];
                    }

                    candidates.Add(new SearchResultItem(
                        $"clip:{clips[i].Id}",
                        preview,
                        "Copy from Clipboard",
                        SearchResultKind.Clipboard,
                        clips[i].Text));
                }
            }
        }

        List<SearchResultItem> results = [];
        int cap = Math.Clamp(maxResults, 1, 20);
        if (q.Length == 0)
        {
            for (int i = 0; i < candidates.Count && results.Count < cap; i++)
            {
                results.Add(candidates[i]);
            }

            return results;
        }

        List<(int Score, SearchResultItem Item)> scored = [];
        for (int i = 0; i < candidates.Count; i++)
        {
            SearchResultItem item = candidates[i];
            int score = ScoreMatch(item, q);
            if (score > 0)
            {
                scored.Add((score, item));
            }
        }

        scored.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        for (int i = 0; i < scored.Count && results.Count < cap; i++)
        {
            results.Add(scored[i].Item);
        }

        return results;
    }

    public bool Execute(SearchResultItem item, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(item);
        errorMessage = null;

        try
        {
            switch (item.Kind)
            {
                case SearchResultKind.Action:
                    return ExecuteQuickAction(item.Target, out errorMessage);

                case SearchResultKind.Clipboard:
                    return _clipboardService.CopyToClipboard(item.Target);

                case SearchResultKind.App:
                case SearchResultKind.RecentFile:
                    _ = Process.Start(new ProcessStartInfo(item.Target) { UseShellExecute = true });
                    return true;

                default:
                    return false;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private bool ExecuteQuickAction(string target, out string? errorMessage)
    {
        errorMessage = null;
        return target switch
        {
            "runic:customizer" => InvokeVoid(_openCustomizer),
            "runic:snip" => _captureController.TriggerScreenshot(out errorMessage),
            "runic:theme" => _powerActionService.Execute(PowerActionKind.ToggleSystemTheme, out errorMessage),
            "runic:lock" => _powerActionService.Execute(PowerActionKind.Lock, out errorMessage),
            "runic:sleep" => _powerActionService.Execute(PowerActionKind.Sleep, out errorMessage),
            "runic:nightlight" => _powerActionService.Execute(PowerActionKind.OpenNightLightSettings, out errorMessage),
            _ => false,
        };
    }

    private static bool InvokeVoid(Action action)
    {
        action();
        return true;
    }

    private static List<SearchResultItem> BuildQuickActions() =>
    [
        new("act:customizer", "Open Runic Customizer", "Runic Action", SearchResultKind.Action, "runic:customizer"),
        new("act:snip", "Take Screenshot", "Runic Action · Snipping Tool", SearchResultKind.Action, "runic:snip"),
        new("act:theme", "Toggle Dark / Light Theme", "System Action", SearchResultKind.Action, "runic:theme"),
        new("act:nightlight", "Open Night Light Settings", "System Action", SearchResultKind.Action, "runic:nightlight"),
        new("act:lock", "Lock Screen", "Power Action", SearchResultKind.Action, "runic:lock"),
        new("act:sleep", "Sleep PC", "Power Action", SearchResultKind.Action, "runic:sleep"),
    ];

    private static List<SearchResultItem> ScanStartMenuShortcuts()
    {
        List<SearchResultItem> apps = [];
        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        ];

        for (int r = 0; r < roots.Length; r++)
        {
            string programsDir = Path.Combine(roots[r], "Programs");
            if (!Directory.Exists(programsDir))
            {
                continue;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(programsDir, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name)
                        || name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        || !seenNames.Add(name))
                    {
                        continue;
                    }

                    apps.Add(new SearchResultItem($"app:{file}", name, "Start Menu App", SearchResultKind.App, file));
                    if (apps.Count >= 250)
                    {
                        return apps;
                    }
                }
            }
            catch (IOException)
            {
                // Ignore inaccessible subfolder.
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore access denied subfolder.
            }
        }

        apps.Sort(static (a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return apps;
    }

    private static int ScoreMatch(SearchResultItem item, string query)
    {
        if (item.Title.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (item.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 80;
        }

        if (item.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 55;
        }

        if (item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 25;
        }

        return 0;
    }

    private void HotkeyThreadMain()
    {
        _hotkeyThreadId = PInvoke.GetCurrentThreadId();
        bool classRegistered = false;
        HMODULE module = PInvoke.GetModuleHandle((PCWSTR)null);

        try
        {
            unsafe
            {
                fixed (char* className = HotkeyWindowClassName)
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
                RegisterCurrentHotkey();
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
            UnregisterCurrentHotkey();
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
                    fixed (char* className = HotkeyWindowClassName)
                    {
                        _ = PInvoke.UnregisterClass(new PCWSTR(className), module);
                    }
                }
            }

            _threadStarted.Set();
        }
    }

    private unsafe void RegisterCurrentHotkey()
    {
        UnregisterCurrentHotkey();
        if (_hwnd.IsNull)
        {
            return;
        }

        uint mods;
        uint vk;
        lock (_gate)
        {
            mods = _hotkeyMods;
            vk = _hotkeyVk;
        }

        _hotkeyRegistered = NativeMethods.RegisterHotKey((nint)_hwnd.Value, HotkeyId, mods, vk);
    }

    private unsafe void UnregisterCurrentHotkey()
    {
        if (_hotkeyRegistered && !_hwnd.IsNull)
        {
            _ = NativeMethods.UnregisterHotKey((nint)_hwnd.Value, HotkeyId);
            _hotkeyRegistered = false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            Win32SearchService? self = s_instance;
            if (self is not null && !self._disposed)
            {
                if (msg == WmHotkey && (int)wParam.Value == HotkeyId)
                {
                    self.SearchHotkeyPressed?.Invoke();
                    return new LRESULT(0);
                }

                if (msg == WmAppRebind)
                {
                    self.RegisterCurrentHotkey();
                    return new LRESULT(0);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("Win32SearchService.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static bool TryParseHotkey(string gesture, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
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
                default:
                    if (token.Length == 1 && char.IsAsciiLetterOrDigit(token[0]))
                    {
                        virtualKey = token[0];
                    }
                    break;
            }
        }

        return virtualKey != 0;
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
            threadId = _hotkeyThreadId;
        }

        if (threadId != 0)
        {
            _ = PInvoke.PostThreadMessage(threadId, WmQuit, default, default);
        }

        if (_hotkeyThread is not null && _hotkeyThread.IsAlive)
        {
            _ = _hotkeyThread.Join(TimeSpan.FromSeconds(1));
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
