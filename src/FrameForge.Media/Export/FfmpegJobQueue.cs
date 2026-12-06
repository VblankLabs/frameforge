using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FrameForge.Media.Export;

/// <summary>
/// Serialized FFmpeg job queue with real-time progress reporting (-progress pipe:1),
/// instant cancellation, stall watchdog (3 min no progress), and clean shutdown of child processes.
/// </summary>
public sealed class FfmpegJobQueue : IDisposable
{
    private readonly SemaphoreSlim _queueGate = new(1, 1);
    private readonly ConcurrentDictionary<int, Process> _activeProcesses = new();
    private bool _shuttingDown;

    public async Task RunAsync(
        IReadOnlyList<string> args,
        Action<double>? onProgressSeconds = null,
        CancellationToken ct = default)
    {
        if (_shuttingDown) throw new OperationCanceledException("Aplicación cerrándose.");

        await _queueGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_shuttingDown || ct.IsCancellationRequested)
                throw new OperationCanceledException("Operación cancelada.");

            var ffmpegPath = NativeLibraryResolver.ResolveExecutable("ffmpeg");
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-progress");
            psi.ArgumentList.Add("pipe:1");
            psi.ArgumentList.Add("-nostats");
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("No se pudo iniciar FFmpeg.");

            _activeProcesses[process.Id] = process;
            var stderr = new StringBuilder();
            var lastProgressTicks = DateTime.UtcNow.Ticks;
            var stalled = false;

            using var reg = ct.Register(() => TryKill(process));
            using var watchdog = new Timer(_ =>
            {
                var elapsed = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref lastProgressTicks));
                if (elapsed > TimeSpan.FromMinutes(3))
                {
                    stalled = true;
                    TryKill(process);
                }
            }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

            var stdoutTask = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                        long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
                    {
                        Interlocked.Exchange(ref lastProgressTicks, DateTime.UtcNow.Ticks);
                        onProgressSeconds?.Invoke(us / 1_000_000.0);
                    }
                    else if (line.StartsWith("progress=", StringComparison.Ordinal))
                    {
                        Interlocked.Exchange(ref lastProgressTicks, DateTime.UtcNow.Ticks);
                    }
                }
            }, CancellationToken.None);

            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                {
                    if (stderr.Length > 8000) stderr.Remove(0, 4000);
                    stderr.AppendLine(line);
                }
            }, CancellationToken.None);

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            _activeProcesses.TryRemove(process.Id, out _);

            if (stalled) throw new TimeoutException("FFmpeg lleva 3 minutos sin informar progreso.");
            if (ct.IsCancellationRequested || _shuttingDown) throw new OperationCanceledException("Operación cancelada.");
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg terminó con código {process.ExitCode}: {stderr.ToString().Trim()}");
        }
        finally
        {
            _queueGate.Release();
        }
    }

    public void StopAll()
    {
        _shuttingDown = true;
        foreach (var kv in _activeProcesses)
            TryKill(kv.Value);
    }

    public void Dispose()
    {
        StopAll();
        _queueGate.Dispose();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { }
    }
}
