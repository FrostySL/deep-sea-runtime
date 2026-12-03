using DeepSea.Packages;
using Godot;
using NumericsQuaternion = System.Numerics.Quaternion;
using NumericsVector = System.Numerics.Vector3;

namespace DeepSea.Game;

internal interface IPlayerCameraAnimation
{
    float DurationSeconds { get; }
    Transform3D Sample(float time);
}

internal sealed class PackageCameraAnimation(HavokCameraClip clip) : IPlayerCameraAnimation
{
    // The package reader expresses model +X forward, +Y up, +Z right.
    private static readonly Basis ToPlayer = new(Vector3.Forward, Vector3.Up, Vector3.Right);

    public float DurationSeconds => clip.DurationSeconds;

    public bool HoldsTiltedPose
    {
        get
        {
            const float RotationTolerance = 1e-5f;
            const float PositionToleranceSquared = 1e-6f; // 1 mm in the decoded pose.
            var pose = clip.Samples[0];
            if (NumericsVector.Transform(NumericsVector.UnitY, pose.Rotation).Y > 1f - RotationTolerance)
                return false;

            return clip.Samples.All(sample =>
                NumericsVector.DistanceSquared(pose.PositionMeters, sample.PositionMeters) <= PositionToleranceSquared &&
                MathF.Abs(NumericsQuaternion.Dot(pose.Rotation, sample.Rotation)) >= 1f - RotationTolerance);
        }
    }

    public Transform3D Sample(float time)
    {
        int last = clip.Samples.Count - 1;
        float frame = Mathf.Clamp(time / DurationSeconds, 0f, 1f) * last;
        int left = (int)frame;
        var a = clip.Samples[left];
        var b = clip.Samples[Math.Min(left + 1, last)];
        float blend = frame - left;
        var position = System.Numerics.Vector3.Lerp(a.PositionMeters, b.PositionMeters, blend)
            - clip.Samples[0].PositionMeters;
        var rotation = System.Numerics.Quaternion.Slerp(a.Rotation, b.Rotation, blend);
        var basis = new Basis(new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W));
        return new Transform3D(ToPlayer * basis * ToPlayer.Transposed(),
            ToPlayer * new Vector3(position.X, position.Y, position.Z));
    }
}
