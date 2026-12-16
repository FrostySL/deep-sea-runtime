using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave14RaptureRevealTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckPassiveScriptedAiNeverAttacksAndReachesGoal(check);
        CheckRadioPortraitSuppressedWhenHudHidden(check);
        CheckMaterialAnimatorsColorCycleAndSwitch(check);
        CheckScriptedSequenceStartupLoopDetection(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckRealMapsRevealMaterialsSpawnsRadioAndTransition(originalRoot, check);
    }

    private static void CheckPassiveScriptedAiNeverAttacksAndReachesGoal(Action<string, bool, string?> check)
    {
        var ai = new EnemyAiUnit("PassiveFixture", EnemyArchetype.BigDaddy, Vector3.Zero, 0f)
        {
            IsPassiveScriptedAi = true
        };
        var reached = new List<(string Id, string? Goal)>();
        ai.MovementGoalReached += (id, g) => reached.Add((id, g));

        bool anyAttack = false;
        bool anyNonPatrol = false;
        for (int i = 0; i < 10; i++)
        {
            var step = ai.Step(0.1f, new Vector3(1.5f, 0f, 0f), playerVisible: true, nav: null);
            if (step.PerformedAttack || step.BecameAlert) anyAttack = true;
            if (ai.State != EnemyBehaviorState.Patrol) anyNonPatrol = true;
        }

        ai.ApplyHit(10f, isShock: false, isWrench: false);
        if (ai.State != EnemyBehaviorState.Patrol) anyNonPatrol = true;

        ai.SetScriptedMoveGoal(new Vector3(4.5f, 0f, 0f), shouldRun: false, shouldBeAggressive: true, goalName: "WalkEnd");
        for (int i = 0; i < 40 && ai.HasScriptedMoveGoal; i++)
        {
            var step = ai.Step(0.1f, new Vector3(2.0f, 0f, 0f), playerVisible: true, nav: null);
            if (step.PerformedAttack || step.BecameAlert) anyAttack = true;
            if (ai.State != EnemyBehaviorState.Patrol) anyNonPatrol = true;
        }

        check("wave14_enemy_passive_scripted_ai_never_attacks_and_reaches_goal",
            !anyAttack &&
            !anyNonPatrol &&
            !ai.HasScriptedMoveGoal &&
            reached.Count == 1 &&
            reached[0].Id == "PassiveFixture" &&
            reached[0].Goal == "WalkEnd" &&
            Vector3.Distance(ai.Position, new Vector3(4.5f, 0f, 0f)) < 0.85f,
            $"attack={anyAttack}, nonPatrol={anyNonPatrol}, reached={reached.Count}, pos={ai.Position}");
    }

    private static void CheckRadioPortraitSuppressedWhenHudHidden(Action<string, bool, string?> check)
    {
        var logDef = new RadioLogDefinition("FixtureLog", "Pkg.FixtureLog", "LogEffect", "LT_Quest", "Speaker", "Title", AutoPlayWhenReceived: false);
        var director = new RadioLogAndViewTriggerDirector([logDef], []);
        var hudEvents = new List<bool>();
        director.HudHiddenChanged += hudEvents.Add;

        bool started = director.StartRadioLog("FixtureLog");
        bool visibleInitially = started &&
                                director.ActiveRadioLog is not null &&
                                !director.IsRadioPortraitSuppressed &&
                                director.IsActiveRadioPortraitVisible;

        director.SetHudHidden(true);
        bool suppressedWhileActive = director.ActiveRadioLog is not null &&
                                     director.IsRadioPortraitSuppressed &&
                                     !director.IsActiveRadioPortraitVisible;

        director.SetHudHidden(false);
        bool restoredWhenShown = director.ActiveRadioLog is not null &&
                                 !director.IsRadioPortraitSuppressed &&
                                 director.IsActiveRadioPortraitVisible;

        check("wave14_radio_portrait_suppressed_while_hud_hidden",
            visibleInitially && suppressedWhileActive && restoredWhenShown && hudEvents.SequenceEqual([true, false]),
            $"init={visibleInitially}, suppressed={suppressedWhileActive}, restored={restoredWhenShown}, events={hudEvents.Count}");
    }

    private static void CheckMaterialAnimatorsColorCycleAndSwitch(Action<string, bool, string?> check)
    {
        var diffuseAnim = new MaterialUvAnimator(0.5f, -0.25f, 0f, 0f, 0, 0, 0f);
        var emissiveAnim = new MaterialUvAnimator(0f, 0f, 2f, 2f, 1, 1, 1.5f);
        var colorCycle = new MaterialColorCycle(2.0f, [new UnrealColor(255, 0, 0, 255), new UnrealColor(0, 255, 255, 255)]);

        var mat = new ResolvedMaterial(
            1, "Pkg.AnimatedNeon", "Shader", MaterialShaderKind.Standard, MaterialBlendMode.Additive, false,
            10, 0, 0, 0, 0, 0, 0, 11, 0, 0, 0, 0,
            new UnrealColor(255, 255, 255, 255), new UnrealColor(255, 200, 100, 255),
            1.5f, 0.5f, 0.5f, 1f, 256, 256)
        {
            DiffuseUvAnimator = diffuseAnim,
            EmissiveUvAnimator = emissiveAnim,
            EmissiveColorCycle = colorCycle
        };

        bool materialPropsOk =
            mat.DiffuseUvAnimator == diffuseAnim &&
            mat.EmissiveUvAnimator == emissiveAnim &&
            mat.EmissiveColorCycle is { DurationSeconds: 2.0f, Colors.Count: 2 };

        var runtime = new MaterialRuntimeDirector();
        var switchChanges = new List<(string Key, int Index)>();
        runtime.MaterialSwitchChanged += (k, i) => switchChanges.Add((k, i));

        bool h1 = runtime.HandleWorldAction(new WorldActionRequest(
            0.0, 1, 50, "ActionSetMaterialSwitchIndex",
            new Dictionary<string, object?> { ["Material_Name"] = "Pkg.SwitchMat", ["Index"] = 3 },
            []));
        int idx3 = runtime.GetMaterialSwitchIndex("Pkg.SwitchMat");

        bool h2 = runtime.HandleWorldAction(new WorldActionRequest(
            0.5, 1, 51, "ActionSetMaterialSwitchIndex",
            new Dictionary<string, object?> { ["Material_Name"] = "Pkg.SwitchMat", ["Index"] = 0 },
            []));
        int idx0 = runtime.GetMaterialSwitchIndex("Pkg.SwitchMat");

        check("wave14_material_uv_animator_color_cycle_and_switch",
            materialPropsOk && h1 && idx3 == 3 && h2 && idx0 == 0 && switchChanges.Count == 2,
            $"props={materialPropsOk}, idx3={idx3}, idx0={idx0}, events={switchChanges.Count}");
    }

    private static void CheckScriptedSequenceStartupLoopDetection(Action<string, bool, string?> check)
    {
        var dir = Directory.CreateTempSubdirectory("deepsea-seq-loop-");
        try
        {
            var names = new List<string> { "None" };
            var exports = new List<(string Name, int Class, int Super, int Outer, byte[] Payload)>();
            string pkgPath = Path.Combine(dir.FullName, "Fixture.u");
            int cls = Add("FixtureActor");
            int infLoopStart = Add("InfLoopStartup", cls, Actor(playOnStartup: true, min: 0f, max: 0f, runNext: 0, clip: "IdleLoop"));
            int infLoopDisabled = Add("InfLoopNotStartup", cls, Actor(playOnStartup: false, min: 0f, max: 0f, runNext: 0, clip: "IdleLoop"));
            int oneShotStart = Add("OneShotStartup", cls, Actor(playOnStartup: true, min: 1f, max: 1f, runNext: -1, clip: "OneShot"));
            int countedStart = Add("CountedStartup", cls, Actor(playOnStartup: true, min: 3f, max: 3f, runNext: 1, clip: "Counted"));
            int explicitLoopStart = Add("ExplicitLoopStartup", cls, Actor(playOnStartup: true, min: 1f, max: 1f, runNext: -1, clip: "Explicit", bLoop: true));
            int emptyGroupStart = Add("EmptyGroupStartup", cls, Actor(playOnStartup: true, min: 0f, max: 0f, runNext: 0, clip: null));
            RemasteredSceneryOverlayTests.WritePackage(pkgPath, 141, names, exports, []);

            var pkg = new UnrealPackage(pkgPath);
            bool ReadLoop(int idx)
            {
                var props = PropertyReader.ReadObjectProperties(pkg, pkg.GetExport(idx)!, out _, isActor: true);
                return ScriptedSequenceReader.HasStartupLoopGroup(pkg, props);
            }

            bool r1 = ReadLoop(infLoopStart);
            bool r2 = ReadLoop(infLoopDisabled);
            bool r3 = ReadLoop(oneShotStart);
            bool r4 = ReadLoop(countedStart);
            bool r5 = ReadLoop(explicitLoopStart);
            bool r6 = ReadLoop(emptyGroupStart);
            check("wave14_scripted_sequence_startup_loop_detection",
                r1 && !r2 && !r3 && !r4 && r5 && !r6,
                $"infStart={r1} infNoStart={r2} oneShot={r3} counted={r4} bLoop={r5} empty={r6}");

            int Add(string name, int classIdx = 0, byte[]? payload = null)
            {
                NameIndex(name);
                exports.Add((name, classIdx, 0, 0, payload ?? []));
                return exports.Count;
            }

            byte[] Actor(bool playOnStartup, float min, float max, int runNext, string? clip, bool bLoop = false) => Encode(w =>
            {
                w.Write(4); w.Write(3);
                Bool(w, "bPlayOnStartup", playOnStartup);
                byte[] groupBytes = Encode(gw =>
                {
                    byte[] rangeBytes = Encode(rw =>
                    {
                        Float(rw, "Min", min);
                        Float(rw, "Max", max);
                        Name(rw, "None");
                    });
                    Struct(gw, "LoopCount", "Range", rangeBytes);
                    Int(gw, "RunNext", runNext);
                    if (bLoop) Bool(gw, "bLoop", true);
                    if (clip is not null)
                    {
                        byte[] animsBytes = Encode(aw =>
                        {
                            Compact(aw, 1);
                            FNameProp(aw, "Animation", clip);
                            Name(aw, "None");
                        });
                        ArrayProp(gw, "ScriptedAnimations", animsBytes);
                    }
                    Name(gw, "None");
                });
                byte[] seqBytes = Encode(sw => { Compact(sw, 1); sw.Write(groupBytes); });
                ArrayProp(w, "ScriptedSequence", seqBytes);
                Name(w, "None");
            });

            void Bool(BinaryWriter w, string f, bool v) { Name(w, f); w.Write((byte)((v ? 0x80 : 0) | (int)PropertyKind.Bool)); }
            void Float(BinaryWriter w, string f, float v) { Name(w, f); w.Write((byte)0x24); w.Write(v); }
            void Int(BinaryWriter w, string f, int v) { Name(w, f); w.Write((byte)0x22); w.Write(v); }
            void FNameProp(BinaryWriter w, string f, string v)
            {
                byte[] body = Encode(bw => Name(bw, v));
                Name(w, f); w.Write((byte)(0x50 | (int)PropertyKind.Name)); w.Write((byte)body.Length); w.Write(body);
            }
            void Struct(BinaryWriter w, string f, string s, byte[] body)
            {
                Name(w, f); w.Write((byte)(0x50 | (int)PropertyKind.Struct)); Name(w, s); w.Write((byte)body.Length); w.Write(body);
            }
            void ArrayProp(BinaryWriter w, string f, byte[] body)
            {
                Name(w, f); w.Write((byte)(0x50 | (int)PropertyKind.Array)); w.Write((byte)body.Length); w.Write(body);
            }
            int NameIndex(string n) { int i = names.IndexOf(n); if (i >= 0) return i; names.Add(n); return names.Count - 1; }
            void Name(BinaryWriter w, string n) { Compact(w, NameIndex(n)); w.Write(0); }
            static byte[] Encode(Action<BinaryWriter> fn) { using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms); fn(bw); return ms.ToArray(); }
            static void Compact(BinaryWriter w, int v)
            {
                int sign = v < 0 ? 128 : 0; v = Math.Abs(v);
                w.Write((byte)(sign | (v & 63) | (v > 63 ? 64 : 0)));
                for (v >>= 6; v > 0; v >>= 7) w.Write((byte)((v & 127) | (v > 127 ? 128 : 0)));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void CheckRealMapsRevealMaterialsSpawnsRadioAndTransition(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        int totalRadioCat13 = 0;

        foreach (string mapName in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            var level = BsmLevelLoader.LoadMap(mapPath, decodeTextures: false);

            int diffuseAnimCount = level.Materials.Values.Count(m => m.DiffuseUvAnimator is not null);
            int emissiveAnimCount = level.Materials.Values.Count(m => m.EmissiveUvAnimator is not null);
            int colorCycleCount = level.Materials.Values.Count(m => m.EmissiveColorCycle is { Colors.Count: > 0 });

            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();
            check($"wave14_map_{key}_uv_animators_and_color_cycles",
                diffuseAnimCount > 0 && emissiveAnimCount > 0 && colorCycleCount > 0,
                $"diffuse={diffuseAnimCount}, emissive={emissiveAnimCount}, cycle={colorCycleCount}");

            var pannerOrRotators = level.Materials.Values
                .SelectMany(m => new[] { m.DiffuseUvAnimator, m.EmissiveUvAnimator })
                .Where(a => a is not null &&
                            (MathF.Abs(a.UPan) > 0f || MathF.Abs(a.VPan) > 0f || MathF.Abs(a.RotateSpeedRadPerSec) > 0f))
                .Cast<MaterialUvAnimator>()
                .ToList();
            int badScaleAnimators = pannerOrRotators.Count(a =>
                a.ScaleWaveformU == 0 && a.ScaleWaveformV == 0 &&
                (a.ScaleU != 0f || a.ScaleV != 0f));
            check($"wave14_map_{key}_panner_rotator_zero_scale_when_no_waveform",
                pannerOrRotators.Count > 0 && badScaleAnimators == 0,
                $"pannerOrRotators={pannerOrRotators.Count}, badScale={badScaleAnimators}");

            var catalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package);
            int mapRadioCat13 = catalog.SoundEffects.Values
                .SelectMany(list => list)
                .Where(b => b.VolumeCategory == 13)
                .Select(b => b.SpecName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            totalRadioCat13 += mapRadioCat13;

            if (mapName == "0-Lighthouse.bsm")
            {
                bool hasFishLoop1 = level.PlacedSkeletalInstances.Any(s =>
                    (s.Label?.Contains("FishSchoolA", StringComparison.OrdinalIgnoreCase) == true ||
                     s.ActorName.Contains("FishSchoolA", StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(s.StartingPoseAnimation, "Loop1", StringComparison.OrdinalIgnoreCase));

                var rosie = level.SpawnedAiVisuals.Values.FirstOrDefault(v =>
                    v.AiTypeName.Contains("LIGHTHOUSEONLY_BigRosie", StringComparison.OrdinalIgnoreCase));
                bool hasBigRosieSpawn = rosie is not null &&
                                        rosie.IsPassiveScriptedAi &&
                                        MathF.Abs(rosie.DrawScale - 2.5f) < 1e-4f;

                check("wave14_map_0_lighthouse_fish_loop1_and_big_rosie",
                    hasFishLoop1 && hasBigRosieSpawn,
                    $"fishLoop1={hasFishLoop1}, bigRosie={hasBigRosieSpawn} (key={rosie?.AiTypeName}, passive={rosie?.IsPassiveScriptedAi}, scale={rosie?.DrawScale})");

                bool hasChangeLevel = level.ScriptGraph.Nodes.Any(n =>
                    n.ClassName.Equals("ActionChangeLevel", StringComparison.OrdinalIgnoreCase) &&
                    n.Properties.Values.Any(v => v?.ToString()?.Contains("1-welcome", StringComparison.OrdinalIgnoreCase) == true));
                bool hasCinematicFade = level.ScriptGraph.Nodes.Any(n =>
                    n.ClassName.Equals("ActionCinematicFadeView", StringComparison.OrdinalIgnoreCase));
                bool hasFadeVolume = level.ScriptGraph.Nodes.Any(n =>
                    n.ClassName.Equals("ActionFadeVolumeOverride", StringComparison.OrdinalIgnoreCase));

                check("wave14_map_0_lighthouse_level_transition_actions",
                    hasChangeLevel && hasCinematicFade && hasFadeVolume,
                    $"changeLevel={hasChangeLevel}, cinematicFade={hasCinematicFade}, fadeVolume={hasFadeVolume}");

                var whale = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "Whale", StringComparison.OrdinalIgnoreCase));
                var squid = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "Squid", StringComparison.OrdinalIgnoreCase));
                var fishScatter = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "FishSchoolB_Scatter1", StringComparison.OrdinalIgnoreCase));
                int fishADecoCount = level.PlacedSkeletalInstances.Count(s =>
                    s.IsSkeletalDecoration &&
                    string.Equals(s.StartingPoseAnimation, "Loop1", StringComparison.OrdinalIgnoreCase));
                check("wave14_map_0_lighthouse_setpiece_ambient_and_oneshot_flags",
                    whale is { IsSkeletalDecoration: false, PlaysOnStartup: false, HasStartupLoopGroup: false, StartingPoseAnimation: "Whale_swimpath" } &&
                    squid is { IsSkeletalDecoration: false, PlaysOnStartup: false, HasStartupLoopGroup: false, StartingPoseAnimation: "GiantSquid_Path" } &&
                    fishScatter is { IsSkeletalDecoration: false, PlaysOnStartup: true, HasStartupLoopGroup: true } &&
                    fishADecoCount == 11,
                    $"whale=({whale?.IsSkeletalDecoration},{whale?.HasStartupLoopGroup},{whale?.StartingPoseAnimation}) " +
                    $"squid=({squid?.IsSkeletalDecoration},{squid?.HasStartupLoopGroup},{squid?.StartingPoseAnimation}) " +
                    $"fishScatter=({fishScatter?.PlaysOnStartup},{fishScatter?.HasStartupLoopGroup}) fishADeco={fishADecoCount}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                var welcomeBat = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "WelcomeBat", StringComparison.OrdinalIgnoreCase));
                var floodBuckle = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "Wel_FloodDoorBuckle", StringComparison.OrdinalIgnoreCase));
                int fishADeco = level.PlacedSkeletalInstances.Count(s => s.IsSkeletalDecoration);
                int scatterLoops = level.PlacedSkeletalInstances.Count(s =>
                    s.ClassName.Equals("FishSchoolB_Scatter", StringComparison.OrdinalIgnoreCase) && s.HasStartupLoopGroup);
                check("wave14_map_1_welcome_setpiece_ambient_and_oneshot_flags",
                    welcomeBat is { IsSkeletalDecoration: false, PlaysOnStartup: false, HasStartupLoopGroup: false, StartingPoseAnimation: "WelcomeBat_Anim" } &&
                    floodBuckle is { PlaysOnStartup: true, HasStartupLoopGroup: false } &&
                    fishADeco >= 1 && scatterLoops == 3,
                    $"welcomeBat=({welcomeBat?.HasStartupLoopGroup},{welcomeBat?.StartingPoseAnimation}) floodBuckle={floodBuckle?.HasStartupLoopGroup} fishADeco={fishADeco} scatterLoops={scatterLoops}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                var livewire = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    s.ClassName.Equals("Welcome_Livewire", StringComparison.OrdinalIgnoreCase));
                var iceMelt = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "IceMeltA", StringComparison.OrdinalIgnoreCase));
                int fishADeco = level.PlacedSkeletalInstances.Count(s => s.IsSkeletalDecoration);
                check("wave14_map_1_medical_setpiece_ambient_and_oneshot_flags",
                    livewire is { IsSkeletalDecoration: false, PlaysOnStartup: true, HasStartupLoopGroup: true } &&
                    iceMelt is { IsSkeletalDecoration: false, PlaysOnStartup: false, HasStartupLoopGroup: false, StartingPoseAnimation: "IceBulge_Melt" } &&
                    fishADeco >= 1,
                    $"livewire=({livewire?.PlaysOnStartup},{livewire?.HasStartupLoopGroup}) iceMelt=({iceMelt?.HasStartupLoopGroup},{iceMelt?.StartingPoseAnimation}) fishADeco={fishADeco}");
            }
        }

        check("wave14_maps_radio_volume_category_13_bindings",
            totalRadioCat13 > 100,
            $"totalRadioCat13={totalRadioCat13}");
    }
}
