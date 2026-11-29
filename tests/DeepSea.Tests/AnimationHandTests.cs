using DeepSea.Core;
using System.Text.Json;

namespace DeepSea.Tests;

static class AnimationHandTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        var hand = new HandControlProfile();
        int swaps = 0, fired = 0, casts = 0;
        hand.SwapStarted += () => swaps++;
        hand.FireWeaponRequested += () => fired++;
        hand.CastPlasmidRequested += () => casts++;
        hand.PressPrimary();
        hand.PressSecondary();
        check("secondary_only_swaps", hand.Phase == HandSwapPhase.Holster &&
            swaps == 1 && fired == 1 && casts == 0, null);
        hand.Advance(0.055f);
        hand.PressPrimary();
        hand.PressSecondary();
        check("classic_holster", swaps == 1 && hand.HolsterProgress == 0.5f && fired == 2 && casts == 0, null);
        hand.Advance(0.055f);
        check("classic_swap_midpoint", hand.ActiveHand == ActiveHandMode.Plasmid && hand.Phase == HandSwapPhase.Draw, null);
        hand.PressPrimary();
        check("classic_draw_plasmid", fired == 2 && casts == 1, null);
        hand.Advance(0.11f);
        hand.PressPlasmid();
        hand.PressPrimary();
        hand.PressSecondary();
        hand.PressPrimary();
        check("classic_holster_plasmid", fired == 2 && casts == 3, null);
        hand.Advance(0.11f);
        hand.PressPrimary();
        check("classic_draw_weapon", fired == 3 && casts == 3, null);
        hand.Advance(1);
        check("classic_cast_and_swap_back", casts == 3 && swaps == 2 && hand.Phase == HandSwapPhase.Ready && hand.ActiveHand == ActiveHandMode.Weapon, null);

        hand.PressPlasmid();
        hand.Advance(HandControlProfile.SwapSeconds * 0.75f);
        check("classic_q_draw_progress", hand.ActiveHand == ActiveHandMode.Plasmid &&
            hand.Phase == HandSwapPhase.Draw && Math.Abs(hand.DrawProgress - 0.5f) < 1e-5f, null);
        hand.Advance(HandControlProfile.SwapSeconds);
        hand.PressSecondary();
        hand.Advance(HandControlProfile.SwapSeconds);
        check("classic_single_frame_swap", hand.Phase == HandSwapPhase.Ready && hand.ActiveHand == ActiveHandMode.Weapon, null);

        var directory = Directory.CreateTempSubdirectory("animation-catalog-");
        var path = Path.Combine(directory.FullName, "manifest.json");
        try
        {
            check("missing_animation_cache", AnimationCatalog.Load(path).Count == 0, null);
            File.WriteAllText(path, "{");
            check("malformed_animation_cache", AnimationCatalog.Load(path).Count == 0, null);
            var manifest = new AnimationManifest([
                new("Splicer", "Stride_B", "example.glb", 1, true, "Run"),
                new("Splicer", "Stride", "example.glb", 1, false, "Walk"),
                new("FirstPersonPistol", "Shot", "example.glb", 1, false, "Fire"),
                new("FirstPersonPlasmid", "Glow", "example.glb", 1, false, "Cast"),
                new("FirstPersonPlasmid", "Spark", "example.glb", 1, false, "Cast", "Electric"),
                new("Turret", "Idle", "turret.glb", 2, false),
                new("Cutscene", "Rooted", @"\outside.glb", 1, false),
                new("Cutscene", "Escape", "../example.glb", 1, false)
            ]);
            File.WriteAllText(path, JsonSerializer.Serialize(manifest));
            var catalog = AnimationCatalog.Load(path);
            check("catalog_implicit_slot", catalog.TryResolveEnemyClip(EnemyArchetype.Turret, EnemyAnimIntent.Idle)?.Name == "Idle", null);
            check("catalog_relative_paths_only", catalog.Count == 6 &&
                catalog.TryResolveNamedClip("Rooted") is null && catalog.TryResolveNamedClip("Escape") is null, null);
            check("catalog_role_slots",
                catalog.TryResolveEnemyClip(EnemyArchetype.Splicer, EnemyAnimIntent.Chase)?.HasRootMotion == true &&
                catalog.TryResolveWeaponClip(ActiveWeaponKind.Pistol, WeaponAnimIntent.Attack)?.Name == "Shot" &&
                catalog.TryResolvePlasmidClip("electric", PlasmidAnimIntent.Cast)?.Name == "Spark" &&
                catalog.TryResolvePlasmidClip("other", PlasmidAnimIntent.Cast)?.Name == "Glow", null);
            check("catalog_named_exact_then_prefix", catalog.TryResolveNamedClip("STRIDE")?.Name == "Stride" &&
                catalog.TryResolveNamedClip("stride_")?.Name == "Stride_B" && catalog.TryResolveNamedClip("missing") is null, null);
        }
        finally { File.Delete(path); directory.Delete(); }
    }
}
