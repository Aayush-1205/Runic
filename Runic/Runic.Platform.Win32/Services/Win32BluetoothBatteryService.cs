using System.Globalization;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Lightweight Bluetooth &amp; BLE device battery reader using cfgmgr32.dll PnP properties
/// (DEVPKEY_Bluetooth_Battery). Runs on a background low-frequency timer (paused when suspended)
/// and raises deduped connect/low-battery alerts for headphones, mice, and controllers.
/// </summary>
public sealed partial class Win32BluetoothBatteryService : IBluetoothBatteryService
{
    private const uint CrSuccess = 0;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;
    private const uint DevPropTypeByte = 0x00000003;
    private const uint DevPropTypeString = 0x00000012;
    private static readonly TimeSpan InitialScanDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);

    private static readonly DevPropKey s_pkeyBtBattery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    private static readonly DevPropKey s_pkeyName = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);

    private readonly Lock _gate = new();
    private readonly Timer _refreshTimer;
    private readonly HashSet<string> _knownConnectedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lowBatteryAlertedIds = new(StringComparer.OrdinalIgnoreCase);

    private BluetoothBatterySnapshot _current = BluetoothBatterySnapshot.Empty;
    private int _lowBatteryThreshold = 20;
    private bool _hasInitialScan;
    private bool _suspended;
    private bool _started;
    private bool _disposed;

    public BluetoothBatterySnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public int LowBatteryThresholdPercent
    {
        get
        {
            lock (_gate)
            {
                return _lowBatteryThreshold;
            }
        }
        set
        {
            lock (_gate)
            {
                _lowBatteryThreshold = Math.Clamp(value, 5, 50);
            }
        }
    }

    public event EventHandler<BluetoothBatterySnapshot>? Changed;
    public event Action<BluetoothBatteryDevice, string>? DeviceAlert;

    public Win32BluetoothBatteryService()
    {
        _refreshTimer = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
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
            if (!_suspended)
            {
                _ = _refreshTimer.Change(InitialScanDelay, RefreshInterval);
            }
        }
    }

    public void SetSuspended(bool suspended)
    {
        lock (_gate)
        {
            if (_disposed || _suspended == suspended)
            {
                return;
            }

            _suspended = suspended;
            if (_started)
            {
                _ = _refreshTimer.Change(
                    suspended ? Timeout.InfiniteTimeSpan : RefreshInterval,
                    suspended ? Timeout.InfiniteTimeSpan : RefreshInterval);
            }
        }
    }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            if (_disposed)
            {
                return;
            }

            List<BluetoothBatteryDevice> devices = EnumerateBluetoothBatteryDevices();
            BluetoothBatterySnapshot next = new(devices, DateTimeOffset.UtcNow);
            List<(BluetoothBatteryDevice Device, string Message)> alertsToEmit = [];
            bool changed;

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                changed = !AreListsEqual(_current.Devices, devices);
                _current = next;

                HashSet<string> currentIds = new(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < devices.Count; i++)
                {
                    BluetoothBatteryDevice dev = devices[i];
                    _ = currentIds.Add(dev.Id);

                    if (_hasInitialScan && !_knownConnectedIds.Contains(dev.Id))
                    {
                        alertsToEmit.Add((dev, string.Create(CultureInfo.InvariantCulture, $"Connected · {dev.BatteryPercent}%")));
                    }

                    if (dev.BatteryPercent <= _lowBatteryThreshold)
                    {
                        if (_lowBatteryAlertedIds.Add(dev.Id))
                        {
                            alertsToEmit.Add((dev, string.Create(CultureInfo.InvariantCulture, $"Low battery · {dev.BatteryPercent}%")));
                        }
                    }
                    else
                    {
                        _ = _lowBatteryAlertedIds.Remove(dev.Id);
                    }
                }

                _knownConnectedIds.Clear();
                foreach (string id in currentIds)
                {
                    _ = _knownConnectedIds.Add(id);
                }

                _hasInitialScan = true;
            }

            if (changed)
            {
                Changed?.Invoke(this, next);
            }

            for (int i = 0; i < alertsToEmit.Count; i++)
            {
                DeviceAlert?.Invoke(alertsToEmit[i].Device, alertsToEmit[i].Message);
            }
        });
    }

    private static List<BluetoothBatteryDevice> EnumerateBluetoothBatteryDevices()
    {
        List<BluetoothBatteryDevice> result = [];
        try
        {
            if (NativeMethods.CM_Get_Device_ID_List_SizeW(out uint charCount, null, CmGetIdListFilterPresent) != CrSuccess
                || charCount == 0
                || charCount > 4_194_304)
            {
                return result;
            }

            char[] multiSz = new char[charCount];
            if (NativeMethods.CM_Get_Device_ID_ListW(null, multiSz, charCount, CmGetIdListFilterPresent) != CrSuccess)
            {
                return result;
            }

            HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
            int offset = 0;
            while (offset < multiSz.Length && multiSz[offset] != '\0')
            {
                int end = Array.IndexOf(multiSz, '\0', offset);
                if (end < 0)
                {
                    break;
                }

                string instanceId = new(multiSz, offset, end - offset);
                offset = end + 1;

                if (!instanceId.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase)
                    && !instanceId.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase)
                    && !instanceId.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (NativeMethods.CM_Locate_DevNodeW(out uint devInst, instanceId, CmLocateDevNodeNormal) != CrSuccess)
                {
                    continue;
                }

                if (!TryReadByteProperty(devInst, s_pkeyBtBattery, out byte battery))
                {
                    continue;
                }

                int pct = Math.Clamp((int)battery, 0, 100);
                string name = TryReadStringProperty(devInst, s_pkeyName) ?? "Bluetooth Device";
                if (!seenNames.Add(name))
                {
                    continue;
                }

                result.Add(new BluetoothBatteryDevice(instanceId, name, pct, IsConnected: true, InferCategory(name)));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or OverflowException)
        {
            return result;
        }

        return result;
    }

    private static bool TryReadByteProperty(uint devInst, DevPropKey key, out byte value)
    {
        value = 0;
        byte[] buffer = new byte[4];
        uint size = (uint)buffer.Length;
        uint propType = 0;
        uint cr = NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buffer, ref size, 0);
        if (cr == CrSuccess && propType == DevPropTypeByte && size >= 1)
        {
            value = buffer[0];
            return true;
        }

        return false;
    }

    private static string? TryReadStringProperty(uint devInst, DevPropKey key)
    {
        uint size = 0;
        uint propType = 0;
        _ = NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out propType, null, ref size, 0);
        if (size == 0 || size > 1024)
        {
            return null;
        }

        byte[] buffer = new byte[size];
        if (NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buffer, ref size, 0) != CrSuccess
            || propType != DevPropTypeString)
        {
            return null;
        }

        string text = System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string InferCategory(string name)
    {
        if (name.Contains("mouse", StringComparison.OrdinalIgnoreCase))
        {
            return "Mouse";
        }

        if (name.Contains("keyboard", StringComparison.OrdinalIgnoreCase))
        {
            return "Keyboard";
        }

        if (name.Contains("controller", StringComparison.OrdinalIgnoreCase)
            || name.Contains("gamepad", StringComparison.OrdinalIgnoreCase)
            || name.Contains("xbox", StringComparison.OrdinalIgnoreCase)
            || name.Contains("dualsense", StringComparison.OrdinalIgnoreCase))
        {
            return "Controller";
        }

        return "Audio";
    }

    private static bool AreListsEqual(IReadOnlyList<BluetoothBatteryDevice> a, List<BluetoothBatteryDevice> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _refreshTimer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

        [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] Buffer, uint BufferLen, uint ulFlags);

        [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [LibraryImport("cfgmgr32.dll")]
        internal static partial uint CM_Get_DevNode_PropertyW(
            uint dnDevInst,
            ref DevPropKey PropertyKey,
            out uint PropertyType,
            [Out] byte[]? PropertyBuffer,
            ref uint PropertyBufferSize,
            uint ulFlags);
    }
}
