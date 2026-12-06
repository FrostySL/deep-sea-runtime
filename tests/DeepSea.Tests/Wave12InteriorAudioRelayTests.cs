using System.Numerics;
using System.Text;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave12InteriorAudioRelayTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckAudioDirectorReverbAndUnderwater(check);
        CheckAudioDirectorOcclusionAndFootsteps(check);
        CheckAudioDirectorFadeVolumeOverrideAndReset(check);
        CheckAtmosphereDirectorAmbientEnergyScale(check);
        CheckPropertyReaderLightPropertyStructs(check);
        CheckLevelDoorBlocksPlayersDefaultAndRecord(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckRealMapsLightBindingsProjectorsZonesAndEmitters(originalRoot, check);
    }

    private static void CheckAudioDirectorReverbAndUnderwater(Action<string, bool, string?> check)
    {
        bool parsedPresets =
            AudioDirector.ParseReverbPreset("ReverbType_Room") == AudioReverbPreset.Room &&
            AudioDirector.ParseReverbPreset("ReverbType_BathRoom") == AudioReverbPreset.BathRoom &&
            AudioDirector.ParseReverbPreset("ReverbType_Hall") == AudioReverbPreset.Hall &&
            AudioDirector.ParseReverbPreset("ReverbType_Cathedral") == AudioReverbPreset.Cathedral &&
            AudioDirector.ParseReverbPreset("None") == AudioReverbPreset.None &&
            AudioDirector.ParseReverbPreset(null) == AudioReverbPreset.None;

        var audio = new AudioDirector();
        audio.Update(0.25f, "ReverbType_Cathedral", isSubmerged: false);
        float wetAfterQuarter = audio.CurrentReverb.Wet;
        bool targetIsCathedral = audio.TargetReverbPreset == AudioReverbPreset.Cathedral && audio.IsReverbActive;

        for (int i = 0; i < 20; i++)
            audio.Update(0.1f, "ReverbType_Cathedral", isSubmerged: true);

        float wetSettled = audio.CurrentReverb.Wet;
        float submergedCutoff = audio.UnderwaterCutoffHz;

        for (int i = 0; i < 25; i++)
            audio.Update(0.1f, null, isSubmerged: false);

        float restoredCutoff = audio.UnderwaterCutoffHz;

        check("wave12_audio_reverb_presets_and_underwater_lowpass",
            parsedPresets &&
            targetIsCathedral &&
            wetAfterQuarter > 0.05f &&
            wetSettled > wetAfterQuarter &&
            MathF.Abs(wetSettled - AudioDirector.GetPresetSettings(AudioReverbPreset.Cathedral).Wet) < 0.02f &&
            submergedCutoff < AudioDirector.SubmergedCutoffHz + 15f &&
            restoredCutoff > AudioDirector.DryCutoffHz - 250f,
            $"wet0={wetAfterQuarter:F3}, wet1={wetSettled:F3}, subHz={submergedCutoff:F1}, dryHz={restoredCutoff:F1}");
    }

    private static void CheckAudioDirectorOcclusionAndFootsteps(Action<string, bool, string?> check)
    {
        AudioDirector.ComputeOccludedChannelGainAndCutoff(0f, 0f, 0.1f, out float clearOcc, out float clearGain, out float clearCutoff);
        float curOcc = 0f;
        float occGain = 1f;
        float occCutoff = AudioDirector.DryCutoffHz;
        for (int i = 0; i < 12; i++)
            AudioDirector.ComputeOccludedChannelGainAndCutoff(curOcc, 1f, 0.1f, out curOcc, out occGain, out occCutoff);

        bool occlusionOk =
            MathF.Abs(clearOcc) < 1e-5f &&
            MathF.Abs(clearGain - 1f) < 1e-5f &&
            MathF.Abs(clearCutoff - AudioDirector.DryCutoffHz) < 1f &&
            curOcc > 0.99f &&
            occGain < clearGain &&
            MathF.Abs(occGain - AudioDirector.OccludedGainLinear) < 0.02f &&
            occCutoff < clearCutoff &&
            MathF.Abs(occCutoff - AudioDirector.OccludedCutoffHz) < 50f;

        bool footstepsOk =
            AudioDirector.ClassifyFootstep("MVT_Stone") == FootstepAcousticKind.Stone &&
            AudioDirector.ClassifyFootstep("EST_Concrete", isWetSurface: true) == FootstepAcousticKind.WetStone &&
            AudioDirector.ClassifyFootstep("ThickMetal") == FootstepAcousticKind.BrassMetal &&
            AudioDirector.ClassifyFootstep("ThinMetal") == FootstepAcousticKind.MetalGrate &&
            AudioDirector.ClassifyFootstep("Wood") == FootstepAcousticKind.Wood &&
            AudioDirector.ClassifyFootstep("Stone", isWetSurface: false, waterDepthMeters: 0.12f) == FootstepAcousticKind.ShallowWater &&
            AudioDirector.ClassifyFootstep("Water") == FootstepAcousticKind.ShallowWater;

        check("wave12_audio_occlusion_damping_and_surface_footsteps",
            occlusionOk && footstepsOk,
            $"occGain={occGain:F3}, occHz={occCutoff:F1}, steps={footstepsOk}");
    }

    private static void CheckAudioDirectorFadeVolumeOverrideAndReset(Action<string, bool, string?> check)
    {
        var audio = new AudioDirector();
        var events = new List<float>();
        audio.MasterVolumeChanged += events.Add;

        bool handledPercent = audio.HandleWorldAction(new WorldActionRequest(
            0.0, 1, 10, "ActionFadeVolumeOverride",
            new Dictionary<string, object?> { ["Volume"] = 50.0, ["Duration"] = 1.0 },
            []));

        bool targetNormPercent = MathF.Abs(audio.TargetLinearVolume - 0.5f) < 1e-5f && audio.IsVolumeFadeActive;
        audio.Update(0.5f);
        float midVol = audio.MasterLinearVolume;
        audio.Update(0.5f);
        float endVol = audio.MasterLinearVolume;

        bool handledUnit = audio.HandleWorldAction(new WorldActionRequest(
            1.5, 1, 11, "ActionFadeVolumeOverride",
            new Dictionary<string, object?> { ["TargetVolume"] = 0.25, ["Seconds"] = 0.0 },
            []));
        float snappedVol = audio.MasterLinearVolume;

        audio.Update(0.5f, "ReverbType_Hall", isSubmerged: true);
        audio.ResetOnMapLoad();

        check("wave12_audio_fade_volume_override_and_reset",
            handledPercent &&
            targetNormPercent &&
            MathF.Abs(midVol - 0.75f) < 0.02f &&
            MathF.Abs(endVol - 0.5f) < 1e-4f &&
            handledUnit &&
            MathF.Abs(snappedVol - 0.25f) < 1e-4f &&
            events.Count >= 3 &&
            audio.TargetReverbPreset == AudioReverbPreset.None &&
            !audio.IsSubmerged &&
            MathF.Abs(audio.UnderwaterCutoffHz - AudioDirector.DryCutoffHz) < 1f &&
            !audio.IsVolumeFadeActive &&
            MathF.Abs(audio.MasterLinearVolume - 1f) < 1e-5f,
            $"mid={midVol:F3}, end={endVol:F3}, snap={snappedVol:F3}, events={events.Count}");
    }

    private static void CheckAtmosphereDirectorAmbientEnergyScale(Action<string, bool, string?> check)
    {
        var interiorReverbZone = new ZoneAtmosphereProfile(
            1, "ZoneInfo_Interior", 1, Vector3.Zero,
            new UnrealColor(20, 20, 20, 255), new UnrealColor(10, 10, 10, 255),
            10f, 50f, 0.2f, DistanceFogEnabled: false, ReverbName: "ReverbType_Room")
        {
            AmbientHighMultiplier = 1f
        };

        var exteriorZone = new ZoneAtmosphereProfile(
            2, "ZoneInfo_Exterior", 2, new Vector3(30f, 0f, 0f),
            new UnrealColor(30, 40, 60, 255), new UnrealColor(20, 30, 45, 255),
            30f, 120f, 0.5f, DistanceFogEnabled: true, ReverbName: null)
        {
            AmbientHighMultiplier = 40f
        };

        float interiorScale = AtmosphereDirector.ComputeAmbientEnergyScale(interiorReverbZone);
        float exteriorScale = AtmosphereDirector.ComputeAmbientEnergyScale(exteriorZone);

        check("wave12_atmosphere_ambient_energy_scale_interior_vs_exterior",
            MathF.Abs(interiorScale - 0.35f) < 1e-4f &&
            MathF.Abs(exteriorScale - 1.50f) < 0.02f &&
            interiorScale < exteriorScale,
            $"interior={interiorScale:F4}, exterior={exteriorScale:F4}");
    }

    private static void CheckPropertyReaderLightPropertyStructs(Action<string, bool, string?> check)
    {
        byte[] pkgBytes = WriteSyntheticLightPropertyPackage();
        string tmp = Path.Combine(Path.GetTempPath(), $"ds_wave12_light_{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(tmp, pkgBytes);
        try
        {
            var pkg = new UnrealPackage(tmp);
            var enabledExp = pkg.Exports.First(e => e.Name == "LightChangeEnabled");
            var disabledExp = pkg.Exports.First(e => e.Name == "LightChangeDisabled");

            var enabledProps = PropertyReader.ReadObjectProperties(pkg, enabledExp, out _, isActor: false);
            var disabledProps = PropertyReader.ReadObjectProperties(pkg, disabledExp, out _, isActor: false);

            bool enabledOk =
                enabledProps.TryGet("LightType", out var lt) && lt.Value is byte ltByte && ltByte == 3 &&
                enabledProps.TryGet("LightBrightness", out var lb) && lb.Value is float lbFloat && MathF.Abs(lbFloat - 4.5f) < 1e-4f &&
                enabledProps.TryGet("LightColor", out var lc) && lc.Value is UnrealColor color &&
                color == new UnrealColor(255, 180, 90, 255);

            bool disabledOk =
                disabledProps.TryGet("LightType", out var dLt) && dLt.Value is null &&
                disabledProps.TryGet("LightBrightness", out var dLb) && dLb.Value is null &&
                disabledProps.TryGet("LightColor", out var dLc) && dLc.Value is null;

            check("wave12_property_reader_light_structs_change_toggle",
                enabledOk && disabledOk,
                $"enabled={enabledOk}, disabled={disabledOk}");
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static void CheckRealMapsLightBindingsProjectorsZonesAndEmitters(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        var maps = new[]
        {
            ("0-Lighthouse.bsm", 50),
            ("1-Welcome.bsm", 107),
            ("1-Medical.bsm", 189),
        };

        var observedReverbs = new HashSet<AudioReverbPreset>();
        int totalProjectorSpots = 0;

        foreach (var (mapName, minLightBound) in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            var level = BsmLevelLoader.LoadMap(mapPath, decodeTextures: false);

            int boundInstances = level.Instances.Count(i => i.MaterialLightBindings is { Count: > 0 });
            var lightActions = level.ScriptGraph.Nodes
                .Where(n => n.ClassName.Equals("ActionSetLightProperties", StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool hasTypedLightActions = lightActions.Any(a =>
                a.Properties.TryGetValue("LightType", out var t) && t is byte ||
                a.Properties.TryGetValue("LightBrightness", out var b) && b is float);
            bool allTypedValid = lightActions.All(a =>
                (!a.Properties.TryGetValue("LightType", out var t) || t is byte) &&
                (!a.Properties.TryGetValue("LightBrightness", out var b) || b is float lb && float.IsFinite(lb)));

            var projectorLights = level.Lights.Where(l => l.ProjectionTextureRef > 0).ToList();
            totalProjectorSpots += projectorLights.Count;
            bool projectorsAreSpots = projectorLights.All(l => l.Kind == LevelLightKind.Spot) &&
                                      (mapName == "0-Lighthouse.bsm" || projectorLights.Count > 0);

            bool hasInteriorZoneScale = level.Zones.Any(z =>
                !string.IsNullOrWhiteSpace(z.ReverbName) &&
                !z.DistanceFogEnabled &&
                z.AmbientHighMultiplier <= 1.05f);
            bool hasExteriorOrScaledZone = level.Zones.Any(z =>
                float.IsFinite(z.AmbientHighMultiplier) && z.AmbientHighMultiplier >= 1f);

            foreach (var z in level.Zones)
            {
                var preset = AudioDirector.ParseReverbPreset(z.ReverbName);
                if (preset != AudioReverbPreset.None)
                    observedReverbs.Add(preset);
            }

            int cullCount = 0;
            var emitterActorRefs = level.PlacedEmitters.Select(e => e.ActorExportRef).ToHashSet();
            foreach (var meta in level.PlacementMetadata)
            {
                if (!emitterActorRefs.Contains(meta.Actor.Index)) continue;
                float cullUu = meta.EffectiveProperties.Properties.GetFloat("CullDistance", 0f);
                if (float.IsFinite(cullUu) && cullUu > 0f)
                    cullCount++;
            }

            int colorStopSubCount = level.PlacedEmitters
                .SelectMany(e => e.SubEmitters)
                .Count(s => s.ColorStops is { Count: > 0 } && s.ColorStops.All(cs => float.IsFinite(cs.Time)));

            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();
            check($"wave12_map_{key}_light_bindings_and_projectors",
                boundInstances >= minLightBound &&
                lightActions.Count > 0 &&
                hasTypedLightActions &&
                allTypedValid &&
                projectorsAreSpots,
                $"bound={boundInstances}, lightActions={lightActions.Count}, projectors={projectorLights.Count}");

            check($"wave12_map_{key}_zones_reverb_and_cull_emitters",
                level.Zones.Count > 0 &&
                hasExteriorOrScaledZone &&
                (mapName != "0-Lighthouse.bsm" || hasInteriorZoneScale) &&
                colorStopSubCount > 0 &&
                (mapName != "0-Lighthouse.bsm" || cullCount > 0),
                $"zones={level.Zones.Count}, colorStopSubs={colorStopSubCount}, culledEmitters={cullCount}");

            int blockingDoors = level.Doors.Count(d => d.BlocksPlayers);
            if (mapName == "0-Lighthouse.bsm")
            {
                var frontDoor = level.Doors.FirstOrDefault(d =>
                    d.Label.Equals("Int_FrontDoor0", StringComparison.OrdinalIgnoreCase));
                check("wave12_map_0_lighthouse_front_door_non_blocking",
                    frontDoor is { BlocksPlayers: false },
                    frontDoor is null ? "missing Int_FrontDoor0" : $"BlocksPlayers={frontDoor.BlocksPlayers}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                check("wave12_map_1_welcome_doors_block_players",
                    level.Doors.Count == 14 && blockingDoors == 14,
                    $"blocking={blockingDoors}/{level.Doors.Count}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                check("wave12_map_1_medical_doors_block_players",
                    level.Doors.Count == 51 && blockingDoors == 49,
                    $"blocking={blockingDoors}/{level.Doors.Count}");
            }

            bool allTriggersFinite = level.TriggerZones.Count > 0 && level.TriggerZones.All(tz =>
                float.IsFinite(tz.Center.X) && float.IsFinite(tz.Center.Y) && float.IsFinite(tz.Center.Z) &&
                float.IsFinite(tz.HalfExtents.X) && tz.HalfExtents.X > 0f &&
                float.IsFinite(tz.HalfExtents.Y) && tz.HalfExtents.Y > 0f &&
                float.IsFinite(tz.HalfExtents.Z) && tz.HalfExtents.Z > 0f &&
                float.IsFinite(tz.SphereRadius));
            check($"wave12_map_{key}_trigger_volume_bounds",
                allTriggersFinite,
                $"triggerZones={level.TriggerZones.Count}");

            if (mapName == "0-Lighthouse.bsm")
            {
                var enterLh = level.TriggerZones.FirstOrDefault(tz =>
                    tz.Label.Equals("EnterLHTV", StringComparison.OrdinalIgnoreCase));
                bool enterOk = enterLh is not null &&
                    enterLh.HalfExtents.X < 1.0f &&
                    enterLh.Center.X + enterLh.HalfExtents.X <= -12.0f;
                check("wave12_map_0_lighthouse_enter_lhtv_bounds",
                    enterOk,
                    enterLh is null ? "missing EnterLHTV" : $"center={enterLh.Center}, half={enterLh.HalfExtents}");
            }
        }

        check("wave12_maps_cover_reverb_presets_and_projector_spots",
            observedReverbs.Contains(AudioReverbPreset.Room) &&
            observedReverbs.Contains(AudioReverbPreset.Hall) &&
            (observedReverbs.Contains(AudioReverbPreset.BathRoom) || observedReverbs.Contains(AudioReverbPreset.Cathedral)) &&
            totalProjectorSpots > 0,
            $"reverbs={string.Join(",", observedReverbs)}, totalProjectors={totalProjectorSpots}");
    }

    private static void CheckLevelDoorBlocksPlayersDefaultAndRecord(Action<string, bool, string?> check)
    {
        var defaultDoor = new LevelDoor(1, "Door0", "ShockDoor", "Door0", Vector3.Zero, 0f, 2f, 3f, false);
        var nonBlocking = defaultDoor with { BlocksPlayers = false };
        check("wave12_level_door_blocks_players_default_and_init",
            defaultDoor.BlocksPlayers && !nonBlocking.BlocksPlayers,
            $"default={defaultDoor.BlocksPlayers}, nonBlocking={nonBlocking.BlocksPlayers}");
    }

    private static byte[] WriteSyntheticLightPropertyPackage()
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();

        int enabledObj = Add("LightChangeEnabled", 0, ObjectPayload(w =>
        {
            LightStructProp(w, "LightType", "LightTypeProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", true);
                Tag(inner, "LightType", PropertyKind.Byte, b => b.Write((byte)3));
            });
            LightStructProp(w, "LightBrightness", "LightBrightnessProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", true);
                Tag(inner, "LightBrightness", PropertyKind.Float, b => b.Write(4.5f));
            });
            LightStructProp(w, "LightColor", "LightColorProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", true);
                Name(inner, "LightColor");
                inner.Write((byte)(0x20 | (byte)PropertyKind.Struct));
                Name(inner, "Color");
                inner.Write((byte)90);  // B
                inner.Write((byte)180); // G
                inner.Write((byte)255); // R
                inner.Write((byte)255); // A
            });
        }));

        int disabledObj = Add("LightChangeDisabled", 0, ObjectPayload(w =>
        {
            LightStructProp(w, "LightType", "LightTypeProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", false);
                Tag(inner, "LightType", PropertyKind.Byte, b => b.Write((byte)3));
            });
            LightStructProp(w, "LightBrightness", "LightBrightnessProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", false);
                Tag(inner, "LightBrightness", PropertyKind.Float, b => b.Write(9.0f));
            });
            LightStructProp(w, "LightColor", "LightColorProperty", inner =>
            {
                BoolProp(inner, "ChangeProperty", false);
                Name(inner, "LightColor");
                inner.Write((byte)(0x20 | (byte)PropertyKind.Struct));
                Name(inner, "Color");
                inner.Write((byte)10);
                inner.Write((byte)20);
                inner.Write((byte)30);
                inner.Write((byte)255);
            });
        }));
        _ = enabledObj;
        _ = disabledObj;

        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream);
        output.Write(new byte[64]);

        byte[] exportTable = Encode(writer =>
        {
            foreach (var export in exports)
            {
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0L);
                Name(writer, export.Name);
                writer.Write(0L);
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, (int)stream.Position);
                writer.Write(0);
                output.Write(export.Payload);
            }
        });

        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + '\0'));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        int exportOffset = (int)stream.Position;
        output.Write(exportTable);

        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Count);
        output.Write(nameOffset);
        output.Write(exports.Count);
        output.Write(exportOffset);
        output.Write(0);
        output.Write(importOffset);
        return stream.ToArray();

        int Add(string name, int cls, byte[] payload)
        {
            if (!names.ContainsKey(name)) names.Add(name, names.Count);
            exports.Add((name, cls, 0, payload));
            return exports.Count;
        }

        byte[] ObjectPayload(Action<BinaryWriter> tags) => Encode(w =>
        {
            w.Write(4);
            w.Write(3);
            tags(w);
            Name(w, "None");
        });

        void BoolProp(BinaryWriter w, string field, bool value)
        {
            Name(w, field);
            w.Write((byte)((value ? 0x80 : 0x00) | (byte)PropertyKind.Bool));
        }

        void LightStructProp(BinaryWriter w, string propName, string structName, Action<BinaryWriter> writeInner)
        {
            byte[] innerBody = Encode(inner =>
            {
                writeInner(inner);
                Name(inner, "None");
            });
            Name(w, propName);
            w.Write((byte)(0x50 | (byte)PropertyKind.Struct));
            Name(w, structName);
            w.Write(checked((byte)innerBody.Length));
            w.Write(innerBody);
        }

        void Tag(BinaryWriter w, string field, PropertyKind kind, Action<BinaryWriter> write)
        {
            byte[] body = Encode(write);
            Name(w, field);
            w.Write((byte)(0x50 | (byte)kind));
            w.Write(checked((byte)body.Length));
            w.Write(body);
        }

        void Name(BinaryWriter w, string name)
        {
            if (!names.TryGetValue(name, out int idx)) names.Add(name, idx = names.Count);
            Compact(w, idx);
            w.Write(0);
        }
    }

    private static byte[] Encode(Action<BinaryWriter> write)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        write(w);
        return ms.ToArray();
    }

    private static void Compact(BinaryWriter w, int value)
    {
        uint v = checked((uint)value);
        if (v < 0x40) { w.Write((byte)v); return; }
        w.Write((byte)((v & 0x3F) | 0x40));
        v >>= 6;
        while (v >= 0x80)
        {
            w.Write((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        w.Write((byte)v);
    }
}
