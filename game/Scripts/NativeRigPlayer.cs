using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Plays installed BioShock Havok skeletal animations directly in memory without baking Godot
/// Animation tracks or external converted files.
/// </summary>
internal sealed class NativeRigPlayer
{
    private readonly IReadOnlyDictionary<string, SecurityBotSocket> _socketDefs;
    private readonly Dictionary<string, Node3D> _mountedSockets = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(BoneAttachment3D Attachment, int BoneIndex)> _boneAttachments = [];
    private readonly Dictionary<string, List<Node3D>> _labeledAttachments = new(StringComparer.OrdinalIgnoreCase);
    private readonly HavokLocalPose[] _referencePose;
    private readonly HavokLocalPose[] _pose;
    private readonly HavokLocalPose[] _blendFrom;
    private readonly HavokLocalPose[] _sampled;
    private readonly Aabb _baseMeshAabb;
    private readonly Dictionary<HavokLocalClip, Aabb> _clipAabbCache = new();
    private HavokLocalClip? _customAabbClip;

    private HavokLocalClip? _clip;
    private string? _clipName;
    private float _time;
    private float _rate = 1f;
    private bool _loop;
    private bool _playing;
    private bool _hasAppliedPose;
    private float _blendElapsed;
    private float _blendDuration;

    public Node3D Root { get; }
    public Skeleton3D Skeleton { get; }
    public MeshInstance3D? Mesh { get; }
    public HavokLocalRig Rig { get; }
    public float MinY { get; }
    public float MaxY { get; }

    public bool Active { get; set; } = true;
    public bool IsPlaying => _playing && _clip is not null;
    public string? CurrentClipName => _clipName;
    public float CurrentTimeSeconds => _time;
    public float DurationSeconds => _clip?.DurationSeconds ?? 0f;

    public float SpeedScale
    {
        get => _rate;
        set
        {
            if (float.IsFinite(value) && MathF.Abs(value) > 0.001f)
                _rate = value;
        }
    }

    private NativeRigPlayer(
        string name,
        HavokLocalRig rig,
        IReadOnlyDictionary<string, SecurityBotSocket> sockets,
        ArrayMesh? arrayMesh,
        float minY,
        float maxY,
        bool castShadows)
    {
        Rig = rig;
        _socketDefs = sockets;
        MinY = minY;
        MaxY = maxY;

        int boneCount = rig.Bones.Count;
        _referencePose = new HavokLocalPose[boneCount];
        _pose = new HavokLocalPose[boneCount];
        _blendFrom = new HavokLocalPose[boneCount];
        _sampled = new HavokLocalPose[boneCount];

        Root = new Node3D { Name = name };
        Skeleton = new Skeleton3D { Name = "NativeSkeleton" };
        Root.AddChild(Skeleton);
        Root.TreeEntered += SyncBoneAttachments;

        for (int i = 0; i < boneCount; i++)
            Skeleton.AddBone(rig.Bones[i].Name);

        for (int i = 0; i < boneCount; i++)
        {
            var bone = rig.Bones[i];
            var pose = bone.ReferencePose;
            _referencePose[i] = pose;
            _pose[i] = pose;
            Skeleton.SetBoneParent(i, bone.ParentIndex);
            Skeleton.SetBoneRest(i, ToTransform(pose));
        }
        Skeleton.ResetBonePoses();

        if (arrayMesh is not null)
        {
            _baseMeshAabb = arrayMesh.GetAabb();
            var skin = new Skin();
            for (int i = 0; i < boneCount; i++)
                skin.AddBind(i, Skeleton.GetBoneGlobalRest(i).AffineInverse());

            Mesh = new MeshInstance3D
            {
                Name = "NativeSkinnedMesh",
                Mesh = arrayMesh,
                Skin = skin,
                Skeleton = new NodePath(".."),
                CastShadow = castShadows
                    ? GeometryInstance3D.ShadowCastingSetting.On
                    : GeometryInstance3D.ShadowCastingSetting.Off,
                ExtraCullMargin = 2.0f
            };
            Skeleton.AddChild(Mesh);
        }
    }

    public static NativeRigPlayer? TryCreate(
        PackageObjectReference source,
        BsmLevelData level,
        GodotMaterialFactory materials,
        SkeletalMeshData? levelMesh = null,
        IReadOnlyList<int>? materialOverrideRefs = null,
        bool allowMeshless = false,
        bool castShadows = true,
        bool resolveRagdollPair = true,
        string? name = null)
    {
        if (HavokRootMotionReader.ReadLocalRig(source.Package, source.Index, resolveRagdollPair) is not { } rig)
            return null;

        var sockets = SecurityBotSocket.Read(source.Package, source.Index);
        var skinnedData = SkeletalMeshReader.TryRead(source.Package, source.Index, rig.Bones.Count);
        if (skinnedData is not null && levelMesh is not null)
            skinnedData = levelMesh with { Skin = skinnedData.Skin };

        ArrayMesh? arrayMesh = null;
        float minY = 0f, maxY = 1.8f;
        if (skinnedData is { Skin: not null, Sections.Length: > 0 })
        {
            arrayMesh = BuildSkinnedArrayMesh(skinnedData, level, materials, materialOverrideRefs);
            minY = skinnedData.MinY;
            maxY = skinnedData.MaxY;
        }
        else if (levelMesh is not null)
        {
            minY = levelMesh.MinY;
            maxY = levelMesh.MaxY;
        }

        if (arrayMesh is null && !allowMeshless)
            return null;

        string nodeName = name ?? skinnedData?.Name ?? levelMesh?.Name ?? "NativeRig";
        return new NativeRigPlayer(nodeName, rig, sockets, arrayMesh, minY, maxY, castShadows);
    }

    public static NativeRigPlayer TryCreate(
        NativeFirstPersonRig source,
        BsmLevelData level,
        GodotMaterialFactory materials,
        bool castShadows = false,
        string? name = null)
    {
        var arrayMesh = BuildSkinnedArrayMesh(source.Mesh, level, materials, source.MaterialOverrideRefs);
        return new NativeRigPlayer(
            name ?? source.Mesh.Name,
            source.Rig,
            source.Sockets,
            arrayMesh,
            source.Mesh.MinY,
            source.Mesh.MaxY,
            castShadows);
    }

    public bool HasClip(string? clipName, bool allowPartial = true) =>
        ResolveClipName(clipName, allowPartial) is not null;

    public string? ResolveClipName(string? clipName, bool allowPartial = true) =>
        NativeAnimationResolver.ResolveNamedClip(Rig.Clips, clipName, allowPartial)?.Name;

    public bool Play(
        string? clipName,
        bool loop,
        float blendSeconds = 0.14f,
        bool forceRestart = false,
        float speedScale = 1f,
        bool allowPartial = true)
    {
        if (string.IsNullOrWhiteSpace(clipName)) return false;
        string? resolved = ResolveClipName(clipName, allowPartial);
        if (resolved is null || !Rig.TryReadClip(resolved, out var clip))
            return false;

        float effectiveRate = float.IsFinite(speedScale) && MathF.Abs(speedScale) > 0.001f ? speedScale : 1f;
        if (!forceRestart && _playing && _clipName is not null &&
            _clipName.Equals(resolved, StringComparison.OrdinalIgnoreCase) && _loop == loop)
        {
            _rate = effectiveRate;
            Active = true;
            return true;
        }

        if (blendSeconds > 0.001f && _hasAppliedPose)
        {
            Array.Copy(_pose, _blendFrom, _pose.Length);
            _blendDuration = blendSeconds;
            _blendElapsed = 0f;
        }
        else
        {
            _blendDuration = 0f;
            _blendElapsed = 0f;
        }

        _clip = clip;
        _clipName = resolved;
        _loop = loop;
        _rate = effectiveRate;
        _time = effectiveRate < 0f ? clip.DurationSeconds : 0f;
        _playing = true;
        Active = true;
        UpdateCustomAabb(clip);
        ApplyPose();
        return true;
    }

    public bool PlayBackwards(string? clipName, float blendSeconds = 0.08f, bool allowPartial = true)
    {
        if (string.IsNullOrWhiteSpace(clipName)) return false;
        string? resolved = ResolveClipName(clipName, allowPartial);
        if (resolved is null || !Rig.TryReadClip(resolved, out var clip))
            return false;

        bool sameClip = _clipName is not null && _clipName.Equals(resolved, StringComparison.OrdinalIgnoreCase);
        float startTime = sameClip ? Math.Clamp(_time, 0f, clip.DurationSeconds) : clip.DurationSeconds;

        if (!sameClip && blendSeconds > 0.001f && _hasAppliedPose)
        {
            Array.Copy(_pose, _blendFrom, _pose.Length);
            _blendDuration = blendSeconds;
            _blendElapsed = 0f;
        }
        else
        {
            _blendDuration = 0f;
            _blendElapsed = 0f;
        }

        _clip = clip;
        _clipName = resolved;
        _loop = false;
        _rate = -1f;
        _time = startTime;
        _playing = true;
        Active = true;
        UpdateCustomAabb(clip);
        ApplyPose();
        return true;
    }

    public bool Park(string? clipName, double positionSeconds = 0.0, bool allowPartial = false)
    {
        if (string.IsNullOrWhiteSpace(clipName)) return false;
        string? resolved = ResolveClipName(clipName, allowPartial);
        if (resolved is null || !Rig.TryReadClip(resolved, out var clip))
            return false;

        _clip = clip;
        _clipName = resolved;
        _loop = false;
        _rate = 1f;
        _blendDuration = 0f;
        _blendElapsed = 0f;
        _time = double.IsFinite(positionSeconds)
            ? Math.Clamp((float)positionSeconds, 0f, clip.DurationSeconds)
            : 0f;
        _playing = false;
        Active = false;
        UpdateCustomAabb(clip);
        ApplyPose();
        SyncBoneAttachments();
        return true;
    }

    public void Seek(double positionSeconds)
    {
        if (_clip is null) return;
        _time = double.IsFinite(positionSeconds)
            ? Math.Clamp((float)positionSeconds, 0f, _clip.DurationSeconds)
            : 0f;
        ApplyPose();
    }

    public void Pause() => _playing = false;

    public void Stop()
    {
        _playing = false;
        _clip = null;
        _clipName = null;
        _blendDuration = 0f;
    }

    public void Advance(float dt)
    {
        if (!Active || !_playing || _clip is null || !float.IsFinite(dt) || dt <= 0f)
            return;

        if (_blendDuration > 0f)
        {
            _blendElapsed += dt;
            if (_blendElapsed >= _blendDuration)
                _blendDuration = 0f;
        }

        float duration = _clip.DurationSeconds;
        if (duration <= 1e-5f)
        {
            _time = 0f;
            if (!_loop) _playing = false;
            ApplyPose();
            return;
        }

        _time += dt * _rate;
        if (_loop)
        {
            _time %= duration;
            if (_time < 0f) _time += duration;
        }
        else if (_rate >= 0f && _time >= duration)
        {
            _time = duration;
            _playing = false;
        }
        else if (_rate < 0f && _time <= 0f)
        {
            _time = 0f;
            _playing = false;
        }

        ApplyPose();
    }

    public Node3D? FindSocket(string socketName)
    {
        if (string.IsNullOrWhiteSpace(socketName)) return null;
        string trimmed = socketName.Trim();
        string stripped = trimmed.StartsWith("SOCKET_", StringComparison.OrdinalIgnoreCase)
            ? trimmed["SOCKET_".Length..]
            : trimmed;

        if (_mountedSockets.TryGetValue(stripped, out var existing))
            return existing;

        if (_socketDefs.TryGetValue(stripped, out var socket) || _socketDefs.TryGetValue(trimmed, out socket))
        {
            int boneIdx = Rig.FindBone(socket.Bone);
            if (boneIdx >= 0)
            {
                var joint = new BoneAttachment3D
                {
                    Name = $"Attach_{stripped}",
                    BoneName = Rig.Bones[boneIdx].Name,
                    BoneIdx = boneIdx
                };
                var node = new Node3D
                {
                    Name = $"SOCKET_{stripped}",
                    Transform = new Transform3D(
                        new Basis(ToGodot(socket.AxisX), ToGodot(socket.AxisY), ToGodot(socket.AxisZ)),
                        ToGodot(socket.Origin))
                };
                joint.AddChild(node);
                Skeleton.AddChild(joint);
                RegisterBoneAttachment(joint, boneIdx);
                _mountedSockets[stripped] = node;
                return node;
            }
        }

        int directBone = Rig.FindBone(stripped);
        if (directBone < 0 && !stripped.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            directBone = Rig.FindBone(trimmed);
        if (directBone < 0)
        {
            for (int i = 0; i < Rig.Bones.Count; i++)
            {
                if (Rig.Bones[i].Name.Equals(stripped, StringComparison.OrdinalIgnoreCase) ||
                    Rig.Bones[i].Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    directBone = i;
                    break;
                }
            }
        }
        if (directBone < 0)
        {
            for (int i = 0; i < Rig.Bones.Count; i++)
            {
                if (Rig.Bones[i].Name.Contains(stripped, StringComparison.OrdinalIgnoreCase))
                {
                    directBone = i;
                    break;
                }
            }
        }
        if (directBone < 0) return null;

        var boneAttach = new BoneAttachment3D
        {
            Name = $"Attach_{Rig.Bones[directBone].Name}",
            BoneName = Rig.Bones[directBone].Name,
            BoneIdx = directBone
        };
        Skeleton.AddChild(boneAttach);
        RegisterBoneAttachment(boneAttach, directBone);
        _mountedSockets[stripped] = boneAttach;
        return boneAttach;
    }

    public bool TryGetBoneWorldTransform(string boneName, out Transform3D worldTransform)
    {
        worldTransform = default;
        if (string.IsNullOrWhiteSpace(boneName) || !GodotObject.IsInstanceValid(Skeleton))
            return false;

        string trimmed = boneName.Trim();
        string stripped = trimmed.StartsWith("SOCKET_", StringComparison.OrdinalIgnoreCase)
            ? trimmed["SOCKET_".Length..]
            : trimmed;

        if ((_mountedSockets.TryGetValue(stripped, out var mounted) || _mountedSockets.TryGetValue(trimmed, out mounted)) &&
            GodotObject.IsInstanceValid(mounted) && mounted.IsInsideTree())
        {
            worldTransform = mounted.GlobalTransform;
            return true;
        }

        Transform3D skelGlobal = Skeleton.IsInsideTree()
            ? Skeleton.GlobalTransform
            : (Root.IsInsideTree() ? Root.GlobalTransform : Root.Transform) * Skeleton.Transform;

        if (_socketDefs.TryGetValue(stripped, out var socket) || _socketDefs.TryGetValue(trimmed, out socket))
        {
            int socketBoneIdx = FindBoneIndex(socket.Bone);
            if (socketBoneIdx >= 0)
            {
                var socketLocal = new Transform3D(
                    new Basis(ToGodot(socket.AxisX), ToGodot(socket.AxisY), ToGodot(socket.AxisZ)),
                    ToGodot(socket.Origin));
                worldTransform = skelGlobal * Skeleton.GetBoneGlobalPose(socketBoneIdx) * socketLocal;
                return true;
            }
        }

        foreach (var (attachment, boneIdx) in _boneAttachments)
        {
            if (!GodotObject.IsInstanceValid(attachment)) continue;
            if (attachment.BoneName.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                attachment.BoneName.Equals(stripped, StringComparison.OrdinalIgnoreCase))
            {
                worldTransform = attachment.IsInsideTree()
                    ? attachment.GlobalTransform
                    : skelGlobal * Skeleton.GetBoneGlobalPose(boneIdx);
                return true;
            }
        }

        int idx = FindBoneIndex(trimmed);
        if (idx < 0 && !stripped.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            idx = FindBoneIndex(stripped);
        if (idx < 0)
            return false;

        worldTransform = skelGlobal * Skeleton.GetBoneGlobalPose(idx);
        return true;
    }

    public bool TryGetBoneWorldPosition(string boneName, out Vector3 worldPosition)
    {
        if (TryGetBoneWorldTransform(boneName, out var worldTransform))
        {
            worldPosition = worldTransform.Origin;
            return true;
        }
        worldPosition = default;
        return false;
    }

    private int FindBoneIndex(string boneName)
    {
        int idx = Skeleton.FindBone(boneName);
        if (idx >= 0) return idx;
        int count = Skeleton.GetBoneCount();
        for (int i = 0; i < count; i++)
        {
            if (Skeleton.GetBoneName(i).Equals(boneName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        for (int i = 0; i < count; i++)
        {
            if (Skeleton.GetBoneName(i).Contains(boneName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public Node3D? AttachNodeToSocket(
        string socketName,
        Node3D child,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset,
        string? holderName = null,
        string? attachmentLabel = null)
    {
        if (FindSocket(socketName) is not { } mount)
            return null;

        var (_, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            System.Numerics.Vector3.Zero, rotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
        var rotBasis = new Basis(ToGodot(bx), ToGodot(by), ToGodot(bz));
        if (MathF.Abs(rotBasis.Determinant()) < 1e-6f) rotBasis = Basis.Identity;

        var holder = new Node3D
        {
            Name = holderName ?? $"SocketNode_{socketName}",
            Transform = new Transform3D(rotBasis, ToGodot(locationOffsetMeters))
        };
        holder.AddChild(child);
        mount.AddChild(holder);
        RegisterLabeledAttachment(attachmentLabel, holder);
        return holder;
    }

    public Node3D? AttachMeshToSocket(
        string socketName,
        ArrayMesh mesh,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset,
        string? holderName = null,
        bool castShadows = true,
        string? attachmentLabel = null,
        bool shouldCollide = false)
    {
        var mi = new MeshInstance3D
        {
            Name = "Mesh",
            Mesh = mesh,
            CastShadow = castShadows
                ? GeometryInstance3D.ShadowCastingSetting.On
                : GeometryInstance3D.ShadowCastingSetting.Off
        };
        var holder = AttachNodeToSocket(socketName, mi, locationOffsetMeters, rotationOffset,
            holderName ?? $"SocketMesh_{socketName}", attachmentLabel);
        if (holder is null)
        {
            mi.QueueFree();
            return null;
        }

        if (shouldCollide && mesh.GetSurfaceCount() > 0)
        {
            var shape = mesh.CreateTrimeshShape();
            if (shape is not null && shape.Data.Length >= 3)
            {
                shape.BackfaceCollision = true;
                var body = new StaticBody3D
                {
                    Name = "AttachmentCollision",
                    CollisionLayer = 1u,
                    CollisionMask = 1u
                };
                body.AddChild(new CollisionShape3D { Shape = shape });
                holder.AddChild(body);
            }
        }

        return holder;
    }

    public Node3D? AttachChildNodeToBone(
        string boneName,
        Node3D child,
        Vector3 localOffsetMeters,
        UnrealRotator localRotation,
        string nodeName,
        string? attachmentLabel = null) =>
        AttachChildNodeToBone(boneName, child,
            new System.Numerics.Vector3(localOffsetMeters.X, localOffsetMeters.Y, localOffsetMeters.Z),
            localRotation, nodeName, attachmentLabel);

    public Node3D? AttachChildNodeToBone(
        string boneName,
        Node3D child,
        System.Numerics.Vector3 localOffsetMeters,
        UnrealRotator localRotation,
        string nodeName,
        string? attachmentLabel = null) =>
        AttachNodeToSocket(boneName, child, localOffsetMeters, localRotation, nodeName, attachmentLabel);

    public IReadOnlyList<Node3D> GetLabeledAttachments(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || !_labeledAttachments.TryGetValue(label.Trim(), out var list))
            return Array.Empty<Node3D>();
        list.RemoveAll(n => !GodotObject.IsInstanceValid(n));
        return list;
    }

    public bool ApplyMaterialOverrideToLabeledSubtree(string label, int surfaceSlot, Material material)
    {
        var nodes = GetLabeledAttachments(label);
        if (nodes.Count == 0)
            return false;

        bool applied = false;
        foreach (var root in nodes)
            applied |= ApplyMaterialOverrideRecursive(root, surfaceSlot, material);
        return applied;
    }

    private void RegisterLabeledAttachment(string? label, Node3D node)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        string key = label.Trim();
        if (!_labeledAttachments.TryGetValue(key, out var list))
            _labeledAttachments[key] = list = new List<Node3D>(2);
        list.Add(node);
    }

    private static bool ApplyMaterialOverrideRecursive(Node node, int surfaceSlot, Material material)
    {
        bool applied = false;
        if (node is MeshInstance3D mi && mi.Mesh is not null)
        {
            int surfaceCount = mi.Mesh.GetSurfaceCount();
            if (surfaceSlot >= 0 && surfaceSlot < surfaceCount)
            {
                mi.SetSurfaceOverrideMaterial(surfaceSlot, material);
                applied = true;
            }
            else if (surfaceSlot < 0)
            {
                for (int s = 0; s < surfaceCount; s++)
                    mi.SetSurfaceOverrideMaterial(s, material);
                applied |= surfaceCount > 0;
            }
        }
        foreach (Node child in node.GetChildren())
            applied |= ApplyMaterialOverrideRecursive(child, surfaceSlot, material);
        return applied;
    }

    public bool TryAttachToBone(string boneName, Node3D child, Transform3D offset)
    {
        int index = Rig.FindBone(boneName);
        if (index < 0) return false;
        var attachment = new BoneAttachment3D
        {
            Name = $"Attach_{Rig.Bones[index].Name}",
            BoneName = Rig.Bones[index].Name,
            BoneIdx = index
        };
        child.Transform = offset;
        attachment.AddChild(child);
        Skeleton.AddChild(attachment);
        RegisterBoneAttachment(attachment, index);
        return true;
    }

    public void SyncBoneAttachments()
    {
        if (!GodotObject.IsInstanceValid(Skeleton)) return;
        if (_hasAppliedPose)
            WritePoseToSkeleton();
        foreach (var (attachment, boneIdx) in _boneAttachments)
        {
            if (!GodotObject.IsInstanceValid(attachment)) continue;
            attachment.Transform = Skeleton.GetBoneGlobalPose(boneIdx);
            attachment.OnBonePoseUpdate(boneIdx);
        }
    }

    private void RegisterBoneAttachment(BoneAttachment3D attachment, int boneIdx)
    {
        _boneAttachments.Add((attachment, boneIdx));
        if (!GodotObject.IsInstanceValid(Skeleton)) return;
        attachment.Transform = Skeleton.GetBoneGlobalPose(boneIdx);
        attachment.OnBonePoseUpdate(boneIdx);
    }

    public void ApplyCurrentPose() => ApplyPose();

    private void ApplyPose()
    {
        if (_clip is null) return;
        if (_clip.IsAdditive)
            _clip.SampleAdditive(_time, _referencePose, _sampled);
        else
            _clip.Sample(_time, _sampled);

        if (_blendDuration > 0f && _blendElapsed < _blendDuration)
        {
            float t = Math.Clamp(_blendElapsed / _blendDuration, 0f, 1f);
            for (int i = 0; i < _pose.Length; i++)
            {
                var a = _blendFrom[i];
                var b = _sampled[i];
                _pose[i] = new(
                    System.Numerics.Vector3.Lerp(a.PositionMeters, b.PositionMeters, t),
                    System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Slerp(a.Rotation, b.Rotation, t)),
                    System.Numerics.Vector3.Lerp(a.Scale, b.Scale, t));
            }
        }
        else
        {
            Array.Copy(_sampled, _pose, _pose.Length);
        }

        WritePoseToSkeleton();
        foreach (var (attachment, boneIdx) in _boneAttachments)
        {
            if (!GodotObject.IsInstanceValid(attachment)) continue;
            attachment.Transform = Skeleton.GetBoneGlobalPose(boneIdx);
            attachment.OnBonePoseUpdate(boneIdx);
        }
        _hasAppliedPose = true;
    }

    private void WritePoseToSkeleton()
    {
        for (int i = 0; i < _pose.Length; i++)
        {
            var p = _pose[i];
            Skeleton.SetBonePosePosition(i, ToGodot(p.PositionMeters));
            Skeleton.SetBonePoseRotation(i, ToGodot(p.Rotation));
            Skeleton.SetBonePoseScale(i, ToGodot(p.Scale));
        }
    }

    private static ArrayMesh BuildSkinnedArrayMesh(
        SkeletalMeshData data,
        BsmLevelData level,
        GodotMaterialFactory materials,
        IReadOnlyList<int>? materialOverrides)
    {
        var skin = data.Skin!;
        var mesh = new ArrayMesh { ResourceName = data.Name };
        var vertices = new Vector3[data.Positions.Length];
        for (int i = 0; i < vertices.Length; i++) vertices[i] = ToGodot(data.Positions[i]);
        var normals = new Vector3[data.Normals.Length];
        for (int i = 0; i < normals.Length; i++) normals[i] = ToGodot(data.Normals[i]);
        var uvs = new Vector2[data.Uvs.Length];
        for (int i = 0; i < uvs.Length; i++) uvs[i] = new Vector2(data.Uvs[i].X, data.Uvs[i].Y);

        foreach (var section in data.Sections)
        {
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Godot.Mesh.ArrayType.Max);
            arrays[(int)Godot.Mesh.ArrayType.Vertex] = vertices;
            arrays[(int)Godot.Mesh.ArrayType.Normal] = normals;
            arrays[(int)Godot.Mesh.ArrayType.TexUV] = uvs;
            arrays[(int)Godot.Mesh.ArrayType.Bones] = skin.BoneIndices;
            arrays[(int)Godot.Mesh.ArrayType.Weights] = skin.Weights;
            arrays[(int)Godot.Mesh.ArrayType.Index] =
                data.Indices.AsSpan(section.FirstIndex, section.TriangleCount * 3).ToArray();
            mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);

            int materialRef = section.MaterialRef;
            if (materialOverrides is not null && (uint)section.MaterialIndex < (uint)materialOverrides.Count)
            {
                int overrideRef = materialOverrides[section.MaterialIndex];
                if (overrideRef > 0) materialRef = overrideRef;
            }
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, materials.GetOrCreate(materialRef, level));
        }
        return mesh;
    }

    private void UpdateCustomAabb(HavokLocalClip clip)
    {
        if (Mesh is null || ReferenceEquals(_customAabbClip, clip))
            return;
        _customAabbClip = clip;
        if (!_clipAabbCache.TryGetValue(clip, out var aabb))
        {
            aabb = ComputeExpandedClipAabb(clip, Rig.Bones, _baseMeshAabb);
            _clipAabbCache[clip] = aabb;
        }
        Mesh.CustomAabb = aabb;
    }

    private static Aabb ComputeExpandedClipAabb(
        HavokLocalClip clip,
        IReadOnlyList<HavokLocalBone> bones,
        Aabb baseMeshAabb)
    {
        int boneCount = bones.Count;
        if (clip.IsAdditive || boneCount == 0 || clip.FrameCount <= 0)
            return default;

        var restPos = new System.Numerics.Vector3[boneCount];
        var restRot = new System.Numerics.Quaternion[boneCount];
        var restScale = new System.Numerics.Vector3[boneCount];
        for (int b = 0; b < boneCount; b++)
        {
            var p = bones[b].ReferencePose;
            int parent = bones[b].ParentIndex;
            if (parent >= 0 && parent < b)
            {
                restPos[b] = restPos[parent] + System.Numerics.Vector3.Transform(p.PositionMeters * restScale[parent], restRot[parent]);
                restRot[b] = System.Numerics.Quaternion.Normalize(restRot[parent] * p.Rotation);
                restScale[b] = restScale[parent] * p.Scale;
            }
            else
            {
                restPos[b] = p.PositionMeters;
                restRot[b] = p.Rotation;
                restScale[b] = p.Scale;
            }
        }

        int sampleCount = Math.Min(clip.FrameCount, 64);
        var sampled = new HavokLocalPose[boneCount];
        var modelPos = new System.Numerics.Vector3[boneCount];
        var modelRot = new System.Numerics.Quaternion[boneCount];
        var modelScale = new System.Numerics.Vector3[boneCount];
        var minPos = new System.Numerics.Vector3(float.PositiveInfinity);
        var maxPos = new System.Numerics.Vector3(float.NegativeInfinity);
        float maxTravelSq = 0f;

        for (int s = 0; s < sampleCount; s++)
        {
            float t = sampleCount > 1 ? clip.DurationSeconds * s / (sampleCount - 1) : 0f;
            clip.Sample(t, sampled);
            for (int b = 0; b < boneCount; b++)
            {
                var p = sampled[b];
                int parent = bones[b].ParentIndex;
                if (parent >= 0 && parent < b)
                {
                    modelPos[b] = modelPos[parent] + System.Numerics.Vector3.Transform(p.PositionMeters * modelScale[parent], modelRot[parent]);
                    modelRot[b] = System.Numerics.Quaternion.Normalize(modelRot[parent] * p.Rotation);
                    modelScale[b] = modelScale[parent] * p.Scale;
                }
                else
                {
                    modelPos[b] = p.PositionMeters;
                    modelRot[b] = p.Rotation;
                    modelScale[b] = p.Scale;
                }

                minPos = System.Numerics.Vector3.Min(minPos, modelPos[b]);
                maxPos = System.Numerics.Vector3.Max(maxPos, modelPos[b]);
                float dSq = System.Numerics.Vector3.DistanceSquared(modelPos[b], restPos[b]);
                if (dSq > maxTravelSq) maxTravelSq = dSq;
            }
        }

        if (maxTravelSq <= 1.0f || !float.IsFinite(minPos.X) || !float.IsFinite(maxPos.X))
            return default;

        float pad = baseMeshAabb.Size.Length() * 0.5f + 1.0f;
        var padVec = new Vector3(pad, pad, pad);
        var travelAabb = new Aabb(ToGodot(minPos) - padVec, ToGodot(maxPos - minPos) + padVec * 2f);
        return baseMeshAabb.HasVolume() ? baseMeshAabb.Merge(travelAabb) : travelAabb;
    }

    private static Transform3D ToTransform(HavokLocalPose pose) =>
        new(new Basis(ToGodot(pose.Rotation)) * Basis.FromScale(ToGodot(pose.Scale)), ToGodot(pose.PositionMeters));

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Quaternion ToGodot(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}
