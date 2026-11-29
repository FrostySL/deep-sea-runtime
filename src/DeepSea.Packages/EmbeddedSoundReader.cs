using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace DeepSea.Packages;

public enum EmbeddedAudioFormat { Unknown, Mp3, Wav, Ogg }

public sealed record EmbeddedSoundEntry(
    int ExportRef, string Name, string FullName, string OuterName, string SourcePackagePath, bool IsLocalizedVoice);

public sealed record DecodedEmbeddedSound(
    string Name, string FullName, EmbeddedAudioFormat Format, byte[] AudioBytes,
    int SampleRateHz, int Channels, float DurationSeconds);

/// <summary>Reads audio embedded in BioShock UE 141/56 Sound exports.</summary>
public static class EmbeddedSoundReader
{
    private readonly record struct AudioInfo(
        EmbeddedAudioFormat Format, int Length, int SampleRate, int Channels, float Duration);

    private readonly record struct MpegFrame(
        int Version, int Layer, int SampleRate, int Channels, int Bytes, int Samples);

    // MPEG audio frame headers encode the bitrate (kbit/s) and sample rate (Hz) as indices.
    // ISO/IEC 11172-3 defines the MPEG-1 values. ISO/IEC 13818-3 defines the MPEG-2 extension.
    // https://www.iso.org/standard/22412.html and https://www.iso.org/standard/26797.html
    private static readonly int[] Mpeg1Layer1Rates = [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448];
    private static readonly int[] Mpeg1Layer2Rates = [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
    private static readonly int[] Mpeg1Layer3Rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] LowVersionLayer1Rates = [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256];
    private static readonly int[] LowVersionLayer23Rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] Mpeg1SampleRates = [44100, 48000, 32000];
    private static readonly uint[] OggCrcTable = BuildOggCrcTable();

    public static DecodedEmbeddedSound? TryRead(UnrealPackage package, int exportRef)
    {
        if (package.GetExport(exportRef) is not { SerialSize: > 0 } export ||
            !package.GetClassName(export).Equals("Sound", StringComparison.OrdinalIgnoreCase))
            return null;

        byte[] payload;
        try
        {
            payload = package.GetPayload(export);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            return null;
        }

        // Object properties are optional. A damaged or nonstandard prefix can still
        // contain a complete native block or a recognizable audio stream.
        int propertyEnd = 0;
        if (payload.Length >= 8 && BinaryPrimitives.ReadInt32LittleEndian(payload) == 4)
        {
            try
            {
                PropertyReader.ReadObjectProperties(package, export, out propertyEnd);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                propertyEnd = 0;
            }
        }

        if (propertyEnd >= payload.Length)
            propertyEnd = 0;

        if (!TryReadNativeBlock(package, payload, propertyEnd, out int offset, out var audio) &&
            !TryScanAudio(payload, propertyEnd, out offset, out audio))
            return null;

        return new(export.Name, package.GetFullName(exportRef), audio.Format,
            payload.AsSpan(offset, audio.Length).ToArray(), audio.SampleRate, audio.Channels, audio.Duration);
    }

    private static bool TryReadNativeBlock(UnrealPackage package, byte[] payload, int start,
        out int audioOffset, out AudioInfo audio)
    {
        // UE 141/56 Sound stores the codec FName, two metadata words, and the byte
        // count twice (uint32 and CompactIndex), followed immediately by the audio.
        var reader = new UnrealReader(payload, start);
        try
        {
            string codec = reader.ReadFName(package.Names);
            if (codec.Equals("mp3", StringComparison.OrdinalIgnoreCase) ||
                codec.Equals("wav", StringComparison.OrdinalIgnoreCase) ||
                codec.Equals("ogg", StringComparison.OrdinalIgnoreCase))
            {
                reader.Skip(2 * sizeof(uint));
                if (TryReadLengthPair(payload, reader.Position, out audioOffset, out audio))
                    return true;
            }
        }
        catch (InvalidDataException)
        {
            // Some exports lack the codec header.
        }

        return TryReadLengthPair(payload, start, out audioOffset, out audio);
    }

    private static bool TryReadLengthPair(byte[] payload, int start, out int audioOffset, out AudioInfo audio)
    {
        audioOffset = 0;
        audio = default;
        if (payload.Length - start < sizeof(uint) + 1 + 4)
            return false;

        int length = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(start));
        int indexOffset = start + sizeof(uint);
        int indexBytes = payload.Length - indexOffset - length;
        if (length < 4 || indexBytes is < 1 or > 5)
            return false;

        int endOffset = indexOffset + indexBytes;
        // The slice prevents reading audio bytes as part of a malformed CompactIndex.
        var reader = new UnrealReader(payload.AsMemory(indexOffset, indexBytes));
        try
        {
            if (reader.ReadCompactIndex() != length || reader.Remaining != 0 ||
                (indexBytes == 5 && payload[endOffset - 1] > 0x0f))
                return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (!TryReadAudio(payload.AsSpan(endOffset), minimumMpegFrames: 1, out audio) || audio.Length != length)
            return false;

        audioOffset = endOffset;
        return true;
    }

    private static bool TryScanAudio(ReadOnlySpan<byte> payload, int start, out int offset, out AudioInfo audio)
    {
        for (offset = start; offset <= payload.Length - 4; offset++)
        {
            if (payload[offset] is (byte)'R' or (byte)'O' or (byte)'I' or 0xff &&
                TryReadAudio(payload[offset..], minimumMpegFrames: 2, out audio))
                return true;
        }

        audio = default;
        return false;
    }

    private static bool TryReadAudio(ReadOnlySpan<byte> data, int minimumMpegFrames, out AudioInfo audio)
    {
        audio = default;
        if (data.StartsWith("RIFF"u8))
            return TryReadWave(data, out audio);
        if (data.StartsWith("OggS"u8))
            return TryReadOgg(data, out audio);
        if (data.StartsWith("ID3"u8) || data.Length >= 2 && data[0] == 0xff && (data[1] & 0xe0) == 0xe0)
            return TryReadMpeg(data, minimumMpegFrames, out audio);
        return false;
    }

    private static bool TryReadMpeg(ReadOnlySpan<byte> data, int minimumFrames, out AudioInfo audio)
    {
        audio = default;
        int position = 0;
        while (data[position..].StartsWith("ID3"u8))
        {
            var tag = data[position..];
            if (tag.Length < 10 || tag[3] is < 2 or > 4 || tag[4] == 0xff ||
                ((tag[6] | tag[7] | tag[8] | tag[9]) & 0x80) != 0)
                return false;

            int size = (tag[6] << 21) | (tag[7] << 14) | (tag[8] << 7) | tag[9];
            int tagLength = 10 + size;
            if (tag[3] == 4 && (tag[5] & 0x10) != 0)
            {
                if (tagLength + 10 > tag.Length || !tag[tagLength..].StartsWith("3DI"u8))
                    return false;
                tagLength += 10;
            }
            if (tagLength > tag.Length)
                return false;
            position += tagLength;
        }

        if (!TryReadMpegFrame(data[position..], out var first))
            return false;

        long samples = 0;
        int frames = 0;
        while (TryReadMpegFrame(data[position..], out var frame) &&
               frame.Version == first.Version && frame.Layer == first.Layer &&
               frame.SampleRate == first.SampleRate && frame.Bytes <= data.Length - position)
        {
            frames++;
            samples += frame.Samples;
            position += frame.Bytes;
        }

        if (frames < minimumFrames)
            return false;

        if (data.Length - position == 128 && data[position..].StartsWith("TAG"u8))
            position = data.Length;

        audio = new(EmbeddedAudioFormat.Mp3, position, first.SampleRate,
            first.Channels, (float)((double)samples / first.SampleRate));
        return true;
    }

    private static bool TryReadMpegFrame(ReadOnlySpan<byte> data, out MpegFrame frame)
    {
        frame = default;
        if (data.Length < 4 || data[0] != 0xff || (data[1] & 0xe0) != 0xe0)
            return false;

        int version = (data[1] >> 3) & 3;
        int layer = 4 - ((data[1] >> 1) & 3);
        int bitrateIndex = data[2] >> 4;
        int sampleRateIndex = (data[2] >> 2) & 3;
        if (version == 1 || layer == 4 || bitrateIndex is 0 or 15 || sampleRateIndex == 3 ||
            (data[3] & 3) == 2)
            return false;

        // Version bits 00 denote the unofficial MPEG-2.5 extension with half the MPEG-2 sample rate.
        int sampleRate = Mpeg1SampleRates[sampleRateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        int[] rates = (version, layer) switch
        {
            (3, 1) => Mpeg1Layer1Rates,
            (3, 2) => Mpeg1Layer2Rates,
            (3, 3) => Mpeg1Layer3Rates,
            (_, 1) => LowVersionLayer1Rates,
            _ => LowVersionLayer23Rates,
        };
        int bitrate = rates[bitrateIndex] * 1000;
        int samples = layer switch
        {
            1 => 384,
            3 when version != 3 => 576,
            _ => 1152,
        };
        int padding = (data[2] >> 1) & 1;
        int bytes = layer == 1
            ? (12 * bitrate / sampleRate + padding) * 4
            : samples / 8 * bitrate / sampleRate + padding;
        int channels = (data[3] >> 6) == 3 ? 1 : 2;
        frame = new(version, layer, sampleRate, channels, bytes, samples);
        return true;
    }

    private static bool TryReadWave(ReadOnlySpan<byte> data, out AudioInfo audio)
    {
        audio = default;
        if (data.Length < 12 || !data[8..].StartsWith("WAVE"u8))
            return false;

        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (riffSize < 4 || riffSize > data.Length - 8)
            return false;

        int end = (int)riffSize + 8;
        int position = 12;
        int formatTag = 0;
        int channels = 0;
        int sampleRate = 0;
        int blockAlign = 0;
        uint bytesPerSecond = 0;
        uint factSamples = 0;
        long sampleBytes = 0;
        while (end - position >= 8)
        {
            var chunk = data[position..end];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long paddedSize = (long)size + (size & 1);
            if (paddedSize > chunk.Length - 8)
                return false;

            if (chunk.StartsWith("fmt "u8))
            {
                if (size < 16 || formatTag != 0)
                    return false;

                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(chunk[8..]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[10..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunk[12..]);
                bytesPerSecond = BinaryPrimitives.ReadUInt32LittleEndian(chunk[16..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(chunk[20..]);
            }
            else if (size >= 4 && chunk.StartsWith("fact"u8))
                factSamples = BinaryPrimitives.ReadUInt32LittleEndian(chunk[8..]);
            else if (chunk.StartsWith("data"u8))
                sampleBytes += size;

            position += 8 + (int)paddedSize;
        }

        if (position != end || formatTag == 0 || channels == 0 || sampleRate <= 0 ||
            bytesPerSecond == 0 || blockAlign == 0 || sampleBytes < blockAlign)
            return false;

        double duration = formatTag is 1 or 3
            ? (double)sampleBytes / blockAlign / sampleRate
            : factSamples > 0 ? (double)factSamples / sampleRate : (double)sampleBytes / bytesPerSecond;
        audio = new(EmbeddedAudioFormat.Wav, end, sampleRate, channels, (float)duration);
        return true;
    }

    private static bool TryReadOgg(ReadOnlySpan<byte> data, out AudioInfo audio)
    {
        audio = default;
        if (!TryReadOggPage(data, out int length, out var lacing, out var body) ||
            (data[5] & 0x07) != 0x02 || lacing.IsEmpty)
            return false;

        int channels;
        int sampleRate;
        int preSkip = 0;
        if (lacing[0] == 30 && body.StartsWith("\x01vorbis"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(body[7..]) == 0 && (body[29] & 1) != 0)
        {
            channels = body[11];
            sampleRate = BinaryPrimitives.ReadInt32LittleEndian(body[12..]);
        }
        else if (lacing[0] is >= 19 and < 255 && body.StartsWith("OpusHead"u8) && body[8] is > 0 and < 16)
        {
            channels = body[9];
            sampleRate = 48000; // Opus granule positions are always in 48 kHz units.
            preSkip = BinaryPrimitives.ReadUInt16LittleEndian(body[10..]);
        }
        else
            return false;

        if (channels == 0 || sampleRate <= 0)
            return false;

        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(data[18..]);
        int position = length;
        while (TryReadOggPage(data[position..], out length, out _, out _))
        {
            var page = data[position..];
            if (BinaryPrimitives.ReadUInt32LittleEndian(page[14..]) != serial ||
                BinaryPrimitives.ReadUInt32LittleEndian(page[18..]) != ++sequence ||
                (page[5] & 0x02) != 0)
                return false;

            position += length;
            if ((page[5] & 0x04) == 0)
                continue;

            long granule = BinaryPrimitives.ReadInt64LittleEndian(page[6..]);
            if (granule <= preSkip)
                return false;

            audio = new(EmbeddedAudioFormat.Ogg, position, sampleRate, channels,
                (float)((double)(granule - preSkip) / sampleRate));
            return true;
        }

        return false;
    }

    private static bool TryReadOggPage(ReadOnlySpan<byte> data, out int length,
        out ReadOnlySpan<byte> lacing, out ReadOnlySpan<byte> body)
    {
        length = 0;
        lacing = body = default;
        if (data.Length < 27 || !data.StartsWith("OggS"u8) || data[4] != 0 || (data[5] & 0xf8) != 0)
            return false;

        int headerLength = 27 + data[26];
        if (headerLength > data.Length)
            return false;

        lacing = data[27..headerLength];
        int bodyLength = 0;
        foreach (byte size in lacing)
            bodyLength += size;
        if (bodyLength > data.Length - headerLength)
            return false;

        length = headerLength + bodyLength;
        body = data.Slice(headerLength, bodyLength);
        uint crc = 0;
        for (int i = 0; i < length; i++)
        {
            byte value = i is >= 22 and < 26 ? (byte)0 : data[i];
            crc = (crc << 8) ^ OggCrcTable[(crc >> 24) ^ value];
        }
        return crc == BinaryPrimitives.ReadUInt32LittleEndian(data[22..]);
    }

    private static uint[] BuildOggCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i << 24;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc << 1) ^ ((crc & 0x80000000) != 0 ? 0x04c11db7u : 0);
            table[i] = crc;
        }
        return table;
    }
}

/// <summary>Indexes Sound export names and reads audio only when requested.</summary>
public sealed class EmbeddedSoundIndex
{
    private readonly Dictionary<string, UnrealPackage> _packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<EmbeddedSoundEntry>> _fullNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<EmbeddedSoundEntry>> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<EmbeddedSoundEntry>> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<EmbeddedSoundEntry>> _suffixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<EmbeddedSoundEntry> _entries = new();

    public void AddPackage(UnrealPackage pkg, bool isLocalizedVoice)
    {
        if (!_packages.TryAdd(pkg.FilePath, pkg))
            return;

        foreach (var export in pkg.Exports)
        {
            if (!pkg.GetClassName(export).Equals("Sound", StringComparison.OrdinalIgnoreCase))
                continue;

            var entry = new EmbeddedSoundEntry(export.Index, export.Name, pkg.GetFullName(export.Index),
                pkg.GetOuterName(export.Index), pkg.FilePath, isLocalizedVoice);
            _entries.Add(entry);
            Add(_fullNames, entry.FullName, entry);
            Add(_fullNames, pkg.PackageName + "." + entry.FullName, entry);
            Add(_names, entry.Name, entry);

            string alias = StripPrefix(entry.Name);
            if (alias.Length == 0)
                continue;

            Add(_aliases, alias, entry);
            string group = entry.FullName[..^entry.Name.Length];
            if (group.Length > 0)
                Add(_aliases, group + alias, entry);
            Add(_aliases, pkg.PackageName + "." + group + alias, entry);

            // A script tag can be the tail of a longer prefixed export name.
            // Index compound suffixes at underscore boundaries to avoid partial words.
            if (alias.Length != entry.Name.Length)
            {
                int separator = alias.LastIndexOf('_');
                for (int split = alias.IndexOf('_'); split >= 0 && split < separator; split = alias.IndexOf('_', split + 1))
                {
                    string suffix = alias[(split + 1)..];
                    Add(_suffixes, suffix, entry);
                    if (group.Length > 0)
                        Add(_suffixes, group + suffix, entry);
                    Add(_suffixes, pkg.PackageName + "." + group + suffix, entry);
                }
            }
        }
    }

    public void AddPackageFile(string path, bool isLocalizedVoice)
    {
        string fullPath = Path.GetFullPath(path);
        if (!_packages.ContainsKey(fullPath))
            AddPackage(new UnrealPackage(fullPath), isLocalizedVoice);
    }

    public EmbeddedSoundEntry? TryFindEntry(string key) => FindCandidates(key).FirstOrDefault();

    public bool TryLoad(string key, [NotNullWhen(true)] out DecodedEmbeddedSound? sound)
    {
        var tried = new HashSet<EmbeddedSoundEntry>();
        foreach (var entry in FindCandidates(key))
        {
            if (tried.Add(entry) &&
                EmbeddedSoundReader.TryRead(_packages[entry.SourcePackagePath], entry.ExportRef) is { } decoded)
            {
                sound = decoded;
                return true;
            }
        }

        sound = null;
        return false;
    }

    public IReadOnlyList<EmbeddedSoundEntry> FindByPrefixOrGroup(string groupOrPrefix)
    {
        string prefix = groupOrPrefix.Trim();
        if (prefix.Length == 0)
            return Array.Empty<EmbeddedSoundEntry>();

        return _entries.Where(entry =>
            entry.OuterName.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private IEnumerable<EmbeddedSoundEntry> FindCandidates(string key)
    {
        key = key.Trim();
        if (key.Length == 0)
            yield break;

        if (_fullNames.TryGetValue(key, out var fullNames))
            foreach (var entry in fullNames)
                yield return entry;

        if (_names.TryGetValue(key, out var names))
            foreach (var entry in names)
                yield return entry;

        int leaf = key.LastIndexOf('.') + 1;
        string alias = key[..leaf] + StripPrefix(key[leaf..]);
        if (_aliases.TryGetValue(alias, out var aliases))
            foreach (var entry in aliases)
                yield return entry;

        if (_suffixes.TryGetValue(alias, out var suffixes))
            foreach (var entry in suffixes)
                yield return entry;
    }

    private static string StripPrefix(string key)
    {
        if (key.StartsWith("vo_S_", StringComparison.OrdinalIgnoreCase))
            return key[5..];
        if (key.StartsWith("vo_", StringComparison.OrdinalIgnoreCase))
            return key[3..];
        if (key.StartsWith("scripted_", StringComparison.OrdinalIgnoreCase))
            return key[9..];
        return key;
    }

    private static void Add(Dictionary<string, List<EmbeddedSoundEntry>> index, string key, EmbeddedSoundEntry entry)
    {
        if (!index.TryGetValue(key, out var matches))
            index[key] = matches = new List<EmbeddedSoundEntry>();

        int firstMapEntry = entry.IsLocalizedVoice ? matches.FindIndex(match => !match.IsLocalizedVoice) : -1;
        if (firstMapEntry >= 0)
            matches.Insert(firstMapEntry, entry);
        else
            matches.Add(entry);
    }
}
