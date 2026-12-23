using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.Shared;

/// <summary>
/// Pure <c>net10.0</c> vector icon primitives drawn exclusively via <see cref="IRenderContext"/>.
/// Eliminates missing or inconsistent Unicode glyphs across Windows font configurations.
/// </summary>
public static class ModuleVectorIcons
{
    public static void DrawSearch(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.25f, sizePx * 0.135f);
        float r = sizePx * 0.30f;
        float lensCx = cx - (sizePx * 0.10f);
        float lensCy = cy - (sizePx * 0.10f);
        RectF ring = new(lensCx - r, lensCy - r, r * 2f, r * 2f);
        context.DrawRoundedRectStroke(ring, r, stroke, colorHex, opacity);

        float handleStart = r * 0.72f;
        float handleEnd = sizePx * 0.44f;
        context.DrawLine(
            lensCx + handleStart,
            lensCy + handleStart,
            lensCx + handleEnd,
            lensCy + handleEnd,
            stroke,
            colorHex,
            opacity);
    }

    public static void DrawChevronLeft(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.3f, sizePx * 0.15f);
        float dx = sizePx * 0.22f;
        float dy = sizePx * 0.38f;
        context.DrawLine(cx + dx, cy - dy, cx - dx, cy, stroke, colorHex, opacity);
        context.DrawLine(cx - dx, cy, cx + dx, cy + dy, stroke, colorHex, opacity);
    }

    public static void DrawChevronRight(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.3f, sizePx * 0.15f);
        float dx = sizePx * 0.22f;
        float dy = sizePx * 0.38f;
        context.DrawLine(cx - dx, cy - dy, cx + dx, cy, stroke, colorHex, opacity);
        context.DrawLine(cx + dx, cy, cx - dx, cy + dy, stroke, colorHex, opacity);
    }

    public static void DrawChevronUp(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.90f)
    {
        float stroke = Math.Max(1.25f, sizePx * 0.15f);
        float dx = sizePx * 0.36f;
        float dy = sizePx * 0.20f;
        context.DrawLine(cx - dx, cy + dy, cx, cy - dy, stroke, colorHex, opacity);
        context.DrawLine(cx, cy - dy, cx + dx, cy + dy, stroke, colorHex, opacity);
    }

    public static void DrawChevronDown(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.90f)
    {
        float stroke = Math.Max(1.25f, sizePx * 0.15f);
        float dx = sizePx * 0.36f;
        float dy = sizePx * 0.20f;
        context.DrawLine(cx - dx, cy - dy, cx, cy + dy, stroke, colorHex, opacity);
        context.DrawLine(cx, cy + dy, cx + dx, cy - dy, stroke, colorHex, opacity);
    }

    public static void DrawArrowLeft(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.3f, sizePx * 0.14f);
        float half = sizePx * 0.38f;
        float head = sizePx * 0.28f;
        context.DrawLine(cx + half, cy, cx - half, cy, stroke, colorHex, opacity);
        context.DrawLine(cx - half + head, cy - head, cx - half, cy, stroke, colorHex, opacity);
        context.DrawLine(cx - half, cy, cx - half + head, cy + head, stroke, colorHex, opacity);
    }

    public static void DrawRefresh(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.95f)
    {
        float stroke = Math.Max(1.25f, sizePx * 0.135f);
        float r = sizePx * 0.36f;
        const int segments = 10;
        // Open 290-degree arc leaving a crisp gap at top-right for the arrowhead.
        float startRad = -0.35f;
        float sweepRad = MathF.PI * 1.62f;
        Span<float> pts = stackalloc float[(segments + 1) * 2];
        for (int i = 0; i <= segments; i++)
        {
            float a = startRad + (sweepRad * i / segments);
            pts[i * 2] = cx + (MathF.Cos(a) * r);
            pts[(i * 2) + 1] = cy + (MathF.Sin(a) * r);
        }

        context.DrawPolygon(pts, colorHex, opacity, fill: false, strokeWidthPx: stroke);

        // Arrowhead at the start of the arc pointing clockwise.
        float tipX = cx + (MathF.Cos(startRad) * r);
        float tipY = cy + (MathF.Sin(startRad) * r);
        float head = sizePx * 0.20f;
        context.DrawLine(tipX - (head * 0.95f), tipY - (head * 0.25f), tipX, tipY, stroke, colorHex, opacity);
        context.DrawLine(tipX + (head * 0.05f), tipY - head, tipX, tipY, stroke, colorHex, opacity);
    }

    public static void DrawPin(IRenderContext context, float cx, float cy, float sizePx, string colorHex, bool filled, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.2f, sizePx * 0.13f);
        float r = sizePx * 0.26f;
        float headCy = cy - (sizePx * 0.14f);

        if (filled)
        {
            context.DrawCircle(cx, headCy, r, colorHex, opacity);
        }
        else
        {
            context.DrawRoundedRectStroke(new RectF(cx - r, headCy - r, r * 2f, r * 2f), r, stroke, colorHex, opacity);
        }

        context.DrawLine(cx, headCy + r - (stroke * 0.3f), cx, cy + (sizePx * 0.38f), stroke, colorHex, opacity);
    }

    public static void DrawCopy(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.15f, sizePx * 0.12f);
        float w = sizePx * 0.48f;
        float h = sizePx * 0.54f;
        float rad = Math.Max(1.2f, sizePx * 0.10f);

        // Back sheet (offset top-left)
        float bx = cx - (sizePx * 0.34f);
        float by = cy - (sizePx * 0.36f);
        context.DrawLine(bx, by + h - (sizePx * 0.12f), bx, by + rad, stroke, colorHex, opacity * 0.72f);
        context.DrawLine(bx + rad, by, bx + w - (sizePx * 0.10f), by, stroke, colorHex, opacity * 0.72f);

        // Front sheet
        RectF front = new(cx - (sizePx * 0.14f), cy - (sizePx * 0.18f), w, h);
        context.DrawRoundedRectStroke(front, rad, stroke, colorHex, opacity);
    }

    public static void DrawEdit(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.2f, sizePx * 0.14f);
        float half = sizePx * 0.32f;
        // Diagonal pencil shaft
        context.DrawLine(cx - half + (sizePx * 0.08f), cy + half - (sizePx * 0.08f), cx + half, cy - half, stroke, colorHex, opacity);
        // Nib tip pointing bottom-left
        context.DrawLine(cx - half - (sizePx * 0.04f), cy + half + (sizePx * 0.04f), cx - half + (sizePx * 0.12f), cy + half - (sizePx * 0.10f), stroke * 0.8f, colorHex, opacity);
        // Baseline
        context.DrawLine(cx - half, cy + half + (sizePx * 0.08f), cx + half, cy + half + (sizePx * 0.08f), Math.Max(1f, stroke * 0.72f), colorHex, opacity * 0.75f);
    }

    public static void DrawAudioDevice(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.2f, sizePx * 0.13f);
        float r = sizePx * 0.32f;
        // Headphone arc
        Span<float> arc = stackalloc float[14];
        for (int i = 0; i < 7; i++)
        {
            float a = MathF.PI + (MathF.PI * i / 6f);
            arc[i * 2] = cx + (MathF.Cos(a) * r);
            arc[(i * 2) + 1] = cy + (MathF.Sin(a) * r * 0.92f);
        }

        context.DrawPolygon(arc, colorHex, opacity, fill: false, strokeWidthPx: stroke);
        // Ear cups
        float cupW = Math.Max(2f, sizePx * 0.18f);
        float cupH = Math.Max(3.5f, sizePx * 0.36f);
        context.DrawRoundedRect(new RectF(cx - r - (cupW * 0.35f), cy - (sizePx * 0.02f), cupW, cupH), cupW * 0.4f, colorHex, opacity);
        context.DrawRoundedRect(new RectF(cx + r - (cupW * 0.65f), cy - (sizePx * 0.02f), cupW, cupH), cupW * 0.4f, colorHex, opacity);
    }

    public static void DrawInputDevice(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.15f, sizePx * 0.12f);
        float w = sizePx * 0.48f;
        float h = sizePx * 0.72f;
        RectF mouse = new(cx - (w * 0.5f), cy - (h * 0.5f), w, h);
        context.DrawRoundedRectStroke(mouse, w * 0.48f, stroke, colorHex, opacity);
        context.DrawLine(cx, mouse.Y + (h * 0.22f), cx, mouse.Y + (h * 0.44f), stroke, colorHex, opacity);
    }

    public static void DrawControllerDevice(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.15f, sizePx * 0.12f);
        float w = sizePx * 0.80f;
        float h = sizePx * 0.48f;
        RectF body = new(cx - (w * 0.5f), cy - (h * 0.5f), w, h);
        context.DrawRoundedRectStroke(body, h * 0.42f, stroke, colorHex, opacity);
        // D-pad left
        float dx = cx - (w * 0.22f);
        float arm = sizePx * 0.10f;
        context.DrawLine(dx - arm, cy, dx + arm, cy, stroke, colorHex, opacity);
        context.DrawLine(dx, cy - arm, dx, cy + arm, stroke, colorHex, opacity);
        // Button dots right
        float dotR = Math.Max(1f, sizePx * 0.065f);
        context.DrawCircle(cx + (w * 0.18f), cy - (h * 0.12f), dotR, colorHex, opacity);
        context.DrawCircle(cx + (w * 0.28f), cy + (h * 0.10f), dotR, colorHex, opacity);
    }

    public static void DrawClose(IRenderContext context, float cx, float cy, float sizePx, string colorHex, float opacity = 0.96f)
    {
        float stroke = Math.Max(1.25f, sizePx * 0.15f);
        float half = sizePx * 0.30f;
        context.DrawLine(cx - half, cy - half, cx + half, cy + half, stroke, colorHex, opacity);
        context.DrawLine(cx + half, cy - half, cx - half, cy + half, stroke, colorHex, opacity);
    }
}
