using System.Collections.Concurrent;
using System.Diagnostics;
using FrameForge.Core.Models;
using Silk.NET.OpenAL;

namespace FrameForge.Media.Audio;

public interface IAudioMarkerEngine : IDisposable
{
    Task PreloadAsync(string filePath, CancellationToken ct = default);
    void Play(ViewerSide owner, string filePath, double volume, double playbackRate = 1.0);
    void StopAll(ViewerSide owner);
    void StopAll();
}

/// <summary>
/// Cross-platform low-latency polyphonic audio engine built on OpenAL Soft (Silk.NET.OpenAL).
/// Decodes any audio format (MP3/WAV/AAC/OGG/FLAC) to 48kHz stereo PCM via FFmpeg once and caches ALBuffers.
/// </summary>
public sealed class OpenAlAudioEngine : IAudioMarkerEngine
{
    private readonly AL? _al;
    private readonly ALContext? _alc;
    private readonly nint _device;
    private readonly nint _context;
    private readonly object _alLock = new();
    private readonly ConcurrentDictionary<string, uint> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ViewerSide, List<uint>> _sources = new()
    {
        [ViewerSide.Left] = [],
        [ViewerSide.Right] = []
    };
    private bool _disposed;

    public bool IsAvailable { get; }

    public OpenAlAudioEngine()
    {
        try
        {
            _alc = ALContext.GetApi(soft: true);
            _al = AL.GetApi(soft: true);
            unsafe
            {
                var dev = _alc.OpenDevice(string.Empty);
                if (dev == null) return;
                var ctx = _alc.CreateContext(dev, null);
                if (ctx == null) return;
                _alc.MakeContextCurrent(ctx);
                _device = (nint)dev;
                _context = (nint)ctx;
            }
            IsAvailable = true;
        }
        catch
        {
            IsAvailable = false;
        }
    }

    public async Task PreloadAsync(string filePath, CancellationToken ct = default)
    {
        if (!IsAvailable || _disposed || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        if (_buffers.ContainsKey(filePath)) return;

        var pcm = await DecodeToStereoPcm48kAsync(filePath, ct).ConfigureAwait(false);
        if (pcm.Length == 0 || _disposed) return;

        lock (_alLock)
        {
            if (_disposed || _al is null || _buffers.ContainsKey(filePath)) return;
            _buffers[filePath] = UploadPcmBuffer(_al, pcm);
        }
    }

    private static unsafe uint UploadPcmBuffer(AL al, byte[] pcm)
    {
        var buffer = al.GenBuffer();
        fixed (byte* ptr = pcm)
        {
            al.BufferData(buffer, BufferFormat.Stereo16, ptr, pcm.Length, 48000);
        }
        return buffer;
    }

    public void Play(ViewerSide owner, string filePath, double volume, double playbackRate = 1.0)
    {
        if (!IsAvailable || _disposed || _al is null) return;
        if (!_buffers.TryGetValue(filePath, out var buffer))
        {
            _ = PreloadAsync(filePath);
            return;
        }

        lock (_alLock)
        {
            if (_disposed) return;
            var pool = _sources[owner];
            uint source = 0;

            foreach (var s in pool)
            {
                _al.GetSourceProperty(s, GetSourceInteger.SourceState, out var state);
                if (state != (int)SourceState.Playing)
                {
                    source = s;
                    break;
                }
            }

            if (source == 0)
            {
                if (pool.Count < 12)
                {
                    source = _al.GenSource();
                    pool.Add(source);
                }
                else
                {
                    source = pool[0];
                    _al.SourceStop(source);
                }
            }

            _al.SetSourceProperty(source, SourceInteger.Buffer, (int)buffer);
            _al.SetSourceProperty(source, SourceFloat.Gain, (float)Math.Clamp(volume, 0.0, 1.5));
            _al.SetSourceProperty(source, SourceFloat.Pitch, (float)Math.Clamp(playbackRate, 0.25, 4.0));
            _al.SourcePlay(source);
        }
    }

    public void StopAll(ViewerSide owner)
    {
        if (!IsAvailable || _disposed || _al is null) return;
        lock (_alLock)
        {
            if (_disposed) return;
            foreach (var s in _sources[owner])
                _al.SourceStop(s);
        }
    }

    public void StopAll()
    {
        StopAll(ViewerSide.Left);
        StopAll(ViewerSide.Right);
    }

    private static async Task<byte[]> DecodeToStereoPcm48kAsync(string filePath, CancellationToken ct)
    {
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
        psi.ArgumentList.Add("2");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("48000");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("s16le");
        psi.ArgumentList.Add("pipe:1");

        using var proc = Process.Start(psi);
        if (proc is null) return Array.Empty<byte>();
        using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });

        await using var ms = new MemoryStream();
        await proc.StandardOutput.BaseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!IsAvailable) return;

        lock (_alLock)
        {
            if (_al is not null)
            {
                foreach (var pool in _sources.Values)
                {
                    foreach (var s in pool)
                    {
                        _al.SourceStop(s);
                        _al.DeleteSource(s);
                    }
                    pool.Clear();
                }
                foreach (var b in _buffers.Values)
                    _al.DeleteBuffer(b);
                _buffers.Clear();
            }

            if (_alc is not null)
            {
                unsafe
                {
                    _alc.MakeContextCurrent(null);
                    if (_context != nint.Zero) _alc.DestroyContext((Context*)_context);
                    if (_device != nint.Zero) _alc.CloseDevice((Device*)_device);
                }
            }
        }
    }
}
