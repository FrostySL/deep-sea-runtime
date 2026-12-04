using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave2DoorsShadersTests
{
    public static void RunGameData(string originalRoot, string? remasteredRoot, Action<string, bool, string?> check)
    {
        string mapDirectory = Path.Combine(originalRoot, "Content", "Maps");

        string originalCatalog = Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc");
        string? remasteredCatalog = remasteredRoot is not null
            ? Path.Combine(remasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc") : null;
        var originalBulk = File.Exists(originalCatalog) ? new BulkTextureCatalog(originalCatalog) : null;
        var remasteredBulk = File.Exists(remasteredCatalog) ? new BulkTextureCatalog(remasteredCatalog) : null;

        foreach (string map in new[] { "1-Welcome", "1-Medical", "4-Recreation", "0-Lighthouse" })
        {
            string path = Path.Combine(mapDirectory, map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave2_map_{map}", false, "Original map missing");
                continue;
            }

            bool isWelcome = map == "1-Welcome";
            var level = BsmLevelLoader.LoadMap(path, originalBulk, remasteredBulk, decodeTextures: isWelcome);
            var doorAttachments = level.Doors.SelectMany(door => door.Attachments).ToArray();
            var enemyAttachments = level.EnemySpawns.SelectMany(enemy => enemy.Attachments).ToArray();
            int loadedDoors = doorAttachments.Count(HasLoadedAttachment);
            int loadedEnemies = enemyAttachments.Count(HasLoadedAttachment);
            int animatedDoors = level.Doors.Count(door => door.OpenAnimationName is not null && door.CloseAnimationName is not null);
            int enemyMeshPackages = level.EnemySpawns.Select(enemy => enemy.MeshPackageName)
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
            Console.WriteLine($"  DATA  wave2_{map}: doors={level.Doors.Count}, animated={animatedDoors}, " +
                $"door attachments loaded={loadedDoors}/{doorAttachments.Length}, enemies={level.EnemySpawns.Count}, " +
                $"enemy attachments loaded={loadedEnemies}/{enemyAttachments.Length}, enemy mesh packages={enemyMeshPackages}, " +
                $"static meshes={level.StaticMeshes.Count}, skeletal meshes={level.SkeletalMeshes.Count}, " +
                $"textures={level.Textures.Count}, remastered={level.Stats.RemasteredTextureCount}");

            check($"wave2_door_attachments_{map}", level.Doors.Count > 0 && loadedDoors == doorAttachments.Length &&
                (map == "0-Lighthouse" || doorAttachments.Length > 0), $"{loadedDoors}/{doorAttachments.Length} loaded");
            check($"wave2_enemy_attachments_{map}", loadedEnemies == enemyAttachments.Length,
                $"{loadedEnemies}/{enemyAttachments.Length} loaded");

            if (map is "0-Lighthouse" or "1-Welcome" or "1-Medical")
            {
                var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
                var catalog = EffectsCatalogReader.Read(level.Package, defaults);
                var emission = catalog.TryGetVisuals("YellowEyes").FirstOrDefault(effect => effect.FacingEmission is not null);
                check($"wave2_{map}_protector_facing_emission",
                    emission is { AttachToSource: true, AttachmentBone: "eyes", FacingEmission: {
                        ActiveColor: { R: 199, G: 204, B: 6 }, IntroSeconds: 1, OutroSeconds: 3,
                        Light: { Color: { R: 250, G: 255, B: 47 }, Brightness: 1, RadiusMeters: 1.5f }
                    } }, emission?.ToString());
            }

            if (map is "1-Welcome" or "1-Medical")
            {
                var body = level.Package.Exports.FirstOrDefault(export => Matches(export.Name, "ProtectorBouncerMESH") &&
                    level.Package.GetClassName(export) == "SkeletalMesh");
                var motion = HavokRootMotionReader.ReadFromPackage(level.Package);
                var position = System.Numerics.Vector3.Zero;
                bool resolved = body is not null && SkeletalMeshReader.TryGetRestSocketPosition(
                    new(level.Package, body.Index), motion, "eyes", out position);
                var expected = new System.Numerics.Vector3(0.6914f, 1.3675f, 0f);
                check($"wave2_{map}_protector_rest_eyes_socket",
                    resolved && System.Numerics.Vector3.Distance(position, expected) < 0.001f, position.ToString());
            }

            if (isWelcome)
                CheckWelcome(level, remasteredBulk is not null, check);
            if (map == "1-Medical")
                CheckMedicalEnemyArchetypes(level, check);
            if (map == "4-Recreation")
                CheckRecreationAttachmentOverride(level, check);

            bool HasLoadedAttachment(ActorAttachment attachment)
            {
                bool hasStatic = attachment.StaticMeshRef != 0;
                bool hasSkeletal = attachment.SkeletalMeshRef != 0;
                return (hasStatic || hasSkeletal) &&
                    (!hasStatic || (level.StaticMeshes.TryGetValue(attachment.StaticMeshRef, out var staticMesh) &&
                        staticMesh.Indices.Length > 0 && staticMesh.Sections.All(section => HasMaterial(section.MaterialRef)))) &&
                    (!hasSkeletal || (level.SkeletalMeshes.TryGetValue(attachment.SkeletalMeshRef, out var skeletalMesh) &&
                        skeletalMesh.Indices.Length > 0 && skeletalMesh.Sections.All(section => HasMaterial(section.MaterialRef))));
            }

            bool HasMaterial(int reference) => reference == 0 || level.Materials.ContainsKey(reference);
        }
    }

    private static void CheckWelcome(BsmLevelData level, bool hasRemasteredCatalog,
        Action<string, bool, string?> check)
    {
        var bulkhead = FindDoor("TunnelEntranceDoor");
        check("wave2_welcome_bulkhead_leaf", bulkhead is { ClassName: "BulkheadDoors", Attachments.Count: 1 } &&
            HasStaticAttachment(bulkhead, "Door", "Gen_Doors.BH_Door"), DescribeDoor(bulkhead));

        var restaurant = FindDoor("RestaurantEntranceDoors");
        check("wave2_welcome_restaurant_leaves_and_animations",
            restaurant is { ClassName: "WelcomeDoors", Attachments.Count: 2, OpenAnimationName: "Med_DoorOPEN", CloseAnimationName: "Med_DoorCLOSE" } &&
            HasStaticAttachment(restaurant, "LeftDoor", "Gen_Doors.WelcomeDoor") &&
            HasStaticAttachment(restaurant, "rIGHTdOOR", "Gen_Doors.WelcomeDoor"), DescribeDoor(restaurant));

        var elevator = FindDoor("ElevatorAreaDoor");
        check("wave2_welcome_elevator_leaves_and_animations",
            elevator is { ClassName: "SlidingStoreDoors", Attachments.Count: 2, OpenAnimationName: "SlidingStoreDoorOpen", CloseAnimationName: "SlidingStoreDoorClose" } &&
            HasStaticAttachment(elevator, "Left", "Door_SM.LeftStoreDoor") &&
            HasStaticAttachment(elevator, "Right", "Door_SM.RightStoreDoor"), DescribeDoor(elevator));

        var gate = level.Doors.FirstOrDefault(door => door.ClassName == "AccordianGateDoor");
        check("wave2_welcome_accordion_gate_animations",
            gate is { OpenAnimationName: "AccGateAnim_OPEN", CloseAnimationName: "AccGateAnim_CLOSE" }, DescribeDoor(gate));

        var bulkheadPlacement = level.PlacementMetadata.FirstOrDefault(actor => actor.Actor.Index == bulkhead?.ActorExportRef);
        var effective = bulkheadPlacement?.EffectiveProperties;
        var inherited = effective?.Properties.GetStructArray("Attachments");
        var owner = effective?.GetPropertyOwner("Attachments");
        int inheritedLeaf = inherited is { Count: 1 } ? inherited[0].GetObjectRef("StaticMesh") : 0;
        check("wave2_welcome_attachment_default_reference_has_original_owner",
            bulkheadPlacement is not null && inheritedLeaf != 0 && owner is not null &&
            Matches(owner.GetFullName(inheritedLeaf), "Gen_Doors.BH_Door") &&
            !PropertyReader.ReadObjectProperties(level.Package, bulkheadPlacement.Actor, out _, isActor: true)
                .Contains("Attachments"), owner?.FilePath);

        foreach (var door in new[] { bulkhead, restaurant, elevator, gate }.OfType<LevelDoor>())
            Console.WriteLine($"  DATA  wave2_door {DescribeDoor(door)}");

        foreach (var (door, meshName) in new[]
        {
            (bulkhead, "BulkheadDoorANIM"), (restaurant, "Med_DoorAnim"), (elevator, "SlidingStoreDoor"), (gate, "AccGateAnimMesh")
        })
        {
            var export = level.Package.Exports.FirstOrDefault(item => Matches(item.Name, meshName) &&
                level.Package.GetClassName(item) == "SkeletalMesh");
            var mesh = export is null ? null : SkeletalMeshReader.TryRead(level.Package, export.Index);
            bool loadedByDoor = door is not null && level.SkeletalMeshes.TryGetValue(door.SkeletalMeshRef, out var loaded) &&
                Matches(loaded.Name, meshName);
            string detail = $"direct triangles={mesh?.Indices.Length / 3 ?? 0}, door ref={door?.SkeletalMeshRef ?? 0}";
            Console.WriteLine($"  DATA  wave2_skeletal {meshName}: {detail}");
            check($"wave2_welcome_skeletal_{meshName}", mesh is { Indices.Length: > 0 } && loadedByDoor, detail);
        }

        var leaves = new[] { bulkhead, restaurant, elevator }.OfType<LevelDoor>()
            .SelectMany(door => door.Attachments).Select(attachment => attachment.StaticMeshRef).Distinct()
            .Where(level.StaticMeshes.ContainsKey).Select(reference => level.StaticMeshes[reference]).ToArray();
        var leafAlbedos = leaves.SelectMany(mesh => mesh.Sections).Select(section => section.MaterialRef).Distinct()
            .Where(level.Materials.ContainsKey).Select(reference => level.Materials[reference].AlbedoTextureRef)
            .Where(reference => reference != 0).Distinct().ToArray();
        int decodedLeafAlbedos = leafAlbedos.Count(level.Textures.ContainsKey);
        int remasteredLeafAlbedos = leafAlbedos.Count(reference => level.Textures.TryGetValue(reference, out var texture) &&
            texture.Origin == TextureDataOrigin.RemasteredBulk);
        string leafTextureDetail = $"meshes={leaves.Length}, decoded albedos={decodedLeafAlbedos}/{leafAlbedos.Length}, remastered albedos={remasteredLeafAlbedos}";
        Console.WriteLine($"  DATA  wave2_door_leaf_textures: {leafTextureDetail}");
        check("wave2_welcome_door_leaf_textures",
            leaves.Length == 4 && leafAlbedos.Length > 0 && decodedLeafAlbedos == leafAlbedos.Length &&
            (!hasRemasteredCatalog || level.Stats.RemasteredTextureCount > 0),
            leafTextureDetail);

        if (hasRemasteredCatalog)
        {
            // Re-UV-packed Remastered assets must stay on Original 2007 textures; UV-compatible HiRes assets stay Remastered.
            DecodedTexture? FindTex(string suffix) => level.Textures.Values.FirstOrDefault(t =>
                t.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            var bulkheadDiff = FindTex(".BulkheadDoor_Diff");
            var bouncerDiff = FindTex(".BOUNCER_DIFF");
            var bouncerMask = FindTex(".BOUNCER_MASK");
            var gathDiff = FindTex(".Gath_DIFF");
            var gathEmissive = FindTex(".Gath_emissive");
            var doorframeDiff = FindTex(".Medical_Doorframe_Diffuse");
            var brokenStairs = FindTex(".Broken_Stairs_Diffuse");
            var vendSign = FindTex(".vendsign_diffuse");

            check("wave2_welcome_remastered_rejects_repacked_uv_atlases",
                bulkheadDiff is { Origin: not TextureDataOrigin.RemasteredBulk } &&
                bouncerDiff is { Origin: not TextureDataOrigin.RemasteredBulk } &&
                bouncerMask is { Origin: not TextureDataOrigin.RemasteredBulk } &&
                gathDiff is { Origin: not TextureDataOrigin.RemasteredBulk } &&
                gathEmissive is { Origin: not TextureDataOrigin.RemasteredBulk } &&
                doorframeDiff is { Origin: not TextureDataOrigin.RemasteredBulk },
                $"bulkhead={bulkheadDiff?.Origin} bouncer={bouncerDiff?.Origin}/{bouncerMask?.Origin} gath={gathDiff?.Origin}/{gathEmissive?.Origin} frame={doorframeDiff?.Origin}");
            check("wave2_welcome_remastered_keeps_compatible_hires_atlases",
                brokenStairs is { Origin: TextureDataOrigin.RemasteredBulk } &&
                vendSign is { Origin: TextureDataOrigin.RemasteredBulk },
                $"stairs={brokenStairs?.Origin} vendsign={vendSign?.Origin}");
        }

        foreach (string shader in new[] { "LadySmithRimShader", "BouncerRimShader" })
        {
            var material = level.Materials.Values.FirstOrDefault(item =>
                item.FullName.EndsWith("." + shader, StringComparison.OrdinalIgnoreCase));
            DecodedTexture? rim = material is null ? null : level.Textures.GetValueOrDefault(material.RimTextureRef);
            string detail = $"emission ref={material?.EmissionTextureRef}, rim ref={material?.RimTextureRef}, rim={rim?.FullName} " +
                $"{rim?.Width}x{rim?.Height} {rim?.Origin}";
            Console.WriteLine($"  DATA  wave2_material {shader}: {detail}");
            check($"wave2_welcome_{shader}",
                material is { ShaderKind: MaterialShaderKind.Facing, EmissionTextureRef: 0, RimTextureRef: > 0, RimBrightness: > 0 } &&
                rim is { Data.Length: > 0 }, detail);
            check($"wave2_welcome_{shader}_surface_maps", shader == "LadySmithRimShader"
                ? material is { NormalTextureRef: > 0, SpecularMaskRef: > 0, SpecularMaskChannel: 3, GlossMaskRef: > 0, GlossMaskChannel: 2 }
                : material is { NormalTextureRef: > 0, SpecularTextureRef: > 0, GlossMaskRef: > 0, GlossMaskChannel: 1,
                    EmissiveMaskRef: > 0, EmissiveMaskChannel: 2, HasFacingColorEmission: true, EmissiveBrightness: 20,
                    EmissiveColor: { R: 0, G: 0, B: 0 } } && level.Textures.ContainsKey(material.EmissiveMaskRef),
                $"normal={material?.NormalTextureRef}, specular={material?.SpecularTextureRef}, " +
                $"specular mask={material?.SpecularMaskRef}/{material?.SpecularMaskChannel}, " +
                $"gloss mask={material?.GlossMaskRef}/{material?.GlossMaskChannel}, visor mask={material?.EmissiveMaskRef}/{material?.EmissiveMaskChannel}");
        }

        var hands = level.Package.Exports.FirstOrDefault(item => Matches(item.Name, "NEWplayerHandsRimShader"));
        var handsMaterial = hands is null ? null : MaterialReader.Resolve(level.Package, hands.Index, [], []);
        check("wave2_welcome_hands_do_not_emit",
            handsMaterial is { ShaderKind: MaterialShaderKind.Facing, AlbedoTextureRef: > 0, EmissionTextureRef: 0, EmissiveBrightness: 0 },
            $"albedo ref={handsMaterial?.AlbedoTextureRef}, emission ref={handsMaterial?.EmissionTextureRef}");

        var waterline = level.Materials.Values.SingleOrDefault(m => m.FullName == "FX_tex.SurfaceTension_Shader");
        check("welcome_waterline_refraction_inputs",
            waterline is { DistortionStrength: 255, AlbedoTextureRef: 0, BlendMode: MaterialBlendMode.Transparent } &&
            level.Textures.ContainsKey(waterline.NormalTextureRef) && level.Textures.ContainsKey(waterline.OpacityTextureRef),
            $"strength={waterline?.DistortionStrength}, normal={waterline?.NormalTextureRef}, opacity={waterline?.OpacityTextureRef}");

        CheckWelcomeEnemies(level, check);

        LevelDoor? FindDoor(string label) => level.Doors.FirstOrDefault(door => Matches(door.Label, label));

        bool HasStaticAttachment(LevelDoor door, string socket, string mesh) =>
            door.Attachments.Any(attachment => attachment.SocketName == socket &&
                level.StaticMeshes.ContainsKey(attachment.StaticMeshRef) &&
                Matches(level.Package.GetFullName(attachment.StaticMeshRef), mesh));

        string DescribeDoor(LevelDoor? door) => door is null ? "Door missing" :
            $"{door.Label}: {string.Join(", ", door.Attachments.Select(attachment =>
                $"{attachment.SocketName}={level.StaticMeshes.GetValueOrDefault(attachment.StaticMeshRef)?.Name ?? "?"}"))}, " +
            $"open={door.OpenAnimationName}, close={door.CloseAnimationName}";
    }

    private static void CheckWelcomeEnemies(BsmLevelData level, Action<string, bool, string?> check)
    {
        var bouncers = level.EnemySpawns.Where(enemy => enemy.ClassName == "Welcome_Bouncer").ToArray();
        string detail = $"{bouncers.Length} Bouncers, {bouncers.Sum(enemy => enemy.Attachments.Count)} equipped meshes";
        Console.WriteLine($"  DATA  wave2_welcome_bouncer: {detail}");
        check("wave2_welcome_bouncer_keeps_drill_cage_and_backpack",
            bouncers.Length > 0 && bouncers.All(enemy => HasBouncerEquipment(level, enemy)), detail);

        var crawlers = level.EnemySpawns.Where(enemy => enemy.ClassName == "WelcomeBabyJaneCrawler").ToArray();
        (string Package, string Mesh)[] crawlerVariants =
        [
            ("AggressorRosebud", "Agg_Rosebud_Mesh"), ("AggressorToasty", "Agg_Toasty_Mesh")
        ];
        var actualVariants = crawlers.Select(enemy =>
                $"{enemy.MeshPackageName}/{level.SkeletalMeshes.GetValueOrDefault(enemy.SkeletalMeshRef)?.Name}")
            .Distinct().Order().ToArray();
        Console.WriteLine($"  DATA  wave2_welcome_splicer_variants: {string.Join(", ", actualVariants)}");
        check("wave2_welcome_splicers_keep_authored_body_variants", crawlerVariants.All(variant => crawlers.Any(enemy =>
            enemy.Kind == EnemySpawnKind.Splicer && enemy.MeshPackageName == variant.Package &&
            level.SkeletalMeshes.TryGetValue(enemy.SkeletalMeshRef, out var body) && Matches(body.Name, variant.Mesh))),
            string.Join(", ", actualVariants));

        var hookedCrawler = crawlers.FirstOrDefault(enemy => enemy.ActorName == "WelcomeBabyJaneCrawler1");
        var hookAttachments = hookedCrawler?.Attachments.Where(attachment => attachment.SocketName is "Lhook" or "Rhook").ToArray() ?? [];
        var hookRefs = hookAttachments.Select(attachment => attachment.StaticMeshRef).Distinct().ToArray();
        var hookMesh = hookRefs.Length == 1 ? level.StaticMeshes.GetValueOrDefault(hookRefs[0]) : null;
        detail = $"{hookAttachments.Length} hooks at {string.Join(", ", hookAttachments.Select(item => item.SocketName).Distinct())}, " +
            $"{hookMesh?.Indices.Length / 3 ?? 0} triangles, mesh ref={hookRefs.FirstOrDefault()} (map exports={level.Package.Exports.Count})";
        Console.WriteLine($"  DATA  wave2_welcome_splicer_external_hook: {detail}");
        check("wave2_welcome_splicer_external_hooks_share_loaded_mesh",
            hookAttachments.Any(attachment => attachment.SocketName == "Lhook") &&
            hookAttachments.Any(attachment => attachment.SocketName == "Rhook") &&
            hookRefs is [var hookRef] && hookRef > level.Package.Exports.Count &&
            hookMesh is { Indices.Length: > 0 } && Matches(hookMesh.Name, "WP_AI_CChook") &&
            hookMesh.Sections.Any(section => section.MaterialRef != 0 && level.Materials.ContainsKey(section.MaterialRef)), detail);
    }

    private static void CheckMedicalEnemyArchetypes(BsmLevelData level, Action<string, bool, string?> check)
    {
        var babyJane = level.EnemySpawns.FirstOrDefault(enemy => enemy.ActorName == "AggressorSpawner3");
        var ladySmith = level.EnemySpawns.FirstOrDefault(enemy => enemy.ActorName == "AggressorSpawner20");
        string? babyJaneBody = BodyName(babyJane);
        string? ladySmithBody = BodyName(ladySmith);
        string detail = $"AggressorSpawner3={babyJaneBody}, AggressorSpawner20={ladySmithBody}";
        Console.WriteLine($"  DATA  wave2_medical_authored_splicer_overrides: {detail}");
        check("wave2_medical_spawners_keep_distinct_original_archetype_overrides",
            babyJane is { Kind: EnemySpawnKind.Splicer } && Matches(babyJaneBody ?? "", "Agg_BabyJane") &&
            ladySmith is { Kind: EnemySpawnKind.Splicer } && Matches(ladySmithBody ?? "", "Agg_LadySmith"), detail);

        var protectors = level.EnemySpawns.Where(enemy => enemy.ClassName == "ProtectorSpawner").ToArray();
        int equipped = protectors.Count(enemy => HasBouncerEquipment(level, enemy));
        detail = $"{equipped}/{protectors.Length} Bouncers with drill, drill cage and backpack";
        Console.WriteLine($"  DATA  wave2_medical_bouncer_archetype: {detail}");
        check("wave2_medical_protector_spawners_keep_bouncer_equipment", protectors.Length == 4 && equipped == protectors.Length, detail);

        string? BodyName(LevelEnemySpawn? enemy) =>
            enemy is null ? null : level.SkeletalMeshes.GetValueOrDefault(enemy.SkeletalMeshRef)?.Name;
    }

    private static bool HasBouncerEquipment(BsmLevelData level, LevelEnemySpawn enemy)
    {
        (string Socket, string Mesh)[] equipment =
        [
            ("Drill", "ConeDrill"), ("DrillCage", "ConeDrillCage"), ("backpack", "ConeDrillBackpack")
        ];
        return enemy is { Kind: EnemySpawnKind.BigDaddy, MeshPackageName: "NewProtectorBouncer" } &&
            level.SkeletalMeshes.TryGetValue(enemy.SkeletalMeshRef, out var body) && Matches(body.Name, "ProtectorBouncerMESH") &&
            equipment.All(item => enemy.Attachments.Any(attachment => Matches(attachment.SocketName, item.Socket) &&
                level.StaticMeshes.TryGetValue(attachment.StaticMeshRef, out var mesh) && Matches(mesh.Name, item.Mesh)));
    }

    private static void CheckRecreationAttachmentOverride(BsmLevelData level, Action<string, bool, string?> check)
    {
        var crawler = level.EnemySpawns.FirstOrDefault(enemy => enemy.ActorName == "Rec_BabyJaneCrawler56");
        var placement = level.PlacementMetadata.FirstOrDefault(actor => actor.Actor.Index == crawler?.ActorExportRef);
        var defaults = placement is null ? null : new ClassDefaultsReader().ResolveClass(level.Package, placement.Actor.ClassIndex);
        int classAttachments = defaults?.Properties.GetStructArray("AnimatedMeshAttachments")?.Count ?? 0;
        var instanceAttachments = placement?.EffectiveProperties.Properties.GetStructArray("AnimatedMeshAttachments");
        string detail = $"class attachments={classAttachments}, instance attachments={instanceAttachments?.Count}, " +
            $"loaded={crawler?.Attachments.Count}";
        Console.WriteLine($"  DATA  wave2_recreation_empty_attachment_override: {detail}");
        check("wave2_recreation_empty_attachment_array_overrides_class", classAttachments > 0 &&
            instanceAttachments is { Count: 0 } && crawler is { Attachments.Count: 0 }, detail);
    }

    private static bool Matches(string value, string expected) => value.Equals(expected, StringComparison.OrdinalIgnoreCase);
}
