using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace DeepSea.Packages;

/// <summary>Absolute parent-local transform in the same metres and axes as the skeletal mesh.</summary>
public readonly record struct HavokLocalPose(Vector3 PositionMeters, Quaternion Rotation, Vector3 Scale);

public sealed record HavokLocalBone(string Name, int ParentIndex, HavokLocalPose ReferencePose);

/// <summary>A mesh rig and its lazily read animation clips.</summary>
public sealed class HavokLocalRig
{
    private readonly Func<string, HavokLocalClip?> _readClip;

    internal HavokLocalRig(HavokLocalBone[] bones, Func<string, HavokLocalClip?> readClip)
    {
        Bones = Array.AsReadOnly(bones);
        _readClip = readClip;
    }

    public IReadOnlyList<HavokLocalBone> Bones { get; }

    public int FindBone(string name)
    {
        for (int i = 0; i < Bones.Count; i++)
            if (Bones[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public bool TryReadClip(string name, [NotNullWhen(true)] out HavokLocalClip? clip)
    {
        clip = _readClip(name);
        return clip is not null;
    }
}

/// <summary>Uniformly spaced parent-local poses, including both endpoints.</summary>
public sealed class HavokLocalClip
{
    private readonly HavokLocalPose[] _samples;

    internal HavokLocalClip(float durationSeconds, int boneCount, HavokLocalPose[] samples)
    {
        DurationSeconds = durationSeconds;
        BoneCount = boneCount;
        _samples = samples;
    }

    public float DurationSeconds { get; }
    public int BoneCount { get; }
    public int FrameCount => _samples.Length / BoneCount;

    /// <summary>Writes one pose per bone in rig order. The sample time is clamped to the clip.</summary>
    public void Sample(float seconds, Span<HavokLocalPose> destination)
    {
        if (destination.Length < BoneCount)
            throw new ArgumentException("A pose slot is required for every bone.", nameof(destination));
        float frame = (float.IsNaN(seconds) ? 0f : Math.Clamp(seconds / DurationSeconds, 0f, 1f)) * (FrameCount - 1);
        int first = (int)frame, next = Math.Min(first + 1, FrameCount - 1);
        float amount = frame - first;
        if (amount == 0)
        {
            _samples.AsSpan(first * BoneCount, BoneCount).CopyTo(destination);
            return;
        }
        for (int i = 0; i < BoneCount; i++)
        {
            var a = _samples[first * BoneCount + i];
            var b = _samples[next * BoneCount + i];
            destination[i] = new(Vector3.Lerp(a.PositionMeters, b.PositionMeters, amount),
                Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, amount)),
                Vector3.Lerp(a.Scale, b.Scale, amount));
        }
    }
}

public static partial class HavokRootMotionReader
{
    /// <summary>Reads the reference rig from the animation wrapper that shares the mesh's package outer.</summary>
    public static HavokLocalRig? ReadLocalRig(UnrealPackage package, int meshRef, bool resolveRagdollPair = false)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.GetExport(meshRef) is not { } mesh || package.GetClassName(mesh) != "SkeletalMesh") return null;
        HavokLocalRig? rig = null;
        foreach (var export in package.Exports)
        {
            if (export.Outer != mesh.Outer || package.GetClassName(export) != "AnimationPackageWrapper") continue;
            try
            {
                if (!TryReadAnimationWrapper(package, export, out var bytes) ||
                    ReadLocalRig(bytes, resolveRagdollPair) is not { } candidate)
                    continue;
                if (rig is not null) return null;
                rig = candidate;
            }
            catch (InvalidDataException)
            {
                continue;
            }
        }
        return rig;
    }

    /// <summary>Reads a rig from a standalone Havok packfile and keeps its bytes for named clip reads.</summary>
    public static HavokLocalRig? ReadLocalRigFromHkxBytes(ReadOnlySpan<byte> bytes) => ReadLocalRig(bytes.ToArray());

    private static HavokLocalRig? ReadLocalRig(ReadOnlyMemory<byte> memory, bool resolveRagdollPair = false)
    {
        var bytes = memory.Span;
        if (ReadIndex(bytes) is not { } index || !TryReadAnimationTable(bytes, index, out var entries, out int count)) return null;
        if (SelectLocalSkeleton(index, resolveRagdollPair) is not { } rig ||
            ReadLocalBones(bytes, index, rig) is not { } bones) return null;
        return new(bones, name => ReadNamedLocalClip(memory.Span, index, entries, count, bones.Length, name));
    }

    private static Address? SelectLocalSkeleton(PackfileIndex index, bool resolveRagdollPair)
    {
        var skeletons = index.Classes.Where(entry => entry.Value == "hkSkeleton")
            .Select(entry => entry.Key).Take(3).ToArray();
        if (skeletons.Length == 1) return skeletons[0];
        if (!resolveRagdollPair || skeletons.Length != 2) return null;

        var instances = index.Classes.Where(entry => entry.Value == "hkRagdollInstance")
            .Select(entry => entry.Key).Take(2).ToArray();
        if (instances.Length != 1 || !TryRagdollLink(index, instances[0].At(32), "hkSkeleton", out var physics))
            return null;

        var animation = skeletons.First(skeleton => skeleton != physics);
        bool IsMapped(Address from, Address to) => index.Classes.Any(entry => entry.Value == "hkSkeletonMapper" &&
            index.TryGetPointer(entry.Key.At(8), out var source) && source == from &&
            index.TryGetPointer(entry.Key.At(12), out var target) && target == to);
        return IsMapped(animation, physics) && IsMapped(physics, animation) ? animation : null;
    }

    private static HavokLocalBone[]? ReadLocalBones(ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeleton)
    {
        if (!TryReadSkeletonTables(bytes, index, skeleton, out var parents, out var names, out var reference, out int count))
            return null;
        var bones = new HavokLocalBone[count];
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            int parent = BinaryPrimitives.ReadInt16LittleEndian(parents[(i * 2)..]);
            if (parent < -1 || parent >= i || !TryReadBoneName(bytes, index, names.At(i * PointerSize), out var name) ||
                !uniqueNames.Add(name)) return null;
            int offset = i * ReferenceTransformSize;
            if (!TryConvertLocalPose(ReadVector(reference, offset),
                    new(ReadFloat(reference, offset + 16), ReadFloat(reference, offset + 20),
                        ReadFloat(reference, offset + 24), ReadFloat(reference, offset + 28)),
                    ReadVector(reference, offset + 32), out var pose)) return null;
            bones[i] = new(name, parent, pose);
        }
        return bones;
    }

    private static HavokLocalClip? ReadNamedLocalClip(ReadOnlySpan<byte> bytes, PackfileIndex index, Address entries,
        int count, int boneCount, string name)
    {
        Address? match = null;
        for (int i = 0; i < count; i++)
        {
            var entry = entries.At(i * AnimationEntrySize);
            if (!index.TryGetPointer(entry, out var nameAddress) || !TryReadString(bytes, index, nameAddress, out var clipName) ||
                !clipName.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (match.HasValue) return null;
            match = entry;
        }
        if (match is not { } found || !index.TryGetPointer(found.At(8), out var binding) ||
            index.Classes.GetValueOrDefault(binding) != "hkAnimationBinding" || !index.TryGetPointer(binding, out var animation))
            return null;

        string? kind = index.Classes.GetValueOrDefault(animation);
        if (kind == "hkInterleavedSkeletalAnimation")
            return ReadBoundInterleaved(bytes, index, binding, animation, boneCount);
        if (kind != "hkWaveletSkeletalAnimation") return null;

        HavokLocalClip? clip = null;
        bool decoded = ReadBoundWavelet(bytes, index, binding, animation, boneCount, null, (duration, count) =>
        {
            // Bound the expansion of a single requested clip independently of quantized payload size.
            if ((long)count * boneCount > 1_000_000) return null;
            var samples = new HavokLocalPose[count * boneCount];
            clip = new(duration, boneCount, samples);
            return (frame, values) =>
            {
                for (int i = 0; i < boneCount; i++)
                {
                    var value = values.Slice(i * PoseComponents, PoseComponents);
                    if (!TryConvertLocalPose(new(value[0], value[1], value[2]), new(value[3], value[4], value[5], value[6]),
                            Vector3.One, out samples[frame * boneCount + i])) return false;
                }
                return true;
            };
        });
        return decoded ? clip : null;
    }

    private static bool TryConvertLocalPose(Vector3 translation, Quaternion rotation, Vector3 scale, out HavokLocalPose pose)
    {
        pose = default;
        float length = rotation.LengthSquared();
        if (!IsFinite(translation) || !float.IsFinite(length) || length < 1e-8f || !IsFinite(scale) ||
            scale.X == 0 || scale.Y == 0 || scale.Z == 0) return false;
        pose = new(UnrealCoords.ToGodotPoint(translation),
            Quaternion.Normalize(new(-rotation.X, -rotation.Z, -rotation.Y, rotation.W)), UnrealCoords.ToGodotDirection(scale));
        return true;
    }
}
