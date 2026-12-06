using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FrameForge.Core.Models;

namespace FrameForge.Media.Probe;

/// <summary>
/// Fast, off-UI-thread media inspection via ffprobe (exact rational FPS, codecs, rotation, audio tracks).
/// </summary>
public static class FfprobeService
{
    public static async Task<MediaMetadata> AnalyzeAsync(string filePath, CancellationToken ct = default)
    {
        var ffprobePath = NativeLibraryResolver.ResolveExecutable("ffprobe");
        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("quiet");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(filePath);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"ffprobe falló para '{filePath}': {stderr.Trim()}");

        return ParseFfprobeJson(stdout);
    }

    public static MediaMetadata ParseFfprobeJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var warnings = new List<string>();

        string? formatName = null;
        double duration = 0;
        long? bitRate = null;

        if (root.TryGetProperty("format", out var formatEl))
        {
            if (formatEl.TryGetProperty("format_name", out var fn)) formatName = fn.GetString();
            if (formatEl.TryGetProperty("duration", out var dEl) &&
                double.TryParse(dEl.GetString(), CultureInfo.InvariantCulture, out var d))
                duration = d;
            if (formatEl.TryGetProperty("bit_rate", out var brEl) &&
                long.TryParse(brEl.GetString(), CultureInfo.InvariantCulture, out var br))
                bitRate = br;
        }

        int width = 0, height = 0, rotation = 0, audioTracks = 0;
        string? videoCodec = null, audioCodec = null, pixFmt = null;
        var fps = FrameRate.Default;

        if (root.TryGetProperty("streams", out var streamsEl) && streamsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streamsEl.EnumerateArray())
            {
                var codecType = s.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : null;
                if (codecType == "video" && videoCodec is null)
                {
                    videoCodec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() : null;
                    pixFmt = s.TryGetProperty("pix_fmt", out var pf) ? pf.GetString() : null;
                    if (s.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out var w)) width = w;
                    if (s.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out var h)) height = h;

                    var avgRate = s.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() : null;
                    var rRate = s.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null;
                    fps = avgRate is not null && avgRate != "0/0"
                        ? FrameRate.ParseRational(avgRate)
                        : FrameRate.ParseRational(rRate);

                    if (duration <= 0 && s.TryGetProperty("duration", out var sd) &&
                        double.TryParse(sd.GetString(), CultureInfo.InvariantCulture, out var sDur))
                        duration = sDur;

                    if (s.TryGetProperty("side_data_list", out var sideList) && sideList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sdItem in sideList.EnumerateArray())
                        {
                            if (sdItem.TryGetProperty("rotation", out var rotEl) && rotEl.TryGetInt32(out var rot))
                                rotation = rot;
                        }
                    }

                    if (Math.Abs(rotation) == 90 || Math.Abs(rotation) == 270)
                        (width, height) = (height, width);
                }
                else if (codecType == "audio")
                {
                    audioTracks++;
                    audioCodec ??= s.TryGetProperty("codec_name", out var acn) ? acn.GetString() : null;
                }
            }
        }

        if (width >= 3840)
            warnings.Add("Vídeo 4K+: puedes generar un proxy fluido si notas latencia al buscar rápido.");
        if (pixFmt?.Contains("10") == true)
            warnings.Add($"Formato de color de 10 bits ({pixFmt}); la decodificación nativa libmpv lo reproduce directamente.");

        return new MediaMetadata(
            formatName,
            duration,
            fps,
            width,
            height,
            videoCodec,
            audioCodec,
            audioTracks,
            bitRate,
            pixFmt,
            rotation,
            warnings);
    }
}
