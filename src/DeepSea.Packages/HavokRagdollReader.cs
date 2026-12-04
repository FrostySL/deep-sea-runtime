using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeepSea.Packages;

public readonly record struct HavokRagdollFrame(Vector3 PositionMeters, Quaternion Rotation);
public sealed record HavokRagdollBody(string Name, int ParentIndex, HavokRagdollFrame RestFrame, HavokRagdollFrame BoneRestFrame,
    Vector3 CapsuleStartMeters, Vector3 CapsuleEndMeters, float RadiusMeters, float? MassKg,
    float Friction, float Restitution, float LinearDamping, float AngularDamping);

public sealed record HavokRagdollJointLimits(float ConeRadians, float PlaneMinimumRadians, float PlaneMaximumRadians,
    float TwistMinimumRadians, float TwistMaximumRadians);

public sealed record HavokRagdollMotor(float MinimumForce, float MaximumForce, float Tau, float Damping,
    float ProportionalRecoveryVelocity, float ConstantRecoveryVelocity);

public sealed record HavokRagdollJoint(int BodyA, int BodyB, HavokRagdollFrame FrameA, HavokRagdollFrame FrameB,
    HavokRagdollJointLimits? Limits, IReadOnlyList<HavokRagdollMotor> Motors);

public sealed record HavokRagdollBoneMapping(int SourceBone, int TargetBone, HavokLocalPose RelativePose);

public sealed record HavokRagdollChainMapping(int SourceFirstBone, int SourceLastBone,
    int TargetFirstBone, int TargetLastBone, HavokLocalPose FirstRelativePose, HavokLocalPose LastRelativePose);

public sealed record HavokRagdollMapper(IReadOnlyList<HavokRagdollBoneMapping> SimpleMappings,
    IReadOnlyList<HavokRagdollChainMapping> ChainMappings, IReadOnlyList<int> UnmappedTargetBones);

public sealed record HavokRagdollRig(HavokLocalRig AnimationRig, IReadOnlyList<HavokRagdollBody> Bodies,
    IReadOnlyList<HavokRagdollJoint> Joints, HavokRagdollMapper AnimationToRagdoll, HavokRagdollMapper RagdollToAnimation);

public static partial class HavokRootMotionReader
{
    private const int RagdollLimit = 512;
    // Physics rest-frame separations use 50 Unreal units per Havok unit, while animation uses centimetres.
    private const float RagdollMetersPerUnit = 0.5f;

    /// <summary>Reads the ragdoll in the unique supported animation wrapper that shares the mesh outer.</summary>
    public static HavokRagdollRig? ReadRagdollRig(UnrealPackage package, int skeletalMeshRef)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.GetExport(skeletalMeshRef) is not { } mesh || package.GetClassName(mesh) != "SkeletalMesh")
            return null;

        HavokRagdollRig? rig = null;
        foreach (var export in package.Exports)
        {
            if (export.Outer != mesh.Outer || package.GetClassName(export) != "AnimationPackageWrapper")
                continue;
            if (ReadRagdollWrapper(package, export.Index) is not { } candidate)
                continue;
            if (rig is not null)
                return null;
            rig = candidate;
        }
        return rig;
    }

    private static readonly ConditionalWeakTable<UnrealPackage, ConcurrentDictionary<int, HavokRagdollRig?>>
        RagdollRigCache = new();

    /// <summary>Reads a Havok 4.1 ragdoll from a native animation wrapper export.</summary>
    public static HavokRagdollRig? ReadRagdollWrapper(UnrealPackage package, int animationWrapperRef)
    {
        ArgumentNullException.ThrowIfNull(package);
        return RagdollRigCache.GetOrCreateValue(package).GetOrAdd(animationWrapperRef, id =>
        {
            if (package.GetExport(id) is not { } wrapper ||
                package.GetClassName(wrapper) != "AnimationPackageWrapper")
                return null;
            try
            {
                return TryReadAnimationWrapper(package, wrapper, out var bytes) ? ReadRagdoll(bytes) : null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
        });
    }

    private static HavokRagdollRig? ReadRagdoll(ReadOnlyMemory<byte> memory)
    {
        var bytes = memory.Span;
        if (ReadIndex(bytes) is not { } index || !TryReadAnimationTable(bytes, index, out var entries, out int clipCount))
            return null;

        var instances = index.Classes.Where(item => item.Value == "hkRagdollInstance").Select(item => item.Key).ToArray();
        if (instances.Length != 1)
            return null;

        var instance = instances[0];
        if (!TryReadRagdollArray(bytes, index, instance.At(8), PointerSize, out var bodyEntries, out int bodyCount) ||
            !TryReadRagdollArray(bytes, index, instance.At(20), PointerSize, out var jointEntries, out int jointCount) ||
            bodyCount < 2 || jointCount != bodyCount - 1 ||
            !TryRagdollLink(index, instance.At(32), "hkSkeleton", out var ragdollSkeleton) ||
            ReadLocalBones(bytes, index, ragdollSkeleton) is not { } ragdollBones || ragdollBones.Length != bodyCount)
            return null;

        HavokRagdollMapper? animationToRagdoll = null;
        HavokRagdollMapper? ragdollToAnimation = null;
        HavokLocalBone[]? animationBones = null;
        float[] animationRawReference = [];
        Address? animationSkeleton = null;
        foreach (var (address, type) in index.Classes)
        {
            if (type != "hkSkeletonMapper" ||
                !TryRagdollLink(index, address.At(8), "hkSkeleton", out var source) ||
                !TryRagdollLink(index, address.At(12), "hkSkeleton", out var target) ||
                (source == ragdollSkeleton) == (target == ragdollSkeleton))
                continue;

            var other = source == ragdollSkeleton ? target : source;
            if (animationSkeleton.HasValue && animationSkeleton.Value != other)
                return null;
            animationSkeleton = other;
            if (animationBones is null)
                animationBones = ReadLocalBones(bytes, index, other, out animationRawReference);
            if (animationBones is null)
                return null;

            if (source == ragdollSkeleton)
            {
                if (ragdollToAnimation is not null)
                    return null;
                ragdollToAnimation = ReadRagdollMapper(bytes, index, address, ragdollBones, animationBones);
            }
            else
            {
                if (animationToRagdoll is not null)
                    return null;
                animationToRagdoll = ReadRagdollMapper(bytes, index, address, animationBones, ragdollBones);
            }
        }
        if (animationBones is null || animationToRagdoll is null || ragdollToAnimation is null)
            return null;

        var bodies = new HavokRagdollBody[bodyCount];
        var boneRestPoses = new HavokLocalPose[bodyCount];
        var bodySlots = new Dictionary<Address, int>(bodyCount);
        for (int i = 0; i < bodyCount; i++)
        {
            var bone = ragdollBones[i];
            var bonePose = bone.ReferencePose;
            if (bone.ParentIndex >= 0)
            {
                var parent = boneRestPoses[bone.ParentIndex];
                bonePose = new(parent.PositionMeters + Vector3.Transform(bonePose.PositionMeters * parent.Scale, parent.Rotation),
                    Quaternion.Normalize(parent.Rotation * bonePose.Rotation), parent.Scale * bonePose.Scale);
            }
            boneRestPoses[i] = bonePose;

            if (!TryRagdollLink(index, bodyEntries.At(i * PointerSize), "hkRigidBody", out var bodyAddress) ||
                !bodySlots.TryAdd(bodyAddress, i) ||
                ReadRagdollBody(bytes, index, bodyAddress, bone, bonePose) is not { } body)
                return null;
            bodies[i] = body;
        }

        var joints = new HavokRagdollJoint[jointCount];
        var linkedChildren = new HashSet<int>();
        for (int i = 0; i < jointCount; i++)
        {
            if (!TryRagdollLink(index, jointEntries.At(i * PointerSize), "hkConstraintInstance", out var jointAddress) ||
                ReadRagdollJoint(bytes, index, jointAddress, bodySlots) is not { } joint)
                return null;

            int child = bodies[joint.BodyA].ParentIndex == joint.BodyB ? joint.BodyA : joint.BodyB;
            int parent = child == joint.BodyA ? joint.BodyB : joint.BodyA;
            if (bodies[child].ParentIndex != parent || !linkedChildren.Add(child))
                return null;
            joints[i] = joint;
        }

        var animation = CreateLocalRig(memory, index, entries, clipCount, animationBones, animationRawReference);
        return new(animation, Array.AsReadOnly(bodies), Array.AsReadOnly(joints), animationToRagdoll, ragdollToAnimation);
    }

    private static bool TryRagdollLink(PackfileIndex index, Address field, string type, out Address linked) =>
        index.TryGetPointer(field, out linked) && index.Classes.GetValueOrDefault(linked) == type;

    private static bool TryReadRagdollArray(ReadOnlySpan<byte> bytes, PackfileIndex index, Address field,
        int stride, out Address elements, out int count)
    {
        elements = default;
        count = 0;
        if (!index.Contains(field, 3 * sizeof(int)))
            return false;
        count = ReadInt(Slice(bytes, index, field, 3 * sizeof(int)), sizeof(int));
        return count == 0 || count > 0 && count <= RagdollLimit &&
            index.TryGetPointer(field, out elements) && index.Contains(elements, stride * count);
    }

    private static HavokRagdollBody? ReadRagdollBody(ReadOnlySpan<byte> bytes, PackfileIndex index, Address body,
        HavokLocalBone bone, HavokLocalPose bonePose)
    {
        const int materialOffset = 92;
        const int motionStateOffset = 176;
        const int inverseMassOffset = 380;
        if (!TryRagdollLink(index, body.At(28), "hkCapsuleShape", out var capsule) ||
            !index.Contains(capsule, 48) || !index.Contains(body, inverseMassOffset + sizeof(float)) ||
            !TryReadRagdollFrame(bytes, index, body.At(motionStateOffset), out var rest))
            return null;
        var shape = Slice(bytes, index, capsule, 48);
        var fields = Slice(bytes, index, body, inverseMassOffset + sizeof(float));
        float radius = ReadFloat(shape, 12);
        float mass = 1f / ReadFloat(fields, inverseMassOffset);
        float friction = ReadFloat(fields, materialOffset + 4);
        float restitution = ReadFloat(fields, materialOffset + 8);
        float linearDamping = ReadFloat(fields, motionStateOffset + 172);
        float angularDamping = ReadFloat(fields, motionStateOffset + 176);
        var start = UnrealCoords.ToGodotDirection(ReadVector(shape, 16)) * RagdollMetersPerUnit;
        var end = UnrealCoords.ToGodotDirection(ReadVector(shape, 32)) * RagdollMetersPerUnit;
        if (!float.IsFinite(radius) || radius <= 0f || !IsFinite(start) || !IsFinite(end) ||
            radius != ReadFloat(shape, 28) || radius != ReadFloat(shape, 44) ||
            !float.IsFinite(mass) || mass <= 0f || !IsFinite(bonePose.PositionMeters) ||
            !float.IsFinite(friction) || friction is < 0f or > 1f ||
            !float.IsFinite(restitution) || restitution is < 0f or > 1f ||
            !float.IsFinite(linearDamping) || linearDamping < 0f ||
            !float.IsFinite(angularDamping) || angularDamping < 0f)
            return null;
        return new(bone.Name, bone.ParentIndex, rest, new(bonePose.PositionMeters, bonePose.Rotation),
            start, end, radius * RagdollMetersPerUnit, mass, friction, restitution, linearDamping, angularDamping);
    }

    private static HavokRagdollJoint? ReadRagdollJoint(ReadOnlySpan<byte> bytes, PackfileIndex index, Address joint,
        Dictionary<Address, int> bodySlots)
    {
        if (!TryRagdollLink(index, joint.At(12), "hkRagdollConstraintData", out var data) ||
            !TryRagdollLink(index, joint.At(20), "hkRigidBody", out var bodyA) ||
            !TryRagdollLink(index, joint.At(24), "hkRigidBody", out var bodyB) ||
            !bodySlots.TryGetValue(bodyA, out int a) || !bodySlots.TryGetValue(bodyB, out int b) || a == b ||
            !TryReadRagdollFrame(bytes, index, data.At(32), out var frameA) ||
            !TryReadRagdollFrame(bytes, index, data.At(96), out var frameB))
            return null;
        return new(a, b, frameA, frameB, ReadRagdollLimits(bytes, index, data), ReadRagdollMotors(bytes, index, data));
    }

    private static HavokRagdollJointLimits? ReadRagdollLimits(ReadOnlySpan<byte> bytes, PackfileIndex index, Address data)
    {
        const int angularAtoms = 252;
        const int atomSize = 20;
        if (!index.Contains(data.At(angularAtoms), 3 * atomSize))
            return null;
        var atoms = Slice(bytes, index, data.At(angularAtoms), 3 * atomSize);
        var twist = atoms[..atomSize];
        var cone = atoms.Slice(atomSize, atomSize);
        var plane = atoms.Slice(2 * atomSize, atomSize);
        // Native axes are read before conjugating the joint frames into Godot space.
        if (BinaryPrimitives.ReadUInt16LittleEndian(twist) != 15 || twist[2] != 1 || twist[3] != 0 || twist[4] != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(cone) != 16 || cone[2] != 1 || cone[3] != 0 || cone[4] != 0 || cone[5] != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(plane) != 16 || plane[2] != 1 || plane[3] != 0 || plane[4] != 1 || plane[5] != 1)
            return null;

        float twistMin = ReadFloat(twist, 8), twistMax = ReadFloat(twist, 12);
        float coneMin = ReadFloat(cone, 8), coneMax = ReadFloat(cone, 12);
        float planeMin = ReadFloat(plane, 8), planeMax = ReadFloat(plane, 12);
        if (!IsRagdollAngleRange(twistMin, twistMax) || !IsRagdollAngleRange(planeMin, planeMax) ||
            coneMin != -100f || !float.IsFinite(coneMax) || coneMax is < 0f or > MathF.PI)
            return null;
        return new(coneMax, planeMin, planeMax, twistMin, twistMax);
    }

    private static bool IsRagdollAngleRange(float minimum, float maximum) =>
        float.IsFinite(minimum) && float.IsFinite(maximum) && minimum >= -MathF.PI &&
        maximum <= MathF.PI && minimum <= maximum;

    private static IReadOnlyList<HavokRagdollMotor> ReadRagdollMotors(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address data)
    {
        if (!index.Contains(data.At(160), 3))
            return [];
        var atom = Slice(bytes, index, data.At(160), 3);
        if (BinaryPrimitives.ReadUInt16LittleEndian(atom) != 19 || atom[2] != 1)
            return [];

        var motors = new HavokRagdollMotor[3];
        for (int axis = 0; axis < motors.Length; axis++)
        {
            if (!TryRagdollLink(index, data.At(224 + axis * PointerSize), "hkPositionConstraintMotor", out var motor) ||
                !index.Contains(motor, 36))
                return [];
            var fields = Slice(bytes, index, motor, 36);
            float minForce = ReadFloat(fields, 12), maxForce = ReadFloat(fields, 16);
            float tau = ReadFloat(fields, 20), damping = ReadFloat(fields, 24);
            float velocityRecovery = ReadFloat(fields, 28), constantRecovery = ReadFloat(fields, 32);
            if (!float.IsFinite(minForce) || !float.IsFinite(maxForce) || minForce > maxForce ||
                !float.IsFinite(tau) || tau < 0f || !float.IsFinite(damping) || damping < 0f ||
                !float.IsFinite(velocityRecovery) || velocityRecovery < 0f ||
                !float.IsFinite(constantRecovery) || constantRecovery < 0f)
                return [];
            motors[axis] = new(minForce, maxForce, tau, damping, velocityRecovery, constantRecovery);
        }
        return Array.AsReadOnly(motors);
    }

    private static bool TryReadRagdollFrame(ReadOnlySpan<byte> bytes, PackfileIndex index, Address address,
        out HavokRagdollFrame frame)
    {
        frame = default;
        if (!index.Contains(address, 4 * VectorSize))
            return false;
        var matrix = Slice(bytes, index, address, 4 * VectorSize);
        var x = UnrealCoords.ToGodotDirection(ReadVector(matrix, 0));
        var y = UnrealCoords.ToGodotDirection(ReadVector(matrix, 2 * VectorSize));
        var z = UnrealCoords.ToGodotDirection(ReadVector(matrix, VectorSize));
        var position = UnrealCoords.ToGodotDirection(ReadVector(matrix, 3 * VectorSize)) * RagdollMetersPerUnit;
        const float basisTolerance = 0.02f;
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z) || !IsFinite(position) ||
            MathF.Abs(x.LengthSquared() - 1f) > basisTolerance ||
            MathF.Abs(y.LengthSquared() - 1f) > basisTolerance ||
            MathF.Abs(z.LengthSquared() - 1f) > basisTolerance ||
            MathF.Abs(Vector3.Dot(x, Vector3.Cross(y, z)) - 1f) > basisTolerance)
            return false;

        var basis = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);
        frame = new(position, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis)));
        return true;
    }

    private static HavokRagdollMapper? ReadRagdollMapper(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address mapper, HavokLocalBone[] sourceBones, HavokLocalBone[] targetBones)
    {
        const int mappingSize = VectorSize + ReferenceTransformSize;
        const int chainSize = VectorSize + 2 * ReferenceTransformSize;
        if (!TryReadRagdollArray(bytes, index, mapper.At(16), mappingSize, out var simple, out int simpleCount) ||
            !TryReadRagdollArray(bytes, index, mapper.At(28), chainSize, out var chains, out int chainCount) ||
            !TryReadRagdollArray(bytes, index, mapper.At(40), sizeof(short), out var unmapped, out int unmappedCount))
            return null;

        var simpleMappings = new HavokRagdollBoneMapping[simpleCount];
        for (int i = 0; i < simpleMappings.Length; i++)
        {
            var entry = Slice(bytes, index, simple.At(i * mappingSize), mappingSize);
            int source = BinaryPrimitives.ReadInt16LittleEndian(entry);
            int target = BinaryPrimitives.ReadInt16LittleEndian(entry[sizeof(short)..]);
            if ((uint)source >= (uint)sourceBones.Length || (uint)target >= (uint)targetBones.Length ||
                !TryReadRagdollMappingPose(entry[VectorSize..], out var relative))
                return null;
            simpleMappings[i] = new(source, target, relative);
        }

        var chainMappings = new HavokRagdollChainMapping[chainCount];
        for (int i = 0; i < chainMappings.Length; i++)
        {
            var entry = Slice(bytes, index, chains.At(i * chainSize), chainSize);
            int firstSource = BinaryPrimitives.ReadInt16LittleEndian(entry);
            int lastSource = BinaryPrimitives.ReadInt16LittleEndian(entry[2..]);
            int firstTarget = BinaryPrimitives.ReadInt16LittleEndian(entry[4..]);
            int lastTarget = BinaryPrimitives.ReadInt16LittleEndian(entry[6..]);
            if (!IncludesRagdollChain(sourceBones, firstSource, lastSource) ||
                !IncludesRagdollChain(targetBones, firstTarget, lastTarget) ||
                !TryReadRagdollMappingPose(entry[VectorSize..], out var first) ||
                !TryReadRagdollMappingPose(entry[(VectorSize + ReferenceTransformSize)..], out var last))
                return null;
            chainMappings[i] = new(firstSource, lastSource, firstTarget, lastTarget, first, last);
        }

        var unmappedTargetBones = new int[unmappedCount];
        for (int i = 0; i < unmappedTargetBones.Length; i++)
        {
            int target = BinaryPrimitives.ReadInt16LittleEndian(Slice(bytes, index, unmapped.At(i * sizeof(short)), sizeof(short)));
            if ((uint)target >= (uint)targetBones.Length)
                return null;
            unmappedTargetBones[i] = target;
        }

        return new(Array.AsReadOnly(simpleMappings), Array.AsReadOnly(chainMappings), Array.AsReadOnly(unmappedTargetBones));
    }

    private static bool IncludesRagdollChain(HavokLocalBone[] bones, int first, int last)
    {
        if ((uint)first >= (uint)bones.Length || (uint)last >= (uint)bones.Length)
            return false;
        for (int i = last; i >= first; i = bones[i].ParentIndex)
            if (i == first)
                return true;
        return false;
    }

    private static bool TryReadRagdollMappingPose(ReadOnlySpan<byte> pose, out HavokLocalPose result) =>
        TryConvertLocalPose(ReadVector(pose, 0), new Quaternion(
            ReadFloat(pose, VectorSize), ReadFloat(pose, VectorSize + 4),
            ReadFloat(pose, VectorSize + 8), ReadFloat(pose, VectorSize + 12)),
            ReadVector(pose, 2 * VectorSize), out result);
}
