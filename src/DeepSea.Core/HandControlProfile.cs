namespace DeepSea.Core;

public enum ActiveHandMode { Weapon, Plasmid }
public enum HandSwapPhase { Ready, Holster, Draw }

public sealed class HandControlProfile
{
    public const float SwapSeconds = 0.22f;
    private const float Half = SwapSeconds / 2;
    private float elapsed;
    private Func<bool> _canUseWeapon = () => true;
    private Func<bool> _canUsePlasmid = () => true;

    public ActiveHandMode ActiveHand { get; private set; } = ActiveHandMode.Weapon;
    public HandSwapPhase Phase { get; private set; }
    public bool CanUseActiveHand => CanUse(ActiveHand);
    public bool HasAnyEquippedHand => _canUseWeapon() || _canUsePlasmid();
    public float HolsterProgress => Phase == HandSwapPhase.Ready ? 0 : Math.Min(elapsed / Half, 1);
    public float DrawProgress => Phase == HandSwapPhase.Draw ? (elapsed - Half) / Half : 0;
    public event Action? SwapStarted;
    public event Action? FireWeaponRequested;
    public event Action? CastPlasmidRequested;

    public void SetAvailability(Func<bool> canUseWeapon, Func<bool> canUsePlasmid)
    {
        ArgumentNullException.ThrowIfNull(canUseWeapon);
        ArgumentNullException.ThrowIfNull(canUsePlasmid);
        _canUseWeapon = canUseWeapon;
        _canUsePlasmid = canUsePlasmid;
    }

    public void PressPrimary()
    {
        if (ActiveHand == ActiveHandMode.Weapon && _canUseWeapon())
            FireWeaponRequested?.Invoke();
        else if (ActiveHand == ActiveHandMode.Plasmid && _canUsePlasmid())
            CastPlasmidRequested?.Invoke();
    }

    public void PressSecondary()
    {
        if (Phase == HandSwapPhase.Ready && _canUseWeapon() && _canUsePlasmid())
        {
            Phase = HandSwapPhase.Holster;
            SwapStarted?.Invoke();
        }
    }

    public void PressPlasmid()
    {
        if (ActiveHand != ActiveHandMode.Weapon || !_canUsePlasmid()) return;

        if (_canUseWeapon())
            PressSecondary();
        else
            ForceActiveHand(ActiveHandMode.Plasmid);
    }

    public void ForceActiveHand(ActiveHandMode mode)
    {
        if (!CanUse(mode)) return;

        RestoreActiveHand(mode);
    }

    internal void RestoreActiveHand(ActiveHandMode mode)
    {
        ActiveHand = mode;
        ResetSwap();
    }

    public void Advance(float seconds)
    {
        if (Phase == HandSwapPhase.Ready || !float.IsFinite(seconds) || seconds <= 0) return;

        ActiveHandMode otherHand = ActiveHand == ActiveHandMode.Weapon ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon;
        if (!CanUse(Phase == HandSwapPhase.Holster ? otherHand : ActiveHand))
        {
            ResetSwap();
            return;
        }

        elapsed += seconds;
        if (Phase == HandSwapPhase.Holster && elapsed >= Half)
        {
            ActiveHand = otherHand;
            Phase = HandSwapPhase.Draw;
        }
        if (elapsed >= SwapSeconds)
            ResetSwap();
    }

    private bool CanUse(ActiveHandMode mode) => mode switch
    {
        ActiveHandMode.Weapon => _canUseWeapon(),
        ActiveHandMode.Plasmid => _canUsePlasmid(),
        _ => false
    };

    private void ResetSwap()
    {
        Phase = HandSwapPhase.Ready;
        elapsed = 0;
    }
}
