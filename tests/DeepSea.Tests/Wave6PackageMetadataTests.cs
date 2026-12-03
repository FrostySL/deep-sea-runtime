using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave6PackageMetadataTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var interactable = new LevelInteractable(4, "FixtureActor", "FixtureClass", "FixtureLabel",
            InteractableKind.FoodOrDrink, Vector3.One, 0.5f);
        var (actorRef, actor, className, label, kind, position, yaw) = interactable;
        check("wave6_legacy_interactable_constructor_and_deconstruction",
            actorRef == 4 && actor == "FixtureActor" && className == "FixtureClass" && label == "FixtureLabel" &&
            kind == InteractableKind.FoodOrDrink && position == Vector3.One && yaw == 0.5f &&
            interactable is { ItemClassName: null, ItemClassRef: 0, StackSize: 1, FriendlyName: null,
                UseVerbText: null, IsHealingStation: false }, null);

        InteractableKind[] expectedOrder =
        [
            InteractableKind.Switch, InteractableKind.AudioDiary, InteractableKind.MedKit,
            InteractableKind.EveHypo, InteractableKind.Adam, InteractableKind.FoodOrDrink,
            InteractableKind.AmmoOrCash, InteractableKind.VendingOrStation, InteractableKind.Weapon,
            InteractableKind.Plasmid, InteractableKind.KeyOrQuestItem
        ];
        check("wave6_interactable_kinds_preserve_ordinals", expectedOrder.Select(value => (int)value)
            .SequenceEqual(Enumerable.Range(0, expectedOrder.Length)), null);

        var fixture = Directory.CreateTempSubdirectory("deepsea-pickup-");
        try
        {
            string maps = Path.Combine(fixture.FullName, "Content", "Maps");
            Directory.CreateDirectory(maps);
            string path = Path.Combine(maps, "Fixture.bsm");
            var classes = Directory.CreateDirectory(Path.Combine(fixture.FullName, "Builds", "Release"));
            WritePackageFixture(Path.Combine(classes.FullName, "FixtureSkins.u"), skinLibrary: true);
            WritePackageFixture(path);
            var level = BsmLevelLoader.LoadMap(path, decodeTextures: false);
            check("wave6_pickup_inherits_loot_slot_and_prompts_and_uses_min_stack",
                level.Interactables is [{ ClassName: "FixtureContainer", Kind: InteractableKind.Weapon,
                    ItemClassName: "FixtureItems.FixtureItem", ItemClassRef: -4, StackSize: 3,
                    FriendlyName: "Fixture Pickup", UseVerbText: "Collect" }] && level.Destructibles.Count == 0,
                level.Interactables.FirstOrDefault()?.ToString());

            CheckMeshSkins(level, check);

            var beam = level.Package.Exports.Single(e => e.Name == "FixtureBeam");
            var beamMaterial = MaterialReader.Resolve(level.Package, beam.Index, [], []);
            check("light_beam_retains_additive_blend",
                beamMaterial is { ShaderKind: MaterialShaderKind.LightBeam, BlendMode: MaterialBlendMode.Additive }, null);

            foreach (var (name, expected) in new[] { ("ByteDistortion", 173f), ("FloatDistortion", 61.5f), ("PlainSurface", 0f) })
            {
                var export = level.Package.Exports.Single(item => item.Name == name);
                var material = MaterialReader.Resolve(level.Package, export.Index, [], []);
                check($"material_distortion_{name}", material.ClassName == "Shader" && material.DistortionStrength == expected,
                    $"strength={material.DistortionStrength}, expected={expected}");
            }
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void CheckMeshSkins(BsmLevelData level, Action<string, bool, string?> check)
    {
        var inherited = level.Instances.Single(instance => instance.ActorName == "InheritedSkin");
        var painted = level.Instances.Single(instance => instance.ActorName == "Painted");
        var plain = level.Instances.Single(instance => instance.ActorName == "Plain");
        var mesh = level.StaticMeshes[plain.StaticMeshRef];
        var skin = level.Materials.Values.SingleOrDefault(material => material.FullName == "ExternalSkin");
        check("placed_skin_loads_material_from_inherited_property_owner",
            skin is not null && skin.ExportRef > level.Package.Exports.Count, $"loaded: {skin?.FullName ?? "(missing)"}");

        var first = mesh.Sections[0];
        var last = mesh.Sections[1]; // Empty native slot 1 has no render section.
        int localSkin = level.Package.Exports.Single(e => e.Name == "TranslucentSkin").Index;
        int plainMaterial = level.Package.Exports.Single(e => e.Name == "PlainSurface").Index;
        var translucent = level.Materials[painted.EffectiveMaterialRef(first)];
        check("placed_skin_preserves_native_translucent_blend",
            translucent.BlendMode == MaterialBlendMode.Translucent, translucent.BlendMode.ToString());
        var modulate = level.Materials[inherited.EffectiveMaterialRef(last)];
        check("placed_skin_preserves_native_modulate_blend_and_texture",
            modulate.BlendMode == MaterialBlendMode.Modulate && modulate.AlbedoTextureRef > level.Package.Exports.Count &&
            modulate.OpacityTextureRef == 0, $"{modulate.BlendMode}, diffuse={modulate.AlbedoTextureRef}");
        check("placed_skin_uses_native_slot_with_sparse_and_partial_overrides",
            first.MaterialIndex == 0 && last.MaterialIndex == 2 &&
            inherited.EffectiveMaterialRef(first) == plainMaterial && inherited.EffectiveMaterialRef(last) == skin?.ExportRef &&
            painted.EffectiveMaterialRef(first) == localSkin && painted.EffectiveMaterialRef(last) == plainMaterial, null);
        check("placed_skin_preserves_shared_mesh_defaults_and_collision",
            inherited.StaticMeshRef == plain.StaticMeshRef && painted.StaticMeshRef == plain.StaticMeshRef &&
            first.MaterialRef == plainMaterial && last.MaterialRef == plainMaterial &&
            plain.EffectiveMaterialRef(last) == plainMaterial && plain.Visible && inherited.Visible &&
            first.EnableCollision && last.EnableCollision && inherited.Collidable && painted.Collidable && plain.Collidable, null);
    }

    private static void WritePackageFixture(string path, bool skinLibrary = false)
    {
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();
        if (skinLibrary)
        {
            int shader = Add("Shader", 0, []);
            int texture = Add("Texture", 0, []);
            int decal = Add("DecalColor", texture, Object(_ => { }));
            int skin = Add("ExternalSkin", shader, Object(w =>
            {
                Tag(w, "OutputBlending", PropertyKind.Byte, b => b.Write((byte)3));
                Reference(w, "Diffuse", decal);
            }));
            Add("FixtureScriptMover", 0, ClassDefaults(0, w =>
            {
                Skins(w, 0, 0, skin);
                Bool(w, "bCollideActors");
                Bool(w, "bBlockPlayers");
            }));
        }
        else
        {
            int pickup = Add("Pickup", 0, []);
            int spec = Add("TestSpec", -5, Object(writer =>
            {
                Reference(writer, "ItemClass", -4);
                Tag(writer, "MinStackSize", PropertyKind.Int, body => body.Write(3));
                Tag(writer, "MaxStackSize", PropertyKind.Int, body => body.Write(9));
            }));
            int slot = Add("TestSlot", -6, Object(writer => Reference(writer, "LootSpec", spec)));
            int weaponPickup = Add("WeaponPickups", 0, ClassDefaults(pickup, writer =>
            {
                Reference(writer, "LootSlot", slot);
                Text(writer, "FriendlyName", "Fixture Pickup");
                Text(writer, "UseVerbText", "Collect");
            }), pickup);
            int fixtureClass = Add("FixtureContainer", 0, [], weaponPickup);
            int actor = Add("FixtureActor", fixtureClass, Object(_ => { }));
            int model = Add("Model", -2, Object(_ => { }, writer =>
            {
                writer.Write(new byte[41]); // Empty bounds and sphere.
                writer.Write(4);
                writer.Write(7);
                writer.Write(new byte[5]); // Empty geometry arrays.
            }));
            int beamClass = Add("LightBeamShader", 0, []);
            Add("FixtureBeam", beamClass, Object(_ => { }));
            int shaderClass = Add("Shader", 0, []);
            int localSkin = Add("TranslucentSkin", shaderClass, Object(w => Tag(w, "OutputBlending", PropertyKind.Byte, b => b.Write((byte)2))));
            Add("ByteDistortion", shaderClass, Object(w => Tag(w, "DistortionStrength", PropertyKind.Byte, b => b.Write((byte)173))));
            Add("FloatDistortion", shaderClass, Object(w => Tag(w, "DistortionStrength", PropertyKind.Float, b => b.Write(61.5f))));
            int plainMaterial = Add("PlainSurface", shaderClass, Object(_ => { }));
            int mesh = Add("FixtureMesh", -9, Object(w => Tag(w, "Materials", PropertyKind.Array, body =>
            {
                Compact(body, 3);
                for (int i = 0; i < 3; i++)
                {
                    Reference(body, "Material", plainMaterial);
                    Bool(body, "EnableCollision");
                    Name(body, "None");
                }
            }), MeshWithEmptyMiddleSection));
            int prop = Add("FixtureProp", 0, []);
            int plain = Add("Plain", prop, Object(w => Reference(w, "StaticMesh", mesh)));
            int painted = Add("Painted", prop, Object(w =>
            {
                Reference(w, "StaticMesh", mesh);
                Skins(w, localSkin);
            }));
            int inherited = Add("InheritedSkin", -8, Object(w => Reference(w, "StaticMesh", mesh)));
            Add("MyLevel", -1, Object(_ => { }, writer =>
            {
                writer.Write(4);
                writer.Write(4);
                foreach (int reference in new[] { actor, plain, painted, inherited }) Compact(writer, reference);
                writer.Write(new byte[13]); // Empty URL strings and options, port and valid flag.
                writer.Write(4);
                writer.Write(19);
                Compact(writer, model);
            }));
        }

        (string Name, string Class, int Outer)[] imports = skinLibrary ? [] :
        [
            ("Level", "Class", 0), ("Model", "Class", 0), ("FixtureItems", "Package", 0),
            ("FixtureItem", "Class", -3), ("LootItemSpecification", "Class", 0), ("LootSlot", "Class", 0),
            ("FixtureSkins", "Package", 0), ("FixtureScriptMover", "Class", -7), ("StaticMesh", "Class", 0)
        ];
        byte[] importTable = Encode(writer =>
        {
            foreach (var import in imports)
            {
                Name(writer, "Core");
                Name(writer, import.Class);
                writer.Write(import.Outer);
                Name(writer, import.Name);
            }
        });
        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        stream.Position = 64;
        byte[] exportTable = Encode(writer =>
        {
            foreach (var export in exports)
            {
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0L); // Outer and reserved field.
                Name(writer, export.Name);
                writer.Write(0L); // Object flags.
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, (int)stream.Position);
                writer.Write(0);
                output.Write(export.Payload);
            }
        });
        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + '\0'));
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

        int Add(string name, int classRef, byte[] payload, int super = 0)
        {
            exports.Add((name, classRef, super, payload));
            return exports.Count;
        }

        void Bool(BinaryWriter writer, string field)
        {
            Name(writer, field);
            writer.Write((byte)(0x80 | (int)PropertyKind.Bool));
        }

        void Skins(BinaryWriter writer, params int[] refs) => Tag(writer, "Skins", PropertyKind.Array, body =>
        {
            Compact(body, refs.Length);
            foreach (int reference in refs) Compact(body, reference);
        });

        byte[] ClassDefaults(int super, Action<BinaryWriter> tags) => Encode(writer =>
        {
            writer.Write(4);
            writer.Write(3);
            Compact(writer, super);
            writer.Write(new byte[3]); // UStruct references.
            Name(writer, "None");
            writer.Write(new byte[19]); // Source positions, hashes and empty bytecode.
            writer.Write(new byte[22]); // UState masks, label table offset and flags.
            writer.Write(4);
            writer.Write(2);
            writer.Write(new byte[23]); // Class flags, GUID, dependencies, imports and Within.
            Name(writer, "None"); // ConfigName.
            writer.Write(new byte[32]); // Empty class metadata and flags.
            Name(writer, "None"); // Author.
            tags(writer);
            Name(writer, "None");
        });

        byte[] Object(Action<BinaryWriter> tags, Action<BinaryWriter>? native = null) => Encode(writer =>
        {
            writer.Write(4);
            writer.Write(3);
            tags(writer);
            Name(writer, "None");
            native?.Invoke(writer);
        });

        void Reference(BinaryWriter writer, string field, int reference) =>
            Tag(writer, field, PropertyKind.Object, body => Compact(body, reference));

        void Text(BinaryWriter writer, string field, string value) => Tag(writer, field, PropertyKind.Str, body =>
        {
            Compact(body, value.Length + 1);
            body.Write(Encoding.Unicode.GetBytes(value + '\0'));
        });

        void Tag(BinaryWriter writer, string field, PropertyKind kind, Action<BinaryWriter> write)
        {
            byte[] body = Encode(write);
            Name(writer, field);
            writer.Write((byte)(0x50 | (byte)kind));
            writer.Write(checked((byte)body.Length));
            writer.Write(body);
        }

        void Name(BinaryWriter writer, string name)
        {
            if (!names.TryGetValue(name, out int index)) names.Add(name, index = names.Count);
            Compact(writer, index);
            writer.Write(0);
        }
    }

    private static void MeshWithEmptyMiddleSection(BinaryWriter writer)
    {
        writer.Write(new byte[41]); // Primitive bounds.
        writer.Write(4);
        writer.Write(8);
        Compact(writer, 3);
        foreach (ushort triangles in new ushort[] { 1, 0, 1 })
        {
            writer.Write(new byte[12]); // Sections share the same index range.
            writer.Write(triangles);
        }
        writer.Write(new byte[25]); // Render bounds.
        Compact(writer, 3);
        foreach (var point in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
        {
            writer.Write(point.X);
            writer.Write(point.Y);
            writer.Write(point.Z);
            writer.Write(new byte[12]); // Packed tangents and normal.
        }
        Compact(writer, 0); // UV streams.
        Compact(writer, 3);
        foreach (ushort index in new ushort[] { 0, 1, 2 }) writer.Write(index);
    }

    private static byte[] Encode(Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        write(writer);
        return buffer.ToArray();
    }

    private static void Compact(BinaryWriter writer, int number)
    {
        int magnitude = Math.Abs(number);
        writer.Write((byte)((magnitude & 0x3F) | (magnitude > 0x3F ? 0x40 : 0) | (number < 0 ? 0x80 : 0)));
        for (magnitude >>= 6; magnitude > 0; magnitude >>= 7)
            writer.Write((byte)((magnitude & 0x7F) | (magnitude > 0x7F ? 0x80 : 0)));
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        foreach (string map in new[] { "0-Lighthouse", "1-Welcome", "1-Medical" })
        {
            string path = Path.Combine(root, "Content", "Maps", map + ".bsm");
            if (!File.Exists(path))
            {
                check($"wave6_{map}_loads_package_metadata", false, $"Map missing at {path}");
                continue;
            }

            var level = BsmLevelLoader.LoadMap(path, decodeTextures: false);
            CheckScriptedHandAttachments(level, check);
            if (map == "0-Lighthouse")
            {
                check("wave6_lighthouse_has_no_interactables_or_destructibles",
                    level.Interactables.Count == 0 && level.Destructibles.Count == 0,
                    $"{level.Interactables.Count} interactables, {level.Destructibles.Count} destructibles");
                continue;
            }

            CheckResolvedPickups(level, defaults, check);
            CheckLegacyConsumables(level, check);
            if (map == "1-Welcome")
                CheckWelcome(level, check);
            else
                CheckMedical(level, defaults, check);
        }
    }

    private static void CheckScriptedHandAttachments(BsmLevelData level, Action<string, bool, string?> check)
    {
        var actions = level.ScriptGraph.Nodes.Where(node => node.ClassName == "ActionApplyScriptedHandAttachment");
        var classRefs = actions.Select(node => node.Properties.GetValueOrDefault("AttachmentClass")).OfType<int>().ToArray();
        var visuals = level.ScriptedHandAttachmentVisuals;
        if (level.MapName != "1-Welcome")
        {
            check($"scripted_hand_attachments_{level.MapName}_resolve_static_meshes",
                classRefs.Length > 0 && classRefs.All(classRef =>
                    visuals.GetValueOrDefault(classRef) is { SkeletalMeshRef: 0 } visual &&
                    level.StaticMeshes.ContainsKey(visual.StaticMeshRef)), null);
            return;
        }

        var attachment = classRefs.Length == 1 ? visuals.GetValueOrDefault(classRefs[0]) : null;
        bool expectedHypo = attachment is { StaticMeshRef: 0, MaterialOverrideRefs.Count: 1 } &&
            level.SkeletalMeshes.TryGetValue(attachment.SkeletalMeshRef, out var mesh) &&
            mesh.Name.Equals("PlasmidEquipMESH", StringComparison.OrdinalIgnoreCase) &&
            level.Materials.GetValueOrDefault(attachment.MaterialOverrideRefs[0])?.FullName
                .EndsWith(".plasmidequip_red_diffuse_shader", StringComparison.OrdinalIgnoreCase) == true &&
            mesh.Sections.Any(section => section.MaterialIndex == 1 &&
                level.Materials.GetValueOrDefault(section.MaterialRef)?.FullName
                    .EndsWith(".plasmidequip_trans_shader", StringComparison.OrdinalIgnoreCase) == true);
        check("scripted_hand_attachments_welcome_resolve_skeletal_hypo_and_native_skin", expectedHypo, null);
    }

    private static void CheckResolvedPickups(BsmLevelData level, ClassDefaultsReader defaults,
        Action<string, bool, string?> check)
    {
        var pickups = level.PlacementMetadata.Where(actor =>
            defaults.IsDerivedFrom(level.Package, actor.Actor.ClassIndex, "Pickup")).ToArray();
        var resolved = level.Interactables.Where(item => !string.IsNullOrWhiteSpace(item.ItemClassName))
            .Select(item => item.ActorExportRef).ToHashSet();
        var unresolved = pickups.Where(actor => !resolved.Contains(actor.Actor.Index)).ToArray();
        string detail = $"{pickups.Length - unresolved.Length}/{pickups.Length} placed pickups resolved";
        if (unresolved.Length > 0)
            detail += $" ({string.Join(", ", unresolved.Select(actor => actor.Label ?? actor.Actor.Name))})";
        check($"wave6_{level.MapName}_resolves_all_placed_pickups", pickups.Length > 0 && unresolved.Length == 0, detail);
    }

    private static void CheckLegacyConsumables(BsmLevelData level, Action<string, bool, string?> check)
    {
        var eve = level.Interactables.Where(item =>
            item.ClassName.Contains("EVEHypo", StringComparison.OrdinalIgnoreCase)).ToArray();
        var adam = level.Interactables.Where(item =>
            item.ClassName.Contains("AdamPickup", StringComparison.OrdinalIgnoreCase)).ToArray();
        check($"wave6_{level.MapName}_preserves_eve_hypo_and_adam_kinds", eve.Length > 0 && adam.Length > 0 &&
            eve.All(item => item.Kind == InteractableKind.EveHypo) && adam.All(item => item.Kind == InteractableKind.Adam),
            $"{eve.Length} EVE hypos, {adam.Length} ADAM pickups");
    }

    private static void CheckWelcome(BsmLevelData level, Action<string, bool, string?> check)
    {
        CheckPickup(level, "WrenchPickup0", InteractableKind.Weapon, "ShockDesignerClasses.WrenchPickupItem", check);
        CheckPickup(level, "ElectroBoltPickup", InteractableKind.Plasmid, "ShockGame.ElectricBolt", check);
        CheckPickup(level, "FirstPistol", InteractableKind.Weapon, "ShockDesignerClasses.PistolPickupItem", check);
        check("wave6_welcome_classifies_radio_as_quest_item", level.Interactables.Any(item =>
            item.ClassName == "Wel_RadioPickup" && item.Kind == InteractableKind.KeyOrQuestItem), null);

        var blockages = level.Destructibles.Where(actor => Matches("Wel_Blockage0", actor.ActorName, actor.Label)).ToArray();
        check("wave6_welcome_reads_both_elevator_blockages", blockages.Length == 2 &&
            blockages[0].ActorExportRef != blockages[1].ActorExportRef && blockages.All(actor => actor is
            {
                DestroysOnDamage: true, NotifiesScriptingOnDamage: true, EffectTag: "ElevatorBlockBreak"
            }), $"{blockages.Length} blockages");
    }

    private static void CheckMedical(BsmLevelData level, ClassDefaultsReader defaults, Action<string, bool, string?> check)
    {
        var machineRefs = level.PlacementMetadata.Where(actor =>
            defaults.IsDerivedFrom(level.Package, actor.Actor.ClassIndex, "ShockMachine"))
            .Select(actor => actor.Actor.Index).ToHashSet();
        var stationRefs = level.Interactables.Where(item => item.Kind == InteractableKind.VendingOrStation)
            .Select(item => item.ActorExportRef).ToHashSet();
        check("wave6_medical_emits_all_shock_machines", machineRefs.Count > 0 && machineRefs.IsSubsetOf(stationRefs),
            $"{machineRefs.Count} ShockMachine actors, {stationRefs.Count} stations");

        var growth = FindInteractable(level, "GrowthStation");
        check("wave6_medical_reads_growth_station", growth is
        {
            ClassName: "PlaceableGrowthStation", Kind: InteractableKind.VendingOrStation, IsHealingStation: false
        }, growth?.ClassName);
        var health = FindInteractable(level, "HealthStation1");
        check("wave6_medical_reads_healing_station", health is
        {
            Kind: InteractableKind.VendingOrStation, IsHealingStation: true
        }, health?.ClassName);

        CheckPickup(level, "IncineratePickup", InteractableKind.Plasmid, "ShockGame.Incineration", check);
        CheckPickup(level, "TKPlasmid", InteractableKind.Plasmid, "ShockGame.Telekinesis", check);
        CheckPickup(level, "StandardBulletPickup1", InteractableKind.AmmoOrCash, "ShockGame.Pistol_Bullet", check, stackSize: 7);

        var padlock = level.Destructibles.FirstOrDefault(actor => Matches("GatePadlock", actor.ActorName, actor.Label));
        check("wave6_medical_reads_gate_padlock_reactions", padlock is
        {
            DestroysOnDamage: true, NotifiesScriptingOnDamage: true, NotifyReason: "Shattered"
        }, padlock?.NotifyReason);
    }

    private static void CheckPickup(BsmLevelData level, string name, InteractableKind kind, string itemClass,
        Action<string, bool, string?> check, int? stackSize = null)
    {
        var pickup = FindInteractable(level, name);
        check($"wave6_{level.MapName}_reads_{name}_loot", pickup is not null && pickup.Kind == kind &&
            pickup.ItemClassName == itemClass && pickup.ItemClassRef != 0 &&
            (!stackSize.HasValue || pickup.StackSize == stackSize), pickup is null ? "Pickup missing" :
            $"{pickup.Kind}, {pickup.ItemClassName}, reference {pickup.ItemClassRef}, stack {pickup.StackSize}");
    }

    private static LevelInteractable? FindInteractable(BsmLevelData level, string name) =>
        level.Interactables.FirstOrDefault(actor => Matches(name, actor.ActorName, actor.Label));

    private static bool Matches(string name, string actorName, string label) =>
        name.Equals(actorName, StringComparison.OrdinalIgnoreCase) || name.Equals(label, StringComparison.OrdinalIgnoreCase);
}
