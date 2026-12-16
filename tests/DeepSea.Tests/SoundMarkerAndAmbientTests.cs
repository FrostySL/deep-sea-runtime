using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class SoundMarkerAndAmbientTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        TestSoundZoneCylinderContainment(check);
        TestAmbientSoundResolutionSelectionAndFalloff(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        TestRealLighthouseSoundMarkersAndAmbient(originalRoot, check);
        TestRealWelcomeBubblesAndMusicStingers(originalRoot, check);
        TestRealMedicalBubblesAndPeriodicSchemas(originalRoot, check);
    }

    private static void TestSoundZoneCylinderContainment(Action<string, bool, string?> check)
    {
        var z1 = new LevelSoundZone(1, "SoundMarker1", "ZoneA", new Vector3(0f, 2f, 0f), 2.0f, "amb_a", null) { HalfHeightMeters = 1.0f };
        var z2 = new LevelSoundZone(2, "SoundMarker2", "ZoneB", new Vector3(2.8f, 2f, 0f), 2.0f, "amb_b", null) { HalfHeightMeters = 1.0f };
        var zones = new[] { z1, z2 };

        bool inside = SoundZoneGeometry.ContainsCylinder(z1, new Vector3(1.5f, 1.22f, 0f));
        bool outsideR = SoundZoneGeometry.ContainsCylinder(z1, new Vector3(2.5f, 1.22f, 0f)); // > 2.0 + 0.34
        bool outsideH = SoundZoneGeometry.ContainsCylinder(z1, new Vector3(0f, 4.0f, 0f));    // center 4.78 vs 2.0 -> dy 2.78 > 1.78
        var overlapNearest = SoundZoneGeometry.FindNearestContainingZone(zones, new Vector3(2.1f, 1.22f, 0f));
        var noneHit = SoundZoneGeometry.FindNearestContainingZone(Array.Empty<LevelSoundZone>(), Vector3.Zero);

        check("audio_pr2_sound_zone_cylinder_containment_and_nearest",
            inside && !outsideR && !outsideH && overlapNearest == z2 && noneHit is null,
            $"inside={inside} outR={outsideR} outH={outsideH} nearest={overlapNearest?.Label ?? "null"}");
    }

    private static void TestAmbientSoundResolutionSelectionAndFalloff(Action<string, bool, string?> check)
    {
        var bubbleSpec = new SoundEffectBinding("Bubbles", "ambience_common_bubbles", ["ambience_common_bubbles_01"],
            0.50f, 1.0f, 7.0f, true, false) { EventName = "Spawned", ResponseTag = "Bubbles", SourceClassName = "AmbientSound" };
        var fireSpec = new SoundEffectBinding("Fire", "ambience_fire", ["fire_01"],
            0.40f, 2.0f, 12.0f, true, false) { EventName = "Spawned", ResponseTag = "Fire", SourceClassName = "AmbientSound" };
        var wrongEventSpec = new SoundEffectBinding("Bubbles", "wrong_script_trigger", ["wrong_01"],
            0.90f, 1.0f, 20.0f, false, false) { EventName = "ScriptTrigger", ResponseTag = "Bubbles", SourceClassName = "AmbientSound" };
        var wrongClassSpec = new SoundEffectBinding("Bubbles", "wrong_marker_class", ["wrong_02"],
            0.90f, 1.0f, 20.0f, false, false) { EventName = "Spawned", ResponseTag = "Bubbles", SourceClassName = "Marker" };

        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Bubbles"] = [bubbleSpec, wrongEventSpec, wrongClassSpec],
                ["Fire"] = [fireSpec]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase))
        {
            SoundSpecsByName = new Dictionary<string, SoundEffectBinding>(StringComparer.OrdinalIgnoreCase)
            {
                ["ambience_common_bubbles"] = bubbleSpec,
                ["ambience_fire"] = fireSpec
            },
            ClassAncestors = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["AmbientSound"] = new HashSet<string>(["AmbientSound", "Keypoint", "Actor"], StringComparer.OrdinalIgnoreCase),
                ["Marker"] = new HashSet<string>(["Marker", "Actor"], StringComparer.OrdinalIgnoreCase)
            }
        };

        var actors = new List<LevelAmbientSound>();
        for (int i = 0; i < 8; i++)
            actors.Add(new LevelAmbientSound(100 + i, $"Fire{i}", "AmbientSound", "Fire", "Fire", new Vector3(1.5f + i * 0.2f, 0f, 0f)));
        actors.Add(new LevelAmbientSound(200, "BubbleNear", "AmbientSound", "Bubbles", "Bubbles", new Vector3(4.0f, 0f, 0f)));
        actors.Add(new LevelAmbientSound(201, "BubbleFar", "AmbientSound", "Bubbles", "Bubbles", new Vector3(9.0f, 0f, 0f)));

        var resolved = SoundZoneGeometry.ResolveAmbientSources(actors, catalog);
        bool onlySpawnedMatched = resolved.Count == 10 && resolved.All(r => r.Binding.SpecName is "ambience_fire" or "ambience_common_bubbles");

        var selected = SoundZoneGeometry.SelectNearestAmbientSources(resolved, Vector3.Zero, maxVoices: 6);
        bool bubbleNotStarved = selected.Count == 6 && selected.Any(s => s.Source.Actor.ActorExportRef == 200) &&
            selected.All(s => s.Source.Actor.ActorExportRef != 201);

        float gIn = SoundZoneGeometry.ComputeAmbientLinearGain(bubbleSpec, 0.5f);
        float gMid = SoundZoneGeometry.ComputeAmbientLinearGain(bubbleSpec, 4.0f);
        float gOut = SoundZoneGeometry.ComputeAmbientLinearGain(bubbleSpec, 7.0f);
        float delay = SoundZoneGeometry.ComputePeriodicDelay(new EffectScalarRange(10f, 20f), "ambience_1_dSwhale", 3);

        check("audio_pr2_ambient_sound_resolution_selection_and_falloff",
            onlySpawnedMatched && bubbleNotStarved &&
            MathF.Abs(gIn - 0.50f) < 1e-4f && MathF.Abs(gMid - 0.25f) < 1e-4f && gOut == 0f &&
            delay >= 10f && delay <= 20f,
            $"res={resolved.Count} sel={selected.Count} g=({gIn:F2},{gMid:F2},{gOut:F2}) delay={delay:F2}");
    }

    private static void TestRealLighthouseSoundMarkersAndAmbient(string originalRoot, Action<string, bool, string?> check)
    {
        var level = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", "0-Lighthouse.bsm"), decodeTextures: false);
        var catalog = EffectsCatalogReader.Read(level.Package, BsmLevelLoader.CreateClassDefaultsReader(originalRoot));
        var resolved = SoundZoneGeometry.ResolveAmbientSources(level.AmbientSounds, catalog);

        var whalesongZone = level.SoundZones.FirstOrDefault(z =>
            string.Equals(z.Schema2, "ambience_0_whalesong", StringComparison.OrdinalIgnoreCase));
        var endZone = level.SoundZones.FirstOrDefault(z =>
            string.Equals(z.Schema1, "ambience_0_end", StringComparison.OrdinalIgnoreCase));
        var bathySpec = catalog.TryGetSoundSpec("ambience_0_bathy");
        var whaleSpec = catalog.TryGetSoundSpec("ambience_0_whalesong");
        var endSpec = catalog.TryGetSoundSpec("ambience_0_end");

        bool hasUnclamped2m = level.SoundZones.Any(z => MathF.Abs(z.RadiusMeters - 2.0f) < 0.05f);
        bool startOutside = level.PlayerStarts.Count > 0 &&
            SoundZoneGeometry.FindNearestContainingZone(level.SoundZones, level.PlayerStarts[0].Position - new Vector3(0f, 0.78f, 0f), level.PlayerStarts[0].Position) is null;
        bool surfaceInside = SoundZoneGeometry.FindNearestContainingZone(level.SoundZones, new Vector3(4.64f, 1.62f, 12.0f))?.Schema1 == "ambience_0_oceanwind";
        bool hasInteriorAmbient = resolved.Any(r => r.Binding.SpecName == "ambience_0_hollow") &&
            resolved.Any(r => r.Binding.SpecName == "ambience_0_interiorWater");

        check("audio_pr2_real_0_lighthouse_sound_markers_and_ambient_sounds",
            level.SoundZones.Count == 6 && level.AmbientSounds.Count == 25 && resolved.Count == 25 &&
            hasUnclamped2m && startOutside && surfaceInside && hasInteriorAmbient &&
            whalesongZone is { Schema1: "ambience_0_bathy" } && endZone is not null &&
            bathySpec is { Looping: true, Volume: >= 0.14f and <= 0.16f } &&
            whaleSpec is { Looping: false, Volume: >= 0.34f and <= 0.36f } &&
            endSpec is { Looping: false, Volume: >= 0.79f and <= 0.81f, FadeInSeconds: >= 0.95f and <= 1.05f },
            $"sz={level.SoundZones.Count} amb={level.AmbientSounds.Count}/{resolved.Count} 2m={hasUnclamped2m} startOut={startOutside} surf={surfaceInside}");
    }

    private static void TestRealWelcomeBubblesAndMusicStingers(string originalRoot, Action<string, bool, string?> check)
    {
        var level = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", "1-Welcome.bsm"), decodeTextures: false);
        var catalog = EffectsCatalogReader.Read(level.Package, BsmLevelLoader.CreateClassDefaultsReader(originalRoot));
        var resolved = SoundZoneGeometry.ResolveAmbientSources(level.AmbientSounds, catalog);

        var bubbles = resolved.Where(r => r.Binding.SpecName.Contains("bubbles", StringComparison.OrdinalIgnoreCase)).ToList();
        bool bubblesOk = bubbles.Count == 7 && bubbles.All(b =>
            b.Binding.SoundNames.Contains("ambience_common_bubbles_01", StringComparer.OrdinalIgnoreCase) &&
            b.Binding.Looping && MathF.Abs(b.Binding.InnerRadiusMeters - 1f) < 0.05f &&
            MathF.Abs(b.Binding.OuterRadiusMeters - 7f) < 0.05f && MathF.Abs(b.Binding.Volume - 0.50f) < 0.02f);
        bool noKilledBubbles = level.SoundZones.All(z =>
            !(z.Schema1?.Contains("bubble", StringComparison.OrdinalIgnoreCase) ?? false) &&
            !(z.Schema2?.Contains("bubble", StringComparison.OrdinalIgnoreCase) ?? false));
        var stingerNames = new[] { "music_1_sadstrings", "music_1_slowcello", "music_1_cluster", "music_1_welToastyRoom" };
        bool stingersOk = stingerNames.All(n => catalog.TryGetSoundSpec(n) is { Looping: false, FadeInSeconds: >= 6.9f and <= 7.1f });
        bool silenceOk = catalog.TryGetSoundSpec("ambience_1_silence") is { Looping: true, Volume: <= 0.001f };
        var barScary = resolved.Where(r => r.Actor.Tag.Equals("WelcomeBarScary", StringComparison.OrdinalIgnoreCase)).ToList();
        bool multiSpecOk = barScary.Count == 3 && barScary.Select(r => r.Actor.ActorExportRef).Distinct().Count() == 1 &&
            SoundZoneGeometry.SelectNearestAmbientSources(barScary, barScary[0].Actor.Position, maxVoices: 6).Count == 3;
        bool sm9Ok = level.SoundZones.Any(z => string.Equals(z.Schema1, "ambience_1_subsonic", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(z.Schema2, "ambience_1_silence", StringComparison.OrdinalIgnoreCase));

        check("audio_pr2_real_1_welcome_bubbles_and_music_stingers",
            level.SoundZones.Count == 12 && level.AmbientSounds.Count == 127 && bubblesOk && noKilledBubbles && stingersOk && silenceOk && multiSpecOk && sm9Ok,
            $"sz={level.SoundZones.Count} amb={level.AmbientSounds.Count} bubbles={bubbles.Count} stingers={stingersOk} silence={silenceOk} multi={barScary.Count} sm9={sm9Ok}");
    }

    private static void TestRealMedicalBubblesAndPeriodicSchemas(string originalRoot, Action<string, bool, string?> check)
    {
        var level = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", "1-Medical.bsm"), decodeTextures: false);
        var catalog = EffectsCatalogReader.Read(level.Package, BsmLevelLoader.CreateClassDefaultsReader(originalRoot));
        var resolved = SoundZoneGeometry.ResolveAmbientSources(level.AmbientSounds, catalog);

        var bubbles = resolved.Where(r => r.Binding.SpecName.Contains("bubbles", StringComparison.OrdinalIgnoreCase)).ToList();
        bool bubblesOk = bubbles.Count == 17 && bubbles.All(b =>
            b.Binding.SoundNames.Contains("ambience_common_bubbles_01", StringComparer.OrdinalIgnoreCase) && b.Binding.Looping);
        var periodicNames = new[] { "ambience_1_dSwhale", "ambience_1_announce", "ambience_1_suck", "ambience_1_scrape" };
        bool periodicOk = periodicNames.All(n =>
            catalog.TryGetSoundSpec(n) is { Looping: false, RepeatIntervalSeconds.Max: > 0f } s && s.SoundNames.Count >= 4);

        check("audio_pr2_real_1_medical_bubbles_and_periodic_schemas",
            level.SoundZones.Count == 26 && level.AmbientSounds.Count == 309 && bubblesOk && periodicOk,
            $"sz={level.SoundZones.Count} amb={level.AmbientSounds.Count} bubbles={bubbles.Count} periodic={periodicOk}");
    }
}
