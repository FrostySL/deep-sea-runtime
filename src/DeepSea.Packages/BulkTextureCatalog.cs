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
            PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5 => bw * bh * 16,
            PackagePixelFormat.Rgba8 => width * height * 4,
            PackagePixelFormat.L8 or PackagePixelFormat.P8 => width * height,
            PackagePixelFormat.G16 => width * height * 2,
            _ => 0
        };
    }

    public static bool IsDxt(PackagePixelFormat format) =>
        format is PackagePixelFormat.Dxt1 or PackagePixelFormat.Dxt3 or PackagePixelFormat.Dxt5;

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

    public static DecodedTexture? TryDecode(
        UnrealPackage pkg,
        int textureRef,
        BulkTextureCatalog? originalBulk,
        BulkTextureCatalog? remasteredBulk)
    {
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

            // 2) Check Remastered HiRes Bulk Overlay first (reading its full .blk mip-chain directly!)
            if (remasteredBulk is not null)
            {
                var remEntry = remasteredBulk.Find(outerPkg, exp.Name);
                if (remEntry is not null && File.Exists(remEntry.BlkFilePath) &&
                    TryMatchScaledMipChain(format, width, height, remEntry.Size, out int rw, out int rh, out int rMip0) &&
                    (rw > width || rh > height))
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
            }

            // 3) If mip0 is stripped (or missing inline), fetch full-res mip chain from Original .blk!
            if ((mip0Stripped || bestInline is null) && originalBulk is not null)
            {
                var origEntry = originalBulk.Find(outerPkg, exp.Name);
                if (origEntry is not null && File.Exists(origEntry.BlkFilePath) && origEntry.Size >= expectedMip0)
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
