using FrameForge.Core.Models;
using FrameForge.Rendering.Annotations;
using FrameForge.Rendering.Interaction;
using FrameForge.Rendering.Timeline;
using Xunit;

namespace FrameForge.Rendering.Tests;

public class RenderingTests
{
    [Fact]
    public void AnnotationSceneRenderer_RendersAllShapesToNonEmptyPng()
    {
        var annotations = new List<AnnotationItem>
        {
            new() { Side = ViewerSide.Left, Type = AnnotationType.Marker, X = 50, Y = 50, Width = 200, Height = 120, StartTime = 0, EndTime = 5 },
            new() { Side = ViewerSide.Left, Type = AnnotationType.Arrow, X = 100, Y = 200, Width = 180, Height = 90, Points = [new(0, 90), new(180, 0)], StartTime = 0, EndTime = 5 },
            new() { Side = ViewerSide.Left, Type = AnnotationType.Ellipse, X = 320, Y = 100, Width = 140, Height = 140, StartTime = 0, EndTime = 5 },
            new() { Side = ViewerSide.Left, Type = AnnotationType.Check, X = 500, Y = 120, Width = 100, Height = 100, StartTime = 0, EndTime = 5 },
            new() { Side = ViewerSide.Left, Type = AnnotationType.Cross, X = 650, Y = 120, Width = 100, Height = 100, StartTime = 0, EndTime = 5 },
            new() { Side = ViewerSide.Left, Type = AnnotationType.Text, Text = "FrameForge", X = 100, Y = 400, Width = 200, Height = 50, StartTime = 0, EndTime = 5 }
        };
        var notes = new List<FeedbackNote>
        {
            new() { Side = ViewerSide.Left, StartTime = 0, Comment = "Prueba de subtítulo en Skia" }
        };

        var png = AnnotationSceneRenderer.RenderToPngBytes(annotations, notes, time: 1.0, videoDuration: 10.0, width: 1280, height: 720);
        Assert.True(png.Length > 2000);
        Assert.Equal(0x89, png[0]); // PNG signature
    }

    [Fact]
    public void AnnotationHitTester_DetectsHandlesRotationAndArrowEndpoints()
    {
        var rect = new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Marker, X = 100, Y = 100, Width = 200, Height = 100, StartTime = 0, EndTime = 5 };
        var selected = new HashSet<string> { rect.Id };

        var seHit = AnnotationHitTester.HitTest([rect], selected, new Point2D(300, 200), displayScale: 1.0);
        Assert.NotNull(seHit);
        Assert.Equal(HandleKind.ResizeSE, seHit!.Handle);

        var resized = AnnotationHitTester.ApplyHandleDrag(rect, HandleKind.ResizeSE, new Point2D(300, 200), new Point2D(360, 250));
        Assert.Equal(260, resized.Width, 1);
        Assert.Equal(150, resized.Height, 1);

        var arrow = AnnotationHitTester.BuildArrowFromEndpoints(
            new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Arrow, StartTime = 0, EndTime = 5 },
            new Point2D(50, 200),
            new Point2D(250, 80));
        var tipHit = AnnotationHitTester.HitTest([arrow], new HashSet<string> { arrow.Id }, new Point2D(250, 80), 1.0);
        Assert.NotNull(tipHit);
        Assert.Equal(HandleKind.ArrowEnd, tipHit!.Handle);
    }

    [Fact]
    public void TimelineLayoutEngine_PacksOverlappingLanesAndSnapsMagnetically()
    {
        var clips = new List<TimelineClip>
        {
            new("1", ViewerSide.Left, TimelineClipKind.Annotation, 0, 4, "A", null, false),
            new("2", ViewerSide.Left, TimelineClipKind.Annotation, 2, 6, "B", null, false),
            new("3", ViewerSide.Left, TimelineClipKind.Annotation, 4.5, 8, "C", null, false)
        };

        var packed = TimelineLayoutEngine.PackLanes(clips);
        Assert.Equal(0, packed.First(c => c.Id == "1").Lane);
        Assert.Equal(1, packed.First(c => c.Id == "2").Lane);
        Assert.Equal(0, packed.First(c => c.Id == "3").Lane);

        var snap = TimelineLayoutEngine.ComputeSnap(
            rawTime: 4.03,
            duration: 10.0,
            pixelsPerSecond: 100.0,
            fps: FrameRate.Default,
            snapEnabled: true,
            magnetTargets: [4.0]);
        Assert.Equal(4.0, snap.SnappedTime, 4);
        Assert.Equal(4.0, snap.SnapGuideTime);
    }
}
