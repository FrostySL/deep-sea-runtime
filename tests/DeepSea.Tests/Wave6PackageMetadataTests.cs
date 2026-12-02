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
            WritePackageFixture(path);
            var level = BsmLevelLoader.LoadMap(path, decodeTextures: false);
            check("wave6_pickup_inherits_loot_slot_and_prompts_and_uses_min_stack",
                level.Interactables is [{ ClassName: "FixtureContainer", Kind: InteractableKind.Weapon,
                    ItemClassName: "FixtureItems.FixtureItem", ItemClassRef: -4, StackSize: 3,
                    FriendlyName: "Fixture Pickup", UseVerbText: "Collect" }] && level.Destructibles.Count == 0,
                level.Interactables.FirstOrDefault()?.ToString());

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

    private static void WritePackageFixture(string path)
    {
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();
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
        Add("MyLevel", -1, Object(_ => { }, writer =>
        {
            writer.Write(1);
            writer.Write(1);
            Compact(writer, actor);
            writer.Write(new byte[13]); // Empty URL strings and options, port and valid flag.
            writer.Write(4);
            writer.Write(19);
            Compact(writer, model);
        }));

        int shaderClass = Add("Shader", 0, []);
        Add("ByteDistortion", shaderClass, Object(w => Tag(w, "DistortionStrength", PropertyKind.Byte, b => b.Write((byte)173))));
        Add("FloatDistortion", shaderClass, Object(w => Tag(w, "DistortionStrength", PropertyKind.Float, b => b.Write(61.5f))));
        Add("PlainSurface", shaderClass, Object(_ => { }));

        (string Name, string Class, int Outer)[] imports =
        [
            ("Level", "Class", 0), ("Model", "Class", 0), ("FixtureItems", "Package", 0),
            ("FixtureItem", "Class", -3), ("LootItemSpecification", "Class", 0), ("LootSlot", "Class", 0)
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
