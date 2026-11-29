using System.Numerics;

namespace DeepSea.Core;

/// <summary>A clip pose in Godot-local metres (right +X, up +Y, forward -Z) and radians.</summary>
public readonly record struct RootMotionKeyframe(float TimeSeconds, Vector3 LocalOffsetMeters, float LocalYawRadians);

public sealed record RootMotionTrack(string ClipName, float DurationSeconds, IReadOnlyList<RootMotionKeyframe> Keyframes)
{
    public float DurationSeconds { get; } = float.IsFinite(DurationSeconds) && DurationSeconds >= 0f
        ? DurationSeconds
        : throw new ArgumentOutOfRangeException(nameof(DurationSeconds));

    public IReadOnlyList<RootMotionKeyframe> Keyframes { get; } = CopyKeyframes(Keyframes, DurationSeconds);

    /// <summary>Samples the clip time, holding the nearest keyed pose outside the keyed interval.</summary>
    public RootMotionKeyframe Sample(float timeSeconds)
    {
        if (float.IsNaN(timeSeconds)) throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        float time = Math.Clamp(timeSeconds, 0f, DurationSeconds);
        if (Keyframes.Count == 0) return new RootMotionKeyframe(time, Vector3.Zero, 0f);
        if (time <= Keyframes[0].TimeSeconds) return Keyframes[0] with { TimeSeconds = time };
        if (time >= Keyframes[^1].TimeSeconds) return Keyframes[^1] with { TimeSeconds = time };

        int left = 0;
        int right = Keyframes.Count - 1;
        while (right - left > 1)
        {
            int middle = left + (right - left) / 2;
            if (Keyframes[middle].TimeSeconds <= time)
                left = middle;
            else
                right = middle;
        }

        RootMotionKeyframe start = Keyframes[left];
        RootMotionKeyframe end = Keyframes[right];
        float weight = (time - start.TimeSeconds) / (end.TimeSeconds - start.TimeSeconds);
        double yawDelta = Math.IEEERemainder((double)end.LocalYawRadians - start.LocalYawRadians, MathF.Tau);
        return new RootMotionKeyframe(time, Vector3.Lerp(start.LocalOffsetMeters, end.LocalOffsetMeters, weight),
            start.LocalYawRadians + (float)(yawDelta * weight));
    }

    private static IReadOnlyList<RootMotionKeyframe> CopyKeyframes(IReadOnlyList<RootMotionKeyframe> keyframes,
        float durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        RootMotionKeyframe[] copy = keyframes.ToArray();
        float previousTime = -1f;
        foreach (var keyframe in copy)
        {
            var offset = keyframe.LocalOffsetMeters;
            if (!float.IsFinite(keyframe.TimeSeconds) || keyframe.TimeSeconds < 0f ||
                keyframe.TimeSeconds > durationSeconds || keyframe.TimeSeconds <= previousTime ||
                !float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z) ||
                !float.IsFinite(keyframe.LocalYawRadians))
                throw new ArgumentException("Keyframes must have finite poses and strictly increasing times within the clip.",
                    nameof(keyframes));
            previousTime = keyframe.TimeSeconds;
        }

        return Array.AsReadOnly(copy);
    }
}

/// <summary>Playback progress for a root-motion instance with the same track and settings.</summary>
public readonly record struct RootMotionSnapshot(double ElapsedSeconds, bool IsFinished);

/// <summary>Advances clip-local root motion from a fixed world origin.</summary>
public sealed class RootMotionInstance
{
    private readonly float _sinYaw;
    private readonly float _cosYaw;
    private double _elapsedSeconds;
    private RootMotionKeyframe _pose;

    public RootMotionInstance(Vector3 originPosition, float originYawRadians, RootMotionTrack track,
        float animationRate = 1f, bool loop = false, bool holdFinalPose = false)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (!float.IsFinite(originYawRadians)) throw new ArgumentOutOfRangeException(nameof(originYawRadians));
        if (!float.IsFinite(animationRate) || animationRate < 0f)
            throw new ArgumentOutOfRangeException(nameof(animationRate), "Animation rate must be finite and nonnegative.");

        OriginPosition = originPosition;
        OriginYawRadians = originYawRadians;
        Track = track;
        AnimationRate = animationRate;
        Loop = loop;
        HoldFinalPose = holdFinalPose;
        (_sinYaw, _cosYaw) = MathF.SinCos(originYawRadians);
        _pose = Track.Sample(0f);
    }

    public Vector3 OriginPosition { get; }
    public float OriginYawRadians { get; }
    public RootMotionTrack Track { get; }
    /// <summary>Clip seconds per real second. Zero pauses playback.</summary>
    public float AnimationRate { get; }
    public bool Loop { get; }
    /// <summary>Whether a completed one-shot keeps supplying its final animation pose.</summary>
    public bool HoldFinalPose { get; }
    /// <summary>The clip clock in seconds, wrapped for loops and clamped for one-shots.</summary>
    public float ElapsedSeconds => (float)_elapsedSeconds;
    public bool IsFinished { get; private set; }
    /// <summary>Whether the host should apply the current clip pose, including a held final pose.</summary>
    public bool IsPoseActive => !IsFinished || HoldFinalPose;

    /// <summary>
    /// Advances the clip clock and reports the displacement since the preceding sample. A loop wraps to the
    /// start of the authored path, so a discontinuity between its last and first poses appears in the delta.
    /// A one-shot reports its final root delta on the completion tick and stays at that endpoint afterward.
    /// The host can switch to another animation pose when <see cref="IsPoseActive"/> becomes false.
    /// </summary>
    public (Vector3 WorldPosition, float WorldYawRadians, Vector3 FrameDeltaMeters, bool CompletedThisTick) Advance(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0f) throw new ArgumentOutOfRangeException(nameof(dt));

        Vector3 previousOffset = _pose.LocalOffsetMeters;
        bool completed = false;
        if (!IsFinished)
        {
            double duration = Track.DurationSeconds;
            double nextTime = _elapsedSeconds + (double)dt * AnimationRate;
            _elapsedSeconds = Loop && duration > 0d ? nextTime % duration : Math.Min(nextTime, duration);
            IsFinished = completed = !Loop && nextTime >= duration;
            _pose = Track.Sample(ElapsedSeconds);
        }

        return (OriginPosition + RotateOffset(_pose.LocalOffsetMeters), OriginYawRadians + _pose.LocalYawRadians,
            RotateOffset(_pose.LocalOffsetMeters - previousOffset), completed);
    }

    public RootMotionSnapshot CaptureSnapshot() => new(_elapsedSeconds, IsFinished);

    public void RestoreSnapshot(RootMotionSnapshot snapshot)
    {
        double duration = Track.DurationSeconds;
        double time = snapshot.ElapsedSeconds;
        if (!double.IsFinite(time) || time < 0d || time > duration ||
            (Loop && (snapshot.IsFinished || (duration > 0d && time == duration))) ||
            (!Loop && duration > 0d && snapshot.IsFinished != (time == duration)))
            throw new ArgumentOutOfRangeException(nameof(snapshot), "Snapshot clock does not match the clip bounds.");

        _elapsedSeconds = time;
        IsFinished = snapshot.IsFinished;
        _pose = Track.Sample(ElapsedSeconds);
    }

    private Vector3 RotateOffset(Vector3 offset) => new(
        _cosYaw * offset.X + _sinYaw * offset.Z,
        offset.Y,
        -_sinYaw * offset.X + _cosYaw * offset.Z);
}
