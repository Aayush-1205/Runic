using System.Globalization;
using System.IO;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven wallpaper & Windows accent color reader (zero polling).
/// Reads the active wallpaper path via SPI_GETDESKWALLPAPER and Windows DWM accent color
/// from the registry, then invokes an optional injected image-color extractor on a background
/// thread to keep the UI thread completely non-blocking.
/// </summary>
public sealed class Win32WallpaperAccentService : IWallpaperAccentService
{
    private const int MaxWallpaperPathChars = 520;
    private readonly Func<string, (string AccentHex, string SurfaceTintHex)?>? _imageColorExtractor;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _refreshCts;
    private WallpaperAccentSnapshot _current = WallpaperAccentSnapshot.Empty;
    private bool _started;
    private bool _disposed;

    public event EventHandler<WallpaperAccentSnapshot>? Changed;

    public WallpaperAccentSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public Win32WallpaperAccentService(Func<string, (string AccentHex, string SurfaceTintHex)?>? imageColorExtractor = null)
    {
        _imageColorExtractor = imageColorExtractor;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        Refresh();
    }

    public void Refresh()
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            CancellationTokenSource cts = new();
            _refreshCts = cts;
            token = cts.Token;
        }

        _ = RefreshAsync(token);
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            WallpaperAccentSnapshot next = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? wallpaperPath = ReadWallpaperPath();
                string? windowsAccentHex = ReadWindowsAccentHex();
                string? wallpaperAccentHex = null;
                string? wallpaperSurfaceTintHex = null;

                if (_imageColorExtractor is not null
                    && !string.IsNullOrWhiteSpace(wallpaperPath)
                    && File.Exists(wallpaperPath))
                {
                    (string AccentHex, string SurfaceTintHex)? extracted = _imageColorExtractor(wallpaperPath);
                    if (extracted is { } colors)
                    {
                        wallpaperAccentHex = colors.AccentHex;
                        wallpaperSurfaceTintHex = colors.SurfaceTintHex;
                    }
                }

                bool available = !string.IsNullOrWhiteSpace(wallpaperAccentHex)
                              || !string.IsNullOrWhiteSpace(windowsAccentHex);

                return new WallpaperAccentSnapshot(
                    available,
                    wallpaperPath,
                    wallpaperAccentHex,
                    wallpaperSurfaceTintHex,
                    windowsAccentHex);
            }, cancellationToken).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            bool changed;
            lock (_gate)
            {
                changed = next != _current;
                _current = next;
            }

            if (changed)
            {
                Changed?.Invoke(this, next);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer wallpaper refresh or shutdown.
        }
        catch (IOException)
        {
            // Wallpaper file temporarily unavailable; keep last snapshot.
        }
        catch (UnauthorizedAccessException)
        {
            // Wallpaper file inaccessible; keep last snapshot.
        }
    }

    private static string? ReadWallpaperPath()
    {
        string? spiPath = null;
        try
        {
            unsafe
            {
                Span<char> buffer = stackalloc char[MaxWallpaperPathChars];
                buffer.Clear();
                fixed (char* ptr = buffer)
                {
                    bool ok = PInvoke.SystemParametersInfo(
                        SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETDESKWALLPAPER,
                        (uint)buffer.Length,
                        ptr,
                        0);
                    if (ok)
                    {
                        int length = buffer.IndexOf('\0');
                        string path = length >= 0
                            ? new string(buffer[..length])
                            : new string(buffer);
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            spiPath = path.Trim();
                        }
                    }
                }
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Fall through to TranscodedWallpaper fallback.
        }

        if (!string.IsNullOrWhiteSpace(spiPath) && File.Exists(spiPath))
        {
            return spiPath;
        }

        // Windows 11 Spotlight / Slideshow often stores the rendered image in TranscodedWallpaper.
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string transcoded = Path.Combine(appData, "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : spiPath;
    }

    private static string? ReadWindowsAccentHex()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", writable: false);
            if (key?.GetValue("AccentColor") is int abgrSigned)
            {
                uint abgr = unchecked((uint)abgrSigned);
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
            }

            if (key?.GetValue("ColorizationColor") is int argbSigned)
            {
                uint argb = unchecked((uint)argbSigned);
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
            }
        }
        catch (System.Security.SecurityException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = null;
        }
    }
}
