using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// On-demand system details reader (OS build, uptime, CPU count, RAM usage via GlobalMemoryStatusEx).
/// Zero background timers or idle CPU usage.
/// </summary>
public sealed partial class Win32SystemInfoService : ISystemInfoService
{
    private readonly string _osDisplayName;
    private readonly string _osBuild;
    private SystemInfoSnapshot _current = SystemInfoSnapshot.Empty;

    public SystemInfoSnapshot Current => _current;

    public Win32SystemInfoService()
    {
        (_osDisplayName, _osBuild) = ReadOsVersionInfo();
    }

    public SystemInfoSnapshot Sample()
    {
        TimeSpan uptime = TimeSpan.FromMilliseconds(Math.Max(0L, Environment.TickCount64));
        float usedPct = 0f;
        float usedGb = 0f;
        float totalGb = 0f;

        try
        {
            MEMORYSTATUSEX status = new()
            {
                dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>(),
            };
            if (NativeMethods.GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                usedPct = status.dwMemoryLoad;
                totalGb = (float)(status.ullTotalPhys / (1024d * 1024d * 1024d));
                usedGb = (float)((status.ullTotalPhys - status.ullAvailPhys) / (1024d * 1024d * 1024d));
            }
        }
        catch (DllNotFoundException)
        {
            // Leave zeroed fallback.
        }

        _current = new SystemInfoSnapshot(
            _osDisplayName,
            _osBuild,
            uptime,
            Environment.ProcessorCount,
            Math.Clamp(usedPct, 0f, 100f),
            Math.Max(0f, usedGb),
            Math.Max(0f, totalGb));
        return _current;
    }

    private static (string DisplayName, string Build) ReadOsVersionInfo()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            string currentBuild = key?.GetValue("CurrentBuild") as string ?? Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
            int ubr = key?.GetValue("UBR") is int u ? u : 0;
            string displayVer = key?.GetValue("DisplayVersion") as string ?? string.Empty;
            int buildNum = int.TryParse(currentBuild, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : 0;
            string osName = buildNum >= 22000 ? "Windows 11" : "Windows 10";
            if (!string.IsNullOrWhiteSpace(displayVer))
            {
                osName = $"{osName} {displayVer}";
            }

            string buildText = ubr > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{currentBuild}.{ubr}")
                : currentBuild;
            return (osName, buildText);
        }
        catch (System.Security.SecurityException)
        {
            return ("Windows", Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void Dispose()
    {
        // Stateless reader; nothing to dispose.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}
