using SkiaSharp;

namespace Runic.Rendering.Painting;

public enum VectorGlyph
{
    Clock = 0,
    Calendar = 1,
    Volume = 2,
    VolumeMuted = 3,
    Network = 4,
    Battery = 5,
    Microphone = 6,
    Camera = 7,
    Power = 8,
    Pin = 9,
    Search = 10,
    Play = 11,
    Pause = 12,
    SkipPrevious = 13,
    SkipNext = 14,
    ChevronLeft = 15,
    ChevronRight = 16,
    Palette = 17,
    Clipboard = 18,
    Folder = 19,
}

/// <summary>
/// Crisp minimal SkiaSharp SKPath icon kit normalized inside any target SKRect.
/// Avoids font-glyph dependency differences across Windows builds.
/// </summary>
public static class VectorIconKit
{
    public static void DrawGlyph(
        SKCanvas canvas,
        VectorGlyph glyph,
        SKRect bounds,
        SKColor color,
        float strokeWidthPx = 1.5f)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.IsEmpty)
        {
            return;
        }

        float size = Math.Min(bounds.Width, bounds.Height);
        float s = size / 24f;
        float ox = bounds.MidX - (12f * s);
        float oy = bounds.MidY - (12f * s);

        using SKPaint stroke = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, strokeWidthPx),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = color,
        };

        using SKPaint fill = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };

        using SKPath path = new();
        switch (glyph)
        {
            case VectorGlyph.Clock:
                canvas.DrawCircle(P(12, 12), 9f * s, stroke);
                path.MoveTo(P(12, 7));
                path.LineTo(P(12, 12));
                path.LineTo(P(16, 14));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Calendar:
                canvas.DrawRoundRect(R(4, 5, 16, 15), 2f * s, 2f * s, stroke);
                path.MoveTo(P(8, 3));
                path.LineTo(P(8, 7));
                path.MoveTo(P(16, 3));
                path.LineTo(P(16, 7));
                path.MoveTo(P(4, 10));
                path.LineTo(P(20, 10));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Volume:
                path.MoveTo(P(4, 9));
                path.LineTo(P(8, 9));
                path.LineTo(P(13, 5));
                path.LineTo(P(13, 19));
                path.LineTo(P(8, 15));
                path.LineTo(P(4, 15));
                path.Close();
                canvas.DrawPath(path, stroke);
                canvas.DrawArc(R(13, 8, 5, 8), -55f, 110f, false, stroke);
                canvas.DrawArc(R(14, 5, 7, 14), -55f, 110f, false, stroke);
                break;

            case VectorGlyph.VolumeMuted:
                path.MoveTo(P(4, 9));
                path.LineTo(P(8, 9));
                path.LineTo(P(13, 5));
                path.LineTo(P(13, 19));
                path.LineTo(P(8, 15));
                path.LineTo(P(4, 15));
                path.Close();
                path.MoveTo(P(16, 9));
                path.LineTo(P(21, 15));
                path.MoveTo(P(21, 9));
                path.LineTo(P(16, 15));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Network:
                canvas.DrawArc(R(3, 6, 18, 18), -135f, 90f, false, stroke);
                canvas.DrawArc(R(6.5f, 10, 11, 11), -135f, 90f, false, stroke);
                canvas.DrawCircle(P(12, 18), 1.5f * s, fill);
                break;

            case VectorGlyph.Battery:
                canvas.DrawRoundRect(R(3, 7, 16, 10), 2f * s, 2f * s, stroke);
                canvas.DrawRect(R(20, 10, 2, 4), fill);
                canvas.DrawRoundRect(R(5.5f, 9.5f, 9, 5), 1f * s, 1f * s, fill);
                break;

            case VectorGlyph.Microphone:
                canvas.DrawRoundRect(R(9, 4, 6, 10), 3f * s, 3f * s, stroke);
                canvas.DrawArc(R(6, 8, 12, 10), 0f, 180f, false, stroke);
                path.MoveTo(P(12, 18));
                path.LineTo(P(12, 21));
                path.MoveTo(P(9, 21));
                path.LineTo(P(15, 21));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Camera:
                canvas.DrawRoundRect(R(3, 6, 14, 12), 2f * s, 2f * s, stroke);
                path.MoveTo(P(17, 10));
                path.LineTo(P(21, 7));
                path.LineTo(P(21, 17));
                path.LineTo(P(17, 14));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Power:
                canvas.DrawArc(R(5, 5, 14, 14), -55f, 290f, false, stroke);
                path.MoveTo(P(12, 3));
                path.LineTo(P(12, 11));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Pin:
                path.MoveTo(P(9, 4));
                path.LineTo(P(15, 4));
                path.LineTo(P(14, 11));
                path.LineTo(P(17, 14));
                path.LineTo(P(7, 14));
                path.LineTo(P(10, 11));
                path.Close();
                path.MoveTo(P(12, 14));
                path.LineTo(P(12, 21));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Search:
                canvas.DrawCircle(P(11, 11), 6.5f * s, stroke);
                path.MoveTo(P(16, 16));
                path.LineTo(P(20.5f, 20.5f));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Play:
                path.MoveTo(P(7, 5));
                path.LineTo(P(19, 12));
                path.LineTo(P(7, 19));
                path.Close();
                canvas.DrawPath(path, fill);
                break;

            case VectorGlyph.Pause:
                canvas.DrawRoundRect(R(6, 5, 4, 14), 1f * s, 1f * s, fill);
                canvas.DrawRoundRect(R(14, 5, 4, 14), 1f * s, 1f * s, fill);
                break;

            case VectorGlyph.SkipPrevious:
                canvas.DrawRect(R(5, 6, 2.2f, 12), fill);
                path.MoveTo(P(18, 6));
                path.LineTo(P(8.5f, 12));
                path.LineTo(P(18, 18));
                path.Close();
                canvas.DrawPath(path, fill);
                break;

            case VectorGlyph.SkipNext:
                canvas.DrawRect(R(16.8f, 6, 2.2f, 12), fill);
                path.MoveTo(P(6, 6));
                path.LineTo(P(15.5f, 12));
                path.LineTo(P(6, 18));
                path.Close();
                canvas.DrawPath(path, fill);
                break;

            case VectorGlyph.ChevronLeft:
                path.MoveTo(P(15, 6));
                path.LineTo(P(9, 12));
                path.LineTo(P(15, 18));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.ChevronRight:
                path.MoveTo(P(9, 6));
                path.LineTo(P(15, 12));
                path.LineTo(P(9, 18));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Palette:
                canvas.DrawCircle(P(12, 12), 8.5f * s, stroke);
                canvas.DrawCircle(P(9, 9.5f), 1.3f * s, fill);
                canvas.DrawCircle(P(13.5f, 8.5f), 1.3f * s, fill);
                canvas.DrawCircle(P(16, 12.5f), 1.3f * s, fill);
                canvas.DrawCircle(P(10, 15.5f), 1.5f * s, fill);
                break;

            case VectorGlyph.Clipboard:
                canvas.DrawRoundRect(R(5, 5, 14, 16), 2f * s, 2f * s, stroke);
                canvas.DrawRoundRect(R(9, 3, 6, 4), 1.2f * s, 1.2f * s, stroke);
                path.MoveTo(P(8.5f, 12));
                path.LineTo(P(15.5f, 12));
                path.MoveTo(P(8.5f, 16));
                path.LineTo(P(13.5f, 16));
                canvas.DrawPath(path, stroke);
                break;

            case VectorGlyph.Folder:
                path.MoveTo(P(3.5f, 7));
                path.LineTo(P(9.5f, 7));
                path.LineTo(P(11.5f, 9));
                path.LineTo(P(20.5f, 9));
                path.LineTo(P(20.5f, 18));
                path.LineTo(P(3.5f, 18));
                path.Close();
                canvas.DrawPath(path, stroke);
                break;
        }

        SKPoint P(float x, float y) => new(ox + (x * s), oy + (y * s));
        SKRect R(float x, float y, float w, float h) => new(ox + (x * s), oy + (y * s), ox + ((x + w) * s), oy + ((y + h) * s));
    }
}
