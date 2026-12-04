using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays installed first-person skeletal data through Godot's skinning path.</summary>
internal sealed class NativeScriptedHands
{
    private static readonly Basis ToCamera = new(Vector3.Forward, Vector3.Up, Vector3.Right);

    private readonly HavokLocalRig _rig;
    private readonly Skeleton3D _skeleton;
    private readonly HavokLocalPose[] _pose;
    private readonly NativeHandEffects _effects;
    private readonly Dictionary<string, Node3D> _sockets = new(StringComparer.OrdinalIgnoreCase);
    private HavokLocalClip? _clip;
    private float _time;
    private float _rate;
    private bool _loop;
    private MeshInstance3D? _attachment;

    public Node3D Root { get; }
    public MeshInstance3D Mesh { get; }
    public bool IsPlaying => _clip is not null;
    public float DurationSeconds => _clip?.DurationSeconds ?? 0f;
    public float ClipTimeSeconds => _time;

    public NativeScriptedHands(NativeFirstPersonRig source, BsmLevelData level, GodotMaterialFactory materials,
        bool equippedIdle = false, Action<AnimationEffectNotify>? notifySound = null)
    {
        _rig = source.Rig;
        _pose = new HavokLocalPose[_rig.Bones.Count];
        Root = new Node3D
        {
            Name = equippedIdle ? "NativeEquippedElectroBoltIdle" : "NativeScriptedHands",
            Visible = false,
            Basis = ToCamera
        };
        _skeleton = new Skeleton3D { Name = "NativeHandSkeleton" };
        Root.AddChild(_skeleton);
        for (int i = 0; i < _rig.Bones.Count; i++)
            _skeleton.AddBone(_rig.Bones[i].Name);
        for (int i = 0; i < _rig.Bones.Count; i++)
        {
            var bone = _rig.Bones[i];
            _skeleton.SetBoneParent(i, bone.ParentIndex);
            _skeleton.SetBoneRest(i, ToTransform(bone.ReferencePose));
        }
        _skeleton.ResetBonePoses();

        var skin = new Skin();
        for (int i = 0; i < _rig.Bones.Count; i++)
            skin.AddBind(i, _skeleton.GetBoneGlobalRest(i).AffineInverse());

        Mesh = new MeshInstance3D
        {
            Name = "NativeHandMesh",
            Mesh = BuildMesh(source, level, materials),
            Skin = skin,
            Skeleton = new NodePath(".."),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 2f
        };
        _skeleton.AddChild(Mesh);
        _effects = new NativeHandEffects(level, materials, this, equippedIdle, notifySound);
        foreach (var (name, socket) in source.Sockets)
        {
            int bone = _rig.FindBone(socket.Bone);
            if (bone < 0) continue;
            var joint = new BoneAttachment3D { Name = $"Attach_{name}", BoneName = _rig.Bones[bone].Name };
            var node = new Node3D
            {
                Name = $"SOCKET_{name}",
                Transform = new Transform3D(new Basis(Vector(socket.AxisX), Vector(socket.AxisY), Vector(socket.AxisZ)),
                    Vector(socket.Origin))
            };
            joint.AddChild(node);
            _skeleton.AddChild(joint);
            _sockets.Add(name, node);
        }
    }

    public bool TryPlay(string clipName, float rate, bool loop)
    {
        if (!_rig.TryReadClip(clipName, out var clip)) return false;
        _clip = clip;
        _time = 0f;
        _rate = rate;
        _loop = loop;
        Root.SetMeta("scripted_clip", clipName);
        _effects.StartClip(clipName);
        ApplyPose();
        return true;
    }

    public void Advance(float dt, bool processEffects = true)
    {
        if (_clip is null) return;
        float current = _time + dt * _rate;
        _time = _loop ? current % _clip.DurationSeconds : Math.Min(current, _clip.DurationSeconds);
        ApplyPose();
        if (processEffects) _effects.Advance(_time, _loop && current >= _clip.DurationSeconds, dt);
    }

    public void Stop(bool resetEffects = false)
    {
        _clip = null;
        Root.Hide();
        Root.SetMeta("scripted_clip", "");
        if (resetEffects) _effects.Clear();
    }

    public Node3D? FindSocket(string name)
    {
        if (name.StartsWith("SOCKET_", StringComparison.OrdinalIgnoreCase))
            name = name["SOCKET_".Length..];
        if (_sockets.TryGetValue(name, out var socket)) return socket;
        int bone = _rig.FindBone(name);
        if (bone < 0) return null;
        var joint = new BoneAttachment3D { Name = $"Attach_{bone}", BoneName = _rig.Bones[bone].Name };
        _skeleton.AddChild(joint);
        _sockets.Add(name, joint);
        return joint;
    }

    public void SetAttachment(ScriptedHandAttachment? attachment, ScriptedHandMesh? meshes)
    {
        if (_attachment is not null)
        {
            _attachment.GetParent().RemoveChild(_attachment);
            _attachment.QueueFree();
            _attachment = null;
        }
        if (attachment is null || FindSocket(attachment.AttachmentBone) is not { } mount ||
            meshes?.Instantiate(attachment, procedural: false) is not { } prop) return;
        mount.AddChild(prop);
        _attachment = prop;
    }

    private void ApplyPose()
    {
        if (_clip is null) return;
        _clip.Sample(_time, _pose);
        for (int i = 0; i < _pose.Length; i++)
        {
            var p = _pose[i];
            _skeleton.SetBonePosePosition(i, Vector(p.PositionMeters));
            _skeleton.SetBonePoseRotation(i, Rotation(p.Rotation));
            _skeleton.SetBonePoseScale(i, Vector(p.Scale));
        }
        Root.SetMeta("scripted_clip_time", _time);
    }

    private static ArrayMesh BuildMesh(NativeFirstPersonRig source, BsmLevelData level, GodotMaterialFactory materials)
    {
        var data = source.Mesh;
        var skin = data.Skin!;
        var mesh = new ArrayMesh { ResourceName = data.Name };
        var vertices = data.Positions.Select(Vector).ToArray();
        var normals = data.Normals.Select(Vector).ToArray();
        var uvs = data.Uvs.Select(v => new Vector2(v.X, v.Y)).ToArray();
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
            int material = (uint)section.MaterialIndex < (uint)source.MaterialOverrideRefs.Count
                ? source.MaterialOverrideRefs[section.MaterialIndex] : 0;
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1,
                materials.GetOrCreate(material != 0 ? material : section.MaterialRef, level));
        }
        return mesh;
    }

    private static Transform3D ToTransform(HavokLocalPose pose) =>
        new(new Basis(Rotation(pose.Rotation)) * Basis.FromScale(Vector(pose.Scale)), Vector(pose.PositionMeters));

    private static Vector3 Vector(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Quaternion Rotation(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}
