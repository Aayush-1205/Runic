using Runic.Core.Models;
using SkiaSharp;

namespace Runic.Rendering.Painting;

/// <summary>
/// Builds multi-stop linear SKShader gradients from GradientSpec with safe offset clamping.
/// </summary>
public static class GradientPainter
{
    public static SKShader? CreateLinearShader(SKRect bounds, GradientSpec? spec, float opacity, SKColor fallback)
    {
        if (spec is null || !spec.Enabled || spec.Stops is null || spec.Stops.Count < 2 || bounds.IsEmpty)
        {
            return null;
        }

        float rad = spec.AngleDegrees * (MathF.PI / 180f);
        float dx = MathF.Cos(rad);
        float dy = MathF.Sin(rad);
        float halfW = bounds.Width * 0.5f;
        float halfH = bounds.Height * 0.5f;
        float extent = MathF.Abs(dx * halfW) + MathF.Abs(dy * halfH);
        if (extent <= 0.001f)
        {
            return null;
        }

        SKPoint start = new(bounds.MidX - (dx * extent), bounds.MidY - (dy * extent));
        SKPoint end = new(bounds.MidX + (dx * extent), bounds.MidY + (dy * extent));

        byte alpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacity, 0f, 1f) * 255f), 0, 255);
        int count = Math.Min(spec.Stops.Count, 8);
        SKColor[] colors = new SKColor[count];
        float[] positions = new float[count];

        for (int i = 0; i < count; i++)
        {
            GradientStop s = spec.Stops[i];
            positions[i] = Math.Clamp(s.Offset, 0f, 1f);
            colors[i] = ThemePainter.ParseColor(s.ColorHex, fallback).WithAlpha(alpha);
        }

        return SKShader.CreateLinearGradient(start, end, colors, positions, SKShaderTileMode.Clamp);
    }
}
