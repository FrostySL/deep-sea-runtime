using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave5AliveSpawnsTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckSyntheticPackage(check);
    }

    private static void CheckSyntheticPackage(Action<string, bool, string?> check)
    {
        var fixture = Directory.CreateTempSubdirectory("deepsea-alive-");
        string path = Path.Combine(fixture.FullName, "Content", "Maps", "Fixture.bsm");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteSyntheticPackage(path);
            var level = BsmLevelLoader.LoadMap(path, decodeTextures: false);
            string[] inheritedActors = ["FixtureFallback", "FixtureNone", "FixtureEmpty"];
            var placements = level.PlacementMetadata.ToDictionary(actor => actor.Actor.Name);
            check("wave5_labels_fall_back_for_missing_empty_and_none",
                inheritedActors.All(name => placements[name].Label == "FixtureInherited"), null);
            check("wave5_explicit_label_overrides_class_default",
                placements["FixtureOverride"].Label == "FixtureExplicit", null);
            check("wave5_inherited_labels_reach_placed_skeletal_instances_and_label_indexes",
                level.PlacedSkeletalInstances.Count == 4 &&
                level.PlacedSkeletalInstances.All(actor => actor.Label == placements[actor.ActorName].Label) &&
                level.ActorsByLabel.TryGetValue("FixtureInherited", out var inheritedRefs) &&
                inheritedRefs.ToHashSet().SetEquals(inheritedActors.Select(name => placements[name].Actor.Index)) &&
                level.ActorsByLabel.TryGetValue("FixtureExplicit", out var explicitRefs) &&
                explicitRefs.SequenceEqual([placements["FixtureOverride"].Actor.Index]) &&
                level.MarkersByLabel.GetValueOrDefault("FixtureInherited")?.Label == "FixtureInherited" &&
                level.MarkersByLabel.GetValueOrDefault("FixtureExplicit")?.ActorExportRef ==
                    placements["FixtureOverride"].Actor.Index, null);

            var catalog = EffectsCatalogReader.Read(level.Package);
            var bindings = catalog.AliveVisualSpawnBindings;
            int Find(string name) => level.Package.Exports.Single(export => export.Name == name).Index;
            check("wave5_alive_response_resolves_named_source_and_inherited_mesh_default",
                bindings.Any(binding => binding is
                {
                    SourceClassName: "FixtureSource", SpecName: "FixtureAttachedSpec", EffectClassName: "FixtureSpawn",
                    SpawnedLabel: "FixtureSpawnLabel", AttachmentBone: "FixtureSocket", AttachToSource: true
                } && binding.EffectClassRef == Find("FixtureSpawn") && binding.SkeletalMeshRef == Find("Rig") &&
                    binding.StaticMeshRef == 0 &&
                    Vector3.Distance(binding.LocationOffsetMeters, new Vector3(1, 3, -2)) < 0.0001f &&
                    binding.RotationOffset == new UnrealRotator(-16, 32768, 128)), null);
            check("wave5_alive_response_resolves_source_reference_and_static_mesh_default",
                bindings.Any(binding => binding is
                {
                    SourceClassName: "FixtureSpawn", SpecName: "FixtureCollisionSpec",
                    EffectClassName: "FixtureCollision", SpawnedLabel: "FixtureCollisionLabel",
                    AttachmentBone: null, AttachToSource: false
                } && binding.EffectClassRef == Find("FixtureCollision") &&
                    binding.StaticMeshRef == Find("CollisionMesh") && binding.SkeletalMeshRef == 0 &&
                    binding.LocationOffsetMeters == Vector3.Zero && binding.RotationOffset == default), null);
            check("wave5_alive_responses_are_selected_by_event_instead_of_tag",
                bindings.Count == 2 && bindings.All(binding => binding.SpecName != "FixtureNonAliveSpec"), null);
            check("alive_spawn_inherits_parked_clip_and_respects_play_on_startup",
                bindings.Single(binding => binding.EffectClassName == "FixtureSpawn").StartingPoseAnimation == "FixtureParked" &&
                bindings.Single(binding => binding.EffectClassName == "FixtureCollision").StartingPoseAnimation is null, null);
            var camera = catalog.TryGetVisuals("FixturePan").Single();
            check("camera_effect_resolves_inherited_clip_and_loop",
                camera.CameraAnimation is { ClipName: "FixtureSweep", Loop: true, Category: "FixtureView",
                    MovePawnForward: true, MovePawnRight: false, MovePawnUp: true, ApplyRotationToPlayer: false }, null);
            var ordinary = catalog.TryGetVisuals("FixtureLight").Single();
            check("camera_effect_ignores_unrelated_settings_with_animation_name",
                ordinary.EffectClassName == "FixtureLightEffect" && ordinary.CameraAnimation is null, null);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void WriteSyntheticPackage(string path)
    {
        string[] imports = ["Level", "Model", "SkeletalMesh", "StaticMesh", "VisualEffectSpecification",
            "EventResponse_VisualEffectsSubsystem", "TemporaryScreenEffect", "CameraAnimationSettings"];
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();
        int Add(string name, int classRef, byte[] payload, int super = 0)
        {
            exports.Add((name, classRef, super, payload));
            return exports.Count;
        }

        int rig = Add("Rig", -3, []);
        int collision = Add("CollisionMesh", -4, []);
        int baseClass = Add("FixtureBase", 0, ClassDefaults(0, writer =>
        {
            NameTag(writer, "Label", "FixtureInherited");
            ReferenceTag(writer, "Mesh", rig);
            StartingPose(writer);
        }));
        int source = Add("FixtureSource", 0, ClassDefaults(baseClass, _ => { }), baseClass);
        int spawn = Add("FixtureSpawn", 0, ClassDefaults(baseClass,
            writer => NameTag(writer, "Label", "FixtureSpawnLabel")), baseClass);
        int collisionClass = Add("FixtureCollision", 0, ClassDefaults(0, writer =>
        {
            NameTag(writer, "Label", "FixtureCollisionLabel");
            ReferenceTag(writer, "StaticMesh", collision);
            StartingPose(writer);
            Name(writer, "bPlayOnStartup");
            writer.Write((byte)(0x80 | (byte)PropertyKind.Bool));
        }));

        int[] actors =
        [
            Add("FixtureFallback", source, ObjectPayload(_ => { })),
            Add("FixtureOverride", source, ObjectPayload(writer => NameTag(writer, "Label", "FixtureExplicit"))),
            Add("FixtureNone", source, ObjectPayload(writer => NameTag(writer, "Label", "None"))),
            Add("FixtureEmpty", source, ObjectPayload(writer =>
                VariableTag(writer, "Label", PropertyKind.Str, body => Compact(body, 0))))
        ];

        int model = Add("Model", -2, ObjectPayload(_ => { }, writer =>
        {
            writer.Write(new byte[41]); // FBox and FSphere
            writer.Write(4);
            writer.Write(7);
            writer.Write(new byte[5]); // Empty vectors, points, nodes, surfaces and vertex pool
        }));
        Add("MyLevel", -1, ObjectPayload(_ => { }, writer =>
        {
            writer.Write(actors.Length);
            writer.Write(actors.Length);
            foreach (int reference in actors) Compact(writer, reference);
            writer.Write(new byte[5]); // Empty FURL strings and options
            writer.Write(0); // Port
            writer.Write(0); // Valid
            writer.Write(4);
            writer.Write(19);
            Compact(writer, model);
        }));

        Add("FixtureAttachedSpec", -5, ObjectPayload(writer =>
        {
            EffectClass(writer, spawn);
            NameTag(writer, "AttachmentBone", "FixtureSocket");
            Name(writer, "AttachToSource");
            writer.Write((byte)(0x80 | (byte)PropertyKind.Bool));
            Name(writer, "LocationOffset");
            writer.Write((byte)(0x30 | (byte)PropertyKind.Struct));
            Name(writer, "Vector");
            writer.Write(100f);
            writer.Write(-200f);
            writer.Write(300f);
            Name(writer, "RotationOffset");
            writer.Write((byte)(0x30 | (byte)PropertyKind.Struct));
            Name(writer, "Rotator");
            writer.Write(-16);
            writer.Write(32768);
            writer.Write(128);
        }));
        Add("FixtureCollisionSpec", -5, ObjectPayload(writer => EffectClass(writer, collisionClass)));
        Add("FixtureNonAliveSpec", -5, ObjectPayload(writer => EffectClass(writer, spawn)));

        Add("FixtureNamedResponse", -6, Response("Alive", "FixtureTag", "FixtureAttachedSpec",
            writer => NameTag(writer, "SourceClassName", "FixtureSource")));
        Add("FixtureReferencedResponse", -6, Response("Alive", null, "FixtureCollisionSpec",
            writer => ReferenceTag(writer, "SourceClass", spawn)));
        Add("FixtureIgnoredResponse", -6, Response("Death", "Alive", "FixtureNonAliveSpec",
            writer => ReferenceTag(writer, "SourceClass", source)));

        int pan = Add("FixturePanSettings", 0, ClassDefaults(-8, writer =>
        {
            NameTag(writer, "AnimationName", "FixtureSweep");
            NameTag(writer, "CategoryName", "FixtureView");
            VariableTag(writer, "YAxisMotionType", PropertyKind.Byte, body => body.Write((byte)1));
            VariableTag(writer, "RotationMotionType", PropertyKind.Byte, body => body.Write((byte)1));
        }), -8);
        int loop = Add("FixtureLoopSettings", 0, ClassDefaults(pan, writer =>
            VariableTag(writer, "AnimationBehavior", PropertyKind.Byte, body => body.Write((byte)1))), pan);
        int light = Add("FixtureLightSettings", 0, ClassDefaults(0, writer =>
            NameTag(writer, "AnimationName", "FixtureGlow")));
        AddScreenEffect("FixturePan", loop);
        AddScreenEffect("FixtureLight", light);

        void AddScreenEffect(string tag, int settings)
        {
            int effect = Add(tag + "Effect", 0, ClassDefaults(-7, writer =>
                ReferenceTag(writer, "Settings", settings)), -7);
            Add(tag + "Spec", -5, ObjectPayload(writer => EffectClass(writer, effect)));
            Add(tag + "Response", -6, Response("PlayEffect", tag, tag + "Spec", _ => { }));
        }

        // Write the import and export tables to memory first to finish collecting the FName table.
        byte[] importTable = Payload(writer =>
        {
            foreach (string name in imports)
            {
                Name(writer, "FixturePackage");
                Name(writer, "Class");
                writer.Write(0); // Outer
                Name(writer, name);
            }
        });

        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        stream.Position = 64;
        var offsets = new int[exports.Count];
        for (int i = 0; i < exports.Count; i++)
        {
            offsets[i] = (int)stream.Position;
            output.Write(exports[i].Payload);
        }
        byte[] exportTable = Payload(writer =>
        {
            for (int i = 0; i < exports.Count; i++)
            {
                var export = exports[i];
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0); // Outer
                writer.Write(0);
                Name(writer, export.Name);
                writer.Write(0L); // Object flags
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, offsets[i]);
                writer.Write(0);
            }
        });
        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + "\0"));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        output.Write(importTable);
        int exportOffset = (int)stream.Position;
        output.Write(exportTable);
        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Count);
        output.Write(nameOffset);
        output.Write(exports.Count);
        output.Write(exportOffset);
        output.Write(imports.Length);
        output.Write(importOffset);

        byte[] ClassDefaults(int super, Action<BinaryWriter> tags) => Payload(writer =>
        {
            writer.Write(4);
            writer.Write(3);
            Compact(writer, super);
            writer.Write(new byte[3]); // UStruct references
            Name(writer, "None"); // FriendlyName
            writer.Write(new byte[2]);
            writer.Write(0);
            Compact(writer, 0);
            writer.Write(0L);
            writer.Write(0); // Script VM size
            writer.Write(new byte[22]); // UState masks, label table offset and flags
            writer.Write(4);
            writer.Write(2);
            writer.Write(new byte[20]); // Class flags and GUID
            writer.Write(new byte[3]); // Empty dependencies, imports, Within
            Name(writer, "None"); // ConfigName
            Compact(writer, 0);
            writer.Write(new byte[16]);
            writer.Write(new byte[7]); // Empty metadata strings and arrays
            writer.Write(0L);
            Name(writer, "None"); // Author
            tags(writer);
            Name(writer, "None");
        });

        byte[] ObjectPayload(Action<BinaryWriter> tags, Action<BinaryWriter>? native = null) => Payload(writer =>
        {
            writer.Write(4);
            writer.Write(0);
            tags(writer);
            Name(writer, "None");
            native?.Invoke(writer);
        });

        byte[] Response(string eventName, string? tag, string spec, Action<BinaryWriter> sourceTag) =>
            ObjectPayload(writer =>
            {
                NameTag(writer, "Event", eventName);
                if (tag is not null) NameTag(writer, "Tag", tag);
                sourceTag(writer);
                VariableTag(writer, "Specification", PropertyKind.Array, body =>
                {
                    Compact(body, 1);
                    NameTag(body, "SpecificationType", spec);
                    ReferenceTag(body, "SpecificationClass", -5);
                    Name(body, "None");
                });
            });

        void EffectClass(BinaryWriter writer, int reference) =>
            VariableTag(writer, "EffectClass", PropertyKind.Array, body =>
            {
                Compact(body, 1);
                Compact(body, reference);
            });

        void NameTag(BinaryWriter writer, string field, string value) =>
            VariableTag(writer, field, PropertyKind.Name, body => Name(body, value));

        void ReferenceTag(BinaryWriter writer, string field, int value) =>
            VariableTag(writer, field, PropertyKind.Object, body => Compact(body, value));

        void StartingPose(BinaryWriter writer) =>
            VariableTag(writer, "StartingPose", PropertyKind.Struct, body =>
            {
                NameTag(body, "AnimationName", "FixtureParked");
                Name(body, "None");
            }, "PoseData");

        void VariableTag(BinaryWriter writer, string field, PropertyKind kind, Action<BinaryWriter> body, string? structName = null)
        {
            byte[] bytes = Payload(body);
            Name(writer, field);
            writer.Write((byte)(0x50 | (byte)kind));
            if (structName is not null) Name(writer, structName);
            writer.Write(checked((byte)bytes.Length));
            writer.Write(bytes);
        }

        void Name(BinaryWriter writer, string name)
        {
            if (!names.TryGetValue(name, out int index)) names.Add(name, index = names.Count);
            Compact(writer, index);
            writer.Write(0); // Instance number
        }

        static byte[] Payload(Action<BinaryWriter> write)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            write(writer);
            return buffer.ToArray();
        }

        static void Compact(BinaryWriter writer, int number)
        {
            int magnitude = Math.Abs(number);
            writer.Write((byte)((magnitude & 0x3F) | (magnitude > 0x3F ? 0x40 : 0) | (number < 0 ? 0x80 : 0)));
            for (magnitude >>= 6; magnitude > 0; magnitude >>= 7)
                writer.Write((byte)((magnitude & 0x7F) | (magnitude > 0x7F ? 0x80 : 0)));
        }
    }

    public static void RunGameData(string originalRoot, string? remasteredRoot, Action<string, bool, string?> check)
    {
        string mapsDirectory = Path.Combine(originalRoot, "Content", "Maps");

        var campaign = BsmLevelLoader.DiscoverCampaignMaps(originalRoot);
        var loadMaps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["0-Lighthouse.bsm"] = 39,
            ["1-Welcome.bsm"] = 47,
            ["1-Medical.bsm"] = 43,
            ["4-Recreation.bsm"] = 41
        };
        check("wave5_real_campaign_has_15_maps",
            campaign.Count == 15 && loadMaps.Keys.All(map => campaign.Contains(map, StringComparer.OrdinalIgnoreCase)),
            $"found {campaign.Count} maps");

        var originalBulk = ReadCatalog(Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc"));
        var remasteredBulk = remasteredRoot is not null
            ? ReadCatalog(Path.Combine(remasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc")) : null;
        int totalResponses = 0, totalBindings = 0, mapsWithBindings = 0;
        foreach (string map in campaign)
        {
            string mapPath = Path.Combine(mapsDirectory, map);
            var package = new UnrealPackage(mapPath);
            var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
            int responses = package.Exports.Count(export =>
                package.GetClassName(export).Equals("EventResponse_VisualEffectsSubsystem", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(PropertyReader.ReadObjectProperties(package, export, out _).GetString("Event"),
                    "Alive", StringComparison.OrdinalIgnoreCase));
            var bindings = EffectsCatalogReader.Read(package, defaults).AliveVisualSpawnBindings;
            totalResponses += responses;
            totalBindings += bindings.Count;
            if (bindings.Count > 0) mapsWithBindings++;

            Console.WriteLine($"  WAVE5_REAL {map} aliveResponses={responses} bindings={bindings.Count} " +
                $"sources={bindings.Select(binding => binding.SourceClassName).Distinct(StringComparer.OrdinalIgnoreCase).Count()} " +
                $"skeletal={bindings.Count(binding => binding.SkeletalMeshRef > 0)} static={bindings.Count(binding => binding.StaticMeshRef > 0)}");

            if (!loadMaps.TryGetValue(map, out int expectedBindings)) continue;

            bool isWelcome = map.Equals("1-Welcome.bsm", StringComparison.OrdinalIgnoreCase);
            var level = BsmLevelLoader.LoadMap(mapPath, originalBulk, remasteredBulk, decodeTextures: isWelcome);
            check($"wave5_real_{level.MapName}_level_exposes_catalog_bindings",
                responses == 74 && bindings.Count == expectedBindings &&
                level.AliveVisualSpawnBindings.Select(BindingIdentity).SequenceEqual(bindings.Select(BindingIdentity)),
                $"catalog={bindings.Count}, level={level.AliveVisualSpawnBindings.Count}");

            if (isWelcome)
                CheckWelcomeAliveSpawns(level, check);
        }

        Console.WriteLine($"  WAVE5_REAL campaign maps={campaign.Count} aliveResponses={totalResponses} " +
            $"bindings={totalBindings} mapsWithBindings={mapsWithBindings} catalogEntries=" +
            $"{originalBulk?.EntryCount ?? 0}/{remasteredBulk?.EntryCount ?? 0}");
        check("wave5_real_alive_bindings_span_campaign_maps", totalResponses == 1110 && totalBindings == 611 && mapsWithBindings == 15,
            $"responses={totalResponses}, bindings={totalBindings}, mapsWithBindings={mapsWithBindings}");

        static BulkTextureCatalog? ReadCatalog(string path) => File.Exists(path) ? new(path) : null;

        static (string Source, string Spec, string Class, int ClassRef) BindingIdentity(AliveVisualSpawnBinding binding) =>
            (binding.SourceClassName, binding.SpecName, binding.EffectClassName, binding.EffectClassRef);
    }

    private static void CheckWelcomeAliveSpawns(BsmLevelData level, Action<string, bool, string?> check)
    {
        var sphere = level.PlacedSkeletalInstances.SingleOrDefault(instance => instance.ActorName == "Wel_BathySphere2");
        var actors = level.ActorsByLabel.GetValueOrDefault("WelcomeBat") ?? [];
        var marker = level.MarkersByLabel.GetValueOrDefault("WelcomeBat");
        Console.WriteLine($"  WAVE5_REAL Welcome actor={sphere?.ActorName}#{sphere?.ActorExportRef} label={sphere?.Label} " +
            $"labelRefs=[{string.Join(", ", actors)}] marker={marker?.ActorName}#{marker?.ActorExportRef}");
        check("wave5_real_welcome_bathysphere_inherits_welcomebat_label",
            sphere is { ActorExportRef: 8608, Label: "WelcomeBat" } && actors.Contains(8608) &&
            marker is { ActorExportRef: 8608, Label: "WelcomeBat" } &&
            level.MarkersByLabel.GetValueOrDefault(sphere.ActorName) is { ActorExportRef: 8608, Label: "WelcomeBat" },
            $"actor={sphere?.ActorExportRef}, label={sphere?.Label}, marker={marker?.ActorExportRef}");

        var bathysphere = level.AliveVisualSpawnBindings
            .Where(binding => IsClass(binding.SourceClassName, "Wel_BathySphere")).ToArray();
        var childDoor = level.AliveVisualSpawnBindings
            .Where(binding => IsClass(binding.SourceClassName, "Wel_BatDoor")).ToArray();

        foreach (var binding in bathysphere.Concat(childDoor))
        {
            Console.WriteLine(FormattableString.Invariant(
                $"  WAVE5_REAL Welcome {binding.SourceClassName} -> {binding.EffectClassName} classRef={binding.EffectClassRef} spec={binding.SpecName} label={binding.SpawnedLabel ?? "<none>"} bone={binding.AttachmentBone ?? "<none>"} attach={binding.AttachToSource} offset={binding.LocationOffsetMeters} rotation={binding.RotationOffset} skeletal={binding.SkeletalMeshRef} static={binding.StaticMeshRef}"));
        }

        var door = bathysphere.FirstOrDefault(binding => IsClass(binding.EffectClassName, "Wel_BatDoor"));
        check("wave5_real_welcome_alive_spawns_labeled_door_on_bone02",
            door is { SpecName: "BatDoorSpawn", EffectClassRef: 448, AttachmentBone: "Bone02", SpawnedLabel: "Wel_BatDoor",
                AttachToSource: true, SkeletalMeshRef: > 0 } &&
            level.SkeletalMeshes.ContainsKey(door.SkeletalMeshRef), door?.ToString());
        var radio = bathysphere.FirstOrDefault(binding => IsClass(binding.EffectClassName, "wel_radioanim"));
        var wires = bathysphere.FirstOrDefault(binding => IsClass(binding.EffectClassName, "Wel_IntWires"));
        var wires2 = bathysphere.FirstOrDefault(binding => IsClass(binding.EffectClassName, "Wel_IntWires2"));
        check("wave5_real_welcome_alive_spawns_radio_and_both_wires",
            radio is { SpecName: "Wel_Radio", EffectClassRef: 316, SpawnedLabel: "wel_radioanim0", AttachmentBone: "Bone01",
                AttachToSource: true, RotationOffset.Yaw: 32768 } && HasLoadedSkeletalMesh(radio) &&
            wires is { SpecName: "Wel_Radio", EffectClassRef: 463, SpawnedLabel: "IntWires", AttachmentBone: "Bone01",
                AttachToSource: true, RotationOffset.Yaw: 32768 } && HasLoadedSkeletalMesh(wires) &&
            wires2 is { SpecName: "Wires2", EffectClassRef: 462, SpawnedLabel: "IntWires2", AttachmentBone: "Bone01",
                AttachToSource: true, RotationOffset.Yaw: 10922 } && HasLoadedSkeletalMesh(wires2),
            string.Join(", ", bathysphere.Select(binding => binding.EffectClassName)));

        var collision = childDoor.FirstOrDefault(binding => IsClass(binding.EffectClassName, "Wel_BathDoorCollision"));
        check("wave5_real_welcome_alive_door_spawns_rotated_static_collision",
            collision is { SpecName: "BathyDoorCollision", EffectClassRef: 449, SpawnedLabel: "Wel_BathCollision",
                AttachmentBone: "Bone01", RotationOffset.Yaw: 32768, AttachToSource: true, StaticMeshRef: > 0 } &&
            level.StaticMeshes.ContainsKey(collision.StaticMeshRef), collision?.ToString());

        check("welcome_native_door_skin_and_collision_share_the_animated_hinge",
            door is { StartingPoseAnimation: "WelBatDoor_Anim", SkeletalMeshReference: { } source } &&
            collision?.AttachmentBone is { } socket && CheckDoorHinge(source, door.StartingPoseAnimation, socket), null);

        check("wave5_real_welcome_alive_attachments_keep_native_zero_location_offsets",
            new[] { door, radio, wires, wires2, collision }.All(binding => binding is { LocationOffsetMeters: var offset } &&
                offset == default), null);

        CheckMeshAlbedos("door", door, expectedCount: 2);
        CheckMeshAlbedos("radio", radio, expectedCount: 1);
        CheckMeshAlbedos("wires", wires, expectedCount: 1);

        void CheckMeshAlbedos(string attachment, AliveVisualSpawnBinding? binding, int expectedCount)
        {
            var mesh = binding is null ? null : level.SkeletalMeshes.GetValueOrDefault(binding.SkeletalMeshRef);
            int[] albedos = mesh?.Sections.Select(section => level.Materials.GetValueOrDefault(section.MaterialRef)?.AlbedoTextureRef ?? 0)
                .Where(reference => reference > 0).Distinct().ToArray() ?? [];
            var decoded = albedos.Where(level.Textures.ContainsKey).Select(reference => level.Textures[reference]).ToArray();
            string textures = string.Join(", ", decoded.Select(texture =>
                $"{texture.FullName} {texture.Width}x{texture.Height} {texture.Format} via {texture.Origin}"));
            Console.WriteLine($"  WAVE5_REAL Welcome {attachment} mesh={mesh?.Name} vertices={mesh?.Positions.Length} " +
                $"decodedAlbedos={decoded.Length}/{albedos.Length} {textures}");
            check($"wave5_real_welcome_alive_{attachment}_mesh_albedos_are_decoded",
                mesh is { Positions.Length: > 0 } && albedos.Length == expectedCount && decoded.Length == expectedCount,
                textures);
        }

        bool HasLoadedSkeletalMesh(AliveVisualSpawnBinding binding) =>
            binding.SkeletalMeshRef > 0 && level.SkeletalMeshes.ContainsKey(binding.SkeletalMeshRef);

        static bool IsClass(string qualified, string name) =>
            qualified.AsSpan(qualified.LastIndexOf('.') + 1).Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool CheckDoorHinge(PackageObjectReference source, string clipName, string socket)
    {
        var rig = HavokRootMotionReader.ReadLocalRig(source.Package, source.Index);
        if (rig is not { Bones.Count: 1 } ||
            rig.FindBone(socket) != 0 || !rig.TryReadClip(clipName, out var clip) ||
            clip.FrameCount != 114 || MathF.Abs(clip.DurationSeconds - 113f / 30f) > 0.001f)
            return false;

        var mesh = SkeletalMeshReader.TryRead(source.Package, source.Index, rig.Bones.Count);
        if (mesh?.Skin is not { } skin || mesh.Positions.Length == 0) return false;
        for (int vertex = 0; vertex < mesh.Positions.Length; vertex++)
        {
            int influence = vertex * SkeletalMeshSkinData.InfluencesPerVertex;
            if (skin.BoneIndices[influence] != 0 || skin.Weights[influence] != 1f) return false;
        }

        // Compare a leaf axis at the parked, opening and final poses, independent of quaternion sign.
        var pose = new HavokLocalPose[1];
        Vector3 AxisAt(float time)
        {
            clip.Sample(time, pose);
            return Vector3.Transform(Vector3.UnitX, pose[0].Rotation);
        }
        var closed = AxisAt(0);
        var opening = AxisAt(1.9f);
        var open = AxisAt(clip.DurationSeconds);
        return Vector3.Distance(closed, -Vector3.UnitX) < 0.001f &&
            opening.X < -0.8f && opening.Z > 0.45f && open.X > 0.15f && open.Z > 0.95f;
    }
}
