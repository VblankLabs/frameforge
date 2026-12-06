using FrameForge.Core.Models;

namespace FrameForge.Core.Commands;

public sealed record AnnotationBatchChange
{
    public string? Color { get; init; }
    public double? Size { get; init; }
    public double? Opacity { get; init; }
    public double? StartTime { get; init; }
    public double? EndTime { get; init; }
    public double? Duration { get; init; }
    public double DeltaX { get; init; }
    public double DeltaY { get; init; }
    public double DeltaTime { get; init; }
    public double Scale { get; init; } = 1.0;
}

/// <summary>
/// Pure functional operations on ProjectDocument for annotations, groups, clipboard,
/// audio markers, feedback notes, loops and sync anchors.
/// </summary>
public static class DocumentOperations
{
    public static IReadOnlyList<AnnotationItem> ExpandSelectionWithGroups(
        ProjectDocument doc,
        IEnumerable<string> selectedIds)
    {
        var idSet = new HashSet<string>(selectedIds);
        if (idSet.Count == 0) return Array.Empty<AnnotationItem>();

        var groupKeys = doc.Annotations
            .Where(a => idSet.Contains(a.Id) && !string.IsNullOrEmpty(a.GroupId))
            .Select(a => (a.Side, a.GroupId!))
            .ToHashSet();

        return doc.Annotations
            .Where(a => idSet.Contains(a.Id) || (!string.IsNullOrEmpty(a.GroupId) && groupKeys.Contains((a.Side, a.GroupId!))))
            .ToList();
    }

    public static ProjectDocument AddAnnotation(ProjectDocument doc, AnnotationItem item)
    {
        var nextZ = doc.Annotations.Count == 0 ? 1 : doc.Annotations.Max(a => a.ZIndex) + 1;
        var withZ = item with { ZIndex = item.ZIndex > 0 ? item.ZIndex : nextZ };
        return doc with { Annotations = [.. doc.Annotations, withZ] };
    }

    public static ProjectDocument UpdateAnnotation(
        ProjectDocument doc,
        string id,
        Func<AnnotationItem, AnnotationItem> updater,
        bool propagateGroupTiming = true)
    {
        var source = doc.Annotations.FirstOrDefault(a => a.Id == id);
        if (source is null) return doc;
        var updated = updater(source);
        if (updated.Equals(source)) return doc;

        var dx = updated.X - source.X;
        var dy = updated.Y - source.Y;
        var dtStart = updated.StartTime - source.StartTime;
        var dtEnd = updated.EndTime - source.EndTime;

        var list = doc.Annotations.Select(a =>
        {
            if (a.Id == id) return updated;
            if (!propagateGroupTiming || string.IsNullOrEmpty(source.GroupId) || a.GroupId != source.GroupId || a.Side != source.Side)
                return a;

            return a with
            {
                X = a.X + dx,
                Y = a.Y + dy,
                StartTime = Math.Max(0, a.StartTime + dtStart),
                EndTime = Math.Max(Math.Max(0, a.StartTime + dtStart), a.EndTime + dtEnd)
            };
        }).ToList();

        return doc with { Annotations = list };
    }

    public static ProjectDocument EditSelectedAnnotations(
        ProjectDocument doc,
        IEnumerable<string> selectedIds,
        AnnotationBatchChange change)
    {
        var targets = ExpandSelectionWithGroups(doc, selectedIds);
        if (targets.Count == 0) return doc;

        var targetIds = targets.Select(t => t.Id).ToHashSet();
        var side = targets[0].Side;
        var duration = doc.GetSlot(side).Duration;
        var scale = double.IsFinite(change.Scale) && change.Scale > 0 ? change.Scale : 1.0;

        var originX = targets.Min(a => a.X);
        var originY = targets.Min(a => a.Y);
        var minStart = targets.Min(a => a.StartTime);
        var maxEnd = targets.Max(a => a.EndTime);

        var dt = change.DeltaTime;
        if (dt < -minStart) dt = -minStart;
        if (duration > 0 && maxEnd + dt > duration) dt = Math.Max(-minStart, duration - maxEnd);

        var updated = doc.Annotations.Select(a =>
        {
            if (!targetIds.Contains(a.Id)) return a;

            var start = Math.Max(0, change.StartTime ?? (a.StartTime + dt));
            if (duration > 0) start = Math.Min(duration, start);

            var rawEnd = change.Duration.HasValue
                ? start + Math.Max(0.01, change.Duration.Value)
                : (change.EndTime ?? (a.EndTime + dt));
            var end = Math.Max(start + 0.01, rawEnd);
            if (duration > 0) end = Math.Min(duration, end);

            var nextStyle = a.Style with
            {
                StrokeColor = change.Color ?? a.Style.StrokeColor,
                FillColor = a.Type == AnnotationType.Text && change.Color is not null ? change.Color : a.Style.FillColor,
                FontSize = a.Type == AnnotationType.Text && change.Size is > 0
                    ? change.Size.Value
                    : a.Style.FontSize * scale,
                StrokeWidth = a.Type != AnnotationType.Text && change.Size is > 0
                    ? change.Size.Value
                    : a.Style.StrokeWidth * scale,
                Opacity = change.Opacity.HasValue ? Math.Clamp(change.Opacity.Value, 0.05, 1.0) : a.Style.Opacity
            };

            return a with
            {
                X = originX + (a.X - originX) * scale + change.DeltaX,
                Y = originY + (a.Y - originY) * scale + change.DeltaY,
                Width = Math.Max(1, a.Width * scale),
                Height = Math.Max(1, a.Height * scale),
                StartTime = start,
                EndTime = end,
                Points = scale == 1.0 ? a.Points : a.Points.Select(p => new Point2D(p.X * scale, p.Y * scale)).ToList(),
                Strokes = scale == 1.0
                    ? a.Strokes
                    : a.Strokes.Select(s => (IReadOnlyList<Point2D>)s.Select(p => new Point2D(p.X * scale, p.Y * scale)).ToList()).ToList(),
                Style = nextStyle
            };
        }).ToList();

        return doc with { Annotations = updated };
    }

    public static ProjectDocument DeleteAnnotations(ProjectDocument doc, IEnumerable<string> selectedIds)
    {
        var targets = ExpandSelectionWithGroups(doc, selectedIds);
        if (targets.Count == 0) return doc;
        var ids = targets.Select(t => t.Id).ToHashSet();
        return doc with { Annotations = doc.Annotations.Where(a => !ids.Contains(a.Id)).ToList() };
    }

    public static (ProjectDocument Document, string? GroupId, IReadOnlyList<string> MemberIds) GroupAnnotations(
        ProjectDocument doc,
        IEnumerable<string> selectedIds)
    {
        var idSet = new HashSet<string>(selectedIds);
        var first = doc.Annotations.FirstOrDefault(a => idSet.Contains(a.Id));
        if (first is null) return (doc, null, Array.Empty<string>());

        var existingGroups = doc.Annotations
            .Where(a => a.Side == first.Side && idSet.Contains(a.Id) && !string.IsNullOrEmpty(a.GroupId))
            .Select(a => a.GroupId!)
            .ToHashSet();

        var members = doc.Annotations
            .Where(a => a.Side == first.Side && (idSet.Contains(a.Id) || (!string.IsNullOrEmpty(a.GroupId) && existingGroups.Contains(a.GroupId!))))
            .ToList();

        if (members.Count < 2) return (doc, null, members.Select(m => m.Id).ToList());

        var memberIds = members.Select(m => m.Id).ToHashSet();
        var groupId = Guid.NewGuid().ToString("N");
        var start = members.Min(m => m.StartTime);
        var end = members.Max(m => m.EndTime);

        var updated = doc.Annotations
            .Select(a => memberIds.Contains(a.Id) ? a with { GroupId = groupId, StartTime = start, EndTime = end } : a)
            .ToList();

        return (doc with { Annotations = updated }, groupId, members.Select(m => m.Id).ToList());
    }

    public static ProjectDocument UngroupAnnotations(ProjectDocument doc, string annotationId)
    {
        var source = doc.Annotations.FirstOrDefault(a => a.Id == annotationId);
        if (source is null || string.IsNullOrEmpty(source.GroupId)) return doc;

        var updated = doc.Annotations
            .Select(a => a.Side == source.Side && a.GroupId == source.GroupId ? a with { GroupId = null } : a)
            .ToList();

        return doc with { Annotations = updated };
    }

    /// <summary>
    /// Pastes copied annotations onto targetSide at targetTime, scaling coordinates proportionally
    /// if the source and target videos have different natural resolutions.
    /// </summary>
    public static (ProjectDocument Document, IReadOnlyList<string> CreatedIds) PasteAnnotations(
        ProjectDocument doc,
        IReadOnlyList<AnnotationItem> clipboard,
        int sourceWidth,
        int sourceHeight,
        ViewerSide targetSide,
        double targetTime)
    {
        if (clipboard.Count == 0) return (doc, Array.Empty<string>());

        var targetSlot = doc.GetSlot(targetSide);
        var sx = sourceWidth > 0 && targetSlot.NaturalWidth > 0 ? (double)targetSlot.NaturalWidth / sourceWidth : 1.0;
        var sy = sourceHeight > 0 && targetSlot.NaturalHeight > 0 ? (double)targetSlot.NaturalHeight / sourceHeight : 1.0;
        var uniformScale = Math.Min(sx, sy);

        var earliest = clipboard.Min(a => a.StartTime);
        var groupMap = new Dictionary<string, string>();
        var nextZ = doc.Annotations.Count == 0 ? 1 : doc.Annotations.Max(a => a.ZIndex) + 1;
        var created = new List<AnnotationItem>(clipboard.Count);

        foreach (var item in clipboard)
        {
            string? newGroupId = null;
            if (!string.IsNullOrEmpty(item.GroupId))
            {
                if (!groupMap.TryGetValue(item.GroupId, out newGroupId))
                {
                    newGroupId = Guid.NewGuid().ToString("N");
                    groupMap[item.GroupId] = newGroupId;
                }
            }

            var length = Math.Max(targetSlot.FrameRate.FrameDurationSeconds, item.EndTime - item.StartTime);
            var start = Math.Max(0, targetTime + (item.StartTime - earliest));
            if (targetSlot.Duration > 0)
                start = Math.Min(Math.Max(0, targetSlot.Duration - targetSlot.FrameRate.FrameDurationSeconds), start);
            var end = targetSlot.Duration > 0 ? Math.Min(targetSlot.Duration, start + length) : start + length;

            created.Add(item with
            {
                Id = Guid.NewGuid().ToString("N"),
                GroupId = newGroupId,
                Side = targetSide,
                X = item.X * sx,
                Y = item.Y * sy,
                Width = Math.Max(1, item.Width * sx),
                Height = Math.Max(1, item.Height * sy),
                StartTime = start,
                EndTime = Math.Max(start + 0.01, end),
                Points = item.Points.Select(p => new Point2D(p.X * sx, p.Y * sy)).ToList(),
                Strokes = item.Strokes.Select(s => (IReadOnlyList<Point2D>)s.Select(p => new Point2D(p.X * sx, p.Y * sy)).ToList()).ToList(),
                Style = item.Style with
                {
                    FontSize = item.Style.FontSize * sy,
                    StrokeWidth = Math.Max(1, item.Style.StrokeWidth * uniformScale)
                },
                ZIndex = nextZ++
            });
        }

        return (doc with { Annotations = [.. doc.Annotations, .. created] }, created.Select(c => c.Id).ToList());
    }

    public static ProjectDocument AddAudioMarker(ProjectDocument doc, AudioMarker marker) =>
        doc with { AudioMarkers = [.. doc.AudioMarkers, marker] };

    public static ProjectDocument UpdateAudioMarker(ProjectDocument doc, string id, Func<AudioMarker, AudioMarker> updater) =>
        doc with { AudioMarkers = doc.AudioMarkers.Select(m => m.Id == id ? updater(m) : m).ToList() };

    public static ProjectDocument RemoveAudioMarker(ProjectDocument doc, string id) =>
        doc with { AudioMarkers = doc.AudioMarkers.Where(m => m.Id != id).ToList() };

    public static ProjectDocument AddFeedbackNote(ProjectDocument doc, FeedbackNote note) =>
        doc with { FeedbackNotes = [.. doc.FeedbackNotes, note] };

    public static ProjectDocument UpdateFeedbackNote(ProjectDocument doc, string id, Func<FeedbackNote, FeedbackNote> updater) =>
        doc with
        {
            FeedbackNotes = doc.FeedbackNotes
                .Select(n => n.Id == id ? updater(n) with { UpdatedAt = DateTimeOffset.UtcNow } : n)
                .ToList()
        };

    public static ProjectDocument RemoveFeedbackNote(ProjectDocument doc, string id) =>
        doc with { FeedbackNotes = doc.FeedbackNotes.Where(n => n.Id != id).ToList() };
}
