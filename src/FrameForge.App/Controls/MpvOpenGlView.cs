using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using FrameForge.Media.Mpv;

namespace FrameForge.App.Controls;

/// <summary>
/// GPU-accelerated OpenGL video surface backed by libmpv mpv_render_context.
/// Renders inside Avalonia's visual tree so SkiaSharp vector annotations, selection handles,
/// and docked UI panels composite cleanly over video with zero HWND airspace issues.
/// </summary>
public sealed class MpvOpenGlView : OpenGlControlBase
{
    private MpvPlayerInstance? _player;
    private GlInterface? _gl;
    private int _renderScheduled;

    public MpvPlayerInstance? Player
    {
        get => _player;
        set
        {
            if (ReferenceEquals(_player, value)) return;
            if (_player is not null)
                _player.FrameReady -= OnMpvFrameReady;

            _player = value;
            if (_player is not null)
            {
                _player.FrameReady += OnMpvFrameReady;
                if (_gl is not null && !_player.IsRenderReady)
                {
                    try { _player.InitializeOpenGl(_gl.GetProcAddress); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[FrameForge] Deferred OpenGL libmpv init error: {ex.Message}"); }
                }
            }

            RequestNextFrameRendering();
        }
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        _gl = gl;
        try
        {
            _player?.InitializeOpenGl(gl.GetProcAddress);
            RequestNextFrameRendering();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FrameForge] OpenGL libmpv init error: {ex.Message}");
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _gl = null;
        _player?.DeinitializeOpenGl();
        base.OnOpenGlDeinit(gl);
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        Interlocked.Exchange(ref _renderScheduled, 0);
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var pixelW = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
        var pixelH = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));

        if (_player is { IsRenderReady: true })
        {
            _player.RenderToFramebuffer(fb, pixelW, pixelH);
        }
        else
        {
            gl.Viewport(0, 0, pixelW, pixelH);
            gl.ClearColor(0.03f, 0.04f, 0.06f, 1.0f);
            gl.Clear(GlConsts.GL_COLOR_BUFFER_BIT);
        }
    }

    private void OnMpvFrameReady()
    {
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 1) return;
        Dispatcher.UIThread.Post(RequestNextFrameRendering, DispatcherPriority.Render);
    }
}
