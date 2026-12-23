using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Low-overhead hardware telemetry sampler using GetSystemTimes, GlobalMemoryStatusEx,
/// GetPerformanceInfo (cached RAM), GetIfTable2 (network throughput &amp; persistent totals),
/// DriveInfo (system disk), and the IHardwareSensorProvider seam for optional GPU / Temps.
/// Timer runs strictly while unsuspended and visible.
/// </summary>
public sealed partial class Win32SystemStatsService : ISystemStatsService
{
    private const int HistoryCapacity = 48;
    private const long NetMetaRefreshIntervalMs = 10_000;
    private const long PersistIntervalMs = 30_000;

    private readonly Lock _gate = new();
    private readonly IHardwareSensorProvider _sensorProvider;
    private readonly Timer _timer;
    private readonly List<float> _cpuHistory = new(HistoryCapacity);
    private readonly List<float> _ramHistory = new(HistoryCapacity);
    private readonly List<float> _gpuHistory = new(HistoryCapacity);
    private readonly List<float> _netDownHistory = new(HistoryCapacity);
    private readonly List<float> _netUpHistory = new(HistoryCapacity);
    private readonly string _trafficFilePath;
    private readonly DateTimeOffset _sessionStartUtc = DateTimeOffset.UtcNow;

    private readonly int _logicalCores = Math.Max(1, Environment.ProcessorCount);
    private readonly int _physicalCores;
    private readonly float _cpuMaxFreqMhz;
    private readonly float? _gpuVramTotalGb;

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

    private string _activeInterfaceName = "Auto";
    private bool _isInternetConnected = true;
    private long _lastNetMetaTicks = -NetMetaRefreshIntervalMs;

    private string _todayDateKey = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private ulong _sessionRxBytes;
    private ulong _sessionTxBytes;
    private ulong _todayRxBytes;
    private ulong _todayTxBytes;
    private ulong _allTimeRxBytes;
    private ulong _allTimeTxBytes;
    private long _lastPersistTicks;
    private bool _trafficDirty;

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

    public IReadOnlyList<float> GpuHistory
    {
        get
        {
            lock (_gate)
            {
                return [.. _gpuHistory];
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

        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Runic");
        _trafficFilePath = Path.Combine(dir, "traffic-stats.json");

        _physicalCores = DetectPhysicalCoreCount(_logicalCores);
        _cpuMaxFreqMhz = ReadCpuNominalMhz();
        _gpuVramTotalGb = TryReadPrimaryGpuVramGb();
        LoadTrafficTotals();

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
        bool flushNow = false;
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
                    flushNow = _trafficDirty;
                }
                else
                {
                    _ = _timer.Change(0, _sampleIntervalMs);
                }
            }
        }

        if (flushNow)
        {
            PersistTrafficTotals();
        }
    }

    public void ResetTrafficTotals()
    {
        SystemStatsSnapshot updated;
        lock (_gate)
        {
            _sessionRxBytes = 0;
            _sessionTxBytes = 0;
            _todayRxBytes = 0;
            _todayTxBytes = 0;
            _allTimeRxBytes = 0;
            _allTimeTxBytes = 0;
            _todayDateKey = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _trafficDirty = false;
            updated = _current with
            {
                SessionRxBytes = 0,
                SessionTxBytes = 0,
                TodayRxBytes = 0,
                TodayTxBytes = 0,
                AllTimeRxBytes = 0,
                AllTimeTxBytes = 0,
            };
            _current = updated;
        }

        PersistTrafficTotals();
        Changed?.Invoke(this, updated);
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
            float cpuFreqMhz = ReadCpuCurrentMhz(_cpuMaxFreqMhz, cpuPct);
            MemorySample mem = SampleMemory();
            (float diskUsedPct, float diskFreeGb) = SampleSystemDisk();
            NetworkSample net = SampleNetwork();

            HardwareMetricsSnapshot extra = _sensorProvider.IsAvailable
                ? _sensorProvider.GetLatestSnapshot()
                : default;

            float? gpuPct = _sensorProvider.IsAvailable ? extra.GpuUsagePercent : null;
            float? gpuVramTotal = _gpuVramTotalGb;
            float? gpuSharedTotal = mem.TotalGb > 0f ? MathF.Round(mem.TotalGb * 0.5f, 1) : null;

            bool shouldPersist = false;
            SystemStatsSnapshot next;
            long nowTicks = Environment.TickCount64;
            double sessionSeconds = Math.Max(0d, (DateTimeOffset.UtcNow - _sessionStartUtc).TotalSeconds);

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                next = new SystemStatsSnapshot(
                    cpuPct,
                    mem.Percent,
                    mem.UsedGb,
                    mem.TotalGb,
                    diskUsedPct,
                    diskFreeGb,
                    net.DownBps,
                    net.UpBps,
                    gpuPct,
                    _sensorProvider.IsAvailable ? extra.CpuTempCelsius : null,
                    _sensorProvider.IsAvailable ? extra.GpuTempCelsius : null,
                    DateTimeOffset.UtcNow,
                    CpuFreqMhz: cpuFreqMhz,
                    CpuMaxFreqMhz: _cpuMaxFreqMhz,
                    PhysicalCores: _physicalCores,
                    LogicalCores: _logicalCores,
                    RamCachedGb: mem.CachedGb,
                    RamAvailableGb: mem.AvailableGb,
                    SwapUsedGb: mem.SwapUsedGb,
                    SwapTotalGb: mem.SwapTotalGb,
                    GpuVramUsedGb: null,
                    GpuVramTotalGb: gpuVramTotal,
                    GpuSharedUsedGb: null,
                    GpuSharedTotalGb: gpuSharedTotal,
                    NetworkInterfaceName: net.InterfaceName,
                    IsInternetConnected: net.IsConnected,
                    SessionRxBytes: _sessionRxBytes,
                    SessionTxBytes: _sessionTxBytes,
                    SessionDurationSeconds: sessionSeconds,
                    TodayRxBytes: _todayRxBytes,
                    TodayTxBytes: _todayTxBytes,
                    AllTimeRxBytes: _allTimeRxBytes,
                    AllTimeTxBytes: _allTimeTxBytes);

                _current = next;
                PushHistory(_cpuHistory, cpuPct);
                PushHistory(_ramHistory, mem.Percent);
                PushHistory(_gpuHistory, gpuPct ?? 0f);
                PushHistory(_netDownHistory, net.DownBps);
                PushHistory(_netUpHistory, net.UpBps);

                if (_trafficDirty && nowTicks - _lastPersistTicks >= PersistIntervalMs)
                {
                    _lastPersistTicks = nowTicks;
                    _trafficDirty = false;
                    shouldPersist = true;
                }
            }

            if (shouldPersist)
            {
                PersistTrafficTotals();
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

    private static MemorySample SampleMemory()
    {
        try
        {
            MEMORYSTATUSEX status = new()
            {
                dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>(),
            };
            if (NativeMethods.GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                const double gb = 1024d * 1024d * 1024d;
                float totalGb = (float)(status.ullTotalPhys / gb);
                float availGb = (float)(status.ullAvailPhys / gb);
                float usedGb = Math.Max(0f, totalGb - availGb);
                float swapTotalGb = (float)(status.ullTotalPageFile / gb);
                float swapUsedGb = status.ullTotalPageFile >= status.ullAvailPageFile
                    ? (float)((status.ullTotalPageFile - status.ullAvailPageFile) / gb)
                    : 0f;
                float cachedGb = TrySampleSystemCacheGb();

                return new MemorySample(
                    Math.Clamp((float)status.dwMemoryLoad, 0f, 100f),
                    usedGb,
                    Math.Max(0f, totalGb),
                    cachedGb,
                    Math.Max(0f, availGb),
                    Math.Max(0f, swapUsedGb),
                    Math.Max(0f, swapTotalGb));
            }
        }
        catch (DllNotFoundException)
        {
            // Return zeroed fallback.
        }

        return default;
    }

    private static float TrySampleSystemCacheGb()
    {
        try
        {
            PERFORMANCE_INFORMATION perf = new()
            {
                cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>(),
            };
            if (NativeMethods.GetPerformanceInfo(out perf, perf.cb) && perf.PageSize > 0)
            {
                double bytes = (double)perf.SystemCache * perf.PageSize;
                return Math.Max(0f, (float)(bytes / (1024d * 1024d * 1024d)));
            }
        }
        catch (DllNotFoundException)
        {
            // Ignore when psapi is unavailable.
        }
        catch (EntryPointNotFoundException)
        {
            // Ignore when entry point is unavailable.
        }

        return 0f;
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

    private NetworkSample SampleNetwork()
    {
        long nowTicks = Environment.TickCount64;
        string ifaceName;
        bool connected;
        lock (_gate)
        {
            if (nowTicks - _lastNetMetaTicks >= NetMetaRefreshIntervalMs)
            {
                _lastNetMetaTicks = nowTicks;
                (string name, bool up) = QueryActiveInterfaceMetadata();
                _activeInterfaceName = name;
                _isInternetConnected = up;
            }

            ifaceName = _activeInterfaceName;
            connected = _isInternetConnected;
        }

        try
        {
            nint tablePtr = 0;
            uint err = NativeMethods.GetIfTable2(out tablePtr);
            if (err != 0 || tablePtr == 0)
            {
                return new NetworkSample(0f, 0f, ifaceName, connected);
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

            lock (_gate)
            {
                string currentDay = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!string.Equals(_todayDateKey, currentDay, StringComparison.Ordinal))
                {
                    _todayDateKey = currentDay;
                    _todayRxBytes = 0;
                    _todayTxBytes = 0;
                    _trafficDirty = true;
                }

                if (!_hasNetBaseline)
                {
                    _prevNetRx = totalRx;
                    _prevNetTx = totalTx;
                    _prevNetTicks = nowTicks;
                    _hasNetBaseline = true;
                    return new NetworkSample(0f, 0f, ifaceName, connected);
                }

                double elapsedSec = Math.Max(0.2, (nowTicks - _prevNetTicks) / 1000d);
                ulong rxDelta = totalRx >= _prevNetRx ? totalRx - _prevNetRx : 0;
                ulong txDelta = totalTx >= _prevNetTx ? totalTx - _prevNetTx : 0;

                _prevNetRx = totalRx;
                _prevNetTx = totalTx;
                _prevNetTicks = nowTicks;

                if (rxDelta > 0 || txDelta > 0)
                {
                    _sessionRxBytes += rxDelta;
                    _sessionTxBytes += txDelta;
                    _todayRxBytes += rxDelta;
                    _todayTxBytes += txDelta;
                    _allTimeRxBytes += rxDelta;
                    _allTimeTxBytes += txDelta;
                    _trafficDirty = true;
                }

                float downBps = (float)(rxDelta / elapsedSec);
                float upBps = (float)(txDelta / elapsedSec);
                return new NetworkSample(Math.Max(0f, downBps), Math.Max(0f, upBps), ifaceName, connected);
            }
        }
        catch (DllNotFoundException)
        {
            return new NetworkSample(0f, 0f, ifaceName, connected);
        }
        catch (EntryPointNotFoundException)
        {
            return new NetworkSample(0f, 0f, ifaceName, connected);
        }
    }

    private static (string Name, bool Connected) QueryActiveInterfaceMetadata()
    {
        try
        {
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++)
            {
                NetworkInterface nic = nics[i];
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties props = nic.GetIPProperties();
                if (props.GatewayAddresses.Count > 0)
                {
                    string name = string.IsNullOrWhiteSpace(nic.Name) ? "Auto" : nic.Name;
                    return (name, true);
                }
            }

            return ("Auto", false);
        }
        catch (NetworkInformationException)
        {
            return ("Auto", false);
        }
    }

    private void LoadTrafficTotals()
    {
        try
        {
            if (!File.Exists(_trafficFilePath))
            {
                return;
            }

            string json = File.ReadAllText(_trafficFilePath);
            TrafficTotalsDto? dto = JsonSerializer.Deserialize<TrafficTotalsDto>(json);
            if (dto is null)
            {
                return;
            }

            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lock (_gate)
            {
                _todayDateKey = today;
                _allTimeRxBytes = dto.AllTimeRxBytes;
                _allTimeTxBytes = dto.AllTimeTxBytes;
                if (string.Equals(dto.TodayDate, today, StringComparison.Ordinal))
                {
                    _todayRxBytes = dto.TodayRxBytes;
                    _todayTxBytes = dto.TodayTxBytes;
                }
                else
                {
                    _todayRxBytes = 0;
                    _todayTxBytes = 0;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep clean zeroed counters on unreadable file.
        }
    }

    private void PersistTrafficTotals()
    {
        TrafficTotalsDto snapshot;
        lock (_gate)
        {
            snapshot = new TrafficTotalsDto(
                _todayDateKey,
                _todayRxBytes,
                _todayTxBytes,
                _allTimeRxBytes,
                _allTimeTxBytes);
        }

        try
        {
            string? dir = Path.GetDirectoryName(_trafficFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                _ = Directory.CreateDirectory(dir);
            }

            string tempPath = _trafficFilePath + ".tmp";
            string json = JsonSerializer.Serialize(snapshot);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _trafficFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort persistence only.
        }
    }

    private static float ReadCpuNominalMhz()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            if (key?.GetValue("~MHz") is int mhz && mhz > 0)
            {
                return mhz;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Fallback below.
        }

        return 0f;
    }

    private static float ReadCpuCurrentMhz(float nominalMhz, float cpuPercent)
    {
        if (nominalMhz <= 0f)
        {
            return 0f;
        }

        // Windows exposes nominal base clock reliably in the registry; scale smoothly as a lightweight estimate
        // when kernel perf counters are suspended so we preserve 0% background overhead.
        float factor = 0.45f + (Math.Clamp(cpuPercent, 0f, 100f) / 100f) * 0.55f;
        return MathF.Round(nominalMhz * factor);
    }

    private static int DetectPhysicalCoreCount(int logicalCores)
    {
        try
        {
            uint returnLength = 0;
            _ = NativeMethods.GetLogicalProcessorInformation(0, ref returnLength);
            if (returnLength == 0 || returnLength > 1_048_576)
            {
                return logicalCores;
            }

            nint buffer = Marshal.AllocHGlobal((int)returnLength);
            try
            {
                if (!NativeMethods.GetLogicalProcessorInformation(buffer, ref returnLength))
                {
                    return logicalCores;
                }

                int entrySize = IntPtr.Size == 8 ? 32 : 24;
                int relationshipOffset = IntPtr.Size;
                int count = (int)(returnLength / entrySize);
                int cores = 0;
                for (int i = 0; i < count; i++)
                {
                    int relationship = Marshal.ReadInt32(buffer + (i * entrySize) + relationshipOffset);
                    if (relationship == 0) // RelationProcessorCore
                    {
                        cores++;
                    }
                }

                return cores > 0 ? cores : logicalCores;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (DllNotFoundException)
        {
            return logicalCores;
        }
        catch (EntryPointNotFoundException)
        {
            return logicalCores;
        }
    }

    private static float? TryReadPrimaryGpuVramGb()
    {
        try
        {
            const string classPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(classPath, writable: false);
            if (baseKey is null)
            {
                return null;
            }

            string[] subKeys = baseKey.GetSubKeyNames();
            ulong maxBytes = 0;
            for (int i = 0; i < subKeys.Length; i++)
            {
                if (subKeys[i].Length != 4)
                {
                    continue;
                }

                using RegistryKey? adapterKey = baseKey.OpenSubKey(subKeys[i], writable: false);
                if (adapterKey is null)
                {
                    continue;
                }

                object? qwMem = adapterKey.GetValue("HardwareInformation.qwMemorySize");
                ulong bytes = qwMem switch
                {
                    long l when l > 0 => (ulong)l,
                    int n when n > 0 => (ulong)n,
                    byte[] raw when raw.Length >= 8 => BitConverter.ToUInt64(raw, 0),
                    byte[] raw when raw.Length == 4 => BitConverter.ToUInt32(raw, 0),
                    _ => 0,
                };

                if (bytes > maxBytes)
                {
                    maxBytes = bytes;
                }
            }

            if (maxBytes >= 128UL * 1024UL * 1024UL)
            {
                return MathF.Round((float)(maxBytes / (1024d * 1024d * 1024d)), 1);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Optional best-effort read only.
        }

        return null;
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
        bool flush;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            flush = _trafficDirty;
            _trafficDirty = false;
        }

        if (flush)
        {
            PersistTrafficTotals();
        }

        _timer.Dispose();
    }

    private sealed record TrafficTotalsDto(
        string TodayDate,
        ulong TodayRxBytes,
        ulong TodayTxBytes,
        ulong AllTimeRxBytes,
        ulong AllTimeTxBytes);

    private readonly record struct MemorySample(
        float Percent,
        float UsedGb,
        float TotalGb,
        float CachedGb,
        float AvailableGb,
        float SwapUsedGb,
        float SwapTotalGb);

    private readonly record struct NetworkSample(
        float DownBps,
        float UpBps,
        string InterfaceName,
        bool IsConnected);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetLogicalProcessorInformation(nint buffer, ref uint returnLength);

        [LibraryImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

        [LibraryImport("iphlpapi.dll")]
        internal static partial uint GetIfTable2(out nint table);

        [LibraryImport("iphlpapi.dll")]
        internal static partial void FreeMibTable(nint memory);
    }
}
