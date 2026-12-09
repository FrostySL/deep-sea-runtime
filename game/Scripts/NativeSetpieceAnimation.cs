using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays installed Havok clips directly on a setpiece's native skeletal mesh.</summary>
internal sealed class NativeSetpieceAnimation
{
    private readonly HavokLocalRig _rig;
    private readonly Skeleton3D _skeleton;
    private readonly AnimationLibrary _library = new();

    public Node3D Root { get; }
    public AnimationPlayer Player { get; }

    private NativeSetpieceAnimation(HavokLocalRig rig, NativeRagdollSkin skin)
    {
        _rig = rig;
        _skeleton = skin.Skeleton;
        Root = skin.Root;
        Root.Name = "NativeSetpieceAnimation";
        Player = new AnimationPlayer { Name = "AnimationPlayer", RootNode = new NodePath("..") };
        Root.AddChild(Player);
        Player.AddAnimationLibrary("", _library);
    }

    public static NativeSetpieceAnimation? TryCreate(PackageObjectReference source, string requestedClip,
        BsmLevelData level, GodotMaterialFactory materials, SkeletalMeshData? levelMesh = null)
    {
        if (HavokRootMotionReader.ReadLocalRig(source.Package, source.Index, resolveRagdollPair: true) is not { } rig ||
            !rig.TryReadClip(requestedClip, out var clip) ||
            SkeletalMeshReader.TryRead(source.Package, source.Index, rig.Bones.Count) is not { } mesh)
            return null;
        // The level mesh resolves material references from external packages into this level's material table.
        if (levelMesh is not null) mesh = levelMesh with { Skin = mesh.Skin };
        if (NativeRagdollSkin.TryCreate(rig, mesh, level, materials) is not { } skin) return null;
        var result = new NativeSetpieceAnimation(rig, skin);
        result.AddClip(requestedClip, clip);
        return result;
    }

    public bool TryAttachToBone(string boneName, Node3D child, Transform3D offset)
    {
        int index = _rig.FindBone(boneName);
        if (index < 0) return false;
        var attachment = new BoneAttachment3D { BoneName = _rig.Bones[index].Name };
        child.Transform = offset;
        attachment.AddChild(child);
        _skeleton.AddChild(attachment);
        return true;
    }

    public bool TryAddClip(string name)
    {
        if (_library.HasAnimation(name)) return true;
        if (!_rig.TryReadClip(name, out var clip)) return false;
        AddClip(name, clip);
        return true;
    }

    private void AddClip(string name, HavokLocalClip clip)
    {
        var animation = new Animation { Length = clip.DurationSeconds };
        var tracks = new (int Position, int Rotation, int Scale)[clip.BoneCount];
        for (int bone = 0; bone < tracks.Length; bone++)
        {
            var path = new NodePath($"{_skeleton.Name}:{_rig.Bones[bone].Name}");
            int position = animation.AddTrack(Animation.TrackType.Position3D);
            int rotation = animation.AddTrack(Animation.TrackType.Rotation3D);
            int scale = animation.AddTrack(Animation.TrackType.Scale3D);
            animation.TrackSetPath(position, path);
            animation.TrackSetPath(rotation, path);
            animation.TrackSetPath(scale, path);
            tracks[bone] = (position, rotation, scale);
        }

        var poses = new HavokLocalPose[clip.BoneCount];
        for (int frame = 0; frame < clip.FrameCount; frame++)
        {
            double time = (double)clip.DurationSeconds * frame / (clip.FrameCount - 1);
            clip.Sample((float)time, poses);
            for (int bone = 0; bone < poses.Length; bone++)
            {
                var (position, rotation, scale) = tracks[bone];
                var pose = poses[bone];
                animation.PositionTrackInsertKey(position, time, ToGodot(pose.PositionMeters));
                animation.RotationTrackInsertKey(rotation, time,
                    new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W));
                animation.ScaleTrackInsertKey(scale, time, ToGodot(pose.Scale));
            }
        }
        _library.AddAnimation(name, animation);
    }

    public static bool PlayClip(
        AnimationPlayer? player,
        string? clipName,
        bool loop,
        float blendSeconds = 0.14f,
        bool forceRestart = false,
        float speedScale = 1f)
    {
        if (player is null || string.IsNullOrWhiteSpace(clipName)) return false;
        string? resolved = ResolveAnimName(player, clipName);
        if (resolved is null) return false;

        var anim = player.GetAnimation(resolved);
        if (anim is not null)
            anim.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;

        player.SpeedScale = float.IsFinite(speedScale) && speedScale > 0.01f ? speedScale : 1f;

        if (!forceRestart && player.CurrentAnimation == resolved && player.IsPlaying())
            return true;

        if (forceRestart)
            player.Stop();
        player.Play(resolved, customBlend: blendSeconds);
        return true;
    }

    public static string? ResolveAnimName(AnimationPlayer player, string wanted, bool allowPartial = true)
    {
        if (player.HasAnimation(wanted)) return wanted;
        foreach (string name in player.GetAnimationList())
        {
            if (name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return name;
            int slash = name.LastIndexOf('/');
            string leaf = slash >= 0 ? name[(slash + 1)..] : name;
            if (leaf.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return name;
        }
        if (!allowPartial) return null;

        foreach (string name in player.GetAnimationList())
        {
            int slash = name.LastIndexOf('/');
            string leaf = slash >= 0 ? name[(slash + 1)..] : name;
            if (leaf.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ||
                leaf.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
