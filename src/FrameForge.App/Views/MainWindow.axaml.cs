using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FrameForge.App.Controls;
using FrameForge.App.Localization;
using FrameForge.App.ViewModels;
using FrameForge.Core.Commands;
using FrameForge.Core.Models;
using FrameForge.Media.Capture;
using FrameForge.Rendering.Annotations;
using FrameForge.Rendering.Timeline;

namespace FrameForge.App.Views;

public partial class MainWindow : Window
{
    private MainWorkspaceViewModel Vm => (MainWorkspaceViewModel)DataContext!;
    private Point2D _pendingTextVideoPos = new(0, 0);
    private AnnotationItem? _editingTextAnnotation;
    private bool _suppressInspectorEvents;
    private bool _allowCloseConfirmed;
    private Avalonia.Media.Imaging.Bitmap? _loadedNoteBitmap;
    private readonly ScaleTransform _scaleA = new(1, 1);
    private readonly TranslateTransform _transA = new(0, 0);
    private readonly ScaleTransform _scaleB = new(1, 1);
    private readonly TranslateTransform _transB = new(0, 0);

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        KeyDown += OnGlobalKeyDown;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        MpvViewA.Player = Vm.PlayerA;
        MpvViewB.Player = Vm.PlayerB;

        var tgA = new TransformGroup();
        tgA.Children.Add(_scaleA);
        tgA.Children.Add(_transA);
        MpvViewA.RenderTransform = tgA;

        var tgB = new TransformGroup();
        tgB.Children.Add(_scaleB);
        tgB.Children.Add(_transB);
        MpvViewB.RenderTransform = tgB;

        ConfigureCanvas(CanvasA, ViewerSide.Left);
        ConfigureCanvas(CanvasB, ViewerSide.Right);
        ConfigureTimeline();
        ConfigureDropZones();

        Vm.ViewportRefreshRequested += side =>
        {
            if (side == ViewerSide.Left) CanvasA.InvalidateVisual();
            else CanvasB.InvalidateVisual();
        };
        Vm.TimelineRefreshRequested += () => TimelineCanvas.InvalidateVisual();
        Vm.InspectorRefreshRequested += SyncInspectorFields;
        Vm.MetadataRefreshRequested += UpdateMetadataReadouts;

        Vm.ZoomPanVisualChanged += ApplyVideoTransform;
        Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWorkspaceViewModel.ActiveTool)) UpdateToolButtons();
            if (args.PropertyName == nameof(MainWorkspaceViewModel.ActiveSide)) UpdateActiveViewerBorders();
            if (args.PropertyName == nameof(MainWorkspaceViewModel.IsRecording))
                BtnToggleRecord.Content = Vm.IsRecording ? Loc.T("Btn_RecordStop") : Loc.T("Btn_RecordStart");
            if (args.PropertyName == nameof(MainWorkspaceViewModel.TimeUnitFrames)) SyncInspectorFields();
        };

        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => Loc.LanguageChanged -= OnLanguageChanged;

        // Restore persisted panel sizes
        if (Vm.Preferences.InspectorWidth >= 240)
            WorkspaceGrid.ColumnDefinitions[3].Width = new GridLength(Vm.Preferences.InspectorWidth);
        if (Vm.Preferences.TimelineHeight >= 140)
            CenterSplitGrid.RowDefinitions[2].Height = new GridLength(Vm.Preferences.TimelineHeight);

        UpdateToolButtons();
        UpdateActiveViewerBorders();
        UpdateMetadataReadouts();
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is null) return;

        // Persist workspace panel dimensions
        var inspW = WorkspaceGrid.ColumnDefinitions[3].ActualWidth;
        var tlH = CenterSplitGrid.RowDefinitions[2].ActualHeight;
        if (inspW >= 240 && tlH >= 140)
            Vm.SaveLayoutPreferences(inspW, tlH);

        if (_allowCloseConfirmed || !Vm.HasUnsavedChanges) return;

        e.Cancel = true;
        var proceed = await ConfirmDiscardOrSaveIfDirtyAsync(Loc.T("Dlg_ActCloseApp"));
        if (proceed)
        {
            _allowCloseConfirmed = true;
            Close();
        }
    }

    private void UpdateActiveViewerBorders()
    {
        var activeA = Vm.ActiveSide == ViewerSide.Left;
        PaneBorderA.BorderBrush = new SolidColorBrush(Color.Parse(activeA ? "#38BDF8" : "#1F2937"));
        PaneBorderA.BorderThickness = new Thickness(activeA ? 2 : 1);
        PaneBorderB.BorderBrush = new SolidColorBrush(Color.Parse(!activeA ? "#A855F7" : "#1F2937"));
        PaneBorderB.BorderThickness = new Thickness(!activeA ? 2 : 1);
    }

    private void ConfigureCanvas(AnnotationCanvasControl canvas, ViewerSide side)
    {
        canvas.Side = side;
        canvas.GetDocument = () => Vm.Document;
        canvas.GetZoomPan = () => Vm.GetZoomPan(side);
        canvas.GetCurrentTime = () => Vm.GetCurrentTime(side);
        canvas.GetActiveTool = () => Vm.ActiveTool;
        canvas.GetSelectedAnnotationIds = () => Vm.SelectedAnnotationIds;
        canvas.GetToolPreference = t => Vm.GetToolPreference(t);

        canvas.ViewerActivated += s => Vm.ActiveSide = s;
        canvas.SelectionChanged += (s, ids, add) => Vm.SetSelectedAnnotations(s, ids, add);
        canvas.TransactionBegan += label => Vm.BeginHistoryTransaction(label);
        canvas.TransactionCommitted += () => Vm.CommitHistoryTransaction();
        canvas.AnnotationCreated += item => Vm.AddAnnotation(item);
        canvas.AnnotationUpdated += (id, item) => Vm.UpdateAnnotation(id, item);
        canvas.ZoomPanChanged += (s, z, px, py) => Vm.SetZoomPan(s, z, px, py, commitToDocument: false);
        canvas.ZoomPanCommitted += s => Vm.CommitZoomPanToDocument(s);
        canvas.TextEditRequested += OnTextEditRequested;
    }

    private void ConfigureTimeline()
    {
        TimelineCanvas.GetRenderState = () => Vm.BuildTimelineRenderState();
        TimelineCanvas.SeekRequested += (side, t, scrubbing) => Vm.Seek(side, t, scrubbing);
        TimelineCanvas.ClipSelected += (side, clip, add) => Vm.SelectClipFromTimeline(side, clip, add);
        TimelineCanvas.MarqueeSelectionChanged += ids => Vm.SetSelectedAnnotations(Vm.ActiveSide, ids, false);
        TimelineCanvas.TransactionBegan += label => Vm.BeginHistoryTransaction(label);
        TimelineCanvas.TransactionCommitted += () => Vm.CommitHistoryTransaction();
        TimelineCanvas.ClipTimingChanged += (clip, start, end) => Vm.UpdateClipTimingFromTimeline(clip, start, end);
        TimelineCanvas.ZoomScrollChanged += (zoom, scroll) =>
        {
            Vm.TimelineZoom = zoom;
            Vm.TimelineScrollSeconds = scroll;
            TimelineCanvas.InvalidateVisual();
        };
        TimelineCanvas.SnapGuideChanged += g => Vm.SnapGuideTime = g;
    }

    private void ConfigureDropZones()
    {
        DragDrop.SetAllowDrop(VideoDropZoneA, true);
        DragDrop.SetAllowDrop(VideoDropZoneB, true);

        VideoDropZoneA.AddHandler(DragDrop.DropEvent, async (_, e) => await HandleDropAsync(ViewerSide.Left, e));
        VideoDropZoneB.AddHandler(DragDrop.DropEvent, async (_, e) => await HandleDropAsync(ViewerSide.Right, e));
    }

    private async Task HandleDropAsync(ViewerSide side, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        var path = files?.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            await Vm.ImportVideoAsync(side, path);
    }

    private void ApplyVideoTransform(ViewerSide side)
    {
        var (zoom, panX, panY) = Vm.GetZoomPan(side);
        if (side == ViewerSide.Left)
        {
            _scaleA.ScaleX = zoom;
            _scaleA.ScaleY = zoom;
            _transA.X = panX;
            _transA.Y = panY;
        }
        else
        {
            _scaleB.ScaleX = zoom;
            _scaleB.ScaleY = zoom;
            _transB.X = panX;
            _transB.Y = panY;
        }
    }

    // --- Inline Text Editor ---

    private void OnTextEditRequested(ViewerSide side, Point2D videoPt, AnnotationItem? existing)
    {
        _pendingTextVideoPos = videoPt;
        _editingTextAnnotation = existing;
        var canvas = side == ViewerSide.Left ? CanvasA : CanvasB;
        var box = side == ViewerSide.Left ? InlineTextBoxA : InlineTextBoxB;
        var screen = canvas.VideoToScreen(videoPt);
        box.Margin = new Thickness(Math.Max(8, screen.X), Math.Max(8, screen.Y), 0, 0);
        box.Text = existing?.Text ?? string.Empty;
        box.IsVisible = true;
        box.Focus();
        box.SelectAll();
    }

    private void CommitInlineText(ViewerSide side, TextBox box)
    {
        if (!box.IsVisible) return;
        box.IsVisible = false;
        var text = box.Text?.Trim();
        if (string.IsNullOrEmpty(text)) { _editingTextAnnotation = null; return; }

        if (_editingTextAnnotation is { } existing)
        {
            var (w, h) = AnnotationSceneRenderer.MeasureTextBounds(text, existing.Style.FontSize, existing.Style.FontFamily);
            Vm.UpdateAnnotation(existing.Id, existing with { Text = text, Width = w, Height = h });
            _editingTextAnnotation = null;
        }
        else
        {
            var pref = Vm.GetToolPreference(AnnotationType.Text);
            var fontSize = Math.Max(14, pref.Size);
            var (w, h) = AnnotationSceneRenderer.MeasureTextBounds(text, fontSize, "Inter");
            var t = Vm.GetCurrentTime(side);
            var dur = Vm.Document.GetSlot(side).Duration;
            Vm.AddAnnotation(new AnnotationItem
            {
                Side = side,
                Type = AnnotationType.Text,
                Text = text,
                X = _pendingTextVideoPos.X,
                Y = _pendingTextVideoPos.Y,
                Width = w,
                Height = h,
                StartTime = t,
                EndTime = dur > 0 ? Math.Min(dur, t + 2.0) : t + 2.0,
                Style = new AnnotationStyle { StrokeColor = pref.Color, FillColor = pref.Color, FontSize = fontSize }
            });
        }
    }

    private void OnInlineTextKeyDownA(object? sender, KeyEventArgs e) => HandleInlineTextKey(ViewerSide.Left, InlineTextBoxA, e);
    private void OnInlineTextKeyDownB(object? sender, KeyEventArgs e) => HandleInlineTextKey(ViewerSide.Right, InlineTextBoxB, e);
    private void OnInlineTextLostFocusA(object? sender, RoutedEventArgs e) => CommitInlineText(ViewerSide.Left, InlineTextBoxA);
    private void OnInlineTextLostFocusB(object? sender, RoutedEventArgs e) => CommitInlineText(ViewerSide.Right, InlineTextBoxB);

    private void HandleInlineTextKey(ViewerSide side, TextBox box, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitInlineText(side, box); e.Handled = true; }
        else if (e.Key == Key.Escape) { box.IsVisible = false; _editingTextAnnotation = null; e.Handled = true; }
    }

    // --- Keyboard Shortcuts ---

    private async void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox) return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && e.Key == Key.Z) { if (shift) Vm.Redo(); else Vm.Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { Vm.Redo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { if (shift) await SaveProjectAsAsync(); else await SaveProjectAsync(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.N) { await CreateNewProjectAsync(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.O) { await OpenProjectAsync(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.C) { Vm.CopySelectedAnnotations(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.V) { Vm.PasteAnnotations(Vm.ActiveSide); e.Handled = true; return; }
        if (ctrl && e.Key == Key.D) { Vm.DuplicateSelection(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.G) { if (shift) Vm.UngroupSelectedAnnotations(); else Vm.GroupSelectedAnnotations(); e.Handled = true; return; }

        if (alt && Vm.SelectedAnnotationIds.Count > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var step = shift ? 10.0 : 1.0;
            Vm.EditSelectedAnnotations(new AnnotationBatchChange
            {
                DeltaX = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0,
                DeltaY = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0
            });
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Escape: CanvasA.CancelDraft(); CanvasB.CancelDraft(); break;
            case Key.Delete: Vm.DeleteCurrentSelection(); e.Handled = true; break;
            case Key.Space or Key.K: Vm.TogglePlay(Vm.ActiveSide); e.Handled = true; break;
            case Key.Left when shift: Vm.Seek(Vm.ActiveSide, Vm.GetCurrentTime(Vm.ActiveSide) - 1.0); e.Handled = true; break;
            case Key.Right when shift: Vm.Seek(Vm.ActiveSide, Vm.GetCurrentTime(Vm.ActiveSide) + 1.0); e.Handled = true; break;
            case Key.Left or Key.OemComma: Vm.StepFrame(Vm.ActiveSide, -1); e.Handled = true; break;
            case Key.Right or Key.OemPeriod: Vm.StepFrame(Vm.ActiveSide, 1); e.Handled = true; break;
            case Key.Home: Vm.Seek(Vm.ActiveSide, 0); e.Handled = true; break;
            case Key.End: Vm.Seek(Vm.ActiveSide, Vm.Document.GetSlot(Vm.ActiveSide).Duration); e.Handled = true; break;
            case Key.J: Vm.Seek(Vm.ActiveSide, Vm.GetCurrentTime(Vm.ActiveSide) - 5.0); e.Handled = true; break;
            case Key.L: Vm.Seek(Vm.ActiveSide, Vm.GetCurrentTime(Vm.ActiveSide) + 5.0); e.Handled = true; break;
            case Key.Back: Vm.Seek(Vm.ActiveSide, 0); e.Handled = true; break;
            case Key.OemOpenBrackets: Vm.SetPlaybackRate(Vm.ActiveSide, Vm.Document.GetSlot(Vm.ActiveSide).PlaybackRate - 0.1); e.Handled = true; break;
            case Key.OemCloseBrackets: Vm.SetPlaybackRate(Vm.ActiveSide, Vm.Document.GetSlot(Vm.ActiveSide).PlaybackRate + 0.1); e.Handled = true; break;
            case Key.I: Vm.SetLoopIn(Vm.ActiveSide); e.Handled = true; break;
            case Key.O: Vm.SetLoopOut(Vm.ActiveSide); e.Handled = true; break;
            case Key.P: Vm.ClearLoop(Vm.ActiveSide); e.Handled = true; break;
            case Key.F: Vm.CreateFeedbackNote(Vm.ActiveSide); e.Handled = true; break;
            case Key.M:
                if (shift) Vm.ToggleMarkersMuted(Vm.ActiveSide);
                else Vm.ToggleVideoMute(Vm.ActiveSide);
                e.Handled = true;
                break;
            case Key.D1: Vm.ActiveTool = EditorTool.Cursor; break;
            case Key.D2: Vm.ActiveTool = EditorTool.Hand; break;
            case Key.D3: Vm.ActiveTool = EditorTool.Marker; break;
            case Key.D4: Vm.ActiveTool = EditorTool.Text; break;
            case Key.D5: Vm.ActiveTool = EditorTool.Pencil; break;
            case Key.D6: Vm.ActiveTool = EditorTool.Arrow; break;
            case Key.D7: Vm.ActiveTool = EditorTool.Ellipse; break;
            case Key.D8: Vm.ActiveTool = EditorTool.Check; break;
            case Key.D9: Vm.ActiveTool = EditorTool.Cross; break;
            case Key.OemQuestion when shift: await new ShortcutsDialog().ShowDialog(this); break;
        }
    }

    // --- Inspector Sync ---

    private void SyncInspectorFields()
    {
        _suppressInspectorEvents = true;
        try
        {
            var ann = Vm.PrimarySelectedAnnotation;
            if (ann is not null)
            {
                var fps = Vm.Document.GetSlot(ann.Side).FrameRate.Value;
                var startVal = Vm.TimeUnitFrames ? Math.Round(ann.StartTime * fps).ToString(CultureInfo.InvariantCulture) : ann.StartTime.ToString("F3", CultureInfo.InvariantCulture);
                var endVal = Vm.TimeUnitFrames ? Math.Round(ann.EndTime * fps).ToString(CultureInfo.InvariantCulture) : ann.EndTime.ToString("F3", CultureInfo.InvariantCulture);
                if (!TxtAnnStart.IsFocused) TxtAnnStart.Text = startVal;
                if (!TxtAnnEnd.IsFocused) TxtAnnEnd.Text = endVal;
                if (!TxtAnnDuration.IsFocused) TxtAnnDuration.Text = Math.Max(0.01, ann.EndTime - ann.StartTime).ToString("F2", CultureInfo.InvariantCulture);
                if (!TxtAnnColor.IsFocused) TxtAnnColor.Text = ann.Style.StrokeColor;
                if (!TxtAnnSize.IsFocused) TxtAnnSize.Text = (ann.Type == AnnotationType.Text ? ann.Style.FontSize : ann.Style.StrokeWidth).ToString("F0", CultureInfo.InvariantCulture);
                if (!TxtAnnText.IsFocused) TxtAnnText.Text = ann.Text ?? string.Empty;
                SldAnnOpacity.Value = ann.Style.Opacity;
            }

            var note = Vm.SelectedNote;
            if (note is not null)
            {
                CmbNoteCategory.SelectedIndex = (int)note.Category;
                CmbNoteSeverity.SelectedIndex = (int)note.Severity;
                if (!TxtNoteStart.IsFocused) TxtNoteStart.Text = note.StartTime.ToString("F3", CultureInfo.InvariantCulture);
                if (!TxtNoteEnd.IsFocused) TxtNoteEnd.Text = note.EndTime.HasValue ? note.EndTime.Value.ToString("F3", CultureInfo.InvariantCulture) : string.Empty;
                if (!TxtNoteComment.IsFocused) TxtNoteComment.Text = note.Comment;
                ChkNoteResolved.IsChecked = note.Resolved;

                _loadedNoteBitmap?.Dispose();
                _loadedNoteBitmap = null;
                if (!string.IsNullOrWhiteSpace(note.SnapshotPath) && File.Exists(note.SnapshotPath))
                {
                    try { _loadedNoteBitmap = new Avalonia.Media.Imaging.Bitmap(note.SnapshotPath); } catch { }
                }
                ImgNoteSnapshot.Source = _loadedNoteBitmap;
            }
            else
            {
                ImgNoteSnapshot.Source = null;
            }

            var marker = Vm.SelectedMarker;
            if (marker is not null)
            {
                if (!TxtMarkerTime.IsFocused) TxtMarkerTime.Text = marker.StartTime.ToString("F3", CultureInfo.InvariantCulture);
                SldMarkerVol.Value = marker.Volume;
            }
        }
        finally
        {
            _suppressInspectorEvents = false;
        }
    }

    private void OnLanguageChanged()
    {
        if (DataContext is null) return;
        BtnToggleRecord.Content = Vm.IsRecording ? Loc.T("Btn_RecordStop") : Loc.T("Btn_RecordStart");
        UpdateMetadataReadouts();
        TimelineCanvas?.InvalidateVisual();
    }

    private void UpdateMetadataReadouts()
    {
        TxtMetaA.Text = FormatMeta(Vm.Document.Left);
        TxtMetaB.Text = FormatMeta(Vm.Document.Right);
    }

    private static string FormatMeta(VideoSlot slot)
    {
        if (!slot.HasMedia) return Loc.T("Lbl_NoVideoLoaded");
        var m = slot.Metadata;
        if (m is null) return $"{slot.DisplayName}\n{slot.NaturalWidth}×{slot.NaturalHeight} · {slot.Duration:F2}s";
        var warns = m.Warnings.Count > 0 ? "\n⚠ " + string.Join("\n⚠ ", m.Warnings) : string.Empty;
        return Loc.F("Meta_Format",
            slot.DisplayName, m.Width, m.Height, m.FrameRate.Value, m.FrameRate.Numerator, m.FrameRate.Denominator,
            m.VideoCodec, m.PixelFormat, m.AudioCodec ?? Loc.T("Meta_NoAudio"), m.AudioTrackCount,
            m.Duration, slot.ProxyFilePath is not null ? Loc.T("Meta_ProxyNote") : string.Empty, warns);
    }

    private void UpdateToolButtons()
    {
        Button[] all = [ToolCursor, ToolHand, ToolMarker, ToolText, ToolPencil, ToolArrow, ToolEllipse, ToolCheck, ToolCross];
        foreach (var b in all)
        {
            var match = string.Equals(b.Tag?.ToString(), Vm.ActiveTool.ToString(), StringComparison.Ordinal);
            b.Classes.Set("active", match);
        }
    }

    // --- UI Event Handlers ---

    private async Task<bool> ConfirmDiscardOrSaveIfDirtyAsync(string actionLabel)
    {
        if (!Vm.HasUnsavedChanges) return true;

        var choice = "cancel";
        var dialog = new Window
        {
            Title = Loc.T("Dlg_UnsavedTitle"),
            Width = 420,
            Height = 165,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#0F172A"))
        };

        var btnSave = new Button { Content = Loc.T("Btn_Save"), Classes = { "accent" } };
        var btnDiscard = new Button { Content = Loc.T("Btn_Discard"), Classes = { "studio" } };
        var btnCancel = new Button { Content = Loc.T("Btn_Cancel"), Classes = { "studio" } };

        btnSave.Click += (_, _) => { choice = "save"; dialog.Close(); };
        btnDiscard.Click += (_, _) => { choice = "discard"; dialog.Close(); };
        btnCancel.Click += (_, _) => { choice = "cancel"; dialog.Close(); };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = Loc.F("Dlg_UnsavedPrompt", actionLabel),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Color.Parse("#E2E8F0")),
                    FontSize = 13
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { btnCancel, btnDiscard, btnSave }
                }
            }
        };

        await dialog.ShowDialog(this);
        if (choice == "cancel") return false;
        if (choice == "save")
        {
            await SaveProjectAsync();
            return !Vm.HasUnsavedChanges;
        }
        return true;
    }

    private async Task CreateNewProjectAsync()
    {
        if (!await ConfirmDiscardOrSaveIfDirtyAsync(Loc.T("Dlg_ActNewProject"))) return;
        await Vm.NewProjectAsync();
    }

    private async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardOrSaveIfDirtyAsync(Loc.T("Dlg_ActOpenProject"))) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Pick_OpenProject"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType($"{Loc.T("Pick_ProjectFileType")} / JSON") { Patterns = ["*.ffproj", "*.json"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await Vm.OpenProjectFromPathAsync(path);
    }

    private async Task SaveProjectAsync()
    {
        if (string.IsNullOrWhiteSpace(Vm.ProjectFilePath)) await SaveProjectAsAsync();
        else await Vm.SaveProjectAsync();
    }

    private async Task SaveProjectAsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("Pick_SaveProject"),
            SuggestedFileName = "project.ffproj",
            DefaultExtension = "ffproj",
            FileTypeChoices = [new FilePickerFileType(Loc.T("Pick_ProjectFileType")) { Patterns = ["*.ffproj"] }]
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await Vm.SaveProjectAsync(path);
    }

    private async Task PickAndImportVideoAsync(ViewerSide side)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.F("Pick_ImportVideo", side == ViewerSide.Left ? "A" : "B"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Pick_VideoFiles")) { Patterns = ["*.mp4", "*.mov", "*.mkv", "*.webm", "*.avi", "*.m4v", "*.mts", "*.m2ts", "*.ts", "*.mxf", "*.wmv", "*.flv"] },
                FilePickerFileTypes.All
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await Vm.ImportVideoAsync(side, path);
    }

    private async Task PickAndAddAudioAsync(ViewerSide side)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Pick_AddAudio"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Pick_AudioFiles")) { Patterns = ["*.mp3", "*.wav", "*.m4a", "*.aac", "*.ogg", "*.flac"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await Vm.AddAudioMarkerAsync(side, path);
    }

    private async void OnNewProject(object? s, RoutedEventArgs e) => await CreateNewProjectAsync();
    private async void OnOpenProject(object? s, RoutedEventArgs e) => await OpenProjectAsync();
    private async void OnOpenRecentClick(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: string path } && File.Exists(path))
        {
            if (!await ConfirmDiscardOrSaveIfDirtyAsync(Loc.T("Dlg_ActOpenRecent"))) return;
            await Vm.OpenProjectFromPathAsync(path);
        }
    }
    private void OnClearMediaCache(object? s, RoutedEventArgs e) => Vm.ClearMediaCache();
    private void OnOpenLogsFolder(object? s, RoutedEventArgs e)
    {
        try
        {
            var dir = FrameForge.Core.Diagnostics.AppLogger.LogDirectory;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { }
    }
    private async void OnSaveProject(object? s, RoutedEventArgs e) => await SaveProjectAsync();
    private async void OnSaveProjectAs(object? s, RoutedEventArgs e) => await SaveProjectAsAsync();
    private void OnUndo(object? s, RoutedEventArgs e) => Vm.Undo();
    private void OnRedo(object? s, RoutedEventArgs e) => Vm.Redo();
    private void OnViewSideBySide(object? s, RoutedEventArgs e) { Vm.ViewMode = WorkspaceViewMode.SideBySide; UpdateViewColumns(); }
    private void OnViewSingleA(object? s, RoutedEventArgs e) { Vm.ViewMode = WorkspaceViewMode.SingleA; UpdateViewColumns(); }
    private void OnViewSingleB(object? s, RoutedEventArgs e) { Vm.ViewMode = WorkspaceViewMode.SingleB; UpdateViewColumns(); }

    private void UpdateViewColumns()
    {
        ViewersGrid.ColumnDefinitions[0].Width = Vm.IsLeftVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ViewersGrid.ColumnDefinitions[1].Width = Vm.ViewMode == WorkspaceViewMode.SideBySide ? new GridLength(4) : new GridLength(0);
        ViewersGrid.ColumnDefinitions[2].Width = Vm.IsRightVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void OnSetAnchorA(object? s, RoutedEventArgs e) => Vm.SetSyncAnchor(ViewerSide.Left);
    private void OnSetAnchorB(object? s, RoutedEventArgs e) => Vm.SetSyncAnchor(ViewerSide.Right);
    private void OnToggleSync(object? s, RoutedEventArgs e) => Vm.ToggleSyncEnabled();
    private void OnJumpAnchors(object? s, RoutedEventArgs e) => Vm.JumpToSyncAnchors();
    private void OnRealignSync(object? s, RoutedEventArgs e) => Vm.RealignSyncFollower();
    private void OnClearSync(object? s, RoutedEventArgs e) => Vm.ClearSyncAnchors();
    private void OnAddFeedbackNote(object? s, RoutedEventArgs e) => Vm.CreateFeedbackNote(Vm.ActiveSide);
    private void OnToggleInspector(object? s, RoutedEventArgs e)
    {
        Vm.IsInspectorVisible = !Vm.IsInspectorVisible;
        WorkspaceGrid.ColumnDefinitions[2].Width = Vm.IsInspectorVisible ? new GridLength(4) : new GridLength(0);
        WorkspaceGrid.ColumnDefinitions[3].Width = Vm.IsInspectorVisible ? new GridLength(320) : new GridLength(0);
    }

    private async void OnExportReport(object? s, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("Pick_ReportFolder") });
        var dir = dirs.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(dir)) await Vm.ExportFeedbackReportAsync(dir);
    }

    private async void OnOpenExportDialog(object? s, RoutedEventArgs e) =>
        await new ExportDialog(Vm, Vm.ActiveSide).ShowDialog(this);

    private async void OnToggleLanguage(object? s, RoutedEventArgs e) =>
        await Vm.ToggleLanguageAsync();

    private async void OnOpenShortcuts(object? s, RoutedEventArgs e) =>
        await new ShortcutsDialog().ShowDialog(this);

    private async void OnRestoreDraft(object? s, RoutedEventArgs e) => await Vm.RestoreDraftAsync();
    private async void OnDiscardDraft(object? s, RoutedEventArgs e) => await Vm.DiscardDraftAsync();

    private void OnSelectTool(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: string name } && Enum.TryParse<EditorTool>(name, out var tool))
            Vm.ActiveTool = tool;
    }

    private async void OnImportVideoA(object? s, RoutedEventArgs e) => await PickAndImportVideoAsync(ViewerSide.Left);
    private async void OnImportVideoB(object? s, RoutedEventArgs e) => await PickAndImportVideoAsync(ViewerSide.Right);
    private async void OnGenerateProxyA(object? s, RoutedEventArgs e) => await Vm.GenerateProxyForSideAsync(ViewerSide.Left);
    private async void OnGenerateProxyB(object? s, RoutedEventArgs e) => await Vm.GenerateProxyForSideAsync(ViewerSide.Right);
    private void OnOpenPipA(object? s, RoutedEventArgs e) => new PiPWindow(Vm, ViewerSide.Left).Show();
    private void OnOpenPipB(object? s, RoutedEventArgs e) => new PiPWindow(Vm, ViewerSide.Right).Show();

    private void OnTogglePlayA(object? s, RoutedEventArgs e) => Vm.TogglePlay(ViewerSide.Left);
    private void OnTogglePlayB(object? s, RoutedEventArgs e) => Vm.TogglePlay(ViewerSide.Right);
    private void OnStepBackA(object? s, RoutedEventArgs e) => Vm.StepFrame(ViewerSide.Left, -1);
    private void OnStepForwardA(object? s, RoutedEventArgs e) => Vm.StepFrame(ViewerSide.Left, 1);
    private void OnStepBackB(object? s, RoutedEventArgs e) => Vm.StepFrame(ViewerSide.Right, -1);
    private void OnStepForwardB(object? s, RoutedEventArgs e) => Vm.StepFrame(ViewerSide.Right, 1);
    private void OnLoopInA(object? s, RoutedEventArgs e) => Vm.SetLoopIn(ViewerSide.Left);
    private void OnLoopOutA(object? s, RoutedEventArgs e) => Vm.SetLoopOut(ViewerSide.Left);
    private void OnClearLoopA(object? s, RoutedEventArgs e) => Vm.ClearLoop(ViewerSide.Left);
    private void OnLoopInB(object? s, RoutedEventArgs e) => Vm.SetLoopIn(ViewerSide.Right);
    private void OnLoopOutB(object? s, RoutedEventArgs e) => Vm.SetLoopOut(ViewerSide.Right);
    private void OnClearLoopB(object? s, RoutedEventArgs e) => Vm.ClearLoop(ViewerSide.Right);
    private void OnTimeRulerA(object? s, RoutedEventArgs e) => Vm.ToggleTimeRuler(ViewerSide.Left);
    private void OnTimeRulerB(object? s, RoutedEventArgs e) => Vm.ToggleTimeRuler(ViewerSide.Right);
    private async void OnAddAudioA(object? s, RoutedEventArgs e) => await PickAndAddAudioAsync(ViewerSide.Left);
    private async void OnAddAudioB(object? s, RoutedEventArgs e) => await PickAndAddAudioAsync(ViewerSide.Right);
    private void OnResetViewA(object? s, RoutedEventArgs e) => Vm.ResetView(ViewerSide.Left);
    private void OnResetViewB(object? s, RoutedEventArgs e) => Vm.ResetView(ViewerSide.Right);

    private void OnSpeedChangedA(object? s, SelectionChangedEventArgs e) => ApplySpeedCombo(ViewerSide.Left, CmbSpeedA);
    private void OnSpeedChangedB(object? s, SelectionChangedEventArgs e) => ApplySpeedCombo(ViewerSide.Right, CmbSpeedB);
    private void ApplySpeedCombo(ViewerSide side, ComboBox cmb)
    {
        if (DataContext is null) return;
        if (cmb.SelectedItem is ComboBoxItem { Tag: string tag } && double.TryParse(tag, CultureInfo.InvariantCulture, out var rate))
            Vm.SetPlaybackRate(side, rate);
    }

    private void OnToggleMuteA(object? s, RoutedEventArgs e) => Vm.ToggleVideoMute(ViewerSide.Left);
    private void OnToggleMuteB(object? s, RoutedEventArgs e) => Vm.ToggleVideoMute(ViewerSide.Right);
    private void OnToggleMuteMarkersA(object? s, RoutedEventArgs e) => Vm.ToggleMarkersMuted(ViewerSide.Left);
    private void OnToggleMuteMarkersB(object? s, RoutedEventArgs e) => Vm.ToggleMarkersMuted(ViewerSide.Right);
    private void OnVolumeChangedA(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (DataContext is not null) Vm.SetVolume(ViewerSide.Left, e.NewValue); }
    private void OnVolumeChangedB(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (DataContext is not null) Vm.SetVolume(ViewerSide.Right, e.NewValue); }
    private void OnMarkersVolumeChangedA(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (DataContext is not null) Vm.SetMarkersVolume(ViewerSide.Left, e.NewValue); }
    private void OnMarkersVolumeChangedB(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (DataContext is not null) Vm.SetMarkersVolume(ViewerSide.Right, e.NewValue); }

    private void OnTimelineZoomOut(object? s, RoutedEventArgs e) { if (DataContext is not null) Vm.TimelineZoom = TimelineLayoutEngine.ClampZoom(Vm.TimelineZoom / 1.5); }
    private void OnTimelineZoomIn(object? s, RoutedEventArgs e) { if (DataContext is not null) Vm.TimelineZoom = TimelineLayoutEngine.ClampZoom(Vm.TimelineZoom * 1.5); }
    private void OnTimelineZoomReset(object? s, RoutedEventArgs e) { if (DataContext is null) return; Vm.TimelineZoom = 1.0; Vm.TimelineScrollSeconds = 0; TimelineCanvas?.InvalidateVisual(); }
    private void OnTimelineZoomSliderChanged(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) => TimelineCanvas?.InvalidateVisual();

    private void OnApplyPresetClick(object? s, RoutedEventArgs e) { if (s is Button { Tag: StylePreset p }) Vm.ApplyStylePreset(p); }
    private void OnSavePresetClick(object? s, RoutedEventArgs e) { Vm.SaveCustomPreset(TxtNewPresetName.Text ?? string.Empty); TxtNewPresetName.Text = string.Empty; }

    private void OnApplyAnnotationTiming(object? s, RoutedEventArgs e)
    {
        if (_suppressInspectorEvents || Vm.PrimarySelectedAnnotation is not { } ann) return;
        var fps = Vm.Document.GetSlot(ann.Side).FrameRate.Value;
        var div = Vm.TimeUnitFrames ? fps : 1.0;
        double? start = double.TryParse(TxtAnnStart.Text, CultureInfo.InvariantCulture, out var st) ? st / div : null;
        double? end = double.TryParse(TxtAnnEnd.Text, CultureInfo.InvariantCulture, out var en) ? en / div : null;
        Vm.EditSelectedAnnotations(new AnnotationBatchChange { StartTime = start, EndTime = end });
    }

    private void OnApplyAnnotationStyle(object? s, RoutedEventArgs e)
    {
        if (_suppressInspectorEvents) return;
        var color = string.IsNullOrWhiteSpace(TxtAnnColor.Text) ? null : TxtAnnColor.Text.Trim();
        double? size = double.TryParse(TxtAnnSize.Text, CultureInfo.InvariantCulture, out var sz) && sz > 0 ? sz : null;
        Vm.EditSelectedAnnotations(new AnnotationBatchChange { Color = color, Size = size });
    }

    private void OnApplyAnnotationDuration(object? s, RoutedEventArgs e)
    {
        if (DataContext is null || _suppressInspectorEvents) return;
        if (double.TryParse(TxtAnnDuration.Text, CultureInfo.InvariantCulture, out var dur) && dur > 0)
            Vm.EditSelectedAnnotations(new AnnotationBatchChange { Duration = dur });
    }

    private void OnColorSwatchClick(object? s, RoutedEventArgs e)
    {
        if (DataContext is null || s is not Button { Tag: string hex }) return;
        TxtAnnColor.Text = hex;
        if (Vm.SelectedAnnotationIds.Count > 0)
            Vm.EditSelectedAnnotations(new AnnotationBatchChange { Color = hex });
        else if (Enum.TryParse<AnnotationType>(Vm.ActiveTool.ToString(), out var t))
            Vm.RememberToolPreference(t, color: hex);
    }

    private void OnAnnotationOpacityChanged(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DataContext is null || _suppressInspectorEvents || Vm.SelectedAnnotationIds.Count == 0) return;
        Vm.EditSelectedAnnotations(new AnnotationBatchChange { Opacity = e.NewValue });
    }

    private void OnBringToFront(object? s, RoutedEventArgs e) => Vm.BringSelectedToFront();
    private void OnSendToBack(object? s, RoutedEventArgs e) => Vm.SendSelectedToBack();

    private void OnNoteTimingEdited(object? s, RoutedEventArgs e)
    {
        if (DataContext is null || _suppressInspectorEvents || Vm.SelectedNote is null) return;
        double? start = double.TryParse(TxtNoteStart.Text, CultureInfo.InvariantCulture, out var st) ? st : null;
        if (string.IsNullOrWhiteSpace(TxtNoteEnd.Text))
            Vm.UpdateSelectedNote(startTime: start, clearEndTime: true);
        else if (double.TryParse(TxtNoteEnd.Text, CultureInfo.InvariantCulture, out var en))
            Vm.UpdateSelectedNote(startTime: start, endTime: en);
    }

    private void OnMarkerVolumeEdited(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DataContext is null || _suppressInspectorEvents || Vm.SelectedMarker is null) return;
        Vm.UpdateSelectedAudioMarker(volume: e.NewValue);
    }

    private void OnPreviewAudioMarker(object? s, RoutedEventArgs e) => Vm.PreviewSelectedAudioMarker();

    private void OnApplyAnnotationText(object? s, RoutedEventArgs e)
    {
        if (_suppressInspectorEvents || Vm.PrimarySelectedAnnotation is not { Type: AnnotationType.Text } ann) return;
        var text = TxtAnnText.Text ?? string.Empty;
        var (w, h) = AnnotationSceneRenderer.MeasureTextBounds(text, ann.Style.FontSize, ann.Style.FontFamily);
        Vm.UpdateAnnotation(ann.Id, ann with { Text = text, Width = w, Height = h });
    }

    private void OnNudgeAnnBack(object? s, RoutedEventArgs e) { if (Vm.PrimarySelectedAnnotation is { } a) Vm.EditSelectedAnnotations(new AnnotationBatchChange { DeltaTime = -Vm.Document.GetSlot(a.Side).FrameRate.FrameDurationSeconds }); }
    private void OnNudgeAnnForward(object? s, RoutedEventArgs e) { if (Vm.PrimarySelectedAnnotation is { } a) Vm.EditSelectedAnnotations(new AnnotationBatchChange { DeltaTime = Vm.Document.GetSlot(a.Side).FrameRate.FrameDurationSeconds }); }
    private void OnScaleAnnDown(object? s, RoutedEventArgs e) => Vm.EditSelectedAnnotations(new AnnotationBatchChange { Scale = 0.9 });
    private void OnScaleAnnUp(object? s, RoutedEventArgs e) => Vm.EditSelectedAnnotations(new AnnotationBatchChange { Scale = 1.1 });
    private void OnCopySelection(object? s, RoutedEventArgs e) => Vm.CopySelectedAnnotations();
    private void OnDuplicateSelection(object? s, RoutedEventArgs e) => Vm.DuplicateSelection();
    private void OnPasteOtherViewer(object? s, RoutedEventArgs e) { Vm.CopySelectedAnnotations(); Vm.PasteAnnotations(Vm.ActiveSide == ViewerSide.Left ? ViewerSide.Right : ViewerSide.Left); }
    private void OnGroupSelection(object? s, RoutedEventArgs e) => Vm.GroupSelectedAnnotations();
    private void OnUngroupSelection(object? s, RoutedEventArgs e) => Vm.UngroupSelectedAnnotations();
    private void OnDeleteSelection(object? s, RoutedEventArgs e) => Vm.DeleteCurrentSelection();

    private void OnNoteListSelected(object? s, SelectionChangedEventArgs e)
    {
        if (DataContext is null) return;
        if (LstNotes?.SelectedItem is FeedbackNote n)
        {
            Vm.SelectedNoteId = n.Id;
            Vm.Seek(n.Side, n.StartTime);
            SyncInspectorFields();
        }
    }

    private void OnNotePropertyEdited(object? s, SelectionChangedEventArgs e)
    {
        if (DataContext is null || _suppressInspectorEvents || Vm.SelectedNote is null) return;
        Vm.UpdateSelectedNote(
            category: CmbNoteCategory.SelectedIndex >= 0 ? (FeedbackCategory)CmbNoteCategory.SelectedIndex : null,
            severity: CmbNoteSeverity.SelectedIndex >= 0 ? (FeedbackSeverity)CmbNoteSeverity.SelectedIndex : null);
    }

    private void OnNoteCommentLostFocus(object? s, RoutedEventArgs e) { if (DataContext is not null && !_suppressInspectorEvents) Vm.UpdateSelectedNote(comment: TxtNoteComment.Text ?? string.Empty); }
    private void OnNoteResolvedChanged(object? s, RoutedEventArgs e) { if (DataContext is not null && !_suppressInspectorEvents) Vm.UpdateSelectedNote(resolved: ChkNoteResolved?.IsChecked == true); }
    private void OnRecaptureNote(object? s, RoutedEventArgs e) => Vm.UpdateSelectedNote(recaptureSnapshot: true);

    private void OnAudioListSelected(object? s, SelectionChangedEventArgs e)
    {
        if (DataContext is null) return;
        if (LstAudio?.SelectedItem is AudioMarker m)
        {
            Vm.SelectedMarkerId = m.Id;
            Vm.Seek(m.Side, m.StartTime);
            SyncInspectorFields();
        }
    }

    private void OnMarkerTimeEdited(object? s, RoutedEventArgs e)
    {
        if (DataContext is not null && !_suppressInspectorEvents && double.TryParse(TxtMarkerTime.Text, CultureInfo.InvariantCulture, out var t))
            Vm.UpdateSelectedAudioMarker(startTime: t);
    }

    private async void OnRelinkMediaClick(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: MissingMediaItem item })
        {
            if (item.Kind == "video") await PickAndImportVideoAsync(item.Side);
            else await PickAndAddAudioAsync(item.Side);
        }
    }

    private void OnRecSourceChanged(object? s, RoutedEventArgs e)
    {
        if (DataContext is null) return;
        Vm.RecordingSourceKind = RadRecCamera?.IsChecked == true ? CaptureSourceKind.Camera : CaptureSourceKind.Screen;
    }

    private async void OnPickRecordingsDir(object? s, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("Pick_RecordingsFolder") });
        var dir = dirs.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(dir)) Vm.SetRecordingsDirectory(dir);
    }

    private async void OnToggleRecording(object? s, RoutedEventArgs e) => await Vm.ToggleRecordingAsync();
}
