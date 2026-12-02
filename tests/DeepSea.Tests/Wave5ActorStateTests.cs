using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave5ActorStateTests
{
    private const string Hide = "ActionHideOrShowActor";
    private const string Destroy = "ActionDestroyActor";
    private const string Light = "ActionSetLightProperties";
    private const string Spotlight = "ActionToggleSecurityCameraSpotlight";
    private const string Collision = "ActionChangeCollision";

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckRootMotion(check);
        CheckPawnSequenceMotion(check);
        CheckSyntheticActorState(check);
    }

    private static void CheckPawnSequenceMotion(Action<string, bool, string?> check)
    {
        Vector3 origin = new(3f, 4f, 5f);
        var pawn = new EnemyAiUnit("Runner", EnemyArchetype.Splicer, origin, 0f);
        var sequence = new ActiveSequenceActor(17, "Runner", "Vault", false, 0f) { AnimationRate = 2f, HoldFinalPose = true };
        var track = new RootMotionTrack("Vault", 1f, [new(0f, Vector3.Zero, 0f), new(1f, Vector3.UnitZ, 0f)]);
        var frozen = new PawnPhysicsChangeRequest("Runner", [17], "PHYS_None");
        var motion = pawn.StartSequenceMotion(sequence, track, frozen with { EnableRootMotionWhenPhysicsDisabled = true });
        check("pawn_sequence_native_motion_advances_and_completes_without_a_skin_clip",
            motion is not null && motion.Advance(0.25f).WorldPosition == origin + Vector3.UnitZ / 2f &&
            motion.Advance(0.25f).CompletedThisTick && motion.IsPoseActive, null);
        check("pawn_sequence_respects_disabled_physics_and_missing_track",
            pawn.StartSequenceMotion(sequence, track, frozen) is null &&
            pawn.StartSequenceMotion(sequence, track, frozen with { PhysicsMode = null, DisablePhysics = true }) is null &&
            pawn.StartSequenceMotion(sequence, null, null) is null &&
            pawn.StartSequenceMotion(sequence, track, null) is not null, null);
    }

    private static void CheckRootMotion(Action<string, bool, string?> check)
    {
        Vector3 offset = new(2f, 3f, -4f);
        var track = new RootMotionTrack("Fixture", 1f,
            [new(0f, Vector3.Zero, Radians(170f)), new(1f, offset, Radians(-170f))]);
        RootMotionKeyframe midpoint = track.Sample(0.5f);
        check("wave5_root_motion_interpolates_position_and_shortest_yaw", Near(midpoint.LocalOffsetMeters, offset / 2f) &&
            MathF.Abs(MathF.Abs(midpoint.LocalYawRadians) - MathF.PI) < 0.0001f, null);
        check("wave5_root_motion_track_clamps_endpoints", track.Sample(-1f) == track.Keyframes[0] &&
            track.Sample(2f) == track.Keyframes[^1], null);

        (float YawDegrees, Vector3 WorldOffset)[] orientations =
        [
            (0f, new(2f, 3f, -4f)),
            (90f, new(-4f, 3f, -2f)),
            (180f, new(-2f, 3f, 4f)),
            (-90f, new(4f, 3f, 2f))
        ];
        Vector3 origin = new(7f, -2f, 11f);
        foreach (var (degrees, worldOffset) in orientations)
        {
            float yaw = Radians(degrees);
            var instance = new RootMotionInstance(origin, yaw, track);
            var frame = instance.Advance(1f);
            check(FormattableString.Invariant($"wave5_root_motion_godot_yaw_{degrees:F0}"),
                Near(frame.WorldPosition, origin + worldOffset) && Near(frame.FrameDeltaMeters, worldOffset) &&
                NearAngle(frame.WorldYawRadians, yaw + Radians(-170f)) && frame.CompletedThisTick, null);
        }

        var linear = new RootMotionTrack("Walk", 1f, [new(0f, Vector3.Zero, 0f), new(1f, Vector3.UnitX, 0f)]);
        var oneShot = new RootMotionInstance(origin, 0f, linear, animationRate: 2f, holdFinalPose: true);
        var beforeEnd = oneShot.Advance(0.25f);
        var finish = oneShot.Advance(2f);
        var afterEnd = oneShot.Advance(1f);
        check("wave5_root_motion_rate_and_hold_complete_once",
            beforeEnd.WorldPosition == origin + Vector3.UnitX / 2f && !beforeEnd.CompletedThisTick &&
            finish.FrameDeltaMeters == Vector3.UnitX / 2f && finish.CompletedThisTick && oneShot.IsFinished &&
            oneShot.HoldFinalPose && oneShot.ElapsedSeconds == 1f &&
            afterEnd.WorldPosition == finish.WorldPosition && afterEnd.FrameDeltaMeters == Vector3.Zero &&
            !afterEnd.CompletedThisTick, null);

        var released = new RootMotionInstance(origin, 0f, linear);
        bool poseWasActive = released.IsPoseActive;
        var releasedFinish = released.Advance(2f);
        bool poseReleasedOnCompletion = !released.IsPoseActive;
        var releasedNext = released.Advance(0.25f);
        check("wave5_root_motion_hold_retains_pose_and_release_transfers_pose_on_completion",
            oneShot.IsPoseActive && poseWasActive && poseReleasedOnCompletion && !released.IsPoseActive &&
            releasedFinish.WorldPosition == origin + Vector3.UnitX && releasedFinish.FrameDeltaMeters == Vector3.UnitX,
            null);
        check("wave5_root_motion_releasing_pose_keeps_world_endpoint", !released.HoldFinalPose &&
            releasedFinish.CompletedThisTick && !releasedNext.CompletedThisTick &&
            releasedNext.WorldPosition == releasedFinish.WorldPosition && releasedNext.FrameDeltaMeters == Vector3.Zero, null);

        var loop = new RootMotionInstance(origin, 0f, linear, loop: true, holdFinalPose: true);
        var loopStart = loop.Advance(0.75f);
        var wrapped = loop.Advance(2.5f);
        check("wave5_root_motion_loop_wraps_and_reports_world_displacement", !loop.IsFinished &&
            loop.IsPoseActive && loop.ElapsedSeconds == 0.25f && loopStart.WorldPosition == origin + Vector3.UnitX * 0.75f &&
            wrapped.WorldPosition == origin + Vector3.UnitX * 0.25f &&
            wrapped.FrameDeltaMeters == -Vector3.UnitX / 2f && !wrapped.CompletedThisTick, null);

        var paused = new RootMotionInstance(origin, 0f, linear, animationRate: 0f);
        var pausedFrame = paused.Advance(1f);
        check("wave5_root_motion_zero_rate_pauses", !paused.IsFinished && paused.ElapsedSeconds == 0f &&
            pausedFrame.WorldPosition == origin && pausedFrame.FrameDeltaMeters == Vector3.Zero, null);

        var restoredLoop = new RootMotionInstance(origin, 0f, linear, loop: true, holdFinalPose: true);
        restoredLoop.RestoreSnapshot(JsonRoundTrip(loop.CaptureSnapshot()));
        var restoredOneShot = new RootMotionInstance(origin, 0f, linear, animationRate: 2f, holdFinalPose: true);
        restoredOneShot.RestoreSnapshot(JsonRoundTrip(oneShot.CaptureSnapshot()));
        var restoredRelease = new RootMotionInstance(origin, 0f, linear);
        restoredRelease.RestoreSnapshot(JsonRoundTrip(released.CaptureSnapshot()));
        check("wave5_root_motion_snapshot_preserves_next_delta_and_completion",
            restoredLoop.IsPoseActive && restoredLoop.Advance(0.125f) == loop.Advance(0.125f) &&
            restoredOneShot.IsFinished && restoredOneShot.IsPoseActive && restoredOneShot.Advance(0.125f) == afterEnd &&
            restoredRelease.IsFinished && !restoredRelease.IsPoseActive && restoredRelease.Advance(0.125f) == releasedNext,
            null);
    }

    private static void CheckSyntheticActorState(Action<string, bool, string?> check)
    {
        var director = new ActorStateDirector();
        var visibility = new List<(string? Label, int? ActorRef, bool Hidden, bool Destroyed)>();
        director.VisibilityChanged += change =>
            visibility.Add((change.Target.Label, change.Target.ActorRef, change.IsHidden, change.IsDestroyed));
        bool hidden = Dispatch(Hide, [17], ("Target", "Fixture"));
        bool shown = Dispatch(Hide, [17], ("ActorLabel", "fixture"), ("HideActor", false));
        bool hiddenViaAlias = Dispatch(Hide, [17], ("Target", "Fixture"), ("bHide", true));
        bool shownViaAlias = Dispatch(Hide, [17], ("Target", "Fixture"), ("Hide", false));
        bool destroyed = Dispatch(Destroy, [17], ("TargetLabel", "Fixture"));
        bool afterDestroy = Dispatch(Hide, [17], ("Target", "Fixture"), ("HideActor", false));
        check("wave5_actor_visibility_defaults_aliases_and_terminal_destroy", hidden && shown && hiddenViaAlias &&
            shownViaAlias && destroyed && afterDestroy && visibility.Select(change => (change.Hidden, change.Destroyed))
                .SequenceEqual([(true, false), (false, false), (true, false), (false, false), (true, true)]) &&
            visibility.All(change => change.ActorRef == 17 && EqualLabel(change.Label, "Fixture")), null);

        bool multiTarget = Dispatch(Hide, [19, 20, 19], ("Target", "Crowd"));
        Dispatch(Destroy, [19]);
        check("wave5_actor_visibility_keeps_resolved_actors_independent", multiTarget &&
            director.CaptureSnapshot().Actors.Single(state => state.Target.ActorRef == 19).IsDestroyed &&
            director.CaptureSnapshot().Actors.Single(state => state.Target.ActorRef == 20) is
                { IsHidden: true, IsDestroyed: false } && visibility.Count == 8, null);

        bool pendingDestroy = Dispatch(Destroy, [], ("Target", "Pending"));
        bool resolvedShow = Dispatch(Hide, [23], ("ActorLabel", "pending"), ("HideActor", false));
        bool refOnlyShow = Dispatch(Hide, [23], ("HideActor", false));
        check("wave5_actor_ref_inherits_destroy_from_unresolved_label",
            pendingDestroy && resolvedShow && refOnlyShow && director.CaptureSnapshot().Actors
                .Single(state => EqualLabel(state.Target.Label, "Pending")) is
                { Target.ActorRef: 23, IsHidden: true, IsDestroyed: true }, null);

        List<ActorLightProperties> lightChanges = [];
        director.LightChanged += change => lightChanges.Add(change.Properties);
        var color = new ActorLightColor(17, 110, 240, 255);
        bool firstLight = Dispatch(Light, [], ("Object", "Lamp"), ("LightBrightness", 0f), ("LightColor", color),
            ("LightPeriod", (byte)23), ("LightPhase", (byte)5), ("LightType", (byte)9));
        bool nextLight = Dispatch(Light, [], ("LightLabel", "lamp"), ("LightType", (byte)1),
            ("bCastsShadowMapShadows", false));
        var lamp = director.CaptureSnapshot().Actors.Single(state => EqualLabel(state.Target.Label, "Lamp")).Light;
        check("wave5_actor_light_patches_preserve_unmentioned_properties", firstLight && nextLight &&
            lightChanges is [{ LightBrightness: 0f, LightPeriod: 23, LightPhase: 5, LightType: 9 },
                { LightBrightness: null, LightColor: null, LightType: 1, CastsShadowMapShadows: false }] &&
            lamp is { LightBrightness: 0f, LightPeriod: 23, LightPhase: 5, LightType: 1, CastsShadowMapShadows: false } &&
            lamp.LightColor == color, null);

        var spotlight = new List<bool>();
        director.CameraSpotlightChanged += change => spotlight.Add(change.SpotlightOn);
        bool defaultSpotlight = Dispatch(Spotlight, [], ("CameraLabel", "Camera"));
        bool enabledSpotlight = Dispatch(Spotlight, [], ("CameraLabel", "camera"), ("SpotlightOn", true));
        check("wave5_actor_camera_spotlight_defaults_to_off", defaultSpotlight && enabledSpotlight &&
            spotlight.SequenceEqual([false, true]), null);

        List<ActorCollisionProperties> collisions = [];
        director.CollisionChanged += change => collisions.Add(change.Properties);
        bool firstCollision = Dispatch(Collision, [], ("Target", "Blocker"), ("CollideActors", (byte)0),
            ("CollideWorld", (byte)1), ("BlockActors", (byte)2), ("BlockPlayers", 0), ("BlockHavok", 1),
            ("BlockNonZeroExtentTraces", true), ("WorldGeometry", false));
        bool nextCollision = Dispatch(Collision, [], ("TargetLabel", "blocker"), ("CollideActors", 2),
            ("CollideWorld", 0));
        var collision = director.CaptureSnapshot().Actors.Single(state => EqualLabel(state.Target.Label, "Blocker")).Collision;
        check("wave5_actor_collision_decodes_native_tristate_and_merges_patches", firstCollision && nextCollision &&
            collisions is [
                { CollideActors: CollisionChange.SetToTrue, CollideWorld: CollisionChange.SetToFalse,
                    BlockActors: CollisionChange.DoNotChange, BlockPlayers: CollisionChange.SetToTrue,
                    BlockHavok: CollisionChange.SetToFalse, BlockNonZeroExtentTraces: CollisionChange.SetToTrue,
                    WorldGeometry: CollisionChange.SetToFalse },
                { CollideActors: CollisionChange.DoNotChange, CollideWorld: CollisionChange.SetToTrue }] &&
            collision is { CollideActors: CollisionChange.SetToTrue, CollideWorld: CollisionChange.SetToTrue,
                BlockActors: CollisionChange.DoNotChange, BlockPlayers: CollisionChange.SetToTrue,
                BlockHavok: CollisionChange.SetToFalse, BlockNonZeroExtentTraces: CollisionChange.SetToTrue,
                WorldGeometry: CollisionChange.SetToFalse }, null);

        bool missingTarget = Dispatch(Hide, []);
        bool unknownAction = Dispatch("ActionSpawnAI", []);
        var saved = director.CaptureSnapshot();
        var restored = new ActorStateDirector();
        restored.RestoreSnapshot(JsonRoundTrip(saved));
        check("wave5_actor_state_json_roundtrip_and_unknown_action_handling", !missingTarget && !unknownAction &&
            JsonSerializer.Serialize(saved) == JsonSerializer.Serialize(restored.CaptureSnapshot()), null);
        restored.HandleWorldAction(Request(Hide, [17], ("Target", "Fixture"), ("HideActor", false)));
        check("wave5_actor_state_restored_destroy_remains_terminal",
            restored.CaptureSnapshot().Actors.Single(state => state.Target.ActorRef == 17) is
                { IsHidden: true, IsDestroyed: true }, null);

        bool Dispatch(string action, IReadOnlyList<int> references, params (string Key, object? Value)[] args) =>
            director.HandleWorldAction(Request(action, references, args));
    }

    private static readonly string[] ActionClasses = [Hide, Destroy, Light, Spotlight, Collision];

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        var maps = BsmLevelLoader.DiscoverCampaignMaps(root);
        string mapDirectory = Path.Combine(root, "Content", "Maps");
        check("wave5_original_campaign_maps", maps.Count == CampaignCounts.Count, string.Join(", ", maps));
        int[] lightFields = new int[6];
        foreach (string map in maps)
        {
            var package = new UnrealPackage(Path.Combine(mapDirectory, map));
            var graph = ScriptGraphReader.Extract(package);
            var director = new ActorStateDirector(package);
            var lights = new ActorStateDirector(package);
            lights.LightChanged += change =>
            {
                var fields = change.Properties;
                if (fields.LightBrightness.HasValue) lightFields[0]++;
                if (fields.LightColor.HasValue) lightFields[1]++;
                if (fields.LightPeriod.HasValue) lightFields[2]++;
                if (fields.LightPhase.HasValue) lightFields[3]++;
                if (fields.LightType.HasValue) lightFields[4]++;
                if (fields.CastsShadowMapShadows.HasValue) lightFields[5]++;
            };
            int[] counts = new int[ActionClasses.Length];
            var rejected = new List<string>();
            foreach (var node in graph.Nodes)
            {
                int index = Array.IndexOf(ActionClasses, node.ClassName);
                if (index < 0) continue;
                counts[index]++;
                // Examine all light patches independently of the other actions' export order.
                var receiver = node.ClassName == Light ? lights : director;
                if (!receiver.HandleWorldAction(new(0, 0, node.ExportRef, node.ClassName, node.Properties, [])))
                    rejected.Add($"{node.ClassName}#{node.ExportRef}");
            }

            int[]? expected = CampaignCounts.GetValueOrDefault(map);
            string detail = string.Join(" ", ActionClasses.Select((action, index) => $"{action[6..]}={counts[index]}")) +
                $" rejected={rejected.Count}" + (rejected.Count == 0 ? "" : $" ({string.Join(", ", rejected)})");
            Console.WriteLine($"  WAVE5_ORIGINAL {map} {detail}");
            check($"wave5_original_actor_actions_{map}", expected is not null && counts.SequenceEqual(expected) &&
                rejected.Count == 0, detail);

            switch (map)
            {
                case "0-Lighthouse.bsm":
                    CheckLighthouse(package, graph, check);
                    break;
                case "1-Welcome.bsm":
                    CheckWelcome(package, graph, check);
                    break;
                case "1-Medical.bsm":
                    CheckMedical(package, graph, check);
                    break;
            }
        }
        int[] expectedLightFields = [313, 97, 31, 3, 535, 0];
        string lightDetail = $"brightness={lightFields[0]} color={lightFields[1]} period={lightFields[2]} " +
            $"phase={lightFields[3]} type={lightFields[4]} shadowMap={lightFields[5]}";
        Console.WriteLine($"  WAVE5_ORIGINAL light_fields {lightDetail}");
        check("wave5_original_campaign_applies_all_enabled_native_light_fields",
            lightFields.SequenceEqual(expectedLightFields), lightDetail);
    }

    private static readonly Dictionary<string, int[]> CampaignCounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0-Lighthouse.bsm"] = [7, 1, 52, 0, 4],
        ["1-Medical.bsm"] = [48, 37, 93, 0, 42],
        ["1-Welcome.bsm"] = [137, 75, 166, 4, 59],
        ["2-Fisheries.bsm"] = [48, 65, 100, 2, 19],
        ["2-SubBay.bsm"] = [21, 6, 27, 0, 9],
        ["3-Arcadia.bsm"] = [25, 52, 57, 0, 12],
        ["3-Market.bsm"] = [6, 4, 5, 0, 13],
        ["4-Recreation.bsm"] = [58, 90, 145, 0, 49],
        ["5-Hephaestus.bsm"] = [23, 13, 38, 0, 14],
        ["5-Ryan.bsm"] = [13, 0, 13, 0, 7],
        ["6-Resi.bsm"] = [7, 23, 3, 0, 19],
        ["6-Slums.bsm"] = [3, 2, 0, 0, 6],
        ["7-BossFight.bsm"] = [24, 10, 4, 0, 10],
        ["7-Gauntlet.bsm"] = [31, 4, 6, 0, 6],
        ["7-Science.bsm"] = [18, 30, 84, 0, 15]
    };

    private static void CheckLighthouse(UnrealPackage package, ScriptGraphData graph,
        Action<string, bool, string?> check)
    {
        var director = new ActorStateDirector(package);
        var lightUpdates = new List<(string? Label, ActorLightProperties Properties)>();
        director.LightChanged += change => lightUpdates.Add((change.Target.Label, change.Properties));
        var runtime = LevelScriptRuntime.FromPackage(package, new StateHost(director));
        bool started = Start(runtime, graph, "LHLightSetup");
        runtime.Advance(1);
        check("wave5_real_lighthouse_initializes_13_light_types", started && lightUpdates.Count == 13 &&
            lightUpdates.All(change => change.Properties.LightType == 0) &&
            lightUpdates.Select(change => change.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 13,
            $"updates={lightUpdates.Count}");

        ExtractedActionNode[] cityLights = graph.Nodes.Where(node => node.ClassName == Light &&
            EqualLabel(node.Properties.GetValueOrDefault("Object") as string, "CityLight")).ToArray();
        var changedFields = new List<ActorLightProperties>();
        var isolated = new ActorStateDirector(package);
        isolated.LightChanged += change => changedFields.Add(change.Properties);
        foreach (var node in cityLights)
            isolated.HandleWorldAction(new(0, 0, node.ExportRef, node.ClassName, node.Properties, []));
        check("wave5_real_lighthouse_disabled_brightness_preserves_value",
            changedFields.Any(fields => fields is { LightType: 4, LightBrightness: null }),
            $"CityLight actions={cityLights.Length}");
    }

    private static void CheckWelcome(UnrealPackage package, ScriptGraphData graph,
        Action<string, bool, string?> check)
    {
        var director = new ActorStateDirector(package);
        var visibility = new List<(string? Label, bool Hidden, bool Destroyed)>();
        var spotlight = new List<(string? Label, bool On)>();
        var lights = new List<(string? Label, ActorLightProperties Properties)>();
        director.VisibilityChanged += change =>
            visibility.Add((change.Target.Label, change.IsHidden, change.IsDestroyed));
        director.CameraSpotlightChanged += change => spotlight.Add((change.Target.Label, change.SpotlightOn));
        director.LightChanged += change => lights.Add((change.Target.Label, change.Properties));
        var host = new StateHost(director);
        var runtime = LevelScriptRuntime.FromPackage(package, host);

        bool startedSpotlight = Start(runtime, graph, "CameraSpotScript");
        bool startedCrawler = Start(runtime, graph, "CCAmbusher");
        runtime.Advance(12);
        bool startedReveal = Start(runtime, graph, "HiddenThug2");
        runtime.Advance(30);
        var crawlerStates = visibility.Where(change => EqualLabel(change.Label, "WelcomeCrawlerAmbusher"))
            .Select(change => (change.Hidden, change.Destroyed)).ToArray();
        var cameraStates = spotlight.Where(change => EqualLabel(change.Label, "BathysphereCamera"))
            .Select(change => change.On).ToArray();
        check("wave5_real_welcome_crawler_hide_show_destroy", startedCrawler && startedReveal &&
            crawlerStates.SequenceEqual([(true, false), (false, false), (true, true)]),
            string.Join(", ", crawlerStates));
        check("wave5_real_welcome_bathysphere_spotlight_from_authored_scripts", startedSpotlight &&
            cameraStates.SequenceEqual([false, true]), string.Join(", ", cameraStates));

        var crawlerCollision = new ActorStateDirector(package);
        bool collisionFound = DispatchAuthored(crawlerCollision, graph, "CCAmbusher", Collision, "Target",
            "WelcomeCrawlerAmbusher");
        check("wave5_real_welcome_crawler_collision_off_for_root_motion", collisionFound &&
            crawlerCollision.CaptureSnapshot().Actors.SingleOrDefault()?.Collision is
                { CollideActors: CollisionChange.SetToFalse, CollideWorld: CollisionChange.SetToFalse,
                    BlockActors: CollisionChange.SetToFalse, BlockPlayers: CollisionChange.SetToFalse,
                    BlockNonZeroExtentTraces: CollisionChange.SetToFalse }, null);

        visibility.Clear();
        lights.Clear();
        director.RestoreSnapshot(new([]));
        runtime = LevelScriptRuntime.FromPackage(package, host);
        runtime.PublishMessage("MessageLevelStarted", package.PackageName);
        runtime.Advance(75);
        runtime.PublishMessage("MessagePlayerUsedObject", "Wel_RadioPickup");
        runtime.Advance(2);
        var radioStates = visibility.Where(change => EqualLabel(change.Label, "Wel_RadioPickup"))
            .Select(change => (change.Hidden, change.Destroyed)).ToArray();
        ActorLightProperties[] murderA = FindLights("MurderLightA");
        ActorLightProperties[] murderB = FindLights("MurderLightB");
        ActorLightProperties[] radio = FindLights("RadioLight");
        check("wave5_real_welcome_radio_show_destroy", radioStates.SequenceEqual([(false, false), (true, true)]),
            string.Join(", ", radioStates));
        check("wave5_real_welcome_murder_lights_decode_native_structs",
            murderA.FirstOrDefault()?.LightType == 9 && murderB.FirstOrDefault()?.LightType == 9 &&
            murderA.Any(fields => fields is { LightType: 1, LightBrightness: 1f }) &&
            murderB.Any(fields => fields is { LightType: 1, LightBrightness: 0.25f }),
            $"MurderLightA={Describe(murderA)}, MurderLightB={Describe(murderB)}");
        check("wave5_real_welcome_radio_light_brightness_zero",
            radio.LastOrDefault()?.LightBrightness == 0f, $"RadioLight={Describe(radio)}");

        lights.Clear();
        director.RestoreSnapshot(new([]));
        runtime = LevelScriptRuntime.FromPackage(package, host);
        bool startedSetup = Start(runtime, graph, "ElectricLightSetupScript");
        runtime.Advance(1);
        bool openedShutters = Start(runtime, graph, "OpenShutters");
        runtime.Advance(60);
        ActorLightProperties[] finley = FindLights("FinleyLight");
        byte?[] finleyTypes = [0, 4, 1];
        check("wave5_real_welcome_finley_light_type_sequence", startedSetup && openedShutters &&
            finley.Select(fields => fields.LightType).SequenceEqual(finleyTypes), $"FinleyLight={Describe(finley)}");

        ActorLightProperties[] FindLights(string label) => lights
            .Where(change => EqualLabel(change.Label, label)).Select(change => change.Properties).ToArray();

        static string Describe(IEnumerable<ActorLightProperties> fields) => string.Join(" ", fields.Select(field =>
            FormattableString.Invariant($"type={field.LightType},brightness={field.LightBrightness}")));
    }

    private static void CheckMedical(UnrealPackage package, ScriptGraphData graph,
        Action<string, bool, string?> check)
    {
        var director = new ActorStateDirector(package);
        List<ActorCollisionProperties> changes = [];
        director.CollisionChanged += change => changes.Add(change.Properties);
        bool locked = DispatchAuthored(director, graph, "AI_ShotgunAmbush_LockPlayerIn", Collision, "Target", "DentalGateBV");
        bool unlocked = DispatchAuthored(director, graph, "AI_ShotgunAmbush_LetPlayerOut", Collision, "Target", "DentalGateBV");
        check("wave5_real_medical_dental_gate_collision_enable_disable", locked && unlocked &&
            changes is [
                { CollideActors: CollisionChange.SetToTrue, CollideWorld: CollisionChange.DoNotChange,
                    BlockActors: CollisionChange.SetToTrue, BlockPlayers: CollisionChange.SetToTrue,
                    BlockNonZeroExtentTraces: CollisionChange.SetToTrue, BlockHavok: CollisionChange.SetToTrue },
                { CollideActors: CollisionChange.SetToFalse, CollideWorld: CollisionChange.DoNotChange,
                    BlockActors: CollisionChange.SetToFalse, BlockPlayers: CollisionChange.SetToFalse,
                    BlockNonZeroExtentTraces: CollisionChange.SetToFalse, BlockHavok: CollisionChange.SetToFalse }], null);
    }

    private static bool Start(LevelScriptRuntime runtime, ScriptGraphData graph, string label)
    {
        var script = graph.Scripts.SingleOrDefault(candidate => EqualLabel(candidate.Label, label));
        return script is not null && runtime.StartScript(script.ExportRef);
    }

    private static bool DispatchAuthored(ActorStateDirector director, ScriptGraphData graph, string scriptLabel,
        string actionClass, string targetProperty, string target)
    {
        var script = graph.Scripts.SingleOrDefault(candidate => EqualLabel(candidate.Label, scriptLabel));
        if (script is null) return false;
        var node = graph.Nodes.SingleOrDefault(candidate => script.RootActionRefs.Contains(candidate.ExportRef) &&
            candidate.ClassName == actionClass && EqualLabel(candidate.Properties.GetValueOrDefault(targetProperty) as string, target));
        return node is not null && director.HandleWorldAction(new(0, script.ExportRef, node.ExportRef,
            actionClass, node.Properties, []));
    }

    private sealed class StateHost(ActorStateDirector director) : IScriptWorldHost
    {
        public IReadOnlyList<int> ResolveActorsByLabel(string label) => [];
        public void OnWorldAction(WorldActionRequest request) => director.HandleWorldAction(request);
        public bool IsWorldActionComplete(WorldActionRequest request) => true;
        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }
    }

    private static WorldActionRequest Request(string action, IReadOnlyList<int> references,
        params (string Key, object? Value)[] args) => new(0, 0, 0, action,
            args.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase), references);

    private static bool EqualLabel(string? lhs, string rhs) => string.Equals(lhs, rhs, StringComparison.OrdinalIgnoreCase);
    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 0.0001f;
    private static bool NearAngle(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, MathF.Tau)) < 0.0001f;
    private static float Radians(float degrees) => degrees * MathF.PI / 180f;
    private static T JsonRoundTrip<T>(T data) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(data))!;
}
