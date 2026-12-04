using System.Numerics;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave3EffectsEventsTests
{
    private const string EffectTag = "FixtureEffect";
    private const string SpeechTag = "FixtureLine";
    private static readonly SoundEffectBinding EffectSound =
        new(EffectTag, "FixtureSoundSpec", ["FixtureSound"], 0.75f, 2f, 15f, true, true);
    private static readonly SoundEffectBinding SpeechSound =
        new(SpeechTag, "vo_S_FixtureLine", ["FixtureVoice"], 1f, 0f, 10f, false, false) { IsLocal = true };
    private static readonly VisualEffectBinding EffectVisual =
        new(EffectTag, "FixtureVisualSpec", "FixtureEmitter", VisualEffectKind.Sparks, "Socket", true);
    private static readonly ModEffectBinding EffectMod =
        new(EffectTag, "FixtureModSpec", true, 0.8f, 2f, true, 0.6f);

    public static void RunUnit(Action<string, bool, string?> check)
    {
        void Assert(string name, bool result) => check(name, result, null);

        var catalog = FixtureCatalog();
        CheckCatalogLookup(catalog, Assert);
        CheckEffectStart(catalog, Assert);
        CheckDelayedEffectStart(catalog, Assert);
        CheckEffectClock(Assert);
        CheckSoundRange(Assert);
        CheckPlayAndStop(catalog, Assert);
        CheckSpeech(catalog, Assert);
        CheckCameraAndSnapshots(catalog, Assert);
        CheckPlayerCameraEffect(catalog, Assert);
        CheckDepthOfField(Assert);
        CheckHandSoundNotify(Assert);
        CheckCameraLoops(Assert);
        CheckCutscenes(Assert);
    }

    private static void CheckEffectClock(Action<string, bool> check)
    {
        var group = new EffectPlaybackStart();
        bool started = !group.ShouldHold(100, 0.02, 0.0);
        bool normal = !group.ShouldHold(101, 0.02, 0.04);
        bool stalled = group.ShouldHold(102, 0.06, 0.28);
        bool bothHeld = group.ShouldHold(102, 0.06, 0.0);
        bool waiting = group.ShouldHold(103, 0.16, 0.28);
        bool resumed = !group.ShouldHold(104, 0.05, 0.28);
        check("gated_sound_layers_hold_through_lost_scene_time_and_resume_on_the_same_frame",
            started && normal && stalled && bothHeld && waiting && resumed && !group.ShouldHold(104, 0.05, 0.5));
    }

    private static void CheckDelayedEffectStart(EffectsCatalog catalog, Action<string, bool> check)
    {
        var delayedSpeech = SpeechSound with { DelaySeconds = new(0.5f, 0.5f) };
        var layers = catalog with { SoundEffects = new Dictionary<string, IReadOnlyList<SoundEffectBinding>>
            { [EffectTag] = [EffectSound, delayedSpeech, delayedSpeech with { SpecName = "CanceledVoice" }] } };
        var cue = Request("ActionPlayEffectAndWaitForStart", [], ("EffectTag", EffectTag));
        EffectPlaybackStart? clock = null;
        var cold = new TaskCompletionSource();
        var played = new List<string>();
        var director = new WorldEffectsDirector(layers, (sound, start) =>
        {
            clock = start!;
            var cancel = clock.AddLayer(() => played.Add(sound.SpecName), sound.DelaySeconds.Min);
            if (sound.SpecName == "CanceledVoice") cancel();
            return sound.IsVoiceOrSpeech ? cold.Task : Task.CompletedTask;
        });
        director.HandleWorldAction(cue);
        clock!.ShouldHold(100, 1, 0);
        bool waitedForDecode = !director.HasEffectStarted(cue) && played.Count == 0;
        cold.SetResult();
        bool submittedBed = director.HasEffectStarted(cue) && played.SequenceEqual([EffectSound.SpecName]);
        clock.ShouldHold(101, 0, 0);
        clock.ShouldHold(102, 0.49, 0.49);
        bool heldVoice = played.SequenceEqual([EffectSound.SpecName]);
        clock.ShouldHold(103, 0.01, 0.5);
        check("scene_layers_share_readiness_and_honor_authored_delay_and_cancellation",
            waitedForDecode && submittedBed && heldVoice &&
            played.SequenceEqual([EffectSound.SpecName, SpeechSound.SpecName]));
    }

    private static void CheckSoundRange(Action<string, bool> check)
    {
        var cue = new SoundEffectRequest(1, "Tone", "TestTone", ["Tone"], 7, "Door",
            0.6f, 4f, 12f, Looping: false, IsVoiceOrSpeech: false);
        check("world_sound_retains_near_gain_and_fades_to_silence_at_outer_radius",
            SoundEffectRange.Gain(cue, 1f) == 1f && SoundEffectRange.Gain(cue, 4f) == 1f &&
            SoundEffectRange.Gain(cue, 8f) == 0.5f && SoundEffectRange.Gain(cue, 12f) == 0f &&
            SoundEffectRange.Gain(cue, 27f) == 0f);
        check("local_and_unbounded_sounds_keep_gain_at_distant_listener",
            SoundEffectRange.Gain(cue with { IsLocal = true }, 27f) == 1f &&
            SoundEffectRange.Gain(cue with { OuterRadiusMeters = 0f }, 27f) == 1f);
        var step = cue with { InnerRadiusMeters = 12f };
        check("coincident_sound_radii_yield_a_finite_step_at_the_limit",
            SoundEffectRange.Gain(step, 11f) == 1f && SoundEffectRange.Gain(step, 12f) == 0f);
    }

    private static void CheckCameraLoops(Action<string, bool> check)
    {
        CameraRootPose start = new(Vector3.Zero, 0), end = new(Vector3.UnitZ, MathF.PI / 2);
        var lap = CameraRootPose.LoopDelta(start, start, start, end, 1);
        var quarterAhead = new CameraRootPose(Vector3.UnitZ * 0.25f, 0);
        var straight = CameraRootPose.LoopDelta(new(Vector3.UnitZ * 0.75f, 0), quarterAhead, start, end with { Yaw = 0 }, 3);
        var square = CameraRootPose.LoopDelta(start, quarterAhead, start, end, 4);
        check("player_camera_keeps_pawn_travel_through_single_and_multiple_wraps",
            lap == end && straight == new CameraRootPose(Vector3.UnitZ * 2.5f, 0) &&
            Vector3.Distance(square.Position, quarterAhead.Position) < 1e-5f && Math.Abs(square.Yaw) < 1e-5f);
        var nearPi = new CameraRootPose(Vector3.Zero, MathF.PI - 0.1f);
        var yaw = CameraRootPose.LoopDelta(nearPi, nearPi, nearPi, nearPi with { Yaw = -nearPi.Yaw }, 2);
        var stationary = CameraRootPose.LoopDelta(end, end, end, end, 12);
        check("player_camera_wraps_yaw_at_pi_and_leaves_ground_loop_stationary",
            Math.Abs(yaw.Yaw - 0.4f) < 1e-5f && stationary == start);
    }

    private static void CheckCatalogLookup(EffectsCatalog catalog, Action<string, bool> check)
    {
        check("wave3_catalog_normalizes_effect_keys_and_falls_back_to_spec_names",
            catalog.TryGetSounds("  FIXTUREEFFECT ").SequenceEqual([EffectSound]) &&
            catalog.TryGetSounds(" fixturesoundspec ").SequenceEqual([EffectSound]) &&
            catalog.TryGetVisuals(" fixturevisualspec ").SequenceEqual([EffectVisual]) &&
            catalog.TryGetMods(" fixturemodspec ").SequenceEqual([EffectMod]) &&
            catalog.TryGetSounds("UnknownTag").Count == 0);
    }

    private static void CheckEffectStart(EffectsCatalog catalog, Action<string, bool> check)
    {
        var layers = catalog with { SoundEffects = new Dictionary<string, IReadOnlyList<SoundEffectBinding>>
            { [EffectTag] = [EffectSound, SpeechSound] } };
        var cue = Request("ActionPlayEffectAndWaitForStart", [1], ("EffectTag", EffectTag));
        var visible = Request("ActionPlayEffectAndWaitForStart", [], ("EffectName", "FixtureSparks"));
        foreach (bool voiceIsWarm in new[] { true, false })
        {
            var cold = new TaskCompletionSource();
            int sceneLayers = 0, control = 0;
            var director = new WorldEffectsDirector(layers, (sound, start) =>
            {
                if (start is null) { control++; return Task.CompletedTask; }
                start.AddLayer(() => sceneLayers++);
                return sound.IsVoiceOrSpeech == voiceIsWarm ? Task.CompletedTask : cold.Task;
            });
            director.HandleWorldAction(cue);
            director.HandleWorldAction(visible);
            director.HandleWorldAction(Request("ActionAISpeech", [], ("SpeechKey", "Control")));
            bool waiting = !director.HasEffectStarted(cue) && sceneLayers == 0 &&
                director.HasEffectStarted(visible) && control == 1;
            cold.SetResult();
            check($"script_starts_streamed_layers_together_with_warm_{(voiceIsWarm ? "voice" : "effect")}",
                waiting && sceneLayers == 0 && director.HasEffectStarted(cue) &&
                director.HasEffectStarted(cue) && sceneLayers == 2);
        }

        int submitted = 0;
        var delayed = new TaskCompletionSource();
        var orphans = new WorldEffectsDirector(catalog, (_, start) =>
        {
            start!.AddLayer(() => submitted++);
            return delayed.Task;
        });
        orphans.HandleWorldAction(cue);
        delayed.SetResult();
        orphans.Update(0.05f, _ => true);
        bool heldForScript = submitted == 0;
        orphans.Update(0.05f, _ => false);
        orphans.HandleWorldAction(cue);
        orphans.StopAll();
        orphans.Update(0.05f);
        check("unobserved_effect_can_start_after_timeout_and_stop_all_cancels_pending_playback",
            heldForScript && submitted == 1 && !orphans.HasEffectStarted(cue));

        var silent = new WorldEffectsDirector(catalog);
        var missing = Request("ActionPlayEffectAndWaitForStart", [], ("EffectTag", "Missing"));
        check("effect_start_preserves_immediate_silent_and_missing_effect_behavior",
            silent.HandleWorldAction(cue) && silent.HasEffectStarted(cue) &&
            !silent.HandleWorldAction(missing) && !silent.HasEffectStarted(missing));
    }

    private static void CheckPlayAndStop(EffectsCatalog catalog, Action<string, bool> check)
    {
        var director = new WorldEffectsDirector(catalog);
        var visualStarts = new List<ActiveVisualEffect>();
        var visualStops = new List<ActiveVisualEffect>();
        var soundStarts = new List<SoundEffectRequest>();
        var soundStops = new List<SoundEffectRequest>();
        director.VisualEffectStarted += visualStarts.Add;
        director.VisualEffectStopped += visualStops.Add;
        director.SoundEffectRequested += soundStarts.Add;
        director.SoundEffectStopRequested += soundStops.Add;

        bool handled = director.HandleWorldAction(Request("ActionPlayEffect", [17, 29, 17],
            ("EffectTag", "  fixtureeffect "), ("ActorLabel", "Emitter")));
        CameraFeedbackState feedback = director.Update(0.125f);
        check("wave3_play_effect_dispatches_visual_sound_shake_and_blur_for_distinct_targets",
            handled && visualStarts.Count == 2 && soundStarts.Count == 2 &&
            visualStarts.Select(effect => effect.ActorRef).ToHashSet().SetEquals([17, 29]) &&
            soundStarts.Select(sound => sound.ActorRef).ToHashSet().SetEquals([17, 29]) &&
            visualStarts.All(effect => effect is
                { ActorLabel: "Emitter", Kind: VisualEffectKind.Sparks, EffectClassName: "FixtureEmitter",
                    AttachmentBone: "Socket", AttachToSource: true }) &&
            soundStarts.All(sound => sound is
                { ActorLabel: "Emitter", SpecName: "FixtureSoundSpec", Volume: 0.75f, InnerRadiusMeters: 2f,
                    OuterRadiusMeters: 15f, Looping: true, AttachToSource: true, IsVoiceOrSpeech: false, IsLocal: false } &&
                sound.CandidateSoundNames.SequenceEqual(["FixtureSound"])) &&
            feedback is { IsShaking: true, ScreenBlurIntensity: > 0f });

        handled = director.HandleWorldAction(Request("ActionStopEffect", [17], ("EffectTag", "FIXTUREEFFECT")));
        feedback = director.Update(0f);
        check("wave3_stop_effect_matches_only_the_addressed_actor",
            handled && visualStops is [{ ActorRef: 17 } stoppedVisual] &&
            soundStops is [{ ActorRef: 17 } stoppedSound] &&
            visualStarts.Any(effect => effect.InstanceId == stoppedVisual.InstanceId) &&
            soundStarts.Any(sound => sound.RequestId == stoppedSound.RequestId) &&
            director.CaptureSnapshot().ActiveVisuals is [{ ActorRef: 29 }] &&
            feedback is { IsShaking: true, ScreenBlurIntensity: > 0f });

        director.StopAll();
        check("wave3_stop_all_clears_active_effects_and_attached_audio",
            visualStops.Count == 2 && soundStops.Count == 2 &&
            director.CaptureSnapshot().ActiveVisuals.Count == 0 &&
            director.Update(0f) is { IsShaking: false, ScreenBlurIntensity: 0f });

        handled = director.HandleWorldAction(Request("ActionPlayEffectAndWaitForStart", [],
            ("EffectName", "FixtureSparks"), ("DurationSeconds", 0.25f)));
        director.Update(0.125f);
        bool advanced = director.CaptureSnapshot().ActiveVisuals is
            [{ Kind: VisualEffectKind.Sparks, ElapsedSeconds: 0.125f }];
        director.Update(0.125f);
        check("wave3_wait_for_start_handles_fallback_visual_and_expires_one_shot",
            handled && advanced && director.CaptureSnapshot().ActiveVisuals.Count == 0 &&
            visualStops.LastOrDefault()?.InstanceId == visualStarts.LastOrDefault()?.InstanceId);

        director.HandleWorldAction(Request("ActionPlayEffect", [], ("EffectTag", "FixtureFire")));
        long fireId = visualStarts[^1].InstanceId;
        check("wave3_completed_host_visual_is_removed_once",
            director.CompleteVisualEffect(fireId) && !director.CompleteVisualEffect(fireId) &&
            visualStops.Count(effect => effect.InstanceId == fireId) == 1 &&
            director.CaptureSnapshot().ActiveVisuals.Count == 0);
    }

    private static void CheckSpeech(EffectsCatalog catalog, Action<string, bool> check)
    {
        var director = new WorldEffectsDirector(catalog);
        var starts = new List<SoundEffectRequest>();
        var stops = new List<SoundEffectRequest>();
        director.SoundEffectRequested += starts.Add;
        director.SoundEffectStopRequested += stops.Add;

        bool handled = director.HandleWorldAction(Request("ActionAISpeech", [231],
            ("SpeechEventLabel", "FixtureLine"), ("ActorLabel", "Speaker")));
        check("wave3_ai_speech_requests_catalogued_voice",
            handled && starts is [{ ActorRef: 231, ActorLabel: "Speaker", SpecName: "vo_S_FixtureLine",
                IsVoiceOrSpeech: true, Looping: false, IsLocal: true, OuterRadiusMeters: 10f } speech] &&
            speech.CandidateSoundNames.SequenceEqual(["FixtureVoice"]));

        handled = director.HandleWorldAction(Request("ActionAISpeech", [231], ("bStopSpeech", true)));
        check("wave3_ai_stop_speech_matches_request",
            handled && starts is [var start] && stops is [var stop] && stop.RequestId == start.RequestId);

        handled = director.HandleWorldAction(Request("ActionAISpeech", [], ("SpeechEventLabel", "UncataloguedLine")));
        check("wave3_ai_speech_supplies_candidates_when_definition_is_unavailable",
            handled && starts.LastOrDefault() is { IsVoiceOrSpeech: true, IsLocal: true } fallback &&
            fallback.CandidateSoundNames.SequenceEqual(["vo_S_UncataloguedLine", "UncataloguedLine"]));
    }

    private static void CheckCameraAndSnapshots(EffectsCatalog catalog, Action<string, bool> check)
    {
        WorldActionRequest play = Request("ActionPlayEffect", [17], ("EffectTag", EffectTag));
        CameraFeedbackState[] Trace()
        {
            var run = new WorldEffectsDirector(catalog);
            run.HandleWorldAction(play);
            return Enumerable.Range(0, 32).Select(_ => run.Update(0.0625f)).ToArray();
        }

        static float ShakeMagnitude(CameraFeedbackState state) =>
            state.ShakeOffsetMeters.Length() + MathF.Abs(state.ShakeRollRadians);

        CameraFeedbackState[] firstTrace = Trace();
        float earlyPeak = firstTrace.Take(8).Max(ShakeMagnitude);
        float latePeak = firstTrace.Skip(24).Max(ShakeMagnitude);
        check("wave3_camera_shake_is_deterministic_decays_and_expires",
            firstTrace.SequenceEqual(Trace()) && earlyPeak > latePeak && latePeak > 0 &&
            firstTrace[^1] is { IsShaking: false, ScreenBlurIntensity: 0f } end &&
            end.ShakeOffsetMeters == Vector3.Zero && end.ShakeRollRadians == 0f);

        var original = new WorldEffectsDirector(catalog);
        original.HandleWorldAction(play);
        original.Update(0.375f);
        WorldEffectsSnapshot snapshot = original.CaptureSnapshot();
        var restored = new WorldEffectsDirector(catalog);
        var restarted = new List<ActiveVisualEffect>();
        restored.VisualEffectStarted += restarted.Add;
        restored.RestoreSnapshot(snapshot);
        WorldEffectsSnapshot roundTrip = restored.CaptureSnapshot();
        check("wave3_snapshot_restores_active_visual_elapsed_time_and_camera_feedback",
            snapshot.ActiveVisuals is [{ ElapsedSeconds: 0.375f }] && snapshot.ScreenBlurIntensity > 0f &&
            roundTrip.ActiveVisuals.SequenceEqual(snapshot.ActiveVisuals) &&
            roundTrip.ScreenBlurIntensity == snapshot.ScreenBlurIntensity &&
            restarted.SequenceEqual(snapshot.ActiveVisuals) &&
            restored.Update(0.125f) == original.Update(0.125f));
    }

    private static void CheckHandSoundNotify(Action<string, bool> check)
    {
        const string tag = "FixtureJab";
        var local = new SoundEffectBinding(tag, "LocalJab", ["FixtureJabSound"], 0.8f, 0f, 0f, true, true)
            { IsLocal = true, IsLocalHandSound = true };
        var world = local with { SpecName = "NpcJab", IsLocal = false, IsLocalHandSound = false };
        var catalog = new EffectsCatalog(new Dictionary<string, IReadOnlyList<SoundEffectBinding>> { [tag] = [world, local] },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(), new Dictionary<string, IReadOnlyList<ModEffectBinding>>());
        var director = new WorldEffectsDirector(catalog);
        var started = new List<SoundEffectRequest>();
        var stopped = new List<SoundEffectRequest>();
        director.SoundEffectRequested += started.Add;
        director.SoundEffectStopRequested += stopped.Add;

        director.HandleHandSoundNotify(new(6.03f, tag, false));
        director.HandleHandSoundNotify(new(6.5f, tag, true));
        check("native_hand_notify_plays_and_stops_only_the_local_hands_sound",
            started is [{ SpecName: "LocalJab", ActorLabel: "PlayerHands", IsLocal: true }] &&
            stopped.SequenceEqual(started));
    }

    private static void CheckDepthOfField(Action<string, bool> check)
    {
        const string tag = "FixtureFocus";
        var binding = new VisualEffectBinding(tag, "FixtureFocusSpec", "FixtureDepth", VisualEffectKind.Generic, null, false)
        {
            DepthOfField = new(0f, 3f, 20f, 0.02f, 6f, 2f, 2f)
        };
        var catalog = new EffectsCatalog(new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(),
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>> { [tag] = [binding] },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>());
        var play = Request("ActionPlayEffect", [], ("EffectTag", tag), ("ActorLabel", "Player"));
        var stop = Request("ActionStopEffect", [], ("EffectTag", tag), ("ActorLabel", tag));
        var director = new WorldEffectsDirector(catalog);
        director.HandleWorldAction(play);
        var intro = director.Update(1f);
        director.HandleWorldAction(stop);
        var release = director.Update(1f);
        var restored = new WorldEffectsDirector(catalog);
        restored.RestoreSnapshot(director.CaptureSnapshot());

        check("authored_depth_of_field_fades_from_current_gain_and_survives_restore",
            intro is { ScreenBlurIntensity: 0f, DepthOfField: { FocusDepthMeters: 3f, Radius: 0.01f } } &&
            release.DepthOfField is { Radius: 0.005f } &&
            restored.Update(0f) == release && restored.Update(1f).DepthOfField is null);

        director.StopAll();
        director.HandleWorldAction(play);
        var peak = director.Update(4f);
        var timedFade = director.Update(1f);
        check("authored_depth_of_field_times_out_after_its_own_fade",
            peak.DepthOfField is { Radius: 0.02f } && timedFade.DepthOfField is { Radius: 0.01f } &&
            director.Update(1f).DepthOfField is null);
    }

    private static void CheckPlayerCameraEffect(EffectsCatalog catalog, Action<string, bool> check)
    {
        var binding = new CameraAnimationBinding("FixtureSweep", Loop: false, ApplyRotationToPlayer: false);
        var effects = new WorldEffectsDirector(catalog with
        {
            VisualEffects = new Dictionary<string, IReadOnlyList<VisualEffectBinding>>
            {
                [EffectTag] = [EffectVisual with { CameraAnimation = binding }]
            }
        });
        effects.HandleWorldAction(Request("ActionPlayEffect", [], ("EffectTag", EffectTag), ("ActorLabel", "Player")));
        effects.Update(4f);
        var restoredEffects = new WorldEffectsDirector();
        ActiveVisualEffect? restarted = null;
        restoredEffects.VisualEffectStarted += effect => restarted = effect;
        restoredEffects.RestoreSnapshot(JsonSerializer.Deserialize<WorldEffectsSnapshot>(
            JsonSerializer.Serialize(effects.CaptureSnapshot()))!);
        check("player_camera_clip_lifetime_and_elapsed_time_survive_restore",
            restarted is { ActorLabel: "Player", ElapsedSeconds: 4f, DurationSeconds: null } &&
            restarted.CameraAnimation == binding && restoredEffects.CompleteVisualEffect(restarted.InstanceId));

        effects.StopAll();
        effects.HandleWorldAction(Request("ActionPlayEffect", [], ("EffectTag", EffectTag), ("ActorLabel", "Player"),
            ("DurationSeconds", 0.25f)));
        effects.HandleWorldAction(Request("ActionPlayEffect", [23], ("EffectTag", EffectTag), ("ActorLabel", "OtherPawn")));
        effects.Update(0.25f);
        check("player_camera_respects_explicit_duration_and_leaves_other_actor_visuals_alone",
            effects.CaptureSnapshot().ActiveVisuals is [{ ActorRef: 23, CameraAnimation: null, DurationSeconds: 1f }]);

        var scene = new SceneChoreographyDirector();
        scene.HandleWorldAction(Request("ActionChangePawnPhysics", [], ("Target", "Player"),
            ("DisablePhysics", true), ("EnableRootMotionWhenPhysicsDisabled", true)));
        scene.HandleWorldAction(Request("ActionChangePawnPhysics", [23], ("Target", "OtherPawn")));
        var saved = JsonSerializer.Deserialize<ChoreographySnapshot>(JsonSerializer.Serialize(scene.CaptureSnapshot()))!;
        var replay = new List<PawnPhysicsChangeRequest>();
        scene.PawnPhysicsChanged += replay.Add;
        scene.ReleasePlayerLocks();
        scene.RestoreSnapshot(saved);
        check("player_camera_physics_survives_other_pawns_and_save_restore",
            replay is [{ DisablePhysics: false }, { TargetLabel: "Player", DisablePhysics: true,
                EnableRootMotionWhenPhysicsDisabled: true }] && scene.PlayerPhysics == replay[1]);
        var legacy = JsonSerializer.Deserialize<ChoreographySnapshot>(
            """{"SpawnedAi":[],"SpawnedReactiveActors":[]}""")!;
        scene.RestoreSnapshot(legacy);
        check("legacy_save_releases_active_player_camera_physics",
            scene.PlayerPhysics is null && replay is [_, _, { TargetLabel: "Player", DisablePhysics: false }]);
    }

    private static void CheckCutscenes(Action<string, bool> check)
    {
        var director = new CutsceneDirector();
        var starts = new List<ActiveSequenceActor>();
        var stops = new List<ActiveSequenceActor>();
        director.SequenceStarted += starts.Add;
        director.SequenceStopped += stops.Add;

        bool animated = director.HandleWorldAction(Request("ActionPlayAnimation", [17],
            ("AnimationName", "FixtureClip"), ("AnimationRate", 0.5f), ("EndBehavior", 3)));
        bool heldByName = director.HandleWorldAction(Request("ActionPlayAnimation", [29],
            ("AnimationName", "FixtureClip"), ("AnimationRate", 1.5f), ("EndBehavior", "EndBehavior_Hold")));
        check("wave3_cutscene_retains_animation_rate_and_native_hold_flags",
            animated && heldByName && starts is
            [
                { ActorRef: 17, ClipName: "FixtureClip", AnimationRate: 0.5f, HoldFinalPose: true, IsFirstPersonHands: false },
                { ActorRef: 29, ClipName: "FixtureClip", AnimationRate: 1.5f, HoldFinalPose: true, IsFirstPersonHands: false }
            ]);

        bool playedHands = director.HandleWorldAction(Request("ActionPlayScriptedHandAnimation", [],
            ("HandAnimation", "FixtureHands")));
        ActiveSequenceActor? hands = starts.LastOrDefault();
        bool stoppedHands = director.HandleWorldAction(Request("ActionStopScriptedHandAnimationSequence", []));
        check("wave3_cutscene_dispatches_and_stops_first_person_hand_animation",
            playedHands && stoppedHands &&
            hands is { ClipName: "FixtureHands", IsFirstPersonHands: true, AnimationRate: 1f } &&
            stops.Any(actor => actor.SequenceId == hands.SequenceId && actor.IsFirstPersonHands) &&
            director.ActiveSequenceActors.Count == 2);

        bool startedHandSequence = director.HandleWorldAction(Request("ActionStartScriptedHandAnimationSequence", []));
        check("wave3_cutscene_dispatches_first_person_hand_sequence_start",
            startedHandSequence && starts.LastOrDefault() is { IsFirstPersonHands: true } &&
            director.ActiveSequenceActors.Any(actor => actor.IsFirstPersonHands));
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string maps = Path.Combine(root, "Content", "Maps");

        foreach (string map in new[] { "0-Lighthouse", "1-Welcome", "1-Medical", "4-Recreation" })
        {
            string path = Path.Combine(maps, map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave3_effects_real_{map}", false, "Original map missing");
                continue;
            }

            var package = new UnrealPackage(path);
            EffectsCatalog catalog = EffectsCatalogReader.Read(package, BsmLevelLoader.CreateClassDefaultsReader(root));
            string counts = $"sound keys={catalog.SoundEffects.Count} ({catalog.SoundEffects.Values.Sum(list => list.Count)} bindings), " +
                $"visual keys={catalog.VisualEffects.Count} ({catalog.VisualEffects.Values.Sum(list => list.Count)} bindings), " +
                $"mod keys={catalog.ModEffects.Count} ({catalog.ModEffects.Values.Sum(list => list.Count)} bindings)";
            Console.WriteLine($"  WAVE3_REAL {map}: {counts}");
            check($"wave3_effects_real_{map}",
                catalog.SoundEffects.Count > 0 && catalog.VisualEffects.Count > 0 && catalog.ModEffects.Count > 0, counts);

            if (map is "0-Lighthouse" or "1-Welcome" or "1-Medical")
            {
                CheckFirstPersonEffectBindings(package, catalog, check);
                var depth = catalog.TryGetVisuals("GatherDOF").Select(effect => effect.DepthOfField).FirstOrDefault(effect => effect is not null);
                check($"authored_focus_profile_{map}", depth is { NearDepthMeters: 0f, FocusDepthMeters: 3f,
                    FarDepthMeters: 20f, Radius: 0.02f, DurationSeconds: 12f, FadeInSeconds: 2f, FadeOutSeconds: 2f },
                    depth?.ToString());
            }
            if (map == "1-Welcome")
                CheckWelcomeTags(package, catalog, check);
        }
    }

    private static void CheckFirstPersonEffectBindings(UnrealPackage package, EffectsCatalog catalog,
        Action<string, bool, string?> check)
    {
        static bool MaterialName(PackageObjectReference? material, string name) =>
            material is { } source && source.Package.GetFullName(source.Index).Equals(name, StringComparison.OrdinalIgnoreCase);
        static bool Near(Vector3 actual, Vector3 expected) => Vector3.Distance(actual, expected) < 0.00001f;
        static bool MatchNotifies(IReadOnlyList<AnimationEffectNotify>? actual, AnimationEffectNotify[] expected) =>
            actual?.Count == expected.Length && actual.Zip(expected).All(pair =>
                pair.First.EventName == pair.Second.EventName && pair.First.Untrigger == pair.Second.Untrigger &&
                MathF.Abs(pair.First.TimeSeconds - pair.Second.TimeSeconds) < 0.0001f);

        var arcing = catalog.TryGetFirstPersonVisuals("BoltArcing");
        check($"first_person_beam_uses_native_socket_material_and_offset_{package.PackageName}",
            arcing is [{ AttachmentBone: "FireballSocket", AttachToSource: true, Emitters: [var beam] } arc] &&
            Near(arc.LocationOffsetMeters, new(0.1f, 0, 0.1f)) && beam is
            {
                Kind: FirstPersonEmitterKind.Beam, EndPointMode: 2, LowFrequencyPoints: 4, HighFrequencyPoints: 5,
                BeamEndPoints: [{ ActorTag: null } endPoint]
            } && MaterialName(beam.Material, "FX_tex.ElectroFidget_Shader") &&
            Near(endPoint.OffsetMeters.Min, new(-0.05f, 0.4f, 0.05f)) &&
            Near(endPoint.OffsetMeters.Max, new(0.05f, 0.4f, 0.1f)), null);

        var storm = catalog.TryGetFirstPersonVisuals("BoltStorm");
        check($"first_person_storm_uses_two_hand_bones_and_native_sprite_cycle_{package.PackageName}",
            storm.Count == 2 && storm.Select(binding => binding.AttachmentBone).ToHashSet()
                .SetEquals(["Bip01_L_Hand", "Bip01_R_Hand"]) &&
            storm.All(binding => binding is { AttachToSource: true, Emitters: [var sprite, var stormBeam] } &&
                sprite is { Kind: FirstPersonEmitterKind.Sprite, FramesAcross: 1, FramesDown: 4 } &&
                MaterialName(sprite.Material, "FX_tex.ElectricSequence_Diffuse") &&
                stormBeam is { Kind: FirstPersonEmitterKind.Beam, InitialDelaySeconds: { Min: 2f, Max: 2f } } &&
                MaterialName(stormBeam.Material, "FX_tex.ElectroTouch_Sequence")), null);

        check($"first_person_overlay_uses_native_material_{package.PackageName}",
            catalog.TryGetFirstPersonVisuals("ElectricOn") is [{ Emitters.Count: 0 } overlay] &&
            MaterialName(overlay.OverlayMaterial, "FX_tex.HandElectric_Shader") &&
            catalog.TryGetFirstPersonVisuals("1_ElecHandsSFX").Count == 0, null);

        if (package.PackageName != "1-Welcome") return;
        var jab = catalog.TryGetSounds("EveArmJab");
        check("native_needle_contact_distinguishes_the_local_jab_from_the_gatherer_sound",
            jab.Count == 2 && jab.Count(sound => sound is { IsLocalHandSound: true, IsLocal: true,
                SpecName: "player_eve_arm_jab", SoundNames.Count: 1 }) == 1, null);
        var notifications = AnimationEffectNotifyReader.Read(package, "NEWPlayerHands");
        check("first_person_hand_notifications_follow_authored_clip_time_and_directions",
            MatchNotifies(notifications.GetValueOrDefault("CS_PlasmidInjection"),
                [new(6.03f, "EveArmJab", false), new(7.48f, "ElectricOn", false)]) &&
            MatchNotifies(notifications.GetValueOrDefault("ElectrokineticBolt_Flourish_Equip"),
                [new(0.72f, "BoltArcing", false), new(3.80f, "BoltStorm", false),
                 new(9.34f, "BoltArcing", true), new(10.30f, "BoltStorm", true), new(10.40f, "ElectricOn", true)]) &&
            AnimationEffectNotifyReader.Read(package, "MissingFixtureRig").Count == 0, null);
    }

    private static void CheckWelcomeTags(UnrealPackage package, EffectsCatalog catalog, Action<string, bool, string?> check)
    {
        HashSet<string> NativeSpecs(string className) =>
            package.Exports.Where(export => package.GetClassName(export) == className).Select(export => export.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var soundSpecs = NativeSpecs("SoundEffectSpecification");
        var visualSpecs = NativeSpecs("VisualEffectSpecification");
        check("welcome_lift_bell_has_world_range_and_ride_mix_is_local_with_inherited_range",
            catalog.TryGetSounds("ElevatorDing") is [{ IsLocal: false, InnerRadiusMeters: 10f, OuterRadiusMeters: 40f }] &&
            catalog.TryGetSounds("1_BathesphereConversation").Any(binding =>
                binding.IsLocal && binding.OuterRadiusMeters == 30f && binding.SpecName == "scripted_1_bathymurder_SFX"),
            null);
        var rideSounds = catalog.TryGetSounds("1_BathesphereConversation");
        check("welcome_ride_sound_spec_offsets_voice_by_2_4_seconds",
            rideSounds.Any(binding => binding.SpecName == "vo_S_1_Jy_PleaseMister" &&
                binding.DelaySeconds == new EffectScalarRange(2.4f, 2.4f)) &&
            rideSounds.Any(binding => binding.SpecName == "scripted_1_bathymurder_SFX" &&
                binding.DelaySeconds == default), null);
        (string Tag, string Clip)[] nativeVoiceClips =
        [
            ("1_at_BuckUp", "vo_S_1_At_BuckUp"),
            ("1_Br_NawCharley", "vo_S_1_Br_NawCharley")
        ];
        foreach (var (tag, clip) in nativeVoiceClips)
        {
            var sounds = catalog.TryGetSounds(tag);
            check($"wave3_welcome_sound_{tag}", sounds.Any(binding =>
                soundSpecs.Contains(binding.SpecName) && binding.SoundNames.Any(name => IsObjectNamed(name, clip))),
                Describe(tag));
        }

        const string scriptedPrefix = "scripted_";
        var scriptedSounds = NativeSpecs("Sound").Where(name =>
            name.StartsWith(scriptedPrefix, StringComparison.OrdinalIgnoreCase));
        check("wave3_welcome_tag_resolves_embedded_scripted_sound", scriptedSounds.Any(name =>
            catalog.TryGetSounds(name[scriptedPrefix.Length..]).Any(binding =>
                soundSpecs.Contains(binding.SpecName) && binding.SoundNames.Any(clip => IsObjectNamed(clip, name)))), null);

        check("wave3_welcome_reads_native_volume_radius_and_loop_sentinel",
            catalog.TryGetSounds("1_Br_NawCharley").Any(binding =>
                binding is { OuterRadiusMeters: 60f, Looping: false } && MathF.Abs(binding.Volume - 0.6f) < 0.001f),
            Describe("1_Br_NawCharley"));

        (string Tag, string[] Classes)[] nativeVisuals =
        [
            ("DoorSparks", ["Welcome_DoorFlash", "Welcome_LiveWireSparking"]),
            ("StandFire", ["Welcome_StandingFireNoDamage"])
        ];
        foreach (var (tag, expectedClasses) in nativeVisuals)
        {
            var visuals = catalog.TryGetVisuals(tag);
            check($"wave3_welcome_visual_{tag}", expectedClasses.All(effectClass => visuals.Any(binding =>
                visualSpecs.Contains(binding.SpecName) && IsObjectNamed(binding.EffectClassName, effectClass))),
                Describe(tag));
        }

        check("wave3_welcome_sound_CrackGlassA",
            catalog.TryGetSounds("CrackGlassA").Any(binding =>
                soundSpecs.Contains(binding.SpecName) && IsObjectNamed(binding.SpecName, "scripted_1_glass") &&
                Enumerable.Range(1, 5).All(take => binding.SoundNames.Any(clip =>
                    IsObjectNamed(clip, $"scripted_1_glass_{take:D2}")))), Describe("CrackGlassA"));

        check("wave3_welcome_mod_BigLongRumble", catalog.TryGetMods("BigLongRumble").Any(binding =>
            visualSpecs.Contains(binding.SpecName) && binding.SpecName == "LargeLongRumbleSpec" &&
            binding is { IsCameraShake: true, ShakeIntensity: >= 0.1f and <= 1f, DurationSeconds: > 0f }),
            Describe("BigLongRumble"));

        var director = new WorldEffectsDirector(catalog);
        director.HandleWorldAction(Request("ActionPlayEffect", [], ("EffectTag", "BigLongRumble")));
        var rumbleVisuals = director.CaptureSnapshot().ActiveVisuals;
        float longestRumble = catalog.TryGetMods("BigLongRumble").Select(binding => binding.DurationSeconds).DefaultIfEmpty().Max();
        CameraFeedbackState rested = director.Update(longestRumble);
        check("wave3_welcome_rumble_visual_expires_with_camera_feedback",
            rumbleVisuals is [{ DurationSeconds: > 0f }] &&
            director.CaptureSnapshot().ActiveVisuals.Count == 0 && !rested.IsShaking, Describe("BigLongRumble"));

        string Describe(string tag)
        {
            string sounds = string.Join(", ", catalog.TryGetSounds(tag)
                .Select(binding => $"{binding.SpecName} -> [{string.Join(", ", binding.SoundNames)}]").Distinct());
            string visuals = string.Join(", ", catalog.TryGetVisuals(tag)
                .Select(binding => $"{binding.SpecName} -> {binding.EffectClassName} ({binding.Kind})").Distinct());
            string mods = string.Join(", ", catalog.TryGetMods(tag).Select(binding =>
                $"{binding.SpecName} (shake={binding.ShakeIntensity:F2}, blur={binding.BlurIntensity:F2}, " +
                $"duration={binding.DurationSeconds:F2}s)").Distinct());
            return $"sound=[{sounds}] visual=[{visuals}] mod=[{mods}]";
        }
    }

    private static bool IsObjectNamed(string? actual, string name) =>
        string.Equals(actual, name, StringComparison.OrdinalIgnoreCase) ||
        actual?.EndsWith("." + name, StringComparison.OrdinalIgnoreCase) == true;

    private static EffectsCatalog FixtureCatalog() =>
        new(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>
            {
                [EffectTag] = [EffectSound],
                [SpeechTag] = [SpeechSound]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>> { [EffectTag] = [EffectVisual] },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>> { [EffectTag] = [EffectMod] });

    private static WorldActionRequest Request(string action, IReadOnlyList<int> targets,
        params (string Key, object? Value)[] args) =>
        new(0, 1, 1, action, args.ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase), targets);
}
