using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave5EncounterTimelineTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckVisibilityActions(check);
    }

    private static void CheckVisibilityActions(Action<string, bool, string?> check)
    {
        var graph = new ScriptGraphData(
            [new(1, "Script1", "Startup", true, "MessageLevelStarted", "Fixture", null, [101, 102, 103, 104, 105, 106])],
            [
                Node(101, "ActionHideOrShowActor", ("Target", "Spawned")),
                Node(102, "ActionHideOrShowActor", ("ActorRef", 31), ("HideActor", true)),
                Node(103, "ActionHideOrShowActor", ("ActorRef", 31), ("HideActor", false), ("bHide", true)),
                Node(104, "ActionDestroyActor", ("Target", "Spawned")),
                Node(105, "ActionToggleSecurityCameraSpotlight", ("CameraLabel", "Camera"), ("SpotlightOn", true)),
                Node(106, "ActionToggleSecurityCameraSpotlight", ("CameraLabel", "Camera"))
            ]);
        var effects = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(),
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(),
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>());
        var simulator = new LevelTimelineSimulator(graph, [], effects,
            new Dictionary<string, List<int>> { ["Prop"] = [31] }, "Fixture");
        var report = simulator.Simulate(0);

        check("wave5_visibility_tracks_native_default_explicit_values_and_reference_targets",
            report.HiddenOrShownActors.SequenceEqual([new("Spawned", true), new("Prop", true), new("Prop", false)]), null);
        check("wave5_destroy_and_spotlight_changes_are_tracked_in_order",
            report.DestroyedActors.SequenceEqual(["Spawned"]) &&
            report.CameraSpotlights.SequenceEqual([new("Camera", true), new("Camera", false)]) &&
            report.UnimplementedActions == 0, null);
        var legacy = new TimelineSimulationReport([], [], [], [], [], [], [], [], false, 0, 0);
        check("wave5_existing_timeline_report_constructor_defaults_to_empty_changes",
            legacy.HiddenOrShownActors.Count == 0 && legacy.DestroyedActors.Count == 0 && legacy.CameraSpotlights.Count == 0,
            null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string maps = Path.Combine(root, "Content", "Maps");

        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        foreach (string name in new[] { "1-Welcome", "1-Medical", "4-Recreation" })
        {
            string path = Path.Combine(maps, name + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave5_real_encounter_{name}", false, "Original map missing");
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
            var simulator = LevelTimelineSimulator.FromPackage(package, ScriptableMoverReader.Read(package, defaults),
                EffectsCatalogReader.Read(package), actors, defaults);
            switch (name)
            {
                case "1-Welcome":
                    CheckWelcome(simulator, check);
                    break;
                case "1-Medical":
                    CheckMedical(simulator, check);
                    break;
                case "4-Recreation":
                    CheckRecreation(simulator, check);
                    break;
            }
        }
    }

    private static void CheckWelcome(LevelTimelineSimulator simulator, Action<string, bool, string?> check)
    {
        ScheduledTimelineEvent[] events =
        [
            new(72, "MessagePlayerUsedObject", "Wel_RadioPickup"),
            new(80, "MessageTriggerVolumeEnter", "Bathysphere_SpawnBotsTV")
        ];
        var report = simulator.Simulate(95, injectedEvents: events);
        PrintMetrics("1-Welcome", report);

        check("wave5_real_welcome_bathysphere_rise_fight_and_shake",
            At(report, 0, "BathySphereRiseScript", "ActionSendTriggerMessage", "BathySphereRiseScript") &&
            At(report, 15, null, "MessageMoverOpened", "BathysphereMover KeyIndex=1") &&
            report.MovedMovers.Any(mover => mover.StartsWith("BathysphereMover ", StringComparison.Ordinal) &&
                Has(mover, "net XYZ 0.00, +6.16, 0.00 m")) &&
            At(report, 9, "Bathysphere_FightScript", "ActionPlayAnimation", "CS_CharlieDeathVictim") &&
            At(report, 9, "Bathysphere_FightScript", "ActionPlayAnimation", "CS_CharlieDeathKiller") &&
            At(report, 50.24, "BathyshpereShakeScript", "ActionPlayAnimation", "WelcomeBat_Shake") &&
            At(report, 50.24, null, "ActionDestroyActor", "WelcomeToastyCharlie0") &&
            report.PlayedAnimations.Contains("WelcomeBat -> WelcomeBat_Shake") &&
            report.DestroyedActors.Contains("WelcomeToastyCharlie0"), null);

        check("wave5_real_welcome_radio_drop_jump_and_hud",
            At(report, 61.24, "BathyshpereShakeScript", "ActionPlayAnimation", "TargetLabel=IntWires ", "InteriorWires_Anim") &&
            At(report, 61.24, "BathyshpereShakeScript", "ActionPlayAnimation", "TargetLabel=IntWires2 ", "InteriorWires_Anim") &&
            At(report, 68.24, "BathyshpereShakeScript", "ActionPlayAnimation", "RadioAnim_Fall") &&
            report.PlayedAnimations.Contains("wel_radioanim0 -> RadioAnim_Fall") &&
            At(report, 70.24, "CCJumper", "ActionSpawnAI", "WelcomeCrawlerBathysphereJumper") &&
            At(report, 70.24, "CCJumper", "ActionPlayAnimation", "CS_CharlieDeathJumpBathy") &&
            report.PlayedAnimations.Contains("WelcomeCrawlerBathysphereJumper -> CS_CharlieDeathJumpBathy") &&
            At(report, 70.24, "PickUpRadioScript", "ActionDisablePlayerMovement", "DisableMovement=False") &&
            At(report, 70.24, "PickUpRadioScript", "ActionSetHUDDisplayState", "EnableHUD=True") &&
            At(report, 70.74, "BathyshpereShakeScript", "ActionHideOrShowActor", "Wel_RadioPickup", "HideActor=False") &&
            report.HiddenOrShownActors.Contains(new("Wel_RadioPickup", false)), null);

        (double Time, string Target)[] shutters = [(72.35, "Shutter"), (74.35, "ShutterB"),
            (76.35, "ShutterC"), (78.35, "ShutterE")];
        check("wave5_real_welcome_radio_use_opens_door_shutters_and_hides_ambusher",
            At(report, 72, null, "MessagePlayerUsedObject", "Wel_RadioPickup") &&
            At(report, 72.1, "gotradioNew", "ActionDestroyActor", "Wel_RadioPickup") &&
            At(report, 72.35, "BathysphereOpenDoorScript", "ActionPlayAnimation", "WelBatDoor_Anim") &&
            report.PlayedAnimations.Contains("Wel_BatDoor -> WelBatDoor_Anim") &&
            shutters.All(shutter => At(report, shutter.Time, "OpenShutters", "ActionPlayAnimation",
                $"TargetLabel={shutter.Target} ", "AnimatedShutter_Opening")) &&
            At(report, 72.35, "CCAmbusher", "ActionSpawnAI", "WelcomeCrawlerAmbusher") &&
            At(report, 72.35, "CCAmbusher", "ActionHideOrShowActor", "WelcomeCrawlerAmbusher") &&
            report.HiddenOrShownActors.FirstOrDefault(change => change.ActorLabel == "WelcomeCrawlerAmbusher") is { Hidden: true },
            null);

        check("wave5_real_welcome_second_encounter_reveals_spotlights_and_destroys_ambusher",
            At(report, 80, null, "MessageTriggerVolumeEnter", "Bathysphere_SpawnBotsTV") &&
            At(report, 81, "StartCCAmbushScript", "ActionGiveItemsToPlayer", "Med_At_SmileCamera") &&
            At(report, 81.75, "StartCCAmbushScript", "ActionPlayEffect", "EffectTag=1_RoseAmbush") &&
            At(report, 81.75, "HiddenThug2", "ActionAssignNextSecurityBotSpawnLocation", "BathysphereBotSpawnMarker") &&
            At(report, 82.1, "HiddenThug2", "ActionPlayAnimation", "CR_S_WelcomeAmbush") &&
            report.PlayedAnimations.Contains("WelcomeCrawlerAmbusher -> CR_S_WelcomeAmbush") &&
            At(report, 82.15, "HiddenThug2", "ActionHideOrShowActor", "WelcomeCrawlerAmbusher", "HideActor=False") &&
            report.HiddenOrShownActors.LastOrDefault(change => change.ActorLabel == "WelcomeCrawlerAmbusher") is { Hidden: false } &&
            At(report, 83.95, "HiddenThug2", "ActionToggleSecurityCameraSpotlight", "BathysphereCamera", "SpotlightOn=True") &&
            report.CameraSpotlights.Contains(new("BathysphereCamera", true)) &&
            At(report, 91.05, "HiddenThug2", "ActionDestroyActor", "WelcomeCrawlerAmbusher") &&
            report.DestroyedActors.Contains("WelcomeCrawlerAmbusher") &&
            At(report, 91.3, "Bathysphere_AmbusherDied", "ActionDisableOrEnableConcept", "ConceptName=GetWrench", "Enable=True"),
            null);

        // The native ambusher-death script waits eight seconds before lighting the wrench pickup.
        var afterWrenchCue = simulator.Simulate(100, injectedEvents: events);
        check("wave5_real_welcome_wrench_pickup_cue_follows_native_delay",
            !report.Entries.Any(entry => entry.ScriptLabel == "Bathysphere_AmbusherDied" &&
                Has(entry.Summary, "WrenchPickup0")) &&
            At(afterWrenchCue, 99.3, "Bathysphere_AmbusherDied", "ActionSetProperty",
                "Object=WrenchPickup0", "Property=bShowHudElements", "NewValue=true") &&
            At(afterWrenchCue, 99.3, "Bathysphere_AmbusherDied", "ActionPlayEffect", "QuestLightOn", "WrenchPickup0") &&
            afterWrenchCue.UnimplementedActions == 0, $"dispatched through 100s={afterWrenchCue.TotalDispatchedActions}");

        check("wave5_real_welcome_95_second_replay_is_deterministic_and_implemented",
            report.UnimplementedActions == 0 && !report.FinalPlayerMovementLocked &&
            report.Entries.All(entry => entry.TimeSeconds is >= 0 and <= 95) &&
            SameReport(report, simulator.Simulate(95, injectedEvents: events)),
            $"dispatched={report.TotalDispatchedActions}, unimplemented={report.UnimplementedActions}, " +
            $"entries={report.Entries.Count}, animations={report.PlayedAnimations.Count}, spawns={report.SpawnedAi.Count}");
    }

    private static void CheckMedical(LevelTimelineSimulator simulator, Action<string, bool, string?> check)
    {
        var report = simulator.Simulate(12, injectedEvents:
        [
            new(1, "MessageTriggerVolumeEnter", "SteinmanLightsTV"),
            new(2, "MessageTriggerVolumeEnter", "SteinmanEventTV")
        ]);
        PrintMetrics("1-Medical", report);
        check("wave5_real_medical_steinman_and_patient_clips_follow_trigger_sequence",
            report.UnimplementedActions == 0 &&
            At(report, 0.5, "LoadRoomDoor", "ActionPlayAnimation", "Animation=LoadRoomDoor_OPEN ") &&
            At(report, 5.5, "LoadRoomDoor", "ActionPlayAnimation", "Animation=LoadRoomDoor_OPENED") &&
            At(report, 1, "SteinmanSpawnScript", "ActionSpawnAI", "SpawnLocationLabel=SteinmanSpawnMarker") &&
            report.SpawnedAi.Contains("SteinmanSpawnMarker -> Steinman") &&
            At(report, 1, "SteinmanSpawnScript", "ActionPlayAnimation", "CS_Steinman_V01") &&
            At(report, 1, "SteinmanSpawnScript", "ActionPlayAnimation", "CS_Steinman_VictimLOOP") &&
            At(report, 2, "SteinmanEventScript", "ActionPlayAnimation", "CS_Steinman_V02") &&
            At(report, 2, "SteinmanEventScript", "ActionPlayAnimation", "CS_Steinman_Victim") &&
            report.PlayedAnimations.Contains("SteinmanPatient -> CS_Steinman_Victim") &&
            At(report, 7, "SteinmanEventScript", "ActionPostMovementGoal", "SteinmanStartingPathnode") &&
            At(report, 8, "SteinmanEventScript", "ActionAttackTarget", "AILabel=Steinman", "TargetLabel=Player") &&
            At(report, 8, "SteinmanEventScript", "ActionHideOrShowActor", "DrippingBlood") &&
            report.HiddenOrShownActors.Contains(new("DrippingBlood", true)), null);
    }

    private static void CheckRecreation(LevelTimelineSimulator simulator, Action<string, bool, string?> check)
    {
        var report = simulator.Simulate(8, injectedEvents:
        [
            new(1, "Message", "StatueNotInPlayerViewTrigger3"),
            new(2, "Message", "StatueInPlayerViewTrigger3")
        ]);
        PrintMetrics("4-Recreation", report);
        check("wave5_real_recreation_statue_spawns_changes_pose_and_attacks",
            At(report, 1, "StatueSpawn3", "ActionSpawnAI", "SpawnedAILabel=StatueCrawler3") &&
            report.SpawnedAi.Contains("Statue3Marker -> StatueCrawler3") &&
            At(report, 1, "StatueSpawn3", "ActionPlayAnimation", "TargetLabel=StatueCrawler3", "Animation=Ballet_Pose_C") &&
            At(report, 1, "StatueSpawn3", "ActionSetProperty", "Object=StatueAttack3", "Property=enabled", "NewValue=True") &&
            At(report, 2.25, "StatueAttack3", "ActionPlayAnimation", "TargetLabel=StatueCrawler3", "Animation=Ballet_Pose_CtoAgg") &&
            At(report, 7.25, "StatueAttack3", "ActionAttackTarget", "AILabel=StatueCrawler3", "TargetLabel=Player"), null);
    }

    private static ExtractedActionNode Node(int id, string action, params (string Key, object? Value)[] args) =>
        new(id, action, args.ToDictionary(arg => arg.Key, arg => arg.Value, StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<int>>());

    private static bool At(TimelineSimulationReport report, double time, string? script, string action,
        params string[] summaryParts) => report.Entries.Any(entry => Math.Abs(entry.TimeSeconds - time) <= 0.003 &&
            (script is null || entry.ScriptLabel == script) && entry.ActionClass == action &&
            summaryParts.All(part => Has(entry.Summary, part)));

    private static void PrintMetrics(string map, TimelineSimulationReport report) =>
        Console.WriteLine($"  WAVE5_TIMELINE {map} dispatched={report.TotalDispatchedActions} " +
            $"unimplemented={report.UnimplementedActions} entries={report.Entries.Count} " +
            $"animations={report.PlayedAnimations.Count} spawns={report.SpawnedAi.Count}");

    private static bool SameReport(TimelineSimulationReport first, TimelineSimulationReport second) =>
        JsonSerializer.Serialize(first) == JsonSerializer.Serialize(second);

    private static bool Has(string value, string part) => value.Contains(part, StringComparison.OrdinalIgnoreCase);
}
