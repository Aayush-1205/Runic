using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven Core Audio service (IMMDeviceEnumerator + IAudioEndpointVolume +
/// IMMNotificationClient + IAudioEndpointVolumeCallback) with graceful fallback if no output device
/// exists or IPolicyConfig is unavailable on a given Windows build.
/// </summary>
public sealed partial class Win32AudioService : IAudioService
{
    private const int DataFlowRender = 0;
    private const int RoleConsole = 0;
    private const int RoleMultimedia = 1;
    private const int RoleCommunications = 2;
    private const uint DeviceStateActive = 0x00000001;
    private const uint ClsCtxAll = 23;
    private const uint StgmRead = 0;

    private static readonly Guid s_clsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid s_clsidPolicyConfig = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid s_iidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PropertyKey s_pkeyDeviceFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly Guid s_eventContext = new("C8E3A5F0-4E12-4F8B-A102-9D081234AB56");

    private readonly Lock _gate = new();
    private readonly NotificationClient _notificationClient;
    private readonly VolumeCallback _volumeCallback;

    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _endpointVolume;
    private AudioSnapshot _current = AudioSnapshot.Empty;
    private bool _started;
    private bool _disposed;

    public AudioSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<AudioSnapshot>? Changed;

    public Win32AudioService()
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
        }

        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(s_clsidMmDeviceEnumerator);
            if (enumeratorType is null)
            {
                return;
            }

            object? instance = Activator.CreateInstance(enumeratorType);
            if (instance is not IMMDeviceEnumerator enumerator)
            {
                return;
            }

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

            RebindDefaultEndpointAndRefresh();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            PublishSnapshot(AudioSnapshot.Empty);
        }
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
            // Device may have been unplugged mid-call.
        }
    }

    public void ToggleMute()
    {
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
            if (volume.GetMute(out bool muted) == 0)
            {
                Guid ctx = s_eventContext;
                _ = volume.SetMute(!muted, ref ctx);
                RefreshVolumeStateOnly();
            }
        }
        catch (COMException)
        {
            // Device may have been unplugged mid-call.
        }
    }

    public bool SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || _disposed)
        {
            return false;
        }

        object? rawPolicy = null;
        try
        {
            Type? policyType = Type.GetTypeFromCLSID(s_clsidPolicyConfig);
            if (policyType is null)
            {
                return false;
            }

            rawPolicy = Activator.CreateInstance(policyType);
            if (rawPolicy is not IPolicyConfig policy)
            {
                return false;
            }

            int hr0 = policy.SetDefaultEndpoint(deviceId, RoleConsole);
            int hr1 = policy.SetDefaultEndpoint(deviceId, RoleMultimedia);
            int hr2 = policy.SetDefaultEndpoint(deviceId, RoleCommunications);
            return hr0 == 0 && hr1 == 0 && hr2 == 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or TypeLoadException)
        {
            return false;
        }
        finally
        {
            if (rawPolicy is not null && Marshal.IsComObject(rawPolicy))
            {
                _ = Marshal.ReleaseComObject(rawPolicy);
            }
        }
    }

    private void RebindDefaultEndpointAndRefresh()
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

        ReleaseEndpointVolume();

        string activeId = string.Empty;
        string activeName = string.Empty;
        float volumeScalar = 0f;
        bool isMuted = false;
        bool available = false;

        IMMDevice? defaultDevice = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out defaultDevice) == 0 && defaultDevice is not null)
            {
                available = true;
                _ = defaultDevice.GetId(out string? id);
                activeId = id ?? string.Empty;
                activeName = ReadFriendlyName(defaultDevice);

                Guid iid = s_iidAudioEndpointVolume;
                if (defaultDevice.Activate(ref iid, ClsCtxAll, 0, out object? volObj) == 0 && volObj is IAudioEndpointVolume endpointVolume)
                {
                    _ = endpointVolume.GetMasterVolumeLevelScalar(out volumeScalar);
                    _ = endpointVolume.GetMute(out isMuted);
                    _ = endpointVolume.RegisterControlChangeNotify(_volumeCallback);

                    lock (_gate)
                    {
                        if (_disposed)
                        {
                            _ = endpointVolume.UnregisterControlChangeNotify(_volumeCallback);
                            _ = Marshal.ReleaseComObject(endpointVolume);
                            return;
                        }

                        _endpointVolume = endpointVolume;
                    }
                }
            }
        }
        catch (COMException)
        {
            available = false;
        }
        finally
        {
            if (defaultDevice is not null && Marshal.IsComObject(defaultDevice))
            {
                _ = Marshal.ReleaseComObject(defaultDevice);
            }
        }

        IReadOnlyList<AudioDeviceInfo> devices = EnumerateOutputDevices(enumerator, activeId);

        PublishSnapshot(new AudioSnapshot(
            IsAvailable: available,
            VolumeScalar: Math.Clamp(volumeScalar, 0f, 1f),
            IsMuted: isMuted,
            ActiveDeviceId: activeId,
            ActiveDeviceName: activeName,
            OutputDevices: devices));
    }

    private void RefreshVolumeStateOnly()
    {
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
            if (volume.GetMasterVolumeLevelScalar(out float scalar) == 0 && volume.GetMute(out bool muted) == 0)
            {
                AudioSnapshot next;
                lock (_gate)
                {
                    next = _current with
                    {
                        VolumeScalar = Math.Clamp(scalar, 0f, 1f),
                        IsMuted = muted,
                    };
                }

                PublishSnapshot(next);
            }
        }
        catch (COMException)
        {
            // Ignore transient unplug errors; IMMNotificationClient will rebind.
        }
    }

    private void ApplyVolumeNotification(float masterVolume, bool isMuted)
    {
        AudioSnapshot next;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            next = _current with
            {
                VolumeScalar = Math.Clamp(masterVolume, 0f, 1f),
                IsMuted = isMuted,
            };
        }

        PublishSnapshot(next);
    }

    private static List<AudioDeviceInfo> EnumerateOutputDevices(IMMDeviceEnumerator enumerator, string defaultDeviceId)
    {
        List<AudioDeviceInfo> results = [];
        IMMDeviceCollection? collection = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out collection) != 0 || collection is null)
            {
                return results;
            }

            if (collection.GetCount(out uint count) != 0)
            {
                return results;
            }

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device is null)
                    {
                        continue;
                    }

                    if (device.GetId(out string? id) != 0 || string.IsNullOrEmpty(id))
                    {
                        continue;
                    }

                    string name = ReadFriendlyName(device);
                    bool isDefault = string.Equals(id, defaultDeviceId, StringComparison.OrdinalIgnoreCase);
                    results.Add(new AudioDeviceInfo(id, name, isDefault));
                }
                finally
                {
                    if (device is not null && Marshal.IsComObject(device))
                    {
                        _ = Marshal.ReleaseComObject(device);
                    }
                }
            }
        }
        catch (COMException)
        {
            // Return whatever devices succeeded.
        }
        finally
        {
            if (collection is not null && Marshal.IsComObject(collection))
            {
                _ = Marshal.ReleaseComObject(collection);
            }
        }

        return results;
    }

    private static string ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        PropVariant pv = default;
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null)
            {
                return "Audio Device";
            }

            PropertyKey key = s_pkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out pv) == 0 && pv.vt == 31 && pv.pwszVal != 0)
            {
                return Marshal.PtrToStringUni(pv.pwszVal) ?? "Audio Device";
            }
        }
        catch (COMException)
        {
            return "Audio Device";
        }
        finally
        {
            _ = NativeOle32.PropVariantClear(ref pv);
            if (store is not null && Marshal.IsComObject(store))
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }

        return "Audio Device";
    }

    private void ReleaseEndpointVolume()
    {
        IAudioEndpointVolume? old;
        lock (_gate)
        {
            old = _endpointVolume;
            _endpointVolume = null;
        }

        if (old is not null)
        {
            try
            {
                _ = old.UnregisterControlChangeNotify(_volumeCallback);
            }
            catch (COMException)
            {
                // Ignore if device is already gone.
            }
            finally
            {
                if (Marshal.IsComObject(old))
                {
                    _ = Marshal.ReleaseComObject(old);
                }
            }
        }
    }

    private void PublishSnapshot(AudioSnapshot next)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            changed = !SnapshotsEqual(_current, next);
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private static bool SnapshotsEqual(AudioSnapshot a, AudioSnapshot b)
    {
        if (a.IsAvailable != b.IsAvailable
            || a.IsMuted != b.IsMuted
            || MathF.Abs(a.VolumeScalar - b.VolumeScalar) > 0.001f
            || !string.Equals(a.ActiveDeviceId, b.ActiveDeviceId, StringComparison.Ordinal)
            || !string.Equals(a.ActiveDeviceName, b.ActiveDeviceName, StringComparison.Ordinal)
            || a.OutputDevices.Count != b.OutputDevices.Count)
        {
            return false;
        }

        for (int i = 0; i < a.OutputDevices.Count; i++)
        {
            if (a.OutputDevices[i] != b.OutputDevices[i])
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        IMMDeviceEnumerator? enumerator;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            enumerator = _enumerator;
            _enumerator = null;
        }

        ReleaseEndpointVolume();

        if (enumerator is not null)
        {
            try
            {
                _ = enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch (COMException)
            {
                // Ignore teardown COM error.
            }
            finally
            {
                if (Marshal.IsComObject(enumerator))
                {
                    _ = Marshal.ReleaseComObject(enumerator);
                }
            }
        }
    }

    private sealed class NotificationClient(Win32AudioService owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
        {
            owner.RebindDefaultEndpointAndRefresh();
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            owner.RebindDefaultEndpointAndRefresh();
            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            owner.RebindDefaultEndpointAndRefresh();
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
        {
            if (flow == DataFlowRender && role == RoleMultimedia)
            {
                owner.RebindDefaultEndpointAndRefresh();
            }

            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) => 0;
    }

    private sealed class VolumeCallback(Win32AudioService owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint pNotify)
        {
            if (pNotify == 0)
            {
                return 0;
            }

            unsafe
            {
                byte* ptr = (byte*)pNotify;
                // AUDIO_VOLUME_NOTIFICATION_DATA: Guid(16) + BOOL bMuted(4) + float fMasterVolume(4)
                bool muted = *(int*)(ptr + 16) != 0;
                float masterVolume = *(float*)(ptr + 20);
                owner.ApplyVolumeNotification(masterVolume, muted);
            }

            return 0;
        }
    }

    private static partial class NativeOle32
    {
        [LibraryImport("ole32.dll")]
        internal static partial int PropVariantClear(ref PropVariant pvar);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort vt;

        [FieldOffset(8)]
        public nint pwszVal;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection? ppDevices);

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
        [PreserveSig]
        int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);

        [PreserveSig]
        int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

        [PreserveSig]
        int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

        [PreserveSig]
        int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);

        [PreserveSig]
        int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice? ppDevice);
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
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);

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

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant pv);

        [PreserveSig]
        int Commit();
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

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig]
        int GetMixFormat(nint a, nint b);

        [PreserveSig]
        int GetDeviceFormat(nint a, int b, nint c);

        [PreserveSig]
        int ResetDeviceFormat(nint a);

        [PreserveSig]
        int SetDeviceFormat(nint a, nint b, nint c);

        [PreserveSig]
        int GetProcessingPeriod(nint a, int b, nint c, nint d);

        [PreserveSig]
        int SetProcessingPeriod(nint a, nint b);

        [PreserveSig]
        int GetShareMode(nint a, nint b);

        [PreserveSig]
        int SetShareMode(nint a, nint b);

        [PreserveSig]
        int GetPropertyValue(nint a, int b, nint c, nint d);

        [PreserveSig]
        int SetPropertyValue(nint a, int b, nint c, nint d);

        [PreserveSig]
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int role);

        [PreserveSig]
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int bVisible);
    }
}
