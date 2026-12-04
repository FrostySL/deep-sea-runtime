using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace DeepSea.Packages;

public sealed record ImportEntry(
    int Index, // Negative 1-based reference (-1..-N)
    string ClassPackage,
    string ClassName,
    int Outer,
    string Name);

public sealed record ExportEntry(
    int Index, // Positive 1-based reference (1..N)
    int ClassIndex,
    int SuperIndex,
    int Outer,
    string Name,
    uint ObjectFlags,
    uint ObjectFlags2,
    int SerialSize,
    int SerialOffset);

/// <summary>
/// Direct reader for BioShock Original UE 141/56 (.bsm / .u) packages,
/// supporting both zlib-chunked (0x20000) and uncompressed streams.
/// </summary>
public sealed class UnrealPackage
{
    public const uint Magic = 0x9E2A83C1;
    public const uint FlagCompressed = 0x00020000;
    internal const int ChunkSize = 32768;

    private readonly byte[] _fileBytes;
    private readonly int[]? _chunkOffsets;
    private readonly int _virtualStart;
    private readonly int _virtualLimit;
    private readonly Dictionary<int, byte[]> _chunkCache = new();
    private readonly object _chunkLock = new();

    public string FilePath { get; }
    public string PackageName { get; }
    public ushort Version { get; }
    public ushort LicenseeVersion { get; }
    public uint PackageFlags { get; }
    public bool IsCompressed => _chunkOffsets is not null;

    public IReadOnlyList<string> Names { get; }
    public IReadOnlyList<ImportEntry> Imports { get; }
    public IReadOnlyList<ExportEntry> Exports { get; }

    public UnrealPackage(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        PackageName = Path.GetFileNameWithoutExtension(FilePath);
        _fileBytes = File.ReadAllBytes(FilePath);
        if (_fileBytes.Length < 64)
            throw new InvalidDataException($"Truncated package: {FilePath}");

        var hdr = _fileBytes.AsSpan();
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(hdr[0..4]);
        if (magic != Magic)
            throw new InvalidDataException($"Invalid Unreal package magic 0x{magic:X8} in {FilePath}");

        Version = BinaryPrimitives.ReadUInt16LittleEndian(hdr[4..6]);
        LicenseeVersion = BinaryPrimitives.ReadUInt16LittleEndian(hdr[6..8]);
        PackageFlags = BinaryPrimitives.ReadUInt32LittleEndian(hdr[8..12]);
        if (Version is not (141 or 142) || LicenseeVersion != 56)
            throw new InvalidDataException($"Unsupported BioShock package version {Version}/{LicenseeVersion} in {FilePath}");

        int nameCount = BinaryPrimitives.ReadInt32LittleEndian(hdr[12..16]);
        int nameOffset = BinaryPrimitives.ReadInt32LittleEndian(hdr[16..20]);
        int exportCount = BinaryPrimitives.ReadInt32LittleEndian(hdr[20..24]);
        int exportOffset = BinaryPrimitives.ReadInt32LittleEndian(hdr[24..28]);
        int importCount = BinaryPrimitives.ReadInt32LittleEndian(hdr[28..32]);
        int importOffset = BinaryPrimitives.ReadInt32LittleEndian(hdr[32..36]);

        // Skip GUID (16 bytes at 36..52), read generation count at 52..56
        int genCount = BinaryPrimitives.ReadInt32LittleEndian(hdr[52..56]);
        _virtualStart = 56 + genCount * 8;

        if ((PackageFlags & FlagCompressed) != 0)
        {
            int chunkCount = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(_virtualStart, 4));
            if (chunkCount <= 0 || _virtualStart + 4 + chunkCount * 4 > _fileBytes.Length)
                throw new InvalidDataException($"Invalid compressed chunk table ({chunkCount}) in {FilePath}");
            _chunkOffsets = new int[chunkCount];
            for (int i = 0; i < chunkCount; i++)
                _chunkOffsets[i] = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(_virtualStart + 4 + i * 4, 4));
            var lastChunk = GetDecompressedChunk(chunkCount - 1);
            _virtualLimit = _virtualStart + (chunkCount - 1) * ChunkSize + lastChunk.Length;
        }
        else
        {
            _chunkOffsets = null;
            _virtualLimit = _fileBytes.Length;
        }

        // Read Name, Import, Export tables from the virtual stream
        var names = new List<string>(nameCount);
        var nameBytes = ReadVirtual(nameOffset, Math.Max(0, importOffset - nameOffset));
        var nr = new UnrealReader(nameBytes);
        for (int i = 0; i < nameCount; i++)
        {
            int len = nr.ReadCompactIndex();
            if (len <= 0 || len > 4096)
                throw new InvalidDataException($"Invalid name length {len} at index {i} in {FilePath}");
            string name = Encoding.Unicode.GetString(nr.ReadSpan(len * 2)).TrimEnd('\0');
            nr.Skip(8); // uint64 flags
            names.Add(name);
        }
        Names = names;

        var imports = new List<ImportEntry>(importCount);
        var importBytes = ReadVirtual(importOffset, Math.Max(0, exportOffset - importOffset));
        var ir = new UnrealReader(importBytes);
        for (int i = 0; i < importCount; i++)
        {
            string classPkg = ir.ReadFName(names);
            string className = ir.ReadFName(names);
            int outer = ir.ReadInt32();
            string name = ir.ReadFName(names);
            imports.Add(new ImportEntry(-(i + 1), classPkg, className, outer, name));
        }
        Imports = imports;

        var exports = new List<ExportEntry>(exportCount);
        // Export table extends from exportOffset to end of table; read a generous slice up to _virtualLimit
        int exportMaxLen = Math.Min(_virtualLimit - exportOffset, Math.Max(65536, exportCount * 64));
        var exportBytes = ReadVirtual(exportOffset, exportMaxLen);
        var er = new UnrealReader(exportBytes);
        for (int i = 0; i < exportCount; i++)
        {
            int classIdx = er.ReadCompactIndex();
            int superIdx = er.ReadCompactIndex();
            int outer = er.ReadInt32();
            _ = er.ReadInt32(); // unknown
            string name = er.ReadFName(names);
            uint flags = er.ReadUInt32();
            uint flags2 = er.ReadUInt32();
            int size = er.ReadCompactIndex();
            int offset = size > 0 ? er.ReadCompactIndex() : 0;
            _ = er.ReadInt32(); // unknown30
            exports.Add(new ExportEntry(i + 1, classIdx, superIdx, outer, name, flags, flags2, size, offset));
        }
        Exports = exports;
    }

    public byte[] ReadVirtual(int offset, int count)
    {
        if (count == 0) return Array.Empty<byte>();
        if (offset < 0 || count < 0 || offset + count > _virtualLimit)
            throw new InvalidDataException($"Virtual read out of range: off={offset}, count={count}, limit={_virtualLimit}");

        if (_chunkOffsets is null)
        {
            var raw = new byte[count];
            Buffer.BlockCopy(_fileBytes, offset, raw, 0, count);
            return raw;
        }

        var result = new byte[count];
        int written = 0;
        while (written < count)
        {
            int cur = offset + written;
            if (cur < _virtualStart)
            {
                int copy = Math.Min(_virtualStart - cur, count - written);
                Buffer.BlockCopy(_fileBytes, cur, result, written, copy);
                written += copy;
            }
            else
            {
                int rel = cur - _virtualStart;
                int chunkIdx = rel / ChunkSize;
                int within = rel % ChunkSize;
                var chunk = GetDecompressedChunk(chunkIdx);
                int copy = Math.Min(chunk.Length - within, count - written);
                if (copy <= 0)
                    throw new InvalidDataException($"Truncated chunk {chunkIdx} at virtual offset {cur}");
                Buffer.BlockCopy(chunk, within, result, written, copy);
                written += copy;
            }
        }
        return result;
    }

    private byte[] GetDecompressedChunk(int chunkIdx)
    {
        lock (_chunkLock)
        {
            if (_chunkCache.TryGetValue(chunkIdx, out var cached))
                return cached;
        }

        int physical = _chunkOffsets![chunkIdx];
        int compressedSize = BinaryPrimitives.ReadInt32LittleEndian(_fileBytes.AsSpan(physical, 4));
        using var ms = new MemoryStream(_fileBytes, physical + 4, compressedSize, writable: false);
        using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
        using var output = new MemoryStream(ChunkSize);
        zlib.CopyTo(output);
        var decoded = output.ToArray();

        lock (_chunkLock)
        {
            _chunkCache[chunkIdx] = decoded;
        }
        return decoded;
    }

    public byte[] GetPayload(ExportEntry export) => ReadVirtual(export.SerialOffset, export.SerialSize);
    public byte[] GetPayload(int exportRef) => GetPayload(Exports[exportRef - 1]);

    public ExportEntry? GetExport(int reference) =>
        reference > 0 && reference <= Exports.Count ? Exports[reference - 1] : null;

    public ImportEntry? GetImport(int reference) =>
        reference < 0 && -reference <= Imports.Count ? Imports[-reference - 1] : null;

    public string GetObjectName(int reference)
    {
        if (reference == 0) return "None";
        if (reference > 0 && reference <= Exports.Count) return Exports[reference - 1].Name;
        if (reference < 0 && -reference <= Imports.Count) return Imports[-reference - 1].Name;
        return $"<invalid:{reference}>";
    }

    public string GetClassName(ExportEntry export) =>
        export.ClassIndex == 0 ? "Class" : GetObjectName(export.ClassIndex);

    public string GetClassName(int reference)
    {
        if (reference == 0) return "None";
        if (reference > 0 && reference <= Exports.Count) return GetClassName(Exports[reference - 1]);
        if (reference < 0 && -reference <= Imports.Count) return Imports[-reference - 1].ClassName;
        return "Unknown";
    }

    public string GetFullName(int reference)
    {
        if (reference == 0) return "None";
        var parts = new List<string>(4);
        int cur = reference;
        for (int guard = 0; guard < 16 && cur != 0; guard++)
        {
            if (cur > 0 && cur <= Exports.Count)
            {
                var exp = Exports[cur - 1];
                parts.Add(exp.Name);
                cur = exp.Outer;
            }
            else if (cur < 0 && -cur <= Imports.Count)
            {
                var imp = Imports[-cur - 1];
                parts.Add(imp.Name);
                cur = imp.Outer;
            }
            else break;
        }
        parts.Reverse();
        return string.Join('.', parts);
    }

    public string GetOuterName(int reference)
    {
        if (reference > 0 && reference <= Exports.Count)
        {
            int outer = Exports[reference - 1].Outer;
            return outer == 0 ? PackageName : GetObjectName(outer);
        }
        if (reference < 0 && -reference <= Imports.Count)
        {
            int outer = Imports[-reference - 1].Outer;
            return outer == 0 ? PackageName : GetObjectName(outer);
        }
        return PackageName;
    }
}
