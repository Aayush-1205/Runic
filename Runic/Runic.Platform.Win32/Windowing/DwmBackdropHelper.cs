using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Runic.Core.Models;

namespace Runic.Platform.Win32.Windowing;

/// <summary>
/// Safely applies Windows 11 DWM backdrop attributes (Acrylic / Mica / None) on eligible
/// non-layered rectangular windows without crashing on older builds or unsupported modes.
/// Returns false when the caller should fall back to SkiaSharp FrostedNoise rendering.
/// </summary>
public static class DwmBackdropHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;      // Mica
    private const int DwmsbtTransientWindow = 3; // Acrylic

    public static bool TryApplyBackdrop(nint hwnd, BackdropMode mode, bool isDarkMode, bool isLayeredPerPixelAlpha)
    {
        if (hwnd == 0)
        {
            return false;
        }

        // Windows 11 DWMWA_SYSTEMBACKDROP_TYPE conflicts with per-pixel alpha UpdateLayeredWindowIndirect.
        // Callers using per-pixel layered windows always fall back cleanly to SkiaSharp FrostedNoise.
        if (isLayeredPerPixelAlpha)
        {
            return false;
        }

        int backdropType = mode switch
        {
            BackdropMode.DwmAcrylic => DwmsbtTransientWindow,
            BackdropMode.DwmMica => DwmsbtMainWindow,
            _ => DwmsbtNone,
        };

        try
        {
            unsafe
            {
                HWND window = new(hwnd);
                int darkFlag = isDarkMode ? 1 : 0;
                _ = PInvoke.DwmSetWindowAttribute(
                    window,
                    (DWMWINDOWATTRIBUTE)DwmwaUseImmersiveDarkMode,
                    &darkFlag,
                    sizeof(int));

                HRESULT hr = PInvoke.DwmSetWindowAttribute(
                    window,
                    (DWMWINDOWATTRIBUTE)DwmwaSystemBackdropType,
                    &backdropType,
                    sizeof(int));

                return hr.Succeeded && backdropType != DwmsbtNone;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }
}
