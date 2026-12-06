using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using FrameForge.Core.Models;
using FrameForge.Rendering.Timeline;

namespace FrameForge.App.Controls;

/// <summary>
/// Full-width 60-120fps SkiaSharp NLE timeline control with 1-click drag, direct edge trimming,
/// magnetic snap guides, Ctrl+wheel cursor-anchored zoom, marquee multi-selection, waveforms and filmstrips.
/// </summary>
public sealed class TimelineSkiaControl : Control
{
    private readonly TimelineSkiaRenderer _renderer = new();

    public Func<TimelineRenderState?>? GetRenderState { get; set; }

    public event Action<ViewerSide, double, bool>? SeekRequested;
    public event Action<ViewerSide, TimelineClip, bool>? ClipSelected;
    public event Action<IReadOnlyList<string>>? MarqueeSelectionChanged;
    public event Action<string>? TransactionBegan;
    public event Action? TransactionCommitted;
    public event Action<TimelineClip, double, double>? ClipTimingChanged;
    public event Action<double, double>? ZoomScrollChanged;
    public event Action<double?>? SnapGuideChanged;

    private enum DragMode { None, Scrub, MoveClip, TrimStart, TrimEnd, Marquee }

    private DragMode _dragMode = DragMode.None;
    private ViewerSide _dragSide = ViewerSide.Left;
    private TimelineClip? _dragClip;
    private double _dragOriginTime;
    private Point _marqueeStart;
    private Rect2D? _marqueeRect;

    public TimelineSkiaControl()
    {
        ClipToBounds = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var state = GetRenderState?.Invoke();
        if (state is null) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var pt = e.GetPosition(this);
            var anchorTime = _renderer.XToTime(pt.X, state.ScrollOffsetSeconds, _renderer.LastPixelsPerSecond);
            var factor = e.Delta.Y > 0 ? 1.25 : 1.0 / 1.25;
            var nextZoom = TimelineLayoutEngine.ClampZoom(state.Zoom * factor);

            var trackW = Math.Max(100.0, Bounds.Width - TimelineLayoutEngine.TrackHeaderWidth);
            var nextPps = trackW / Math.Max(0.1, _renderer.LastMaxDuration / nextZoom);
            var nextScroll = Math.Max(0, anchorTime - (pt.X - TimelineLayoutEngine.TrackHeaderWidth) / nextPps);
            var maxScroll = Math.Max(0, _renderer.LastMaxDuration - _renderer.LastMaxDuration / nextZoom);
            ZoomScrollChanged?.Invoke(nextZoom, Math.Clamp(nextScroll, 0, maxScroll));
        }
        else
        {
            // Horizontal scroll
            var deltaSeconds = -e.Delta.Y * (_renderer.LastMaxDuration / Math.Max(1.0, state.Zoom)) * 0.08;
            var maxScroll = Math.Max(0, _renderer.LastMaxDuration - _renderer.LastMaxDuration / Math.Max(1.0, state.Zoom));
            ZoomScrollChanged?.Invoke(state.Zoom, Math.Clamp(state.ScrollOffsetSeconds + deltaSeconds, 0, maxScroll));
        }

        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var state = GetRenderState?.Invoke();
        if (state is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var pt = e.GetPosition(this);
        var hit = _renderer.HitTest(pt.X, pt.Y, state);

        switch (hit.Kind)
        {
            case TimelineHitKind.Ruler:
                _dragMode = DragMode.Scrub;
                _dragSide = hit.Side ?? state.ActiveSide;
                SeekRequested?.Invoke(_dragSide, hit.TimeAtPointer, false);
                e.Pointer.Capture(this);
                e.Handled = true;
                break;

            case TimelineHitKind.ClipBody:
            case TimelineHitKind.ClipStartEdge:
            case TimelineHitKind.ClipEndEdge:
                if (hit.Clip is null) break;
                var additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                ClipSelected?.Invoke(hit.Clip.Side, hit.Clip, additive);

                // 1-click immediate drag or edge trim!
                _dragClip = hit.Clip;
                _dragSide = hit.Clip.Side;
                _dragOriginTime = hit.TimeAtPointer;
                _dragMode = hit.Kind switch
                {
                    TimelineHitKind.ClipStartEdge => DragMode.TrimStart,
                    TimelineHitKind.ClipEndEdge => DragMode.TrimEnd,
                    _ => DragMode.MoveClip
                };
                TransactionBegan?.Invoke(_dragMode == DragMode.MoveClip ? "Mover clip en timeline" : "Recortar clip en timeline");
                e.Pointer.Capture(this);
                e.Handled = true;
                break;

            case TimelineHitKind.TrackBackground:
                _dragMode = DragMode.Marquee;
                _marqueeStart = pt;
                _marqueeRect = new Rect2D(pt.X, pt.Y, 0, 0);
                e.Pointer.Capture(this);
                e.Handled = true;
                InvalidateVisual();
                break;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var state = GetRenderState?.Invoke();
        if (state is null) return;
        var pt = e.GetPosition(this);

        if (_dragMode == DragMode.None)
        {
            var hover = _renderer.HitTest(pt.X, pt.Y, state);
            Cursor = hover.Kind switch
            {
                TimelineHitKind.ClipStartEdge or TimelineHitKind.ClipEndEdge => new Cursor(StandardCursorType.SizeWestEast),
                TimelineHitKind.ClipBody => new Cursor(StandardCursorType.Hand),
                TimelineHitKind.Ruler => new Cursor(StandardCursorType.Ibeam),
                _ => Cursor.Default
            };
            return;
        }

        if (_dragMode == DragMode.Scrub)
        {
            var t = _renderer.XToTime(pt.X, state.ScrollOffsetSeconds, _renderer.LastPixelsPerSecond);
            SeekRequested?.Invoke(_dragSide, t, true);
            return;
        }

        if (_dragMode == DragMode.Marquee)
        {
            _marqueeRect = new Rect2D(
                Math.Min(_marqueeStart.X, pt.X),
                Math.Min(_marqueeStart.Y, pt.Y),
                Math.Abs(pt.X - _marqueeStart.X),
                Math.Abs(pt.Y - _marqueeStart.Y));
            var ids = _renderer.FindAnnotationsInMarquee(_marqueeRect, state);
            MarqueeSelectionChanged?.Invoke(ids);
            InvalidateVisual();
            return;
        }

        if (_dragClip is not null)
        {
            var slot = state.Document.GetSlot(_dragSide);
            var currentTime = _renderer.XToTime(pt.X, state.ScrollOffsetSeconds, _renderer.LastPixelsPerSecond);
            var delta = currentTime - _dragOriginTime;
            var targets = CollectMagnetTargets(state, _dragSide, _dragClip.Id);

            var duration = slot.Duration > 0 ? slot.Duration : _renderer.LastMaxDuration;
            var frame = slot.FrameRate.FrameDurationSeconds;
            var length = Math.Max(0, _dragClip.EndTime - _dragClip.StartTime);

            double newStart = _dragClip.StartTime;
            double newEnd = _dragClip.EndTime;
            double? guide = null;

            if (_dragMode == DragMode.MoveClip)
            {
                var snap = TimelineLayoutEngine.ComputeSnap(
                    _dragClip.StartTime + delta,
                    Math.Max(0, duration - length),
                    _renderer.LastPixelsPerSecond,
                    slot.FrameRate,
                    state.Document.TimelineSnapEnabled,
                    targets);
                newStart = snap.SnappedTime;
                newEnd = _dragClip.IsPointEvent ? newStart : newStart + length;
                guide = snap.SnapGuideTime;
            }
            else if (_dragMode == DragMode.TrimStart)
            {
                var snap = TimelineLayoutEngine.ComputeSnap(
                    _dragClip.StartTime + delta,
                    duration,
                    _renderer.LastPixelsPerSecond,
                    slot.FrameRate,
                    state.Document.TimelineSnapEnabled,
                    targets);
                newStart = Math.Clamp(snap.SnappedTime, 0, Math.Max(0, _dragClip.EndTime - frame));
                guide = snap.SnapGuideTime;
            }
            else if (_dragMode == DragMode.TrimEnd)
            {
                var snap = TimelineLayoutEngine.ComputeSnap(
                    _dragClip.EndTime + delta,
                    duration,
                    _renderer.LastPixelsPerSecond,
                    slot.FrameRate,
                    state.Document.TimelineSnapEnabled,
                    targets);
                newEnd = Math.Clamp(snap.SnappedTime, _dragClip.StartTime + frame, duration);
                guide = snap.SnapGuideTime;
            }

            SnapGuideChanged?.Invoke(guide);
            ClipTimingChanged?.Invoke(_dragClip, newStart, newEnd);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);

        if (_dragMode == DragMode.Scrub)
        {
            var state = GetRenderState?.Invoke();
            if (state is not null)
            {
                var pt = e.GetPosition(this);
                var t = _renderer.XToTime(pt.X, state.ScrollOffsetSeconds, _renderer.LastPixelsPerSecond);
                SeekRequested?.Invoke(_dragSide, t, false);
            }
        }
        else if (_dragMode is DragMode.MoveClip or DragMode.TrimStart or DragMode.TrimEnd)
        {
            TransactionCommitted?.Invoke();
            SnapGuideChanged?.Invoke(null);
        }

        _dragMode = DragMode.None;
        _dragClip = null;
        _marqueeRect = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var state = GetRenderState?.Invoke();
        if (state is null || Bounds.Width <= 1 || Bounds.Height <= 1) return;

        var effectiveState = _marqueeRect is null
            ? state
            : new TimelineRenderState
            {
                Document = state.Document,
                LeftTime = state.LeftTime,
                RightTime = state.RightTime,
                ActiveSide = state.ActiveSide,
                ShowBothTracks = state.ShowBothTracks,
                Zoom = state.Zoom,
                ScrollOffsetSeconds = state.ScrollOffsetSeconds,
                SelectedAnnotationIds = state.SelectedAnnotationIds,
                SelectedMarkerId = state.SelectedMarkerId,
                SelectedNoteId = state.SelectedNoteId,
                LeftWaveform = state.LeftWaveform,
                RightWaveform = state.RightWaveform,
                LeftFilmstrip = state.LeftFilmstrip,
                RightFilmstrip = state.RightFilmstrip,
                SnapGuideTime = state.SnapGuideTime,
                MarqueeScreenRect = _marqueeRect
            };

        context.Custom(new TimelineDrawOp(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            _renderer,
            effectiveState));
    }

    private List<double> CollectMagnetTargets(TimelineRenderState state, ViewerSide side, string excludeClipId)
    {
        var targets = new List<double> { side == ViewerSide.Left ? state.LeftTime : state.RightTime };
        if (state.Document.Sync.AnchorLeft.HasValue && side == ViewerSide.Left)
            targets.Add(state.Document.Sync.AnchorLeft.Value);
        if (state.Document.Sync.AnchorRight.HasValue && side == ViewerSide.Right)
            targets.Add(state.Document.Sync.AnchorRight.Value);

        foreach (var section in _renderer.LastSections.Where(s => s.Side == side))
        {
            foreach (var c in section.Clips)
            {
                if (c.Id == excludeClipId) continue;
                targets.Add(c.StartTime);
                if (!c.IsPointEvent) targets.Add(c.EndTime);
            }
        }
        return targets;
    }

    private sealed class TimelineDrawOp(
        Rect bounds,
        TimelineSkiaRenderer renderer,
        TimelineRenderState state) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => Bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            renderer.Render(lease.SkCanvas, (float)Bounds.Width, (float)Bounds.Height, state);
        }
    }
}
