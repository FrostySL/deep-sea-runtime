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
    // The camera is a two-joint rig (parent + CameraDummy) with identity scale on both joints.
    private static HavokCameraClip? ReadCameraClip(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, HavokSkeleton rig)
    {
        if (rig.Bones.Count != 2) return null;
        int joint = rig.Bones[0].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        int parent = 1 - joint;
        if (!rig.Bones[joint].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ||
            rig.Bones[joint].ParentIndex != parent || rig.Bones[parent].ParentIndex != -1) return null;

        Span<float> referenceRawValues = stackalloc float[2 * PoseComponents];
        var parentBone = rig.Bones[parent];
        var childBone = rig.Bones[joint];
        var invParentRot = Quaternion.Conjugate(parentBone.ModelRotation);
        var childLocalPosGodot = Vector3.Transform(childBone.ModelPositionMeters - parentBone.ModelPositionMeters, invParentRot);
        var childLocalRotGodot = Quaternion.Normalize(invParentRot * childBone.ModelRotation);
        WriteRawPose(referenceRawValues.Slice(parent * PoseComponents, PoseComponents), parentBone.ModelPositionMeters, parentBone.ModelRotation);
        WriteRawPose(referenceRawValues.Slice(joint * PoseComponents, PoseComponents), childLocalPosGodot, childLocalRotGodot);

        HavokCameraClip? result = null;
        bool decoded = ReadBoundWavelet(bytes, index, binding, animation, 2, movingBone: null,
            referenceRawValues, allowAdditive: false, out _, (duration, count) =>
        {
            var samples = new HavokCameraPose[count];
            result = new(duration, Array.AsReadOnly(samples));
            return (frame, values) =>
            {
                var parentPose = LocalCameraPose(values.Slice(PoseComponents * parent, PoseComponents));
                var childPose = LocalCameraPose(values.Slice(PoseComponents * joint, PoseComponents));
                var position = parentPose.PositionMeters + Vector3.Transform(childPose.PositionMeters, parentPose.Rotation);
                var rotation = Quaternion.Normalize(parentPose.Rotation * childPose.Rotation);
                if (!IsFinite(position) || !float.IsFinite(rotation.LengthSquared())) return false;
                samples[frame] = new(position, rotation);
                return true;
            };
        });
        return decoded ? result : null;
    }

    private static void WriteRawPose(Span<float> dst, Vector3 posMeters, Quaternion rotGodot)
    {
        const float metersToUnits = 100f;
        dst[0] = posMeters.X * metersToUnits;
        dst[1] = posMeters.Z * metersToUnits;
        dst[2] = posMeters.Y * metersToUnits;
        dst[3] = -rotGodot.X;
        dst[4] = -rotGodot.Z;
        dst[5] = -rotGodot.Y;
        dst[6] = rotGodot.W;
        dst[7] = 1f;
        dst[8] = 1f;
        dst[9] = 1f;
    }

    private static HavokCameraPose LocalCameraPose(ReadOnlySpan<float> values) =>
        new(UnrealCoords.ToGodotPoint(new(values[0], values[1], values[2])),
            Quaternion.Normalize(new(-values[3], -values[5], -values[4], values[6])));

}
