using System.Buffers.Binary;

namespace DeepSea.Packages;

public static partial class HavokRootMotionReader
{
    private static HavokLocalClip? ReadBoundInterleaved(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, int boneCount)
    {
        const int bindingSize = 16;
        const int headerSize = 40;
        const int sampleLimit = 1_000_000;
        if (boneCount <= 0 || !index.Contains(binding, bindingSize) || !index.Contains(animation, headerSize) ||
            !index.TryGetPointer(binding.At(4), out var map) || !index.Contains(map, boneCount * sizeof(short)) ||
            !index.TryGetPointer(animation.At(32), out var transforms))
            return null;

        var bind = Slice(bytes, index, binding, bindingSize);
        var header = Slice(bytes, index, animation, headerSize);
        int samples = ReadInt(header, 36);
        float duration = ReadFloat(header, 12);
        if (bind[12] != 0 || ReadInt(bind, 8) != boneCount || ReadInt(header, 16) != boneCount ||
            ReadInt(header, 20) != 0 || samples <= boneCount || samples > sampleLimit || samples % boneCount != 0 ||
            !float.IsFinite(duration) || duration <= 0 || !index.Contains(transforms, samples * ReferenceTransformSize))
            return null;

        var indices = Slice(bytes, index, map, boneCount * sizeof(short));
        var mapped = new bool[boneCount];
        var trackToBone = new int[boneCount];
        for (int track = 0; track < boneCount; track++)
        {
            int bone = BinaryPrimitives.ReadInt16LittleEndian(indices[(track * sizeof(short))..]);
            if ((uint)bone >= (uint)boneCount || mapped[bone]) return null;
            mapped[bone] = true;
            trackToBone[track] = bone;
        }

        var data = Slice(bytes, index, transforms, samples * ReferenceTransformSize);
        var poses = new HavokLocalPose[samples];
        for (int frame = 0; frame < samples; frame += boneCount)
        {
            for (int track = 0; track < boneCount; track++)
            {
                int offset = (frame + track) * ReferenceTransformSize;
                if (!TryConvertLocalPose(ReadVector(data, offset),
                        new(ReadFloat(data, offset + 16), ReadFloat(data, offset + 20),
                            ReadFloat(data, offset + 24), ReadFloat(data, offset + 28)),
                        ReadVector(data, offset + 32), out poses[frame + trackToBone[track]]))
                    return null;
            }
        }
        return new HavokLocalClip(duration, boneCount, poses);
    }
}
