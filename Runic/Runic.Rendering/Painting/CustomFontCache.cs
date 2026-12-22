using Runic.Core.Contracts;
using SkiaSharp;

namespace Runic.Rendering.Painting;

/// <summary>
/// Manages built-in font presets and custom uploaded .ttf/.otf fonts in %APPDATA%\Runic\fonts\,
/// caching loaded SKTypeface handles with automatic fallback to Segoe UI Variable Text.
/// </summary>
public sealed class CustomFontCache : IFontLibraryService, IDisposable
{
    private const long MaxFontFileBytes = 25 * 1024 * 1024;
    private static readonly string[] s_allowedExtensions = [".ttf", ".otf"];

    private static readonly FontEntry[] s_builtInFonts =
    [
        new("Segoe UI Variable Text", "Segoe UI Variable Text", null, false),
        new("Cascadia Code", "Cascadia Code", null, false),
        new("JetBrains Mono", "JetBrains Mono", null, false),
        new("Inter", "Inter", null, false),
        new("Segoe UI", "Segoe UI", null, false),
    ];

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SKTypeface> _fileTypefaces = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public string FontsDirectoryPath { get; }

    public CustomFontCache()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic", "fonts"))
    {
    }

    public CustomFontCache(string fontsDirectoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fontsDirectoryPath);
        FontsDirectoryPath = fontsDirectoryPath;
    }

    public IReadOnlyList<FontEntry> GetAvailableFonts()
    {
        List<FontEntry> entries = [.. s_builtInFonts];

        if (!Directory.Exists(FontsDirectoryPath))
        {
            return entries;
        }

        try
        {
            foreach (string filePath in Directory.EnumerateFiles(FontsDirectoryPath))
            {
                string ext = Path.GetExtension(filePath);
                if (!IsAllowedExtension(ext))
                {
                    continue;
                }

                string fileName = Path.GetFileNameWithoutExtension(filePath);
                SKTypeface? tf = TryLoadFromFile(filePath);
                string family = tf is not null && !string.IsNullOrWhiteSpace(tf.FamilyName)
                    ? tf.FamilyName
                    : fileName;
                entries.Add(new FontEntry($"{family} ({Path.GetFileName(filePath)})", family, filePath, true));
            }
        }
        catch (IOException)
        {
            // Keep built-in fonts available if folder cannot be enumerated.
        }
        catch (UnauthorizedAccessException)
        {
            // Keep built-in fonts available if folder cannot be enumerated.
        }

        return entries;
    }

    public FontEntry? ImportFont(string sourceFilePath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            errorMessage = "Font file was not found.";
            return null;
        }

        string ext = Path.GetExtension(sourceFilePath);
        if (!IsAllowedExtension(ext))
        {
            errorMessage = "Only .ttf and .otf font files are supported.";
            return null;
        }

        FileInfo fi = new(sourceFilePath);
        if (fi.Length <= 0 || fi.Length > MaxFontFileBytes)
        {
            errorMessage = "Font file must be between 1 byte and 25 MB.";
            return null;
        }

        using (SKTypeface? probe = SKTypeface.FromFile(sourceFilePath))
        {
            if (probe is null)
            {
                errorMessage = "The selected file is not a valid TrueType or OpenType font.";
                return null;
            }
        }

        Directory.CreateDirectory(FontsDirectoryPath);
        string safeFileName = Path.GetFileName(sourceFilePath);
        string destination = Path.Combine(FontsDirectoryPath, safeFileName);
        if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourceFilePath, destination, overwrite: true);
        }

        lock (_gate)
        {
            if (_fileTypefaces.Remove(destination, out SKTypeface? old))
            {
                old.Dispose();
            }
        }

        SKTypeface? loaded = TryLoadFromFile(destination);
        string family = loaded is not null && !string.IsNullOrWhiteSpace(loaded.FamilyName)
            ? loaded.FamilyName
            : Path.GetFileNameWithoutExtension(safeFileName);
        return new FontEntry($"{family} ({safeFileName})", family, destination, true);
    }

    public bool DeleteCustomFont(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string safeName = Path.GetFileName(fileName);
        string fullPath = Path.Combine(FontsDirectoryPath, safeName);
        if (!File.Exists(fullPath))
        {
            return false;
        }

        lock (_gate)
        {
            if (_fileTypefaces.Remove(fullPath, out SKTypeface? old))
            {
                old.Dispose();
            }
        }

        try
        {
            File.Delete(fullPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public SKTypeface? TryLoadFromFile(string? filePath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (ArgumentException)
        {
            return null;
        }

        lock (_gate)
        {
            if (_fileTypefaces.TryGetValue(fullPath, out SKTypeface? cached))
            {
                return cached;
            }

            if (!File.Exists(fullPath) || !IsAllowedExtension(Path.GetExtension(fullPath)))
            {
                return null;
            }

            SKTypeface? loaded = SKTypeface.FromFile(fullPath);
            if (loaded is null)
            {
                return null;
            }

            _fileTypefaces[fullPath] = loaded;
            return loaded;
        }
    }

    private static bool IsAllowedExtension(string extension)
    {
        for (int i = 0; i < s_allowedExtensions.Length; i++)
        {
            if (string.Equals(extension, s_allowedExtensions[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
            foreach (SKTypeface tf in _fileTypefaces.Values)
            {
                tf.Dispose();
            }

            _fileTypefaces.Clear();
        }
    }
}
