using DeepSea.Core;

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
    }
}
