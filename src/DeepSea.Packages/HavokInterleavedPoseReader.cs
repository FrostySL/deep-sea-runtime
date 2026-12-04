using System.Buffers.Binary;
using System.Numerics;

namespace DeepSea.Packages;

public static partial class HavokRootMotionReader
{
    private static HavokLocalClip? ReadBoundInterleaved(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, HavokLocalBone[] bones)
    {
        const int bindingSize = 16;
        const int headerSize = 40;
        const int sampleLimit = 1_000_000;
        int boneCount = bones.Length;
        if (boneCount <= 0 || !index.Contains(binding, bindingSize) || !index.Contains(animation, headerSize) ||
            !index.TryGetPointer(binding.At(4), out var map) ||
            !index.TryGetPointer(animation.At(32), out var transforms))
            return null;

        var bind = Slice(bytes, index, binding, bindingSize);
        var header = Slice(bytes, index, animation, headerSize);
        byte blendHint = bind[12];
        if (blendHint > 1) return null;
        bool isAdditive = blendHint == 1;

        int trackCount = ReadInt(bind, 8);
        int samples = ReadInt(header, 36);
        float duration = ReadFloat(header, 12);
        if (trackCount <= 0 || trackCount > boneCount || ReadInt(header, 16) != trackCount ||
            ReadInt(header, 20) != 0 || samples < trackCount || samples % trackCount != 0 ||
            !float.IsFinite(duration) || duration < 0 ||
            !index.Contains(map, trackCount * sizeof(short)) ||
            !index.Contains(transforms, samples * ReferenceTransformSize))
            return null;

        int frameCount = samples / trackCount;
        if ((long)frameCount * boneCount > sampleLimit)
            return null;

        var indices = Slice(bytes, index, map, trackCount * sizeof(short));
        var mapped = new bool[boneCount];
        var trackToBone = new int[trackCount];
        for (int track = 0; track < trackCount; track++)
        {
            int bone = BinaryPrimitives.ReadInt16LittleEndian(indices[(track * sizeof(short))..]);
            if ((uint)bone >= (uint)boneCount || mapped[bone]) return null;
            mapped[bone] = true;
            trackToBone[track] = bone;
        }

        var data = Slice(bytes, index, transforms, samples * ReferenceTransformSize);
        var poses = new HavokLocalPose[frameCount * boneCount];
        if (trackCount < boneCount)
        {
            var identityPose = new HavokLocalPose(Vector3.Zero, Quaternion.Identity, Vector3.One);
            for (int f = 0; f < frameCount; f++)
            {
                int row = f * boneCount;
                for (int b = 0; b < boneCount; b++)
                    poses[row + b] = isAdditive ? identityPose : bones[b].ReferencePose;
            }
        }

        for (int f = 0; f < frameCount; f++)
        {
            int srcRow = f * trackCount;
            int dstRow = f * boneCount;
            for (int track = 0; track < trackCount; track++)
            {
                int offset = (srcRow + track) * ReferenceTransformSize;
                if (!TryConvertLocalPose(ReadVector(data, offset),
                        new(ReadFloat(data, offset + 16), ReadFloat(data, offset + 20),
                            ReadFloat(data, offset + 24), ReadFloat(data, offset + 28)),
                        ReadVector(data, offset + 32), out poses[dstRow + trackToBone[track]],
                        allowZeroScale: true))
                    return null;
            }
        }
        return new HavokLocalClip(duration, boneCount, poses, isAdditive);
    }
}
