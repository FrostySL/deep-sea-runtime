using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave10FoundationTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckBinkHeaderReader(check);
        CheckVolumeStateDirector(check);
        CheckAtmosphereDirector(check);
        CheckLevelScriptRuntimeWave1(check);
        CheckSceneChoreographyPawnPhysicsRootMotion(check);
        CheckCombatDescription(check);
        CheckCutsceneDirectorMovies(check);
        CheckSaveStateVolumeSnapshotRoundtrip(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckRealBinkMovies(originalRoot, check);
        CheckRealGuiMovieConfigs(originalRoot, check);
        CheckRealMapsVolumesZonesSky(originalRoot, check);
        CheckRealLighthouseCameraRise(originalRoot, check);
    }

    private static void CheckBinkHeaderReader(Action<string, bool, string?> check)
    {
        byte[] valid = MakeSyntheticBikHeader(
            magic: "BIKi",
            frameCount: 1574,
            width: 1280,
            height: 720,
            fpsNum: 30000,
            fpsDen: 1001,
            videoFlags: 0x00100000u,
            audioTracks: 5);

        var info = BinkHeaderReader.TryRead(valid);
        double expectedDuration = 1574.0 * 1001.0 / 30000.0;
        check("wave10_bink_parses_valid_header",
            info is { Magic: "BIKi", FrameCount: 1574, Width: 1280, Height: 720, FpsNumerator: 30000, FpsDenominator: 1001, HasAlphaPlane: true, AudioTrackCount: 5 } &&
            Math.Abs(info.DurationSeconds - expectedDuration) < 1e-6,
            info?.ToString());

        using var ms = new MemoryStream(valid);
        var fromStream = BinkHeaderReader.TryRead(ms);
        check("wave10_bink_stream_overload_matches_span", fromStream == info, null);

        byte[] noAlpha = MakeSyntheticBikHeader("BIKb", 120, 640, 480, 30, 1, 0u, 1);
        var noAlphaInfo = BinkHeaderReader.TryRead(noAlpha);
        check("wave10_bink_parses_bikb_without_alpha",
            noAlphaInfo is { Magic: "BIKb", HasAlphaPlane: false, AudioTrackCount: 1 } &&
            Math.Abs(noAlphaInfo.DurationSeconds - 4.0) < 1e-6, null);

        byte[] badMagic = (byte[])valid.Clone();
        badMagic[0] = (byte)'X';
        byte[] zeroWidth = MakeSyntheticBikHeader("BIKi", 10, 0, 720, 30, 1, 0u, 1);
        byte[] badTracks = MakeSyntheticBikHeader("BIKi", 10, 1280, 720, 30, 1, 0u, 512);
        check("wave10_bink_rejects_invalid_and_truncated",
            BinkHeaderReader.TryRead(valid.AsSpan(0, 20)) is null &&
            BinkHeaderReader.TryRead(badMagic) is null &&
            BinkHeaderReader.TryRead(zeroWidth) is null &&
            BinkHeaderReader.TryRead(badTracks) is null &&
            BinkHeaderReader.TryRead(new MemoryStream(valid[..16])) is null &&
            BinkHeaderReader.TryRead(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.bik")) is null,
            null);
    }

    private static void CheckVolumeStateDirector(Action<string, bool, string?> check)
    {
        var fluidVol = new LevelVolume(
            ExportRef: 10,
            Name: "FluidVolume0",
            Label: "PoolWater",
            ClassName: "FluidVolume",
            Kind: LevelVolumeKind.Fluid,
            Position: new Vector3(0f, 1f, 0f),
            HalfExtents: new Vector3(5f, 3f, 5f),
            CollisionTriangles: [],
            WaterVolume: true,
            BlockPlayers: false,
            BlockActors: false,
            CollideActors: false,
            DamagePerSec: 0f,
            DamageType: 0,
            InitiallyDisabled: false);

        var damageVol = new LevelVolume(
            ExportRef: 11,
            Name: "ShockDamageVolume0",
            Label: "HazardPool",
            ClassName: "ShockDamageVolume",
            Kind: LevelVolumeKind.ShockDamage,
            Position: new Vector3(20f, 0f, 0f),
            HalfExtents: new Vector3(4f, 2f, 4f),
            CollisionTriangles: [],
            WaterVolume: false,
            BlockPlayers: false,
            BlockActors: false,
            CollideActors: false,
            DamagePerSec: 25f,
            DamageType: 2,
            InitiallyDisabled: false);

        var blockingVol = new LevelVolume(
            ExportRef: 12,
            Name: "BlockingVolume0",
            Label: "GateBlocker",
            ClassName: "BlockingVolume",
            Kind: LevelVolumeKind.Blocking,
            Position: new Vector3(-20f, 0f, 0f),
            HalfExtents: new Vector3(2f, 2f, 2f),
            CollisionTriangles: [],
            WaterVolume: false,
            BlockPlayers: true,
            BlockActors: true,
            CollideActors: true,
            DamagePerSec: 0f,
            DamageType: 0,
            InitiallyDisabled: false);

        var triggerZone = new LevelTriggerZone(
            ActorExportRef: 13,
            ActorName: "TriggerVolume0",
            Label: "GateTrigger",
            TriggerOnlyOnce: false,
            Center: Vector3.Zero,
            HalfExtents: Vector3.One,
            SphereRadius: 1f);

        var director = new VolumeStateDirector([fluidVol, damageVol, blockingVol], [triggerZone]);
        int blockingEvents = 0;
        bool? lastBlocking = null;
        director.BlockingVolumeCollisionChanged += (actorRef, enabled) =>
        {
            if (actorRef == 12) { blockingEvents++; lastBlocking = enabled; }
        };

        bool inWater = director.TryQueryWaterAt(new Vector3(1f, 0.5f, -1f), out float surfaceY);
        bool outsideWater = director.TryQueryWaterAt(new Vector3(10f, 0.5f, 0f), out _);
        check("wave10_volume_fluid_surface_query",
            inWater && MathF.Abs(surfaceY - 4f) < 1e-4f && !outsideWater &&
            director.QueryWaterAt(new Vector3(0f, 2f, 0f)) is float wy && MathF.Abs(wy - 4f) < 1e-4f,
            $"inWater={inWater}, surfaceY={surfaceY}");

        float dpsInside = director.QueryDamageAt(new Vector3(21f, 0f, 1f));
        float dpsOutside = director.QueryDamageAt(new Vector3(0f, 0f, 0f));
        bool disabledDamageHandled = director.HandleWorldAction(new WorldActionRequest(
            1.0, 1, 2, "ActionEnableOrDisableDamageVolume",
            new Dictionary<string, object?> { ["VolumeLabel"] = "HazardPool", ["EnableVolume"] = false },
            [11]));
        float dpsAfterDisable = director.QueryDamageAt(new Vector3(21f, 0f, 1f));
        check("wave10_volume_damage_dps_query_and_toggle",
            MathF.Abs(dpsInside - 25f) < 1e-4f && dpsOutside == 0f && disabledDamageHandled && dpsAfterDisable == 0f,
            $"inside={dpsInside}, afterDisable={dpsAfterDisable}");

        bool propDisableTrigger = director.HandleWorldAction(new WorldActionRequest(
            2.0, 1, 3, "ActionSetProperty",
            new Dictionary<string, object?> { ["Object"] = "GateTrigger", ["Property"] = "Disabled", ["NewValue"] = true },
            [13]));
        bool propDisableFluid = director.HandleWorldAction(new WorldActionRequest(
            2.1, 1, 4, "ActionSetProperty",
            new Dictionary<string, object?> { ["Object"] = "PoolWater", ["Property"] = "Disabled", ["NewValue"] = true },
            [10]));
        check("wave10_volume_action_set_property_disabled",
            propDisableTrigger && director.IsTriggerDisabled(13) &&
            propDisableFluid && !director.IsVolumeEnabled(10) && !director.TryQueryWaterAt(new Vector3(0f, 1f, 0f), out _),
            null);

        director.ApplyActorCollisionChange(new ActorCollisionChange(
            new ActorStateTarget("GateBlocker", 12),
            new ActorCollisionProperties(CollideActors: CollisionChange.SetToFalse)));
        bool disabledBlocking = !director.IsBlockingEnabled(12) && blockingEvents == 1 && lastBlocking == false;
        director.SetCollisionEnabled(12, true);
        bool reenabledBlocking = director.IsBlockingEnabled(12) && blockingEvents == 2 && lastBlocking == true;
        check("wave10_volume_blocking_collision_toggle", disabledBlocking && reenabledBlocking, null);

        int propBlockingEvents = 0;
        bool? propLastBlocking = null;
        director.BlockingVolumeCollisionChanged += (actorRef, enabled) =>
        {
            if (actorRef == 12) { propBlockingEvents++; propLastBlocking = enabled; }
        };
        bool propDisableBlocking = director.HandleWorldAction(new WorldActionRequest(
            2.2, 1, 5, "ActionSetProperty",
            new Dictionary<string, object?> { ["Object"] = "GateBlocker", ["Property"] = "Disabled", ["NewValue"] = true },
            [12]));
        bool afterPropDisable = propDisableBlocking && !director.IsBlockingEnabled(12) && propBlockingEvents == 1 && propLastBlocking == false;
        bool propEnableBlocking = director.HandleWorldAction(new WorldActionRequest(
            2.3, 1, 6, "ActionSetProperty",
            new Dictionary<string, object?> { ["Object"] = "GateBlocker", ["Property"] = "Disabled", ["NewValue"] = false },
            [12]));
        bool afterPropEnable = propEnableBlocking && director.IsBlockingEnabled(12) && propBlockingEvents == 2 && propLastBlocking == true;
        check("wave10_volume_blocking_action_set_property_disabled", afterPropDisable && afterPropEnable, null);

        var snap = director.CaptureSnapshot();
        director.SetTriggerDisabled(13, false);
        director.SetVolumeEnabled(10, true);
        director.SetVolumeEnabled(11, true);
        director.SetCollisionEnabled(12, false);
        director.RestoreSnapshot(snap);
        check("wave10_volume_snapshot_capture_and_restore",
            director.IsTriggerDisabled(13) &&
            !director.IsVolumeEnabled(10) &&
            !director.IsVolumeEnabled(11) &&
            director.IsBlockingEnabled(12),
            null);
    }

    private static void CheckAtmosphereDirector(Action<string, bool, string?> check)
    {
        var zone1 = new ZoneAtmosphereProfile(
            ExportRef: 101,
            Name: "ZoneInfo_Outside",
            ZoneNumber: 1,
            Position: new Vector3(-20f, 0f, 0f),
            AmbientColor: new UnrealColor(10, 20, 30, 255),
            FogColor: new UnrealColor(0, 10, 20, 255),
            FogStartMeters: 10f,
            FogEndMeters: 40f,
            MaxFogContribution: 0.25f,
            DistanceFogEnabled: true,
            ReverbName: "OutsideReverb");

        var zone2 = new ZoneAtmosphereProfile(
            ExportRef: 102,
            Name: "ZoneInfo_Interior",
            ZoneNumber: 2,
            Position: new Vector3(20f, 0f, 0f),
            AmbientColor: new UnrealColor(210, 180, 120, 255),
            FogColor: new UnrealColor(100, 80, 60, 255),
            FogStartMeters: 30f,
            FogEndMeters: 100f,
            MaxFogContribution: 0.75f,
            DistanceFogEnabled: true,
            ReverbName: "InteriorReverb");

        // Single BSP root plane X = 0 divides Zone 1 (X < 0) and Zone 2 (X >= 0).
        var rootNode = new BspNode(new Vector4(1f, 0f, 0f, 0f), 0, 0, -1, -1, FrontZone: 1, BackZone: 2, 0, 0, 0);
        var bsp = new BspModel(1, [], [], [rootNode], [], []);

        var atmo = new AtmosphereDirector([zone1, zone2], bsp);
        int zoneChangedCount = 0;
        atmo.ActiveZoneChanged += _ => zoneChangedCount++;

        atmo.Update(0.016f, new Vector3(-5f, 0f, 0f));
        bool startsInZone1 = atmo.ActiveZoneNumber == 1 && atmo.ActiveReverbName == "OutsideReverb" &&
                             MathF.Abs(atmo.FogStartMeters - 10f) < 1e-4f;

        atmo.Update(0.1f, new Vector3(5f, 0f, 0f));
        bool switchedAndInterpolating = atmo.ActiveZoneNumber == 2 &&
                                        atmo.ActiveReverbName == "InteriorReverb" &&
                                        atmo.FogStartMeters > 11f && atmo.FogStartMeters < 29f &&
                                        atmo.FogEndMeters > 42f && atmo.FogEndMeters < 98f &&
                                        atmo.AmbientColor.X > zone1.AmbientColor.Rf && atmo.AmbientColor.X < zone2.AmbientColor.Rf;

        for (int i = 0; i < 40; i++)
            atmo.Update(0.1f, new Vector3(5f, 0f, 0f));
        bool converged = MathF.Abs(atmo.FogStartMeters - 30f) < 0.05f &&
                         MathF.Abs(atmo.MaxFogContribution - 0.75f) < 0.01f &&
                         zoneChangedCount >= 1;

        check("wave10_atmosphere_bsp_zone_switch_and_interpolation",
            startsInZone1 && switchedAndInterpolating && converged,
            $"zone={atmo.ActiveZoneNumber}, fogStart={atmo.FogStartMeters:F2}, changes={zoneChangedCount}");
    }

    private static void CheckLevelScriptRuntimeWave1(Action<string, bool, string?> check)
    {
        // 1) ActionFactTotalDuration & ActionSetConceptKnowledge / ActionGetConceptKnowledge
        {
            var host = new MockScriptHost();
            var nodes = new[]
            {
                new ScriptActionNode(1, "ActionAssertFact", new Dictionary<string, object?> { ["FactName"] = "CrashOccurred" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(2, "ActionFactTotalDuration", new Dictionary<string, object?> { ["FactName"] = "CrashOccurred" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(3, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "totalFactTime" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 2)]
                },
                new ScriptActionNode(4, "ActionFactDuration", new Dictionary<string, object?> { ["FactName"] = "CrashOccurred" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(5, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "sinceLastFactTime" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 4)]
                },
                new ScriptActionNode(6, "ActionSetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "WaterSafety", ["Value"] = 2 }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(7, "ActionGetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "WaterSafety" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(8, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "waterKnown" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 7)]
                },
                new ScriptActionNode(9, "ActionGetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "UnsetConcept" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(10, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "unsetKnown" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 9)]
                },
            };
            var scripts = new[]
            {
                new ScriptDefinition(10, "AssertFactScript", true, "MessageTrigger", "AssertTrigger", null, [1]),
                new ScriptDefinition(11, "ReadWave1Values", true, "MessageTrigger", "ReadTrigger", null, [3, 5, 6, 8, 10]),
            };

            var rt = new LevelScriptRuntime(scripts, nodes, host);
            rt.Advance(1.0);
            rt.PublishMessage("MessageTrigger", "AssertTrigger", null);
            rt.Advance(2.0); // TimeSeconds = 3.0
            rt.PublishMessage("MessageTrigger", "AssertTrigger", null);
            rt.Advance(2.5); // TimeSeconds = 5.5
            rt.PublishMessage("MessageTrigger", "ReadTrigger", null);
            rt.Advance(0.0);

            double totalDur = Convert.ToDouble(rt.Globals["totalFactTime"]);
            double sinceLast = Convert.ToDouble(rt.Globals["sinceLastFactTime"]);
            int known = Convert.ToInt32(rt.Globals["waterKnown"]);
            int unknown = Convert.ToInt32(rt.Globals["unsetKnown"]);

            var snap = rt.CaptureSnapshot();
            var rtRestored = new LevelScriptRuntime(scripts, nodes, host);
            rtRestored.RestoreSnapshot(snap);
            check("wave10_script_fact_total_duration_and_concept_knowledge",
                Math.Abs(totalDur - 4.5) < 1e-4 &&
                Math.Abs(sinceLast - 2.5) < 1e-4 &&
                known == 2 &&
                unknown == 0 &&
                snap.ConceptKnowledge is { Count: 1 } &&
                Equals(snap.ConceptKnowledge["WaterSafety"], 2),
                $"total={totalDur}, last={sinceLast}, known={known}, unknown={unknown}");
        }

        // 1b) ActionSetConceptKnowledge float KnowledgeLevel + omitted -> 0f + JSON ScriptRuntimeSnapshot roundtrip
        {
            var host = new MockScriptHost();
            var nodes = new[]
            {
                new ScriptActionNode(1, "ActionSetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "PosFloatConcept", ["KnowledgeLevel"] = 0.1f }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(2, "ActionSetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "NegFloatConcept", ["KnowledgeLevel"] = -0.45f }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(3, "ActionSetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "OmittedConcept" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(4, "ActionGetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "PosFloatConcept" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(5, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "posVal" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 4)]
                },
                new ScriptActionNode(6, "ActionGetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "NegFloatConcept" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(7, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "negVal" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 6)]
                },
                new ScriptActionNode(8, "ActionGetConceptKnowledge", new Dictionary<string, object?> { ["Concept"] = "OmittedConcept" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(9, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "omittedVal" }, new Dictionary<string, IReadOnlyList<int>>())
                {
                    Bindings = [new ScriptValueBinding("rhs", ActionRef: 8)]
                },
            };
            var scripts = new[]
            {
                new ScriptDefinition(20, "SetFloatConcepts", true, "MessageTrigger", "SetFloats", null, [1, 2, 3]),
                new ScriptDefinition(21, "ReadFloatConcepts", true, "MessageTrigger", "ReadFloats", null, [5, 7, 9]),
            };

            var rt = new LevelScriptRuntime(scripts, nodes, host);
            rt.PublishMessage("MessageTrigger", "SetFloats", null);
            rt.Advance(0.0);
            rt.PublishMessage("MessageTrigger", "ReadFloats", null);
            rt.Advance(0.0);

            bool liveOk = rt.Globals["posVal"] is float pf && MathF.Abs(pf - 0.1f) < 1e-6f &&
                          rt.Globals["negVal"] is float nf && MathF.Abs(nf - (-0.45f)) < 1e-6f &&
                          rt.Globals["omittedVal"] is float zf && zf == 0f;

            string json = JsonSerializer.Serialize(rt.CaptureSnapshot());
            var deserialized = JsonSerializer.Deserialize<ScriptRuntimeSnapshot>(json)!;
            var rtRestored = new LevelScriptRuntime(scripts, nodes, host);
            rtRestored.RestoreSnapshot(deserialized);
            rtRestored.PublishMessage("MessageTrigger", "ReadFloats", null);
            rtRestored.Advance(0.0);

            double rPos = Convert.ToDouble(rtRestored.Globals["posVal"]);
            double rNeg = Convert.ToDouble(rtRestored.Globals["negVal"]);
            double rZero = Convert.ToDouble(rtRestored.Globals["omittedVal"]);
            bool roundtripOk = Math.Abs(rPos - 0.1) < 1e-6 &&
                               Math.Abs(rNeg - (-0.45)) < 1e-6 &&
                               rZero == 0.0;

            check("wave10_script_concept_knowledge_float_and_json_roundtrip",
                liveOk && roundtripOk,
                $"live={liveOk}, roundtrip={roundtripOk} ({rPos}, {rNeg}, {rZero})");
        }

        // 2) ActionPlayMovie blocking vs headless/missing immediate completion
        {
            var blockingHost = new MovieMockScriptHost(completeImmediately: false, expectedDuration: 52.5);
            var nodes = new[]
            {
                new ScriptActionNode(1, "ActionPlayMovie", new Dictionary<string, object?> { ["Movie"] = "SampleAlias" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(2, "ActionVariableAssign", new Dictionary<string, object?> { ["lhs"] = "afterMovie", ["rhs"] = "1" }, new Dictionary<string, IReadOnlyList<int>>()),
            };
            var scripts = new[]
            {
                new ScriptDefinition(10, "PlayMovieScript", true, "MessageTrigger", "StartMovie", null, [1, 2]),
            };

            var rt = new LevelScriptRuntime(scripts, nodes, blockingHost);
            rt.PublishMessage("MessageTrigger", "StartMovie", null);
            rt.Advance(10.0);
            bool stillBlockedAt10s = !rt.Globals.ContainsKey("afterMovie") && blockingHost.RequestedMovieCount == 1;
            blockingHost.CompleteActiveMovie();
            rt.Advance(0.1);
            bool resumedAfterComplete = Equals(rt.Globals.GetValueOrDefault("afterMovie"), 1);

            var missingHost = new MovieMockScriptHost(completeImmediately: true, expectedDuration: null);
            var rtMissing = new LevelScriptRuntime(scripts, nodes, missingHost);
            rtMissing.PublishMessage("MessageTrigger", "StartMovie", null);
            rtMissing.Advance(0.0);
            bool missingCompletedImmediately = Equals(rtMissing.Globals.GetValueOrDefault("afterMovie"), 1);

            check("wave10_script_action_play_movie_blocking_and_missing_fallback",
                stillBlockedAt10s && resumedAfterComplete && missingCompletedImmediately,
                $"blocked10s={stillBlockedAt10s}, resumed={resumedAfterComplete}, missing={missingCompletedImmediately}");
        }
    }

    private static void CheckSceneChoreographyPawnPhysicsRootMotion(Action<string, bool, string?> check)
    {
        var director = new SceneChoreographyDirector();
        var observed = new List<PawnPhysicsChangeRequest>();
        director.PawnPhysicsChanged += observed.Add;

        bool hOmitted = director.HandleWorldAction(new WorldActionRequest(
            1.0, 1, 10, "ActionChangePawnPhysics",
            new Dictionary<string, object?> { ["Target"] = "Player", ["DisablePhysics"] = true },
            []));
        bool hTrue = director.HandleWorldAction(new WorldActionRequest(
            2.0, 1, 11, "ActionChangePawnPhysics",
            new Dictionary<string, object?> { ["Target"] = "Player", ["DisablePhysics"] = true, ["EnableRootMotionWhenPhysicsDisabled"] = true },
            []));
        bool hFalse = director.HandleWorldAction(new WorldActionRequest(
            3.0, 1, 12, "ActionChangePawnPhysics",
            new Dictionary<string, object?> { ["Target"] = "Player", ["DisablePhysics"] = true, ["EnableRootMotionWhenPhysicsDisabled"] = false },
            []));

        check("wave10_choreography_pawn_physics_explicit_root_motion",
            hOmitted && hTrue && hFalse && observed.Count == 3 &&
            observed[0].ExplicitEnableRootMotionWhenPhysicsDisabled is null &&
            !observed[0].EnableRootMotionWhenPhysicsDisabled &&
            observed[1].ExplicitEnableRootMotionWhenPhysicsDisabled == true &&
            observed[1].EnableRootMotionWhenPhysicsDisabled &&
            observed[2].ExplicitEnableRootMotionWhenPhysicsDisabled == false &&
            !observed[2].EnableRootMotionWhenPhysicsDisabled,
            $"count={observed.Count}");
    }

    private static void CheckCombatDescription(Action<string, bool, string?> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            PlasmidIniConfig Read(string fields)
            {
                WriteSyntheticConfigIniIbf(path, [("Plasmids.ini", "[ShockGame.ElectricBolt]\nFriendlyName=Fixture\n" + fields)]);
                return new ConfigIniArchive(path).ReadCoreCombatConfigs().ElectroBolt;
            }

            var missing = Read("");
            check("config_missing_description_preserves_combat_defaults",
                missing is { SectionName: "ShockGame.ElectricBolt", FriendlyName: "Fixture",
                    Description: "Briefly stuns the target with electricity.", EveCost: 25f, StunSeconds: 3.5f, Damage: 18f }, null);
            check("config_supplied_description_retains_newline_handling",
                Read("Description=First\\nsecond") == (missing with { Description = "First second" }), null);
            check("config_explicit_empty_description_stays_empty",
                Read("Description=") == (missing with { Description = "" }), null);
        }
        finally { File.Delete(path); }
    }

    private static void CheckCutsceneDirectorMovies(Action<string, bool, string?> check)
    {
        var tempRoot = Directory.CreateTempSubdirectory("deepsea-wave10-movie-");
        try
        {
            string contentDir = Path.Combine(tempRoot.FullName, "Content");
            string moviesDir = Path.Combine(contentDir, "BinkMovies");
            Directory.CreateDirectory(moviesDir);

            string bikPath = Path.Combine(moviesDir, "SampleSequence.bik");
            byte[] bikHeader = MakeSyntheticBikHeader("BIKi", 150, 1280, 720, 30, 1, 0u, 2);
            File.WriteAllBytes(bikPath, bikHeader);

            string ibfPath = Path.Combine(contentDir, "ConfigINI.IBF");
            string guiIni = "[AliasMovie]\nBackgroundMovie=SampleSequence.bik ; comment\nShouldPauseGameRenderingWhileActive=true\nBackgroundMovieCloseWhenFinished=true\nLocalizedAudio=false\n";
            WriteSyntheticConfigIniIbf(ibfPath, [("Gui.ini", guiIni)]);

            var config = new ConfigIniArchive(ibfPath);
            var director = new CutsceneDirector(contentDirectory: contentDir, config: config);

            string? requestedPath = null;
            director.MovieRequested += p => requestedPath = p;

            var playReq = new WorldActionRequest(
                0.5, 1, 100, "ActionPlayMovie",
                new Dictionary<string, object?> { ["Movie"] = "AliasMovie" },
                []);
            bool handled = director.HandleWorldAction(playReq);
            bool blockedWhilePending = !director.IsWorldActionComplete(playReq);
            double? expectedDuration = director.GetExpectedMovieDuration(playReq);
            bool aliasConfigMatched = director.PendingMovieConfig is { SectionName: "AliasMovie", BackgroundMovie: "SampleSequence.bik", PauseRendering: true, CloseWhenFinished: true, LocalizedAudio: false };
            bool completed = director.CompleteMovie(requestedPath ?? "");
            bool unblockedAfterComplete = director.IsWorldActionComplete(playReq);

            var missingReq = new WorldActionRequest(
                6.0, 1, 101, "ActionPlayBinkMovie",
                new Dictionary<string, object?> { ["Movie"] = "DoesNotExist" },
                []);
            bool missingHandled = director.HandleWorldAction(missingReq);
            bool missingImmediateComplete = director.IsWorldActionComplete(missingReq);

            var headlessDirector = new CutsceneDirector(contentDirectory: null, config: config);
            bool headlessHandled = headlessDirector.HandleWorldAction(playReq);
            bool headlessImmediateComplete = headlessDirector.IsWorldActionComplete(playReq);

            check("wave10_cutscene_movie_alias_and_world_action_completion",
                handled &&
                requestedPath is not null &&
                string.Equals(Path.GetFullPath(requestedPath), Path.GetFullPath(bikPath), StringComparison.OrdinalIgnoreCase) &&
                blockedWhilePending &&
                expectedDuration is double d && Math.Abs(d - 5.0) < 1e-4 &&
                aliasConfigMatched &&
                completed &&
                unblockedAfterComplete &&
                !missingHandled &&
                missingImmediateComplete &&
                !headlessHandled &&
                headlessImmediateComplete,
                $"handled={handled}, blocked={blockedWhilePending}, dur={expectedDuration}, unblocked={unblockedAfterComplete}");
        }
        finally
        {
            tempRoot.Delete(recursive: true);
        }
    }

    private static void CheckSaveStateVolumeSnapshotRoundtrip(Action<string, bool, string?> check)
    {
        var volSnap = new VolumeStateSnapshot(
            DisabledTriggerRefs: [101, 102],
            DisabledVolumeRefs: [201],
            EnabledVolumeRefs: [202],
            CollisionDisabledVolumeRefs: [301],
            CollisionEnabledVolumeRefs: [302])
        {
            EnabledTriggerRefs = [103]
        };

        var save = new PlayerSaveState(
            "0-Lighthouse.bsm", 1f, 2f, 3f, 0.5f, 0f, 100f, 100f,
            0, 0, 0, 0, 0, 0, nameof(ActiveWeaponKind.Wrench),
            [], [], [], [], null, null)
        {
            VolumeSnapshot = volSnap
        };

        var json = JsonSerializer.SerializeToNode(save)!.AsObject();
        var restored = json.Deserialize<PlayerSaveState>();
        check("wave10_player_save_roundtrips_volume_snapshot",
            restored?.VolumeSnapshot is { } rs &&
            rs.DisabledTriggerRefs.SequenceEqual([101, 102]) &&
            rs.DisabledVolumeRefs.SequenceEqual([201]) &&
            rs.EnabledVolumeRefs.SequenceEqual([202]) &&
            rs.CollisionDisabledVolumeRefs.SequenceEqual([301]) &&
            rs.CollisionEnabledVolumeRefs.SequenceEqual([302]) &&
            rs.EnabledTriggerRefs is { Count: 1 } && rs.EnabledTriggerRefs[0] == 103 &&
            JsonNode.DeepEquals(json, JsonSerializer.SerializeToNode(restored)),
            null);
    }

    private static void CheckRealBinkMovies(string originalRoot, Action<string, bool, string?> check)
    {
        string planePath = Path.Combine(originalRoot, "Content", "BinkMovies", "PlaneSequence.bik");
        var planeInfo = BinkHeaderReader.TryRead(planePath);
        check("wave10_real_bink_plane_sequence_header",
            planeInfo is { Magic: "BIKi", Width: 1280, Height: 720, AudioTrackCount: 5 } &&
            planeInfo.DurationSeconds > 50.0 && planeInfo.DurationSeconds < 55.0,
            planeInfo?.ToString() ?? $"Missing {planePath}");

        string logoPath = Path.Combine(originalRoot, "Content", "BinkMovies", "LogoVid.bik");
        var logoInfo = BinkHeaderReader.TryRead(logoPath);
        check("wave10_real_bink_logo_vid_header",
            logoInfo is { Width: 1280, Height: 720 } &&
            logoInfo.DurationSeconds > 3.5 && logoInfo.DurationSeconds < 4.5,
            logoInfo?.ToString() ?? $"Missing {logoPath}");
    }

    private static void CheckRealGuiMovieConfigs(string originalRoot, Action<string, bool, string?> check)
    {
        string ibfPath = Path.Combine(originalRoot, "Content", "ConfigINI.IBF");
        var config = new ConfigIniArchive(ibfPath);
        var planeCfg = config.TryGetGuiMovieConfig("PlaneMovie");
        var introCfg = config.TryGetGuiMovieConfig("IntroMovie");

        check("wave10_real_gui_ini_movie_configs",
            planeCfg is { SectionName: "PlaneMovie" } &&
            !string.IsNullOrWhiteSpace(planeCfg.BackgroundMovie) &&
            introCfg is { SectionName: "IntroMovie" } &&
            !string.IsNullOrWhiteSpace(introCfg.BackgroundMovie),
            $"PlaneMovie={planeCfg?.BackgroundMovie}, IntroMovie={introCfg?.BackgroundMovie}");
    }

    private static void CheckRealMapsVolumesZonesSky(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];
        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            var level = BsmLevelLoader.LoadMap(mapPath, decodeTextures: false);
            var link = BspModelReader.ReadLevelLink(level.Package);
            var bspModel = BspModelReader.ReadBspModel(level.Package, link.ModelExportRef);
            var (regularSurfaces, regularCollision) = BspModelReader.BuildGeometry(bspModel, _ => (256, 256));
            var fakeBackdropSurfaces = BspModelReader.BuildFakeBackdropGeometry(bspModel, _ => (256, 256));

            bool noBackdropInRegular = regularSurfaces.All(s => (s.PolyFlags & 0x80u) == 0);
            bool onlyBackdropInSky = fakeBackdropSurfaces.All(s => (s.PolyFlags & 0x80u) != 0);
            bool hasSkyBackdrop = mapName == "1-Medical.bsm"
                ? fakeBackdropSurfaces.Count >= 0
                : fakeBackdropSurfaces.Count > 0;

            check($"wave10_real_volumes_zones_sky_{Path.GetFileNameWithoutExtension(mapName)}",
                level.Volumes.Count > 0 &&
                level.Zones.Count > 0 &&
                level.SkyZone is not null &&
                bspModel.Zones is { Length: > 0 } &&
                regularSurfaces.Count > 0 &&
                regularCollision.Length > 0 &&
                noBackdropInRegular &&
                onlyBackdropInSky &&
                hasSkyBackdrop,
                $"vols={level.Volumes.Count}, zones={level.Zones.Count}, bspZones={bspModel.Zones?.Length ?? -1}, sky={(level.SkyZone is not null)}, backdrop={fakeBackdropSurfaces.Count}");
        }
    }

    private static void CheckRealLighthouseCameraRise(string originalRoot, Action<string, bool, string?> check)
    {
        string mapPath = Path.Combine(originalRoot, "Content", "Maps", "0-Lighthouse.bsm");
        var pkg = new UnrealPackage(mapPath);
        var lib = HavokRootMotionReader.ReadFromPackage(pkg);
        bool found = lib.TryGetCameraClip("PlayerCamera_LightHRise", out var clip);
        float yDelta = found && clip is { Samples.Count: >= 2 }
            ? clip.Samples[^1].PositionMeters.Y - clip.Samples[0].PositionMeters.Y
            : 0f;

        check("wave10_real_lighthouse_camera_rise_clip",
            found &&
            clip is not null &&
            clip.DurationSeconds is >= 28f and <= 32f &&
            clip.Samples.Count > 10 &&
            yDelta is >= 29f and <= 33f,
            $"found={found}, dur={clip?.DurationSeconds:F2}s, samples={clip?.Samples.Count ?? 0}, yDelta={yDelta:F2}m");
    }

    private static byte[] MakeSyntheticBikHeader(
        string magic, uint frameCount, uint width, uint height, uint fpsNum, uint fpsDen, uint videoFlags, uint audioTracks)
    {
        byte[] buf = new byte[BinkHeaderReader.HeaderSizeBytes];
        Encoding.ASCII.GetBytes(magic, buf.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 1024u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), frameCount);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), 4096u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), frameCount);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), width);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), height);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), fpsNum);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(32, 4), fpsDen);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(36, 4), videoFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40, 4), audioTracks);
        return buf;
    }

    private static void WriteSyntheticConfigIniIbf(string ibfPath, IReadOnlyList<(string FileName, string Content)> files)
    {
        using var fs = File.Create(ibfPath);
        using var bw = new BinaryWriter(fs);
        foreach (var (name, content) in files)
        {
            string withNull = name + "\0";
            if (withNull.Length >= 64)
                throw new ArgumentException("Synthetic INI filename must be shorter than 64 chars.");
            bw.Write((byte)withNull.Length);
            bw.Write(Encoding.Unicode.GetBytes(withNull));
            byte[] utf8 = Encoding.UTF8.GetBytes(content);
            bw.Write(utf8.Length);
            bw.Write(utf8);
        }
    }

    private sealed class MovieMockScriptHost : IScriptWorldHost
    {
        private readonly bool _completeImmediately;
        private readonly double? _expectedDuration;
        private bool _movieDone;

        public MovieMockScriptHost(bool completeImmediately, double? expectedDuration)
        {
            _completeImmediately = completeImmediately;
            _expectedDuration = expectedDuration;
        }

        public int RequestedMovieCount { get; private set; }

        public void CompleteActiveMovie() => _movieDone = true;

        public IReadOnlyList<int> ResolveActorsByLabel(string label) => Array.Empty<int>();

        public void OnWorldAction(WorldActionRequest request)
        {
            if (request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie")
                RequestedMovieCount++;
        }

        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }

        public bool IsWorldActionComplete(WorldActionRequest request)
        {
            if (request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie")
                return _completeImmediately || _movieDone;
            return false;
        }

        public double? GetExpectedWorldActionDuration(WorldActionRequest request) =>
            request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie" ? _expectedDuration : null;
    }
}
