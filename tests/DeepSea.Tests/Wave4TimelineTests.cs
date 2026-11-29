using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave4TimelineTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckSyntheticTimeline(check);
    }

    private static void CheckSyntheticTimeline(Action<string, bool, string?> check)
    {
        var mover = new LevelMover(21, "LiftActor", "ScriptableMover", "SupplyLift", null, 0, Vector3.Zero,
            default, [new Vector3(0, 2, 0)], [], 0.5f, "TriggerToggle", ["raiselift"]);
        var graph = new ScriptGraphData(
            [
                new(1, "Script1", "RaiseLift", true, "MessageLevelStarted", "Fixture", null, [101, 102]),
                new(2, "Script2", "ConfirmTrigger", true, "MessageTrigger", "RaiseLift", 201, [103]),
                new(3, "Script3", "AtTop", true, "MessageMoverOpened", "SupplyLift", 202, [104, 109]),
                new(4, "ScriptChild", "Scene", false, "MessageProbe", "Switch", null, [105, 106]),
                new(5, "Script5", "Release", true, "MessagePlayerUsedObject", "Switch", null, [107, 108, 114]),
                new(6, "ScriptBonus", "Bonus", false, "MessageProbe", "Switch", null, [110, 111]),
                new(7, "Script7", "AtBottom", true, "MessageMoverClosed", "SupplyLift", null, [115])
            ],
            [
                Node(101, "ActionDisablePlayerMovement", ("DisableMovement", true)),
                Node(102, "ActionSendTriggerMessage", ("Instigator", "Player")),
                Node(103, "ActionOpenDoor", ("DoorLabel", "TriggerReceipt")),
                Node(104, "ActionBlockingExecuteScript", ("targetScript", 4)),
                Node(105, "ActionPlayEffectAndWaitForStart", ("EffectTag", "Signal"), ("ActorLabel", "Lamp")),
                Node(106, "ActionPlayAnimation", ("TargetLabel", "Lamp"), ("Animation", "Flash"),
                    ("bWaitForCompletion", true), ("DurationSeconds", 0.25)),
                Node(107, "ActionDisablePlayerMovement"),
                Node(108, "ActionNonBlockingExecuteScript", ("targetScript", "scriptbonus")),
                Node(109, "ActionUnlockDoor", ("DoorLabel", "AfterAnimation")),
                Node(110, "ActionPlayEffectAndWaitForStart", ("EffectTag", "Unavailable"), ("TimeoutSeconds", 0.2)),
                Node(111, "ActionPlayAnimation", ("TargetLabel", "Lamp"), ("Animation", "Loop"),
                    ("bWaitForCompletion", true), ("Loop", true), ("TimeoutSeconds", 0.3)),
                Node(114, "ActionSendTriggerMessage", ("TriggerLabel", "SupplyLift")),
                Node(115, "ActionOpenDoor", ("DoorLabel", "AtBottom")),
                Node(201, "MessageTrigger", ("Trigger", "RaiseLift"), ("Instigator", "Player")),
                Node(202, "MessageMoverOpened", ("KeyIndex", 1))
            ]);
        var effects = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>
            {
                ["Signal"] = [new("Signal", "SignalSpec", ["signal_clip"], 1, 0, 10, false, false)]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(), new Dictionary<string, IReadOnlyList<ModEffectBinding>>());
        var simulator = new LevelTimelineSimulator(graph, [mover], effects,
            new Dictionary<string, List<int>> { ["Lamp"] = [31], ["Switch"] = [32] }, "Fixture");

        var opening = simulator.Simulate(0.8, 0.125f);
        check("wave4_trigger_fallback_dispatches_to_host_mover_and_filtered_listener",
            opening.Entries.Any(entry => entry.ActionClass == "ActionSendTriggerMessage" &&
                Has(entry.Summary, "TriggerLabel=RaiseLift")) &&
            opening.UnlockedOrOpenedDoors.Contains("TriggerReceipt") &&
            At(opening, "MessageMoverOpened", "SupplyLift KeyIndex=1", 0.5) &&
            opening.MovedMovers.SingleOrDefault()?.Contains("key 1 (net XYZ 0.00, +2.00, 0.00 m)") == true, null);
        check("wave4_disabled_blocking_child_waits_for_animation_completion",
            opening.FinalPlayerMovementLocked && opening.PlayedAnimations.SequenceEqual(["Lamp -> Flash"]) &&
            At(opening, "ActionPlayAnimation", "Animation=Flash", 0.5, "Scene") &&
            At(opening, "ActionUnlockDoor", "AfterAnimation", 0.75, "AtTop"), null);
        check("wave4_effect_start_releases_wait_in_same_tick",
            opening.PlayedEffects.SequenceEqual(["Lamp :: Signal"]) &&
            opening.PlayedSounds.SequenceEqual(["Signal -> signal_clip"]) &&
            At(opening, "ActionPlayEffectAndWaitForStart", "EffectTag=Signal", 0.5, "Scene"), null);

        ScheduledTimelineEvent[] events =
        [
            new(0.83, "MessageProbe", "Switch"),
            new(0.83, "MessagePlayerUsedObject", "Switch"),
            new(0, "MessageProbe", "Switch"),
            new(1.15, "MessageProbe", "Switch"),
            new(1.5, "MessageIgnored", "Switch")
        ];
        var extended = simulator.Simulate(1.4, 0.125f, events);
        check("wave4_injections_are_ordered_and_disabled_scripts_stay_unsubscribed",
            extended.Entries.Where(entry => entry.TimeSeconds == 0.83).Take(2)
                .Select(entry => entry.ActionClass).SequenceEqual(["MessageProbe", "MessagePlayerUsedObject"]) &&
            extended.Entries.Count(entry => entry.ScriptLabel == "Scene" && entry.ActionClass == "ActionPlayAnimation") == 1 &&
            extended.Entries.Count(entry => entry.ScriptLabel == "Bonus" && entry.ActionClass == "ActionPlayAnimation") == 1 &&
            !extended.Entries.Any(entry => entry.ActionClass == "MessageIgnored"), null);
        check("wave4_nonblocking_call_resolves_export_name_and_missing_effect_times_out",
            At(extended, "ActionPlayEffectAndWaitForStart", "Unavailable", 0.83, "Bonus") &&
            At(extended, "ActionPlayAnimation", "Animation=Loop", 1.03, "Bonus") &&
            !extended.PlayedEffects.Any(effect => Has(effect, "Unavailable")), null);
        check("wave4_mover_feedback_includes_closing_and_closed_and_preserves_prior_motion",
            !extended.FinalPlayerMovementLocked && extended.UnimplementedActions == 0 &&
            At(extended, "MessageMoverClosing", "SupplyLift", 0.875) &&
            At(extended, "MessageMoverClosed", "SupplyLift KeyIndex=0", 1.375) &&
            extended.UnlockedOrOpenedDoors.Contains("AtBottom") &&
            extended.MovedMovers.SingleOrDefault()?.Contains("key 0 (net XYZ 0.00, 0.00, 0.00 m)") == true, null);
        check("wave4_simulation_restarts_deterministically",
            extended.Entries.SequenceEqual(simulator.Simulate(1.4, 0.125f, events).Entries) &&
            opening.Entries.SequenceEqual(simulator.Simulate(0.8, 0.125f).Entries), null);

        var loopGraph = new ScriptGraphData(
            [new(1, "Script1", "Startup", true, "MessageLevelStarted", "Fixture", null, [111, 109])],
            [graph.Nodes.Single(node => node.ExportRef == 111), graph.Nodes.Single(node => node.ExportRef == 109)]);
        var timeout = new LevelTimelineSimulator(loopGraph, [], effects, new Dictionary<string, List<int>>(), "Fixture")
            .Simulate(0.4);
        check("wave4_animation_without_completion_releases_parent_at_timeout",
            At(timeout, "ActionUnlockDoor", "AfterAnimation", 0.3, "Startup"), null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string maps = Path.Combine(root, "Content", "Maps");

        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        foreach (string name in new[] { "1-Welcome", "1-Medical", "4-Recreation", "0-Lighthouse" })
        {
            string path = Path.Combine(maps, name + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave4_real_startup_{name}", false, "Original map missing");
                continue;
            }

            var package = new UnrealPackage(path);
            var movers = ScriptableMoverReader.Read(package, defaults);
            var actors = BsmLevelLoader.ReadPlacementMetadata(package, defaults)
                .SelectMany(actor => new[] { actor.Label, actor.Actor.Name }.OfType<string>()
                    .Where(label => !string.IsNullOrWhiteSpace(label)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(label => (Label: label, Ref: actor.Actor.Index)))
                .GroupBy(actor => actor.Label, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(actor => actor.Ref).Distinct().ToList(),
                    StringComparer.OrdinalIgnoreCase);
            var simulator = LevelTimelineSimulator.FromPackage(package, movers, EffectsCatalogReader.Read(package), actors, defaults);
            if (name == "1-Welcome")
            {
                CheckWelcome(simulator, check);
                continue;
            }

            var report = simulator.Simulate(10);
            PrintReport(name, "0-10s", report, _ => true);
            check($"wave4_real_startup_{name}", report.Entries.FirstOrDefault() is
                { ActionClass: "MessageLevelStarted", TimeSeconds: 0 } startup && startup.Summary == name &&
                report.TotalDispatchedActions > 0 && report.Entries.All(entry => entry.TimeSeconds is >= 0 and <= 10), null);
            switch (name)
            {
                case "1-Medical":
                    check("wave4_real_medical_waiting_door_animation_continues",
                        report.UnimplementedActions == 0 &&
                        At(report, "ActionPlayAnimation", "Animation=LoadRoomDoor_OPEN ", 0.5, "LoadRoomDoor") &&
                        At(report, "ActionPlayAnimation", "Animation=LoadRoomDoor_OPENED", 5.5, "LoadRoomDoor"), null);
                    break;
                case "4-Recreation":
                    check("wave4_real_recreation_unsupported_actions_do_not_stall_entry",
                        report.Entries.Where(entry => entry.ActionClass == "UnimplementedAction").All(entry =>
                            entry.Summary is "ActionSetSpawnerRepopulationState" or "ActionChangeSkinAtIndex") &&
                        At(report, "ActionOpenDoor", "DoorLabel=Level_EntryDoors", 6, "SetPressureScript") &&
                        report.PlayedEffects.Contains("PlayerHead :: RecDust"), null);

                    var damagedStatue = simulator.Simulate(2, injectedEvents:
                    [
                        new(0.5, "Message", "StatueInPlayerViewTrigger3"),
                        new(1, "MessagePawnTookDamage", "StatueCrawler3", Fields: new Dictionary<string, object?>
                        {
                            ["PawnClass"] = "ShockAIClasses.SpawnedCeilingCrawler"
                        })
                    ]);
                    PrintReport(name, "0-2s with statue damage", damagedStatue, entry => entry.TimeSeconds > 0);
                    check("wave4_real_recreation_filtered_message_explicitly_runs_disabled_script",
                        damagedStatue.Entries.Count(entry =>
                            entry.ScriptLabel == "StatueAttack3" && entry.ActionClass == "ActionPlayAnimation") == 1 &&
                        At(damagedStatue, "ActionPlayAnimation", "Animation=Ballet_Pose_CtoAgg", 1.25, "StatueAttack3"), null);
                    break;
                case "0-Lighthouse":
                    check("wave4_real_lighthouse_underwater_startup",
                        report.UnimplementedActions == 0 && report.FinalPlayerMovementLocked &&
                        report.MovedMovers.Any(movement => Has(movement, "FallingDebris")) &&
                        report.PlayedSounds.Contains("UnderWaterAudio -> scripted_0_underwater"), null);
                    break;
            }
        }
    }

    private static void CheckWelcome(LevelTimelineSimulator simulator, Action<string, bool, string?> check)
    {
        var opening = simulator.Simulate(55);
        PrintReport("1-Welcome", "0-55s", opening, _ => true);
        check("wave4_real_welcome_rise_moves_bathysphere_six_meters",
            opening.MovedMovers.Any(mover => Has(mover, "BathysphereMover") &&
                Has(mover, "key 1 (net XYZ 0.00, +6.16, 0.00 m)")) &&
            At(opening, "ActionSendTriggerMessage", "TriggerLabel=BathySphereRiseScript", 0, "BathySphereRiseScript") &&
            At(opening, "MessageMoverOpened", "BathysphereMover KeyIndex=1", 15), null);
        check("wave4_real_welcome_native_sounds_water_and_fight_clips",
            opening.PlayedSounds.Contains("AtlasJohnnyConvoB -> vo_S_1_Jy_BathyConvoB") &&
            opening.PlayedSounds.Contains("1_BathesphereConversation -> vo_S_1_Jy_PleaseMister") &&
            opening.PlayedEffects.Contains("WaterPourMarker :: BathyWaterPour") &&
            opening.PlayedAnimations.Contains("WelcomeToastyCharlie0 -> CS_CharlieDeathVictim") &&
            opening.PlayedAnimations.Contains("WelcomeBabyJaneCrawler0 -> CS_CharlieDeathKiller") &&
            At(opening, "ActionPlayEffectAndWaitForStart", "1_BathesphereConversation", 9, "Bathysphere_FightSoundNew") &&
            At(opening, "ActionPlayAnimation", "CS_CharlieDeathVictim", 9, "Bathysphere_FightScript") &&
            At(opening, "ActionPlayAnimation", "CS_CharlieDeathKiller", 9, "Bathysphere_FightScript"), null);
        check("wave4_real_welcome_fight_children_and_lock_at_55_seconds",
            opening.FinalPlayerMovementLocked && opening.UnimplementedActions == 0 &&
            At(opening, "ActionSetLightProperties", "MurderLightA", 9, "PeriodScript") &&
            At(opening, "ActionSetLightProperties", "MurderLightB", 9, "PeriodScriptB") &&
            At(opening, "ActionPlayEffect", "EffectTag=BathyBlood", 25.6, "BathyMurderFXScript") &&
            At(opening, "ActionPlayAnimation", "Animation=WelcomeBat_Shake", 50.24, "BathyshpereShakeScript"), null);

        var withoutRadioUse = simulator.Simulate(75);
        PrintReport("1-Welcome", "0-75s without input (entries after 55s)", withoutRadioUse, entry => entry.TimeSeconds > 55);
        check("wave4_real_welcome_unlocks_before_radio_without_input",
            !withoutRadioUse.FinalPlayerMovementLocked &&
            At(withoutRadioUse, "ActionDisablePlayerMovement", "DisableMovement=False", 70.24, "PickUpRadioScript") &&
            withoutRadioUse.SpawnedAi.Contains("WelcomeBabyJaneCrawler1 -> WelcomeCrawlerBathysphereJumper") &&
            !withoutRadioUse.PlayedAnimations.Any(animation => Has(animation, "Wel_BatDoor")), null);

        var playthrough = simulator.Simulate(211, injectedEvents:
        [
            new(72, "MessagePlayerUsedObject", "Wel_RadioPickup"),
            new(85, "MessageReactiveActorAcquiredState", "LoungeDoorControl"),
            new(90, "MessageTriggerVolumeEnter", "WrenchBlockageClearedTV"),
            new(135, "MessageTriggerVolumeEnter", "RyanIntroTV"),
            new(210, "MessagePlayerUsedObject", "ToMedicalSwitch")
        ]);
        PrintReport("1-Welcome", "0-211s with input (entries after 55s)", playthrough, entry => entry.TimeSeconds > 55 &&
            (entry.ScriptLabel is "gotradioNew" or "BathysphereOpenDoorScript" or "LoungeDoorUnlock" or "Moveme" or "ToMedical" ||
                entry.ActionClass.StartsWith("Message", StringComparison.Ordinal) ||
                entry.ActionClass is "ActionDisablePlayerMovement" or "ActionSpawnAI" or "ActionPostMovementGoal" or "UnimplementedAction"));
        check("wave4_real_welcome_radio_use_opens_bathysphere_door",
            At(playthrough, "ActionDestroyActor", "Target=Wel_RadioPickup", 72.1, "gotradioNew") &&
            At(playthrough, "ActionPlayAnimation", "Animation=WelBatDoor_Anim", 72.35, "BathysphereOpenDoorScript") &&
            playthrough.PlayedAnimations.Contains("Wel_BatDoor -> WelBatDoor_Anim"), null);
        check("wave4_real_welcome_lounge_lift_ryan_and_switch_to_medical",
            !playthrough.FinalPlayerMovementLocked && playthrough.UnimplementedActions == 0 &&
            At(playthrough, "ActionUnlockDoor", "TunnelEntranceDoor", 85, "LoungeDoorUnlock") &&
            At(playthrough, "ActionOpenDoor", "TunnelEntranceDoor", 85, "LoungeDoorUnlock") &&
            At(playthrough, "ActionSetProperty", "NewValue=39", 90, "Moveme") &&
            At(playthrough, "MessageMoverClosing", "Lift", 90, tolerance: 0.11) &&
            At(playthrough, "MessageMoverClosed", "Lift KeyIndex=0", 129, tolerance: 0.11) &&
            playthrough.MovementGoals.Contains("RyanHallOneAITwo -> RyanHallNodeTwo") &&
            At(playthrough, "ActionChangeLevel", "LevelName=1-medical", 210, "ToMedical"), null);
    }

    private static ExtractedActionNode Node(int reference, string action, params (string Key, object? Value)[] props) =>
        new(reference, action, props.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<int>>());

    private static bool At(TimelineSimulationReport report, string action, string summary, double time,
        string? script = null, double tolerance = 0.003) => report.Entries.Any(entry =>
            entry.ActionClass == action && (script is null || entry.ScriptLabel == script) &&
            Math.Abs(entry.TimeSeconds - time) <= tolerance && Has(entry.Summary, summary));

    private static bool Has(string value, string part) => value.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static void PrintReport(string map, string range, TimelineSimulationReport report,
        Func<TimelineEntry, bool> include)
    {
        Console.WriteLine($"  WAVE4_TIMELINE {map} {range} dispatched={report.TotalDispatchedActions} " +
            $"unimplemented={report.UnimplementedActions} movementLocked={report.FinalPlayerMovementLocked}");
        Print("movers", report.MovedMovers);
        Print("animations", report.PlayedAnimations);
        Print("effects", report.PlayedEffects);
        Print("sounds", report.PlayedSounds);
        Print("spawns", report.SpawnedAi);
        Print("goals", report.MovementGoals);
        Print("doors", report.UnlockedOrOpenedDoors);
        foreach (var entry in report.Entries.Where(include))
            Console.WriteLine(FormattableString.Invariant(
                $"  WAVE4_TIMELINE {map} t={entry.TimeSeconds:F3}s {entry.ScriptLabel ?? "world"} {entry.ActionClass} {entry.Summary}"));

        void Print(string label, IReadOnlyList<string> values) =>
            Console.WriteLine($"  WAVE4_TIMELINE {map} {label}={values.Count} {string.Join(" | ", values)}");
    }
}
