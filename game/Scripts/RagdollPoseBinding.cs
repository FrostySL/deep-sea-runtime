using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Transfers a living skeleton pose into native rigid bodies and maps the simulated pose back.</summary>
internal sealed class RagdollPoseBinding
{
    private readonly Skeleton3D _visual;
    private readonly HavokRagdollRig _rig;
    private readonly int[] _nativeByVisual;
    private readonly Transform3D[] _originalVisualLocals;
    private readonly Transform3D[] _nativeToVisualRest;
    private readonly Transform3D[] _originalNativeLocals;
    private readonly Transform3D[] _mappedNativePose;
    private readonly Transform3D?[] _nativeGoals;
    private readonly Transform3D[] _visualPose;
    private readonly Transform3D[] _ragdollPose;
    private readonly Transform3D[] _bodyToBone;
    private readonly int[][] _reverseChains;

    public Transform3D[] InitialBodyPoses { get; }

    private RagdollPoseBinding(Skeleton3D visual, HavokRagdollRig rig, Transform3D placement,
        int[] visualByNative, HavokRagdollBoneMapping[] activation)
    {
        _visual = visual;
        _rig = rig;
        int nativeCount = rig.AnimationRig.Bones.Count;
        _nativeByVisual = new int[visual.GetBoneCount()];
        Array.Fill(_nativeByVisual, -1);
        _originalVisualLocals = new Transform3D[_nativeByVisual.Length];
        _nativeToVisualRest = new Transform3D[nativeCount];
        _originalNativeLocals = new Transform3D[nativeCount];
        _mappedNativePose = new Transform3D[nativeCount];
        _nativeGoals = new Transform3D?[nativeCount];
        _visualPose = new Transform3D[_nativeByVisual.Length];
        _ragdollPose = new Transform3D[rig.Bodies.Count];
        _bodyToBone = new Transform3D[rig.Bodies.Count];
        _reverseChains = rig.RagdollToAnimation.ChainMappings.Select(chain =>
            BonePath(rig.AnimationRig.Bones, chain.TargetFirstBone, chain.TargetLastBone)).ToArray();
        InitialBodyPoses = new Transform3D[rig.Bodies.Count];

        var nativeRest = new Transform3D[nativeCount];
        var nativePose = new Transform3D[nativeCount];
        for (int i = 0; i < _nativeByVisual.Length; i++)
            _originalVisualLocals[i] = visual.GetBonePose(i);

        for (int i = 0; i < nativeCount; i++)
        {
            var bone = rig.AnimationRig.Bones[i];
            int parent = bone.ParentIndex;
            var localRest = Pose(bone.ReferencePose);
            nativeRest[i] = (parent < 0 ? placement : nativeRest[parent]) * localRest;
            var parentPose = parent < 0 ? placement : nativePose[parent];
            nativePose[i] = parentPose * localRest;
            int visibleBone = visualByNative[i];
            if (visibleBone >= 0)
            {
                _nativeByVisual[visibleBone] = i;
                var visibleRest = visual.GlobalTransform * visual.GetBoneGlobalRest(visibleBone);
                var visiblePose = visual.GlobalTransform * visual.GetBoneGlobalPose(visibleBone);
                _nativeToVisualRest[i] = nativeRest[i].AffineInverse() * visibleRest;
                nativePose[i] = visiblePose * _nativeToVisualRest[i].AffineInverse();
            }
            _originalNativeLocals[i] = parent < 0 ? nativePose[i] : parentPose.AffineInverse() * nativePose[i];
        }

        foreach (var map in activation)
        {
            int i = map.TargetBone;
            var body = rig.Bodies[i];
            var boneToBody = Frame(body.BoneRestFrame).AffineInverse() * Frame(body.RestFrame);
            _bodyToBone[i] = boneToBody.AffineInverse();
            InitialBodyPoses[i] = (nativePose[map.SourceBone] * Pose(map.RelativePose) * boneToBody).Orthonormalized();
        }
    }

    public static RagdollPoseBinding? TryCreate(Skeleton3D visual, HavokRagdollRig rig, Transform3D placement)
    {
        var visibleBones = Enumerable.Range(0, visual.GetBoneCount())
            .ToLookup(i => CanonicalName(visual.GetBoneName(i)));
        var visualByNative = rig.AnimationRig.Bones.Select(bone =>
        {
            var matches = visibleBones[CanonicalName(bone.Name)];
            return matches.Count() == 1 ? matches.First() : -1;
        }).ToArray();

        var forward = rig.AnimationToRagdoll.SimpleMappings.ToLookup(map => map.TargetBone);
        var activation = new HavokRagdollBoneMapping[rig.Bodies.Count];
        for (int i = 0; i < activation.Length; i++)
        {
            var candidates = forward[i].ToArray();
            if (candidates.Length > 1)
            {
                // A skin may map twist helpers to the same body. The primary bone follows
                // the same immediate parent edge as the physical skeleton.
                var parentSources = forward[rig.Bodies[i].ParentIndex].Select(map => map.SourceBone);
                candidates = candidates.Where(map =>
                    parentSources.Contains(rig.AnimationRig.Bones[map.SourceBone].ParentIndex)).ToArray();
            }
            if (candidates.Length != 1 || visualByNative[candidates[0].SourceBone] < 0)
                return null;
            activation[i] = candidates[0];
        }
        return new RagdollPoseBinding(visual, rig, placement, visualByNative, activation);
    }

    public void Apply(IReadOnlyList<RigidBody3D> bodies)
    {
        for (int i = 0; i < bodies.Count; i++)
            _ragdollPose[i] = bodies[i].GlobalTransform * _bodyToBone[i];

        Array.Clear(_nativeGoals);
        foreach (var map in _rig.RagdollToAnimation.SimpleMappings)
            _nativeGoals[map.TargetBone] = _ragdollPose[map.SourceBone] * Pose(map.RelativePose);
        for (int i = 0; i < _reverseChains.Length; i++)
            MapChain(_rig.RagdollToAnimation.ChainMappings[i], _reverseChains[i]);

        for (int i = 0; i < _mappedNativePose.Length; i++)
        {
            int parent = _rig.AnimationRig.Bones[i].ParentIndex;
            _mappedNativePose[i] = _nativeGoals[i] ?? (parent < 0 ? _originalNativeLocals[i]
                : _mappedNativePose[parent] * _originalNativeLocals[i]);
        }

        for (int i = 0; i < _visualPose.Length; i++)
        {
            int parent = _visual.GetBoneParent(i);
            var parentWorld = parent < 0 ? _visual.GlobalTransform : _visualPose[parent];
            int native = _nativeByVisual[i];
            if (native < 0)
            {
                _visualPose[i] = parentWorld * _originalVisualLocals[i];
                continue;
            }
            var world = _mappedNativePose[native] * _nativeToVisualRest[native];
            var local = parentWorld.AffineInverse() * world;
            _visual.SetBonePose(i, local);
            _visualPose[i] = world;
        }
    }

    private void MapChain(HavokRagdollChainMapping mapping, int[] path)
    {
        if (path.Length < 2) return;
        var first = _ragdollPose[mapping.SourceFirstBone] * Pose(mapping.FirstRelativePose);
        var last = _ragdollPose[mapping.SourceLastBone] * Pose(mapping.LastRelativePose);
        _nativeGoals[path[0]] ??= first;
        _nativeGoals[path[^1]] ??= last;

        // Transfer the difference between the captured chain and the mapped endpoint
        // along the intermediate joints. The explicit mappings own the ends.
        var capturedEnd = first;
        float chainLength = 0f;
        for (int i = 1; i < path.Length; i++)
        {
            capturedEnd *= _originalNativeLocals[path[i]];
            chainLength += _originalNativeLocals[path[i]].Origin.Length();
        }
        if (chainLength <= 0.0001f) return;
        Vector3 offset = last.Origin - capturedEnd.Origin;
        var rotation = last.Basis.GetRotationQuaternion() * capturedEnd.Basis.GetRotationQuaternion().Inverse();
        var segment = first;
        float length = 0f;
        for (int i = 1; i < path.Length - 1; i++)
        {
            var local = _originalNativeLocals[path[i]];
            segment *= local;
            length += local.Origin.Length();
            float weight = length / chainLength;
            _nativeGoals[path[i]] ??= new Transform3D(
                new Basis(Quaternion.Identity.Slerp(rotation, weight)) * segment.Basis, segment.Origin + offset * weight);
        }
    }

    private static int[] BonePath(IReadOnlyList<HavokLocalBone> bones, int first, int last)
    {
        var path = new List<int>();
        for (int i = last; i >= 0; i = bones[i].ParentIndex)
        {
            path.Add(i);
            if (i != first) continue;
            path.Reverse();
            return path.ToArray();
        }
        return [];
    }

    private static string CanonicalName(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static Transform3D Frame(HavokRagdollFrame frame) =>
        new(new Basis(Rotation(frame.Rotation)), Vector(frame.PositionMeters));

    private static Transform3D Pose(HavokLocalPose pose) =>
        new(new Basis(Rotation(pose.Rotation)) * Basis.FromScale(Vector(pose.Scale)), Vector(pose.PositionMeters));

    private static Quaternion Rotation(System.Numerics.Quaternion value) => new(value.X, value.Y, value.Z, value.W);
    private static Vector3 Vector(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);
}
