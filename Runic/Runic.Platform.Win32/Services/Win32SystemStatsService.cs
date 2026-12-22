using System.IO;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Low-overhead hardware telemetry sampler using GetSystemTimes, GlobalMemoryStatusEx,
/// GetIfTable2 (network throughput), DriveInfo (system disk), and the IHardwareSensorProvider seam
/// for optional GPU / Temps. Timer runs strictly while unsuspended and visible.
/// </summary>
public sealed partial class Win32SystemStatsService : ISystemStatsService
{
    private const int HistoryCapacity = 32;
    private readonly Lock _gate = new();
    private readonly IHardwareSensorProvider _sensorProvider;
    private readonly Timer _timer;
    private readonly List<float> _cpuHistory = new(HistoryCapacity);
    private readonly List<float> _ramHistory = new(HistoryCapacity);
    private readonly List<float> _netDownHistory = new(HistoryCapacity);
    private readonly List<float> _netUpHistory = new(HistoryCapacity);

    private SystemStatsSnapshot _current = SystemStatsSnapshot.Empty;
    private int _sampleIntervalMs = 1500;
    private bool _started;
    private bool _suspended = true;
    private bool _disposed;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private ulong _prevNetRx;
    private ulong _prevNetTx;
    private long _prevNetTicks;
    private bool _hasNetBaseline;

    public SystemStatsSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public IReadOnlyList<float> CpuHistory
    {
        get
        {
            lock (_gate)
            {
                return [.. _cpuHistory];
            }
        }
    }

    public IReadOnlyList<float> RamHistory
    {
        get
        {
            lock (_gate)
            {
                return [.. _ramHistory];
            }
        }
    }

    public IReadOnlyList<float> NetDownHistory
    {
        get
        {
            lock (_gate)
            {
                return [.. _netDownHistory];
            }
        }
    }

    public IReadOnlyList<float> NetUpHistory
    {
        get
        {
            lock (_gate)
            {
                return [.. _netUpHistory];
            }
        }
    }

    public int SampleIntervalMs
    {
        get
        {
            lock (_gate)
            {
                return _sampleIntervalMs;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 1000, 5000);
            lock (_gate)
            {
                if (_sampleIntervalMs == clamped)
                {
                    return;
                }

                _sampleIntervalMs = clamped;
                if (_started && !_suspended && !_disposed)
                {
                    _ = _timer.Change(clamped, clamped);
                }
            }
        }
    }

    public event EventHandler<SystemStatsSnapshot>? Changed;

    public Win32SystemStatsService(IHardwareSensorProvider sensorProvider)
    {
        ArgumentNullException.ThrowIfNull(sensorProvider);
        _sensorProvider = sensorProvider;
        _timer = new Timer(_ => SampleNow(), null, Timeout.Infinite, Timeout.Infinite);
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
                _ = _timer.Change(0, _sampleIntervalMs);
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
                if (suspended)
                {
                    _ = _timer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                else
                {
                    _ = _timer.Change(0, _sampleIntervalMs);
                }
            }
        }
    }

    public void SampleNow()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            float cpuPct = SampleCpuPercent();
            (float ramPct, float ramUsedGb, float ramTotalGb) = SampleMemory();
            (float diskUsedPct, float diskFreeGb) = SampleSystemDisk();
            (float netDownBps, float netUpBps) = SampleNetworkBps();

            HardwareMetricsSnapshot extra = _sensorProvider.IsAvailable
                ? _sensorProvider.GetLatestSnapshot()
                : default;

            SystemStatsSnapshot next = new(
                cpuPct,
                ramPct,
                ramUsedGb,
                ramTotalGb,
                diskUsedPct,
                diskFreeGb,
                netDownBps,
                netUpBps,
                _sensorProvider.IsAvailable ? extra.GpuUsagePercent : null,
                _sensorProvider.IsAvailable ? extra.CpuTempCelsius : null,
                _sensorProvider.IsAvailable ? extra.GpuTempCelsius : null,
                DateTimeOffset.UtcNow);

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _current = next;
                PushHistory(_cpuHistory, cpuPct);
                PushHistory(_ramHistory, ramPct);
                PushHistory(_netDownHistory, netDownBps);
                PushHistory(_netUpHistory, netUpBps);
            }

            Changed?.Invoke(this, next);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Diagnostics.NativeFaultLog.Report("Win32SystemStatsService.SampleNow", "System stats sampling failed on timer thread.", ex);
        }
    }

    private float SampleCpuPercent()
    {
        try
        {
            if (!NativeMethods.GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
            {
                return 0f;
            }

            ulong idle = idleFt.ToUInt64();
            ulong kernel = kernelFt.ToUInt64();
            ulong user = userFt.ToUInt64();

            lock (_gate)
            {
                if (!_hasCpuBaseline)
                {
                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                    _hasCpuBaseline = true;
                    return 0f;
                }

                ulong idleDelta = idle >= _prevIdle ? idle - _prevIdle : 0;
                ulong kernelDelta = kernel >= _prevKernel ? kernel - _prevKernel : 0;
                ulong userDelta = user >= _prevUser ? user - _prevUser : 0;

                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;

                ulong total = kernelDelta + userDelta;
                if (total == 0)
                {
                    return 0f;
                }

                ulong busy = total > idleDelta ? total - idleDelta : 0;
                return Math.Clamp((float)(busy * 100d / total), 0f, 100f);
            }
        }
        catch (DllNotFoundException)
        {
            return 0f;
        }
    }

    private static (float Percent, float UsedGb, float TotalGb) SampleMemory()
    {
        try
        {
            MEMORYSTATUSEX status = new()
            {
                dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>(),
            };
            if (NativeMethods.GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                float totalGb = (float)(status.ullTotalPhys / (1024d * 1024d * 1024d));
                float usedGb = (float)((status.ullTotalPhys - status.ullAvailPhys) / (1024d * 1024d * 1024d));
                return (Math.Clamp((float)status.dwMemoryLoad, 0f, 100f), Math.Max(0f, usedGb), Math.Max(0f, totalGb));
            }
        }
        catch (DllNotFoundException)
        {
            // Return zeroed fallback.
        }

        return (0f, 0f, 0f);
    }

    private static (float UsedPercent, float FreeGb) SampleSystemDisk()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            DriveInfo drive = new(sysRoot);
            if (drive.IsReady && drive.TotalSize > 0)
            {
                long used = drive.TotalSize - drive.AvailableFreeSpace;
                float pct = Math.Clamp((float)(used * 100d / drive.TotalSize), 0f, 100f);
                float freeGb = (float)(drive.AvailableFreeSpace / (1024d * 1024d * 1024d));
                return (pct, Math.Max(0f, freeGb));
            }
        }
        catch (IOException)
        {
            // Ignore transient disk query error.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore access error.
        }

        return (0f, 0f);
    }

    private (float DownBps, float UpBps) SampleNetworkBps()
    {
        try
        {
            nint tablePtr = 0;
            uint err = NativeMethods.GetIfTable2(out tablePtr);
            if (err != 0 || tablePtr == 0)
            {
                return (0f, 0f);
            }

            ulong totalRx = 0;
            ulong totalTx = 0;
            try
            {
                uint numEntries = (uint)Marshal.ReadInt32(tablePtr, 0);
                // MIB_IF_TABLE2 starts with ULONG NumEntries + 4 bytes padding on 64-bit, then MIB_IF_ROW2 array.
                int rowSize = 1352;
                int arrayOffset = 8;
                // Offsets in MIB_IF_ROW2 (Windows 10/11 x64): Type @ 1128, OperStatus @ 1152, InOctets @ 1200, OutOctets @ 1256.
                for (uint i = 0; i < numEntries && i < 128; i++)
                {
                    nint rowPtr = tablePtr + arrayOffset + (int)(i * rowSize);
                    uint ifType = (uint)Marshal.ReadInt32(rowPtr, 1128);
                    // Skip loopback (24) and tunnel (131).
                    if (ifType is 24 or 131)
                    {
                        continue;
                    }

                    int operStatus = Marshal.ReadInt32(rowPtr, 1152);
                    if (operStatus != 1) // IfOperStatusUp
                    {
                        continue;
                    }

                    ulong rx = unchecked((ulong)Marshal.ReadInt64(rowPtr, 1200));
                    ulong tx = unchecked((ulong)Marshal.ReadInt64(rowPtr, 1256));
                    totalRx += rx;
                    totalTx += tx;
                }
            }
            finally
            {
                NativeMethods.FreeMibTable(tablePtr);
            }

            long nowTicks = Environment.TickCount64;
            lock (_gate)
            {
                if (!_hasNetBaseline)
                {
                    _prevNetRx = totalRx;
                    _prevNetTx = totalTx;
                    _prevNetTicks = nowTicks;
                    _hasNetBaseline = true;
                    return (0f, 0f);
                }

                double elapsedSec = Math.Max(0.2, (nowTicks - _prevNetTicks) / 1000d);
                ulong rxDelta = totalRx >= _prevNetRx ? totalRx - _prevNetRx : 0;
                ulong txDelta = totalTx >= _prevNetTx ? totalTx - _prevNetTx : 0;

                _prevNetRx = totalRx;
                _prevNetTx = totalTx;
                _prevNetTicks = nowTicks;

                float downBps = (float)(rxDelta / elapsedSec);
                float upBps = (float)(txDelta / elapsedSec);
                return (Math.Max(0f, downBps), Math.Max(0f, upBps));
            }
        }
        catch (DllNotFoundException)
        {
            return (0f, 0f);
        }
        catch (EntryPointNotFoundException)
        {
            return (0f, 0f);
        }
    }

    private static void PushHistory(List<float> list, float value)
    {
        if (list.Count >= HistoryCapacity)
        {
            list.RemoveAt(0);
        }

        list.Add(value);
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

        _timer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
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
        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [LibraryImport("iphlpapi.dll")]
        internal static partial uint GetIfTable2(out nint table);

        [LibraryImport("iphlpapi.dll")]
        internal static partial void FreeMibTable(nint memory);
    }
}
