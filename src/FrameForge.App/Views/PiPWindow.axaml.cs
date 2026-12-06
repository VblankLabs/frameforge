using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FrameForge.App.Localization;
using FrameForge.App.ViewModels;
using FrameForge.Core.Models;
using FrameForge.Media.Mpv;

namespace FrameForge.App.Views;

/// <summary>
/// True standalone always-on-top PiP window sharing the active ProjectDocument and annotations
/// without closing or interrupting the main editing workspace.
/// </summary>
public partial class PiPWindow : Window
{
    private readonly MainWorkspaceViewModel _vm = null!;
    private readonly ViewerSide _side;
    private readonly MpvPlayerInstance? _pipPlayer;
    private readonly DispatcherTimer _syncTimer = new();
    private bool _suppressSeek;
    private bool _isMuted;
    private double _volume = 1.0;

    public PiPWindow()
    {
        InitializeComponent();
    }

    public PiPWindow(MainWorkspaceViewModel vm, ViewerSide side) : this()
    {
        _vm = vm;
        _side = side;
        Title = Loc.F("Win_PipTitle", side == ViewerSide.Left ? "A" : "B");

        var slot = _vm.Document.GetSlot(side);
        _volume = slot.Volume > 0.01 ? slot.Volume : 1.0;
        _isMuted = slot.Volume <= 0.001;
        BtnPipMute.Content = _isMuted ? "🔇" : "🔊";

        if (_vm.IsMpvAvailable && slot.ActivePlaybackPath is { } path && File.Exists(path))
        {
            _pipPlayer = new MpvPlayerInstance();
            _pipPlayer.SetVolume(slot.Volume);
            _pipPlayer.SetPlaybackRate(slot.PlaybackRate);
            // Attach player to MpvOpenGlView first; LoadFile automatically waits for mpv_render_context
            PipVideoView.Player = _pipPlayer;
            _pipPlayer.LoadFile(path, initialSeekSeconds: _vm.GetCurrentTime(side));
        }

        PipOverlay.Side = side;
        PipOverlay.GetDocument = () => _vm.Document;
        PipOverlay.GetZoomPan = () => (1.0, 0.0, 0.0);
        PipOverlay.GetCurrentTime = () => _pipPlayer?.CurrentTime ?? _vm.GetCurrentTime(side);
        PipOverlay.GetActiveTool = () => EditorTool.Cursor;
        PipOverlay.GetSelectedAnnotationIds = () => new HashSet<string>();

        SldPipSeek.Maximum = Math.Max(0.1, slot.Duration);

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _syncTimer.Tick += (_, _) =>
        {
            var t = _pipPlayer?.CurrentTime ?? _vm.GetCurrentTime(_side);
            var dur = _pipPlayer is { Duration: > 0 } ? _pipPlayer.Duration : _vm.Document.GetSlot(_side).Duration;
            TxtTime.Text = $"{t:F2}s / {dur:F2}s";

            _suppressSeek = true;
            if (dur > 0) SldPipSeek.Maximum = dur;
            if (!SldPipSeek.IsPointerOver) SldPipSeek.Value = Math.Clamp(t, 0, SldPipSeek.Maximum);
            _suppressSeek = false;

            PipOverlay.InvalidateVisual();
        };
        _syncTimer.Start();

        KeyDown += OnPipKeyDown;
        Closed += (_, _) =>
        {
            _syncTimer.Stop();
            _pipPlayer?.Dispose();
        };
    }

    private void OnPipKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space or Key.K: OnTogglePlay(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.Left or Key.OemComma: OnPrevFrame(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.Right or Key.OemPeriod: OnNextFrame(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.M: OnTogglePipMute(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.Escape: Close(); e.Handled = true; break;
        }
    }

    private void OnPipSeekChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSeek || _pipPlayer is null) return;
        _pipPlayer.SetPaused(true);
        _pipPlayer.SeekExact(e.NewValue, fastKeyframes: false);
    }

    private void OnTogglePipMute(object? sender, RoutedEventArgs e)
    {
        if (_pipPlayer is null) return;
        _isMuted = !_isMuted;
        _pipPlayer.SetVolume(_isMuted ? 0 : _volume);
        BtnPipMute.Content = _isMuted ? "🔇" : "🔊";
    }

    private void OnTogglePlay(object? sender, RoutedEventArgs e)
    {
        if (_pipPlayer is null) return;
        _pipPlayer.SetPaused(!_pipPlayer.IsPaused);
    }

    private void OnPrevFrame(object? sender, RoutedEventArgs e)
    {
        _pipPlayer?.SetPaused(true);
        _pipPlayer?.StepFrame(-1);
    }

    private void OnNextFrame(object? sender, RoutedEventArgs e)
    {
        _pipPlayer?.SetPaused(true);
        _pipPlayer?.StepFrame(1);
    }

    private void OnClosePip(object? sender, RoutedEventArgs e) => Close();
}
