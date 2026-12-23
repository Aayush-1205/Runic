using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven clipboard history listener using AddClipboardFormatListener (WM_CLIPBOARDUPDATE)
/// on a dedicated lightweight message-only HWND. Supports Text, Link, ColorHex, Image (CF_DIB),
/// and Files (CF_HDROP). Skips entries marked with ExcludeClipboardContentFromMonitorProcessing
/// or CanIncludeInClipboardHistory == 0. Stores entries strictly in memory unless PersistToDisk is
/// explicitly enabled (DPAPI CurrentUser encrypted clipboard-history.bin).
/// </summary>
public sealed partial class Win32ClipboardService : IClipboardService
{
    private const string WindowClassName = "Runic.ClipboardListenerWindow";
    private const string EncryptedHistoryFileName = "clipboard-history.bin";
    private const string LegacyHistoryFileName = "clipboard-history.json";
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmQuit = 0x0012;
    private const uint CfDib = 8;
    private const uint CfUnicodeText = 13;
    private const uint CfHDrop = 15;
    private const uint CryptProtectUiForbidden = 0x1;
    private const int BitmapFileHeaderSize = 14;
    private const int DropFilesHeaderSize = 20;
    private const int MaxTextLength = 4096;
    private const int MaxFilePathsPerEntry = 32;

    private static readonly HWND HwndMessage = new((nint)(-3));
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private static Win32ClipboardService? s_instance;

    private readonly Lock _gate = new();
    private readonly List<ClipboardEntry> _entries = [];
    private readonly ManualResetEventSlim _threadStarted = new(false);
    private readonly string _historyFilePath;
    private readonly string _legacyHistoryFilePath;

    private Thread? _listenerThread;
    private uint _listenerThreadId;
    private HWND _hwnd;
    private uint _fmtExcludeMonitor;
    private uint _fmtCanIncludeHistory;
    private int _maxItems = 20;
    private bool _persistToDisk;
    private bool _captureImages = true;
    private bool _captureFiles = true;
    private int _maxImageEntries = 5;
    private int _maxImageBytes = 2_097_152;
    private string? _lastSuppressedKey;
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
                if (EnforceLimitsUnsafe())
                {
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
                    DeleteHistoryFilesSafe();
                }
            }

            if (loaded is not null && loaded.Count > 0)
            {
                Changed?.Invoke(this, loaded);
            }
        }
    }

    public bool CaptureImages
    {
        get
        {
            lock (_gate)
            {
                return _captureImages;
            }
        }
        set
        {
            lock (_gate)
            {
                _captureImages = value;
            }
        }
    }

    public bool CaptureFiles
    {
        get
        {
            lock (_gate)
            {
                return _captureFiles;
            }
        }
        set
        {
            lock (_gate)
            {
                _captureFiles = value;
            }
        }
    }

    public int MaxImageEntries
    {
        get
        {
            lock (_gate)
            {
                return _maxImageEntries;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 1, 20);
            IReadOnlyList<ClipboardEntry>? snapshot = null;
            lock (_gate)
            {
                if (_maxImageEntries == clamped)
                {
                    return;
                }

                _maxImageEntries = clamped;
                if (EnforceLimitsUnsafe())
                {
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

    public int MaxImageBytes
    {
        get
        {
            lock (_gate)
            {
                return _maxImageBytes;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 65_536, 16_777_216);
            lock (_gate)
            {
                _maxImageBytes = clamped;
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
        string dir = Path.Combine(appData, "Runic");
        _historyFilePath = Path.Combine(dir, EncryptedHistoryFileName);
        _legacyHistoryFilePath = Path.Combine(dir, LegacyHistoryFileName);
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
            else
            {
                DeleteLegacyFileSafe();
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

        SetSuppressKey($"T:{text}");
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

    public bool CopyEntryToClipboard(Guid entryId)
    {
        if (_disposed)
        {
            return false;
        }

        ClipboardEntry? entry;
        lock (_gate)
        {
            entry = FindByIdUnsafe(entryId, out _);
        }

        if (entry is null)
        {
            return false;
        }

        switch (entry.Kind)
        {
            case ClipboardEntryKind.Image when entry.ImageBytes is { Length: > BitmapFileHeaderSize }:
                SetSuppressKey(BuildImageSignature(entry.ImageBytes));
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (TryWriteDibFromBmp(entry.ImageBytes))
                    {
                        return true;
                    }

                    Thread.Sleep(15);
                }

                return false;

            case ClipboardEntryKind.Files when entry.FilePaths is { Count: > 0 }:
                SetSuppressKey(BuildFilesSignature(entry.FilePaths));
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (TryWriteFileDrop(entry.FilePaths))
                    {
                        return true;
                    }

                    Thread.Sleep(15);
                }

                return false;

            default:
                return CopyToClipboard(entry.Text);
        }
    }

    public bool TogglePin(Guid entryId)
    {
        IReadOnlyList<ClipboardEntry>? snapshot = null;
        bool found = false;

        lock (_gate)
        {
            ClipboardEntry? existing = FindByIdUnsafe(entryId, out int index);
            if (existing is not null && index >= 0)
            {
                _entries[index] = existing with { IsPinned = !existing.IsPinned };
                SortPinnedFirstUnsafe();
                snapshot = [.. _entries];
                SaveIfEnabledUnsafe();
                found = true;
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }

        return found;
    }

    public bool RemoveEntry(Guid entryId)
    {
        IReadOnlyList<ClipboardEntry>? snapshot = null;
        bool removed = false;

        lock (_gate)
        {
            ClipboardEntry? existing = FindByIdUnsafe(entryId, out int index);
            if (existing is not null && index >= 0)
            {
                _entries.RemoveAt(index);
                snapshot = [.. _entries];
                SaveIfEnabledUnsafe();
                removed = true;
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }

        return removed;
    }

    public void Clear(bool includePinned = false)
    {
        IReadOnlyList<ClipboardEntry> snapshot;
        lock (_gate)
        {
            if (includePinned)
            {
                _entries.Clear();
                DeleteHistoryFilesSafe();
            }
            else
            {
                _ = _entries.RemoveAll(static e => !e.IsPinned);
                if (_entries.Count == 0)
                {
                    DeleteHistoryFilesSafe();
                }
                else
                {
                    SaveIfEnabledUnsafe();
                }
            }

            snapshot = [.. _entries];
        }

        Changed?.Invoke(this, snapshot);
    }

    private void SetSuppressKey(string key)
    {
        lock (_gate)
        {
            _lastSuppressedKey = key;
            _suppressUntilTickMs = Environment.TickCount64 + 850;
        }
    }

    private ClipboardEntry? FindByIdUnsafe(Guid entryId, out int index)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Id == entryId)
            {
                index = i;
                return _entries[i];
            }
        }

        index = -1;
        return null;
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
        try
        {
            Win32ClipboardService? self = s_instance;
            if (msg == WmClipboardUpdate && self is not null && !self._disposed)
            {
                self.HandleClipboardUpdate();
                return new LRESULT(0);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("Win32ClipboardService.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void HandleClipboardUpdate()
    {
        if (_fmtExcludeMonitor != 0 && PInvoke.IsClipboardFormatAvailable(_fmtExcludeMonitor))
        {
            return;
        }

        bool captureFiles;
        bool captureImages;
        int maxImageBytes;
        lock (_gate)
        {
            captureFiles = _captureFiles;
            captureImages = _captureImages;
            maxImageBytes = _maxImageBytes;
        }

        bool hasFiles = captureFiles && PInvoke.IsClipboardFormatAvailable(CfHDrop);
        bool hasDib = captureImages && PInvoke.IsClipboardFormatAvailable(CfDib);
        bool hasText = PInvoke.IsClipboardFormatAvailable(CfUnicodeText);

        if (!hasFiles && !hasDib && !hasText)
        {
            return;
        }

        ClipboardEntry? captured = null;
        string? signature = null;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (TryReadClipboardPayload(
                hasFiles,
                hasDib,
                hasText,
                maxImageBytes,
                out captured,
                out signature,
                out bool skippedByPrivacy))
            {
                if (skippedByPrivacy)
                {
                    return;
                }

                break;
            }

            Thread.Sleep(15);
        }

        if (captured is null || string.IsNullOrEmpty(signature))
        {
            return;
        }

        IReadOnlyList<ClipboardEntry>? snapshot = null;
        lock (_gate)
        {
            if (_lastSuppressedKey is not null
                && Environment.TickCount64 <= _suppressUntilTickMs
                && string.Equals(_lastSuppressedKey, signature, StringComparison.Ordinal))
            {
                _lastSuppressedKey = null;
                return;
            }

            _lastSuppressedKey = null;

            int duplicateIndex = FindDuplicateIndexUnsafe(captured);
            if (duplicateIndex >= 0)
            {
                ClipboardEntry existing = _entries[duplicateIndex];
                if (duplicateIndex == 0 && !existing.IsPinned)
                {
                    return;
                }

                _entries.RemoveAt(duplicateIndex);
                _entries.Insert(0, existing with { CapturedAtUtc = DateTimeOffset.UtcNow });
                SortPinnedFirstUnsafe();
                snapshot = [.. _entries];
                SaveIfEnabledUnsafe();
            }
            else
            {
                _entries.Insert(0, captured);
                SortPinnedFirstUnsafe();
                _ = EnforceLimitsUnsafe();
                snapshot = [.. _entries];
                SaveIfEnabledUnsafe();
            }
        }

        Changed?.Invoke(this, snapshot);
    }

    private int FindDuplicateIndexUnsafe(ClipboardEntry candidate)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            ClipboardEntry existing = _entries[i];
            if (existing.Kind != candidate.Kind)
            {
                continue;
            }

            if (candidate.Kind == ClipboardEntryKind.Image)
            {
                if (existing.ImageBytes is { Length: > 0 } a
                    && candidate.ImageBytes is { Length: > 0 } b
                    && a.Length == b.Length
                    && a.AsSpan().SequenceEqual(b))
                {
                    return i;
                }
            }
            else if (candidate.Kind == ClipboardEntryKind.Files)
            {
                if (string.Equals(BuildFilesSignature(existing.FilePaths), BuildFilesSignature(candidate.FilePaths), StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            else if (string.Equals(existing.Text, candidate.Text, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void SortPinnedFirstUnsafe()
    {
        // Stable partition keeping pinned entries at the front in their relative order.
        List<ClipboardEntry> pinned = [];
        List<ClipboardEntry> unpinned = [];
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].IsPinned)
            {
                pinned.Add(_entries[i]);
            }
            else
            {
                unpinned.Add(_entries[i]);
            }
        }

        _entries.Clear();
        _entries.AddRange(pinned);
        _entries.AddRange(unpinned);
    }

    private bool EnforceLimitsUnsafe()
    {
        bool changed = false;

        // Enforce unpinned image entry cap first (pinned images are always kept).
        int imageCount = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Kind == ClipboardEntryKind.Image)
            {
                imageCount++;
                if (imageCount > _maxImageEntries && !_entries[i].IsPinned)
                {
                    _entries.RemoveAt(i);
                    i--;
                    imageCount--;
                    changed = true;
                }
            }
        }

        // Enforce total entry cap by evicting oldest unpinned items first.
        for (int i = _entries.Count - 1; i >= 0 && _entries.Count > _maxItems; i--)
        {
            if (!_entries[i].IsPinned)
            {
                _entries.RemoveAt(i);
                changed = true;
            }
        }

        return changed;
    }

    private unsafe bool TryReadClipboardPayload(
        bool hasFiles,
        bool hasDib,
        bool hasText,
        int maxImageBytes,
        out ClipboardEntry? entry,
        out string? signature,
        out bool skippedByPrivacy)
    {
        entry = null;
        signature = null;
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

            if (hasFiles)
            {
                List<string>? files = ReadFileDropUnsafe();
                if (files is { Count: > 0 })
                {
                    string summary = files.Count == 1
                        ? Path.GetFileName(files[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                        : string.Create(CultureInfo.InvariantCulture, $"{files.Count} files");
                    if (string.IsNullOrEmpty(summary))
                    {
                        summary = files[0];
                    }

                    entry = new ClipboardEntry(
                        Guid.NewGuid(),
                        summary,
                        ClipboardEntryKind.Files,
                        DateTimeOffset.UtcNow,
                        IsPinned: false,
                        ImageBytes: null,
                        FilePaths: files);
                    signature = BuildFilesSignature(files);
                    return true;
                }
            }

            if (hasDib)
            {
                byte[]? bmpBytes = ReadDibAsBmpUnsafe(maxImageBytes);
                if (bmpBytes is { Length: > BitmapFileHeaderSize })
                {
                    string label = DescribeBmp(bmpBytes);
                    entry = new ClipboardEntry(
                        Guid.NewGuid(),
                        label,
                        ClipboardEntryKind.Image,
                        DateTimeOffset.UtcNow,
                        IsPinned: false,
                        ImageBytes: bmpBytes,
                        FilePaths: null);
                    signature = BuildImageSignature(bmpBytes);
                    return true;
                }
            }

            if (hasText)
            {
                string? text = ReadUnicodeTextUnsafe();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (text.Length > MaxTextLength)
                    {
                        text = text[..MaxTextLength];
                    }

                    entry = new ClipboardEntry(
                        Guid.NewGuid(),
                        text,
                        DetectKind(text),
                        DateTimeOffset.UtcNow);
                    signature = $"T:{text}";
                    return true;
                }
            }

            return true;
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    private static unsafe List<string>? ReadFileDropUnsafe()
    {
        HANDLE hData = PInvoke.GetClipboardData(CfHDrop);
        if (hData.IsNull)
        {
            return null;
        }

        HDROP hDrop = new(hData.Value);
        uint count = PInvoke.DragQueryFile(hDrop, 0xFFFFFFFFu, default, 0);
        if (count == 0)
        {
            return null;
        }

        int capped = (int)Math.Min(count, (uint)MaxFilePathsPerEntry);
        List<string> paths = new(capped);
        for (uint i = 0; i < (uint)capped; i++)
        {
            uint len = PInvoke.DragQueryFile(hDrop, i, default, 0);
            if (len == 0)
            {
                continue;
            }

            char[] buf = new char[len + 1];
            fixed (char* ptr = buf)
            {
                uint copied = PInvoke.DragQueryFile(hDrop, i, new PWSTR(ptr), (uint)buf.Length);
                if (copied > 0)
                {
                    paths.Add(new string(ptr, 0, (int)copied));
                }
            }
        }

        return paths.Count > 0 ? paths : null;
    }

    private static unsafe byte[]? ReadDibAsBmpUnsafe(int maxImageBytes)
    {
        HANDLE hData = PInvoke.GetClipboardData(CfDib);
        if (hData.IsNull)
        {
            return null;
        }

        nuint rawSize = GlobalSize((nint)hData.Value);
        if (rawSize < 40 || rawSize + BitmapFileHeaderSize > (nuint)maxImageBytes)
        {
            return null;
        }

        HGLOBAL gData = new(hData.Value);
        void* ptr = PInvoke.GlobalLock(gData);
        if (ptr is null)
        {
            return null;
        }

        try
        {
            int dibSize = (int)rawSize;
            byte[] bmp = new byte[BitmapFileHeaderSize + dibSize];
            Marshal.Copy((nint)ptr, bmp, BitmapFileHeaderSize, dibSize);

            uint biSize = BitConverter.ToUInt32(bmp, BitmapFileHeaderSize);
            if (biSize < 40 || BitmapFileHeaderSize + biSize > bmp.Length)
            {
                return null;
            }

            ushort biBitCount = BitConverter.ToUInt16(bmp, BitmapFileHeaderSize + 14);
            uint biCompression = BitConverter.ToUInt32(bmp, BitmapFileHeaderSize + 16);
            uint biClrUsed = BitConverter.ToUInt32(bmp, BitmapFileHeaderSize + 32);

            uint colorTableBytes = 0;
            if (biClrUsed > 0)
            {
                colorTableBytes = biClrUsed * 4;
            }
            else if (biBitCount <= 8)
            {
                colorTableBytes = (1u << biBitCount) * 4;
            }
            else if (biCompression == 3 && biSize == 40)
            {
                // BI_BITFIELDS appends 3 DWORD channel masks after BITMAPINFOHEADER.
                colorTableBytes = 12;
            }

            uint pixelOffset = (uint)BitmapFileHeaderSize + biSize + colorTableBytes;
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            _ = BitConverter.TryWriteBytes(bmp.AsSpan(2, 4), (uint)bmp.Length);
            _ = BitConverter.TryWriteBytes(bmp.AsSpan(6, 4), 0u);
            _ = BitConverter.TryWriteBytes(bmp.AsSpan(10, 4), pixelOffset);
            return bmp;
        }
        finally
        {
            _ = PInvoke.GlobalUnlock(gData);
        }
    }

    private static string DescribeBmp(byte[] bmpBytes)
    {
        if (bmpBytes.Length >= BitmapFileHeaderSize + 12)
        {
            int width = Math.Abs(BitConverter.ToInt32(bmpBytes, BitmapFileHeaderSize + 4));
            int height = Math.Abs(BitConverter.ToInt32(bmpBytes, BitmapFileHeaderSize + 8));
            if (width > 0 && height > 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"Image ({width}×{height})");
            }
        }

        return "Image";
    }

    private static unsafe string? ReadUnicodeTextUnsafe()
    {
        HANDLE hData = PInvoke.GetClipboardData(CfUnicodeText);
        if (hData.IsNull)
        {
            return null;
        }

        HGLOBAL gData = new(hData.Value);
        void* ptr = PInvoke.GlobalLock(gData);
        if (ptr is null)
        {
            return null;
        }

        try
        {
            return new string((char*)ptr);
        }
        finally
        {
            _ = PInvoke.GlobalUnlock(gData);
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
                _ = GlobalFree((nint)hGlobal.Value);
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
            if (result.IsNull)
            {
                _ = GlobalFree((nint)hGlobal.Value);
                return false;
            }

            return true;
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    private static unsafe bool TryWriteDibFromBmp(byte[] bmpBytes)
    {
        int dibLength = bmpBytes.Length - BitmapFileHeaderSize;
        if (dibLength <= 0 || !PInvoke.OpenClipboard(HWND.Null))
        {
            return false;
        }

        try
        {
            if (!PInvoke.EmptyClipboard())
            {
                return false;
            }

            HGLOBAL hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)dibLength);
            if (hGlobal.IsNull)
            {
                return false;
            }

            void* dest = PInvoke.GlobalLock(hGlobal);
            if (dest is null)
            {
                _ = GlobalFree((nint)hGlobal.Value);
                return false;
            }

            try
            {
                Marshal.Copy(bmpBytes, BitmapFileHeaderSize, (nint)dest, dibLength);
            }
            finally
            {
                _ = PInvoke.GlobalUnlock(hGlobal);
            }

            HANDLE result = PInvoke.SetClipboardData(CfDib, new HANDLE(hGlobal.Value));
            if (result.IsNull)
            {
                _ = GlobalFree((nint)hGlobal.Value);
                return false;
            }

            return true;
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    private static unsafe bool TryWriteFileDrop(IReadOnlyList<string> filePaths)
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

            StringBuilder sb = new();
            for (int i = 0; i < filePaths.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(filePaths[i]))
                {
                    _ = sb.Append(filePaths[i]).Append('\0');
                }
            }

            _ = sb.Append('\0');
            string joined = sb.ToString();
            int pathBytes = joined.Length * sizeof(char);
            int totalBytes = DropFilesHeaderSize + pathBytes;

            HGLOBAL hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)totalBytes);
            if (hGlobal.IsNull)
            {
                return false;
            }

            void* dest = PInvoke.GlobalLock(hGlobal);
            if (dest is null)
            {
                _ = GlobalFree((nint)hGlobal.Value);
                return false;
            }

            try
            {
                Span<byte> header = new(dest, DropFilesHeaderSize);
                header.Clear();
                _ = BitConverter.TryWriteBytes(header[..4], (uint)DropFilesHeaderSize);
                _ = BitConverter.TryWriteBytes(header.Slice(16, 4), 1u); // fWide = TRUE

                fixed (char* src = joined)
                {
                    Buffer.MemoryCopy(src, (byte*)dest + DropFilesHeaderSize, pathBytes, pathBytes);
                }
            }
            finally
            {
                _ = PInvoke.GlobalUnlock(hGlobal);
            }

            HANDLE result = PInvoke.SetClipboardData(CfHDrop, new HANDLE(hGlobal.Value));
            if (result.IsNull)
            {
                _ = GlobalFree((nint)hGlobal.Value);
                return false;
            }

            return true;
        }
        finally
        {
            _ = PInvoke.CloseClipboard();
        }
    }

    public static ClipboardEntryKind DetectKind(string text)
    {
        string trimmed = text.Trim();
        if (IsHexColor(trimmed))
        {
            return ClipboardEntryKind.ColorHex;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            && !trimmed.Contains(' ', StringComparison.Ordinal)
            && !trimmed.Contains('\n', StringComparison.Ordinal))
        {
            return ClipboardEntryKind.Link;
        }

        return ClipboardEntryKind.Text;
    }

    private static bool IsHexColor(string trimmed)
    {
        if (trimmed.Length is not (4 or 7 or 9) || !trimmed.StartsWith('#'))
        {
            return false;
        }

        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!(c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildFilesSignature(IReadOnlyList<string>? paths) =>
        paths is null || paths.Count == 0
            ? string.Empty
            : "F:" + string.Join("|", paths);

    private static string BuildImageSignature(byte[] bmpBytes)
    {
        Span<byte> hash = stackalloc byte[32];
        _ = SHA256.HashData(bmpBytes, hash);
        return string.Create(CultureInfo.InvariantCulture, $"I:{bmpBytes.Length}:{Convert.ToHexString(hash[..8])}");
    }

    private void LoadFromDiskUnsafe()
    {
        try
        {
            if (!File.Exists(_historyFilePath))
            {
                return;
            }

            byte[] encrypted = File.ReadAllBytes(_historyFilePath);
            byte[]? plaintext = UnprotectBytes(encrypted);
            if (plaintext is null || plaintext.Length == 0)
            {
                return;
            }

            List<ClipboardEntry>? loaded = JsonSerializer.Deserialize<List<ClipboardEntry>>(plaintext, JsonOptions);
            if (loaded is null || loaded.Count == 0)
            {
                return;
            }

            _entries.Clear();
            for (int i = 0; i < loaded.Count; i++)
            {
                ClipboardEntry item = loaded[i];
                if (item.Kind == ClipboardEntryKind.Image)
                {
                    if (item.ImageBytes is { Length: > BitmapFileHeaderSize } && (item.IsPinned || item.ImageBytes.Length <= _maxImageBytes))
                    {
                        _entries.Add(item);
                    }
                }
                else if (item.Kind == ClipboardEntryKind.Files)
                {
                    if (item.FilePaths is { Count: > 0 })
                    {
                        _entries.Add(item);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(item.Text))
                {
                    _entries.Add(item with { Kind = DetectKind(item.Text) });
                }
            }

            SortPinnedFirstUnsafe();
            _ = EnforceLimitsUnsafe();
        }
        catch (IOException)
        {
            // Ignore unreadable optional history file.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore inaccessible optional history file.
        }
        catch (JsonException)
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
                _ = Directory.CreateDirectory(dir);
            }

            byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(_entries, JsonOptions);
            byte[]? encrypted = ProtectBytes(plaintext);
            if (encrypted is null || encrypted.Length == 0)
            {
                return;
            }

            string tempPath = _historyFilePath + ".tmp";
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, _historyFilePath, overwrite: true);
            DeleteLegacyFileSafe();
        }
        catch (IOException)
        {
            // Best-effort persistence only when explicitly enabled.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort persistence only when explicitly enabled.
        }
    }

    private void DeleteHistoryFilesSafe()
    {
        DeleteFileSafe(_historyFilePath);
        DeleteLegacyFileSafe();
    }

    private void DeleteLegacyFileSafe() => DeleteFileSafe(_legacyHistoryFilePath);

    private static void DeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private static unsafe byte[]? ProtectBytes(byte[] plaintext)
    {
        fixed (byte* src = plaintext)
        {
            DataBlob input = new() { CbData = (uint)plaintext.Length, PbData = (nint)src };
            DataBlob output = default;
            if (!CryptProtectData(ref input, null, nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out output))
            {
                return null;
            }

            try
            {
                byte[] result = new byte[output.CbData];
                Marshal.Copy(output.PbData, result, 0, result.Length);
                return result;
            }
            finally
            {
                if (output.PbData != nint.Zero)
                {
                    _ = LocalFree(output.PbData);
                }
            }
        }
    }

    private static unsafe byte[]? UnprotectBytes(byte[] encrypted)
    {
        fixed (byte* src = encrypted)
        {
            DataBlob input = new() { CbData = (uint)encrypted.Length, PbData = (nint)src };
            DataBlob output = default;
            if (!CryptUnprotectData(ref input, nint.Zero, nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out output))
            {
                return null;
            }

            try
            {
                byte[] result = new byte[output.CbData];
                Marshal.Copy(output.PbData, result, 0, result.Length);
                return result;
            }
            finally
            {
                if (output.PbData != nint.Zero)
                {
                    _ = LocalFree(output.PbData);
                }
            }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint CbData;
        public nint PbData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        ref DataBlob pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint hMem);
}
