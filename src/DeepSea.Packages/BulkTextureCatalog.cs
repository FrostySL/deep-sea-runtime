namespace DeepSea.Packages;

public enum PackagePixelFormat : byte
{
    Unknown = 255,
    P8 = 0,
    Rgba7 = 1,
    Rgb16 = 2,
    Dxt1 = 3,
    Rgb8 = 4,
    Rgba8 = 5, // BGRA8 in UE2.5
    Dxt3 = 7,
    Dxt5 = 8,
    L8 = 9,
    G16 = 10,
    Dxt5n = 12, // Swizzled tangent-space normal map (BC3 blocks: A=X, G=Y, B=Z, R=0)
}

public enum TextureDataOrigin
{
    Inline,
    OriginalBulk,
    RemasteredBulk,
}

public sealed record BulkEntry(
    string BlkFilePath,
    string PackageName,
    string TextureName,
    uint Offset,
    uint Size);

public sealed record DecodedTexture(
    int ExportRef,
    string FullName,
    PackagePixelFormat Format,
    int Width,
    int Height,
    byte[] Data,
    bool HasFullMipChain,
    TextureDataOrigin Origin);

/// <summary>
/// Reads BioShock Catalog.bdc + .blk bulk texture archives for BOTH Original and Remastered,
/// enabling direct native DXT VRAM loading with automatic Remastered HiRes overlay.
/// </summary>
public sealed class BulkTextureCatalog
{
    private readonly Dictionary<(string Pkg, string Name), BulkEntry> _byPkgAndName = new(new PairComparer());
    private readonly Dictionary<string, BulkEntry> _byNameUnique = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ambiguousNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _archiveLengths = new();

    private sealed class PairComparer : IEqualityComparer<(string Pkg, string Name)>
    {
        public bool Equals((string Pkg, string Name) x, (string Pkg, string Name) y) =>
            string.Equals(x.Pkg, y.Pkg, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Pkg, string Name) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Pkg),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    public int EntryCount => _byPkgAndName.Count;
    internal IReadOnlyDictionary<string, long> RequiredArchiveLengths => _archiveLengths;
    public int BlkFileCount { get; }
    public string CatalogPath { get; }

    public BulkTextureCatalog(string catalogBdcPath)
    {
        CatalogPath = Path.GetFullPath(catalogBdcPath);
        string blkDir = Path.GetDirectoryName(CatalogPath)!;
        var bytes = File.ReadAllBytes(CatalogPath);
        var r = new UnrealReader(bytes);

        // Catalog.bdc header: 1 byte + double timestamp + uint32 (13 bytes)
        r.Skip(13);
        int fileCount = r.ReadCompactIndex();
        BlkFileCount = fileCount;

        for (int f = 0; f < fileCount; f++)
        {
            _ = r.ReadDouble(); // timestamp
            string blkName = r.ReadFString();
            string blkPath = Path.Combine(blkDir, blkName);
            int entryCount = r.ReadCompactIndex();
            long requiredLength = _archiveLengths.GetValueOrDefault(blkPath);

            for (int e = 0; e < entryCount; e++)
            {
                string texName = r.ReadFString();
                string pkgName = r.ReadFString();
                _ = r.ReadUInt32(); // flags/unk0
                uint offset = r.ReadUInt32();
                uint size1 = r.ReadUInt32();
                _ = r.ReadUInt32(); // size2
                _ = r.ReadUInt32(); // bulk index

                requiredLength = Math.Max(requiredLength, (long)offset + size1);

                var entry = new BulkEntry(blkPath, pkgName, texName, offset, size1);
                var key = (pkgName, texName);
                if (!_byPkgAndName.TryGetValue(key, out var existing) || entry.Size > existing.Size)
                    _byPkgAndName[key] = entry;

                if (_ambiguousNames.Contains(texName)) continue;
                if (_byNameUnique.TryGetValue(texName, out var prev))
                {
                    if (!string.Equals(prev.PackageName, pkgName, StringComparison.OrdinalIgnoreCase))
                    {
                        _byNameUnique.Remove(texName);
                        _ambiguousNames.Add(texName);
                    }
                    else if (entry.Size > prev.Size)
                    {
                        _byNameUnique[texName] = entry;
                    }
                }
                else
                {
                    _byNameUnique[texName] = entry;
                }
            }
            if (entryCount > 0) _archiveLengths[blkPath] = requiredLength;
        }
    }

    public BulkEntry? Find(string outerPackage, string textureName)
    {
        if (_byPkgAndName.TryGetValue((outerPackage, textureName), out var exact))
            return exact;
        if (_byNameUnique.TryGetValue(textureName, out var byName))
            return byName;
        return null;
    }

    // Baked maps can embed a logical package with its own groups. A group leaf
    // alone is not a package identity and can name an unrelated bulk archive entry.
    internal BulkEntry? FindNative(UnrealPackage package, ExportEntry texture)
    {
        if (texture.Outer != 0)
        {
            string path = package.GetFullName(texture.Outer);
            bool bakedMap = Path.GetExtension(package.FilePath).Equals(".bsm", StringComparison.OrdinalIgnoreCase);
            if (!bakedMap && !path.Equals(package.PackageName, StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith(package.PackageName + ".", StringComparison.OrdinalIgnoreCase))
                path = $"{package.PackageName}.{path}";
            if (_byPkgAndName.TryGetValue((path, texture.Name), out var entry))
                return entry;
            int separator = path.IndexOf('.');
            if (separator > 0 && _byPkgAndName.TryGetValue((path[..separator], texture.Name), out entry))
                return entry;
        }
        return _byPkgAndName.GetValueOrDefault((package.PackageName, texture.Name));
    }

    public static byte[] ReadSlice(BulkEntry entry, int byteCount)
    {
        using var fs = new FileStream(entry.BlkFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        fs.Seek(entry.Offset, SeekOrigin.Begin);
        var buf = new byte[byteCount];
        int total = 0;
        while (total < byteCount)
        {
            int read = fs.Read(buf, total, byteCount - total);
            if (read <= 0)
                throw new EndOfStreamException($"Unexpected EOF in {entry.BlkFilePath} at {entry.Offset + total}");
            total += read;
        }
        return buf;
    }
}

/// <summary>Decodes BioShock UTexture mips directly into raw DXT/RGBA bytes (with optional Remastered HiRes overlay).</summary>
public static class TextureReader
{
    public static int CalculateMipByteSize(PackagePixelFormat format, int width, int height)
    {
        int bw = Math.Max(1, (width + 3) / 4);
        int bh = Math.Max(1, (height + 3) / 4);
        return format switch
        {
            PackagePixelFormat.Dxt1 => bw * bh * 8,
            PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n => bw * bh * 16,
            PackagePixelFormat.Rgba8 => width * height * 4,
            PackagePixelFormat.L8 or PackagePixelFormat.P8 => width * height,
            PackagePixelFormat.G16 => width * height * 2,
            _ => 0
        };
    }

    public static bool IsDxt(PackagePixelFormat format) =>
        format is PackagePixelFormat.Dxt1 or PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n;

    // A native bulk entry can end after any whole mip, with the smaller mips stored inline.
    private static bool MatchesNativeMipChain(PackagePixelFormat format, int width, int height, uint bytes)
    {
        long size = CalculateMipByteSize(format, width, height);
        while (size < bytes && (width > 1 || height > 1))
        {
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            size += CalculateMipByteSize(format, width, height);
        }
        return size == bytes;
    }

    public static int CalculateFullMipChainSize(PackagePixelFormat format, int width, int height)
    {
        if (width <= 0 || height <= 0) return 0;
        int total = 0;
        int cw = width, ch = height;
        while (true)
        {
            int sz = CalculateMipByteSize(format, cw, ch);
            if (sz <= 0) return 0;
            total += sz;
            if (cw <= 1 && ch <= 1) break;
            cw = Math.Max(1, cw / 2);
            ch = Math.Max(1, ch / 2);
        }
        return total;
    }

    /// <summary>
    /// Builds a complete Godot-ready DXT mip chain from WxH down to 1x1 directly from raw .blk / inline mips
    /// with ZERO CPU decompression for present mips. Any missing tail mips are stitched from inline mips or
    /// spatially 2x2 box-downsampled from the previous valid mip so distant surfaces keep accurate texel colors.
    /// </summary>
    public static byte[] BuildCompleteDxtMipChain(
        PackagePixelFormat format,
        int width,
        int height,
        ReadOnlySpan<byte> topChain,
        IReadOnlyDictionary<(int W, int H), byte[]>? inlineMips = null)
    {
        int totalSize = CalculateFullMipChainSize(format, width, height);
        var output = new byte[totalSize];
        int blockBytes = format == PackagePixelFormat.Dxt1 ? 8 : 16;

        int srcPos = 0, dstPos = 0;
        int cw = width, ch = height;
        int lastValidMipStart = 0, lastValidMipLen = 0;
        int lastValidW = 0, lastValidH = 0;

        while (true)
        {
            int mipSize = CalculateMipByteSize(format, cw, ch);
            if (srcPos + mipSize <= topChain.Length)
            {
                topChain.Slice(srcPos, mipSize).CopyTo(output.AsSpan(dstPos, mipSize));
                lastValidMipStart = dstPos;
                lastValidMipLen = mipSize;
                lastValidW = cw;
                lastValidH = ch;
                srcPos += mipSize;
            }
            else if (inlineMips is not null &&
                     inlineMips.TryGetValue((cw, ch), out var inlineData) &&
                     inlineData.Length == mipSize)
            {
                inlineData.CopyTo(output, dstPos);
                lastValidMipStart = dstPos;
                lastValidMipLen = mipSize;
                lastValidW = cw;
                lastValidH = ch;
            }
            else if (lastValidMipLen >= blockBytes && lastValidW > 0 && lastValidH > 0)
            {
                DownsampleDxtMip(
                    format,
                    output.AsSpan(lastValidMipStart, lastValidMipLen), lastValidW, lastValidH,
                    output.AsSpan(dstPos, mipSize), cw, ch);
                lastValidMipStart = dstPos;
                lastValidMipLen = mipSize;
                lastValidW = cw;
                lastValidH = ch;
            }

            dstPos += mipSize;
            if (cw <= 1 && ch <= 1) break;
            cw = Math.Max(1, cw / 2);
            ch = Math.Max(1, ch / 2);
        }

        return output;
    }

    private static void DownsampleDxtMip(
        PackagePixelFormat format,
        ReadOnlySpan<byte> srcMip, int srcW, int srcH,
        Span<byte> dstMip, int dstW, int dstH)
    {
        var srcRgba = DecodeDxtMipRgba(format, srcMip, srcW, srcH);
        var dstRgba = new byte[dstW * dstH * 4];
        for (int y = 0; y < dstH; y++)
        {
            int sy0 = Math.Min(srcH - 1, y * 2);
            int sy1 = Math.Min(srcH - 1, sy0 + (srcH > 1 ? 1 : 0));
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = Math.Min(srcW - 1, x * 2);
                int sx1 = Math.Min(srcW - 1, sx0 + (srcW > 1 ? 1 : 0));
                int o00 = (sy0 * srcW + sx0) * 4;
                int o10 = (sy0 * srcW + sx1) * 4;
                int o01 = (sy1 * srcW + sx0) * 4;
                int o11 = (sy1 * srcW + sx1) * 4;
                int d = (y * dstW + x) * 4;
                dstRgba[d + 0] = (byte)((srcRgba[o00 + 0] + srcRgba[o10 + 0] + srcRgba[o01 + 0] + srcRgba[o11 + 0] + 2) >> 2);
                dstRgba[d + 1] = (byte)((srcRgba[o00 + 1] + srcRgba[o10 + 1] + srcRgba[o01 + 1] + srcRgba[o11 + 1] + 2) >> 2);
                dstRgba[d + 2] = (byte)((srcRgba[o00 + 2] + srcRgba[o10 + 2] + srcRgba[o01 + 2] + srcRgba[o11 + 2] + 2) >> 2);
                dstRgba[d + 3] = (byte)((srcRgba[o00 + 3] + srcRgba[o10 + 3] + srcRgba[o01 + 3] + srcRgba[o11 + 3] + 2) >> 2);
            }
        }
        EncodeDxtMipRgba(format, dstRgba, dstW, dstH, dstMip);
    }

    private static byte[] DecodeDxtMipRgba(PackagePixelFormat format, ReadOnlySpan<byte> mip, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        int bw = Math.Max(1, (width + 3) / 4);
        int bh = Math.Max(1, (height + 3) / 4);
        int blockBytes = format == PackagePixelFormat.Dxt1 ? 8 : 16;
        Span<byte> paletteR = stackalloc byte[4];
        Span<byte> paletteG = stackalloc byte[4];
        Span<byte> paletteB = stackalloc byte[4];
        Span<byte> paletteA = stackalloc byte[4];
        Span<byte> dxt5Alpha = stackalloc byte[8];

        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int off = (by * bw + bx) * blockBytes;
                if (off + blockBytes > mip.Length) continue;

                int colorOff = format == PackagePixelFormat.Dxt1 ? off : off + 8;
                ushort c0 = BitConverter.ToUInt16(mip.Slice(colorOff, 2));
                ushort c1 = BitConverter.ToUInt16(mip.Slice(colorOff + 2, 2));
                uint bits = BitConverter.ToUInt32(mip.Slice(colorOff + 4, 4));

                UnpackRgb565(c0, out paletteR[0], out paletteG[0], out paletteB[0]);
                UnpackRgb565(c1, out paletteR[1], out paletteG[1], out paletteB[1]);
                paletteA[0] = 255;
                paletteA[1] = 255;
                paletteA[2] = 255;

                if (format != PackagePixelFormat.Dxt1 || c0 > c1)
                {
                    paletteR[2] = (byte)((2 * paletteR[0] + paletteR[1] + 1) / 3);
                    paletteG[2] = (byte)((2 * paletteG[0] + paletteG[1] + 1) / 3);
                    paletteB[2] = (byte)((2 * paletteB[0] + paletteB[1] + 1) / 3);
                    paletteR[3] = (byte)((paletteR[0] + 2 * paletteR[1] + 1) / 3);
                    paletteG[3] = (byte)((paletteG[0] + 2 * paletteG[1] + 1) / 3);
                    paletteB[3] = (byte)((paletteB[0] + 2 * paletteB[1] + 1) / 3);
                    paletteA[3] = 255;
                }
                else
                {
                    paletteR[2] = (byte)((paletteR[0] + paletteR[1]) >> 1);
                    paletteG[2] = (byte)((paletteG[0] + paletteG[1]) >> 1);
                    paletteB[2] = (byte)((paletteB[0] + paletteB[1]) >> 1);
                    paletteR[3] = 0;
                    paletteG[3] = 0;
                    paletteB[3] = 0;
                    paletteA[3] = 0;
                }

                ulong alphaBits = 0;
                if (format is PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n)
                {
                    byte a0 = mip[off];
                    byte a1 = mip[off + 1];
                    dxt5Alpha[0] = a0;
                    dxt5Alpha[1] = a1;
                    if (a0 > a1)
                    {
                        for (int i = 1; i <= 6; i++)
                            dxt5Alpha[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
                    }
                    else
                    {
                        for (int i = 1; i <= 4; i++)
                            dxt5Alpha[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
                        dxt5Alpha[6] = 0;
                        dxt5Alpha[7] = 255;
                    }
                    for (int i = 0; i < 6; i++)
                        alphaBits |= (ulong)mip[off + 2 + i] << (8 * i);
                }

                for (int py = 0; py < 4; py++)
                {
                    int y = by * 4 + py;
                    if (y >= height) break;
                    for (int px = 0; px < 4; px++)
                    {
                        int x = bx * 4 + px;
                        if (x >= width) continue;
                        int pIdx = py * 4 + px;
                        int ci = (int)((bits >> (2 * pIdx)) & 3u);
                        byte alpha = format switch
                        {
                            PackagePixelFormat.Dxt3 => (byte)(((mip[off + (pIdx >> 1)] >> ((pIdx & 1) * 4)) & 0xF) * 17),
                            PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n => dxt5Alpha[(int)((alphaBits >> (3 * pIdx)) & 7ul)],
                            _ => paletteA[ci]
                        };
                        int dst = (y * width + x) * 4;
                        rgba[dst + 0] = paletteR[ci];
                        rgba[dst + 1] = paletteG[ci];
                        rgba[dst + 2] = paletteB[ci];
                        rgba[dst + 3] = alpha;
                    }
                }
            }
        }
        return rgba;
    }

    private static void EncodeDxtMipRgba(PackagePixelFormat format, ReadOnlySpan<byte> rgba, int width, int height, Span<byte> dstMip)
    {
        int bw = Math.Max(1, (width + 3) / 4);
        int bh = Math.Max(1, (height + 3) / 4);
        int blockBytes = format == PackagePixelFormat.Dxt1 ? 8 : 16;
        Span<byte> br = stackalloc byte[16];
        Span<byte> bg = stackalloc byte[16];
        Span<byte> bb = stackalloc byte[16];
        Span<byte> ba = stackalloc byte[16];
        Span<int> pr = stackalloc int[4];
        Span<int> pg = stackalloc int[4];
        Span<int> pb = stackalloc int[4];
        Span<int> ap = stackalloc int[8];

        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int off = (by * bw + bx) * blockBytes;
                if (off + blockBytes > dstMip.Length) continue;

                bool hasPunchThroughAlpha = false;
                byte minR = 255, minG = 255, minB = 255, minA = 255;
                byte maxR = 0, maxG = 0, maxB = 0, maxA = 0;

                for (int py = 0; py < 4; py++)
                {
                    int sy = Math.Min(height - 1, by * 4 + py);
                    for (int px = 0; px < 4; px++)
                    {
                        int sx = Math.Min(width - 1, bx * 4 + px);
                        int p = py * 4 + px;
                        int s = (sy * width + sx) * 4;
                        byte r = rgba[s + 0], g = rgba[s + 1], b = rgba[s + 2], a = rgba[s + 3];
                        br[p] = r; bg[p] = g; bb[p] = b; ba[p] = a;
                        if (a < minA) minA = a;
                        if (a > maxA) maxA = a;
                        if (format == PackagePixelFormat.Dxt1 && a < 128)
                        {
                            hasPunchThroughAlpha = true;
                            continue;
                        }
                        if (r < minR) minR = r; if (r > maxR) maxR = r;
                        if (g < minG) minG = g; if (g > maxG) maxG = g;
                        if (b < minB) minB = b; if (b > maxB) maxB = b;
                    }
                }

                if (minR > maxR) { minR = maxR = 0; minG = maxG = 0; minB = maxB = 0; }

                if (format == PackagePixelFormat.Dxt3)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        int aLo = (ba[i * 2] * 15 + 127) / 255;
                        int aHi = (ba[i * 2 + 1] * 15 + 127) / 255;
                        dstMip[off + i] = (byte)(aLo | (aHi << 4));
                    }
                }
                else if (format is PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n)
                {
                    byte a0 = maxA;
                    byte a1 = minA;
                    if (a0 == a1)
                    {
                        dstMip[off + 0] = a0;
                        dstMip[off + 1] = a1;
                        dstMip.Slice(off + 2, 6).Clear();
                    }
                    else
                    {
                        dstMip[off + 0] = a0;
                        dstMip[off + 1] = a1;
                        ap[0] = a0;
                        ap[1] = a1;
                        for (int i = 1; i <= 6; i++)
                            ap[i + 1] = ((7 - i) * a0 + i * a1 + 3) / 7;
                        ulong aBits = 0;
                        for (int p = 0; p < 16; p++)
                        {
                            int best = 0, bestErr = int.MaxValue;
                            int target = ba[p];
                            for (int i = 0; i < 8; i++)
                            {
                                int err = Math.Abs(target - ap[i]);
                                if (err < bestErr) { bestErr = err; best = i; }
                            }
                            aBits |= (ulong)best << (3 * p);
                        }
                        for (int i = 0; i < 6; i++)
                            dstMip[off + 2 + i] = (byte)((aBits >> (8 * i)) & 0xFFul);
                    }
                }

                ushort c0 = PackRgb565(maxR, maxG, maxB);
                ushort c1 = PackRgb565(minR, minG, minB);
                bool punchMode = format == PackagePixelFormat.Dxt1 && hasPunchThroughAlpha;
                if (punchMode)
                {
                    if (c0 > c1) (c0, c1) = (c1, c0);
                }
                else if (c0 < c1)
                {
                    (c0, c1) = (c1, c0);
                }
                else if (c0 == c1 && format == PackagePixelFormat.Dxt1)
                {
                    // Keep opaque 4-color mode when all pixels are identical by matching index 0.
                    punchMode = false;
                }

                UnpackRgb565(c0, out byte r0, out byte g0, out byte b0);
                UnpackRgb565(c1, out byte r1, out byte g1, out byte b1);
                pr[0] = r0; pg[0] = g0; pb[0] = b0;
                pr[1] = r1; pg[1] = g1; pb[1] = b1;
                int paletteCount;
                if (punchMode)
                {
                    pr[2] = (r0 + r1) >> 1; pg[2] = (g0 + g1) >> 1; pb[2] = (b0 + b1) >> 1;
                    paletteCount = 3;
                }
                else if (c0 > c1)
                {
                    pr[2] = (2 * r0 + r1 + 1) / 3; pg[2] = (2 * g0 + g1 + 1) / 3; pb[2] = (2 * b0 + b1 + 1) / 3;
                    pr[3] = (r0 + 2 * r1 + 1) / 3; pg[3] = (g0 + 2 * g1 + 1) / 3; pb[3] = (b0 + 2 * b1 + 1) / 3;
                    paletteCount = 4;
                }
                else
                {
                    paletteCount = 1;
                }

                uint cBits = 0;
                for (int p = 0; p < 16; p++)
                {
                    int best;
                    if (punchMode && ba[p] < 128)
                    {
                        best = 3;
                    }
                    else
                    {
                        best = 0;
                        int bestErr = int.MaxValue;
                        for (int i = 0; i < paletteCount; i++)
                        {
                            int dr = br[p] - pr[i];
                            int dg = bg[p] - pg[i];
                            int db = bb[p] - pb[i];
                            int err = dr * dr + dg * dg + db * db;
                            if (err < bestErr) { bestErr = err; best = i; }
                        }
                    }
                    cBits |= (uint)best << (2 * p);
                }

                int colorOff = format == PackagePixelFormat.Dxt1 ? off : off + 8;
                dstMip[colorOff + 0] = (byte)(c0 & 0xFF);
                dstMip[colorOff + 1] = (byte)(c0 >> 8);
                dstMip[colorOff + 2] = (byte)(c1 & 0xFF);
                dstMip[colorOff + 3] = (byte)(c1 >> 8);
                dstMip[colorOff + 4] = (byte)(cBits & 0xFF);
                dstMip[colorOff + 5] = (byte)((cBits >> 8) & 0xFF);
                dstMip[colorOff + 6] = (byte)((cBits >> 16) & 0xFF);
                dstMip[colorOff + 7] = (byte)((cBits >> 24) & 0xFF);
            }
        }
    }

    private static void UnpackRgb565(ushort c, out byte r, out byte g, out byte b)
    {
        int r5 = (c >> 11) & 31;
        int g6 = (c >> 5) & 63;
        int b5 = c & 31;
        r = (byte)((r5 << 3) | (r5 >> 2));
        g = (byte)((g6 << 2) | (g6 >> 4));
        b = (byte)((b5 << 3) | (b5 >> 2));
    }

    private static ushort PackRgb565(byte r, byte g, byte b) =>
        (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

    /// <summary>
    /// Verifies if a Remastered bulk blob's exact byte length matches a clean mip-chain at 2x or 4x scale
    /// of the Original texture's dimensions and pixel format.
    /// </summary>
    public static bool TryMatchScaledMipChain(PackagePixelFormat format, int origW, int origH, uint bulkSize, out int remW, out int remH, out int mip0Bytes)
    {
        remW = remH = mip0Bytes = 0;
        if (origW <= 0 || origH <= 0 || bulkSize == 0) return false;
        if (format is not (PackagePixelFormat.Dxt1 or PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Dxt5n or PackagePixelFormat.Rgba8))
            return false;

        foreach (int scale in new[] { 4, 2, 1 })
        {
            int w = origW * scale;
            int h = origH * scale;
            if (w > 4096 || h > 4096) continue;

            int first = CalculateMipByteSize(format, w, h);
            if (first <= 0 || first > bulkSize) continue;

            long sum = 0;
            int cw = w, ch = h;
            for (int mip = 0; mip < 14; mip++)
            {
                sum += CalculateMipByteSize(format, cw, ch);
                if (sum == bulkSize)
                {
                    remW = w;
                    remH = h;
                    mip0Bytes = first;
                    return true;
                }
                if (sum > bulkSize || (cw <= 4 && ch <= 4)) break;
                cw = Math.Max(1, cw / 2);
                ch = Math.Max(1, ch / 2);
            }
        }
        return false;
    }

    public const double RemasteredUvCorrelationThreshold = 0.40;

    /// <summary>
    /// Verifies that a Remastered bulk texture keeps the same UV layout as the 2007 texture
    /// by comparing per-channel structural correlation on a compact box-downsampled RGB grid.
    /// Rejects assets that BioShock Remastered re-modeled and re-UV-packed under the same name.
    /// </summary>
    public static bool IsRemasteredUvCompatible(
        PackagePixelFormat format,
        int origW,
        int origH,
        ReadOnlySpan<byte> origMip,
        int remW,
        int remH,
        ReadOnlySpan<byte> remMip,
        out double correlation)
    {
        correlation = 1.0;
        if (origW <= 0 || origH <= 0 || remW <= 0 || remH <= 0) return true;

        byte[] origGrid, remGrid;
        int ogw, ogh, rgw, rgh;
        if (IsDxt(format))
        {
            if (!TryDecodeDxtBlockGrid(format, origW, origH, origMip, out ogw, out ogh, out origGrid) ||
                !TryDecodeDxtBlockGrid(format, remW, remH, remMip, out rgw, out rgh, out remGrid))
                return true;
        }
        else if (format == PackagePixelFormat.Rgba8)
        {
            if (origMip.Length < origW * origH * 4 || remMip.Length < remW * remH * 4)
                return true;
            ogw = Math.Min(32, origW);
            ogh = Math.Min(32, origH);
            rgw = Math.Min(32, remW);
            rgh = Math.Min(32, remH);
            origGrid = DownsampleBgraToRgb(origMip, origW, origH, ogw, ogh);
            remGrid = DownsampleBgraToRgb(remMip, remW, remH, rgw, rgh);
        }
        else
        {
            return true;
        }

        int tw = Math.Min(32, Math.Min(ogw, rgw));
        int th = Math.Min(32, Math.Min(ogh, rgh));
        if (tw < 2 || th < 2) return true;

        var a = BoxDownsampleRgb(origGrid, ogw, ogh, tw, th);
        var b = BoxDownsampleRgb(remGrid, rgw, rgh, tw, th);
        correlation = ComputePerChannelCorrelation(a, b);
        return correlation >= RemasteredUvCorrelationThreshold;
    }

    private static bool TryFindTailMip(
        PackagePixelFormat format,
        int width,
        int height,
        uint totalBytes,
        out uint offset,
        out int tailW,
        out int tailH,
        out int tailBytes)
    {
        offset = 0;
        tailW = width;
        tailH = height;
        tailBytes = 0;
        long pos = 0;
        int cw = width, ch = height;
        for (int mip = 0; mip < 14; mip++)
        {
            int sz = CalculateMipByteSize(format, cw, ch);
            if (sz <= 0 || pos + sz > totalBytes) break;
            offset = (uint)pos;
            tailW = cw;
            tailH = ch;
            tailBytes = sz;
            pos += sz;
            if (cw <= 4 && ch <= 4) break;
            cw = Math.Max(1, cw / 2);
            ch = Math.Max(1, ch / 2);
        }
        return tailBytes > 0;
    }

    private static bool TryDecodeDxtBlockGrid(
        PackagePixelFormat format,
        int width,
        int height,
        ReadOnlySpan<byte> mip,
        out int gw,
        out int gh,
        out byte[] rgb)
    {
        gw = Math.Max(1, width / 4);
        gh = Math.Max(1, height / 4);
        int blockBytes = format == PackagePixelFormat.Dxt1 ? 8 : 16;
        int required = gw * gh * blockBytes;
        if (mip.Length < required)
        {
            rgb = [];
            return false;
        }

        int colorOffset = format == PackagePixelFormat.Dxt1 ? 0 : 8;
        rgb = new byte[gw * gh * 3];
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                int baseOff = (y * gw + x) * blockBytes;
                int off = baseOff + colorOffset;
                ushort c0 = BitConverter.ToUInt16(mip.Slice(off, 2));
                ushort c1 = BitConverter.ToUInt16(mip.Slice(off + 2, 2));
                int dst = (y * gw + x) * 3;
                rgb[dst + 0] = format == PackagePixelFormat.Dxt5n
                    ? (byte)((mip[baseOff] + mip[baseOff + 1]) >> 1)
                    : (byte)((((c0 >> 11) & 31) + ((c1 >> 11) & 31)) * 255 / 62);
                rgb[dst + 1] = (byte)((((c0 >> 5) & 63) + ((c1 >> 5) & 63)) * 255 / 126);
                rgb[dst + 2] = (byte)(((c0 & 31) + (c1 & 31)) * 255 / 62);
            }
        }
        return true;
    }

    private static byte[] DownsampleBgraToRgb(ReadOnlySpan<byte> bgra, int sw, int sh, int tw, int th)
    {
        var dst = new byte[tw * th * 3];
        for (int y = 0; y < th; y++)
        {
            int y0 = y * sh / th;
            int y1 = Math.Max(y0 + 1, (y + 1) * sh / th);
            for (int x = 0; x < tw; x++)
            {
                int x0 = x * sw / tw;
                int x1 = Math.Max(x0 + 1, (x + 1) * sw / tw);
                int r = 0, g = 0, b = 0, count = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int s = (sy * sw + sx) * 4;
                        b += bgra[s + 0];
                        g += bgra[s + 1];
                        r += bgra[s + 2];
                        count++;
                    }
                }
                int d = (y * tw + x) * 3;
                dst[d + 0] = (byte)(r / count);
                dst[d + 1] = (byte)(g / count);
                dst[d + 2] = (byte)(b / count);
            }
        }
        return dst;
    }

    private static byte[] BoxDownsampleRgb(byte[] src, int sw, int sh, int tw, int th)
    {
        if (sw == tw && sh == th) return src;
        var dst = new byte[tw * th * 3];
        for (int y = 0; y < th; y++)
        {
            int y0 = y * sh / th;
            int y1 = Math.Max(y0 + 1, (y + 1) * sh / th);
            for (int x = 0; x < tw; x++)
            {
                int x0 = x * sw / tw;
                int x1 = Math.Max(x0 + 1, (x + 1) * sw / tw);
                int r = 0, g = 0, b = 0, count = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int s = (sy * sw + sx) * 3;
                        r += src[s + 0];
                        g += src[s + 1];
                        b += src[s + 2];
                        count++;
                    }
                }
                int d = (y * tw + x) * 3;
                dst[d + 0] = (byte)(r / count);
                dst[d + 1] = (byte)(g / count);
                dst[d + 2] = (byte)(b / count);
            }
        }
        return dst;
    }

    private static double ComputePerChannelCorrelation(byte[] a, byte[] b)
    {
        int n = a.Length / 3;
        if (n <= 1) return 1.0;

        double weightedSum = 0;
        double weightSum = 0;
        for (int c = 0; c < 3; c++)
        {
            double ma = 0, mb = 0;
            for (int i = 0; i < n; i++)
            {
                ma += a[i * 3 + c];
                mb += b[i * 3 + c];
            }
            ma /= n;
            mb /= n;

            double num = 0, da = 0, db = 0;
            for (int i = 0; i < n; i++)
            {
                double xa = a[i * 3 + c] - ma;
                double xb = b[i * 3 + c] - mb;
                num += xa * xb;
                da += xa * xa;
                db += xb * xb;
            }
            double stdA = Math.Sqrt(da / n);
            double stdB = Math.Sqrt(db / n);
            double denom = Math.Sqrt(da * db);
            if (denom > 1e-3 && stdA > 2.0 && stdB > 2.0)
            {
                weightedSum += num;
                weightSum += denom;
            }
        }
        return weightSum > 1e-3 ? weightedSum / weightSum : 1.0;
    }

    private static bool CheckRemasteredBulkUvCompatibility(
        PackagePixelFormat format,
        int origW,
        int origH,
        int expectedOrigMip0,
        BulkEntry? origEntry,
        byte[]? bestInline,
        int bestInlineW,
        int bestInlineH,
        BulkEntry remEntry,
        int remW,
        int remH,
        int remMip0Bytes)
    {
        if (IsDxt(format))
        {
            if (!TryFindTailMip(format, remW, remH, remEntry.Size, out uint rOff, out int rtw, out int rth, out int rSz))
                return true;

            byte[]? origTail = null;
            int otw = 0, oth = 0;
            if (origEntry is not null && File.Exists(origEntry.BlkFilePath) && origEntry.Size >= expectedOrigMip0 &&
                TryFindTailMip(format, origW, origH, origEntry.Size, out uint oOff, out otw, out oth, out int oSz))
            {
                origTail = BulkTextureCatalog.ReadSlice(origEntry with { Offset = origEntry.Offset + oOff }, oSz);
            }
            else if (bestInline is not null && bestInlineW >= 8 && bestInlineH >= 8)
            {
                origTail = bestInline;
                otw = bestInlineW;
                oth = bestInlineH;
            }
            if (origTail is null) return true;

            var remTail = BulkTextureCatalog.ReadSlice(remEntry with { Offset = remEntry.Offset + rOff }, rSz);
            return IsRemasteredUvCompatible(format, otw, oth, origTail, rtw, rth, remTail, out _);
        }

        if (format == PackagePixelFormat.Rgba8)
        {
            byte[]? origMip0 = null;
            int ow = 0, oh = 0;
            if (origEntry is not null && File.Exists(origEntry.BlkFilePath) && origEntry.Size >= expectedOrigMip0)
            {
                origMip0 = BulkTextureCatalog.ReadSlice(origEntry, expectedOrigMip0);
                ow = origW;
                oh = origH;
            }
            else if (bestInline is not null && bestInlineW >= 4 && bestInlineH >= 4)
            {
                origMip0 = bestInline;
                ow = bestInlineW;
                oh = bestInlineH;
            }
            if (origMip0 is null) return true;

            var remMip0 = BulkTextureCatalog.ReadSlice(remEntry, remMip0Bytes);
            return IsRemasteredUvCompatible(format, ow, oh, origMip0, remW, remH, remMip0, out _);
        }

        return true;
    }

    public static DecodedTexture? TryDecode(
        UnrealPackage pkg,
        int textureRef,
        BulkTextureCatalog? originalBulk,
        BulkTextureCatalog? remasteredBulk) =>
        TryDecode(pkg, textureRef, originalBulk, remasteredBulk, out _);

    public static DecodedTexture? TryDecode(
        UnrealPackage pkg,
        int textureRef,
        BulkTextureCatalog? originalBulk,
        BulkTextureCatalog? remasteredBulk,
        out bool remasteredRejected)
    {
        remasteredRejected = false;
        var exp = pkg.GetExport(textureRef);
        if (exp is null || !string.Equals(pkg.GetClassName(exp), "Texture", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var props = PropertyReader.ReadObjectProperties(pkg, exp, out int nativeStart);
            var format = (PackagePixelFormat)props.GetInt("Format", (int)PackagePixelFormat.Dxt1);
            int width = props.GetInt("USize", 0);
            int height = props.GetInt("VSize", 0);
            string fullName = pkg.GetFullName(textureRef);
            string outerPkg = pkg.GetOuterName(textureRef);

            if (width <= 0 || height <= 0) return null;
            int expectedMip0 = CalculateMipByteSize(format, width, height);
            if (expectedMip0 <= 0) return null;

            // 1) Parse inline UTexture mip chain first (fast, in-memory) so tail mips are available for stitching
            var inlineMips = new Dictionary<(int W, int H), byte[]>();
            byte[]? bestInline = null;
            int bestW = 0, bestH = 0;
            bool mip0Stripped = false;

            var payload = pkg.GetPayload(exp);
            var r = new UnrealReader(payload, nativeStart);
            if (r.Remaining >= 17)
            {
                int va = r.ReadInt32(), vb = r.ReadInt32();
                if (va == 4 && vb == 1)
                {
                    _ = r.ReadUInt64(); // bulk data size hint
                    int mipCount = r.ReadCompactIndex();

                    for (int m = 0; m < mipCount && r.Remaining >= 22; m++)
                    {
                        int ma = r.ReadInt32(), mb = r.ReadInt32();
                        if (ma != 4 || mb != 2) break;
                        int lazyEnd = r.ReadInt32() - exp.SerialOffset;
                        _ = r.ReadInt32(); // zero
                        byte[]? data = ReadInlineMipData(ref r, lazyEnd);
                        int mw = r.ReadInt32();
                        int mh = r.ReadInt32();
                        _ = r.ReadByte(); // ubits
                        _ = r.ReadByte(); // vbits

                        if (m == 0 && data is null)
                            mip0Stripped = true;
                        if (data is not null && mw > 0 && mh > 0 &&
                            CalculateMipByteSize(format, mw, mh) == data.Length)
                        {
                            inlineMips[(mw, mh)] = data;
                            if (bestInline is null)
                            {
                                bestInline = data;
                                bestW = mw;
                                bestH = mh;
                            }
                        }
                    }
                }
            }

            bool nativeRemastered = pkg.Version >= 142;
            BulkEntry? origEntry = nativeRemastered ? null : originalBulk?.Find(outerPkg, exp.Name);

            // 2) Remastered packages already declare their native dimensions. A HiRes replacement
            // for a 2007 package also needs a larger resolution and a compatible UV layout.
            if (remasteredBulk is not null)
            {
                var remEntry = nativeRemastered ? remasteredBulk.FindNative(pkg, exp) : remasteredBulk.Find(outerPkg, exp.Name);
                int rw = width, rh = height, rMip0 = expectedMip0;
                if (remEntry is not null && File.Exists(remEntry.BlkFilePath) &&
                    (nativeRemastered ? MatchesNativeMipChain(format, width, height, remEntry.Size) :
                        TryMatchScaledMipChain(format, width, height, remEntry.Size, out rw, out rh, out rMip0) &&
                        (rw > width || rh > height)))
                {
                    if (nativeRemastered || CheckRemasteredBulkUvCompatibility(
                            format, width, height, expectedMip0, origEntry, bestInline, bestW, bestH, remEntry, rw, rh, rMip0))
                    {
                        if (IsDxt(format))
                        {
                            var bulkBlob = BulkTextureCatalog.ReadSlice(remEntry, (int)remEntry.Size);
                            var fullChain = BuildCompleteDxtMipChain(format, rw, rh, bulkBlob, inlineMips);
                            return new DecodedTexture(textureRef, fullName, format, rw, rh, fullChain, true, TextureDataOrigin.RemasteredBulk);
                        }
                        var remBytes = BulkTextureCatalog.ReadSlice(remEntry, rMip0);
                        return new DecodedTexture(textureRef, fullName, format, rw, rh, remBytes, false, TextureDataOrigin.RemasteredBulk);
                    }

                    remasteredRejected = true;
                }
            }

            // 3) If mip0 is stripped (or missing inline), fetch full-res mip chain from Original .blk!
            if ((mip0Stripped || bestInline is null) && origEntry is not null)
            {
                if (File.Exists(origEntry.BlkFilePath) && origEntry.Size >= expectedMip0)
                {
                    if (IsDxt(format))
                    {
                        int readLen = (int)Math.Min(origEntry.Size, (uint)CalculateFullMipChainSize(format, width, height));
                        var bulkBlob = BulkTextureCatalog.ReadSlice(origEntry, readLen);
                        var fullChain = BuildCompleteDxtMipChain(format, width, height, bulkBlob, inlineMips);
                        return new DecodedTexture(textureRef, fullName, format, width, height, fullChain, true, TextureDataOrigin.OriginalBulk);
                    }
                    var blkBytes = BulkTextureCatalog.ReadSlice(origEntry, expectedMip0);
                    return new DecodedTexture(textureRef, fullName, format, width, height, blkBytes, false, TextureDataOrigin.OriginalBulk);
                }
            }

            // 4) Inline texture (with full DXT mip chain stitched directly from inline mips!)
            if (bestInline is not null)
            {
                if (IsDxt(format))
                {
                    var fullChain = BuildCompleteDxtMipChain(format, bestW, bestH, bestInline, inlineMips);
                    return new DecodedTexture(textureRef, fullName, format, bestW, bestH, fullChain, true, TextureDataOrigin.Inline);
                }
                return new DecodedTexture(textureRef, fullName, format, bestW, bestH, bestInline, false, TextureDataOrigin.Inline);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads the byte array in a version 4/2 mip. The lazy end is relative to the export.</summary>
    public static byte[]? ReadInlineMipData(ref UnrealReader reader, int lazyEnd)
    {
        var padded = reader;
        padded.Skip(5);
        int count = padded.ReadCompactIndex();
        if (count < 0 || (long)padded.Position + count != lazyEnd)
        {
            // Some inline arrays omit one byte of padding. The serialized end points at the dimensions.
            var inline = reader;
            inline.Skip(4);
            int size = inline.ReadCompactIndex();
            if (size > 0 && size <= inline.Remaining && (long)inline.Position + size == lazyEnd)
            {
                reader = inline;
                return reader.ReadBytes(size);
            }
        }

        reader = padded;
        return count > 0 ? reader.ReadBytes(count) : null;
    }
}
