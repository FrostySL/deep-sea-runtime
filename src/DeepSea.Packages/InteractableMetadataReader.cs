namespace DeepSea.Packages;

internal static class InteractableMetadataReader
{
    private readonly record struct PickupItem(PackageObjectReference Class, string Name, int StackSize);

    public static (List<LevelInteractable> Interactables, IReadOnlyList<LevelDestructible> Destructibles) Read(
        UnrealPackage package, ClassDefaultsReader defaults, IReadOnlyList<ActorPlacementMetadata> placement)
    {
        var interactables = new List<LevelInteractable>();
        var destructibles = new List<LevelDestructible>();

        foreach (var actor in placement)
        {
            var effective = actor.EffectiveProperties;
            var properties = effective.Properties;
            var legacyKind = ClassifyExisting(actor.ClassName);
            bool isPickup = legacyKind is InteractableKind.AudioDiary or InteractableKind.MedKit
                or InteractableKind.EveHypo or InteractableKind.Adam or InteractableKind.FoodOrDrink ||
                defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "Pickup") ||
                defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "WeaponPickups") ||
                defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "PlasmidPickups") ||
                IsKeyOrQuestItem(actor.ClassName);
            bool isMachine = defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "ShockMachine");
            string label = actor.Label ?? actor.Actor.Name;

            var location = properties.GetVector3("Location");
            if (isMachine || isPickup || (legacyKind.HasValue && location.HasValue && !actor.IsDoor))
            {
                var item = isPickup ? ReadPickupItem(package, defaults, effective) : null;
                var kind = isMachine ? InteractableKind.VendingOrStation :
                    isPickup ? ClassifyPickup(package, defaults, actor, item, legacyKind) : legacyKind!.Value;
                bool showHudElements = !properties.TryGet("bShowHudElements", out var hudProp) ||
                                       hudProp.Value is not bool bHud || bHud;
                bool initiallyUsable = properties.GetBool("bCanBeUsed", true) && showHudElements;
                interactables.Add(new(actor.Actor.Index, actor.Actor.Name, actor.ClassName, label, kind,
                    location.HasValue ? UnrealCoords.ToGodotPoint(location.Value) : actor.Position,
                    BsmLevelLoader.ReadYaw(properties))
                {
                    ItemClassName = item?.Name,
                    ItemClassRef = item?.Class.Index ?? 0,
                    StackSize = item?.StackSize ?? 1,
                    FriendlyName = ReadName(properties, "FriendlyName"),
                    UseVerbText = ReadName(properties, "UseVerbText"),
                    IsHealingStation = isMachine &&
                        defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "HealthStation"),
                    InitiallyUsable = initiallyUsable
                });
            }

            if (!isPickup && ReadDestructible(package, defaults, actor, label) is { } destructible)
                destructibles.Add(destructible);
        }

        return (interactables, destructibles.AsReadOnly());
    }

    private static PickupItem? ReadPickupItem(
        UnrealPackage package, ClassDefaultsReader defaults, ActorPropertyMetadata effective)
    {
        var slotOwner = effective.GetPropertyOwner("LootSlot") ?? package;
        var slot = ReadObject(new(slotOwner, GetReference(effective.Properties, "LootSlot")));
        if (slot is not { } lootSlot ||
            ReadObject(new(lootSlot.Owner, GetReference(lootSlot.Properties, "LootSpec"))) is not { } lootSpec)
            return null;

        int itemRef = GetReference(lootSpec.Properties, "ItemClass");
        if (lootSpec.Owner.GetClassName(itemRef) != "Class") return null;

        string name = lootSpec.Owner.GetFullName(itemRef);
        if (itemRef > 0 && !name.Contains('.')) name = $"{lootSpec.Owner.PackageName}.{name}";

        // Keep variable stacks deterministic by reporting the lower bound when one is serialized.
        int stackSize = lootSpec.Properties.GetInt("MinStackSize");
        if (stackSize <= 0) stackSize = Math.Max(1, lootSpec.Properties.GetInt("MaxStackSize"));
        return new(new(lootSpec.Owner, itemRef), name, stackSize);

        (UnrealPackage Owner, PropertyBag Properties)? ReadObject(PackageObjectReference reference)
        {
            if (defaults.ResolveExport(reference, package) is not { } resolved ||
                resolved.Package.GetExport(resolved.Index) is not { } export)
                return null;
            try
            {
                return (resolved.Package, PropertyReader.ReadObjectProperties(resolved.Package, export, out _));
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }
    }

    private static InteractableKind ClassifyPickup(UnrealPackage package, ClassDefaultsReader defaults,
        ActorPlacementMetadata actor, PickupItem? item, InteractableKind? legacyKind)
    {
        string className = actor.ClassName;
        string itemName = item?.Name ?? "";
        if (IsKeyOrQuestItem(className) || IsKeyOrQuestItem(itemName))
            return InteractableKind.KeyOrQuestItem;
        if (legacyKind is InteractableKind.AudioDiary or InteractableKind.MedKit or InteractableKind.EveHypo
            or InteractableKind.Adam)
            return legacyKind.Value;
        if (ActorDerivesFrom("WeaponPickups") || ItemDerivesFrom("WeaponPickup"))
            return InteractableKind.Weapon;
        if (ActorDerivesFrom("PlasmidPickups") || ItemDerivesFrom("Plasmid") ||
            className.Contains("PlasmidPickup", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.Plasmid;
        if (IsAmmoOrCash(className) || IsAmmoOrCash(itemName) ||
            itemName.Equals("ShockGame.Credits", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.AmmoOrCash;
        return InteractableKind.FoodOrDrink;

        bool ActorDerivesFrom(string ancestor) => defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, ancestor);

        bool ItemDerivesFrom(string ancestor) => item is { Class: var reference } &&
            defaults.IsDerivedFrom(reference.Package, reference.Index, ancestor);
    }

    private static LevelDestructible? ReadDestructible(
        UnrealPackage package, ClassDefaultsReader defaults, ActorPlacementMetadata actor, string label)
    {
        var effective = actor.EffectiveProperties;
        var properties = effective.Properties;
        if (properties.GetStructArray("DamagedReactions") is not { Count: > 0 } reactions ||
            actor.IsDoor || actor.IsSwitch ||
            defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "Door") ||
            defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "DoorSwitch"))
            return null;

        var owner = effective.GetPropertyOwner("DamagedReactions") ?? package;
        bool destroysOnDamage = false;
        bool notifiesOnDamage = false;
        string? notifyReason = null;
        string? effectTag = null;
        foreach (var reaction in reactions)
        {
            switch (owner.GetObjectName(GetReference(reaction, "Reaction")))
            {
                case "ReactionDestroySelf":
                    destroysOnDamage = true;
                    break;
                case "ReactionNotifyScriptingSystem":
                    notifiesOnDamage = true;
                    notifyReason ??= ReadName(reaction, "Name1");
                    break;
                case "ReactionTriggerEffectEvent":
                    effectTag ??= ReadName(reaction, "Name1");
                    break;
            }
        }

        return destroysOnDamage || notifiesOnDamage
            ? new(actor.Actor.Index, actor.Actor.Name, actor.ClassName, label, actor.Position, destroysOnDamage,
                notifiesOnDamage, notifyReason, effectTag, ReadName(properties, "DamageResistanceSetName"))
            : null;
    }

    private static int GetReference(PropertyBag properties, string name) =>
        properties.TryGet(name, out var property) && property is { Kind: PropertyKind.Object, Value: int reference }
            ? reference : 0;

    private static string? ReadName(PropertyBag properties, string propertyName) =>
        properties.GetString(propertyName) is { } name && !string.IsNullOrWhiteSpace(name) &&
            !name.Equals("None", StringComparison.OrdinalIgnoreCase) ? name : null;

    private static bool IsKeyOrQuestItem(string className) =>
        className.Contains("KeyPickup", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("QuestPickup", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("RadioPickup", StringComparison.OrdinalIgnoreCase);

    private static bool IsAmmoOrCash(string className) =>
        className.Contains("Bullet", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Buckshot", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Ammo", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Money", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Dollar", StringComparison.OrdinalIgnoreCase);

    private static InteractableKind? ClassifyExisting(string className)
    {
        if (className.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Switch", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.Switch;
        if (className.Contains("LogPickup", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("AudioDiary", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.AudioDiary;
        if (className.Contains("MedHypo", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.MedKit;
        if (className.Contains("EVEHypo", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.EveHypo;
        if (className.Contains("AdamPickup", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.Adam;
        if (className.Contains("Vending", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("HealthStation", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.VendingOrStation;
        return className.EndsWith("Pickup", StringComparison.OrdinalIgnoreCase) ? InteractableKind.FoodOrDrink : null;
    }
}
