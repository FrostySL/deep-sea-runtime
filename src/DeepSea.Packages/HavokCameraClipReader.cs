using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace DeepSea.Packages;

/// <summary>A camera joint in model space, using the same axes and metres as SkeletonBonePose.</summary>
public readonly record struct HavokCameraPose(Vector3 PositionMeters, Quaternion Rotation);

/// <summary>Uniformly spaced absolute joint poses, including the first and last frame.</summary>
public sealed record HavokCameraClip(float DurationSeconds, IReadOnlyList<HavokCameraPose> Samples);

public sealed partial class RootMotionLibrary
{
    private readonly Dictionary<string, HavokCameraClip> _cameraClips = new(StringComparer.OrdinalIgnoreCase);

    internal void AddCameraClip(string name, HavokCameraClip clip) => _cameraClips.TryAdd(name, clip);

    public bool TryGetCameraClip(string name, [NotNullWhen(true)] out HavokCameraClip? clip) =>
        _cameraClips.TryGetValue(name, out clip);
}

public static partial class HavokRootMotionReader
{
    private readonly record struct CameraChannel(int Component, int Width, float Offset, float Step, int ZeroCode);

    // The camera is a fully bound two-joint rig. Its parent is constant and both scales are identity.
    private static HavokCameraClip? ReadCameraClip(ReadOnlySpan<byte> bytes, PackfileIndex index,
        Address binding, Address animation, HavokSkeleton rig)
    {
        if (rig.Bones.Count != 2) return null;
        int joint = rig.Bones[0].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        if (!rig.Bones[joint].Name.Equals("CameraDummy", StringComparison.OrdinalIgnoreCase) ||
            rig.Bones[joint].ParentIndex != 1 - joint || rig.Bones[1 - joint].ParentIndex != -1 ||
            !index.Contains(binding, 16) || !index.Contains(animation, 92) ||
            !index.TryGetPointer(binding.At(4), out var map) || !index.Contains(map, 4) ||
            !index.TryGetPointer(animation.At(84), out var buffer)) return null;

        var bind = Slice(bytes, index, binding, 16);
        var header = Slice(bytes, index, animation, 92);
        if (bind[12] != 0 || ReadInt(bind, 8) != 2 || ReadInt(header, 16) != 2) return null;
        var indices = Slice(bytes, index, map, 4);
        int first = BinaryPrimitives.ReadInt16LittleEndian(indices);
        int second = BinaryPrimitives.ReadInt16LittleEndian(indices[2..]);
        if ((uint)first > 1 || second != 1 - first) return null;
        int cameraTrack = first == joint ? 0 : 1;

        float duration = ReadFloat(header, 12);
        int frames = ReadInt(header, 32), blockSize = ReadInt(header, 36), maxWidth = ReadInt(header, 40);
        int channelCount = ReadInt(header, 44), blocks = ReadInt(header, 72), size = ReadInt(header, 88);
        if (!float.IsFinite(duration) || duration <= 0 || frames < 2 || blockSize is not (2 or 4 or 8) ||
            maxWidth is not (0 or 8 or 16) || (uint)channelCount > 7 || blocks != 1 + (frames - 1) / blockSize ||
            size < 0 || !index.Contains(buffer, size)) return null;
        var data = Slice(bytes, index, buffer, size);

        int offsets = ReadInt(header, 48), scales = ReadInt(header, 52), widths = ReadInt(header, 56);
        int masks = ReadInt(header, 60), constants = ReadInt(header, 64), starts = ReadInt(header, 68);
        int payload = ReadInt(header, 76), length = ReadInt(header, 80);
        if (!Fits(masks, 2, 2) || !Fits(constants, 0, 4) || !Fits(starts, blocks, 4) ||
            !Fits(offsets, channelCount, 4) || !Fits(scales, channelCount, 4) || !Fits(widths, channelCount, 1) ||
            !Fits(payload, length, 1) || ReadInt(data, starts) != 0) return null;

        // The low two bits for each group distinguish dynamic, constant and identity.
        // Within a dynamic group, component flags descend from X to Z (or W).
        Span<float> values = stackalloc float[14]; // position xyz, quaternion xyzw for each track
        var channels = new CameraChannel[channelCount];
        int channel = 0;
        for (int track = 0; track < 2; track++)
        {
            int mask = BinaryPrimitives.ReadUInt16LittleEndian(data[(masks + 2 * track)..]);
            if ((mask & 0xe030) != 0x20) return null;
            for (int component = 0; component < 7; component++)
            {
                bool position = component < 3;
                int mode = position ? mask & 3 : (mask >> 2) & 3;
                bool dynamic = (mask & (1 << (position ? 8 - component : 15 - component))) != 0;
                if (mode == 3 || (dynamic && (mode != 0 || track != cameraTrack))) return null;
                int slot = track * 7 + component;
                if (dynamic)
                {
                    if (channel >= channelCount) return null;
                    int width = data[widths + channel];
                    float offset = ReadFloat(data, offsets + 4 * channel), scale = ReadFloat(data, scales + 4 * channel);
                    if (width is not (8 or 16) || width > maxWidth || !float.IsFinite(offset) ||
                        !float.IsFinite(scale) || scale < 0) return null;
                    float step = scale / (1 << width);
                    int zeroCode = step > 0
                        ? (int)Math.Clamp(MathF.Floor(0.5f - offset / step), 0, (1 << width) - 1) : 0;
                    channels[channel++] = new(slot, width, offset, step, zeroCode);
                }
                else if (mode == 2) values[slot] = component == 6 ? 1f : 0f;
                else
                {
                    if (!Fits(constants, 1, 4)) return null;
                    values[slot] = ReadFloat(data, constants);
                    if (!float.IsFinite(values[slot])) return null;
                    constants += 4;
                }
            }
        }
        if (channel != channelCount || (long)blocks * channelCount > length ||
            (channelCount == 0 && length != 0)) return null;
        int staticStart = ReadInt(header, 64);
        Span<(int Start, int Length)> ranges =
        [
            (masks, 4), (staticStart, constants - staticStart), (offsets, 4 * channelCount),
            (scales, 4 * channelCount), (widths, channelCount), (starts, 4 * blocks), (payload, length)
        ];
        ranges.Sort();
        int usedEnd = 0;
        foreach (var range in ranges)
        {
            if (range.Length == 0) continue;
            if (range.Start < usedEnd) return null;
            usedEnd = range.Start + range.Length;
        }

        int previous = 0;
        for (int block = 1; block <= blocks; block++)
        {
            int next = block == blocks ? length : ReadInt(data, starts + 4 * block);
            if ((uint)next > (uint)length || next - previous < channelCount) return null;
            previous = next;
        }
        // The entire interval of a static clip is described by its two equal endpoints.
        if (channelCount == 0) { frames = 2; blocks = 1; }
        var samples = new HavokCameraPose[frames];
        var parent = LocalCameraPose(values.Slice(7 * (1 - cameraTrack), 7));
        Span<float> decoded = stackalloc float[7 * 8];
        for (int block = 0; block < blocks; block++)
        {
            int start = ReadInt(data, starts + 4 * block);
            int end = block + 1 == blocks ? length : ReadInt(data, starts + 4 * (block + 1));
            var packed = data.Slice(payload + start, end - start);
            for (int c = 0; c < channelCount; c++)
                if (!ReadWaveletChannel(ref packed, channels[c], decoded.Slice(c * blockSize, blockSize))) return null;
            if (!packed.IsEmpty) return null;

            int frameStart = block * blockSize;
            for (int j = 0; j < Math.Min(blockSize, frames - frameStart); j++)
            {
                for (int c = 0; c < channelCount; c++) values[channels[c].Component] = decoded[c * blockSize + j];
                var child = LocalCameraPose(values.Slice(7 * cameraTrack, 7));
                var position = parent.PositionMeters + Vector3.Transform(child.PositionMeters, parent.Rotation);
                var rotation = Quaternion.Normalize(parent.Rotation * child.Rotation);
                if (!IsFinite(position) || !float.IsFinite(rotation.LengthSquared())) return null;
                samples[frameStart + j] = new(position, rotation);
            }
        }
        return new(duration, Array.AsReadOnly(samples));

        bool Fits(int at, int count, int stride) =>
            (uint)at <= (uint)size && (uint)count <= (uint)((size - at) / stride);
    }

    private static HavokCameraPose LocalCameraPose(ReadOnlySpan<float> values) =>
        new(UnrealCoords.ToGodotPoint(new(values[0], values[1], values[2])),
            Quaternion.Normalize(new(-values[3], -values[5], -values[4], values[6])));

    private static bool ReadWaveletChannel(ref ReadOnlySpan<byte> packed, CameraChannel channel, scoped Span<float> samples)
    {
        if (packed.IsEmpty) return false;
        int zeroMask = packed[0], cursor = 1;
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
