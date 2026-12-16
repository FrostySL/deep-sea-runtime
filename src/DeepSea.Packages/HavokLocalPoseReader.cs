using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeepSea.Packages;

/// <summary>Absolute parent-local transform in the same metres and axes as the skeletal mesh.</summary>
public readonly record struct HavokLocalPose(Vector3 PositionMeters, Quaternion Rotation, Vector3 Scale);

public sealed record HavokLocalBone(string Name, int ParentIndex, HavokLocalPose ReferencePose);

/// <summary>Metadata for an animation clip exposed by a native Havok animation package wrapper.</summary>
public sealed record HavokClipInfo(string Name, string Group, float DurationSeconds, bool IsAdditive);

/// <summary>A mesh rig and its lazily read, shared animation clips.</summary>
public sealed class HavokLocalRig
{
    private readonly Func<string, HavokLocalClip?> _readClip;
    private readonly ConcurrentDictionary<string, HavokLocalClip?> _clipCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _clipNames;

    internal HavokLocalRig(HavokLocalBone[] bones, IReadOnlyList<HavokClipInfo> clips, Func<string, HavokLocalClip?> readClip)
    {
        Bones = Array.AsReadOnly(bones);
        Clips = clips;
        _readClip = readClip;
        _clipNames = new HashSet<string>(clips.Select(clip => clip.Name), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<HavokLocalBone> Bones { get; }
    public IReadOnlyList<HavokClipInfo> Clips { get; }

    public int FindBone(string name)
    {
        for (int i = 0; i < Bones.Count; i++)
            if (Bones[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public bool HasClip(string name) => !string.IsNullOrWhiteSpace(name) && _clipNames.Contains(name);

    public bool TryReadClip(string name, [NotNullWhen(true)] out HavokLocalClip? clip)
    {
        clip = null;
        if (string.IsNullOrWhiteSpace(name)) return false;
        clip = _clipCache.GetOrAdd(name, _readClip);
        return clip is not null;
    }
}

/// <summary>Uniformly spaced parent-local poses, including both endpoints.</summary>
public sealed class HavokLocalClip
{
    private readonly HavokLocalPose[] _samples;

    internal HavokLocalClip(float durationSeconds, int boneCount, HavokLocalPose[] samples, bool isAdditive = false)
    {
        DurationSeconds = durationSeconds;
        BoneCount = boneCount;
        _samples = samples;
        IsAdditive = isAdditive;
    }

    public float DurationSeconds { get; }
    public int BoneCount { get; }
    public int FrameCount => _samples.Length / BoneCount;
    public bool IsAdditive { get; }

    /// <summary>Writes one pose per bone in rig order. The sample time is clamped to the clip.</summary>
    public void Sample(float seconds, Span<HavokLocalPose> destination)
    {
        if (destination.Length < BoneCount)
            throw new ArgumentException("A pose slot is required for every bone.", nameof(destination));
        if (FrameCount <= 1 || DurationSeconds <= 0f)
        {
            _samples.AsSpan(0, BoneCount).CopyTo(destination);
            return;
        }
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

    /// <summary>Applies this additive clip onto a base pose buffer (which may alias destination).</summary>
    public void SampleAdditive(float seconds, ReadOnlySpan<HavokLocalPose> basePose, Span<HavokLocalPose> destination)
    {
        if (basePose.Length < BoneCount)
            throw new ArgumentException("A base pose slot is required for every bone.", nameof(basePose));
        if (destination.Length < BoneCount)
            throw new ArgumentException("A pose slot is required for every bone.", nameof(destination));
        var delta = new HavokLocalPose[BoneCount];
        Sample(seconds, delta);
        for (int i = 0; i < BoneCount; i++)
        {
            var b = basePose[i];
            var d = delta[i];
            destination[i] = new(
                b.PositionMeters + d.PositionMeters,
                Quaternion.Normalize(b.Rotation * d.Rotation),
                b.Scale * d.Scale);
        }
    }
}

public static partial class HavokRootMotionReader
{
    private static readonly ConditionalWeakTable<UnrealPackage, ConcurrentDictionary<(int WrapperIndex, bool ResolveRagdollPair), HavokLocalRig?>>
        LocalRigCache = new();

    /// <summary>Reads the reference rig from the animation wrapper that shares the mesh's package outer.</summary>
    public static HavokLocalRig? ReadLocalRig(UnrealPackage package, int meshRef, bool resolveRagdollPair = false)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.GetExport(meshRef) is not { } mesh || package.GetClassName(mesh) != "SkeletalMesh") return null;
        var packageCache = LocalRigCache.GetOrCreateValue(package);
        HavokLocalRig? rig = null;
        foreach (var export in package.Exports)
        {
            if (export.Outer != mesh.Outer || package.GetClassName(export) != "AnimationPackageWrapper") continue;
            var candidate = packageCache.GetOrAdd((export.Index, resolveRagdollPair), _ =>
            {
                try
                {
                    return TryReadAnimationWrapper(package, export, out var bytes)
                        ? ReadLocalRig(bytes, resolveRagdollPair)
                        : null;
                }
                catch (InvalidDataException)
                {
                    return null;
                }
            });
            if (candidate is null) continue;
            if (rig is not null) return null;
            rig = candidate;
        }
        return rig;
    }

    /// <summary>Reads a rig from a standalone Havok packfile and keeps its bytes for named clip reads.</summary>
    public static HavokLocalRig? ReadLocalRigFromHkxBytes(ReadOnlySpan<byte> bytes) => ReadLocalRig(bytes.ToArray());

    private static HavokLocalRig? ReadLocalRig(ReadOnlyMemory<byte> memory, bool resolveRagdollPair = false)
    {
        var bytes = memory.Span;
        if (ReadIndex(bytes) is not { } index) return null;
        if (index.IsHavok2012)
            return ReadLocalRig2012(memory, index);
        if (!TryReadAnimationTable(bytes, index, out var entries, out int count)) return null;
        if (SelectLocalSkeleton(index, resolveRagdollPair) is not { } skeleton ||
            ReadLocalBones(bytes, index, skeleton, out var rawReference) is not { } bones) return null;
        return CreateLocalRig(memory, index, entries, count, bones, rawReference);
    }

    private static HavokLocalRig CreateLocalRig(ReadOnlyMemory<byte> memory, PackfileIndex index, Address entries,
        int count, HavokLocalBone[] bones, float[] rawReference)
    {
        var bytes = memory.Span;
        var clipInfos = new List<HavokClipInfo>(count);
        var entryByName = new Dictionary<string, Address?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            var entry = entries.At(i * AnimationEntrySize);
            if (!index.TryGetPointer(entry, out var nameAddress) || !TryReadString(bytes, index, nameAddress, out var clipName))
                continue;
            string group = index.TryGetPointer(entry.At(4), out var groupAddress) &&
                TryReadString(bytes, index, groupAddress, out var groupName) ? groupName : "";
            float duration = 0f;
            bool isAdditive = false;
            if (index.TryGetPointer(entry.At(8), out var binding) &&
                index.Classes.GetValueOrDefault(binding) == "hkAnimationBinding" &&
                index.Contains(binding, 16) &&
                index.TryGetPointer(binding, out var animation))
            {
                isAdditive = Slice(bytes, index, binding, 16)[12] == 1;
                string? kind = index.Classes.GetValueOrDefault(animation);
                if (kind is "hkInterleavedSkeletalAnimation" or "hkWaveletSkeletalAnimation" &&
                    index.Contains(animation, 24))
                {
                    float d = ReadFloat(Slice(bytes, index, animation, 24), 12);
                    if (float.IsFinite(d) && d >= 0f) duration = d;
                }
            }
            if (!entryByName.TryAdd(clipName, entry))
                entryByName[clipName] = null; // Ambiguous duplicate name.
            else
                clipInfos.Add(new(clipName, group, duration, isAdditive));
        }

        return new(bones, clipInfos.AsReadOnly(), name =>
            entryByName.TryGetValue(name, out var found) && found is { } entry
                ? ReadLocalClipAtEntry(memory.Span, index, entry, bones, rawReference)
                : null);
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

    private static HavokLocalBone[]? ReadLocalBones(ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeleton) =>
        ReadLocalBones(bytes, index, skeleton, out _);

    private static HavokLocalBone[]? ReadLocalBones(ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeleton,
        out float[] rawReference)
    {
        rawReference = [];
        if (!TryReadSkeletonTables(bytes, index, skeleton, out var parents, out var names, out var reference, out int count))
            return null;
        var bones = new HavokLocalBone[count];
        var raw = new float[count * PoseComponents];
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            int parent = BinaryPrimitives.ReadInt16LittleEndian(parents[(i * 2)..]);
            if (parent < -1 || parent >= i || !TryReadBoneName(bytes, index, names.At(i * PointerSize), out var name) ||
                !uniqueNames.Add(name)) return null;
            int offset = i * ReferenceTransformSize;
            var t = ReadVector(reference, offset);
            var q = new Quaternion(ReadFloat(reference, offset + 16), ReadFloat(reference, offset + 20),
                ReadFloat(reference, offset + 24), ReadFloat(reference, offset + 28));
            var s = ReadVector(reference, offset + 32);
            if (!TryConvertLocalPose(t, q, s, out var pose, allowZeroScale: false)) return null;
            bones[i] = new(name, parent, pose);
            int slot = i * PoseComponents;
            raw[slot] = t.X; raw[slot + 1] = t.Y; raw[slot + 2] = t.Z;
            raw[slot + 3] = q.X; raw[slot + 4] = q.Y; raw[slot + 5] = q.Z; raw[slot + 6] = q.W;
            raw[slot + 7] = s.X; raw[slot + 8] = s.Y; raw[slot + 9] = s.Z;
        }
        rawReference = raw;
        return bones;
    }

    private static HavokLocalClip? ReadLocalClipAtEntry(ReadOnlySpan<byte> bytes, PackfileIndex index, Address found,
        HavokLocalBone[] bones, ReadOnlySpan<float> rawReference)
    {
        if (!index.TryGetPointer(found.At(8), out var binding) ||
            index.Classes.GetValueOrDefault(binding) != "hkAnimationBinding" || !index.TryGetPointer(binding, out var animation))
            return null;

        int boneCount = bones.Length;
        string? kind = index.Classes.GetValueOrDefault(animation);
        if (kind == "hkInterleavedSkeletalAnimation")
            return ReadBoundInterleaved(bytes, index, binding, animation, bones);
        if (kind != "hkWaveletSkeletalAnimation") return null;

        HavokLocalClip? clip = null;
        bool additiveFlag = false;
        bool decoded = ReadBoundWavelet(bytes, index, binding, animation, boneCount, null, rawReference,
            allowAdditive: true, out additiveFlag, (duration, frameCount) =>
        {
            // Bound the expansion of a single requested clip independently of quantized payload size.
            if ((long)frameCount * boneCount > 1_000_000) return null;
            var samples = new HavokLocalPose[frameCount * boneCount];
            clip = new(duration, boneCount, samples, additiveFlag);
            return (frame, values) =>
            {
                for (int i = 0; i < boneCount; i++)
                {
                    var value = values.Slice(i * PoseComponents, PoseComponents);
                    if (!TryConvertLocalPose(new(value[0], value[1], value[2]), new(value[3], value[4], value[5], value[6]),
                            new(value[7], value[8], value[9]), out samples[frame * boneCount + i],
                            allowZeroScale: true)) return false;
                }
                return true;
            };
        });
        return decoded ? clip : null;
    }

    private static bool TryConvertLocalPose(Vector3 translation, Quaternion rotation, Vector3 scale,
        out HavokLocalPose pose, bool allowZeroScale = false)
    {
        pose = default;
        float length = rotation.LengthSquared();
        if (!IsFinite(translation) || !float.IsFinite(length) || length < 1e-8f || !IsFinite(scale) ||
            (!allowZeroScale && (scale.X == 0 || scale.Y == 0 || scale.Z == 0))) return false;
        pose = new(UnrealCoords.ToGodotPoint(translation),
            Quaternion.Normalize(new(-rotation.X, -rotation.Z, -rotation.Y, rotation.W)), UnrealCoords.ToGodotDirection(scale));
        return true;
    }
}
