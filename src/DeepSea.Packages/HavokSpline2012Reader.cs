using System.Buffers.Binary;
using System.Numerics;

namespace DeepSea.Packages;

public static partial class HavokRootMotionReader
{
    private const int Havok2012BoneStride = 8; // hkaBone: const char* m_name (4) + hkBool m_lockTranslation (1+3 pad).
    private const int Havok2012SkeletonSize = 48;
    private const int Havok2012BindingSize = 53;
    private const int Havok2012SplineHeaderSize = 132;
    private const float QuatFractal = 0.7071067811865475f; // sqrt(2) / 2.

    private static HavokLocalRig? ReadLocalRig2012(ReadOnlyMemory<byte> memory, PackfileIndex index)
    {
        var bytes = memory.Span;
        if (SelectSkeleton2012(index) is not { } skeleton ||
            ReadLocalBones2012(bytes, index, skeleton) is not { } bones)
            return null;

        if (!TryReadAnimationTable(bytes, index, out var entries, out int count))
            return new(bones, Array.Empty<HavokClipInfo>(), _ => null);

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
                index.Classes.GetValueOrDefault(binding) == "hkaAnimationBinding" &&
                index.Contains(binding, Havok2012BindingSize) &&
                index.TryGetPointer(binding.At(12), out var animation))
            {
                byte blendHint = Slice(bytes, index, binding, Havok2012BindingSize)[52];
                isAdditive = blendHint is 1 or 2;
                if (index.Classes.GetValueOrDefault(animation) == "hkaSplineCompressedAnimation" &&
                    index.Contains(animation, Havok2012SplineHeaderSize))
                {
                    float d = ReadFloat(Slice(bytes, index, animation, 16), 12);
                    if (float.IsFinite(d) && d >= 0f) duration = d;
                }
            }
            if (!entryByName.TryAdd(clipName, entry))
                entryByName[clipName] = null;
            else
                clipInfos.Add(new(clipName, group, duration, isAdditive));
        }

        return new(bones, clipInfos.AsReadOnly(), name =>
            entryByName.TryGetValue(name, out var found) && found is { } entry
                ? ReadLocalClip2012AtEntry(memory.Span, index, entry, bones)
                : null);
    }

    private static Address? SelectSkeleton2012(PackfileIndex index)
    {
        if (index.TryGetPointer(index.Root, out var rootSkeleton) &&
            index.Classes.GetValueOrDefault(rootSkeleton) == "hkaSkeleton")
            return rootSkeleton;

        Address? only = null;
        foreach (var (address, cls) in index.Classes)
        {
            if (cls != "hkaSkeleton") continue;
            if (only.HasValue) return null;
            only = address;
        }
        return only;
    }

    private static HavokLocalBone[]? ReadLocalBones2012(ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeleton)
    {
        if (!index.Contains(skeleton, Havok2012SkeletonSize)) return null;
        var fields = Slice(bytes, index, skeleton, Havok2012SkeletonSize);
        int count = ReadInt(fields, 16);
        if (count is <= 0 or > 512 || ReadInt(fields, 28) < count || ReadInt(fields, 40) < count ||
            !index.TryGetPointer(skeleton.At(12), out var parentData) || !index.Contains(parentData, count * sizeof(short)) ||
            !index.TryGetPointer(skeleton.At(24), out var boneArray) || !index.Contains(boneArray, count * Havok2012BoneStride) ||
            !index.TryGetPointer(skeleton.At(36), out var poseData) || !index.Contains(poseData, count * ReferenceTransformSize))
            return null;

        var parents = Slice(bytes, index, parentData, count * sizeof(short));
        var reference = Slice(bytes, index, poseData, count * ReferenceTransformSize);
        var bones = new HavokLocalBone[count];
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            int parent = BinaryPrimitives.ReadInt16LittleEndian(parents[(i * sizeof(short))..]);
            if (parent < -1 || parent >= i ||
                !index.TryGetPointer(boneArray.At(i * Havok2012BoneStride), out var nameAddr) ||
                !TryReadString(bytes, index, nameAddr, out var name) || !uniqueNames.Add(name))
                return null;
            int offset = i * ReferenceTransformSize;
            var t = ReadVector(reference, offset);
            var q = new Quaternion(ReadFloat(reference, offset + 16), ReadFloat(reference, offset + 20),
                ReadFloat(reference, offset + 24), ReadFloat(reference, offset + 28));
            var s = ReadVector(reference, offset + 32);
            if (!TryConvertLocalPose(t, q, s, out var pose, allowZeroScale: false)) return null;
            bones[i] = new(name, parent, pose);
        }
        return bones;
    }

    private static HavokLocalClip? ReadLocalClip2012AtEntry(
        ReadOnlySpan<byte> bytes, PackfileIndex index, Address entry, HavokLocalBone[] bones)
    {
        if (!index.TryGetPointer(entry.At(8), out var binding) ||
            index.Classes.GetValueOrDefault(binding) != "hkaAnimationBinding" ||
            !index.Contains(binding, Havok2012BindingSize) ||
            !index.TryGetPointer(binding.At(12), out var animation) ||
            index.Classes.GetValueOrDefault(animation) != "hkaSplineCompressedAnimation" ||
            !index.Contains(animation, Havok2012SplineHeaderSize))
            return null;

        var bind = Slice(bytes, index, binding, Havok2012BindingSize);
        var anim = Slice(bytes, index, animation, Havok2012SplineHeaderSize);
        byte blendHint = bind[52];
        if (blendHint > 2) return null;
        bool isAdditive = blendHint is 1 or 2;

        int boneCount = bones.Length;
        int trackCount = ReadInt(bind, 20);
        int animTracks = ReadInt(anim, 16);
        float duration = ReadFloat(anim, 12);
        int numFrames = ReadInt(anim, 40);
        int numBlocks = ReadInt(anim, 44);
        int maxFramesPerBlock = ReadInt(anim, 48);
        int maskSize = ReadInt(anim, 52);
        int blockOffsetCount = ReadInt(anim, 72);
        int dataLength = ReadInt(anim, 120);
        int endian = ReadInt(anim, 128);

        if (endian != 0 || !float.IsFinite(duration) || duration < 0f ||
            trackCount <= 0 || trackCount > boneCount || animTracks != trackCount ||
            numFrames <= 0 || numBlocks <= 0 || maxFramesPerBlock < 2 || blockOffsetCount < numBlocks ||
            maskSize < animTracks * 4 || dataLength <= 0 || (long)numFrames * boneCount > 1_000_000 ||
            !index.TryGetPointer(binding.At(16), out var trackMapAddr) || !index.Contains(trackMapAddr, trackCount * sizeof(short)) ||
            !index.TryGetPointer(animation.At(68), out var blockOffsetsAddr) || !index.Contains(blockOffsetsAddr, numBlocks * sizeof(int)) ||
            !index.TryGetPointer(animation.At(116), out var dataAddr) || !index.Contains(dataAddr, dataLength))
            return null;

        var trackMapSpan = Slice(bytes, index, trackMapAddr, trackCount * sizeof(short));
        var trackToBone = new int[trackCount];
        var mapped = new bool[boneCount];
        for (int t = 0; t < trackCount; t++)
        {
            int bone = BinaryPrimitives.ReadInt16LittleEndian(trackMapSpan[(t * sizeof(short))..]);
            if ((uint)bone >= (uint)boneCount || mapped[bone]) return null;
            mapped[bone] = true;
            trackToBone[t] = bone;
        }

        var blockOffsets = Slice(bytes, index, blockOffsetsAddr, numBlocks * sizeof(int));
        var data = Slice(bytes, index, dataAddr, dataLength);
        var samples = new HavokLocalPose[numFrames * boneCount];
        if (trackCount < boneCount)
        {
            var identityPose = new HavokLocalPose(Vector3.Zero, Quaternion.Identity, Vector3.One);
            for (int f = 0; f < numFrames; f++)
            {
                int row = f * boneCount;
                for (int b = 0; b < boneCount; b++)
                    samples[row + b] = isAdditive ? identityPose : bones[b].ReferencePose;
            }
        }

        var posBuf = new Vector3[maxFramesPerBlock];
        var rotBuf = new Quaternion[maxFramesPerBlock];
        var sclBuf = new Vector3[maxFramesPerBlock];
        int maxBlockSpan = maxFramesPerBlock - 1;

        for (int blk = 0; blk < numBlocks; blk++)
        {
            int blockStart = ReadInt(blockOffsets, blk * sizeof(int));
            int blockEnd = blk + 1 < numBlocks ? ReadInt(blockOffsets, (blk + 1) * sizeof(int)) : dataLength;
            if ((uint)blockStart > (uint)dataLength || blockEnd < blockStart || (uint)blockEnd > (uint)dataLength ||
                blockEnd - blockStart < maskSize)
                return null;

            int startFrame = blk * maxBlockSpan;
            if (startFrame >= numFrames) break;
            int blockFrames = Math.Min(maxFramesPerBlock, numFrames - startFrame);
            int pos = blockStart + maskSize;

            for (int t = 0; t < animTracks; t++)
            {
                int maskOff = blockStart + t * 4;
                byte quant = data[maskOff];
                byte posMask = data[maskOff + 1];
                byte rotMask = data[maskOff + 2];
                byte sclMask = data[maskOff + 3];

                if (!DecodeSplineVec3(data, blockStart, blockEnd, ref pos, posMask, quant & 0x03, 0f, blockFrames, posBuf) ||
                    !DecodeSplineQuat(data, blockStart, blockEnd, ref pos, rotMask, (quant >> 2) & 0x0F, blockFrames, rotBuf) ||
                    !DecodeSplineVec3(data, blockStart, blockEnd, ref pos, sclMask, (quant >> 6) & 0x03, 1f, blockFrames, sclBuf))
                    return null;

                int bone = trackToBone[t];
                for (int f = 0; f < blockFrames; f++)
                {
                    if (!TryConvertLocalPose(posBuf[f], rotBuf[f], sclBuf[f],
                            out samples[(startFrame + f) * boneCount + bone], allowZeroScale: true))
                        return null;
                }
            }
        }

        return new HavokLocalClip(duration, boneCount, samples, isAdditive);
    }

    private static bool DecodeSplineVec3(
        ReadOnlySpan<byte> data, int blockStart, int blockEnd, ref int pos,
        byte mask, int quant, float defaultVal, int blockFrames, Span<Vector3> output)
    {
        if (quant > 1) return false;
        if ((mask & 0x70) == 0)
        {
            Span<float> v = stackalloc float[3];
            for (int a = 0; a < 3; a++)
            {
                if ((mask & (1 << a)) != 0)
                {
                    if (!TryReadFloatAt(data, blockEnd, ref pos, out v[a])) return false;
                }
                else v[a] = defaultVal;
            }
            output[..blockFrames].Fill(new Vector3(v[0], v[1], v[2]));
            return true;
        }

        if (blockEnd - pos < 3) return false;
        int nCtrl = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]) + 1;
        pos += 2;
        int degree = data[pos++];
        int nKnots = nCtrl + degree + 1;
        if (degree < 1 || degree > 8 || nCtrl > 4096 || blockEnd - pos < nKnots) return false;
        var knots = data.Slice(pos, nKnots);
        pos += nKnots;
        AlignBlock(blockStart, ref pos, 4);

        Span<float> mins = stackalloc float[3];
        Span<float> maxs = stackalloc float[3];
        Span<float> stat = stackalloc float[3];
        int dynAxes = 0;
        for (int a = 0; a < 3; a++)
        {
            if ((mask & (0x10 << a)) != 0)
            {
                if (!TryReadFloatAt(data, blockEnd, ref pos, out mins[a]) ||
                    !TryReadFloatAt(data, blockEnd, ref pos, out maxs[a])) return false;
                dynAxes++;
            }
            else if ((mask & (1 << a)) != 0)
            {
                if (!TryReadFloatAt(data, blockEnd, ref pos, out stat[a])) return false;
            }
            else
            {
                stat[a] = defaultVal;
            }
        }

        int stride = quant == 0 ? 1 : 2;
        if (blockEnd - pos < nCtrl * dynAxes * stride) return false;
        float invMax = quant == 0 ? 1f / 255f : 1f / 65535f;
        var ctrl = new Vector3[nCtrl];
        for (int k = 0; k < nCtrl; k++)
        {
            float cx = stat[0], cy = stat[1], cz = stat[2];
            if ((mask & 0x10) != 0) cx = mins[0] + ReadQuantized(data, ref pos, stride) * invMax * (maxs[0] - mins[0]);
            if ((mask & 0x20) != 0) cy = mins[1] + ReadQuantized(data, ref pos, stride) * invMax * (maxs[1] - mins[1]);
            if ((mask & 0x40) != 0) cz = mins[2] + ReadQuantized(data, ref pos, stride) * invMax * (maxs[2] - mins[2]);
            ctrl[k] = new Vector3(cx, cy, cz);
        }
        AlignBlock(blockStart, ref pos, 4);
        if (pos > blockEnd) return false;

        Span<float> basis = stackalloc float[degree + 1];
        for (int f = 0; f < blockFrames; f++)
        {
            int span = FindKnotSpan(nCtrl, degree, f, knots);
            EvaluateBSplineBasis(span, f, degree, knots, basis);
            Vector3 sum = Vector3.Zero;
            for (int i = 0; i <= degree; i++) sum += ctrl[span - degree + i] * basis[i];
            output[f] = sum;
        }
        return true;
    }

    private static bool DecodeSplineQuat(
        ReadOnlySpan<byte> data, int blockStart, int blockEnd, ref int pos,
        byte mask, int quant, int blockFrames, Span<Quaternion> output)
    {
        if (mask == 0)
        {
            output[..blockFrames].Fill(Quaternion.Identity);
            return true;
        }

        int qSize = quant switch { 0 => 4, 1 => 5, 2 => 6, 5 => 16, _ => 0 };
        int qAlign = quant switch { 0 => 4, 1 => 1, 2 => 2, 5 => 4, _ => 0 };
        if (qSize == 0) return false;

        if ((mask & 0xF0) == 0)
        {
            AlignBlock(blockStart, ref pos, qAlign);
            if (blockEnd - pos < qSize || !TryReadPackedQuat(data, ref pos, quant, out var q)) return false;
            AlignBlock(blockStart, ref pos, 4);
            if (pos > blockEnd) return false;
            output[..blockFrames].Fill(q);
            return true;
        }

        if (blockEnd - pos < 3) return false;
        int nCtrl = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]) + 1;
        pos += 2;
        int degree = data[pos++];
        int nKnots = nCtrl + degree + 1;
        if (degree < 1 || degree > 8 || nCtrl > 4096 || blockEnd - pos < nKnots) return false;
        var knots = data.Slice(pos, nKnots);
        pos += nKnots;
        AlignBlock(blockStart, ref pos, qAlign);
        if (blockEnd - pos < nCtrl * qSize) return false;

        var ctrl = new Quaternion[nCtrl];
        for (int k = 0; k < nCtrl; k++)
            if (!TryReadPackedQuat(data, ref pos, quant, out ctrl[k])) return false;
        AlignBlock(blockStart, ref pos, 4);
        if (pos > blockEnd) return false;

        Span<float> basis = stackalloc float[degree + 1];
        for (int f = 0; f < blockFrames; f++)
        {
            int span = FindKnotSpan(nCtrl, degree, f, knots);
            EvaluateBSplineBasis(span, f, degree, knots, basis);
            float x = 0f, y = 0f, z = 0f, w = 0f;
            for (int i = 0; i <= degree; i++)
            {
                var c = ctrl[span - degree + i];
                float bw = basis[i];
                x += c.X * bw; y += c.Y * bw; z += c.Z * bw; w += c.W * bw;
            }
            var q = new Quaternion(x, y, z, w);
            output[f] = q.LengthSquared() > 1e-10f ? Quaternion.Normalize(q) : Quaternion.Identity;
        }
        return true;
    }

    private static bool TryReadPackedQuat(ReadOnlySpan<byte> data, ref int pos, int quant, out Quaternion q)
    {
        q = Quaternion.Identity;
        if (quant == 1) // 40-bit: 3x12-bit + 2-bit shift + 1-bit sign.
        {
            ulong v = data[pos] | ((ulong)data[pos + 1] << 8) | ((ulong)data[pos + 2] << 16) |
                ((ulong)data[pos + 3] << 24) | ((ulong)data[pos + 4] << 32);
            pos += 5;
            const float scale = QuatFractal / 2047f;
            float a = ((int)(v & 0xFFF) - 2047) * scale;
            float b = ((int)((v >> 12) & 0xFFF) - 2047) * scale;
            float c = ((int)((v >> 24) & 0xFFF) - 2047) * scale;
            q = UnpackSmallestThree(a, b, c, (int)((v >> 36) & 3), ((v >> 38) & 1) != 0);
            return true;
        }
        if (quant == 0) // 32-bit: 10+10+9-bit + 2-bit shift + 1-bit sign.
        {
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            float a = ((int)(v & 0x3FF) - 511) * (QuatFractal / 511f);
            float b = ((int)((v >> 10) & 0x3FF) - 511) * (QuatFractal / 511f);
            float c = ((int)((v >> 20) & 0x1FF) - 255) * (QuatFractal / 255f);
            q = UnpackSmallestThree(a, b, c, (int)((v >> 29) & 3), (v & 0x80000000u) != 0);
            return true;
        }
        if (quant == 2) // 48-bit: 3x15-bit + shift in top bits of x/y + sign in top bit of z.
        {
            ushort ux = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            ushort uy = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
            ushort uz = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 4)..]);
            pos += 6;
            const float scale = QuatFractal / 16383f;
            float a = ((ux & 0x7FFF) - 16383) * scale;
            float b = ((uy & 0x7FFF) - 16383) * scale;
            float c = ((uz & 0x7FFF) - 16383) * scale;
            int shift = ((ux >> 15) & 1) | (((uy >> 15) & 1) << 1);
            q = UnpackSmallestThree(a, b, c, shift, (uz & 0x8000) != 0);
            return true;
        }
        if (quant == 5) // 128-bit uncompressed XYZW.
        {
            float x = ReadFloat(data, pos), y = ReadFloat(data, pos + 4);
            float z = ReadFloat(data, pos + 8), w = ReadFloat(data, pos + 12);
            pos += 16;
            var raw = new Quaternion(x, y, z, w);
            if (!float.IsFinite(raw.LengthSquared()) || raw.LengthSquared() < 1e-8f) return false;
            q = Quaternion.Normalize(raw);
            return true;
        }
        return false;
    }

    private static Quaternion UnpackSmallestThree(float a, float b, float c, int shift, bool negate)
    {
        float d = MathF.Sqrt(MathF.Max(0f, 1f - a * a - b * b - c * c));
        if (negate) d = -d;
        return shift switch
        {
            0 => new Quaternion(d, a, b, c),
            1 => new Quaternion(a, d, b, c),
            2 => new Quaternion(a, b, d, c),
            _ => new Quaternion(a, b, c, d)
        };
    }

    private static void AlignBlock(int blockStart, ref int pos, int alignment)
    {
        if (alignment <= 1) return;
        int rel = pos - blockStart;
        pos = blockStart + ((rel + alignment - 1) & ~(alignment - 1));
    }

    private static bool TryReadFloatAt(ReadOnlySpan<byte> data, int blockEnd, ref int pos, out float value)
    {
        value = 0f;
        if (blockEnd - pos < 4) return false;
        value = BinaryPrimitives.ReadSingleLittleEndian(data[pos..]);
        pos += 4;
        return float.IsFinite(value);
    }

    private static int ReadQuantized(ReadOnlySpan<byte> data, ref int pos, int stride)
    {
        int v = stride == 1 ? data[pos] : BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
        pos += stride;
        return v;
    }

    private static int FindKnotSpan(int nCtrl, int degree, float u, ReadOnlySpan<byte> knots)
    {
        if (u >= knots[nCtrl]) return nCtrl - 1;
        if (u <= knots[degree]) return degree;
        int low = degree, high = nCtrl;
        int mid = (low + high) >> 1;
        while (u < knots[mid] || u >= knots[mid + 1])
        {
            if (u < knots[mid]) high = mid;
            else low = mid;
            mid = (low + high) >> 1;
        }
        return mid;
    }

    private static void EvaluateBSplineBasis(int span, float u, int degree, ReadOnlySpan<byte> knots, Span<float> basis)
    {
        Span<float> left = stackalloc float[degree + 1];
        Span<float> right = stackalloc float[degree + 1];
        basis[0] = 1f;
        for (int j = 1; j <= degree; j++)
        {
            left[j] = u - knots[span + 1 - j];
            right[j] = knots[span + j] - u;
            float saved = 0f;
            for (int r = 0; r < j; r++)
            {
                float denom = right[r + 1] + left[j - r];
                float temp = denom > 1e-6f ? basis[r] / denom : 0f;
                basis[r] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }
            basis[j] = saved;
        }
    }
}
