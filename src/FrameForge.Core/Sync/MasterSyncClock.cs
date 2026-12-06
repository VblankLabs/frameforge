using FrameForge.Core.Models;

namespace FrameForge.Core.Sync;

public sealed record FollowerSyncCorrection(
    bool NeedsHardSeek,
    double TargetTime,
    double RecommendedPlaybackRate);

/// <summary>
/// Pure synchronization math for A/B anchored playback, drift diagnostics,
/// smooth micro-speed correction (avoiding seek stutter during playback),
/// synchronized frame-stepping, and audio marker trigger detection.
/// </summary>
public static class MasterSyncEngine
{
    public static ViewerSide Opposite(ViewerSide side) =>
        side == ViewerSide.Left ? ViewerSide.Right : ViewerSide.Left;

    public static double? ComputeExpectedFollowerTime(
        SyncConfiguration sync,
        double driverTime,
        double followerDuration)
    {
        if (!sync.CanEnable) return null;

        var driverAnchor = sync.DriverSide == ViewerSide.Left ? sync.AnchorLeft!.Value : sync.AnchorRight!.Value;
        var followerAnchor = sync.DriverSide == ViewerSide.Left ? sync.AnchorRight!.Value : sync.AnchorLeft!.Value;
        var expected = followerAnchor + (driverTime - driverAnchor);
        if (expected < 0) expected = 0;
        if (followerDuration > 0 && expected > followerDuration) expected = followerDuration;
        return expected;
    }

    public static SyncDiagnostics ComputeDiagnostics(
        SyncConfiguration sync,
        double leftTime,
        double rightTime,
        double leftDuration,
        double rightDuration,
        FrameRate leftFps,
        FrameRate rightFps)
    {
        var driver = sync.DriverSide;
        var follower = Opposite(driver);

        if (!sync.CanEnable)
        {
            return new SyncDiagnostics(SyncStatus.Unconfigured, driver, follower, null, null, null, null);
        }

        var driverTime = driver == ViewerSide.Left ? leftTime : rightTime;
        var followerTime = follower == ViewerSide.Left ? leftTime : rightTime;
        var followerDuration = follower == ViewerSide.Left ? leftDuration : rightDuration;
        var followerFps = follower == ViewerSide.Left ? leftFps : rightFps;

        var expected = ComputeExpectedFollowerTime(sync, driverTime, followerDuration)!.Value;
        var driftSeconds = followerTime - expected;
        var tolerance = Math.Max(0.008, followerFps.FrameDurationSeconds * 1.1);
        var driftFrames = driftSeconds * followerFps.Value;
        var status = Math.Abs(driftSeconds) <= tolerance ? SyncStatus.Locked : SyncStatus.Drifting;

        return new SyncDiagnostics(status, driver, follower, expected, driftSeconds, driftFrames, tolerance);
    }

    /// <summary>
    /// Computes how to keep the follower locked to the driver during continuous playback:
    /// - Tiny drift (&lt; 0.6 frame): nominal speed.
    /// - Small drift (0.6 frame .. 180 ms): gentle speed nudge (±3–6%) to converge without seeking.
    /// - Large drift (&gt; 180 ms): hard seek to exact target.
    /// </summary>
    public static FollowerSyncCorrection ComputeFollowerCorrection(
        SyncConfiguration sync,
        double driverTime,
        double followerTime,
        double followerDuration,
        double basePlaybackRate,
        FrameRate followerFps,
        bool isPlaying)
    {
        var expectedOpt = ComputeExpectedFollowerTime(sync, driverTime, followerDuration);
        if (!expectedOpt.HasValue)
            return new FollowerSyncCorrection(false, followerTime, basePlaybackRate);

        var expected = expectedOpt.Value;
        var error = expected - followerTime; // positive means follower is behind -> speed up
        var absError = Math.Abs(error);
        var frameDuration = followerFps.FrameDurationSeconds;

        if (!isPlaying)
        {
            var needsSeek = absError > frameDuration * 0.25;
            return new FollowerSyncCorrection(needsSeek, expected, basePlaybackRate);
        }

        if (absError > 0.18)
        {
            return new FollowerSyncCorrection(true, expected, basePlaybackRate);
        }

        if (absError <= frameDuration * 0.6)
        {
            return new FollowerSyncCorrection(false, expected, basePlaybackRate);
        }

        var nudge = Math.Clamp(error * 0.35, -0.06, 0.06);
        var adjustedRate = Math.Clamp(basePlaybackRate * (1.0 + nudge), 0.1, 16.0);
        return new FollowerSyncCorrection(false, expected, adjustedRate);
    }

    public static (double LeftTime, double RightTime) ComputeSyncedStep(
        SyncConfiguration sync,
        double leftTime,
        double rightTime,
        double leftDuration,
        double rightDuration,
        FrameRate leftFps,
        FrameRate rightFps,
        int frameDelta)
    {
        var driver = sync.DriverSide;
        var driverFps = driver == ViewerSide.Left ? leftFps : rightFps;
        var driverDuration = driver == ViewerSide.Left ? leftDuration : rightDuration;
        var driverTime = driver == ViewerSide.Left ? leftTime : rightTime;

        var nextDriver = Math.Max(0, driverTime + frameDelta * driverFps.FrameDurationSeconds);
        if (driverDuration > 0) nextDriver = Math.Min(driverDuration, nextDriver);

        if (!sync.Enabled || !sync.CanEnable)
        {
            return driver == ViewerSide.Left ? (nextDriver, rightTime) : (leftTime, nextDriver);
        }

        var followerDuration = driver == ViewerSide.Left ? rightDuration : leftDuration;
        var nextFollower = ComputeExpectedFollowerTime(sync, nextDriver, followerDuration) ?? 0;

        return driver == ViewerSide.Left ? (nextDriver, nextFollower) : (nextFollower, nextDriver);
    }

    /// <summary>
    /// Returns markers that crossed the forward playback window (previousTime, currentTime].
    /// Ignores large jumps (&gt; 1.0s) or backward seeks so scrubbing never fires audio bursts.
    /// </summary>
    public static IReadOnlyList<AudioMarker> FindTriggeredMarkers(
        IEnumerable<AudioMarker> markers,
        ViewerSide side,
        double previousTime,
        double currentTime)
    {
        var delta = currentTime - previousTime;
        if (delta <= 0 || delta > 1.0) return Array.Empty<AudioMarker>();

        return markers
            .Where(m => m.Side == side && m.StartTime > previousTime && m.StartTime <= currentTime)
            .OrderBy(m => m.StartTime)
            .ToList();
    }
}
