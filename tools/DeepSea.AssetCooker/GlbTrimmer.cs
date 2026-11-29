using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeepSea.AssetCooker;

internal sealed record GlbTrimResult(long SourceBytes, long OutputBytes, int SourceClipCount,
    int OutputClipCount, IReadOnlyList<string> KeptClipNames);

internal static class GlbTrimmer
{
    private const uint Magic = 0x46546C67;
    private const uint JsonType = 0x4E4F534A;
    private const uint BinaryType = 0x004E4942;

    public static GlbTrimResult Trim(string sourcePath, string destinationPath, IReadOnlyCollection<string>? keepClips)
    {
        if (keepClips is not { Count: > 0 })
            return TrimMatching(sourcePath, destinationPath, null);

        var names = new HashSet<string>(keepClips, StringComparer.OrdinalIgnoreCase);
        return TrimMatching(sourcePath, destinationPath, names.Contains);
    }

    public static GlbTrimResult TrimMatching(string sourcePath, string destinationPath, Predicate<string>? keepClip)
    {
        sourcePath = Path.GetFullPath(sourcePath);
        destinationPath = Path.GetFullPath(destinationPath);
        if (string.Equals(sourcePath, destinationPath, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("The input and output GLB paths must differ.");

        using var source = File.OpenRead(sourcePath);
        var (gltf, originalBinary, tailOffset) = ReadContainer(source);
        var animations = Objects(gltf["animations"]).ToArray();
        var selected = keepClip is null ? animations : animations
            .Where(animation => animation["name"]?.GetValue<string>() is string name && keepClip(name)).ToArray();
        string[] keptNames = selected.Select(animation => animation["name"]?.GetValue<string>())
            .OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();

        string destinationDirectory = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(destinationDirectory);
        string tempPath = Path.Combine(destinationDirectory, $".glb-trim-{Guid.NewGuid():N}.tmp");
        long outputBytes;
        try
        {
            using (var output = File.Open(tempPath, FileMode.CreateNew, FileAccess.Write))
            {
                if (selected.Length == animations.Length)
                {
                    source.Position = 0;
                    source.CopyTo(output);
                }
                else
                {
                    ReplaceArray(gltf, "animations", selected);
                    WriteTrimmed(source, output, gltf, originalBinary, tailOffset);
                }
                outputBytes = output.Length;
            }
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }

        return new(source.Length, outputBytes, animations.Length, selected.Length, keptNames);
    }

    private static (JsonObject Gltf, Chunk? Binary, long TailOffset) ReadContainer(Stream source)
    {
        using var reader = new BinaryReader(source, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic || reader.ReadUInt32() != 2 || reader.ReadUInt32() != source.Length)
            throw new InvalidDataException("Invalid GLB 2.0 header.");

        Chunk json = ReadChunk(reader);
        if (json.Type != JsonType || json.Length > int.MaxValue)
            throw new InvalidDataException("Invalid GLB JSON chunk.");
        var gltf = JsonNode.Parse(reader.ReadBytes((int)json.Length)) as JsonObject
            ?? throw new InvalidDataException("The GLB JSON root must be an object.");

        Chunk? binary = null;
        long tailOffset = source.Position;
        while (source.Position < source.Length)
        {
            Chunk chunk = ReadChunk(reader);
            if (chunk.Type == JsonType || (chunk.Type == BinaryType && chunk.Offset != json.End + 8))
                throw new InvalidDataException("GLB chunks are out of order.");
            if (chunk.Type == BinaryType)
            {
                binary = chunk;
                tailOffset = chunk.End;
            }
            source.Position = chunk.End;
        }
        return (gltf, binary, tailOffset);
    }

    private static Chunk ReadChunk(BinaryReader reader)
    {
        uint length = reader.ReadUInt32();
        uint type = reader.ReadUInt32();
        long offset = reader.BaseStream.Position;
        if (length % 4 != 0 || length > reader.BaseStream.Length - offset)
            throw new InvalidDataException("Invalid GLB chunk length or alignment.");
        return new(type, offset, length);
    }

    private static void WriteTrimmed(Stream source, Stream output, JsonObject gltf, Chunk? binary, long tailOffset)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        long binaryLength = binary?.Length ?? 0;
        var segments = new List<Segment>();
        bool compact = tailOffset == source.Length;
        if (compact)
        {
            CompactArray(gltf, "accessors", AccessorReferences(gltf));
            CompactArray(gltf, "bufferViews", BufferViewReferences(gltf));
            if (binary is { } original)
                binaryLength = PlanBinary(gltf, original.Length, segments);
        }

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(gltf);
        long paddedJsonLength = Align4(json.Length);
        long paddedBinaryLength = Align4(binaryLength);
        bool writeBinary = binary.HasValue && (!compact || binaryLength > 0);
        long tailLength = source.Length - tailOffset;
        long length = 12 + 8 + paddedJsonLength + (writeBinary ? 8 + paddedBinaryLength : 0) + tailLength;
        writer.Write(Magic);
        writer.Write(2u);
        writer.Write(checked((uint)length));
        writer.Write(checked((uint)paddedJsonLength));
        writer.Write(JsonType);
        writer.Write(json);
        WritePadding(writer, paddedJsonLength - json.Length, 0x20);

        var transferBuffer = new byte[64 * 1024];
        if (writeBinary)
        {
            Chunk original = binary!.Value;
            writer.Write(checked((uint)paddedBinaryLength));
            writer.Write(BinaryType);
            if (compact)
            {
                long written = 0;
                foreach (Segment segment in segments)
                {
                    WritePadding(writer, segment.NewOffset - written, 0);
                    CopyRange(source, output, original.Offset + segment.Offset, segment.Length, transferBuffer);
                    written = segment.NewOffset + segment.Length;
                }
                WritePadding(writer, paddedBinaryLength - written, 0);
            }
            else
            {
                // Vendor chunks may depend on the existing binary layout and table indices.
                CopyRange(source, output, original.Offset, original.Length, transferBuffer);
            }
        }
        CopyRange(source, output, tailOffset, tailLength, transferBuffer);
    }

    private static void CompactArray(JsonObject gltf, string property, IEnumerable<Reference> candidates)
    {
        var entries = gltf[property] as JsonArray;
        var references = candidates.Where(reference => reference.Owner?[reference.Key] is not null).ToArray();
        var used = new bool[entries?.Count ?? 0];
        foreach (Reference reference in references)
        {
            int index = reference.Owner![reference.Key]!.GetValue<int>();
            if ((uint)index >= (uint)used.Length)
                throw new InvalidDataException($"The GLB references a missing {property} entry at {index}.");
            used[index] = true;
        }

        var remappedIndices = new int[used.Length];
        var kept = new List<JsonNode?>();
        for (int i = 0; i < used.Length; i++)
        {
            if (!used[i]) continue;
            remappedIndices[i] = kept.Count;
            kept.Add(entries![i]);
        }
        foreach (Reference reference in references)
        {
            JsonObject owner = reference.Owner!;
            int index = owner[reference.Key]!.GetValue<int>();
            owner[reference.Key] = remappedIndices[index];
        }
        ReplaceArray(gltf, property, kept);
    }

    private static IEnumerable<Reference> AccessorReferences(JsonObject gltf)
    {
        foreach (JsonObject primitive in Primitives(gltf))
        {
            yield return new(primitive, "indices");
            foreach (Reference reference in Attributes(primitive["attributes"]))
                yield return reference;
            foreach (JsonObject target in Objects(primitive["targets"]))
                foreach (Reference reference in Attributes(target))
                    yield return reference;
        }
        foreach (JsonObject skin in Objects(gltf["skins"]))
            yield return new(skin, "inverseBindMatrices");
        foreach (JsonObject node in Objects(gltf["nodes"]))
            foreach (Reference reference in Attributes(node["extensions"]?["EXT_mesh_gpu_instancing"]?["attributes"]))
                yield return reference;
        foreach (JsonObject animation in Objects(gltf["animations"]))
            foreach (JsonObject sampler in Objects(animation["samplers"]))
            {
                yield return new(sampler, "input");
                yield return new(sampler, "output");
            }
    }

    private static IEnumerable<Reference> BufferViewReferences(JsonObject gltf)
    {
        foreach (JsonObject accessor in Objects(gltf["accessors"]))
        {
            yield return new(accessor, "bufferView");
            yield return new(accessor["sparse"]?["indices"] as JsonObject, "bufferView");
            yield return new(accessor["sparse"]?["values"] as JsonObject, "bufferView");
        }
        foreach (JsonObject image in Objects(gltf["images"]))
            yield return new(image, "bufferView");
        foreach (JsonObject primitive in Primitives(gltf))
            yield return new(primitive["extensions"]?["KHR_draco_mesh_compression"] as JsonObject, "bufferView");
        foreach (JsonObject table in Objects(gltf["extensions"]?["EXT_structural_metadata"]?["propertyTables"]))
        {
            if (table["properties"] is not JsonObject properties) continue;
            foreach (var (_, property) in properties)
            {
                yield return new(property as JsonObject, "values");
                yield return new(property as JsonObject, "arrayOffsets");
                yield return new(property as JsonObject, "stringOffsets");
            }
        }
    }

    private static long PlanBinary(JsonObject gltf, long chunkLength, List<Segment> segments)
    {
        var buffers = gltf["buffers"] as JsonArray;
        if (buffers is not { Count: > 0 } || buffers[0] is not JsonObject storedBuffer || storedBuffer["uri"] is not null)
            throw new InvalidDataException("The GLB BIN chunk has no matching buffer.");

        long sourceLength = storedBuffer["byteLength"]!.GetValue<long>();
        if (sourceLength < 0 || sourceLength > chunkLength || chunkLength - sourceLength > 3)
            throw new InvalidDataException("Invalid GLB buffer length.");

        var regions = Objects(gltf["bufferViews"]).SelectMany(BinaryRegions).ToArray();
        var newOffsets = new Dictionary<(long Offset, long Length), long>();
        long destLength = 0;
        foreach (JsonObject region in regions)
        {
            if (region["buffer"]!.GetValue<int>() != 0) continue;
            long byteOffset = region["byteOffset"]?.GetValue<long>() ?? 0;
            long byteLength = region["byteLength"]!.GetValue<long>();
            if (byteOffset < 0 || byteLength <= 0 || byteOffset > sourceLength - byteLength)
                throw new InvalidDataException("A GLB buffer view is outside its buffer.");

            if (!newOffsets.TryGetValue((byteOffset, byteLength), out long newOffset))
            {
                newOffset = Align4(destLength);
                destLength = newOffset + byteLength;
                newOffsets.Add((byteOffset, byteLength), newOffset);
                segments.Add(new(byteOffset, byteLength, newOffset));
            }
            region["byteOffset"] = newOffset;
        }

        if (destLength == 0)
        {
            buffers.RemoveAt(0);
            if (buffers.Count == 0) gltf.Remove("buffers");
            foreach (JsonObject region in regions)
                region["buffer"] = region["buffer"]!.GetValue<int>() - 1;
        }
        else
        {
            storedBuffer["byteLength"] = destLength;
        }
        return destLength;
    }

    private static IEnumerable<JsonObject> BinaryRegions(JsonObject view)
    {
        yield return view;
        if (view["extensions"]?["EXT_meshopt_compression"] is JsonObject extCompressed)
            yield return extCompressed;
        if (view["extensions"]?["KHR_meshopt_compression"] is JsonObject khrCompressed)
            yield return khrCompressed;
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];

    private static IEnumerable<JsonObject> Primitives(JsonObject gltf) =>
        Objects(gltf["meshes"]).SelectMany(mesh => Objects(mesh["primitives"]));

    private static IEnumerable<Reference> Attributes(JsonNode? node) =>
        node is JsonObject attributes ? attributes.Select(pair => new Reference(attributes, pair.Key)) : [];

    private static void ReplaceArray(JsonObject gltf, string property, IReadOnlyCollection<JsonNode?> kept)
    {
        if (kept.Count == 0)
        {
            gltf.Remove(property);
            return;
        }

        var array = (JsonArray)gltf[property]!;
        array.Clear();
        foreach (JsonNode? node in kept)
            array.Add(node);
    }

    private static long Align4(long length) => (length + 3) & ~3L;

    private static void WritePadding(BinaryWriter writer, long length, byte value)
    {
        for (int i = 0; i < length; i++)
            writer.Write(value);
    }

    private static void CopyRange(Stream source, Stream output, long offset, long length, byte[] buffer)
    {
        source.Position = offset;
        while (length > 0)
        {
            int count = (int)Math.Min(length, buffer.Length);
            source.ReadExactly(buffer.AsSpan(0, count));
            output.Write(buffer, 0, count);
            length -= count;
        }
    }

    private readonly record struct Reference(JsonObject? Owner, string Key);
    private readonly record struct Chunk(uint Type, long Offset, uint Length)
    {
        public long End => Offset + Length;
    }
    private readonly record struct Segment(long Offset, long Length, long NewOffset);
}
