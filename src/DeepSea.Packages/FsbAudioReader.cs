using System.Text;

namespace DeepSea.Packages;

public sealed record FsbSampleInfo(
    string BankPath,
    string BankName,
    string SampleName,
    long DataOffset,
    int CompressedBytes,
    int SampleCount,
    int SampleRate,
    int Channels,
    uint ModeFlags);

public sealed record DecodedPcmAudio(
    string SampleName,
    int SampleRate,
    int Channels,
    byte[] Pcm16Bytes);

/// <summary>
/// Indexes FSB3 sound banks and decodes their PCM and IMA-ADPCM samples on demand.
/// </summary>
public sealed class FsbAudioCatalog
{
    private const uint ModeFlagPcm8 = 0x00000008;
    private const uint ModeFlagPcm16 = 0x00000010;
    private const uint ModeFlagImaAdpcm = 0x00400000;

    // The index adjustments, quantizer steps and predictor update in StepIma implement section 6.2
    // of the IMA Digital Audio Recommended Practices, revision 3.00 (1992).
    // https://www.cs.columbia.edu/~hgs/audio/dvi/IMA_ADPCM.pdf
    private static readonly int[] ImaIndexTable =
    {
        -1, -1, -1, -1, 2, 4, 6, 8,
        -1, -1, -1, -1, 2, 4, 6, 8
    };

    private static readonly int[] ImaStepTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230,
        253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327,
        3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487,
        12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    };

    private readonly List<FsbSampleInfo> _samples = new(2048);
    private readonly Dictionary<string, FsbSampleInfo> _byNormalizedName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<FsbSampleInfo> Samples => _samples;
    public int BankCount { get; }

    public FsbAudioCatalog(string soundsDirectory)
    {
        if (!Directory.Exists(soundsDirectory)) return;

        int banks = 0;
        foreach (string path in Directory.EnumerateFiles(soundsDirectory, "*.fsb").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (TryIndexBank(path))
                banks++;
        }
        BankCount = banks;
    }

    private bool TryIndexBank(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: false);
            if (fs.Length < 24) return false;

            string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
            if (magic != "FSB3") return false;

            int numSamples = br.ReadInt32();
            int shdrSize = br.ReadInt32();
            _ = br.ReadInt32(); // dataSize
            _ = br.ReadUInt32(); // version (0x00030001)
            uint bankMode = br.ReadUInt32();

            long dataCursor = 24L + shdrSize;
            string bankName = Path.GetFileNameWithoutExtension(path);

            for (int i = 0; i < numSamples; i++)
            {
                long hdrStart = fs.Position;
                if (hdrStart + 64 > 24 + shdrSize) break;

                ushort hdrSize = br.ReadUInt16();
                if (hdrSize < 64) break;
                string rawName = Encoding.ASCII.GetString(br.ReadBytes(30)).TrimEnd('\0');
                int lenSamples = (int)br.ReadUInt32();
                int lenComp = (int)br.ReadUInt32();
                _ = br.ReadUInt32(); // loopStart
                _ = br.ReadUInt32(); // loopEnd
                uint sampleMode = br.ReadUInt32();
                int defFreq = br.ReadInt32();
                _ = br.ReadUInt16(); // defVol
                _ = br.ReadInt16();  // defPan
                _ = br.ReadUInt16(); // defPri
                ushort numCh = br.ReadUInt16();

                // Align dataCursor to 16 bytes for FSB3 when bank uses standard packing (or use exact lenComp)
                var info = new FsbSampleInfo(
                    path, bankName, rawName, dataCursor, lenComp, lenSamples,
                    defFreq > 0 ? defFreq : 44100, Math.Clamp((int)numCh, 1, 2), sampleMode | bankMode);

                _samples.Add(info);
                string norm = NormalizeSampleKey(rawName);
                _byNormalizedName.TryAdd(norm, info);

                dataCursor += lenComp;
                fs.Position = hdrStart + hdrSize;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizeSampleKey(string name)
    {
        string s = name.Trim();
        if (s.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        else if (s.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        else if (s.EndsWith(".", StringComparison.Ordinal)) s = s[..^1];
        return s;
    }

    /// <summary>Finds an audio sample matching a SoundMarker schema or sound name (exact, prefix, or contains).</summary>
    public FsbSampleInfo? FindMatch(string schemaOrName, string? preferredBankContains = null)
    {
        if (string.IsNullOrWhiteSpace(schemaOrName)) return null;
        string key = NormalizeSampleKey(schemaOrName);
        if (_byNormalizedName.TryGetValue(key, out var exact))
            return exact;

        FsbSampleInfo? bestPrefix = null;
        FsbSampleInfo? bestContains = null;

        foreach (var s in _samples)
        {
            string sn = NormalizeSampleKey(s.SampleName);
            bool inPreferred = !string.IsNullOrEmpty(preferredBankContains) &&
                               s.BankName.Contains(preferredBankContains, StringComparison.OrdinalIgnoreCase);

            if (sn.StartsWith(key, StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith(sn, StringComparison.OrdinalIgnoreCase))
            {
                if (inPreferred) return s;
                bestPrefix ??= s;
            }
            else if (sn.Contains(key, StringComparison.OrdinalIgnoreCase))
            {
                if (inPreferred && bestContains is null) bestContains = s;
                else bestContains ??= s;
            }
        }

        return bestPrefix ?? bestContains;
    }

    /// <summary>Returns ambient or music tracks for the given map chapter prefix.</summary>
    public IReadOnlyList<FsbSampleInfo> GetTracksForChapter(string chapterDigit, bool music)
    {
        string bankToken = music ? $"streams_{chapterDigit}_music" : $"streams_{chapterDigit}_audio";
        var matches = _samples
            .Where(s => s.BankName.Contains(bankToken, StringComparison.OrdinalIgnoreCase))
            .Where(s => music
                ? s.SampleName.StartsWith("music_", StringComparison.OrdinalIgnoreCase)
                : s.SampleName.StartsWith("ambience_", StringComparison.OrdinalIgnoreCase) ||
                  s.SampleName.StartsWith("ambient_", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (music)
        {
            matches.AddRange(_samples
                .Where(s => s.BankName.Contains("streams_music_common", StringComparison.OrdinalIgnoreCase)));
        }
        return matches;
    }

    public IReadOnlyList<FsbSampleInfo> GetAudioDiariesForChapter(string chapterDigit) =>
        _samples
            .Where(s => s.BankName.Contains($"streams_{chapterDigit}_", StringComparison.OrdinalIgnoreCase) &&
                        (s.SampleName.StartsWith("ad_", StringComparison.OrdinalIgnoreCase) ||
                         s.SampleName.Contains("diary", StringComparison.OrdinalIgnoreCase) ||
                         s.SampleName.Contains("vo_", StringComparison.OrdinalIgnoreCase)))
            .ToList();

    public IReadOnlyList<FsbSampleInfo> GetSplicerVoices(string keyword) =>
        _samples
            .Where(s => s.BankName.Contains("aivo", StringComparison.OrdinalIgnoreCase) &&
                        s.SampleName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Decodes an FSB3 sample directly into 16-bit PCM bytes (supports mono &amp; stereo 4-byte-interleaved IMA-ADPCM and raw PCM).</summary>
    public static DecodedPcmAudio? Decode(FsbSampleInfo info, int maxSeconds = 0)
    {
        if (!File.Exists(info.BankPath) || info.CompressedBytes <= 0) return null;

        int bytesToRead = info.CompressedBytes;
        bool isIma = (info.ModeFlags & ModeFlagImaAdpcm) != 0;
        int channels = Math.Clamp(info.Channels, 1, 2);

        if (maxSeconds > 0 && isIma)
        {
            int blockSize = channels * 36;
            int maxBlocks = Math.Max(1, (info.SampleRate * maxSeconds) / 64);
            bytesToRead = Math.Min(bytesToRead, maxBlocks * blockSize);
        }

        var raw = new byte[bytesToRead];
        using (var fs = new FileStream(info.BankPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            fs.Seek(info.DataOffset, SeekOrigin.Begin);
            int total = 0;
            while (total < bytesToRead)
            {
                int r = fs.Read(raw, total, bytesToRead - total);
                if (r <= 0) break;
                total += r;
            }
            if (total < bytesToRead)
                Array.Resize(ref raw, total);
        }

        if (isIma)
        {
            byte[] pcm = DecodeFmodImaAdpcm(raw, channels);
            return new DecodedPcmAudio(info.SampleName, info.SampleRate, channels, pcm);
        }

        if ((info.ModeFlags & ModeFlagPcm16) != 0)
            return new DecodedPcmAudio(info.SampleName, info.SampleRate, channels, raw);

        if ((info.ModeFlags & ModeFlagPcm8) != 0)
        {
            var pcm16 = new byte[raw.Length * 2];
            for (int i = 0; i < raw.Length; i++)
            {
                short s = (short)((raw[i] - 128) << 8);
                pcm16[i * 2] = (byte)(s & 0xFF);
                pcm16[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return new DecodedPcmAudio(info.SampleName, info.SampleRate, channels, pcm16);
        }

        return null;
    }

    /// <summary>
    /// Reads the FSB3 block layout used by the game. Each channel has a four-byte header and
    /// 32 bytes of nibble data. Stereo blocks alternate four-byte groups after both headers.
    /// </summary>
    public static byte[] DecodeFmodImaAdpcm(ReadOnlySpan<byte> data, int channels)
    {
        channels = Math.Clamp(channels, 1, 2);
        int blockBytes = channels * 36;
        int blockCount = data.Length / blockBytes;
        if (blockCount <= 0) return Array.Empty<byte>();

        // Each block decodes 64 samples per channel (16-bit interleaved L,R,L,R...)
        var pcm = new byte[blockCount * 64 * channels * 2];
        int outPos = 0;

        if (channels == 1)
        {
            for (int b = 0; b < blockCount; b++)
            {
                int off = b * 36;
                int pred = (short)(data[off] | (data[off + 1] << 8));
                int idx = Math.Clamp((int)data[off + 2], 0, 88);

                for (int i = 4; i < 36; i++)
                {
                    byte packed = data[off + i];
                    int s0 = StepIma(packed & 0x0F, ref pred, ref idx);
                    pcm[outPos++] = (byte)(s0 & 0xFF);
                    pcm[outPos++] = (byte)((s0 >> 8) & 0xFF);

                    int s1 = StepIma(packed >> 4, ref pred, ref idx);
                    pcm[outPos++] = (byte)(s1 & 0xFF);
                    pcm[outPos++] = (byte)((s1 >> 8) & 0xFF);
                }
            }
        }
        else
        {
            Span<int> leftBuf = stackalloc int[8];
            Span<int> rightBuf = stackalloc int[8];

            for (int b = 0; b < blockCount; b++)
            {
                int off = b * 72;
                int predL = (short)(data[off] | (data[off + 1] << 8));
                int idxL = Math.Clamp((int)data[off + 2], 0, 88);
                int predR = (short)(data[off + 4] | (data[off + 5] << 8));
                int idxR = Math.Clamp((int)data[off + 6], 0, 88);

                int pos = off + 8;
                // 8 chunks of (4 bytes Left + 4 bytes Right) = 64 samples per channel
                for (int g = 0; g < 8; g++)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        byte packed = data[pos++];
                        leftBuf[i * 2] = StepIma(packed & 0x0F, ref predL, ref idxL);
                        leftBuf[i * 2 + 1] = StepIma(packed >> 4, ref predL, ref idxL);
                    }
                    for (int i = 0; i < 4; i++)
                    {
                        byte packed = data[pos++];
                        rightBuf[i * 2] = StepIma(packed & 0x0F, ref predR, ref idxR);
                        rightBuf[i * 2 + 1] = StepIma(packed >> 4, ref predR, ref idxR);
                    }
                    for (int s = 0; s < 8; s++)
                    {
                        int l = leftBuf[s], r = rightBuf[s];
                        pcm[outPos++] = (byte)(l & 0xFF);
                        pcm[outPos++] = (byte)((l >> 8) & 0xFF);
                        pcm[outPos++] = (byte)(r & 0xFF);
                        pcm[outPos++] = (byte)((r >> 8) & 0xFF);
                    }
                }
            }
        }

        return pcm;
    }

    private static int StepIma(int nibble, ref int predictor, ref int stepIndex)
    {
        int step = ImaStepTable[stepIndex];
        int diff = step >> 3;
        if ((nibble & 1) != 0) diff += step >> 2;
        if ((nibble & 2) != 0) diff += step >> 1;
        if ((nibble & 4) != 0) diff += step;
        if ((nibble & 8) != 0) diff = -diff;

        predictor = Math.Clamp(predictor + diff, -32768, 32767);
        stepIndex = Math.Clamp(stepIndex + ImaIndexTable[nibble & 0x0F], 0, 88);
        return predictor;
    }
}
