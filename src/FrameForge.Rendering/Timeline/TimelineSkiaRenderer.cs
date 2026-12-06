using FrameForge.Core.Models;
using SkiaSharp;

namespace FrameForge.Rendering.Timeline;

public sealed record WaveformData(float[] MinPeaks, float[] MaxPeaks, double Duration);

public sealed record FilmstripFrame(double TimeSeconds, SKBitmap Thumbnail);

public sealed class TimelineRenderState
{
    public required ProjectDocument Document { get; init; }
    public double LeftTime { get; init; }
    public double RightTime { get; init; }
    public ViewerSide ActiveSide { get; init; } = ViewerSide.Left;
    public bool ShowBothTracks { get; init; } = true;
    public double Zoom { get; init; } = 1.0;
    public double ScrollOffsetSeconds { get; init; }
    public IReadOnlySet<string> SelectedAnnotationIds { get; init; } = new HashSet<string>();
    public string? SelectedMarkerId { get; init; }
    public string? SelectedNoteId { get; init; }
    public WaveformData? LeftWaveform { get; init; }
    public WaveformData? RightWaveform { get; init; }
    public IReadOnlyList<FilmstripFrame>? LeftFilmstrip { get; init; }
    public IReadOnlyList<FilmstripFrame>? RightFilmstrip { get; init; }
    public double? SnapGuideTime { get; init; }
    public Rect2D? MarqueeScreenRect { get; init; }
    public TimelineLabels Labels { get; init; } = TimelineLabels.English;
}

public sealed record TimelineSectionGeometry(
    ViewerSide Side,
    float TopY,
    float MediaStripTopY,
    float LanesTopY,
    float BottomY,
    IReadOnlyList<TimelineClip> Clips);

/// <summary>
/// High-performance 60-120fps SkiaSharp NLE timeline renderer + exact hit-tester.
/// Draws ruler, A/B filmstrips, audio waveforms, auto-packed clips, A-B loop ranges,
/// sync anchors, snap guide lines, marquee selection, and playhead needles.
/// </summary>
public sealed class TimelineSkiaRenderer
{
    private readonly Dictionary<ViewerSide, (object? AnnRef, object? MarkerRef, object? NoteRef, int SelHash, string? SelMarker, string? SelNote, TimelineLabels Labels, IReadOnlyList<TimelineClip> Clips)> _clipCache = new();

    public List<TimelineSectionGeometry> LastSections { get; } = [];
    public double LastMaxDuration { get; private set; } = 10.0;
    public double LastPixelsPerSecond { get; private set; } = 60.0;

    private IReadOnlyList<TimelineClip> GetOrBuildClips(TimelineRenderState state, ViewerSide side)
    {
        var selHash = state.SelectedAnnotationIds.Count;
        foreach (var id in state.SelectedAnnotationIds)
            selHash = HashCode.Combine(selHash, id);

        if (_clipCache.TryGetValue(side, out var cached) &&
            ReferenceEquals(cached.AnnRef, state.Document.Annotations) &&
            ReferenceEquals(cached.MarkerRef, state.Document.AudioMarkers) &&
            ReferenceEquals(cached.NoteRef, state.Document.FeedbackNotes) &&
            cached.SelHash == selHash &&
            cached.SelMarker == state.SelectedMarkerId &&
            cached.SelNote == state.SelectedNoteId &&
            ReferenceEquals(cached.Labels, state.Labels))
        {
            return cached.Clips;
        }

        var built = TimelineLayoutEngine.BuildClips(
            state.Document,
            side,
            state.SelectedAnnotationIds,
            state.SelectedMarkerId,
            state.SelectedNoteId,
            state.Labels);

        _clipCache[side] = (state.Document.Annotations, state.Document.AudioMarkers, state.Document.FeedbackNotes, selHash, state.SelectedMarkerId, state.SelectedNoteId, state.Labels, built);
        return built;
    }

    public double TimeToX(double timeSeconds, double scrollOffsetSeconds, double pixelsPerSecond) =>
        TimelineLayoutEngine.TrackHeaderWidth + (timeSeconds - scrollOffsetSeconds) * pixelsPerSecond;

    public double XToTime(double x, double scrollOffsetSeconds, double pixelsPerSecond) =>
        Math.Max(0, scrollOffsetSeconds + (x - TimelineLayoutEngine.TrackHeaderWidth) / Math.Max(1e-6, pixelsPerSecond));

    public void Render(SKCanvas canvas, float width, float height, TimelineRenderState state)
    {
        LastSections.Clear();
        canvas.Clear(new SKColor(15, 19, 26));

        var trackWidth = Math.Max(100f, width - TimelineLayoutEngine.TrackHeaderWidth);
        var maxDuration = Math.Max(1.0, Math.Max(state.Document.Left.Duration, state.Document.Right.Duration));
        var zoom = TimelineLayoutEngine.ClampZoom(state.Zoom);
        var visibleSeconds = maxDuration / zoom;
        var pixelsPerSecond = trackWidth / Math.Max(0.1, visibleSeconds);

        LastMaxDuration = maxDuration;
        LastPixelsPerSecond = pixelsPerSecond;

        DrawRuler(canvas, width, state, maxDuration, pixelsPerSecond);

        var sides = state.ShowBothTracks
            ? new[] { ViewerSide.Left, ViewerSide.Right }
            : [state.ActiveSide];

        var cursorY = TimelineLayoutEngine.RulerHeight + 4f;
        foreach (var side in sides)
        {
            var clips = GetOrBuildClips(state, side);

            var laneCount = clips.Count == 0 ? 1 : clips.Max(c => c.Lane) + 1;
            var mediaTop = cursorY;
            var lanesTop = mediaTop + TimelineLayoutEngine.MediaStripHeight + 4f;
            var lanesH = laneCount * (TimelineLayoutEngine.LaneHeight + TimelineLayoutEngine.LaneGap) + 6f;
            var bottomY = lanesTop + lanesH;

            var section = new TimelineSectionGeometry(side, cursorY, mediaTop, lanesTop, bottomY, clips);
            LastSections.Add(section);

            DrawSection(canvas, width, state, section, pixelsPerSecond);
            cursorY = bottomY + TimelineLayoutEngine.SectionGap;
        }

        // Draw playheads across track area
        canvas.Save();
        canvas.ClipRect(new SKRect(TimelineLayoutEngine.TrackHeaderWidth, 0, width, height));

        if (state.SnapGuideTime.HasValue)
        {
            var sx = (float)TimeToX(state.SnapGuideTime.Value, state.ScrollOffsetSeconds, pixelsPerSecond);
            using var snapPaint = new SKPaint
            {
                Color = new SKColor(250, 204, 21, 210),
                StrokeWidth = 1.5f,
                PathEffect = SKPathEffect.CreateDash([4, 3], 0)
            };
            canvas.DrawLine(sx, TimelineLayoutEngine.RulerHeight, sx, height, snapPaint);
        }

        foreach (var section in LastSections)
        {
            var t = section.Side == ViewerSide.Left ? state.LeftTime : state.RightTime;
            var px = (float)TimeToX(t, state.ScrollOffsetSeconds, pixelsPerSecond);
            var isPrimary = section.Side == state.ActiveSide;
            var needleColor = section.Side == ViewerSide.Left
                ? new SKColor(56, 189, 248)
                : new SKColor(168, 85, 247);

            using var linePaint = new SKPaint
            {
                Color = isPrimary ? needleColor : needleColor.WithAlpha(180),
                StrokeWidth = isPrimary ? 2f : 1.5f
            };
            canvas.DrawLine(px, section.TopY, px, section.BottomY, linePaint);

            if (isPrimary)
            {
                canvas.DrawLine(px, 0, px, TimelineLayoutEngine.RulerHeight, linePaint);
                using var head = new SKPath();
                head.MoveTo(px - 6, 0);
                head.LineTo(px + 6, 0);
                head.LineTo(px, 10);
                head.Close();
                using var headPaint = new SKPaint { Color = needleColor, Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawPath(head, headPaint);
            }
        }

        // Marquee rectangle
        if (state.MarqueeScreenRect is { } m)
        {
            using var fill = new SKPaint { Color = new SKColor(56, 189, 248, 45), Style = SKPaintStyle.Fill };
            using var stroke = new SKPaint { Color = new SKColor(125, 211, 252, 220), Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f };
            var r = new SKRect((float)m.X, (float)m.Y, (float)m.Right, (float)m.Bottom);
            canvas.DrawRect(r, fill);
            canvas.DrawRect(r, stroke);
        }

        canvas.Restore();
    }

    public TimelineHitResult HitTest(double x, double y, TimelineRenderState state)
    {
        var time = XToTime(x, state.ScrollOffsetSeconds, LastPixelsPerSecond);
        if (x < TimelineLayoutEngine.TrackHeaderWidth)
            return new TimelineHitResult(TimelineHitKind.None, null, null, time);

        if (y <= TimelineLayoutEngine.RulerHeight)
            return new TimelineHitResult(TimelineHitKind.Ruler, state.ActiveSide, null, time);

        foreach (var section in LastSections)
        {
            if (y < section.TopY || y > section.BottomY) continue;

            // Clicking on media strip seeks directly!
            if (y < section.LanesTopY)
                return new TimelineHitResult(TimelineHitKind.Ruler, section.Side, null, time);

            foreach (var clip in section.Clips)
            {
                var clipTop = section.LanesTopY + clip.Lane * (TimelineLayoutEngine.LaneHeight + TimelineLayoutEngine.LaneGap);
                var clipBottom = clipTop + TimelineLayoutEngine.LaneHeight;
                if (y < clipTop || y > clipBottom) continue;

                var startX = TimeToX(clip.StartTime, state.ScrollOffsetSeconds, LastPixelsPerSecond);
                var endX = clip.IsPointEvent
                    ? startX + 14
                    : Math.Max(startX + 10, TimeToX(clip.EndTime, state.ScrollOffsetSeconds, LastPixelsPerSecond));

                if (x >= startX - 5 && x <= endX + 5)
                {
                    if (!clip.IsPointEvent && clip.Kind != TimelineClipKind.AudioMarker)
                    {
                        if (Math.Abs(x - startX) <= 6)
                            return new TimelineHitResult(TimelineHitKind.ClipStartEdge, section.Side, clip, time);
                        if (Math.Abs(x - endX) <= 6)
                            return new TimelineHitResult(TimelineHitKind.ClipEndEdge, section.Side, clip, time);
                    }
                    return new TimelineHitResult(TimelineHitKind.ClipBody, section.Side, clip, time);
                }
            }

            return new TimelineHitResult(TimelineHitKind.TrackBackground, section.Side, null, time);
        }

        return new TimelineHitResult(TimelineHitKind.TrackBackground, state.ActiveSide, null, time);
    }

    public IReadOnlyList<string> FindAnnotationsInMarquee(Rect2D marqueeScreenRect, TimelineRenderState state)
    {
        var ids = new List<string>();
        foreach (var section in LastSections)
        {
            foreach (var clip in section.Clips.Where(c => c.Kind == TimelineClipKind.Annotation))
            {
                var top = section.LanesTopY + clip.Lane * (TimelineLayoutEngine.LaneHeight + TimelineLayoutEngine.LaneGap);
                var left = TimeToX(clip.StartTime, state.ScrollOffsetSeconds, LastPixelsPerSecond);
                var right = Math.Max(left + 12, TimeToX(clip.EndTime, state.ScrollOffsetSeconds, LastPixelsPerSecond));
                var rect = new Rect2D(left, top, right - left, TimelineLayoutEngine.LaneHeight);
                if (rect.Intersects(marqueeScreenRect))
                {
                    ids.Add(clip.Id);
                }
            }
        }
        return ids;
    }

    private void DrawRuler(SKCanvas canvas, float width, TimelineRenderState state, double maxDuration, double pps)
    {
        using var bg = new SKPaint { Color = new SKColor(22, 27, 36) };
        canvas.DrawRect(0, 0, width, TimelineLayoutEngine.RulerHeight, bg);

        using var border = new SKPaint { Color = new SKColor(45, 55, 72), StrokeWidth = 1f };
        canvas.DrawLine(0, TimelineLayoutEngine.RulerHeight, width, TimelineLayoutEngine.RulerHeight, border);

        using var headerText = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 11f);
        canvas.DrawText(state.Labels.Header, 12, 18, font, headerText);

        canvas.Save();
        canvas.ClipRect(new SKRect(TimelineLayoutEngine.TrackHeaderWidth, 0, width, TimelineLayoutEngine.RulerHeight));

        var step = ChooseTickStep(pps);
        var firstTick = Math.Floor(state.ScrollOffsetSeconds / step) * step;
        var endVisible = XToTime(width, state.ScrollOffsetSeconds, pps) + step;

        using var tickPaint = new SKPaint { Color = new SKColor(71, 85, 105), StrokeWidth = 1f };
        using var labelPaint = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };

        for (var t = Math.Max(0, firstTick); t <= Math.Min(maxDuration + step, endVisible); t += step)
        {
            var x = (float)TimeToX(t, state.ScrollOffsetSeconds, pps);
            canvas.DrawLine(x, TimelineLayoutEngine.RulerHeight - 10, x, TimelineLayoutEngine.RulerHeight, tickPaint);
            var label = step < 1.0 ? $"{t:F2}s" : FormatTimecode(t);
            canvas.DrawText(label, x + 4, 14, font, labelPaint);
        }

        // Sync anchor markers on ruler
        if (state.Document.Sync.AnchorLeft.HasValue)
            DrawAnchorDiamond(canvas, (float)TimeToX(state.Document.Sync.AnchorLeft.Value, state.ScrollOffsetSeconds, pps), new SKColor(56, 189, 248));
        if (state.Document.Sync.AnchorRight.HasValue)
            DrawAnchorDiamond(canvas, (float)TimeToX(state.Document.Sync.AnchorRight.Value, state.ScrollOffsetSeconds, pps), new SKColor(168, 85, 247));

        canvas.Restore();
    }

    private void DrawSection(SKCanvas canvas, float width, TimelineRenderState state, TimelineSectionGeometry section, double pps)
    {
        var slot = state.Document.GetSlot(section.Side);
        var accent = section.Side == ViewerSide.Left ? new SKColor(56, 189, 248) : new SKColor(168, 85, 247);
        var isActive = section.Side == state.ActiveSide;

        // Track header column
        using var hdrBg = new SKPaint { Color = isActive ? new SKColor(26, 33, 46) : new SKColor(20, 24, 33) };
        canvas.DrawRect(0, section.TopY, TimelineLayoutEngine.TrackHeaderWidth, section.BottomY - section.TopY, hdrBg);
        using var accentBar = new SKPaint { Color = isActive ? accent : accent.WithAlpha(90) };
        canvas.DrawRect(0, section.TopY, 3, section.BottomY - section.TopY, accentBar);

        using var hdrFont = new SKFont(SKTypeface.Default, 11.5f);
        using var subFont = new SKFont(SKTypeface.Default, 9.5f);
        using var hdrText = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var subText = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
        canvas.DrawText(section.Side == ViewerSide.Left ? state.Labels.ViewerA : state.Labels.ViewerB, 12, section.TopY + 16, hdrFont, hdrText);
        canvas.DrawText($"{slot.FrameRate.Value:F2} fps · {section.Clips.Count}", 12, section.TopY + 30, subFont, subText);

        // Track area background
        canvas.Save();
        canvas.ClipRect(new SKRect(TimelineLayoutEngine.TrackHeaderWidth, section.TopY, width, section.BottomY));

        using var stripBg = new SKPaint { Color = new SKColor(23, 29, 40) };
        var mediaRect = new SKRect(TimelineLayoutEngine.TrackHeaderWidth, section.MediaStripTopY, width, section.MediaStripTopY + TimelineLayoutEngine.MediaStripHeight);
        canvas.DrawRect(mediaRect, stripBg);

        // Filmstrip thumbnails
        var filmstrip = section.Side == ViewerSide.Left ? state.LeftFilmstrip : state.RightFilmstrip;
        if (filmstrip is { Count: > 0 })
        {
            foreach (var frame in filmstrip)
            {
                var fx = (float)TimeToX(frame.TimeSeconds, state.ScrollOffsetSeconds, pps);
                var thumbW = 60f;
                if (fx + thumbW < TimelineLayoutEngine.TrackHeaderWidth || fx > width) continue;
                var dest = new SKRect(fx, section.MediaStripTopY + 1, fx + thumbW, section.MediaStripTopY + TimelineLayoutEngine.MediaStripHeight - 1);
                using var bmpPaint = new SKPaint { Color = new SKColor(255, 255, 255, 160), FilterQuality = SKFilterQuality.Low };
                canvas.DrawBitmap(frame.Thumbnail, dest, bmpPaint);
            }
        }

        // Audio waveform overlay inside media strip
        var waveform = section.Side == ViewerSide.Left ? state.LeftWaveform : state.RightWaveform;
        if (waveform is { MaxPeaks.Length: > 0 } && waveform.Duration > 0)
        {
            DrawWaveform(canvas, waveform, section.MediaStripTopY, TimelineLayoutEngine.MediaStripHeight, state.ScrollOffsetSeconds, pps, width, accent.WithAlpha(165));
        }

        // A-B Loop highlight band
        if (slot.HasValidLoop)
        {
            var lx1 = (float)TimeToX(slot.LoopStart!.Value, state.ScrollOffsetSeconds, pps);
            var lx2 = (float)TimeToX(slot.LoopEnd!.Value, state.ScrollOffsetSeconds, pps);
            using var loopFill = new SKPaint { Color = new SKColor(16, 185, 129, 36) };
            using var loopEdge = new SKPaint { Color = new SKColor(52, 211, 153, 200), StrokeWidth = 1.5f };
            canvas.DrawRect(lx1, section.TopY, Math.Max(2, lx2 - lx1), section.BottomY - section.TopY, loopFill);
            canvas.DrawLine(lx1, section.TopY, lx1, section.BottomY, loopEdge);
            canvas.DrawLine(lx2, section.TopY, lx2, section.BottomY, loopEdge);
        }

        // Draw packed clips
        using var clipFont = new SKFont(SKTypeface.Default, 10.5f);
        foreach (var clip in section.Clips)
        {
            var top = section.LanesTopY + clip.Lane * (TimelineLayoutEngine.LaneHeight + TimelineLayoutEngine.LaneGap);
            var x1 = (float)TimeToX(clip.StartTime, state.ScrollOffsetSeconds, pps);
            var x2 = clip.IsPointEvent
                ? x1 + 4f
                : Math.Max(x1 + 8f, (float)TimeToX(clip.EndTime, state.ScrollOffsetSeconds, pps));

            if (x2 < TimelineLayoutEngine.TrackHeaderWidth - 100 || x1 > width + 100) continue;

            var (bgColor, borderColor, textColor) = clip.Kind switch
            {
                TimelineClipKind.Annotation => (new SKColor(112, 26, 117), new SKColor(232, 121, 249), new SKColor(253, 244, 255)),
                TimelineClipKind.AudioMarker => (new SKColor(120, 53, 15), new SKColor(251, 191, 36), new SKColor(254, 243, 199)),
                _ => (new SKColor(12, 74, 110), new SKColor(56, 189, 248), new SKColor(224, 242, 254))
            };

            if (clip.IsPointEvent)
            {
                var cy = top + TimelineLayoutEngine.LaneHeight * 0.5f;
                using var diamond = new SKPath();
                diamond.MoveTo(x1, cy - 6);
                diamond.LineTo(x1 + 6, cy);
                diamond.LineTo(x1, cy + 6);
                diamond.LineTo(x1 - 6, cy);
                diamond.Close();
                using var dp = new SKPaint { Color = clip.IsSelected ? SKColors.White : borderColor, IsAntialias = true };
                canvas.DrawPath(diamond, dp);
                using var tp = new SKPaint { Color = textColor, IsAntialias = true };
                canvas.DrawText(Truncate(clip.Label, 22), x1 + 10, cy + 4, clipFont, tp);
            }
            else
            {
                var rect = new SKRoundRect(new SKRect(x1, top, x2, top + TimelineLayoutEngine.LaneHeight), 4f, 4f);
                using var fill = new SKPaint { Color = bgColor, IsAntialias = true };
                using var stroke = new SKPaint
                {
                    Color = clip.IsSelected ? SKColors.White : borderColor.WithAlpha(170),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = clip.IsSelected ? 2f : 1f,
                    IsAntialias = true
                };
                canvas.DrawRoundRect(rect, fill);
                canvas.DrawRoundRect(rect, stroke);

                // Subtle trim handles on edges
                if (x2 - x1 > 18 && clip.Kind != TimelineClipKind.AudioMarker)
                {
                    using var grip = new SKPaint { Color = SKColors.White.WithAlpha(clip.IsSelected ? (byte)160 : (byte)60) };
                    canvas.DrawRect(x1 + 1, top + 4, 3, TimelineLayoutEngine.LaneHeight - 8, grip);
                    canvas.DrawRect(x2 - 4, top + 4, 3, TimelineLayoutEngine.LaneHeight - 8, grip);
                }

                if (x2 - x1 > 28)
                {
                    canvas.Save();
                    canvas.ClipRect(new SKRect(x1 + 5, top, x2 - 5, top + TimelineLayoutEngine.LaneHeight));
                    using var tp = new SKPaint { Color = textColor, IsAntialias = true };
                    canvas.DrawText(clip.Label, x1 + 7, top + 16, clipFont, tp);
                    canvas.Restore();
                }
            }
        }

        // Bottom divider
        using var div = new SKPaint { Color = new SKColor(36, 45, 60), StrokeWidth = 1f };
        canvas.DrawLine(TimelineLayoutEngine.TrackHeaderWidth, section.BottomY, width, section.BottomY, div);
        canvas.Restore();
    }

    private void DrawWaveform(
        SKCanvas canvas,
        WaveformData wf,
        float topY,
        float stripH,
        double scrollOffset,
        double pps,
        float width,
        SKColor color)
    {
        var count = wf.MaxPeaks.Length;
        var midY = topY + stripH * 0.5f;
        var halfH = stripH * 0.44f;
        using var paint = new SKPaint { Color = color, StrokeWidth = 1f };

        for (var x = TimelineLayoutEngine.TrackHeaderWidth; x < width; x += 2f)
        {
            var t = XToTime(x, scrollOffset, pps);
            if (t < 0 || t > wf.Duration) continue;
            var idx = Math.Clamp((int)(t / wf.Duration * count), 0, count - 1);
            var min = wf.MinPeaks[idx];
            var max = wf.MaxPeaks[idx];
            canvas.DrawLine(x, midY - max * halfH, x, midY - min * halfH, paint);
        }
    }

    private static void DrawAnchorDiamond(SKCanvas canvas, float x, SKColor color)
    {
        using var path = new SKPath();
        path.MoveTo(x, 16);
        path.LineTo(x + 5, 22);
        path.LineTo(x, 28);
        path.LineTo(x - 5, 22);
        path.Close();
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawPath(path, paint);
    }

    private static double ChooseTickStep(double pps)
    {
        double[] steps = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300];
        foreach (var s in steps)
        {
            if (s * pps >= 75) return s;
        }
        return 600;
    }

    private static string FormatTimecode(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
