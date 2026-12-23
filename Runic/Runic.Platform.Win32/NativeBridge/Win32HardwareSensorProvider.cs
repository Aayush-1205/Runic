using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.NativeBridge;

/// <summary>
/// On-demand Windows PDH GPU sensor provider implementing <see cref="IHardwareSensorProvider"/>.
/// Reads 3D engine utilization (%), dedicated VRAM usage (GB), and shared GPU memory usage (GB)
/// strictly when sampled by <c>Win32SystemStatsService</c> — zero background timer or polling thread.
/// Gracefully returns <c>null</c> per counter on unsupported VMs or headless adapters.
/// </summary>
public sealed partial class Win32HardwareSensorProvider : IHardwareSensorProvider, IDisposable
{
    private const uint ErrorSuccess = 0;
    private const uint PdhMoreData = 0x800007D2u;
    private const uint PdhCstatusValidData = 0x00000000u;
    private const uint PdhCstatusNewData = 0x00000001u;
    private const uint PdhFmtDouble = 0x00000200u;
    private const double BytesPerGb = 1024d * 1024d * 1024d;

    private readonly Lock _gate = new();
    private nint _queryHandle;
    private nint _gpuUtilCounter;
    private nint _gpuDedicatedCounter;
    private nint _gpuSharedCounter;
    private nint _buffer;
    private int _bufferCapacity;
    private bool _initialized;
    private bool _hasBaseline;
    private bool _available;
    private bool _disposed;
    private HardwareMetricsSnapshot _lastSnapshot;
    private DateTimeOffset _lastSampleUtc = DateTimeOffset.MinValue;

    public string EngineId => "runic.sensors.pdh";
    public EngineBackendKind Backend => EngineBackendKind.Managed;
    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                if (!_initialized && !_disposed)
                {
                    InitializeLocked();
                }

                return _available;
            }
        }
    }

    public TimeSpan MinimumPollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_initialized && !_disposed)
            {
                InitializeLocked();
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dispose();
        return ValueTask.CompletedTask;
    }

    public HardwareMetricsSnapshot GetLatestSnapshot()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return default;
            }

            if (!_initialized)
            {
                InitializeLocked();
            }

            if (!_available || _queryHandle == 0)
            {
                return default;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_hasBaseline && (now - _lastSampleUtc) < MinimumPollInterval)
            {
                return _lastSnapshot;
            }

            try
            {
                uint status = NativeMethods.PdhCollectQueryData(_queryHandle);
                if (status != ErrorSuccess)
                {
                    return _lastSnapshot;
                }

                if (!_hasBaseline)
                {
                    // Rate counters (GPU Engine Utilization %) require two samples to produce a delta.
                    _hasBaseline = true;
                    float? initVram = ReadAdapterMemoryGb(_gpuDedicatedCounter);
                    float? initShared = ReadAdapterMemoryGb(_gpuSharedCounter);
                    _lastSnapshot = new HardwareMetricsSnapshot(
                        CpuUsagePercent: 0f,
                        CpuTempCelsius: null,
                        GpuUsagePercent: null,
                        GpuTempCelsius: null,
                        BatteryWatts: null,
                        SampledAtUtc: now,
                        GpuVramUsedGb: initVram,
                        GpuSharedUsedGb: initShared);
                    _lastSampleUtc = now;
                    return _lastSnapshot;
                }

                float? gpuUtil = ReadGpuUtilizationPercent(_gpuUtilCounter);
                float? vramUsedGb = ReadAdapterMemoryGb(_gpuDedicatedCounter);
                float? sharedUsedGb = ReadAdapterMemoryGb(_gpuSharedCounter);

                _lastSnapshot = new HardwareMetricsSnapshot(
                    CpuUsagePercent: 0f,
                    CpuTempCelsius: null,
                    GpuUsagePercent: gpuUtil,
                    GpuTempCelsius: null,
                    BatteryWatts: null,
                    SampledAtUtc: now,
                    GpuVramUsedGb: vramUsedGb,
                    GpuSharedUsedGb: sharedUsedGb);
                _lastSampleUtc = now;
                return _lastSnapshot;
            }
            catch (DllNotFoundException)
            {
                _available = false;
                return default;
            }
            catch (EntryPointNotFoundException)
            {
                _available = false;
                return default;
            }
        }
    }

    private void InitializeLocked()
    {
        _initialized = true;
        try
        {
            if (NativeMethods.PdhOpenQueryW(null, 0, out nint query) != ErrorSuccess || query == 0)
            {
                _available = false;
                return;
            }

            nint utilCounter = 0;
            nint dedicatedCounter = 0;
            nint sharedCounter = 0;

            bool hasUtil = NativeMethods.PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out utilCounter) == ErrorSuccess;
            bool hasDedicated = NativeMethods.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out dedicatedCounter) == ErrorSuccess;
            bool hasShared = NativeMethods.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Shared Usage", 0, out sharedCounter) == ErrorSuccess;

            if (!hasUtil && !hasDedicated && !hasShared)
            {
                _ = NativeMethods.PdhCloseQuery(query);
                _available = false;
                return;
            }

            _queryHandle = query;
            _gpuUtilCounter = hasUtil ? utilCounter : 0;
            _gpuDedicatedCounter = hasDedicated ? dedicatedCounter : 0;
            _gpuSharedCounter = hasShared ? sharedCounter : 0;
            _available = true;

            // Prime first baseline sample immediately so the first visible telemetry tick yields real % data.
            if (NativeMethods.PdhCollectQueryData(_queryHandle) == ErrorSuccess)
            {
                _hasBaseline = true;
                _lastSampleUtc = DateTimeOffset.UtcNow;
            }
        }
        catch (DllNotFoundException)
        {
            _available = false;
        }
        catch (EntryPointNotFoundException)
        {
            _available = false;
        }
    }

    private static float? ReadGpuUtilizationPercent(nint counterHandle)
    {
        if (counterHandle == 0)
        {
            return null;
        }

        // Match Windows Task Manager: sum utilization across processes per (adapter LUID, engine type),
        // then report the highest busy engine utilization clamped to 0..100%.
        Dictionary<(string Luid, string EngType), double> engineTotals = [];
        double maxUnknown = 0d;
        bool sawAny = false;

        bool ok = ForEachFormattedItem(counterHandle, (name, value) =>
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
            {
                return;
            }

            sawAny = true;
            if (!TryExtractGpuEngineKey(name, out string luid, out string engType))
            {
                if (value > maxUnknown)
                {
                    maxUnknown = value;
                }

                return;
            }

            (string Luid, string EngType) key = (luid, engType);
            engineTotals.TryGetValue(key, out double existing);
            engineTotals[key] = existing + value;
        });

        if (!ok || !sawAny)
        {
            return null;
        }

        double peak = maxUnknown;
        foreach (double engineSum in engineTotals.Values)
        {
            if (engineSum > peak)
            {
                peak = engineSum;
            }
        }

        return Math.Clamp((float)Math.Round(peak, 1), 0f, 100f);
    }

    private static bool TryExtractGpuEngineKey(string? instanceName, out string luid, out string engType)
    {
        luid = string.Empty;
        engType = string.Empty;
        if (string.IsNullOrEmpty(instanceName))
        {
            return false;
        }

        int luidIdx = instanceName.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
        int engIdx = instanceName.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (luidIdx < 0 || engIdx < 0)
        {
            return false;
        }

        int luidStart = luidIdx + 5;
        int luidEnd = instanceName.IndexOf("_phys_", luidStart, StringComparison.OrdinalIgnoreCase);
        if (luidEnd < 0)
        {
            luidEnd = instanceName.IndexOf("_eng_", luidStart, StringComparison.OrdinalIgnoreCase);
        }

        if (luidEnd <= luidStart)
        {
            return false;
        }

        int engStart = engIdx + 8;
        int engEnd = instanceName.IndexOf('_', engStart);
        engType = (engEnd > engStart ? instanceName[engStart..engEnd] : instanceName[engStart..]).ToUpperInvariant();
        luid = instanceName[luidStart..luidEnd].ToUpperInvariant();
        return luid.Length > 0 && engType.Length > 0;
    }

    private static float? ReadAdapterMemoryGb(nint counterHandle)
    {
        if (counterHandle == 0)
        {
            return null;
        }

        double maxBytes = 0d;
        bool sawValid = false;

        bool ok = ForEachFormattedItem(counterHandle, (_, value) =>
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
            {
                return;
            }

            sawValid = true;
            if (value > maxBytes)
            {
                maxBytes = value;
            }
        });

        if (!ok || !sawValid)
        {
            return null;
        }

        return MathF.Round((float)(maxBytes / BytesPerGb), 1);
    }

    private bool ForEachFormattedItem(nint counterHandle, Action<string?, double> visitor)
    {
        uint bufferSize = (uint)_bufferCapacity;
        uint itemCount = 0;
        uint status = NativeMethods.PdhGetFormattedCounterArrayW(counterHandle, PdhFmtDouble, ref bufferSize, out itemCount, _buffer);
        if (status == PdhMoreData || _buffer == 0)
        {
            if (bufferSize == 0 || bufferSize > 8_388_608)
            {
                return false;
            }

            if (bufferSize > (uint)_bufferCapacity)
            {
                int nextCapacity = (int)Math.Min(8_388_608u, Math.Max(bufferSize, (uint)bufferSize + 4096u));
                nint nextBuffer = _buffer == 0
                    ? Marshal.AllocHGlobal(nextCapacity)
                    : Marshal.ReAllocHGlobal(_buffer, nextCapacity);
                _buffer = nextBuffer;
                _bufferCapacity = nextCapacity;
            }

            bufferSize = (uint)_bufferCapacity;
            status = NativeMethods.PdhGetFormattedCounterArrayW(counterHandle, PdhFmtDouble, ref bufferSize, out itemCount, _buffer);
        }

        if (status != ErrorSuccess || itemCount == 0 || _buffer == 0)
        {
            return false;
        }

        int itemSize = Marshal.SizeOf<PdhFmtCounterValueItemW>();
        for (uint i = 0; i < itemCount; i++)
        {
            nint itemPtr = _buffer + (int)(i * (uint)itemSize);
            PdhFmtCounterValueItemW item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(itemPtr);
            if (item.CStatus is not (PdhCstatusValidData or PdhCstatusNewData))
            {
                continue;
            }

            string? name = item.SzName != 0 ? Marshal.PtrToStringUni(item.SzName) : null;
            visitor(name, item.DoubleValue);
        }

        return true;
    }

    public void Dispose()
    {
        nint query;
        nint buffer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _available = false;
            query = _queryHandle;
            _queryHandle = 0;
            _gpuUtilCounter = 0;
            _gpuDedicatedCounter = 0;
            _gpuSharedCounter = 0;
            buffer = _buffer;
            _buffer = 0;
            _bufferCapacity = 0;
        }

        if (buffer != 0)
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (query != 0)
        {
            try
            {
                _ = NativeMethods.PdhCloseQuery(query);
            }
            catch (DllNotFoundException)
            {
                // Ignore during shutdown.
            }
            catch (EntryPointNotFoundException)
            {
                // Ignore during shutdown.
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItemW
    {
        public nint SzName;
        public uint CStatus;
        public double DoubleValue;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint PdhOpenQueryW(string? szDataSource, nuint dwUserData, out nint phQuery);

        [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nuint dwUserData, out nint phCounter);

        [LibraryImport("pdh.dll")]
        internal static partial uint PdhCollectQueryData(nint hQuery);

        [LibraryImport("pdh.dll")]
        internal static partial uint PdhGetFormattedCounterArrayW(
            nint hCounter,
            uint dwFormat,
            ref uint lpdwBufferSize,
            out uint lpdwItemCount,
            nint itemBuffer);

        [LibraryImport("pdh.dll")]
        internal static partial uint PdhCloseQuery(nint hQuery);
    }
}
