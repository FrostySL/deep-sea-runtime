using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave4SceneDataTests
{
    private static readonly string[] Names =
    [
        "None", "ScriptedAnimations", "Animation", "Open", "Close", "Rate", "bLoop",
        "WaitSeconds", "TriggerEvent", "AtMark", "bHoldFinalPose", "LoopCount", "Range", "Min", "Max",
        "AnimationName", "PoseName"
    ];

    public static void RunUnit(Action<string, bool, string?> check)
    {
        var directory = Directory.CreateTempSubdirectory("deepsea-scene-");
        try
        {
            var package = MakeNameTablePackage(Path.Combine(directory.FullName, "fixture.bsm"));
            CheckSequences(package, check);
            CheckStartingPose(package, check);
            CheckPlayerStartSelection(package, check);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckSequences(UnrealPackage package, Action<string, bool, string?> check)
    {
        byte[] opening = Encode(writer =>
        {
            writer.Write((byte)1);
            WriteTag(writer, "Animation", 0x56);
            writer.Write((byte)5);
            WriteName(writer, "Open");
            WriteTag(writer, "Rate", 0x24);
            writer.Write(1.5f);
            WriteTag(writer, "TriggerEvent", 0x56);
            writer.Write((byte)5);
            WriteName(writer, "AtMark");
            WriteTag(writer, "bHoldFinalPose", 0x83);
            WriteName(writer, "None");
        });
        byte[] repeats = Encode(writer =>
        {
            WriteTag(writer, "Min", 0x24);
            writer.Write(2f);
            WriteTag(writer, "Max", 0x24);
            writer.Write(3f);
            WriteName(writer, "None");
        });
        byte[] valid = Encode(writer =>
        {
            writer.Write((byte)2);
            WriteTag(writer, "ScriptedAnimations", 0x59);
            writer.Write((byte)opening.Length);
            writer.Write(opening);
            WriteTag(writer, "LoopCount", 0x5A);
            WriteName(writer, "Range");
            writer.Write((byte)repeats.Length);
            writer.Write(repeats);
            WriteName(writer, "None");

            WriteTag(writer, "Animation", 0x56);
            writer.Write((byte)5);
            WriteName(writer, "Close", number: 2);
            WriteTag(writer, "bLoop", 0x03);
            WriteTag(writer, "WaitSeconds", 0x24);
            writer.Write(0.25f);
            WriteName(writer, "None");
        });
        check("wave4_sequence_reads_nested_groups_and_tagged_steps_in_order",
            ScriptedSequenceReader.ReadSteps(package, Sequence(valid)).SequenceEqual(
            [
                new("Open", 1.5f, true, 0f, "AtMark", true),
                new("Close1", 1f, false, 0.25f, null, false)
            ]), null);

        byte[] timed = Encode(writer =>
        {
            writer.Write((byte)1);
            WriteTag(writer, "WaitSeconds", 0x24);
            writer.Write(2f);
            WriteName(writer, "None");
        });
        check("wave4_sequence_retains_wait_without_animation",
            ScriptedSequenceReader.ReadSteps(package, Sequence(timed)).SequenceEqual(
                [new(null, 1f, false, 2f, null, false)]), null);

        check("wave4_sequence_empty_absent_and_unexpected_arrays_are_safe",
            ScriptedSequenceReader.ReadSteps(package, new PropertyBag()).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence([])).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence([0])).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence(valid, PropertyKind.Struct)).Count == 0, null);

        // Corrupt the count inside the first group's ScriptedAnimations payload.
        byte[] badNested = (byte[])valid.Clone();
        badNested[8] = 16;
        check("wave4_sequence_rejects_corruption_without_partial_results",
            ScriptedSequenceReader.ReadSteps(package, Sequence([0x81])).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence(valid[..^5])).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence([.. valid, 0])).Count == 0 &&
            ScriptedSequenceReader.ReadSteps(package, Sequence(badNested)).Count == 0, null);

        var defaults = Sequence([0x40]);
        defaults.Add(new("AnimSequence", 0, PropertyKind.Name, null, "  nOnE ", []));
        defaults.Add(new("DefaultAnim", 0, PropertyKind.Name, null, " Rest ", []));
        defaults.Add(new("Empty", 0, PropertyKind.Name, null, "  ", []));
        check("wave4_sequence_cleans_names_and_uses_actor_fallback_animation",
            ScriptedSequenceReader.ReadCleanName(defaults, "AnimSequence") is null &&
            ScriptedSequenceReader.ReadCleanName(defaults, "Empty") is null &&
            ScriptedSequenceReader.ReadSteps(package, defaults).SequenceEqual(
                [new("Rest", 1f, false, 0f, null, false)]), null);
    }

    private static void CheckStartingPose(UnrealPackage package, Action<string, bool, string?> check)
    {
        var properties = new PropertyBag();
        properties.Add(new("StartingPose", 0, PropertyKind.Struct, "PoseData", null, Pose("None")));
        check("placed_actor_reads_static_starting_pose_without_a_sequence",
            ScriptedSequenceReader.ReadStartingAnimation(package, properties) == "Open" &&
            ScriptedSequenceReader.ReadSteps(package, properties).Count == 0, null);

        properties.Add(new("StartingPose", 0, PropertyKind.Struct, "PoseData", null, Pose("AtMark")));
        check("placed_actor_does_not_replace_an_authored_named_pose_with_frame_zero",
            ScriptedSequenceReader.ReadStartingAnimation(package, properties) is null, null);

        byte[] Pose(string poseName) => Encode(writer =>
        {
            WriteTag(writer, "AnimationName", 0x56);
            writer.Write((byte)5);
            WriteName(writer, "Open");
            WriteTag(writer, "PoseName", 0x56);
            writer.Write((byte)5);
            WriteName(writer, poseName);
            WriteName(writer, "None");
        });
    }

    private static void CheckPlayerStartSelection(UnrealPackage package, Action<string, bool, string?> check)
    {
        var level = new BsmLevelData("fixture", package.FilePath, package, [], [], [], [], [], [],
            [], [], [], [], [], [], [], null, null, [], new([], []), [], [], null!);
        var disabled = new LevelPlayerStart(1, "Disabled", Vector3.Zero, 0f) { Enabled = false };
        var backtrack = new LevelPlayerStart(2, "Backtrack", Vector3.One, 0f) { IsBacktrack = true };
        var primary = new LevelPlayerStart(3, "Primary", Vector3.One, 0f);
        var alternative = new LevelPlayerStart(4, "Alternative", Vector3.One, 0f);

        check("wave4_start_empty_level_returns_null", level.SelectPrimaryPlayerStart() is null, null);
        level.PlayerStarts.Add(disabled);
        check("wave4_start_falls_back_to_first_disabled", level.SelectPrimaryPlayerStart() == disabled, null);
        level.PlayerStarts.Add(backtrack);
        check("wave4_start_falls_back_to_enabled_backtrack", level.SelectPrimaryPlayerStart() == backtrack, null);
        level.PlayerStarts.AddRange([primary, alternative]);
        check("wave4_start_selects_first_enabled_non_backtrack", level.SelectPrimaryPlayerStart() == primary, null);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string maps = Path.Combine(root, "Content", "Maps");

        (string Map, string Actor, string Label, Vector3 Position, float Yaw)[] starts =
        [
            ("0-Lighthouse", "PlayerStart1", "UnderwaterStart", new(5.02f, -29.6138f, 11.84f), MathF.PI / 2),
            ("1-Welcome", "PlayerStart0", "PlayerStart0", new(22.44f, -13.375f, -60.36f), 0f),
            ("1-Medical", "PlayerStart0", "MedicalStart", new(-173.2f, 77.783f, 12.72f), -MathF.PI),
            ("4-Recreation", "PlayerStart2", "PlayerStart0", new(-24.32f, -10.71f, -35.84f), -MathF.PI / 2)
        ];
        string catalog = Path.Combine(root, "Content", "BulkContent", "Catalog.bdc");
        var originalBulk = File.Exists(catalog) ? new BulkTextureCatalog(catalog) : null;

        foreach (var (map, actor, label, position, yaw) in starts)
        {
            string mapPath = Path.Combine(maps, map + ".bsm");
            if (!File.Exists(mapPath))
            {
                check($"wave4_real_{map}_primary_start", false, $"Map missing: {mapPath}");
                continue;
            }

            var level = BsmLevelLoader.LoadMap(mapPath, originalBulk, decodeTextures: map == "1-Welcome");
            var start = level.SelectPrimaryPlayerStart();
            var sequenced = level.PlacementMetadata.Where(instance => instance.ScriptedSequenceSteps.Count > 0).ToArray();
            int actions = level.ScriptGraph.Nodes.Count(node => node.ClassName == "ActionControlScriptedSequence");
            Console.WriteLine(FormattableString.Invariant(
                $"  WAVE4_REAL {map}: primary={start?.ActorName}/{start?.Label} at {start?.Position}, yaw={start?.YawRadians}; markers={level.MarkersByLabel.Count}, sequence actions={actions}, sequenced placements={sequenced.Length}, steps={sequenced.Sum(instance => instance.ScriptedSequenceSteps.Count)}"));
            check($"wave4_real_{map}_primary_start",
                start is { Enabled: true, IsBacktrack: false } && start.ActorName == actor && start.Label == label &&
                Vector3.Distance(start.Position, position) < 0.02f && MathF.Abs(start.YawRadians - yaw) < 0.001f &&
                level.MarkersByLabel.TryGetValue(label, out var marker) && marker.ActorExportRef == start.ActorExportRef, null);

            switch (map)
            {
                case "0-Lighthouse":
                    VerifyClips(level, "YSign", DefaultSteps("Y_Fall"), check);
                    VerifyClips(level, "Int_FrontDoor0", DefaultSteps("FrontDoor_Open", "FrontDoor_Close", "FrontDoor_Closed"),
                        check, useActorMetadata: true);
                    break;
                case "1-Welcome":
                    CheckWelcome(level, actions, check);
                    break;
                case "1-Medical":
                    check("wave4_real_medical_backtrack_is_preserved",
                        level.PlayerStarts.Any(candidate => candidate is { Label: "Backtrack_MedicalStart", IsBacktrack: true }),
                        null);
                    var tonic = level.MarkersByLabel.GetValueOrDefault("CremationGeneTonic");
                    check("wave4_real_medical_marker_and_explicit_label_priority",
                        tonic is { AttachTag: "MeatTray", Tag: "PhysicalPlasmidPickup" } &&
                        level.MarkersByLabel.GetValueOrDefault(tonic.ActorName) is
                            { ActorName: "PhysicalPlasmidPickup2", Label: "PhysicalPlasmidPickup0" }, null);
                    Console.WriteLine($"  WAVE4_REAL Medical marker: {tonic}");
                    VerifyClips(level, "TunnelBlock", [new("BHBuckle_Bent", 1f, true, 0f, null, false)], check);
                    VerifyClips(level, "IceMeltA", DefaultSteps("IceBulge_Melt"), check);
                    VerifyClips(level, "IceMeltB", DefaultSteps("IceBulge_Melt"), check);
                    VerifyClips(level, "Door_DoorOnBot", DefaultSteps("CloseOnHead", "SlidingStoreDoorStuck"),
                        check, useActorMetadata: true);
                    break;
                case "4-Recreation":
                    var button = level.MarkersByLabel.GetValueOrDefault("ButtonLift02");
                    check("wave4_real_recreation_marker_static_and_enemy_tags",
                        button is { AttachTag: "ConnectTwo", Tag: "ReactiveActor" } &&
                        level.MarkersByLabel.GetValueOrDefault(button.ActorName) == button &&
                        level.Instances.Any(instance => instance is { ActorName: "StaticMeshActor768",
                            AttachTag: "AdmirerStatue1", Tag: "StaticMeshActor" }) &&
                        level.EnemySpawns.Any(spawn => spawn is { Label: "RopeDancer1",
                            AttachTag: "RopeDancer1", IsScriptedActor: true }), null);
                    Console.WriteLine($"  WAVE4_REAL Recreation marker: {button}");
                    VerifyClips(level, "IceMeltOpaque",
                        [new("IceTransMelt_Up", 1f, true, 0f, null, false), new("IceTransMelt_Melt", 1f, false, 0f, null, false)],
                        check);
                    VerifyClips(level, "Rec_BathyLeave0", DefaultSteps("BathyLeave_Leave"), check);
                    break;
            }
        }
    }

    private static void CheckWelcome(BsmLevelData level, int actions, Action<string, bool, string?> check)
    {
        check("wave4_real_welcome_disabled_start_is_preserved",
            level.PlayerStarts.Any(start => start is { ActorName: "PlayerStart1", Enabled: false }), null);
        var crawler = level.EnemySpawns.SingleOrDefault(spawn => spawn.Label == "WelcomeBabyJaneCrawler0");
        var spawners = level.EnemySpawns.Where(spawn => spawn.ActorName is "AggressorSpawner0" or "AggressorSpawner1").ToArray();
        var turret = level.EnemySpawns.SingleOrDefault(spawn => spawn.ActorName == "TurretSpawner5");
        check("wave4_real_welcome_scripted_actor_spawner_and_enemy_attachment_tags",
            level.EnemySpawns.Count == 14 && crawler is { IsScriptedActor: true } &&
            spawners.Length == 2 && spawners.All(spawn => !spawn.IsScriptedActor && spawn.InitiallyHidden) &&
            turret is { IsScriptedActor: false, InitiallyHidden: true, AttachTag: "TurretPlatform", Tag: "TurretSpawner" },
            null);

        var sphere = level.PlacedSkeletalInstances.SingleOrDefault(instance => instance.ActorName == "Wel_BathySphere2");
        var attachments = sphere?.Attachments ?? [];
        var albedos = attachments.Where(attachment => level.StaticMeshes.ContainsKey(attachment.StaticMeshRef))
            .SelectMany(attachment => level.StaticMeshes[attachment.StaticMeshRef].Sections)
            .Select(section => level.Materials.GetValueOrDefault(section.MaterialRef)?.AlbedoTextureRef ?? 0)
            .Where(texture => texture > 0).Distinct().ToArray();
        int decoded = albedos.Count(level.Textures.ContainsKey);
        check("wave4_real_welcome_bathysphere_attachments_have_meshes_and_decoded_albedos",
            sphere is { Tag: "Wel_BathySphere" } && attachments.Count == 4 &&
            attachments.All(attachment => attachment.SocketName == "Bone01" &&
                level.StaticMeshes.ContainsKey(attachment.StaticMeshRef)) && albedos.Length > 0 && decoded == albedos.Length,
            $"{attachments.Count} attachments, {decoded}/{albedos.Length} albedos");
        Console.WriteLine($"  WAVE4_REAL Welcome: {crawler?.ActorName}/{crawler?.Label} scripted={crawler?.IsScriptedActor}; " +
            $"{sphere?.ActorName} attachments={attachments.Count} at Bone01, decoded albedos={decoded}/{albedos.Length}");

        var water = level.MarkersByLabel.GetValueOrDefault("WaterPourMarker");
        var ryan = level.MarkersByLabel.GetValueOrDefault("RyanRoomSpawner3");
        string[] targets = ["JonnyKillerEscapePointOne", "PlaneHitLookMarker", "SheetingWaterMarker", "TunnelExitDoorAISpawner"];
        check("wave4_real_welcome_resolves_marker_aliases_transforms_and_attachment",
            ryan is { ClassName: "PathNode" } && level.MarkersByLabel.GetValueOrDefault("ryanroomspawner3") == ryan &&
            level.MarkersByLabel.GetValueOrDefault(ryan.ActorName) == ryan &&
            Vector3.Distance(ryan.Position, new(-128.04f, 16.37f, 47.84f)) < 0.02f &&
            MathF.Abs(ryan.YawRadians + MathF.PI / 2) < 0.001f &&
            water is { AttachTag: "BathysphereSlot", Tag: "Marker" } &&
            level.MarkersByLabel.GetValueOrDefault(water.ActorName) == water &&
            targets.All(level.MarkersByLabel.ContainsKey), null);
        Console.WriteLine($"  WAVE4_REAL Welcome markers: {water}; {ryan}; {string.Join(", ", targets)}");

        VerifyClips(level, "Wel_BHDoorBuckle0", DefaultSteps("BHBuckle_Norm", "BHBuckle_Buckle", "BHBuckle_Bent"), check);
        VerifyClips(level, "CrackingGlassA1", DefaultSteps("CrackGlass_PreCrack", "CrackGlass_Cracking", "CrackGlass_PostCrack"), check);
        VerifyClips(level, "Wel_TunnelCollapse0",
            DefaultSteps("TunnelCollapse_PreCol", "TunnelCollapse_Col", "TunnelCollapse_PostCol"), check);
        VerifyClips(level, "Welcome_ElevatorFall1", DefaultSteps("ElevatorFall_Up", "ElevatorFall_Fall", "ElevatorFall_Land"), check);
        var elevator = level.PlacementMetadata.SingleOrDefault(instance => instance.Label == "Welcome_ElevatorFall1");
        var plane = level.PlacementMetadata.SingleOrDefault(instance => instance.Label == "Wel_PlaneCrash0");
        check("wave4_real_welcome_sequence_actions_and_class_defaults",
            actions == 86 && elevator?.EffectiveProperties.GetPropertyOwner("ScriptedSequence") == level.Package &&
            !PropertyReader.ReadObjectProperties(level.Package, elevator.Actor, out _, isActor: true).Contains("ScriptedSequence"),
            null);
        check("wave4_real_welcome_empty_sequence_still_uses_play_animation_action",
            plane?.EffectiveProperties.Properties.TryGet("ScriptedSequence", out var planeSequence) == true &&
            planeSequence.RawBytes.SequenceEqual(new byte[] { 0 }) &&
            level.PlacedSkeletalInstances.Any(instance => instance.Label == "Wel_PlaneCrash0" &&
                instance.ScriptedSequenceSteps.Count == 0 && instance.StartingPoseAnimation == "PlaneCrash_Up") &&
            level.ScriptGraph.Nodes.Any(node => node.ClassName == "ActionPlayAnimation" &&
                node.Properties.GetValueOrDefault("TargetLabel") is "Wel_PlaneCrash0" &&
                node.Properties.GetValueOrDefault("Animation") is "PlaneCrash_Crash"), null);
    }

    private static ScriptedSequenceStep[] DefaultSteps(params string[] names) =>
        names.Select(name => new ScriptedSequenceStep(name, 1f, false, 0f, null, false)).ToArray();

    private static void VerifyClips(BsmLevelData level, string label, ScriptedSequenceStep[] expected,
        Action<string, bool, string?> check, bool useActorMetadata = false)
    {
        var steps = (useActorMetadata
            ? level.PlacementMetadata.SingleOrDefault(actor => actor.Label == label)?.ScriptedSequenceSteps
            : level.PlacedSkeletalInstances.SingleOrDefault(actor => actor.Label == label)?.ScriptedSequenceSteps) ?? [];
        string detail = string.Join(", ", steps.Select(step => FormattableString.Invariant(
            $"{step.AnimationName} rate={step.Rate} loop={step.Loop} wait={step.WaitSeconds} trigger={step.TriggerEvent ?? "<none>"} hold={step.HoldFinalPose}")));
        Console.WriteLine($"  WAVE4_REAL {level.MapName} {label}: {detail}");
        check($"wave4_real_{level.MapName}_{label}_scripted_clips", steps.SequenceEqual(expected), detail);
    }

    private static PropertyBag Sequence(byte[] raw, PropertyKind kind = PropertyKind.Array)
    {
        var bag = new PropertyBag();
        bag.Add(new("ScriptedSequence", 0, kind, null, null, raw));
        return bag;
    }

    private static byte[] Encode(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    private static void WriteTag(BinaryWriter writer, string name, byte info)
    {
        WriteName(writer, name);
        writer.Write(info);
    }

    private static void WriteName(BinaryWriter writer, string name, int number = 0)
    {
        writer.Write(checked((byte)Array.IndexOf(Names, name)));
        writer.Write(number);
    }

    private static UnrealPackage MakeNameTablePackage(string path)
    {
        const int nameOffset = 64;
        byte[] names = Encode(writer =>
        {
            foreach (string name in Names)
            {
                writer.Write((byte)(name.Length + 1));
                writer.Write(Encoding.Unicode.GetBytes(name + '\0'));
                writer.Write(0L);
            }
        });

        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(UnrealPackage.Magic);
            writer.Write((ushort)141);
            writer.Write((ushort)56);
            writer.Write(0); // Package flags.
            writer.Write(Names.Length);
            writer.Write(nameOffset);
            writer.Write(0);
            writer.Write(nameOffset + names.Length);
            writer.Write(0);
            writer.Write(nameOffset + names.Length);
            stream.Position = nameOffset;
            writer.Write(names);
        }
        return new UnrealPackage(path);
    }
}
