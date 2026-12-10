using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace DeepSea.Core;

public enum ActiveWeaponKind { Wrench, Pistol }
public enum PlayerLoadoutPreset { SandboxStarter, CampaignEmpty }

public sealed record CombatHitResult(
    bool Fired,
    bool NeedReload,
    bool OutOfEve,
    float Damage,
    float RangeMeters,
    bool IsShock,
    string StatusText);

public sealed record PlayerInventorySnapshot(
    bool HasWrench,
    bool HasPistol,
    bool HasElectroBolt,
    IReadOnlyList<string> OwnedPlasmids,
    string? ActivePlasmid,
    string ActiveHand,
    int AudioDiariesFound,
    IReadOnlyDictionary<string, int> ItemCounts);

public readonly record struct SavedPropVector(float X, float Y, float Z);

public sealed record ScriptedPropSnapshot(int ActorRef, SavedPropVector Position, SavedPropVector Rotation,
    SavedPropVector LinearVelocity, SavedPropVector AngularVelocity, bool Sleeping);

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
    RadioLogAndViewTriggerSnapshot? StorySnapshot = null,
    PlayerInventorySnapshot? InventorySnapshot = null,
    ScriptedHandSnapshot? ScriptedHandSnapshot = null,
    IReadOnlyList<ScriptedPropSnapshot>? ScriptedProps = null,
    IReadOnlyList<SetpiecePoseSnapshot>? SetpiecePoses = null)
{
    public IReadOnlyList<string>? DisabledTriggers { get; init; }
    public IReadOnlyList<string>? DisabledVolumes { get; init; }
    public IReadOnlyList<string>? EnabledVolumes { get; init; }
    public VolumeStateSnapshot? VolumeSnapshot { get; init; }
    public IReadOnlyList<string>? ActivatedSwitches { get; init; }
    public IReadOnlyDictionary<int, int>? TriggerEnterCounts { get; init; }
}

public sealed record SetpiecePoseSnapshot(int ActorRef, string ClipName, double PositionSeconds);

/// <summary>
/// Player combat, inventory, weapon and plasmid state driven by values from ConfigINI.IBF.
/// </summary>
public sealed class PlayerState : IHandLoadout
{
    private const string ElectricBoltClass = "ShockGame.ElectricBolt";
    private readonly List<string> _ownedPlasmids = [];
    private readonly Dictionary<string, int> _itemCounts = new(StringComparer.OrdinalIgnoreCase);

    public float Health { get; private set; } = 100f;
    public float MaxHealth { get; } = 100f;
    public float Eve { get; private set; } = 100f;
    public float MaxEve { get; } = 100f;

    public int MedKits { get; private set; }
    public int EveHypos { get; private set; }
    public int Dollars { get; private set; }
    public int Adam { get; private set; }
    public int AudioDiariesFound { get; private set; }
    public bool HasWrench { get; private set; }
    public bool HasPistol { get; private set; }
    public bool HasAnyWeapon => HasWrench || HasPistol;
    public bool HasElectroBolt { get; private set; }
    public bool HasAnyPlasmid => HasElectroBolt || _ownedPlasmids.Count > 0;
    public IReadOnlyCollection<string> OwnedPlasmids { get; }
    public string? ActivePlasmid { get; private set; }
    public IReadOnlyDictionary<string, int> ItemCounts { get; }
    internal ActiveHandMode InventoryActiveHand { get; set; } = ActiveHandMode.Weapon;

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
        float electroStunSec = 3.5f,
        PlayerLoadoutPreset initialLoadout = PlayerLoadoutPreset.SandboxStarter)
    {
        PistolMagSize = Math.Max(1, pistolMagSize);
        PistolMaxReserve = Math.Max(PistolMagSize, pistolMaxReserve);
        OwnedPlasmids = _ownedPlasmids.AsReadOnly();
        ItemCounts = new ReadOnlyDictionary<string, int>(_itemCounts);
        if (initialLoadout == PlayerLoadoutPreset.SandboxStarter)
        {
            RestoreStarterOwnership();
            MedKits = EveHypos = 2;
            Dollars = 25;
            PistolMag = PistolMagSize;
            PistolReserve = Math.Min(24, PistolMaxReserve);
        }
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

    public bool HasWeapon(ActiveWeaponKind weapon) => weapon switch
    {
        ActiveWeaponKind.Wrench => HasWrench,
        ActiveWeaponKind.Pistol => HasPistol,
        _ => false,
    };

    public void SelectWeapon(ActiveWeaponKind weapon) => TrySelectWeapon(weapon);

    public bool TrySelectWeapon(ActiveWeaponKind weapon)
    {
        if (!HasWeapon(weapon)) return false;
        if (ActiveWeapon != weapon)
        {
            ActiveWeapon = weapon;
            ReloadRemaining = 0f;
        }
        return true;
    }

    // Classic slots: weapons have fixed number-key slots (1 = Wrench, 2 = Pistol); plasmids fill F1, F2, ... in pickup order.
    private static readonly ActiveWeaponKind[] WeaponSlotOrder = [ActiveWeaponKind.Wrench, ActiveWeaponKind.Pistol];

    public IReadOnlyList<ActiveWeaponKind> OwnedWeapons => WeaponSlotOrder.Where(HasWeapon).ToArray();

    public bool TrySelectWeaponSlot(int slot) =>
        slot >= 1 && slot <= WeaponSlotOrder.Length && TrySelectWeapon(WeaponSlotOrder[slot - 1]);

    public bool CycleWeapon(int direction)
    {
        var owned = OwnedWeapons;
        int index = ListIndexOf(owned, ActiveWeapon);
        if (owned.Count < 2 || index < 0 || direction == 0) return false;
        return TrySelectWeapon(owned[Wrap(index + Math.Sign(direction), owned.Count)]);
    }

    public bool TrySelectPlasmidSlot(int slot)
    {
        if (slot < 1 || slot > _ownedPlasmids.Count) return false;
        ActivePlasmid = _ownedPlasmids[slot - 1];
        return true;
    }

    public bool CyclePlasmid(int direction)
    {
        int index = ActivePlasmid is null ? -1 : _ownedPlasmids.FindIndex(n => string.Equals(n, ActivePlasmid, StringComparison.OrdinalIgnoreCase));
        if (_ownedPlasmids.Count < 2 || index < 0 || direction == 0) return false;
        ActivePlasmid = _ownedPlasmids[Wrap(index + Math.Sign(direction), _ownedPlasmids.Count)];
        return true;
    }

    private static int ListIndexOf<T>(IReadOnlyList<T> list, T item)
    {
        for (int i = 0; i < list.Count; i++)
            if (EqualityComparer<T>.Default.Equals(list[i], item)) return i;
        return -1;
    }

    private static int Wrap(int index, int count) => (index % count + count) % count;

    public CombatHitResult TryPrimaryAttack(bool targetIsShocked = false)
    {
        if (!HasWeapon(ActiveWeapon) || FireCooldown > 0f || IsReloading)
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
        if (!HasElectroBolt || PlasmidCooldown > 0f)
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
        if (!HasPistol || ActiveWeapon != ActiveWeaponKind.Pistol || IsReloading) return false;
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
        if (!IsItemClass(className)) return "";
        // Existing callers supply an actor class, which retains its legacy effects and quantities.
        if (className.Contains("MedHypo", StringComparison.OrdinalIgnoreCase))
        {
            if (Health < MaxHealth - 10f)
            {
                Health = MathF.Min(MaxHealth, Health + 40f);
                return "First Aid Kit (+40 Health)";
            }
            MedKits = AddUpTo(MedKits, 1, 9);
            return $"First Aid Kit (+1 MedKit -> {MedKits})";
        }
        if (className.Contains("EVEHypo", StringComparison.OrdinalIgnoreCase))
        {
            if (Eve < MaxEve - 10f)
            {
                Eve = MaxEve;
                return "EVE Hypo (EVE Full)";
            }
            EveHypos = AddUpTo(EveHypos, 1, 9);
            return $"EVE Hypo (+1 Hypo -> {EveHypos})";
        }
        if (className.Contains("Adam", StringComparison.OrdinalIgnoreCase))
        {
            Adam = AddUpTo(Adam, 20);
            return $"ADAM (+20 -> {Adam})";
        }
        if (className.Contains("LogPickup", StringComparison.OrdinalIgnoreCase))
        {
            AudioDiariesFound = AddUpTo(AudioDiariesFound, 1);
            AddStack(className.Trim(), 1);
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
            PistolReserve = AddUpTo(PistolReserve, 12, PistolMaxReserve);
            return $"Pistol Rounds (+12 -> {PistolReserve})";
        }

        Dollars = AddUpTo(Dollars, 15);
        return $"{className.Replace("Pickup", "")} (+$15 -> ${Dollars})";
    }

    public string GrantItem(string itemClassName, int amount = 1)
    {
        if (amount <= 0 || !IsItemClass(itemClassName)) return "";
        itemClassName = itemClassName.Trim();
        string leaf = ClassLeaf(itemClassName);
        var kind = ClassifyItem(leaf);
        switch (kind)
        {
            case InventoryItemKind.Wrench:
            case InventoryItemKind.Pistol:
                bool firstWeapon = !HasAnyWeapon;
                if (kind == InventoryItemKind.Wrench)
                {
                    HasWrench = true;
                    if (firstWeapon) SelectWeapon(ActiveWeaponKind.Wrench);
                    return "Wrench collected";
                }
                if (PistolMag == 0) PistolMag = PistolMagSize;
                HasPistol = true;
                if (firstWeapon) SelectWeapon(ActiveWeaponKind.Pistol);
                return "Pistol collected";
            case InventoryItemKind.ElectroBolt:
            case InventoryItemKind.Plasmid:
                if (GetItemCount(itemClassName) == 0) _ownedPlasmids.Add(itemClassName);
                if (kind == InventoryItemKind.ElectroBolt) HasElectroBolt = true;
                ActivePlasmid ??= itemClassName;
                return kind == InventoryItemKind.ElectroBolt ? "Electro Bolt collected" : $"{leaf} collected";
            case InventoryItemKind.MedKit:
                MedKits = AddUpTo(MedKits, amount, 9);
                return $"First Aid Kits: {MedKits}";
            case InventoryItemKind.EveHypo:
                EveHypos = AddUpTo(EveHypos, amount, 9);
                return $"EVE Hypos: {EveHypos}";
            case InventoryItemKind.Credits:
                Dollars = AddUpTo(Dollars, amount);
                return $"Dollars: ${Dollars}";
            case InventoryItemKind.Adam:
                Adam = AddUpTo(Adam, amount);
                return $"ADAM: {Adam}";
            case InventoryItemKind.PistolAmmo:
                PistolReserve = AddUpTo(PistolReserve, amount, PistolMaxReserve);
                return $"Pistol Rounds: {PistolReserve}";
            case InventoryItemKind.Food:
                Health = MathF.Min(MaxHealth, Health + 15f * amount);
                return $"{leaf} consumed";
            case InventoryItemKind.Alcohol:
                Health = MathF.Min(MaxHealth, Health + 10f * amount);
                Eve = MathF.Max(0f, Eve - 5f * amount);
                return $"{leaf} consumed";
            case InventoryItemKind.Diary:
                AudioDiariesFound = AddUpTo(AudioDiariesFound, amount);
                AddStack(itemClassName, amount);
                return $"Audio Diary collected (#{AudioDiariesFound})";
            default:
                AddStack(itemClassName, amount);
                return $"{leaf} collected (x{amount})";
        }
    }

    public int RemoveItem(string itemClassName, int amount = 1)
    {
        if (amount <= 0 || !IsItemClass(itemClassName)) return 0;
        itemClassName = itemClassName.Trim();
        int removed = Math.Min(amount, GetItemCount(itemClassName));
        if (removed <= 0) return 0;

        switch (ClassifyItem(ClassLeaf(itemClassName)))
        {
            case InventoryItemKind.Wrench:
                HasWrench = false;
                ClampActiveWeapon();
                break;
            case InventoryItemKind.Pistol:
                HasPistol = false;
                ClampActiveWeapon();
                break;
            case InventoryItemKind.ElectroBolt:
                HasElectroBolt = false;
                _ownedPlasmids.RemoveAll(name => ClassifyItem(ClassLeaf(name)) == InventoryItemKind.ElectroBolt);
                if (ActivePlasmid is { } active && ClassifyItem(ClassLeaf(active)) == InventoryItemKind.ElectroBolt)
                    ActivePlasmid = _ownedPlasmids.FirstOrDefault();
                break;
            case InventoryItemKind.Plasmid:
                string? plasmid = FindStoredClass(_ownedPlasmids, itemClassName);
                _ownedPlasmids.Remove(plasmid!);
                if (string.Equals(ActivePlasmid, plasmid, StringComparison.OrdinalIgnoreCase))
                    ActivePlasmid = _ownedPlasmids.FirstOrDefault();
                break;
            case InventoryItemKind.MedKit:
                MedKits -= removed;
                break;
            case InventoryItemKind.EveHypo:
                EveHypos -= removed;
                break;
            case InventoryItemKind.Credits:
                Dollars -= removed;
                break;
            case InventoryItemKind.Adam:
                Adam -= removed;
                break;
            case InventoryItemKind.PistolAmmo:
                PistolReserve -= removed;
                break;
            default:
                string key = FindStoredClass(_itemCounts.Keys, itemClassName)!;
                if (_itemCounts[key] == removed) _itemCounts.Remove(key);
                else _itemCounts[key] -= removed;
                break;
        }
        return removed;
    }

    public int GetItemCount(string itemClassName)
    {
        if (!IsItemClass(itemClassName)) return 0;
        itemClassName = itemClassName.Trim();
        return ClassifyItem(ClassLeaf(itemClassName)) switch
        {
            InventoryItemKind.Wrench => HasWrench ? 1 : 0,
            InventoryItemKind.Pistol => HasPistol ? 1 : 0,
            InventoryItemKind.ElectroBolt => HasElectroBolt ? 1 : 0,
            InventoryItemKind.Plasmid => FindStoredClass(_ownedPlasmids, itemClassName) is null ? 0 : 1,
            InventoryItemKind.MedKit => MedKits,
            InventoryItemKind.EveHypo => EveHypos,
            InventoryItemKind.Credits => Dollars,
            InventoryItemKind.Adam => Adam,
            InventoryItemKind.PistolAmmo => PistolReserve,
            _ => FindStoredClass(_itemCounts.Keys, itemClassName) is { } key ? _itemCounts[key] : 0,
        };
    }

    internal PlayerInventorySnapshot CaptureInventorySnapshot() => new(
        HasWrench, HasPistol, HasElectroBolt, _ownedPlasmids.ToArray(), ActivePlasmid,
        InventoryActiveHand.ToString(), AudioDiariesFound, new Dictionary<string, int>(_itemCounts, _itemCounts.Comparer));

    internal void RestoreInventorySnapshot(PlayerInventorySnapshot snapshot)
    {
        HasWrench = snapshot.HasWrench;
        HasPistol = snapshot.HasPistol;
        HasElectroBolt = snapshot.HasElectroBolt;
        _ownedPlasmids.Clear();
        _ownedPlasmids.AddRange(snapshot.OwnedPlasmids);
        ActivePlasmid = snapshot.ActivePlasmid;
        InventoryActiveHand = string.Equals(snapshot.ActiveHand, nameof(ActiveHandMode.Plasmid), StringComparison.OrdinalIgnoreCase)
            ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon;
        AudioDiariesFound = snapshot.AudioDiariesFound;
        _itemCounts.Clear();
        foreach (var (itemClass, count) in snapshot.ItemCounts) _itemCounts[itemClass] = count;
        ClampActiveWeapon();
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
        if (s.InventorySnapshot is { } inventory)
        {
            RestoreInventorySnapshot(inventory);
        }
        else
        {
            RestoreStarterOwnership();
            ClampActiveWeapon();
        }
        FireCooldown = 0f;
        ReloadRemaining = 0f;
        PlasmidCooldown = 0f;
    }

    private void RestoreStarterOwnership()
    {
        HasWrench = HasPistol = HasElectroBolt = true;
        _ownedPlasmids.Clear();
        _ownedPlasmids.Add(ElectricBoltClass);
        ActivePlasmid = ElectricBoltClass;
        InventoryActiveHand = ActiveHandMode.Weapon;
        _itemCounts.Clear();
    }

    private void ClampActiveWeapon()
    {
        if (HasWeapon(ActiveWeapon)) return;
        ActiveWeapon = HasWrench || !HasPistol ? ActiveWeaponKind.Wrench : ActiveWeaponKind.Pistol;
        ReloadRemaining = 0f;
    }

    private void AddStack(string itemClassName, int amount)
    {
        string key = FindStoredClass(_itemCounts.Keys, itemClassName) ?? itemClassName;
        _itemCounts[key] = AddUpTo(_itemCounts.GetValueOrDefault(key), amount);
    }

    private static int AddUpTo(int current, int amount, int limit = int.MaxValue) =>
        (int)Math.Min((long)current + amount, limit);

    internal static bool IsItemClass([NotNullWhen(true)] string? name) => !string.IsNullOrWhiteSpace(name) &&
        !name.Trim().Equals("None", StringComparison.OrdinalIgnoreCase) && ClassLeaf(name).Length > 0 &&
        !ScriptActionArgs.TryNumber(name, out _);

    private static string ClassLeaf(string name) => name[(name.LastIndexOf('.') + 1)..].Trim();

    private static string? FindStoredClass(IEnumerable<string> names, string itemClassName)
    {
        string leaf = ClassLeaf(itemClassName);
        string? match = null;
        foreach (string name in names)
        {
            if (string.Equals(name, itemClassName, StringComparison.OrdinalIgnoreCase)) return name;
            if ((!itemClassName.Contains('.') || !name.Contains('.')) &&
                string.Equals(ClassLeaf(name), leaf, StringComparison.OrdinalIgnoreCase))
                match ??= name;
        }
        return match;
    }

    private enum InventoryItemKind
    {
        Other, Wrench, Pistol, ElectroBolt, Plasmid, MedKit, EveHypo, Credits, Adam, PistolAmmo,
        OtherAmmo, Food, Alcohol, Cigarettes, Diary,
    }

    private static InventoryItemKind ClassifyItem(string leaf)
    {
        leaf = leaf.ToLowerInvariant();
        return leaf switch
        {
            "wrench" or "wrenchpickup" or "wrenchpickupitem" => InventoryItemKind.Wrench,
            "pistol" or "pistolpickup" or "pistolpickupitem" => InventoryItemKind.Pistol,
            "electricbolt" or "electrobolt" => InventoryItemKind.ElectroBolt,
            "incineration" or "telekinesis" or "berserkrage" => InventoryItemKind.Plasmid,
            "medhypo" or "medhypopickup" => InventoryItemKind.MedKit,
            "bioammohypo" or "bioammohypopickup" or "evehypo" or "evehypopickup" => InventoryItemKind.EveHypo,
            "credits" or "creditspickup" or "dollarpickup" or "moneypickup" => InventoryItemKind.Credits,
            "adam" or "adampickup" => InventoryItemKind.Adam,
            "pistol_bullet" or "pistolbullet" or "pistol_bulletpickup" or "ammopickup" => InventoryItemKind.PistolAmmo,
            "bandage" or "bandagepickup" or "powerbar" or "powerbarpickup" or "chips" or "chipspickup" => InventoryItemKind.Food,
            "wine" or "winepickup" or "whisky" or "whiskypickup" or "vodka" or "vodkapickup" or "gin" or "ginpickup" => InventoryItemKind.Alcohol,
            _ when leaf.EndsWith("key", StringComparison.Ordinal) || leaf.EndsWith("keypickup", StringComparison.Ordinal) ||
                leaf.EndsWith("keypickupitem", StringComparison.Ordinal) || leaf.Contains("questitem") => InventoryItemKind.Other,
            _ when leaf.Contains("logpickup") || leaf.Contains("diary") => InventoryItemKind.Diary,
            _ when leaf.Contains("bullet") || leaf.Contains("buckshot") || leaf.Contains("ammo") => InventoryItemKind.OtherAmmo,
            _ when leaf.Contains("plasmid") => InventoryItemKind.Plasmid,
            _ when leaf.Contains("cigarette") => InventoryItemKind.Cigarettes,
            _ => InventoryItemKind.Other,
        };
    }
}
