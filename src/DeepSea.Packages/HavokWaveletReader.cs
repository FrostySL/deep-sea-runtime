using System.Buffers.Binary;

namespace DeepSea.Packages;

public static partial class HavokRootMotionReader
{
    private const int PoseComponents = 10; // Translation XYZ [0..2], quaternion XYZW [3..6], scale XYZ [7..9].

    private readonly record struct WaveletChannel(int Component, int Width, float Offset, float Step, int ZeroCode);
    private delegate bool WaveletSampleReader(int frame, ReadOnlySpan<float> values);

    private static bool ReadBoundWavelet(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, int boneCount, int? movingBone,
        ReadOnlySpan<float> referenceRawValues, bool allowAdditive, out bool isAdditive,
        Func<float, int, WaveletSampleReader?> prepareSamples)
    {
        isAdditive = false;
        if (!index.Contains(binding, 16) || !index.Contains(animation, 92) ||
            !index.TryGetPointer(binding.At(4), out var map) ||
            !index.TryGetPointer(animation.At(84), out var buffer)) return false;

        var bind = Slice(bytes, index, binding, 16);
        var header = Slice(bytes, index, animation, 92);
        byte blendHint = bind[12];
        if (blendHint > 1) return false;
        isAdditive = blendHint == 1;
        if (isAdditive && !allowAdditive) return false;

        int trackCount = ReadInt(bind, 8);
        if (trackCount <= 0 || trackCount > boneCount || ReadInt(header, 16) != trackCount ||
            !index.Contains(map, trackCount * 2)) return false;
        if (trackCount < boneCount && !isAdditive && referenceRawValues.Length < boneCount * PoseComponents) return false;
        var indices = Slice(bytes, index, map, trackCount * 2);

        float duration = ReadFloat(header, 12);
        int frames = ReadInt(header, 32), blockSize = ReadInt(header, 36), maxWidth = ReadInt(header, 40);
        int channelCount = ReadInt(header, 44), blocks = ReadInt(header, 72), size = ReadInt(header, 88);
        int maxChannels = movingBone.HasValue ? PoseComponents : trackCount * PoseComponents;
        if (!float.IsFinite(duration) || duration <= 0 || frames < 2 || blockSize is not (2 or 4 or 8) ||
            maxWidth is not (0 or 8 or 12 or 16) || (uint)channelCount > (uint)maxChannels ||
            blocks != 1 + (frames - 1) / blockSize || size < 0 || !index.Contains(buffer, size)) return false;
        var data = Slice(bytes, index, buffer, size);

        int offsets = ReadInt(header, 48), scales = ReadInt(header, 52), widths = ReadInt(header, 56);
        int masks = ReadInt(header, 60), staticStart = ReadInt(header, 64), starts = ReadInt(header, 68);
        int payload = ReadInt(header, 76), length = ReadInt(header, 80);
        if (!Fits(masks, trackCount, 2) || !Fits(staticStart, 0, 4) || !Fits(starts, blocks, 4) ||
            !Fits(offsets, channelCount, 4) || !Fits(scales, channelCount, 4) || !Fits(widths, channelCount, 1) ||
            !Fits(payload, length, 1) || ReadInt(data, starts) != 0) return false;

        // The low two bits for each group distinguish dynamic, constant and identity.
        // Within a dynamic group, component flags descend from X to Z (or W):
        // Translation X..Z = bits 8..6, Rotation X..W = bits 12..9, Scale X..Z = bits 15..13.
        int valueCount = boneCount * PoseComponents;
        Span<float> values = boneCount <= 2 ? stackalloc float[valueCount] : new float[valueCount];
        if (isAdditive)
        {
            values.Clear();
            for (int b = 0; b < boneCount; b++)
            {
                int slot = b * PoseComponents;
                values[slot + 6] = 1f;
                values[slot + 7] = 1f;
                values[slot + 8] = 1f;
                values[slot + 9] = 1f;
            }
        }
        else if (trackCount < boneCount)
        {
            referenceRawValues[..valueCount].CopyTo(values);
        }

        Span<bool> mapped = stackalloc bool[boneCount];
        mapped.Clear();
        var channels = new WaveletChannel[channelCount];
        int channel = 0, constants = staticStart;
        for (int track = 0; track < trackCount; track++)
        {
            int bone = BinaryPrimitives.ReadInt16LittleEndian(indices[(track * 2)..]);
            if ((uint)bone >= (uint)boneCount || mapped[bone]) return false;
            mapped[bone] = true;
            int mask = BinaryPrimitives.ReadUInt16LittleEndian(data[(masks + 2 * track)..]);
            for (int component = 0; component < PoseComponents; component++)
            {
                int mode = component < 3 ? mask & 3 : component < 7 ? (mask >> 2) & 3 : (mask >> 4) & 3;
                int bit = component < 3 ? 8 - component : component < 7 ? 15 - component : 22 - component;
                bool dynamic = (mask & (1 << bit)) != 0;
                if (mode == 3 || (dynamic && (mode != 0 || movingBone is int expected && expected != bone))) return false;
                int slot = bone * PoseComponents + component;
                if (dynamic)
                {
                    if (channel >= channelCount) return false;
                    int width = data[widths + channel];
                    float offset = ReadFloat(data, offsets + 4 * channel), scale = ReadFloat(data, scales + 4 * channel);
                    if (width is not (8 or 12 or 16) || width > maxWidth || !float.IsFinite(offset) ||
                        !float.IsFinite(scale) || scale < 0) return false;
                    float step = scale / (1 << width);
                    int zeroCode = step > 0
                        ? (int)Math.Clamp(MathF.Floor(0.5f - offset / step), 0, (1 << width) - 1) : 0;
                    channels[channel++] = new(slot, width, offset, step, zeroCode);
                }
                else if (mode == 2) values[slot] = component is 6 or >= 7 ? 1f : 0f;
                else
                {
                    if (!Fits(constants, 1, 4)) return false;
                    values[slot] = ReadFloat(data, constants);
                    if (!float.IsFinite(values[slot])) return false;
                    constants += 4;
                }
            }
        }
        if (channel != channelCount || (long)blocks * channelCount > length ||
            (channelCount == 0 && length != 0)) return false;
        Span<(int Start, int Length)> ranges =
        [
            (masks, 2 * trackCount), (staticStart, constants - staticStart), (offsets, 4 * channelCount),
            (scales, 4 * channelCount), (widths, channelCount), (starts, 4 * blocks), (payload, length)
        ];
        ranges.Sort();
        int usedEnd = 0;
        foreach (var range in ranges)
        {
            if (range.Length == 0) continue;
            if (range.Start < usedEnd) return false;
            usedEnd = range.Start + range.Length;
        }

        int previous = 0;
        for (int block = 1; block <= blocks; block++)
        {
            int next = block == blocks ? length : ReadInt(data, starts + 4 * block);
            if ((uint)next > (uint)length || next - previous < channelCount) return false;
            previous = next;
        }
        // The entire interval of a static clip is described by its two equal endpoints.
        if (channelCount == 0) { frames = 2; blocks = 1; }
        if (prepareSamples(duration, frames) is not { } readSample) return false;
        int decodedCount = channelCount * blockSize;
        Span<float> decoded = movingBone.HasValue ? stackalloc float[decodedCount] : new float[decodedCount];
        for (int block = 0; block < blocks; block++)
        {
            int start = ReadInt(data, starts + 4 * block);
            int end = block + 1 == blocks ? length : ReadInt(data, starts + 4 * (block + 1));
            var packed = data.Slice(payload + start, end - start);
            for (int c = 0; c < channelCount; c++)
                if (!ReadWaveletChannel(ref packed, channels[c], decoded.Slice(c * blockSize, blockSize))) return false;
            // The final wavelet block may end with up to 3 bytes of 4-byte alignment padding.
            int allowedTrailing = block + 1 == blocks ? 3 : 0;
            if (packed.Length > allowedTrailing) return false;

            int frameStart = block * blockSize;
            for (int j = 0; j < Math.Min(blockSize, frames - frameStart); j++)
            {
                for (int c = 0; c < channelCount; c++) values[channels[c].Component] = decoded[c * blockSize + j];
                if (!readSample(frameStart + j, values)) return false;
            }
        }
        return true;

        bool Fits(int at, int count, int stride) =>
            (uint)at <= (uint)size && (uint)count <= (uint)((size - at) / stride);
    }

    private static bool ReadWaveletChannel(ref ReadOnlySpan<byte> packed, WaveletChannel channel, scoped Span<float> samples)
    {
        if (packed.IsEmpty) return false;
        int zeroMask = packed[0], cursor = 1;
        if (channel.Width == 12)
        {
            int activeCount = 0;
            for (int i = 0; i < samples.Length; i++)
                if ((zeroMask & (1 << i)) == 0) activeCount++;
            int neededBytes = (activeCount * 3 + 1) / 2;
            if (packed.Length - cursor < neededBytes) return false;
            int activeSeen = 0, bytePos = cursor;
            for (int i = 0; i < samples.Length; i++)
            {
                int code = channel.ZeroCode;
                if ((zeroMask & (1 << i)) == 0)
                {
                    if ((activeSeen & 1) == 0)
                    {
                        code = packed[bytePos] | ((packed[bytePos + 1] & 0x0F) << 8);
                        bytePos += 1;
                    }
                    else
                    {
                        code = (packed[bytePos] >> 4) | (packed[bytePos + 1] << 4);
                        bytePos += 2;
                    }
                    activeSeen++;
                }
                samples[i] = channel.Offset + (code + 0.5f) * channel.Step;
            }
            cursor += neededBytes;
        }
        else
        {
            for (int i = 0; i < samples.Length; i++)
            {
                // A skipped coefficient uses the quantizer's zero code, including its half-bin offset.
                int code = channel.ZeroCode;
                if ((zeroMask & (1 << i)) == 0)
                {
                    int bytes = channel.Width / 8;
                    if (packed.Length - cursor < bytes) return false;
                    code = bytes == 1 ? packed[cursor] : BinaryPrimitives.ReadUInt16LittleEndian(packed[cursor..]);
                    cursor += bytes;
                }
                samples[i] = channel.Offset + (code + 0.5f) * channel.Step;
            }
        }
        packed = packed[cursor..];

        // Inverse 5/3 lifting. Mirror the nearest detail/low sample at each block boundary.
        Span<float> even = stackalloc float[4];
        Span<float> detail = stackalloc float[4];
        for (int half = 1; half < samples.Length; half *= 2)
        {
            samples[half..(2 * half)].CopyTo(detail);
            for (int i = 0; i < half; i++)
                even[i] = samples[i] - (detail[Math.Max(0, i - 1)] + detail[i]) * 0.25f;
            for (int i = half - 1; i >= 0; i--)
            {
                samples[2 * i + 1] = detail[i] + (even[i] + even[Math.Min(i + 1, half - 1)]) * 0.5f;
                samples[2 * i] = even[i];
            }
        }
        return true;
    }
}
