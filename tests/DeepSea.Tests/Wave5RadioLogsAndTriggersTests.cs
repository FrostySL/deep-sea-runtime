using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave5RadioLogsAndTriggersTests
{
    private static readonly RadioLogDefinition Radio = new("OperatorRadio", "Designer.OperatorRadio", "operator_radio",
        "LT_Quest", "Operator", "Panel Inspection", true);

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckScriptDispatch(check);
        CheckQuestLogWaitRestore(check);
        CheckViewTriggers(check);
        CheckSnapshot(check);
        CheckDynamicViewTriggerSnapshot(check);
    }

    private static void CheckQuestLogWaitRestore(Action<string, bool, string?> check)
    {
        ScriptDefinition[] scripts =
        [
            new(1, "Parent", true, "MessageLevelStarted", "Fixture", null, [10, 11]),
            new(2, "Radio", false, null, null, null, [20, 21, 22])
        ];
        ScriptActionNode[] nodes =
        [
            Node(10, "ActionBlockingExecuteScript", ("targetScript", 2)),
            Node(11, "ActionOpenDoor", ("DoorLabel", "ParentExit")),
            Node(20, "ActionGiveItemsToPlayer", ("ItemClass_Name", Radio.FullName)),
            Node(21, "ActionWaitForQuestLogToFinish", ("QuestLog_Name", Radio.FullName)),
            Node(22, "ActionOpenDoor", ("DoorLabel", "RadioExit"))
        ];
        var story = new RadioLogAndViewTriggerDirector([Radio], []);
        var host = new StoryHost(story, radioDuration: 13.8);
        var runtime = new LevelScriptRuntime(scripts, nodes, host, "Fixture");
        runtime.PublishMessage("MessageLevelStarted", "Fixture");
        runtime.Advance(6);
        var snapshot = JsonSerializer.Deserialize<ScriptRuntimeSnapshot>(
            JsonSerializer.Serialize(runtime.CaptureSnapshot()))!;
        bool retained = host.Unhandled.Count == 0 && snapshot.QuestLogWaitExecutions?.Count == 2;

        var restoredStory = new RadioLogAndViewTriggerDirector([Radio], []);
        var restoredHost = new StoryHost(restoredStory, radioDuration: 13.8);
        var restored = new LevelScriptRuntime(scripts, nodes, restoredHost, "Fixture");
        restored.RestoreSnapshot(snapshot);
        restoredStory.RestoreSnapshot(story.CaptureSnapshot());
        restored.Advance(10);
        bool waitedAcrossRestore = restoredHost.Unhandled.Count == 0;
        restoredStory.CompleteActiveRadioLog();
        restored.Advance(0.2);
        check("radio_wait_tracks_media_duration_and_resumes_child_and_parent_after_loading",
            retained && waitedAcrossRestore &&
            restoredHost.Unhandled.Select(request => request.Args.GetValueOrDefault("DoorLabel"))
                .SequenceEqual(["RadioExit", "ParentExit"]), null);
    }

    private static void CheckScriptDispatch(Action<string, bool, string?> check)
    {
        var diary = new RadioLogDefinition("Diary", "Designer.Diary", "diary_recording",
            "LT_AudioDiary", "Speaker", "Recording", false);
        var director = new RadioLogAndViewTriggerDirector([Radio, diary], [ViewTrigger(1, "Look", enabled: false)]);
        List<RadioLogPlaybackRequest> playback = [];
        director.RadioLogStarted += playback.Add;
        var host = new StoryHost(director);
        var runtime = new LevelScriptRuntime(
            [
                new(1, "RadioScene", true, "MessageLevelStarted", "Fixture", null, [10, 11, 12, 13]),
                new(2, "Viewed", true, "Message", "Look", null, [14])
            ],
            [
                Node(10, "ActionGiveItemsToPlayer", ("ItemClass", 91), ("ItemClass_Name", "designer.operatorradio")),
                Node(11, "ActionWaitForQuestLogToFinish", ("TimeoutSeconds", 3.0),
                    ("QuestLog", 91), ("QuestLog_Name", "Designer.OperatorRadio")),
                Node(12, "ActionGiveItemsToPlayer", ("ItemClass", "Inventory.Wrench")),
                Node(13, "ActionSetProperty", ("Object", "look"), ("Property", "enabled"), ("NewValue", true)),
                Node(14, "ActionOpenDoor", ("DoorLabel", "Exit"))
            ], host, "Fixture");
        director.ViewTriggerFired += trigger =>
            runtime.PublishMessage("MessageTrigger", trigger.Label, trigger.ActorExportRef);

        runtime.PublishMessage("MessageLevelStarted", "Fixture");
        runtime.Advance(0.5);
        director.UpdateViewTriggers(0.1f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_give_radio_dispatches_playback_and_waits",
            playback is [{ EffectTag: "operator_radio", SpeakerName: "Operator", FriendlyTitle: "Panel Inspection",
                ClassName: "OperatorRadio" }] && host.Unhandled.Count == 0 && host.WaitRequests == 1 &&
            !director.IsQuestLogFinished() && !director.IsQuestLogFinished("OPERATOR_RADIO") &&
            !director.IsQuestLogFinished("Designer.OperatorRadio") && director.IsQuestLogFinished("Diary"), null);

        director.CompleteActiveRadioLog();
        runtime.Advance(0.25);
        check("wave5_wait_releases_and_regular_inventory_falls_through",
            director.IsQuestLogFinished("OperatorRadio") &&
            host.Unhandled is [{ ActionClass: "ActionGiveItemsToPlayer" } item] &&
            Equals(item.Args.GetValueOrDefault("ItemClass"), "Inventory.Wrench"), null);
        director.UpdateViewTriggers(0.1f, Vector3.Zero, Vector3.UnitZ);
        director.UpdateViewTriggers(1f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_enabled_script_property_and_view_event_run_subscribed_script",
            host.Unhandled.Select(request => request.ActionClass)
                .SequenceEqual(["ActionGiveItemsToPlayer", "ActionOpenDoor"]), null);

        check("wave5_diary_receipt_is_recognized_and_can_be_played_manually",
            director.TryGiveRadioLog("Diary") && playback.Count == 1 &&
            director.IsQuestLogFinished() &&
            director.StartRadioLog("Designer.Diary") && playback.Count == 2 &&
            playback[1].EffectTag == "diary_recording" && !director.IsQuestLogFinished("Diary"), null);
    }

    private static void CheckViewTriggers(Action<string, bool, string?> check)
    {
        var director = new RadioLogAndViewTriggerDirector([],
            [ViewTrigger(1, "Look", viewTime: 0.5f), ViewTrigger(2, "LookAway", whenNotSeen: true)]);
        List<LevelViewTrigger> fired = [];
        director.ViewTriggerFired += fired.Add;

        director.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_inside_cone_waits_for_view_time", fired.Count == 0, null);
        director.UpdateViewTriggers(0.25f, Vector3.Zero, new Vector3(0.9f, 0, 1));
        check("wave5_outside_scaled_cone_fires_only_inverted_trigger",
            fired.Select(trigger => trigger.Label).SequenceEqual(["LookAway"]), null);

        director.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        director.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ, _ => false);
        director.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ * 2, point => point == Vector3.UnitZ * 10);
        check("wave5_interrupted_view_resets_continuous_dwell", fired.Count == 1, null);
        director.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        director.SetTriggerEnabled("look", false);
        director.SetTriggerEnabled("LOOK", true);
        director.UpdateViewTriggers(1f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_dwell_fires_once_across_reenable",
            fired.Select(trigger => trigger.Label).SequenceEqual(["LookAway", "Look"]), null);

        var distanceDirector = new RadioLogAndViewTriggerDirector([], [ViewTrigger(1, "Nearby", distance: 3f)]);
        List<LevelViewTrigger> nearby = [];
        distanceDirector.ViewTriggerFired += nearby.Add;
        distanceDirector.UpdateViewTriggers(1f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_minimum_distance_requires_proximity", nearby.Count == 0, null);
        distanceDirector.UpdateViewTriggers(1f, Vector3.UnitZ * 8, Vector3.UnitZ);
        check("wave5_minimum_distance_fires_at_close_range", nearby.Count == 1, null);

        var toggled = new RadioLogAndViewTriggerDirector([], [ViewTrigger(1, "EnableMe", enabled: false),
            ViewTrigger(2, "EnableMe", enabled: false)]);
        List<LevelViewTrigger> enabled = [];
        toggled.ViewTriggerFired += enabled.Add;
        toggled.UpdateViewTriggers(1f, Vector3.Zero, Vector3.UnitZ);
        bool wasDisabled = enabled.Count == 0;
        bool foundByLabel = toggled.SetTriggerEnabled("enableme", true);
        toggled.UpdateViewTriggers(1f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_set_trigger_enabled_looks_up_label_case_insensitively",
            wasDisabled && foundByLabel && enabled.Count == 2 && !toggled.SetTriggerEnabled("unknown", true), null);
    }

    private static void CheckSnapshot(Action<string, bool, string?> check)
    {
        LevelViewTrigger[] triggers =
        [
            ViewTrigger(1, "Dwell", viewTime: 0.5f, enabled: false),
            ViewTrigger(2, "AlreadyFired"),
            ViewTrigger(3, "Disabled")
        ];
        var original = new RadioLogAndViewTriggerDirector([Radio], triggers);
        original.SetTriggerEnabled("Dwell", true);
        original.SetTriggerEnabled("Disabled", false);
        original.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        original.TryGiveRadioLog("OperatorRadio");
        string snapshotJson = JsonSerializer.Serialize(original.CaptureSnapshot());
        var snapshot = JsonSerializer.Deserialize<RadioLogAndViewTriggerSnapshot>(snapshotJson)
            ?? throw new InvalidDataException("Failed to deserialize story director snapshot.");
        original.CompleteActiveRadioLog();
        original.SetTriggerEnabled("Dwell", false);

        var restored = new RadioLogAndViewTriggerDirector([Radio], triggers);
        List<LevelViewTrigger> fired = [];
        List<RadioLogPlaybackRequest> playback = [];
        restored.ViewTriggerFired += fired.Add;
        restored.RadioLogStarted += playback.Add;
        restored.RestoreSnapshot(snapshot);
        bool playbackRestored = restored.ActiveRadioLog?.EffectTag == "operator_radio" &&
            !restored.IsQuestLogFinished("OperatorRadio") && playback is [{ EffectTag: "operator_radio" }];
        restored.CompleteActiveRadioLog();
        restored.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_snapshot_restores_active_radio_dwell_enabled_and_one_shot_state",
            playbackRestored && restored.IsQuestLogFinished() &&
            fired.Select(trigger => trigger.Label).SequenceEqual(["Dwell"]), null);
    }

    private static void CheckDynamicViewTriggerSnapshot(Action<string, bool, string?> check)
    {
        const int runtimeRef = -1;
        var definition = ViewTrigger(runtimeRef, "Attached", viewTime: 0.5f, enabled: false, distance: 20f)
            with { PositionMeters = new Vector3(2f, 3f, 10f) };
        var original = new RadioLogAndViewTriggerDirector([], []);
        bool registered = original.RegisterViewTrigger(definition) && !original.RegisterViewTrigger(definition);
        bool relabeled = original.HandleWorldAction(new(0, 0, 1, "ActionSetActorLabel",
            new Dictionary<string, object?> { ["NewLabel"] = "Renamed" }, [runtimeRef]));
        bool changedDistance = original.HandleWorldAction(new(0, 0, 2, "ActionSetProperty",
            new Dictionary<string, object?> { ["Object"] = "Renamed", ["Property"] = "MinimumDistance",
                ["NewValue"] = "350" }, []));
        bool enabled = original.SetTriggerEnabled("Renamed", true) && !original.SetTriggerEnabled("Attached", true);
        Vector3 near = new(2f, 3f, 7f);
        original.UpdateViewTriggers(0.25f, near, Vector3.UnitZ);

        var restored = new RadioLogAndViewTriggerDirector([], []);
        var snapshot = JsonSerializer.Deserialize<RadioLogAndViewTriggerSnapshot>(
            JsonSerializer.Serialize(original.CaptureSnapshot()))!;
        restored.RestoreSnapshot(snapshot);
        List<LevelViewTrigger> fired = [];
        restored.ViewTriggerFired += trigger =>
        {
            fired.Add(trigger);
            if (trigger.ActorExportRef == runtimeRef)
                restored.RegisterViewTrigger(ViewTrigger(-2, "Next"));
        };
        restored.UpdateViewTriggers(0.25f, near, Vector3.UnitZ);
        restored.UpdateViewTriggers(0.25f, Vector3.Zero, Vector3.UnitZ);
        check("wave5_dynamic_view_trigger_restores_mutated_definition_and_dwell",
            registered && relabeled && changedDistance && enabled &&
            fired is [{ ActorExportRef: runtimeRef, Label: "Renamed", MinimumDistanceMeters: 3.5f },
                { ActorExportRef: -2, Label: "Next" }] && fired[0].PositionMeters == definition.PositionMeters, null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string mapsDirectory = Path.Combine(root, "Content", "Maps");

        var maps = BsmLevelLoader.DiscoverCampaignMaps(root);
        check("wave5_real_campaign_maps", maps.Count == 15, string.Join(", ", maps));
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        int totalLogs = 0;
        int totalTriggers = 0;
        foreach (string map in maps)
        {
            var package = new UnrealPackage(Path.Combine(mapsDirectory, map));
            var logs = StoryTriggerAndLogReader.ReadRadioLogs(package, defaults);
            var triggers = StoryTriggerAndLogReader.ReadViewTriggers(package, defaults);
            totalLogs += logs.Count;
            totalTriggers += triggers.Count;
            var directTriggerRefs = package.Exports
                .Where(export => package.GetClassName(export) == "InPlayerViewTrigger")
                .Select(export => export.Index).ToHashSet();
            var parsedTriggerRefs = triggers.Select(trigger => trigger.ActorExportRef).ToHashSet();
            int autoPlay = logs.Count(log => log.AutoPlayWhenReceived);
            int recreationLogs = CountLogFamily(logs, "Rec_Co_");
            int fisheriesLogs = CountLogFamily(logs, "Fis_Ry_");
            int hydroponicsLogs = CountLogFamily(logs, "Hyd_At_");
            string detail = $"logs={logs.Count} autoPlay={autoPlay} Rec_Co_={recreationLogs} " +
                $"Fis_Ry_={fisheriesLogs} Hyd_At_={hydroponicsLogs} " +
                $"viewTriggers={triggers.Count} rawDirectTriggers={directTriggerRefs.Count} " +
                $"initiallyEnabled={triggers.Count(trigger => trigger.InitiallyEnabled)} " +
                $"triggerWhenNotSeen={triggers.Count(trigger => trigger.TriggerWhenNotSeen)}";
            Console.WriteLine($"  WAVE5_REAL {map} {detail}");
            check($"wave5_real_data_{map}",
                logs.Count == 486 && autoPlay == 369 && recreationLogs == 43 && fisheriesLogs == 8 &&
                hydroponicsLogs == 26 &&
                logs.Select(log => log.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == logs.Count &&
                logs.All(log => !string.IsNullOrWhiteSpace(log.ClassName) && !string.IsNullOrWhiteSpace(log.EffectTag)) &&
                triggers.Count == parsedTriggerRefs.Count && directTriggerRefs.IsSubsetOf(parsedTriggerRefs) &&
                triggers.All(trigger => float.IsFinite(trigger.PositionMeters.X) && float.IsFinite(trigger.PositionMeters.Y) &&
                    float.IsFinite(trigger.PositionMeters.Z) && float.IsFinite(trigger.MinimumDistanceMeters) &&
                    float.IsFinite(trigger.ViewBoundsPercentage) && float.IsFinite(trigger.ViewTimeSeconds)), detail);

            if (map == "1-Welcome.bsm")
                CheckWelcome(package, logs, triggers, check);
            if (map == "4-Recreation.bsm")
                CheckRecreation(package, triggers, check);
            if (map == "7-Gauntlet.bsm")
            {
                var derived = FindTrigger(triggers, "KAThreatenViewTrigger");
                PrintTrigger(package.PackageName, derived);
                check("wave5_real_gauntlet_reads_derived_view_trigger",
                    derived is { MinimumDistanceMeters: 20, ViewBoundsPercentage: 0.8f, InitiallyEnabled: false } &&
                    !directTriggerRefs.Contains(derived.ActorExportRef), null);
            }
        }
        string totals = $"maps={maps.Count} logDefinitionsAcrossMaps={totalLogs} viewTriggers={totalTriggers}";
        Console.WriteLine($"  WAVE5_REAL campaign {totals}");
        check("wave5_real_campaign_story_totals", totalLogs == 7290 && totalTriggers == 237, totals);
    }

    private static void CheckWelcome(UnrealPackage package, IReadOnlyList<RadioLogDefinition> logs,
        IReadOnlyList<LevelViewTrigger> triggers, Action<string, bool, string?> check)
    {
        string[] expectedLogs = ["Med_At_PickUpRadio", "Med_At_LeaveSphere", "Med_At_SmileCamera", "Med_At_FindWeapon"];
        var pickup = logs.SingleOrDefault(log => log.ClassName == "Med_At_PickUpRadio");
        check("wave5_real_welcome_radio_log_metadata",
            expectedLogs.All(name => logs.Any(log => log.ClassName == name)) &&
            pickup is { EffectTag.Length: > 0, SpeakerName.Length: > 0, FriendlyTitle.Length: > 0 } &&
            pickup.SpeakerName != pickup.FriendlyTitle,
            string.Join(", ", logs.Where(log => expectedLogs.Contains(log.ClassName)).Select(log => log.ClassName)));

        var director = new RadioLogAndViewTriggerDirector(logs, triggers);
        List<RadioLogPlaybackRequest> playback = [];
        director.RadioLogStarted += playback.Add;
        var graph = ScriptGraphReader.Extract(package);
        var waitForRadio = graph.Nodes.FirstOrDefault(node => node.ClassName == "ActionWaitForQuestLogToFinish" &&
            node.Properties.GetValueOrDefault("QuestLog_Name") is string item &&
            string.Equals(item, pickup?.FullName, StringComparison.OrdinalIgnoreCase));
        var giveRadio = graph.Nodes.FirstOrDefault(node => node.ClassName == "ActionGiveItemsToPlayer" &&
            node.Properties.GetValueOrDefault("ItemClass_Name") is string item &&
            string.Equals(item, pickup?.FullName, StringComparison.OrdinalIgnoreCase) && waitForRadio is not null &&
            Equals(node.Properties.GetValueOrDefault("parentScript"), waitForRadio.Properties.GetValueOrDefault("parentScript")));
        bool played = giveRadio is not null && director.HandleWorldAction(Request(giveRadio));
        var wait = waitForRadio is not null ? Request(waitForRadio) : null;
        bool waiting = wait is not null && !director.IsWorldActionComplete(wait);
        director.CompleteActiveRadioLog();
        check("wave5_real_welcome_script_gives_and_waits_for_radio",
            played && pickup is not null && playback is [var started] && started.EffectTag == pickup.EffectTag &&
            started.SpeakerName == pickup.SpeakerName && started.FriendlyTitle == pickup.FriendlyTitle && waiting &&
            wait is not null && director.IsWorldActionComplete(wait),
            $"giveExport={giveRadio?.ExportRef} waitExport={waitForRadio?.ExportRef}");

        string[] expectedTriggers =
        [
            "CCJumperTrigger", "CCAmbushViewTrigger", "DoorBuckleLookTrigger",
            "CouchKickViewTrigger", "CrackGlassViewTrigger", "ExitDoorLookTrigger"
        ];
        var located = expectedTriggers.Select(label => FindTrigger(triggers, label)).ToArray();
        foreach (var trigger in located) PrintTrigger(package.PackageName, trigger);
        check("wave5_real_welcome_view_trigger_labels",
            triggers.Count == 34 && located.All(trigger => trigger is not null),
            $"read={triggers.Count} expected={expectedTriggers.Length} located={located.Count(trigger => trigger is not null)}");
        var defaulted = FindTrigger(triggers, "KitchenAIVOMarker");
        var exitDoor = FindTrigger(triggers, "ExitDoorLookTrigger");
        PrintTrigger(package.PackageName, defaulted);
        check("wave5_real_welcome_view_trigger_class_defaults_and_instance_override",
            defaulted is { MinimumDistanceMeters: 20, ViewBoundsPercentage: 0.8f, ViewTimeSeconds: 0,
                InitiallyEnabled: true } && exitDoor is { MinimumDistanceMeters: 25, InitiallyEnabled: false }, null);
    }

    private static void CheckRecreation(UnrealPackage package, IReadOnlyList<LevelViewTrigger> triggers,
        Action<string, bool, string?> check)
    {
        var statue = FindTrigger(triggers, "StatueNotInPlayerViewTrigger3");
        PrintTrigger(package.PackageName, statue);
        check("wave5_real_recreation_placed_statue_trigger",
            triggers.Count == 55 && statue is { MinimumDistanceMeters: 50, ViewBoundsPercentage: 1.3f,
                TriggerWhenNotSeen: true, InitiallyEnabled: false }, null);

        const string scriptLabel = "StatueInPlayerViewTrigger3";
        var graph = ScriptGraphReader.Extract(package);
        var relabel = graph.Nodes.FirstOrDefault(node => node.ClassName == "ActionSetActorLabel" &&
            Equals(node.Properties.GetValueOrDefault("ActorLabel"), "SpecialInPlayerViewTrigger1") &&
            Equals(node.Properties.GetValueOrDefault("NewLabel"), scriptLabel));
        var range = graph.Nodes.FirstOrDefault(node => node.ClassName == "ActionSetProperty" &&
            Equals(node.Properties.GetValueOrDefault("Object"), scriptLabel) &&
            Equals(node.Properties.GetValueOrDefault("Property"), "MinimumDistance"));
        var listener = graph.Scripts.FirstOrDefault(script => script.TriggeredByLabel == scriptLabel &&
            script.MessageClass == "Message");
        var setup = graph.Scripts.FirstOrDefault(script => relabel is not null && script.RootActionRefs.Contains(relabel.ExportRef));
        var effect = graph.Nodes.FirstOrDefault(node => setup?.RootActionRefs.Contains(node.ExportRef) == true &&
            node.ClassName == "ActionPlayEffect" && Equals(node.Properties.GetValueOrDefault("EffectTag"), "AttachBooViewTrigger1"));
        var binding = EffectsCatalogReader.Read(package).TryGetVisuals("AttachBooViewTrigger1")
            .FirstOrDefault(effect => effect.EffectClassName == "Special_InPlayerViewTriggerClose" && effect.AttachToSource);
        if (effect is null || relabel is null || range is null || listener is null || binding is null || setup is null)
        {
            check("wave5_real_recreation_dynamic_view_trigger_fires_under_authored_label", false,
                "Missing Recreation trigger setup action, effect binding or listener");
            return;
        }

        const int runtimeRef = -1;
        string initialLabel = (string)relabel.Properties["ActorLabel"]!;
        var director = new RadioLogAndViewTriggerDirector([], []);
        var host = new StoryHost(director, request => request.ActionRef == effect.ExportRef &&
            director.RegisterViewTrigger(ViewTrigger(runtimeRef, initialLabel, distance: 20f)));
        var setupNodes = new[] { effect, relabel, range }.ToDictionary(node => node.ExportRef);
        int[] actionRefs = setup.RootActionRefs.Where(setupNodes.ContainsKey).ToArray();
        var runtime = new LevelScriptRuntime(
            [new(setup.ExportRef, setup.Label, true, setup.MessageClass, setup.TriggeredByLabel, null, actionRefs)],
            setupNodes.Values.Select(node => new ScriptActionNode(node.ExportRef, node.ClassName, node.Properties, node.ChildRefArrays)),
            host, package.PackageName);
        List<LevelViewTrigger> fired = [];
        director.ViewTriggerFired += fired.Add;

        runtime.PublishMessage(setup.MessageClass!, setup.TriggeredByLabel!);
        runtime.Advance(0.1);
        director.UpdateViewTriggers(0.1f, Vector3.Zero, Vector3.UnitZ);
        bool blockedByAuthoredDistance = fired.Count == 0;
        director.UpdateViewTriggers(0.1f, Vector3.UnitZ * 7f, Vector3.UnitZ);
        string detail = $"effect={binding.Tag} class={binding.EffectClassName} label={fired.FirstOrDefault()?.Label} " +
            $"distance={fired.FirstOrDefault()?.MinimumDistanceMeters}m listener={listener.Label}";
        Console.WriteLine($"  WAVE5_REAL {package.PackageName} dynamic view trigger: {detail}");
        check("wave5_real_recreation_dynamic_view_trigger_fires_under_authored_label",
            FindTrigger(triggers, scriptLabel) is null && blockedByAuthoredDistance &&
            fired is [{ ActorExportRef: runtimeRef, Label: scriptLabel, MinimumDistanceMeters: 3.5f }] &&
            host.Unhandled.Count == 0, detail);
    }

    private static int CountLogFamily(IReadOnlyList<RadioLogDefinition> logs, string prefix) =>
        logs.Count(log => log.ClassName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static WorldActionRequest Request(ExtractedActionNode node) =>
        new(0, 0, node.ExportRef, node.ClassName, node.Properties, []);

    private static LevelViewTrigger? FindTrigger(IReadOnlyList<LevelViewTrigger> triggers, string name) =>
        triggers.FirstOrDefault(trigger => string.Equals(trigger.Label, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trigger.ActorName, name, StringComparison.OrdinalIgnoreCase));

    private static void PrintTrigger(string map, LevelViewTrigger? trigger)
    {
        if (trigger is null) return;
        string geometry = FormattableString.Invariant(
            $"position={trigger.PositionMeters} minDistance={trigger.MinimumDistanceMeters} viewBounds={trigger.ViewBoundsPercentage} viewTime={trigger.ViewTimeSeconds}");
        Console.WriteLine($"  WAVE5_REAL {map} {trigger.ActorName}/{trigger.Label} ref={trigger.ActorExportRef} " +
            $"{geometry} whenNotSeen={trigger.TriggerWhenNotSeen} enabled={trigger.InitiallyEnabled}");
    }

    private static LevelViewTrigger ViewTrigger(int actorRef, string label, float viewTime = 0,
        bool whenNotSeen = false, bool enabled = true, float distance = 0) =>
        new(actorRef, $"TriggerActor{actorRef}", label, Vector3.UnitZ * 10, distance, 0.8f, viewTime, whenNotSeen, enabled);

    private static ScriptActionNode Node(int exportRef, string action, params (string Name, object? Value)[] args) =>
        new(exportRef, action, args.ToDictionary(arg => arg.Name, arg => arg.Value, StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<int>>());

    private sealed class StoryHost(RadioLogAndViewTriggerDirector director,
        Func<WorldActionRequest, bool>? handleEffect = null, double? radioDuration = null) : IScriptWorldHost
    {
        public List<WorldActionRequest> Unhandled { get; } = [];
        public int WaitRequests { get; private set; }
        public IReadOnlyList<int> ResolveActorsByLabel(string label) => [];

        public void OnWorldAction(WorldActionRequest request)
        {
            if (request.ActionClass == "ActionWaitForQuestLogToFinish")
                WaitRequests++;
            else if (handleEffect?.Invoke(request) != true && !director.HandleWorldAction(request))
                Unhandled.Add(request);
        }

        public bool IsWorldActionComplete(WorldActionRequest request) => director.IsWorldActionComplete(request);
        public double? GetExpectedWorldActionDuration(WorldActionRequest request) =>
            request.ActionClass == "ActionWaitForQuestLogToFinish" ? radioDuration : null;

        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) =>
            throw new InvalidOperationException($"Unexpected action {actionClass} in script {scriptRef} at export {actionRef}.");
    }
}
