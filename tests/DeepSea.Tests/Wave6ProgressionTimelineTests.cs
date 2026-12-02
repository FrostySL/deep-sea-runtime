using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

public static class Wave6ProgressionTimelineTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckHandAttachments(check);
        CheckCutscenePresentation(check);
        CheckScriptedTimeline(check);
        CheckTransitionFade(check);
        CheckTimelineInventory(check);
    }

    private static void CheckHandAttachments(Action<string, bool, string?> check)
    {
        var director = new CutsceneDirector();
        var applied = new List<ScriptedHandAttachment>();
        var removed = new List<ScriptedHandAttachment>();
        director.HandAttachmentApplied += applied.Add;
        director.HandAttachmentRemoved += removed.Add;
        var attachment = new ScriptedHandAttachment("Fixture.Hypo", "HandSocket", -12);
        director.HandleWorldAction(Request("ActionStartScriptedHandAnimationSequence"));
        director.HandleWorldAction(Request("ActionApplyScriptedHandAttachment", ("AttachmentClass_Name", "Fixture.Hypo"),
            ("AttachmentClass", -12), ("AttachmentBone", "HandSocket")));
        director.HandleWorldAction(Request("ActionPlayScriptedHandAnimation", ("HandAnimation", "Inject"),
            ("AttachmentAnimation", "Plunge")));
        var animatedAttachment = attachment with { ActiveAnimation = "Plunge" };
        check("wave6_hand_attachment_preserves_reference_bone_and_animation", director.IsScriptedHandSequenceActive &&
            applied.SequenceEqual([attachment]) && director.ActiveHandAttachment == animatedAttachment &&
            director.ActiveSequenceActors.Any(actor => actor is { ClipName: "Inject", AttachmentAnimation: "Plunge" }), null);

        var captured = director.CaptureHandSnapshot();
        string json = JsonSerializer.Serialize(captured);
        var restored = new CutsceneDirector();
        restored.RestoreHandSnapshot(JsonSerializer.Deserialize<ScriptedHandSnapshot>(json)!);
        check("wave6_hand_snapshot_round_trips_and_restores_active_clip",
            captured == new ScriptedHandSnapshot(true, animatedAttachment, "Inject") &&
            restored.CaptureHandSnapshot() == captured &&
            restored.ActiveSequenceActors.Any(actor => actor is { ClipName: "Inject", AttachmentAnimation: "Plunge" }), null);

        director.HandleWorldAction(Request("ActionRemoveScriptedHandAttachment"));
        director.HandleWorldAction(Request("ActionRemoveScriptedHandAttachment"));
        check("wave6_removing_hand_attachment_keeps_sequence_active", director.ActiveHandAttachment is null &&
            director.IsScriptedHandSequenceActive && removed.SequenceEqual([animatedAttachment]), null);

        director.HandleWorldAction(Request("ActionApplyScriptedHandAttachment", ("AttachmentClass", "Fixture.Photo")));
        director.HandleWorldAction(Request("ActionStopScriptedHandAnimationSequence"));
        var fade = Request("ActionCinematicFadeView");
        director.HandleWorldAction(fade);
        director.HandleWorldAction(Request("ActionStartScriptedHandAnimationSequence"));
        director.HandleWorldAction(Request("ActionApplyScriptedHandAttachment", ("AttachmentClass", "Fixture.Wallet")));
        director.SkipActiveCutscene();
        check("wave6_stopping_or_skipping_clears_hand_state_and_completes_the_fade",
            removed.SequenceEqual([animatedAttachment, new("Fixture.Photo", ""), new("Fixture.Wallet", "")]) &&
            director.CaptureHandSnapshot() == new ScriptedHandSnapshot(false, null, null) &&
            director.ActiveSequenceActors.Count == 0 && director.IsWorldActionComplete(fade), null);
    }

    private static void CheckCutscenePresentation(Action<string, bool, string?> check)
    {
        var director = new CutsceneDirector();
        bool shown = director.HandleWorldAction(Request("ActionRunConsoleCommand", ("Command", "ShowWidescreenBars"))) &&
            director.IsLetterboxed;
        bool unhandled = !director.HandleWorldAction(Request("ActionRunConsoleCommand", ("Command", "switchtoplasmids"))) &&
            director.IsLetterboxed;
        bool hidden = director.HandleWorldAction(Request("ActionRunConsoleCommand", ("Command", "HideWidescreenBars"))) &&
            !director.IsLetterboxed;
        check("wave6_widescreen_commands_toggle_letterbox", shown && unhandled && hidden, null);

        director.HandleWorldAction(Request("ActionShowTrainingMessage", ("MessageName", "First")));
        director.HandleWorldAction(Request("ActionShowTrainingMessage", ("MessageName", "Discard")));
        director.HandleWorldAction(Request("ActionShowTrainingMessage", ("MessageName", "Keep")));
        director.HandleWorldAction(Request("ActionClearTrainingMessage", ("MessageKey", "Discard")));
        bool keptFirst = director.ActiveTrainingTip?.Key == "First";
        director.HandleWorldAction(Request("ActionClearTrainingMessage", ("TrainingKey", "first")));
        bool promoted = director.ActiveTrainingTip?.Key == "Keep";
        director.HandleWorldAction(Request("ActionShowTrainingMessage", ("MessageName", "Queued")));
        director.HandleWorldAction(Request("ActionClearTrainingMessage"));
        director.Update(10);
        check("wave6_clear_training_message_removes_matching_or_all_tips",
            keptFirst && promoted && director.ActiveTrainingTip is null, null);

        var fade = Request("ActionCinematicFadeView", ("Duration", 1f), ("holdDuration", 0.5f), ("TargetAlpha", 0.75f));
        director.HandleWorldAction(fade);
        director.Update(1f);
        bool held = director.FadeAlpha == 0.75f && director.IsFadeActive && !director.IsWorldActionComplete(fade);
        director.Update(0.5f);
        bool completed = director.IsWorldActionComplete(fade) && !director.IsFadeActive && director.FadeAlpha == 0.75f;
        var defaultFade = Request("ActionCinematicFadeView", ("TargetAlpha", 0.25f));
        director.HandleWorldAction(defaultFade);
        director.Update(1f);
        bool defaultRamps = director.FadeAlpha == 0.5f && !director.IsWorldActionComplete(defaultFade);
        var instantFade = Request("ActionCinematicFadeView", ("Duration", 0f), ("HoldDuration", 0.5f), ("TargetAlpha", 1f));
        director.HandleWorldAction(instantFade);
        bool instantHolds = director.FadeAlpha == 1f && director.IsWorldActionComplete(defaultFade) &&
            !director.IsWorldActionComplete(instantFade);
        director.Update(0.5f);
        check("wave6_fade_holds_target_completes_and_can_be_superseded", held && completed && defaultRamps &&
            instantHolds && director.IsWorldActionComplete(instantFade), null);
    }

    private static void CheckScriptedTimeline(Action<string, bool, string?> check)
    {
        var graph = new ScriptGraphData(
            [new(1, "Script1", "Start", true, "MessageLevelStarted", "Fixture", null, [101, 102, 103, 104, 105, 106])],
            [
                UnitNode(101, "ActionForcePlayerMove", ("MarkerLabel", "FixtureMarker"), ("MarkerBoneName", "Seat")),
                UnitNode(102, "ActionWaitUntilActorHasLanded"),
                UnitNode(103, "ActionCinematicFadeView", ("Duration", 1f), ("holdDuration", 0.5f)),
                UnitNode(104, "ActionCinematicFadeView"),
                UnitNode(105, "ActionCinematicFadeView", ("Duration", 0f), ("HoldDuration", 0.5f)),
                UnitNode(106, "ActionSpawnPickup")
            ]);
        var report = UnitTimeline(graph).Simulate(4.5, stepSeconds: 0.125f);
        double[] fadeTimes = report.Entries.Where(entry => entry.ActionClass == "ActionCinematicFadeView")
            .Select(entry => entry.TimeSeconds).ToArray();
        double? spawnTime = report.Entries.SingleOrDefault(entry => entry.ActionClass == "ActionSpawnPickup")?.TimeSeconds;
        check("wave6_force_player_move_and_landing_complete_without_waiting",
            report.ForcedPlayerMoves.SequenceEqual(["FixtureMarker (Seat)"]) && fadeTimes.FirstOrDefault(-1) == 0, null);
        check("wave6_timeline_fades_wait_for_duration_and_hold_before_next_action",
            fadeTimes.Length == 3 && CloseTime(fadeTimes[0], 0) && CloseTime(fadeTimes[1], 1.5) &&
            CloseTime(fadeTimes[2], 3.5) && spawnTime is double time && CloseTime(time, 4) && report.UnimplementedActions == 0,
            $"fade starts={string.Join(", ", fadeTimes)}; pickup spawn={spawnTime}");
    }

    private static bool CloseTime(double actual, double expected) => Math.Abs(actual - expected) < 0.0001;

    private static void CheckTransitionFade(Action<string, bool, string?> check)
    {
        var graph = new ScriptGraphData(
            [new(1, "Script1", "Transition", true, "MessageLevelStarted", "Fixture", null, [101, 102, 103])],
            [
                UnitNode(101, "ActionCinematicFadeView", ("Duration", 2f)),
                UnitNode(102, "ActionDisablePlayerMovement", ("DisableMovement", false)),
                UnitNode(103, "ActionChangeLevel", ("LevelName", "NextLevel"))
            ]);
        var report = UnitTimeline(graph).Simulate(0);
        check("wave6_transition_fade_starts_alongside_level_handoff",
            report.Entries.Where(entry => entry.ScriptLabel == "Transition" && entry.TimeSeconds == 0)
                .Select(entry => entry.ActionClass).SequenceEqual(
                    ["ActionCinematicFadeView", "ActionDisablePlayerMovement", "ActionChangeLevel"]), null);
    }

    private static void CheckTimelineInventory(Action<string, bool, string?> check)
    {
        const string item = "Fixture.Tools";
        var graph = new ScriptGraphData(
            [
                new(1, "Script1", "Start", true, "MessageLevelStarted", "Fixture", null, [101]),
                new(2, "Script2", "Inventory", true, "MessageReceivedInventory", "Player", null, [102, 103, 106, 107, 108])
            ],
            [
                UnitNode(101, "ActionGiveItemsToPlayer", ("ItemClass_Name", item), ("StackSize", 2)),
                UnitNode(102, "ActionGetNumItemsInPlayersInventory", ("ItemClass", "Tools"), ("lhs", "inventory")),
                UnitNode(103, "ActionIf") with { ChildRefArrays = new Dictionary<string, IReadOnlyList<int>>
                    { ["testsOr"] = [104], ["trueActions"] = [105] } },
                UnitNode(104, "BooleanStatement", ("lhs", "inventory"), ("logicOp", "=="), ("rhs", 5)),
                UnitNode(105, "ActionRunConsoleCommand", ("Command", "BeforeRemoval")),
                UnitNode(106, "ActionRemoveItemsFromPlayer", ("ItemClass", -42), ("ItemClass_Name", item), ("StackSize", 2)),
                UnitNode(107, "ActionGetNumItemsInPlayersInventory", ("ItemClass_Name", item), ("lhs", "inventory")),
                UnitNode(108, "ActionIf") with { ChildRefArrays = new Dictionary<string, IReadOnlyList<int>>
                    { ["testsOr"] = [109], ["trueActions"] = [110] } },
                UnitNode(109, "BooleanStatement", ("lhs", "inventory"), ("logicOp", "=="), ("rhs", 3)),
                UnitNode(110, "ActionRunConsoleCommand", ("Command", "AfterRemoval"))
            ]);
        var report = UnitTimeline(graph).Simulate(1, injectedEvents:
        [
            new(0.5, "MessageReceivedInventory", "Player", Fields: UnitArgs(("ActualClass", "Tools"), ("Amount", 3)))
        ]);
        check("wave6_timeline_counts_received_and_given_items_and_normalizes_removal",
            report.GivenItems.SequenceEqual([item]) && report.RemovedItems.SequenceEqual([item]) &&
            report.ConsoleCommands.SequenceEqual(["BeforeRemoval", "AfterRemoval"]) &&
            report.Entries.Any(entry => entry.ActionClass == "ActionRemoveItemsFromPlayer" &&
                entry.Summary.Contains("ItemClassRef=-42", StringComparison.Ordinal)) && report.UnimplementedActions == 0, null);

        var legacy = new TimelineSimulationReport([], [], [], [], [], [], [], [], false, 0, 0);
        check("wave6_legacy_timeline_report_defaults_to_empty_progression_fields",
            legacy.AppliedHandAttachments.Count == 0 && legacy.ForcedPlayerMoves.Count == 0 &&
            legacy.GivenItems.Count == 0 && legacy.RemovedItems.Count == 0 && legacy.ConsoleCommands.Count == 0 &&
            !legacy.FinalLetterboxed, null);
    }

    private static LevelTimelineSimulator UnitTimeline(ScriptGraphData graph) => new(graph, [],
        new EffectsCatalog(new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(),
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(), new Dictionary<string, IReadOnlyList<ModEffectBinding>>()),
        new Dictionary<string, List<int>>(), "Fixture");

    private static ExtractedActionNode UnitNode(int reference, string action, params (string Key, object? Value)[] args) =>
        new(reference, action, UnitArgs(args), new Dictionary<string, IReadOnlyList<int>>());

    private static WorldActionRequest Request(string action, params (string Key, object? Value)[] args) =>
        new(0, 0, 0, action, UnitArgs(args), []);

    private static Dictionary<string, object?> UnitArgs(params (string Key, object? Value)[] args) =>
        args.ToDictionary(arg => arg.Key, arg => arg.Value, StringComparer.OrdinalIgnoreCase);

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        foreach (string map in new[] { "0-Lighthouse", "1-Welcome", "1-Medical" })
        {
            string path = Path.Combine(root, "Content", "Maps", map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave6_real_{map}_present", false, "Original map missing");
                continue;
            }

            var package = new UnrealPackage(path);
            var actors = BsmLevelLoader.ReadPlacementMetadata(package, defaults)
                .SelectMany(actor => new[] { actor.Label, actor.Actor.Name }.OfType<string>()
                    .Where(label => !string.IsNullOrWhiteSpace(label)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(label => (Label: label, Ref: actor.Actor.Index)))
                .GroupBy(actor => actor.Label, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(actor => actor.Ref).Distinct().ToList(),
                    StringComparer.OrdinalIgnoreCase);
            var timeline = LevelTimelineSimulator.FromPackage(package, ScriptableMoverReader.Read(package, defaults),
                EffectsCatalogReader.Read(package), actors, defaults);
            switch (map)
            {
                case "0-Lighthouse":
                    CheckLighthouseProgression(timeline, new CampaignFlowAudit(LevelScriptRuntime.ReadGraph(package)), check);
                    break;
                case "1-Welcome":
                    CheckWelcomeProgression(timeline, new CampaignFlowAudit(LevelScriptRuntime.ReadGraph(package)), check);
                    break;
                case "1-Medical":
                    CheckMedicalProgression(timeline, check);
                    break;
            }
        }
    }

    private static void CheckWelcomeProgression(LevelTimelineSimulator timeline, CampaignFlowAudit audit,
        Action<string, bool, string?> check)
    {
        var report = timeline.Simulate(360, injectedEvents:
        [
            new(72, "MessagePlayerUsedObject", "Wel_RadioPickup"),
            new(80, "MessageTriggerVolumeEnter", "Bathysphere_SpawnBotsTV"),
            new(102, "MessagePlayerUsedObject", "WrenchPickup0"),
            InventoryReceived(102, "ShockDesignerClasses.WrenchPickupItem"),
            new(107, "MessageRAReacted", "Wel_Blockage0", Fields: new Dictionary<string, object?> { ["Reason"] = "Shattered" }),
            new(115, "MessageTriggerVolumeEnter", "WelcomeRevealTV"),
            new(125, "MessageTriggerVolumeEnter", "LoungeAmbushTV"),
            new(145, "MessagePawnDied", "BurningGuy1", Fields: new Dictionary<string, object?> { ["PawnClass"] = "SpawnedMeleeThug" }),
            new(155, "MessageTriggerVolumeEnter", "Atlas_PlasmidIntroTV"),
            new(173, "MessagePlayerUsedObject", "ElectroBoltPickup"),
            InventoryReceived(173, "ShockGame.ElectricBolt"),
            Shocked(350, "LoungeDoorControl")
        ]);
        CheckImplementedPath("1-Welcome", report, check);

        check("wave6_real_welcome_bathysphere_radio_and_ambush", OccursInOrder(report,
            Entry("BathySphereRiseScript", "ActionSendTriggerMessage", "BathySphereRiseScript"),
            Entry(null, "MessageMoverOpened", "BathysphereMover KeyIndex=1"),
            Entry("gotradioNew", "ActionDestroyActor", "Wel_RadioPickup"),
            Entry("StartCCAmbushScript", "ActionPlayEffect", "1_RoseAmbush")), null);
        check("wave6_real_welcome_wrench_and_lounge_blockage", report.DestroyedActors.Contains("Wel_Blockage0", StringComparer.OrdinalIgnoreCase) &&
            FindAfter(report, 102, Entry("StopWrenchFX")) && FindAfter(report, 102, Entry("GotWrenchNew")) &&
            report.Entries.Any(Entry(null, "ActionAttachCollisionDamageListener")) &&
            FindAfter(report, 107, Entry("LoungeDebrisSmashed", "ActionDestroyActor", "Wel_Blockage0")), null);
        check("wave6_real_welcome_reveal_ambush_and_stair_clear",
            ReachedTriggerActions(report, audit, "WelcomeRevealTV", 115, 125) &&
            ReachedTriggerActions(report, audit, "Atlas_PlasmidIntroTV", 155, 173) && OccursInOrder(report,
            Entry(null, "MessageTriggerVolumeEnter", "LoungeAmbushTV"),
            Entry(null, "ActionSpawnAI", "BurningGuy1"),
            Entry(null, "MessagePawnDied", "BurningGuy1", "PawnClass=SpawnedMeleeThug"),
            Entry("StairBlockageClear")), null);
        check("wave6_real_welcome_electro_bolt_and_scripted_hands",
            FindAfter(report, 173, Entry("StopElectroFX")) && FindAfter(report, 173, Entry("GotElectricBolt")) &&
            report.ForcedPlayerMoves.Contains("TeleportMarker1", StringComparer.OrdinalIgnoreCase) &&
            report.AppliedHandAttachments.Any(attachment => ContainsText(attachment, "PLAYER_Scripted_Hypo_RED")) && OccursInOrder(report,
                Entry("PlasmidOD", "ActionForcePlayerMove", "TeleportMarker1"),
                Entry(null, "ActionApplyScriptedHandAttachment", "PLAYER_Scripted_Hypo_RED"),
                Entry(null, "ActionPlayScriptedHandAnimation", "CS_PlasmidInjection"),
                Entry(null, "ActionRemoveScriptedHandAttachment"),
                Entry(null, "ActionPlayScriptedHandAnimation", "ElectrokineticBolt_Flourish_Equip")), null);
        check("wave6_real_welcome_plasmid_cutscene_shows_and_hides_bars", !report.FinalLetterboxed &&
            OccursInOrder(report, Entry(null, "ActionRunConsoleCommand", "ShowWidescreenBars"),
                Entry(null, "ActionRunConsoleCommand", "HideWidescreenBars")), null);

        var overdoseFades = FadeEntries(report, "PlasmidODTwo");
        var gathererFades = FadeEntries(report, "PlasmidODGathererScript");
        check("wave6_real_welcome_plasmid_cutscene_fades_run_sequentially", FadesAreSequential(overdoseFades) &&
            FadesAreSequential(gathererFades) && overdoseFades[^1].TimeSeconds < gathererFades[0].TimeSeconds,
            $"overdose fades={overdoseFades.Length}, gatherer fades={gathererFades.Length}");

        var unlockInput = Entry("PlasmidODGathererScript", "ActionSetOrUnsetInputContext", "NullInput", "Unset=True");
        var switchToPlasmids = Entry("PlasmidODGathererScript", "ActionRunConsoleCommand", "switchtoplasmids");
        check("wave6_real_welcome_plasmid_cutscene_releases_input_and_equips_plasmids", !report.FinalPlayerMovementLocked &&
            OccursInOrder(report, Entry("PlasmidODGathererScript", "ActionCinematicFadeView"), unlockInput, switchToPlasmids), null);
        check("wave6_real_welcome_lounge_unlock_opens_tunnel_door", OccursInOrder(report, switchToPlasmids,
            Entry(null, "MessageReactiveActorAcquiredState", "LoungeDoorControl"),
            Entry("LoungeDoorUnlock", "ActionUnlockDoor", "TunnelEntranceDoor"),
            Entry("LoungeDoorUnlock", "ActionOpenDoor", "TunnelEntranceDoor")), null);
    }

    private static void CheckLighthouseProgression(LevelTimelineSimulator timeline, CampaignFlowAudit audit,
        Action<string, bool, string?> check)
    {
        var report = timeline.Simulate(110, injectedEvents:
        [
            new(90, "MessageRAReacted", "bathyswitch", Fields: new Dictionary<string, object?> { ["Reason"] = "Used" })
        ]);
        CheckImplementedPath("0-Lighthouse", report, check);

        var fades = FadeEntries(report, "ViewFadeScript");
        check("wave6_real_lighthouse_view_fades_wait_for_prior_fade", FadesAreSequential(fades) &&
            fades[^1].TimeSeconds > 0, $"fade actions={fades.Length}");
        check("wave6_real_lighthouse_bathysphere_seats_player", report.ForcedPlayerMoves.Contains("BathyDummy (PlayerSocket)", StringComparer.OrdinalIgnoreCase) &&
            FindAfter(report, 90, Entry(null, "ActionEnableBathysphereModeForPlayer")) &&
            FindAfter(report, 90, Entry("BathyTrack", "ActionForcePlayerMove", "BathyDummy", "PlayerSocket")), null);

        var photo = audit.Trace("PhotoLook");
        check("wave6_real_lighthouse_photo_and_wallet_graph", photo.EntryScripts.Count > 0 && photo.UnimplementedActions.Count == 0 &&
            HasGraphAction(photo, "ActionApplyScriptedHandAttachment", "PLAYER_Scripted_Photo") &&
            HasGraphAction(photo, "ActionApplyScriptedHandAttachment", "PLAYER_Scripted_Wallet") &&
            HasGraphAction(photo, "ActionPlayScriptedHandAnimation", "CS_LookAtPhoto"), null);
    }

    private static void CheckMedicalProgression(LevelTimelineSimulator timeline, Action<string, bool, string?> check)
    {
        var report = timeline.Simulate(150, injectedEvents:
        [
            new(15, "MessagePlayerUsedObject", "GrowthStation"),
            InventoryReceived(25, "ShockGame.Incineration"),
            Shocked(35, "ShockedStorageClosetDoorControl"),
            new(50, "MessageTriggerVolumeEnter", "SteinmanLightsTV"),
            new(55, "MessageTriggerVolumeEnter", "SteinmanEventTV"),
            new(70, "MessagePawnDied", "Steinman"),
            InventoryReceived(80, "ShockDesignerClasses.SteinmanQuarantineKey"),
            new(95, "MessageTriggerVolumeEnter", "Gatherer_TennenbaumIntroTV")
        ]);
        CheckImplementedPath("1-Medical", report, check);

        var startup = report.Entries.Where(Entry("MedicalStart")).Take(2).ToArray();
        check("wave6_real_medical_start_waits_for_fade_before_filtering_items", startup is
            [{ ActionClass: "ActionCinematicFadeView", TimeSeconds: 0 }, { ActionClass: "ActionFilterItem" } next] &&
            Math.Abs(next.TimeSeconds - 8) <= 0.003, null);

        check("wave6_real_medical_growth_incinerate_and_storage_closet", OccursInOrder(report,
            Entry("UsedGrowthStation"), Entry("GotIncinerate"), Entry("ShockedStorageClosetDoorScript")), null);
        check("wave6_real_medical_steinman_death_and_quarantine_key", OccursInOrder(report,
            Entry("SteinmanSpawnScript", "ActionSpawnAI", "Steinman"), Entry("SteinmanDies"), Entry("GotQuarantineKey")), null);
        check("wave6_real_medical_tennenbaum_cutscene_moves_player_and_shows_bars",
            FindAfter(report, 95, Entry("TennenbaumCutsceneScript", "ActionForcePlayerMove", "TeleportMarker1")) &&
            FindAfter(report, 95, Entry("TennenbaumCutsceneScript", "ActionRunConsoleCommand", "ShowWidescreenBars")) &&
            report.ForcedPlayerMoves.Contains("TeleportMarker1", StringComparer.OrdinalIgnoreCase) &&
            report.ConsoleCommands.Contains("ShowWidescreenBars", StringComparer.OrdinalIgnoreCase), null);
    }

    private static TimelineEntry[] FadeEntries(TimelineSimulationReport report, string script) =>
        report.Entries.Where(Entry(script, "ActionCinematicFadeView")).ToArray();

    private static bool FadesAreSequential(TimelineEntry[] fades) => fades.Length >= 2 &&
        fades.Zip(fades.Skip(1), (previous, next) => next.TimeSeconds > previous.TimeSeconds).All(sequential => sequential);

    private static ScheduledTimelineEvent InventoryReceived(double time, string itemClass) =>
        new(time, "MessageReceivedInventory", "Player", Fields: new Dictionary<string, object?>
        {
            ["ActualClass"] = itemClass,
            ["Amount"] = 1
        });

    private static ScheduledTimelineEvent Shocked(double time, string sender) =>
        new(time, "MessageReactiveActorAcquiredState", sender,
            Fields: new Dictionary<string, object?> { ["State"] = "STIMULUS_Shocked" });

    private static bool HasGraphAction(ScriptFlowTrace trace, string action, string value) =>
        trace.ReachableActions.Any(node => node.ClassName == action &&
            node.Properties.Values.OfType<string>().Any(property => ContainsText(property, value)));

    private static bool ReachedTriggerActions(TimelineSimulationReport report, CampaignFlowAudit audit,
        string trigger, double time, double nextInput)
    {
        var scripts = audit.Trace(trigger, "MessageTriggerVolumeEnter").ReachableScripts.Select(script => script.Label)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return report.Entries.Any(entry => entry.TimeSeconds >= time && entry.TimeSeconds < nextInput &&
            entry.ScriptLabel is { } label && scripts.Contains(label) && entry.ActionClass.StartsWith("Action", StringComparison.Ordinal));
    }

    private static bool FindAfter(TimelineSimulationReport report, double time, Func<TimelineEntry, bool> matches) =>
        report.Entries.Any(entry => entry.TimeSeconds >= time && matches(entry));

    private static bool OccursInOrder(TimelineSimulationReport report, params Func<TimelineEntry, bool>[] steps)
    {
        int step = 0;
        foreach (var entry in report.Entries)
            if (steps[step](entry) && ++step == steps.Length)
                return true;
        return false;
    }

    private static Func<TimelineEntry, bool> Entry(string? script, string? action = null, params string[] parts) => entry =>
        (script is null || string.Equals(entry.ScriptLabel, script, StringComparison.OrdinalIgnoreCase)) &&
        (action is null || entry.ActionClass == action) && parts.All(part => ContainsText(entry.Summary, part));

    private static bool ContainsText(string text, string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static void CheckImplementedPath(string map, TimelineSimulationReport report, Action<string, bool, string?> check) =>
        check($"wave6_real_{map}_progression_actions_implemented", report.UnimplementedActions == 0,
            $"dispatched={report.TotalDispatchedActions}; unsupported={string.Join(", ", report.Entries
                .Where(entry => entry.ActionClass == "UnimplementedAction").Select(entry => entry.Summary).Distinct())}");
}
