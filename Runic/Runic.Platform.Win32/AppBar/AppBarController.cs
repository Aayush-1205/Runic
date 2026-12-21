using System.Globalization;
using System.IO;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.AppBar;

/// <summary>
/// Manages optional SHAppBarMessage top-edge screen reservations with guaranteed
/// ABM_REMOVE cleanup across normal exit, crash guards, WM_ENDSESSION, and stale-handle recovery.
/// </summary>
public sealed class AppBarController : IAppBarCleanupGuard
{
    public const uint AppBarCallbackMessage = PInvoke.WM_APP + 0x120;
    public const uint AbnPosChanged = 0x0000001;

    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmQueryPos = 0x00000002;
    private const uint AbmSetPos = 0x00000003;
    private const uint AbeTop = 1;

    private readonly Lock _gate = new();
    private readonly Dictionary<nint, AppBarEntry> _entries = [];
    private readonly string _stateFilePath;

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

        lock (_gate)
        {
            if (!_entries.ContainsKey(hwndHandle))
            {
                unsafe
                {
                    APPBARDATA newData = new()
                    {
                        cbSize = (uint)sizeof(APPBARDATA),
                        hWnd = hwnd,
                        uCallbackMessage = AppBarCallbackMessage,
                    };

                    _ = PInvoke.SHAppBarMessage(AbmNew, &newData);
                }

                _entries[hwndHandle] = new AppBarEntry(hwndHandle, monitor.MonitorBounds, clampedThickness);
                PersistStateMarkerLocked();
            }
            else
            {
                _entries[hwndHandle] = new AppBarEntry(hwndHandle, monitor.MonitorBounds, clampedThickness);
            }

            return ApplyTopPosition(hwnd, monitor.MonitorBounds, clampedThickness);
        }
    }

    public RectI? HandlePositionChanged(nint hwndHandle, MonitorSnapshot monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        lock (_gate)
        {
            if (!_entries.TryGetValue(hwndHandle, out AppBarEntry entry))
            {
                return null;
            }

            AppBarEntry updated = entry with { MonitorBounds = monitor.MonitorBounds };
            _entries[hwndHandle] = updated;
            return ApplyTopPosition(new HWND(hwndHandle), updated.MonitorBounds, updated.ThicknessPx);
        }
    }

    public void Unregister(nint hwndHandle)
    {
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

    private static unsafe RectI ApplyTopPosition(HWND hwnd, RectI monitorBounds, int thicknessPx)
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

        // Keep requested thickness after Explorer adjusts top edge around any existing bars.
        data.rc.bottom = data.rc.top + thicknessPx;

        _ = PInvoke.SHAppBarMessage(AbmSetPos, &data);

        return new RectI(
            data.rc.left,
            data.rc.top,
            Math.Max(1, data.rc.right - data.rc.left),
            Math.Max(1, data.rc.bottom - data.rc.top));
    }

    private static unsafe void SendRemoveSafe(HWND hwnd)
    {
        try
        {
            APPBARDATA removeData = new()
            {
                cbSize = (uint)sizeof(APPBARDATA),
                hWnd = hwnd,
            };

            _ = PInvoke.SHAppBarMessage(AbmRemove, &removeData);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Never throw from shutdown/crash cleanup guards.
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
        catch (IOException)
        {
            // Non-fatal recovery check.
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
        catch (IOException)
        {
            // Non-fatal marker persistence.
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
        catch (IOException)
        {
            // Ignore cleanup lock contention.
        }
    }

    private readonly record struct AppBarEntry(nint Hwnd, RectI MonitorBounds, int ThicknessPx);
}
