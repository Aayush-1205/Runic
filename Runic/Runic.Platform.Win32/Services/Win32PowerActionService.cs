using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Executes safe Windows quick actions (Lock, Sleep, Restart, Shut Down, Dark/Light theme toggle,
/// and Night Light settings shortcut) with graceful error reporting.
/// </summary>
public sealed partial class Win32PowerActionService : IPowerActionService
{
    private const uint EwxLogoff = 0x00000000;
    private const uint EwxShutdown = 0x00000001;
    private const uint EwxReboot = 0x00000002;
    private const uint EwxPoweroff = 0x00000008;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const uint WmSettingChange = 0x001A;
    private const nint HwndBroadcast = 0xFFFF;
    private const uint SmtoAbortIfHung = 0x0002;

    public bool Execute(PowerActionKind action, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            switch (action)
            {
                case PowerActionKind.Lock:
                    if (!NativeMethods.LockWorkStation())
                    {
                        errorMessage = "Windows refused to lock the workstation.";
                        return false;
                    }

                    return true;

                case PowerActionKind.Sleep:
                    _ = NativeMethods.SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                    return true;

                case PowerActionKind.Hibernate:
                    _ = NativeMethods.SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false);
                    return true;

                case PowerActionKind.SignOut:
                    if (!NativeMethods.ExitWindowsEx(EwxLogoff, 0))
                    {
                        errorMessage = "Windows refused to sign out.";
                        return false;
                    }

                    return true;

                case PowerActionKind.Restart:
                    _ = TryEnableShutdownPrivilege();
                    if (!NativeMethods.ExitWindowsEx(EwxReboot, 0))
                    {
                        errorMessage = "Windows refused to restart.";
                        return false;
                    }

                    return true;

                case PowerActionKind.ShutDown:
                    _ = TryEnableShutdownPrivilege();
                    if (!NativeMethods.ExitWindowsEx(EwxShutdown | EwxPoweroff, 0))
                    {
                        errorMessage = "Windows refused to shut down.";
                        return false;
                    }

                    return true;

                case PowerActionKind.ToggleSystemTheme:
                    return ToggleSystemTheme(out errorMessage);

                case PowerActionKind.OpenNightLightSettings:
                    Process.Start(new ProcessStartInfo("ms-settings:nightlight")
                    {
                        UseShellExecute = true,
                    });
                    return true;

                default:
                    errorMessage = "Unsupported power action.";
                    return false;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool ToggleSystemTheme(out string? errorMessage)
    {
        errorMessage = null;
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            writable: true);
        if (key is null)
        {
            errorMessage = "Personalize registry key is unavailable.";
            return false;
        }

        int current = key.GetValue("AppsUseLightTheme") is int v ? v : 0;
        int next = current == 0 ? 1 : 0;
        key.SetValue("AppsUseLightTheme", next, RegistryValueKind.DWord);
        key.SetValue("SystemUsesLightTheme", next, RegistryValueKind.DWord);

        unsafe
        {
            fixed (char* lParam = "ImmersiveColorSet")
            {
                _ = NativeMethods.SendMessageTimeoutW(
                    HwndBroadcast,
                    WmSettingChange,
                    0,
                    (nint)lParam,
                    SmtoAbortIfHung,
                    150,
                    out _);
            }
        }

        return true;
    }

    private static bool TryEnableShutdownPrivilege()
    {
        if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                TokenAdjustPrivileges | TokenQuery,
                out nint token))
        {
            return false;
        }

        try
        {
            if (!NativeMethods.LookupPrivilegeValueW(null, "SeShutdownPrivilege", out LUID luid))
            {
                return false;
            }

            TOKEN_PRIVILEGES tp = new()
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled,
            };

            return NativeMethods.AdjustTokenPrivileges(token, false, ref tp, 0, 0, 0);
        }
        finally
        {
            _ = NativeMethods.CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool LockWorkStation();

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool ExitWindowsEx(uint uFlags, uint dwReason);

        [LibraryImport("user32.dll", SetLastError = true)]
        internal static partial nint SendMessageTimeoutW(
            nint hWnd,
            uint msg,
            nint wParam,
            nint lParam,
            uint fuFlags,
            uint uTimeout,
            out nint lpdwResult);

        [LibraryImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetSuspendState(
            [MarshalAs(UnmanagedType.Bool)] bool hibernate,
            [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
            [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

        [LibraryImport("kernel32.dll")]
        internal static partial nint GetCurrentProcess();

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CloseHandle(nint hObject);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

        [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool AdjustTokenPrivileges(
            nint tokenHandle,
            [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
            ref TOKEN_PRIVILEGES newState,
            uint bufferLength,
            nint previousState,
            nint returnLength);
    }
}
