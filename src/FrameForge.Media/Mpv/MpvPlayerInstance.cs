using System.Runtime.InteropServices;

namespace FrameForge.Media.Mpv;

/// <summary>
/// Thread-safe, GPU-accelerated libmpv player instance supporting OpenGL FBO rendering
/// inside Avalonia's OpenGlControlBase (zero HWND airspace issues, full codec support, exact frame stepping).
/// </summary>
public sealed unsafe class MpvPlayerInstance : IDisposable
{
    private readonly object _lock = new();
    private nint _mpvHandle;
    private nint _renderContext;
    private MpvGetProcAddressDelegate? _getProcAddressDelegate;
    private MpvRenderUpdateCallbackDelegate? _renderUpdateDelegate;
    private MpvWakeupCallbackDelegate? _wakeupDelegate;
    private CancellationTokenSource? _eventLoopCts;
    private Task? _eventLoopTask;
    private volatile bool _disposed;

    // Non-blocking latest-wins async seek coalescer (keeps UI at 120Hz while scrubbing 4K/60fps)
    private const ulong SeekReplyTag = 0x5EE40001;
    private bool _seekInFlight;
    private double? _pendingSeekTime;
    private bool _pendingSeekFast;
    private long _lastSeekSentTicks;

    // Defer loadfile until mpv_render_context exists (vo=libmpv drops video if loaded before render context!)
    private string? _deferredFilePath;
    private double? _deferredInitialSeek;

    public bool IsInitialized => _mpvHandle != nint.Zero;
    public bool IsRenderReady => _renderContext != nint.Zero;
    public bool IsSeeking => _seekInFlight || _pendingSeekTime.HasValue;
    public double CurrentTime { get; private set; }
    public double Duration { get; private set; }
    public bool IsPaused { get; private set; } = true;
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public double ContainerFps { get; private set; } = 30.0;

    public event Action? FrameReady;
    public event Action<double>? TimeChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PauseChanged;
    public event Action<int, int>? VideoSizeChanged;
    public event Action? FileLoaded;

    public MpvPlayerInstance()
    {
        NativeLibraryResolver.Initialize();
        _mpvHandle = LibMpvNative.mpv_create();
        if (_mpvHandle == nint.Zero)
            throw new InvalidOperationException("No se pudo crear la instancia de libmpv.");

        // Editor-grade defaults: GPU decode, fast non-blocking hr-seek, keep last frame open, no OSD clutter
        LibMpvNative.SetOptionString(_mpvHandle, "vo", "libmpv");
        LibMpvNative.SetOptionString(_mpvHandle, "hwdec", "auto-safe");
        LibMpvNative.SetOptionString(_mpvHandle, "hr-seek", "yes");
        LibMpvNative.SetOptionString(_mpvHandle, "hr-seek-framedrop", "yes");
        LibMpvNative.SetOptionString(_mpvHandle, "vd-lavc-fast", "yes");
        LibMpvNative.SetOptionString(_mpvHandle, "vd-lavc-threads", "0");
        LibMpvNative.SetOptionString(_mpvHandle, "keep-open", "yes");
        LibMpvNative.SetOptionString(_mpvHandle, "osd-level", "0");
        LibMpvNative.SetOptionString(_mpvHandle, "osc", "no");
        LibMpvNative.SetOptionString(_mpvHandle, "input-default-bindings", "no");
        LibMpvNative.SetOptionString(_mpvHandle, "input-vo-keyboard", "no");
        LibMpvNative.SetOptionString(_mpvHandle, "pause", "yes");
        LibMpvNative.SetOptionString(_mpvHandle, "demuxer-max-bytes", "256MiB");
        LibMpvNative.SetOptionString(_mpvHandle, "demuxer-max-back-bytes", "128MiB");

        var err = LibMpvNative.mpv_initialize(_mpvHandle);
        if (err < 0)
        {
            LibMpvNative.mpv_terminate_destroy(_mpvHandle);
            _mpvHandle = nint.Zero;
            throw new InvalidOperationException($"Error inicializando libmpv: {LibMpvNative.GetErrorString(err)}");
        }

        LibMpvNative.ObserveProperty(_mpvHandle, 1, "time-pos", MpvFormat.Double);
        LibMpvNative.ObserveProperty(_mpvHandle, 2, "duration", MpvFormat.Double);
        LibMpvNative.ObserveProperty(_mpvHandle, 3, "pause", MpvFormat.Flag);
        LibMpvNative.ObserveProperty(_mpvHandle, 4, "dwidth", MpvFormat.Int64);
        LibMpvNative.ObserveProperty(_mpvHandle, 5, "dheight", MpvFormat.Int64);
        LibMpvNative.ObserveProperty(_mpvHandle, 6, "container-fps", MpvFormat.Double);

        StartEventLoop();
    }

    public void InitializeOpenGl(Func<string, nint> getProcAddress)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero || _renderContext != nint.Zero) return;

            _getProcAddressDelegate = (_, name) => getProcAddress(name);
            _renderUpdateDelegate = _ => FrameReady?.Invoke();

            var apiTypeBytes = System.Text.Encoding.ASCII.GetBytes("opengl\0");
            var initParams = new MpvOpenGlInitParams
            {
                GetProcAddress = Marshal.GetFunctionPointerForDelegate(_getProcAddressDelegate),
                GetProcAddressCtx = nint.Zero
            };
            var advancedControl = 0;

            fixed (byte* apiPtr = apiTypeBytes)
            {
                var parameters = stackalloc MpvRenderParam[4];
                parameters[0] = new MpvRenderParam { Type = MpvRenderParamType.ApiType, Data = (nint)apiPtr };
                parameters[1] = new MpvRenderParam { Type = MpvRenderParamType.OpenGlInitParams, Data = (nint)(&initParams) };
                parameters[2] = new MpvRenderParam { Type = MpvRenderParamType.AdvancedControl, Data = (nint)(&advancedControl) };
                parameters[3] = new MpvRenderParam { Type = MpvRenderParamType.Invalid, Data = nint.Zero };

                var err = LibMpvNative.mpv_render_context_create(out _renderContext, _mpvHandle, parameters);
                if (err < 0)
                    throw new InvalidOperationException($"Error creando mpv_render_context OpenGL: {LibMpvNative.GetErrorString(err)}");

                LibMpvNative.mpv_render_context_set_update_callback(
                    _renderContext,
                    Marshal.GetFunctionPointerForDelegate(_renderUpdateDelegate),
                    nint.Zero);

                // Now that vo=libmpv has its OpenGL render context, load any deferred file!
                if (!string.IsNullOrWhiteSpace(_deferredFilePath))
                {
                    var path = _deferredFilePath;
                    _deferredFilePath = null;
                    LibMpvNative.SetPropertyFlag(_mpvHandle, "pause", true);
                    LibMpvNative.CommandAsync(_mpvHandle, 0, "loadfile", path, "replace");
                }
            }
        }
    }

    public void RenderToFramebuffer(int fbo, int width, int height)
    {
        if (_disposed || _renderContext == nint.Zero || width <= 0 || height <= 0) return;

        var fboStruct = new MpvOpenGlFbo { Fbo = fbo, W = width, H = height, InternalFormat = 0 };
        var flipY = 1;
        var blockForTarget = 0;

        var parameters = stackalloc MpvRenderParam[4];
        parameters[0] = new MpvRenderParam { Type = MpvRenderParamType.OpenGlFbo, Data = (nint)(&fboStruct) };
        parameters[1] = new MpvRenderParam { Type = MpvRenderParamType.FlipY, Data = (nint)(&flipY) };
        parameters[2] = new MpvRenderParam { Type = MpvRenderParamType.BlockForTargetTime, Data = (nint)(&blockForTarget) };
        parameters[3] = new MpvRenderParam { Type = MpvRenderParamType.Invalid, Data = nint.Zero };

        LibMpvNative.mpv_render_context_render(_renderContext, parameters);
    }

    public void DeinitializeOpenGl()
    {
        lock (_lock)
        {
            if (_renderContext != nint.Zero)
            {
                LibMpvNative.mpv_render_context_set_update_callback(_renderContext, nint.Zero, nint.Zero);
                LibMpvNative.mpv_render_context_free(_renderContext);
                _renderContext = nint.Zero;
            }
        }
    }

    public void LoadFile(string filePath, double? initialSeekSeconds = null)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            _deferredInitialSeek = initialSeekSeconds;

            if (_renderContext == nint.Zero)
            {
                // Defer until OpenGL render context is attached; otherwise vo=libmpv plays audio-only.
                _deferredFilePath = filePath;
                return;
            }

            _deferredFilePath = null;
            LibMpvNative.SetPropertyFlag(_mpvHandle, "pause", true);
            LibMpvNative.CommandAsync(_mpvHandle, 0, "loadfile", filePath, "replace");
        }
    }

    public void Unload()
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            _deferredFilePath = null;
            _deferredInitialSeek = null;
            LibMpvNative.CommandAsync(_mpvHandle, 0, "stop");
            CurrentTime = 0;
            Duration = 0;
            IsPaused = true;
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero || IsPaused == paused) return;
            LibMpvNative.SetPropertyFlag(_mpvHandle, "pause", paused);
            IsPaused = paused;
        }
    }

    /// <summary>
    /// Non-blocking latest-wins seek. Never stalls the UI thread even during rapid 60fps/4K scrubbing.
    /// Set fastKeyframes=true during high-speed scrub drags, followed by fastKeyframes=false on pointer release.
    /// </summary>
    public void SeekExact(double seconds, bool fastKeyframes = false)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            var target = Math.Max(0, seconds);
            if (Duration > 0) target = Math.Min(Duration, target);
            CurrentTime = target;

            // Safety timeout in case a previous reply never arrived (e.g., file changed)
            var staleInFlight = _seekInFlight && (Environment.TickCount64 - _lastSeekSentTicks > 250);
            if (_seekInFlight && !staleInFlight)
            {
                _pendingSeekTime = target;
                // Exact seek always wins over fast keyframe preview if both are requested
                _pendingSeekFast = fastKeyframes && (_pendingSeekFast || !_pendingSeekTime.HasValue);
                return;
            }

            DispatchSeekLocked(target, fastKeyframes);
        }
    }

    private void DispatchSeekLocked(double target, bool fastKeyframes)
    {
        _seekInFlight = true;
        _pendingSeekTime = null;
        _lastSeekSentTicks = Environment.TickCount64;
        var mode = fastKeyframes ? "absolute+keyframes" : "absolute+exact";
        LibMpvNative.CommandAsync(
            _mpvHandle,
            SeekReplyTag,
            "seek",
            target.ToString("G17", System.Globalization.CultureInfo.InvariantCulture),
            mode);
    }

    private void FlushPendingSeekIfAny()
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            if (_pendingSeekTime is { } next)
            {
                var fast = _pendingSeekFast;
                DispatchSeekLocked(next, fast);
            }
            else
            {
                _seekInFlight = false;
            }
        }
    }

    public void StepFrame(int direction)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            LibMpvNative.CommandAsync(_mpvHandle, 0, direction >= 0 ? "frame-step" : "frame-back-step");
        }
    }

    public void SetVolume(double normalizedVolume)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            LibMpvNative.SetPropertyDouble(_mpvHandle, "volume", Math.Clamp(normalizedVolume, 0.0, 1.5) * 100.0);
        }
    }

    public void SetPlaybackRate(double rate)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            LibMpvNative.SetPropertyDouble(_mpvHandle, "speed", Math.Clamp(rate, 0.1, 16.0));
        }
    }

    public void CaptureVideoScreenshotToFile(string pngPath)
    {
        lock (_lock)
        {
            if (_disposed || _mpvHandle == nint.Zero) return;
            LibMpvNative.Command(_mpvHandle, "screenshot-to-file", pngPath, "video");
        }
    }

    private void StartEventLoop()
    {
        _eventLoopCts = new CancellationTokenSource();
        var token = _eventLoopCts.Token;
        _wakeupDelegate = _ => { };
        LibMpvNative.mpv_set_wakeup_callback(_mpvHandle, Marshal.GetFunctionPointerForDelegate(_wakeupDelegate), nint.Zero);

        _eventLoopTask = Task.Run(() =>
        {
            while (!token.IsCancellationRequested && !_disposed && _mpvHandle != nint.Zero)
            {
                var evPtr = LibMpvNative.mpv_wait_event(_mpvHandle, 0.02);
                if (evPtr == null) continue;
                var ev = *evPtr;
                if (ev.EventId == MpvEventId.None) continue;
                if (ev.EventId == MpvEventId.Shutdown) break;

                if (ev.EventId == MpvEventId.PlaybackRestart ||
                    (ev.EventId == MpvEventId.CommandReply && ev.ReplyUserdata == SeekReplyTag))
                {
                    FlushPendingSeekIfAny();
                }
                else if (ev.EventId == MpvEventId.FileLoaded)
                {
                    if (LibMpvNative.TryGetPropertyDouble(_mpvHandle, "duration", out var d) && double.IsFinite(d))
                    {
                        Duration = d;
                        DurationChanged?.Invoke(d);
                    }
                    if (LibMpvNative.TryGetPropertyDouble(_mpvHandle, "container-fps", out var fps) && fps > 0)
                        ContainerFps = fps;

                    double? initialSeek;
                    lock (_lock)
                    {
                        initialSeek = _deferredInitialSeek;
                        _deferredInitialSeek = null;
                    }
                    if (initialSeek is > 0)
                        SeekExact(initialSeek.Value, fastKeyframes: false);

                    FileLoaded?.Invoke();
                    FrameReady?.Invoke();
                }
                else if (ev.EventId == MpvEventId.PropertyChange && ev.Data != nint.Zero)
                {
                    var prop = *(MpvEventProperty*)ev.Data;
                    if (prop.Data == nint.Zero) continue;

                    switch (ev.ReplyUserdata)
                    {
                        case 1 when prop.Format == MpvFormat.Double:
                            var t = *(double*)prop.Data;
                            if (double.IsFinite(t))
                            {
                                CurrentTime = t;
                                TimeChanged?.Invoke(t);
                            }
                            break;
                        case 2 when prop.Format == MpvFormat.Double:
                            var dur = *(double*)prop.Data;
                            if (double.IsFinite(dur) && dur > 0)
                            {
                                Duration = dur;
                                DurationChanged?.Invoke(dur);
                            }
                            break;
                        case 3 when prop.Format == MpvFormat.Flag:
                            var p = *(int*)prop.Data != 0;
                            IsPaused = p;
                            PauseChanged?.Invoke(p);
                            break;
                        case 4 when prop.Format == MpvFormat.Int64:
                            VideoWidth = (int)*(long*)prop.Data;
                            if (VideoWidth > 0 && VideoHeight > 0) VideoSizeChanged?.Invoke(VideoWidth, VideoHeight);
                            break;
                        case 5 when prop.Format == MpvFormat.Int64:
                            VideoHeight = (int)*(long*)prop.Data;
                            if (VideoWidth > 0 && VideoHeight > 0) VideoSizeChanged?.Invoke(VideoWidth, VideoHeight);
                            break;
                        case 6 when prop.Format == MpvFormat.Double:
                            var fps = *(double*)prop.Data;
                            if (double.IsFinite(fps) && fps > 0) ContainerFps = fps;
                            break;
                    }
                }
            }
        }, token);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _eventLoopCts?.Cancel();

        // Wait for the event loop to exit mpv_wait_event BEFORE destroying the native mpv handle
        try { _eventLoopTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }

        DeinitializeOpenGl();
        lock (_lock)
        {
            if (_mpvHandle != nint.Zero)
            {
                LibMpvNative.mpv_set_wakeup_callback(_mpvHandle, nint.Zero, nint.Zero);
                LibMpvNative.mpv_terminate_destroy(_mpvHandle);
                _mpvHandle = nint.Zero;
            }
        }
        _eventLoopCts?.Dispose();
    }
}
