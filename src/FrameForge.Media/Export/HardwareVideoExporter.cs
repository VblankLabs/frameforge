using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FrameForge.Core.Models;
using FrameForge.Rendering.Annotations;

namespace FrameForge.Media.Export;

public enum ExportFormat
{
    Mp4,
    Mov,
    WebM
}

public enum ExportLayoutMode
{
    SingleViewer,
    SideBySideAB
}

public sealed record VideoExportRequest(
    ProjectDocument Document,
    ViewerSide PrimarySide,
    string DestinationPath,
    ExportFormat Format,
    ExportLayoutMode LayoutMode = ExportLayoutMode.SingleViewer,
    double StartTime = 0,
    double? EndTime = null,
    bool PreferHardwareEncoder = true);

public sealed record HardwareEncoderInfo(string H264Encoder, string Label, bool IsHardware);

/// <summary>
/// Auto-detects GPU encoders (NVENC, QuickSync, AMF, VideoToolbox) with safe CPU fallback,
/// and renders unified SkiaSharp overlays directly from memory to temp disk (zero base64/IPC).
/// </summary>
public sealed class HardwareVideoExporter
{
    private readonly FfmpegJobQueue _jobQueue;
    private HardwareEncoderInfo? _cachedEncoder;
    private string? _cachedFilterComplexFileFlag;

    public HardwareVideoExporter(FfmpegJobQueue jobQueue)
    {
        _jobQueue = jobQueue;
    }

    public async Task<HardwareEncoderInfo> DetectBestH264EncoderAsync(CancellationToken ct = default)
    {
        if (_cachedEncoder is not null) return _cachedEncoder;

        var ffmpegPath = NativeLibraryResolver.ResolveExecutable("ffmpeg");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-encoders");

        string output = string.Empty;
        try
        {
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                output = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
        }
        catch { }

        var candidates = OperatingSystem.IsMacOS()
            ? new[] { ("h264_videotoolbox", "Apple VideoToolbox GPU") }
            : OperatingSystem.IsWindows()
                ? new[] { ("h264_nvenc", "NVIDIA NVENC GPU"), ("h264_qsv", "Intel QuickSync GPU"), ("h264_amf", "AMD AMF GPU") }
                : new[] { ("h264_nvenc", "NVIDIA NVENC GPU"), ("h264_vaapi", "VAAPI GPU") };

        foreach (var (enc, label) in candidates)
        {
            if (output.Contains(enc, StringComparison.Ordinal) && await ProbeEncoderWorksAsync(ffmpegPath, enc, ct).ConfigureAwait(false))
            {
                _cachedEncoder = new HardwareEncoderInfo(enc, label, true);
                return _cachedEncoder;
            }
        }

        _cachedEncoder = new HardwareEncoderInfo("libx264", "CPU (libx264)", false);
        return _cachedEncoder;
    }

    public async Task ExportAsync(
        VideoExportRequest request,
        Action<double>? onProgressPercent = null,
        CancellationToken ct = default)
    {
        var slot = request.Document.GetSlot(request.PrimarySide);
        if (string.IsNullOrWhiteSpace(slot.FilePath) || !File.Exists(slot.FilePath))
            throw new FileNotFoundException("El vídeo original no está disponible para exportar.", slot.FilePath);

        if (string.Equals(Path.GetFullPath(slot.FilePath), Path.GetFullPath(request.DestinationPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Elige una ruta de destino diferente al vídeo original.");

        var duration = slot.Duration > 0 ? slot.Duration : (slot.Metadata?.Duration ?? 0);
        if (duration <= 0) throw new InvalidOperationException("No se conoce la duración del vídeo.");

        var start = Math.Max(0, request.StartTime);
        var end = Math.Min(request.EndTime ?? duration, duration);
        if (end <= start + 0.01) throw new InvalidOperationException("El rango de exportación es inválido.");

        var width = Math.Max(2, slot.NaturalWidth);
        var height = Math.Max(2, slot.NaturalHeight);
        var fps = slot.FrameRate.Value;
        var rate = Math.Clamp(slot.PlaybackRate, 0.1, 16.0);

        var tempDir = Path.Combine(Path.GetTempPath(), $"frameforge-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempOutput = $"{request.DestinationPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            var encoder = request.Format != ExportFormat.WebM && request.PreferHardwareEncoder
                ? await DetectBestH264EncoderAsync(ct).ConfigureAwait(false)
                : new HardwareEncoderInfo("libx264", "CPU", false);

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" };

            if (request.LayoutMode == ExportLayoutMode.SideBySideAB &&
                request.Document.Left.HasMedia && request.Document.Right.HasMedia)
            {
                await BuildSideBySideArgsAsync(request, tempDir, args, ct).ConfigureAwait(false);
            }
            else
            {
                await BuildSingleViewerArgsAsync(request, slot, start, end, width, height, fps, rate, tempDir, args, ct).ConfigureAwait(false);
            }

            args.AddRange(["-pix_fmt", "yuv420p"]);

            if (request.Format == ExportFormat.WebM)
            {
                args.AddRange(["-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "6", "-crf", "30", "-b:v", "0", "-c:a", "libopus"]);
            }
            else if (encoder.IsHardware && encoder.H264Encoder == "h264_nvenc")
            {
                args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-cq", "20", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
            }
            else if (encoder.IsHardware)
            {
                args.AddRange(["-c:v", encoder.H264Encoder, "-b:v", "12M", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
            }
            else
            {
                args.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "20", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
            }

            var muxer = request.Format switch
            {
                ExportFormat.WebM => "webm",
                ExportFormat.Mov => "mov",
                _ => "mp4"
            };
            args.AddRange(["-f", muxer, tempOutput]);

            var expectedOutDuration = Math.Max(0.1, (end - start) / rate);
            await _jobQueue.RunAsync(args, sec =>
            {
                var pct = Math.Clamp(sec / expectedOutDuration * 100.0, 0, 99.5);
                onProgressPercent?.Invoke(pct);
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            File.Move(tempOutput, request.DestinationPath, overwrite: true);
            onProgressPercent?.Invoke(100.0);
        }
        finally
        {
            TryDelete(tempOutput);
            TryDeleteDirectory(tempDir);
        }
    }

    private async Task BuildSingleViewerArgsAsync(
        VideoExportRequest request,
        VideoSlot slot,
        double start,
        double end,
        int width,
        int height,
        double fps,
        double rate,
        string tempDir,
        List<string> args,
        CancellationToken ct)
    {
        args.AddRange(["-i", slot.FilePath!]);
        var nextInput = 1;
        var graph = new List<string> { "[0:v:0]setpts=PTS-STARTPTS[v0]" };
        var currentVideoLabel = "v0";

        // Generate deduplicated sparse SkiaSharp overlay ffconcat track
        var overlayTrackPath = await BuildOverlayTrackAsync(
            request.Document, request.PrimarySide, start, end, width, height, fps, tempDir, ct).ConfigureAwait(false);

        if (overlayTrackPath is not null)
        {
            args.AddRange(["-f", "concat", "-safe", "0", "-i", overlayTrackPath]);
            graph.Add($"[{nextInput}:v]setpts=PTS+{start.ToString("G17", CultureInfo.InvariantCulture)}/TB[ov]");
            graph.Add($"[{currentVideoLabel}][ov]overlay=0:0:eof_action=pass:repeatlast=0[vcomp]");
            currentVideoLabel = "vcomp";
            nextInput++;
        }

        // Apply zoom & pan framing if active
        if (Math.Abs(slot.Zoom - 1.0) > 0.001 || Math.Abs(slot.PanX) > 0.5 || Math.Abs(slot.PanY) > 0.5)
        {
            var scaledW = Math.Max(2, (int)Math.Round(width * slot.Zoom));
            var scaledH = Math.Max(2, (int)Math.Round(height * slot.Zoom));
            var ox = ((width - scaledW) / 2.0 + slot.PanX).ToString("F2", CultureInfo.InvariantCulture);
            var oy = ((height - scaledH) / 2.0 + slot.PanY).ToString("F2", CultureInfo.InvariantCulture);
            graph.Add($"[{currentVideoLabel}]scale={scaledW}:{scaledH}[venlarged]");
            graph.Add($"color=c=black:s={width}x{height}:r={fps.ToString("G6", CultureInfo.InvariantCulture)}:d={slot.Duration.ToString("G17", CultureInfo.InvariantCulture)}[vbg]");
            graph.Add($"[vbg][venlarged]overlay=x={ox}:y={oy}:shortest=1[vframed]");
            currentVideoLabel = "vframed";
        }

        var startS = start.ToString("G17", CultureInfo.InvariantCulture);
        var endS = end.ToString("G17", CultureInfo.InvariantCulture);
        var rateS = rate.ToString("G17", CultureInfo.InvariantCulture);
        graph.Add($"[{currentVideoLabel}]trim=start={startS}:end={endS},setpts=(PTS-STARTPTS)/{rateS},pad=ceil(iw/2)*2:ceil(ih/2)*2[vout]");

        // Audio mixing (source + markers)
        var audioLabels = new List<string>();
        var hasSourceAudio = (slot.Metadata?.AudioTrackCount ?? 1) > 0;
        if (hasSourceAudio)
        {
            var vol = slot.Volume.ToString("F3", CultureInfo.InvariantCulture);
            graph.Add($"[0:a:0]asetpts=PTS-STARTPTS,volume={vol},aformat=sample_rates=48000:channel_layouts=stereo[asrc]");
            audioLabels.Add("[asrc]");
        }

        if (!slot.AreMarkersMuted)
        {
            var markers = request.Document.AudioMarkers
                .Where(m => m.Side == request.PrimarySide && m.StartTime < end && File.Exists(m.FilePath))
                .ToList();

            for (var i = 0; i < markers.Count; i++)
            {
                var m = markers[i];
                var mVol = (m.Volume * slot.AudioMarkersVolume).ToString("F3", CultureInfo.InvariantCulture);
                var delayMs = Math.Max(0, (int)Math.Round(m.StartTime * 1000));
                args.AddRange(["-i", m.FilePath]);
                graph.Add($"[{nextInput}:a:0]asetpts=PTS-STARTPTS,volume={mVol},aformat=sample_rates=48000:channel_layouts=stereo,adelay={delayMs}:all=1[am{i}]");
                audioLabels.Add($"[am{i}]");
                nextInput++;
            }
        }

        if (audioLabels.Count > 0)
        {
            var atempoChain = BuildAtempoChain(rate);
            graph.Add($"{string.Join("", audioLabels)}amix=inputs={audioLabels.Count}:normalize=0:duration=longest,apad,atrim=start={startS}:end={endS},asetpts=PTS-STARTPTS,{atempoChain}[aout]");
        }

        var filterScriptPath = Path.Combine(tempDir, "filtergraph.txt");
        await AppendFilterComplexArgsAsync(args, graph, filterScriptPath, ct).ConfigureAwait(false);

        args.AddRange(["-map", "[vout]"]);
        if (audioLabels.Count > 0) args.AddRange(["-map", "[aout]"]);
        args.AddRange(["-t", ((end - start) / rate).ToString("G17", CultureInfo.InvariantCulture), "-r", fps.ToString("G6", CultureInfo.InvariantCulture)]);
    }

    private async Task BuildSideBySideArgsAsync(
        VideoExportRequest request,
        string tempDir,
        List<string> args,
        CancellationToken ct)
    {
        var left = request.Document.Left;
        var right = request.Document.Right;
        var startA = Math.Max(0, request.StartTime);
        var endA = Math.Min(request.EndTime ?? left.Duration, left.Duration);
        var dur = Math.Max(0.1, endA - startA);

        var startB = request.Document.Sync.CanEnable
            ? Math.Max(0, request.Document.Sync.AnchorRight!.Value + (startA - request.Document.Sync.AnchorLeft!.Value))
            : startA;
        var endB = Math.Min(right.Duration, startB + dur);

        var targetH = Math.Min(1080, Math.Max(left.NaturalHeight, right.NaturalHeight));
        if (targetH % 2 != 0) targetH++;

        args.AddRange(["-i", left.FilePath!, "-i", right.FilePath!]);
        var nextInput = 2;
        var graph = new List<string>
        {
            "[0:v:0]setpts=PTS-STARTPTS[va0]",
            "[1:v:0]setpts=PTS-STARTPTS[vb0]"
        };

        var labelA = "va0";
        var labelB = "vb0";

        var ovA = await BuildOverlayTrackAsync(request.Document, ViewerSide.Left, startA, endA, left.NaturalWidth, left.NaturalHeight, left.FrameRate.Value, Path.Combine(tempDir, "ovA"), ct).ConfigureAwait(false);
        if (ovA is not null)
        {
            args.AddRange(["-f", "concat", "-safe", "0", "-i", ovA]);
            graph.Add($"[{nextInput}:v]setpts=PTS+{startA.ToString("G17", CultureInfo.InvariantCulture)}/TB[ova]");
            graph.Add($"[{labelA}][ova]overlay=0:0:eof_action=pass:repeatlast=0[vac]");
            labelA = "vac";
            nextInput++;
        }

        var ovB = await BuildOverlayTrackAsync(request.Document, ViewerSide.Right, startB, endB, right.NaturalWidth, right.NaturalHeight, right.FrameRate.Value, Path.Combine(tempDir, "ovB"), ct).ConfigureAwait(false);
        if (ovB is not null)
        {
            args.AddRange(["-f", "concat", "-safe", "0", "-i", ovB]);
            graph.Add($"[{nextInput}:v]setpts=PTS+{startB.ToString("G17", CultureInfo.InvariantCulture)}/TB[ovb]");
            graph.Add($"[{labelB}][ovb]overlay=0:0:eof_action=pass:repeatlast=0[vbc]");
            labelB = "vbc";
            nextInput++;
        }

        graph.Add($"[{labelA}]trim=start={startA.ToString("G17", CultureInfo.InvariantCulture)}:end={endA.ToString("G17", CultureInfo.InvariantCulture)},setpts=PTS-STARTPTS,scale=-2:{targetH}[vas]");
        graph.Add($"[{labelB}]trim=start={startB.ToString("G17", CultureInfo.InvariantCulture)}:end={endB.ToString("G17", CultureInfo.InvariantCulture)},setpts=PTS-STARTPTS,scale=-2:{targetH}[vbs]");
        graph.Add("[vas][vbs]hstack=inputs=2:shortest=1,pad=ceil(iw/2)*2:ceil(ih/2)*2[vout]");

        var filterScriptPath = Path.Combine(tempDir, "filtergraph_ab.txt");
        await AppendFilterComplexArgsAsync(args, graph, filterScriptPath, ct).ConfigureAwait(false);
        args.AddRange(["-map", "[vout]", "-map", "0:a:0?", "-t", dur.ToString("G17", CultureInfo.InvariantCulture)]);
    }

    private static async Task<string?> BuildOverlayTrackAsync(
        ProjectDocument doc,
        ViewerSide side,
        double start,
        double end,
        int width,
        int height,
        double fps,
        string directory,
        CancellationToken ct)
    {
        var slot = doc.GetSlot(side);
        var annotations = doc.Annotations.Where(a => a.Side == side && a.IsVisible && a.EndTime > start && a.StartTime < end).ToList();
        var notes = doc.FeedbackNotes.Where(n => n.Side == side && !string.IsNullOrWhiteSpace(n.Comment) && n.EffectiveEndTime(slot.Duration) > start && n.StartTime < end).ToList();

        if (annotations.Count == 0 && notes.Count == 0) return null;

        Directory.CreateDirectory(directory);
        var breakpoints = new SortedSet<double> { start, end };
        foreach (var a in annotations)
        {
            if (a.StartTime > start && a.StartTime < end) breakpoints.Add(a.StartTime);
            if (a.EndTime > start && a.EndTime < end) breakpoints.Add(a.EndTime);
        }
        foreach (var n in notes)
        {
            var nEnd = n.EffectiveEndTime(slot.Duration);
            if (n.StartTime > start && n.StartTime < end) breakpoints.Add(n.StartTime);
            if (nEnd > start && nEnd < end) breakpoints.Add(nEnd);
        }

        var times = breakpoints.ToList();
        var concat = new StringBuilder();
        concat.AppendLine("ffconcat version 1.0");
        var renderedCache = new Dictionary<string, string>();
        string? lastFile = null;

        for (var i = 0; i < times.Count - 1; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t0 = times[i];
            var t1 = times[i + 1];
            var mid = (t0 + t1) * 0.5;
            var segDur = t1 - t0;
            if (segDur <= 0.0001) continue;

            var activeKey = BuildStateHash(annotations, notes, mid, slot.Duration);
            if (!renderedCache.TryGetValue(activeKey, out var pngName))
            {
                pngName = $"ov_{renderedCache.Count}.png";
                var bytes = AnnotationSceneRenderer.RenderToPngBytes(annotations, notes, mid, slot.Duration, width, height);
                await File.WriteAllBytesAsync(Path.Combine(directory, pngName), bytes, ct).ConfigureAwait(false);
                renderedCache[activeKey] = pngName;
            }

            concat.AppendLine($"file '{pngName}'");
            concat.AppendLine($"option framerate {fps.ToString("G6", CultureInfo.InvariantCulture)}");
            concat.AppendLine($"duration {segDur.ToString("G17", CultureInfo.InvariantCulture)}");
            lastFile = pngName;
        }

        if (lastFile is null) return null;
        concat.AppendLine($"file '{lastFile}'");
        concat.AppendLine($"option framerate {fps.ToString("G6", CultureInfo.InvariantCulture)}");

        var trackPath = Path.Combine(directory, "track.ffconcat");
        await File.WriteAllTextAsync(trackPath, concat.ToString(), ct).ConfigureAwait(false);
        return trackPath;
    }

    private static string BuildStateHash(
        IReadOnlyList<AnnotationItem> annotations,
        IReadOnlyList<FeedbackNote> notes,
        double time,
        double duration)
    {
        var sb = new StringBuilder();
        foreach (var a in annotations)
            if (a.IsVisibleAt(time)) sb.Append(a.Id).Append('|');
        foreach (var n in notes)
            if (n.IsVisibleAt(time, duration)) sb.Append('N').Append(n.Id).Append('|');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string BuildAtempoChain(double rate)
    {
        var factors = new List<double>();
        var r = rate;
        while (r < 0.5) { factors.Add(0.5); r /= 0.5; }
        while (r > 2.0) { factors.Add(2.0); r /= 2.0; }
        factors.Add(r);
        return string.Join(",", factors.Select(f => $"atempo={f.ToString("G6", CultureInfo.InvariantCulture)}"));
    }

    private static async Task<bool> ProbeEncoderWorksAsync(string ffmpegPath, string encoder, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("lavfi");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("color=c=black:s=256x256:d=0.1");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add(encoder);
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("null");
            psi.ArgumentList.Add("-");

            using var proc = Process.Start(psi);
            if (proc is null) return false;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task AppendFilterComplexArgsAsync(
        List<string> args,
        IReadOnlyList<string> graph,
        string filterScriptPath,
        CancellationToken ct)
    {
        var inlineGraph = string.Join(";", graph);
        if (inlineGraph.Length <= 6000)
        {
            args.AddRange(["-filter_complex", inlineGraph]);
            return;
        }

        await File.WriteAllTextAsync(filterScriptPath, string.Join(";\n", graph), ct).ConfigureAwait(false);
        var fileFlag = await ResolveFilterComplexFileFlagAsync(ct).ConfigureAwait(false);
        args.AddRange([fileFlag, filterScriptPath]);
    }

    private async Task<string> ResolveFilterComplexFileFlagAsync(CancellationToken ct)
    {
        if (_cachedFilterComplexFileFlag is not null) return _cachedFilterComplexFileFlag;

        var ffmpegPath = NativeLibraryResolver.ResolveExecutable("ffmpeg");
        var probeFile = Path.Combine(Path.GetTempPath(), $"ff-fc-probe-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(probeFile, "[0:v]null[v]", ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("lavfi");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("color=c=black:s=16x16:d=0.04");
            psi.ArgumentList.Add("-/filter_complex");
            psi.ArgumentList.Add(probeFile);
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("[v]");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("null");
            psi.ArgumentList.Add("-");

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                if (proc.ExitCode == 0)
                {
                    _cachedFilterComplexFileFlag = "-/filter_complex";
                    return _cachedFilterComplexFileFlag;
                }
            }
        }
        catch { }
        finally
        {
            TryDelete(probeFile);
        }

        _cachedFilterComplexFileFlag = "-filter_complex_script";
        return _cachedFilterComplexFileFlag;
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private static void TryDeleteDirectory(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
