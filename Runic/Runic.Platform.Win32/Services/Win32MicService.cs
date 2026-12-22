using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven microphone capture endpoint controller (Core Audio eCapture / IAudioEndpointVolume)
/// with live IAudioEndpointVolumeCallback sync and a configurable global hotkey (default Ctrl+Alt+M)
/// hosted on a dedicated message-only HWND.
/// </summary>
public sealed partial class Win32MicService : IMicService
{
    private const int DataFlowCapture = 1;
    private const int RoleCommunications = 2;
    private const uint ClsCtxAll = 23;
    private const uint StgmRead = 0;

    private const string HotkeyWindowClassName = "Runic.MicHotkeyWindow";
    private const int HotkeyId = 0x524D; // "RM"
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint WmAppRebind = 0x8000 + 42;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private static readonly HWND HwndMessage = new((nint)(-3));
    private static readonly Guid s_clsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid s_iidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PropertyKey s_pkeyDeviceFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly Guid s_eventContext = new("C8E3A5F0-4E12-4F8B-A102-9D081234AB77");
    private static Win32MicService? s_instance;

    private readonly Lock _gate = new();
    private readonly NotificationClient _notificationClient;
    private readonly VolumeCallback _volumeCallback;
    private readonly ManualResetEventSlim _threadStarted = new(false);

    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _endpointVolume;
    private Thread? _hotkeyThread;
    private uint _hotkeyThreadId;
    private HWND _hwnd;
    private bool _hotkeyRegistered;
    private uint _hotkeyMods = ModControl | ModAlt | ModNoRepeat;
    private uint _hotkeyVk = 'M';
    private string _hotkeyGesture = "Ctrl+Alt+M";

    private MicSnapshot _current = MicSnapshot.Empty;
    private bool _started;
    private bool _disposed;

    public MicSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<MicSnapshot>? Changed;
    public event Action<bool>? HotkeyToggled;

    public Win32MicService()
    {
        _notificationClient = new NotificationClient(this);
        _volumeCallback = new VolumeCallback(this);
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

        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(s_clsidMmDeviceEnumerator);
            if (enumeratorType is not null && Activator.CreateInstance(enumeratorType) is IMMDeviceEnumerator enumerator)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        _ = Marshal.ReleaseComObject(enumerator);
                        return;
                    }

                    _enumerator = enumerator;
                    _ = _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
                }

                RebindDefaultCaptureEndpoint();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            PublishSnapshot(MicSnapshot.Empty with { HotkeyGesture = _hotkeyGesture });
        }

        _hotkeyThread = new Thread(HotkeyThreadMain)
        {
            IsBackground = true,
            Name = "Runic.MicHotkeyThread",
        };
        _hotkeyThread.Start();
        _ = _threadStarted.Wait(TimeSpan.FromSeconds(2));
    }

    public void ConfigureHotkey(string gesture)
    {
        string normalized = string.IsNullOrWhiteSpace(gesture) ? "Ctrl+Alt+M" : gesture.Trim();
        if (!TryParseHotkey(normalized, out uint mods, out uint vk))
        {
            return;
        }

        bool gestureChanged;
        HWND hwndCopy;
        MicSnapshot next;
        lock (_gate)
        {
            gestureChanged = !string.Equals(_hotkeyGesture, normalized, StringComparison.OrdinalIgnoreCase)
                || _hotkeyMods != mods
                || _hotkeyVk != vk;
            _hotkeyGesture = normalized;
            _hotkeyMods = mods | ModNoRepeat;
            _hotkeyVk = vk;
            hwndCopy = _hwnd;
            next = _current with { HotkeyGesture = _hotkeyGesture };
            _current = next;
        }

        if (gestureChanged && !hwndCopy.IsNull)
        {
            _ = PInvoke.PostMessage(hwndCopy, WmAppRebind, default, default);
        }

        Changed?.Invoke(this, next);
    }

    public void SetVolume(float scalar)
    {
        float clamped = Math.Clamp(scalar, 0f, 1f);
        IAudioEndpointVolume? volume;
        lock (_gate)
        {
            if (_disposed || _endpointVolume is null)
            {
                return;
            }

            volume = _endpointVolume;
        }

        try
        {
            Guid ctx = s_eventContext;
            _ = volume.SetMasterVolumeLevelScalar(clamped, ref ctx);
            RefreshVolumeStateOnly();
        }
        catch (COMException)
        {
            // Device may have disconnected.
        }
    }

    public void ToggleMute()
    {
        _ = ToggleMuteInternal();
    }

    private bool? ToggleMuteInternal()
    {
        IAudioEndpointVolume? volume;
        lock (_gate)
        {
            if (_disposed || _endpointVolume is null)
            {
                return null;
            }

            volume = _endpointVolume;
        }

        try
        {
            if (volume.GetMute(out bool muted) == 0)
            {
                bool nextMuted = !muted;
                Guid ctx = s_eventContext;
                _ = volume.SetMute(nextMuted, ref ctx);
                RefreshVolumeStateOnly();
                return nextMuted;
            }
        }
        catch (COMException)
        {
            // Device may have disconnected.
        }

        return null;
    }

    private void RebindDefaultCaptureEndpoint()
    {
        IMMDeviceEnumerator? enumerator;
        lock (_gate)
        {
            if (_disposed || _enumerator is null)
            {
                return;
            }

            enumerator = _enumerator;
        }

        IMMDevice? device = null;
        IAudioEndpointVolume? newVolume = null;
        IAudioEndpointVolume? oldVolume = null;
        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(DataFlowCapture, RoleCommunications, out device);
            if (hr != 0 || device is null)
            {
                PublishSnapshot(MicSnapshot.Empty with { HotkeyGesture = _hotkeyGesture });
                return;
            }

            string deviceName = ReadDeviceName(device);
            Guid iid = s_iidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, 0, out object? obj) != 0 || obj is not IAudioEndpointVolume activated)
            {
                PublishSnapshot(MicSnapshot.Empty with { HotkeyGesture = _hotkeyGesture });
                return;
            }

            newVolume = activated;
            _ = newVolume.RegisterControlChangeNotify(_volumeCallback);

            float scalar = 0f;
            bool muted = false;
            _ = newVolume.GetMasterVolumeLevelScalar(out scalar);
            _ = newVolume.GetMute(out muted);

            string gesture;
            lock (_gate)
            {
                oldVolume = _endpointVolume;
                _endpointVolume = newVolume;
                newVolume = null;
                gesture = _hotkeyGesture;
            }

            PublishSnapshot(new MicSnapshot(true, Math.Clamp(scalar, 0f, 1f), muted, deviceName, gesture));
        }
        catch (COMException)
        {
            PublishSnapshot(MicSnapshot.Empty with { HotkeyGesture = _hotkeyGesture });
        }
        finally
        {
            if (oldVolume is not null)
            {
                try
                {
                    _ = oldVolume.UnregisterControlChangeNotify(_volumeCallback);
                }
                catch (COMException)
                {
                    // Ignore disconnect during cleanup.
                }

                _ = Marshal.ReleaseComObject(oldVolume);
            }

            if (newVolume is not null)
            {
                _ = Marshal.ReleaseComObject(newVolume);
            }

            if (device is not null)
            {
                _ = Marshal.ReleaseComObject(device);
            }
        }
    }

    private void RefreshVolumeStateOnly()
    {
        IAudioEndpointVolume? volume;
        MicSnapshot prev;
        lock (_gate)
        {
            if (_disposed || _endpointVolume is null)
            {
                return;
            }

            volume = _endpointVolume;
            prev = _current;
        }

        try
        {
            if (volume.GetMasterVolumeLevelScalar(out float scalar) == 0
                && volume.GetMute(out bool muted) == 0)
            {
                PublishSnapshot(prev with
                {
                    IsAvailable = true,
                    VolumeScalar = Math.Clamp(scalar, 0f, 1f),
                    IsMuted = muted,
                });
            }
        }
        catch (COMException)
        {
            // Ignore transient unplug.
        }
    }

    private void PublishSnapshot(MicSnapshot next)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private static string ReadDeviceName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null)
            {
                return "Microphone";
            }

            PropertyKey key = s_pkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out PropVariant value) == 0)
            {
                try
                {
                    if (value.vt == 31 && value.ptr != 0) // VT_LPWSTR
                    {
                        string? name = Marshal.PtrToStringUni(value.ptr);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            return name.Trim();
                        }
                    }
                }
                finally
                {
                    _ = PropVariantClear(ref value);
                }
            }
        }
        catch (COMException)
        {
            // Fallback below.
        }
        finally
        {
            if (store is not null)
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }

        return "Microphone";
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

            RegisterCurrentHotkey();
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
            Win32MicService? self = s_instance;
            if (self is not null && !self._disposed)
            {
                if (msg == WmHotkey && (int)wParam.Value == HotkeyId)
                {
                    bool? muted = self.ToggleMuteInternal();
                    if (muted.HasValue)
                    {
                        self.HotkeyToggled?.Invoke(muted.Value);
                    }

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
            Diagnostics.NativeFaultLog.Report("Win32MicService.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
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
                case "CTRL":
                case "CONTROL":
                    modifiers |= ModControl;
                    break;
                case "ALT":
                    modifiers |= ModAlt;
                    break;
                case "SHIFT":
                    modifiers |= ModShift;
                    break;
                case "WIN":
                case "META":
                    modifiers |= ModWin;
                    break;
                default:
                    if (token.Length == 1 && char.IsAsciiLetterOrDigit(token[0]))
                    {
                        virtualKey = token[0];
                    }
                    else if (token.Length is >= 2 and <= 3 && token[0] == 'F'
                          && int.TryParse(token.AsSpan(1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int fNum)
                          && fNum is >= 1 and <= 12)
                    {
                        virtualKey = (uint)(0x70 + fNum - 1);
                    }
                    break;
            }
        }

        return virtualKey != 0;
    }

    public void Dispose()
    {
        IMMDeviceEnumerator? enumerator;
        IAudioEndpointVolume? volume;
        uint threadId;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            enumerator = _enumerator;
            _enumerator = null;
            volume = _endpointVolume;
            _endpointVolume = null;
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

        if (volume is not null)
        {
            try
            {
                _ = volume.UnregisterControlChangeNotify(_volumeCallback);
            }
            catch (COMException)
            {
                // Ignore disconnect during shutdown.
            }

            _ = Marshal.ReleaseComObject(volume);
        }

        if (enumerator is not null)
        {
            try
            {
                _ = enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch (COMException)
            {
                // Ignore during shutdown.
            }

            _ = Marshal.ReleaseComObject(enumerator);
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }

        _threadStarted.Dispose();
    }

    private sealed class NotificationClient(Win32MicService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => owner.RebindDefaultCaptureEndpoint();
        public void OnDeviceAdded(string pwstrDeviceId) => owner.RebindDefaultCaptureEndpoint();
        public void OnDeviceRemoved(string pwstrDeviceId) => owner.RebindDefaultCaptureEndpoint();
        public void OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
        {
            if (flow == DataFlowCapture)
            {
                owner.RebindDefaultCaptureEndpoint();
            }
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }

    private sealed class VolumeCallback(Win32MicService owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint pNotify)
        {
            if (pNotify != 0)
            {
                unsafe
                {
                    bool muted = *(int*)(pNotify + 16) != 0;
                    float level = *(float*)(pNotify + 20);
                    MicSnapshot current = owner.Current;
                    owner.PublishSnapshot(current with
                    {
                        IsAvailable = true,
                        IsMuted = muted,
                        VolumeScalar = Math.Clamp(level, 0f, 1f),
                    });
                }
            }

            return 0;
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(ref PropVariant pvar);

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool UnregisterHotKey(nint hWnd, int id);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public nint ptr;
        public nint ptr2;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out object? ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore? ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PropertyKey pkey);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport]
    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig]
        int OnNotify(nint pNotify);
    }
}
