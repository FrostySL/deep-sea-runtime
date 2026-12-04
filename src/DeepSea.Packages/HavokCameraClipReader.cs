using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace DeepSea.Packages;

/// <summary>A camera joint in model space, using the same axes and metres as SkeletonBonePose.</summary>
public readonly record struct HavokCameraPose(Vector3 PositionMeters, Quaternion Rotation);

/// <summary>Uniformly spaced absolute joint poses, including the first and last frame.</summary>
public sealed record HavokCameraClip(float DurationSeconds, IReadOnlyList<HavokCameraPose> Samples);

public sealed partial class RootMotionLibrary
{
    private readonly Dictionary<string, HavokCameraClip> _cameraClips = new(StringComparer.OrdinalIgnoreCase);

    internal void AddCameraClip(string name, HavokCameraClip clip) => _cameraClips.TryAdd(name, clip);

    public bool TryGetCameraClip(string name, [NotNullWhen(true)] out HavokCameraClip? clip) =>
        _cameraClips.TryGetValue(name, out clip);
}

public static partial class HavokRootMotionReader
{
    // The camera is a fully bound two-joint rig. Its parent is constant and both scales are identity.
    private static HavokCameraClip? ReadCameraClip(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, HavokSkeleton rig)
    {
        if (rig.Bones.Count != 2) return null;
        int joint = rig.Bones[0].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        if (!rig.Bones[joint].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ||
            rig.Bones[joint].ParentIndex != 1 - joint || rig.Bones[1 - joint].ParentIndex != -1) return null;

        HavokCameraClip? result = null;
        bool decoded = ReadBoundWavelet(bytes, index, binding, animation, 2, joint,
            ReadOnlySpan<float>.Empty, allowAdditive: false, out _, (duration, count) =>
        {
            var samples = new HavokCameraPose[count];
            result = new(duration, Array.AsReadOnly(samples));
            return (frame, values) =>
            {
                var parent = LocalCameraPose(values.Slice(PoseComponents * (1 - joint), PoseComponents));
                var child = LocalCameraPose(values.Slice(PoseComponents * joint, PoseComponents));
                var position = parent.PositionMeters + Vector3.Transform(child.PositionMeters, parent.Rotation);
                var rotation = Quaternion.Normalize(parent.Rotation * child.Rotation);
                if (!IsFinite(position) || !float.IsFinite(rotation.LengthSquared())) return false;
                samples[frame] = new(position, rotation);
                return true;
            };
        });
        return decoded ? result : null;
    }

    private static HavokCameraPose LocalCameraPose(ReadOnlySpan<float> values) =>
        new(UnrealCoords.ToGodotPoint(new(values[0], values[1], values[2])),
            Quaternion.Normalize(new(-values[3], -values[5], -values[4], values[6])));

}
