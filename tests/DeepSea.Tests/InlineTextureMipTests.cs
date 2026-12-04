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
