using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PathShape = System.Windows.Shapes.Path;

namespace Runic.App.Customizer;

/// <summary>
/// Frozen monochrome vector geometries sized cleanly inside 16x16 viewboxes.
/// Zero external assets or font-glyph dependencies.
/// </summary>
internal static class CustomizerIcons
{
    public static readonly Geometry RunicMark = Freeze("M12 1.4L21.2 6.7V17.3L12 22.6L2.8 17.3V6.7Z M7.9 4.9L9.8 6V6.9H13.5L16.2 9.3V11.6L13.2 13.9L16.8 19H14.5L11.4 14.3H9.8V18.4L7.9 19.4Z M9.8 8.7V12.5H12.4L14.2 11V10L12.7 8.7Z");
    public static readonly Geometry Home = Freeze("M3 10.5L12 3L21 10.5V20A1 1 0 0 1 20 21H15V14H9V21H4A1 1 0 0 1 3 20Z");
    public static readonly Geometry Layout = Freeze("M3 6A2 2 0 0 1 5 4H19A2 2 0 0 1 21 6V18A2 2 0 0 1 19 20H5A2 2 0 0 1 3 18Z M3 10H21 M9 10V20");
    public static readonly Geometry Modules = Freeze("M4 4H10V10H4Z M14 4H20V10H14Z M4 14H10V20H4Z M14 14H20V20H14Z");
    public static readonly Geometry Palette = Freeze("M12 3A9 9 0 0 0 3 12A9 9 0 0 0 12 21A2.5 2.5 0 0 0 14.5 18.5C14.5 17.7 14.1 17 13.7 16.5C13.3 16 13.7 15.2 14.4 15.2H17A4 4 0 0 0 21 11.2C21 6.7 17 3 12 3Z");
    public static readonly Geometry Behavior = Freeze("M12 3L19 6V11.5C19 16 15.8 19.7 12 21C8.2 19.7 5 16 5 11.5V6Z");
    public static readonly Geometry Motion = Freeze("M3 12C6 12 6.5 5 9.5 5C12.5 5 11.5 19 14.5 19C17.5 19 18 12 21 12");
    public static readonly Geometry Advanced = Freeze("M12 8.5A3.5 3.5 0 1 0 12 15.5A3.5 3.5 0 1 0 12 8.5Z M19.4 15A1.7 1.7 0 0 0 19.7 16.8L19.8 16.9A2 2 0 1 1 17 19.7L16.9 19.6A1.7 1.7 0 0 0 15.1 19.3A1.7 1.7 0 0 0 14.1 20.8V21A2 2 0 1 1 10.1 21V20.9A1.7 1.7 0 0 0 9 19.4A1.7 1.7 0 0 0 7.2 19.7L7.1 19.8A2 2 0 1 1 4.3 17L4.4 16.9A1.7 1.7 0 0 0 4.7 15.1A1.7 1.7 0 0 0 3.2 14.1H3A2 2 0 1 1 3 10.1H3.1A1.7 1.7 0 0 0 4.6 9A1.7 1.7 0 0 0 4.3 7.2L4.2 7.1A2 2 0 1 1 7 4.3L7.1 4.4A1.7 1.7 0 0 0 8.9 4.7H9A1.7 1.7 0 0 0 10 3.2V3A2 2 0 1 1 14 3V3.1A1.7 1.7 0 0 0 15 4.6A1.7 1.7 0 0 0 16.8 4.3L16.9 4.2A2 2 0 1 1 19.7 7L19.6 7.1A1.7 1.7 0 0 0 19.3 8.9V9A1.7 1.7 0 0 0 20.8 10H21A2 2 0 1 1 21 14H20.9A1.7 1.7 0 0 0 19.4 15Z");

    public static readonly Geometry WinMin = Freeze("M5 12H19");
    public static readonly Geometry WinMax = Freeze("M5.5 5.5H18.5V18.5H5.5Z");
    public static readonly Geometry WinRestore = Freeze("M7 9H15V17H7Z M9 9V6.5H17.5V15H15");
    public static readonly Geometry WinClose = Freeze("M6 6L18 18 M18 6L6 18");

    public static readonly Geometry Folder = Freeze("M3 6A2 2 0 0 1 5 4H9L11 6.5H19A2 2 0 0 1 21 8.5V18A2 2 0 0 1 19 20H5A2 2 0 0 1 3 18Z");
    public static readonly Geometry FileText = Freeze("M6 3H14L19 8V20A1 1 0 0 1 18 21H6A1 1 0 0 1 5 20V4A1 1 0 0 1 6 3Z M14 3V8H19 M8 13H16 M8 17H13");
    public static readonly Geometry Plug = Freeze("M9 3V8 M15 3V8 M7 8H17V12A5 5 0 0 1 12 17A5 5 0 0 1 7 12Z M12 17V21");
    public static readonly Geometry Type = Freeze("M5 5H19 M12 5V19 M9 19H15");
    public static readonly Geometry Refresh = Freeze("M20 11A8 8 0 1 0 18.2 17 M20 4V11H13");
    public static readonly Geometry Search = Freeze("M11 4A7 7 0 1 0 11 18A7 7 0 1 0 11 4Z M20 20L16 16");
    public static readonly Geometry Check = Freeze("M5 12.5L9.5 17L19 7");
    public static readonly Geometry Plus = Freeze("M12 5V19 M5 12H19");
    public static readonly Geometry ChevronDown = Freeze("M6 9L12 15L18 9");
    public static readonly Geometry ChevronRight = Freeze("M9 6L15 12L9 18");
    public static readonly Geometry Eye = Freeze("M2.5 12S6 6 12 6S21.5 12 21.5 12S18 18 12 18S2.5 12 2.5 12Z M12 9A3 3 0 1 0 12 15A3 3 0 1 0 12 9Z");
    public static readonly Geometry Clock = Freeze("M12 4A8 8 0 1 0 12 20A8 8 0 1 0 12 4Z M12 8V12L15 14");
    public static readonly Geometry Music = Freeze("M9 17V6L19 4V15 M9 17A2 2 0 1 1 5 17A2 2 0 1 1 9 17Z M19 15A2 2 0 1 1 15 15A2 2 0 1 1 19 15Z");
    public static readonly Geometry Cpu = Freeze("M7 7H17V17H7Z M10 3V7 M14 3V7 M10 17V21 M14 17V21 M3 10H7 M3 14H7 M17 10H21 M17 14H21");
    public static readonly Geometry Sliders = Freeze("M4 7H14 M18 7H20 M14 5V9 M4 17H8 M12 17H20 M8 15V19");
    public static readonly Geometry Clipboard = Freeze("M9 4H15V7H9Z M6 6H18A1 1 0 0 1 19 7V20A1 1 0 0 1 18 21H6A1 1 0 0 1 5 20V7A1 1 0 0 1 6 6Z");
    public static readonly Geometry Cloud = Freeze("M7 18H18A4 4 0 0 0 18.5 10.1A5.5 5.5 0 0 0 8 8.5A4.5 4.5 0 0 0 7 18Z");
    public static readonly Geometry Terminal = Freeze("M4 6L10 12L4 18 M12 18H20");
    public static readonly Geometry Bell = Freeze("M18 16H6L7.5 14V10A4.5 4.5 0 0 1 16.5 10V14Z M10 18A2 2 0 0 0 14 18");
    public static readonly Geometry Globe = Freeze("M12 3A9 9 0 1 0 12 21A9 9 0 1 0 12 3Z M3 12H21 M12 3C9 7 9 17 12 21C15 17 15 7 12 3Z");
    public static readonly Geometry Camera = Freeze("M4 8H7L9 5H15L17 8H20A1 1 0 0 1 21 9V18A1 1 0 0 1 20 19H4A1 1 0 0 1 3 18V9A1 1 0 0 1 4 8Z M12 10.5A3 3 0 1 0 12 16.5A3 3 0 1 0 12 10.5Z");
    public static readonly Geometry Power = Freeze("M12 3V11 M7.5 5.8A7.5 7.5 0 1 0 16.5 5.8");
    public static readonly Geometry Volume = Freeze("M4 9.5H7.5L12 5.5V18.5L7.5 14.5H4Z M15.5 9A4 4 0 0 1 15.5 15 M18 6.8A7 7 0 0 1 18 17.2");
    public static readonly Geometry Battery = Freeze("M3 8A2 2 0 0 1 5 6H17A2 2 0 0 1 19 8V16A2 2 0 0 1 17 18H5A2 2 0 0 1 3 16Z M21 10.5V13.5 M6.5 9.5H13.5V14.5H6.5Z");
    public static readonly Geometry Spark = Freeze("M12 3L14 9L20 11L14 13L12 19L10 13L4 11L10 9Z");
    public static readonly Geometry Keyboard = Freeze("M3 7A2 2 0 0 1 5 5H19A2 2 0 0 1 21 7V17A2 2 0 0 1 19 19H5A2 2 0 0 1 3 17Z M7 9H8 M11 9H12 M15 9H16 M7 13H17");

    public static Viewbox Create(Geometry geometry, double size, Brush strokeBrush, double strokeThickness = 1.7)
    {
        PathShape path = new()
        {
            Data = geometry,
            Stroke = strokeBrush,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 24,
            Height = 24,
        };

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = path,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static Geometry ForRune(string runeId) => runeId.ToLowerInvariant() switch
    {
        "runic.clock" => Clock,
        "runic.media" => Music,
        "runic.volume" => Volume,
        "runic.battery" => Battery,
        "runic.system" => Sliders,
        "runic.activewindow" => Layout,
        "runic.clipboard" => Clipboard,
        "runic.fileshelf" => Folder,
        "runic.cpu" => Cpu,
        "runic.ram" => Sliders,
        "runic.gpu" => Spark,
        "runic.traffic" => Globe,
        "runic.stats" => Cpu,
        "runic.weather" => Cloud,
        "runic.timer" => Clock,
        "runic.tasks" => Check,
        "runic.notes" => FileText,
        "runic.aiagent" => Spark,
        "runic.servers" => Terminal,
        "runic.capture" => Camera,
        "runic.notifications" => Bell,
        "runic.webdrawer" => Globe,
        "runic.launcher" => Modules,
        "runic.power" => Power,
        "debug.status" => Cpu,
        _ => Plug,
    };

    private static readonly Uri s_appIconUri = new("pack://application:,,,/runic.ico", UriKind.Absolute);
    private static readonly Dictionary<int, BitmapFrame> s_iconFrameCache = [];

    /// <summary>
    /// Selects a crisp high-resolution frame from the embedded multi-size ICO
    /// so WPF downsamples cleanly instead of stretching a 16x16 or 24x24 frame.
    /// </summary>
    public static BitmapFrame? LoadAppIconFrame(int minPixelSize)
    {
        if (s_iconFrameCache.TryGetValue(minPixelSize, out BitmapFrame? cached))
        {
            return cached;
        }

        try
        {
            BitmapDecoder decoder = BitmapDecoder.Create(
                s_appIconUri,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            BitmapFrame? best = null;
            BitmapFrame? largest = null;
            for (int i = 0; i < decoder.Frames.Count; i++)
            {
                BitmapFrame frame = decoder.Frames[i];
                if (largest is null || frame.PixelWidth > largest.PixelWidth)
                {
                    largest = frame;
                }

                if (frame.PixelWidth >= minPixelSize && (best is null || frame.PixelWidth < best.PixelWidth))
                {
                    best = frame;
                }
            }

            BitmapFrame? chosen = best ?? largest;
            if (chosen is not null)
            {
                if (chosen.CanFreeze)
                {
                    chosen.Freeze();
                }

                s_iconFrameCache[minPixelSize] = chosen;
            }

            return chosen;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    private static Geometry Freeze(string pathData)
    {
        Geometry g = Geometry.Parse(pathData);
        if (g.CanFreeze)
        {
            g.Freeze();
        }

        return g;
    }
}
