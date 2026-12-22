using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven clipboard history listener using AddClipboardFormatListener (WM_CLIPBOARDUPDATE)
/// on a dedicated lightweight message-only HWND. Skips entries marked with
/// ExcludeClipboardContentFromMonitorProcessing or CanIncludeInClipboardHistory == 0.
/// Stores entries strictly in memory unless PersistToDisk is explicitly enabled.
/// </summary>
public sealed class Win32ClipboardService : IClipboardService
{
    private const string WindowClassName = "Runic.ClipboardListenerWindow";
    private const string HistoryFileName = "clipboard-history.json";
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmQuit = 0x0012;
    private const uint CfUnicodeText = 13;
    private const int MaxTextLength = 4096;

    private static readonly HWND HwndMessage = new((nint)(-3));
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static Win32ClipboardService? s_instance;

    private readonly Lock _gate = new();
    private readonly List<ClipboardEntry> _entries = [];
    private readonly ManualResetEventSlim _threadStarted = new(false);
    private readonly string _historyFilePath;

    private Thread? _listenerThread;
    private uint _listenerThreadId;
    private HWND _hwnd;
    private uint _fmtExcludeMonitor;
    private uint _fmtCanIncludeHistory;
    private int _maxItems = 20;
    private bool _persistToDisk;
    private string? _lastSuppressedText;
    private long _suppressUntilTickMs;
    private bool _started;
    private bool _disposed;

    public event EventHandler<IReadOnlyList<ClipboardEntry>>? Changed;

    public int MaxItems
    {
        get
        {
            lock (_gate)
            {
                return _maxItems;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 5, 100);
            IReadOnlyList<ClipboardEntry>? snapshot = null;

            lock (_gate)
            {
                if (_maxItems == clamped)
                {
                    return;
                }

                _maxItems = clamped;
                if (_entries.Count > clamped)
                {
                    _entries.RemoveRange(clamped, _entries.Count - clamped);
                    snapshot = [.. _entries];
                    SaveIfEnabledUnsafe();
                }
            }

            if (snapshot is not null)
            {
                Changed?.Invoke(this, snapshot);
            }
        }
    }

    public bool PersistToDisk
    {
        get
        {
            lock (_gate)
            {
                return _persistToDisk;
            }
        }
        set
        {
            IReadOnlyList<ClipboardEntry>? loaded = null;
            lock (_gate)
            {
                if (_persistToDisk == value)
                {
                    return;
                }

                _persistToDisk = value;
                if (value)
                {
                    if (_entries.Count == 0)
                    {
                        LoadFromDiskUnsafe();
                        loaded = [.. _entries];
                    }

                    SaveIfEnabledUnsafe();
                }
                else
                {
                    DeleteHistoryFileSafe();
                }
            }

            if (loaded is not null && loaded.Count > 0)
            {
                Changed?.Invoke(this, loaded);
            }
        }
    }

    public IReadOnlyList<ClipboardEntry> History
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public Win32ClipboardService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _historyFilePath = Path.Combine(appData, "Runic", HistoryFileName);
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

        lock (_gate)
        {
            if (_persistToDisk)
            {
                LoadFromDiskUnsafe();
            }
        }

        _listenerThread = new Thread(ListenerThreadMain)
        {
            IsBackground = true,
            Name = "Runic.ClipboardListenerThread",
        };
        _listenerThread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    public bool CopyToClipboard(string text)
    {
        if (_disposed || text is null)
        {
            return false;
        }

        lock (_gate)
        {
            _lastSuppressedText = text;
            _suppressUntilTickMs = Environment.TickCount64 + 750;
        }

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (TryWriteUnicodeText(text))
            {
                return true;
            }

            Thread.Sleep(15);
        }

        return false;
    }

    public void Clear()
    {
        IReadOnlyList<ClipboardEntry> snapshot;
        lock (_gate)
        {
            _entries.Clear();
            snapshot = [];
            DeleteHistoryFileSafe();
        }

        Changed?.Invoke(this, snapshot);
    }

    private void ListenerThreadMain()
    {
        _listenerThreadId = PInvoke.GetCurrentThreadId();
        bool classRegistered = false;
        bool listenerAdded = false;
        HMODULE module = PInvoke.GetModuleHandle((PCWSTR)null);

        try
        {
            unsafe
            {
                fixed (char* excludeName = "ExcludeClipboardContentFromMonitorProcessing")
                {
                    _fmtExcludeMonitor = PInvoke.RegisterClipboardFormat(new PCWSTR(excludeName));
                }

                fixed (char* historyName = "CanIncludeInClipboardHistory")
                {
                    _fmtCanIncludeHistory = PInvoke.RegisterClipboardFormat(new PCWSTR(historyName));
                }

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
                            0,
                            0,
                            0,
                            0,
                            0,
                            HwndMessage,
                            HMENU.Null,
                            module,
                            null);
                    }
                }
            }

            if (!_hwnd.IsNull)
            {
                listenerAdded = PInvoke.AddClipboardFormatListener(_hwnd);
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
            if (listenerAdded && !_hwnd.IsNull)
            {
                _ = PInvoke.RemoveClipboardFormatListener(_hwnd);
            }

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

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        Win32ClipboardService? self = s_instance;
        if (msg == WmClipboardUpdate && self is not null && !self._disposed)
        {
            self.HandleClipboardUpdate();
            return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void HandleClipboardUpdate()
    {
        if (_fmtExcludeMonitor != 0 && PInvoke.IsClipboardFormatAvailable(_fmtExcludeMonitor))
        {
            return;
        }

        if (!PInvoke.IsClipboardFormatAvailable(CfUnicodeText))
        {
            return;
        }

        string? captured = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (TryReadUnicodeTextWithPrivacyCheck(out captured, out bool skippedByPrivacy))
            {
                if (skippedByPrivacy)
                {
                    return;
                }

                break;
            }

            Thread.Sleep(15);
        }

        if (string.IsNullOrWhiteSpace(captured))
        {
            return;
        }

        if (captured.Length > MaxTextLength)
        {
            captured = captured[..MaxTextLength];
        }

        IReadOnlyList<ClipboardEntry>? snapshot = null;
        lock (_gate)
        {
            if (_lastSuppressedText is not null
                && Environment.TickCount64 <= _suppressUntilTickMs
                && string.Equals(_lastSuppressedText, captured, StringComparison.Ordinal))
            {
                _lastSuppressedText = null;
                return;
            }

            _lastSuppressedText = null;

            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Text, captured, StringComparison.Ordinal))
                {
                    if (i == 0)
                    {
                        return;
                    }

                    ClipboardEntry existing = _entries[i];
                    _entries.RemoveAt(i);
                    _entries.Insert(0, existing with { CapturedAtUtc = DateTimeOffset.UtcNow });
                    snapshot = [.. _entries];
                    SaveIfEnabledUnsafe();
                    break;
                }
            }

            if (snapshot is null)
            {
                ClipboardEntry entry = new(
                    Guid.NewGuid(),
                    captured,
                    DetectKind(captured),
                    DateTimeOffset.UtcNow);
                _entries.Insert(0, entry);
                if (_entries.Count > _maxItems)
                {
                    _entries.RemoveRange(_maxItems, _entries.Count - _maxItems);
                }

                snapshot = [.. _entries];
                SaveIfEnabledUnsafe();
            }
        }

        Changed?.Invoke(this, snapshot);
    }

    private unsafe bool TryReadUnicodeTextWithPrivacyCheck(out string? text, out bool skippedByPrivacy)
    {
        text = null;
        skippedByPrivacy = false;

        if (!PInvoke.OpenClipboard(_hwnd))
        {
            return false;
        }

        try
        {
            if (_fmtCanIncludeHistory != 0 && PInvoke.IsClipboardFormatAvailable(_fmtCanIncludeHistory))
            {
                HANDLE hFlag = PInvoke.GetClipboardData(_fmtCanIncludeHistory);
                if (!hFlag.IsNull)
                {
                    HGLOBAL gFlag = new(hFlag.Value);
                    void* flagPtr = PInvoke.GlobalLock(gFlag);
                    if (flagPtr is not null)
                    {
                        try
                        {
                            uint canInclude = *(uint*)flagPtr;
                            if (canInclude == 0)
                            {
                                skippedByPrivacy = true;
                                return true;
                            }
                        }
                        finally
                        {
                            _ = PInvoke.GlobalUnlock(gFlag);
                        }
                    }
                }
            }

            HANDLE hData = PInvoke.GetClipboardData(CfUnicodeText);
            if (hData.IsNull)
            {
                return true;
            }

            HGLOBAL gData = new(hData.Value);
            void* ptr = PInvoke.GlobalLock(gData);
            if (ptr is null)
            {
                return true;
            }

            try
            {
                text = new string((char*)ptr);
                return true;
            }
            finally
            {
                _ = PInvoke.GlobalUnlock(gData);
            }
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    private static unsafe bool TryWriteUnicodeText(string text)
    {
        if (!PInvoke.OpenClipboard(HWND.Null))
        {
            return false;
        }

        try
        {
            if (!PInvoke.EmptyClipboard())
            {
                return false;
            }

            nuint byteCount = (nuint)((text.Length + 1) * sizeof(char));
            HGLOBAL hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, byteCount);
            if (hGlobal.IsNull)
            {
                return false;
            }

            void* dest = PInvoke.GlobalLock(hGlobal);
            if (dest is null)
            {
                return false;
            }

            try
            {
                fixed (char* src = text)
                {
                    Buffer.MemoryCopy(src, dest, (long)byteCount, text.Length * sizeof(char));
                }

                ((char*)dest)[text.Length] = '\0';
            }
            finally
            {
                _ = PInvoke.GlobalUnlock(hGlobal);
            }

            HANDLE result = PInvoke.SetClipboardData(CfUnicodeText, new HANDLE(hGlobal.Value));
            return !result.IsNull;
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    public static ClipboardEntryKind DetectKind(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length is not (4 or 7 or 9) || !trimmed.StartsWith('#'))
        {
            return ClipboardEntryKind.Text;
        }

        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!(c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
            {
                return ClipboardEntryKind.Text;
            }
        }

        return ClipboardEntryKind.ColorHex;
    }

    private void LoadFromDiskUnsafe()
    {
        try
        {
            if (!File.Exists(_historyFilePath))
            {
                return;
            }

            string json = File.ReadAllText(_historyFilePath);
            List<ClipboardEntry>? loaded = JsonSerializer.Deserialize<List<ClipboardEntry>>(json, JsonOptions);
            if (loaded is null || loaded.Count == 0)
            {
                return;
            }

            _entries.Clear();
            int limit = Math.Min(_maxItems, loaded.Count);
            for (int i = 0; i < limit; i++)
            {
                ClipboardEntry item = loaded[i];
                if (!string.IsNullOrWhiteSpace(item.Text))
                {
                    _entries.Add(item with { Kind = DetectKind(item.Text) });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore corrupt optional history file.
        }
    }

    private void SaveIfEnabledUnsafe()
    {
        if (!_persistToDisk)
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(_historyFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = _historyFilePath + ".tmp";
            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _historyFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort persistence only when explicitly enabled.
        }
    }

    private void DeleteHistoryFileSafe()
    {
        try
        {
            if (File.Exists(_historyFilePath))
            {
                File.Delete(_historyFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_listenerThreadId != 0)
        {
            _ = PInvoke.PostThreadMessage(_listenerThreadId, WmQuit, default, default);
        }

        if (_listenerThread is not null && _listenerThread.IsAlive)
        {
            _ = _listenerThread.Join(TimeSpan.FromSeconds(1));
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }

        _threadStarted.Dispose();
    }
}
