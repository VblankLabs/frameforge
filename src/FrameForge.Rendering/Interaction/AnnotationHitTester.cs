using FrameForge.Core.Models;
using FrameForge.Rendering.Annotations;

namespace FrameForge.Rendering.Interaction;

public sealed record AnnotationHitResult(AnnotationItem Item, HandleKind Handle);

/// <summary>
/// Direct-manipulation geometry engine: accurate rotation-aware hit testing,
/// 8-handle resize, rotation handle, independent arrow endpoint dragging,
/// and marquee intersection.
/// </summary>
public static class AnnotationHitTester
{
    public static AnnotationHitResult? HitTest(
        IReadOnlyList<AnnotationItem> visibleAnnotations,
        IReadOnlySet<string> selectedIds,
        Point2D videoPoint,
        double displayScale)
    {
        var inv = 1.0 / Math.Max(0.1, displayScale);
        var handleTol = 11.0 * inv;

        // 1. Check handles on selected annotations first (topmost Z first)
        foreach (var item in visibleAnnotations.Where(a => selectedIds.Contains(a.Id) && !a.IsLocked).OrderByDescending(a => a.ZIndex))
        {
            var handle = HitTestHandles(item, videoPoint, handleTol, inv);
            if (handle != HandleKind.None)
                return new AnnotationHitResult(item, handle);
        }

        // 2. Check annotation bodies (topmost Z first)
        foreach (var item in visibleAnnotations.Where(a => !a.IsLocked).OrderByDescending(a => a.ZIndex))
        {
            if (HitTestBody(item, videoPoint, 10.0 * inv))
                return new AnnotationHitResult(item, HandleKind.Body);
        }

        return null;
    }

    public static IReadOnlyList<string> FindInMarquee(
        IReadOnlyList<AnnotationItem> visibleAnnotations,
        Rect2D marqueeVideoRect)
    {
        return visibleAnnotations
            .Where(a => !a.IsLocked && a.GetBounds().Intersects(marqueeVideoRect))
            .Select(a => a.Id)
            .ToList();
    }

    public static AnnotationItem ApplyHandleDrag(
        AnnotationItem original,
        HandleKind handle,
        Point2D originVideoPoint,
        Point2D currentVideoPoint)
    {
        var dx = currentVideoPoint.X - originVideoPoint.X;
        var dy = currentVideoPoint.Y - originVideoPoint.Y;

        if (handle == HandleKind.Body)
        {
            return original with { X = original.X + dx, Y = original.Y + dy };
        }

        if (handle == HandleKind.Rotate)
        {
            var cx = original.X + original.Width * 0.5;
            var cy = original.Y + original.Height * 0.5;
            var angle = Math.Atan2(currentVideoPoint.Y - cy, currentVideoPoint.X - cx) * (180.0 / Math.PI) + 90.0;
            return original with { RotationDeg = angle };
        }

        if (original.Type == AnnotationType.Arrow && (handle == HandleKind.ArrowStart || handle == HandleKind.ArrowEnd))
        {
            var (p1, p2) = AnnotationSceneRenderer.GetArrowEndpoints(original);
            var nextP1 = handle == HandleKind.ArrowStart ? currentVideoPoint : p1;
            var nextP2 = handle == HandleKind.ArrowEnd ? currentVideoPoint : p2;
            return BuildArrowFromEndpoints(original, nextP1, nextP2);
        }

        // Transform drag delta into the annotation's local (unrotated) space
        var localCur = InverseRotate(currentVideoPoint, original);
        var localOrig = InverseRotate(originVideoPoint, original);
        var ldx = localCur.X - localOrig.X;
        var ldy = localCur.Y - localOrig.Y;

        var left = original.X;
        var top = original.Y;
        var right = original.X + original.Width;
        var bottom = original.Y + original.Height;

        const double minSize = 12.0;

        switch (handle)
        {
            case HandleKind.ResizeNW:
                left = Math.Min(right - minSize, left + ldx);
                top = Math.Min(bottom - minSize, top + ldy);
                break;
            case HandleKind.ResizeN:
                top = Math.Min(bottom - minSize, top + ldy);
                break;
            case HandleKind.ResizeNE:
                right = Math.Max(left + minSize, right + ldx);
                top = Math.Min(bottom - minSize, top + ldy);
                break;
            case HandleKind.ResizeE:
                right = Math.Max(left + minSize, right + ldx);
                break;
            case HandleKind.ResizeSE:
                right = Math.Max(left + minSize, right + ldx);
                bottom = Math.Max(top + minSize, bottom + ldy);
                break;
            case HandleKind.ResizeS:
                bottom = Math.Max(top + minSize, bottom + ldy);
                break;
            case HandleKind.ResizeSW:
                left = Math.Min(right - minSize, left + ldx);
                bottom = Math.Max(top + minSize, bottom + ldy);
                break;
            case HandleKind.ResizeW:
                left = Math.Min(right - minSize, left + ldx);
                break;
        }

        var newW = Math.Max(minSize, right - left);
        var newH = Math.Max(minSize, bottom - top);
        var sx = original.Width > 0 ? newW / original.Width : 1.0;
        var sy = original.Height > 0 ? newH / original.Height : 1.0;

        var nextStyle = original.Type == AnnotationType.Text
            ? original.Style with { FontSize = Math.Max(8.0, original.Style.FontSize * sy) }
            : original.Style;

        return original with
        {
            X = left,
            Y = top,
            Width = newW,
            Height = newH,
            Points = original.Points.Select(p => new Point2D(p.X * sx, p.Y * sy)).ToList(),
            Strokes = original.Strokes.Select(s => (IReadOnlyList<Point2D>)s.Select(p => new Point2D(p.X * sx, p.Y * sy)).ToList()).ToList(),
            Style = nextStyle
        };
    }

    public static AnnotationItem BuildArrowFromEndpoints(AnnotationItem template, Point2D start, Point2D end)
    {
        var minX = Math.Min(start.X, end.X);
        var minY = Math.Min(start.Y, end.Y);
        var w = Math.Max(4.0, Math.Abs(end.X - start.X));
        var h = Math.Max(4.0, Math.Abs(end.Y - start.Y));
        return template with
        {
            X = minX,
            Y = minY,
            Width = w,
            Height = h,
            RotationDeg = 0,
            Points = [new Point2D(start.X - minX, start.Y - minY), new Point2D(end.X - minX, end.Y - minY)]
        };
    }

    public static AnnotationItem NormalizePencilStrokes(AnnotationItem template, IReadOnlyList<Point2D> rawPoints)
    {
        if (rawPoints.Count == 0) return template;
        var simplified = SimplifyPolyline(rawPoints, 1.5);
        var minX = simplified.Min(p => p.X);
        var minY = simplified.Min(p => p.Y);
        var maxX = simplified.Max(p => p.X);
        var maxY = simplified.Max(p => p.Y);
        var local = simplified.Select(p => new Point2D(p.X - minX, p.Y - minY)).ToList();

        return template with
        {
            X = minX,
            Y = minY,
            Width = Math.Max(8.0, maxX - minX),
            Height = Math.Max(8.0, maxY - minY),
            Points = local,
            Strokes = [local]
        };
    }

    private static HandleKind HitTestHandles(AnnotationItem item, Point2D pt, double tol, double invScale)
    {
        var local = InverseRotate(pt, item);

        if (item.Type == AnnotationType.Arrow)
        {
            var (p1, p2) = AnnotationSceneRenderer.GetArrowEndpoints(item);
            if (Distance(local, p1) <= tol * 1.3) return HandleKind.ArrowStart;
            if (Distance(local, p2) <= tol * 1.3) return HandleKind.ArrowEnd;
            return HandleKind.None;
        }

        var left = item.X;
        var top = item.Y;
        var right = item.X + item.Width;
        var bottom = item.Y + item.Height;
        var cx = (left + right) * 0.5;
        var cy = (top + bottom) * 0.5;

        if (Distance(local, new Point2D(cx, top - 24.0 * invScale)) <= tol * 1.2) return HandleKind.Rotate;
        if (Distance(local, new Point2D(left, top)) <= tol) return HandleKind.ResizeNW;
        if (Distance(local, new Point2D(cx, top)) <= tol) return HandleKind.ResizeN;
        if (Distance(local, new Point2D(right, top)) <= tol) return HandleKind.ResizeNE;
        if (Distance(local, new Point2D(right, cy)) <= tol) return HandleKind.ResizeE;
        if (Distance(local, new Point2D(right, bottom)) <= tol) return HandleKind.ResizeSE;
        if (Distance(local, new Point2D(cx, bottom)) <= tol) return HandleKind.ResizeS;
        if (Distance(local, new Point2D(left, bottom)) <= tol) return HandleKind.ResizeSW;
        if (Distance(local, new Point2D(left, cy)) <= tol) return HandleKind.ResizeW;

        return HandleKind.None;
    }

    private static bool HitTestBody(AnnotationItem item, Point2D pt, double tol)
    {
        var local = InverseRotate(pt, item);
        var strokeTol = Math.Max(tol, item.Style.StrokeWidth * 0.75);

        if (item.Type == AnnotationType.Arrow)
        {
            var (p1, p2) = AnnotationSceneRenderer.GetArrowEndpoints(item);
            return DistanceToSegment(local, p1, p2) <= strokeTol + 6;
        }

        if (item.Type == AnnotationType.Pencil)
        {
            var strokes = item.Strokes.Count > 0 ? item.Strokes : [item.Points];
            foreach (var stroke in strokes)
            {
                for (var i = 0; i < stroke.Count - 1; i++)
                {
                    var a = new Point2D(item.X + stroke[i].X, item.Y + stroke[i].Y);
                    var b = new Point2D(item.X + stroke[i + 1].X, item.Y + stroke[i + 1].Y);
                    if (DistanceToSegment(local, a, b) <= strokeTol + 4) return true;
                }
            }
            return false;
        }

        var pad = item.Type == AnnotationType.Text ? 6.0 : strokeTol * 0.5;
        return local.X >= item.X - pad &&
               local.X <= item.X + item.Width + pad &&
               local.Y >= item.Y - pad &&
               local.Y <= item.Y + item.Height + pad;
    }

    private static Point2D InverseRotate(Point2D pt, AnnotationItem item)
    {
        if (Math.Abs(item.RotationDeg) < 0.001) return pt;
        var cx = item.X + item.Width * 0.5;
        var cy = item.Y + item.Height * 0.5;
        var rad = -item.RotationDeg * (Math.PI / 180.0);
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var dx = pt.X - cx;
        var dy = pt.Y - cy;
        return new Point2D(cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    private static double Distance(Point2D a, Point2D b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToSegment(Point2D p, Point2D a, Point2D b)
    {
        var vx = b.X - a.X;
        var vy = b.Y - a.Y;
        var lenSq = vx * vx + vy * vy;
        if (lenSq < 1e-6) return Distance(p, a);
        var t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq, 0.0, 1.0);
        return Distance(p, new Point2D(a.X + t * vx, a.Y + t * vy));
    }

    private static List<Point2D> SimplifyPolyline(IReadOnlyList<Point2D> points, double epsilon)
    {
        if (points.Count < 3) return [.. points];
        var maxDist = 0.0;
        var index = 0;
        for (var i = 1; i < points.Count - 1; i++)
        {
            var d = DistanceToSegment(points[i], points[0], points[^1]);
            if (d > maxDist) { maxDist = d; index = i; }
        }
        if (maxDist > epsilon)
        {
            var left = SimplifyPolyline(points.Take(index + 1).ToList(), epsilon);
            var right = SimplifyPolyline(points.Skip(index).ToList(), epsilon);
            return [.. left.Take(left.Count - 1), .. right];
        }
        return [points[0], points[^1]];
    }
}
