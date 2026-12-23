using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.Hooks;

/// <summary>
/// Watches session lock/unlock (WTSRegisterSessionNotification), power suspend/resume
/// (WM_POWERBROADCAST), battery-saver transitions (GUID_POWER_SAVING_STATUS), and global
/// display/work-area broadcasts on an unshown top-level HWND running on the WPF UI thread.
/// </summary>
public sealed class SystemLifecycleWatcher : ISystemLifecycleWatcher
{
    private const string WindowClassName = "Runic.LifecycleHostWindow";
    private const uint NotifyForThisSession = 0;

    private const uint WmWtsSessionChange = 0x02B1;
    private const uint WtsSessionLock = 0x7;
    private const uint WtsSessionUnlock = 0x8;

    private const uint WmPowerBroadcast = 0x0218;
    private const uint PbtApmSuspend = 0x0004;
    private const uint PbtApmResumeSuspend = 0x0007;
    private const uint PbtApmResumeAutomatic = 0x0012;
    private const uint PbtPowerSettingChange = 0x8013;

    private const uint SpiSetWorkArea = 0x002F;
    private const uint SpiSetDeskWallpaper = 0x0014;

    private static readonly Guid s_powerSavingStatusGuid = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    private static readonly Guid s_acDcPowerSourceGuid = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
    private static readonly Guid s_batteryPercentageGuid = new("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");
    private static SystemLifecycleWatcher? s_instance;

    private readonly Lock _stateGate = new();
    private SystemPowerState _powerState = new(false, false, false);

    private HWND _hwnd;
    private HMODULE _module;
    private HPOWERNOTIFY _powerNotifyHandle;
    private HPOWERNOTIFY _acDcNotifyHandle;
    private HPOWERNOTIFY _batteryPctNotifyHandle;
    private bool _wtsRegistered;
    private bool _classRegistered;
    private bool _disposed;

    public event EventHandler<SystemPowerState>? PowerStateChanged;
    public event Action<OverlaySystemEventKind>? EnvironmentChanged;
    public event Action? BatteryStatusChanged;
    public event Action? WallpaperChanged;

    public SystemPowerState PowerState
    {
        get
        {
            lock (_stateGate)
            {
                return _powerState;
            }
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_hwnd.IsNull)
        {
            return;
        }

        s_instance = this;

        unsafe
        {
            _module = PInvoke.GetModuleHandle((PCWSTR)null);

            fixed (char* className = WindowClassName)
            {
                WNDCLASSEXW wc = new()
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WndProc,
                    hInstance = _module,
                    lpszClassName = new PCWSTR(className),
                };

                ushort atom = PInvoke.RegisterClassEx(&wc);
                if (atom == 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to register Runic lifecycle watcher window class.");
                }

                _classRegistered = true;

                // Top-level invisible HWND (not HWND_MESSAGE) receives power & session broadcasts reliably.
                _hwnd = PInvoke.CreateWindowEx(
                    WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE,
                    new PCWSTR(className),
                    new PCWSTR(className),
                    0,
                    0,
                    0,
                    0,
                    0,
                    HWND.Null,
                    HMENU.Null,
                    _module,
                    null);
            }

            if (_hwnd.IsNull)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Runic lifecycle watcher window.");
            }

            _wtsRegistered = PInvoke.WTSRegisterSessionNotification(_hwnd, NotifyForThisSession);

            Guid powerGuid = s_powerSavingStatusGuid;
            _powerNotifyHandle = PInvoke.RegisterPowerSettingNotification(
                new HANDLE(_hwnd.Value),
                &powerGuid,
                0);

            Guid acDcGuid = s_acDcPowerSourceGuid;
            _acDcNotifyHandle = PInvoke.RegisterPowerSettingNotification(
                new HANDLE(_hwnd.Value),
                &acDcGuid,
                0);

            Guid pctGuid = s_batteryPercentageGuid;
            _batteryPctNotifyHandle = PInvoke.RegisterPowerSettingNotification(
                new HANDLE(_hwnd.Value),
                &pctGuid,
                0);

            SYSTEM_POWER_STATUS sps = default;
            if (PInvoke.GetSystemPowerStatus(&sps))
            {
                bool batterySaver = sps.SystemStatusFlag != 0;
                lock (_stateGate)
                {
                    _powerState = _powerState with { IsBatterySaverActive = batterySaver };
                }
            }
        }
    }

    private void UpdatePowerState(Func<SystemPowerState, SystemPowerState> transform)
    {
        SystemPowerState next;
        bool changed;

        lock (_stateGate)
        {
            next = transform(_powerState);
            changed = next != _powerState;
            _powerState = next;
        }

        if (changed)
        {
            PowerStateChanged?.Invoke(this, next);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            SystemLifecycleWatcher? self = s_instance;
            if (self is not null && !self._disposed)
            {
                switch (msg)
                {
                    case WmWtsSessionChange:
                    {
                        uint reason = (uint)wParam.Value;
                        if (reason == WtsSessionLock)
                        {
                            self.UpdatePowerState(s => s with { IsSessionLocked = true });
                        }
                        else if (reason == WtsSessionUnlock)
                        {
                            self.UpdatePowerState(s => s with { IsSessionLocked = false });
                        }

                        return new LRESULT(0);
                    }

                    case WmPowerBroadcast:
                    {
                        uint powerEvent = (uint)wParam.Value;
                        if (powerEvent == PbtApmSuspend)
                        {
                            self.UpdatePowerState(s => s with { IsSystemSuspended = true });
                        }
                        else if (powerEvent is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                        {
                            self.UpdatePowerState(s => s with { IsSystemSuspended = false });
                        }
                        else if (powerEvent == PbtPowerSettingChange && lParam.Value != 0)
                        {
                            unsafe
                            {
                                POWERBROADCAST_SETTING* setting = (POWERBROADCAST_SETTING*)lParam.Value;
                                if (setting->PowerSetting == s_powerSavingStatusGuid && setting->DataLength >= 1)
                                {
                                    byte* dataPtr = (byte*)&setting->Data;
                                    bool active = setting->DataLength >= 4
                                        ? (*(int*)dataPtr != 0)
                                        : (*dataPtr != 0);
                                    self.UpdatePowerState(s => s with { IsBatterySaverActive = active });
                                }
                                else if (setting->PowerSetting == s_acDcPowerSourceGuid
                                      || setting->PowerSetting == s_batteryPercentageGuid)
                                {
                                    self.BatteryStatusChanged?.Invoke();
                                }
                            }
                        }

                        return new LRESULT(1);
                    }

                    case PInvoke.WM_DISPLAYCHANGE:
                        self.EnvironmentChanged?.Invoke(OverlaySystemEventKind.DisplayChanged);
                        break;

                    case PInvoke.WM_SETTINGCHANGE:
                    {
                        uint settingCode = (uint)wParam.Value;
                        if (settingCode == SpiSetWorkArea)
                        {
                            self.EnvironmentChanged?.Invoke(OverlaySystemEventKind.WorkAreaChanged);
                        }
                        else if (settingCode == SpiSetDeskWallpaper)
                        {
                            self.WallpaperChanged?.Invoke();
                        }
                        else if (settingCode == 0 && lParam.Value != 0)
                        {
                            unsafe
                            {
                                string? area = Marshal.PtrToStringUni(lParam.Value);
                                if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(area, "Wallpaper", StringComparison.OrdinalIgnoreCase))
                                {
                                    self.WallpaperChanged?.Invoke();
                                }
                            }
                        }

                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("SystemLifecycleWatcher.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
        }

        return PInvoke.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (!_powerNotifyHandle.IsNull)
        {
            _ = PInvoke.UnregisterPowerSettingNotification(_powerNotifyHandle);
            _powerNotifyHandle = default;
        }

        if (!_acDcNotifyHandle.IsNull)
        {
            _ = PInvoke.UnregisterPowerSettingNotification(_acDcNotifyHandle);
            _acDcNotifyHandle = default;
        }

        if (!_batteryPctNotifyHandle.IsNull)
        {
            _ = PInvoke.UnregisterPowerSettingNotification(_batteryPctNotifyHandle);
            _batteryPctNotifyHandle = default;
        }

        if (_wtsRegistered && !_hwnd.IsNull)
        {
            _ = PInvoke.WTSUnRegisterSessionNotification(_hwnd);
            _wtsRegistered = false;
        }

        if (!_hwnd.IsNull)
        {
            _ = PInvoke.DestroyWindow(_hwnd);
            _hwnd = HWND.Null;
        }

        if (_classRegistered)
        {
            unsafe
            {
                fixed (char* className = WindowClassName)
                {
                    _ = PInvoke.UnregisterClass(new PCWSTR(className), _module);
                }
            }

            _classRegistered = false;
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }
    }
}
