namespace DeepSea.Core;

public enum ActiveHandMode { Weapon, Plasmid }
public enum HandSwapPhase { Ready, Holster, Draw }

/// <summary>Slot-based selection the hand profile drives (implemented by <see cref="PlayerState"/>).</summary>
public interface IHandLoadout
{
    bool CycleWeapon(int direction);
    bool CyclePlasmid(int direction);
    bool TrySelectWeaponSlot(int slot);
    bool TrySelectPlasmidSlot(int slot);
}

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
    /// <summary>Raised when the selected weapon or plasmid changed (wheel, number key or F-key).</summary>
    public event Action<ActiveHandMode>? SelectionChanged;
    private IHandLoadout? _loadout;

    public void SetLoadout(IHandLoadout loadout) => _loadout = loadout ?? throw new ArgumentNullException(nameof(loadout));

    /// <summary>Mouse wheel: step to the next (+1) or previous (-1) item of the hand that is currently active.</summary>
    public bool Scroll(int direction)
    {
        if (_loadout is null || Phase != HandSwapPhase.Ready || !CanUseActiveHand) return false;
        bool changed = ActiveHand == ActiveHandMode.Weapon ? _loadout.CycleWeapon(direction) : _loadout.CyclePlasmid(direction);
        if (changed) SelectionChanged?.Invoke(ActiveHand);
        return changed;
    }

    /// <summary>Number keys 1-8: choose a weapon slot; raises the weapon hand if the plasmid hand was up.</summary>
    public bool EquipWeaponSlot(int slot) => EquipSlot(ActiveHandMode.Weapon, slot);

    /// <summary>F1-F6: choose a plasmid slot; raises the plasmid hand if the weapon hand was up.</summary>
    public bool EquipPlasmidSlot(int slot) => EquipSlot(ActiveHandMode.Plasmid, slot);

    private bool EquipSlot(ActiveHandMode hand, int slot)
    {
        if (_loadout is null) return false;
        bool selected = hand == ActiveHandMode.Weapon ? _loadout.TrySelectWeaponSlot(slot) : _loadout.TrySelectPlasmidSlot(slot);
        if (!selected) return false;
        SelectionChanged?.Invoke(hand);
        // During the holster half of a swap ActiveHand still names the hand being lowered.
        ActiveHandMode raisedHand = Phase == HandSwapPhase.Holster
            ? (ActiveHand == ActiveHandMode.Weapon ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon)
            : ActiveHand;
        if (raisedHand != hand)
        {
            if (Phase == HandSwapPhase.Ready && CanUse(ActiveHand)) PressSecondary();
            else ForceActiveHand(hand);
        }
        return true;
    }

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
