using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>Converts a map's root-motion clips to playback tracks and caches the results.</summary>
public sealed class RootMotionTrackLookup(RootMotionLibrary library)
{
    private readonly Dictionary<string, RootMotionTrack?> _tracks = new(StringComparer.OrdinalIgnoreCase);

    public RootMotionTrack? FindTrack(string? clipName)
    {
        if (string.IsNullOrWhiteSpace(clipName)) return null;
        string key = clipName.Trim();
        if (_tracks.TryGetValue(key, out var cached))
            return cached;

        if (!library.TryGetClip(key, out var clip) ||
            clip.Samples.Count < 2 || clip.DurationSeconds <= 0.001f)
        {
            _tracks[key] = null;
            return null;
        }

        var firstSample = clip.Samples[0];
        var keyframes = new List<RootMotionKeyframe>(clip.Samples.Count);
        float maxDistanceSquared = 0f;
        float maxAbsoluteYaw = 0f;
        float previousTime = -1f;
        foreach (var sample in clip.Samples)
        {
            float time = Math.Clamp(sample.TimeSeconds, 0f, clip.DurationSeconds);
            if (time <= previousTime) continue;
            var delta = sample.PositionMeters - firstSample.PositionMeters;
            // The reader stores (UE_X, UE_Z, UE_Y) in meters.
            // Playback expects Godot-local space (right +X, up +Y, forward -Z).
            var localOffset = new Vector3(delta.Z, delta.Y, -delta.X);
            float localYaw = sample.YawRadians - firstSample.YawRadians;
            maxDistanceSquared = MathF.Max(maxDistanceSquared, localOffset.LengthSquared());
            maxAbsoluteYaw = MathF.Max(maxAbsoluteYaw, MathF.Abs(localYaw));
            keyframes.Add(new RootMotionKeyframe(time, localOffset, localYaw));
            previousTime = time;
        }

        RootMotionTrack? track = (keyframes.Count >= 2 && (maxDistanceSquared > 0.02f * 0.02f || maxAbsoluteYaw > 0.015f))
            ? new RootMotionTrack(clip.ClipName, clip.DurationSeconds, keyframes)
            : null;
        _tracks[key] = track;
        return track;
    }
}
