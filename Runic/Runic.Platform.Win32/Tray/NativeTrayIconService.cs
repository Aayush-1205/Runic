using System.Drawing;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.Tray;

/// <summary>
/// Minimal native Win32 Shell_NotifyIconW tray host with zero WinForms dependency.
/// Uses an unshown top-level HWND (not HWND_MESSAGE) so it receives Explorer's
/// "TaskbarCreated" broadcast message and automatically re-adds the icon after restarts.
/// Must be initialized and disposed on the UI thread pumping Win32 messages.
/// </summary>
public sealed class NativeTrayIconService : ITrayIconService
{
    private const string WindowClassName = "Runic.TrayHostWindow";
    private const uint TrayIconId = 1;
    private const uint CallbackMessage = PInvoke.WM_APP + 0x101;

    private const nuint MenuIdCustomize = 1000;
    private const nuint MenuIdTogglePause = 1001;
    private const nuint MenuIdSwitchAnchorMode = 1002;
    private const nuint MenuIdTriggerTestAlert = 1003;
    private const nuint MenuIdTestPopover = 1004;
    private const nuint MenuIdReloadConfig = 1005;
    private const nuint MenuIdOpenConfigFolder = 1006;
    private const nuint MenuIdOpenPluginsFolder = 1008;
    private const nuint MenuIdExit = 1007;

    private static NativeTrayIconService? s_instance;

    private const nuint AppIconResourceId = 32512; // Standard Win32 IDI_APPLICATION slot embedded by <ApplicationIcon>

    private HWND _hwnd;
    private HMODULE _module;
    private HICON _icon;
    private bool _ownsIcon;
    private uint _wmTaskbarCreated;
    private string _tooltip = "Runic";
    private bool _isPaused;
    private BarAnchorMode _anchorMode = BarAnchorMode.DockedAppBar;
    private bool _iconAdded;
    private bool _classRegistered;
    private bool _disposed;

    public event Action? CustomizeRequested;
    public event Action? TogglePauseRequested;
    public event Action? SwitchAnchorModeRequested;
    public event Action? TriggerTestAlertRequested;
    public event Action? TestPopoverRequested;
    public event Action? ReloadConfigRequested;
    public event Action? OpenConfigFolderRequested;
    public event Action? OpenPluginsFolderRequested;
    public event Action? ExitRequested;

    public void Initialize(string tooltip)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_hwnd.IsNull)
        {
            SetTooltip(tooltip);
            return;
        }

        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "Runic" : tooltip;
        s_instance = this;

        try
        {
            unsafe
            {
                _module = PInvoke.GetModuleHandle((PCWSTR)null);
                _icon = LoadTrayIcon(_module, out _ownsIcon);

                fixed (char* taskbarMsg = "TaskbarCreated")
                {
                    _wmTaskbarCreated = PInvoke.RegisterWindowMessage(new PCWSTR(taskbarMsg));
                }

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
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to register Runic tray host window class.");
                    }

                    _classRegistered = true;

                    // Top-level invisible window (HWND.Null parent) ensures TaskbarCreated broadcasts arrive.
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
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Runic tray host window.");
                }
            }
        }
        catch
        {
            CleanupNativeResources();
            throw;
        }

        TryAddOrUpdateIcon(add: true);
    }

    public void SetPaused(bool isPaused)
    {
        if (_disposed)
        {
            return;
        }

        _isPaused = isPaused;
        SetTooltip(_isPaused ? "Runic (Paused)" : "Runic");
    }

    public void SetAnchorMode(BarAnchorMode mode)
    {
        if (_disposed)
        {
            return;
        }

        _anchorMode = mode;
    }

    public void SetTooltip(string tooltip)
    {
        if (_disposed || _hwnd.IsNull)
        {
            return;
        }

        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "Runic" : tooltip;
        TryAddOrUpdateIcon(add: !_iconAdded);
    }

    private void TryAddOrUpdateIcon(bool add)
    {
        unsafe
        {
            NOTIFYICONDATAW data = new()
            {
                cbSize = (uint)sizeof(NOTIFYICONDATAW),
                hWnd = _hwnd,
                uID = TrayIconId,
                uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE
                       | NOTIFY_ICON_DATA_FLAGS.NIF_ICON
                       | NOTIFY_ICON_DATA_FLAGS.NIF_TIP,
                uCallbackMessage = CallbackMessage,
                hIcon = _icon,
            };

            Span<char> tipSpan = data.szTip.AsSpan();
            tipSpan.Clear();
            ReadOnlySpan<char> source = _tooltip.AsSpan(0, Math.Min(_tooltip.Length, tipSpan.Length - 1));
            source.CopyTo(tipSpan);

            NOTIFY_ICON_MESSAGE message = add ? NOTIFY_ICON_MESSAGE.NIM_ADD : NOTIFY_ICON_MESSAGE.NIM_MODIFY;
            if (PInvoke.Shell_NotifyIcon(message, &data))
            {
                _iconAdded = true;
            }
        }
    }

    private void RemoveIcon()
    {
        if (!_iconAdded || _hwnd.IsNull)
        {
            return;
        }

        unsafe
        {
            NOTIFYICONDATAW data = new()
            {
                cbSize = (uint)sizeof(NOTIFYICONDATAW),
                hWnd = _hwnd,
                uID = TrayIconId,
            };

            _ = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
            _iconAdded = false;
        }
    }

    private void ShowContextMenu()
    {
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu.IsNull)
        {
            return;
        }

        try
        {
            AppendMenuString(menu, "Customize Runic...", MenuIdCustomize);
            AppendSeparator(menu);
            AppendMenuString(
                menu,
                _isPaused ? "Resume Runic" : "Pause Runic",
                MenuIdTogglePause,
                _isPaused ? MENU_ITEM_FLAGS.MF_CHECKED : MENU_ITEM_FLAGS.MF_UNCHECKED);
            AppendMenuString(
                menu,
                _anchorMode == BarAnchorMode.FloatingPill ? "Reserve Top Space (Push Windows)" : "Float Over Windows",
                MenuIdSwitchAnchorMode);
            AppendMenuString(menu, "Trigger Test Alert", MenuIdTriggerTestAlert);
            AppendMenuString(menu, "Test Popover", MenuIdTestPopover);
            AppendSeparator(menu);
            AppendMenuString(menu, "Reload Config", MenuIdReloadConfig);
            AppendMenuString(menu, "Open Config Folder", MenuIdOpenConfigFolder);
            AppendMenuString(menu, "Open Plugins Folder", MenuIdOpenPluginsFolder);
            AppendSeparator(menu);
            AppendMenuString(menu, "Exit", MenuIdExit);

            unsafe
            {
                Point pt = default;
                if (!PInvoke.GetCursorPos(&pt))
                {
                    return;
                }

                // Required per Win32 KB135788 so clicking outside dismisses the tray popup menu.
                _ = PInvoke.SetForegroundWindow(_hwnd);

                const uint flags = (uint)(
                    TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD
                    | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY
                    | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON);

                int commandId = PInvoke.TrackPopupMenuEx(menu, flags, pt.X, pt.Y, _hwnd, null).Value;

                _ = PInvoke.PostMessage(_hwnd, PInvoke.WM_NULL, default, default);

                DispatchMenuCommand((nuint)commandId);
            }
        }
        finally
        {
            _ = PInvoke.DestroyMenu(menu);
        }
    }

    private void DispatchMenuCommand(nuint commandId)
    {
        switch (commandId)
        {
            case MenuIdCustomize:
                CustomizeRequested?.Invoke();
                break;
            case MenuIdTogglePause:
                TogglePauseRequested?.Invoke();
                break;
            case MenuIdSwitchAnchorMode:
                SwitchAnchorModeRequested?.Invoke();
                break;
            case MenuIdTriggerTestAlert:
                TriggerTestAlertRequested?.Invoke();
                break;
            case MenuIdTestPopover:
                TestPopoverRequested?.Invoke();
                break;
            case MenuIdReloadConfig:
                ReloadConfigRequested?.Invoke();
                break;
            case MenuIdOpenConfigFolder:
                OpenConfigFolderRequested?.Invoke();
                break;
            case MenuIdOpenPluginsFolder:
                OpenPluginsFolderRequested?.Invoke();
                break;
            case MenuIdExit:
                ExitRequested?.Invoke();
                break;
        }
    }

    private static void AppendMenuString(
        HMENU menu,
        string label,
        nuint itemId,
        MENU_ITEM_FLAGS extraFlags = 0)
    {
        unsafe
        {
            fixed (char* ptr = label)
            {
                _ = PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING | extraFlags, itemId, new PCWSTR(ptr));
            }
        }
    }

    private static void AppendSeparator(HMENU menu)
    {
        unsafe
        {
            _ = PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            NativeTrayIconService? self = s_instance;
            if (self is not null && !self._disposed)
            {
                if (self._wmTaskbarCreated != 0 && msg == self._wmTaskbarCreated)
                {
                    self._iconAdded = false;
                    self.TryAddOrUpdateIcon(add: true);
                    return new LRESULT(0);
                }

                if (msg == CallbackMessage)
                {
                    uint mouseEvent = (uint)(lParam.Value & 0xFFFF);
                    if (mouseEvent is PInvoke.WM_RBUTTONUP or PInvoke.WM_CONTEXTMENU or PInvoke.WM_LBUTTONUP)
                    {
                        self.ShowContextMenu();
                        return new LRESULT(0);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("NativeTrayIconService.WndProc", $"Unhandled exception processing msg=0x{msg:X4}.", ex);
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
        RemoveIcon();
        CleanupNativeResources();
    }

    private void CleanupNativeResources()
    {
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

        if (_ownsIcon && !_icon.IsNull)
        {
            _ = PInvoke.DestroyIcon(_icon);
            _icon = HICON.Null;
            _ownsIcon = false;
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }
    }

    private static unsafe HICON LoadTrayIcon(HMODULE module, out bool ownsIcon)
    {
        ownsIcon = false;
        PCWSTR resId = new((char*)AppIconResourceId);

        int sysCx = Math.Max(16, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON));
        int sysCy = Math.Max(16, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSMICON));
        // Request exact system-DPI small icon size; runic.ico embeds crisp 16/24/32 PNG frames for 100%/125%/150%/200%.
        int cx = Math.Min(48, sysCx);
        int cy = Math.Min(48, sysCy);

        HANDLE loaded = PInvoke.LoadImage(
            new HINSTANCE(module.Value),
            resId,
            GDI_IMAGE_TYPE.IMAGE_ICON,
            cx,
            cy,
            IMAGE_FLAGS.LR_DEFAULTCOLOR);
        if (!loaded.IsNull)
        {
            ownsIcon = true;
            return new HICON(loaded.Value);
        }

        HICON appIcon = PInvoke.LoadIcon(new HINSTANCE(module.Value), resId);
        if (!appIcon.IsNull)
        {
            return appIcon;
        }

        return PInvoke.LoadIcon(HINSTANCE.Null, PInvoke.IDI_APPLICATION);
    }
}
