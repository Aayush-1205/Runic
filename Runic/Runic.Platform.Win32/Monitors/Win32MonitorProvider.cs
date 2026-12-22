using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.Monitors;

/// <summary>
/// Enumerates Windows monitors with Per-Monitor V2 effective DPI, work areas,
/// and current display refresh rates via Win32 interop.
/// </summary>
public sealed class Win32MonitorProvider : IMonitorProvider
{
    private const uint MonitorInfoFlagPrimary = 0x00000001;
    private static readonly Lock s_enumGate = new();
    private static List<MonitorSnapshot>? s_enumResults;

    public IReadOnlyList<MonitorSnapshot> GetMonitors()
    {
        lock (s_enumGate)
        {
            List<MonitorSnapshot> results = [];
            s_enumResults = results;

            try
            {
                unsafe
                {
                    _ = PInvoke.EnumDisplayMonitors(HDC.Null, null, &EnumMonitorCallback, default);
                }
            }
            finally
            {
                s_enumResults = null;
            }

            if (results.Count == 0)
            {
                results.Add(CreateFallbackPrimary());
            }

            return results;
        }
    }

    public MonitorSnapshot GetPrimaryMonitor()
    {
        IReadOnlyList<MonitorSnapshot> monitors = GetMonitors();
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
            {
                return monitors[i];
            }
        }

        return monitors[0];
    }

    public MonitorSnapshot GetCursorMonitor()
    {
        unsafe
        {
            Point cursor = default;
            if (!PInvoke.GetCursorPos(&cursor))
            {
                return GetPrimaryMonitor();
            }

            HMONITOR hMon = PInvoke.MonitorFromPoint(cursor, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
            if (!hMon.IsNull)
            {
                MonitorSnapshot? snapshot = ReadMonitorSnapshot(hMon);
                if (snapshot is not null)
                {
                    return snapshot;
                }
            }
        }

        return GetPrimaryMonitor();
    }

    public IReadOnlyList<MonitorSnapshot> ResolveTargets(MonitorTargetMode mode) => mode switch
    {
        MonitorTargetMode.AllMonitors => GetMonitors(),
        MonitorTargetMode.ActiveCursor => [GetCursorMonitor()],
        _ => [GetPrimaryMonitor()],
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe BOOL EnumMonitorCallback(HMONITOR hMonitor, HDC hdcMonitor, RECT* lprcMonitor, LPARAM dwData)
    {
        try
        {
            List<MonitorSnapshot>? results = s_enumResults;
            if (results is not null)
            {
                MonitorSnapshot? snapshot = ReadMonitorSnapshot(hMonitor);
                if (snapshot is not null)
                {
                    results.Add(snapshot);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("Win32MonitorProvider.EnumMonitorCallback", "Unhandled exception enumerating monitor.", ex);
        }

        return true;
    }

    private static unsafe MonitorSnapshot? ReadMonitorSnapshot(HMONITOR hMonitor)
    {
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);

        if (!PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&info))
        {
            return null;
        }

        ReadOnlySpan<char> deviceSpan = info.szDevice.AsSpan();
        int nullIdx = deviceSpan.IndexOf('\0');
        string deviceName = nullIdx >= 0 ? new string(deviceSpan[..nullIdx]) : new string(deviceSpan);
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            deviceName = "DISPLAY";
        }

        RectI bounds = ToRectI(info.monitorInfo.rcMonitor);
        RectI workArea = ToRectI(info.monitorInfo.rcWork);
        bool isPrimary = (info.monitorInfo.dwFlags & MonitorInfoFlagPrimary) != 0;

        float dpiScale = 1.0f;
        uint dpiX = 96;
        uint dpiY = 96;
        if (PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &dpiX, &dpiY).Succeeded && dpiX > 0)
        {
            dpiScale = dpiX / 96.0f;
        }

        int refreshHz = ReadRefreshRateHz(deviceName);

        return new MonitorSnapshot(
            (nint)hMonitor.Value,
            deviceName,
            isPrimary,
            bounds,
            workArea,
            dpiScale,
            refreshHz);
    }

    private static unsafe int ReadRefreshRateHz(string deviceName)
    {
        DEVMODEW devMode = default;
        devMode.dmSize = (ushort)sizeof(DEVMODEW);

        fixed (char* ptr = deviceName)
        {
            if (PInvoke.EnumDisplaySettings(new PCWSTR(ptr), ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, &devMode))
            {
                uint freq = devMode.dmDisplayFrequency;
                if (freq is >= 24 and <= 1000)
                {
                    return (int)freq;
                }
            }
        }

        return 60;
    }

    private static RectI ToRectI(RECT rc) =>
        new(rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top);

    private static MonitorSnapshot CreateFallbackPrimary() =>
        new(0, "PRIMARY", true, new RectI(0, 0, 1920, 1080), new RectI(0, 0, 1920, 1040), 1.0f, 60);
}
