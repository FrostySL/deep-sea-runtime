namespace DeepSea.Core;

public enum ActiveWeaponKind { Wrench, Pistol }

public sealed record CombatHitResult(
    bool Fired,
    bool NeedReload,
    bool OutOfEve,
    float Damage,
    float RangeMeters,
    bool IsShock,
    string StatusText);

public sealed record PlayerSaveState(
    string MapName,
    float PosX,
    float PosY,
    float PosZ,
    float Yaw,
    float Pitch,
    float Health,
    float Eve,
    int MedKits,
    int EveHypos,
    int Dollars,
    int Adam,
    int PistolMag,
    int PistolReserve,
    string ActiveWeapon,
    List<string> UnlockedDoors,
    List<string> OpenedDoors,
    List<string> CollectedPickups,
    List<string> TriggeredOnceZones,
    List<string>? DefeatedEnemies,
    ScriptRuntimeSnapshot? ScriptSnapshot,
    MoverControllerSnapshot? MoverSnapshot = null,
    WorldEffectsSnapshot? EffectsSnapshot = null,
    ChoreographySnapshot? ChoreographySnapshot = null,
    ActorStateSnapshot? ActorStateSnapshot = null,
    RadioLogAndViewTriggerSnapshot? StorySnapshot = null);

/// <summary>
/// Player combat, inventory, weapon and plasmid state driven by values from ConfigINI.IBF.
/// </summary>
public sealed class PlayerState
{
    public float Health { get; private set; } = 100f;
    public float MaxHealth { get; } = 100f;
    public float Eve { get; private set; } = 100f;
    public float MaxEve { get; } = 100f;

    public int MedKits { get; private set; } = 2;
    public int EveHypos { get; private set; } = 2;
    public int Dollars { get; private set; } = 25;
    public int Adam { get; private set; }
    public int AudioDiariesFound { get; private set; }

    public ActiveWeaponKind ActiveWeapon { get; private set; } = ActiveWeaponKind.Wrench;
    public int PistolMagSize { get; }
    public int PistolMaxReserve { get; }
    public int PistolMag { get; private set; }
    public int PistolReserve { get; private set; }

    public float WrenchDamage { get; }
    public float WrenchRangeMeters { get; }
    public float WrenchShockMultiplier { get; }
    public float PistolDamage { get; }
    public float PistolFireInterval { get; }
    public float PistolReloadDuration { get; }
    public float ElectroBoltEveCost { get; }
    public float ElectroBoltDamage { get; }
    public float ElectroBoltStunSeconds { get; }

    public float FireCooldown { get; private set; }
    public float ReloadRemaining { get; private set; }
    public float PlasmidCooldown { get; private set; }
    public bool IsReloading => ReloadRemaining > 0f;

    public PlayerState(
        int pistolMagSize = 6,
        int pistolMaxReserve = 48,
        float wrenchDamage = 34f,
        float wrenchRangeMeters = 2.4f,
        float wrenchShockMult = 4.0f,
        float pistolDamage = 28f,
        float pistolFireRate = 1.0f,
        float pistolReloadRate = 1.0f,
        float electroEveCost = 25f,
        float electroDamage = 18f,
        float electroStunSec = 3.5f)
    {
        PistolMagSize = Math.Max(1, pistolMagSize);
        PistolMaxReserve = Math.Max(PistolMagSize, pistolMaxReserve);
        PistolMag = PistolMagSize;
        PistolReserve = Math.Min(24, PistolMaxReserve);
        WrenchDamage = wrenchDamage;
        WrenchRangeMeters = wrenchRangeMeters;
        WrenchShockMultiplier = wrenchShockMult;
        PistolDamage = pistolDamage;
        PistolFireInterval = 0.28f / Math.Clamp(pistolFireRate, 0.25f, 4f);
        PistolReloadDuration = 1.45f / Math.Clamp(pistolReloadRate, 0.25f, 4f);
        ElectroBoltEveCost = electroEveCost;
        ElectroBoltDamage = electroDamage;
        ElectroBoltStunSeconds = electroStunSec;
    }

    public void Step(float dt)
    {
        if (FireCooldown > 0f) FireCooldown = MathF.Max(0f, FireCooldown - dt);
        if (PlasmidCooldown > 0f) PlasmidCooldown = MathF.Max(0f, PlasmidCooldown - dt);
        if (ReloadRemaining > 0f)
        {
            ReloadRemaining = MathF.Max(0f, ReloadRemaining - dt);
            if (ReloadRemaining <= 0f)
                FinishReload();
        }
    }

    public void SelectWeapon(ActiveWeaponKind weapon)
    {
        if (ActiveWeapon == weapon) return;
        ActiveWeapon = weapon;
        ReloadRemaining = 0f;
    }

    public CombatHitResult TryPrimaryAttack(bool targetIsShocked = false)
    {
        if (FireCooldown > 0f || IsReloading)
            return new CombatHitResult(false, false, false, 0f, 0f, false, "");

        if (ActiveWeapon == ActiveWeaponKind.Wrench)
        {
            FireCooldown = 0.48f;
            float dmg = targetIsShocked ? WrenchDamage * WrenchShockMultiplier : WrenchDamage;
            return new CombatHitResult(true, false, false, dmg, WrenchRangeMeters, false,
                targetIsShocked ? $"Wrench SMASH ({dmg:F0} SHOCKED!)" : "Wrench swing");
        }

        if (PistolMag <= 0)
        {
            if (PistolReserve > 0)
            {
                StartReload();
                return new CombatHitResult(false, true, false, 0f, 0f, false, "Reloading Pistol...");
            }
            return new CombatHitResult(false, true, false, 0f, 0f, false, "Out of Pistol ammo!");
        }

        PistolMag--;
        FireCooldown = PistolFireInterval;
        return new CombatHitResult(true, false, false, PistolDamage, 85f, false, $"Pistol ({PistolMag}/{PistolReserve})");
    }

    public CombatHitResult TryCastElectroBolt()
    {
        if (PlasmidCooldown > 0f)
            return new CombatHitResult(false, false, false, 0f, 0f, true, "");

        if (Eve < ElectroBoltEveCost)
        {
            if (EveHypos > 0)
            {
                UseEveHypo();
            }
            else
            {
                return new CombatHitResult(false, false, true, 0f, 0f, true, "Not enough EVE!");
            }
        }

        Eve = MathF.Max(0f, Eve - ElectroBoltEveCost);
        PlasmidCooldown = 0.55f;
        return new CombatHitResult(true, false, false, ElectroBoltDamage, 28f, true, "Electro Bolt!");
    }

    public bool StartReload()
    {
        if (ActiveWeapon != ActiveWeaponKind.Pistol || IsReloading) return false;
        if (PistolMag >= PistolMagSize || PistolReserve <= 0) return false;
        ReloadRemaining = PistolReloadDuration;
        return true;
    }

    private void FinishReload()
    {
        int need = PistolMagSize - PistolMag;
        int take = Math.Min(need, PistolReserve);
        PistolMag += take;
        PistolReserve -= take;
    }

    public bool UseMedKit()
    {
        if (MedKits <= 0 || Health >= MaxHealth - 0.5f) return false;
        MedKits--;
        Health = MathF.Min(MaxHealth, Health + 55f);
        return true;
    }

    public bool UseEveHypo()
    {
        if (EveHypos <= 0 || Eve >= MaxEve - 0.5f) return false;
        EveHypos--;
        Eve = MaxEve;
        return true;
    }

    public void ApplyDamage(float amount) => Health = MathF.Max(0f, Health - MathF.Max(0f, amount));

    public string CollectPickup(string className)
    {
        if (className.Contains("MedHypo", StringComparison.OrdinalIgnoreCase))
        {
            if (Health < MaxHealth - 10f) { Health = MathF.Min(MaxHealth, Health + 40f); return "First Aid Kit (+40 Health)"; }
            MedKits = Math.Min(9, MedKits + 1);
            return $"First Aid Kit (+1 MedKit -> {MedKits})";
        }
        if (className.Contains("EVEHypo", StringComparison.OrdinalIgnoreCase))
        {
            if (Eve < MaxEve - 10f) { Eve = MaxEve; return "EVE Hypo (EVE Full)"; }
            EveHypos = Math.Min(9, EveHypos + 1);
            return $"EVE Hypo (+1 Hypo -> {EveHypos})";
        }
        if (className.Contains("Adam", StringComparison.OrdinalIgnoreCase))
        {
            Adam += 20;
            return $"ADAM (+20 -> {Adam})";
        }
        if (className.Contains("LogPickup", StringComparison.OrdinalIgnoreCase))
        {
            AudioDiariesFound++;
            return $"Audio Diary collected (#{AudioDiariesFound})";
        }
        if (className.Contains("Bandage", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("PowerBar", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Chips", StringComparison.OrdinalIgnoreCase))
        {
            Health = MathF.Min(MaxHealth, Health + 15f);
            return $"{className.Replace("Pickup", "")} (+15 Health)";
        }
        if (className.Contains("Wine", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Whisky", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Vodka", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Gin", StringComparison.OrdinalIgnoreCase))
        {
            Health = MathF.Min(MaxHealth, Health + 10f);
            Eve = MathF.Max(0f, Eve - 5f);
            return $"{className.Replace("Pickup", "")} (+10 HP, -5 EVE)";
        }
        if (className.Contains("Ammo", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Bullet", StringComparison.OrdinalIgnoreCase))
        {
            PistolReserve = Math.Min(PistolMaxReserve, PistolReserve + 12);
            return $"Pistol Rounds (+12 -> {PistolReserve})";
        }

        Dollars += 15;
        return $"{className.Replace("Pickup", "")} (+$15 -> ${Dollars})";
    }

    public void RestoreFromSave(PlayerSaveState s)
    {
        Health = Math.Clamp(s.Health, 1f, MaxHealth);
        Eve = Math.Clamp(s.Eve, 0f, MaxEve);
        MedKits = Math.Max(0, s.MedKits);
        EveHypos = Math.Max(0, s.EveHypos);
        Dollars = Math.Max(0, s.Dollars);
        Adam = Math.Max(0, s.Adam);
        PistolMag = Math.Clamp(s.PistolMag, 0, PistolMagSize);
        PistolReserve = Math.Clamp(s.PistolReserve, 0, PistolMaxReserve);
        ActiveWeapon = Enum.TryParse<ActiveWeaponKind>(s.ActiveWeapon, true, out var w) ? w : ActiveWeaponKind.Wrench;
        FireCooldown = 0f;
        ReloadRemaining = 0f;
        PlasmidCooldown = 0f;
    }
}
