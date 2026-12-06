using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using FrameForge.Core.Models;
using FrameForge.Rendering.Annotations;
using FrameForge.Rendering.Interaction;
using SkiaSharp;

namespace FrameForge.App.Controls;

/// <summary>
/// Interactive SkiaSharp vector overlay composited directly over MpvOpenGlView.
/// Supports direct manipulation (8 resize handles, rotation, arrow endpoints, double-click text edit,
/// marquee selection, zoom/pan in GPU matrix space) with pixel parity to video export.
/// </summary>
public sealed class AnnotationCanvasControl : Control
{
    public ViewerSide Side { get; set; } = ViewerSide.Left;
    public Func<ProjectDocument>? GetDocument { get; set; }
    public Func<(double Zoom, double PanX, double PanY)>? GetZoomPan { get; set; }
    public Func<double>? GetCurrentTime { get; set; }
    public Func<EditorTool>? GetActiveTool { get; set; }
    public Func<IReadOnlySet<string>>? GetSelectedAnnotationIds { get; set; }
    public Func<AnnotationType, ToolStylePreference>? GetToolPreference { get; set; }

    public event Action<ViewerSide>? ViewerActivated;
    public event Action<ViewerSide, IReadOnlyList<string>, bool>? SelectionChanged;
    public event Action<string>? TransactionBegan;
    public event Action? TransactionCommitted;
    public event Action<AnnotationItem>? AnnotationCreated;
    public event Action<string, AnnotationItem>? AnnotationUpdated;
    public event Action<ViewerSide, double, double, double>? ZoomPanChanged;
    public event Action<ViewerSide>? ZoomPanCommitted;
    public event Action<ViewerSide, Point2D, AnnotationItem?>? TextEditRequested;

    private HandleKind _activeHandle = HandleKind.None;
    private AnnotationItem? _dragOriginal;
    private Point2D _dragStartVideo = new(0, 0);
    private bool _isDrawing;
    private AnnotationItem? _draftAnnotation;
    private readonly List<Point2D> _pencilPoints = [];
    private Point2D? _marqueeStartVideo;
    private Rect2D? _marqueeVideoRect;
    private bool _isPanning;
    private Point _panLastScreen;
    private double _panStartX;
    private double _panStartY;

    public AnnotationCanvasControl()
    {
        ClipToBounds = true;
    }

    public (Rect DisplayRect, double Scale, double OffsetX, double OffsetY) ComputeVideoTransform()
    {
        var doc = GetDocument?.Invoke();
        var slot = doc?.GetSlot(Side) ?? VideoSlot.Empty(Side);
        var (liveZoom, livePanX, livePanY) = GetZoomPan?.Invoke() ?? (slot.Zoom, slot.PanX, slot.PanY);
        var natW = Math.Max(1, slot.NaturalWidth);
        var natH = Math.Max(1, slot.NaturalHeight);
        var w = Math.Max(1, Bounds.Width);
        var h = Math.Max(1, Bounds.Height);

        var fitScale = Math.Min(w / natW, h / natH);
        var zoom = Math.Clamp(liveZoom, 1.0, 6.0);
        var totalScale = fitScale * zoom;
        var scaledW = natW * totalScale;
        var scaledH = natH * totalScale;
        var offsetX = (w - scaledW) * 0.5 + livePanX;
        var offsetY = (h - scaledH) * 0.5 + livePanY;

        return (new Rect(offsetX, offsetY, scaledW, scaledH), totalScale, offsetX, offsetY);
    }

    public Point2D ScreenToVideo(Point screenPt)
    {
        var (_, scale, ox, oy) = ComputeVideoTransform();
        return new Point2D((screenPt.X - ox) / scale, (screenPt.Y - oy) / scale);
    }

    public Point VideoToScreen(Point2D videoPt)
    {
        var (_, scale, ox, oy) = ComputeVideoTransform();
        return new Point(ox + videoPt.X * scale, oy + videoPt.Y * scale);
    }

    public void CancelDraft()
    {
        _isDrawing = false;
        _draftAnnotation = null;
        _pencilPoints.Clear();
        _marqueeStartVideo = null;
        _marqueeVideoRect = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var (curZoom, curPanX, curPanY) = GetZoomPan?.Invoke() ?? (1.0, 0.0, 0.0);
        var factor = e.Delta.Y > 0 ? 1.15 : 1.0 / 1.15;
        var nextZoom = Math.Clamp(curZoom * factor, 1.0, 6.0);
        if (nextZoom <= 1.02)
            ZoomPanChanged?.Invoke(Side, 1.0, 0, 0);
        else
            ZoomPanChanged?.Invoke(Side, nextZoom, curPanX, curPanY);
        ZoomPanCommitted?.Invoke(Side);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        ViewerActivated?.Invoke(Side);
        var doc = GetDocument?.Invoke();
        if (doc is null) return;

        var props = e.GetCurrentPoint(this).Properties;
        var screenPt = e.GetPosition(this);
        var tool = GetActiveTool?.Invoke() ?? EditorTool.Cursor;
        var slot = doc.GetSlot(Side);

        // Pan via middle mouse or Hand tool
        if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && tool == EditorTool.Hand))
        {
            var (_, panX, panY) = GetZoomPan?.Invoke() ?? (slot.Zoom, slot.PanX, slot.PanY);
            _isPanning = true;
            _panLastScreen = screenPt;
            _panStartX = panX;
            _panStartY = panY;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed || !slot.HasMedia) return;

        var videoPt = ScreenToVideo(screenPt);
        var time = GetCurrentTime?.Invoke() ?? 0;
        var (_, scale, _, _) = ComputeVideoTransform();
        var visible = doc.Annotations.Where(a => a.Side == Side && a.IsVisibleAt(time)).ToList();
        var selected = GetSelectedAnnotationIds?.Invoke() ?? new HashSet<string>();

        if (tool == EditorTool.Cursor)
        {
            var hit = AnnotationHitTester.HitTest(visible, selected, videoPt, scale);
            if (hit is not null)
            {
                // Double-click text -> inline edit
                if (e.ClickCount >= 2 && hit.Item.Type == AnnotationType.Text)
                {
                    SelectionChanged?.Invoke(Side, [hit.Item.Id], false);
                    TextEditRequested?.Invoke(Side, new Point2D(hit.Item.X, hit.Item.Y), hit.Item);
                    e.Handled = true;
                    return;
                }

                var additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                if (!selected.Contains(hit.Item.Id) || additive)
                    SelectionChanged?.Invoke(Side, [hit.Item.Id], additive);

                _activeHandle = hit.Handle;
                _dragOriginal = hit.Item;
                _dragStartVideo = videoPt;
                TransactionBegan?.Invoke(hit.Handle == HandleKind.Rotate ? "Rotar anotación" : "Transformar anotación");
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }

            // Empty canvas click -> clear selection & start marquee
            SelectionChanged?.Invoke(Side, Array.Empty<string>(), false);
            _marqueeStartVideo = videoPt;
            _marqueeVideoRect = new Rect2D(videoPt.X, videoPt.Y, 0, 0);
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (tool == EditorTool.Text)
        {
            TextEditRequested?.Invoke(Side, videoPt, null);
            e.Handled = true;
            return;
        }

        // Start drawing shape or pencil
        var annType = ToolToAnnotationType(tool);
        if (annType is null) return;

        var pref = GetToolPreference?.Invoke(annType.Value) ?? new ToolStylePreference("#F97316", 8);
        _isDrawing = true;
        _dragStartVideo = videoPt;
        _pencilPoints.Clear();
        _pencilPoints.Add(videoPt);

        _draftAnnotation = BuildDraft(annType.Value, videoPt, videoPt, time, slot.Duration, pref);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var screenPt = e.GetPosition(this);

        if (_isPanning)
        {
            var (zoom, _, _) = GetZoomPan?.Invoke() ?? (1.0, 0.0, 0.0);
            var dx = screenPt.X - _panLastScreen.X;
            var dy = screenPt.Y - _panLastScreen.Y;
            ZoomPanChanged?.Invoke(Side, zoom, _panStartX + dx, _panStartY + dy);
            return;
        }

        var videoPt = ScreenToVideo(screenPt);

        if (_dragOriginal is not null && _activeHandle != HandleKind.None)
        {
            var updated = AnnotationHitTester.ApplyHandleDrag(_dragOriginal, _activeHandle, _dragStartVideo, videoPt);
            AnnotationUpdated?.Invoke(_dragOriginal.Id, updated);
            InvalidateVisual();
            return;
        }

        if (_marqueeStartVideo is { } mStart)
        {
            _marqueeVideoRect = new Rect2D(
                Math.Min(mStart.X, videoPt.X),
                Math.Min(mStart.Y, videoPt.Y),
                Math.Abs(videoPt.X - mStart.X),
                Math.Abs(videoPt.Y - mStart.Y));
            InvalidateVisual();
            return;
        }

        if (_isDrawing && _draftAnnotation is not null)
        {
            var doc = GetDocument?.Invoke();
            var slot = doc?.GetSlot(Side) ?? VideoSlot.Empty(Side);
            var time = GetCurrentTime?.Invoke() ?? 0;
            var pref = GetToolPreference?.Invoke(_draftAnnotation.Type) ?? new ToolStylePreference("#F97316", 8);

            if (_draftAnnotation.Type == AnnotationType.Pencil)
            {
                _pencilPoints.Add(videoPt);
                _draftAnnotation = AnnotationHitTester.NormalizePencilStrokes(_draftAnnotation, _pencilPoints);
            }
            else
            {
                _draftAnnotation = BuildDraft(_draftAnnotation.Type, _dragStartVideo, videoPt, time, slot.Duration, pref);
            }
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);

        if (_isPanning)
        {
            _isPanning = false;
            ZoomPanCommitted?.Invoke(Side);
            return;
        }

        if (_dragOriginal is not null)
        {
            _dragOriginal = null;
            _activeHandle = HandleKind.None;
            TransactionCommitted?.Invoke();
            return;
        }

        if (_marqueeStartVideo is not null)
        {
            var doc = GetDocument?.Invoke();
            if (doc is not null && _marqueeVideoRect is { Width: > 4, Height: > 4 } box)
            {
                var time = GetCurrentTime?.Invoke() ?? 0;
                var visible = doc.Annotations.Where(a => a.Side == Side && a.IsVisibleAt(time)).ToList();
                var ids = AnnotationHitTester.FindInMarquee(visible, box);
                SelectionChanged?.Invoke(Side, ids, false);
            }
            _marqueeStartVideo = null;
            _marqueeVideoRect = null;
            InvalidateVisual();
            return;
        }

        if (_isDrawing && _draftAnnotation is not null)
        {
            var finalItem = _draftAnnotation;
            _isDrawing = false;
            _draftAnnotation = null;

            if (finalItem.Type == AnnotationType.Pencil)
            {
                if (_pencilPoints.Count > 2)
                {
                    finalItem = AnnotationHitTester.NormalizePencilStrokes(finalItem, _pencilPoints) with { Id = Guid.NewGuid().ToString("N") };
                    AnnotationCreated?.Invoke(finalItem);
                }
                _pencilPoints.Clear();
            }
            else
            {
                // Single click places a clean default 140x140 symbol; drag uses exact drawn geometry
                var isClick = finalItem.Width < 8 && finalItem.Height < 8;
                if (isClick && finalItem.Type != AnnotationType.Marker)
                {
                    finalItem = finalItem.Type == AnnotationType.Arrow
                        ? AnnotationHitTester.BuildArrowFromEndpoints(
                            finalItem with { Id = Guid.NewGuid().ToString("N") },
                            new Point2D(finalItem.X, finalItem.Y + 110),
                            new Point2D(finalItem.X + 140, finalItem.Y))
                        : finalItem with { Id = Guid.NewGuid().ToString("N"), Width = 140, Height = 140 };
                    AnnotationCreated?.Invoke(finalItem);
                }
                else if (finalItem.Width >= 8 || finalItem.Height >= 8)
                {
                    AnnotationCreated?.Invoke(finalItem with { Id = Guid.NewGuid().ToString("N") });
                }
            }

            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var doc = GetDocument?.Invoke();
        if (doc is null || Bounds.Width <= 1 || Bounds.Height <= 1) return;

        var slot = doc.GetSlot(Side);
        var time = GetCurrentTime?.Invoke() ?? 0;
        var selected = GetSelectedAnnotationIds?.Invoke() ?? new HashSet<string>();
        var (_, scale, ox, oy) = ComputeVideoTransform();

        var annotations = doc.Annotations.Where(a => a.Side == Side).ToList();
        var notes = doc.FeedbackNotes.Where(n => n.Side == Side).ToList();
        var options = new RenderOverlayOptions(
            SelectedIds: selected,
            DraftAnnotation: _draftAnnotation,
            MarqueeVideoRect: _marqueeVideoRect,
            DisplayScale: scale,
            ShowSelectionChrome: true);

        context.Custom(new AnnotationDrawOp(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            annotations,
            notes,
            time,
            slot.Duration,
            slot.NaturalWidth,
            slot.NaturalHeight,
            (float)scale,
            (float)ox,
            (float)oy,
            options));
    }

    private AnnotationItem BuildDraft(
        AnnotationType type,
        Point2D start,
        Point2D end,
        double time,
        double duration,
        ToolStylePreference pref)
    {
        var endTime = duration > 0 ? Math.Min(duration, time + 1.5) : time + 1.5;
        if (endTime <= time + 0.05) endTime = time + 1.0;

        var baseItem = new AnnotationItem
        {
            Id = "draft-preview",
            Side = Side,
            Type = type,
            StartTime = time,
            EndTime = endTime,
            X = Math.Min(start.X, end.X),
            Y = Math.Min(start.Y, end.Y),
            Width = Math.Max(1, Math.Abs(end.X - start.X)),
            Height = Math.Max(1, Math.Abs(end.Y - start.Y)),
            Style = new AnnotationStyle
            {
                StrokeColor = pref.Color,
                StrokeWidth = Math.Max(1, pref.Size),
                FontSize = Math.Max(12, pref.Size)
            }
        };

        return type == AnnotationType.Arrow
            ? AnnotationHitTester.BuildArrowFromEndpoints(baseItem, start, end)
            : baseItem;
    }

    private static AnnotationType? ToolToAnnotationType(EditorTool tool) => tool switch
    {
        EditorTool.Marker => AnnotationType.Marker,
        EditorTool.Text => AnnotationType.Text,
        EditorTool.Pencil => AnnotationType.Pencil,
        EditorTool.Arrow => AnnotationType.Arrow,
        EditorTool.Ellipse => AnnotationType.Ellipse,
        EditorTool.Check => AnnotationType.Check,
        EditorTool.Cross => AnnotationType.Cross,
        _ => null
    };

    private sealed class AnnotationDrawOp(
        Rect bounds,
        IReadOnlyList<AnnotationItem> annotations,
        IReadOnlyList<FeedbackNote> notes,
        double time,
        double duration,
        int naturalWidth,
        int naturalHeight,
        float scale,
        float offsetX,
        float offsetY,
        RenderOverlayOptions options) : ICustomDrawOperation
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
            var canvas = lease.SkCanvas;
            canvas.Save();
            canvas.Translate(offsetX, offsetY);
            canvas.Scale(scale, scale);
            AnnotationSceneRenderer.Render(canvas, annotations, notes, time, duration, naturalWidth, naturalHeight, options);
            canvas.Restore();
        }
    }
}
