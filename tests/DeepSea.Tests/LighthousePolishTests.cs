using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class LighthousePolishTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckSpotConeHalfAngleMath(check);
        CheckVisualEffectLightLifetimes(check);
        CheckVisualEffectMeshAndSoundCompletionTracking(check);
        CheckVehicleSocketYawCarryAndWraparound(check);
        CheckProjectorSkinIndexAndShutdown(check);
        CheckPeriodicSoundDeduplicationAndStop(check);
        CheckSenderScriptActiveAndSavePersistence(check);
        CheckEmitterSubTemplateDefaultsAndStops(check);
        CheckLightPaletteSpecularAndEmitterDirectionDefaults(check);
        CheckDescentGlassSpecMaskAndSkylightContracts(check);
        CheckBlockALightingColorCycleReverbAndBurstContracts(check);
        CheckBlockBDxtMipDownsamplingContracts(check);
        CheckBlockCDirectionalLightEmissiveAndBspZoneContracts(check);
        CheckBlockDHighIntensityNeonEmissiveContracts(check);
        CheckReviewRound2AtmosphereAmbientAndDedicatedEmissionContracts(check);
        CheckReviewRound3GlassParticleGainAndEmitterContracts(check);
        CheckReviewRound4EffectDedupTemplateLifetimeVistaLightsAndExplosiveness(check);
        CheckReviewRound5Dxt5nGlassAndVistaAttenuationContracts(check);
        CheckReviewRound6FireGainNightOceanFixturesAndMistContracts(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckThreeMapsLightingClassificationAndCones(originalRoot, check);
        CheckThreeMapsLightSubclassesPalettesAndSpecular(originalRoot, check);
        CheckThreeMapsDescentGlassSpecMaskAndSkylight(originalRoot, check);
        CheckThreeMapsBathysphereTrajectoryScreenAndGlass(originalRoot, check);
        CheckThreeMapsSoundLoopSemanticsAndTriggerMaxEnter(originalRoot, check);
        CheckThreeMapsSwitchInitialUsability(originalRoot, check);
        CheckThreeMapsEmitterScaleUniformSizeAndMaterials(originalRoot, check);
        CheckThreeMapsBlockARegressionStop(originalRoot, check);
        CheckThreeMapsBlockBFunctionAudioProjectorAndPortholes(originalRoot, check);
        CheckThreeMapsBlockCOceanUnderwaterFireAndMoonlight(originalRoot, check);
        CheckThreeMapsBlockDRaptureRevealFogAndNeon(originalRoot, check);
        CheckThreeMapsReviewRound2ZonesVistaLightsNeonsAndAliveSpawns(originalRoot, check);
        CheckThreeMapsReviewRound3GlassEmittersSparksAndSpawns(originalRoot, check);
        CheckThreeMapsReviewRound4WindowEmissionWirePaletteDoorAndWake(originalRoot, check);
        CheckThreeMapsReviewRound5Dxt5nNormalMapsAndMaterials(originalRoot, check);
        CheckThreeMapsReviewRound6OceanMistWetClothHeroTowerAndBeams(originalRoot, check);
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

    private static void CheckVisualEffectMeshAndSoundCompletionTracking(Action<string, bool, string?> check)
    {
        var beamMesh = new VisualEffectMeshBinding(
            default, StaticMeshRef: 11009, DrawScale: 4f, DrawScale3D: Vector3.One,
            LifeSpanSeconds: 0f, SpawnedLabel: "BeamCone");
        var timedMesh = new VisualEffectMeshBinding(
            default, StaticMeshRef: 11010, DrawScale: 1f, DrawScale3D: Vector3.One,
            LifeSpanSeconds: 1.5f, SpawnedLabel: "TimedCone");

        var periodicSound = new SoundEffectBinding(
            "Choke", "ChokeSpec", ["choke_01"], 1f, 0f, 0f, Looping: false, AttachToSource: true)
        {
            IsLocal = true,
            RepeatIntervalSeconds = new EffectScalarRange(4f, 6f),
            LoopSoundLimit = 1,
            Retriggerable = false
        };
        var simpleOneShot = new SoundEffectBinding(
            "Click", "ClickSpec", ["click_01"], 1f, 0f, 0f, Looping: false, AttachToSource: false)
        {
            Retriggerable = true
        };
        var continuousLoop = new SoundEffectBinding(
            "Hum", "HumSpec", ["hum_loop"], 1f, 0f, 0f, Looping: true, AttachToSource: false)
        {
            Retriggerable = false
        };

        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Choke"] = [periodicSound],
                ["Click"] = [simpleOneShot],
                ["Hum"] = [continuousLoop]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["BeamCone"] =
                [
                    new VisualEffectBinding("BeamCone", "BeamSpec", "BeamClass",
                        VisualEffectKind.Generic, "OutLight", AttachToSource: true)
                    { SpawnedMesh = beamMesh }
                ],
                ["TimedCone"] =
                [
                    new VisualEffectBinding("TimedCone", "TimedSpec", "TimedClass",
                        VisualEffectKind.Generic, "OutLight", AttachToSource: true)
                    { SpawnedMesh = timedMesh }
                ]
            },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase));

        var startedMeshes = new List<ActiveVisualEffect>();
        var stoppedMeshes = new List<ActiveVisualEffect>();
        var requestedSounds = new List<SoundEffectRequest>();
        var director = new WorldEffectsDirector(catalog, (req, _) =>
        {
            requestedSounds.Add(req);
            return Task.CompletedTask;
        });
        director.VisualEffectStarted += startedMeshes.Add;
        director.VisualEffectStopped += stoppedMeshes.Add;

        director.HandleWorldAction(new WorldActionRequest(0.0, 1, 1, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "BeamCone", ["ActorLabel"] = "RigA" }, []));
        director.HandleWorldAction(new WorldActionRequest(0.0, 1, 2, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "TimedCone", ["ActorLabel"] = "RigA" }, []));
        director.Update(1.6f);

        bool meshOk = startedMeshes.Count == 2 &&
                      startedMeshes[0].Mesh == beamMesh && startedMeshes[0].DurationSeconds is null &&
                      startedMeshes[1].Mesh == timedMesh && startedMeshes[1].DurationSeconds == 1.5f &&
                      stoppedMeshes.Count == 1 && stoppedMeshes[0].Tag == "TimedCone";

        director.HandleWorldAction(new WorldActionRequest(2.0, 1, 3, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "Choke", ["ActorLabel"] = "Player" }, []));
        director.HandleWorldAction(new WorldActionRequest(2.0, 1, 4, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "Click", ["ActorLabel"] = "Player" }, []));
        director.HandleWorldAction(new WorldActionRequest(2.0, 1, 5, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "Hum", ["ActorLabel"] = "Player" }, []));

        bool trackOk = requestedSounds.Count == 3 &&
                       requestedSounds[0].Tag == "Choke" && requestedSounds[0].TrackCompletion &&
                       requestedSounds[1].Tag == "Click" && !requestedSounds[1].TrackCompletion &&
                       requestedSounds[2].Tag == "Hum" && !requestedSounds[2].TrackCompletion;

        check("polish_b1_b3_visual_mesh_and_sound_completion_tracking",
            meshOk && trackOk,
            $"meshOk={meshOk}, trackOk={trackOk}");
    }

    private static void CheckSenderScriptActiveAndSavePersistence(Action<string, bool, string?> check)
    {
        var scripts = new[]
        {
            new ScriptDefinition(100, "SwitchScript", true, "MessageRAReacted", "TestSwitch", null, [200, 201])
        };
        var emptyArrays = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        var nodes = new[]
        {
            new ScriptActionNode(200, "ActionWait", new Dictionary<string, object?> { ["Seconds"] = 3.0f }, emptyArrays),
            new ScriptActionNode(201, "ActionLog", new Dictionary<string, object?> { ["Text"] = "Done" }, emptyArrays)
        };
        var runtime = new LevelScriptRuntime(scripts, nodes, new NullTestScriptWorldHost());
        bool before = runtime.IsSenderScriptActive("TestSwitch");
        runtime.PublishMessage("MessageRAReacted", "TestSwitch");
        bool during = runtime.IsSenderScriptActive("TestSwitch");
        runtime.Advance(1.5);
        bool midWait = runtime.IsSenderScriptActive("TestSwitch");
        runtime.Advance(2.0);
        bool after = runtime.IsSenderScriptActive("TestSwitch");

        var save = new PlayerSaveState(
            "0-Lighthouse.bsm", 1f, 2f, 3f, 0f, 0f, 100f, 100f, 0, 0, 0, 0, 0, 0, "Wrench",
            [], [], [], ["FireSpreadTR"], null, null)
        {
            ActivatedSwitches = ["BathySwitch", "LoungeDoorControl"],
            TriggerEnterCounts = new Dictionary<int, int> { [2472] = 1, [3001] = 2 }
        };
        string json = JsonSerializer.Serialize(save);
        var roundTrip = JsonSerializer.Deserialize<PlayerSaveState>(json);
        bool saveOk = roundTrip?.ActivatedSwitches is { Count: 2 } &&
                      roundTrip.ActivatedSwitches.Contains("BathySwitch") &&
                      roundTrip.TriggerEnterCounts is { Count: 2 } &&
                      roundTrip.TriggerEnterCounts[3001] == 2;

        // Legacy saves without ActivatedSwitches / TriggerEnterCounts must deserialize cleanly to null.
        var legacySave = new PlayerSaveState(
            "1-Medical.bsm", 0f, 0f, 0f, 0f, 0f, 100f, 100f, 0, 0, 0, 0, 0, 0, "Wrench",
            [], [], [], [], null, null);
        var legacyRoundTrip = JsonSerializer.Deserialize<PlayerSaveState>(JsonSerializer.Serialize(legacySave));
        bool legacyOk = legacyRoundTrip is not null &&
                        legacyRoundTrip.ActivatedSwitches is null &&
                        legacyRoundTrip.TriggerEnterCounts is null;

        check("polish_b3_sender_script_active_and_save_roundtrip",
            !before && during && midWait && !after && saveOk && legacyOk,
            $"before={before}, during={during}, midWait={midWait}, after={after}, saveOk={saveOk}, legacyOk={legacyOk}");
    }

    private sealed class NullTestScriptWorldHost : IScriptWorldHost
    {
        public IReadOnlyList<int> ResolveActorsByLabel(string label) => [];
        public void OnWorldAction(WorldActionRequest request) { }
        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }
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

                var beamMesh = catalog.TryGetVisuals("Beam")
                    .FirstOrDefault(v => v.SpawnedMesh is not null);
                bool beamMeshOk = beamMesh is not null &&
                                  string.Equals(beamMesh.AttachmentBone, "OutLight", StringComparison.OrdinalIgnoreCase) &&
                                  beamMesh.SpawnedMesh is { StaticMeshRef: > 0, DrawScale: >= 3.9f and <= 4.1f } &&
                                  level.StaticMeshes.ContainsKey(beamMesh.SpawnedMesh.StaticMeshRef);
                check("polish_b1_0_lighthouse_beam_mesh_preloaded_for_outlight",
                    beamMeshOk,
                    $"found={beamMesh is not null}, bone={beamMesh?.AttachmentBone}, smRef={beamMesh?.SpawnedMesh?.StaticMeshRef}, scale={beamMesh?.SpawnedMesh?.DrawScale}");
            }
        }
    }

    private static void CheckVehicleSocketYawCarryAndWraparound(Action<string, bool, string?> check)
    {
        var director = new VehicleAttachmentDirector();
        director.AttachToVehicle("BathyDummy", "PlayerSocket", enableBathysphereMode: true);

        // Initial snap anchors position and heading with zero delta.
        float startYaw = -MathF.PI * 0.5f;
        bool snapOk = director.ComputeStepCarry(
            new Vector3(0f, 0f, 0f),
            new Vector3(10f, -2f, 5f),
            startYaw,
            out var snapPos,
            out _,
            out float snapYawDelta);

        // Player steps 1m right (+Z in local +X forward cabin) relative to anchor, then vehicle turns +90 deg left.
        var offsetPlayerPos = new Vector3(10f, -2f, 6f);
        float turnedYaw = 0f; // +90 deg left from -pi/2
        bool turnOk = director.ComputeStepCarry(
            offsetPlayerPos,
            new Vector3(20f, -5f, 5f),
            turnedYaw,
            out var turnedPos,
            out _,
            out float turnYawDelta);

        // Local offset (0, 0, +1) rotated +90 deg around +Y becomes (+1, 0, 0).
        bool offsetRotated = Vector3.Distance(turnedPos, new Vector3(21f, -5f, 5f)) < 1e-4f;
        bool yawDeltaExact = MathF.Abs(turnYawDelta - MathF.PI * 0.5f) < 1e-4f;

        // Test shortest-angle wraparound across +/-PI: +170 deg -> -170 deg should be +20 deg, not -340 deg.
        float yaw170 = 170f * MathF.PI / 180f;
        float yawNeg170 = -170f * MathF.PI / 180f;
        director.ComputeStepCarry(turnedPos, new Vector3(20f, -5f, 5f), yaw170, out _, out _, out _);
        director.ComputeStepCarry(turnedPos, new Vector3(20f, -5f, 5f), yawNeg170, out _, out _, out float wrapDelta);
        bool wrapExact = MathF.Abs(wrapDelta - (20f * MathF.PI / 180f)) < 1e-4f;

        check("polish_b2_vehicle_socket_yaw_carry_and_wraparound",
            snapOk && MathF.Abs(snapYawDelta) < 1e-6f && Vector3.Distance(snapPos, new Vector3(10f, -2f, 5f)) < 1e-4f &&
            turnOk && offsetRotated && yawDeltaExact && wrapExact,
            $"snap={snapOk}, offsetRot={offsetRotated}, turnDelta={turnYawDelta:F3}, wrapDelta={wrapDelta:F3}");
    }

    private static void CheckProjectorSkinIndexAndShutdown(Action<string, bool, string?> check)
    {
        var director = new MaterialRuntimeDirector();
        var observed = new List<ActorSkinOverride>();
        director.SkinOverrideChanged += observed.Add;

        director.HandleWorldAction(new WorldActionRequest(1.0, 1, 10, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 1,
                ["Material_Name"] = "Bat_Bathysphere.IntroSlide1_Shader"
            }, []));
        bool slideOnSlot1 = observed.Count == 1 && observed[0].SkinIndex == 1 &&
                            director.IsProjectorLampOn &&
                            string.Equals(director.ActiveSlideKey, "Bat_Bathysphere.IntroSlide1_Shader", StringComparison.OrdinalIgnoreCase);

        // Blank skin reset (as authored at end of slideshow) turns projector lamp off cleanly.
        director.HandleWorldAction(new WorldActionRequest(2.0, 1, 11, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 1
            }, []));
        bool blankTurnsOff = observed.Count == 2 && observed[1].SkinIndex == 1 &&
                             string.IsNullOrEmpty(observed[1].MaterialOrTextureRef) &&
                             !director.IsProjectorLampOn && director.ActiveSlideKey is null;

        check("polish_b2_projector_skin_index_targets_canvas_and_turns_off",
            slideOnSlot1 && blankTurnsOff,
            $"slideOnSlot1={slideOnSlot1}, blankTurnsOff={blankTurnsOff}");
    }

    private static void CheckThreeMapsBathysphereTrajectoryScreenAndGlass(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            var level = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, mapName), decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            var glassMaterials = level.Materials.Values
                .Where(m => m.ShaderKind == MaterialShaderKind.Glass ||
                            (m.BlendMode == MaterialBlendMode.Transparent &&
                             m.SurfaceType is "ThickGlass" or "ThinGlass" or "ExteriorGlass" or "Glass"))
                .ToList();
            check($"polish_b2_map_{key}_glass_materials_valid",
                glassMaterials.Count > 0 && glassMaterials.All(m => m.OpacityChannel is >= 0 and <= 3),
                $"glassCount={glassMaterials.Count}");

            if (mapName != "0-Lighthouse.bsm")
                continue;

            var bathy = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                string.Equals(s.Label, "BathyDummy", StringComparison.OrdinalIgnoreCase));
            var rmLib = HavokRootMotionReader.ReadFromPackage(level.Package);
            bool hasTrack = bathy is not null && rmLib.TryGetClip("BathyPath_Full", out var track) && track is not null;

            bool corridorAligned = false;
            bool yawTurnsThroughCanyon = false;
            bool screenGeometryAndTimingValid = false;
            bool windowMatSelfChannelGlass = false;

            if (hasTrack && bathy is not null && rmLib.TryGetClip("BathyPath_Full", out var bathyTrack) && bathyTrack is not null)
            {
                Vector3 WorldAt(float sec)
                {
                    int idx = Math.Clamp((int)MathF.Round(sec * 30f), 0, bathyTrack.Samples.Count - 1);
                    return bathy.Position + bathyTrack.Samples[idx].PositionMeters;
                }
                float YawDegAt(float sec)
                {
                    int idx = Math.Clamp((int)MathF.Round(sec * 30f), 0, bathyTrack.Samples.Count - 1);
                    return bathyTrack.Samples[idx].YawRadians * 180f / MathF.PI;
                }

                bool NearTrigger(string label, float sec, float maxDist) =>
                    level.TriggerZones.FirstOrDefault(z => z.Label.Equals(label, StringComparison.OrdinalIgnoreCase)) is { } tz &&
                    Vector3.Distance(WorldAt(sec), tz.Center) <= maxDist;

                corridorAligned = NearTrigger("Line02TV", 70f, 12f) &&
                                  NearTrigger("Line10TV", 120f, 12f) &&
                                  NearTrigger("LevelEndTV", 150f, 14f) &&
                                  WorldAt(140f).Y > -265f; // Never stacked down to -331m.

                float yaw70 = YawDegAt(70f);
                float yaw90 = YawDegAt(90f);
                float yaw130 = YawDegAt(130f);
                yawTurnsThroughCanyon = MathF.Abs(yaw90 - yaw70) > 85f && MathF.Abs(yaw130) < 5f;

                // Verify SlideShowScreen attachment has 2 surfaces (frame=0, canvas=1), all slide actions target Index=1,
                // and BathyScreen bone sits centered near eye height (+0.64m above PlayerSocket) at t=45s and drops < -15m by t=76s.
                var screenAtt = bathy.Attachments.FirstOrDefault(a =>
                    string.Equals(a.Label, "SlideShowScreen", StringComparison.OrdinalIgnoreCase));
                bool twoSurfaces = screenAtt is not null &&
                                   level.StaticMeshes.TryGetValue(screenAtt.StaticMeshRef, out var screenMesh) &&
                                   screenMesh.Sections.Length == 2;
                var slideActions = level.ScriptGraph.Nodes
                    .Where(n => n.ClassName.Equals("ActionChangeSkinAtIndex", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(n.Properties.GetValueOrDefault("TargetLabel")?.ToString(), "SlideShowScreen", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                bool allTargetSlot1 = slideActions.Count >= 10 &&
                                      slideActions.All(n => Convert.ToInt32(n.Properties.GetValueOrDefault("Index") ?? -1) == 1);

                bool boneTimelineOk = false;
                var rig = HavokRootMotionReader.ReadLocalRig(level.Package, bathy.SkeletalMeshRef);
                if (rig is not null && rig.TryReadClip("BathyPath_Full", out var localClip) && localClip is not null &&
                    bathy.MeshReference is { } mref)
                {
                    var sockets = SecurityBotSocket.Read(mref.Package, mref.Index);
                    int screenBone = rig.FindBone("BathyScreen");
                    if (screenBone >= 0 && sockets.TryGetValue("vehiclescreen", out var scrSock) &&
                        sockets.TryGetValue("PlayerSocket", out var plrSock))
                    {
                        var poses = new HavokLocalPose[rig.Bones.Count];
                        Vector3 EvalSockOrigin(float tSec)
                        {
                            localClip.Sample(tSec, poses);
                            var p0 = poses[0];
                            var p3 = poses[screenBone];
                            Vector3 gPos = Vector3.Transform(p3.PositionMeters, p0.Rotation);
                            Quaternion gRot = Quaternion.Multiply(p0.Rotation, p3.Rotation);
                            return gPos + Vector3.Transform(scrSock.Origin * p3.Scale, gRot);
                        }
                        var s45 = EvalSockOrigin(45f);
                        var s76 = EvalSockOrigin(76f);
                        float eyeY = plrSock.Origin.Y + (ClassicMovementProfile.Instance.EyeHeightStandingMeters -
                                                         ClassicMovementProfile.Instance.StandingHeightMeters * 0.5f);
                        // Raw canvas Sec[1] Y is [1.339..2.246] * 0.600 scale above socket origin.
                        float canvasCenterY = s45.Y + ((1.339f + 2.246f) * 0.5f) * 0.600f;
                        boneTimelineOk = MathF.Abs(canvasCenterY - eyeY) < 0.12f && s76.Y < -15f;
                    }
                }
                screenGeometryAndTimingValid = twoSurfaces && allTargetSlot1 && boneTimelineOk;

                windowMatSelfChannelGlass = level.Materials.Values.Any(m =>
                    m.FullName.Contains("Window_Mat", StringComparison.OrdinalIgnoreCase) &&
                    m.SurfaceType == "ThickGlass" &&
                    m.BlendMode == MaterialBlendMode.Transparent &&
                    m.OpacityTextureRef > 0 &&
                    m.OpacityTextureRef == m.AlbedoTextureRef &&
                    m.OpacityChannel != 0);
            }

            check("polish_b2_0_lighthouse_bathysphere_path_screen_and_window",
                hasTrack && corridorAligned && yawTurnsThroughCanyon && screenGeometryAndTimingValid && windowMatSelfChannelGlass,
                $"track={hasTrack}, corridor={corridorAligned}, yawTurn={yawTurnsThroughCanyon}, screen={screenGeometryAndTimingValid}, glass={windowMatSelfChannelGlass}");
        }
    }

    private static void CheckPeriodicSoundDeduplicationAndStop(Action<string, bool, string?> check)
    {
        var periodicBinding = new SoundEffectBinding(
            "choking", "vo_test_choke", ["vo_choke_01", "vo_choke_02", "vo_choke_03"],
            Volume: 1f, InnerRadiusMeters: 2f, OuterRadiusMeters: 10f, Looping: false, AttachToSource: true)
        {
            RepeatIntervalSeconds = new EffectScalarRange(2f, 4f),
            LoopSoundLimit = 1,
            Retriggerable = false
        };
        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["choking"] = [periodicBinding]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase));

        var dispatched = new List<SoundEffectRequest>();
        var director = new WorldEffectsDirector(catalog);
        director.SoundEffectRequested += dispatched.Add;

        var playReq = new WorldActionRequest(0.0, 1, 100, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "choking", ["ActorLabel"] = "Player" }, []);
        director.HandleWorldAction(playReq);
        int countAfterFirst = dispatched.Count;

        // Re-triggering while active must NOT stack another choke instance.
        director.HandleWorldAction(playReq);
        int countAfterDuplicate = dispatched.Count;

        // Advancing time while LoopSoundLimit==1 clip is still playing must NOT overlap.
        director.Update(12f);
        int countWhilePlaying = dispatched.Count;

        // Completing the clip allows the next spaced variation after the repeat interval.
        director.CompleteSoundEffect(dispatched[0].RequestId);
        director.Update(5f);
        int countAfterInterval = dispatched.Count;
        bool rotatedClip = dispatched.Count >= 2 &&
                           dispatched[0].CandidateSoundNames[0] == "vo_choke_01" &&
                           dispatched[1].CandidateSoundNames[0] == "vo_choke_02" &&
                           dispatched.All(r => !r.Looping);

        // ActionStopEffect cancels the active clip and the periodic timer permanently.
        var stopReq = new WorldActionRequest(20.0, 2, 101, "ActionStopEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "choking", ["ActorLabel"] = "Player" }, []);
        director.HandleWorldAction(stopReq);
        director.Update(30f);
        int countAfterStop = dispatched.Count;

        check("polish_b3_periodic_sound_dedup_rotation_and_stop",
            countAfterFirst == 1 && countAfterDuplicate == 1 && countWhilePlaying == 1 &&
            countAfterInterval == 2 && rotatedClip && countAfterStop == 2,
            $"first={countAfterFirst}, dup={countAfterDuplicate}, playing={countWhilePlaying}, interval={countAfterInterval}, rotated={rotatedClip}, afterStop={countAfterStop}");
    }

    private static void CheckThreeMapsSoundLoopSemanticsAndTriggerMaxEnter(
        string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath)) continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            var catalog = EffectsCatalogReader.Read(level.Package);
            var allSounds = catalog.SoundEffects.Values.SelectMany(v => v).Distinct().ToList();

            int continuousLoops = allSounds.Count(s => s.Looping && s.RepeatIntervalSeconds.Max <= 0f);
            int oneShots = allSounds.Count(s => !s.Looping && s.RepeatIntervalSeconds.Max <= 0f);
            int invalidOverlap = allSounds.Count(s => s.Looping && s.RepeatIntervalSeconds.Max > 0f);
            bool maxEnterConsistent = level.TriggerZones.All(z => z.MaxEnterCount != 1 || z.TriggerOnlyOnce);

            string tag = mapName.Replace(".bsm", "").Replace("-", "_").ToLowerInvariant();
            check($"polish_b3_{tag}_sound_loop_and_trigger_semantics",
                continuousLoops > 0 && oneShots > 0 && invalidOverlap == 0 && maxEnterConsistent,
                $"loops={continuousLoops}, oneShots={oneShots}, invalidOverlap={invalidOverlap}, maxEnterConsistent={maxEnterConsistent}");

            if (mapName != "0-Lighthouse.bsm")
                continue;

            var choke = catalog.TryGetSounds("choking")
                .FirstOrDefault(s => s.SpecName.Contains("choke", StringComparison.OrdinalIgnoreCase));
            bool chokeOk = choke is not null &&
                           !choke.Looping &&
                           !choke.Retriggerable &&
                           choke.LoopSoundLimit == 1 &&
                           MathF.Abs(choke.RepeatIntervalSeconds.Min - 2f) < 0.01f &&
                           MathF.Abs(choke.RepeatIntervalSeconds.Max - 10f) < 0.01f &&
                           choke.SoundNames.Count == 5;

            var slideLoop = catalog.TryGetSounds("SlideScreenLoop")
                .FirstOrDefault(s => s.SpecName.Contains("slideLoop", StringComparison.OrdinalIgnoreCase));
            bool slideLoopOk = slideLoop is not null &&
                               slideLoop.Looping &&
                               slideLoop.RepeatIntervalSeconds.Max <= 0f;

            var ryanSpeech = catalog.SoundEffects.Values.SelectMany(v => v)
                .FirstOrDefault(s => s.SpecName.Contains("BathySpeech", StringComparison.OrdinalIgnoreCase));
            bool ryanSpeechOk = ryanSpeech is not null && !ryanSpeech.Looping && !ryanSpeech.Retriggerable;

            var fireSpread = level.TriggerZones.FirstOrDefault(z =>
                z.Label.Equals("FireSpreadTR", StringComparison.OrdinalIgnoreCase));
            bool fireSpreadOk = fireSpread is not null && fireSpread.MaxEnterCount == 1 && fireSpread.TriggerOnlyOnce;

            check("polish_b3_0_lighthouse_choke_slideloop_speech_and_firespread",
                chokeOk && slideLoopOk && ryanSpeechOk && fireSpreadOk,
                $"choke={chokeOk}, slideLoop={slideLoopOk}, ryanSpeech={ryanSpeechOk}, fireSpread={fireSpreadOk}");
        }
    }

    private static void CheckThreeMapsSwitchInitialUsability(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string medicalPath = Path.Combine(mapsDir, "1-Medical.bsm");
        if (!File.Exists(medicalPath))
            return;

        var medical = BsmLevelLoader.LoadMap(medicalPath, null, null, decodeTextures: false);
        var hallway = medical.Interactables.FirstOrDefault(i =>
            i.Kind == InteractableKind.Switch &&
            i.Label.Equals("MedicalHallwaySwitch", StringComparison.OrdinalIgnoreCase));
        var chompers = medical.Interactables.FirstOrDefault(i =>
            i.Kind == InteractableKind.Switch &&
            i.Label.Equals("ChompersSwitch", StringComparison.OrdinalIgnoreCase));
        var incinerator = medical.Interactables.FirstOrDefault(i =>
            i.Kind == InteractableKind.Switch &&
            i.Label.Equals("IncineratorSwitch", StringComparison.OrdinalIgnoreCase));

        bool ok = hallway is { InitiallyUsable: false } &&
                  chompers is { InitiallyUsable: true } &&
                  incinerator is { InitiallyUsable: true };
        check("polish_b3_1_medical_switch_initial_usability_from_bhudelements",
            ok,
            $"hallway={hallway?.InitiallyUsable}, chompers={chompers?.InitiallyUsable}, incinerator={incinerator?.InitiallyUsable}");
    }

    private static void CheckEmitterSubTemplateDefaultsAndStops(Action<string, bool, string?> check)
    {
        var cameraDrip = new SubEmitterTemplate(
            "SpriteEmitter", 15, 3f,
            EmitterCoordinateSystem.Camera, EmitterBlendMode.Distortion,
            TextureRef: 10, StaticMeshRef: 0,
            LifetimeMin: 5f, LifetimeMax: 5f,
            SizeMin: new Vector3(0.01f), SizeMax: new Vector3(0.03f),
            VelocityMin: new Vector3(0f, -0.01f, 0f), VelocityMax: new Vector3(0f, -0.005f, 0f),
            Acceleration: Vector3.Zero,
            ColorStart: new UnrealColor(255, 255, 255, 255), ColorEnd: new UnrealColor(0, 0, 0, 0),
            AutoDestroy: false, RespawnDeadParticles: false,
            StartLocationOffset: new Vector3(0f, 0f, -0.5f), StartLocationSpread: new Vector3(0.35f, 0.2f, 0f),
            SubdivisionsU: 1, SubdivisionsV: 1, SecondsBeforeInactive: 1f)
        {
            MaterialRef = 99,
            SizeStops = [new EmitterSizeStop(0f, 0.25f), new EmitterSizeStop(0.01f, 2f), new EmitterSizeStop(1f, 2f)],
            VelocityLoss = 0.5f,
            SpinParticles = true,
            StartSpinMinDegrees = -180f,
            StartSpinMaxDegrees = 180f,
            UseRandomSubdivision = true
        };

        bool ok = cameraDrip.CoordinateSystem == EmitterCoordinateSystem.Camera &&
                  cameraDrip.BlendMode == EmitterBlendMode.Distortion &&
                  cameraDrip.MaterialRef == 99 &&
                  cameraDrip.SizeStops is { Count: 3 } &&
                  MathF.Abs(cameraDrip.SizeMax.X - cameraDrip.SizeMax.Z) < 1e-6f &&
                  cameraDrip.StartLocationOffset.Z < 0f &&
                  cameraDrip.SpinParticles &&
                  cameraDrip.UseRandomSubdivision;

        check("polish_b4_subemitter_camera_distortion_and_size_stops",
            ok,
            $"coord={cameraDrip.CoordinateSystem}, blend={cameraDrip.BlendMode}, matRef={cameraDrip.MaterialRef}");
    }

    private static void CheckThreeMapsEmitterScaleUniformSizeAndMaterials(
        string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath)) continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);

            // AEmitter DrawScale must never inflate particle basis axes.
            bool allUnitBasis = level.PlacedEmitters.All(e =>
                MathF.Abs(e.BasisX.Length() - 1f) < 1e-3f &&
                MathF.Abs(e.BasisY.Length() - 1f) < 1e-3f &&
                MathF.Abs(e.BasisZ.Length() - 1f) < 1e-3f);

            int resolvedMatSubs = level.PlacedEmitters
                .SelectMany(e => e.SubEmitters)
                .Count(s => s.MaterialRef > 0 && level.Materials.ContainsKey(s.MaterialRef));

            int separateOpacityMats = level.PlacedEmitters
                .SelectMany(e => e.SubEmitters)
                .Where(s => s.MaterialRef > 0 && level.Materials.TryGetValue(s.MaterialRef, out _))
                .Select(s => level.Materials[s.MaterialRef])
                .Count(m => m.OpacityTextureRef > 0 && m.OpacityTextureRef != m.AlbedoTextureRef);

            bool noModulateDistortion = level.EffectEmitters.Values
                .SelectMany(fx => fx.SubEmitters)
                .All(s => s.BlendMode != EmitterBlendMode.Modulate);

            string tag = mapName.Replace(".bsm", "").Replace("-", "_").ToLowerInvariant();
            check($"polish_b4_{tag}_emitters_unit_basis_materials_and_blending",
                allUnitBasis && resolvedMatSubs > 0 && separateOpacityMats > 0 && noModulateDistortion,
                $"unitBasis={allUnitBasis}, matSubs={resolvedMatSubs}, sepOpacity={separateOpacityMats}, noMod={noModulateDistortion}");

            if (mapName != "0-Lighthouse.bsm")
                continue;

            bool dripsOk = level.EffectEmitters.TryGetValue("Int_Drips", out var dripsFx) &&
                           dripsFx.SubEmitters.Count > 0 &&
                           dripsFx.SubEmitters[0] is { } drip &&
                           drip.CoordinateSystem == EmitterCoordinateSystem.Camera &&
                           drip.BlendMode == EmitterBlendMode.Distortion &&
                           MathF.Abs(drip.SizeMax.X - drip.SizeMax.Z) < 1e-4f &&
                           drip.SizeMax.X <= 0.05f &&
                           drip.StartLocationOffset.Z < -0.25f &&
                           drip.VelocityMax.Y < 0f;

            var brine = level.PlacedEmitters.FirstOrDefault(e =>
                e.ActorName.StartsWith("BrineSparse_", StringComparison.OrdinalIgnoreCase));
            bool brineOk = brine is not null &&
                           brine.SubEmitters.Count > 0 &&
                           MathF.Abs(brine.SubEmitters[0].SizeMax.X - brine.SubEmitters[0].SizeMax.Z) < 1e-4f &&
                           brine.SubEmitters[0].SizeMax.X <= 0.06f &&
                           brine.SubEmitters[0].MaterialRef > 0 &&
                           level.Materials.TryGetValue(brine.SubEmitters[0].MaterialRef, out var brineMat) &&
                           brineMat.OpacityTextureRef > 0 && brineMat.OpacityChannel == 1;

            var mist = level.PlacedEmitters.FirstOrDefault(e =>
                e.ActorName.StartsWith("Arc_KillFog", StringComparison.OrdinalIgnoreCase));
            bool mistOk = mist is not null &&
                          mist.SubEmitters.Count > 0 &&
                          MathF.Abs(mist.SubEmitters[0].SizeMax.X - mist.SubEmitters[0].SizeMax.Z) < 1e-4f &&
                          mist.SubEmitters[0].SizeMax.X >= 1.0f &&
                          mist.SubEmitters[0].SizeStops is { Count: >= 2 } &&
                          mist.SubEmitters[0].MaterialRef > 0 &&
                          level.Materials.TryGetValue(mist.SubEmitters[0].MaterialRef, out var mistMat) &&
                          mistMat.AlbedoTextureRef == 0 && mistMat.OpacityTextureRef > 0 && mistMat.OpacityChannel == 1;

            var dockMist = level.PlacedEmitters.FirstOrDefault(e =>
                e.ActorName.StartsWith("DustHanging_", StringComparison.OrdinalIgnoreCase));
            bool dockMistOk = dockMist is not null &&
                              dockMist.SubEmitters.Count > 0 &&
                              MathF.Abs(dockMist.SubEmitters[0].SizeMax.X - dockMist.SubEmitters[0].SizeMax.Z) < 1e-4f &&
                              dockMist.SubEmitters[0].SizeMax.X >= 0.8f;

            var fire = level.PlacedEmitters.FirstOrDefault(e =>
                string.Equals(e.Label, "LargeFireFlame", StringComparison.OrdinalIgnoreCase) &&
                e.SubEmitters.Count >= 4);
            bool fireOk = fire is not null &&
                          MathF.Abs(fire.BasisX.Length() - 1f) < 1e-3f &&
                          fire.SubEmitters[0].SizeStops is { Count: >= 4 } fireStops &&
                          fireStops[^1].Size <= 0.1f &&
                          fire.SubEmitters[0].SpinParticles;

            var bubbles = level.PlacedEmitters.FirstOrDefault(e =>
                e.ActorName.StartsWith("Bubbles_512x", StringComparison.OrdinalIgnoreCase));
            bool bubblesOk = bubbles is not null &&
                             bubbles.SubEmitters.Count > 0 &&
                             bubbles.SubEmitters[0].UseRandomSubdivision &&
                             bubbles.SubEmitters[0].MaterialRef > 0 &&
                             level.Materials.TryGetValue(bubbles.SubEmitters[0].MaterialRef, out var bubMat) &&
                             bubMat.AlbedoTextureRef == 0 && bubMat.OpacityTextureRef > 0 && bubMat.OpacityChannel == 1;

            check("polish_b4_0_lighthouse_drips_brine_mist_fire_and_bubbles",
                dripsOk && brineOk && mistOk && dockMistOk && fireOk && bubblesOk,
                $"drips={dripsOk}, brine={brineOk}, mist={mistOk}, dockMist={dockMistOk}, fire={fireOk}, bubbles={bubblesOk}");

            bool introBubblesOk = level.EffectEmitters.TryGetValue("IntroBat_Bubbles", out var introBubbles) &&
                                  introBubbles.SubEmitters.Count >= 1 &&
                                  introBubbles.SubEmitters[0] is { BlendMode: EmitterBlendMode.Additive, MaterialRef: > 0 } introSub &&
                                  level.Materials.TryGetValue(introSub.MaterialRef, out var introMat) &&
                                  introMat.AlbedoTextureRef > 0;
            bool bubblesLitOk = bubbles is not null && bubbles.SubEmitters[0].EnablePerPixelLighting;
            bool dockWarmupOk = dockMist is not null && dockMist.SubEmitters[0].RelativeWarmupTime >= 0.9f;
            var smoke = level.PlacedEmitters.FirstOrDefault(e =>
                string.Equals(e.Label, "LargeFireSmoke", StringComparison.OrdinalIgnoreCase) &&
                e.SubEmitters.Count > 0 && e.SubEmitters[0].LifetimeMax >= 5f);
            bool smokeDragOk = smoke is not null && smoke.SubEmitters[0].VelocityLossAxes.Y >= 0.9f;

            check("polish_b4_0_lighthouse_intro_bubbles_lit_bubbles_warmup_and_smoke_drag",
                introBubblesOk && bubblesLitOk && dockWarmupOk && smokeDragOk,
                $"introBubbles={introBubblesOk}, bubblesLit={bubblesLitOk}, dockWarmup={dockWarmupOk}, smokeDrag={smokeDragOk}");

            var foamIntro = level.PlacedEmitters.FirstOrDefault(e =>
                e.ActorName.Equals("FoamIntro1", StringComparison.OrdinalIgnoreCase));
            bool foamPlanarOk = foamIntro is not null &&
                                foamIntro.SubEmitters.Count > 0 &&
                                foamIntro.SubEmitters[0].DirectionUsage == ParticleDirectionUsage.Normal &&
                                foamIntro.SubEmitters[0].ProjectionNormal.Y >= 0.99f;
            bool smokeLitOk = smoke is not null &&
                              !smoke.SubEmitters[0].ActorUnlit &&
                              smoke.SubEmitters[0].EnableVertexLighting;
            bool introBubblesMetaOk = introBubbles is not null &&
                                      MathF.Abs(introBubbles.LifeSpanSeconds - 15f) < 0.1f &&
                                      introBubbles.SubEmitters.Count >= 3 &&
                                      introBubbles.SubEmitters[0].DirectionUsage == ParticleDirectionUsage.Right &&
                                      MathF.Abs(introBubbles.SubEmitters[0].StartSpinMinDegrees - (-90f)) < 0.1f;

            check("polish_b4_0_lighthouse_planar_foam_lit_smoke_and_bubbles_lifespan",
                foamPlanarOk && smokeLitOk && introBubblesMetaOk,
                $"foamPlanar={foamPlanarOk}, smokeLit={smokeLitOk}, introBubblesMeta={introBubblesMetaOk}");
        }
    }

    private static void CheckLightPaletteSpecularAndEmitterDirectionDefaults(Action<string, bool, string?> check)
    {
        bool enumOrderOk = (int)ParticleDirectionUsage.None == 0 &&
                           (int)ParticleDirectionUsage.Up == 1 &&
                           (int)ParticleDirectionUsage.Right == 2 &&
                           (int)ParticleDirectionUsage.Forward == 3 &&
                           (int)ParticleDirectionUsage.Normal == 4 &&
                           (int)ParticleDirectionUsage.UpAndNormal == 5 &&
                           (int)ParticleDirectionUsage.RightAndNormal == 6 &&
                           (int)ParticleDirectionUsage.Scale == 7;

        var sub = new SubEmitterTemplate(
            "SpriteEmitter", 20, 10f, EmitterCoordinateSystem.Independent, EmitterBlendMode.Translucent,
            0, 0, 1f, 2f, Vector3.One, Vector3.One, Vector3.Zero, Vector3.Zero, Vector3.Zero,
            new UnrealColor(255, 255, 255, 255), new UnrealColor(255, 255, 255, 0),
            false, true, Vector3.Zero, Vector3.Zero, 1, 1, 1f);
        var template = new EffectEmitterTemplate("TestFx", [sub]) { LifeSpanSeconds = 15f };
        var neutralMat = MaterialReader.Neutral(1, "Pkg.Neutral");
        var light = new LevelLight(1, "Light0", LevelLightKind.Omni, Vector3.Zero, Vector3.UnitZ,
            new UnrealColor(255, 204, 128, 255), 0.5f, 3.5f, 45f, false)
        {
            PaletteTextureRef = 42
        };

        check("polish_b1_b4_palette_specular_and_emitter_direction_defaults",
            enumOrderOk &&
            sub.EnableVertexLighting && sub.ActorUnlit &&
            sub.DirectionUsage == ParticleDirectionUsage.None &&
            Vector3.Distance(sub.ProjectionNormal, Vector3.UnitY) < 1e-5f &&
            MathF.Abs(template.LifeSpanSeconds - 15f) < 1e-5f &&
            neutralMat.SpecularColor == new UnrealColor(255, 255, 255, 255) &&
            light.PaletteTextureRef == 42,
            $"enum={enumOrderOk}, vLit={sub.EnableVertexLighting}, unlit={sub.ActorUnlit}, life={template.LifeSpanSeconds}");
    }

    private static void CheckThreeMapsLightSubclassesPalettesAndSpecular(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            var level = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, mapName), decodeTextures: true);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            int paletteTexCount = level.Textures.Values.Count(t => t.Height == 1 && t.Width >= 32 && t.Format == PackagePixelFormat.Rgba8);
            int planarEmitterCount = level.PlacedEmitters
                .Concat(level.EffectEmitters.Values.Select(e => new PlacedEmitterActor(
                    0, e.ClassName, null, null, null, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, false, e.SubEmitters)))
                .SelectMany(e => e.SubEmitters)
                .Count(s => s.DirectionUsage == ParticleDirectionUsage.Normal && s.ProjectionNormal.Length() > 0.99f);
            int tintedSpecCount = level.Materials.Values.Count(m =>
                m.SpecularColor.R != m.SpecularColor.G || m.SpecularColor.G != m.SpecularColor.B);

            check($"polish_b1_b4_map_{key}_light_palettes_planar_emitters_and_specular_color",
                paletteTexCount > 0 && planarEmitterCount > 0 && tintedSpecCount > 0,
                $"palettes={paletteTexCount}, planarEmitters={planarEmitterCount}, tintedSpec={tintedSpecCount}");

            if (mapName != "0-Lighthouse.bsm")
                continue;

            var bathLight1 = level.Lights.FirstOrDefault(l =>
                l.ActorName.Equals("BathLight1", StringComparison.OrdinalIgnoreCase));
            bool bathLight1Ok = bathLight1 is { Kind: LevelLightKind.Omni, Brightness: >= 0.45f, RangeMeters: >= 3.0f } &&
                                bathLight1.Color.R > bathLight1.Color.B;

            var catalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package);
            var flickerLight = catalog.TryGetVisuals("FlickerLight")
                .FirstOrDefault(v => v.SpawnedLight is not null)?.SpawnedLight;
            bool flickerPaletteOk = flickerLight is { LightType: 9, PaletteTextureRef: > 0 } &&
                                    level.Textures.TryGetValue(flickerLight.PaletteTextureRef, out var palTex) &&
                                    palTex.Format == PackagePixelFormat.Rgba8 && palTex.Width >= 128 && palTex.Height == 1;

            bool shaftSpecOk = level.Materials.Values.Any(m =>
                                   m.FullName.EndsWith("lighthouse_tunnel_shader", StringComparison.OrdinalIgnoreCase) &&
                                   m.SpecularColor.R > 220 && m.SpecularColor.B < 160) &&
                               level.Materials.Values.Any(m =>
                                   m.FullName.EndsWith("lighthouse_tunnel_30", StringComparison.OrdinalIgnoreCase) &&
                                   m.SpecularColor.R > 200 && m.SpecularColor.B < 100 &&
                                   m.SpecularBrightness >= 7.5f);
            bool ryanBustMetalOk = level.Materials.Values.Any(m =>
                m.FullName.EndsWith("RyanBust_Diffuse_shader", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.SurfaceType, "ThickMetal", StringComparison.OrdinalIgnoreCase));
            bool masonryStoneOk = level.Materials.Values.Any(m =>
                m.FullName.EndsWith("GraniteMasonry_Shader", StringComparison.OrdinalIgnoreCase) &&
                m.SpecularBrightness >= 5f);

            check("polish_b1_0_lighthouse_bathlight1_flicker_palette_and_materials",
                bathLight1Ok && flickerPaletteOk && shaftSpecOk && ryanBustMetalOk && masonryStoneOk,
                $"bathLight1={bathLight1Ok}, flickerPalette={flickerPaletteOk}, shaftSpec={shaftSpecOk}, ryanBustMetal={ryanBustMetalOk}, masonryStone={masonryStoneOk}");

            bool litAdditiveMistOk = level.PlacedEmitters.Any(e =>
                e.SubEmitters.Any(s =>
                    s.BlendMode == EmitterBlendMode.Additive &&
                    !s.ActorUnlit &&
                    s.EnableVertexLighting));
            bool unlitAdditiveBubblesOk = level.EffectEmitters.TryGetValue("IntroBat_Bubbles", out var introBubblesTpl) &&
                                          introBubblesTpl.SubEmitters.Count >= 3 &&
                                          introBubblesTpl.SubEmitters.All(s =>
                                              s.BlendMode == EmitterBlendMode.Additive && s.ActorUnlit);
            bool lightSkinActionOk = level.ScriptGraph.Nodes.Any(n =>
                n.ClassName.Equals("ActionSetProperty", StringComparison.OrdinalIgnoreCase) &&
                n.Properties.TryGetValue("Property", out var prop) &&
                string.Equals(prop?.ToString(), "Skins", StringComparison.OrdinalIgnoreCase));

            check("polish_b1_b4_0_lighthouse_additive_unlit_distinction_and_skin_actions",
                litAdditiveMistOk && unlitAdditiveBubblesOk && lightSkinActionOk,
                $"litAddMist={litAdditiveMistOk}, unlitAddBubbles={unlitAdditiveBubblesOk}, lightSkinAct={lightSkinActionOk}");
        }
    }

    private static void CheckDescentGlassSpecMaskAndSkylightContracts(Action<string, bool, string?> check)
    {
        // 1. Opaque DXT1 / L8 channel-0 specular/gloss masks resolve to RGB luminance (-1),
        //    while DXT5 alpha masks and normal maps bound as ch=0 stay untouched.
        int dxt1SpecCh = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(101, 0, 202, PackagePixelFormat.Dxt1);
        int l8SpecCh = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(101, 0, 202, PackagePixelFormat.L8);
        int dxt5AlphaCh = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(101, 0, 202, PackagePixelFormat.Dxt5);
        int dxt1NormalCh = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(202, 0, 202, PackagePixelFormat.Dxt1);
        int explicitCh = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(101, 3, 202, PackagePixelFormat.Dxt1);
        bool maskChannelOk = dxt1SpecCh == -1 && l8SpecCh == -1 && dxt5AlphaCh == 0 && dxt1NormalCh == 0 && explicitCh == 3;

        // 2. Specular mask gain compensates low-value DXT1 spec maps paired with SpecularBrightness > 1
        //    while remaining neutral (1.0) for low/matte SpecularBrightness <= 1.
        float matteGain = Ue2PbrMaterialRules.ComputeSpecularMaskGain(0.5f);
        float bronzeGain = Ue2PbrMaterialRules.ComputeSpecularMaskGain(1.9f);
        float highMetalGain = Ue2PbrMaterialRules.ComputeSpecularMaskGain(10.0f);
        bool specGainOk = matteGain == 1.0f &&
                          bronzeGain > 1.2f && bronzeGain < 1.5f &&
                          highMetalGain > 2.0f && highMetalGain <= 2.25f;

        // 3. UE2 gamma-space EmissiveColor * EmissiveBrightness lifts dark sRGB tints without
        //    introducing a discontinuity near emPeak = 0.85 or altering white tints.
        var skylightEm = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(60, 35, 26, 255), 4.28f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var whiteEm = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 4.28f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var belowThreshold = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(216, 170, 120, 255), 1.02f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var aboveThreshold = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(218, 172, 121, 255), 1.02f, hasEmissiveMask: true, isMaskedColorEmission: false);
        float belowLinearPeak = MathF.Pow(belowThreshold.ColorR, 2.2f) * belowThreshold.Energy;
        float aboveLinearPeak = MathF.Pow(aboveThreshold.ColorR, 2.2f) * aboveThreshold.Energy;
        float rawSkylightLinear = MathF.Pow(60f / 255f, 2.2f) * 4.0f;
        bool gammaEmissiveOk = skylightEm.ColorR >= 0.999f &&
                               skylightEm.Energy > rawSkylightLinear * 4.0f &&
                               MathF.Abs(whiteEm.Energy - 4.0f) < 0.01f &&
                               MathF.Abs(belowLinearPeak - aboveLinearPeak) < 0.05f;

        // 4. Bone-attached cabin omni keeps exact 1.0x radius + shadows + warm lift, and
        //    long-range effect spotlight widens range/flattens cone without extreme energy spike.
        var cabinScaling = Ue2PbrMaterialRules.ComputeAttachedSpawnedLightScaling(
            isSpot: false, enabled: true, attachmentBone: "BathyInLight4", lightType: 1, radiusMeters: 3.0f, brightness: 0.25f);
        var smallOmniScaling = Ue2PbrMaterialRules.ComputeAttachedSpawnedLightScaling(
            isSpot: false, enabled: true, attachmentBone: null, lightType: 1, radiusMeters: 3.0f, brightness: 0.25f);
        var headlightScaling = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot: true, radiusMeters: 25.0f);
        var shortSpotScaling = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot: true, radiusMeters: 8.0f);
        bool lightScalingOk = MathF.Abs(cabinScaling.RangeMeters - 3.0f) < 0.01f &&
                              cabinScaling.EnableShadows &&
                              cabinScaling.EnergyScale > 1.5f && cabinScaling.EnergyScale <= 2.6f &&
                              !smallOmniScaling.EnableShadows && MathF.Abs(smallOmniScaling.RangeMeters - 3.75f) < 0.01f &&
                              headlightScaling.RangeMeters >= 40f &&
                              headlightScaling.EnergyScale > 1.0f && headlightScaling.EnergyScale <= 1.25f &&
                              headlightScaling.SpotAngleAttenuationOverride is > 0.4f and < 0.7f &&
                              shortSpotScaling.EnergyScale == 1.0f;

        check("polish_b1_descent_glass_spec_mask_and_skylight_contracts",
            maskChannelOk && specGainOk && gammaEmissiveOk && lightScalingOk,
            $"maskCh={maskChannelOk}, specGain={specGainOk}, gammaEm={gammaEmissiveOk} (skyE={skylightEm.Energy:F2}, contDiff={MathF.Abs(belowLinearPeak - aboveLinearPeak):F3}), lights={lightScalingOk}");
    }

    private static void CheckThreeMapsDescentGlassSpecMaskAndSkylight(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string catalogPath = Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc");
        var originalBulk = File.Exists(catalogPath) ? new BulkTextureCatalog(catalogPath) : null;

        foreach (string mapName in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, originalBulk, null, decodeTextures: true);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            int singleSidedTransparent = level.Materials.Values.Count(m =>
                !m.TwoSided && (m.BlendMode == MaterialBlendMode.Transparent || m.ShaderKind == MaterialShaderKind.Glass));
            int dxt1AlphaChannelSpecMasks = level.Materials.Values.Count(m =>
                m.SpecularMaskRef > 0 && m.SpecularMaskChannel == 0 &&
                level.Textures.TryGetValue(m.SpecularMaskRef, out var tex) &&
                tex.Format is PackagePixelFormat.Dxt1 or PackagePixelFormat.L8);

            check($"polish_b1_map_{key}_single_sided_glass_and_dxt1_spec_masks",
                singleSidedTransparent > 0 && dxt1AlphaChannelSpecMasks >= 25,
                $"singleSidedTrans={singleSidedTransparent}, dxt1Ch0Spec={dxt1AlphaChannelSpecMasks}");

            if (mapName != "0-Lighthouse.bsm")
                continue;

            bool windowMatOk = level.Materials.Values.Any(m =>
                m.FullName.EndsWith("Window_Mat", StringComparison.OrdinalIgnoreCase) &&
                !m.TwoSided &&
                string.Equals(m.SurfaceType, "ThickGlass", StringComparison.OrdinalIgnoreCase) &&
                m.BlendMode == MaterialBlendMode.Transparent &&
                m.OpacityTextureRef > 0 &&
                m.OpacityTextureRef == m.AlbedoTextureRef &&
                m.OpacityChannel != 0);

            bool bathysphereSpecMaskOk = level.Materials.Values.Any(m =>
                m.FullName.EndsWith("Bathysphere_mat", StringComparison.OrdinalIgnoreCase) &&
                m.SpecularMaskRef > 0 && m.SpecularMaskChannel == 0 &&
                level.Textures.TryGetValue(m.SpecularMaskRef, out var specTex) &&
                specTex.Format == PackagePixelFormat.Dxt1);

            bool skylightEmissiveOk = level.Materials.Values.Any(m =>
                m.FullName.EndsWith("TowerTopSextant_Shader", StringComparison.OrdinalIgnoreCase) &&
                m.EmissionTextureRef > 0 &&
                m.EmissiveMaskRef > 0 &&
                m.EmissiveBrightness > 4.0f &&
                MathF.Max(m.EmissiveColor.Rf, MathF.Max(m.EmissiveColor.Gf, m.EmissiveColor.Bf)) < 0.30f);

            var allAliveSpawns = level.AliveVisualSpawnBindings.Concat(level.SpawnedVisualSpawnBindings);
            bool cabinOmniOk = allAliveSpawns.Any(b =>
                b.IsSpawnedLight &&
                string.Equals(b.AttachmentBone, "BathyInLight4", StringComparison.OrdinalIgnoreCase) &&
                b.SpawnedLightType == 1 &&
                b.SpawnedLightEffect == 0 &&
                b.SpawnedLightRadius >= 2.5f && b.SpawnedLightRadius <= 3.2f &&
                b.SpawnedLightBrightness > 0.1f && b.SpawnedLightBrightness <= 0.45f);

            var catalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package);
            var lightEndSpot = catalog.TryGetVisuals("LightEnd")
                .FirstOrDefault(v => v.SpawnedLight is not null)?.SpawnedLight;
            bool longRangeHeadlightOk = lightEndSpot is { LightEffect: 2, RadiusMeters: >= 20f, Brightness: >= 3.5f };

            check("polish_b1_0_lighthouse_descent_cabin_glass_spec_headlight_and_skylight",
                windowMatOk && bathysphereSpecMaskOk && skylightEmissiveOk && cabinOmniOk && longRangeHeadlightOk,
                $"window={windowMatOk}, bathySpec={bathysphereSpecMaskOk}, skylight={skylightEmissiveOk}, cabinOmni={cabinOmniOk}, headlight={longRangeHeadlightOk}");
        }
    }

    private static void CheckBlockALightingColorCycleReverbAndBurstContracts(Action<string, bool, string?> check)
    {
        // 1. Linear room light energy + dormant 0.01 cutoff + steep short-range attenuation
        //    prevent dense interiors (like 1-Welcome Kashmir/Arrival) from washing out while
        //    preserving long-range architectural spotlights (>= 18m).
        bool energyOk = Ue2PbrMaterialRules.ComputeOmniEnergy(0.01f) == 0f &&
                        Ue2PbrMaterialRules.ComputeSpotEnergy(0.01f) == 0f &&
                        MathF.Abs(Ue2PbrMaterialRules.ComputeOmniEnergy(0.50f) - 0.675f) < 0.01f &&
                        MathF.Abs(Ue2PbrMaterialRules.ComputeOmniEnergy(1.00f) - 1.35f) < 0.01f &&
                        Ue2PbrMaterialRules.ComputeSpotEnergy(1.00f) > 1.65f &&
                        Ue2PbrMaterialRules.ComputeSpotEnergy(1.00f) < 1.85f;
        bool attenOk = MathF.Abs(Ue2PbrMaterialRules.ComputeOmniAttenuation(4.0f) - 1.65f) < 0.01f &&
                       MathF.Abs(Ue2PbrMaterialRules.ComputeOmniAttenuation(10.0f) - 1.35f) < 0.01f &&
                       Ue2PbrMaterialRules.ComputeOmniAttenuation(22.0f) < 1.25f &&
                       MathF.Abs(Ue2PbrMaterialRules.ComputeSpotAttenuation(8.0f) - 1.50f) < 0.01f &&
                       Ue2PbrMaterialRules.ComputeSpotAttenuation(20.0f) <= 0.80f;

        check("polish_r2_blockA_lighting_energy_and_attenuation_regression_guard",
            energyOk && attenOk,
            $"energy={energyOk}, atten={attenOk}, omni05={Ue2PbrMaterialRules.ComputeOmniEnergy(0.5f):F3}, omniR4={Ue2PbrMaterialRules.ComputeOmniAttenuation(4f):F2}, spotR20={Ue2PbrMaterialRules.ComputeSpotAttenuation(20f):F2}");

        // 2. Multi-stop ColorCycle selects brightest stop and keeps additive pulse bright.
        UnrealColor[] electricStops =
        [
            new(0, 63, 210, 0),
            new(18, 53, 82, 0),
            new(145, 219, 255, 0),
            new(20, 36, 80, 0)
        ];
        var addPair = Ue2PbrMaterialRules.ComputeColorCyclePair(electricStops, isAdditive: true);
        var opaquePair = Ue2PbrMaterialRules.ComputeColorCyclePair(electricStops, isAdditive: false);
        bool cycleOk = addPair.ColorB.B == 255 && addPair.ColorB.G >= 210 && addPair.ColorB.R >= 140 &&
                       addPair.ColorA.B >= 135 &&
                       opaquePair.ColorB == new UnrealColor(145, 219, 255, 0) &&
                       opaquePair.ColorA == new UnrealColor(20, 36, 80, 0);

        check("polish_r2_blockA_color_cycle_peak_preservation",
            cycleOk,
            $"addA={addPair.ColorA}, addB={addPair.ColorB}, opA={opaquePair.ColorA}, opB={opaquePair.ColorB}");

        // 3. Reverb presets stay energy-balanced (Dry + Wet <= 1.15) to avoid clipping multi-layer spatial SFX.
        bool reverbOk = true;
        foreach (AudioReverbPreset preset in Enum.GetValues<AudioReverbPreset>())
        {
            var s = AudioDirector.GetPresetSettings(preset);
            if (s.Dry + s.Wet > 1.15f)
                reverbOk = false;
        }
        check("polish_r2_blockA_reverb_headroom_budget", reverbOk, null);
    }

    private static void CheckThreeMapsBlockARegressionStop(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            if (mapName == "1-Welcome.bsm")
            {
                bool eyeVeinsFinite = level.EffectEmitters.TryGetValue("Rec_EyeVeins", out var eyeVeins) &&
                                      eyeVeins.SubEmitters.Count >= 3 &&
                                      eyeVeins.SubEmitters.All(s => s.IsOneShot && s.LifetimeMax <= 2.5f);
                bool waterPourContinuous = level.EffectEmitters.TryGetValue("Wel_BathyWaterPour", out var wp) &&
                                           wp.SubEmitters.Count > 0 &&
                                           wp.SubEmitters.All(s => !s.IsOneShot);
                var handMat = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.EndsWith("HandElectric_Shader", StringComparison.OrdinalIgnoreCase));
                bool handElectricOk = handMat?.EmissiveColorCycle is { Colors.Count: >= 2 } cyc &&
                                      Ue2PbrMaterialRules.ComputeColorCyclePair(cyc.Colors, isAdditive: true).ColorB.B == 255;

                check($"polish_r2_blockA_{key}_plasmid_burst_and_hand_electric",
                    eyeVeinsFinite && waterPourContinuous && handElectricOk,
                    $"eyeVeinsFinite={eyeVeinsFinite}, waterPourCont={waterPourContinuous}, handElectric={handElectricOk}");
            }
            else if (mapName == "0-Lighthouse.bsm")
            {
                bool continuousFireOk = level.PlacedEmitters.Any(e =>
                    string.Equals(e.Label, "LargeFireFlame", StringComparison.OrdinalIgnoreCase) &&
                    e.SubEmitters.Any(s => !s.IsOneShot));
                bool finiteDebrisOk = level.PlacedEmitters.Any(e =>
                    string.Equals(e.Label, "PlaneJunkShoe", StringComparison.OrdinalIgnoreCase) &&
                    e.SubEmitters.Any(s => s.ClassName.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase) && s.IsOneShot && s.LifetimeMax >= 20f) &&
                    e.SubEmitters.Any(s => s.ClassName.Equals("SpriteEmitter", StringComparison.OrdinalIgnoreCase) && !s.IsOneShot));
                bool doorHasTwoOutwardPanes = false;
                if (level.StaticMeshes.Values.FirstOrDefault(m =>
                        m.Name.Equals("bat_vehicledoor", StringComparison.OrdinalIgnoreCase)) is { } doorSm)
                {
                    var glassSec = doorSm.Sections.FirstOrDefault(s => s.MaterialIndex == 1);
                    if (glassSec is not null && glassSec.TriangleCount >= 12)
                    {
                        int negX = 0, posX = 0;
                        for (int i = 0; i < glassSec.TriangleCount; i++)
                        {
                            var vn = doorSm.Normals[doorSm.Indices[glassSec.FirstIndex + i * 3]];
                            if (vn.X < -0.5f) negX++; else if (vn.X > 0.5f) posX++;
                        }
                        doorHasTwoOutwardPanes = negX >= 6 && posX >= 6;
                    }
                }

                check($"polish_r2_blockA_{key}_fire_debris_and_door_glass",
                    continuousFireOk && finiteDebrisOk && doorHasTwoOutwardPanes,
                    $"contFire={continuousFireOk}, finiteDebris={finiteDebrisOk}, doorPanes={doorHasTwoOutwardPanes}");
            }
            else
            {
                int totalEmitters = level.EffectEmitters.Count;
                int finiteBursts = level.EffectEmitters.Values.Count(e => e.SubEmitters.Count > 0 && e.SubEmitters.All(s => s.IsOneShot));
                check($"polish_r2_blockA_{key}_emitter_burst_classification",
                    totalEmitters > 0 && finiteBursts > 0,
                    $"emitters={totalEmitters}, finiteBursts={finiteBursts}");
            }
        }
    }

    private static void CheckBlockBDxtMipDownsamplingContracts(Action<string, bool, string?> check)
    {
        // Build a 16x16 DXT1/DXT3/DXT5 texture (4x4 blocks) with black outer ring and bright yellow 2x2 center blocks.
        // Truncate after mip 0 so BuildCompleteDxtMipChain must synthesize mip 1 (8x8 = 2x2 blocks) down to 1x1.
        ushort black565 = 0x0000;
        ushort yellow565 = 0xFFE0; // R=31, G=63, B=0

        foreach (var fmt in new[] { PackagePixelFormat.Dxt1, PackagePixelFormat.Dxt3, PackagePixelFormat.Dxt5 })
        {
            int blockBytes = fmt == PackagePixelFormat.Dxt1 ? 8 : 16;
            int colorOff = fmt == PackagePixelFormat.Dxt1 ? 0 : 8;
            var mip0 = new byte[4 * 4 * blockBytes];
            for (int by = 0; by < 4; by++)
            {
                for (int bx = 0; bx < 4; bx++)
                {
                    bool center = bx is 1 or 2 && by is 1 or 2;
                    int off = (by * 4 + bx) * blockBytes;
                    if (fmt == PackagePixelFormat.Dxt3)
                    {
                        byte aFill = center ? (byte)0xFF : (byte)0x11;
                        for (int i = 0; i < 8; i++) mip0[off + i] = aFill;
                    }
                    else if (fmt == PackagePixelFormat.Dxt5)
                    {
                        mip0[off + 0] = center ? (byte)255 : (byte)20;
                        mip0[off + 1] = center ? (byte)255 : (byte)20;
                    }
                    ushort c = center ? yellow565 : black565;
                    mip0[off + colorOff + 0] = (byte)(c & 0xFF);
                    mip0[off + colorOff + 1] = (byte)(c >> 8);
                    mip0[off + colorOff + 2] = (byte)(c & 0xFF);
                    mip0[off + colorOff + 3] = (byte)(c >> 8);
                }
            }

            byte[] chain = TextureReader.BuildCompleteDxtMipChain(fmt, 16, 16, mip0);
            int expectedSize = TextureReader.CalculateFullMipChainSize(fmt, 16, 16);
            int mip1Start = TextureReader.CalculateMipByteSize(fmt, 16, 16);
            // Each of the 4 blocks in mip 1 (8x8) averages 1 bright yellow + 3 black sub-quadrants -> non-zero color!
            bool mip1HasBrightEndpoints = true;
            for (int b = 0; b < 4; b++)
            {
                int bOff = mip1Start + b * blockBytes + colorOff;
                ushort c0 = BitConverter.ToUInt16(chain, bOff);
                int r = (c0 >> 11) & 31;
                int g = (c0 >> 5) & 63;
                if (r < 12 || g < 24)
                    mip1HasBrightEndpoints = false;
            }

            // Also verify spatial variance on a 32x32 texture (8x8 blocks -> mip1 16x16 = 4x4 blocks: corner dark, center bright).
            var mip0Large = new byte[8 * 8 * blockBytes];
            for (int by = 0; by < 8; by++)
            {
                for (int bx = 0; bx < 8; bx++)
                {
                    bool center = bx is >= 2 and <= 5 && by is >= 2 and <= 5;
                    int off = (by * 8 + bx) * blockBytes;
                    if (fmt == PackagePixelFormat.Dxt3)
                    {
                        byte aFill = center ? (byte)0xFF : (byte)0x00;
                        for (int i = 0; i < 8; i++) mip0Large[off + i] = aFill;
                    }
                    else if (fmt == PackagePixelFormat.Dxt5)
                    {
                        mip0Large[off + 0] = center ? (byte)255 : (byte)0;
                        mip0Large[off + 1] = center ? (byte)255 : (byte)0;
                    }
                    ushort c = center ? yellow565 : black565;
                    mip0Large[off + colorOff + 0] = (byte)(c & 0xFF);
                    mip0Large[off + colorOff + 1] = (byte)(c >> 8);
                    mip0Large[off + colorOff + 2] = (byte)(c & 0xFF);
                    mip0Large[off + colorOff + 3] = (byte)(c >> 8);
                }
            }
            byte[] chainLarge = TextureReader.BuildCompleteDxtMipChain(fmt, 32, 32, mip0Large);
            int mip1LargeStart = TextureReader.CalculateMipByteSize(fmt, 32, 32);
            ushort cornerC0 = BitConverter.ToUInt16(chainLarge, mip1LargeStart + colorOff);
            ushort centerC0 = BitConverter.ToUInt16(chainLarge, mip1LargeStart + (1 * 4 + 1) * blockBytes + colorOff);
            bool spatialContrast = cornerC0 == 0 && ((centerC0 >> 11) & 31) >= 24;
            bool alphaPreserved = fmt switch
            {
                PackagePixelFormat.Dxt3 => chainLarge[mip1LargeStart] == 0x00 && chainLarge[mip1LargeStart + (1 * 4 + 1) * blockBytes] == 0xFF,
                PackagePixelFormat.Dxt5 => chainLarge[mip1LargeStart] == 0 && chainLarge[mip1LargeStart + (1 * 4 + 1) * blockBytes] >= 240,
                _ => true
            };

            check($"polish_r2_blockB_dxt_spatial_mip_downsample_{fmt.ToString().ToLowerInvariant()}",
                chain.Length == expectedSize && mip1HasBrightEndpoints && spatialContrast && alphaPreserved,
                $"len={chain.Length}/{expectedSize}, bright={mip1HasBrightEndpoints}, corner=0x{cornerC0:X4}, center=0x{centerC0:X4}, alpha={alphaPreserved}");
        }
    }

    private static void CheckThreeMapsBlockBFunctionAudioProjectorAndPortholes(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            var boundLightRefs = new HashSet<int>();
            foreach (var inst in level.Instances)
            {
                if (inst.MaterialLightBindings is not { Count: > 0 } bindings) continue;
                foreach (var b in bindings)
                    boundLightRefs.Add(b.LightExportRef);
            }

            var zeroRadiusLights = level.Lights.Where(l => l.RangeMeters <= 0.01f).ToList();
            bool allZeroRadiusBound = zeroRadiusLights.All(l => boundLightRefs.Contains(l.ActorExportRef));
            int expectedMin = mapName switch
            {
                "0-Lighthouse.bsm" => 1,
                "1-Welcome.bsm" => 1,
                _ => 25
            };
            check($"polish_r2_blockB_{key}_zero_radius_material_driver_lights",
                zeroRadiusLights.Count >= expectedMin && allZeroRadiusBound,
                $"zeroRadius={zeroRadiusLights.Count} (min={expectedMin}), allBound={allZeroRadiusBound}");

            if (mapName == "0-Lighthouse.bsm")
            {
                var frontDoor = level.Doors.FirstOrDefault(d =>
                    d.Label.Equals("Int_FrontDoor0", StringComparison.OrdinalIgnoreCase));
                bool doorStepsOk = frontDoor is not null &&
                                   !frontDoor.BlocksPlayers &&
                                   !frontDoor.CanBeUsed &&
                                   frontDoor.ScriptedSequenceSteps.Any(s => string.Equals(s.AnimationName, "FrontDoor_Open", StringComparison.OrdinalIgnoreCase)) &&
                                   frontDoor.ScriptedSequenceSteps.Any(s => string.Equals(s.AnimationName, "FrontDoor_Close", StringComparison.OrdinalIgnoreCase));
                bool doorBlockVolOk = level.Volumes.Any(v =>
                    v.Kind == LevelVolumeKind.Blocking &&
                    string.Equals(v.Label, "DoorBlock", StringComparison.OrdinalIgnoreCase));
                check("polish_r2_blockB_0_lighthouse_front_door_sequence_and_block",
                    doorStepsOk && doorBlockVolOk,
                    $"doorStepsOk={doorStepsOk}, steps={frontDoor?.ScriptedSequenceSteps.Count ?? 0}, doorBlock={doorBlockVolOk}");

                int rtaPortholeDriverCount = level.Instances.Count(inst =>
                    inst.MaterialLightBindings is { Count: > 0 } bindings &&
                    bindings.Any(b => zeroRadiusLights.Any(zl => zl.ActorExportRef == b.LightExportRef && zl.Brightness >= 2.5f)));
                check("polish_r2_blockB_0_lighthouse_rta_porthole_driver_bindings",
                    rtaPortholeDriverCount >= 11,
                    $"boundPortholes={rtaPortholeDriverCount}");

                var catalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package, defaults);
                var uwSounds = catalog.TryGetSounds("UnderWaterAudio");
                bool uwAudioOk = uwSounds.Any(s => s.IsLocal && s.SoundNames.Any(n =>
                    n.Contains("scripted_0_underwater", StringComparison.OrdinalIgnoreCase)));
                var engineNotifies = AnimationEffectNotifyReader.Read(level.Package, "EngineSink", defaults);
                bool engineNotifiesOk = engineNotifies.TryGetValue("EngineFall_Sink", out var sinkEvents) &&
                                        sinkEvents.Any(e => e.EventName.Equals("PlaneImpact", StringComparison.OrdinalIgnoreCase)) &&
                                        sinkEvents.Any(e => e.EventName.Equals("TailSparkingSound", StringComparison.OrdinalIgnoreCase)) &&
                                        sinkEvents.Any(e => e.EventName.Equals("TailSparking", StringComparison.OrdinalIgnoreCase));
                check("polish_r2_blockB_0_lighthouse_underwater_audio_and_setpiece_notifies",
                    uwAudioOk && engineNotifiesOk,
                    $"uwAudio={uwAudioOk}, engineNotifies={engineNotifiesOk}");
            }
        }
    }

    private static void CheckBlockCDirectionalLightEmissiveAndBspZoneContracts(Action<string, bool, string?> check)
    {
        float dormantDir = Ue2PbrMaterialRules.ComputeDirectionalEnergy(0.005f);
        float moonDir = Ue2PbrMaterialRules.ComputeDirectionalEnergy(0.75f);
        float clampedDir = Ue2PbrMaterialRules.ComputeDirectionalEnergy(10.0f);
        float nanDir = Ue2PbrMaterialRules.ComputeDirectionalEnergy(float.NaN);
        check("polish_r2_blockC_directional_energy_rules",
            dormantDir == 0f && nanDir == 0f && moonDir > 0.95f && moonDir < 1.3f && MathF.Abs(clampedDir - 2.8f) < 0.01f,
            $"dormant={dormantDir}, moon={moonDir:F2}, clamped={clampedDir:F2}, nan={nanDir}");

        var lanternEm = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(248, 197, 139, 255), 8.16f, hasEmissiveMask: false, isMaskedColorEmission: false);
        var lowEm = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 4.0f, hasEmissiveMask: false, isMaskedColorEmission: false);
        check("polish_r2_blockC_high_brightness_lamp_emissive_scaling",
            lanternEm.Energy > 3.2f && lanternEm.Energy <= 4.5f && MathF.Abs(lowEm.Energy - 1.8f) < 0.01f,
            $"lanternEnergy={lanternEm.Energy:F2}, lowEnergy={lowEm.Energy:F2}");

        // Synthetic 1-node BSP split plane along UE Z (Godot Y) = 0 -> FrontZone=3 (back side), BackZone=7 (front side).
        var bsp = new BspModel(
            ExportRef: 1,
            Vectors: [],
            Points: [],
            Nodes: [new BspNode(new Vector4(0f, 0f, 1f, 0f), 0, 0, Back: -1, Front: -1, FrontZone: 3, BackZone: 7, VertexCount: 0, Flags: 0, LightMap: -1)],
            Surfaces: [],
            VertPointIndices: []);
        int aboveZone = BspModelReader.FindZoneNumberAt(bsp, new Vector3(0f, 5f, 0f));
        int belowZone = BspModelReader.FindZoneNumberAt(bsp, new Vector3(0f, -5f, 0f));
        int nullZone = BspModelReader.FindZoneNumberAt(null, Vector3.Zero);
        check("polish_r2_blockC_bsp_zone_lookup_contract",
            aboveZone == 7 && belowZone == 3 && nullZone == -1,
            $"above={aboveZone}, below={belowZone}, null={nullZone}");
    }

    private static void CheckThreeMapsBlockCOceanUnderwaterFireAndMoonlight(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            var dirLights = level.Lights.Where(l => l.Kind == LevelLightKind.Directional).ToList();
            if (mapName == "0-Lighthouse.bsm")
            {
                var worldMoonlights = dirLights.Where(l => l.SpecialLitChannel == 0).ToList();
                bool moonOk = worldMoonlights.Count == 1 &&
                              worldMoonlights[0].ZoneNumber > 0 &&
                              level.Zones.Any(z => z.ZoneNumber == worldMoonlights[0].ZoneNumber && string.IsNullOrWhiteSpace(z.ReverbName));
                check("polish_r2_blockC_0_lighthouse_directional_moonlight_and_zone",
                    moonOk,
                    $"dirTotal={dirLights.Count}, worldMoon={worldMoonlights.Count}, zone={worldMoonlights.FirstOrDefault()?.ZoneNumber ?? -1}");

                var shoeEmitter = level.PlacedEmitters.FirstOrDefault(e =>
                    string.Equals(e.Label, "PlaneJunkShoe", StringComparison.OrdinalIgnoreCase));
                var shoeMeshSub = shoeEmitter?.SubEmitters.FirstOrDefault(s =>
                    s.ClassName.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase));
                var junkMeshSubs = level.PlacedEmitters
                    .Where(e => string.Equals(e.Label, "PlaneJunkEmitter", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(e => e.SubEmitters)
                    .Where(s => s.ClassName.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                bool meshScaleOk = shoeMeshSub is not null && shoeMeshSub.SizeMax.X >= 3.5f &&
                                   junkMeshSubs.Count >= 2 && junkMeshSubs.All(s => s.SizeMax.X >= 1.5f);
                check("polish_r2_blockC_0_lighthouse_mesh_emitter_unitless_scale",
                    meshScaleOk,
                    $"shoeScale={shoeMeshSub?.SizeMax.X ?? 0f:F2}, junkCount={junkMeshSubs.Count}, junkMinMax={junkMeshSubs.Select(s => s.SizeMax.X).DefaultIfEmpty(0f).Min():F2}");

                bool hasDarkOcean = level.Materials.Values.Any(m =>
                    m.ShaderKind == MaterialShaderKind.Fluid &&
                    m.AlbedoTextureRef == 0 && m.OpacityTextureRef == 0 &&
                    m.NormalTextureRef > 0 && m.DiffuseColor.R < 32);
                bool hasUnderside = level.Materials.Values.Any(m =>
                    m.ShaderKind == MaterialShaderKind.Fluid &&
                    m.AlbedoTextureRef == 0 && m.OpacityTextureRef == 0 &&
                    m.SpecularTextureRef > 0 && m.DiffuseColor.R >= 64);
                bool hasTexturedFoam = level.Materials.Values.Any(m =>
                    m.ShaderKind == MaterialShaderKind.Fluid &&
                    m.AlbedoTextureRef > 0 && m.OpacityTextureRef > 0 &&
                    m.DiffuseUvAnimator is not null);
                bool hasDenseUwZone = level.Zones.Any(z =>
                    z.DistanceFogEnabled && z.FogEndMeters > 0f && z.FogEndMeters <= 25f &&
                    z.MaxFogContribution >= 0.85f && string.IsNullOrWhiteSpace(z.ReverbName));
                check("polish_r2_blockC_0_lighthouse_fluid_and_underwater_zone_contracts",
                    hasDarkOcean && hasUnderside && hasTexturedFoam && hasDenseUwZone,
                    $"ocean={hasDarkOcean}, underside={hasUnderside}, foam={hasTexturedFoam}, uwZone={hasDenseUwZone}");
            }
            else
            {
                // On 1-Welcome and 1-Medical, LE_NonIncidence (effect=3) lights must remain Omni (0 Directional lights).
                check($"polish_r2_blockC_{key}_no_spurious_directional_lights",
                    dirLights.Count == 0,
                    $"dirLights={dirLights.Count}");

                // Non-zero MeshEmitter StartSizeRange values must be decoded as unitless scale multipliers (>= 0.08, with >= 1.0 meshes present).
                var nonZeroMeshSubs = level.PlacedEmitters
                    .SelectMany(e => e.SubEmitters)
                    .Concat(level.EffectEmitters.Values.SelectMany(t => t.SubEmitters))
                    .Where(s => s.ClassName.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase) && s.SizeMax.X > 1e-4f)
                    .ToList();
                bool meshScalesUnshrunk = nonZeroMeshSubs.Count > 0 &&
                                          nonZeroMeshSubs.All(s => s.SizeMax.X >= 0.08f) &&
                                          nonZeroMeshSubs.Any(s => s.SizeMax.X >= 1.0f);
                check($"polish_r2_blockC_{key}_mesh_emitter_scales_unshrunk",
                    meshScalesUnshrunk,
                    $"count={nonZeroMeshSubs.Count}, minMaxX={nonZeroMeshSubs.Select(s => s.SizeMax.X).DefaultIfEmpty(0f).Min():F3}, maxMaxX={nonZeroMeshSubs.Select(s => s.SizeMax.X).DefaultIfEmpty(0f).Max():F2}");

                if (mapName == "1-Welcome.bsm")
                {
                    bool interiorFogSafe = level.Zones
                        .Where(z => !string.IsNullOrWhiteSpace(z.ReverbName))
                        .All(z => !z.DistanceFogEnabled || z.MaxFogContribution < 0.15f);
                    check("polish_r2_blockC_1_welcome_interiors_fog_free",
                        interiorFogSafe,
                        $"reverbZones={level.Zones.Count(z => !string.IsNullOrWhiteSpace(z.ReverbName))}");
                }
            }
        }
    }

    private static void CheckBlockDHighIntensityNeonEmissiveContracts(Action<string, bool, string?> check)
    {
        var moderate = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 4.28f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var cohenNeon = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 8.72f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var scraperWin = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 211, 130, 255), 20.0f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var tealNeon = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(56, 165, 95, 255), 18.28f, hasEmissiveMask: true, isMaskedColorEmission: false);
        var wallLight = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 253, 223, 255), 9.0f, hasEmissiveMask: false, isMaskedColorEmission: false);

        check("polish_r2_blockD_high_intensity_neon_emissive_scaling",
            MathF.Abs(moderate.Energy - 4.0f) < 0.01f &&
            cohenNeon.Energy > 5.0f && cohenNeon.Energy < 6.0f &&
            scraperWin.Energy >= 9.0f && scraperWin.Energy <= 9.5f &&
            tealNeon.Energy > 4.5f && tealNeon.Energy <= 9.5f &&
            wallLight.Energy > 4.0f && wallLight.Energy <= 5.2f,
            $"mod={moderate.Energy:F2}, cohen={cohenNeon.Energy:F2}, scraper={scraperWin.Energy:F2}, teal={tealNeon.Energy:F2}, wall={wallLight.Energy:F2}");
    }

    private static void CheckThreeMapsBlockDRaptureRevealFogAndNeon(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();

            int deepSeaVistaZones = level.Zones.Count(z =>
                z.DistanceFogEnabled &&
                string.IsNullOrWhiteSpace(z.ReverbName) &&
                z.FogEndMeters >= 200f &&
                z.MaxFogContribution >= 0.25f &&
                (z.FogColor.Gf >= 0.20f || z.FogColor.Bf >= 0.20f));

            if (mapName == "0-Lighthouse.bsm")
            {
                int highBrightNeonCount = level.Materials.Values.Count(m =>
                    m.EmissionTextureRef > 0 && m.EmissiveMaskRef > 0 && m.EmissiveBrightness >= 6.0f);
                bool hasCityGlowBeam = level.Materials.Values.Any(m =>
                    m.ShaderKind == MaterialShaderKind.LightBeam && m.EmissiveBrightness >= 4.0f);
                int skybridgeRangeLights = level.Lights.Count(l =>
                    l.Kind == LevelLightKind.Omni && l.RangeMeters >= 9.0f &&
                    l.Position.X >= 500f && l.Position.X <= 570f &&
                    l.Position.Y >= -250f && l.Position.Y <= -205f &&
                    l.Position.Z >= -345f && l.Position.Z <= -270f);
                check("polish_r2_blockD_0_lighthouse_rapture_vista_fog_neon_and_skybridge",
                    deepSeaVistaZones >= 1 && highBrightNeonCount >= 5 && hasCityGlowBeam && skybridgeRangeLights >= 5,
                    $"vistaZones={deepSeaVistaZones}, neonCount={highBrightNeonCount}, cityGlow={hasCityGlowBeam}, skybridgeLights={skybridgeRangeLights}");
            }
            else
            {
                // Interior maps must never trigger deep-sea vista fog on any zone (no false-positive canyon haze).
                check($"polish_r2_blockD_{key}_no_spurious_deep_sea_vista_fog",
                    deepSeaVistaZones == 0,
                    $"vistaZones={deepSeaVistaZones}");
            }
        }
    }

    private static void CheckReviewRound2AtmosphereAmbientAndDedicatedEmissionContracts(Action<string, bool, string?> check)
    {
        var indoorDefaultReverb = new ZoneAtmosphereProfile(
            1, "ZoneInfo_IndoorDefault", 2, Vector3.Zero,
            new UnrealColor(40, 44, 48, 255), new UnrealColor(20, 30, 30, 255),
            0f, 80f, 0f, false, "room_medium")
        {
            AmbientHighMultiplier = 40f
        };
        var indoorDarkReverb = indoorDefaultReverb with { ExportRef = 2, Name = "ZoneInfo_IndoorDark", AmbientHighMultiplier = 1f };
        var outdoorOpenZone = indoorDefaultReverb with { ExportRef = 3, Name = "ZoneInfo_Exterior", ReverbName = null, AmbientHighMultiplier = 40f };

        float indoorDefaultScale = AtmosphereDirector.ComputeAmbientEnergyScale(indoorDefaultReverb);
        float indoorDarkScale = AtmosphereDirector.ComputeAmbientEnergyScale(indoorDarkReverb);
        float outdoorScale = AtmosphereDirector.ComputeAmbientEnergyScale(outdoorOpenZone);

        check("polish_r2_review_indoor_reverb_ambient_scale_neutral",
            MathF.Abs(indoorDefaultScale - 1.0f) < 0.01f &&
            MathF.Abs(indoorDarkScale - 0.35f) < 0.01f &&
            outdoorScale >= 1.45f && outdoorScale <= 1.55f,
            $"indoorDefault={indoorDefaultScale:F2}, indoorDark={indoorDarkScale:F2}, outdoor={outdoorScale:F2}");

        var unmaskedHigh = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 20.0f, hasEmissiveMask: false, isMaskedColorEmission: false);
        var dedicatedHigh = Ue2PbrMaterialRules.ComputeEmissiveParameters(
            new UnrealColor(255, 255, 255, 255), 20.0f, hasEmissiveMask: true, isMaskedColorEmission: false);
        check("polish_r2_review_dedicated_emission_map_bloom_headroom",
            dedicatedHigh.Energy > unmaskedHigh.Energy * 1.8f && dedicatedHigh.Energy >= 9.0f,
            $"unmasked={unmaskedHigh.Energy:F2}, dedicated={dedicatedHigh.Energy:F2}");
    }

    private static void CheckThreeMapsReviewRound2ZonesVistaLightsNeonsAndAliveSpawns(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();
            var zoneByNum = level.Zones
                .Where(z => z.ZoneNumber >= 0)
                .GroupBy(z => z.ZoneNumber)
                .ToDictionary(g => g.Key, g => g.First());

            int nonDirLightsWithZone = level.Lights.Count(l => l.Kind != LevelLightKind.Directional && l.ZoneNumber > 0);
            check($"polish_r2_review_{key}_non_directional_lights_bsp_zone_populated",
                nonDirLightsWithZone > 0,
                $"nonDirWithZone={nonDirLightsWithZone}/{level.Lights.Count(l => l.Kind != LevelLightKind.Directional)}");

            static bool IsLongVistaZone(ZoneAtmosphereProfile z) =>
                z.DistanceFogEnabled && z.FogEndMeters >= 200f && string.IsNullOrWhiteSpace(z.ReverbName);

            int longVistaLights = level.Lights.Count(l =>
                l.Kind != LevelLightKind.Directional &&
                l.ZoneNumber >= 0 &&
                zoneByNum.TryGetValue(l.ZoneNumber, out var z) &&
                IsLongVistaZone(z));

            if (mapName == "0-Lighthouse.bsm")
            {
                bool hasDedicatedNeonSign = level.Materials.Values.Any(m =>
                    m.FullName.Contains("Neon_sign_Diffuse_shader", StringComparison.OrdinalIgnoreCase) &&
                    m.EmissionTextureRef > 0 && m.EmissionTextureRef != m.AlbedoTextureRef);
                bool hasDedicatedWindowGrid = level.Materials.Values.Any(m =>
                    m.FullName.Contains("Int_ToyCity.B_Diffuse_shader", StringComparison.OrdinalIgnoreCase) &&
                    m.EmissionTextureRef > 0 && m.EmissionTextureRef != m.AlbedoTextureRef);
                bool hasTransparentNeon = level.Materials.Values.Any(m =>
                    m.FullName.Contains("NeonA_New", StringComparison.OrdinalIgnoreCase) &&
                    m.BlendMode == MaterialBlendMode.Transparent &&
                    m.EmissionTextureRef > 0);

                var jetFanEmitterBindings = level.AliveVisualSpawnBindings
                    .Concat(level.SpawnedVisualSpawnBindings)
                    .Where(b => b.SourceClassName.Contains("Int_JetFan", StringComparison.OrdinalIgnoreCase) &&
                                b.SkeletalMeshRef == 0 && b.StaticMeshRef == 0)
                    .ToList();
                int resolvedJetFanTemplates = jetFanEmitterBindings.Count(b =>
                {
                    string leaf = b.EffectClassName[(b.EffectClassName.LastIndexOf('.') + 1)..];
                    return (level.EffectEmitters.TryGetValue(b.EffectClassName, out var tpl) ||
                            level.EffectEmitters.TryGetValue(leaf, out tpl)) &&
                           tpl.SubEmitters.Count > 0;
                });

                check("polish_r2_review_0_lighthouse_vista_lights_dedicated_neons_and_jetfan_spawns",
                    longVistaLights >= 25 && hasDedicatedNeonSign && hasDedicatedWindowGrid && hasTransparentNeon && resolvedJetFanTemplates >= 4,
                    $"vistaLights={longVistaLights}, neonSign={hasDedicatedNeonSign}, winGrid={hasDedicatedWindowGrid}, transNeon={hasTransparentNeon}, jetFanTemplates={resolvedJetFanTemplates}/{jetFanEmitterBindings.Count}");
            }
            else
            {
                var indoorDefaultZones = level.Zones
                    .Where(z => !string.IsNullOrWhiteSpace(z.ReverbName) && z.AmbientHighMultiplier >= 30f)
                    .ToList();
                bool indoorAmbientNeutral = indoorDefaultZones.All(z =>
                    MathF.Abs(AtmosphereDirector.ComputeAmbientEnergyScale(z) - 1.0f) < 0.01f);

                check($"polish_r2_review_{key}_indoor_ambient_neutral_and_no_vista_fade_bypass",
                    longVistaLights == 0 && indoorAmbientNeutral,
                    $"vistaLights={longVistaLights}, indoorDefaultZones={indoorDefaultZones.Count}, neutral={indoorAmbientNeutral}");
            }
        }
    }

    private static void CheckReviewRound3GlassParticleGainAndEmitterContracts(Action<string, bool, string?> check)
    {
        var frosted = Ue2PbrMaterialRules.ComputeGlassParameters(distortionStrength: 100f, selfChannelGlassMask: false);
        var selfChannelCabin = Ue2PbrMaterialRules.ComputeGlassParameters(distortionStrength: 0f, selfChannelGlassMask: true);
        var clearCabin = Ue2PbrMaterialRules.ComputeGlassParameters(distortionStrength: 0f, selfChannelGlassMask: false);
        var nanCabin = Ue2PbrMaterialRules.ComputeGlassParameters(distortionStrength: float.NaN, selfChannelGlassMask: false);

        check("polish_r3_glass_classification_frosted_vs_cabin_backlight_and_grime",
            frosted.Backlight >= 0.90f && frosted.OpacityScale >= 0.45f && MathF.Abs(frosted.GrimePower - 1.0f) < 0.01f &&
            selfChannelCabin.Backlight == 0f && selfChannelCabin.GrimePower >= 2.2f && selfChannelCabin.Fresnel >= 0.35f &&
            clearCabin.Backlight == 0f && clearCabin.OpacityScale <= 0.14f && clearCabin.Fresnel <= 0.20f &&
            nanCabin.Backlight == 0f && nanCabin.OpacityScale <= 0.14f,
            $"frosted(bl={frosted.Backlight:F2},op={frosted.OpacityScale:F2}), selfCh(bl={selfChannelCabin.Backlight:F2},gp={selfChannelCabin.GrimePower:F2},fr={selfChannelCabin.Fresnel:F2}), clear(bl={clearCabin.Backlight:F2},op={clearCabin.OpacityScale:F2},fr={clearCabin.Fresnel:F2})");

        float gainLow = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(1.0f);
        float gainNaN = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(float.NaN);
        float gainMid = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(6.0f);
        float gainSpark = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(15.0f);
        float gainExtreme = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(1000f);

        check("polish_r3_particle_emissive_gain_curve_and_bounds",
            MathF.Abs(gainLow - 1.0f) < 0.001f &&
            MathF.Abs(gainNaN - 1.0f) < 0.001f &&
            gainMid > 1.8f && gainSpark > gainMid &&
            gainSpark >= 2.5f && gainSpark <= 3.2f &&
            MathF.Abs(gainExtreme - 3.2f) < 0.001f,
            $"low={gainLow:F2}, mid={gainMid:F2}, spark={gainSpark:F2}, extreme={gainExtreme:F2}");

        var defaultSub = new SubEmitterTemplate(
            "SpriteEmitter", 10, 5f, EmitterCoordinateSystem.Independent, EmitterBlendMode.Translucent,
            0, 0, 1f, 2f, Vector3.One, Vector3.One, Vector3.Zero, Vector3.Zero, Vector3.Zero,
            new UnrealColor(255, 255, 255, 255), new UnrealColor(255, 255, 255, 255), false, true,
            Vector3.Zero, Vector3.Zero, 1, 1, 0f);
        var linkedSub = defaultSub with { AddLocationFromOtherEmitter = 0 };
        check("polish_r3_sub_emitter_add_location_from_other_emitter_default",
            defaultSub.AddLocationFromOtherEmitter == -1 && linkedSub.AddLocationFromOtherEmitter == 0,
            $"default={defaultSub.AddLocationFromOtherEmitter}, linked={linkedSub.AddLocationFromOtherEmitter}");
    }

    private static void CheckThreeMapsReviewRound3GlassEmittersSparksAndSpawns(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);

            if (mapName == "0-Lighthouse.bsm")
            {
                int linkedDebrisEmitters = level.PlacedEmitters.Count(e =>
                    e.SubEmitters.Count >= 2 &&
                    e.SubEmitters[0].ClassName.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase) &&
                    e.SubEmitters.Skip(1).Any(s => s.AddLocationFromOtherEmitter == 0));

                bool hasLitAdditivePlacedEmitter = level.PlacedEmitters.Any(e =>
                    e.SubEmitters.Any(s =>
                        s.BlendMode == EmitterBlendMode.Additive &&
                        !s.ActorUnlit &&
                        s.MaterialRef > 0 &&
                        level.Materials.TryGetValue(s.MaterialRef, out var mat) &&
                        mat.EmissiveBrightness <= 1.2f));

                bool hasHighEmissiveSparkEmitter = level.PlacedEmitters.Any(e =>
                    e.SubEmitters.Any(s =>
                        s.BlendMode == EmitterBlendMode.Additive &&
                        s.MaterialRef > 0 &&
                        level.Materials.TryGetValue(s.MaterialRef, out var mat) &&
                        Ue2PbrMaterialRules.ComputeParticleEmissiveGain(mat.EmissiveBrightness) >= 2.2f));

                bool hasFrostedSkybridgeGlass = level.Materials.Values.Any(m =>
                    m.ShaderKind == MaterialShaderKind.Glass &&
                    Ue2PbrMaterialRules.ComputeGlassParameters(m.DistortionStrength, false).Backlight >= 0.90f);

                bool hasOpaqueBackedEmissiveSign = level.Materials.Values.Any(m =>
                    m.BlendMode == MaterialBlendMode.Transparent &&
                    m.ShaderKind != MaterialShaderKind.Glass &&
                    m.EmissionTextureRef > 0 &&
                    m.EmissiveBrightness >= 2.0f);

                bool hasScaledBigDaddySpawn = level.SpawnedAiVisuals.Values.Any(v => v.DrawScale >= 2.0f) ||
                                              level.EnemySpawns.Any(e => e.DrawScale >= 2.0f);

                check("polish_r3_0_lighthouse_linked_debris_lit_additive_sparks_glass_and_bigdaddy_scale",
                    linkedDebrisEmitters >= 10 && hasLitAdditivePlacedEmitter && hasHighEmissiveSparkEmitter &&
                    hasFrostedSkybridgeGlass && hasOpaqueBackedEmissiveSign && hasScaledBigDaddySpawn,
                    $"linkedDebris={linkedDebrisEmitters}, litAdd={hasLitAdditivePlacedEmitter}, sparks={hasHighEmissiveSparkEmitter}, frostedGlass={hasFrostedSkybridgeGlass}, emissiveSign={hasOpaqueBackedEmissiveSign}, scaledBigDaddy={hasScaledBigDaddySpawn}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                var welDoorGlass = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("WelDoorGlass_Shader", StringComparison.OrdinalIgnoreCase));
                bool doorGlassClear = welDoorGlass is not null &&
                    Ue2PbrMaterialRules.ComputeGlassParameters(
                        welDoorGlass.DistortionStrength,
                        welDoorGlass.OpacityTextureRef > 0 && welDoorGlass.OpacityTextureRef == welDoorGlass.AlbedoTextureRef && welDoorGlass.OpacityChannel != 0)
                    is { Backlight: 0f, OpacityScale: <= 0.14f };

                bool hasFiniteSheetingWaterTemplate = level.EffectEmitters.TryGetValue("sheetingwater", out var swTpl) &&
                    swTpl.SubEmitters.Count > 0 &&
                    swTpl.SubEmitters.All(s => s.IsOneShot);

                check("polish_r3_1_welcome_door_glass_zero_backlight_and_finite_sheetingwater",
                    doorGlassClear && hasFiniteSheetingWaterTemplate,
                    $"doorGlassClear={doorGlassClear}, sheetingWater={hasFiniteSheetingWaterTemplate}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                int normalMappedBubbleEmitters = level.PlacedEmitters.Count(e =>
                    e.SubEmitters.Any(s =>
                        s.MaterialRef > 0 &&
                        level.Materials.TryGetValue(s.MaterialRef, out var mat) &&
                        mat.NormalTextureRef > 0 &&
                        s.BlendMode == EmitterBlendMode.Translucent));

                check("polish_r3_1_medical_normal_mapped_translucent_bubble_emitters_present",
                    normalMappedBubbleEmitters >= 1,
                    $"normalMappedBubbles={normalMappedBubbleEmitters}");
            }
        }
    }

    private static void CheckReviewRound4EffectDedupTemplateLifetimeVistaLightsAndExplosiveness(Action<string, bool, string?> check)
    {
        var sparkLight = new VisualEffectLightBinding(
            new UnrealColor(111, 180, 255, 255), 3f, 0.64f, LightType: 9, LightEffect: 0,
            ConeDegrees: 60.1f, LightPeriod: 32, LifeSpanSeconds: 0f, SpawnedLabel: "DynamicLightArc");

        var wakeSubContinuous = new SubEmitterTemplate(
            "SpriteEmitter", 300, 50f, EmitterCoordinateSystem.Independent, EmitterBlendMode.Additive,
            0, 0, 3f, 4f, Vector3.One, Vector3.One, Vector3.Zero, Vector3.Zero, Vector3.Zero,
            new UnrealColor(128, 202, 200, 202), new UnrealColor(0, 0, 0, 0), false, false,
            Vector3.Zero, Vector3.Zero, 2, 1, 1f)
        { IsOneShot = false };
        var wakeSubFinite = wakeSubContinuous with
        {
            MaxParticles = 60,
            ParticlesPerSecond = 40f,
            BlendMode = EmitterBlendMode.Translucent,
            LifetimeMin = 3f,
            LifetimeMax = 3f,
            IsOneShot = true
        };
        var wakeTemplate = new EffectEmitterTemplate("Intro_PlaneSplash", [wakeSubContinuous, wakeSubFinite]);
        var infiniteTemplate = new EffectEmitterTemplate("LoopLoop", [wakeSubContinuous with { RespawnDeadParticles = true }]);

        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["BurstOpen"] =
                [
                    new VisualEffectBinding("BurstOpen", "WiresBurst", "Wel_IntWireLight",
                        VisualEffectKind.Generic, "Bone02", AttachToSource: true)
                    { SpawnedLight = sparkLight }
                ],
                ["PlaneImpact"] =
                [
                    new VisualEffectBinding("PlaneImpact", "PlaneImpactSplash", "Intro_PlaneSplash",
                        VisualEffectKind.WaterSplash, "FX_ImpactBub", AttachToSource: true)
                ]
            },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase));

        var templates = new Dictionary<string, EffectEmitterTemplate>(StringComparer.OrdinalIgnoreCase)
        {
            ["Intro_PlaneSplash"] = wakeTemplate
        };

        var director = new WorldEffectsDirector(catalog, effectEmitters: templates);
        var started = new List<ActiveVisualEffect>();
        var stopped = new List<ActiveVisualEffect>();
        director.VisualEffectStarted += started.Add;
        director.VisualEffectStopped += stopped.Add;

        // Trigger looping notify light twice: first instance must be stopped/deduplicated so lights never stack.
        var burstReq = new WorldActionRequest(1.0, 1, 10, "ActionPlayEffect",
            new Dictionary<string, object?>
            {
                ["EffectTag"] = "BurstOpen",
                ["ActorLabel"] = "WireRigA",
                ["FallbackDurationSeconds"] = 0.75f
            }, [100]);
        director.HandleWorldAction(burstReq);
        director.HandleWorldAction(burstReq);
        bool dedupOk = started.Count == 2 && stopped.Count == 1 &&
                       stopped[0].InstanceId == started[0].InstanceId &&
                       started[1].DurationSeconds is >= 0.74f and <= 0.76f;

        // Trigger multi-second plunging wake with FallbackDurationSeconds: template lifetime (10.0s) must win
        // over both the 1.25s WaterSplash heuristic and the light-only fallback duration.
        director.HandleWorldAction(new WorldActionRequest(1.0, 1, 11, "ActionPlayEffect",
            new Dictionary<string, object?>
            {
                ["EffectTag"] = "PlaneImpact",
                ["ActorLabel"] = "EngineSink",
                ["FallbackDurationSeconds"] = 1.2f
            }, [101]));
        var wakeVisual = started.Last();
        director.Update(1.5f);
        bool lightExpiredWakeAlive = stopped.Count == 2 &&
                                     stopped[1].InstanceId == started[1].InstanceId &&
                                     director.CaptureSnapshot().ActiveVisuals.Any(v => v.InstanceId == wakeVisual.InstanceId);

        float? wakeLife = WorldEffectsDirector.ComputeEmitterTemplateLifetime(wakeTemplate);
        float? infLife = WorldEffectsDirector.ComputeEmitterTemplateLifetime(infiniteTemplate);
        check("polish_r4_effect_dedup_light_fallback_and_emitter_template_lifetime",
            dedupOk && lightExpiredWakeAlive &&
            wakeLife is >= 9.9f and <= 10.1f && infLife is null,
            $"dedup={dedupOk}, lightExpiredWakeAlive={lightExpiredWakeAlive}, wakeLife={wakeLife}, infLife={infLife}");

        float vistaOmniShort = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(6.3f);
        float vistaOmniLong = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(24f);
        float stdOmniShort = Ue2PbrMaterialRules.ComputeOmniAttenuation(6.3f);
        float vistaSpotShort = Ue2PbrMaterialRules.ComputeLongVistaSpotAttenuation(10f);
        float vistaSpotLong = Ue2PbrMaterialRules.ComputeLongVistaSpotAttenuation(24f);
        float vistaSpotProj = Ue2PbrMaterialRules.ComputeLongVistaSpotAttenuation(24f, hasProjector: true);
        float vistaEnergySpot = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: true);
        float vistaEnergyOmni = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false);
        check("polish_r4_long_vista_light_attenuation_and_energy_rules",
            vistaOmniShort < stdOmniShort && vistaOmniLong < vistaOmniShort &&
            vistaSpotLong < vistaSpotShort && vistaSpotProj > vistaSpotShort &&
            vistaEnergySpot >= 1.4f && vistaEnergyOmni >= 1.6f,
            $"omni=({vistaOmniShort:F2},{vistaOmniLong:F2} vs std={stdOmniShort:F2}), spot=({vistaSpotShort:F2},{vistaSpotLong:F2},proj={vistaSpotProj:F2}), energy=(spot={vistaEnergySpot:F2},omni={vistaEnergyOmni:F2})");

        float wakeExpl = Ue2PbrMaterialRules.ComputeParticleExplosiveness(true, false, 60, 40f);
        float burstExpl = Ue2PbrMaterialRules.ComputeParticleExplosiveness(true, true, 10, 100f);
        float popExpl = Ue2PbrMaterialRules.ComputeParticleExplosiveness(true, false, 8, 40f);
        float contExpl = Ue2PbrMaterialRules.ComputeParticleExplosiveness(false, false, 60, 40f);
        check("polish_r4_particle_explosiveness_sustained_wake_vs_fast_burst",
            wakeExpl == 0f && burstExpl == 1.0f && MathF.Abs(popExpl - 0.85f) < 0.01f && contExpl == 0f,
            $"wake={wakeExpl:F2}, burst={burstExpl:F2}, pop={popExpl:F2}, cont={contExpl:F2}");
    }

    private static void CheckThreeMapsReviewRound4WindowEmissionWirePaletteDoorAndWake(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);

            if (mapName == "0-Lighthouse.bsm")
            {
                var tunnelGlass = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("TunnelGlassDist_Shader", StringComparison.OrdinalIgnoreCase));
                bool windowEmissionOk = tunnelGlass is
                {
                    ShaderKind: MaterialShaderKind.Glass,
                    HasWindowColorEmission: true,
                    EmissiveMaskRef: > 0,
                    EmissiveBrightness: >= 1.0f
                } && (tunnelGlass.EmissiveColor.R + tunnelGlass.EmissiveColor.G + tunnelGlass.EmissiveColor.B) > 20;

                var doorShader = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("Int_Lighthouse.Door_Shader", StringComparison.OrdinalIgnoreCase));
                bool bronzeDoorOk = doorShader is
                {
                    SpecularBrightness: >= 5.0f,
                    Glossiness: >= 64f
                } && (doorShader.SpecularColor.R - doorShader.SpecularColor.B) > 40;

                bool neonCutoutEmissionOk = level.Materials.Values.Any(m =>
                    m.FullName.Contains("NeonA_New", StringComparison.OrdinalIgnoreCase) &&
                    m.EmissionTextureRef > 0);

                bool wakeOk = level.EffectEmitters.TryGetValue("Intro_PlaneSplash", out var splashTpl) &&
                    splashTpl.SubEmitters.Count >= 2 &&
                    WorldEffectsDirector.ComputeEmitterTemplateLifetime(splashTpl) is >= 8.0f and <= 12.0f &&
                    Ue2PbrMaterialRules.ComputeParticleExplosiveness(
                        splashTpl.SubEmitters[1].IsOneShot, false,
                        splashTpl.SubEmitters[1].MaxParticles,
                        splashTpl.SubEmitters[1].ParticlesPerSecond) == 0f;

                check("polish_r4_0_lighthouse_window_emission_bronze_door_neon_and_plunge_wake",
                    windowEmissionOk && bronzeDoorOk && neonCutoutEmissionOk && wakeOk,
                    $"winEm={windowEmissionOk}, bronzeDoor={bronzeDoorOk}, neonEm={neonCutoutEmissionOk}, wake={wakeOk}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                var cat = EffectsCatalogReader.Read(level.Package, defaults);
                var wireLight = cat.TryGetVisuals("BurstOpen").FirstOrDefault(v => v.SpawnedLight is not null)?.SpawnedLight;
                DecodedTexture? palTex = wireLight?.PaletteTextureReference is { Index: > 0 } pr
                    ? TextureReader.TryDecode(pr.Package, pr.Index, null, null)
                    : null;
                bool wirePaletteOk = wireLight is { LightType: 9, RadiusMeters: > 0.1f and <= 1.0f } &&
                                     palTex is { Width: >= 64, Height: <= 4, Format: PackagePixelFormat.Rgba8 };

                check("polish_r4_1_welcome_wire_light_external_palette_and_compact_radius",
                    wirePaletteOk,
                    $"rad={wireLight?.RadiusMeters ?? -1f:F2}, lt={wireLight?.LightType ?? 0}, pal={palTex?.Width ?? 0}x{palTex?.Height ?? 0} {palTex?.Format}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                int longVistaZones = level.Zones.Count(z =>
                    z.DistanceFogEnabled && z.FogEndMeters >= 200f && string.IsNullOrWhiteSpace(z.ReverbName));
                bool glassMaterialsSafe = level.Materials.Values
                    .Where(m => m.ShaderKind == MaterialShaderKind.Glass)
                    .All(m => float.IsFinite(m.EmissiveBrightness) && m.EmissiveBrightness >= 0f);

                check("polish_r4_1_medical_no_long_vista_zones_and_safe_glass_materials",
                    longVistaZones == 0 && glassMaterialsSafe,
                    $"longVistaZones={longVistaZones}, glassSafe={glassMaterialsSafe}");
            }
        }
    }

    private static void CheckReviewRound5Dxt5nGlassAndVistaAttenuationContracts(Action<string, bool, string?> check)
    {
        bool enumOk = (byte)PackagePixelFormat.Dxt5n == 12 &&
                      TextureReader.IsDxt(PackagePixelFormat.Dxt5n) &&
                      TextureReader.CalculateMipByteSize(PackagePixelFormat.Dxt5n, 512, 512) == 512 * 512;

        // Build a synthetic 8x8 DXT5n normal map (4 blocks = 64 bytes) with uniform A=204 (X), G=180 (Y), B=248 (Z), R=0
        // and verify BuildCompleteDxtMipChain preserves A/G/B across 2x2 downsampled tail mips (4x4, 2x2, 1x1).
        var mip0 = new byte[4 * 16];
        ushort gbColor = (ushort)(((180 >> 2) << 5) | (248 >> 3));
        for (int b = 0; b < 4; b++)
        {
            int o = b * 16;
            mip0[o + 0] = 204;
            mip0[o + 1] = 204;
            // color endpoints c0 == c1 == gbColor, all index bits 0
            mip0[o + 8] = (byte)(gbColor & 0xFF);
            mip0[o + 9] = (byte)(gbColor >> 8);
            mip0[o + 10] = (byte)(gbColor & 0xFF);
            mip0[o + 11] = (byte)(gbColor >> 8);
        }

        byte[] fullChain = TextureReader.BuildCompleteDxtMipChain(PackagePixelFormat.Dxt5n, 8, 8, mip0);
        int expectedChainLen = TextureReader.CalculateFullMipChainSize(PackagePixelFormat.Dxt5n, 8, 8);
        // 4x4 mip starts at offset 64 (16 bytes); 1x1 tail mip starts at offset 96 (16 bytes)
        bool tailPreserved = fullChain.Length == expectedChainLen &&
                             expectedChainLen == 112 &&
                             Math.Abs(fullChain[64] - 204) <= 2 &&
                             Math.Abs(fullChain[96] - 204) <= 2;

        uint scaledBulkSize = (uint)(TextureReader.CalculateMipByteSize(PackagePixelFormat.Dxt5n, 512, 512) +
                                     TextureReader.CalculateMipByteSize(PackagePixelFormat.Dxt5n, 256, 256));
        bool scaledMatchOk = TextureReader.TryMatchScaledMipChain(
            PackagePixelFormat.Dxt5n, 256, 256, scaledBulkSize, out int remW, out int remH, out int remMip0) &&
            remW == 512 && remH == 512 && remMip0 == 512 * 512;

        // Verify UV compatibility checks swizzled X (alpha block) as well as G/B on DXT5n blocks.
        var gridA = new byte[4 * 4 * 16];
        var gridB = new byte[4 * 4 * 16];
        for (int by = 0; by < 4; by++)
        {
            for (int bx = 0; bx < 4; bx++)
            {
                int i = (by * 4 + bx) * 16;
                byte xVal = (byte)(40 + bx * 55 + by * 10);
                byte invX = (byte)(255 - xVal);
                gridA[i] = xVal; gridA[i + 1] = xVal;
                gridB[i] = invX; gridB[i + 1] = invX;
                ushort c = (ushort)(((128 >> 2) << 5) | (255 >> 3));
                gridA[i + 8] = (byte)(c & 0xFF); gridA[i + 9] = (byte)(c >> 8);
                gridA[i + 10] = (byte)(c & 0xFF); gridA[i + 11] = (byte)(c >> 8);
                gridB[i + 8] = (byte)(c & 0xFF); gridB[i + 9] = (byte)(c >> 8);
                gridB[i + 10] = (byte)(c & 0xFF); gridB[i + 11] = (byte)(c >> 8);
            }
        }
        bool selfUvCompat = TextureReader.IsRemasteredUvCompatible(
            PackagePixelFormat.Dxt5n, 16, 16, gridA, 16, 16, gridA, out double corrSame);
        bool invUvReject = !TextureReader.IsRemasteredUvCompatible(
            PackagePixelFormat.Dxt5n, 16, 16, gridA, 16, 16, gridB, out double corrInv);

        check("polish_r5_dxt5n_mip_chain_downsample_and_uv_compat",
            enumOk && tailPreserved && scaledMatchOk && selfUvCompat && invUvReject,
            $"enum={enumOk}, tail={tailPreserved} (len={fullChain.Length}/{expectedChainLen}), scaled={scaledMatchOk}, corrSame={corrSame:F2}, corrInv={corrInv:F2}");

        float compactLanternAtten = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(2.56f);
        float midVistaAtten = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(10f);
        float mediumSignVistaAtten = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(20f);
        float farVistaAtten = Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(28f);
        float omniVistaEnergy = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false);
        float spotVistaEnergy = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: true);
        var doorGlass = Ue2PbrMaterialRules.ComputeGlassParameters(0f, selfChannelGlassMask: true);

        var vistaFog = AtmosphereDirector.ComputeDeepSeaVistaFogColor(new UnrealColor(45, 102, 95, 255));
        bool vistaFogOk = vistaFog.Y >= vistaFog.Z &&
                          vistaFog.Y is >= 0.40f and <= 0.50f &&
                          vistaFog.X is >= 0.22f and <= 0.32f &&
                          vistaFog.Z is >= 0.36f and <= 0.46f;

        // Verify SnapToPosition immediately adopts target zone atmosphere without lingering origin-zone lerp.
        var originZone = new ZoneAtmosphereProfile(1, "ZoneOrigin", 1, new Vector3(0, 0, 0),
            new UnrealColor(0, 0, 0, 255), new UnrealColor(9, 20, 23, 255), 0f, 400f, 1f, true, "");
        var dockZone = new ZoneAtmosphereProfile(2, "ZoneDock", 4, new Vector3(-16, -3, -48),
            new UnrealColor(28, 42, 50, 255), new UnrealColor(128, 128, 128, 255), 30f, 80f, 0f, false, "ReverbType_BathRoom");
        var snapDir = new AtmosphereDirector([originZone, dockZone]);
        snapDir.Update(0.1f, new Vector3(0, 0, 0));
        snapDir.SnapToPosition(new Vector3(-16, -3, -48));
        bool snapOk = snapDir.ActiveZoneNumber == 4 &&
                      MathF.Abs(snapDir.AmbientColor.X - 28f / 255f) < 0.005f &&
                      MathF.Abs(snapDir.AmbientColor.Z - 50f / 255f) < 0.005f &&
                      MathF.Abs(snapDir.AmbientEnergyScale - 0.35f) < 0.01f;

        check("polish_r5_compact_outdoor_fixture_attenuation_and_self_channel_glass",
            compactLanternAtten >= 1.60f && midVistaAtten < 1.0f &&
            mediumSignVistaAtten < midVistaAtten && farVistaAtten < mediumSignVistaAtten &&
            omniVistaEnergy >= 1.85f && spotVistaEnergy >= 1.50f &&
            vistaFogOk && snapOk &&
            doorGlass.Backlight == 0f && doorGlass.GrimePower >= 2.4f &&
            doorGlass.Roughness >= 0.14f && doorGlass.Fresnel >= 0.42f &&
            doorGlass.Specular >= 0.50f && doorGlass.OpacityScale is >= 0.18f and <= 0.26f,
            $"atten=({compactLanternAtten:F2},{midVistaAtten:F2},{mediumSignVistaAtten:F2},{farVistaAtten:F2}), energy=({omniVistaEnergy:F2},{spotVistaEnergy:F2}), vistaFog=({vistaFog.X:F2},{vistaFog.Y:F2},{vistaFog.Z:F2}), snap={snapOk}, glass(r={doorGlass.Roughness:F2},fr={doorGlass.Fresnel:F2},sp={doorGlass.Specular:F2},op={doorGlass.OpacityScale:F2},gp={doorGlass.GrimePower:F2})");
    }

    private static void CheckThreeMapsReviewRound5Dxt5nNormalMapsAndMaterials(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string catalogPath = Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc");
        var bulk = File.Exists(catalogPath) ? new BulkTextureCatalog(catalogPath) : null;
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, bulk, null, decodeTextures: true);
            var dxt5nTextures = level.Textures.Values.Where(t => t.Format == PackagePixelFormat.Dxt5n).ToList();
            bool allFullMips = dxt5nTextures.All(t => t.HasFullMipChain && t.Width > 0 && t.Height > 0 &&
                t.Data.Length == TextureReader.CalculateFullMipChainSize(PackagePixelFormat.Dxt5n, t.Width, t.Height));

            if (mapName == "0-Lighthouse.bsm")
            {
                bool hasOceanNormal = dxt5nTextures.Any(t =>
                    t.FullName.Contains("OceanWaves_Normal", StringComparison.OrdinalIgnoreCase) &&
                    t.Width == 512 && t.Height == 512);
                bool hasDoorNormal = dxt5nTextures.Any(t =>
                    t.FullName.Contains("Int_Lighthouse.Door_NOR", StringComparison.OrdinalIgnoreCase) &&
                    t.Width == 1024 && t.Height == 1024);
                bool hasMasonryNormal = dxt5nTextures.Any(t =>
                    t.FullName.Contains("GraniteMasonry_NORM", StringComparison.OrdinalIgnoreCase));
                bool hasCityGlowBeam = level.Materials.Values.Any(m =>
                    m.FullName.Contains("CityGlowBkd", StringComparison.OrdinalIgnoreCase) &&
                    m.ShaderKind == MaterialShaderKind.LightBeam &&
                    m.EmissiveBrightness >= 2.5f);
                bool hasDoorGlassSelfChannel = level.Materials.Values.Any(m =>
                    m.FullName.Contains("Bat_Bathysphere.Window_Mat", StringComparison.OrdinalIgnoreCase) &&
                    m.OpacityTextureRef > 0 && m.OpacityTextureRef == m.AlbedoTextureRef && m.OpacityChannel == 3);

                var zoneByNum = level.Zones.Where(z => z.ZoneNumber >= 0)
                    .GroupBy(z => z.ZoneNumber).ToDictionary(g => g.Key, g => g.First());
                int compactOutdoorFixtures = level.Lights.Count(l =>
                    l.Kind == LevelLightKind.Omni &&
                    l.RangeMeters < 5.5f &&
                    l.ZoneNumber >= 0 &&
                    zoneByNum.TryGetValue(l.ZoneNumber, out var z) &&
                    z.DistanceFogEnabled && z.FogEndMeters >= 200f && string.IsNullOrWhiteSpace(z.ReverbName) &&
                    Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(l.RangeMeters) >= 1.60f);

                check("polish_r5_0_lighthouse_dxt5n_ocean_door_masonry_beam_glass_and_lanterns",
                    dxt5nTextures.Count >= 50 && allFullMips &&
                    hasOceanNormal && hasDoorNormal && hasMasonryNormal &&
                    hasCityGlowBeam && hasDoorGlassSelfChannel && compactOutdoorFixtures >= 2,
                    $"dxt5n={dxt5nTextures.Count}, fullMips={allFullMips}, ocean={hasOceanNormal}, door={hasDoorNormal}, masonry={hasMasonryNormal}, beam={hasCityGlowBeam}, glass={hasDoorGlassSelfChannel}, lanterns={compactOutdoorFixtures}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                int lowScaleNonBlackZones = level.Zones.Count(z =>
                    AtmosphereDirector.ComputeAmbientEnergyScale(z) < 0.50f &&
                    (z.AmbientColor.R + z.AmbientColor.G + z.AmbientColor.B) >= 60);

                check("polish_r5_1_welcome_dxt5n_normals_and_zero_low_scale_nonblack_zones",
                    dxt5nTextures.Count >= 60 && allFullMips && lowScaleNonBlackZones == 0,
                    $"dxt5n={dxt5nTextures.Count}, fullMips={allFullMips}, lowScaleNonBlack={lowScaleNonBlackZones}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                bool hasCalmWaterNormal = dxt5nTextures.Any(t =>
                    t.FullName.Contains("CalmWater_Normal", StringComparison.OrdinalIgnoreCase));

                check("polish_r5_1_medical_dxt5n_normals_and_calm_water",
                    dxt5nTextures.Count >= 60 && allFullMips && hasCalmWaterNormal,
                    $"dxt5n={dxt5nTextures.Count}, fullMips={allFullMips}, calmWater={hasCalmWaterNormal}");
            }
        }
    }

    private static void CheckReviewRound6FireGainNightOceanFixturesAndMistContracts(Action<string, bool, string?> check)
    {
        float smallSparkGain = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(15f, isLargeTexturedSprite: false);
        float largeFireCoreGain = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(10f, isLargeTexturedSprite: true);
        float zeroGain = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(0f, isLargeTexturedSprite: true);
        float nanGain = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(float.NaN, isLargeTexturedSprite: true);
        float thresholdGain = Ue2PbrMaterialRules.ComputeParticleEmissiveGain(1.2f, isLargeTexturedSprite: true);

        bool fireGainOk = smallSparkGain >= 2.8f &&
                          largeFireCoreGain is >= 1.25f and <= 1.45f &&
                          largeFireCoreGain < smallSparkGain &&
                          zeroGain == 1.0f && nanGain == 1.0f && thresholdGain == 1.0f;

        var lanternDim = Ue2PbrMaterialRules.ComputeNightOceanCompactFixtureLight(5.12f, 0.40f);
        var lanternStd = Ue2PbrMaterialRules.ComputeNightOceanCompactFixtureLight(2.56f, 0.88f);
        var lanternBad = Ue2PbrMaterialRules.ComputeNightOceanCompactFixtureLight(float.NaN, 0.88f);

        bool fixtureOk = lanternStd.RangeMeters is >= 40f and <= 52f &&
                         lanternDim.RangeMeters >= lanternStd.RangeMeters &&
                         lanternStd.Attenuation is >= 1.50f and <= 2.40f &&
                         lanternDim.EnergyMultiplier > lanternStd.EnergyMultiplier &&
                         lanternStd.EnergyMultiplier is >= 0.80f and <= 1.25f &&
                         lanternStd.SpecularScale is >= 1.5f and <= 3.5f &&
                         lanternStd.VolumetricFogEnergy is > 0f and <= 0.55f &&
                         float.IsFinite(lanternBad.RangeMeters) && lanternBad.RangeMeters >= 40f;

        var uwAddFog = AtmosphereDirector.ComputeAdditiveFogParams(true, 0.5f, 23.0f, 0.94f, 0.78f);
        var nightAddFog = AtmosphereDirector.ComputeAdditiveFogParams(true, 48.0f, 400.0f, 0.14f, 1.15f);
        var disabledAddFog = AtmosphereDirector.ComputeAdditiveFogParams(false, 0.5f, 23.0f, 0.94f, 0.78f);
        float uwAt20m = AtmosphereDirector.ComputeAdditiveFogTransmittance(uwAddFog, 20.0f);
        float nightAt20m = AtmosphereDirector.ComputeAdditiveFogTransmittance(nightAddFog, 20.0f);
        float disabledAt20m = AtmosphereDirector.ComputeAdditiveFogTransmittance(disabledAddFog, 20.0f);
        bool addFogOk = uwAt20m is >= 0.04f and <= 0.22f &&
                        nightAt20m == 1.0f &&
                        disabledAt20m == 1.0f;

        check("polish_r6_large_fire_core_gain_and_night_ocean_compact_fixtures",
            fireGainOk && fixtureOk && addFogOk,
            $"spark={smallSparkGain:F2}, fireCore={largeFireCoreGain:F2}, stdLantern=({lanternStd.RangeMeters:F1}m,{lanternStd.EnergyMultiplier:F2}x,a={lanternStd.Attenuation:F2},sp={lanternStd.SpecularScale:F1},vf={lanternStd.VolumetricFogEnergy:F2}), uwFog20m={uwAt20m:F2}, nightFog20m={nightAt20m:F2}");
    }

    private static void CheckThreeMapsReviewRound6OceanMistWetClothHeroTowerAndBeams(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            if (!File.Exists(mapPath))
                continue;

            var level = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);
            BspModel? bsp = null;
            if (level.Package is not null)
            {
                try
                {
                    var link = BspModelReader.ReadLevelLink(level.Package);
                    bsp = BspModelReader.ReadBspModel(level.Package, link.ModelExportRef);
                }
                catch (InvalidDataException) { }
            }
            var atm = new AtmosphereDirector(level, bsp);

            int outdoorShorelineMistCount = level.PlacedEmitters.Count(em =>
            {
                if (em.InitiallyHidden || !(em.Tag?.Equals("Arc_KillFog", StringComparison.OrdinalIgnoreCase) ?? false))
                    return false;
                var z = atm.ResolveZoneAt(em.Position);
                return z is not null && z.DistanceFogEnabled && z.FogEndMeters >= 200f &&
                       string.IsNullOrWhiteSpace(z.ReverbName) &&
                       z.FogColor.Gf < 0.20f && z.FogColor.Bf < 0.20f;
            });

            if (mapName == "0-Lighthouse.bsm")
            {
                int wetClothLuggage = level.Materials.Values.Count(m =>
                    m.FullName.Contains("Luggage", StringComparison.OrdinalIgnoreCase) &&
                    m.FullName.Contains("Wet", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(m.SurfaceType, "ThickCloth", StringComparison.OrdinalIgnoreCase));

                bool hasHeroTowerEmission = level.Materials.Values.Any(m =>
                    m.FullName.Contains("Int_ToyCity.H_Diffuse_shader", StringComparison.OrdinalIgnoreCase) &&
                    m.EmissionTextureRef > 0 && m.EmissiveMaskRef > 0 && m.EmissiveBrightness >= 1.5f);

                bool hasMidTownCanyonBeam = level.Materials.Values.Any(m =>
                    m.FullName.Contains("MidTown_ShaderBeams", StringComparison.OrdinalIgnoreCase) &&
                    m.ShaderKind == MaterialShaderKind.LightBeam &&
                    m.EmissiveBrightness is > 0.85f and <= 1.5f);

                bool hasWarmHangingLantern = level.Materials.Values.Any(m =>
                    m.FullName.Contains("HangingLamp_Shader", StringComparison.OrdinalIgnoreCase) &&
                    m.EmissiveBrightness >= 5.0f && m.EmissiveColor.R > m.EmissiveColor.G && m.EmissiveColor.G > m.EmissiveColor.B);

                bool hasFireCoreAdditive = level.Materials.Values.Any(m =>
                    m.FullName.Contains("FireCore_Shader", StringComparison.OrdinalIgnoreCase) &&
                    m.AlbedoTextureRef > 0 && m.EmissionTextureRef > 0 && m.EmissiveBrightness >= 5.0f);

                check("polish_r6_0_lighthouse_shoreline_mist_wet_cloth_hero_tower_and_canyon_beam",
                    outdoorShorelineMistCount >= 6 && wetClothLuggage >= 3 &&
                    hasHeroTowerEmission && hasMidTownCanyonBeam && hasWarmHangingLantern && hasFireCoreAdditive,
                    $"shoreMist={outdoorShorelineMistCount}, wetCloth={wetClothLuggage}, hero={hasHeroTowerEmission}, canyonBeam={hasMidTownCanyonBeam}, lantern={hasWarmHangingLantern}, fireCore={hasFireCoreAdditive}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                int canyonFloorBeams = level.Materials.Values.Count(m =>
                    m.ShaderKind == MaterialShaderKind.LightBeam &&
                    m.EmissiveBrightness is > 0.85f and <= 1.5f);

                check("polish_r6_1_welcome_zero_outdoor_shoreline_mist_and_canyon_floor_beams",
                    outdoorShorelineMistCount == 0 && canyonFloorBeams == 0,
                    $"shoreMist={outdoorShorelineMistCount}, canyonFloorBeams={canyonFloorBeams}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                int boostedBeams = level.Materials.Values.Count(m =>
                    m.ShaderKind == MaterialShaderKind.LightBeam &&
                    m.EmissiveBrightness > 0.85f);

                check("polish_r6_1_medical_zero_outdoor_shoreline_mist_and_unboosted_interior_beams",
                    outdoorShorelineMistCount == 0 && boostedBeams == 0,
                    $"shoreMist={outdoorShorelineMistCount}, boostedBeams={boostedBeams}");
            }
        }
    }
}
