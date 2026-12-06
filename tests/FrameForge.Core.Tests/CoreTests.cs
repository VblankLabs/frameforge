using FrameForge.Core.Commands;
using FrameForge.Core.Export;
using FrameForge.Core.Models;
using FrameForge.Core.Persistence;
using FrameForge.Core.Sync;
using Xunit;

namespace FrameForge.Core.Tests;

public class CoreTests
{
    [Fact]
    public void CommandHistory_TransactionCreatesSingleUndoStep()
    {
        var store = new ProjectHistoryStore();
        var item = new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Marker, X = 10, Y = 20, Width = 100, Height = 50 };
        store.Execute("Añadir", d => DocumentOperations.AddAnnotation(d, item));

        store.BeginTransaction("Arrastrar");
        for (var i = 1; i <= 20; i++)
        {
            var nx = 10 + i * 5;
            store.UpdateTransaction(d => DocumentOperations.UpdateAnnotation(d, item.Id, a => a with { X = nx }));
        }
        store.CommitTransaction();

        Assert.Equal(110, store.Document.Annotations[0].X);
        Assert.True(store.Undo());
        Assert.Equal(10, store.Document.Annotations[0].X);
        Assert.True(store.Redo());
        Assert.Equal(110, store.Document.Annotations[0].X);
    }

    [Fact]
    public void MasterSyncEngine_ComputesSmoothSpeedNudgeAndHardSeekThresholds()
    {
        var sync = new SyncConfiguration { AnchorLeft = 2.0, AnchorRight = 5.0, Enabled = true, DriverSide = ViewerSide.Left };
        var fps = FrameRate.FromDouble(30);

        // Follower slightly behind by 60ms -> gentle speed up, no hard seek
        var smallDrift = MasterSyncEngine.ComputeFollowerCorrection(sync, driverTime: 3.0, followerTime: 5.94, followerDuration: 20.0, basePlaybackRate: 1.0, fps, isPlaying: true);
        Assert.False(smallDrift.NeedsHardSeek);
        Assert.True(smallDrift.RecommendedPlaybackRate > 1.0);

        // Follower off by 0.5s -> hard seek to exact target (6.0)
        var largeDrift = MasterSyncEngine.ComputeFollowerCorrection(sync, driverTime: 3.0, followerTime: 5.5, followerDuration: 20.0, basePlaybackRate: 1.0, fps, isPlaying: true);
        Assert.True(largeDrift.NeedsHardSeek);
        Assert.Equal(6.0, largeDrift.TargetTime, 3);
    }

    [Fact]
    public void DocumentOperations_GroupAndCrossViewerPasteScalesResolution()
    {
        var doc = ProjectDocument.CreateEmpty() with
        {
            Left = VideoSlot.Empty(ViewerSide.Left) with { NaturalWidth = 1920, NaturalHeight = 1080, Duration = 30 },
            Right = VideoSlot.Empty(ViewerSide.Right) with { NaturalWidth = 3840, NaturalHeight = 2160, Duration = 30 }
        };

        var a1 = new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Arrow, X = 100, Y = 50, Width = 200, Height = 100, StartTime = 1.0, EndTime = 2.0 };
        var a2 = new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Text, Text = "Clave", X = 300, Y = 150, Width = 120, Height = 40, StartTime = 1.5, EndTime = 3.0, Style = new AnnotationStyle { FontSize = 30 } };

        doc = DocumentOperations.AddAnnotation(doc, a1);
        doc = DocumentOperations.AddAnnotation(doc, a2);
        var (grouped, groupId, _) = DocumentOperations.GroupAnnotations(doc, [a1.Id, a2.Id]);

        Assert.NotNull(groupId);
        Assert.All(grouped.Annotations, a =>
        {
            Assert.Equal(1.0, a.StartTime);
            Assert.Equal(3.0, a.EndTime);
        });

        var (pasted, createdIds) = DocumentOperations.PasteAnnotations(grouped, grouped.Annotations, 1920, 1080, ViewerSide.Right, 5.0);
        Assert.Equal(2, createdIds.Count);
        var pastedFirst = pasted.Annotations.First(a => a.Id == createdIds[0]);
        Assert.Equal(ViewerSide.Right, pastedFirst.Side);
        Assert.Equal(200, pastedFirst.X, 1); // 2x resolution scaling
        Assert.Equal(5.0, pastedFirst.StartTime, 3);
    }

    [Fact]
    public async Task ProjectPersistence_AtomicSaveCreatesBackupAndRoundTrips()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ff-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var service = new ProjectPersistenceService(tempDir);
            var projPath = Path.Combine(tempDir, "session.ffproj");
            var doc1 = ProjectDocument.CreateEmpty() with
            {
                Sync = new SyncConfiguration { AnchorLeft = 1.25, AnchorRight = 2.75, Enabled = true }
            };
            await service.SaveProjectAsync(projPath, doc1);

            var doc2 = DocumentOperations.AddAnnotation(doc1, new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Check, X = 50, Y = 60 });
            await service.SaveProjectAsync(projPath, doc2);

            Assert.True(File.Exists($"{projPath}.bak"));
            var loaded = await service.LoadProjectAsync(projPath);
            Assert.Single(loaded.Annotations);
            Assert.Equal(1.25, loaded.Sync.AnchorLeft);

            // Export report verification
            var reportDir = Path.Combine(tempDir, "report");
            var withNote = DocumentOperations.AddFeedbackNote(loaded, new FeedbackNote { Side = ViewerSide.Left, StartTime = 1.5, EndTime = 4.0, Comment = "Buen timing" });
            Assert.Equal(4.0, withNote.FeedbackNotes[0].EffectiveEndTime(30));
            await FeedbackReportExporter.ExportToDirectoryAsync(withNote, reportDir);
            Assert.True(File.Exists(Path.Combine(reportDir, "report.md")));
            Assert.True(File.Exists(Path.Combine(reportDir, "report.json")));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void DocumentOperations_OpacityAndDurationBatchEditWorkCleanly()
    {
        var doc = ProjectDocument.CreateEmpty() with
        {
            Left = VideoSlot.Empty(ViewerSide.Left) with { Duration = 20 }
        };
        var item = new AnnotationItem { Side = ViewerSide.Left, Type = AnnotationType.Ellipse, StartTime = 2.0, EndTime = 3.0 };
        doc = DocumentOperations.AddAnnotation(doc, item);

        var edited = DocumentOperations.EditSelectedAnnotations(doc, [item.Id], new AnnotationBatchChange
        {
            Color = "#38BDF8",
            Opacity = 0.45,
            Duration = 4.5
        });

        Assert.Equal("#38BDF8", edited.Annotations[0].Style.StrokeColor);
        Assert.Equal(0.45, edited.Annotations[0].Style.Opacity, 3);
        Assert.Equal(6.5, edited.Annotations[0].EndTime, 3);
    }
}
