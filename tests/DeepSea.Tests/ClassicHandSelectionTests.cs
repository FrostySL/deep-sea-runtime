using System.Text.Json;
using DeepSea.Core;

namespace DeepSea.Tests;

/// <summary>Classic BioShock selection: RMB hand switch, wheel cycling, 1-8 weapon slots, F1-F6 plasmid slots.</summary>
public static class ClassicHandSelectionTests
{
    private const string Incineration = "ShockGame.Incineration";

    public static void Run(Action<string, bool, string?> check)
    {
        CheckWeaponSlotsAndWheel(check);
        CheckPlasmidSlotsAndWheel(check);
        CheckSelectionSaveRoundTrip(check);
    }

    private static (PlayerState Player, HandControlProfile Hands, PlayerInventoryDirector Director) Fixture()
    {
        var player = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var hands = new HandControlProfile();
        var director = new PlayerInventoryDirector(player, hands);
        return (player, hands, director);
    }

    private static void CheckWeaponSlotsAndWheel(Action<string, bool, string?> check)
    {
        var (player, hands, _) = Fixture();
        int changes = 0;
        hands.SelectionChanged += _ => changes++;
        check("classic_hands_empty_loadout_ignores_wheel_and_slots",
            !hands.Scroll(1) && !hands.EquipWeaponSlot(1) && !hands.EquipPlasmidSlot(1) && changes == 0, null);

        player.GrantItem("ShockDesignerClasses.WrenchPickupItem");
        check("classic_hands_single_weapon_wheel_does_not_change",
            !hands.Scroll(1) && !hands.Scroll(-1) && player.ActiveWeapon == ActiveWeaponKind.Wrench, null);

        player.GrantItem("ShockDesignerClasses.PistolPickupItem");
        check("classic_hands_wheel_down_is_next_and_wraps",
            hands.Scroll(1) && player.ActiveWeapon == ActiveWeaponKind.Pistol &&
            hands.Scroll(1) && player.ActiveWeapon == ActiveWeaponKind.Wrench, null);
        check("classic_hands_wheel_up_is_previous_and_wraps",
            hands.Scroll(-1) && player.ActiveWeapon == ActiveWeaponKind.Pistol, null);
        check("classic_hands_number_keys_pick_fixed_weapon_slots",
            hands.EquipWeaponSlot(1) && player.ActiveWeapon == ActiveWeaponKind.Wrench &&
            hands.EquipWeaponSlot(2) && player.ActiveWeapon == ActiveWeaponKind.Pistol &&
            !hands.EquipWeaponSlot(3) && !hands.EquipWeaponSlot(0) && !hands.EquipWeaponSlot(9) &&
            player.ActiveWeapon == ActiveWeaponKind.Pistol, null);
        check("classic_hands_weapon_selection_events_fire_only_on_change", changes == 5, $"changes={changes}");
    }

    private static void CheckPlasmidSlotsAndWheel(Action<string, bool, string?> check)
    {
        var (player, hands, _) = Fixture();
        player.GrantItem("ShockDesignerClasses.WrenchPickupItem");
        player.GrantItem("ShockGame.ElectricBolt");
        player.GrantItem(Incineration);

        check("classic_hands_plasmid_key_raises_plasmid_hand_with_that_slot",
            hands.EquipPlasmidSlot(2) && player.ActivePlasmid == Incineration && hands.Phase == HandSwapPhase.Holster, null);
        hands.Advance(HandControlProfile.SwapSeconds);
        check("classic_hands_swap_completes_on_plasmid_hand", hands.ActiveHand == ActiveHandMode.Plasmid, null);

        check("classic_hands_wheel_cycles_plasmids_while_plasmid_hand_is_up",
            hands.Scroll(1) && player.ActivePlasmid == "ShockGame.ElectricBolt" &&
            hands.Scroll(-1) && player.ActivePlasmid == Incineration && player.ActiveWeapon == ActiveWeaponKind.Wrench, null);

        check("classic_hands_weapon_key_lowers_plasmid_hand",
            hands.EquipWeaponSlot(1) && hands.Phase == HandSwapPhase.Holster, null);
        hands.Advance(HandControlProfile.SwapSeconds);
        check("classic_hands_swap_completes_on_weapon_hand",
            hands.ActiveHand == ActiveHandMode.Weapon && !hands.EquipPlasmidSlot(3), null);

        // A weapon key pressed while the weapon is still being holstered must keep the weapon hand up.
        hands.PressSecondary();
        hands.Advance(HandControlProfile.SwapSeconds * 0.25f);
        check("classic_hands_weapon_key_during_holster_cancels_swap_to_plasmid",
            hands.EquipWeaponSlot(1) && hands.Phase == HandSwapPhase.Ready && hands.ActiveHand == ActiveHandMode.Weapon, null);
    }

    private static void CheckSelectionSaveRoundTrip(Action<string, bool, string?> check)
    {
        var (player, hands, director) = Fixture();
        player.GrantItem("ShockDesignerClasses.WrenchPickupItem");
        player.GrantItem("ShockDesignerClasses.PistolPickupItem");
        player.GrantItem("ShockGame.ElectricBolt");
        player.GrantItem(Incineration);
        hands.EquipWeaponSlot(2);
        hands.EquipPlasmidSlot(2);
        hands.Advance(HandControlProfile.SwapSeconds);

        var snapshot = director.CaptureSnapshot();
        var saved = new PlayerSaveState(MapName: "Fixture", PosX: 0f, PosY: 0f, PosZ: 0f, Yaw: 0f, Pitch: 0f,
            Health: player.Health, Eve: player.Eve, MedKits: 0, EveHypos: 0, Dollars: 0, Adam: 0,
            PistolMag: player.PistolMag, PistolReserve: player.PistolReserve, ActiveWeapon: player.ActiveWeapon.ToString(),
            UnlockedDoors: [], OpenedDoors: [], CollectedPickups: [], TriggeredOnceZones: [], DefeatedEnemies: null,
            ScriptSnapshot: null, InventorySnapshot: snapshot);
        var decoded = JsonSerializer.Deserialize<PlayerSaveState>(JsonSerializer.Serialize(saved))!;

        var restored = new PlayerState(initialLoadout: PlayerLoadoutPreset.CampaignEmpty);
        var restoredHands = new HandControlProfile();
        var restoredDirector = new PlayerInventoryDirector(restored, restoredHands);
        restored.RestoreFromSave(decoded);
        restoredDirector.RestoreSnapshot(decoded.InventorySnapshot!);
        check("classic_hands_save_roundtrip_keeps_weapon_plasmid_and_hand",
            restored.ActiveWeapon == ActiveWeaponKind.Pistol && restored.ActivePlasmid == Incineration &&
            restoredHands.ActiveHand == ActiveHandMode.Plasmid, null);
        check("classic_hands_restored_wheel_continues_from_saved_selection",
            restoredHands.Scroll(-1) && restored.ActivePlasmid == "ShockGame.ElectricBolt" &&
            restoredHands.EquipWeaponSlot(1) && restored.ActiveWeapon == ActiveWeaponKind.Wrench, null);
    }
}
