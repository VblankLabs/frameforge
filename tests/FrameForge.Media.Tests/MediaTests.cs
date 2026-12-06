using FrameForge.Core.Models;
using FrameForge.Media.Cache;
using FrameForge.Media.Export;
using FrameForge.Media.Probe;
using Xunit;

namespace FrameForge.Media.Tests;

public class MediaTests
{
    [Fact]
    public async Task FfmpegPipeline_ProbesExtractsWaveformAndExportsWithSkiaOverlays()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ff-media-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        using var queue = new FfmpegJobQueue();
        try
        {
            var srcVideo = Path.Combine(tempDir, "sample.mp4");
            // Generate a 2-second synthetic test video + sine audio with FFmpeg
            await queue.RunAsync([
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=duration=2:size=640x360:rate=30",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                "-c:a", "aac", srcVideo
            ]);

            var meta = await FfprobeService.AnalyzeAsync(srcVideo);
            Assert.Equal(640, meta.Width);
            Assert.Equal(360, meta.Height);
            Assert.True(meta.Duration >= 1.8);
            Assert.True(meta.AudioTrackCount >= 1);

            var cache = new MediaCacheService(Path.Combine(tempDir, "cache"));
            var wf = await cache.ExtractWaveformAsync(srcVideo, meta.Duration, 100);
            Assert.NotNull(wf);
            Assert.True(wf!.MaxPeaks.Length > 10);

            var exporter = new HardwareVideoExporter(queue);
            var outMp4 = Path.Combine(tempDir, "exported.mp4");
            var doc = ProjectDocument.CreateEmpty() with
            {
                Left = VideoSlot.Empty(ViewerSide.Left) with
                {
                    FilePath = srcVideo,
                    Duration = meta.Duration,
                    NaturalWidth = meta.Width,
                    NaturalHeight = meta.Height,
                    FrameRate = meta.FrameRate,
                    Metadata = meta
                },
                Annotations =
                [
                    new AnnotationItem
                    {
                        Side = ViewerSide.Left,
                        Type = AnnotationType.Arrow,
                        X = 60, Y = 60, Width = 180, Height = 80,
                        Points = [new(0, 80), new(180, 0)],
                        StartTime = 0.2, EndTime = 1.5
                    }
                ]
            };

            var lastProgress = 0.0;
            await exporter.ExportAsync(
                new VideoExportRequest(doc, ViewerSide.Left, outMp4, ExportFormat.Mp4, ExportLayoutMode.SingleViewer, 0.0, 1.8, PreferHardwareEncoder: true),
                p => lastProgress = p);

            Assert.True(File.Exists(outMp4));
            Assert.True(new FileInfo(outMp4).Length > 5000);
            Assert.Equal(100.0, lastProgress);

            // Also verify Side-by-Side A+B export
            var outSideBySide = Path.Combine(tempDir, "exported-ab.mp4");
            var docAB = doc with { Right = doc.Left with { Side = ViewerSide.Right } };
            await exporter.ExportAsync(
                new VideoExportRequest(docAB, ViewerSide.Left, outSideBySide, ExportFormat.Mp4, ExportLayoutMode.SideBySideAB, 0.0, 1.5, PreferHardwareEncoder: true));
            Assert.True(File.Exists(outSideBySide));
            var abMeta = await FfprobeService.AnalyzeAsync(outSideBySide);
            Assert.Equal(1280, abMeta.Width); // 640 + 640 hstack
            Assert.Equal(360, abMeta.Height);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task NativeStack_LibMpvAndHardwareEncoderInitializeCleanly()
    {
        Assert.True(NativeLibraryResolver.IsLibMpvAvailable(), "libmpv-2.dll should be resolved from native/win-x64/");
        using var mpv = new FrameForge.Media.Mpv.MpvPlayerInstance();
        Assert.True(mpv.IsInitialized);
        mpv.SetVolume(0.5);
        mpv.SetPlaybackRate(1.5);

        using var queue = new FfmpegJobQueue();
        var exporter = new HardwareVideoExporter(queue);
        var enc = await exporter.DetectBestH264EncoderAsync();
        Assert.False(string.IsNullOrWhiteSpace(enc.H264Encoder));
    }
}
