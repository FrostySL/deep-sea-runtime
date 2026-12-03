using System.Numerics;
using System.Text;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class CutsceneScriptTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        void Assert(string name, bool result) => check(name, result, null);

        CheckBlocking(Assert);
        CheckMessagesAndFacts(Assert);
        CheckComparisons(Assert);
        CheckWorldActions(Assert);
        CheckHandTiming(Assert);
        CheckResolvedProperties(Assert);
        CheckDirector(Assert);
        CheckLocalizationAndMovies(Assert);
    }

    private static void CheckBlocking(Action<string, bool> check)
    {
        var host = new Host();
        var runtime = new LevelScriptRuntime(
            [Script(1, "Parent", [101, 102]), Script(2, "Child", [103, 104, 105, 106])],
            [
                Node(101, "ActionBlockingExecuteScript", Args(("targetScript", "Child"))),
                Node(102, "ActionOpenDoor"),
                Node(103, "ActionBlockingExecuteScript", Args(("targetScript", 1))),
                Node(104, "ActionWait", Args(("Seconds", 0.5))),
                Node(105, "ActionExitScript"),
                Node(106, "ActionCloseDoor")
            ], host);

        runtime.StartScript(1);
        runtime.Advance(0.25);
        check("cutscene_blocking_waits_for_child", host.Requests.Count == 0 && !runtime.StartScript(1));
        runtime.Advance(0.25);
        check("cutscene_blocking_cycle_and_exit_release_parent_once",
            host.Requests.Select(request => request.ActionRef).SequenceEqual([102]) &&
            host.Requests[0].TimeSeconds == 0.5);

        host.Requests.Clear();
        runtime = new LevelScriptRuntime(
            [Script(1, "Parent", [101, 102]), Script(2, "Child", [104, 106], message: "MessageChild")],
            [
                Node(101, "ActionBlockingExecuteScript", Args(("targetScript", 2))),
                Node(102, "ActionOpenDoor"),
                Node(104, "ActionWait", Args(("Seconds", 0.5))),
                Node(106, "ActionCloseDoor")
            ], host);
        runtime.PublishMessage("MessageChild", "Fixture");
        runtime.PublishMessage("MessageChild", "Fixture");
        runtime.StartScript(1);
        runtime.Advance(0.5);
        check("cutscene_blocking_joins_active_run_only",
            host.Requests.Select(request => request.ActionRef).SequenceEqual([106, 102]));
        runtime.Advance(0.5);
        check("cutscene_blocking_queued_runs_are_independent",
            host.Requests.Select(request => request.ActionRef).SequenceEqual([106, 102, 106]));
    }

    private static void CheckMessagesAndFacts(Action<string, bool> check)
    {
        var host = new Host();
        ScriptActionNode[] nodes =
        [
            Node(101, "ActionAssertFact", Args(("Slot1", "Relay"), ("Slot2", "Ready"))),
            Node(102, "ActionTestFact", Args(("Slot1", "relay"), ("Slot2", "READY"), ("ResultVariable", "ready"))),
            Node(103, "ActionGetLevelLabel", Args(("lhs", "level"))),
            Node(104, "ActionWait", Args(("Seconds", 0.5))),
            Node(105, "ActionGetMessageValue", Args(("Property", "payload"), ("lhs", "seen"))),
            Node(106, "ActionGetMessageValue", Args(("Property", "SourceRef"), ("lhs", "source"))),
            Node(107, "ActionRetractFact", Args(("Slot1", "RELAY"), ("Slot2", "ready"))),
            Node(108, "ActionTestFact", Args(("Slot1", "Relay"), ("Slot2", "Ready"), ("ResultVariable", "retracted"))),
            Node(109, "ActionVariableIncrement", Args(("Target", "loads"))),
            Node(110, "ActionBlockingExecuteScript", Args(("targetScript", "Observer"))),
            Node(111, "ActionVariableIncrement", Args(("Target", "nativeLoads")))
        ];
        ScriptDefinition[] scripts =
        [
            Script(1, "Startup", [101, 102, 103, 109], message: "MessageLevelLoaded"),
            Script(2, "Listener", [104, 110], message: "MessageFixture"),
            Script(3, "Reset", [107, 108]),
            Script(4, "Observer", [105, 106]),
            Script(5, "Disabled", [109], message: "MessageLevelLoaded", enabled: false),
            Script(6, "NativeStartup", [111], message: "MessageLevelStarted")
        ];
        var runtime = new LevelScriptRuntime(scripts, nodes, host, "FixtureBay");
        runtime.PublishLevelLoaded();
        runtime.PublishLevelLoaded();
        check("cutscene_level_loaded_once_for_enabled_listeners",
            Equals(runtime.Globals.GetValueOrDefault("level"), "FixtureBay") &&
            Equals(runtime.Globals.GetValueOrDefault("loads"), 1) &&
            Equals(runtime.Globals.GetValueOrDefault("nativeLoads"), 1));
        check("cutscene_assert_and_test_fact", Equals(runtime.Globals.GetValueOrDefault("ready"), true) &&
            runtime.HasFact("Relay", "Ready"));

        var fields = Args(("Payload", "First"));
        runtime.PublishMessage("MessageFixture", "Fixture", 41, fields);
        fields["Payload"] = "Second";
        runtime.PublishMessage("MessageFixture", "Fixture", 42, fields);
        fields["Payload"] = "Changed";
        runtime.Advance(0.5);
        check("cutscene_message_context_survives_wait_and_child",
            Equals(runtime.Globals.GetValueOrDefault("seen"), "First") &&
            Equals(runtime.Globals.GetValueOrDefault("source"), 41));
        runtime.Advance(0.5);
        check("cutscene_queued_message_uses_own_fields",
            Equals(runtime.Globals.GetValueOrDefault("seen"), "Second") &&
            Equals(runtime.Globals.GetValueOrDefault("source"), 42));

        string saved = JsonSerializer.Serialize(runtime.CaptureSnapshot());
        runtime = new LevelScriptRuntime(scripts, nodes, host);
        runtime.RestoreSnapshot(JsonSerializer.Deserialize<ScriptRuntimeSnapshot>(saved)!);
        check("cutscene_fact_survives_json_snapshot", runtime.HasFact("relay", "READY"));
        runtime.StartScript(3);
        check("cutscene_retract_and_test_fact", Equals(runtime.Globals.GetValueOrDefault("retracted"), false) &&
            !runtime.HasFact("Relay", "Ready"));
        runtime.PublishLevelLoaded();
        check("cutscene_restored_scalar_globals_keep_their_types",
            Equals(runtime.Globals.GetValueOrDefault("loads"), 2));
        runtime.RestoreSnapshot(JsonSerializer.Deserialize<ScriptRuntimeSnapshot>(
            """{"TimeSeconds":0,"Globals":{},"EnabledScripts":{},"ReactedActors":[]}""")!);
        check("cutscene_legacy_snapshot_allows_missing_facts", runtime.CaptureSnapshot().Facts is { Count: 0 });
    }

    private static void CheckHandTiming(Action<string, bool> check)
    {
        var director = new CutsceneDirector(getHandClipDuration: clip => clip == "FixtureHands" ? 14f : null);
        ActiveSequenceActor? sequence = null;
        director.SequenceStarted += actor => sequence = actor;
        var parameters = Args(("HandAnimation", "FixtureHands"), ("AnimationRate", 2f),
            ("WaitForAnimationToFinish", true));
        var request = Request("ActionPlayScriptedHandAnimation", parameters);
        director.HandleWorldAction(request);
        check("cutscene_hand_metadata_sets_source_duration_and_rate_adjusted_deadline",
            sequence?.SourceDurationSeconds == 14f && director.GetExpectedHandActionDuration(request) == 7);

        var host = new Host { ExpectedDuration = director.GetExpectedHandActionDuration };
        var runtime = new LevelScriptRuntime([Script(1, "Fixture", [101, 102])],
            [Node(101, "ActionPlayScriptedHandAnimation", parameters), Node(102, "ActionOpenDoor")], host);
        runtime.StartScript(1);
        runtime.Advance(6);
        bool heldBeyondDefaultTimeout = host.Requests.Count == 1;
        host.CompletedAction = 101;
        runtime.Advance(0.1);
        check("cutscene_hand_wait_observes_completion_beyond_generic_timeout",
            heldBeyondDefaultTimeout && host.Requests.Count == 2);

        var limited = Args(("HandAnimation", "FixtureHands"), ("WaitForAnimationToFinish", true),
            ("TimeoutSeconds", 1.0));
        host.CompletedAction = null;
        host.Requests.Clear();
        runtime = new LevelScriptRuntime([Script(1, "Fixture", [101, 102])],
            [Node(101, "ActionPlayScriptedHandAnimation", limited), Node(102, "ActionOpenDoor")], host);
        runtime.StartScript(1);
        runtime.Advance(1.1);
        check("cutscene_hand_wait_preserves_explicit_timeout", host.Requests.Count == 2);

        director.HandleWorldAction(Request("ActionStartScriptedHandAnimationSequence", Args()));
        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("InputContext", "Fixture"))));
        director.HandleWorldAction(Request("ActionEnableOrDisableLevelSaving", Args(("DisableLevelSaving", false))));
        bool protectedDuringSequence = director.IsQuickSaveBlocked;
        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("InputContext", "Fixture"), ("Set", false))));
        check("cutscene_hand_quicksave_waits_for_input_release_when_save_cue_fires_early",
            protectedDuringSequence && !director.IsQuickSaveBlocked);
    }

    private static void CheckComparisons(Action<string, bool> check)
    {
        (object Left, object Op, object Right)[] comparisons =
        [
            (2, (byte)0, 12), (2, "<=", 2), (2, "==", 2.0), (true, "!=", false),
            (2, ">=", 2), ("12.5", ">", "2.5"), ("B", ">", "A"), ("B", "!=", "A")
        ];
        var nodes = new List<ScriptActionNode>();
        var roots = new List<int>();
        for (int i = 0; i < comparisons.Length; i++)
        {
            var (left, op, right) = comparisons[i];
            int reference = 200 + i * 4;
            roots.Add(reference);
            roots.Add(reference + 2);
            nodes.Add(Node(reference, "ActionVariableAssign", Args(("lhs", "value"), ("rhs", left))));
            nodes.Add(Node(reference + 1, "BooleanStatement", Args(("lhs", "value"), ("logicOp", op), ("rhs", right))));
            nodes.Add(Node(reference + 2, "ActionIf", arrays: Refs(("testsOr", [reference + 1]), ("trueActions", [reference + 3]))));
            nodes.Add(Node(reference + 3, "ActionVariableIncrement", Args(("Target", "matched"))));
        }
        roots.AddRange([241, 243, 245]);
        nodes.Add(Node(240, "FactStatement", Args(("Slot1", "Absent"))));
        nodes.Add(Node(241, "ActionIf", arrays: Refs(("testsOr", [242]), ("trueActions", [244]))));
        nodes.Add(Node(242, "NotStatement", Args(("Statement", 240))));
        nodes.Add(Node(243, "ActionIf", arrays: Refs(("testsOr", [246]), ("trueActions", [244]))));
        nodes.Add(Node(244, "ActionVariableIncrement", Args(("Target", "matched"))));
        nodes.Add(Node(245, "ActionIf", arrays: Refs(("testsOr", [242]), ("trueActions", [245, 247]))));
        nodes.Add(Node(246, "NotStatement", Args(("Statement", 246))));
        nodes.Add(Node(247, "ActionVariableIncrement", Args(("Target", "afterCycle"))));
        var runtime = new LevelScriptRuntime([Script(1, "Compare", roots)], nodes, new Host());
        runtime.StartScript(1);
        check("cutscene_numeric_string_and_boolean_comparisons",
            Equals(runtime.Globals.GetValueOrDefault("matched"), comparisons.Length + 1));
        check("cutscene_action_branch_cycle_keeps_subsequent_steps",
            Equals(runtime.Globals.GetValueOrDefault("afterCycle"), 1));
    }

    private static void CheckWorldActions(Action<string, bool> check)
    {
        var host = new Host { InventoryCount = 3 };
        host.ActorRefs["SignalLamp"] = [10, 11];
        host.ActorRefs["FixtureSpeaker"] = [12];
        var runtime = new LevelScriptRuntime([Script(1, "World", [101, 102, 103, 104, 105])],
            [
                Node(101, "ActionPlayEffect", Args(("ActorLabel", "SignalLamp"), ("ActorRef", 11)),
                    Refs(("TargetActors", [13, 0, 10]))),
                Node(102, "ActionGetNumItemsInPlayersInventory", Args(("ItemClass_Name", "Fixture.Tools"), ("lhs", "inventory"))),
                Node(103, "ActionWaitForGoal", Args(("Target", "FixtureSpeaker"), ("TimeOut", 0.5f))),
                Node(104, "ActionWaitForQuestLogToFinish", Args(("TimeoutSeconds", 0.25))),
                Node(105, "ActionChangeLevel")
            ], host);
        runtime.StartScript(1);
        check("cutscene_world_targets_resolve_and_deduplicate",
            host.Requests[0].TargetActorRefs.ToHashSet().SetEquals([10, 11, 13]) &&
            host.Requests[1].TargetActorRefs.SequenceEqual([12]) &&
            Equals(runtime.Globals.GetValueOrDefault("inventory"), 3) && host.RequestedItemClass == "Fixture.Tools");
        runtime.Advance(0.25);
        check("cutscene_world_wait_stays_pending", host.Requests.Count == 2);
        host.CompletedAction = 103;
        runtime.Advance(0.1);
        check("cutscene_world_wait_observes_host_completion",
            host.Requests.Count == 3 && host.Requests[^1].ActionRef == 104 && host.Requests[^1].TimeSeconds < 0.5);
        runtime.Advance(0.3);
        check("cutscene_world_wait_times_out", host.Requests.Count == 4 && host.Requests[^1].ActionRef == 105);
    }

    private static void CheckResolvedProperties(Action<string, bool> check)
    {
        var host = new Host();
        host.ActorRefs["ResolvedLamp"] = [14];
        var runtime = new LevelScriptRuntime([Script(1, "Listener", [101, 102, 103, 104], message: "MessageFixture")],
            [
                Node(101, "ActionVariableAssign", Args(("lhs", "saved"))) with
                    { Bindings = [new("rhs", ActionRef: 110)] },
                Node(102, "ActionPlayEffect") with { Bindings = [new("ActorLabel", Variable: "saved")] },
                Node(103, "ActionAssertFact", Args(("Slot1", "Ready"))),
                Node(104, "ActionIf", arrays: Refs(("testsOr", [113]), ("trueActions", [105]))),
                Node(105, "ActionVariableIncrement", Args(("Target", "boundBranch"))),
                Node(110, "ActionGetMessageValue", Args(("Property", "Device"))) with
                    { Bindings = [new("Property", Variable: "Device")] },
                Node(111, "ActionTestFact", Args(("Slot1", "Missing"))),
                Node(112, "NotStatement") with { Bindings = [new("rhs", ActionRef: 111)] },
                Node(113, "AndStatement") with { Bindings = [new("lhs", ActionRef: 112), new("rhs", ActionRef: 114)] },
                Node(114, "BooleanStatement", Args(("rhs", "Wrong"), ("logicOp", (byte)3))) with
                    { Bindings = [new("lhs", ActionRef: 115)] },
                Node(115, "ActionGetLevelLabel")
            ], host, "Fixture");
        runtime.PublishMessage("MessageFixture", "Fixture", fields: Args(("device", "ResolvedLamp")));
        check("cutscene_value_bindings_feed_assignment_and_world_targets",
            Equals(runtime.Globals.GetValueOrDefault("saved"), "ResolvedLamp") &&
            host.Requests.Count == 1 && host.Requests[0].TargetActorRefs.SequenceEqual([14]));
        check("cutscene_value_bindings_feed_nested_boolean_branches",
            Equals(runtime.Globals.GetValueOrDefault("boundBranch"), 1));
    }

    private static void CheckDirector(Action<string, bool> check)
    {
        var director = new CutsceneDirector();
        var inhibit = Request("ActionEnableOrDisableLevelSaving", Args(("DisableLevelSaving", true)));
        var permit = Request("ActionEnableOrDisableLevelSaving", Args());
        bool disabled = director.HandleWorldAction(inhibit) && director.IsLevelSavingDisabled;
        check("cutscene_saving_follows_authored_disable_and_release",
            disabled && director.HandleWorldAction(permit) && !director.IsLevelSavingDisabled);
        director.HandleWorldAction(inhibit);
        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("Context", "Dialogue"), ("Set", true))));
        director.ResetPlayerRestrictions();
        check("ordinary_load_clears_previous_cutscene_input_and_saving_restrictions",
            !director.IsPlayerInputLocked && !director.IsLevelSavingDisabled);
        director.HandleWorldAction(Request("ActionCinematicFadeView", Args(("fadeAlphaEnd", 0.8f),
            ("fadeStart", new UnrealColor(255, 0, 0, 255)), ("fadeEnd", new UnrealColor(0, 0, 255, 255)),
            ("Duration", 2.0), ("Letterbox", true))));
        director.Update(1);
        var hud = director.CaptureHudSnapshot();
        check("cutscene_director_fade_and_letterbox",
            MathF.Abs(hud.FadeAlpha - 0.4f) < 0.0001f && hud.IsLetterboxed && hud.FadeColor == new Vector3(0.5f, 0, 0.5f));

        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("Context", "Camera"), ("Set", true))));
        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("Context", "Dialogue"), ("Set", true))));
        director.HandleWorldAction(Request("ActionSetOrUnsetInputContext", Args(("Context", "Camera"), ("Set", false))));
        check("cutscene_director_input_contexts_are_independent", director.IsPlayerInputLocked);

        director.HandleWorldAction(Request("ActionAISpeech", Args(("Subtitle", "First fixture"), ("Duration", 0.5f))));
        director.HandleWorldAction(Request("ActionAISpeech", Args(("Subtitle", "Second fixture"), ("Duration", 1f))));
        director.HandleWorldAction(Request("ActionShowTrainingMessage", Args(("Text", "Fixture tip"), ("Duration", 0.25f))));
        director.HandleWorldAction(Request("ActionInitiateQuest", Args(("QuestKey", "FixtureObjective"), ("Text", "Fixture objective"))));
        director.HandleWorldAction(Request("ActionCompleteQuest", Args(("QuestKey", "FixtureObjective"))));
        director.Update(0.75f);
        hud = director.CaptureHudSnapshot();
        check("cutscene_director_queues_and_times_subtitles_and_training",
            hud.ActiveSubtitle is { Text: "Second fixture", RemainingSeconds: 0.75f } &&
            hud.ActiveTrainingTip is null && hud.CurrentObjective is { Completed: true, Text: "Fixture objective" });
        director.Update(0.625f);
        check("cutscene_director_subtitle_opacity_fades_out", director.ActiveSubtitle is { Opacity: 0.5f });

        var started = new List<ActiveSequenceActor>();
        var stopped = new List<ActiveSequenceActor>();
        director.SequenceStarted += started.Add;
        director.SequenceStopped += stopped.Add;
        director.HandleWorldAction(Request("ActionPlayAnimation",
            Args(("ActorLabel", "FixtureActor"), ("AnimName", "Gesture"), ("Duration", 0.5f)), [10, 11]));
        director.Update(0.25f);
        check("cutscene_director_animation_tracks_references_and_elapsed_time",
            started.Select(actor => actor.ActorRef).SequenceEqual([10, 11]) &&
            director.ActiveSequenceActors.All(actor => actor.ElapsedSeconds == 0.25f));
        director.Update(0.25f);
        check("cutscene_director_animation_reports_completion",
            stopped.Count == 2 && director.ActiveSequenceActors.Count == 0);
        director.HandleWorldAction(Request("ActionControlScriptedSequence",
            Args(("ActorLabel", "FixtureActor"), ("SequenceName", "Standby"), ("Loop", true)), [12]));
        director.HandleWorldAction(Request("ActionPlayAnimation",
            Args(("ActorLabel", "FixtureActor"), ("Animation", "AnotherGesture"), ("EndBehavior", (byte)1)), [12]));
        check("cutscene_director_ignores_stale_animation_completion",
            !director.CompleteSequence(started[^2]) && director.ActiveSequenceActors.Count == 1);
        check("cutscene_director_animation_end_behavior_loops", director.ActiveSequenceActors.Single().Loop);
        director.HandleWorldAction(inhibit);
        director.SkipActiveCutscene();
        hud = director.CaptureHudSnapshot();
        check("cutscene_director_skip_releases_input_and_clears_presentation",
            !hud.IsPlayerInputLocked && !director.IsLevelSavingDisabled && !hud.IsLetterboxed && hud.FadeAlpha == 0 &&
            hud.ActiveSubtitle is null && director.ActiveSequenceActors.Count == 0 &&
            stopped.Count == 4 && hud.FadeColor == Vector3.Zero && hud.CurrentObjective is { Completed: true });
    }

    private static void CheckLocalizationAndMovies(Action<string, bool> check)
    {
        string root = Directory.CreateTempSubdirectory("deepsea-script-tests-").FullName;
        string archive = Path.Combine(root, "Fixture.lbf");
        string config = Path.Combine(root, "Fixture.ibf");
        string map = Path.Combine(root, "Fixture_int.bsm");
        string movies = Path.Combine(root, "BinkMovies");
        string movie = Path.Combine(movies, "fixture.v2.BIK");
        try
        {
            WriteIniArchive(archive, "Fixture.int", """
                [Pack.FixtureDoor]
                FriendlyName="Fixture hatch"
                PickupMessage="A synthetic pickup"
                [Subtitles]
                FixtureSpeech="Fixture voice"
                [AudioDiary]
                FixtureDiary="Archive body"
                [Objectives]
                FixtureObjective="Fixture objective text"
                """);
            WriteIniArchive(config, "Quests.ini", """
                [FixtureObjective]
                FriendlyName=Default fixture title
                [Unsplitlabel]
                FriendlyName="A separate title."
                [BlankFixture]
                FriendlyName=""
                """);
            WriteFixturePackage(map);
            var localization = new LocalizationReader(archive, [map, Path.Combine(root, "missing.bsm")],
                new ConfigIniArchive(config));
            check("cutscene_localization_archive_indexes_qualified_and_short_keys",
                localization.ArchiveEntryCount == 5 &&
                localization.ResolveDisplayName("pack.fixturedoor") == "Fixture hatch" &&
                localization.ResolveDisplayName("Pack.FixtureDoor.PickupMessage") == "A synthetic pickup" &&
                localization.TryGetSubtitle("fixturespeech") == "Fixture voice" &&
                localization.TryGetQuestText("FixtureObjective") == "Fixture objective text");
            check("cutscene_localization_map_overlays_text_and_keeps_display_title",
                localization.MapEntryCount == 2 && localization.IndexedMapEntryCount == 2 &&
                localization.TryGetDiaryText("FixtureDiary") == "Fixture diary body" &&
                localization.TryGetDiaryText("FixtureDiary.Text") == "Fixture diary body" &&
                localization.ResolveDisplayName("FixtureDiary") == "Fixture diary title");
            check("cutscene_localization_missing_inputs_and_keys_have_fallbacks",
                new LocalizationReader(Path.Combine(root, "missing.lbf"), [archive]).ArchiveEntryCount == 0 &&
                localization.ResolveDisplayName("Pack.UnknownDevice") == "Unknown Device" &&
                localization.TryGetSubtitle("Missing") is null);

            var runtime = LevelScriptRuntime.FromPackage(new UnrealPackage(map), new Host(), "FixtureSector");
            runtime.StartScript(2);
            check("cutscene_package_adapter_reads_tagged_value_bindings",
                Equals(runtime.Globals.GetValueOrDefault("FixtureResult"), "FixtureSector"));

            Directory.CreateDirectory(movies);
            File.WriteAllBytes(movie, []);
            var director = new CutsceneDirector(localization, root);
            director.HandleWorldAction(Request("ActionInitiateQuest", Args(("QuestName", "Unsplitlabel"))));
            director.HandleWorldAction(Request("ActionCompleteQuest", Args()));
            check("cutscene_quest_config_title_preserves_id_on_completion",
                director.CurrentObjective is { Key: "Unsplitlabel", Text: "A separate title.", Completed: true });
            director.HandleWorldAction(Request("ActionInitiateQuest", Args(("QuestName", "FixtureObjective"))));
            check("cutscene_quest_localization_overrides_config_title",
                director.CurrentObjective is { Key: "FixtureObjective", Text: "Fixture objective text" });
            director.HandleWorldAction(Request("ActionInitiateQuest", Args(("QuestName", "BlankFixture"))));
            check("cutscene_quest_blank_config_title_uses_readable_key",
                director.CurrentObjective is { Key: "BlankFixture", Text: "Blank Fixture" });
            string? requested = null;
            string? cancelled = null;
            director.MovieRequested += path => requested = path;
            director.MovieCancelled += path => cancelled = path;
            bool accepted = director.HandleWorldAction(Request("ActionPlayBinkMovie", Args(("Movie", "fixture.v2"))));
            check("cutscene_director_discovers_and_requests_bink",
                accepted && CutsceneDirector.DiscoverMovies(root).SequenceEqual([movie]) &&
                requested == movie && director.CaptureHudSnapshot().PendingMoviePath == movie);
            director.SkipActiveCutscene();
            check("cutscene_director_cancels_pending_bink_on_skip", cancelled == movie && director.PendingMoviePath is null);

            director.HandleWorldAction(Request("ActionAISpeech", Args(("SpeechKey", "FixtureSpeech"))));
            check("cutscene_director_resolves_subtitle_key", director.ActiveSubtitle?.Text == "Fixture voice");
        }
        finally
        {
            File.Delete(archive);
            File.Delete(config);
            File.Delete(map);
            if (Directory.Exists(movies))
            {
                File.Delete(movie);
                Directory.Delete(movies);
            }
            Directory.Delete(root);
        }
    }

    private static void WriteIniArchive(string path, string name, string body)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((byte)(name.Length + 1));
        writer.Write(Encoding.Unicode.GetBytes(name + "\0"));
        byte[] text = Encoding.UTF8.GetBytes(body);
        writer.Write(text.Length);
        writer.Write(text);
    }

    private static void WriteFixturePackage(string path)
    {
        string[] names =
        [
            "None", "Fixture", "Class", "LocalizedDiary", "FixtureDiary", "Text", "Title", "Script",
            "FixtureScript", "Actions", "ActionVariableAssign", "FixtureAssign", "lhs", "FixtureResult",
            "resolveInfoList", "PropertyName", "rhs", "Action", "ActionGetLevelLabel", "FixtureLevelGetter"
        ];

        void Name(BinaryWriter writer, string value)
        {
            writer.Write((byte)Array.IndexOf(names, value));
            writer.Write(0);
        }

        void NameTag(BinaryWriter writer, string property, string value)
        {
            Name(writer, property);
            writer.Write((byte)0x56);
            writer.Write((byte)5);
            Name(writer, value);
        }

        void StringTag(BinaryWriter writer, string property, string value)
        {
            Name(writer, property);
            writer.Write((byte)0x5D);
            writer.Write((byte)(1 + (value.Length + 1) * 2));
            writer.Write((byte)(value.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(value + "\0"));
        }

        byte[] Payload(Action<BinaryWriter> writeTags)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(4);
            writer.Write(0);
            writeTags(writer);
            Name(writer, "None");
            return buffer.ToArray();
        }

        (string Class, string Name, byte[] Bytes)[] exports =
        [
            ("LocalizedDiary", "FixtureDiary", Payload(writer =>
            {
                StringTag(writer, "Title", "Fixture diary title");
                StringTag(writer, "Text", "Fixture diary body");
            })),
            ("Script", "FixtureScript", Payload(writer =>
            {
                Name(writer, "Actions");
                writer.Write((byte)0x19);
                writer.Write((byte)1);
                writer.Write((byte)3);
            })),
            ("ActionVariableAssign", "FixtureAssign", Payload(writer =>
            {
                NameTag(writer, "lhs", "FixtureResult");
                using var bindings = new MemoryStream();
                using var bindingWriter = new BinaryWriter(bindings);
                bindingWriter.Write((byte)1);
                NameTag(bindingWriter, "PropertyName", "rhs");
                Name(bindingWriter, "Action");
                bindingWriter.Write((byte)0x05);
                bindingWriter.Write((byte)4);
                Name(bindingWriter, "None");

                Name(writer, "resolveInfoList");
                writer.Write((byte)0x59);
                writer.Write((byte)(bindings.Length - 1));
                writer.Write(bindings.ToArray());
            })),
            ("ActionGetLevelLabel", "FixtureLevelGetter", Payload(_ => { }))
        ];

        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        const int nameOffset = 64;
        stream.Position = nameOffset;
        foreach (string name in names)
        {
            output.Write((byte)(name.Length + 1));
            output.Write(Encoding.Unicode.GetBytes(name + "\0"));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        foreach (var export in exports)
        {
            Name(output, "Fixture");
            Name(output, "Class");
            output.Write(0);
            Name(output, export.Class);
        }

        int exportOffset = (int)stream.Position;
        var offsetPositions = new long[exports.Length];
        for (int i = 0; i < exports.Length; i++)
        {
            var export = exports[i];
            output.Write((byte)(0x81 + i));
            output.Write((byte)0);
            output.Write(0);
            output.Write(0);
            Name(output, export.Name);
            output.Write(0L);
            int length = export.Bytes.Length;
            output.Write((byte)((length & 0x3F) | (length >= 64 ? 0x40 : 0)));
            if (length >= 64) output.Write((byte)(length >> 6));
            offsetPositions[i] = stream.Position;
            output.Write(new byte[3]);
            output.Write(0);
        }

        for (int i = 0; i < exports.Length; i++)
        {
            int start = (int)stream.Position;
            stream.Position = offsetPositions[i];
            output.Write((byte)((start & 0x3F) | 0x40));
            output.Write((byte)(((start >> 6) & 0x7F) | 0x80));
            output.Write((byte)(start >> 13));
            stream.Position = start;
            output.Write(exports[i].Bytes);
        }

        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Length);
        output.Write(nameOffset);
        output.Write(exports.Length);
        output.Write(exportOffset);
        output.Write(exports.Length);
        output.Write(importOffset);
    }

    public static void RunGameData(string root, Action<string, bool, string?> record)
    {
        void check(string name, bool result) => record(name, result, null);
        string contentDirectory = Path.Combine(root, "Content");
        var archive = new LocalizationReader(Path.Combine(contentDirectory, "Localizedint.lbf"));
        var mapsDirectory = Path.Combine(contentDirectory, "Maps");
        string[] localizedMaps = Directory.GetFiles(mapsDirectory, "*_int.bsm");
        var overlays = new LocalizationReader(localizedMapPaths: localizedMaps);
        int movies = CutsceneDirector.DiscoverMovies(contentDirectory).Count;
        Console.WriteLine($"  Localization metadata: LBF fields={archive.ArchiveEntryCount}, indexed={archive.IndexedArchiveEntryCount}; " +
            $"localized maps={localizedMaps.Length}, fields={overlays.MapEntryCount}, indexed={overlays.IndexedMapEntryCount}; Bink files={movies}");
        check("cutscene_local_archive_and_video_inventory", archive.IndexedArchiveEntryCount > 0 && localizedMaps.Length > 0 && movies > 0);

        var campaign = BsmLevelLoader.ScanCampaignActions(Directory.GetParent(contentDirectory)!.FullName);
        var supported = campaign.ActionClassCounts.Where(pair => LevelScriptRuntime.SupportsAction(pair.Key)).ToArray();
        int coverage = supported.Sum(pair => pair.Value);
        Console.WriteLine($"  Campaign metadata: maps={campaign.MapsScanned}, Actions={campaign.TotalActions}, " +
            $"classified={coverage} ({100.0 * coverage / Math.Max(1, campaign.TotalActions):F2}%), classes={supported.Length}/{campaign.ActionClassCounts.Count}");
        check("cutscene_campaign_action_metadata", campaign.MapsScanned == 15 && coverage > 0);

        foreach (string map in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm", "4-Recreation.bsm" })
        {
            var package = new UnrealPackage(Path.Combine(mapsDirectory, map));
            var graph = ScriptGraphReader.Extract(package);
            var runtime = LevelScriptRuntime.FromPackage(package, new Host());
            var nodes = graph.Nodes.Where(node => node.ClassName.StartsWith("Action", StringComparison.OrdinalIgnoreCase)).ToArray();
            int overlaysFound = new LocalizationReader(localizedMapPaths:
                [Path.Combine(mapsDirectory, Path.GetFileNameWithoutExtension(map) + "_int.bsm")]).MapEntryCount;
            Console.WriteLine($"  Map metadata: {map} scripts={graph.Scripts.Count}, Actions={nodes.Length}, " +
                $"classified={nodes.Count(node => LevelScriptRuntime.SupportsAction(node.ClassName))}, localized fields={overlaysFound}");
            check("cutscene_local_graph_" + Path.GetFileNameWithoutExtension(map),
                graph.Scripts.Count > 0 && nodes.Length > 0 && runtime.EnabledScripts.Count == graph.Scripts.Count);
        }
    }

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] values) =>
        values.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, IReadOnlyList<int>> Refs(params (string Key, int[] Values)[] values) =>
        values.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<int>)pair.Values, StringComparer.OrdinalIgnoreCase);

    private static ScriptActionNode Node(int reference, string name, Dictionary<string, object?>? args = null,
        Dictionary<string, IReadOnlyList<int>>? arrays = null) =>
        new(reference, name, args ?? Args(), arrays ?? Refs());

    private static ScriptDefinition Script(int reference, string label, IReadOnlyList<int> actions,
        string? message = null, bool enabled = true) =>
        new(reference, label, enabled, message, null, null, actions);

    private static WorldActionRequest Request(string action, Dictionary<string, object?> args, int[]? targets = null) =>
        new(0, 1, 1, action, args, targets ?? []);

    private sealed class Host : IScriptWorldHost
    {
        public Dictionary<string, IReadOnlyList<int>> ActorRefs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<WorldActionRequest> Requests { get; } = [];
        public int? CompletedAction { get; set; }
        public Func<WorldActionRequest, double?>? ExpectedDuration { get; init; }
        public int InventoryCount { get; init; }
        public string? RequestedItemClass { get; private set; }

        public IReadOnlyList<int> ResolveActorsByLabel(string label) => ActorRefs.GetValueOrDefault(label) ?? [];
        public void OnWorldAction(WorldActionRequest request) => Requests.Add(request);
        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) { }
        public bool IsWorldActionComplete(WorldActionRequest request) => request.ActionRef == CompletedAction;
        public double? GetExpectedWorldActionDuration(WorldActionRequest request) => ExpectedDuration?.Invoke(request);
        public int GetPlayerInventoryCount(string itemClass)
        {
            RequestedItemClass = itemClass;
            return InventoryCount;
        }
    }
}
