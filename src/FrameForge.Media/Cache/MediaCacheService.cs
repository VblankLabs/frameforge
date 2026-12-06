using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FrameForge.Rendering.Timeline;
using SkiaSharp;

namespace FrameForge.Media.Cache;

/// <summary>
/// Background generator for audio waveform peaks, filmstrip keyframes, and optional
/// GPU-accelerated Smart Proxies for ultra-heavy 4K/8K footage.
/// </summary>
public sealed class MediaCacheService
{
    private readonly string _cacheRoot;

    public MediaCacheService(string? cacheRoot = null)
    {
        _cacheRoot = cacheRoot
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameForge", "Cache");
        Directory.CreateDirectory(_cacheRoot);
    }

    public long GetCacheSizeBytes()
    {
        if (!Directory.Exists(_cacheRoot)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(_cacheRoot, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; } catch { }
        }
        return total;
    }

    public void ClearCache()
    {
        if (!Directory.Exists(_cacheRoot)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(_cacheRoot))
        {
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                else File.Delete(entry);
            }
            catch { }
        }
    }

    /// <summary>
    /// Evicts oldest cached items (waveforms, thumbnails, proxies) once cache exceeds maxBytes (default 2 GB).
    /// </summary>
    public void PruneCacheLru(long maxBytes = 2L * 1024 * 1024 * 1024)
    {
        if (!Directory.Exists(_cacheRoot)) return;
        try
        {
            var entries = new List<(string Path, bool IsDir, long Size, DateTime LastAccess)>();
            long total = 0;

            foreach (var dir in Directory.EnumerateDirectories(_cacheRoot))
            {
                long dirSize = 0;
                DateTime latest = Directory.GetLastWriteTimeUtc(dir);
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var fi = new FileInfo(f);
                    dirSize += fi.Length;
                    if (fi.LastWriteTimeUtc > latest) latest = fi.LastWriteTimeUtc;
                }
                entries.Add((dir, true, dirSize, latest));
                total += dirSize;
            }

            foreach (var file in Directory.EnumerateFiles(_cacheRoot))
            {
                var fi = new FileInfo(file);
                entries.Add((file, false, fi.Length, fi.LastWriteTimeUtc));
                total += fi.Length;
            }

            if (total <= maxBytes) return;

            foreach (var item in entries.OrderBy(e => e.LastAccess))
            {
                if (total <= maxBytes) break;
                try
                {
                    if (item.IsDir) Directory.Delete(item.Path, recursive: true);
                    else File.Delete(item.Path);
                    total -= item.Size;
                }
                catch { }
            }
        }
        catch { }
    }

    public async Task<WaveformData?> ExtractWaveformAsync(
        string filePath,
        double duration,
        int bucketCount = 1200,
        CancellationToken ct = default)
    {
        if (duration <= 0 || !File.Exists(filePath)) return null;

        var cacheKey = ComputeFileKey(filePath, $"wf_{bucketCount}");
        var cachePath = Path.Combine(_cacheRoot, $"{cacheKey}.wf");
        if (File.Exists(cachePath))
        {
            var cached = await TryReadWaveformCacheAsync(cachePath, duration, ct).ConfigureAwait(false);
            if (cached is not null) return cached;
        }

        var sampleRate = Math.Clamp((int)Math.Ceiling(bucketCount * 40 / Math.Max(1.0, duration)), 2000, 8000);
        var ffmpeg = NativeLibraryResolver.ResolveExecutable("ffmpeg");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(filePath);
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add(sampleRate.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("s16le");
        psi.ArgumentList.Add("pipe:1");

        using var proc = Process.Start(psi);
        if (proc is null) return null;
        using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });

        await using var ms = new MemoryStream();
        await proc.StandardOutput.BaseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);

        var bytes = ms.ToArray();
        var totalSamples = bytes.Length / 2;
        if (totalSamples == 0) return null;

        var actualBuckets = Math.Min(bucketCount, totalSamples);
        var minPeaks = new float[actualBuckets];
        var maxPeaks = new float[actualBuckets];
        var samplesPerBucket = (double)totalSamples / actualBuckets;

        for (var b = 0; b < actualBuckets; b++)
        {
            var startIdx = (int)(b * samplesPerBucket);
            var endIdx = Math.Min(totalSamples, (int)((b + 1) * samplesPerBucket));
            short minS = 0, maxS = 0;
            for (var i = startIdx; i < endIdx; i++)
            {
                var sample = BitConverter.ToInt16(bytes, i * 2);
                if (sample < minS) minS = sample;
                if (sample > maxS) maxS = sample;
            }
            minPeaks[b] = minS / 32768f;
            maxPeaks[b] = maxS / 32767f;
        }

        await WriteWaveformCacheAsync(cachePath, minPeaks, maxPeaks, ct).ConfigureAwait(false);
        return new WaveformData(minPeaks, maxPeaks, duration);
    }

    public async Task<IReadOnlyList<FilmstripFrame>> ExtractFilmstripAsync(
        string filePath,
        double duration,
        int targetCount = 24,
        CancellationToken ct = default)
    {
        if (duration <= 0 || !File.Exists(filePath)) return Array.Empty<FilmstripFrame>();

        var cacheDir = Path.Combine(_cacheRoot, ComputeFileKey(filePath, $"fs_{targetCount}"));
        Directory.CreateDirectory(cacheDir);

        var existing = Directory.GetFiles(cacheDir, "thumb_*.jpg").OrderBy(f => f).ToList();
        if (existing.Count == 0)
        {
            var interval = Math.Max(0.25, duration / Math.Max(1, targetCount));
            var fpsFilter = (1.0 / interval).ToString("G6", CultureInfo.InvariantCulture);
            var ffmpeg = NativeLibraryResolver.ResolveExecutable("ffmpeg");
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-skip_frame");
            psi.ArgumentList.Add("nokey");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add($"fps={fpsFilter},scale=120:-1");
            psi.ArgumentList.Add("-q:v");
            psi.ArgumentList.Add("6");
            psi.ArgumentList.Add(Path.Combine(cacheDir, "thumb_%04d.jpg"));

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            existing = Directory.GetFiles(cacheDir, "thumb_*.jpg").OrderBy(f => f).ToList();
        }

        var frames = new List<FilmstripFrame>(existing.Count);
        var step = existing.Count > 1 ? duration / existing.Count : 0;
        for (var i = 0; i < existing.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var bmp = SKBitmap.Decode(existing[i]);
            if (bmp is not null)
                frames.Add(new FilmstripFrame(i * step, bmp));
        }

        return frames;
    }

    public async Task<string> CreateSmartProxyAsync(
        string sourceFilePath,
        Export.FfmpegJobQueue jobQueue,
        Action<double>? onProgress = null,
        CancellationToken ct = default)
    {
        var key = ComputeFileKey(sourceFilePath, "proxy_1080p_shortgop");
        var proxyPath = Path.Combine(_cacheRoot, $"{key}.mp4");
        if (File.Exists(proxyPath) && new FileInfo(proxyPath).Length > 0)
            return proxyPath;

        var tempPath = $"{proxyPath}.{Guid.NewGuid():N}.tmp.mp4";
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-i", sourceFilePath,
            "-vf", "scale='min(1280,iw)':-2",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "23",
            "-g", "15", "-keyint_min", "15", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k",
            "-movflags", "+faststart",
            tempPath
        };

        try
        {
            await jobQueue.RunAsync(args, onProgress, ct).ConfigureAwait(false);
            File.Move(tempPath, proxyPath, overwrite: true);
            return proxyPath;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static string ComputeFileKey(string filePath, string suffix)
    {
        var fi = new FileInfo(filePath);
        var raw = $"{fi.FullName}\0{fi.Length}\0{fi.LastWriteTimeUtc.Ticks}\0{suffix}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..24];
    }

    private static async Task WriteWaveformCacheAsync(string path, float[] min, float[] max, CancellationToken ct)
    {
        var buf = new byte[4 + min.Length * 8];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), min.Length);
        Buffer.BlockCopy(min, 0, buf, 4, min.Length * 4);
        Buffer.BlockCopy(max, 0, buf, 4 + min.Length * 4, max.Length * 4);
        await File.WriteAllBytesAsync(path, buf, ct).ConfigureAwait(false);
    }

    private static async Task<WaveformData?> TryReadWaveformCacheAsync(string path, double duration, CancellationToken ct)
    {
        try
        {
            var buf = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            if (buf.Length < 4) return null;
            var count = BitConverter.ToInt32(buf, 0);
            if (count <= 0 || buf.Length != 4 + count * 8) return null;
            var min = new float[count];
            var max = new float[count];
            Buffer.BlockCopy(buf, 4, min, 0, count * 4);
            Buffer.BlockCopy(buf, 4 + count * 4, max, 0, count * 4);
            return new WaveformData(min, max, duration);
        }
        catch
        {
            return null;
        }
    }
}
