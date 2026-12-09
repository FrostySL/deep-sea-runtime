using System.Buffers.Binary;
using System.Text;

namespace DeepSea.Packages;

public sealed record BinkHeaderInfo(
    string Magic,
    int FrameCount,
    int Width,
    int Height,
    uint FpsNumerator,
    uint FpsDenominator,
    bool HasAlphaPlane,
    int AudioTrackCount,
    double DurationSeconds);

/// <summary>Reads Bink 1 (.bik) container headers without external dependencies.</summary>
public static class BinkHeaderReader
{
    public const int HeaderSizeBytes = 44;
    private const uint AlphaPlaneFlag = 0x00100000u;

    public static BinkHeaderInfo? TryRead(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            using var stream = File.OpenRead(path);
            return TryRead(stream);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static BinkHeaderInfo? TryRead(Stream stream)
    {
        if (stream is null || !stream.CanRead)
            return null;

        Span<byte> buffer = stackalloc byte[HeaderSizeBytes];
        int totalRead = 0;
        while (totalRead < HeaderSizeBytes)
        {
            int read = stream.Read(buffer[totalRead..]);
            if (read <= 0)
                return null;
            totalRead += read;
        }

        return TryRead(buffer);
    }

    public static BinkHeaderInfo? TryRead(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.Length < HeaderSizeBytes)
            return null;

        string magic = Encoding.ASCII.GetString(headerBytes[..4]);
        if (magic is not ("BIKi" or "BIKf" or "BIKg" or "BIKh" or "BIKb"))
            return null;

        _ = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(4, 4)); // fileSize
        uint frameCount = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(8, 4));
        _ = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(12, 4)); // maxFrameSize
        _ = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(16, 4)); // frameCountAgain
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(20, 4));
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(24, 4));
        uint fpsNum = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(28, 4));
        uint fpsDen = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(32, 4));
        uint videoFlags = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(36, 4));
        uint audioTrackCount = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(40, 4));

        if (width == 0 || height == 0 || width > 16384 || height > 16384)
            return null;
        if (frameCount > int.MaxValue || audioTrackCount > 256)
            return null;

        bool hasAlphaPlane = (videoFlags & AlphaPlaneFlag) != 0;
        double durationSeconds = (fpsNum > 0 && fpsDen > 0 && frameCount > 0)
            ? (double)frameCount * fpsDen / fpsNum
            : 0.0;

        return new BinkHeaderInfo(
            magic,
            (int)frameCount,
            (int)width,
            (int)height,
            fpsNum,
            fpsDen,
            hasAlphaPlane,
            (int)audioTrackCount,
            durationSeconds);
    }
}
