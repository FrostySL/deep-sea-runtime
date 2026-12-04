using System.Numerics;
using System.Text.Json;
using DeepSea.Core;

namespace DeepSea.Tests;

public static class Wave6PlaytestRunnerTests
{
    private const float TickSeconds = 0.125f;
    private const string HappyPathScript = """
        {
          "script_name": "Synthetic playtest",
          "MapName": "Training fixture",
          "max_duration_seconds": 15,
          "sample_interval_seconds": 0.5,
          "Steps": [
            { "Kind": "WAIT_UNTIL_UNLOCKED", "TimeoutSeconds": 2 },
            { "kind": "move_to", "target": "Marker", "crouch": true, "tolerance_meters": 0.25, "timeout_seconds": 4 },
            { "kind": "look_at", "YawDegrees": 30, "pitch_degrees": -15, "duration_seconds": 0.25 },
            { "kind": "interact", "target": "Panel", "repeat_count": 2, "interval_seconds": 0.25 },
            { "kind": "attack", "target": "Enemy", "until_target_gone": true, "interval_seconds": 0.5, "timeout_seconds": 3 },
            { "kind": "swap_hand", "hand": "plasmid" },
            { "kind": "cast_plasmid", "target": "Panel" },
            { "kind": "wait_until_event", "event_type": "PanelActivated", "target": "Panel", "contains": "charged", "timeout_seconds": 2 },
            { "kind": "capture_checkpoint", "label": "Finished", "assert_has_wrench": true, "assert_has_pistol": false,
              "assert_has_electro_bolt": true, "assert_movement_locked": false, "assert_door_open": "Exit", "assert_enemies_alive_max": 0 }
          ]
        }
        """;

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckJsonValidation(check);
        CheckHappyPathAndTelemetry(check);
        CheckStuckMovement(check);
        CheckTimeouts(check);
        CheckCheckpointFailure(check);
        CheckOtherCommands(check);
        CheckDeferredPlasmidCast(check);
    }

    private static void CheckJsonValidation(Action<string, bool, string?> check)
    {
        (string Name, string Json)[] invalidScripts =
        [
            ("malformed", "{"),
            ("missing_steps", "{}"),
            ("missing_kind", WithStep("""{ "seconds": 1 }""")),
            ("unknown_kind", WithStep("""{ "kind": "wander" }""")),
            ("numeric_kind", WithStep("""{ "kind": 1 }""")),
            ("missing_wait_time", WithStep("""{ "kind": "wait_seconds" }""")),
            ("missing_event_filter", WithStep("""{ "kind": "wait_until_event" }""")),
            ("missing_move_target", WithStep("""{ "kind": "move_to" }""")),
            ("incomplete_look_angles", WithStep("""{ "kind": "look_at", "yaw_degrees": 45 }""")),
            ("targetless_until_target_gone", WithStep("""{ "kind": "attack", "until_target_gone": true }""")),
            ("unknown_hand", WithStep("""{ "kind": "swap_hand", "hand": "Left" }""")),
            ("unknown_weapon", WithStep("""{ "kind": "select_weapon", "weapon": "Rifle" }""")),
            ("missing_event_sender", WithStep("""{ "kind": "inject_event", "message_class": "Message" }""")),
            ("duplicate_nested_event_field", WithStep("""
                { "kind": "inject_event", "message_class": "FixtureMessage", "sender_label": "Panel",
                  "fields": { "Payload": [{ "Value": 5, "Value": 6 }] } }
                """)),
            ("missing_checkpoint_label", WithStep("""{ "kind": "capture_checkpoint" }"""))
        ];

        foreach (var (name, json) in invalidScripts)
        {
            string? error = null;
            try
            {
                PlaytestScriptRunner.LoadFromJson(json);
            }
            catch (JsonException exception)
            {
                error = exception.Message;
            }

            check($"wave6_playtest_json_rejects_{name}", !string.IsNullOrWhiteSpace(error), error);
        }
    }

    private static void CheckHappyPathAndTelemetry(Action<string, bool, string?> check)
    {
        var host = new MockPlaytestHost { UnlockAtSeconds = 0.5f };
        var runner = PlaytestScriptRunner.LoadFromJson(HappyPathScript);
        RunToEnd(runner, host);
        var report = runner.BuildTelemetryReport();

        check("wave6_playtest_runs_all_steps_in_order", runner.IsFinished && runner.Succeeded &&
            report.Succeeded && report.StepResults.Count == 9 && report.StepResults.All(result => result.Succeeded) &&
            report.StepResults.Select(result => result.StepIndex).SequenceEqual(Enumerable.Range(0, 9)), runner.FailureReason);
        check("wave6_playtest_waits_to_move_then_crouches_to_target", host.MoveCommands.Count > 0 &&
            host.MoveCommands.All(command => command.Time >= host.UnlockAtSeconds && command.Crouch && !command.Jump &&
                command.Direction.Y == 0 && MathF.Abs(command.Direction.Length() - 1) < 0.001f) &&
            Vector3.Distance(host.Position, MockPlaytestHost.Marker) <= 0.25f && host.MoveDirection == Vector3.Zero, null);
        check("wave6_playtest_sets_look_angles_in_radians", host.LookAngles.Any(angles =>
            MathF.Abs(angles.Yaw - MathF.PI / 6) < 0.001f && MathF.Abs(angles.Pitch + MathF.PI / 12) < 0.001f), null);
        check("wave6_playtest_repeats_commands_and_stops_attacking_when_target_is_gone",
            host.Actions.Select(action => action.Name).SequenceEqual(["interact", "interact", "attack", "attack", "swap", "cast"]) &&
            host.Actions[1].Time - host.Actions[0].Time >= 0.25f && host.Actions[3].Time - host.Actions[2].Time >= 0.5f &&
            host.EnemiesAlive == 0 && host.ActiveHand == ActiveHandMode.Plasmid, null);
        check("wave6_playtest_waits_for_matching_event", host.EventQueries > 1 && host.MatchingEventObserved, null);
        check("wave6_playtest_records_checkpoint_and_periodic_samples", report.Checkpoints.SingleOrDefault() is
            { Label: "Finished", AssertionFailures.Count: 0 } checkpoint &&
            checkpoint.Observation is { HasWrench: true, HasPistol: false, HasElectroBolt: true, EnemiesAlive: 0 } &&
            report.Samples.Any(sample => sample.ElapsedSeconds == checkpoint.ElapsedSeconds) &&
            report.StepResults.FirstOrDefault(result => result.StepIndex == 1) is { } movement &&
            report.Samples.Any(sample => sample.ElapsedSeconds > movement.StartedAtSeconds && sample.ElapsedSeconds < movement.EndedAtSeconds), null);

        string scriptPath = Path.GetTempFileName();
        string telemetryPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(scriptPath, HappyPathScript);
            var replay = PlaytestScriptRunner.LoadFromFile(scriptPath);
            RunToEnd(replay, new MockPlaytestHost { UnlockAtSeconds = 0.5f });
            replay.WriteTelemetryJson(telemetryPath);
            var roundTrip = JsonSerializer.Deserialize<PlaytestTelemetryReport>(File.ReadAllText(telemetryPath));

            check("wave6_playtest_telemetry_roundtrips_with_deterministic_replay", roundTrip is
                { ScriptName: "Synthetic playtest", MapName: "Training fixture", Succeeded: true } &&
                roundTrip.FinalObservation is { } final && final.Position == host.Position && final.Position != Vector3.Zero &&
                final.ActiveHand == ActiveHandMode.Plasmid && final.Health == 83 && final.Eve == 52 &&
                JsonSerializer.Serialize(roundTrip) == JsonSerializer.Serialize(report), null);
        }
        finally
        {
            File.Delete(scriptPath);
            File.Delete(telemetryPath);
        }
    }

    private static void CheckStuckMovement(Action<string, bool, string?> check)
    {
        var runner = PlaytestScriptRunner.LoadFromJson(WithStep("""
            { "kind": "move_to", "position": { "x": 3, "y": 0, "z": 4 }, "jump_on_stuck": true,
              "max_stuck_seconds": 0.75, "timeout_seconds": 4 }
            """));
        var host = new MockPlaytestHost { UnlockAtSeconds = 1.125f, MoveSpeed = 0.1f, VerticalSpeed = 2 };
        while (host.ElapsedSeconds < 1)
            host.Tick(runner);

        check("wave6_playtest_stuck_clock_excludes_locked_time", !runner.IsFinished && runner.StuckSeconds == 0 &&
            host.MoveCommands.Count == 0, runner.FailureReason);
        RunToEnd(runner, host);

        check("wave6_playtest_stops_at_stuck_limit", runner.IsFinished && !runner.Succeeded && runner.StuckSeconds >= 0.75f &&
            runner.FailureReason?.Contains("stuck", StringComparison.OrdinalIgnoreCase) == true && host.MoveDirection == Vector3.Zero,
            runner.FailureReason);
        check("wave6_playtest_attempts_jump_after_stalled_window", host.MoveCommands.Count(command => command.Jump) == 1 &&
            host.MoveCommands.Single(command => command.Jump).Time >= host.UnlockAtSeconds + 0.5f, null);
    }

    private static void CheckTimeouts(Action<string, bool, string?> check)
    {
        foreach (var (name, maxDuration, stepTimeout) in new[] { ("step", 4, 1), ("script", 1, 4) })
        {
            var runner = PlaytestScriptRunner.LoadFromJson($$"""
                { "max_duration_seconds": {{maxDuration}}, "steps": [
                  { "kind": "wait_until_event", "event_type": "NeverObserved", "timeout_seconds": {{stepTimeout}} }
                ] }
                """);
            RunToEnd(runner, new MockPlaytestHost());
            var report = runner.BuildTelemetryReport();

            check($"wave6_playtest_enforces_{name}_timeout", runner.IsFinished && !report.Succeeded &&
                MathF.Abs(report.TotalDurationSeconds - 1) <= TickSeconds && !string.IsNullOrWhiteSpace(report.FailureReason),
                report.FailureReason);
        }
    }

    private static void CheckCheckpointFailure(Action<string, bool, string?> check)
    {
        var runner = PlaytestScriptRunner.LoadFromJson(WithStep("""
            { "kind": "capture_checkpoint", "label": "Early", "assert_has_pistol": true, "assert_door_open": "Exit" }
            """));
        RunToEnd(runner, new MockPlaytestHost());
        var report = runner.BuildTelemetryReport();

        check("wave6_playtest_checkpoint_assertion_failure_is_reported", runner.IsFinished && !runner.Succeeded &&
            !string.IsNullOrWhiteSpace(runner.FailureReason) && report.Checkpoints.SingleOrDefault() is
                { Label: "Early", Observation.HasPistol: false, AssertionFailures.Count: 2 } &&
            report.StepResults.SingleOrDefault() is { Succeeded: false }, runner.FailureReason);
    }

    private static void CheckOtherCommands(Action<string, bool, string?> check)
    {
        var runner = PlaytestScriptRunner.LoadFromJson("""
            { "steps": [
              { "kind": "wait_seconds", "seconds": 0.5 },
              { "kind": "skip_cutscene" },
              { "kind": "select_weapon", "weapon": "Pistol" },
              { "kind": "inject_event", "message_class": "FixtureMessage", "sender_label": "Panel", "fields": { "Value": 5 } }
            ] }
            """);
        var host = new MockPlaytestHost { HasPistol = true, ActiveCutscene = "Intro" };
        RunToEnd(runner, host);

        check("wave6_playtest_waits_then_dispatches_skip_select_and_inject", runner.Succeeded &&
            host.Actions.Select(action => action.Name).SequenceEqual(["skip", "select", "inject"]) &&
            host.Actions[0].Time >= 0.5f && host.ActiveCutscene is null && host.ActiveWeapon == ActiveWeaponKind.Pistol &&
            host.InjectedEvent is { MessageClass: "FixtureMessage", Sender: "Panel", Fields: { } fields } &&
            fields.TryGetValue("Value", out object? value) && JsonSerializer.Serialize(value) == "5", runner.FailureReason);
    }

    private static string WithStep(string step) => $$"""{ "name": "Validation fixture", "steps": [{{step}}] }""";

    private static void CheckDeferredPlasmidCast(Action<string, bool, string?> check)
    {
        var host = new MockPlaytestHost { CastWindup = 0.25f, CastCycle = 1f };
        var runner = PlaytestScriptRunner.LoadFromJson("""
            { "steps": [
              { "kind": "cast_plasmid", "count": 2, "yaw_degrees": 30, "pitch_degrees": 0 },
              { "kind": "look_at", "yaw_degrees": 90, "pitch_degrees": 0 }
            ] }
            """);
        RunToEnd(runner, host);
        var casts = host.Actions.Where(action => action.Name == "cast").Select(action => action.Time).ToArray();
        var results = runner.BuildTelemetryReport().StepResults;
        check("wave6_playtest_repeated_cast_waits_for_cooldown_and_last_release",
            runner.Succeeded && casts.Length == 2 && casts[1] - casts[0] >= host.CastCycle &&
            results[1].StartedAtSeconds - casts[1] >= host.CastWindup, runner.FailureReason);
    }

    private static void RunToEnd(PlaytestScriptRunner runner, MockPlaytestHost host)
    {
        for (int tick = 0; tick < 160 && !runner.IsFinished; tick++)
            host.Tick(runner);
    }

    private sealed class MockPlaytestHost : IPlaytestHost
    {
        public static readonly Vector3 Marker = new(1.2f, 0, 1.6f);
        public float UnlockAtSeconds { get; init; }
        public float MoveSpeed { get; init; } = 0.5f;
        public float VerticalSpeed { get; init; }
        public bool HasPistol { get; init; }
        public string? ActiveCutscene { get; set; }
        public float ElapsedSeconds { get; private set; }
        public Vector3 Position { get; private set; }
        public Vector3 MoveDirection { get; private set; }
        public ActiveHandMode ActiveHand { get; private set; } = ActiveHandMode.Weapon;
        public ActiveWeaponKind ActiveWeapon { get; private set; } = ActiveWeaponKind.Wrench;
        public int EnemiesAlive { get; private set; } = 1;
        public int EventQueries { get; private set; }
        public bool MatchingEventObserved { get; private set; }
        public (string MessageClass, string Sender, IReadOnlyDictionary<string, object?>? Fields)? InjectedEvent { get; private set; }
        public List<(float Time, Vector3 Direction, bool Jump, bool Crouch)> MoveCommands { get; } = [];
        public List<(float Yaw, float Pitch)> LookAngles { get; } = [];
        public List<(string Name, float Time)> Actions { get; } = [];

        private bool doorOpen;
        private int attacks;
        private float eventAvailableAt = float.PositiveInfinity;

        public void Tick(PlaytestScriptRunner runner)
        {
            ElapsedSeconds += TickSeconds;
            Position += (MoveDirection * MoveSpeed + Vector3.UnitY * VerticalSpeed) * TickSeconds;

            var (yaw, pitch) = LookAngles.LastOrDefault();
            runner.Step(TickSeconds, new PlaytestWorldObservation
            {
                TimeSeconds = 12 + ElapsedSeconds,
                Position = Position,
                YawRadians = yaw,
                PitchRadians = pitch,
                OnFloor = true,
                Health = 83,
                Eve = 52,
                HasWrench = true,
                HasPistol = HasPistol,
                HasElectroBolt = true,
                ActiveHand = ActiveHand,
                ActiveWeapon = ActiveWeapon,
                MovementLocked = ElapsedSeconds < UnlockAtSeconds,
                InputLocked = ElapsedSeconds < UnlockAtSeconds,
                ActiveCutscene = ActiveCutscene,
                EnemiesAlive = EnemiesAlive
            }, this);
        }

        public bool TryResolveTargetPosition(string label, out Vector3 position, out bool isActive)
        {
            isActive = true;
            switch (label)
            {
                case "Marker": position = Marker; return true;
                case "Panel": position = new Vector3(3, 1, 5); return true;
                case "Enemy": position = new Vector3(5, 1, 5); isActive = EnemiesAlive != 0; return true;
                default: position = default; isActive = false; return false;
            }
        }

        public bool IsDoorOpen(string label) => label == "Exit" && doorOpen;

        public bool IsDoorUnlocked(string label) => IsDoorOpen(label);

        public bool HasObservedEvent(string? eventType, string? target, string? contains)
        {
            EventQueries++;
            MatchingEventObserved = eventType == "PanelActivated" && target == "Panel" && contains == "charged" &&
                ElapsedSeconds >= eventAvailableAt;
            return MatchingEventObserved;
        }

        public void SetMoveCommand(Vector3 worldHorizontalDir, bool jump, bool crouch)
        {
            MoveDirection = worldHorizontalDir;
            if (worldHorizontalDir != Vector3.Zero)
                MoveCommands.Add((ElapsedSeconds, worldHorizontalDir, jump, crouch));
        }

        public void SetLookAngles(float yawRadians, float pitchRadians) => LookAngles.Add((yawRadians, pitchRadians));

        public void TriggerInteract()
        {
            Actions.Add(("interact", ElapsedSeconds));
            doorOpen = true;
        }

        public void TriggerPrimaryAttack()
        {
            Actions.Add(("attack", ElapsedSeconds));
            if (++attacks == 2)
                EnemiesAlive = 0;
        }

        private float castStartedAt = float.NegativeInfinity;
        public float CastWindup { get; init; }
        public float CastCycle { get; init; }
        public bool IsCastPlasmidPending => ElapsedSeconds < castStartedAt + CastWindup;
        public bool CanTriggerCastPlasmid => !IsCastPlasmidPending && ElapsedSeconds >= castStartedAt + CastCycle;

        public void TriggerCastPlasmid()
        {
            castStartedAt = ElapsedSeconds;
            Actions.Add(("cast", ElapsedSeconds));
            eventAvailableAt = ElapsedSeconds + 0.375f;
        }

        public void TriggerSwapHand(ActiveHandMode? desiredHand)
        {
            Actions.Add(("swap", ElapsedSeconds));
            ActiveHand = desiredHand ?? (ActiveHand == ActiveHandMode.Weapon ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon);
        }

        public void TriggerSelectWeapon(ActiveWeaponKind weapon)
        {
            Actions.Add(("select", ElapsedSeconds));
            ActiveWeapon = weapon;
        }

        public void TriggerSkipCutscene()
        {
            Actions.Add(("skip", ElapsedSeconds));
            ActiveCutscene = null;
        }

        public void InjectScriptEvent(string messageClass, string senderLabel, IReadOnlyDictionary<string, object?>? fields)
        {
            Actions.Add(("inject", ElapsedSeconds));
            InjectedEvent = (messageClass, senderLabel, fields);
        }
    }
}
