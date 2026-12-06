using System.Text.Json.Serialization;

namespace FrameForge.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ViewerSide
{
    Left,
    Right
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EditorTool
{
    Cursor,
    Hand,
    Marker,
    Text,
    Pencil,
    Arrow,
    Ellipse,
    Check,
    Cross
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AnnotationType
{
    Marker,
    Text,
    Pencil,
    Arrow,
    Ellipse,
    Check,
    Cross
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FeedbackCategory
{
    Timing,
    Technique,
    Audio,
    Visual,
    Good,
    Other
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FeedbackSeverity
{
    Info,
    Minor,
    Major,
    Critical
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SyncStatus
{
    Unconfigured,
    Locked,
    Drifting
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkspaceViewMode
{
    SideBySide,
    SingleA,
    SingleB
}

public sealed record FrameRate(int Numerator, int Denominator)
{
    public static readonly FrameRate Default = new(30, 1);

    [JsonIgnore]
    public double Value => Denominator > 0 && Numerator > 0 ? (double)Numerator / Denominator : 30.0;

    [JsonIgnore]
    public double FrameDurationSeconds => 1.0 / Math.Max(1.0, Value);

    public static FrameRate FromDouble(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0.1 || fps > 1000)
            return Default;
        // Preserve common NTSC rational rates cleanly
        if (Math.Abs(fps - 23.976) < 0.01) return new(24000, 1001);
        if (Math.Abs(fps - 29.97) < 0.01) return new(30000, 1001);
        if (Math.Abs(fps - 59.94) < 0.01) return new(60000, 1001);
        var rounded = (int)Math.Round(fps * 1000);
        return new(rounded, 1000);
    }

    public static FrameRate ParseRational(string? rational)
    {
        if (string.IsNullOrWhiteSpace(rational)) return Default;
        var parts = rational.Split('/');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var num) &&
            int.TryParse(parts[1], out var den) &&
            num > 0 && den > 0)
        {
            return new(num, den);
        }
        return double.TryParse(rational, System.Globalization.CultureInfo.InvariantCulture, out var val)
            ? FromDouble(val)
            : Default;
    }
}

public sealed record Point2D(double X, double Y);

public sealed record Rect2D(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;

    public bool Contains(Point2D p) =>
        p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;

    public bool Intersects(Rect2D other) =>
        X <= other.Right && Right >= other.X && Y <= other.Bottom && Bottom >= other.Y;
}

public sealed record MediaMetadata(
    string? FormatName,
    double Duration,
    FrameRate FrameRate,
    int Width,
    int Height,
    string? VideoCodec,
    string? AudioCodec,
    int AudioTrackCount,
    long? BitRate,
    string? PixelFormat,
    int RotationDegrees,
    IReadOnlyList<string> Warnings);

public sealed record VideoSlot
{
    public ViewerSide Side { get; init; }
    public string? FilePath { get; init; }
    public string? ProxyFilePath { get; init; }
    public string? DisplayName { get; init; }
    public double Duration { get; init; }
    public FrameRate FrameRate { get; init; } = FrameRate.Default;
    public int NaturalWidth { get; init; } = 1920;
    public int NaturalHeight { get; init; } = 1080;
    public double Volume { get; init; } = 1.0;
    public double PlaybackRate { get; init; } = 1.0;
    public double AudioMarkersVolume { get; init; } = 1.0;
    public bool AreMarkersMuted { get; init; }
    public double? LoopStart { get; init; }
    public double? LoopEnd { get; init; }
    public double? TimeRulerStart { get; init; }
    public double Zoom { get; init; } = 1.0;
    public double PanX { get; init; }
    public double PanY { get; init; }
    public MediaMetadata? Metadata { get; init; }

    [JsonIgnore]
    public bool HasMedia => !string.IsNullOrWhiteSpace(FilePath);

    [JsonIgnore]
    public string? ActivePlaybackPath =>
        !string.IsNullOrWhiteSpace(ProxyFilePath) && File.Exists(ProxyFilePath)
            ? ProxyFilePath
            : FilePath;

    [JsonIgnore]
    public bool HasValidLoop =>
        LoopStart.HasValue && LoopEnd.HasValue && LoopEnd.Value > LoopStart.Value;

    public static VideoSlot Empty(ViewerSide side) => new() { Side = side };
}

public sealed record AnnotationStyle
{
    public string StrokeColor { get; init; } = "#F97316";
    public string? FillColor { get; init; }
    public double StrokeWidth { get; init; } = 8.0;
    public double FontSize { get; init; } = 42.0;
    public string FontFamily { get; init; } = "Inter";
    public double Opacity { get; init; } = 1.0;
}

public sealed record AnnotationItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string? GroupId { get; init; }
    public ViewerSide Side { get; init; }
    public AnnotationType Type { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; } = 120;
    public double Height { get; init; } = 120;
    public double RotationDeg { get; init; }
    public double StartTime { get; init; }
    public double EndTime { get; init; } = 1.0;
    public string? Text { get; init; }
    /// <summary>
    /// For Arrow: [x1, y1, x2, y2] in local coordinates relative to (X, Y).
    /// </summary>
    public IReadOnlyList<Point2D> Points { get; init; } = Array.Empty<Point2D>();
    /// <summary>
    /// For Pencil: list of freehand strokes in local coordinates relative to (X, Y).
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Point2D>> Strokes { get; init; } = Array.Empty<IReadOnlyList<Point2D>>();
    public AnnotationStyle Style { get; init; } = new();
    public int ZIndex { get; init; }
    public bool IsLocked { get; init; }
    public bool IsVisible { get; init; } = true;

    public bool IsVisibleAt(double time) =>
        IsVisible && time >= StartTime && time < EndTime;

    public Rect2D GetBounds() => new(X, Y, Math.Max(1, Width), Math.Max(1, Height));
}

public sealed record AudioMarker
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public ViewerSide Side { get; init; }
    public double StartTime { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public double Volume { get; init; } = 1.0;
}

public sealed record FeedbackNote
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public ViewerSide Side { get; init; }
    public double StartTime { get; init; }
    public double? EndTime { get; init; }
    public FeedbackCategory Category { get; init; } = FeedbackCategory.Technique;
    public FeedbackSeverity Severity { get; init; } = FeedbackSeverity.Info;
    public string Comment { get; init; } = string.Empty;
    public string? SnapshotPath { get; init; }
    public bool Resolved { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    public double EffectiveEndTime(double videoDuration) =>
        EndTime.HasValue && EndTime.Value > StartTime
            ? EndTime.Value
            : (videoDuration > 0 ? Math.Min(videoDuration, StartTime + 3.0) : StartTime + 3.0);

    public bool IsVisibleAt(double time, double videoDuration) =>
        !string.IsNullOrWhiteSpace(Comment) && time >= StartTime && time < EffectiveEndTime(videoDuration);
}

public sealed record SyncConfiguration
{
    public double? AnchorLeft { get; init; }
    public double? AnchorRight { get; init; }
    public bool Enabled { get; init; }
    public ViewerSide DriverSide { get; init; } = ViewerSide.Left;

    [JsonIgnore]
    public bool CanEnable => AnchorLeft.HasValue && AnchorRight.HasValue;
}

public sealed record SyncDiagnostics(
    SyncStatus Status,
    ViewerSide DriverSide,
    ViewerSide FollowerSide,
    double? ExpectedFollowerTime,
    double? DriftSeconds,
    double? DriftFrames,
    double? ToleranceSeconds);

public sealed record StylePreset(
    string Id,
    string Name,
    string Color,
    double StrokeWidth,
    double FontSize,
    bool IsBuiltIn = false);

public sealed record ToolStylePreference(string Color, double Size);

public sealed record MissingMediaItem(
    string Id,
    string Kind,
    ViewerSide Side,
    string DisplayName,
    string? OriginalPath);

public sealed record ProjectDocument
{
    public int Version { get; init; } = 2;
    public VideoSlot Left { get; init; } = VideoSlot.Empty(ViewerSide.Left);
    public VideoSlot Right { get; init; } = VideoSlot.Empty(ViewerSide.Right);
    public IReadOnlyList<AnnotationItem> Annotations { get; init; } = Array.Empty<AnnotationItem>();
    public IReadOnlyList<AudioMarker> AudioMarkers { get; init; } = Array.Empty<AudioMarker>();
    public IReadOnlyList<FeedbackNote> FeedbackNotes { get; init; } = Array.Empty<FeedbackNote>();
    public SyncConfiguration Sync { get; init; } = new();
    public double TimelineZoom { get; init; } = 1.0;
    public bool TimelineSnapEnabled { get; init; } = true;

    public VideoSlot GetSlot(ViewerSide side) => side == ViewerSide.Left ? Left : Right;

    public ProjectDocument WithSlot(ViewerSide side, VideoSlot slot) =>
        side == ViewerSide.Left ? this with { Left = slot } : this with { Right = slot };

    public static ProjectDocument CreateEmpty() => new();
}
