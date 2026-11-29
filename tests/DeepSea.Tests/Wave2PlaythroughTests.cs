using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave2PlaythroughTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckMoverController(check);
        CheckTimedMover(check);
        CheckScriptDispatchAndLoops(check);
        CheckFlowAudit(check);
    }

    private static void CheckMoverController(Action<string, bool, string?> check)
    {
        var mover = new LevelMover(10, "FixtureMover", "ScriptableMover", "LiftFixture", "FixtureTag", -3,
            new Vector3(4, 5, 6), new UnrealRotator(0, 1024, 0),
            [new Vector3(0, -8, 0), new Vector3(2, -8, 0)],
            [default, new UnrealRotator(0, 4096, 0)], 4, "TriggerToggle", ["Ride"]);
        var second = mover with { ActorExportRef = 11, ActorName = "FixtureMover2", Label = "LiftFixture2" };
        var core = new MoverControllerCore([mover, second]);
        var arrivals = new List<(int, string, int)>();
        core.MoverReachedKey += (actorRef, label, key) => arrivals.Add((actorRef, label, key));

        int matched = core.TriggerByLabel("rIdE");
        float distance = 0;
        var first = core.Advance(1).FirstOrDefault(state => state.ActorExportRef == 10);
        check("wave2_movers_match_all_trigger_labels_and_use_smoothstep",
            matched == 2 && first is { CurrentKeyIndex: 0, TargetKeyIndex: 1, Progress: 0.25f } &&
            first.Position == mover.BasePositionMeters + new Vector3(0, -1.25f, 0) &&
            first.FrameDeltaMeters == new Vector3(0, -1.25f, 0) && arrivals.Count == 0, null);
        distance += first?.FrameDeltaMeters.Y ?? 0;

        string saved = JsonSerializer.Serialize(core.CaptureSnapshot());
        var restored = new MoverControllerCore([mover, second]);
        var restoredArrivals = new List<(int, string, int)>();
        restored.MoverReachedKey += (actorRef, label, key) => restoredArrivals.Add((actorRef, label, key));
        restored.RestoreSnapshot(JsonSerializer.Deserialize<MoverControllerSnapshot>(saved)!);
        var continued = core.Advance(2.5f).FirstOrDefault(state => state.ActorExportRef == 10);
        var resumed = restored.Advance(2.5f).FirstOrDefault(state => state.ActorExportRef == 10);
        check("wave2_movers_json_snapshot_restores_mid_motion",
            continued is not null && continued == resumed && arrivals.Count == 0 && restoredArrivals.Count == 0, null);
        distance += continued?.FrameDeltaMeters.Y ?? 0;

        var end = core.Advance(0.5f).FirstOrDefault(state => state.ActorExportRef == 10);
        restored.Advance(0.5f);
        distance += end?.FrameDeltaMeters.Y ?? 0;
        core.Advance(2);
        check("wave2_movers_frame_deltas_sum_and_arrival_fires_at_target_once",
            end is { CurrentKeyIndex: 1, TargetKeyIndex: 1, Progress: 1, IsMoving: false } &&
            end.Position == mover.BasePositionMeters + mover.KeyOffsetsMeters[0] &&
            distance == mover.KeyOffsetsMeters[0].Y && arrivals.SequenceEqual(restoredArrivals) &&
            arrivals.Count == 2 && arrivals.Contains((10, "LiftFixture", 1)) &&
            arrivals.Contains((11, "LiftFixture2", 1)), null);

        int byActorName = core.TriggerByLabel("FixtureMover");
        var returned = core.Advance(4).FirstOrDefault(state => state.ActorExportRef == 10);
        check("wave2_mover_trigger_toggle_returns_to_base",
            byActorName == 1 && returned is { CurrentKeyIndex: 0, TargetKeyIndex: 0, IsMoving: false } &&
            returned.Position == mover.BasePositionMeters && returned.Rotation == mover.BaseRotation &&
            arrivals.LastOrDefault() == (10, "LiftFixture", 0), null);

        bool moved = core.MoveToKey(10, 2, overrideMoveTime: 0.5f);
        var halfway = core.Advance(0.25f).FirstOrDefault(state => state.ActorExportRef == 10);
        var secondKey = core.Advance(0.25f).FirstOrDefault(state => state.ActorExportRef == 10);
        check("wave2_mover_explicit_key_honors_time_override_and_rotation",
            moved && halfway is { Progress: 0.5f, IsMoving: true } &&
            halfway.Position == mover.BasePositionMeters + mover.KeyOffsetsMeters[1] * 0.5f &&
            secondKey is { CurrentKeyIndex: 2, IsMoving: false } &&
            secondKey.Position == mover.BasePositionMeters + mover.KeyOffsetsMeters[1] &&
            secondKey.Rotation.Yaw == mover.BaseRotation.Yaw + mover.KeyRotations[1].Yaw &&
            arrivals.LastOrDefault() == (10, "LiftFixture", 2), null);

        var reversal = new MoverControllerCore([mover, second]);
        int byTag = reversal.TriggerByLabel("fixturetag");
        var outbound = reversal.Advance(1).FirstOrDefault(state => state.ActorExportRef == 10);
        int byLabel = reversal.TriggerByLabel("LiftFixture");
        var returning = reversal.Advance(0).FirstOrDefault(state => state.ActorExportRef == 10);
        var back = reversal.Advance(4).FirstOrDefault(state => state.ActorExportRef == 10);
        check("wave2_mover_mid_motion_reversal_and_trigger_aliases",
            byTag == 2 && byLabel == 1 && outbound is not null &&
            (returning is null || returning.Position == outbound.Position) &&
            back is { CurrentKeyIndex: 0 } && back.Position == mover.BasePositionMeters, null);
    }

    private static void CheckTimedMover(Action<string, bool, string?> check)
    {
        var mover = new LevelMover(12, "TimedFixture", "ScriptableMover", "Timed", null, 0,
            Vector3.Zero, default, [new Vector3(0, 8, 0)], [default], 2, "TriggerOpenTimed", ["Open"])
            { StayOpenTimeSeconds = 1.25f };
        var controller = new MoverControllerCore([mover]);
        var arrivals = new List<int>();
        controller.MoverReachedKey += (_, _, key) => arrivals.Add(key);
        int opened = controller.TriggerByLabel("Open");
        controller.Advance(2.75f);
        string save = JsonSerializer.Serialize(controller.CaptureSnapshot());

        var restored = new MoverControllerCore([mover]);
        var restoredArrivals = new List<int>();
        restored.MoverReachedKey += (_, _, key) => restoredArrivals.Add(key);
        restored.RestoreSnapshot(JsonSerializer.Deserialize<MoverControllerSnapshot>(save)!);
        bool restoredAtOpenKey = restored.TryGetState(12, out var holding) &&
            holding is { CurrentKeyIndex: 1, IsMoving: false } && holding.Position == new Vector3(0, 8, 0);
        bool snapshotDidNotReplay = restoredArrivals.Count == 0;
        var returning = controller.Advance(1).FirstOrDefault();
        var continued = restored.Advance(1).FirstOrDefault();
        var closed = restored.Advance(1.5f).FirstOrDefault();
        check("wave2_timed_mover_restores_open_hold_and_uses_remaining_frame_time",
            opened == 1 && restoredAtOpenKey && snapshotDidNotReplay && arrivals.SequenceEqual([1]) &&
            returning is { CurrentKeyIndex: 1, TargetKeyIndex: 0, Progress: 0.25f, IsMoving: true } &&
            returning.Position == new Vector3(0, 6.75f, 0) && returning == continued &&
            closed is { CurrentKeyIndex: 0, IsMoving: false } && closed.Position == Vector3.Zero &&
            restoredArrivals.SequenceEqual([0]), null);

        var immediate = new MoverControllerCore([mover with { StayOpenTimeSeconds = 0 }]);
        arrivals.Clear();
        immediate.MoverReachedKey += (_, _, key) => arrivals.Add(key);
        immediate.TriggerByLabel("Open");
        var roundTrip = immediate.Advance(4).FirstOrDefault();
        check("wave2_timed_mover_zero_hold_completes_both_legs_in_one_frame",
            roundTrip is { CurrentKeyIndex: 0, IsMoving: false } &&
            roundTrip.Position == Vector3.Zero && roundTrip.FrameDeltaMeters == Vector3.Zero &&
            arrivals.SequenceEqual([1, 0]), null);
    }

    private static void CheckScriptDispatchAndLoops(Action<string, bool, string?> check)
    {
        var host = new PlaythroughHost(Array.Empty<string>().ToLookup(label => label, _ => 0))
        {
            QueryValue = (action, args) => action == "ActionGetProperty" &&
                Equals(args.GetValueOrDefault("Object"), "FixtureLocker") &&
                Equals(args.GetValueOrDefault("Property"), "Capacity") ? 6 : null
        };
        var runtime = new LevelScriptRuntime(
            [
                new(1, "Driver", true, null, null, null, [101, 102, 103, 111]),
                new(2, "BaseReceiver", true, "Message", "FixtureEvent", null, [109]),
                new(3, "TriggerReceiver", true, "MessageTrigger", "FixtureEvent", null, [110])
            ],
            [
                Node(101, "ActionTriggerEvent", Args(("Event", "FixtureEvent"))),
                Node(102, "ActionLoop", arrays: new Dictionary<string, IReadOnlyList<int>>
                    { ["loopActions"] = [104, 105, 106] }),
                Node(103, "ActionFor", Args(("beginValue", 1), ("endValue", 2)),
                    new Dictionary<string, IReadOnlyList<int>> { ["forActions"] = [107, 108] }),
                Node(104, "ActionVariableIncrement", Args(("Target", "loopRuns"))),
                Node(105, "ActionExitLoop"),
                Node(106, "ActionVariableIncrement", Args(("Target", "afterExit"))),
                Node(107, "ActionVariableIncrement", Args(("Target", "forRuns"))),
                Node(108, "ActionVariableAssign", Args(("lhs", "observedCounter"))) with
                    { Bindings = [new("rhs", Variable: "forCounter")] },
                Node(109, "ActionVariableIncrement", Args(("Target", "baseMessages"))),
                Node(110, "ActionVariableIncrement", Args(("Target", "triggerMessages"))),
                Node(111, "ActionVariableAssign", Args(("lhs", "lockerCapacity"))) with
                    { Bindings = [new("rhs", ActionRef: 112)] },
                Node(112, "ActionGetProperty", Args(("Object", "FixtureLocker"), ("Property", "Capacity")))
            ], host);

        runtime.StartScript(1);
        runtime.Advance(0);
        check("wave2_script_trigger_dispatch_reaches_base_and_native_message_listeners",
            Equals(runtime.Globals.GetValueOrDefault("baseMessages"), 1) &&
            Equals(runtime.Globals.GetValueOrDefault("triggerMessages"), 1), null);
        check("wave2_script_loop_exits_and_for_uses_inclusive_native_counter",
            Equals(runtime.Globals.GetValueOrDefault("loopRuns"), 1) &&
            !runtime.Globals.ContainsKey("afterExit") &&
            Equals(runtime.Globals.GetValueOrDefault("forRuns"), 2) &&
            Equals(runtime.Globals.GetValueOrDefault("observedCounter"), 2), null);
        check("wave2_script_binds_native_world_query_value",
            Equals(runtime.Globals.GetValueOrDefault("lockerCapacity"), 6), null);

        static ScriptActionNode Node(int reference, string name, IReadOnlyDictionary<string, object?>? properties = null,
            IReadOnlyDictionary<string, IReadOnlyList<int>>? arrays = null) =>
            new(reference, name, properties ?? Args(), arrays ?? new Dictionary<string, IReadOnlyList<int>>());
        static IReadOnlyDictionary<string, object?> Args(params (string Name, object Value)[] values) =>
            values.ToDictionary(value => value.Name, value => (object?)value.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static void CheckFlowAudit(Action<string, bool, string?> check)
    {
        ScriptGraphData graph = new(
            [
                new(1, "Script1", "Entry", true, "MessageTriggerVolumeEnter", "EntryVolume", null, [101]),
                new(2, "Script2", "Relay", true, null, null, null, [103, 104])
            ],
            [
                new(101, "ActionIf", new Dictionary<string, object?>(),
                    new Dictionary<string, IReadOnlyList<int>> { ["trueActions"] = [102], ["elseActions"] = [105] }),
                new(102, "ActionNonBlockingExecuteScript",
                    new Dictionary<string, object?> { ["targetScript"] = "Relay" },
                    new Dictionary<string, IReadOnlyList<int>>()),
                new(103, "ActionMoveMover", new Dictionary<string, object?>(),
                    new Dictionary<string, IReadOnlyList<int>>()),
                new(104, "ActionFixtureMissing", new Dictionary<string, object?>(),
                    new Dictionary<string, IReadOnlyList<int>>()),
                new(105, "ActionOpenDoor", new Dictionary<string, object?>(),
                    new Dictionary<string, IReadOnlyList<int>>())
            ]);

        var audit = new CampaignFlowAudit(graph);
        var trace = audit.Trace("entryvolume", "MessageTriggerVolumeEnter");
        check("wave2_audit_follows_branches_and_script_references",
            audit.ListenerCounts["MessageTriggerVolumeEnter"] == 1 && audit.ListenerCounts["MessageRAReacted"] == 0 &&
            trace.EntryScripts.Select(script => script.ExportRef).SequenceEqual([1]) &&
            trace.ReachableScripts.Select(script => script.ExportRef).ToHashSet().SetEquals([1, 2]) &&
            trace.ReachableActions.Select(action => action.ExportRef).ToHashSet().SetEquals([101, 102, 103, 104, 105]) &&
            trace.UnimplementedActions.Select(action => action.ExportRef).SequenceEqual([104]), null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string mapDir = Path.Combine(root, "Content", "Maps");

        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        (string Map, int MoverCount)[] maps =
            [("0-Lighthouse", 1), ("1-Welcome", 16), ("1-Medical", 9), ("4-Recreation", 19)];
        foreach (var (map, expectedCount) in maps)
        {
            string path = Path.Combine(mapDir, map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave2_real_movers_{map}", false, "Map missing");
                continue;
            }

            var package = new UnrealPackage(path);
            var movers = ScriptableMoverReader.Read(package, defaults);
            int distinctActors = movers.Select(mover => mover.ActorExportRef).Distinct().Count();
            int timed = movers.Count(mover => mover.InitialState is "TriggerOpenTimed" or "BumpOpenTimed");
            Console.WriteLine($"  WAVE2_REAL {map}: movers={movers.Count}, timed={timed}");
            check($"wave2_real_movers_{map}",
                movers.Count == expectedCount && movers.Count == distinctActors && movers.All(mover =>
                    mover.KeyOffsetsMeters.Count == mover.KeyRotations.Count),
                $"expected {expectedCount}, read {movers.Count} movers");

            if (map == "1-Welcome")
                CheckWelcome(package, defaults, movers, check);
            if (map == "1-Medical")
            {
                var meatLocker = movers.FirstOrDefault(mover => mover.Label == "MeatLockerDoor");
                check("wave2_real_medical_reads_rotation_only_targets_and_inherited_duration",
                    meatLocker is { MoveTimeSeconds: 1 } && meatLocker.KeyOffsetsMeters.Count == 2 &&
                    meatLocker.KeyOffsetsMeters.All(offset => offset == Vector3.Zero) &&
                    meatLocker.KeyRotations.Select(rotation => rotation.Yaw).SequenceEqual([-16384, -16384]), null);

                var actions = LevelScriptRuntime.ReadGraph(package).Nodes
                    .Where(node => node.ClassName.StartsWith("Action", StringComparison.OrdinalIgnoreCase)).ToArray();
                var unsupported = actions.Where(node => !LevelScriptRuntime.SupportsAction(node.ClassName)).ToArray();
                int unsupportedClasses = unsupported.Select(node => node.ClassName).Distinct().Count();
                Console.WriteLine($"  WAVE2_REAL Medical graph: {actions.Length - unsupported.Length}/{actions.Length} " +
                    $"supported action nodes, {unsupportedClasses} unsupported action classes");
            }
        }
    }

    private static void CheckWelcome(UnrealPackage package, ClassDefaultsReader defaults,
        IReadOnlyList<LevelMover> movers, Action<string, bool, string?> check)
    {
        var lift = movers.FirstOrDefault(mover => mover.Label == "Lift");
        var doors = movers.Where(mover => mover.Label == "ElevatorUpDoor").ToArray();
        var bathysphere = movers.FirstOrDefault(mover => mover.Label == "BathysphereMover");
        check("wave2_real_welcome_lift_uses_base_position_and_native_target_key",
            lift is { MoveTimeSeconds: 25, InitialState: "TriggerToggle" } &&
            Near(lift.BasePositionMeters, new Vector3(-74.0047f, 24.985f, 13.4759f)) &&
            lift.KeyOffsetsMeters.Count > 0 && Near(lift.KeyOffsetsMeters[0], new Vector3(0, -22.88f, 0)) &&
            lift.TriggeredByLabels.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(["MoveMe", "ElevatorActivated"]) &&
            package.GetFullName(lift.StaticMeshRef).Equals("Gen_Elevator.elevator", StringComparison.OrdinalIgnoreCase),
            null);
        check("wave2_real_welcome_elevator_doors_have_opposed_offsets",
            doors.Length == 2 && doors.All(door => door.MoveTimeSeconds == 0.5f && door.KeyOffsetsMeters.Count > 0 &&
                door.TriggeredByLabels.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(["ElevatorDoorOpen", "ElevatorDoorClose"])) &&
            doors.Any(door => Near(door.KeyOffsetsMeters[0], new Vector3(0, 1.92f, 0))) &&
            doors.Any(door => Near(door.KeyOffsetsMeters[0], new Vector3(0, -1.92f, 0))), null);
        check("wave2_real_welcome_bathysphere_rises",
            bathysphere is { MoveTimeSeconds: 15 } && bathysphere.KeyOffsetsMeters.Count > 0 &&
            Near(bathysphere.KeyOffsetsMeters[0], new Vector3(0, 6.16f, 0)) &&
            bathysphere.TriggeredByLabels.Contains("Bathysphererisescript", StringComparer.OrdinalIgnoreCase), null);

        var graph = LevelScriptRuntime.ReadGraph(package);
        CheckWelcomeAudit(graph, check);

        var placements = BsmLevelLoader.ReadPlacementMetadata(package, defaults);
        var actorRefs = placements.SelectMany(actor => new[]
            {
                (Label: actor.Label ?? actor.Actor.Name, actor.Actor.Index),
                (Label: actor.Actor.Name, actor.Actor.Index)
            })
            .ToLookup(entry => entry.Label, entry => entry.Index, StringComparer.OrdinalIgnoreCase);
        var host = new PlaythroughHost(actorRefs);
        var runtime = LevelScriptRuntime.FromPackage(package, host);

        runtime.PublishMessage("MessageReactiveActorAcquiredState", "LoungeDoorControl",
            actorRefs["LoungeDoorControl"].FirstOrDefault());
        runtime.Advance(1);
        check("wave2_real_welcome_lounge_switch_unlocks_and_opens_tunnel",
            new[] { "ActionUnlockDoor", "ActionOpenDoor" }.All(action =>
                host.HasRequest(action, "DoorLabel", "TunnelEntranceDoor", actorRefs["TunnelEntranceDoor"])),
            Describe(host.Requests));

        CheckElevator(runtime, host, movers, lift, doors, check);

        host.Requests.Clear();
        runtime.PublishMessage("Message", "ToMedicalSwitch");
        runtime.Advance(1);
        check("wave2_real_welcome_transit_switch_requests_medical",
            host.Requests.Any(request => request.ActionClass == "ActionChangeLevel" &&
                HasArgument(request, "MapName", "1-Medical") && HasArgument(request, "LevelName", "1-Medical") &&
                HasArgument(request, "StartLocationLabel", "MedicalStart")), Describe(host.Requests));

        var inventoryHost = new PlaythroughHost(actorRefs);
        CheckInventory(LevelScriptRuntime.FromPackage(package, inventoryHost), inventoryHost, package, graph, check);
    }

    private static void CheckInventory(LevelScriptRuntime runtime, PlaythroughHost host,
        UnrealPackage package, ScriptGraphData graph, Action<string, bool, string?> check)
    {
        const string wrenchClass = "ShockDesignerClasses.WrenchPickupItem";
        var script = graph.Scripts.FirstOrDefault(candidate => candidate.Label == "GotWrenchNew");
        var filter = graph.Nodes.FirstOrDefault(node => node.ExportRef == script?.MessageFilterRef);
        if (filter?.Properties.GetValueOrDefault("ActualClass") is not int actualClass ||
            package.GetFullName(actualClass) != wrenchClass)
        {
            check("wave2_real_welcome_inventory_filter", false, $"Missing native ActualClass for {wrenchClass}");
            return;
        }

        host.Requests.Clear();
        SendInventory("ShockGame.FixtureOther", 1);
        SendInventory(actualClass, 2);
        check("wave2_real_welcome_inventory_rejects_wrong_class_or_amount",
            !runtime.Globals.ContainsKey("global_GotWrench") &&
            !host.Requests.Any(request => HasArgument(request, "Object", "SpawnBotsTV")), Describe(host.Requests));

        SendInventory(actualClass, 1);
        check("wave2_real_welcome_inventory_wrench_enables_scripted_spawn_trigger",
            Equals(runtime.Globals.GetValueOrDefault("global_GotWrench"), 1) &&
            host.Requests.Any(request => request.ActionClass == "ActionSetProperty" &&
                HasArgument(request, "Object", "SpawnBotsTV") && HasArgument(request, "Property", "Disabled") &&
                string.Equals(request.Args.GetValueOrDefault("NewValue")?.ToString(), "false",
                    StringComparison.OrdinalIgnoreCase)), Describe(host.Requests));

        void SendInventory(object itemClass, int amount) =>
            runtime.PublishMessage("MessageReceivedInventory", "Player",
                fields: new Dictionary<string, object?> { ["ActualClass"] = itemClass, ["Amount"] = amount });
    }

    private static void CheckWelcomeAudit(ScriptGraphData graph, Action<string, bool, string?> check)
    {
        var audit = new CampaignFlowAudit(graph);
        (string Trigger, string Message)[] stages =
        [
            ("1-Welcome", "MessageLevelStarted"), ("wel_radiopickup", "MessagePlayerUsedObject"),
            ("DoorBucklelooktrigger", "Message"), ("TunnelExitTV", "MessageTriggerVolumeEnter"),
            ("Player", "MessageReceivedInventory"), ("LoungeDoorControl", "MessageReactiveActorAcquiredState"),
            ("ElevatorExplosionTV", "MessageTriggerVolumeEnter"), ("WrenchBlockageClearedTV", "MessageTriggerVolumeEnter"),
            ("Lift", "MessageMoverOpened"), ("Lift", "MessageMoverClosing"),
            ("QuarantineActiveTV", "MessageTriggerVolumeEnter"), ("RyanIntroTV", "MessageTriggerVolumeEnter"),
            ("ToMedicalSwitch", "Message")
        ];
        var traces = stages.Select(stage => audit.Trace(stage.Trigger, stage.Message)).ToArray();
        string listeners = string.Join(", ", audit.ListenerCounts.Select(pair => $"{pair.Key}={pair.Value}"));
        int scripts = traces.SelectMany(trace => trace.ReachableScripts).DistinctBy(script => script.ExportRef).Count();
        var actions = traces.SelectMany(trace => trace.ReachableActions).DistinctBy(action => action.ExportRef).ToArray();
        var unsupported = traces.SelectMany(trace => trace.UnimplementedActions)
            .DistinctBy(action => action.ExportRef).ToArray();
        string unsupportedClasses = string.Join(", ", unsupported.Select(action => action.ClassName).Distinct().Order());
        Console.WriteLine($"  WAVE2_REAL Welcome listeners: {listeners}");
        Console.WriteLine($"  WAVE2_REAL Welcome main path: {traces.Count(trace => trace.EntryScripts.Count > 0)}/{stages.Length} entries, " +
            $"{scripts} scripts, {actions.Length - unsupported.Length}/{actions.Length} supported action nodes, " +
            $"{actions.Select(action => action.ClassName).Distinct().Count()} action classes, " +
            $"unsupported classes: {(unsupported.Length == 0 ? "none" : unsupportedClasses)}");
        var stageCounts = stages.Zip(traces, (stage, trace) =>
            $"{stage.Trigger}/{stage.Message}={trace.ReachableActions.Count - trace.UnimplementedActions.Count}/{trace.ReachableActions.Count}");
        Console.WriteLine($"  WAVE2_REAL Welcome stage coverage: {string.Join(", ", stageCounts)}");

        var lounge = audit.Trace("LoungeDoorControl", "MessageReactiveActorAcquiredState");
        var elevator = audit.Trace("WrenchBlockageClearedTV", "MessageTriggerVolumeEnter");
        check("wave2_real_welcome_audit_finds_main_flow_actions",
            lounge.ReachableActions.Any(action => action.ClassName == "ActionOpenDoor" &&
                Equals(action.Properties.GetValueOrDefault("DoorLabel"), "TunnelEntranceDoor")) &&
            elevator.ReachableActions.Any(action => action.ClassName == "ActionSetProperty" &&
                Equals(action.Properties.GetValueOrDefault("Object"), "Lift")) &&
            elevator.ReachableActions.Any(action => action.ClassName == "ActionSendTriggerMessage"),
            unsupportedClasses);
    }

    private static void CheckElevator(LevelScriptRuntime runtime, PlaythroughHost host,
        IReadOnlyList<LevelMover> movers, LevelMover? lift, IReadOnlyList<LevelMover> doors,
        Action<string, bool, string?> check)
    {
        if (lift is null || doors.Count != 2)
        {
            check("wave2_real_welcome_elevator_runtime", false, "Lift or elevator doors missing");
            return;
        }

        host.Requests.Clear();
        var controller = new MoverControllerCore(movers);
        host.Movers = controller;
        controller.MoverReachedKey += (actorRef, label, key) =>
        {
            if (actorRef == lift.ActorExportRef && key == 1)
                runtime.PublishMessage("MessageMoverOpened", label, actorRef);
        };

        runtime.PublishMessage("MessageLevelStarted", "1-Welcome");
        runtime.Advance(0);
        check("wave2_real_welcome_startup_triggers_elevator_and_bathysphere",
            host.Requests.Any(request => request.ActionClass == "ActionSendTriggerMessage" &&
                HasArgument(request, "TriggerLabel", "ElevatorActivated")) &&
            host.Requests.Any(request => request.ActionClass == "ActionSendTriggerMessage" &&
                HasArgument(request, "TriggerLabel", "Bathysphererisescript")) &&
            controller.TryGetState(lift.ActorExportRef, out var start) &&
            start is { TargetKeyIndex: 1, IsMoving: true },
            Describe(host.Requests));

        controller.Advance(lift.MoveTimeSeconds);
        check("wave2_real_welcome_elevator_arrival_triggers_both_up_doors",
            host.Requests.Any(request => request.ActionClass == "ActionPlayEffect" &&
                HasArgument(request, "ActorLabel", "ElevatorUpDoor") &&
                request.TargetActorRefs.ToHashSet().SetEquals(doors.Select(door => door.ActorExportRef))) &&
            host.Requests.Any(request => request.ActionClass == "ActionSendTriggerMessage" &&
                HasArgument(request, "TriggerLabel", "ElevatorDoorOpen")) &&
            doors.All(door => controller.TryGetState(door.ActorExportRef, out var state) && state.TargetKeyIndex == 1),
            Describe(host.Requests));

        host.Requests.Clear();
        runtime.PublishMessage("MessageTriggerVolumeEnter", "WrenchBlockageClearedTV",
            fields: new Dictionary<string, object?> { ["Instigator"] = "Player" });
        runtime.Advance(0);
        controller.Advance(38);
        bool stillMoving = controller.TryGetState(lift.ActorExportRef, out var beforeEnd) &&
            beforeEnd is { CurrentKeyIndex: 1, TargetKeyIndex: 0, IsMoving: true };
        controller.Advance(1);
        check("wave2_real_welcome_wrench_trigger_returns_lift_at_scripted_speed",
            host.HasRequest("ActionSetProperty", "Object", "Lift", [lift.ActorExportRef]) &&
            host.Requests.Any(request => request.ActionClass == "ActionSendTriggerMessage" &&
                HasArgument(request, "TriggerLabel", "MoveMe")) &&
            stillMoving && controller.TryGetState(lift.ActorExportRef, out var end) &&
            end is { CurrentKeyIndex: 0, IsMoving: false } && end.Position == lift.BasePositionMeters,
            Describe(host.Requests));
    }

    private static bool Near(Vector3 actual, Vector3 expected) => Vector3.Distance(actual, expected) < 1e-4f;

    private static bool HasArgument(WorldActionRequest request, string key, string value) =>
        request.Args.GetValueOrDefault(key) is string actual && actual.Equals(value, StringComparison.OrdinalIgnoreCase);

    private static string Describe(IEnumerable<WorldActionRequest> requests) =>
        string.Join(", ", requests.Select(request => request.ActionClass).Distinct());

    private sealed class PlaythroughHost(ILookup<string, int> actors) : IScriptWorldHost
    {
        public List<WorldActionRequest> Requests { get; } = [];
        public MoverControllerCore? Movers { get; set; }
        public Func<string, IReadOnlyDictionary<string, object?>, object?>? QueryValue { get; init; }

        public IReadOnlyList<int> ResolveActorsByLabel(string label) => actors[label].Distinct().ToArray();

        public void OnWorldAction(WorldActionRequest request)
        {
            Requests.Add(request);
            Movers?.HandleWorldAction(request);
        }

        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }

        public bool TryGetWorldActionValue(string actionClass, IReadOnlyDictionary<string, object?> args, out object? value)
        {
            value = QueryValue?.Invoke(actionClass, args);
            return value is not null;
        }

        public bool HasRequest(string action, string key, string value, IEnumerable<int> targets)
        {
            var expected = targets.ToHashSet();
            return expected.Count > 0 && Requests.Any(request => request.ActionClass == action &&
                HasArgument(request, key, value) && request.TargetActorRefs.ToHashSet().SetEquals(expected));
        }
    }
}
