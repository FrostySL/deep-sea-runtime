using Godot;

namespace DeepSea.Game;

/// <summary>Samples the camera joint of a locally supplied animation rig in player-local axes.</summary>
internal sealed class CookedCameraAnimation : IPlayerCameraAnimation
{
    private sealed record Bone(Transform3D Rest, int Position, int Rotation, int Scale);

    // The exported first-person rigs face -X with +Y up, whereas the Godot player faces -Z.
    private static readonly Basis ToPlayer = new(Vector3.Back, Vector3.Up, Vector3.Left);
    private readonly Animation _animation;
    private readonly Bone[] _bones;
    private readonly float _motionScale;
    private readonly Vector3 _startPosition;

    private CookedCameraAnimation(Animation animation, Bone[] bones, float motionScale)
    {
        _animation = animation;
        _bones = bones;
        _motionScale = motionScale;
        _startPosition = Evaluate(0).Origin;
    }

    public float DurationSeconds => (float)_animation.Length;

    public static CookedCameraAnimation? TryLoad(GltfRigLoader loader, string clipName)
    {
        if (loader.Catalog.TryResolveNamedClip(clipName) is not { } clip ||
            !clip.Name.Equals(clipName, StringComparison.OrdinalIgnoreCase) ||
            loader.InstantiateForClip(clip, normalizeMeters: false, applySdkFlip: false) is not { } rig)
            return null;
        try
        {
            if (rig.Player is not { } player || rig.Skeleton is not { } skeleton ||
                !player.HasAnimation(clip.Name) || player.GetAnimation(clip.Name) is not { Length: > 0f } animation)
                return null;
            int joint = skeleton.FindBone("CameraDummy");
            if (joint < 0) return null;
            var bones = new Stack<Bone>();
            using var skeletonPath = player.GetNode(player.RootNode).GetPathTo(skeleton);
            while (joint >= 0)
            {
                using var path = new NodePath($"{skeletonPath}:{skeleton.GetBoneName(joint)}");
                bones.Push(new Bone(skeleton.GetBoneRest(joint),
                    animation.FindTrack(path, Animation.TrackType.Position3D),
                    animation.FindTrack(path, Animation.TrackType.Rotation3D),
                    animation.FindTrack(path, Animation.TrackType.Scale3D)));
                joint = skeleton.GetBoneParent(joint);
            }
            if (!bones.Any(bone => bone.Position >= 0 || bone.Rotation >= 0)) return null;
            return new CookedCameraAnimation(animation, bones.ToArray(), skeleton.MotionScale);
        }
        finally
        {
            rig.Root.Free();
        }
    }

    /// <summary>Translation starts at zero. Orientation is absolute so a ground loop retains the fallen pose.</summary>
    public Transform3D Sample(float time)
    {
        Transform3D pose = Evaluate(Mathf.Clamp(time, 0f, DurationSeconds));
        return new Transform3D(ToPlayer * pose.Basis.Orthonormalized() * ToPlayer.Transposed(),
            ToPlayer * (pose.Origin - _startPosition) * 0.01f);
    }

    private Transform3D Evaluate(float time)
    {
        Transform3D pose = Transform3D.Identity;
        foreach (var bone in _bones)
        {
            var position = bone.Position >= 0
                ? _animation.PositionTrackInterpolate(bone.Position, time) * _motionScale : bone.Rest.Origin;
            var rotation = bone.Rotation >= 0
                ? _animation.RotationTrackInterpolate(bone.Rotation, time) : bone.Rest.Basis.GetRotationQuaternion();
            var scale = bone.Scale >= 0 ? _animation.ScaleTrackInterpolate(bone.Scale, time) : bone.Rest.Basis.Scale;
            pose *= new Transform3D(new Basis(rotation) * Basis.FromScale(scale), position);
        }
        return pose;
    }
}
