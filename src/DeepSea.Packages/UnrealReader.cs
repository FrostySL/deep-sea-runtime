using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace DeepSea.Packages;

public readonly record struct UnrealRotator(int Pitch, int Yaw, int Roll);

public readonly record struct UnrealColor(byte R, byte G, byte B, byte A)
{
    public float Rf => R / 255f;
    public float Gf => G / 255f;
    public float Bf => B / 255f;
    public float Af => A / 255f;
}

/// <summary>Zero-allocation little-endian binary reader for BioShock UE 141/56 streams.</summary>
public struct UnrealReader
{
    private readonly ReadOnlyMemory<byte> _buffer;
    public int Position { get; set; }
    public readonly int Length => _buffer.Length;
    public readonly int Remaining => _buffer.Length - Position;

    public UnrealReader(ReadOnlyMemory<byte> buffer, int position = 0)
    {
        _buffer = buffer;
        Position = position;
    }

    public ReadOnlySpan<byte> ReadSpan(int count)
    {
        if (count < 0 || Position + count > _buffer.Length)
            throw new InvalidDataException($"Read out of bounds: pos={Position}, count={count}, len={_buffer.Length}");
        var span = _buffer.Span.Slice(Position, count);
        Position += count;
        return span;
    }

    public byte[] ReadBytes(int count) => ReadSpan(count).ToArray();
    public byte ReadByte() => ReadSpan(1)[0];
    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(ReadSpan(2));
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(ReadSpan(2));
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(ReadSpan(4));
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadSpan(4));
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(ReadSpan(8));
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(ReadSpan(8));
    public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(ReadSpan(4));
    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(ReadSpan(8));

    public Vector3 ReadVector3() => new(ReadSingle(), ReadSingle(), ReadSingle());
    public UnrealRotator ReadRotator() => new(ReadInt32(), ReadInt32(), ReadInt32());

    /// <summary>Unreal Engine 1/2 FCompactIndex.</summary>
    public int ReadCompactIndex()
    {
        byte first = ReadByte();
        int value = first & 0x3F;
        bool more = (first & 0x40) != 0;
        int shift = 6;
        for (int i = 0; i < 4 && more; i++)
        {
            byte next = ReadByte();
            value |= (next & 0x7F) << shift;
            more = (next & 0x80) != 0;
            shift += 7;
        }
        return (first & 0x80) != 0 ? -value : value;
    }

    /// <summary>BioShock UTF-16LE FString (positive CompactIndex = UTF-16 code units incl. NUL).</summary>
    public string ReadFString()
    {
        int len = ReadCompactIndex();
        if (len == 0) return string.Empty;
        if (len < 0)
        {
            int chars = -len;
            var raw = ReadSpan(chars * 2);
            return Encoding.Unicode.GetString(raw).TrimEnd('\0');
        }
        if (len > 1_048_576)
            throw new InvalidDataException($"FString length exceeds limit: {len}");
        var bytes = ReadSpan(len * 2);
        return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }

    /// <summary>BioShock FName: CompactIndex name table index + int32 instance number.</summary>
    public string ReadFName(IReadOnlyList<string> names, out string baseName, out int number)
    {
        int index = ReadCompactIndex();
        number = ReadInt32();
        if ((uint)index >= (uint)names.Count || number < 0)
            throw new InvalidDataException($"Invalid FName: index={index}, number={number}, table={names.Count}");
        baseName = names[index];
        return number == 0 ? baseName : $"{baseName}{number - 1}";
    }

    public string ReadFName(IReadOnlyList<string> names) => ReadFName(names, out _, out _);

    public void Skip(int count)
    {
        if (count < 0 || Position + count > _buffer.Length)
            throw new InvalidDataException($"Skip out of bounds: pos={Position}, count={count}, len={_buffer.Length}");
        Position += count;
    }
}
