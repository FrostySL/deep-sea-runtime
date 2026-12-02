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
    }
}
