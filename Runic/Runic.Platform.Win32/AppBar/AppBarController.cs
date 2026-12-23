using System.Globalization;
using System.IO;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Platform.Win32.Diagnostics;

namespace Runic.Platform.Win32.AppBar;

/// <summary>
/// Manages SHAppBarMessage top-edge screen reservations with a RegisterWindowMessageW
/// callback, DPI-aware physical band clamping, NativeFaultLog diagnostics, and guaranteed
/// ABM_REMOVE cleanup across exit, WM_DESTROY, WM_ENDSESSION, and stale-handle recovery.
/// </summary>
public sealed class AppBarController : IAppBarCleanupGuard
{
    public const uint AbnPosChanged = 0x0000001;

    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmQueryPos = 0x00000002;
    private const uint AbmSetPos = 0x00000003;
    private const uint AbeTop = 1;
    private const uint FallbackCallbackMessage = PInvoke.WM_APP + 0x120;
    private const string CallbackMessageName = "Runic.AppBar.Callback";

    private static uint s_callbackMessage;

    private readonly Lock _gate = new();
    private readonly Dictionary<nint, AppBarEntry> _entries = [];
    private readonly string _stateFilePath;
    private bool _inPositionChange;

    /// <summary>
    /// Gets the unique Win32 callback message registered via RegisterWindowMessageW
    /// for SHAppBarMessage notifications (falls back to WM_APP+0x120 if unavailable).
    /// </summary>
    public static uint AppBarCallbackMessage
    {
        get
        {
            uint existing = Volatile.Read(ref s_callbackMessage);
            if (existing != 0)
            {
                return existing;
            }

            uint registered = RegisterCallbackMessageSafe();
            _ = Interlocked.CompareExchange(ref s_callbackMessage, registered, 0);
            return Volatile.Read(ref s_callbackMessage);
        }
    }

    public AppBarController()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic", "appbar.state"))
    {
    }

    public AppBarController(string stateFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateFilePath);
        _stateFilePath = stateFilePath;
        CleanupStaleReservationsFromMarker();
    }

    public RectI RegisterOrUpdateTopEdge(nint hwndHandle, MonitorSnapshot monitor, int thicknessPx)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        int clampedThickness = Math.Max(1, thicknessPx);
        HWND hwnd = new(hwndHandle);
        RectI fallback = new(
            monitor.MonitorBounds.X,
            monitor.MonitorBounds.Y,
            Math.Max(1, monitor.MonitorBounds.Width),
            clampedThickness);

        if (hwnd.IsNull || !PInvoke.IsWindow(hwnd))
        {
            NativeFaultLog.Report("AppBarController.RegisterOrUpdateTopEdge", "Skipping AppBar registration for invalid HWND.");
            return fallback;
        }

        lock (_gate)
        {
            bool existed = _entries.TryGetValue(hwndHandle, out AppBarEntry existing);
            if (existed
                && existing.MonitorBounds == monitor.MonitorBounds
                && existing.ThicknessPx == clampedThickness
                && !existing.LastReserved.IsEmpty)
            {
                return existing.LastReserved;
            }

            if (!existed)
            {
                bool registered = SendNewSafe(hwnd);
                if (!registered)
                {
                    return fallback;
                }
            }

            RectI reserved = ApplyTopPosition(hwnd, monitor.MonitorBounds, clampedThickness);
            _entries[hwndHandle] = new AppBarEntry(hwndHandle, monitor.MonitorBounds, clampedThickness, reserved);
            if (!existed)
            {
                PersistStateMarkerLocked();
            }

            return reserved;
        }
    }

    public RectI? HandlePositionChanged(nint hwndHandle, MonitorSnapshot monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        lock (_gate)
        {
            if (_inPositionChange || !_entries.TryGetValue(hwndHandle, out AppBarEntry entry))
            {
                return null;
            }

            HWND hwnd = new(hwndHandle);
            if (hwnd.IsNull || !PInvoke.IsWindow(hwnd))
            {
                _ = _entries.Remove(hwndHandle);
                PersistStateMarkerLocked();
                return null;
            }

            _inPositionChange = true;
            try
            {
                RectI reserved = ApplyTopPosition(hwnd, monitor.MonitorBounds, entry.ThicknessPx);
                bool changed = reserved != entry.LastReserved || monitor.MonitorBounds != entry.MonitorBounds;
                _entries[hwndHandle] = entry with
                {
                    MonitorBounds = monitor.MonitorBounds,
                    LastReserved = reserved,
                };
                return changed ? reserved : null;
            }
            finally
            {
                _inPositionChange = false;
            }
        }
    }

    public void Unregister(nint hwndHandle)
    {
        if (hwndHandle == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_entries.Remove(hwndHandle))
            {
                return;
            }

            SendRemoveSafe(new HWND(hwndHandle));
            PersistStateMarkerLocked();
        }
    }

    public void UnregisterAllSafe()
    {
        List<nint> handles;
        lock (_gate)
        {
            if (_entries.Count == 0)
            {
                DeleteStateMarkerSafe();
                return;
            }

            handles = [.. _entries.Keys];
            _entries.Clear();
        }

        foreach (nint handle in handles)
        {
            SendRemoveSafe(new HWND(handle));
        }

        DeleteStateMarkerSafe();
    }

    private static uint RegisterCallbackMessageSafe()
    {
        try
        {
            unsafe
            {
                fixed (char* msgName = CallbackMessageName)
                {
                    uint msg = PInvoke.RegisterWindowMessage(new PCWSTR(msgName));
                    if (msg != 0)
                    {
                        return msg;
                    }
                }
            }

            NativeFaultLog.Report("AppBarController.RegisterCallbackMessage", "RegisterWindowMessageW returned 0; using WM_APP fallback.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("AppBarController.RegisterCallbackMessage", "RegisterWindowMessageW threw; using WM_APP fallback.", ex);
        }

        return FallbackCallbackMessage;
    }

    private static unsafe bool SendNewSafe(HWND hwnd)
    {
        try
        {
            APPBARDATA newData = new()
            {
                cbSize = (uint)sizeof(APPBARDATA),
                hWnd = hwnd,
                uCallbackMessage = AppBarCallbackMessage,
            };

            nuint result = PInvoke.SHAppBarMessage(AbmNew, &newData);
            if (result == 0)
            {
                NativeFaultLog.Report(
                    "AppBarController.ABM_NEW",
                    string.Create(CultureInfo.InvariantCulture, $"SHAppBarMessage(ABM_NEW) returned 0 for HWND 0x{(long)(nint)hwnd.Value:X}."));
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("AppBarController.ABM_NEW", "SHAppBarMessage(ABM_NEW) failed.", ex);
            return false;
        }
    }

    private static unsafe RectI ApplyTopPosition(HWND hwnd, RectI monitorBounds, int thicknessPx)
    {
        RectI fallback = new(
            monitorBounds.X,
            monitorBounds.Y,
            Math.Max(1, monitorBounds.Width),
            thicknessPx);

        try
        {
            APPBARDATA data = new()
            {
                cbSize = (uint)sizeof(APPBARDATA),
                hWnd = hwnd,
                uEdge = AbeTop,
                rc = new RECT
                {
                    left = monitorBounds.X,
                    top = monitorBounds.Y,
                    right = monitorBounds.Right,
                    bottom = monitorBounds.Y + thicknessPx,
                },
            };

            _ = PInvoke.SHAppBarMessage(AbmQueryPos, &data);

            // Re-clamp bottom after Explorer shifts top edge around existing bars so thickness stays exact.
            data.rc.left = monitorBounds.X;
            data.rc.right = monitorBounds.Right;
            data.rc.bottom = data.rc.top + thicknessPx;

            _ = PInvoke.SHAppBarMessage(AbmSetPos, &data);

            int width = data.rc.right - data.rc.left;
            int height = data.rc.bottom - data.rc.top;
            if (width <= 0 || height <= 0)
            {
                NativeFaultLog.Report(
                    "AppBarController.ApplyTopPosition",
                    string.Create(CultureInfo.InvariantCulture, $"SHAppBarMessage(ABM_SETPOS) returned empty rect ({data.rc.left},{data.rc.top},{data.rc.right},{data.rc.bottom}); using fallback."));
                return fallback;
            }

            return new RectI(data.rc.left, data.rc.top, width, height);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("AppBarController.ApplyTopPosition", "SHAppBarMessage(ABM_QUERYPOS/ABM_SETPOS) failed.", ex);
            return fallback;
        }
    }

    private static unsafe void SendRemoveSafe(HWND hwnd)
    {
        try
        {
            if (hwnd.IsNull || !PInvoke.IsWindow(hwnd))
            {
                return;
            }

            APPBARDATA removeData = new()
            {
                cbSize = (uint)sizeof(APPBARDATA),
                hWnd = hwnd,
            };

            _ = PInvoke.SHAppBarMessage(AbmRemove, &removeData);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            NativeFaultLog.Report("AppBarController.ABM_REMOVE", "SHAppBarMessage(ABM_REMOVE) failed during cleanup.", ex);
        }
    }

    private void CleanupStaleReservationsFromMarker()
    {
        try
        {
            if (!File.Exists(_stateFilePath))
            {
                return;
            }

            string[] lines = File.ReadAllLines(_stateFilePath);
            foreach (string line in lines)
            {
                if (long.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long raw) && raw != 0)
                {
                    HWND stale = new((nint)raw);
                    SendRemoveSafe(stale);
                }
            }

            DeleteStateMarkerSafe();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NativeFaultLog.Report("AppBarController.CleanupStale", "Failed reading stale appbar.state marker.", ex);
        }
    }

    private void PersistStateMarkerLocked()
    {
        try
        {
            if (_entries.Count == 0)
            {
                DeleteStateMarkerSafe();
                return;
            }

            string? dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            IEnumerable<string> serialized = _entries.Keys.Select(k =>
                ((long)k).ToString(CultureInfo.InvariantCulture));
            File.WriteAllLines(_stateFilePath, serialized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NativeFaultLog.Report("AppBarController.PersistState", "Failed writing appbar.state marker.", ex);
        }
    }

    private void DeleteStateMarkerSafe()
    {
        try
        {
            if (File.Exists(_stateFilePath))
            {
                File.Delete(_stateFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore cleanup lock contention.
        }
    }

    private readonly record struct AppBarEntry(nint Hwnd, RectI MonitorBounds, int ThicknessPx, RectI LastReserved);
}
