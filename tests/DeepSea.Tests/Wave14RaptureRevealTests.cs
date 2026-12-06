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
            }
        }

        check("wave14_maps_radio_volume_category_13_bindings",
            totalRadioCat13 > 100,
            $"totalRadioCat13={totalRadioCat13}");
    }
}
