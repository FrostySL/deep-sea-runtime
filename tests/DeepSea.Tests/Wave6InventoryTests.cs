using System.Text.Json;
using System.Text.Json.Serialization;
using DeepSea.Core;

namespace DeepSea.Tests;

public static class Wave6InventoryTests
{
    private const string Wrench = "ShockDesignerClasses.WrenchPickupItem";
    private const string ElectroBolt = "ShockGame.ElectricBolt";
    private const string Credits = "ShockGame.Credits";
    private const string QuarantineKey = "ShockDesignerClasses.SteinmanQuarantineKey";

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckLoadouts(check);
        CheckPickupsAndHands(check);
        CheckLegacyPickupVariants(check);
        CheckWorldActions(check);
        CheckSaveRoundTrips(check);
    }

    private static void CheckLoadouts(Action<string, bool, string?> check)
    {
        var empty = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var hands = new HandControlProfile();
        var director = new PlayerInventoryDirector(empty, hands);
        int requests = 0;
        hands.FireWeaponRequested += () => requests++;
        hands.CastPlasmidRequested += () => requests++;
        hands.SwapStarted += () => requests++;

        empty.SelectWeapon(ActiveWeaponKind.Pistol);
        hands.PressPrimary();
        hands.PressSecondary();
        hands.PressPlasmid();
        hands.Advance(HandControlProfile.SwapSeconds);
        check("wave6_campaign_starts_without_owned_inventory",
            !empty.HasWrench && !empty.HasPistol && !empty.HasAnyWeapon && !empty.HasElectroBolt &&
            !empty.HasAnyPlasmid && empty.OwnedPlasmids.Count == 0 && empty.ActivePlasmid is null &&
            empty.ItemCounts.Count == 0 && empty.MedKits == 0 && empty.EveHypos == 0 && empty.Dollars == 0 &&
            empty.Adam == 0 && empty.PistolMag == 0 && empty.PistolReserve == 0, null);
        check("wave6_empty_hands_cannot_attack_cast_or_swap",
            !empty.TrySelectWeapon(ActiveWeaponKind.Pistol) && empty.ActiveWeapon != ActiveWeaponKind.Pistol &&
            empty.TryPrimaryAttack() == new CombatHitResult(false, false, false, 0f, 0f, false, "") &&
            empty.TryCastElectroBolt() == new CombatHitResult(false, false, false, 0f, 0f, true, "") &&
            empty.Eve == empty.MaxEve && !hands.HasAnyEquippedHand && !hands.CanUseActiveHand &&
            hands.Phase == HandSwapPhase.Ready && requests == 0, null);

        empty.RestoreFromSave(MakeSave(empty, director.CaptureSnapshot()) with { Eve = 0f, EveHypos = 1 });
        check("wave6_unowned_electro_bolt_cannot_consume_a_hypo",
            !empty.TryCastElectroBolt().Fired && empty.Eve == 0f && empty.EveHypos == 1, null);

        var starter = new PlayerState();
        check("wave6_default_sandbox_loadout_preserves_starter_equipment",
            starter.HasWrench && starter.HasPistol && starter.HasElectroBolt && starter.HasAnyPlasmid &&
            starter.HasWeapon(ActiveWeaponKind.Wrench) && starter.HasWeapon(ActiveWeaponKind.Pistol) &&
            starter.MedKits == 2 && starter.EveHypos == 2 && starter.Dollars == 25 && starter.Adam == 0 &&
            starter.PistolMag == 6 && starter.PistolReserve == 24 &&
            starter.ActiveWeapon == ActiveWeaponKind.Wrench && starter.TryPrimaryAttack().Fired &&
            starter.TryCastElectroBolt().Fired, null);
    }

    private static void CheckPickupsAndHands(Action<string, bool, string?> check)
    {
        var player = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var hands = new HandControlProfile();
        var director = new PlayerInventoryDirector(player, hands);
        var emptySnapshot = director.CaptureSnapshot();
        List<InventoryReceivedNotification> receipts = [];
        director.InventoryReceived += receipts.Add;

        director.CollectPickup(Wrench, "WrenchPickup", itemClassRef: 29);
        check("wave6_wrench_pickup_unlocks_equips_and_reports_native_class",
            player.HasWrench && player.HasAnyWeapon && player.HasWeapon(ActiveWeaponKind.Wrench) &&
            player.ActiveWeapon == ActiveWeaponKind.Wrench && hands.ActiveHand == ActiveHandMode.Weapon &&
            hands.HasAnyEquippedHand && hands.CanUseActiveHand && player.TryPrimaryAttack().Fired &&
            receipts is [{ ItemClassName: Wrench, ItemClassRef: 29, Amount: 1 }], null);

        director.CollectPickup(null, ElectroBolt);
        hands.PressSecondary();
        bool startedSwap = hands.Phase == HandSwapPhase.Holster;
        hands.Advance(HandControlProfile.SwapSeconds);
        check("wave6_electro_bolt_pickup_enables_hand_swap",
            startedSwap && player.HasElectroBolt && player.HasAnyPlasmid && player.OwnedPlasmids.Count == 1 &&
            player.ActivePlasmid is not null && hands.ActiveHand == ActiveHandMode.Plasmid &&
            hands.CanUseActiveHand && hands.Phase == HandSwapPhase.Ready && player.TryCastElectroBolt().Fired, null);

        hands.ForceActiveHand(ActiveHandMode.Weapon);
        hands.PressSecondary();
        bool handled = director.HandleWorldAction(Action("ActionRunConsoleCommand", ("Command", "switchtoplasmids")));
        check("wave6_console_switch_equips_plasmid_and_finishes_swap",
            handled && hands.ActiveHand == ActiveHandMode.Plasmid && hands.Phase == HandSwapPhase.Ready, null);

        hands.PressSecondary();
        hands.Advance(HandControlProfile.SwapSeconds / 4);
        bool swapPending = hands.Phase == HandSwapPhase.Holster && hands.HolsterProgress > 0f;
        director.RestoreSnapshot(emptySnapshot);
        check("wave6_empty_snapshot_clears_a_pending_hand_swap_immediately",
            swapPending && hands.Phase == HandSwapPhase.Ready && hands.HolsterProgress == 0f &&
            !hands.HasAnyEquippedHand && !hands.CanUseActiveHand, null);

        var plasmidOnly = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var plasmidHands = new HandControlProfile();
        var plasmidDirector = new PlayerInventoryDirector(plasmidOnly, plasmidHands);
        plasmidDirector.CollectPickup(ElectroBolt, "PlasmidPickup");
        check("wave6_first_plasmid_equips_without_a_weapon",
            !plasmidOnly.HasAnyWeapon && plasmidHands.ActiveHand == ActiveHandMode.Plasmid &&
            plasmidHands.CanUseActiveHand && plasmidHands.Phase == HandSwapPhase.Ready, null);

        var directSelectHands = new HandControlProfile();
        directSelectHands.SetAvailability(() => false, () => true);
        directSelectHands.PressPlasmid();
        check("wave6_plasmid_button_selects_directly_when_weapon_is_unavailable",
            directSelectHands.ActiveHand == ActiveHandMode.Plasmid &&
            directSelectHands.Phase == HandSwapPhase.Ready, null);

        const string pistol = "ShockDesignerClasses.PistolPickupItem";
        var pistolOnly = new PlayerState(pistolMagSize: 2, initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        pistolOnly.GrantItem(pistol);
        check("wave6_pistol_pickup_selects_and_loads_first_weapon",
            !pistolOnly.HasWrench && pistolOnly.HasPistol && pistolOnly.ActiveWeapon == ActiveWeaponKind.Pistol &&
            pistolOnly.PistolMag == pistolOnly.PistolMagSize && pistolOnly.TryPrimaryAttack().Fired, null);

        pistolOnly.GrantItem(pistol);
        bool keptPartialMagazine = pistolOnly.PistolMag == 1;
        pistolOnly.Step(pistolOnly.PistolFireInterval);
        bool emptiedMagazine = pistolOnly.TryPrimaryAttack().Fired && pistolOnly.PistolMag == 0;
        pistolOnly.GrantItem(pistol);
        check("wave6_owned_pistol_pickup_refills_only_an_empty_magazine",
            keptPartialMagazine && emptiedMagazine && pistolOnly.PistolMag == pistolOnly.PistolMagSize, null);
    }

    private static void CheckLegacyPickupVariants(Action<string, bool, string?> check)
    {
        const string bullet = "Fixture.StandardBulletPickup";
        const string ammo = "Fixture.SpecialAmmoPickup";
        const string medHypo = "Fixture.EmergencyMedHypoPickup";
        const string eveHypo = "Fixture.EmergencyEVEHypoPickup";
        const string adam = "Fixture.BonusADAMPickup";
        const string food = "Fixture.FieldBandagePickup";
        const string wine = "Fixture.TableWinePickup";
        const string cash = "Fixture.LooseCashPickup";
        const string unknown = "Fixture.UnclassifiedPickup";
        var legacy = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);

        legacy.CollectPickup(bullet);
        bool firstAmmoStack = legacy.PistolReserve == 12;
        legacy.CollectPickup(ammo);
        check("wave6_legacy_ammo_pickup_variants_each_grant_twelve_pistol_rounds",
            firstAmmoStack && legacy.PistolReserve == 24, null);

        legacy.ApplyDamage(45);
        legacy.GrantItem(ElectroBolt);
        bool spentEve = legacy.TryCastElectroBolt().Fired && legacy.Eve < legacy.MaxEve;
        legacy.CollectPickup(medHypo);
        legacy.CollectPickup(eveHypo);
        bool recoveredImmediately = legacy.Health == 95 && legacy.Eve == legacy.MaxEve &&
            legacy.MedKits == 0 && legacy.EveHypos == 0;
        legacy.CollectPickup(medHypo);
        legacy.CollectPickup(eveHypo);
        check("wave6_legacy_hypo_pickup_variants_heal_then_stock_one_each",
            spentEve && recoveredImmediately && legacy.Health == 95 && legacy.Eve == legacy.MaxEve &&
            legacy.MedKits == 1 && legacy.EveHypos == 1, null);

        legacy.ApplyDamage(45);
        legacy.CollectPickup(food);
        bool restoredByFood = legacy.Health == 65 && legacy.Eve == legacy.MaxEve;
        legacy.CollectPickup(wine);
        legacy.CollectPickup(adam);
        check("wave6_legacy_food_drink_and_adam_pickup_variants_keep_fixed_effects",
            restoredByFood && legacy.Health == 75 && legacy.Eve == legacy.MaxEve - 5 && legacy.Adam == 20, null);

        legacy.CollectPickup(cash);
        bool grantedCash = legacy.Dollars == 15;
        legacy.CollectPickup(unknown);
        check("wave6_legacy_cash_and_unclassified_pickups_keep_the_cash_default",
            grantedCash && legacy.Dollars == 30, null);

        var generic = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        generic.ApplyDamage(45);
        string[] variants = [bullet, ammo, medHypo, eveHypo, adam, food, wine, cash, unknown, QuarantineKey];
        foreach (string variant in variants)
            generic.GrantItem(variant, 3);
        check("wave6_generic_grants_stack_noncanonical_classes_without_legacy_pickup_effects",
            variants.All(variant => generic.GetItemCount(variant) == 3) && generic.Health == 55 &&
            generic.Eve == generic.MaxEve && generic.PistolReserve == 0 && generic.MedKits == 0 &&
            generic.EveHypos == 0 && generic.Adam == 0 && generic.Dollars == 0, null);
    }

    private static void CheckWorldActions(Action<string, bool, string?> check)
    {
        var player = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var director = new PlayerInventoryDirector(player);
        List<InventoryReceivedNotification> receipts = [];
        director.InventoryReceived += receipts.Add;

        bool gaveCredits = director.HandleWorldAction(Action("ActionGiveItemsToPlayer",
            ("ItemClass_Name", Credits), ("ItemClassRef", 49), ("StackSize", 7)));
        bool gaveKey = director.HandleWorldAction(Action("ActionGiveItemsToPlayer", ("ItemClass", QuarantineKey)));
        bool gaveNothing = director.HandleWorldAction(Action("ActionGiveItemsToPlayer"));
        check("wave6_give_items_grants_requested_stack_and_ignores_empty_args",
            gaveCredits && gaveKey && !gaveNothing && player.Dollars == 7 &&
            receipts is [{ ItemClassName: Credits, ItemClassRef: 49, Amount: 7 },
                { ItemClassName: QuarantineKey, ItemClassRef: null, Amount: 1 }], null);
        check("wave6_inventory_count_accepts_native_and_leaf_names",
            director.GetPlayerInventoryCount(Credits) == 7 && director.GetPlayerInventoryCount("Credits") == 7 &&
            director.GetPlayerInventoryCount(QuarantineKey) == 1 &&
            director.GetPlayerInventoryCount("SteinmanQuarantineKey") == 1, null);

        bool removedCredits = director.HandleWorldAction(Action("ActionRemoveItemsFromPlayer",
            ("ItemClass_Name", Credits), ("StackSize", 3)));
        bool removedKey = director.HandleWorldAction(Action("ActionRemoveItemsFromPlayer",
            ("ItemClass", "SteinmanQuarantineKey")));
        check("wave6_remove_items_updates_currency_and_quest_item_counts",
            removedCredits && removedKey && player.Dollars == 4 && director.GetPlayerInventoryCount(Credits) == 4 &&
            director.GetPlayerInventoryCount(QuarantineKey) == 0 && receipts.Count == 2, null);

        player.GrantItem("ShockDesignerClasses.BioAmmoHypo", 2);
        player.GrantItem("ShockGame.Pistol_Bullet", 8);
        check("wave6_hypo_and_bullet_classes_update_distinct_inventory_counts",
            player.EveHypos == 2 && player.PistolReserve == 8 && player.GetItemCount("BioAmmoHypo") == 2 &&
            player.GetItemCount("Pistol_Bullet") == 8 && player.RemoveItem("BioAmmoHypo", 4) == 2 &&
            player.EveHypos == 0 && player.PistolReserve == 8, null);

        bool gaveNumericRef = director.HandleWorldAction(Action("ActionGiveItemsToPlayer", ("ItemClass", 49)));
        bool gaveTextRef = director.HandleWorldAction(Action("ActionGiveItemsToPlayer", ("ItemClass", "49")));
        bool referencesHadNoEffect = receipts.Count == 2 && player.Dollars == 4 &&
            director.GetPlayerInventoryCount("49") == 0;
        bool gaveFallback = director.HandleWorldAction(Action("ActionGiveItemsToPlayer",
            ("ItemClass_Name", "  None  "), ("InventoryClass_Name", QuarantineKey)));
        check("wave6_give_items_requires_a_class_name_and_uses_valid_fallback_aliases",
            !gaveNumericRef && !gaveTextRef && referencesHadNoEffect && gaveFallback &&
            director.GetPlayerInventoryCount(QuarantineKey) == 1 && receipts.Count == 3 &&
            receipts[^1].ItemClassName == QuarantineKey, null);
    }

    private static void CheckSaveRoundTrips(Action<string, bool, string?> check)
    {
        var player = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var hands = new HandControlProfile();
        var director = new PlayerInventoryDirector(player, hands);
        director.CollectPickup(Wrench, "WrenchPickup");
        director.CollectPickup(ElectroBolt, "PlasmidPickup");
        player.GrantItem("ShockGame.Incineration");
        player.GrantItem("ShockDesignerClasses.LogPickup");
        player.GrantItem(QuarantineKey, 2);
        hands.ForceActiveHand(ActiveHandMode.Plasmid);

        var snapshot = director.CaptureSnapshot();
        var saved = MakeSave(player, snapshot) with { ActiveWeapon = nameof(ActiveWeaponKind.Pistol) };
        var decoded = JsonSerializer.Deserialize<PlayerSaveState>(JsonSerializer.Serialize(saved));
        var restored = new PlayerState();
        var restoredHands = new HandControlProfile();
        var restoredDirector = new PlayerInventoryDirector(restored, restoredHands);
        if (decoded is not null)
            restored.RestoreFromSave(decoded);
        check("wave6_save_roundtrip_restores_ownership_active_weapon_and_item_counts",
            decoded?.InventorySnapshot is not null && restored.HasWrench && !restored.HasPistol &&
            restored.HasElectroBolt && restored.ActiveWeapon == ActiveWeaponKind.Wrench &&
            restored.OwnedPlasmids.Count == 2 && snapshot.OwnedPlasmids.All(restored.OwnedPlasmids.Contains) &&
            restored.ActivePlasmid == snapshot.ActivePlasmid && restored.AudioDiariesFound == 1 &&
            restored.GetItemCount(QuarantineKey) == 2 && restored.ItemCounts.Count == snapshot.ItemCounts.Count &&
            snapshot.ItemCounts.All(item => restored.ItemCounts.GetValueOrDefault(item.Key) == item.Value), null);
        if (decoded?.InventorySnapshot is { } decodedSnapshot)
            restoredDirector.RestoreSnapshot(decodedSnapshot);
        check("wave6_snapshot_restore_syncs_active_hand",
            restoredHands.ActiveHand == ActiveHandMode.Plasmid && restoredHands.CanUseActiveHand &&
            restoredHands.Phase == HandSwapPhase.Ready, null);

        var legacySource = new PlayerState();
        var legacy = MakeSave(legacySource, null) with
        {
            ActiveWeapon = nameof(ActiveWeaponKind.Pistol), PistolMag = 2, PistolReserve = 5
        };
        var legacyJson = JsonSerializer.Serialize(legacy,
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        var legacyDecoded = JsonSerializer.Deserialize<PlayerSaveState>(legacyJson);
        var legacyRestored = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        if (legacyDecoded is not null)
            legacyRestored.RestoreFromSave(legacyDecoded);
        check("wave6_legacy_save_roundtrip_retains_starter_ownership",
            legacyDecoded is { InventorySnapshot: null } && legacyRestored.HasWrench && legacyRestored.HasPistol &&
            legacyRestored.HasElectroBolt && legacyRestored.MedKits == 2 && legacyRestored.EveHypos == 2 &&
            legacyRestored.Dollars == 25 && legacyRestored.PistolMag == 2 && legacyRestored.PistolReserve == 5 &&
            legacyRestored.ActiveWeapon == ActiveWeaponKind.Pistol, null);
    }

    private static PlayerSaveState MakeSave(PlayerState player, PlayerInventorySnapshot? snapshot) =>
        new(MapName: "Fixture", PosX: 0f, PosY: 0f, PosZ: 0f, Yaw: 0f, Pitch: 0f,
            Health: player.Health, Eve: player.Eve, MedKits: player.MedKits, EveHypos: player.EveHypos,
            Dollars: player.Dollars, Adam: player.Adam, PistolMag: player.PistolMag, PistolReserve: player.PistolReserve,
            ActiveWeapon: player.ActiveWeapon.ToString(), UnlockedDoors: [], OpenedDoors: [], CollectedPickups: [],
            TriggeredOnceZones: [], DefeatedEnemies: null, ScriptSnapshot: null, InventorySnapshot: snapshot);

    private static WorldActionRequest Action(string actionClass, params (string Key, object? Value)[] args) =>
        new(0, 0, 0, actionClass, args.ToDictionary(arg => arg.Key, arg => arg.Value), []);
}
