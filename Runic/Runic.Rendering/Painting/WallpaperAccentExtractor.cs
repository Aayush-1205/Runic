using System.Globalization;
using SkiaSharp;

namespace Runic.Rendering.Painting;

/// <summary>
/// Decodes a downscaled wallpaper thumbnail on a background thread and extracts a readable
/// vibrant accent hex color plus a matching dark surface tint hex.
/// </summary>
public static class WallpaperAccentExtractor
{
    private const int SampleDimension = 48;

    public static (string AccentHex, string SurfaceTintHex)? ExtractFromBytes(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using SKBitmap? full = SKBitmap.Decode(imageBytes);
            return full is null || full.Width <= 0 || full.Height <= 0
                ? null
                : ExtractFromBitmap(full);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    public static (string AccentHex, string SurfaceTintHex)? ExtractFromFile(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return null;
        }

        try
        {
            using SKBitmap? full = SKBitmap.Decode(imagePath);
            return full is null || full.Width <= 0 || full.Height <= 0
                ? null
                : ExtractFromBitmap(full);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static (string AccentHex, string SurfaceTintHex)? ExtractFromBitmap(SKBitmap full)
    {
        SKImageInfo info = new(SampleDimension, SampleDimension, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using SKBitmap small = new(info);
        if (!full.ScalePixels(small, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)))
        {
            return null;
        }

        int[] bucketCounts = new int[24];
        float[] bucketR = new float[24];
        float[] bucketG = new float[24];
        float[] bucketB = new float[24];
        double totalR = 0;
        double totalG = 0;
        double totalB = 0;
        int totalPixels = 0;

        for (int y = 0; y < small.Height; y++)
        {
            for (int x = 0; x < small.Width; x++)
            {
                SKColor px = small.GetPixel(x, y);
                if (px.Alpha < 128)
                {
                    continue;
                }

                totalR += px.Red;
                totalG += px.Green;
                totalB += px.Blue;
                totalPixels++;

                px.ToHsl(out float h, out float s, out float l);
                if (s < 18f || l < 12f || l > 90f)
                {
                    continue;
                }

                int bucket = Math.Clamp((int)(h / 15f), 0, 23);
                float weight = s / 100f;
                bucketCounts[bucket]++;
                bucketR[bucket] += px.Red * weight;
                bucketG[bucket] += px.Green * weight;
                bucketB[bucket] += px.Blue * weight;
            }
        }

        if (totalPixels == 0)
        {
            return null;
        }

        int bestBucket = -1;
        int bestCount = 0;
        for (int i = 0; i < bucketCounts.Length; i++)
        {
            if (bucketCounts[i] > bestCount)
            {
                bestCount = bucketCounts[i];
                bestBucket = i;
            }
        }

        SKColor accentSource;
        if (bestBucket >= 0 && bestCount > 0)
        {
            // Average weighted RGB in winning hue bucket.
            float sumR = bucketR[bestBucket];
            float sumG = bucketG[bestBucket];
            float sumB = bucketB[bestBucket];
            float maxChannel = MathF.Max(1f, MathF.Max(sumR, MathF.Max(sumG, sumB)));
            accentSource = new SKColor(
                (byte)Math.Clamp((int)MathF.Round((sumR / maxChannel) * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round((sumG / maxChannel) * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round((sumB / maxChannel) * 255f), 0, 255));
        }
        else
        {
            accentSource = new SKColor(
                (byte)Math.Clamp((int)(totalR / totalPixels), 0, 255),
                (byte)Math.Clamp((int)(totalG / totalPixels), 0, 255),
                (byte)Math.Clamp((int)(totalB / totalPixels), 0, 255));
        }

        // Clamp HSL saturation/lightness so accent stays legible on dark and frosted bars.
        accentSource.ToHsl(out float ah, out float aS, out float aL);
        SKColor accent = SKColor.FromHsl(ah, Math.Clamp(aS, 55f, 88f), Math.Clamp(aL, 58f, 74f));

        // Produce a subtle dark-tinted surface base derived from the image's average hue.
        SKColor avg = new(
            (byte)Math.Clamp((int)(totalR / totalPixels), 0, 255),
            (byte)Math.Clamp((int)(totalG / totalPixels), 0, 255),
            (byte)Math.Clamp((int)(totalB / totalPixels), 0, 255));
        avg.ToHsl(out float th, out float ts, out _);
        SKColor surfaceTint = SKColor.FromHsl(th, Math.Clamp(ts * 0.45f, 8f, 28f), 11f);

        string accentHex = string.Create(CultureInfo.InvariantCulture, $"#{accent.Red:X2}{accent.Green:X2}{accent.Blue:X2}");
        string tintHex = string.Create(CultureInfo.InvariantCulture, $"#{surfaceTint.Red:X2}{surfaceTint.Green:X2}{surfaceTint.Blue:X2}");
        return (accentHex, tintHex);
    }
}
