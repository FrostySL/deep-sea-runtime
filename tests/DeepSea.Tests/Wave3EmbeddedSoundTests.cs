using System.Buffers.Binary;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave3EmbeddedSoundTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckFixtures(check);
    }

    private static void CheckFixtures(Action<string, bool, string?> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"deepsea-sound-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            byte[] singleFrame = MakeMpeg2Layer3Frames(1);
            byte[] frames = MakeMpeg2Layer3Frames(2);
            byte[] id3Track = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 3, 0, 0, 0, .. frames];
            byte[] wav = MakeWav();
            byte[] ogg = MakeVorbis();
            byte[] corruptOgg = (byte[])ogg.Clone();
            corruptOgg[^1] ^= 0x01;
            string mainPath = Path.Combine(directory, "Fixture.bsm");
            string voicesPath = Path.Combine(directory, "Fixture_int.bsm");
            WritePackage(mainPath, "Effects",
                ("vo_S_OperatorCue", MakeNativePayload(wav, 6, tagged: false), true),
                ("scripted_sensorcue", MakeNativePayload(wav, 6, tagged: false), true),
                ("FalseSync", [17, 18, 19, .. singleFrame, 0, 0, 0, .. singleFrame], true),
                ("InvalidLength", [0, 0, 0, 0, 104, 0, 0, 0, 0x67, 0x01, .. singleFrame], true),
                ("NonSound", MakeNativePayload(frames, 5, tagged: false), false),
                ("EmptySound", [], true),
                ("CorruptOgg", corruptOgg, true));
            WritePackage(voicesPath, "Voices",
                ("vo_S_OperatorCue", MakeNativePayload(singleFrame, 5, tagged: true), true),
                ("RecoveredVoice", [17, 18, 19, .. frames], true),
                ("TaggedTrack", [17, 18, 19, .. id3Track], true),
                ("VorbisTrack", MakeNativePayload(ogg, 7, tagged: false), true));

            var main = new UnrealPackage(mainPath);
            var voices = new UnrealPackage(voicesPath);
            var voice = EmbeddedSoundReader.TryRead(voices, 2);
            check("wave3_sound_native_mpeg2_exact_audio",
                voice is { Name: "vo_S_OperatorCue", FullName: "Voices.vo_S_OperatorCue",
                    Format: EmbeddedAudioFormat.Mp3, SampleRateHz: 22050, Channels: 1 } &&
                voice.AudioBytes.AsSpan().SequenceEqual(singleFrame) &&
                MathF.Abs(voice.DurationSeconds - 576f / 22050f) < 0.001f, null);

            var recovered = EmbeddedSoundReader.TryRead(voices, 3);
            check("wave3_sound_scans_two_consecutive_frames",
                recovered is { Format: EmbeddedAudioFormat.Mp3 } &&
                recovered.AudioBytes.AsSpan().SequenceEqual(frames) &&
                MathF.Abs(recovered.DurationSeconds - 1152f / 22050f) < 0.001f, null);

            var taggedTrack = EmbeddedSoundReader.TryRead(voices, 4);
            check("wave3_sound_preserves_valid_id3_tag",
                taggedTrack is { Format: EmbeddedAudioFormat.Mp3, SampleRateHz: 22050, Channels: 1 } &&
                taggedTrack.AudioBytes.AsSpan().SequenceEqual(id3Track), null);

            var effect = EmbeddedSoundReader.TryRead(main, 3);
            check("wave3_sound_wav_padded_chunk_exact_audio",
                effect is { Format: EmbeddedAudioFormat.Wav, SampleRateHz: 8000, Channels: 2 } &&
                effect.AudioBytes.AsSpan().SequenceEqual(wav) &&
                MathF.Abs(effect.DurationSeconds - 0.01f) < 0.00001f, null);

            var vorbis = EmbeddedSoundReader.TryRead(voices, 5);
            check("wave3_sound_ogg_vorbis_metadata_and_page_integrity",
                vorbis is { Format: EmbeddedAudioFormat.Ogg, SampleRateHz: 44100, Channels: 2 } &&
                vorbis.AudioBytes.AsSpan().SequenceEqual(ogg) &&
                MathF.Abs(vorbis.DurationSeconds - 0.1f) < 0.00001f &&
                EmbeddedSoundReader.TryRead(main, 8) is null, null);

            check("wave3_sound_rejects_truncated_or_unrelated_exports",
                EmbeddedSoundReader.TryRead(main, 0) is null &&
                EmbeddedSoundReader.TryRead(main, 9) is null &&
                EmbeddedSoundReader.TryRead(main, 4) is null &&
                EmbeddedSoundReader.TryRead(main, 5) is null &&
                EmbeddedSoundReader.TryRead(main, 6) is null &&
                EmbeddedSoundReader.TryRead(main, 7) is null, null);

            var index = new EmbeddedSoundIndex();
            index.AddPackage(main, isLocalizedVoice: false);
            index.AddPackageFile(voicesPath, isLocalizedVoice: true);
            check("wave3_sound_index_prefers_localized_exact_name_and_alias",
                index.TryFindEntry("VO_S_OPERATORCUE") is { IsLocalizedVoice: true, OuterName: "Voices" } &&
                index.TryFindEntry("operatorCue")?.SourcePackagePath == voicesPath &&
                index.TryLoad("OPERATORCUE", out var loaded) && loaded.AudioBytes.AsSpan().SequenceEqual(singleFrame), null);
            check("wave3_sound_index_prefers_qualified_name_before_other_sources",
                index.TryFindEntry("effects.VO_S_OperatorCue") is { IsLocalizedVoice: false } &&
                index.TryLoad("effects.VO_S_OperatorCue", out var qualified) && qualified.Format == EmbeddedAudioFormat.Wav &&
                index.TryFindEntry("voices.VO_S_OperatorCue") is { IsLocalizedVoice: true } &&
                index.TryFindEntry("SensorCue") is { Name: "scripted_sensorcue", IsLocalizedVoice: false } &&
                index.TryFindEntry("missing") is null && !index.TryLoad("missing", out _), null);
            check("wave3_sound_index_finds_group_and_prefix_case_insensitively",
                index.FindByPrefixOrGroup("voices").Count == 4 &&
                index.FindByPrefixOrGroup("recovered").SingleOrDefault()?.Name == "RecoveredVoice", null);

            CheckLocalizationFixture(directory, check);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void CheckLocalizationFixture(string directory, Action<string, bool, string?> check)
    {
        string path = Path.Combine(directory, "Fixture.lbf");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            const string filename = "Fixture.int";
            WriteCompact(writer, filename.Length + 1);
            writer.Write(Encoding.Unicode.GetBytes(filename + '\0'));
            byte[] text = Encoding.UTF8.GetBytes("""
                [Subtitles]
                vo_S_FixtureShort="Prefixed caption"
                FixtureReverse="Bare caption"
                FixtureExact="Exact caption"
                vo_S_FixtureExact="Alias caption"
                [Radio]
                vo_S_FixtureRadio="Radio caption"
                [Schemas]
                FixtureSchema="Schema caption"
                [AudioDiary]
                FixtureDiary="Diary body"
                """);
            writer.Write(text.Length);
            writer.Write(text);
        }

        var localization = new LocalizationReader(path);
        check("wave3_localization_subtitle_voice_aliases",
            localization.TryGetSubtitle("FixtureShort") == "Prefixed caption" &&
            localization.TryGetSubtitle("vo_FixtureShort") == "Prefixed caption" &&
            localization.TryGetSubtitle("Fixture.Subtitles.FixtureShort") == "Prefixed caption" &&
            localization.TryGetSubtitle("vo_S_FixtureReverse") == "Bare caption" &&
            localization.TryGetSubtitle("FixtureExact") == "Exact caption", null);
        check("wave3_localization_radio_schema_and_diary_classification",
            localization.TryGetSubtitle("FixtureRadio") == "Radio caption" &&
            localization.TryGetSubtitle("vo_S_FixtureSchema") == "Schema caption" &&
            localization.TryGetDiaryText("FixtureDiary") == "Diary body" &&
            localization.TryGetSubtitle("FixtureDiary") is null, null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string content = Path.Combine(root, "Content");
        string mapDirectory = Path.Combine(content, "Maps");

        var welcome = new EmbeddedSoundIndex();
        DecodedEmbeddedSound? scriptedSound = null;
        foreach (string map in new[] { "0-Lighthouse_int", "1-Welcome_int", "1-Welcome", "1-Medical_int", "4-Recreation_int" })
        {
            string path = Path.Combine(mapDirectory, map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave3_sound_real_{map}", false, "Original map missing");
                continue;
            }

            var package = new UnrealPackage(path);
            int total = 0, nonempty = 0, mp3 = 0, wav = 0, ogg = 0, invalid = 0;
            foreach (var export in package.Exports)
            {
                if (package.GetClassName(export) != "Sound")
                    continue;

                total++;
                if (export.SerialSize == 0)
                    continue;

                nonempty++;
                var sound = EmbeddedSoundReader.TryRead(package, export.Index);
                if (sound is null)
                    continue;
                if (map == "1-Welcome" && sound.Name.StartsWith("scripted_", StringComparison.OrdinalIgnoreCase))
                    scriptedSound ??= sound;
                if (sound.SampleRateHz <= 0 || sound.Channels <= 0 ||
                    !float.IsFinite(sound.DurationSeconds) || sound.DurationSeconds <= 0)
                {
                    invalid++;
                    continue;
                }

                ReadOnlySpan<byte> audio = sound.AudioBytes;
                switch (sound.Format)
                {
                    case EmbeddedAudioFormat.Mp3 when audio.StartsWith("ID3"u8) ||
                        (audio.Length >= 4 && audio[0] == 0xFF && (audio[1] & 0xE0) == 0xE0):
                        mp3++;
                        break;
                    case EmbeddedAudioFormat.Wav when audio.Length >= 12 &&
                        audio.StartsWith("RIFF"u8) && audio[8..].StartsWith("WAVE"u8):
                        wav++;
                        break;
                    case EmbeddedAudioFormat.Ogg when audio.StartsWith("OggS"u8):
                        ogg++;
                        break;
                    default:
                        invalid++;
                        break;
                }
            }

            int decoded = mp3 + wav + ogg;
            string summary = $"{decoded}/{nonempty} nonempty ({total} Sound exports), MP3={mp3}, WAV={wav}, Ogg={ogg}, invalid decoded={invalid}";
            Console.WriteLine($"  Audio metadata: {map}.bsm {summary}");
            check($"wave3_sound_real_{map}", decoded > nonempty * 0.95 && invalid == 0, summary);

            if (map is "1-Welcome_int" or "1-Welcome")
                welcome.AddPackage(package, isLocalizedVoice: map == "1-Welcome_int");
        }

        check("wave3_sound_welcome_has_embedded_scripted_audio", scriptedSound is not null, null);
        if (scriptedSound is not null)
        {
            string name = scriptedSound.Name;
            string alias = name["scripted_".Length..];
            CheckWelcomeSource(alias, "1-Welcome.bsm", scriptedSound.FullName);
            CheckWelcomeSource(name, "1-Welcome.bsm", scriptedSound.FullName);
        }
        CheckWelcomeSource("vo_S_1_Pl_elecHands", "1-Welcome_int.bsm", "vo_scripted_1_welcome_audio.vo_S_1_Pl_elecHands");
        CheckWelcomeSource("vo_gatherer_scream_01", "1-Welcome_int.bsm", "vo_gatherer_audio.vo_gatherer_scream_01");

        var banks = new FsbAudioCatalog(Path.Combine(content, "Sounds_Windows"));
        CheckStreamedVoice("1_at_BuckUp", "vo_s_1_at_buckup.wav");
        CheckStreamedVoice("1_Br_NawCharley", "vo_s_1_br_nawcharley.wav");

        void CheckWelcomeSource(string key, string filename, string fullName)
        {
            var entry = welcome.TryFindEntry(key);
            string? source = Path.GetFileName(entry?.SourcePackagePath);
            check($"wave3_sound_welcome_source_{key}",
                source == filename && entry?.FullName == fullName && welcome.TryLoad(key, out _),
                $"package={source ?? "<missing>"}, export={entry?.FullName ?? "<missing>"}");
        }

        void CheckStreamedVoice(string key, string sampleName)
        {
            bool foundInBank = banks.Samples.Any(sample =>
                sample.BankName.Equals("streams_1_audio", StringComparison.OrdinalIgnoreCase) &&
                sample.SampleName.Equals(sampleName, StringComparison.OrdinalIgnoreCase));
            check($"wave3_sound_welcome_streamed_voice_{key}",
                welcome.TryFindEntry(key) is null && foundInBank, $"Expected streams_1_audio.fsb / {sampleName}");
        }
    }

    private static byte[] MakeMpeg2Layer3Frames(int count)
    {
        // MPEG-2 Layer III at 32 kbps, 22.05 kHz, mono, no padding.
        const int frameSize = 104;
        var audio = new byte[count * frameSize];
        for (int i = 0; i < count; i++)
        {
            Span<byte> header = audio.AsSpan(i * frameSize, 4);
            header[0] = 0xFF;
            header[1] = 0xF3;
            header[2] = 0x40;
            header[3] = 0xC4;
        }
        return audio;
    }

    private static byte[] MakeWav()
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WAVE"u8);
        writer.Write("JUNK"u8);
        writer.Write(1);
        writer.Write((byte)0x43);
        writer.Write((byte)0);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write(8000);
        writer.Write(32000);
        writer.Write((ushort)4);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write(320);
        writer.Write(new byte[320]);
        byte[] wav = buffer.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        return wav;
    }

    private static byte[] MakeVorbis()
    {
        var identification = new byte[30];
        identification[0] = 1;
        "vorbis"u8.CopyTo(identification.AsSpan(1));
        identification[11] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(identification.AsSpan(12), 44100);
        identification[28] = 0xB8;
        identification[29] = 1;
        return [.. MakeOggPage(2, 0, 0, identification), .. MakeOggPage(4, 4410, 1, [0])];
    }

    private static byte[] MakeOggPage(byte flags, long granule, int sequence, byte[] packet)
    {
        var page = new byte[28 + packet.Length];
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(14), 1);
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = 1;
        page[27] = (byte)packet.Length;
        packet.CopyTo(page.AsSpan(28));

        uint crc = 0;
        foreach (byte value in page)
        {
            crc ^= (uint)value << 24;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc << 1) ^ ((crc & 0x80000000) == 0 ? 0u : 0x04C11DB7u);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), crc);
        return page;
    }

    private static byte[] MakeNativePayload(byte[] audio, int formatName, bool tagged)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(4);
        writer.Write(3);
        if (tagged)
        {
            WriteName(writer, 4); // Volume.
            writer.Write((byte)0x24); // Four-byte Float property.
            writer.Write(1f);
        }
        WriteName(writer, 0); // None.
        WriteName(writer, formatName);
        writer.Write(0L); // Two native metadata fields.
        writer.Write(audio.Length);
        WriteCompact(writer, audio.Length);
        writer.Write(audio);
        return buffer.ToArray();
    }

    private static void WritePackage(string path, string group, params (string Name, byte[] Payload, bool IsSound)[] items)
    {
        const int namesOffset = 64;
        const int dataOffset = 4096;
        string[] names = ["None", "Core", "Class", "Sound", "Volume", "mp3", "wav", "ogg", group, .. items.Select(item => item.Name)];

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        stream.Position = namesOffset;
        foreach (string name in names)
        {
            WriteCompact(writer, name.Length + 1);
            writer.Write(Encoding.Unicode.GetBytes(name + '\0'));
            writer.Write(0L);
        }

        int importsOffset = (int)stream.Position;
        WriteName(writer, 1); // Core.
        WriteName(writer, 2); // Class.
        writer.Write(0);
        WriteName(writer, 3); // Sound.

        int exportsOffset = (int)stream.Position;
        WriteExport(writer, classIndex: 0, outer: 0, name: 8, size: 0, offset: 0);
        int cursor = dataOffset;
        for (int i = 0; i < items.Length; i++)
        {
            var (_, payload, isSound) = items[i];
            WriteExport(writer, isSound ? -1 : 0, outer: 1, name: 9 + i, payload.Length, cursor);
            cursor += payload.Length;
        }

        stream.Position = dataOffset;
        foreach (var item in items)
            writer.Write(item.Payload);

        stream.Position = 0;
        writer.Write(UnrealPackage.Magic);
        writer.Write((ushort)141);
        writer.Write((ushort)56);
        writer.Write(0);
        writer.Write(names.Length);
        writer.Write(namesOffset);
        writer.Write(items.Length + 1);
        writer.Write(exportsOffset);
        writer.Write(1);
        writer.Write(importsOffset);
    }

    private static void WriteExport(BinaryWriter writer, int classIndex, int outer, int name, int size, int offset)
    {
        WriteCompact(writer, classIndex);
        WriteCompact(writer, 0);
        writer.Write(outer);
        writer.Write(0);
        WriteName(writer, name);
        writer.Write(0L);
        WriteCompact(writer, size);
        if (size > 0)
            WriteCompact(writer, offset);
        writer.Write(0);
    }

    private static void WriteName(BinaryWriter writer, int index)
    {
        WriteCompact(writer, index);
        writer.Write(0);
    }

    private static void WriteCompact(BinaryWriter writer, int value)
    {
        int remaining = Math.Abs(value);
        int first = (remaining & 0x3F) | (value < 0 ? 0x80 : 0);
        remaining >>= 6;
        writer.Write((byte)(first | (remaining > 0 ? 0x40 : 0)));
        while (remaining > 0)
        {
            int next = remaining & 0x7F;
            remaining >>= 7;
            writer.Write((byte)(next | (remaining > 0 ? 0x80 : 0)));
        }
    }
}
