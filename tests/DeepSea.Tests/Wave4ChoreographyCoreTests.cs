using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave4ChoreographyCoreTests
{
    private static readonly Vector3 DistantPlayer = new(100, 0, 100);

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckEnemyMovement(check);
        CheckSpawns(check);
        CheckTargetActions(check);
        CheckLocksAndSnapshot(check);
    }

    private static void CheckEnemyMovement(Action<string, bool, string?> check)
    {
        Vector3 destination = new(6, 0, 4);
        var nav = new PathNodeNavGraph([Vector3.Zero, new(0, 0, 4), new(3, 0, 4), destination], 4.1f);
        var enemy = new EnemyAiUnit("patrol", EnemyArchetype.Splicer, Vector3.Zero, 0.4f) { ScriptedLock = true };
        var lockedPatrol = enemy.Step(1, DistantPlayer, false, nav);
        var lockedAggro = enemy.Step(1, Vector3.UnitX, true, nav);
        check("wave4_lock_freezes_patrol_and_aggro", enemy.State == EnemyBehaviorState.Patrol &&
            lockedPatrol == new EnemyStepOutput(Vector3.Zero, 0.4f, false, 0f, false, false) && lockedAggro == lockedPatrol, null);
        enemy.ScriptedLock = false;
        check("wave4_shows_normal_aggro_after_unlock", enemy.Step(0.1f, Vector3.UnitX, true, nav) is
            { BecameAlert: true, PerformedAttack: true }, null);

        var walker = new EnemyAiUnit("walker", EnemyArchetype.Splicer, Vector3.Zero, 0f);
        var runner = new EnemyAiUnit("runner", EnemyArchetype.Splicer, Vector3.Zero, 0f);
        List<(string Id, string? Name)> completions = [];
        walker.MovementGoalReached += (id, name) => completions.Add((id, name));
        runner.MovementGoalReached += (id, name) => completions.Add((id, name));
        walker.SetScriptedMoveGoal(destination, shouldRun: false, shouldBeAggressive: false, goalName: "walk");
        runner.SetScriptedMoveGoal(destination, shouldRun: true, shouldBeAggressive: true, goalName: "run");
        walker.Step(0.5f, Vector3.UnitX, true, nav);
        runner.Step(0.5f, DistantPlayer, false, nav);
        check("wave4_scripted_movement_uses_graph_and_walk_run_speeds",
            walker is { State: EnemyBehaviorState.Patrol, ActiveGoalName: "walk" } &&
            runner is { State: EnemyBehaviorState.Chase, ActiveGoalName: "run" } &&
            Near(walker.Position, new(0, 0, 3.7f * 0.65f * 0.5f)) &&
            Near(runner.Position, new(0, 0, 3.7f * 1.15f * 0.5f)), null);

        for (int i = 0; i < 20; i++)
        {
            if (walker.HasScriptedMoveGoal) walker.Step(0.25f, DistantPlayer, false, nav);
            if (runner.HasScriptedMoveGoal) runner.Step(0.25f, DistantPlayer, false, nav);
        }
        check("wave4_arrival_clears_goal_at_three_quarter_meter", !walker.HasScriptedMoveGoal &&
            !runner.HasScriptedMoveGoal && walker.ActiveGoalName is null && runner.ActiveGoalName is null &&
            Vector3.Distance(walker.Position, destination) <= 0.75f &&
            Vector3.Distance(runner.Position, destination) <= 0.75f, null);
        walker.Step(1, DistantPlayer, false, nav);
        runner.Step(1, DistantPlayer, false, nav);
        check("wave4_arrival_event_fires_once_per_enemy", completions.SequenceEqual([("runner", "run"), ("walker", "walk")]), null);

        enemy.SetScriptedMoveGoal(destination, shouldRun: false, shouldBeAggressive: true, goalName: "pending");
        enemy.ApplyHit(1f, isShock: true, isWrench: false, shockDuration: 0.6f);
        enemy.ScriptedLock = true;
        float yawBefore = enemy.YawRadians;
        var stunned = enemy.Step(0.25f, DistantPlayer, false, nav);
        bool shockTicked = MathF.Abs(enemy.ShockRemaining - 0.35f) < 1e-4f;
        enemy.Step(0.5f, DistantPlayer, false, nav);
        check("wave4_locked_shock_ticks_without_changing_state_or_goal", shockTicked &&
            stunned == new EnemyStepOutput(Vector3.Zero, yawBefore, false, 0f, false, false) &&
            enemy is { State: EnemyBehaviorState.Shocked, IsShocked: false, ActiveGoalName: "pending" }, null);
        enemy.ScriptedLock = false;
        enemy.Step(0.25f, DistantPlayer, false, nav);
        check("wave4_goal_resumes_after_shock_and_lock", enemy.State == EnemyBehaviorState.Chase &&
            enemy.Position.Z > 0f && enemy.HasScriptedMoveGoal, null);

        var protector = new EnemyAiUnit("protector", EnemyArchetype.BigDaddy, Vector3.Zero, 0f);
        protector.SetScriptedMoveGoal(destination, shouldRun: true, shouldBeAggressive: true);
        var attack = protector.Step(0.1f, Vector3.UnitX, true, nav);
        bool stoppedForAttack = protector is { Position: { Z: 0f }, State: EnemyBehaviorState.Attack, HasScriptedMoveGoal: true };
        protector.Step(0.5f, DistantPlayer, false, nav);
        protector.ClearScriptedMoveGoal();
        var regularAttack = protector.Step(2f, protector.Position + Vector3.UnitX, true, nav);
        check("wave4_aggressive_goal_can_attack_resume_and_provoke", attack.PerformedAttack && stoppedForAttack &&
            protector.Position.Z > 0f && !protector.HasScriptedMoveGoal && regularAttack.PerformedAttack, null);

        var teleported = new EnemyAiUnit("teleport", EnemyArchetype.Splicer, Vector3.Zero, 0f);
        teleported.SetScriptedMoveGoal(destination, shouldRun: false, shouldBeAggressive: false);
        teleported.Step(0.5f, DistantPlayer, false, nav);
        var newPosition = new Vector3(3, 0, 4);
        teleported.Teleport(newPosition, 1.2f);
        teleported.Teleport(newPosition);
        bool keptPose = teleported.Position == newPosition && teleported.YawRadians == 1.2f;
        teleported.Step(0.5f, DistantPlayer, false, nav);
        check("wave4_teleport_clears_old_route_and_keeps_goal", keptPose &&
            Near(teleported.Position, newPosition + new Vector3(3.7f * 0.65f * 0.5f, 0, 0)) &&
            teleported.HasScriptedMoveGoal, null);

        var disconnected = new PathNodeNavGraph([Vector3.Zero, destination], 1f);
        var direct = new EnemyAiUnit("direct", EnemyArchetype.Splicer, Vector3.Zero, 0f);
        direct.SetScriptedMoveGoal(destination, shouldRun: false, shouldBeAggressive: false);
        bool waitedForPath = direct.Step(1f, DistantPlayer, false, disconnected).NewPosition == Vector3.Zero;
        var movedDirectly = direct.Step(1f, DistantPlayer, false, null);
        direct.ApplyHit(1f, isShock: true, isWrench: false);
        bool pausedWhileShocked = direct.Step(0.5f, DistantPlayer, false, null).NewPosition == movedDirectly.NewPosition;
        direct.ForceDead();
        check("wave4_direct_route_shock_dead_and_disconnected_graph", waitedForPath && direct.HasScriptedMoveGoal &&
            Near(movedDirectly.NewPosition, Vector3.Normalize(destination) * (3.7f * 0.65f)) && pausedWhileShocked &&
            direct.Step(10f, DistantPlayer, false, null).NewPosition == movedDirectly.NewPosition, null);
    }

    private static void CheckSpawns(Action<string, bool, string?> check)
    {
        var director = new SceneChoreographyDirector();
        List<AiSpawnRequest> ai = [];
        List<ReactiveActorSpawnRequest> reactive = [];
        List<PickupSpawnRequest> pickups = [];
        director.AiSpawnRequested += ai.Add;
        director.ReactiveActorSpawnRequested += reactive.Add;
        director.PickupSpawnRequested += pickups.Add;

        foreach (string type in new[] { "AI.SpawnedMeleeThug", "AI.SpawnedBouncer", "AI.BigRosie", "AI.Protector",
            "AI.Turret", "AI.SpawnedSecurityBot", "AI.SentryBot" })
            director.HandleWorldAction(Request("ActionSpawnAI", ("AITypeToSpawn_Name", type), ("AITypeToSpawn", 4),
                ("SpawnLocationLabel", "SpawnA"), ("SpawnedAILabel", "NamedAI"), ("SpawnedAIPatrol", "PatrolA"),
                ("SpawnedAILootContainer_Name", "ContainerA")));

        check("wave4_drives_spawn_archetypes_and_preserves_named_ai", ai.Select(spawn => spawn.Archetype).SequenceEqual([
            EnemyArchetype.Splicer, EnemyArchetype.BigDaddy, EnemyArchetype.BigDaddy, EnemyArchetype.BigDaddy,
            EnemyArchetype.Turret, EnemyArchetype.SecurityBot, EnemyArchetype.SecurityBot]) &&
            ai.All(spawn => spawn is { SpawnLocationLabel: "SpawnA", SpawnedAiLabel: "NamedAI",
                PatrolLabel: "PatrolA", LootContainerName: "ContainerA" }) &&
            ai.SequenceEqual(director.SpawnedAiHistory), null);
        bool anonymous = director.HandleWorldAction(Request("ActionSpawnAI",
            ("AITypeToSpawn", "AI.Thug"), ("SpawnLocationLabel", "SpawnA")));
        check("wave4_identical_actions_receive_unique_ids_and_ai_label_is_optional", anonymous &&
            ai[^1] is { SpawnedAiLabel: "", AiTypeName: "AI.Thug" } &&
            ai.Select(spawn => spawn.SpawnId).SequenceEqual(Enumerable.Range(1, ai.Count).Select(id => (long)id)), null);

        bool effect = director.HandleWorldAction(Request("ActionSpawnReactiveActor", ("ReactiveActorClass", 5),
            ("ReactiveActorClass_Name", "FX.Water"), ("TargetActorLabel", "WaterMark"), ("ActorLabel", "Water"),
            ("StartsPhysical", "True")));
        check("wave4_spawn_reactive_actor_keeps_class_placement_and_physics", effect &&
            reactive is [{ ActorClassName: "FX.Water", TargetActorLabel: "WaterMark", ActorLabel: "Water", StartsPhysical: true }] &&
            reactive.SequenceEqual(director.SpawnedReactiveHistory), null);

        bool bullets = director.HandleWorldAction(Request("ActionSpawnPickup", ("PickupClass_Name", "Fixture.Rounds"),
            ("ItemClass", "Fixture.PistolRound"), ("StackSize", "3"), ("TargetActorLabel", "Vendor"), ("StartsPhysical", true)));
        bool scripted = director.HandleWorldAction(Request("ActionSpawnPickup",
            ("PickupClass", "Fixture.SupplyCrate"), ("ActorLabel", "ScriptedPickup")));
        check("wave4_spawn_pickup_preserves_stack_and_supports_script_placement", bullets && scripted &&
            pickups is [{ PickupClassName: "Fixture.Rounds", ItemClassName: "Fixture.PistolRound", StackSize: 3,
                TargetActorLabel: "Vendor", StartsPhysical: true },
                { ActorLabel: "ScriptedPickup", StackSize: 1, TargetActorLabel: "", StartsPhysical: false }] &&
            pickups[1].SpawnId > pickups[0].SpawnId && pickups[0].SpawnId > reactive[0].SpawnId, null);

        check("wave4_unhandled_or_invalid_spawn_has_no_side_effect", !director.HandleWorldAction(Request("ActionApplyImpulse")) &&
            !director.HandleWorldAction(Request("ActionSpawnAI", ("AITypeToSpawn", "None"))) &&
            !director.HandleWorldAction(Request("ActionSpawnReactiveActor", ("TargetActorLabel", "MissingClass"))) &&
            ai.Count == 8 && reactive.Count == 1, null);
    }

    private static void CheckTargetActions(Action<string, bool, string?> check)
    {
        var director = new SceneChoreographyDirector();
        List<MovementGoalRequest> goals = [];
        List<PawnTeleportRequest> teleports = [];
        List<PawnPhysicsChangeRequest> physics = [];
        List<ForcedPlayerMoveRequest> forced = [];
        director.MovementGoalPosted += goals.Add;
        director.PawnTeleportRequested += teleports.Add;
        director.PawnPhysicsChanged += physics.Add;
        director.ForcedPlayerMoveRequested += forced.Add;

        int[] targets = [17, 23];
        var goal = Request("ActionPostMovementGoal", ("AILabel", "Runner"), ("Destination", "Exit"),
            ("bShouldRun", true), ("bShouldBeAggressive", "1"), ("GoalName", "ExitGoal"), ("Priority", 27.5f));
        director.HandleWorldAction(goal with { TargetActorRefs = targets });
        director.HandleWorldAction(Request("ActionPostMovementGoal", ("DestinationLabel", "SecondExit"))
            with { TargetActorRefs = [41] });
        targets[0] = 0;
        check("wave4_movement_request_preserves_settings_and_target_refs", goals is [
            { TargetLabel: "Runner", DestinationLabel: "Exit", ShouldRun: true, ShouldBeAggressive: true,
                GoalName: "ExitGoal", Priority: 27.5f, TargetActorRefs: [17, 23] },
            { TargetLabel: "", DestinationLabel: "SecondExit", ShouldRun: false, ShouldBeAggressive: false,
                GoalName: null, Priority: 0f, TargetActorRefs: [41] }] && goals[1].GoalId > goals[0].GoalId, null);

        director.HandleWorldAction(Request("ActionTeleportPawnToLocation", ("ActorLabel", "Player"), ("MarkerLabel", "Start"))
            with { TargetActorRefs = [11] });
        check("wave4_teleport_request_preserves_pawn_reference_and_marker", teleports is
            [{ PawnLabel: "Player", TargetActorRefs: [11], MarkerLabel: "Start" }], null);

        director.HandleWorldAction(Request("ActionChangePawnPhysics", ("Target", "Player"), ("DisablePhysics", true),
            ("EnableRootMotionWhenPhysicsDisabled", true)) with { TargetActorRefs = [11] });
        director.HandleWorldAction(Request("ActionChangePawnPhysics", ("TargetLabel", "Player"), ("NewPhysics", "Walking")));
        check("wave4_pawn_physics_covers_native_flags_and_explicit_mode", physics is [
            { TargetLabel: "Player", TargetActorRefs: [11], PhysicsMode: null, DisablePhysics: true,
                EnableRootMotionWhenPhysicsDisabled: true },
            { TargetLabel: "Player", PhysicsMode: "Walking", DisablePhysics: false, EnableRootMotionWhenPhysicsDisabled: false }], null);

        director.HandleWorldAction(Request("ActionForcePlayerMove", ("MarkerLabel", "Capsule"), ("MarkerBoneName", "Socket"),
            ("LocationDeltaPerSecond", 300), ("RotationDeltaPerSecond", 60_000)));
        check("wave4_force_player_move_carries_authored_socket_and_rates", forced is [
            { MarkerLabel: "Capsule", MarkerBoneName: "Socket", LocationDeltaPerSecond: 300f, RotationDeltaPerSecond: 60_000f }
            ] && !director.IsPlayerMovementDisabled, null);
    }

    private static void CheckLocksAndSnapshot(Action<string, bool, string?> check)
    {
        var director = new SceneChoreographyDirector();
        List<bool> movement = [];
        List<bool> hud = [];
        director.PlayerMovementLockChanged += movement.Add;
        director.HudDisplayStateChanged += hud.Add;
        director.HandleWorldAction(Request("ActionDisablePlayerMovement", ("DisableMovement", "True")));
        director.HandleWorldAction(Request("ActionDisablePlayerMovement"));
        director.HandleWorldAction(Request("ActionDisablePlayerMovement", ("bDisable", true)));
        check("wave4_omitted_native_movement_lock_property_unlocks", movement.SequenceEqual([true, false, true]) &&
            director.IsPlayerMovementDisabled, null);
        director.HandleWorldAction(Request("ActionSetHUDDisplayState"));
        director.HandleWorldAction(Request("ActionSetHUDDisplayState", ("EnableHUD", true)));
        director.HandleWorldAction(Request("ActionSetHUDDisplayState", ("bHideHUD", true)));
        director.HandleWorldAction(Request("ActionSetHUDDisplayState", ("ShowHUD", true)));
        director.HandleWorldAction(Request("ActionSetHUDDisplayState", ("HUDState", "Hidden")));
        check("wave4_hud_native_default_and_aliases", hud.SequenceEqual([true, false, true, false, true]) &&
            director.IsHudHidden, null);

        var ai = Request("ActionSpawnAI", ("AITypeToSpawn", "AI.Thug"), ("SpawnLocationLabel", "Marker"));
        director.HandleWorldAction(ai);
        director.HandleWorldAction(Request("ActionSpawnReactiveActor",
            ("ReactiveActorClass", "FX.Water"), ("TargetActorLabel", "Water")));
        director.HandleWorldAction(ai);
        ChoreographySnapshot snapshot = director.CaptureSnapshot();
        director.HandleWorldAction(ai);
        director.ReleasePlayerLocks();
        check("wave4_release_player_locks_emits_both_false", !director.IsHudHidden &&
            !director.IsPlayerMovementDisabled && !hud[^1] && !movement[^1], null);

        var restored = new SceneChoreographyDirector();
        List<long> replay = [];
        restored.AiSpawnRequested += spawn => replay.Add(spawn.SpawnId);
        restored.ReactiveActorSpawnRequested += spawn => replay.Add(spawn.SpawnId);
        bool? restoredMovement = null, restoredHud = null;
        restored.PlayerMovementLockChanged += value => restoredMovement = value;
        restored.HudDisplayStateChanged += value => restoredHud = value;
        restored.HandleWorldAction(ai);
        replay.Clear();
        restored.RestoreSnapshot(JsonSerializer.Deserialize<ChoreographySnapshot>(JsonSerializer.Serialize(snapshot))!);
        check("wave4_snapshot_replaces_history_and_replays_original_spawn_ids_and_locks", restoredMovement is true &&
            restoredHud is true && restored.IsPlayerMovementDisabled && restored.IsHudHidden &&
            replay.SequenceEqual([1L, 2L, 3L]) && snapshot.SpawnedAi.Count == 2 && director.SpawnedAiHistory.Count == 3 &&
            restored.SpawnedAiHistory.SequenceEqual(snapshot.SpawnedAi) &&
            restored.SpawnedReactiveHistory.SequenceEqual(snapshot.SpawnedReactiveActors), null);
        restored.HandleWorldAction(ai);
        check("wave4_spawn_ids_advance_after_snapshot_restore", replay.SequenceEqual([1L, 2L, 3L, 4L]), null);
    }

    private static readonly string[] ActionClasses =
    [
        "ActionSpawnAI", "ActionSpawnReactiveActor", "ActionSpawnPickup", "ActionPostMovementGoal",
        "ActionDisablePlayerMovement", "ActionTeleportPawnToLocation", "ActionSetHUDDisplayState",
        "ActionChangePawnPhysics", "ActionForcePlayerMove"
    ];

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string mapDirectory = Path.Combine(root, "Content", "Maps");

        var maps = BsmLevelLoader.DiscoverCampaignMaps(root);
        check("wave4_real_campaign_maps", maps.Count == 15, string.Join(", ", maps));
        foreach (string map in maps)
        {
            var package = new UnrealPackage(Path.Combine(mapDirectory, map));
            var graph = ScriptGraphReader.Extract(package);
            var director = new SceneChoreographyDirector();
            int events = 0;
            director.AiSpawnRequested += _ => events++;
            director.ReactiveActorSpawnRequested += _ => events++;
            director.PickupSpawnRequested += _ => events++;
            director.MovementGoalPosted += _ => events++;
            director.PlayerMovementLockChanged += _ => events++;
            director.PawnTeleportRequested += _ => events++;
            director.HudDisplayStateChanged += _ => events++;
            director.PawnPhysicsChanged += _ => events++;
            director.ForcedPlayerMoveRequested += _ => events++;
            List<ExtractedActionNode> skipped = [];
            var counts = ActionClasses.Select(action =>
            {
                var nodes = graph.Nodes.Where(node => node.ClassName == action).ToArray();
                int start = events;
                foreach (var node in nodes)
                    if (!director.HandleWorldAction(new WorldActionRequest(0, 0, node.ExportRef, action, node.Properties, [])))
                        skipped.Add(node);
                return (Action: action, Emitted: events - start, Total: nodes.Length);
            }).ToArray();

            // A spawn without an actor class cannot emit an event. Check the actual definitions in this map.
            var incompleteSpawns = graph.Nodes.Where(node => node.ClassName == "ActionSpawnReactiveActor" &&
                !node.Properties.ContainsKey("ReactiveActorClass") && !node.Properties.ContainsKey("ReactiveActorClass_Name"));
            bool expectedSkips = skipped.Select(node => node.ExportRef).ToHashSet()
                .SetEquals(incompleteSpawns.Select(node => node.ExportRef));
            int[]? expectedCounts = map switch
            {
                "0-Lighthouse.bsm" => [1, 2, 0, 1, 2, 1, 2, 2, 1],
                "1-Welcome.bsm" => [57, 14, 1, 28, 2, 1, 7, 19, 1],
                "1-Medical.bsm" => [60, 4, 0, 19, 0, 16, 2, 6, 1],
                "4-Recreation.bsm" => [69, 3, 0, 105, 0, 5, 2, 0, 0],
                _ => null
            };
            string detail = string.Join(" ", counts.Select(row => $"{row.Action[6..]}={row.Emitted}/{row.Total}")) +
                (skipped.Count == 0 ? "" : $", skipped={string.Join(", ", skipped.Select(node => node.ExportRef))}");
            Console.WriteLine($"  WAVE4_REAL {map} {detail}");
            check($"wave4_real_actions_{map}", expectedSkips && counts.All(row =>
                row.Emitted == row.Total - skipped.Count(node => node.ClassName == row.Action)) &&
                (expectedCounts is null || counts.Select(row => row.Total).SequenceEqual(expectedCounts)), detail);

            if (expectedCounts is not null) CheckTimeline(map, package, graph, check);
        }
    }

    private static void CheckTimeline(string map, UnrealPackage package, ScriptGraphData graph, Action<string, bool, string?> check)
    {
        var host = new TimelineHost();
        string level = Path.GetFileNameWithoutExtension(map);
        var runtime = LevelScriptRuntime.FromPackage(package, host, level);
        runtime.PublishMessage("MessageLevelStarted", level);
        runtime.Advance(12);
        bool verified = map switch
        {
            "0-Lighthouse.bsm" => Lighthouse(),
            "1-Welcome.bsm" => Welcome(),
            "1-Medical.bsm" => Medical(),
            "4-Recreation.bsm" => Recreation(),
            _ => throw new ArgumentException("Unexpected choreography test map.", nameof(map))
        };
        string detail = string.Join(" ", host.Steps.Select(step =>
            FormattableString.Invariant($"{step.Request.ActionRef}@{step.Request.TimeSeconds:F2}")));
        Console.WriteLine($"  WAVE4_TIMELINE {map} {detail}");
        check($"wave4_real_timeline_{map}", verified, detail);

        bool Lighthouse()
        {
            Publish("MessageTriggerVolumeEnter", "protectorspawntv");
            runtime.Advance(1);
            Publish("MessageRAReacted", "bathyswitch");
            runtime.Advance(9);
            Publish("MessageTriggerVolumeEnter", "LevelEndTV");
            runtime.Advance(10);
            return At(4939, 0) is { HudHidden: true } &&
                At(4701, 12) is not null && At(4783, 12) is not null &&
                At(5004, 13) is { MovementDisabled: true } &&
                At(5153, 13)?.Request.Args.GetValueOrDefault("MarkerBoneName") is "PlayerSocket" &&
                At(5158, 22) is { MovementDisabled: false };
        }

        bool Welcome()
        {
            // Start the radio and escape scripts directly. Their native world events are supplied by the game host.
            bool started = Start("Bathysphere_CrawlerEscape") & Start("PickUpRadioScript");
            runtime.Advance(25);
            return started && At(33857, 0) is { MovementDisabled: true } &&
                At(31666, 0) is { HudHidden: true, Request.ScriptRef: 5043 } &&
                At(33991, 0)?.Request.Args.GetValueOrDefault("Target") is "WelcomeBabyJaneCrawler0" &&
                At(33993, 0)?.Request.Args.GetValueOrDefault("Target") is "WelcomeToastyCharlie0" &&
                At(34082, 8.1)?.Request.Args.GetValueOrDefault("ActorLabel") is "sheetingwater" &&
                At(33261, 12)?.Request.Args.GetValueOrDefault("DestinationLabel") is "JonnyKillerEscapePointOne" &&
                At(34090, 12) is { MovementDisabled: false } unlocked &&
                unlocked.Request.Args.GetValueOrDefault("DisableMovement") is null or false &&
                At(34059, 12) is { HudHidden: false };
        }

        bool Medical()
        {
            Publish("MessageTriggerVolumeEnter", "SteinmanLightsTV");
            runtime.Advance(2);
            Publish("MessageTriggerVolumeEnter", "Gatherer_TennenbaumIntroTV");
            runtime.Advance(14);
            bool started = Start("Gatherer_PlayerEndHandSequence");
            runtime.Advance(60);
            return started && At(35535, 12)?.Request.Args.GetValueOrDefault("SpawnedAILabel") is "Steinman" &&
                At(17770, 12)?.Request.Args.GetValueOrDefault("DisablePhysics") is true &&
                At(17767, 14) is { HudHidden: true } &&
                At(17603, 19)?.Request.Args.GetValueOrDefault("MarkerLabel") is "TeleportMarker1" &&
                At(17621, 78.75)?.Request.Args.ContainsKey("DisablePhysics") is false &&
                At(17640, 83.75) is { HudHidden: false };
        }

        bool Recreation()
        {
            Publish("MessageTriggerVolumeEnter", "TunnelAssassinSpawnTV");
            runtime.Advance(120);
            return At(43511, 12) is { HudHidden: true } &&
                At(35034, 12)?.Request.Args.GetValueOrDefault("DestinationLabel") is "LockdownGoalpointA1" &&
                At(35863, 17.1)?.Request.Args.GetValueOrDefault("MarkerLabel") is "FrozenPlayerTeleportPoint1" &&
                At(41007, 38.15)?.Request.Args.GetValueOrDefault("MarkerLabel") is "FrozenPlayerTeleportPoint2" &&
                At(34128, 39.05)?.Request.Args.GetValueOrDefault("SpawnedAILabel") is "TunnelFrozenAISix" &&
                At(43506, 49.15) is { HudHidden: false };
        }

        bool Start(string label) => runtime.StartScript(graph.Scripts.Single(script => script.Label == label).ExportRef);

        void Publish(string message, string label) => runtime.PublishMessage(message, label,
            fields: new Dictionary<string, object?> { ["Instigator"] = "Player" });

        TimelineStep? At(int actionRef, double seconds) => host.Steps.FirstOrDefault(step =>
            step.Request.ActionRef == actionRef && Math.Abs(step.Request.TimeSeconds - seconds) < 1e-4);
    }

    private sealed record TimelineStep(WorldActionRequest Request, bool MovementDisabled, bool HudHidden);

    private sealed class TimelineHost : IScriptWorldHost
    {
        private readonly SceneChoreographyDirector _director = new();
        public List<TimelineStep> Steps { get; } = [];

        public IReadOnlyList<int> ResolveActorsByLabel(string label) => [];

        public void OnWorldAction(WorldActionRequest request)
        {
            if (_director.HandleWorldAction(request))
                Steps.Add(new TimelineStep(request, _director.IsPlayerMovementDisabled, _director.IsHudHidden));
        }

        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }
    }

    private static WorldActionRequest Request(string action, params (string Key, object? Value)[] args) =>
        new(0, 1, 1, action, args.ToDictionary(arg => arg.Key, arg => arg.Value, StringComparer.OrdinalIgnoreCase), []);

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;
}
