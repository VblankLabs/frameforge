using FrameForge.Core.Models;

namespace FrameForge.Rendering.Timeline;

public enum TimelineClipKind
{
    Annotation,
    AudioMarker,
    FeedbackNote
}

public enum TimelineHitKind
{
    None,
    Ruler,
    ClipBody,
    ClipStartEdge,
    ClipEndEdge,
    TrackBackground
}

public sealed record TimelineClip(
    string Id,
    ViewerSide Side,
    TimelineClipKind Kind,
    double StartTime,
    double EndTime,
    string Label,
    string? GroupId,
    bool IsSelected,
    int Lane = 0)
{
    public bool IsPointEvent => EndTime <= StartTime + 0.001;
}

public sealed record TimelineHitResult(
    TimelineHitKind Kind,
    ViewerSide? Side,
    TimelineClip? Clip,
    double TimeAtPointer);

public sealed record TimelineSnapResult(double SnappedTime, double? SnapGuideTime);

public sealed record TimelineLabels(
    string Header = "TIMELINE",
    string ViewerA = "Viewer A",
    string ViewerB = "Viewer B",
    string GroupFormat = "Group ({0})",
    string ArrowFormat = "Arrow {0}",
    string EllipseFormat = "Ellipse {0}",
    string CheckFormat = "Check {0}",
    string CrossFormat = "Cross {0}",
    string MarkerFormat = "Rect {0}",
    string PencilFormat = "Stroke {0}",
    string TextFormat = "Text {0}")
{
    public static readonly TimelineLabels English = new();
    public static readonly TimelineLabels Spanish = new(
        Header: "TIMELINE",
        ViewerA: "Visor A",
        ViewerB: "Visor B",
        GroupFormat: "Grupo ({0})",
        ArrowFormat: "Flecha {0}",
        EllipseFormat: "Elipse {0}",
        CheckFormat: "Acierto {0}",
        CrossFormat: "Cruz {0}",
        MarkerFormat: "Rectángulo {0}",
        PencilFormat: "Trazo {0}",
        TextFormat: "Texto {0}");
}

/// <summary>
/// Pure layout, interval packing, magnetic snapping, and coordinate conversion math
/// for the SkiaSharp NLE timeline.
/// </summary>
public static class TimelineLayoutEngine
{
    public const double MinZoom = 1.0;
    public const double MaxZoom = 64.0;
    public const float RulerHeight = 28f;
    public const float MediaStripHeight = 36f;
    public const float LaneHeight = 24f;
    public const float LaneGap = 4f;
    public const float SectionGap = 8f;
    public const float TrackHeaderWidth = 104f;

    public static double ClampZoom(double zoom) =>
        double.IsFinite(zoom) ? Math.Clamp(zoom, MinZoom, MaxZoom) : MinZoom;

    public static IReadOnlyList<TimelineClip> BuildClips(
        ProjectDocument doc,
        ViewerSide side,
        IReadOnlySet<string> selectedAnnotationIds,
        string? selectedMarkerId,
        string? selectedNoteId,
        TimelineLabels? labels = null)
    {
        labels ??= TimelineLabels.English;
        var clips = new List<TimelineClip>();
        var seenGroups = new HashSet<string>();
        var sideAnnotations = doc.Annotations.Where(a => a.Side == side).ToList();

        for (var i = 0; i < sideAnnotations.Count; i++)
        {
            var a = sideAnnotations[i];
            if (!string.IsNullOrEmpty(a.GroupId))
            {
                if (!seenGroups.Add(a.GroupId)) continue;
                var members = sideAnnotations.Where(m => m.GroupId == a.GroupId).ToList();
                var anySelected = members.Any(m => selectedAnnotationIds.Contains(m.Id));
                clips.Add(new TimelineClip(
                    a.Id,
                    side,
                    TimelineClipKind.Annotation,
                    members.Min(m => m.StartTime),
                    members.Max(m => m.EndTime),
                    string.Format(labels.GroupFormat, members.Count),
                    a.GroupId,
                    anySelected));
            }
            else
            {
                var label = !string.IsNullOrWhiteSpace(a.Text)
                    ? a.Text!
                    : a.Type switch
                    {
                        AnnotationType.Arrow => string.Format(labels.ArrowFormat, i + 1),
                        AnnotationType.Ellipse => string.Format(labels.EllipseFormat, i + 1),
                        AnnotationType.Check => string.Format(labels.CheckFormat, i + 1),
                        AnnotationType.Cross => string.Format(labels.CrossFormat, i + 1),
                        AnnotationType.Marker => string.Format(labels.MarkerFormat, i + 1),
                        AnnotationType.Pencil => string.Format(labels.PencilFormat, i + 1),
                        _ => string.Format(labels.TextFormat, i + 1)
                    };
                clips.Add(new TimelineClip(
                    a.Id,
                    side,
                    TimelineClipKind.Annotation,
                    a.StartTime,
                    a.EndTime,
                    label,
                    null,
                    selectedAnnotationIds.Contains(a.Id)));
            }
        }

        foreach (var marker in doc.AudioMarkers.Where(m => m.Side == side))
        {
            clips.Add(new TimelineClip(
                marker.Id,
                side,
                TimelineClipKind.AudioMarker,
                marker.StartTime,
                marker.StartTime,
                marker.FileName,
                null,
                marker.Id == selectedMarkerId));
        }

        foreach (var note in doc.FeedbackNotes.Where(n => n.Side == side))
        {
            clips.Add(new TimelineClip(
                note.Id,
                side,
                TimelineClipKind.FeedbackNote,
                note.StartTime,
                note.EndTime ?? note.StartTime,
                string.IsNullOrWhiteSpace(note.Comment) ? note.Category.ToString() : note.Comment,
                null,
                note.Id == selectedNoteId));
        }

        return PackLanes(clips);
    }

    public static IReadOnlyList<TimelineClip> PackLanes(IReadOnlyList<TimelineClip> clips)
    {
        var ordered = clips.OrderBy(c => c.StartTime).ThenBy(c => c.EndTime).ToList();
        var laneEnds = new List<double>();
        var result = new List<TimelineClip>(ordered.Count);

        foreach (var clip in ordered)
        {
            var effectiveEnd = Math.Max(clip.EndTime, clip.StartTime + 0.08);
            var placedLane = -1;
            for (var lane = 0; lane < laneEnds.Count; lane++)
            {
                if (laneEnds[lane] <= clip.StartTime + 0.0001)
                {
                    placedLane = lane;
                    laneEnds[lane] = effectiveEnd;
                    break;
                }
            }

            if (placedLane < 0)
            {
                placedLane = laneEnds.Count;
                laneEnds.Add(effectiveEnd);
            }

            result.Add(clip with { Lane = placedLane });
        }

        return result;
    }

    public static TimelineSnapResult ComputeSnap(
        double rawTime,
        double duration,
        double pixelsPerSecond,
        FrameRate fps,
        bool snapEnabled,
        IEnumerable<double> magnetTargets,
        double pixelThreshold = 8.0)
    {
        var clamped = duration > 0 ? Math.Clamp(rawTime, 0, duration) : Math.Max(0, rawTime);
        if (!snapEnabled) return new TimelineSnapResult(clamped, null);

        var timeThreshold = pixelsPerSecond > 0 ? pixelThreshold / pixelsPerSecond : 0.05;
        double? bestTarget = null;
        var bestDist = double.MaxValue;

        foreach (var target in magnetTargets)
        {
            var dist = Math.Abs(target - clamped);
            if (dist <= timeThreshold && dist < bestDist)
            {
                bestDist = dist;
                bestTarget = target;
            }
        }

        if (bestTarget.HasValue)
            return new TimelineSnapResult(bestTarget.Value, bestTarget.Value);

        // Fallback: snap to nearest video frame
        var frameStep = fps.FrameDurationSeconds;
        var snappedFrame = Math.Round(clamped / frameStep) * frameStep;
        if (duration > 0) snappedFrame = Math.Clamp(snappedFrame, 0, duration);
        return new TimelineSnapResult(snappedFrame, null);
    }
}
