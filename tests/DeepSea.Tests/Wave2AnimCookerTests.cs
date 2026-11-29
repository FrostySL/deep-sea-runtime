using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DeepSea.Core;

namespace DeepSea.Tests;

static class Wave2AnimCookerTests
{
    private const uint GlbMagic = 0x46546C67;
    private const uint JsonChunkType = 0x4E4F534A;
    private const uint BinChunkType = 0x004E4942;

    public static void Run(Action<string, bool, string?> check)
    {
        var directory = Directory.CreateTempSubdirectory("animation cooker ");
        try
        {
            TestTrimmer(directory.FullName, check);
            TestCatalog(directory.FullName, check);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void TestTrimmer(string directory, Action<string, bool, string?> check)
    {
        string configuration = typeof(Wave2AnimCookerTests).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string cooker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "tools", "DeepSea.AssetCooker", "bin", configuration, "net10.0", "DeepSea.AssetCooker.dll"));
        var sourcePath = Path.Combine(directory, "original.glb");
        var roleDir = Directory.CreateDirectory(Path.Combine(directory, "Fixture"));
        var trimmedPath = Path.Combine(roleDir.FullName, "trimmed.glb");
        WriteFixture(sourcePath);
        var sourceBytes = File.ReadAllBytes(sourcePath);

        var trim = RunCooker(cooker,
            "trim-glb", "--in", sourcePath, "--out", trimmedPath, "--clips", "move,Still");
        bool wroteTrimmed = trim.ExitCode == 0 && File.Exists(trimmedPath);
        check("wave2_glb_trim_cli", wroteTrimmed, trim.Output);
        if (!wroteTrimmed) return;

        var trimmedBytes = File.ReadAllBytes(trimmedPath);
        check("wave2_glb_trim_reduces_size_without_changing_source",
            trimmedBytes.Length < sourceBytes.Length / 10 && File.ReadAllBytes(sourcePath).AsSpan().SequenceEqual(sourceBytes),
            $"{sourceBytes.Length} to {trimmedBytes.Length} bytes");

        var original = ReadGlb(sourceBytes);
        var trimmed = ReadGlb(trimmedBytes);
        var names = trimmed.Root.GetProperty("animations").EnumerateArray()
            .Select(animation => animation.GetProperty("name").GetString());
        check("wave2_glb_trim_keeps_exact_clips", names.SequenceEqual(["Move", "Still"]), null);

        int byteLength = trimmed.Root.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32();
        var views = trimmed.Root.GetProperty("bufferViews");
        bool viewsAligned = views.EnumerateArray().All(view =>
        {
            int offset = GetByteOffset(view);
            int length = view.GetProperty("byteLength").GetInt32();
            return offset >= 0 && offset % 4 == 0 && offset + length <= byteLength;
        });
        check("wave2_glb_trim_writes_aligned_glb2",
            trimmed.AlignedChunks && viewsAligned && trimmed.Binary.Length - byteLength is >= 0 and <= 3 &&
            trimmed.Binary.AsSpan(byteLength).IndexOfAnyExcept((byte)0) < 0, null);

        var primitive = trimmed.Root.GetProperty("meshes")[0].GetProperty("primitives")[0];
        int inverseBindMatrices = trimmed.Root.GetProperty("skins")[0].GetProperty("inverseBindMatrices").GetInt32();
        var attributes = primitive.GetProperty("attributes");
        bool AccessorPreserved(int oldIndex, int newIndex)
        {
            var before = original.Root.GetProperty("accessors")[oldIndex];
            var after = trimmed.Root.GetProperty("accessors")[newIndex];
            return before.GetProperty("type").GetString() == after.GetProperty("type").GetString() &&
                before.GetProperty("count").GetInt32() == after.GetProperty("count").GetInt32() &&
                GetByteOffset(before) == GetByteOffset(after) &&
                ViewBytes(original, before.GetProperty("bufferView").GetInt32())
                    .SequenceEqual(ViewBytes(trimmed, after.GetProperty("bufferView").GetInt32()));
        }

        check("wave2_glb_trim_preserves_mesh_skin_and_animation_data",
            trimmed.Root.GetProperty("accessors").GetArrayLength() == 9 && views.GetArrayLength() == 11 &&
            AccessorPreserved(1, attributes.GetProperty("POSITION").GetInt32()) &&
            AccessorPreserved(3, primitive.GetProperty("indices").GetInt32()) &&
            AccessorPreserved(4, attributes.GetProperty("JOINTS_0").GetInt32()) &&
            AccessorPreserved(5, attributes.GetProperty("WEIGHTS_0").GetInt32()) &&
            AccessorPreserved(10, attributes.GetProperty("TEXCOORD_0").GetInt32()) &&
            AccessorPreserved(6, inverseBindMatrices) &&
            trimmed.Root.GetProperty("animations").EnumerateArray().All(animation =>
            {
                var sampler = animation.GetProperty("samplers")[0];
                return AccessorPreserved(7, sampler.GetProperty("input").GetInt32()) &&
                    AccessorPreserved(8, sampler.GetProperty("output").GetInt32());
            }), null);

        int target = primitive.GetProperty("targets")[0].GetProperty("POSITION").GetInt32();
        var sparse = trimmed.Root.GetProperty("accessors")[target].GetProperty("sparse");
        int sparseIndices = sparse.GetProperty("indices").GetProperty("bufferView").GetInt32();
        int sparseValues = sparse.GetProperty("values").GetProperty("bufferView").GetInt32();
        int image = trimmed.Root.GetProperty("images")[0].GetProperty("bufferView").GetInt32();
        check("wave2_glb_trim_preserves_sparse_and_image_views",
            ViewBytes(original, 12).SequenceEqual(ViewBytes(trimmed, sparseIndices)) &&
            ViewBytes(original, 10).SequenceEqual(ViewBytes(trimmed, sparseValues)) &&
            ViewBytes(original, 9).SequenceEqual(ViewBytes(trimmed, image)), null);

        string manifestPath = Path.Combine(directory, "manifest.json");
        const string relative = "Fixture/trimmed.glb";
        var listing = RunCooker(cooker, "list-packages", "--out", directory);
        check("wave2_scanner_lists_rigs_without_writing_manifest",
            listing.ExitCode == 0 && listing.Output.Contains(relative) && !File.Exists(manifestPath), listing.Output);

        var existing = new AnimationManifest([new("TestRig", "Still", relative, 9, false, "Idle")])
        {
            Rigs = [new(relative, "FixturePackage")]
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(existing));
        var cook = RunCooker(cooker, "cook-animations", "--out", directory);
        var catalog = AnimationCatalog.Load(manifestPath);
        var move = catalog.TryResolveNamedClip("Move");
        check("wave2_glb_trim_is_readable_by_clip_scanner",
            cook.ExitCode == 0 && catalog.Count == 2 &&
            move is { DurationSeconds: 2, HasRootMotion: true, GlbRelativePath: relative, Role: "MovingParts", Slot: "Walk" } &&
            catalog.TryResolveNamedClip("Still") is { DurationSeconds: 2, HasRootMotion: true, Role: "TestRig", Slot: "Idle" } &&
            catalog.TryResolveGlbPathForMesh("FixturePackage") == relative &&
            catalog.TryResolveNamedClip("MoveExtra") is null, cook.Output);

        string copyPath = Path.Combine(directory, "copy.glb");
        var copy = RunCooker(cooker,
            "trim-glb", "--in", sourcePath, "--out", copyPath, "--clips", "");
        check("wave2_glb_trim_empty_keep_list_copies_all",
            copy.ExitCode == 0 && File.Exists(copyPath) && File.ReadAllBytes(copyPath).AsSpan().SequenceEqual(sourceBytes),
            copy.Output);
    }

    private static void TestCatalog(string directory, Action<string, bool, string?> check)
    {
        string manifestPath = Path.Combine(directory, "catalog.json");
        AnimationClip[] doors =
        [
            new("Doors", "TestPanelOPEN_Long", "Doors/TestPanelAnim.glb", 1, false),
            new("Cutscene", "TestPanelOPEN", "Cutscene/TestPanelAnim.glb", 1, false),
            new("Doors", "SlidingPanelOpen", "Doors/SlidingPanel.glb", 1, false),
            new("Doors", "Open", "Doors/FrameAnim.glb", 1, false),
            new("Doors", "TestGateAnim_OPEN", "Doors/TestGateAnimMesh.glb", 1, false),
            new("Doors", "TestGateAnim_CLOSE", "Doors/TestGateAnimMesh.glb", 1, false),
            new("Splicer", "TestDoorOpen", "Splicer/VariantA.glb", 1, false)
        ];
        AnimationClip[] variants =
        [
            new("Splicer", "VariantARun", "Splicer/VariantA.glb", 1, false, "Run"),
            new("Splicer", "VariantAIdle", "Splicer/VariantA.glb", 1, false, "Idle"),
            new("Splicer", "VariantAHit", "Splicer/VariantA.glb", 1, false, "Hit"),
            new("Splicer", "VariantBRun", "Splicer/VariantBMesh.glb", 1, false, "Run"),
            new("Splicer", "VariantBIdle", "Splicer/VariantBMesh.glb", 1, false, "Idle"),
            new("Splicer", "VariantCRun", "Splicer/VariantCMesh.glb", 1, false, "Run"),
            new("Splicer", "VariantCIdle", "Splicer/VariantCMesh.glb", 1, false, "Idle"),
            new("BigDaddy", "HeavyRigRun", "BigDaddy/HeavyRigMesh.glb", 1, false, "Run")
        ];
        AnimationCatalog Load(AnimationClip[] clips)
        {
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(new AnimationManifest(clips)));
            return AnimationCatalog.Load(manifestPath);
        }

        var catalog = Load([.. doors, .. variants]);
        check("wave2_catalog_door_exact_then_prefix_in_door_roles",
            catalog.TryResolveDoorClip("testpanelopen")?.Role == "Cutscene" &&
            catalog.TryResolveDoorClip("SlidingPanelO")?.Name == "SlidingPanelOpen" &&
            catalog.TryResolveDoorClip("TestDoorOpen") is null, null);
        check("wave2_catalog_door_mesh_hint_open_and_close",
            catalog.TryResolveDoorClip("Open", "TestGateAnimMesh")?.Name == "TestGateAnim_OPEN" &&
            catalog.TryResolveDoorClip("Close", "TestGateAnimMesh")?.Name == "TestGateAnim_CLOSE" &&
            catalog.TryResolveDoorClip(null, "MissingDoorMesh") is null, null);

        var reversed = Load([.. variants.Reverse()]);
        int[] seeds = [0, 1, 2, -1, int.MinValue, int.MaxValue];
        string? Rig(AnimationCatalog source, EnemyAnimIntent intent, int seed) =>
            source.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, intent, seed)?.GlbRelativePath;
        check("wave2_catalog_enemy_variant_is_stable_across_intents_and_order",
            seeds.Select(seed => Rig(catalog, EnemyAnimIntent.Chase, seed)).Distinct().Count() == 3 &&
            seeds.All(seed =>
            {
                string? rig = Rig(catalog, EnemyAnimIntent.Chase, seed);
                return rig is not null && rig == Rig(catalog, EnemyAnimIntent.Idle, seed) &&
                    rig == Rig(reversed, EnemyAnimIntent.Chase, seed);
            }), null);

        var single = Load([variants[0]]);
        check("wave2_catalog_enemy_variant_falls_back_to_legacy_resolution",
            single.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, EnemyAnimIntent.Chase, int.MinValue) ==
                single.TryResolveEnemyClip(EnemyArchetype.Splicer, EnemyAnimIntent.Chase) &&
            catalog.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, EnemyAnimIntent.Hit, 1)?.Name == "VariantAHit" &&
            catalog.TryResolveEnemyVariantClip(EnemyArchetype.BigDaddy, EnemyAnimIntent.Chase, -1)?.Name == "HeavyRigRun" &&
            single.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, EnemyAnimIntent.Death, 0) is null, null);
    }

    private static (int ExitCode, string Output) RunCooker(string cooker, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(cooker);
        foreach (string arg in args) start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start AssetCooker.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"AssetCooker {args[0]} timed out.");
        }

        return (process.ExitCode, (output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult()).Trim());
    }

    private sealed record Glb(JsonElement Root, byte[] Binary, bool AlignedChunks);

    private static Glb ReadGlb(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes));
        bool header = reader.ReadUInt32() == GlbMagic;
        uint version = reader.ReadUInt32();
        uint length = reader.ReadUInt32();
        int jsonLength = reader.ReadInt32();
        uint jsonType = reader.ReadUInt32();
        byte[] json = reader.ReadBytes(jsonLength);
        int binLength = reader.ReadInt32();
        uint binType = reader.ReadUInt32();
        byte[] binary = reader.ReadBytes(binLength);
        int jsonEnd = json.AsSpan().LastIndexOf((byte)'}');
        bool aligned = header && version == 2 && length == bytes.Length &&
            jsonType == JsonChunkType && jsonLength % 4 == 0 && jsonEnd >= jsonLength - 4 &&
            json.AsSpan(jsonEnd + 1).IndexOfAnyExcept((byte)0x20) < 0 &&
            binType == BinChunkType && binLength % 4 == 0 && binary.Length == binLength &&
            reader.BaseStream.Position == bytes.Length;
        using var document = JsonDocument.Parse(json);
        return new(document.RootElement.Clone(), binary, aligned);
    }

    private static int GetByteOffset(JsonElement element) =>
        element.TryGetProperty("byteOffset", out var offset) ? offset.GetInt32() : 0;

    private static ReadOnlySpan<byte> ViewBytes(Glb glb, int index)
    {
        var view = glb.Root.GetProperty("bufferViews")[index];
        return glb.Binary.AsSpan(GetByteOffset(view), view.GetProperty("byteLength").GetInt32());
    }

    private static byte[] CreatePixelPng()
    {
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 1);
        header[8] = 8;  // Bits per channel
        header[9] = 2;  // RGB
        WriteChunk("IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write([0, 24, 80, 136]); // Unfiltered scanline with one blue pixel.
        WriteChunk("IDAT"u8, compressed.ToArray());
        WriteChunk("IEND"u8, []);
        return png.ToArray();

        void WriteChunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
        {
            Span<byte> field = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(field, (uint)data.Length);
            png.Write(field);
            int start = (int)png.Position;
            png.Write(name);
            png.Write(data);

            uint crc = uint.MaxValue;
            foreach (byte b in png.GetBuffer().AsSpan(start, name.Length + data.Length))
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
            }
            BinaryPrimitives.WriteUInt32BigEndian(field, ~crc);
            png.Write(field);
        }
    }

    private static void WriteFixture(string path)
    {
        const int discardedFrames = 150_000;
        using var binary = new MemoryStream();
        using var writer = new BinaryWriter(binary);
        List<object> views = [];

        void WriteView(Action write, int? target = null)
        {
            while (binary.Position % 4 != 0) writer.Write((byte)0);
            int offset = (int)binary.Position;
            write();
            int length = (int)binary.Position - offset;
            views.Add(target is int value
                ? new { buffer = 0, byteOffset = offset, byteLength = length, target = value }
                : new { buffer = 0, byteOffset = offset, byteLength = length });
        }

        void Floats(params float[] values)
        {
            foreach (float value in values) writer.Write(value);
        }

        WriteView(() =>
        {
            for (int i = 0; i < discardedFrames; i++) writer.Write((float)i);
        });
        WriteView(() => writer.Write(new byte[discardedFrames * 3 * sizeof(float)]));
        WriteView(() =>
        {
            writer.Write(0x12345678); // Nonzero offset within the position accessor's view.
            Floats(0, 0, 0, 1, 0, 0, 0, 1, 0);
        }, target: 34962);
        WriteView(() =>
        {
            for (ushort index = 0; index < 3; index++) writer.Write(index);
        }, target: 34963);
        WriteView(() => writer.Write(new byte[12]), target: 34962);
        WriteView(() => writer.Write(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0 }), target: 34962);
        WriteView(() => Floats(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1));
        WriteView(() => Floats(0, 2));
        WriteView(() => Floats(0, 0, 0, 1, 2, 3));
        WriteView(() => writer.Write(CreatePixelPng()));
        WriteView(() => Floats(0, 0, 0.5f));
        WriteView(() => Floats(0, 0, 1, 0, 0, 1), target: 34962);
        WriteView(() => writer.Write((byte)1));
        long byteLength = binary.Length;
        while (binary.Position % 4 != 0) writer.Write((byte)0);

        var json = Encoding.UTF8.GetBytes($$$$"""
        {
          "asset": {"version": "2.0", "extras": {"rootMotionNode": 1}},
          "buffers": [{"byteLength": {{{{byteLength}}}}}],
          "bufferViews": {{{{JsonSerializer.Serialize(views)}}}},
          "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": {{{{discardedFrames}}}}, "type": "SCALAR", "min": [0], "max": [{{{{discardedFrames - 1}}}}]},
            {"bufferView": 2, "byteOffset": 4, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [1,1,0]},
            {"bufferView": 1, "componentType": 5126, "count": {{{{discardedFrames}}}}, "type": "VEC3"},
            {"bufferView": 3, "componentType": 5123, "count": 3, "type": "SCALAR"},
            {"bufferView": 4, "componentType": 5121, "count": 3, "type": "VEC4"},
            {"bufferView": 5, "componentType": 5121, "normalized": true, "count": 3, "type": "VEC4"},
            {"bufferView": 6, "componentType": 5126, "count": 1, "type": "MAT4"},
            {"bufferView": 7, "componentType": 5126, "count": 2, "type": "SCALAR", "min": [0], "max": [2]},
            {"bufferView": 8, "componentType": 5126, "count": 2, "type": "VEC3"},
            {"componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [0,0,0.5],
             "sparse": {"count": 1, "indices": {"bufferView": 12, "componentType": 5121}, "values": {"bufferView": 10}}},
            {"bufferView": 11, "componentType": 5126, "count": 3, "type": "VEC2"}
          ],
          "scene": 0,
          "scenes": [{"nodes": [0,1]}],
          "nodes": [{"mesh": 0, "skin": 0}, {"name": "Joint"}],
          "skins": [{"joints": [1], "inverseBindMatrices": 6}],
          "meshes": [{"primitives": [{"attributes": {"POSITION": 1, "JOINTS_0": 4, "WEIGHTS_0": 5, "TEXCOORD_0": 10}, "indices": 3,
             "material": 0, "targets": [{"POSITION": 9}]}]}],
          "materials": [{"pbrMetallicRoughness": {"metallicRoughnessTexture": {"index": 0}}}],
          "textures": [{"source": 0}],
          "images": [{"bufferView": 9, "mimeType": "image/png"}],
          "animations": [
            {"name": "Move", "extras": {"role": "MovingParts", "slot": "Walk"}, "samplers": [{"input": 7, "output": 8}], "channels": [{"sampler": 0, "target": {"node": 1, "path": "translation"}}]},
            {"name": "MoveExtra", "samplers": [{"input": 0, "output": 2}], "channels": [{"sampler": 0, "target": {"node": 1, "path": "translation"}}]},
            {"name": "Still", "samplers": [{"input": 7, "output": 8}], "channels": [{"sampler": 0, "target": {"node": 1, "path": "translation"}}]}
          ]
        }
        """);
        int jsonPadding = (4 - json.Length % 4) % 4;
        using var output = new BinaryWriter(File.Create(path));
        output.Write(GlbMagic);
        output.Write(2u);
        output.Write((uint)(28 + json.Length + jsonPadding + binary.Length));
        output.Write(json.Length + jsonPadding);
        output.Write(JsonChunkType);
        output.Write(json);
        for (int i = 0; i < jsonPadding; i++) output.Write((byte)0x20);
        output.Write((int)binary.Length);
        output.Write(BinChunkType);
        output.Write(binary.ToArray());
    }
}
