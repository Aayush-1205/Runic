using Runic.Core.Models;

namespace Runic.Core.Contracts;

public enum EngineBackendKind
{
    ManagedStub = 0,
    Managed = 1,
    RustNative = 2,
}

/// <summary>
/// Base seam for heavy/OS-level engines that can later be swapped to native Rust DLLs via P/Invoke.
/// </summary>
public interface INativeEngine
{
    string EngineId { get; }
    EngineBackendKind Backend { get; }
    bool IsAvailable { get; }

    ValueTask StartAsync(CancellationToken cancellationToken = default);
    ValueTask StopAsync(CancellationToken cancellationToken = default);
}

public enum AudioSessionState
{
    Inactive = 0,
    Active = 1,
    Paused = 2,
}

public interface IAudioSpectrumProvider : INativeEngine
{
    AudioSessionState CurrentSession { get; }
    bool StartCapture(int bandCount, int targetFps);
    bool TryReadBands(Span<float> destination, out float peakDb);
}

public sealed record PixelFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> BgraPixels);

public interface IScreenCaptureProvider : INativeEngine
{
    ValueTask<PixelFrame?> CaptureRegionAsync(RectI screenRect, CancellationToken cancellationToken = default);
    ValueTask<PixelFrame?> CaptureActiveWindowAsync(CancellationToken cancellationToken = default);
}

public readonly record struct HardwareMetricsSnapshot(
    float CpuUsagePercent,
    float? CpuTempCelsius,
    float? GpuUsagePercent,
    float? GpuTempCelsius,
    float? BatteryWatts,
    DateTimeOffset SampledAtUtc,
    float? GpuVramUsedGb = null,
    float? GpuSharedUsedGb = null);

public interface IHardwareSensorProvider : INativeEngine
{
    TimeSpan MinimumPollInterval { get; set; }
    HardwareMetricsSnapshot GetLatestSnapshot();
}

public sealed record ConversionRequest(string SourcePath, string TargetPath, string TargetFormat);

public sealed record ConversionResult(bool Succeeded, string? OutputPath, string? ErrorMessage);

public interface IFileConversionProvider : INativeEngine
{
    IReadOnlyList<string> SupportedFormats { get; }
    ValueTask<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}
