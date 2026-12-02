using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace DeepSea.Packages;

public sealed partial class RootMotionLibrary
{
    private readonly Dictionary<string, PoseClips?> _poseClipsByRig = new(StringComparer.OrdinalIgnoreCase);

    internal sealed class PoseClips
    {
        private readonly Dictionary<string, HavokSkeleton?> _clips = new(StringComparer.OrdinalIgnoreCase);
        private string? _initialClip;

        public void Add(int entry, string name, HavokSkeleton? pose)
        {
            if (entry == 0) _initialClip = name;
            if (!_clips.TryAdd(name, pose)) _clips[name] = null;
        }

        public HavokSkeleton? Select(string? firstScriptedClip)
        {
            if (!string.IsNullOrWhiteSpace(firstScriptedClip) && _clips.TryGetValue(firstScriptedClip.Trim(), out var pose))
                return pose;
            return _initialClip is null ? null : _clips.GetValueOrDefault(_initialClip);
        }
    }

    internal PoseClips RegisterPoseClips(string packageKey, string wrapperName)
    {
        var clips = new PoseClips();
        Register(packageKey);
        Register(wrapperName);
        if (wrapperName.StartsWith("UAPW_", StringComparison.OrdinalIgnoreCase)) Register(wrapperName[5..]);
        return clips;

        void Register(string key)
        {
            if (key.Length > 0 && !_poseClipsByRig.TryAdd(key, clips) && _poseClipsByRig[key] != clips)
                _poseClipsByRig[key] = null; // More than one wrapper claims this key.
        }
    }

    /// <summary>Looks up the authored first step on this rig, or its first package animation if the step is foreign.</summary>
    public bool TryGetInitialConstantPose(
        string? meshHint, string? firstScriptedClip, [NotNullWhen(true)] out HavokSkeleton? pose)
    {
        pose = null;
        if (string.IsNullOrWhiteSpace(meshHint)) return false;
        string key = meshHint.Trim();
        if (!_poseClipsByRig.TryGetValue(key, out var clips))
        {
            int dot = key.LastIndexOf('.');
            if (dot <= 0 || !_poseClipsByRig.TryGetValue(key[..dot], out clips)) return false;
        }
        pose = clips?.Select(firstScriptedClip);
        return pose is not null;
    }
}

public static partial class HavokRootMotionReader
{
    private static HavokSkeleton? ReadConstantPose(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, HavokSkeleton skeleton)
    {
        const int fieldsSize = 92;
        const int bindingSize = 16;
        if (!index.Contains(animation, fieldsSize) || !index.Contains(binding, bindingSize)) return null;
        var fields = Slice(bytes, index, animation, fieldsSize);
        var bindingFields = Slice(bytes, index, binding, bindingSize);
        int count = ReadInt(fields, 16);
        if (bindingFields[12] != 0 || // hkAnimationBinding.BlendHint.NORMAL (absolute transforms)
            count != skeleton.Bones.Count || count != ReadInt(bindingFields, 8) ||
            ReadInt(fields, 44) != 0 || ReadInt(fields, 80) != 0)
            return null; // Only fully bound poses with no dynamic wavelet components.

        int maskStart = ReadInt(fields, 60), cursor = ReadInt(fields, 64), staticEnd = ReadInt(fields, 68);
        int size = ReadInt(fields, 88);
        int maskBytes = count * sizeof(ushort);
        if (maskStart < 0 || cursor < 0 || staticEnd < cursor || size < staticEnd || maskStart > size - maskBytes ||
            (cursor < staticEnd && maskStart < staticEnd && cursor < maskStart + maskBytes) ||
            !index.TryGetPointer(animation.At(84), out var buffer) || !index.Contains(buffer, size) ||
            !index.TryGetPointer(binding.At(4), out var map) || !index.Contains(map, count * sizeof(short)))
            return null;
        var data = Slice(bytes, index, buffer, size);
        var indices = Slice(bytes, index, map, count * sizeof(short));

        var positions = new Vector3[count];
        var rotations = new Quaternion[count];
        for (int track = 0; track < count; track++)
        {
            int bone = BinaryPrimitives.ReadInt16LittleEndian(indices[(track * sizeof(short))..]);
            if ((uint)bone >= (uint)count || rotations[bone] != default) return null;
            ushort mask = BinaryPrimitives.ReadUInt16LittleEndian(data[(maskStart + track * sizeof(ushort))..]);
            if (mask == 0x2a) // Identity translation, rotation and scale.
            {
                rotations[bone] = Quaternion.Identity;
                continue;
            }
            if (mask != 0x25 || staticEnd - cursor < 7 * sizeof(float)) return null;
            // Constant translation and quaternion, identity scale.
            var translation = ReadVector(data, cursor);
            var rotation = new Quaternion(ReadFloat(data, cursor + 12), ReadFloat(data, cursor + 16),
                ReadFloat(data, cursor + 20), ReadFloat(data, cursor + 24));
            float length = rotation.Length();
            if (!IsFinite(translation) || !float.IsFinite(length) || MathF.Abs(length - 1f) > 0.001f) return null;
            positions[bone] = UnrealCoords.ToGodotPoint(translation);
            rotations[bone] = Quaternion.Normalize(new Quaternion(-rotation.X, -rotation.Z, -rotation.Y, rotation.W));
            cursor += 7 * sizeof(float);
        }
        if (cursor != staticEnd) return null;

        var bones = new SkeletonBonePose[count];
        var visiting = new bool[count];
        for (int i = 0; i < count; i++)
            if (!Compose(i)) return null;
        return skeleton with { Bones = Array.AsReadOnly(bones) };

        bool Compose(int i)
        {
            if (bones[i] is not null) return true;
            if (visiting[i]) return false;
            visiting[i] = true;
            var bone = skeleton.Bones[i];
            int parent = bone.ParentIndex;
            if (parent != -1)
            {
                if ((uint)parent >= (uint)count || !Compose(parent)) return false;
                var p = bones[parent];
                positions[i] = p.ModelPositionMeters + Vector3.Transform(positions[i], p.ModelRotation);
                rotations[i] = Quaternion.Normalize(p.ModelRotation * rotations[i]);
            }
            if (!IsFinite(positions[i])) return false;
            bones[i] = bone with { ModelPositionMeters = positions[i], ModelRotation = rotations[i] };
            return true;
        }
    }
}
