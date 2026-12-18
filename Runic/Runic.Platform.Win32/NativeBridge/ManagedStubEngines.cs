using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.NativeBridge;

/// <summary>
/// Safe managed no-op stubs backing future Rust-swappable INativeEngine contracts.
/// </summary>
public sealed class StubAudioSpectrumProvider : IAudioSpectrumProvider
{
    public string EngineId => "audio.spectrum.stub";
    public EngineBackendKind Backend => EngineBackendKind.ManagedStub;
    public bool IsAvailable => false;
    public AudioSessionState CurrentSession => AudioSessionState.Inactive;

    public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public bool StartCapture(int bandCount, int targetFps) => false;

    public bool TryReadBands(Span<float> destination, out float peakDb)
    {
        destination.Clear();
        peakDb = float.NegativeInfinity;
        return false;
    }
}

public sealed class StubScreenCaptureProvider : IScreenCaptureProvider
{
    public string EngineId => "screen.capture.stub";
    public EngineBackendKind Backend => EngineBackendKind.ManagedStub;
    public bool IsAvailable => false;

    public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask<PixelFrame?> CaptureRegionAsync(RectI screenRect, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<PixelFrame?>(null);

    public ValueTask<PixelFrame?> CaptureActiveWindowAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<PixelFrame?>(null);
}

public sealed class StubHardwareSensorProvider : IHardwareSensorProvider
{
    public string EngineId => "hardware.sensors.stub";
    public EngineBackendKind Backend => EngineBackendKind.ManagedStub;
    public bool IsAvailable => false;
    public TimeSpan MinimumPollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public HardwareMetricsSnapshot GetLatestSnapshot() =>
        new(0f, null, null, null, null, DateTimeOffset.UtcNow);
}

public sealed class StubFileConversionProvider : IFileConversionProvider
{
    public string EngineId => "file.conversion.stub";
    public EngineBackendKind Backend => EngineBackendKind.ManagedStub;
    public bool IsAvailable => false;
    public IReadOnlyList<string> SupportedFormats { get; } = [];

    public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask<ConversionResult> ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new ConversionResult(false, null, "No conversion engine backend is installed."));
}

/// <summary>
/// Phase 0 no-op AppBar guard; Phase 1 wires active SHAppBarMessage ABM_REMOVE registrations here.
/// </summary>
public sealed class NoOpAppBarCleanupGuard : IAppBarCleanupGuard
{
    public void UnregisterAllSafe()
    {
        // Phase 1 registers native AppBarController cleanup here.
    }
}
