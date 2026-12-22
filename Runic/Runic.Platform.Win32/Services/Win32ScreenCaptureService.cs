using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Launches Windows Snipping Tool (ms-screenclip:) and screen recording shortcut (default Win+Alt+R),
/// maintaining an active recording indicator state. Uses IScreenCaptureProvider seam for future native capture.
/// </summary>
public sealed partial class Win32ScreenCaptureService : ICaptureController
{
    private const uint KeyEventFKeyUp = 0x0002;
    private const byte VkLWin = 0x5B;
    private const byte VkMenu = 0x12;

    private readonly Lock _gate = new();
    private readonly IScreenCaptureProvider _captureProvider;
    private CaptureStateSnapshot _current = CaptureStateSnapshot.Idle;

    public CaptureStateSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<CaptureStateSnapshot>? Changed;

    public Win32ScreenCaptureService(IScreenCaptureProvider captureProvider)
    {
        ArgumentNullException.ThrowIfNull(captureProvider);
        _captureProvider = captureProvider;
    }

    public void ConfigureHotkey(string gesture)
    {
        string normalized = string.IsNullOrWhiteSpace(gesture) ? "Win+Alt+R" : gesture.Trim();
        CaptureStateSnapshot next;
        lock (_gate)
        {
            next = _current with { RecordHotkeyGesture = normalized };
            _current = next;
        }

        Changed?.Invoke(this, next);
    }

    public bool TriggerScreenshot(out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (_captureProvider.IsAvailable)
            {
                _ = _captureProvider.CaptureActiveWindowAsync().AsTask();
                return true;
            }

            _ = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool TriggerRecordingToggle(out string? errorMessage)
    {
        errorMessage = null;
        bool nextRecording;
        string gesture;
        CaptureStateSnapshot next;

        lock (_gate)
        {
            nextRecording = !_current.IsRecording;
            gesture = _current.RecordHotkeyGesture;
            next = _current with
            {
                IsRecording = nextRecording,
                RecordingStartedUtc = nextRecording ? DateTimeOffset.UtcNow : null,
            };
            _current = next;
        }

        try
        {
            SendHotkeyChord(gesture);
            Changed?.Invoke(this, next);
            return true;
        }
        catch (DllNotFoundException ex)
        {
            errorMessage = ex.Message;
            Changed?.Invoke(this, next);
            return false;
        }
    }

    public void SetRecordingIndicator(bool isRecording)
    {
        CaptureStateSnapshot next;
        lock (_gate)
        {
            if (_current.IsRecording == isRecording)
            {
                return;
            }

            next = _current with
            {
                IsRecording = isRecording,
                RecordingStartedUtc = isRecording ? DateTimeOffset.UtcNow : null,
            };
            _current = next;
        }

        Changed?.Invoke(this, next);
    }

    private static void SendHotkeyChord(string gesture)
    {
        byte vk = (byte)'R';
        bool useWin = true;
        bool useAlt = true;
        bool useCtrl = false;
        bool useShift = false;

        if (!string.IsNullOrWhiteSpace(gesture))
        {
            useWin = false;
            useAlt = false;
            string[] parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].ToUpperInvariant();
                switch (t)
                {
                    case "WIN" or "META":
                        useWin = true;
                        break;
                    case "ALT":
                        useAlt = true;
                        break;
                    case "CTRL" or "CONTROL":
                        useCtrl = true;
                        break;
                    case "SHIFT":
                        useShift = true;
                        break;
                    default:
                        if (t.Length == 1 && char.IsAsciiLetterOrDigit(t[0]))
                        {
                            vk = (byte)t[0];
                        }
                        break;
                }
            }
        }

        if (useWin) NativeMethods.keybd_event(VkLWin, 0, 0, 0);
        if (useCtrl) NativeMethods.keybd_event(0x11, 0, 0, 0);
        if (useAlt) NativeMethods.keybd_event(VkMenu, 0, 0, 0);
        if (useShift) NativeMethods.keybd_event(0x10, 0, 0, 0);

        NativeMethods.keybd_event(vk, 0, 0, 0);
        NativeMethods.keybd_event(vk, 0, KeyEventFKeyUp, 0);

        if (useShift) NativeMethods.keybd_event(0x10, 0, KeyEventFKeyUp, 0);
        if (useAlt) NativeMethods.keybd_event(VkMenu, 0, KeyEventFKeyUp, 0);
        if (useCtrl) NativeMethods.keybd_event(0x11, 0, KeyEventFKeyUp, 0);
        if (useWin) NativeMethods.keybd_event(VkLWin, 0, KeyEventFKeyUp, 0);
    }

    private static partial class NativeMethods
    {
        [LibraryImport("user32.dll")]
        internal static partial void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);
    }
}
