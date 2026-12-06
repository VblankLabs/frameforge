using System.Collections.Concurrent;
using FrameForge.Core.Models;
using SkiaSharp;

namespace FrameForge.Rendering.Annotations;

public enum HandleKind
{
    None,
    Body,
    ResizeNW,
    ResizeN,
    ResizeNE,
    ResizeE,
    ResizeSE,
    ResizeS,
    ResizeSW,
    ResizeW,
    Rotate,
    ArrowStart,
    ArrowEnd
}

public sealed record RenderOverlayOptions(
    IReadOnlySet<string>? SelectedIds = null,
    AnnotationItem? DraftAnnotation = null,
    Rect2D? MarqueeVideoRect = null,
    double DisplayScale = 1.0,
    bool ShowSelectionChrome = true);

/// <summary>
/// Single unified SkiaSharp vector renderer used identically for:
/// 1) Live viewport overlays (A/B viewers and PiP)
/// 2) Feedback note composite snapshots
/// 3) Hardware-accelerated FFmpeg video export overlays
/// </summary>
public static class AnnotationSceneRenderer
{
    private static readonly ConcurrentDictionary<string, SKTypeface> TypefaceCache = new(StringComparer.OrdinalIgnoreCase);

    private static SKTypeface GetCachedTypeface(string? familyName, SKFontStyleWeight weight)
    {
        var key = $"{familyName ?? "Inter"}:{(int)weight}";
        return TypefaceCache.GetOrAdd(key, _ =>
            SKTypeface.FromFamilyName(familyName ?? "Inter", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
            ?? SKTypeface.Default);
    }

    public static SKColor ParseColor(string? hex, double opacity = 1.0)
    {
        if (!SKColor.TryParse(hex ?? "#F97316", out var color))
            color = new SKColor(249, 115, 22);
        var alpha = (byte)Math.Clamp(Math.Round(color.Alpha * Math.Clamp(opacity, 0.0, 1.0)), 0, 255);
        return color.WithAlpha(alpha);
    }

    public static void Render(
        SKCanvas canvas,
        IReadOnlyList<AnnotationItem> annotations,
        IReadOnlyList<FeedbackNote> notes,
        double currentTime,
        double videoDuration,
        int naturalWidth,
        int naturalHeight,
        RenderOverlayOptions? options = null)
    {
        options ??= new RenderOverlayOptions();

        var visible = annotations
            .Where(a => a.IsVisibleAt(currentTime))
            .OrderBy(a => a.ZIndex)
            .ToList();

        foreach (var item in visible)
        {
            var isSelected = options.ShowSelectionChrome && (options.SelectedIds?.Contains(item.Id) ?? false);
            DrawAnnotation(canvas, item, isSelected, options.DisplayScale, useGpuBlurShadow: !options.ShowSelectionChrome);
        }

        if (options.DraftAnnotation is not null)
        {
            DrawAnnotation(canvas, options.DraftAnnotation, isSelected: false, options.DisplayScale, useGpuBlurShadow: false);
        }

        // Draw active feedback note captions at top of frame
        var activeCaptions = notes
            .Where(n => n.IsVisibleAt(currentTime, videoDuration))
            .Select(n => n.Comment.Trim())
            .ToList();
        if (activeCaptions.Count > 0)
        {
            DrawCaptions(canvas, activeCaptions, naturalWidth, naturalHeight);
        }

        // Draw selection chrome on top of all annotations
        if (options.ShowSelectionChrome && options.SelectedIds is { Count: > 0 })
        {
            foreach (var item in visible.Where(a => options.SelectedIds.Contains(a.Id)))
            {
                DrawSelectionHandles(canvas, item, options.DisplayScale);
            }
        }

        // Draw marquee rectangle
        if (options.MarqueeVideoRect is { } marquee)
        {
            var invScale = (float)(1.0 / Math.Max(0.1, options.DisplayScale));
            using var fill = new SKPaint
            {
                Color = new SKColor(56, 189, 248, 45),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            using var stroke = new SKPaint
            {
                Color = new SKColor(125, 211, 252, 230),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f * invScale,
                IsAntialias = true
            };
            var rect = new SKRect((float)marquee.X, (float)marquee.Y, (float)marquee.Right, (float)marquee.Bottom);
            canvas.DrawRect(rect, fill);
            canvas.DrawRect(rect, stroke);
        }
    }

    public static SKBitmap RenderToBitmap(
        IReadOnlyList<AnnotationItem> annotations,
        IReadOnlyList<FeedbackNote> notes,
        double time,
        double videoDuration,
        int width,
        int height)
    {
        var info = new SKImageInfo(Math.Max(1, width), Math.Max(1, height), SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        Render(canvas, annotations, notes, time, videoDuration, width, height,
            new RenderOverlayOptions(ShowSelectionChrome: false));
        canvas.Flush();
        return bitmap;
    }

    public static byte[] RenderToPngBytes(
        IReadOnlyList<AnnotationItem> annotations,
        IReadOnlyList<FeedbackNote> notes,
        double time,
        double videoDuration,
        int width,
        int height)
    {
        using var bitmap = RenderToBitmap(annotations, notes, time, videoDuration, width, height);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void DrawAnnotation(SKCanvas canvas, AnnotationItem item, bool isSelected, double displayScale, bool useGpuBlurShadow)
    {
        canvas.Save();
        var cx = (float)(item.X + item.Width * 0.5);
        var cy = (float)(item.Y + item.Height * 0.5);
        if (Math.Abs(item.RotationDeg) > 0.001)
        {
            canvas.RotateDegrees((float)item.RotationDeg, cx, cy);
        }

        var strokeColor = ParseColor(item.Style.StrokeColor, item.Style.Opacity);
        var strokeWidth = (float)Math.Max(1.0, item.Style.StrokeWidth);

        using var shadowFilter = useGpuBlurShadow
            ? SKImageFilter.CreateDropShadow(0, 2, 4, 4, new SKColor(0, 0, 0, 140))
            : null;
        using var strokePaint = new SKPaint
        {
            Color = strokeColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
            ImageFilter = shadowFilter
        };

        switch (item.Type)
        {
            case AnnotationType.Marker:
                if (!string.IsNullOrWhiteSpace(item.Style.FillColor))
                {
                    using var fillPaint = new SKPaint
                    {
                        Color = ParseColor(item.Style.FillColor, item.Style.Opacity * 0.35),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    };
                    canvas.DrawRect((float)item.X, (float)item.Y, (float)item.Width, (float)item.Height, fillPaint);
                }
                canvas.DrawRect((float)item.X, (float)item.Y, (float)item.Width, (float)item.Height, strokePaint);
                break;

            case AnnotationType.Ellipse:
                var rx = (float)(item.Width * 0.5);
                var ry = (float)(item.Height * 0.5);
                canvas.DrawOval(cx, cy, Math.Max(1, rx), Math.Max(1, ry), strokePaint);
                break;

            case AnnotationType.Check:
                using (var path = new SKPath())
                {
                    var w = (float)item.Width;
                    var h = (float)item.Height;
                    path.MoveTo((float)item.X + w * 0.14f, (float)item.Y + h * 0.55f);
                    path.LineTo((float)item.X + w * 0.40f, (float)item.Y + h * 0.82f);
                    path.LineTo((float)item.X + w * 0.88f, (float)item.Y + h * 0.20f);
                    canvas.DrawPath(path, strokePaint);
                }
                break;

            case AnnotationType.Cross:
                {
                    var w = (float)item.Width;
                    var h = (float)item.Height;
                    var x0 = (float)item.X;
                    var y0 = (float)item.Y;
                    canvas.DrawLine(x0 + w * 0.18f, y0 + h * 0.18f, x0 + w * 0.82f, y0 + h * 0.82f, strokePaint);
                    canvas.DrawLine(x0 + w * 0.82f, y0 + h * 0.18f, x0 + w * 0.18f, y0 + h * 0.82f, strokePaint);
                }
                break;

            case AnnotationType.Arrow:
                DrawArrow(canvas, item, strokePaint, strokeColor, strokeWidth);
                break;

            case AnnotationType.Pencil:
                DrawPencilStrokes(canvas, item, strokePaint);
                break;

            case AnnotationType.Text:
                DrawText(canvas, item);
                break;
        }

        if (isSelected && item.Type == AnnotationType.Pencil)
        {
            var inv = (float)(1.0 / Math.Max(0.1, displayScale));
            using var glow = new SKPaint
            {
                Color = new SKColor(56, 189, 248, 180),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f * inv,
                PathEffect = SKPathEffect.CreateDash([6f * inv, 4f * inv], 0),
                IsAntialias = true
            };
            canvas.DrawRect((float)item.X - 6 * inv, (float)item.Y - 6 * inv, (float)item.Width + 12 * inv, (float)item.Height + 12 * inv, glow);
        }

        canvas.Restore();
    }

    private static void DrawArrow(SKCanvas canvas, AnnotationItem item, SKPaint strokePaint, SKColor color, float strokeWidth)
    {
        var (p1, p2) = GetArrowEndpoints(item);
        var x1 = (float)p1.X;
        var y1 = (float)p1.Y;
        var x2 = (float)p2.X;
        var y2 = (float)p2.Y;

        var dx = x2 - x1;
        var dy = y2 - y1;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 1f) return;

        var headLen = MathF.Min(length * 0.45f, MathF.Max(18f, strokeWidth * 3.2f));
        var headWidth = headLen * 0.72f;
        var ux = dx / length;
        var uy = dy / length;

        var shaftEndX = x2 - ux * (headLen * 0.65f);
        var shaftEndY = y2 - uy * (headLen * 0.65f);
        canvas.DrawLine(x1, y1, shaftEndX, shaftEndY, strokePaint);

        var leftX = x2 - ux * headLen - uy * (headWidth * 0.5f);
        var leftY = y2 - uy * headLen + ux * (headWidth * 0.5f);
        var rightX = x2 - ux * headLen + uy * (headWidth * 0.5f);
        var rightY = y2 - uy * headLen - ux * (headWidth * 0.5f);

        using var headPath = new SKPath();
        headPath.MoveTo(x2, y2);
        headPath.LineTo(leftX, leftY);
        headPath.LineTo(rightX, rightY);
        headPath.Close();

        using var headPaint = new SKPaint
        {
            Color = color,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
            ImageFilter = strokePaint.ImageFilter
        };
        canvas.DrawPath(headPath, headPaint);
    }

    public static (Point2D Start, Point2D End) GetArrowEndpoints(AnnotationItem item)
    {
        if (item.Points.Count >= 2)
        {
            return (
                new Point2D(item.X + item.Points[0].X, item.Y + item.Points[0].Y),
                new Point2D(item.X + item.Points[1].X, item.Y + item.Points[1].Y));
        }
        return (new Point2D(item.X, item.Y + item.Height), new Point2D(item.X + item.Width, item.Y));
    }

    private static void DrawPencilStrokes(SKCanvas canvas, AnnotationItem item, SKPaint paint)
    {
        var strokes = item.Strokes.Count > 0
            ? item.Strokes
            : (item.Points.Count > 1 ? [item.Points] : Array.Empty<IReadOnlyList<Point2D>>());

        foreach (var stroke in strokes)
        {
            if (stroke.Count < 2) continue;
            using var path = new SKPath();
            path.MoveTo((float)(item.X + stroke[0].X), (float)(item.Y + stroke[0].Y));

            for (var i = 1; i < stroke.Count - 1; i++)
            {
                var currX = (float)(item.X + stroke[i].X);
                var currY = (float)(item.Y + stroke[i].Y);
                var nextX = (float)(item.X + stroke[i + 1].X);
                var nextY = (float)(item.Y + stroke[i + 1].Y);
                path.QuadTo(currX, currY, (currX + nextX) * 0.5f, (currY + nextY) * 0.5f);
            }

            var last = stroke[^1];
            path.LineTo((float)(item.X + last.X), (float)(item.Y + last.Y));
            canvas.DrawPath(path, paint);
        }
    }

    private static void DrawText(SKCanvas canvas, AnnotationItem item)
    {
        var text = item.Text ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;

        var fontSize = (float)Math.Max(8.0, item.Style.FontSize);
        var color = ParseColor(item.Style.FillColor ?? item.Style.StrokeColor, item.Style.Opacity);

        var typeface = GetCachedTypeface(item.Style.FontFamily, SKFontStyleWeight.SemiBold);
        using var font = new SKFont(typeface, fontSize);
        using var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 175), IsAntialias = true };
        using var paint = new SKPaint { Color = color, IsAntialias = true };

        var lines = text.Split('\n');
        var lineHeight = fontSize * 1.25f;
        var y = (float)item.Y + fontSize;
        foreach (var line in lines)
        {
            canvas.DrawText(line, (float)item.X + 2f, y + 2f, font, shadowPaint);
            canvas.DrawText(line, (float)item.X, y, font, paint);
            y += lineHeight;
        }
    }

    public static (double Width, double Height) MeasureTextBounds(string text, double fontSize, string fontFamily)
    {
        var safeSize = (float)Math.Max(8.0, fontSize);
        var typeface = GetCachedTypeface(fontFamily, SKFontStyleWeight.SemiBold);
        using var font = new SKFont(typeface, safeSize);
        using var measurePaint = new SKPaint(font);

        var lines = (string.IsNullOrEmpty(text) ? "Texto" : text).Split('\n');
        var maxWidth = 40f;
        foreach (var line in lines)
        {
            var w = measurePaint.MeasureText(line);
            if (w > maxWidth) maxWidth = w;
        }
        return (maxWidth + 12, Math.Max(safeSize * 1.3, lines.Length * safeSize * 1.25));
    }

    private static void DrawCaptions(SKCanvas canvas, IReadOnlyList<string> comments, int naturalWidth, int naturalHeight)
    {
        var fontSize = Math.Max(16f, naturalHeight * 0.028f);
        var padX = naturalWidth * 0.015f;
        var padY = naturalHeight * 0.01f;
        var maxBoxWidth = naturalWidth * 0.90f;
        var x = naturalWidth * 0.05f;
        var y = naturalHeight * 0.04f;

        var typeface = GetCachedTypeface("Inter", SKFontStyleWeight.Medium);
        using var font = new SKFont(typeface, fontSize);
        using var bgPaint = new SKPaint { Color = new SKColor(15, 23, 42, 205), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var borderPaint = new SKPaint { Color = new SKColor(56, 189, 248, 120), Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
        using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

        foreach (var comment in comments)
        {
            var wrapped = WrapText(comment, font, maxBoxWidth - padX * 2);
            var lineH = fontSize * 1.3f;
            var boxH = wrapped.Count * lineH + padY * 2;
            var rect = new SKRoundRect(new SKRect(x, y, x + maxBoxWidth, y + boxH), 10f, 10f);
            canvas.DrawRoundRect(rect, bgPaint);
            canvas.DrawRoundRect(rect, borderPaint);

            var ty = y + padY + fontSize;
            foreach (var line in wrapped)
            {
                canvas.DrawText(line, x + padX, ty, font, textPaint);
                ty += lineH;
            }
            y += boxH + naturalHeight * 0.012f;
        }
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        using var measurePaint = new SKPaint(font);
        var result = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) { result.Add(string.Empty); continue; }
            var current = words[0];
            for (var i = 1; i < words.Length; i++)
            {
                var candidate = $"{current} {words[i]}";
                if (measurePaint.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                }
                else
                {
                    result.Add(current);
                    current = words[i];
                }
            }
            result.Add(current);
        }
        return result;
    }

    private static void DrawSelectionHandles(SKCanvas canvas, AnnotationItem item, double displayScale)
    {
        var inv = (float)(1.0 / Math.Max(0.1, displayScale));
        var handleRadius = 5.5f * inv;

        using var boxPaint = new SKPaint
        {
            Color = new SKColor(56, 189, 248, 220),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f * inv,
            IsAntialias = true
        };
        using var handleFill = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var handleStroke = new SKPaint { Color = new SKColor(14, 165, 233), Style = SKPaintStyle.Stroke, StrokeWidth = 2f * inv, IsAntialias = true };

        canvas.Save();
        var cx = (float)(item.X + item.Width * 0.5);
        var cy = (float)(item.Y + item.Height * 0.5);
        if (Math.Abs(item.RotationDeg) > 0.001)
            canvas.RotateDegrees((float)item.RotationDeg, cx, cy);

        if (item.Type == AnnotationType.Arrow)
        {
            var (p1, p2) = GetArrowEndpoints(item);
            canvas.DrawCircle((float)p1.X, (float)p1.Y, handleRadius * 1.15f, handleFill);
            canvas.DrawCircle((float)p1.X, (float)p1.Y, handleRadius * 1.15f, handleStroke);
            canvas.DrawCircle((float)p2.X, (float)p2.Y, handleRadius * 1.15f, handleFill);
            canvas.DrawCircle((float)p2.X, (float)p2.Y, handleRadius * 1.15f, handleStroke);
            canvas.Restore();
            return;
        }

        var rect = new SKRect((float)item.X, (float)item.Y, (float)(item.X + item.Width), (float)(item.Y + item.Height));
        canvas.DrawRect(rect, boxPaint);

        // Rotation stem + knob
        var rotY = rect.Top - 24f * inv;
        canvas.DrawLine(cx, rect.Top, cx, rotY, boxPaint);
        canvas.DrawCircle(cx, rotY, handleRadius, handleFill);
        canvas.DrawCircle(cx, rotY, handleRadius, handleStroke);

        // 8 resize handles
        Span<SKPoint> pts =
        [
            new(rect.Left, rect.Top),
            new(cx, rect.Top),
            new(rect.Right, rect.Top),
            new(rect.Right, cy),
            new(rect.Right, rect.Bottom),
            new(cx, rect.Bottom),
            new(rect.Left, rect.Bottom),
            new(rect.Left, cy)
        ];

        foreach (var pt in pts)
        {
            var r = new SKRect(pt.X - handleRadius, pt.Y - handleRadius, pt.X + handleRadius, pt.Y + handleRadius);
            canvas.DrawRect(r, handleFill);
            canvas.DrawRect(r, handleStroke);
        }

        canvas.Restore();
    }
}
