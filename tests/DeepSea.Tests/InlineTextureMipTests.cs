using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class InlineTextureMipTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        byte[] pixels = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
        // Two-byte compact count, followed by the payload and independent dimensions.
        byte[] compact = [0x40, 2, 0x11, 0x22, 0x40, 2, .. pixels, 8, 0, 0, 0];
        byte[] padded = [0, 0, 0, 0, 0, 0x40, 2, .. pixels, 8, 0, 0, 0];
        var mip = new UnrealReader(compact);
        var legacy = new UnrealReader(padded);
        byte[] empty = [0, 0, 0, 0, 1, 0, 0, 0, 0, 0];
        var stripped = new UnrealReader(empty);
        check("texture_mip_honors_lazy_end_for_inline_and_padded_arrays",
            TextureReader.ReadInlineMipData(ref mip, compact.Length - 4)?.SequenceEqual(pixels) == true &&
            mip.ReadInt32() == 8 &&
            TextureReader.ReadInlineMipData(ref legacy, padded.Length - 4)?.SequenceEqual(pixels) == true &&
            legacy.ReadInt32() == 8 && TextureReader.ReadInlineMipData(ref stripped, 6) is null && stripped.Position == 6, null);

        // Synthetic Remastered UV-layout compatibility checks (DXT1 + BGRA8).
        byte[] origDxt1 = BuildSyntheticDxt1Grid(8, 8, (x, y) => (x < 4 && y < 4) ? (ushort)0xF800 : (x >= 4 && y >= 4 ? (ushort)0x001F : (ushort)0x07E0));
        byte[] upscaledDxt1 = BuildSyntheticDxt1Grid(16, 16, (x, y) => (x < 8 && y < 8) ? (ushort)0xF800 : (x >= 8 && y >= 8 ? (ushort)0x001F : (ushort)0x07E0));
        byte[] repackedDxt1 = BuildSyntheticDxt1Grid(16, 16, (x, y) => (x >= 8 && y < 8) ? (ushort)0xF800 : (x < 8 && y >= 8 ? (ushort)0x001F : (ushort)0x07E0));
        byte[] flatDxt1 = BuildSyntheticDxt1Grid(16, 16, (_, _) => (ushort)0x8410);

        bool sameOk = TextureReader.IsRemasteredUvCompatible(PackagePixelFormat.Dxt1, 32, 32, origDxt1, 64, 64, upscaledDxt1, out double sameCorr);
        bool repackedOk = TextureReader.IsRemasteredUvCompatible(PackagePixelFormat.Dxt1, 32, 32, origDxt1, 64, 64, repackedDxt1, out double repackedCorr);
        bool flatOk = TextureReader.IsRemasteredUvCompatible(PackagePixelFormat.Dxt1, 32, 32, flatDxt1, 64, 64, flatDxt1, out double flatCorr);
        check("remastered_uv_check_accepts_same_atlas_and_rejects_repacked_dxt1",
            sameOk && sameCorr > 0.99 && !repackedOk && repackedCorr < 0.1 && flatOk && flatCorr >= 0.99,
            $"same={sameOk}({sameCorr:F3}) repacked={repackedOk}({repackedCorr:F3}) flat={flatOk}({flatCorr:F3})");

        byte[] origRgba = BuildSyntheticBgra(16, 16, (x, y) => x < 8 ? ((byte)220, (byte)40, (byte)30) : ((byte)30, (byte)40, (byte)220));
        byte[] sameRgba = BuildSyntheticBgra(32, 32, (x, y) => x < 16 ? ((byte)210, (byte)50, (byte)40) : ((byte)40, (byte)50, (byte)210));
        byte[] swappedRgba = BuildSyntheticBgra(32, 32, (x, y) => y < 16 ? ((byte)220, (byte)40, (byte)30) : ((byte)30, (byte)40, (byte)220));
        bool rgbaSame = TextureReader.IsRemasteredUvCompatible(PackagePixelFormat.Rgba8, 16, 16, origRgba, 32, 32, sameRgba, out double rgbaSameCorr);
        bool rgbaSwapped = TextureReader.IsRemasteredUvCompatible(PackagePixelFormat.Rgba8, 16, 16, origRgba, 32, 32, swappedRgba, out double rgbaSwappedCorr);
        check("remastered_uv_check_handles_bgra8",
            rgbaSame && rgbaSameCorr > 0.99 && !rgbaSwapped && rgbaSwappedCorr < 0.1,
            $"same={rgbaSame}({rgbaSameCorr:F3}) swapped={rgbaSwapped}({rgbaSwappedCorr:F3})");

        CheckNativeRemasteredBulk(check);
        CheckSharedTextureFallback(check);
    }

    private static void CheckNativeRemasteredBulk(Action<string, bool, string?> check)
    {
        var directory = Directory.CreateTempSubdirectory("deepsea-native-texture-");
        try
        {
            string packagePath = Path.Combine(directory.FullName, "Atlas.bsm");
            using var stream = new MemoryStream();
            using var properties = new BinaryWriter(stream);
            properties.Write(4);
            properties.Write(0);
            foreach (byte nameIndex in new byte[] { 5, 6 })
            {
                SingleExportPackageFixture.WriteName(properties, nameIndex);
                properties.Write((byte)0x22); // Four-byte integer.
                properties.Write(8);
            }
            SingleExportPackageFixture.WriteName(properties, 0);
            var remastered = SingleExportPackageFixture.Write(packagePath, 142, "Texture", stream.ToArray(), "USize", "VSize");
            var original = SingleExportPackageFixture.Write(packagePath, 141, "Texture", stream.ToArray(), "USize", "VSize");

            var blocks = BuildSyntheticDxt1Grid(2, 2, (x, y) => (ushort)(x == y ? 0xf800 : 0x07e0));
            var bulk = WriteCatalog(blocks);
            var decoded = TextureReader.TryDecode(remastered, 1, null, bulk, out bool rejected);
            check("native_remastered_bulk_matches_packaged_dimensions",
                decoded is { Width: 8, Height: 8, Origin: TextureDataOrigin.RemasteredBulk, HasFullMipChain: true } &&
                decoded.Data.AsSpan(0, blocks.Length).SequenceEqual(blocks) && !rejected,
                $"origin={decoded?.Origin.ToString() ?? "missing"} size={decoded?.Width}x{decoded?.Height}");
            check("original_package_ignores_equal_size_remastered_texture",
                TextureReader.TryDecode(original, 1, null, bulk) is null, null);
            check("native_remastered_bulk_rejects_mismatched_entry",
                TextureReader.TryDecode(remastered, 1, null, WriteCatalog([.. blocks, 0])) is null &&
                TextureReader.TryDecode(remastered, 1, null, WriteCatalog(new byte[128])) is null, null);
            check("native_remastered_bulk_rejects_another_packages_same_size_texture",
                TextureReader.TryDecode(remastered, 1, null, WriteCatalog(blocks, packageName: "Unrelated")) is null, null);

            RemasteredSceneryOverlayTests.WritePackage(packagePath, 142,
                ["None", "Core", "Class", "Texture", "Fixture", "USize", "VSize", "Package", "Garden", "Leaves"],
                [("Garden", -2, 0, 0, []), ("Leaves", -2, 0, 1, []), ("Fixture", -1, 0, 2, stream.ToArray())],
                [("Class", 0, "Texture"), ("Class", 0, "Package")]);
            var grouped = new UnrealPackage(packagePath);
            byte[] otherBlocks = BuildSyntheticDxt1Grid(2, 2, (_, _) => 0x001f);
            foreach (string owner in new[] { "Garden.Leaves", "Garden", "Atlas" })
            {
                var candidates = WriteCatalog(blocks, owner, other: ("Leaves", otherBlocks));
                var texture = TextureReader.TryDecode(grouped, 3, null, candidates);
                check($"native_remastered_group_uses_owner_{owner}", texture is { Origin: TextureDataOrigin.RemasteredBulk } &&
                    texture.Data.AsSpan(0, blocks.Length).SequenceEqual(blocks), null);
            }
            check("native_remastered_group_rejects_same_named_foreign_package",
                TextureReader.TryDecode(grouped, 3, null, WriteCatalog(otherBlocks, "Leaves")) is null, null);
            string standalonePath = Path.ChangeExtension(packagePath, ".u");
            File.Copy(packagePath, standalonePath);
            var standalone = new UnrealPackage(standalonePath);
            var local = TextureReader.TryDecode(standalone, 3, null, WriteCatalog(blocks, "Atlas", other: ("Garden", otherBlocks)));
            check("native_remastered_standalone_groups_keep_their_package_owner",
                local is { Origin: TextureDataOrigin.RemasteredBulk } && local.Data.AsSpan(0, blocks.Length).SequenceEqual(blocks) &&
                TextureReader.TryDecode(standalone, 3, null, WriteCatalog(otherBlocks, "Garden")) is null, null);

            var originalBulk = WriteCatalog(blocks, archiveName: "Original");
            var upscaled = BuildSyntheticDxt1Grid(4, 4, (x, y) => (ushort)(x / 2 == y / 2 ? 0xf800 : 0x07e0));
            var repacked = BuildSyntheticDxt1Grid(4, 4, (x, y) => (ushort)(x / 2 != y / 2 ? 0xf800 : 0x07e0));
            var compatible = TextureReader.TryDecode(original, 1, originalBulk, WriteCatalog(upscaled), out bool compatibleRejected);
            var fallback = TextureReader.TryDecode(original, 1, originalBulk, WriteCatalog(repacked), out bool repackedRejected);
            check("original_bulk_decode_keeps_uv_gate_for_same_name_hires_atlas",
                compatible is { Origin: TextureDataOrigin.RemasteredBulk, Width: 16 } && !compatibleRejected &&
                fallback is { Origin: TextureDataOrigin.OriginalBulk, Width: 8 } && repackedRejected &&
                fallback.Data.AsSpan(0, blocks.Length).SequenceEqual(blocks), null);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        BulkTextureCatalog WriteCatalog(byte[] blob, string packageName = "Atlas", string archiveName = "Remastered",
            (string Package, byte[] Bytes)? other = null)
        {
            string archive = archiveName + ".blk";
            string path = Path.Combine(directory.FullName, archiveName + ".bdc");
            using (var catalog = new BinaryWriter(File.Create(path)))
            using (var bytes = File.Create(Path.Combine(directory.FullName, archive)))
            {
                catalog.Write(new byte[13]);
                catalog.Write((byte)1); // Archive count.
                catalog.Write(0d);
                WriteString(archive);
                catalog.Write((byte)(other.HasValue ? 2 : 1));
                WriteEntry(packageName, blob);
                if (other is { } entry) WriteEntry(entry.Package, entry.Bytes);

                void WriteEntry(string owner, byte[] data)
                {
                    WriteString("Fixture");
                    WriteString(owner);
                    catalog.Write(0u); // Flags.
                    catalog.Write((uint)bytes.Position);
                    catalog.Write((uint)data.Length);
                    catalog.Write(new byte[8]);
                    bytes.Write(data);
                }

                void WriteString(string value)
                {
                    catalog.Write((byte)(value.Length + 1));
                    catalog.Write(System.Text.Encoding.Unicode.GetBytes(value + '\0'));
                }
            }
            return new(path);
        }
    }

    private static void CheckSharedTextureFallback(Action<string, bool, string?> check)
    {
        var materials = new Dictionary<int, ResolvedMaterial>
        {
            [1] = MaterialReader.Neutral(1, "Affected") with
                { AlbedoTextureRef = 5, NormalTextureRef = 6, SpecularMaskRef = 7, RimTextureRef = 9, GlossMaskRef = 10 },
            [2] = MaterialReader.Neutral(2, "Compatible") with { AlbedoTextureRef = 5, NormalTextureRef = 8, SpecularMaskRef = 7 },
            [3] = MaterialReader.Neutral(3, "AffectedAgain") with { AlbedoTextureRef = 5, NormalTextureRef = 6, GlossMaskRef = 10 },
        };
        var textures = new Dictionary<int, DecodedTexture>();
        foreach (int id in new[] { 5, 6, 7, 8, 9, 10 })
            textures[id] = new(id, $"Fixture.Texture{id}", PackagePixelFormat.Rgba8, 1, 1, [0, 0, 0, 255], false,
                id == 6 ? TextureDataOrigin.Inline : TextureDataOrigin.RemasteredBulk);

        BsmLevelLoader.ApplyRejectedMaterialTextureFallbacks(materials, textures, new HashSet<int> { 6 }, [10], 11,
            id => id == 10 ? null : textures[id] with { Origin = TextureDataOrigin.OriginalBulk });

        var affected = materials[1];
        var compatible = materials[2];
        check("remastered_shared_texture_fallback_keeps_each_material_coherent",
            textures[affected.AlbedoTextureRef].Origin == TextureDataOrigin.OriginalBulk &&
            textures[affected.NormalTextureRef].Origin == TextureDataOrigin.Inline &&
            textures[affected.SpecularMaskRef].Origin == TextureDataOrigin.OriginalBulk &&
            textures[compatible.AlbedoTextureRef].Origin == TextureDataOrigin.RemasteredBulk &&
            textures[compatible.NormalTextureRef].Origin == TextureDataOrigin.RemasteredBulk &&
            textures[compatible.SpecularMaskRef].Origin == TextureDataOrigin.RemasteredBulk,
            $"affected={Origins(affected)} compatible={Origins(compatible)}");
        check("remastered_original_fallback_keeps_projector_and_deduplicates_variants",
            textures[10].Origin == TextureDataOrigin.RemasteredBulk &&
            affected.GlossMaskRef > 10 && !textures.ContainsKey(affected.GlossMaskRef) &&
            materials[3].GlossMaskRef == affected.GlossMaskRef && materials[3].AlbedoTextureRef == affected.AlbedoTextureRef &&
            affected.RimTextureRef == 9 && textures[9].Origin == TextureDataOrigin.OriginalBulk &&
            textures.All(entry => entry.Key == entry.Value.ExportRef), null);

        string Origins(ResolvedMaterial material) =>
            $"{textures[material.AlbedoTextureRef].Origin}/{textures[material.NormalTextureRef].Origin}/{textures[material.SpecularMaskRef].Origin}";
    }

    private static byte[] BuildSyntheticDxt1Grid(int blocksX, int blocksY, Func<int, int, ushort> color565)
    {
        var data = new byte[blocksX * blocksY * 8];
        for (int y = 0; y < blocksY; y++)
        {
            for (int x = 0; x < blocksX; x++)
            {
                ushort c = color565(x, y);
                int off = (y * blocksX + x) * 8;
                BitConverter.TryWriteBytes(data.AsSpan(off, 2), c);
                BitConverter.TryWriteBytes(data.AsSpan(off + 2, 2), c);
            }
        }
        return data;
    }

    private static byte[] BuildSyntheticBgra(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var data = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = pixel(x, y);
                int off = (y * w + x) * 4;
                data[off + 0] = b;
                data[off + 1] = g;
                data[off + 2] = r;
                data[off + 3] = 255;
            }
        }
        return data;
    }
}
