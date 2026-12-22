using Runic.Core.Contracts;

namespace Runic.Platform.Win32.NativeBridge;

/// <summary>
/// Clean managed stub for future DSP/EQ audio effect backends (APO / WASAPI / Rust DLL).
/// </summary>
public sealed class ManagedAudioEffectsStub : IAudioEffectsService
{
    private static readonly AudioEffectPreset[] s_presets =
    [
        AudioEffectPreset.Flat,
        AudioEffectPreset.BassBoost,
        AudioEffectPreset.VocalClarity,
        AudioEffectPreset.Balanced,
    ];

    private readonly Lock _gate = new();
    private AudioEffectPreset _activePreset = AudioEffectPreset.Flat;

    public IReadOnlyList<AudioEffectPreset> AvailablePresets => s_presets;

    public AudioEffectsSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return new AudioEffectsSnapshot(
                    IsBackendAvailable: false,
                    BackendName: "ManagedStub",
                    ActivePreset: _activePreset);
            }
        }
    }

    public event EventHandler<AudioEffectsSnapshot>? Changed;

    public void SetPreset(AudioEffectPreset preset)
    {
        AudioEffectsSnapshot snapshot;
        lock (_gate)
        {
            if (_activePreset == preset)
            {
                return;
            }

            _activePreset = preset;
            snapshot = new AudioEffectsSnapshot(false, "ManagedStub", _activePreset);
        }

        Changed?.Invoke(this, snapshot);
    }
}
