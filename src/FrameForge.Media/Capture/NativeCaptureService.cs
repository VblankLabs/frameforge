using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FrameForge.Media.Capture;

public enum CaptureSourceKind
{
    Screen,
    Camera
}

public sealed record CaptureDeviceInfo(string Id, string DisplayName, CaptureSourceKind Kind);

/// <summary>
/// Crash-resilient native screen and webcam recording via FFmpeg directly to disk (MKV/MP4),
/// avoiding in-memory browser Blob accumulation.
/// </summary>
public sealed class NativeCaptureService : IDisposable
{
    private Process? _recordingProcess;
    private string? _activeOutputPath;
    private DateTimeOffset _startedAt;

    public bool IsRecording => _recordingProcess is { HasExited: false };
    public TimeSpan Elapsed => IsRecording ? DateTimeOffset.UtcNow - _startedAt : TimeSpan.Zero;

    public async Task<IReadOnlyList<CaptureDeviceInfo>> ListCameraDevicesAsync(CancellationToken ct = default)
    {
        var devices = new List<CaptureDeviceInfo>();
        if (!OperatingSystem.IsWindows())
            return [new CaptureDeviceInfo("0", "Cámara predeterminada", CaptureSourceKind.Camera)];

        var ffmpeg = NativeLibraryResolver.ResolveExecutable("ffmpeg");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-list_devices");
        psi.ArgumentList.Add("true");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("dshow");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add("dummy");

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return devices;
            var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var matches = Regex.Matches(stderr, "\"([^\"]+)\"\\s*\\(video\\)");
            foreach (Match m in matches)
            {
                var name = m.Groups[1].Value;
                devices.Add(new CaptureDeviceInfo(name, name, CaptureSourceKind.Camera));
            }
        }
        catch { }

        return devices;
    }

    public Task StartRecordingAsync(
        CaptureSourceKind kind,
        string outputDirectory,
        string? deviceName = null,
        string? audioDeviceName = null,
        bool includeAudio = false,
        int fps = 30)
    {
        if (IsRecording) throw new InvalidOperationException("Ya hay una grabación activa.");

        Directory.CreateDirectory(outputDirectory);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var prefix = kind == CaptureSourceKind.Screen ? "pantalla" : "camara";
        _activeOutputPath = Path.Combine(outputDirectory, $"frameforge-{prefix}-{stamp}.mkv");

        var ffmpeg = NativeLibraryResolver.ResolveExecutable("ffmpeg");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");

        if (kind == CaptureSourceKind.Screen)
        {
            if (OperatingSystem.IsWindows())
            {
                psi.ArgumentList.AddRange(["-f", "gdigrab", "-framerate", fps.ToString(), "-i", "desktop"]);
            }
            else if (OperatingSystem.IsMacOS())
            {
                psi.ArgumentList.AddRange(["-f", "avfoundation", "-framerate", fps.ToString(), "-i", "1:none"]);
            }
            else
            {
                psi.ArgumentList.AddRange(["-f", "x11grab", "-framerate", fps.ToString(), "-i", ":0.0"]);
            }
        }
        else
        {
            if (OperatingSystem.IsWindows())
            {
                var input = includeAudio && !string.IsNullOrWhiteSpace(audioDeviceName)
                    ? $"video={deviceName}:audio={audioDeviceName}"
                    : $"video={deviceName}";
                psi.ArgumentList.AddRange(["-f", "dshow", "-i", input]);
            }
            else if (OperatingSystem.IsMacOS())
            {
                psi.ArgumentList.AddRange(["-f", "avfoundation", "-framerate", fps.ToString(), "-i", "0:0"]);
            }
            else
            {
                psi.ArgumentList.AddRange(["-f", "v4l2", "-i", "/dev/video0"]);
            }
        }

        psi.ArgumentList.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-crf", "22", "-pix_fmt", "yuv420p"]);
        if (includeAudio && kind == CaptureSourceKind.Camera)
            psi.ArgumentList.AddRange(["-c:a", "aac", "-b:a", "128k"]);
        psi.ArgumentList.Add(_activeOutputPath);

        _recordingProcess = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar la grabación con FFmpeg.");
        _startedAt = DateTimeOffset.UtcNow;
        return Task.CompletedTask;
    }

    public async Task<string?> StopRecordingAsync()
    {
        var proc = _recordingProcess;
        var path = _activeOutputPath;
        _recordingProcess = null;
        _activeOutputPath = null;

        if (proc is null) return null;

        try
        {
            if (!proc.HasExited)
            {
                // Graceful FFmpeg stop so MKV/MP4 header finalizes cleanly
                await proc.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
                await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                catch { proc.Kill(entireProcessTree: true); }
            }
        }
        catch
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        }
        finally
        {
            proc.Dispose();
        }

        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) && new FileInfo(path).Length > 0
            ? path
            : null;
    }

    public void Dispose()
    {
        if (IsRecording)
        {
            try { _recordingProcess?.Kill(entireProcessTree: true); } catch { }
        }
        _recordingProcess?.Dispose();
    }
}

internal static class ArgumentListExtensions
{
    public static void AddRange(this System.Collections.ObjectModel.Collection<string> list, IEnumerable<string> items)
    {
        foreach (var item in items) list.Add(item);
    }
}
