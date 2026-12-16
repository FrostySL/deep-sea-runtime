using System.Numerics;
using System.Text;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class AudioTimingAndFilteringTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckDispatchChannelsAndSourceClassFiltering(check);
        CheckForcedPlayerMoveInterpolation(check);
        CheckFilteredStateZeroSkippedInSyntheticPackage(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check) =>
        CheckThreeMapsFilteringChannelsAndCategories(originalRoot, check);

    private static void CheckDispatchChannelsAndSourceClassFiltering(Action<string, bool, string?> check)
    {
        static SoundEffectBinding Make(string tag, string spec, string ev, string? rTag, string src, int vc = 0, float delay = 0f, bool local = false) =>
            new(tag, spec, [spec], 0.8f, 0f, 30f, false, false)
            { IsLocal = local, DelaySeconds = delay > 0f ? new(delay, delay) : default, VolumeCategory = vc, EventName = ev, ResponseTag = rTag, SourceClassName = src };

        var catalog = new EffectsCatalog(
            new Dictionary<string, IReadOnlyList<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            {
                ["SlideScreenUp"] = [Make("SlideScreenUp", "music_0_fanfare", "ScriptTrigger", "SlideScreenUp", "ShockPlayer", 7, 4f, true),
                    Make("SlideScreenUp", "vo_1_pa_announcer_start", "SlideScreenUp", null, "ShockPlayer", 13, 0f, true)],
                ["Bubbles"] = [Make("Bubbles", "ambience_common_bubbles", "Spawned", "Bubbles", "AmbientSound")],
                ["1_At_IThink"] = [Make("1_At_IThink", "vo_S_1_At_IThink", "ScriptTrigger", "1_At_IThink", "Marker", 13, 0f, true)],
                ["1_At_RadioLog"] = [Make("1_At_RadioLog", "vo_R_1_At_RadioLog", "LogPlayed", "1_At_RadioLog", "ShockPlayer", 9, 0f, true)],
                ["1_Br_Line"] = [Make("1_Br_Line", "vo_S_1_Br_Line", "1_Br_Line", null, "SpawnedRangedAggressorPistol", 13)],
                ["TailSparkingSound"] = [Make("TailSparkingSound", "machines_damage_sparks", "TailSparkingSound", null, "Intro_PlaneTail")],
                ["SparkLoop"] = [Make("SparkLoop", "ambience_common_spark_loop", "ScriptTrigger", "SparkLoop", "Marker")]
            },
            new Dictionary<string, IReadOnlyList<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase)
            { ["Bubbles"] = [new("Bubbles", "IntroBatBubbles", "IntroBat_Bubbles", VisualEffectKind.Generic, "BatBubbles", true)] },
            new Dictionary<string, IReadOnlyList<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase))
        {
            ClassAncestors = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["ShockPlayer"] = new HashSet<string>(["ShockPlayer", "Pawn", "Actor"], StringComparer.OrdinalIgnoreCase),
                ["TrainingMarker"] = new HashSet<string>(["TrainingMarker", "Marker", "Actor"], StringComparer.OrdinalIgnoreCase),
                ["BathyIntro"] = new HashSet<string>(["BathyIntro", "Actor"], StringComparer.OrdinalIgnoreCase),
                ["Intro_PlaneTail"] = new HashSet<string>(["Intro_PlaneTail", "Actor"], StringComparer.OrdinalIgnoreCase)
            }
        };

        var director = new WorldEffectsDirector(catalog, resolveActorClasses: (_, lbl) => lbl switch
        { "BathyDummy" => ["BathyIntro"], "SignMarker" => ["TrainingMarker"], "PlaneTail" => ["Intro_PlaneTail"], _ => [] });
        var sounds = new List<SoundEffectRequest>();
        var visuals = new List<ActiveVisualEffect>();
        director.SoundEffectRequested += sounds.Add;
        director.VisualEffectStarted += visuals.Add;

        director.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "SlideScreenUp"), ("ActorLabel", "Player")));
        bool slideClean = sounds is [{ SpecName: "music_0_fanfare", DelaySeconds: { Min: 4f, Max: 4f }, VolumeCategory: 7 }];
        sounds.Clear(); director.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "Bubbles"), ("ActorLabel", "BathyDummy")));
        bool bubblesClean = sounds.Count == 0 && visuals is [{ SpecName: "IntroBatBubbles" }];
        sounds.Clear(); bool cutRejected = !director.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "1_At_IThink"), ("ActorLabel", "Player"))) && sounds.Count == 0;
        sounds.Clear(); director.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "SparkLoop"), ("ActorLabel", "SignMarker")));
        bool derivedOk = sounds is [{ SpecName: "ambience_common_spark_loop" }];
        sounds.Clear(); director.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "SparkLoop"), ("ActorLabel", "UnknownMarker")));
        bool unknownFallbackOk = sounds is [{ SpecName: "ambience_common_spark_loop" }];
        sounds.Clear(); director.PlayRadioLogEffect("1_At_RadioLog");
        bool radioOk = sounds is [{ SpecName: "vo_R_1_At_RadioLog", VolumeCategory: 9, IsVoiceOrSpeech: true }];
        sounds.Clear(); director.HandleWorldAction(Req("ActionAISpeech", ("SpeechEventLabel", "1_Br_Line"), ("ActorLabel", "Splicer")));
        bool speechOk = sounds is [{ SpecName: "vo_S_1_Br_Line", VolumeCategory: 13, IsVoiceOrSpeech: true }];
        sounds.Clear(); director.HandleActorEffectNotify(1.0, 50, "PlaneTail", new AnimationEffectNotify(1.0f, "TailSparkingSound", false));
        bool notifyOk = sounds is [{ SpecName: "machines_damage_sparks", ActorRef: 50 }];

        check("audio_pr1_four_channels_and_source_class_filtering",
            slideClean && bubblesClean && cutRejected && derivedOk && unknownFallbackOk && radioOk && speechOk && notifyOk,
            $"slide={slideClean}, bubbles={bubblesClean}, cut={cutRejected}, derived={derivedOk}, unknown={unknownFallbackOk}, radio={radioOk}, speech={speechOk}, notify={notifyOk}");
    }

    private static void CheckForcedPlayerMoveInterpolation(Action<string, bool, string?> check)
    {
        var interp = new ForcedPlayerMoveInterpolator();
        bool instantOk = !interp.Begin(new("TeleportMarker1", null, null, null) { ActionRef = 10 }) && !interp.IsActive;

        var timed = new ForcedPlayerMoveRequest("BathyDummy", "PlayerSocket", 300f, 60000f) { ActionRef = 5153 };
        bool began = interp.Begin(timed) && interp.IsActive &&
            MathF.Abs(interp.LinearSpeedMetersPerSecond - 3.0f) < 1e-4f &&
            MathF.Abs(interp.AngularSpeedRadiansPerSecond - 60000f * MathF.Tau / 65536f) < 1e-3f;

        Vector3 pos = Vector3.Zero, targetPos = new(3.0f, 0f, 0f);
        float yaw = MathF.PI - 0.2f, targetYaw = -MathF.PI + 0.2f, pitch = 0.5f;
        bool d1 = interp.Step(0.5f, pos, yaw, pitch, targetPos, targetYaw, 0f, out pos, out yaw, out pitch);
        bool midOk = !d1 && interp.IsActive && MathF.Abs(pos.X - 1.5f) < 0.02f &&
            MathF.Abs(MathF.IEEERemainder(yaw - targetYaw, MathF.Tau)) < 0.01f && MathF.Abs(pitch) < 0.01f;
        bool d2 = interp.Step(0.5f, pos, yaw, pitch, targetPos, targetYaw, 0f, out pos, out yaw, out pitch);
        bool endOk = d2 && !interp.IsActive && Vector3.Distance(pos, targetPos) < 1e-4f;

        interp.Begin(timed);
        bool cancelOk = interp.Cancel() == 5153 && !interp.IsActive;
        var waits = new ScriptActionWaits(new CutsceneDirector(), new RadioLogAndViewTriggerDirector([], []), new WorldEffectsDirector());
        var req = new WorldActionRequest(0, 1, 5153, "ActionForcePlayerMove", new Dictionary<string, object?>(), []);
        waits.RecordForcedMoveCompleted(5153);
        bool doneBefore = waits.IsComplete(req, true);
        waits.RecordForcedMoveStarted(5153);
        bool reuseOk = doneBefore && !waits.IsComplete(req, true);
        check("audio_pr1_forced_player_move_interpolates_at_authored_rates",
            instantOk && began && midOk && endOk && cancelOk && reuseOk,
            $"instant={instantOk}, began={began}, mid={midOk}, end={endOk}, cancel={cancelOk}, reuse={reuseOk}");
    }

    private static void CheckFilteredStateZeroSkippedInSyntheticPackage(Action<string, bool, string?> check)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["None"] = 0 };
        var exports = new List<(string Name, int Class, byte[] Payload)>();
        int AddCls(string n) { names.TryAdd(n, names.Count); exports.Add((n, 0, [])); return exports.Count; }
        int AddObj(string n, int c, Action<BinaryWriter> tags)
        {
            names.TryAdd(n, names.Count);
            exports.Add((n, c, Encode(w => { w.Write(4); w.Write(3); tags(w); FName(w, "None"); })));
            return exports.Count;
        }

        int sCls = AddCls("SoundEffectSpecification"), vCls = AddCls("VisualEffectSpecification");
        int srCls = AddCls("EventResponse_SoundEffectsSubsystem"), vrCls = AddCls("EventResponse_VisualEffectsSubsystem");
        int enEm = AddCls("EnabledEmitter"), disEm = AddCls("DisabledEmitter");

        void AddSound(string sp, string clip) => AddObj(sp, sCls, w => Tag(w, "SoundSpecs", PropertyKind.Array, a =>
        { Compact(a, 1); Tag(a, "SoundName", PropertyKind.Str, s => { Compact(s, clip.Length + 1); s.Write(Encoding.Unicode.GetBytes(clip + '\0')); }); FName(a, "None"); }));
        void AddVis(string sp, int em) => AddObj(sp, vCls, w => Tag(w, "EffectClass", PropertyKind.Array, a => { Compact(a, 1); Compact(a, em); }));
        void AddResp(string n, int rc, string sp, int sc, byte fs) => AddObj(n, rc, w =>
        {
            Tag(w, "Event", PropertyKind.Name, nw => FName(nw, "ScriptTrigger"));
            Tag(w, "Tag", PropertyKind.Name, nw => FName(nw, "SharedCue"));
            FName(w, "FilteredState"); w.Write((byte)PropertyKind.Byte); w.Write(fs);
            Tag(w, "Specification", PropertyKind.Array, a =>
            { Compact(a, 1); Tag(a, "SpecificationType", PropertyKind.Name, nw => FName(nw, sp)); Tag(a, "SpecificationClass", PropertyKind.Object, ow => Compact(ow, sc)); FName(a, "None"); });
        });

        AddSound("EnabledSoundSpec", "EnabledClip"); AddSound("DisabledSoundSpec", "DisabledClip");
        AddVis("EnabledVisualSpec", enEm); AddVis("DisabledVisualSpec", disEm);
        AddResp("RespSoundEnabled", srCls, "EnabledSoundSpec", sCls, 1); AddResp("RespSoundDisabled", srCls, "DisabledSoundSpec", sCls, 0);
        AddResp("RespVisEnabled", vrCls, "EnabledVisualSpec", vCls, 1); AddResp("RespVisDisabled", vrCls, "DisabledVisualSpec", vCls, 0);

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(new byte[64]);
        byte[] expTbl = Encode(w =>
        {
            foreach (var e in exports)
            {
                Compact(w, e.Class); Compact(w, 0); w.Write(0L); FName(w, e.Name); w.Write(0L);
                Compact(w, e.Payload.Length); if (e.Payload.Length > 0) Compact(w, (int)ms.Position);
                w.Write(0); bw.Write(e.Payload);
            }
        });
        int nameOff = (int)ms.Position;
        foreach (string n in names.Keys) { Compact(bw, n.Length + 1); bw.Write(Encoding.Unicode.GetBytes(n + '\0')); bw.Write(0L); }
        int expOff = (int)ms.Position;
        bw.Write(expTbl);
        ms.Position = 0;
        bw.Write(UnrealPackage.Magic); bw.Write((ushort)141); bw.Write((ushort)56); bw.Write(0);
        bw.Write(names.Count); bw.Write(nameOff); bw.Write(exports.Count); bw.Write(expOff); bw.Write(0); bw.Write(expOff);

        string tmp = Path.Combine(Path.GetTempPath(), $"ds_audio_pr1_filter_{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(tmp, ms.ToArray());
            var cat = EffectsCatalogReader.Read(new UnrealPackage(tmp));
            var sounds = cat.TryGetScriptTriggerSounds("SharedCue");
            var visuals = cat.TryGetVisuals("SharedCue");
            bool noDisabledFallback = cat.TryGetScriptTriggerSounds("DisabledSoundSpec").Count == 0 && cat.TryGetSoundSpec("DisabledSoundSpec") is not null;
            check("audio_pr1_filtered_state_zero_skipped_for_sound_and_visual",
                sounds is [{ SpecName: "EnabledSoundSpec" }] && visuals is [{ SpecName: "EnabledVisualSpec", EffectClassName: "EnabledEmitter" }] && noDisabledFallback,
                $"sounds=[{string.Join(",", sounds.Select(s => s.SpecName))}], visuals=[{string.Join(",", visuals.Select(v => v.SpecName))}], noDisabledFallback={noDisabledFallback}");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }

        void Tag(BinaryWriter w, string f, PropertyKind k, Action<BinaryWriter> body)
        { byte[] b = Encode(body); FName(w, f); w.Write((byte)(0x50 | (byte)k)); w.Write(checked((byte)b.Length)); w.Write(b); }
        void FName(BinaryWriter w, string n) { if (!names.TryGetValue(n, out int i)) names[n] = i = names.Count; Compact(w, i); w.Write(0); }
    }

    private static void CheckThreeMapsFilteringChannelsAndCategories(string originalRoot, Action<string, bool, string?> check)
    {
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");

        {
            var pkg = new UnrealPackage(Path.Combine(mapsDir, "0-Lighthouse.bsm"));
            var cat = EffectsCatalogReader.Read(pkg, defaults);
            static bool Eq(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
            var sw = cat.TryGetScriptTriggerSounds("LighthouseBathySwitch");
            bool swOk = sw.All(s => !Eq(s.SpecName, "music_0_BathRide")) && sw.Any(s => Eq(s.SpecName, "scripted_0_bathLever"));
            bool rideOk = cat.TryGetScriptTriggerSounds("BathyLaunch").Any(s => Eq(s.SpecName, "music_0_BathRide") && s.IsLocal && MathF.Abs(s.DelaySeconds.Min - 33.5f) < 0.01f);
            var up = cat.TryGetScriptTriggerSounds("SlideScreenUp");
            bool upOk = up.Any(s => Eq(s.SpecName, "music_0_fanfare") && MathF.Abs(s.DelaySeconds.Min - 4.0f) < 0.01f) && up.All(s => !Eq(s.SpecName, "vo_1_pa_announcer_start"));
            var down = cat.TryGetScriptTriggerSounds("SlideScreenDown");
            bool downOk = down.Any(s => Eq(s.SpecName, "scripted_0_slideEnd")) && down.All(s => !Eq(s.SpecName, "vo_1_pa_announcer_start"));

            var dir = new WorldEffectsDirector(cat);
            var played = new List<SoundEffectRequest>();
            dir.SoundEffectRequested += played.Add;
            foreach (string line in new[] { "1_At_DontKnow", "1_Jy_ImGoin", "1_Jy_MiddleOcean", "1_Jy_HowYouKnow", "1_At_IThink", "1_Jy_OneMore", "1_At_PlaneCrash", "1_At_WatchOut", "1_At_GetToBath", "1_Jy_Kidding", "1_At_SomeoneComes", "1_At_NawCantBe" })
                dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", line), ("ActorLabel", "Player")));
            bool noCutLines = played.Count == 0;
            dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "Bubbles"), ("ActorLabel", "BathyDummy")));
            bool noBubblesLeak = played.Count == 0;
            dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "Slide1Audio"), ("ActorLabel", "Player")));
            dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "AtlasJohnnyConvoA"), ("ActorLabel", "Player")));
            bool voOk = played.Any(s => Eq(s.SpecName, "vo_S_1_Ry_BathySpeech") && s.VolumeCategory == 13) && played.Any(s => Eq(s.SpecName, "vo_S_1_At_BathyConvoA") && s.VolumeCategory == 13);
            int logsOk = StoryTriggerAndLogReader.ReadRadioLogs(pkg, defaults).Count(log => cat.TryGetLogPlayedSounds(log.EffectTag).Count > 0);
            bool cat9 = cat.TryGetLogPlayedSounds("1_At_RyanIntro").Any(s => s.VolumeCategory == 9);
            played.Clear();
            dir.HandleActorEffectNotify(1.0, 0, "PlaneTail", new AnimationEffectNotify(1.0f, "TailSparkingSound", false));
            bool notifyOk = played.Any(s => Eq(s.SpecName, "machines_damage_sparks"));
            check("audio_pr1_real_0_lighthouse_timing_filtering_and_channels",
                swOk && rideOk && upOk && downOk && noCutLines && noBubblesLeak && voOk && logsOk == 478 && cat9 && notifyOk,
                $"sw={swOk}, ride={rideOk}, up={upOk}, down={downOk}, cut={noCutLines}, bub={noBubblesLeak}, vo={voOk}, logs={logsOk}, cat9={cat9}, notify={notifyOk}");
        }

        {
            var pkg = new UnrealPackage(Path.Combine(mapsDir, "1-Welcome.bsm"));
            var cat = EffectsCatalogReader.Read(pkg, defaults);
            var dir = new WorldEffectsDirector(cat);
            var played = new List<SoundEffectRequest>();
            dir.SoundEffectRequested += played.Add;
            dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "1_BathesphereConversation"), ("ActorLabel", "Player")));
            bool convoOk = played.Any(s => s.SpecName.Equals("vo_S_1_Jy_PleaseMister", StringComparison.OrdinalIgnoreCase) && MathF.Abs(s.DelaySeconds.Min - 2.4f) < 0.01f);
            played.Clear();
            dir.HandleWorldAction(Req("ActionAISpeech", ("SpeechEventLabel", "1_Br_NawCharley"), ("ActorLabel", "Brute")));
            dir.HandleWorldAction(Req("ActionAISpeech", ("SpeechEventLabel", "1_Jy_Death"), ("ActorLabel", "Johnny")));
            bool speechOk = played.Any(s => s.SpecName.Equals("vo_S_1_Br_NawCharley", StringComparison.OrdinalIgnoreCase)) && played.Any(s => s.SpecName.Equals("vo_S_1_Jy_Death", StringComparison.OrdinalIgnoreCase));
            played.Clear();
            dir.HandleHandSoundNotify(new AnimationEffectNotify(6.03f, "EveArmJab", false));
            bool handOk = played is [{ SpecName: "player_eve_arm_jab", IsLocal: true }];
            int logsOk = StoryTriggerAndLogReader.ReadRadioLogs(pkg, defaults).Count(log => cat.TryGetLogPlayedSounds(log.EffectTag).Count > 0);
            check("audio_pr1_real_1_welcome_channels_and_logs_intact", convoOk && speechOk && handOk && logsOk == 478, $"convo={convoOk}, speech={speechOk}, hand={handOk}, logs={logsOk}");
        }

        {
            var pkg = new UnrealPackage(Path.Combine(mapsDir, "1-Medical.bsm"));
            var cat = EffectsCatalogReader.Read(pkg, defaults);
            var dir = new WorldEffectsDirector(cat, resolveActorClasses: (_, l) => l == "FoyerLight1" ? ["Light"] : l == "SignSparkMarker" ? ["TrainingMarker"] : []);
            var played = new List<SoundEffectRequest>();
            dir.SoundEffectRequested += played.Add;
            dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "LightsOn"), ("ActorLabel", "FoyerLight1")));
            bool lightsOk = played is [{ SpecName: "scripted_1_lightsOnShort" }];
            played.Clear(); dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "sparksloop"), ("ActorLabel", "SignSparkMarker")));
            bool sparkOk = played is [{ SpecName: "ambience_common_spark_loop" }];
            played.Clear();
            bool edgeOk = !dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "SteinmanReveal"), ("ActorLabel", "Player"))) &&
                !dir.HandleWorldAction(Req("ActionPlayEffect", ("EffectTag", "BeingUsed"), ("ActorLabel", "SteinmanTurretButton"))) && played.Count == 0;
            check("audio_pr1_real_1_medical_filtering_and_edge_cases", lightsOk && sparkOk && edgeOk, $"lights={lightsOk}, spark={sparkOk}, edge={edgeOk}");
        }
    }

    private static WorldActionRequest Req(string action, params (string Key, object? Value)[] args) =>
        new(0, 1, 1, action, args.ToDictionary(i => i.Key, i => i.Value, StringComparer.OrdinalIgnoreCase), []);

    private static byte[] Encode(Action<BinaryWriter> write) { using var ms = new MemoryStream(); using var w = new BinaryWriter(ms); write(w); return ms.ToArray(); }

    private static void Compact(BinaryWriter bw, int value)
    {
        bool neg = value < 0; uint v = (uint)(neg ? -value : value);
        byte b0 = (byte)((v & 0x3Fu) | (neg ? 0x80u : 0u) | ((v >> 6) > 0 ? 0x40u : 0u));
        bw.Write(b0); v >>= 6;
        while (v > 0) { byte bn = (byte)((v & 0x7Fu) | ((v >> 7) > 0 ? 0x80u : 0u)); bw.Write(bn); v >>= 7; }
    }
}
