namespace DeepSea.Core;

public enum ActiveHandMode { Weapon, Plasmid }
public enum HandSwapPhase { Ready, Holster, Draw }

public sealed class HandControlProfile
{
    public const float SwapSeconds = 0.22f;
    private const float Half = SwapSeconds / 2;
    private float elapsed;
    public ActiveHandMode ActiveHand { get; private set; } = ActiveHandMode.Weapon;
    public HandSwapPhase Phase { get; private set; }
    public float HolsterProgress => Phase == HandSwapPhase.Ready ? 0 : Math.Min(elapsed / Half, 1);
    public float DrawProgress => Phase == HandSwapPhase.Draw ? (elapsed - Half) / Half : 0;
    public event Action? SwapStarted;
    public event Action? FireWeaponRequested;
    public event Action? CastPlasmidRequested;

    public void PressPrimary()
    {
        if (ActiveHand == ActiveHandMode.Weapon) FireWeaponRequested?.Invoke();
        else CastPlasmidRequested?.Invoke();
    }

    public void PressSecondary()
    {
        if (Phase == HandSwapPhase.Ready)
        {
            Phase = HandSwapPhase.Holster;
            SwapStarted?.Invoke();
        }
    }

    public void PressPlasmid()
    {
        if (ActiveHand == ActiveHandMode.Weapon)
            PressSecondary();
    }

    public void Advance(float seconds)
    {
        if (Phase == HandSwapPhase.Ready || !float.IsFinite(seconds) || seconds <= 0) return;
        elapsed += seconds;
        if (Phase == HandSwapPhase.Holster && elapsed >= Half)
        {
            ActiveHand = ActiveHand == ActiveHandMode.Weapon ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon;
            Phase = HandSwapPhase.Draw;
        }
        if (elapsed >= SwapSeconds)
        {
            Phase = HandSwapPhase.Ready;
            elapsed = 0;
        }
    }
}
