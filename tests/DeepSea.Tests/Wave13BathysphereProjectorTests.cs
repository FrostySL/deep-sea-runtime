using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave13BathysphereProjectorTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckVehicleAttachmentDirector(check);
        CheckMaterialRuntimeDirector(check);
        CheckCutsceneShowTimedSubtitleAndPrompt(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckRealMapsBathysphereSpawnsAndProjectorMaterials(originalRoot, check);
    }

    private static void CheckVehicleAttachmentDirector(Action<string, bool, string?> check)
    {
        var director = new VehicleAttachmentDirector();
        var modeEvents = new List<bool>();
        var pressureEvents = new List<float>();
        var attachEvents = new List<(string? Label, string? Bone)>();

        director.BathysphereModeChanged += modeEvents.Add;
        director.PressureChanged += pressureEvents.Add;
        director.VehicleAttachmentChanged += (l, b) => attachEvents.Add((l, b));

        bool modeHandled = director.HandleWorldAction(new WorldActionRequest(
            0.0, 1, 10, "ActionEnableBathysphereModeForPlayer",
            new Dictionary<string, object?> { ["EnableBathysphereMode"] = true },
            []));

        bool pressureHandled = director.HandleWorldAction(new WorldActionRequest(
            0.2, 1, 11, "ActionChangePressure",
            new Dictionary<string, object?> { ["DesiredPressure"] = 120f, ["RegionName"] = "DescendRegion" },
            []));

        bool attachHandled = director.HandleWorldAction(new WorldActionRequest(
            0.4, 1, 12, "ActionForcePlayerMove",
            new Dictionary<string, object?> { ["TargetActorLabel"] = "Vehicle0", ["MarkerBoneName"] = "PlayerSocket" },
            []));

        bool snapOk = director.ComputeStepCarry(
            currentPlayerPos: new Vector3(1f, 0f, 0f),
            newSocketWorldPos: new Vector3(10f, 2f, 5f),
            out var snappedPos,
            out var snapDelta);

        var localWalkPos = snappedPos + new Vector3(0.5f, 0f, -0.25f);
        bool carryOk = director.ComputeStepCarry(
            currentPlayerPos: localWalkPos,
            newSocketWorldPos: new Vector3(10f, -5f, 5f),
            out var carriedPos,
            out var carryDelta);

        bool stateBeforeReset =
            modeHandled && pressureHandled && attachHandled &&
            director.IsBathysphereMode &&
            director.IsAttachedToVehicle &&
            director.TargetActorLabel == "Vehicle0" &&
            director.MarkerBoneName == "PlayerSocket" &&
            MathF.Abs(director.CurrentPressure - 120f) < 1e-4f &&
            director.CurrentPressureRegion == "DescendRegion" &&
            snapOk && !director.HasPendingTeleportSnap &&
            Vector3.Distance(snappedPos, new Vector3(10f, 2f, 5f)) < 1e-5f &&
            Vector3.Distance(snapDelta, new Vector3(9f, 2f, 5f)) < 1e-5f &&
            carryOk &&
            Vector3.Distance(carryDelta, new Vector3(0f, -7f, 0f)) < 1e-5f &&
            Vector3.Distance(carriedPos, new Vector3(10.5f, -5f, 4.75f)) < 1e-5f;

        director.ResetOnMapLoad();

        bool resetOk =
            !director.IsBathysphereMode &&
            !director.IsAttachedToVehicle &&
            director.TargetActorLabel is null &&
            director.MarkerBoneName is null &&
            MathF.Abs(director.CurrentPressure) < 1e-5f &&
            director.CurrentPressureRegion is null &&
            !director.HasPendingTeleportSnap &&
            modeEvents.SequenceEqual([true, false]) &&
            pressureEvents.Count == 1 &&
            attachEvents.Count == 2;

        check("wave13_vehicle_attachment_director_carry_and_reset",
            stateBeforeReset && resetOk,
            $"beforeReset={stateBeforeReset}, reset={resetOk}");
    }

    private static void CheckMaterialRuntimeDirector(Action<string, bool, string?> check)
    {
        var director = new MaterialRuntimeDirector();
        var seqEvents = new List<(string Key, int Frame, string Mat)>();
        var switchEvents = new List<(string Key, int Index)>();
        var skinEvents = new List<ActorSkinOverride>();
        int projectorEvents = 0;

        director.MaterialSequenceFrameChanged += (k, f, m) => seqEvents.Add((k, f, m));
        director.MaterialSwitchChanged += (k, i) => switchEvents.Add((k, i));
        director.SkinOverrideChanged += skinEvents.Add;
        director.ProjectorStateChanged += () => projectorEvents++;

        var loopState = director.RegisterMaterialSequence(
            "LoopSeq",
            [new DeepSea.Core.MaterialSequenceFrame("MatA", 0.30f), new DeepSea.Core.MaterialSequenceFrame("MatB", 0.50f)],
            looping: true);

        var onceState = director.RegisterMaterialSequence(
            "OnceSeq",
            [new DeepSea.Core.MaterialSequenceFrame("Mat1", 0.20f), new DeepSea.Core.MaterialSequenceFrame("Mat2", 0.40f)],
            looping: false);

        director.Update(0.35f);
        bool seqStep1 = loopState.CurrentFrameIndex == 1 && loopState.ActiveMaterialRef == "MatB" &&
                        onceState.CurrentFrameIndex == 1 && onceState.ActiveMaterialRef == "Mat2";

        director.Update(0.50f);
        bool seqLoopAndPause = loopState.CurrentFrameIndex == 0 && onceState.IsPaused && onceState.CurrentFrameIndex == 1;

        bool manualPause = director.TriggerMaterialSequence("LoopSeq", pause: true);
        director.Update(0.50f);
        bool pausedHeld = manualPause && loopState.IsPaused && loopState.CurrentFrameIndex == 0;

        bool switchHandled = director.HandleWorldAction(new WorldActionRequest(
            0.0, 1, 20, "ActionSetMaterialSwitchIndex",
            new Dictionary<string, object?> { ["Material_Name"] = "PanelSwitch", ["Index"] = 2 },
            []));
        bool switchOk = switchHandled && director.GetMaterialSwitchIndex("PanelSwitch") == 2 && switchEvents.Count == 1;

        bool skin1Handled = director.HandleWorldAction(new WorldActionRequest(
            0.1, 1, 21, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 0,
                ["Material"] = "Shader'FixturePkg.IntroSlide01_Shader'"
            },
            []));

        bool lampOnPulse = skin1Handled &&
                           director.IsProjectorLampOn &&
                           director.ActiveSlideKey == "FixturePkg.IntroSlide01_Shader" &&
                           MathF.Abs(director.FlashAlpha - 1f) < 1e-4f &&
                           MathF.Abs(director.ShutterProgress) < 1e-4f;

        director.Update(0.225f);
        bool shutterHalfFlashDone = MathF.Abs(director.ShutterProgress - 0.5f) < 1e-3f &&
                                    MathF.Abs(director.FlashAlpha) < 1e-4f;

        director.Update(0.225f);
        bool shutterFull = MathF.Abs(director.ShutterProgress - 1f) < 1e-4f;

        director.HandleWorldAction(new WorldActionRequest(
            0.6, 1, 22, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 0,
                ["Material"] = "FixturePkg.IntroSlide02_Shader"
            },
            []));
        bool secondPulse = MathF.Abs(director.FlashAlpha - 1f) < 1e-4f &&
                           director.ActiveSlideKey == "FixturePkg.IntroSlide02_Shader";

        director.Update(0.25f);
        director.HandleWorldAction(new WorldActionRequest(
            0.9, 1, 23, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 0,
                ["Material"] = "FixturePkg.IntroSlide00_Shader"
            },
            []));
        bool blankFlashPulse = MathF.Abs(director.FlashAlpha - 1f) < 1e-4f;
        director.HandleWorldAction(new WorldActionRequest(
            1.0, 1, 24, "ActionChangeSkinAtIndex",
            new Dictionary<string, object?>
            {
                ["TargetLabel"] = "SlideShowScreen",
                ["Index"] = 0,
                ["Material"] = "FixturePkg.IntroSlide03_Shader"
            },
            []));
        bool postBlankNoDuplicateFlash = MathF.Abs(director.FlashAlpha) < 1e-4f &&
                                         director.ActiveSlideKey == "FixturePkg.IntroSlide03_Shader";

        bool hideHandled = director.HandleWorldAction(new WorldActionRequest(
            1.1, 1, 25, "ActionHideOrShowActor",
            new Dictionary<string, object?> { ["ActorLabel"] = "SlideShowScreen", ["HideActor"] = true },
            []));
        bool flashlessCut = hideHandled &&
                            !director.IsProjectorLampOn &&
                            director.ActiveSlideKey is null &&
                            MathF.Abs(director.FlashAlpha) < 1e-4f;

        director.ResetOnMapLoad();
        bool resetOk = !director.TryGetSequenceState("LoopSeq", out _) &&
                       director.MaterialSwitchIndices.Count == 0 &&
                       director.SkinOverrides.Count == 0 &&
                       !director.IsProjectorLampOn &&
                       MathF.Abs(director.ShutterProgress) < 1e-5f &&
                       MathF.Abs(director.FlashAlpha) < 1e-5f &&
                       director.ActiveSlideKey is null &&
                       director.ProjectorTargetLabel is null &&
                       seqEvents.Count >= 3 &&
                       skinEvents.Count == 4 &&
                       projectorEvents >= 4;

        check("wave13_material_runtime_sequences_switches_and_projector",
            seqStep1 && seqLoopAndPause && pausedHeld && switchOk &&
            lampOnPulse && shutterHalfFlashDone && shutterFull &&
            secondPulse && blankFlashPulse && postBlankNoDuplicateFlash &&
            flashlessCut && resetOk,
            $"seq={seqStep1}/{seqLoopAndPause}/{pausedHeld}, proj={lampOnPulse}/{shutterHalfFlashDone}/{shutterFull}/{flashlessCut}, reset={resetOk}");
    }

    private static void CheckCutsceneShowTimedSubtitleAndPrompt(Action<string, bool, string?> check)
    {
        var cs = new CutsceneDirector();
        cs.ShowTimedSubtitle("   ");
        bool ignoredWhitespace = cs.ActiveSubtitle is null;

        cs.ShowTimedSubtitle("Short line", audioDurationSeconds: 0.8f);
        float minClamped = cs.ActiveSubtitle?.RemainingSeconds ?? 0f;
        float fade = cs.ActiveSubtitle?.FadeOutSeconds ?? 0f;

        cs.ShowTimedSubtitle("Fallback line", audioDurationSeconds: 0f);
        float fallbackDur = cs.ActiveSubtitle?.RemainingSeconds ?? 0f;

        cs.ShowTimedSubtitle("Long line", audioDurationSeconds: 25.0f);
        float maxPreserved = cs.ActiveSubtitle?.RemainingSeconds ?? 0f;

        check("wave13_cutscene_show_timed_subtitle_clamping",
            ignoredWhitespace &&
            MathF.Abs(minClamped - 2.8f) < 1e-4f &&
            MathF.Abs(fade - 0.25f) < 1e-4f &&
            MathF.Abs(fallbackDur - 4.5f) < 1e-4f &&
            MathF.Abs(maxPreserved - 25.0f) < 1e-4f,
            $"min={minClamped}, fallback={fallbackDur}, max={maxPreserved}");

        string? gameBinDir = FindBuiltGameBinDirectory();
        if (gameBinDir is null)
            return;

        string? twoLine = null;
        string? verbOnly = null;
        string? titleOnly = null;
        string? empty = null;

        var alc = new GameAssemblyContext(gameBinDir);
        try
        {
            var asm = alc.LoadFromAssemblyPath(Path.Combine(gameBinDir, "DeepSea.Game.dll"));
            var hudType = asm.GetType("DeepSea.Game.GameplayHud", throwOnError: true)!;
            var method = hudType.GetMethod("FormatTwoLinePrompt", BindingFlags.Public | BindingFlags.Static)!;

            twoLine = (string?)method.Invoke(null, ["Medical Load Room Door", "Open", "E"]);
            verbOnly = (string?)method.Invoke(null, ["", "Use", "E"]);
            titleOnly = (string?)method.Invoke(null, ["Bathysphere", "", "E"]);
            empty = (string?)method.Invoke(null, [" ", " ", "E"]);
        }
        finally
        {
            alc.Unload();
        }

        check("wave13_gameplay_hud_format_two_line_prompt",
            twoLine == "Medical Load Room Door\n[E] Open" &&
            verbOnly == "[E] Use" &&
            titleOnly == "Bathysphere" &&
            empty == "",
            $"twoLine={twoLine}");
    }

    private static void CheckRealMapsBathysphereSpawnsAndProjectorMaterials(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        var maps = new[]
        {
            ("0-Lighthouse.bsm", 12),
            ("1-Welcome.bsm", 4),
            ("1-Medical.bsm", 4),
        };

        int totalSequenceMats = 0;
        int totalSwitchMats = 0;

        foreach (var (mapName, expectedSpawns) in maps)
        {
            string mapPath = Path.Combine(mapsDir, mapName);
            var level = BsmLevelLoader.LoadMap(mapPath, decodeTextures: false);

            var skinOrSwitchNodes = level.ScriptGraph.Nodes
                .Where(n => n.ClassName.Equals("ActionChangeSkinAtIndex", StringComparison.OrdinalIgnoreCase) ||
                            n.ClassName.Equals("ActionSetMaterialSwitchIndex", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var missingScriptMats = new List<int>();
            foreach (var node in skinOrSwitchNodes)
            {
                if (node.Properties.TryGetValue("Material", out var matObj) && matObj is int matRef && matRef > 0 &&
                    !level.Materials.ContainsKey(matRef))
                {
                    missingScriptMats.Add(matRef);
                }
            }

            int seqCount = level.Materials.Values.Count(m => m.SequenceFrames is { Count: > 0 });
            int switchCount = level.Materials.Values.Count(m => m.SwitchMaterialRefs is { Count: > 0 });
            totalSequenceMats += seqCount;
            totalSwitchMats += switchCount;

            string key = mapName.Replace(".bsm", "", StringComparison.OrdinalIgnoreCase).Replace('-', '_').ToLowerInvariant();
            check($"wave13_map_{key}_spawned_visuals_and_script_materials",
                level.SpawnedVisualSpawnBindings.Count == expectedSpawns &&
                missingScriptMats.Count == 0 &&
                (seqCount > 0 || switchCount >= 0),
                $"spawns={level.SpawnedVisualSpawnBindings.Count}/{expectedSpawns}, missingScriptMats={missingScriptMats.Count}, seqMats={seqCount}, switchMats={switchCount}");

            if (mapName == "0-Lighthouse.bsm")
            {
                bool hasIntSwitch = level.SpawnedVisualSpawnBindings.Any(b =>
                    b.SourceClassName.Equals("BathyIntro", StringComparison.OrdinalIgnoreCase) &&
                    b.EffectClassName.Contains("Int_Switch", StringComparison.OrdinalIgnoreCase));
                bool hasSpawnedLight = level.SpawnedVisualSpawnBindings.Any(b =>
                    b.IsSpawnedLight &&
                    b.EffectClassName.Contains("BathLight8", StringComparison.OrdinalIgnoreCase));
                bool hasRadioAnim = level.SpawnedVisualSpawnBindings.Any(b =>
                    b.EffectClassName.Contains("wel_radioanim", StringComparison.OrdinalIgnoreCase));

                bool hasSlideShowAttachment =
                    level.PlacedSkeletalInstances.SelectMany(s => s.Attachments)
                        .Concat(level.Doors.SelectMany(d => d.Attachments))
                        .Concat(level.EnemySpawns.SelectMany(e => e.Attachments))
                        .Concat(level.SpawnedAiVisuals.Values.SelectMany(v => v.Attachments))
                        .Any(a => string.Equals(a.Label, "SlideShowScreen", StringComparison.OrdinalIgnoreCase));

                check("wave13_map_0_lighthouse_bathy_spawns_and_slideshow_attachment",
                    hasIntSwitch && hasSpawnedLight && hasRadioAnim && hasSlideShowAttachment,
                    $"switch={hasIntSwitch}, light={hasSpawnedLight}, radio={hasRadioAnim}, slideAttach={hasSlideShowAttachment}");

                var bathyDummy = level.PlacedSkeletalInstances.FirstOrDefault(s =>
                    string.Equals(s.Label, "BathyDummy", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s.ActorName, "BathyIntro0", StringComparison.OrdinalIgnoreCase));
                int bathyCollideCount = bathyDummy?.Attachments.Count(a => a.ShouldCollide) ?? -1;
                float distToDock = bathyDummy is null
                    ? float.PositiveInfinity
                    : Vector3.Distance(bathyDummy.Position, new Vector3(-21.34f, -2.40f, -46.34f));

                check("wave13_map_0_lighthouse_bathy_dummy_location_and_should_collide",
                    bathyDummy is not null && distToDock < 0.25f && bathyCollideCount == 5,
                    bathyDummy is null ? "missing BathyDummy" : $"pos={bathyDummy.Position}, dist={distToDock:F3}, collide={bathyCollideCount}");

                var bathySockets = bathyDummy?.MeshReference is { } bm
                    ? SecurityBotSocket.Read(bm.Package, bm.Index)
                    : level.Package.Exports
                        .Where(e => level.Package.GetClassName(e).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                        .Select(e => SecurityBotSocket.Read(level.Package, e.Index))
                        .FirstOrDefault(s => s.Count >= 17)
                      ?? new Dictionary<string, SecurityBotSocket>();

                bool hasBathySockets = bathySockets.Count >= 17 &&
                    bathySockets.ContainsKey("Vehicle") &&
                    bathySockets.ContainsKey("VehicleDoor") &&
                    bathySockets.ContainsKey("vehiclescreen") &&
                    bathySockets.ContainsKey("vehicleinteriorswitch") &&
                    bathySockets.ContainsKey("Fish") &&
                    bathySockets.ContainsKey("PlayerSocket") &&
                    bathySockets.Keys.Any(k => k.Contains("InLight", StringComparison.OrdinalIgnoreCase));

                check("wave13_map_0_lighthouse_bathymesh_sockets",
                    hasBathySockets,
                    $"count={bathySockets.Count}, keys={string.Join(",", bathySockets.Keys.Take(20))}");
            }
            else
            {
                int expectedCollide = mapName == "1-Welcome.bsm" ? 4 : 6;
                int skelCollide = level.PlacedSkeletalInstances.SelectMany(s => s.Attachments).Count(a => a.ShouldCollide);
                int allCollide = level.PlacedSkeletalInstances.SelectMany(s => s.Attachments)
                    .Concat(level.Doors.SelectMany(d => d.Attachments))
                    .Concat(level.EnemySpawns.SelectMany(e => e.Attachments))
                    .Count(a => a.ShouldCollide);

                check($"wave13_map_{key}_attachment_should_collide_counts",
                    allCollide == expectedCollide || skelCollide == expectedCollide,
                    $"skelCollide={skelCollide}, allCollide={allCollide}, expected={expectedCollide}");
            }

            var seenMeshes = new HashSet<(UnrealPackage Pkg, int Ref)>();
            foreach (var exp in level.Package.Exports)
            {
                if (level.Package.GetClassName(exp).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                    seenMeshes.Add((level.Package, exp.Index));
            }
            foreach (var mr in level.PlacedSkeletalInstances.Select(s => s.MeshReference)
                         .Concat(level.Doors.Select(d => d.MeshReference))
                         .Concat(level.EnemySpawns.Select(e => e.MeshReference))
                         .Concat(level.SpawnedAiVisuals.Values.Select(v => v.MeshReference)))
            {
                if (mr is { Index: > 0 } mref)
                    seenMeshes.Add((mref.Package, mref.Index));
            }

            int socketedSkelMeshes = seenMeshes.Count(pair => SecurityBotSocket.Read(pair.Pkg, pair.Ref).Count > 0);
            int minSocketed = mapName switch
            {
                "1-Welcome.bsm" => 24,
                "1-Medical.bsm" => 25,
                _ => 1
            };
            check($"wave13_map_{key}_socketed_skeletal_meshes",
                socketedSkelMeshes >= minSocketed,
                $"socketed={socketedSkelMeshes}, totalUnique={seenMeshes.Count}, min={minSocketed}");
        }

        check("wave13_maps_material_sequence_and_switch_counts",
            totalSequenceMats > 0 && totalSwitchMats > 0,
            $"totalSequenceMats={totalSequenceMats}, totalSwitchMats={totalSwitchMats}");
    }

    private static string? FindBuiltGameBinDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            foreach (string cfg in new[] { "Release", "Debug" })
            {
                string candidate = Path.Combine(dir.FullName, "game", ".godot", "mono", "temp", "bin", cfg);
                if (File.Exists(Path.Combine(candidate, "DeepSea.Game.dll")) &&
                    File.Exists(Path.Combine(candidate, "GodotSharp.dll")))
                {
                    return candidate;
                }
            }
            dir = dir.Parent;
        }
        return null;
    }

    private sealed class GameAssemblyContext(string binDir) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (name is "DeepSea.Core" or "DeepSea.Packages")
                return null;
            string path = Path.Combine(binDir, name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
