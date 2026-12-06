using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FrameForge.App.Localization;
using FrameForge.Core.Commands;
using FrameForge.Core.Diagnostics;
using FrameForge.Core.Export;
using FrameForge.Core.Models;
using FrameForge.Core.Persistence;
using FrameForge.Core.Sync;
using FrameForge.Media;
using FrameForge.Media.Audio;
using FrameForge.Media.Cache;
using FrameForge.Media.Capture;
using FrameForge.Media.Export;
using FrameForge.Media.Mpv;
using FrameForge.Media.Probe;
using FrameForge.Rendering.Annotations;
using FrameForge.Rendering.Timeline;

namespace FrameForge.App.ViewModels;

public sealed partial class MainWorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly ProjectHistoryStore _history = new();
    private readonly ProjectPersistenceService _persistence = new();
    private readonly FfmpegJobQueue _ffmpegQueue = new();
    private readonly HardwareVideoExporter _exporter;
    private readonly MediaCacheService _mediaCache = new();
    private readonly OpenAlAudioEngine _audioEngine = new();
    private readonly NativeCaptureService _captureService = new();
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _autosaveTimer;

    private readonly HashSet<string> _selectedAnnotationIds = [];
    private List<AnnotationItem> _clipboard = [];
    private (int Width, int Height) _clipboardResolution = (1920, 1080);

    private double _lastAudioTimeA;
    private double _lastAudioTimeB;
    private double _previousVolumeA = 1.0;
    private double _previousVolumeB = 1.0;
    private double _zoomA = 1.0, _panXA, _panYA;
    private double _zoomB = 1.0, _panXB, _panYB;
    private string? _lastPathA, _lastPathB;
    private object? _lastNotesRef, _lastAudioRef, _lastMetaARef, _lastMetaBRef;
    private long _lastSavedRevision;
    private long _lastAutosaveRevision;
    private int _importGenA;
    private int _importGenB;
    private bool _disposed;

    public MpvPlayerInstance? PlayerA { get; }
    public MpvPlayerInstance? PlayerB { get; }
    public bool IsMpvAvailable { get; }

    public ProjectDocument Document => _history.Document;
    public IReadOnlySet<string> SelectedAnnotationIds => _selectedAnnotationIds;
    public HardwareVideoExporter Exporter => _exporter;
    public NativeCaptureService CaptureService => _captureService;

    public WaveformData? WaveformA { get; private set; }
    public WaveformData? WaveformB { get; private set; }
    public IReadOnlyList<FilmstripFrame>? FilmstripA { get; private set; }
    public IReadOnlyList<FilmstripFrame>? FilmstripB { get; private set; }
    public double? SnapGuideTime { get; set; }

    public UserPreferences Preferences { get; private set; } = new();
    public ObservableCollection<StylePreset> StylePresets { get; } = [];
    public ObservableCollection<FeedbackNote> FeedbackNotes { get; } = [];
    public ObservableCollection<AudioMarker> AudioMarkers { get; } = [];
    public ObservableCollection<MissingMediaItem> MissingMedia { get; } = [];
    public ObservableCollection<CaptureDeviceInfo> CameraDevices { get; } = [];
    public ObservableCollection<string> RecentProjects { get; } = [];

    [ObservableProperty] private string _cacheSizeLabel = "0 MB";

    [ObservableProperty] private string? _projectFilePath;
    [ObservableProperty] private string _projectTitle = Loc.T("Vm_UnsavedProject");
    [ObservableProperty] private string _saveStatusLabel = Loc.T("Vm_Saved");
    [ObservableProperty] private string _statusBanner = Loc.T("Vm_ReadyBanner");
    [ObservableProperty] private string _hardwareEncoderLabel = Loc.T("Vm_DetectingGpu");

    [ObservableProperty] private ViewerSide _activeSide = ViewerSide.Left;
    [ObservableProperty] private EditorTool _activeTool = EditorTool.Cursor;
    [ObservableProperty] private WorkspaceViewMode _viewMode = WorkspaceViewMode.SideBySide;
    [ObservableProperty] private bool _showBothTimelineTracks = true;
    [ObservableProperty] private bool _isInspectorVisible = true;
    [ObservableProperty] private int _inspectorTabIndex;

    [ObservableProperty] private double _timeA;
    [ObservableProperty] private double _timeB;
    [ObservableProperty] private bool _isPlayingA;
    [ObservableProperty] private bool _isPlayingB;

    [ObservableProperty] private double _timelineZoom = 1.0;
    [ObservableProperty] private double _timelineScrollSeconds;
    [ObservableProperty] private bool _timelineSnapEnabled = true;
    [ObservableProperty] private double _timelineMaxScroll;
    [ObservableProperty] private bool _isTimelineZoomed;

    [ObservableProperty] private double _volumeA = 1.0;
    [ObservableProperty] private double _volumeB = 1.0;
    [ObservableProperty] private bool _isMutedA;
    [ObservableProperty] private bool _isMutedB;
    [ObservableProperty] private double _markersVolumeA = 1.0;
    [ObservableProperty] private double _markersVolumeB = 1.0;
    [ObservableProperty] private bool _areMarkersMutedA;
    [ObservableProperty] private bool _areMarkersMutedB;
    [ObservableProperty] private int _syncDriverIndex;

    [ObservableProperty] private string? _selectedMarkerId;
    [ObservableProperty] private string? _selectedNoteId;
    [ObservableProperty] private bool _timeUnitFrames;

    [ObservableProperty] private string _syncStatusLabel = Loc.T("Vm_SyncUnconfigured");
    [ObservableProperty] private string _syncDriftTooltip = Loc.T("Vm_SyncTipUnconfigured");
    [ObservableProperty] private bool _isSyncEnabled;
    [ObservableProperty] private bool _canEnableSync;
    [ObservableProperty] private string _anchorALabel = "--";
    [ObservableProperty] private string _anchorBLabel = "--";

    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _recordingElapsed = "00:00";
    [ObservableProperty] private CaptureSourceKind _recordingSourceKind = CaptureSourceKind.Screen;
    [ObservableProperty] private bool _recordingIncludeAudio;
    [ObservableProperty] private string _recordingsDirectory = string.Empty;
    [ObservableProperty] private CaptureDeviceInfo? _selectedCamera;

    [ObservableProperty] private AutosaveDraft? _recoverableDraft;
    [ObservableProperty] private bool _hasUnsavedChanges;

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public bool IsLeftVisible => ViewMode is WorkspaceViewMode.SideBySide or WorkspaceViewMode.SingleA;
    public bool IsRightVisible => ViewMode is WorkspaceViewMode.SideBySide or WorkspaceViewMode.SingleB;
    public bool CanGroupSelection => _selectedAnnotationIds.Count > 1;
    public bool IsLeftActive => ActiveSide == ViewerSide.Left;
    public bool IsRightActive => ActiveSide == ViewerSide.Right;
    public string MuteIconA => IsMutedA ? "🔇" : "🔊";
    public string MuteIconB => IsMutedB ? "🔇" : "🔊";
    public string MarkersMuteIconA => AreMarkersMutedA ? "🔇" : "♫";
    public string MarkersMuteIconB => AreMarkersMutedB ? "🔇" : "♫";
    public string LanguageButtonLabel => Loc.IsSpanish ? "ES" : "EN";
    public string ViewerAHeaderTitle => string.IsNullOrWhiteSpace(Document.Left.DisplayName) ? Loc.T("Lbl_DropPrompt") : Document.Left.DisplayName;
    public string ViewerBHeaderTitle => string.IsNullOrWhiteSpace(Document.Right.DisplayName) ? Loc.T("Lbl_DropPrompt") : Document.Right.DisplayName;
    public string CacheSizeDisplayLabel => Loc.F("Vm_CacheSizeFmt", CacheSizeLabel);
    public string HardwareEncoderFooterLabel => Loc.F("Vm_GpuEncoderFooter", HardwareEncoderLabel);
    public string SyncButtonLabel => IsSyncEnabled ? Loc.T("Btn_SyncOn") : Loc.T("Btn_SyncOff");
    public string SelectionSummaryLabel
    {
        get
        {
            if (_selectedAnnotationIds.Count == 0) return Loc.T("Vm_NoSelection");
            var primary = PrimarySelectedAnnotation;
            if (primary is not null && !string.IsNullOrEmpty(primary.GroupId))
                return Loc.F("Vm_GroupSelection", _selectedAnnotationIds.Count);
            return _selectedAnnotationIds.Count > 1
                ? Loc.F("Vm_MultiSelection", _selectedAnnotationIds.Count)
                : Loc.F("Vm_SingleSelection", primary?.Type);
        }
    }

    public AnnotationItem? PrimarySelectedAnnotation =>
        _selectedAnnotationIds.Count > 0
            ? Document.Annotations.FirstOrDefault(a => _selectedAnnotationIds.Contains(a.Id))
            : null;

    public AudioMarker? SelectedMarker =>
        SelectedMarkerId is not null ? Document.AudioMarkers.FirstOrDefault(m => m.Id == SelectedMarkerId) : null;

    public FeedbackNote? SelectedNote =>
        SelectedNoteId is not null ? Document.FeedbackNotes.FirstOrDefault(n => n.Id == SelectedNoteId) : null;

    public string TimecodeA => FormatReadout(TimeA, Document.Left);
    public string TimecodeB => FormatReadout(TimeB, Document.Right);
    public string TimeRulerLabelA => FormatTimeRuler(TimeA, Document.Left);
    public string TimeRulerLabelB => FormatTimeRuler(TimeB, Document.Right);

    public event Action<ViewerSide>? ViewportRefreshRequested;
    public event Action? TimelineRefreshRequested;
    public event Action? InspectorRefreshRequested;
    public event Action? MetadataRefreshRequested;
    public event Action<ViewerSide>? ZoomPanVisualChanged;

    public (double Zoom, double PanX, double PanY) GetZoomPan(ViewerSide side) =>
        side == ViewerSide.Left ? (_zoomA, _panXA, _panYA) : (_zoomB, _panXB, _panYB);

    private void RaiseAllVisuals()
    {
        ViewportRefreshRequested?.Invoke(ViewerSide.Left);
        ViewportRefreshRequested?.Invoke(ViewerSide.Right);
        TimelineRefreshRequested?.Invoke();
    }

    public MainWorkspaceViewModel()
    {
        _exporter = new HardwareVideoExporter(_ffmpegQueue);
        _history.DocumentChanged += OnDocumentChanged;

        IsMpvAvailable = NativeLibraryResolver.IsLibMpvAvailable();
        if (IsMpvAvailable)
        {
            try
            {
                PlayerA = new MpvPlayerInstance();
                PlayerB = new MpvPlayerInstance();
                WirePlayer(PlayerA, ViewerSide.Left);
                WirePlayer(PlayerB, ViewerSide.Right);
            }
            catch (Exception ex)
            {
                StatusBanner = Loc.F("Vm_MpvInitError", ex.Message);
            }
        }
        else
        {
            StatusBanner = Loc.T("Vm_MpvMissing");
        }

        Loc.LanguageChanged += OnLanguageChanged;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _clockTimer.Tick += OnClockTick;
        _clockTimer.Start();

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _autosaveTimer.Tick += async (_, _) => await TryAutosaveAsync();
        _autosaveTimer.Start();

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        Preferences = await _persistence.LoadPreferencesAsync();
        var cliLang = Loc.ParseLanguageLaunchArg(Program.LaunchArgs);
        if (string.IsNullOrWhiteSpace(cliLang) && !string.IsNullOrWhiteSpace(Preferences.Language))
            Loc.SetLanguage(Preferences.Language);

        RecordingsDirectory = Preferences.RecordingsDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "FrameForge");

        RefreshStylePresetsList();

        RecentProjects.Clear();
        foreach (var rp in Preferences.RecentProjects.Where(File.Exists)) RecentProjects.Add(rp);

        // Background LRU cache pruning (cap at 2 GB) + initial cache size readout
        _ = Task.Run(() =>
        {
            _mediaCache.PruneCacheLru();
            var mb = _mediaCache.GetCacheSizeBytes() / (1024.0 * 1024.0);
            Dispatcher.UIThread.Post(() => CacheSizeLabel = $"{mb:F1} MB");
        });

        var encoder = await _exporter.DetectBestH264EncoderAsync();
        HardwareEncoderLabel = encoder.Label;

        var cameras = await _captureService.ListCameraDevicesAsync();
        CameraDevices.Clear();
        foreach (var cam in cameras) CameraDevices.Add(cam);
        SelectedCamera = CameraDevices.FirstOrDefault();

        // Check CLI --biblioteca-project launch argument
        var cliProject = ProjectPersistenceService.ParseBibliotecaLaunchArg(Program.LaunchArgs);
        if (!string.IsNullOrWhiteSpace(cliProject) && File.Exists(cliProject))
        {
            await OpenProjectFromPathAsync(cliProject);
            StatusBanner = Loc.F("Vm_OpenedFromLibrary", Path.GetFileName(cliProject));
        }
        else
        {
            var draft = await _persistence.ReadAutosaveAsync();
            if (draft is not null && (draft.Project.Left.HasMedia || draft.Project.Right.HasMedia || draft.Project.Annotations.Count > 0))
            {
                RecoverableDraft = draft;
            }
        }
    }

    private void WirePlayer(MpvPlayerInstance player, ViewerSide side)
    {
        player.TimeChanged += t =>
        {
            if (player.IsSeeking) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (player.IsSeeking) return;
                if (side == ViewerSide.Left) TimeA = t;
                else TimeB = t;
                OnPropertyChanged(side == ViewerSide.Left ? nameof(TimecodeA) : nameof(TimecodeB));
                if (Document.GetSlot(side).TimeRulerStart.HasValue)
                    OnPropertyChanged(side == ViewerSide.Left ? nameof(TimeRulerLabelA) : nameof(TimeRulerLabelB));
                ViewportRefreshRequested?.Invoke(side);
                TimelineRefreshRequested?.Invoke();
            }, DispatcherPriority.Render);
        };

        player.DurationChanged += dur =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                var slot = Document.GetSlot(side);
                if (Math.Abs(slot.Duration - dur) > 0.05)
                {
                    _history.ApplyWithoutHistory(d => d.WithSlot(side, slot with { Duration = dur }));
                }
            });
        };

        player.PauseChanged += paused =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (side == ViewerSide.Left) IsPlayingA = !paused;
                else IsPlayingB = !paused;
                if (paused) _audioEngine.StopAll(side);
            });
        };

        player.VideoSizeChanged += (w, h) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                var slot = Document.GetSlot(side);
                if (w > 0 && h > 0 && (slot.NaturalWidth != w || slot.NaturalHeight != h))
                {
                    _history.ApplyWithoutHistory(d => d.WithSlot(side, slot with { NaturalWidth = w, NaturalHeight = h }));
                    ZoomPanVisualChanged?.Invoke(side);
                }
            });
        };
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        if (IsRecording)
        {
            var el = _captureService.Elapsed;
            RecordingElapsed = $"{(int)el.TotalMinutes:D2}:{el.Seconds:D2}";
        }

        // Enforce A-B loop & audio markers for each viewer
        ProcessPlaybackTick(ViewerSide.Left, PlayerA, ref _lastAudioTimeA);
        ProcessPlaybackTick(ViewerSide.Right, PlayerB, ref _lastAudioTimeB);

        // Smooth A/B sync lock + drift diagnostics (only notify when changed)
        var sync = Document.Sync;
        if (sync.CanEnable)
        {
            var diag = MasterSyncEngine.ComputeDiagnostics(
                sync, TimeA, TimeB,
                Document.Left.Duration, Document.Right.Duration,
                Document.Left.FrameRate, Document.Right.FrameRate);

            var nextLabel = diag.Status switch
            {
                SyncStatus.Locked => Loc.T("Vm_SyncLocked"),
                SyncStatus.Drifting => Loc.F("Vm_SyncDriftFmt", (diag.DriftSeconds ?? 0) * 1000.0),
                _ => Loc.T("Vm_SyncUnconfigured")
            };
            if (SyncStatusLabel != nextLabel) SyncStatusLabel = nextLabel;

            var nextTip = diag.DriftSeconds.HasValue
                ? Loc.F("Vm_SyncTipDetail", diag.DriftSeconds.Value * 1000.0, diag.DriftFrames ?? 0, (diag.ToleranceSeconds ?? 0.04) * 1000.0)
                : Loc.T("Vm_SyncTipUnconfigured");
            if (SyncDriftTooltip != nextTip) SyncDriftTooltip = nextTip;
        }
        else if (SyncStatusLabel != Loc.T("Vm_SyncUnconfigured"))
        {
            SyncStatusLabel = Loc.T("Vm_SyncUnconfigured");
            SyncDriftTooltip = Loc.T("Vm_SyncTipUnconfigured");
        }

        if (sync.Enabled && sync.CanEnable)
        {
            var driverSide = sync.DriverSide;
            var followerSide = MasterSyncEngine.Opposite(driverSide);
            var driverPlayer = GetPlayer(driverSide);
            var followerPlayer = GetPlayer(followerSide);
            var driverPlaying = driverSide == ViewerSide.Left ? IsPlayingA : IsPlayingB;

            if (driverPlayer is not null && followerPlayer is not null && driverPlaying)
            {
                var followerSlot = Document.GetSlot(followerSide);
                var corr = MasterSyncEngine.ComputeFollowerCorrection(
                    sync,
                    driverPlayer.CurrentTime,
                    followerPlayer.CurrentTime,
                    followerSlot.Duration,
                    Document.GetSlot(driverSide).PlaybackRate,
                    followerSlot.FrameRate,
                    isPlaying: true);

                if (corr.NeedsHardSeek)
                {
                    followerPlayer.SeekExact(corr.TargetTime);
                    followerPlayer.SetPlaybackRate(Document.GetSlot(driverSide).PlaybackRate);
                }
                else
                {
                    followerPlayer.SetPlaybackRate(corr.RecommendedPlaybackRate);
                }
            }
        }
    }

    private void ProcessPlaybackTick(ViewerSide side, MpvPlayerInstance? player, ref double lastAudioTime)
    {
        if (player is null || player.IsPaused) return;

        var slot = Document.GetSlot(side);
        var current = player.CurrentTime;

        if (!slot.AreMarkersMuted)
        {
            var triggered = MasterSyncEngine.FindTriggeredMarkers(Document.AudioMarkers, side, lastAudioTime, current);
            foreach (var marker in triggered)
            {
                _audioEngine.Play(side, marker.FilePath, marker.Volume * slot.AudioMarkersVolume, slot.PlaybackRate);
            }
        }
        lastAudioTime = current;

        if (slot.HasValidLoop && current >= slot.LoopEnd!.Value)
        {
            player.SeekExact(slot.LoopStart!.Value);
            _audioEngine.StopAll(side);
            lastAudioTime = slot.LoopStart.Value;
        }
    }

    public MpvPlayerInstance? GetPlayer(ViewerSide side) => side == ViewerSide.Left ? PlayerA : PlayerB;
    public double GetCurrentTime(ViewerSide side) => side == ViewerSide.Left ? TimeA : TimeB;

    public TimelineRenderState BuildTimelineRenderState() => new()
    {
        Document = Document,
        LeftTime = TimeA,
        RightTime = TimeB,
        ActiveSide = ActiveSide,
        ShowBothTracks = ShowBothTimelineTracks,
        Zoom = TimelineZoom,
        ScrollOffsetSeconds = TimelineScrollSeconds,
        SelectedAnnotationIds = _selectedAnnotationIds,
        SelectedMarkerId = SelectedMarkerId,
        SelectedNoteId = SelectedNoteId,
        LeftWaveform = WaveformA,
        RightWaveform = WaveformB,
        LeftFilmstrip = FilmstripA,
        RightFilmstrip = FilmstripB,
        SnapGuideTime = SnapGuideTime,
        Labels = Loc.GetTimelineLabels()
    };

    // --- Media Import & Proxies ---

    public async Task ImportVideoAsync(ViewerSide side, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        var gen = side == ViewerSide.Left ? Interlocked.Increment(ref _importGenA) : Interlocked.Increment(ref _importGenB);
        ActiveSide = side;
        StatusBanner = Loc.F("Vm_LoadingFile", Path.GetFileName(filePath));

        var baseSlot = Document.GetSlot(side) with
        {
            FilePath = filePath,
            ProxyFilePath = null,
            DisplayName = Path.GetFileName(filePath),
            Zoom = 1.0,
            PanX = 0,
            PanY = 0,
            LoopStart = null,
            LoopEnd = null
        };

        _history.Execute($"Cargar vídeo {(side == ViewerSide.Left ? "A" : "B")}", d => d.WithSlot(side, baseSlot));
        SetZoomPan(side, 1.0, 0, 0, commitToDocument: false);
        GetPlayer(side)?.LoadFile(filePath);
        _audioEngine.StopAll(side);

        // Off-thread ffprobe + waveform + filmstrip hydration with stale-generation guard
        try
        {
            var meta = await FfprobeService.AnalyzeAsync(filePath);
            var currentGen = side == ViewerSide.Left ? _importGenA : _importGenB;
            if (currentGen != gen) return;

            var enriched = Document.GetSlot(side) with
            {
                Duration = meta.Duration > 0 ? meta.Duration : Document.GetSlot(side).Duration,
                FrameRate = meta.FrameRate,
                NaturalWidth = meta.Width > 0 ? meta.Width : Document.GetSlot(side).NaturalWidth,
                NaturalHeight = meta.Height > 0 ? meta.Height : Document.GetSlot(side).NaturalHeight,
                Metadata = meta
            };
            _history.ApplyWithoutHistory(d => d.WithSlot(side, enriched));
            ZoomPanVisualChanged?.Invoke(side);
            StatusBanner = $"{Path.GetFileName(filePath)} · {meta.Width}×{meta.Height} @ {meta.FrameRate.Value:F2} fps ({meta.VideoCodec})";

            // Extract waveform and filmstrip asynchronously
            _ = Task.Run(async () =>
            {
                var wf = await _mediaCache.ExtractWaveformAsync(filePath, enriched.Duration);
                var fs = await _mediaCache.ExtractFilmstripAsync(filePath, enriched.Duration, 24);
                Dispatcher.UIThread.Post(() =>
                {
                    if ((side == ViewerSide.Left ? _importGenA : _importGenB) != gen)
                    {
                        DisposeFilmstrip(fs);
                        return;
                    }
                    if (side == ViewerSide.Left) { DisposeFilmstrip(FilmstripA); WaveformA = wf; FilmstripA = fs; }
                    else { DisposeFilmstrip(FilmstripB); WaveformB = wf; FilmstripB = fs; }
                    RefreshCacheSizeLabel();
                    TimelineRefreshRequested?.Invoke();
                });
            });
        }
        catch (Exception ex)
        {
            StatusBanner = Loc.F("Vm_LoadedNoProbe", ex.Message);
        }
    }

    public async Task GenerateProxyForSideAsync(ViewerSide side)
    {
        var slot = Document.GetSlot(side);
        if (string.IsNullOrWhiteSpace(slot.FilePath) || !File.Exists(slot.FilePath)) return;

        StatusBanner = Loc.T("Vm_GeneratingProxy");
        try
        {
            var proxyPath = await _mediaCache.CreateSmartProxyAsync(
                slot.FilePath,
                _ffmpegQueue,
                sec => Dispatcher.UIThread.Post(() =>
                {
                    var pct = slot.Duration > 0 ? Math.Clamp(sec / slot.Duration * 100, 0, 99) : 0;
                    StatusBanner = $"{Loc.T("Vm_GeneratingProxy")} {pct:F0}%";
                }));

            var currentTime = GetCurrentTime(side);
            _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { ProxyFilePath = proxyPath }));
            GetPlayer(side)?.LoadFile(proxyPath);
            await Task.Delay(150);
            GetPlayer(side)?.SeekExact(currentTime);
            StatusBanner = Loc.T("Vm_ProxyActive");
        }
        catch (Exception ex)
        {
            StatusBanner = Loc.F("Vm_ProxyError", ex.Message);
        }
    }

    // --- Transport & Synchronization ---

    public void TogglePlay(ViewerSide side)
    {
        ActiveSide = side;
        var slot = Document.GetSlot(side);
        if (!slot.HasMedia) return;

        var isPlaying = side == ViewerSide.Left ? IsPlayingA : IsPlayingB;
        var nextPlay = !isPlaying;

        if (Document.Sync.Enabled && Document.Sync.CanEnable)
        {
            SetSyncDriver(side);
            if (nextPlay) RealignSyncFollower();
            PlayerA?.SetPaused(!nextPlay);
            PlayerB?.SetPaused(!nextPlay);
        }
        else
        {
            GetPlayer(side)?.SetPaused(!nextPlay);
        }
    }

    public void Seek(ViewerSide side, double seconds, bool isScrubbing = false)
    {
        ActiveSide = side;
        var slot = Document.GetSlot(side);
        var target = Math.Max(0, slot.Duration > 0 ? Math.Min(slot.Duration, seconds) : seconds);
        var previous = GetCurrentTime(side);
        var fastKeyframes = isScrubbing && Math.Abs(target - previous) > 0.5;

        var player = GetPlayer(side);
        if (player is not null && !player.IsPaused)
        {
            _audioEngine.StopAll(side);
            player.SetPaused(true);
        }
        player?.SeekExact(target, fastKeyframes);

        if (side == ViewerSide.Left) { TimeA = target; _lastAudioTimeA = target; }
        else { TimeB = target; _lastAudioTimeB = target; }

        var syncedFollower = false;
        if (Document.Sync.Enabled && Document.Sync.CanEnable)
        {
            SetSyncDriver(side);
            var followerSide = MasterSyncEngine.Opposite(side);
            var followerSlot = Document.GetSlot(followerSide);
            var expected = MasterSyncEngine.ComputeExpectedFollowerTime(Document.Sync, target, followerSlot.Duration);
            if (expected.HasValue)
            {
                var fp = GetPlayer(followerSide);
                if (fp is not null && !fp.IsPaused)
                {
                    _audioEngine.StopAll(followerSide);
                    fp.SetPaused(true);
                }
                fp?.SeekExact(expected.Value, fastKeyframes);
                if (followerSide == ViewerSide.Left) { TimeA = expected.Value; _lastAudioTimeA = expected.Value; }
                else { TimeB = expected.Value; _lastAudioTimeB = expected.Value; }
                syncedFollower = true;
            }
        }

        OnPropertyChanged(side == ViewerSide.Left ? nameof(TimecodeA) : nameof(TimecodeB));
        if (slot.TimeRulerStart.HasValue)
            OnPropertyChanged(side == ViewerSide.Left ? nameof(TimeRulerLabelA) : nameof(TimeRulerLabelB));

        if (syncedFollower)
        {
            OnPropertyChanged(side == ViewerSide.Left ? nameof(TimecodeB) : nameof(TimecodeA));
            RaiseAllVisuals();
        }
        else
        {
            ViewportRefreshRequested?.Invoke(side);
            TimelineRefreshRequested?.Invoke();
        }
    }

    public void StepFrame(ViewerSide side, int delta)
    {
        ActiveSide = side;
        if (Document.Sync.Enabled && Document.Sync.CanEnable)
        {
            SetSyncDriver(side);
            PlayerA?.SetPaused(true);
            PlayerB?.SetPaused(true);
            var (nextA, nextB) = MasterSyncEngine.ComputeSyncedStep(
                Document.Sync, TimeA, TimeB,
                Document.Left.Duration, Document.Right.Duration,
                Document.Left.FrameRate, Document.Right.FrameRate,
                delta);
            PlayerA?.SeekExact(nextA);
            PlayerB?.SeekExact(nextB);
            TimeA = nextA;
            TimeB = nextB;
        }
        else
        {
            var player = GetPlayer(side);
            player?.SetPaused(true);
            if (Math.Abs(delta) == 1 && player is not null)
            {
                player.StepFrame(delta);
            }
            else
            {
                var step = Document.GetSlot(side).FrameRate.FrameDurationSeconds * delta;
                Seek(side, GetCurrentTime(side) + step);
            }
        }

        RaiseAllVisuals();
    }

    public void SetVolume(ViewerSide side, double volume)
    {
        var clamped = Math.Clamp(volume, 0, 1);
        if (side == ViewerSide.Left)
        {
            if (clamped > 0.001) _previousVolumeA = clamped;
            VolumeA = clamped;
            IsMutedA = clamped <= 0.001;
            OnPropertyChanged(nameof(MuteIconA));
        }
        else
        {
            if (clamped > 0.001) _previousVolumeB = clamped;
            VolumeB = clamped;
            IsMutedB = clamped <= 0.001;
            OnPropertyChanged(nameof(MuteIconB));
        }
        _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { Volume = clamped }), markDirty: true);
        GetPlayer(side)?.SetVolume(clamped);
    }

    public void ToggleVideoMute(ViewerSide side)
    {
        if (side == ViewerSide.Left)
        {
            if (IsMutedA || VolumeA <= 0.001)
                SetVolume(ViewerSide.Left, _previousVolumeA > 0.05 ? _previousVolumeA : 1.0);
            else
            {
                _previousVolumeA = VolumeA;
                SetVolume(ViewerSide.Left, 0);
            }
        }
        else
        {
            if (IsMutedB || VolumeB <= 0.001)
                SetVolume(ViewerSide.Right, _previousVolumeB > 0.05 ? _previousVolumeB : 1.0);
            else
            {
                _previousVolumeB = VolumeB;
                SetVolume(ViewerSide.Right, 0);
            }
        }
    }

    public void SetPlaybackRate(ViewerSide side, double rate)
    {
        var clamped = Math.Clamp(rate, 0.1, 4.0);
        if (Document.Sync.Enabled)
        {
            _history.ApplyWithoutHistory(d => d
                .WithSlot(ViewerSide.Left, d.Left with { PlaybackRate = clamped })
                .WithSlot(ViewerSide.Right, d.Right with { PlaybackRate = clamped }), markDirty: true);
            PlayerA?.SetPlaybackRate(clamped);
            PlayerB?.SetPlaybackRate(clamped);
        }
        else
        {
            _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { PlaybackRate = clamped }), markDirty: true);
            GetPlayer(side)?.SetPlaybackRate(clamped);
        }
    }

    public void SetMarkersVolume(ViewerSide side, double volume)
    {
        var clamped = Math.Clamp(volume, 0, 1);
        if (side == ViewerSide.Left) MarkersVolumeA = clamped;
        else MarkersVolumeB = clamped;
        _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { AudioMarkersVolume = clamped }), markDirty: true);
    }

    public void ToggleMarkersMuted(ViewerSide side)
    {
        var muted = !Document.GetSlot(side).AreMarkersMuted;
        if (side == ViewerSide.Left) { AreMarkersMutedA = muted; OnPropertyChanged(nameof(MarkersMuteIconA)); }
        else { AreMarkersMutedB = muted; OnPropertyChanged(nameof(MarkersMuteIconB)); }
        _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { AreMarkersMuted = muted }), markDirty: true);
        if (muted) _audioEngine.StopAll(side);
    }

    public void PreviewSelectedAudioMarker()
    {
        if (SelectedMarker is not { } marker || !File.Exists(marker.FilePath)) return;
        var slot = Document.GetSlot(marker.Side);
        _audioEngine.Play(marker.Side, marker.FilePath, marker.Volume * slot.AudioMarkersVolume, 1.0);
    }

    public void BringSelectedToFront()
    {
        if (_selectedAnnotationIds.Count == 0) return;
        var maxZ = Document.Annotations.Count == 0 ? 1 : Document.Annotations.Max(a => a.ZIndex);
        _history.Execute("Traer al frente", d => d with
        {
            Annotations = d.Annotations.Select(a => _selectedAnnotationIds.Contains(a.Id) ? a with { ZIndex = ++maxZ } : a).ToList()
        });
    }

    public void SendSelectedToBack()
    {
        if (_selectedAnnotationIds.Count == 0) return;
        var minZ = Document.Annotations.Count == 0 ? 1 : Document.Annotations.Min(a => a.ZIndex);
        _history.Execute("Enviar atrás", d => d with
        {
            Annotations = d.Annotations.Select(a => _selectedAnnotationIds.Contains(a.Id) ? a with { ZIndex = --minZ } : a).ToList()
        });
    }

    public void ToggleTimeRuler(ViewerSide side)
    {
        var slot = Document.GetSlot(side);
        var next = slot.TimeRulerStart.HasValue ? (double?)null : GetCurrentTime(side);
        _history.ApplyWithoutHistory(d => d.WithSlot(side, slot with { TimeRulerStart = next }));
        OnPropertyChanged(side == ViewerSide.Left ? nameof(TimeRulerLabelA) : nameof(TimeRulerLabelB));
    }

    public void SetLoopIn(ViewerSide side) =>
        _history.Execute("Marcar inicio A–B", d => d.WithSlot(side, d.GetSlot(side) with { LoopStart = GetCurrentTime(side) }));

    public void SetLoopOut(ViewerSide side) =>
        _history.Execute("Marcar fin A–B", d => d.WithSlot(side, d.GetSlot(side) with { LoopEnd = GetCurrentTime(side) }));

    public void ClearLoop(ViewerSide side) =>
        _history.Execute("Limpiar bucle A–B", d => d.WithSlot(side, d.GetSlot(side) with { LoopStart = null, LoopEnd = null }));

    public void ResetView(ViewerSide side)
    {
        SetZoomPan(side, 1.0, 0, 0, commitToDocument: true);
        TimelineZoom = 1.0;
        TimelineScrollSeconds = 0;
        TimelineRefreshRequested?.Invoke();
    }

    /// <summary>
    /// Zero-allocation GPU viewport pan/zoom. Mutates live viewport fields without firing
    /// DocumentChanged, File.Exists, or collection rebuilds on every mouse move.
    /// </summary>
    public void SetZoomPan(ViewerSide side, double zoom, double panX, double panY, bool commitToDocument = false)
    {
        if (side == ViewerSide.Left)
        {
            _zoomA = zoom;
            _panXA = panX;
            _panYA = panY;
        }
        else
        {
            _zoomB = zoom;
            _panXB = panX;
            _panYB = panY;
        }

        ZoomPanVisualChanged?.Invoke(side);
        ViewportRefreshRequested?.Invoke(side);

        if (commitToDocument)
            CommitZoomPanToDocument(side);
    }

    public void CommitZoomPanToDocument(ViewerSide side)
    {
        var (z, px, py) = GetZoomPan(side);
        var slot = Document.GetSlot(side);
        if (Math.Abs(slot.Zoom - z) < 0.0001 && Math.Abs(slot.PanX - px) < 0.1 && Math.Abs(slot.PanY - py) < 0.1)
            return;
        _history.ApplyWithoutHistory(d => d.WithSlot(side, d.GetSlot(side) with { Zoom = z, PanX = px, PanY = py }));
    }

    // --- Sync Anchors ---

    public void SetSyncAnchor(ViewerSide side)
    {
        var t = GetCurrentTime(side);
        _history.Execute($"Fijar ancla {(side == ViewerSide.Left ? "A" : "B")}", d =>
            d with
            {
                Sync = side == ViewerSide.Left
                    ? d.Sync with { AnchorLeft = t }
                    : d.Sync with { AnchorRight = t }
            });
    }

    public void ToggleSyncEnabled()
    {
        if (!Document.Sync.CanEnable) return;
        _history.Execute("Alternar sincronización", d => d with { Sync = d.Sync with { Enabled = !d.Sync.Enabled } });
    }

    public void SetSyncDriver(ViewerSide driver)
    {
        if (Document.Sync.DriverSide == driver) return;
        _history.ApplyWithoutHistory(d => d with { Sync = d.Sync with { DriverSide = driver } });
    }

    public void JumpToSyncAnchors()
    {
        if (Document.Sync.AnchorLeft is not { } targetLeft || Document.Sync.AnchorRight is not { } targetRight) return;
        PlayerA?.SetPaused(true);
        PlayerB?.SetPaused(true);
        PlayerA?.SeekExact(targetLeft);
        PlayerB?.SeekExact(targetRight);
        TimeA = targetLeft;
        TimeB = targetRight;
        RaiseAllVisuals();
    }

    public void RealignSyncFollower()
    {
        if (!Document.Sync.CanEnable) return;
        var driver = Document.Sync.DriverSide;
        var follower = MasterSyncEngine.Opposite(driver);
        var expected = MasterSyncEngine.ComputeExpectedFollowerTime(
            Document.Sync, GetCurrentTime(driver), Document.GetSlot(follower).Duration);
        if (!expected.HasValue) return;
        GetPlayer(follower)?.SeekExact(expected.Value);
        if (follower == ViewerSide.Left) TimeA = expected.Value;
        else TimeB = expected.Value;
        RaiseAllVisuals();
    }

    public void ClearSyncAnchors() =>
        _history.Execute("Limpiar anclas", d => d with { Sync = new SyncConfiguration() });

    // --- Annotations, Groups, Clipboard & Presets ---

    public ToolStylePreference GetToolPreference(AnnotationType type) =>
        Preferences.ToolStyles.TryGetValue(type, out var pref) ? pref : new ToolStylePreference("#F97316", 8);

    public void RememberToolPreference(AnnotationType type, string? color = null, double? size = null)
    {
        var current = GetToolPreference(type);
        Preferences.ToolStyles[type] = new ToolStylePreference(color ?? current.Color, size ?? current.Size);
        _ = _persistence.SavePreferencesAsync(Preferences);
    }

    public void BeginHistoryTransaction(string label) => _history.BeginTransaction(label);
    public void CommitHistoryTransaction()
    {
        _history.CommitTransaction();
        InspectorRefreshRequested?.Invoke();
    }

    public void AddAnnotation(AnnotationItem item)
    {
        _history.Execute("Añadir anotación", d => DocumentOperations.AddAnnotation(d, item));
        SetSelectedAnnotations(item.Side, [item.Id], additive: false);
    }

    public void UpdateAnnotation(string id, AnnotationItem updated) =>
        _history.Execute("Actualizar anotación", d => DocumentOperations.UpdateAnnotation(d, id, _ => updated));

    public void EditSelectedAnnotations(AnnotationBatchChange change)
    {
        if (_selectedAnnotationIds.Count == 0) return;
        var primary = PrimarySelectedAnnotation;
        if (primary is not null && (change.Color is not null || change.Size.HasValue))
            RememberToolPreference(primary.Type, change.Color, change.Size);
        _history.Execute("Editar selección", d => DocumentOperations.EditSelectedAnnotations(d, _selectedAnnotationIds, change));
    }

    public void SetSelectedAnnotations(ViewerSide side, IReadOnlyList<string> ids, bool additive)
    {
        ActiveSide = side;
        if (!additive) _selectedAnnotationIds.Clear();
        foreach (var id in ids)
        {
            if (additive && _selectedAnnotationIds.Contains(id)) _selectedAnnotationIds.Remove(id);
            else _selectedAnnotationIds.Add(id);
        }

        // Expand selection to include group siblings
        if (_selectedAnnotationIds.Count > 0)
        {
            var expanded = DocumentOperations.ExpandSelectionWithGroups(Document, _selectedAnnotationIds);
            _selectedAnnotationIds.Clear();
            foreach (var a in expanded) _selectedAnnotationIds.Add(a.Id);
            SelectedMarkerId = null;
            SelectedNoteId = null;
            InspectorTabIndex = 0;
        }

        NotifySelectionChanged();
    }

    public void SelectClipFromTimeline(ViewerSide side, TimelineClip clip, bool additive)
    {
        ActiveSide = side;
        switch (clip.Kind)
        {
            case TimelineClipKind.Annotation:
                SetSelectedAnnotations(side, [clip.Id], additive);
                break;
            case TimelineClipKind.AudioMarker:
                _selectedAnnotationIds.Clear();
                SelectedNoteId = null;
                SelectedMarkerId = clip.Id;
                InspectorTabIndex = 2;
                NotifySelectionChanged();
                break;
            case TimelineClipKind.FeedbackNote:
                _selectedAnnotationIds.Clear();
                SelectedMarkerId = null;
                SelectedNoteId = clip.Id;
                InspectorTabIndex = 1;
                NotifySelectionChanged();
                break;
        }
    }

    public void UpdateClipTimingFromTimeline(TimelineClip clip, double start, double end)
    {
        switch (clip.Kind)
        {
            case TimelineClipKind.Annotation:
                if (_selectedAnnotationIds.Count > 1 && _selectedAnnotationIds.Contains(clip.Id) && Math.Abs((end - start) - (clip.EndTime - clip.StartTime)) < 0.005)
                {
                    var current = Document.Annotations.FirstOrDefault(a => a.Id == clip.Id);
                    var dt = start - (current?.StartTime ?? clip.StartTime);
                    _history.Execute("Mover selección", d => DocumentOperations.EditSelectedAnnotations(d, _selectedAnnotationIds, new AnnotationBatchChange { DeltaTime = dt }));
                }
                else
                {
                    _history.Execute("Editar tiempo de anotación", d => DocumentOperations.UpdateAnnotation(d, clip.Id, a => a with { StartTime = start, EndTime = end }));
                }
                break;
            case TimelineClipKind.AudioMarker:
                _history.Execute("Mover marcador de audio", d => DocumentOperations.UpdateAudioMarker(d, clip.Id, m => m with { StartTime = start }));
                break;
            case TimelineClipKind.FeedbackNote:
                _history.Execute("Editar tiempo de nota", d => DocumentOperations.UpdateFeedbackNote(d, clip.Id, n => n with { StartTime = start, EndTime = end > start ? end : null }));
                break;
        }
    }

    public void GroupSelectedAnnotations()
    {
        if (_selectedAnnotationIds.Count < 2) return;
        IReadOnlyList<string> members = Array.Empty<string>();
        _history.Execute("Agrupar anotaciones", d =>
        {
            var res = DocumentOperations.GroupAnnotations(d, _selectedAnnotationIds);
            members = res.MemberIds;
            return res.Document;
        });
        if (members.Count > 0) SetSelectedAnnotations(ActiveSide, members, false);
    }

    public void UngroupSelectedAnnotations()
    {
        var first = PrimarySelectedAnnotation;
        if (first is null || string.IsNullOrEmpty(first.GroupId)) return;
        _history.Execute("Desagrupar anotaciones", d => DocumentOperations.UngroupAnnotations(d, first.Id));
        SetSelectedAnnotations(first.Side, [first.Id], false);
    }

    public void CopySelectedAnnotations()
    {
        var items = DocumentOperations.ExpandSelectionWithGroups(Document, _selectedAnnotationIds);
        if (items.Count == 0) return;
        _clipboard = [.. items];
        var slot = Document.GetSlot(items[0].Side);
        _clipboardResolution = (slot.NaturalWidth, slot.NaturalHeight);
        StatusBanner = Loc.F("Vm_CopiedAnnotations", _clipboard.Count);
    }

    public void PasteAnnotations(ViewerSide targetSide)
    {
        if (_clipboard.Count == 0) return;
        IReadOnlyList<string> createdIds = Array.Empty<string>();
        _history.Execute("Pegar anotaciones", d =>
        {
            var res = DocumentOperations.PasteAnnotations(
                d, _clipboard, _clipboardResolution.Width, _clipboardResolution.Height, targetSide, GetCurrentTime(targetSide));
            createdIds = res.CreatedIds;
            return res.Document;
        });
        if (createdIds.Count > 0) SetSelectedAnnotations(targetSide, createdIds, false);
    }

    public void DuplicateSelection()
    {
        CopySelectedAnnotations();
        PasteAnnotations(ActiveSide);
    }

    public void DeleteCurrentSelection()
    {
        if (_selectedAnnotationIds.Count > 0)
        {
            _history.Execute("Eliminar anotaciones", d => DocumentOperations.DeleteAnnotations(d, _selectedAnnotationIds));
            _selectedAnnotationIds.Clear();
            NotifySelectionChanged();
        }
        else if (SelectedMarkerId is not null)
        {
            var id = SelectedMarkerId;
            _history.Execute("Eliminar marcador de audio", d => DocumentOperations.RemoveAudioMarker(d, id));
            SelectedMarkerId = null;
            NotifySelectionChanged();
        }
        else if (SelectedNoteId is not null)
        {
            var id = SelectedNoteId;
            _history.Execute("Eliminar nota de feedback", d => DocumentOperations.RemoveFeedbackNote(d, id));
            SelectedNoteId = null;
            NotifySelectionChanged();
        }
    }

    public void ApplyStylePreset(StylePreset preset)
    {
        if (_selectedAnnotationIds.Count > 0)
        {
            var primary = PrimarySelectedAnnotation;
            var size = primary?.Type == AnnotationType.Text ? preset.FontSize : preset.StrokeWidth;
            EditSelectedAnnotations(new AnnotationBatchChange { Color = preset.Color, Size = size });
        }
        else
        {
            foreach (AnnotationType type in Enum.GetValues<AnnotationType>())
            {
                Preferences.ToolStyles[type] = new ToolStylePreference(
                    preset.Color,
                    type == AnnotationType.Text ? preset.FontSize : preset.StrokeWidth);
            }
            _ = _persistence.SavePreferencesAsync(Preferences);
            StatusBanner = Loc.F("Vm_PresetApplied", preset.Name);
        }
    }

    public void SaveCustomPreset(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var primary = PrimarySelectedAnnotation;
        var color = primary?.Style.StrokeColor ?? "#F97316";
        var stroke = primary?.Style.StrokeWidth ?? 8;
        var font = primary?.Style.FontSize ?? 42;
        var preset = new StylePreset(Guid.NewGuid().ToString("N"), name.Trim(), color, stroke, font, false);
        Preferences.StylePresets.Add(preset);
        StylePresets.Add(preset);
        _ = _persistence.SavePreferencesAsync(Preferences);
        StatusBanner = Loc.F("Vm_PresetSaved", preset.Name);
    }

    // --- Audio Markers & Feedback Notes ---

    public async Task AddAudioMarkerAsync(ViewerSide side, string filePath)
    {
        if (!File.Exists(filePath)) return;
        var marker = new AudioMarker
        {
            Side = side,
            StartTime = GetCurrentTime(side),
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Volume = 1.0
        };
        _history.Execute("Añadir marcador de audio", d => DocumentOperations.AddAudioMarker(d, marker));
        await _audioEngine.PreloadAsync(filePath);
        _selectedAnnotationIds.Clear();
        SelectedNoteId = null;
        SelectedMarkerId = marker.Id;
        InspectorTabIndex = 2;
        NotifySelectionChanged();
    }

    public void UpdateSelectedAudioMarker(double? startTime = null, double? volume = null)
    {
        if (SelectedMarkerId is null) return;
        var id = SelectedMarkerId;
        _history.Execute("Editar marcador de audio", d => DocumentOperations.UpdateAudioMarker(d, id, m => m with
        {
            StartTime = startTime.HasValue ? Math.Max(0, startTime.Value) : m.StartTime,
            Volume = volume.HasValue ? Math.Clamp(volume.Value, 0, 1) : m.Volume
        }));
    }

    public void CreateFeedbackNote(ViewerSide side)
    {
        var time = GetCurrentTime(side);
        var snapshotPath = CaptureCompositeSnapshot(side, time);
        var note = new FeedbackNote
        {
            Side = side,
            StartTime = time,
            Category = FeedbackCategory.Technique,
            Severity = FeedbackSeverity.Info,
            Comment = string.Empty,
            SnapshotPath = snapshotPath
        };
        _history.Execute("Añadir nota de feedback", d => DocumentOperations.AddFeedbackNote(d, note));
        _selectedAnnotationIds.Clear();
        SelectedMarkerId = null;
        SelectedNoteId = note.Id;
        InspectorTabIndex = 1;
        NotifySelectionChanged();
    }

    public void UpdateSelectedNote(
        string? comment = null,
        FeedbackCategory? category = null,
        FeedbackSeverity? severity = null,
        double? startTime = null,
        double? endTime = null,
        bool? clearEndTime = null,
        bool? resolved = null,
        bool recaptureSnapshot = false)
    {
        if (SelectedNote is not { } current) return;
        var snapPath = recaptureSnapshot ? CaptureCompositeSnapshot(current.Side, current.StartTime) : current.SnapshotPath;
        _history.Execute("Editar nota de feedback", d => DocumentOperations.UpdateFeedbackNote(d, current.Id, n => n with
        {
            Comment = comment ?? n.Comment,
            Category = category ?? n.Category,
            Severity = severity ?? n.Severity,
            StartTime = startTime.HasValue ? Math.Max(0, startTime.Value) : n.StartTime,
            EndTime = clearEndTime == true ? null : (endTime ?? n.EndTime),
            Resolved = resolved ?? n.Resolved,
            SnapshotPath = snapPath
        }));
    }

    private string? CaptureCompositeSnapshot(ViewerSide side, double time)
    {
        try
        {
            var snapDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FrameForge", "Snapshots");
            Directory.CreateDirectory(snapDir);
            var rawPath = Path.Combine(snapDir, $"raw_{Guid.NewGuid():N}.png");
            var finalPath = Path.Combine(snapDir, $"snap_{Guid.NewGuid():N}.png");

            GetPlayer(side)?.CaptureVideoScreenshotToFile(rawPath);
            if (!File.Exists(rawPath)) return null;

            using var baseBmp = SkiaSharp.SKBitmap.Decode(rawPath);
            if (baseBmp is null) return rawPath;

            using var canvas = new SkiaSharp.SKCanvas(baseBmp);
            var slot = Document.GetSlot(side);
            AnnotationSceneRenderer.Render(
                canvas,
                Document.Annotations.Where(a => a.Side == side).ToList(),
                Document.FeedbackNotes.Where(n => n.Side == side).ToList(),
                time,
                slot.Duration,
                baseBmp.Width,
                baseBmp.Height,
                new RenderOverlayOptions(ShowSelectionChrome: false));
            canvas.Flush();

            using var img = SkiaSharp.SKImage.FromBitmap(baseBmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 95);
            File.WriteAllBytes(finalPath, data.ToArray());
            try { File.Delete(rawPath); } catch { }
            return finalPath;
        }
        catch
        {
            return null;
        }
    }

    // --- Quick Recording ---

    public async Task ToggleRecordingAsync()
    {
        if (IsRecording)
        {
            var filePath = await _captureService.StopRecordingAsync();
            IsRecording = false;
            RecordingElapsed = "00:00";
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                await ImportVideoAsync(ViewerSide.Right, filePath);
                StatusBanner = Loc.F("Vm_RecordingSaved", Path.GetFileName(filePath));
            }
            else
            {
                StatusBanner = Loc.T("Vm_RecordingEmpty");
            }
        }
        else
        {
            try
            {
                var dir = string.IsNullOrWhiteSpace(RecordingsDirectory)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "FrameForge")
                    : RecordingsDirectory;
                await _captureService.StartRecordingAsync(
                    RecordingSourceKind,
                    dir,
                    SelectedCamera?.Id,
                    includeAudio: RecordingIncludeAudio);
                IsRecording = true;
                StatusBanner = Loc.T("Vm_RecordingActive");
            }
            catch (Exception ex)
            {
                StatusBanner = Loc.F("Vm_RecordingError", ex.Message);
            }
        }
    }

    public void SetRecordingsDirectory(string dir)
    {
        RecordingsDirectory = dir;
        Preferences = Preferences with { RecordingsDirectory = dir };
        _ = _persistence.SavePreferencesAsync(Preferences);
    }

    // --- Persistence, Autosave & Reports ---

    public async Task SaveProjectAsync(string? targetPath = null)
    {
        var path = targetPath ?? ProjectFilePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        SaveStatusLabel = Loc.T("Vm_Saving");
        try
        {
            CommitZoomPanToDocument(ViewerSide.Left);
            CommitZoomPanToDocument(ViewerSide.Right);
            await _persistence.SaveProjectAsync(path, Document);
            await _persistence.ClearAutosaveAsync(path);
            ProjectFilePath = path;
            ProjectTitle = Path.GetFileName(path);
            _lastSavedRevision = _history.Revision;
            _lastAutosaveRevision = _history.Revision;
            HasUnsavedChanges = false;
            SaveStatusLabel = Loc.T("Vm_Saved");
            RecoverableDraft = null;
            RecordRecentProject(path);
            StatusBanner = Loc.F("Vm_ProjectSaved", ProjectTitle);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save project to '{path}'", ex);
            SaveStatusLabel = Loc.T("Vm_SaveError");
            StatusBanner = Loc.F("Vm_ProjectSaveError", ex.Message);
        }
    }

    public async Task NewProjectAsync()
    {
        await LoadDocumentIntoWorkspaceAsync(ProjectDocument.CreateEmpty(), null, markSaved: true);
        TimeA = 0;
        TimeB = 0;
        _lastAudioTimeA = 0;
        _lastAudioTimeB = 0;
        TimelineZoom = 1.0;
        TimelineScrollSeconds = 0;
        await _persistence.ClearAutosaveAsync();
        RecoverableDraft = null;
        OnPropertyChanged(nameof(TimecodeA));
        OnPropertyChanged(nameof(TimecodeB));
        OnPropertyChanged(nameof(TimeRulerLabelA));
        OnPropertyChanged(nameof(TimeRulerLabelB));
        StatusBanner = Loc.T("Vm_NewProjectCreated");
    }

    public async Task OpenProjectFromPathAsync(string filePath)
    {
        var loaded = await _persistence.LoadProjectAsync(filePath);
        await LoadDocumentIntoWorkspaceAsync(loaded, filePath, markSaved: true);
        RecordRecentProject(filePath);
    }

    public void ClearMediaCache()
    {
        _mediaCache.ClearCache();
        RefreshCacheSizeLabel();
        StatusBanner = Loc.T("Vm_CacheCleared");
    }

    private void RefreshCacheSizeLabel()
    {
        var mb = _mediaCache.GetCacheSizeBytes() / (1024.0 * 1024.0);
        CacheSizeLabel = $"{mb:F1} MB";
    }

    private void RecordRecentProject(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        Preferences.RecentProjects.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        Preferences.RecentProjects.Insert(0, full);
        if (Preferences.RecentProjects.Count > 8)
            Preferences.RecentProjects.RemoveRange(8, Preferences.RecentProjects.Count - 8);

        RecentProjects.Clear();
        foreach (var rp in Preferences.RecentProjects) RecentProjects.Add(rp);
        _ = _persistence.SavePreferencesAsync(Preferences);
    }

    private static void DisposeFilmstrip(IReadOnlyList<FilmstripFrame>? frames)
    {
        if (frames is null) return;
        foreach (var f in frames)
        {
            try { f.Thumbnail.Dispose(); } catch { }
        }
    }

    public async Task RestoreDraftAsync()
    {
        if (RecoverableDraft is null) return;
        var draft = RecoverableDraft;
        RecoverableDraft = null;
        await LoadDocumentIntoWorkspaceAsync(draft.Project, null, markSaved: false);
        StatusBanner = Loc.T("Vm_DraftRestored");
    }

    public async Task DiscardDraftAsync()
    {
        RecoverableDraft = null;
        await _persistence.ClearAutosaveAsync();
    }

    public async Task ExportFeedbackReportAsync(string outputDir)
    {
        await FeedbackReportExporter.ExportToDirectoryAsync(Document, outputDir);
        StatusBanner = Loc.F("Vm_ReportExported", outputDir);
    }

    private async Task LoadDocumentIntoWorkspaceAsync(ProjectDocument loaded, string? filePath, bool markSaved)
    {
        _audioEngine.StopAll();
        _selectedAnnotationIds.Clear();
        SelectedMarkerId = null;
        SelectedNoteId = null;
        WaveformA = WaveformB = null;
        DisposeFilmstrip(FilmstripA);
        DisposeFilmstrip(FilmstripB);
        FilmstripA = FilmstripB = null;

        _history.Reset(loaded);
        ProjectFilePath = filePath;
        ProjectTitle = filePath is not null ? Path.GetFileName(filePath) : Loc.T("Vm_UnsavedProject");
        _lastSavedRevision = markSaved ? _history.Revision : -1;
        HasUnsavedChanges = !markSaved;
        SaveStatusLabel = markSaved ? Loc.T("Vm_Saved") : Loc.T("Vm_UnsavedChanges");

        TimelineZoom = loaded.TimelineZoom;
        TimelineSnapEnabled = loaded.TimelineSnapEnabled;

        if (loaded.Left.ActivePlaybackPath is { } pathA && File.Exists(pathA))
        {
            PlayerA?.LoadFile(pathA);
            PlayerA?.SetVolume(loaded.Left.Volume);
            PlayerA?.SetPlaybackRate(loaded.Left.PlaybackRate);
            _ = HydrateVisualCachesAsync(ViewerSide.Left, pathA, loaded.Left.Duration);
        }
        else PlayerA?.Unload();

        if (loaded.Right.ActivePlaybackPath is { } pathB && File.Exists(pathB))
        {
            PlayerB?.LoadFile(pathB);
            PlayerB?.SetVolume(loaded.Right.Volume);
            PlayerB?.SetPlaybackRate(loaded.Right.PlaybackRate);
            _ = HydrateVisualCachesAsync(ViewerSide.Right, pathB, loaded.Right.Duration);
        }
        else PlayerB?.Unload();

        foreach (var marker in loaded.AudioMarkers)
            if (File.Exists(marker.FilePath)) _ = _audioEngine.PreloadAsync(marker.FilePath);

        VolumeA = loaded.Left.Volume;
        IsMutedA = VolumeA <= 0.001;
        VolumeB = loaded.Right.Volume;
        IsMutedB = VolumeB <= 0.001;
        MarkersVolumeA = loaded.Left.AudioMarkersVolume;
        AreMarkersMutedA = loaded.Left.AreMarkersMuted;
        MarkersVolumeB = loaded.Right.AudioMarkersVolume;
        AreMarkersMutedB = loaded.Right.AreMarkersMuted;
        OnPropertyChanged(nameof(MuteIconA));
        OnPropertyChanged(nameof(MuteIconB));
        OnPropertyChanged(nameof(MarkersMuteIconA));
        OnPropertyChanged(nameof(MarkersMuteIconB));

        _zoomA = loaded.Left.Zoom; _panXA = loaded.Left.PanX; _panYA = loaded.Left.PanY;
        _zoomB = loaded.Right.Zoom; _panXB = loaded.Right.PanX; _panYB = loaded.Right.PanY;
        ZoomPanVisualChanged?.Invoke(ViewerSide.Left);
        ZoomPanVisualChanged?.Invoke(ViewerSide.Right);
        RefreshCollections(forceAll: true);
        RaiseAllVisuals();
        InspectorRefreshRequested?.Invoke();
        MetadataRefreshRequested?.Invoke();
        await Task.CompletedTask;
    }

    private async Task HydrateVisualCachesAsync(ViewerSide side, string path, double duration)
    {
        if (duration <= 0)
        {
            try
            {
                var meta = await FfprobeService.AnalyzeAsync(path);
                duration = meta.Duration;
            }
            catch { return; }
        }
        var wf = await _mediaCache.ExtractWaveformAsync(path, duration);
        var fs = await _mediaCache.ExtractFilmstripAsync(path, duration, 24);
        Dispatcher.UIThread.Post(() =>
        {
            if (side == ViewerSide.Left) { DisposeFilmstrip(FilmstripA); WaveformA = wf; FilmstripA = fs; }
            else { DisposeFilmstrip(FilmstripB); WaveformB = wf; FilmstripB = fs; }
            RefreshCacheSizeLabel();
            TimelineRefreshRequested?.Invoke();
        });
    }

    private async Task TryAutosaveAsync()
    {
        if (_history.Revision == _lastAutosaveRevision) return;
        if (!Document.Left.HasMedia && !Document.Right.HasMedia && Document.Annotations.Count == 0 && Document.FeedbackNotes.Count == 0)
            return;

        try
        {
            await _persistence.SaveAutosaveAsync(Document, ProjectFilePath);
            _lastAutosaveRevision = _history.Revision;
        }
        catch { }
    }

    // --- Undo/Redo & State Sync ---

    public void Undo()
    {
        if (_history.Undo()) NotifySelectionChanged();
    }

    public void Redo()
    {
        if (_history.Redo()) NotifySelectionChanged();
    }

    partial void OnActiveSideChanged(ViewerSide value)
    {
        OnPropertyChanged(nameof(IsLeftActive));
        OnPropertyChanged(nameof(IsRightActive));
        TimelineRefreshRequested?.Invoke();
    }

    partial void OnIsSyncEnabledChanged(bool value) => OnPropertyChanged(nameof(SyncButtonLabel));

    partial void OnSyncDriverIndexChanged(int value) =>
        SetSyncDriver(value == 1 ? ViewerSide.Right : ViewerSide.Left);

    partial void OnTimelineZoomChanged(double value)
    {
        var maxDur = Math.Max(1.0, Math.Max(Document.Left.Duration, Document.Right.Duration));
        var zoom = TimelineLayoutEngine.ClampZoom(value);
        IsTimelineZoomed = zoom > 1.01;
        TimelineMaxScroll = Math.Max(0, maxDur - maxDur / zoom);
        if (TimelineScrollSeconds > TimelineMaxScroll)
            TimelineScrollSeconds = TimelineMaxScroll;
        TimelineRefreshRequested?.Invoke();
    }

    partial void OnTimelineScrollSecondsChanged(double value) => TimelineRefreshRequested?.Invoke();

    public void SaveLayoutPreferences(double inspectorWidth, double timelineHeight)
    {
        Preferences = Preferences with
        {
            InspectorWidth = Math.Clamp(inspectorWidth, 240, 520),
            TimelineHeight = Math.Clamp(timelineHeight, 140, 480)
        };
        _ = _persistence.SavePreferencesAsync(Preferences);
    }

    partial void OnViewModeChanged(WorkspaceViewMode value)
    {
        OnPropertyChanged(nameof(IsLeftVisible));
        OnPropertyChanged(nameof(IsRightVisible));
    }

    partial void OnTimelineSnapEnabledChanged(bool value) =>
        _history.ApplyWithoutHistory(d => d with { TimelineSnapEnabled = value });

    public async Task ToggleLanguageAsync()
    {
        var next = Loc.ToggleLanguage();
        Preferences = Preferences with { Language = next };
        await _persistence.SavePreferencesAsync(Preferences);
        StatusBanner = Loc.T("Vm_LanguageSwitched");
    }

    private void RefreshStylePresetsList()
    {
        StylePresets.Clear();
        foreach (var preset in Preferences.StylePresets)
            StylePresets.Add(Loc.LocalizePreset(preset));
    }

    private void OnLanguageChanged()
    {
        if (string.IsNullOrWhiteSpace(ProjectFilePath))
            ProjectTitle = Loc.T("Vm_UnsavedProject");
        SaveStatusLabel = HasUnsavedChanges ? Loc.T("Vm_UnsavedChanges") : Loc.T("Vm_Saved");
        if (!Document.Sync.CanEnable)
        {
            SyncStatusLabel = Loc.T("Vm_SyncUnconfigured");
            SyncDriftTooltip = Loc.T("Vm_SyncTipUnconfigured");
        }
        else
        {
            SyncStatusLabel = Loc.T("Vm_SyncLocked");
        }
        RefreshStylePresetsList();
        OnPropertyChanged(nameof(LanguageButtonLabel));
        OnPropertyChanged(nameof(SyncButtonLabel));
        OnPropertyChanged(nameof(SelectionSummaryLabel));
        OnPropertyChanged(nameof(ViewerAHeaderTitle));
        OnPropertyChanged(nameof(ViewerBHeaderTitle));
        OnPropertyChanged(nameof(CacheSizeDisplayLabel));
        OnPropertyChanged(nameof(HardwareEncoderFooterLabel));
        TimelineRefreshRequested?.Invoke();
    }

    partial void OnCacheSizeLabelChanged(string value) => OnPropertyChanged(nameof(CacheSizeDisplayLabel));
    partial void OnHardwareEncoderLabelChanged(string value) => OnPropertyChanged(nameof(HardwareEncoderFooterLabel));

    private void OnDocumentChanged(ProjectDocument doc)
    {
        HasUnsavedChanges = _history.Revision != _lastSavedRevision;
        SaveStatusLabel = HasUnsavedChanges ? Loc.T("Vm_UnsavedChanges") : Loc.T("Vm_Saved");
        OnPropertyChanged(nameof(ViewerAHeaderTitle));
        OnPropertyChanged(nameof(ViewerBHeaderTitle));

        IsSyncEnabled = doc.Sync.Enabled;
        CanEnableSync = doc.Sync.CanEnable;
        SyncDriverIndex = doc.Sync.DriverSide == ViewerSide.Right ? 1 : 0;
        AnchorALabel = doc.Sync.AnchorLeft.HasValue ? $"{doc.Sync.AnchorLeft.Value:F3}s" : "--";
        AnchorBLabel = doc.Sync.AnchorRight.HasValue ? $"{doc.Sync.AnchorRight.Value:F3}s" : "--";

        // During interactive drags (transactions), avoid rebuilding collections/disk checks on every frame
        if (!_history.IsInTransaction)
            RefreshCollections(forceAll: false);

        if (!ReferenceEquals(_lastMetaARef, doc.Left.Metadata) || !ReferenceEquals(_lastMetaBRef, doc.Right.Metadata))
        {
            _lastMetaARef = doc.Left.Metadata;
            _lastMetaBRef = doc.Right.Metadata;
            MetadataRefreshRequested?.Invoke();
        }

        OnPropertyChanged(nameof(Document));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));

        if (_history.IsInTransaction)
        {
            ViewportRefreshRequested?.Invoke(ActiveSide);
            TimelineRefreshRequested?.Invoke();
        }
        else
        {
            NotifySelectionChanged();
        }
    }

    private void RefreshCollections(bool forceAll)
    {
        if (forceAll || !ReferenceEquals(_lastNotesRef, Document.FeedbackNotes))
        {
            _lastNotesRef = Document.FeedbackNotes;
            FeedbackNotes.Clear();
            foreach (var n in Document.FeedbackNotes.OrderBy(n => n.StartTime)) FeedbackNotes.Add(n);
        }

        var audioChanged = forceAll || !ReferenceEquals(_lastAudioRef, Document.AudioMarkers);
        if (audioChanged)
        {
            _lastAudioRef = Document.AudioMarkers;
            AudioMarkers.Clear();
            foreach (var m in Document.AudioMarkers.OrderBy(m => m.StartTime)) AudioMarkers.Add(m);
        }

        if (forceAll || audioChanged || _lastPathA != Document.Left.FilePath || _lastPathB != Document.Right.FilePath)
        {
            _lastPathA = Document.Left.FilePath;
            _lastPathB = Document.Right.FilePath;
            MissingMedia.Clear();
            foreach (var item in ProjectPersistenceService.FindMissingMedia(Document)) MissingMedia.Add(item);
        }
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(PrimarySelectedAnnotation));
        OnPropertyChanged(nameof(SelectedMarker));
        OnPropertyChanged(nameof(SelectedNote));
        OnPropertyChanged(nameof(CanGroupSelection));
        OnPropertyChanged(nameof(SelectionSummaryLabel));
        InspectorRefreshRequested?.Invoke();
        RaiseAllVisuals();
    }

    private static string FormatReadout(double time, VideoSlot slot)
    {
        var fps = slot.FrameRate.Value;
        var frame = (int)Math.Round(time * fps);
        return $"{time:F3}s / {slot.Duration:F2}s · F{frame} ({fps:F2} fps)";
    }

    private static string FormatTimeRuler(double time, VideoSlot slot)
    {
        if (!slot.TimeRulerStart.HasValue) return string.Empty;
        var delta = Math.Abs(time - slot.TimeRulerStart.Value);
        var frames = (int)Math.Round(delta * slot.FrameRate.Value);
        return $"Δ {delta:F3}s ({frames}f)";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
        _clockTimer.Stop();
        _autosaveTimer.Stop();
        _captureService.Dispose();
        _ffmpegQueue.Dispose();
        _audioEngine.Dispose();
        DisposeFilmstrip(FilmstripA);
        DisposeFilmstrip(FilmstripB);
        FilmstripA = FilmstripB = null;
        PlayerA?.Dispose();
        PlayerB?.Dispose();
    }
}
