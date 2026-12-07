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
    Bc5 = 12, // 3Dc two-channel normal maps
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
            PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Bc5 => bw * bh * 16,
            PackagePixelFormat.Rgba8 => width * height * 4,
            PackagePixelFormat.L8 or PackagePixelFormat.P8 => width * height,
            PackagePixelFormat.G16 => width * height * 2,
            _ => 0
        };
    }

    public static bool IsDxt(PackagePixelFormat format) =>
        format is PackagePixelFormat.Dxt1 or PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Bc5;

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
    /// with ZERO CPU DXT decompression! Any tiny missing tail mips (&lt;=64px) are stitched from inline mips or
    /// filled from the last valid 4x4 DXT block.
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

        while (true)
        {
            int mipSize = CalculateMipByteSize(format, cw, ch);
            if (srcPos + mipSize <= topChain.Length)
            {
                topChain.Slice(srcPos, mipSize).CopyTo(output.AsSpan(dstPos, mipSize));
                lastValidMipStart = dstPos;
                lastValidMipLen = mipSize;
                srcPos += mipSize;
            }
            else if (inlineMips is not null &&
                     inlineMips.TryGetValue((cw, ch), out var inlineData) &&
                     inlineData.Length == mipSize)
            {
                inlineData.CopyTo(output, dstPos);
                lastValidMipStart = dstPos;
                lastValidMipLen = mipSize;
            }
            else if (lastValidMipLen >= blockBytes)
            {
                // Replicate representative 4x4 DXT block from the middle of the smallest valid mip
                int sampleBlockIdx = (lastValidMipLen / blockBytes) / 2;
                int sampleOffset = lastValidMipStart + sampleBlockIdx * blockBytes;
                var block = output.AsSpan(sampleOffset, blockBytes);
                for (int off = 0; off < mipSize; off += blockBytes)
                    block.CopyTo(output.AsSpan(dstPos + off, blockBytes));
            }

            dstPos += mipSize;
            if (cw <= 1 && ch <= 1) break;
            cw = Math.Max(1, cw / 2);
            ch = Math.Max(1, ch / 2);
        }

        return output;
    }

    /// <summary>
    /// Verifies if a Remastered bulk blob's exact byte length matches a clean mip-chain at 2x or 4x scale
    /// of the Original texture's dimensions and pixel format.
    /// </summary>
    public static bool TryMatchScaledMipChain(PackagePixelFormat format, int origW, int origH, uint bulkSize, out int remW, out int remH, out int mip0Bytes)
    {
        remW = remH = mip0Bytes = 0;
        if (origW <= 0 || origH <= 0 || bulkSize == 0) return false;
        if (format is not (PackagePixelFormat.Dxt1 or PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 or PackagePixelFormat.Rgba8))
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
                int off = (y * gw + x) * blockBytes + colorOffset;
                ushort c0 = BitConverter.ToUInt16(mip.Slice(off, 2));
                ushort c1 = BitConverter.ToUInt16(mip.Slice(off + 2, 2));
                int dst = (y * gw + x) * 3;
                rgb[dst + 0] = (byte)((((c0 >> 11) & 31) + ((c1 >> 11) & 31)) * 255 / 62);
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

            BulkEntry? origEntry = originalBulk?.Find(outerPkg, exp.Name);

            // 2) Check Remastered HiRes Bulk Overlay first, verifying UV-layout compatibility before reading full bulk data.
            if (remasteredBulk is not null)
            {
                var remEntry = remasteredBulk.Find(outerPkg, exp.Name);
                if (remEntry is not null && File.Exists(remEntry.BlkFilePath) &&
                    TryMatchScaledMipChain(format, width, height, remEntry.Size, out int rw, out int rh, out int rMip0) &&
                    (rw > width || rh > height))
                {
                    if (CheckRemasteredBulkUvCompatibility(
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
