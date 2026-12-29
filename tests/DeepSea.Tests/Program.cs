using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        TestGameData? data;
        try
        {
            data = TestGameData.ParseArguments(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Usage: DeepSea.Tests [--unit-only | --with-game-data [--original-root DIR] [--remastered-root DIR]]");
            return 2;
        }

        try
        {
            return Run(data);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Test run failed: {ex.Message}");
            return 1;
        }
    }

    private static int Run(TestGameData? data)
    {
        int passed = 0, failed = 0;

        void Check(string name, bool condition, string? detail = null)
        {
            if (condition) { passed++; Console.WriteLine($"  PASS  {name}"); }
            else { failed++; Console.WriteLine($"  FAIL  {name}{(detail is not null ? $": {detail}" : "")}"); }
        }

        Console.WriteLine($"DeepSea.Tests mode: {(data is null ? "UnitOnly" : "WithGameData")}");
        Console.WriteLine("Running synthetic checks.");

        // 1. UnrealReader CompactIndex & FString
        {
            var r = new UnrealReader(new byte[] { 0x00, 0x05, 0x85, 0x40, 0x80, 0x01, 0x40, 0x80, 0x08 });
            Check("compact_zero", r.ReadCompactIndex() == 0);
            Check("compact_pos_5", r.ReadCompactIndex() == 5);
            Check("compact_neg_5", r.ReadCompactIndex() == -5);
            Check("compact_8192", r.ReadCompactIndex() == 8192);
            Check("compact_65536", r.ReadCompactIndex() == 65536);
        }

        // 2. UnrealCoords reflection & unit conversion
        {
            var p = UnrealCoords.ToGodotPoint(new Vector3(100, 200, 300));
            Check("coords_point_swap_yz_and_cm", MathF.Abs(p.X - 1f) < 1e-5f && MathF.Abs(p.Y - 3f) < 1e-5f && MathF.Abs(p.Z - 2f) < 1e-5f);
            var (pos, bx, by, bz) = UnrealCoords.ComputeActorTransform(new Vector3(100, 200, 300), new UnrealRotator(0, 0, 0), 1f, Vector3.One, Vector3.Zero);
            Check("coords_identity_transform", Vector3.Distance(pos, p) < 1e-5f && Vector3.Distance(bx, Vector3.UnitX) < 1e-5f && Vector3.Distance(by, Vector3.UnitY) < 1e-5f && Vector3.Distance(bz, Vector3.UnitZ) < 1e-5f);
        }

        // 3. Match a truncated DXT mip chain and reject inconsistent byte lengths.
        {
            bool ok1 = TextureReader.TryMatchScaledMipChain(PackagePixelFormat.Dxt1, 1024, 1024, 2793472, out int w1, out int h1, out int m1);
            Check("remastered_dxt1_1024_to_2048", ok1 && w1 == 2048 && h1 == 2048 && m1 == 2097152, $"ok={ok1} {w1}x{h1} mip0={m1}");

            bool ok2 = TextureReader.TryMatchScaledMipChain(PackagePixelFormat.Dxt1, 512, 512, 696320, out int w2, out int h2, out int m2);
            Check("remastered_dxt1_512_to_1024", ok2 && w2 == 1024 && h2 == 1024 && m2 == 524288, $"ok={ok2} {w2}x{h2} mip0={m2}");

            bool ok3 = TextureReader.TryMatchScaledMipChain(PackagePixelFormat.Dxt1, 256, 256, 172032, out int w3, out int h3, out int m3);
            Check("remastered_dxt1_256_to_512", ok3 && w3 == 512 && h3 == 512 && m3 == 131072, $"ok={ok3} {w3}x{h3} mip0={m3}");

            bool bad = TextureReader.TryMatchScaledMipChain(PackagePixelFormat.Dxt1, 256, 256, 123456, out _, out _, out _);
            Check("remastered_rejects_mismatched_size", !bad);

            // Full Godot DXT mip chain sizing (square & non-square down to 1x1)
            int fullSq = TextureReader.CalculateFullMipChainSize(PackagePixelFormat.Dxt1, 2048, 2048);
            // 2048->4: (4/3)*(2097152) - 8/3 + 16 (2x2 + 1x1) = 2796216 bytes
            Check("dxt1_full_mipchain_2048x2048", fullSq == 2796216, $"got {fullSq}");
            var stitched = TextureReader.BuildCompleteDxtMipChain(PackagePixelFormat.Dxt5, 512, 256, new byte[131072]);
            Check("dxt5_full_mipchain_512x256", stitched.Length == TextureReader.CalculateFullMipChainSize(PackagePixelFormat.Dxt5, 512, 256) && stitched.Length > 131072);
        }

        // 4. Classic movement profile
        {
            var profile = ClassicMovementProfile.Instance;
            Check("classic_dimensions_and_physics",
                MathF.Abs(profile.StandingHeightMeters - 1.56f) < 1e-5f &&
                MathF.Abs(profile.EyeHeightStandingMeters - 1.42f) < 1e-5f &&
                MathF.Abs(profile.CapsuleRadiusMeters - 0.34f) < 1e-5f &&
                MathF.Abs(profile.JumpSpeedMetersPerSec - 5.25f) < 1e-5f &&
                MathF.Abs(profile.GravityMetersPerSecSq - 15.0f) < 1e-5f &&
                profile.CrouchSpeedMetersPerSec < profile.WalkSpeedMetersPerSec);
        }

        // 5. LevelScriptRuntime: OpenFixtureGate + counter + wait + snapshot roundtrip
        {
            var host = new MockScriptHost();
            host.ActorsByLabel["FixtureDoor"] = new[] { 1 };
            host.ActorsByLabel["FixtureBlocker"] = new[] { 2 };

            var nodes = new[]
            {
                new ScriptActionNode(100, "MessageFilter", new Dictionary<string, object?> { ["Reason"] = "Shattered" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(101, "ActionVariableAssignIfNotExist", new Dictionary<string, object?> { ["lhs"] = "hits", ["rhs"] = "0" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(102, "ActionVariableIncrement", new Dictionary<string, object?> { ["Target"] = "hits" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(103, "ActionWait", new Dictionary<string, object?> { ["Seconds"] = 0.5f }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(104, "BooleanStatement", new Dictionary<string, object?> { ["lhs"] = "hits", ["rhs"] = "1", ["logicOp"] = 2 }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(105, "ActionIf", new Dictionary<string, object?>(), new Dictionary<string, IReadOnlyList<int>> { ["testsOr"] = new[] { 104 }, ["trueActions"] = new[] { 106, 107 } }),
                new ScriptActionNode(106, "ActionChangeCollision", new Dictionary<string, object?> { ["Target"] = "FixtureBlocker" }, new Dictionary<string, IReadOnlyList<int>>()),
                new ScriptActionNode(107, "ActionOpenDoor", new Dictionary<string, object?> { ["DoorLabel"] = "FixtureDoor" }, new Dictionary<string, IReadOnlyList<int>>()),
            };
            var scripts = new[]
            {
                new ScriptDefinition(10, "OpenFixtureGate", true, "MessageRAReacted", "FixtureLock", 100, new[] { 101, 102, 103, 105 })
            };

            var rt = new LevelScriptRuntime(scripts, nodes, host);
            // Negative control: wrong Reason
            rt.PublishMessage("MessageRAReacted", "FixtureLock", 3, new Dictionary<string, object?> { ["Reason"] = "Touched" });
            rt.Advance(1.0);
            Check("script_filter_rejects_wrong_reason", host.Requests.Count == 0);

            // Positive control
            rt.PublishMessage("MessageRAReacted", "FixtureLock", 3, new Dictionary<string, object?> { ["Reason"] = "Shattered" });
            rt.Advance(0.25);
            Check("script_wait_holds_until_due", host.Requests.Count == 0 && Equals(rt.Globals["hits"], 1));
            rt.Advance(0.30);
            Check("script_dispatches_collision_and_door",
                host.Requests.Count == 2 &&
                host.Requests[0].ActionClass == "ActionChangeCollision" && host.Requests[0].TargetActorRefs[0] == 2 &&
                host.Requests[1].ActionClass == "ActionOpenDoor" && host.Requests[1].TargetActorRefs[0] == 1);

            // Snapshot roundtrip
            var snap = rt.CaptureSnapshot();
            rt.PublishMessage("MessageRAReacted", "FixtureLock", 3, new Dictionary<string, object?> { ["Reason"] = "Shattered" });
            rt.Advance(1.0);
            Check("script_second_hit_increments_without_reopen", Equals(rt.Globals["hits"], 2) && host.Requests.Count == 2);
            rt.RestoreSnapshot(snap);
            Check("script_snapshot_restore", Equals(rt.Globals["hits"], 1));
        }

        // 6. FSB3 IMA-ADPCM mono & stereo decode + PlayerState combat/pickup/save
        {
            var monoBlock = new byte[36];
            monoBlock[0] = 0x10; monoBlock[1] = 0x00; monoBlock[2] = 5;
            var monoPcm = FsbAudioCatalog.DecodeFmodImaAdpcm(monoBlock, 1);
            Check("fsb_ima_mono_block_64_samples", monoPcm.Length == 64 * 2);

            var stereoBlock = new byte[72];
            var stereoPcm = FsbAudioCatalog.DecodeFmodImaAdpcm(stereoBlock, 2);
            Check("fsb_ima_stereo_block_64_frames", stereoPcm.Length == 64 * 4);

            var ps = new PlayerState(pistolMagSize: 6, pistolMaxReserve: 48);
            var wrenchHit = ps.TryPrimaryAttack(targetIsShocked: true);
            Check("combat_wrench_shocked_bonus", wrenchHit.Fired && wrenchHit.Damage > ps.WrenchDamage * 3.5f);

            ps.SelectWeapon(ActiveWeaponKind.Pistol);
            ps.Step(1.0f);
            var shot = ps.TryPrimaryAttack();
            Check("combat_pistol_fires_and_consumes_ammo", shot.Fired && ps.PistolMag == 5);

            var bolt = ps.TryCastElectroBolt();
            Check("combat_electro_bolt_spends_eve", bolt.Fired && bolt.IsShock && ps.Eve < 80f);

            ps.ApplyDamage(45f);
            Check("combat_medkit_heals", ps.UseMedKit() && ps.Health > 95f);

            string diaryMsg = ps.CollectPickup("LogPickup");
            Check("pickup_audio_diary_counted", ps.AudioDiariesFound == 1 && diaryMsg.Contains("Audio Diary"));
        }

        // 7. PathNodeNavGraph A* & EnemyAiUnit Electro Bolt -> 4x Wrench One-Two Punch combo
        {
            var nodes = new[]
            {
                new Vector3(0, 0, 0),
                new Vector3(8, 0, 0),
                new Vector3(16, 0, 0),
                new Vector3(16, 0, 8),
            };
            var nav = new PathNodeNavGraph(nodes);
            var path = nav.FindPath(0, 3);
            Check("navgraph_astar_reaches_goal", path.Count == 3 && path[^1] == 3, $"count={path.Count}");

            var splicer = new EnemyAiUnit("LightFixture", EnemyArchetype.Splicer, new Vector3(0, 0, 0), 0f);
            var (d1, k1, b1) = splicer.ApplyHit(18f, isShock: true, isWrench: false);
            Check("enemy_electro_bolt_stuns", !k1 && !b1 && splicer.IsShocked && splicer.State == EnemyBehaviorState.Shocked);

            var (d2, k2, b2) = splicer.ApplyHit(34f, isShock: false, isWrench: true, wrenchShockMultiplier: 4.0f);
            Check("enemy_wrench_4x_one_two_punch_kills", k2 && b2 && d2 >= 135f && splicer.IsDead);

            var bigDaddy = new EnemyAiUnit("HeavyFixture", EnemyArchetype.BigDaddy, new Vector3(0, 0, 0), 0f);
            var step = bigDaddy.Step(0.1f, new Vector3(4, 0, 0), playerVisible: true, nav: null);
            Check("big_daddy_peaceful_until_provoked", !step.PerformedAttack && bigDaddy.State == EnemyBehaviorState.Patrol);
        }

        WorldDoorsTests.RunUnit(Check);
        AnimationHandTests.Run(Check);
        ClassicHandSelectionTests.Run(Check);
        GamePathsTests.Run(Check);
        InstallPreflightTests.Run(Check);
        CutsceneScriptTests.RunUnit(Check);
        Wave2PlaythroughTests.RunUnit(Check);
        Wave3EffectsEventsTests.RunUnit(Check);
        Wave3EmbeddedSoundTests.RunUnit(Check);
        Wave4SceneDataTests.RunUnit(Check);
        Wave4ChoreographyCoreTests.RunUnit(Check);
        Wave4TimelineTests.RunUnit(Check);
        Wave5HavokRootMotionTests.RunUnit(Check);
        NativeAnimationDecoderTests.RunUnit(Check);
        SkeletalMeshSkinTests.RunUnit(Check);
        RemasteredSceneryOverlayTests.RunUnit(Check);
        Havok2012SplineTests.RunUnit(Check);
        RemasteredSceneryAnimationTests.RunUnit(Check);
        Wave9PropImpulseTests.RunUnit(Check);
        Wave5AliveSpawnsTests.RunUnit(Check);
        Wave5ActorStateTests.RunUnit(Check);
        SecurityCameraSightTests.Run(Check);
        InlineTextureMipTests.Run(Check);
        ScriptedSecurityBotTests.RunUnit(Check);
        Wave5EncounterTimelineTests.RunUnit(Check);
        Wave5RadioLogsAndTriggersTests.RunUnit(Check);
        Wave6InventoryTests.RunUnit(Check);
        Wave6ProgressionTimelineTests.RunUnit(Check);
        Wave6PlaytestRunnerTests.RunUnit(Check);
        Wave6PackageMetadataTests.RunUnit(Check);
        Wave7BugReportTests.RunUnit(Check);
        Wave10FoundationTests.RunUnit(Check);
        BlockingVolumeTraceTests.RunUnit(Check);
        Wave11EmitterAndWaterTests.RunUnit(Check);
        Wave12InteriorAudioRelayTests.RunUnit(Check);
        Wave13BathysphereProjectorTests.RunUnit(Check);
        Wave14RaptureRevealTests.RunUnit(Check);
        LighthousePolishTests.RunUnit(Check);
        RaptureRevealVisualsTests.RunUnit(Check);
        AudioTimingAndFilteringTests.RunUnit(Check);
        SoundMarkerAndAmbientTests.RunUnit(Check);
        CheckWave6SaveRoundtrip(Check);
        if (data is not null)
        {
            Console.WriteLine("Running Original campaign checks. Remastered texture overlay " +
                (data.RemasteredRoot is null ? "disabled." : "enabled."));
            WorldDoorsTests.RunGameData(data.OriginalRoot, Check);
            CutsceneScriptTests.RunGameData(data.OriginalRoot, Check);
            Wave2DoorsShadersTests.RunGameData(data.OriginalRoot, data.RemasteredRoot, Check);
            RemasteredSceneryMapTests.RunGameData(data, Check);
            Havok2012SplineTests.RunGameData(data, Check);
            RemasteredSceneryAnimationTests.RunGameData(data, Check);
            Wave2PlaythroughTests.RunGameData(data.OriginalRoot, Check);
            Wave3EffectsEventsTests.RunGameData(data.OriginalRoot, Check);
            AbilityCostTests.RunGameData(data.OriginalRoot, Check);
            Wave3EmbeddedSoundTests.RunGameData(data.OriginalRoot, Check);
            Wave4SceneDataTests.RunGameData(data.OriginalRoot, Check);
            Wave4ChoreographyCoreTests.RunGameData(data.OriginalRoot, Check);
            Wave4TimelineTests.RunGameData(data.OriginalRoot, Check);
            Wave5HavokRootMotionTests.RunGameData(data.OriginalRoot, Check);
            NativeAnimationDecoderTests.RunGameData(data.OriginalRoot, Check);
            Wave5AliveSpawnsTests.RunGameData(data.OriginalRoot, data.RemasteredRoot, Check);
            Wave5ActorStateTests.RunGameData(data.OriginalRoot, Check);
            Wave5EncounterTimelineTests.RunGameData(data.OriginalRoot, Check);
            Wave5RadioLogsAndTriggersTests.RunGameData(data.OriginalRoot, Check);
            Wave6ProgressionTimelineTests.RunGameData(data.OriginalRoot, Check);
            Wave6PackageMetadataTests.RunGameData(data.OriginalRoot, Check);
            Wave10FoundationTests.RunGameData(data.OriginalRoot, Check);
            BlockingVolumeTraceTests.RunGameData(data.OriginalRoot, Check);
            Wave11EmitterAndWaterTests.RunGameData(data.OriginalRoot, Check);
            Wave12InteriorAudioRelayTests.RunGameData(data.OriginalRoot, Check);
            Wave13BathysphereProjectorTests.RunGameData(data.OriginalRoot, Check);
            Wave14RaptureRevealTests.RunGameData(data.OriginalRoot, Check);
            LighthousePolishTests.RunGameData(data.OriginalRoot, Check);
            RaptureRevealVisualsTests.RunGameData(data.OriginalRoot, Check);
            AudioTimingAndFilteringTests.RunGameData(data.OriginalRoot, Check);
            SoundMarkerAndAmbientTests.RunGameData(data.OriginalRoot, Check);
        }

        Console.WriteLine($"Result: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void CheckWave6SaveRoundtrip(Action<string, bool, string?> check)
    {
        var inventory = new PlayerInventorySnapshot(true, false, true, ["ShockGame.ElectricBolt"],
            "ShockGame.ElectricBolt", nameof(ActiveHandMode.Plasmid), 2,
            new Dictionary<string, int> { ["Fixture.Key"] = 1 });
        var hands = new ScriptedHandSnapshot(true,
            new ScriptedHandAttachment("Fixture.Attachment", "FixtureBone", -7, "FixtureAttachmentClip"),
            "FixtureHandClip");
        var save = new PlayerSaveState("FixtureMap", 1, 2, 3, 0, 0, 75, 50, 1, 2, 3, 4, 0, 0,
            nameof(ActiveWeaponKind.Wrench), [], [], [], [], null, null,
            InventorySnapshot: inventory, ScriptedHandSnapshot: hands);
        var json = JsonSerializer.SerializeToNode(save)!.AsObject();
        var restored = QuickSaveReader.Read(json.ToJsonString());
        check("wave6_player_save_roundtrips_both_snapshots",
            restored?.InventorySnapshot is not null && restored.ScriptedHandSnapshot == hands &&
            JsonNode.DeepEquals(json, JsonSerializer.SerializeToNode(restored)), null);

        static bool Rejects(string input)
        {
            try { QuickSaveReader.Read(input); }
            catch (JsonException) { return true; }
            return false;
        }

        check("quicksave_rejects_empty", Rejects(""), null);
        check("quicksave_rejects_null", Rejects("null"), null);
        check("quicksave_rejects_truncated", Rejects("{"), null);
        check("quicksave_rejects_blank_map", Rejects(JsonSerializer.Serialize(save with { MapName = "  " })), null);

        void CheckRequired(JsonObject fields, string field)
        {
            var value = fields[field];
            fields.Remove(field);
            check($"quicksave_rejects_missing_{field}", Rejects(json.ToJsonString()), null);
            fields[field] = null;
            check($"quicksave_rejects_null_{field}", Rejects(json.ToJsonString()), null);
            fields[field] = value;
        }

        CheckRequired(json, nameof(save.MapName));
        CheckRequired(json, nameof(save.UnlockedDoors));
        CheckRequired(json, nameof(save.OpenedDoors));
        CheckRequired(json, nameof(save.CollectedPickups));
        CheckRequired(json, nameof(save.TriggeredOnceZones));
        var inventoryJson = json[nameof(save.InventorySnapshot)]!.AsObject();
        CheckRequired(inventoryJson, nameof(inventory.OwnedPlasmids));
        CheckRequired(inventoryJson, nameof(inventory.ItemCounts));

        json.Remove(nameof(PlayerSaveState.InventorySnapshot));
        json.Remove(nameof(PlayerSaveState.ScriptedHandSnapshot));
        var legacy = QuickSaveReader.Read(json.ToJsonString());
        check("wave6_legacy_player_save_defaults_both_snapshots_to_null",
            legacy is { MapName: "FixtureMap", Health: 75, InventorySnapshot: null, ScriptedHandSnapshot: null }, null);
    }
}

sealed class MockScriptHost : IScriptWorldHost
{
    public Dictionary<string, int[]> ActorsByLabel { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WorldActionRequest> Requests { get; } = new();
    public IReadOnlyList<int> ResolveActorsByLabel(string label) =>
        ActorsByLabel.TryGetValue(label, out var ids) ? ids : Array.Empty<int>();
    public void OnWorldAction(WorldActionRequest request) => Requests.Add(request);
    public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }
}
