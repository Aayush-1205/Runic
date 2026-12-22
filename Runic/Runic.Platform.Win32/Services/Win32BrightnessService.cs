using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-friendly display brightness controller supporting:
/// 1) Internal laptop panels via WMI (WmiMonitorBrightness / WmiMonitorBrightnessMethods)
/// 2) External DDC/CI monitors via dxva2.dll (GetMonitorBrightness / SetMonitorBrightness)
/// Fails gracefully to <see cref="BrightnessSnapshot.Unsupported"/> on unsupported displays.
/// </summary>
public sealed partial class Win32BrightnessService : IBrightnessService
{
    private const uint MonitorDefaultToPrimary = 1;

    private readonly Lock _gate = new();
    private readonly Timer _writeDebounceTimer;
    private BrightnessSnapshot _current = BrightnessSnapshot.Unsupported;
    private int _pendingWritePercent = -1;
    private bool _started;
    private bool _disposed;

    public BrightnessSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<BrightnessSnapshot>? Changed;

    public Win32BrightnessService()
    {
        _writeDebounceTimer = new Timer(OnWriteDebounceTick, null, Timeout.Infinite, Timeout.Infinite);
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

        Refresh();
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

            BrightnessSnapshot next = ReadWmiBrightness() ?? ReadDdcBrightness() ?? BrightnessSnapshot.Unsupported;
            Publish(next);
        });
    }

    public void SetBrightness(int percentage)
    {
        if (_disposed)
        {
            return;
        }

        int clamped = Math.Clamp(percentage, 0, 100);
        BrightnessSnapshot optimistic;
        lock (_gate)
        {
            if (!_current.IsSupported)
            {
                return;
            }

            _pendingWritePercent = clamped;
            optimistic = _current with { Percentage = clamped };
            _current = optimistic;
            _ = _writeDebounceTimer.Change(40, Timeout.Infinite);
        }

        Changed?.Invoke(this, optimistic);
    }

    private void OnWriteDebounceTick(object? state)
    {
        int target;
        string source;
        lock (_gate)
        {
            if (_disposed || _pendingWritePercent < 0)
            {
                return;
            }

            target = _pendingWritePercent;
            source = _current.Source;
            _pendingWritePercent = -1;
        }

        bool ok = string.Equals(source, "WMI", StringComparison.Ordinal)
            ? TryWriteWmiBrightness(target)
            : TryWriteDdcBrightness(target);

        if (!ok)
        {
            // Fallback attempt across the alternate backend once.
            _ = string.Equals(source, "WMI", StringComparison.Ordinal)
                ? TryWriteDdcBrightness(target)
                : TryWriteWmiBrightness(target);
        }
    }

    private void Publish(BrightnessSnapshot next)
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

    private static BrightnessSnapshot? ReadWmiBrightness()
    {
        object? locator = null;
        object? services = null;
        object? results = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return null;
            }

            locator = Activator.CreateInstance(locatorType);
            if (locator is null)
            {
                return null;
            }

            services = locatorType.InvokeMember(
                "ConnectServer",
                BindingFlags.InvokeMethod,
                null,
                locator,
                [".", @"root\WMI"],
                CultureInfo.InvariantCulture);
            if (services is null)
            {
                return null;
            }

            results = services.GetType().InvokeMember(
                "ExecQuery",
                BindingFlags.InvokeMethod,
                null,
                services,
                ["SELECT CurrentBrightness FROM WmiMonitorBrightness"],
                CultureInfo.InvariantCulture);
            if (results is not System.Collections.IEnumerable enumerable)
            {
                return null;
            }

            foreach (object? item in enumerable)
            {
                if (item is null)
                {
                    continue;
                }

                try
                {
                    object? rawVal = item.GetType().InvokeMember(
                        "CurrentBrightness",
                        BindingFlags.GetProperty,
                        null,
                        item,
                        null,
                        CultureInfo.InvariantCulture);
                    if (rawVal is not null)
                    {
                        int pct = Math.Clamp(Convert.ToInt32(rawVal, CultureInfo.InvariantCulture), 0, 100);
                        return new BrightnessSnapshot(true, pct, "WMI");
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(item))
                    {
                        _ = Marshal.ReleaseComObject(item);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MissingMethodException or InvalidCastException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
        finally
        {
            ReleaseComSafe(results);
            ReleaseComSafe(services);
            ReleaseComSafe(locator);
        }

        return null;
    }

    private static bool TryWriteWmiBrightness(int percentage)
    {
        object? locator = null;
        object? services = null;
        object? results = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return false;
            }

            locator = Activator.CreateInstance(locatorType);
            if (locator is null)
            {
                return false;
            }

            services = locatorType.InvokeMember(
                "ConnectServer",
                BindingFlags.InvokeMethod,
                null,
                locator,
                [".", @"root\WMI"],
                CultureInfo.InvariantCulture);
            if (services is null)
            {
                return false;
            }

            results = services.GetType().InvokeMember(
                "ExecQuery",
                BindingFlags.InvokeMethod,
                null,
                services,
                ["SELECT * FROM WmiMonitorBrightnessMethods"],
                CultureInfo.InvariantCulture);
            if (results is not System.Collections.IEnumerable enumerable)
            {
                return false;
            }

            bool wroteAny = false;
            byte level = (byte)Math.Clamp(percentage, 0, 100);
            foreach (object? item in enumerable)
            {
                if (item is null)
                {
                    continue;
                }

                try
                {
                    _ = item.GetType().InvokeMember(
                        "WmiSetBrightness",
                        BindingFlags.InvokeMethod,
                        null,
                        item,
                        [(uint)0, level],
                        CultureInfo.InvariantCulture);
                    wroteAny = true;
                }
                finally
                {
                    if (Marshal.IsComObject(item))
                    {
                        _ = Marshal.ReleaseComObject(item);
                    }
                }
            }

            return wroteAny;
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MissingMethodException or InvalidCastException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ReleaseComSafe(results);
            ReleaseComSafe(services);
            ReleaseComSafe(locator);
        }
    }

    private static BrightnessSnapshot? ReadDdcBrightness()
    {
        try
        {
            POINT pt = default;
            nint hMonitor = NativeMethods.MonitorFromPoint(pt, MonitorDefaultToPrimary);
            if (hMonitor == 0)
            {
                return null;
            }

            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return null;
            }

            PHYSICAL_MONITOR[] monitors = new PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return null;
            }

            try
            {
                for (int i = 0; i < monitors.Length; i++)
                {
                    if (NativeMethods.GetMonitorBrightness(monitors[i].hPhysicalMonitor, out uint min, out uint cur, out uint max)
                        && max > min)
                    {
                        int pct = Math.Clamp((int)Math.Round(((cur - min) * 100d) / (max - min)), 0, 100);
                        return new BrightnessSnapshot(true, pct, "DDC/CI");
                    }
                }
            }
            finally
            {
                _ = NativeMethods.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            return null;
        }

        return null;
    }

    private static bool TryWriteDdcBrightness(int percentage)
    {
        try
        {
            POINT pt = default;
            nint hMonitor = NativeMethods.MonitorFromPoint(pt, MonitorDefaultToPrimary);
            if (hMonitor == 0)
            {
                return false;
            }

            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return false;
            }

            PHYSICAL_MONITOR[] monitors = new PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return false;
            }

            try
            {
                bool wroteAny = false;
                for (int i = 0; i < monitors.Length; i++)
                {
                    if (NativeMethods.GetMonitorBrightness(monitors[i].hPhysicalMonitor, out uint min, out _, out uint max)
                        && max > min)
                    {
                        uint target = min + (uint)Math.Round((Math.Clamp(percentage, 0, 100) / 100d) * (max - min));
                        if (NativeMethods.SetMonitorBrightness(monitors[i].hPhysicalMonitor, target))
                        {
                            wroteAny = true;
                        }
                    }
                }

                return wroteAny;
            }
            finally
            {
                _ = NativeMethods.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            return false;
        }
    }

    private static void ReleaseComSafe(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            _ = Marshal.ReleaseComObject(comObj);
        }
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

        _writeDebounceTimer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        public fixed char szPhysicalMonitorDescription[128];
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll")]
        internal static partial nint MonitorFromPoint(POINT pt, uint dwFlags);

        [LibraryImport("dxva2.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [LibraryImport("dxva2.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [LibraryImport("dxva2.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [LibraryImport("dxva2.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [LibraryImport("dxva2.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);
    }
}
