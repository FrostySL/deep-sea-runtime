using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class LighthousePolishTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckSpotConeHalfAngleMath(check);
        CheckVisualEffectLightLifetimes(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckThreeMapsLightingClassificationAndCones(originalRoot, check);
    }

    private static void CheckSpotConeHalfAngleMath(Action<string, bool, string?> check)
    {
        float c15 = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(15);
        float c25 = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(25);
        float c30 = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(30);
        float c80 = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(80);
        float c210 = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(210);
        float cZero = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(0);
        float cMax = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(255);

        check("polish_b1_spot_cone_ue2_cosine_formula",
            MathF.Abs(c15 - 19.75f) < 0.25f &&
            MathF.Abs(c25 - 25.58f) < 0.25f &&
            MathF.Abs(c30 - 28.07f) < 0.25f &&
            MathF.Abs(c80 - 46.66f) < 0.25f &&
            MathF.Abs(c210 - 79.84f) < 0.25f &&
            cZero >= 8f && cMax <= 82f &&
            c15 < c25 && c25 < c30 && c30 < c80 && c80 < c210,
            $"c15={c15:F2}, c25={c25:F2}, c30={c30:F2}, c80={c80:F2}, c210={c210:F2}");
    }

    private static void CheckVisualEffectLightLifetimes(Action<string, bool, string?> check)
    {
        var timedSpec = new VisualEffectLightBinding(
            new UnrealColor(142, 216, 232, 255), 4f, 25f, LightType: 9, LightEffect: 2,
            ConeDegrees: 25.6f, LightPeriod: 50, LifeSpanSeconds: 2.0f, SpawnedLabel: "BeamFlicker");
        var persistentSpec = new VisualEffectLightBinding(
            new UnrealColor(142, 216, 232, 255), 4f, 25f, LightType: 1, LightEffect: 2,
            ConeDegrees: 25.6f, LightPeriod: 169, LifeSpanSeconds: 0f, SpawnedLabel: "BeamSteady");

        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["TimedLight"] =
                [
                    new VisualEffectBinding("TimedLight", "TimedLightSpec", "TimedLightClass",
                        VisualEffectKind.Generic, "LightSocket", AttachToSource: true)
                    { SpawnedLight = timedSpec }
                ],
                ["SteadyLight"] =
                [
                    new VisualEffectBinding("SteadyLight", "SteadyLightSpec", "SteadyLightClass",
                        VisualEffectKind.Generic, "LightSocket", AttachToSource: true)
                    { SpawnedLight = persistentSpec }
                ]
            },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase));

        var director = new WorldEffectsDirector(catalog);
        var started = new List<ActiveVisualEffect>();
        var stopped = new List<ActiveVisualEffect>();
        director.VisualEffectStarted += started.Add;
        director.VisualEffectStopped += stopped.Add;

        director.HandleWorldAction(new WorldActionRequest(0.0, 1, 10, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "TimedLight", ["ActorLabel"] = "RigA" }, []));
        director.HandleWorldAction(new WorldActionRequest(0.0, 1, 11, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "SteadyLight", ["ActorLabel"] = "RigA" }, []));

        bool bothStarted = started.Count == 2 &&
                           started[0].Light == timedSpec && started[0].DurationSeconds == 2.0f &&
                           started[1].Light == persistentSpec && started[1].DurationSeconds is null;

        director.Update(2.5f);
        bool timedExpiredSteadyKept = stopped.Count == 1 && stopped[0].Tag == "TimedLight";

        director.HandleWorldAction(new WorldActionRequest(3.0, 1, 12, "ActionStopEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "SteadyLight", ["ActorLabel"] = "RigA" }, []));
        bool steadyStopped = stopped.Count == 2 && stopped[1].Tag == "SteadyLight";

        check("polish_b1_visual_effect_light_spawns_and_lifetimes",
            bothStarted && timedExpiredSteadyKept && steadyStopped,
            $"started={started.Count}, stopped={stopped.Count}");
    }

    private static void CheckThreeMapsLightingClassificationAndCones(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            var level = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, mapName), decodeTextures: false);
            var lightByRef = level.Lights.ToDictionary(l => l.ActorExportRef);

            int misclassifiedOmni = 0;
            int spotCount = 0;
            int omniCount = 0;
            foreach (var l in level.Lights)
            {
                if (l.Kind == LevelLightKind.Spot) spotCount++;
                else if (l.Kind == LevelLightKind.Omni) omniCount++;
            }

            foreach (var meta in level.PlacementMetadata)
            {
                if (!lightByRef.TryGetValue(meta.Actor.Index, out var light)) continue;
                int effect = meta.EffectiveProperties.Properties.GetInt("LightEffect", 0);
                if (effect == 0 && light.ProjectionTextureRef == 0 && light.Kind != LevelLightKind.Omni)
                    misclassifiedOmni++;
            }

            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();
            check($"polish_b1_map_{key}_le_none_lights_are_omni",
                misclassifiedOmni == 0 && omniCount > 0 && spotCount > 0 &&
                level.Lights.All(l => l.ConeDegrees is >= 8f and <= 82f),
                $"misclassified={misclassifiedOmni}, omni={omniCount}, spot={spotCount}");

            if (mapName == "0-Lighthouse.bsm")
            {
                bool hasDimSpot3 = level.ActorsByLabel.TryGetValue("Spot3", out var spot3Refs) &&
                                   spot3Refs.Count == 3 &&
                                   spot3Refs.All(r => lightByRef.ContainsKey(r));
                bool relayOmnisCorrect = new[] { "SideLightA", "SideLightB", "RyanLight", "StairFills", "MedLights" }
                    .All(label => level.ActorsByLabel.TryGetValue(label, out var refs) &&
                                  refs.Count > 0 &&
                                  refs.All(r => lightByRef.TryGetValue(r, out var lt) && lt.Kind == LevelLightKind.Omni));
                bool spotConesWideEnough = level.ActorsByLabel.TryGetValue("Spot2", out var spot2Refs) &&
                                           spot2Refs.All(r => lightByRef[r].ConeDegrees >= 44f) &&
                                           level.ActorsByLabel.TryGetValue("StairSpots", out var stairSpotRefs) &&
                                           stairSpotRefs.All(r => lightByRef[r].ConeDegrees >= 27f);
                var cabinLight = level.SpawnedVisualSpawnBindings.FirstOrDefault(b =>
                    b.IsSpawnedLight && b.EffectClassName.Contains("BathLight8", StringComparison.OrdinalIgnoreCase));
                bool cabinLightOmni = cabinLight is { SpawnedLightEffect: 0 };

                var catalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package);
                var steadyBeam = catalog.TryGetVisuals("LightEnd").FirstOrDefault(v => v.SpawnedLight is not null)?.SpawnedLight;
                var flickerBeam = catalog.TryGetVisuals("FlickerLight").FirstOrDefault(v => v.SpawnedLight is not null)?.SpawnedLight;
                bool externalBeamsValid = steadyBeam is { LightEffect: 2, RadiusMeters: >= 20f, ConeDegrees: >= 24f } &&
                                          flickerBeam is { LightEffect: 2, LightType: 9, LifeSpanSeconds: > 0f };

                check("polish_b1_0_lighthouse_relays_cabin_and_headlight",
                    hasDimSpot3 && relayOmnisCorrect && spotConesWideEnough && cabinLightOmni && externalBeamsValid,
                    $"dimSpot3={hasDimSpot3}, relayOmnis={relayOmnisCorrect}, cones={spotConesWideEnough}, cabinOmni={cabinLightOmni}, beams={externalBeamsValid}");
            }
        }
    }
}
