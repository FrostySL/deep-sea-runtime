using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>
/// Resolves gameplay animation intents and authored names directly against the clips present
/// in an installed Havok animation rig without relying on an external manifest cache.
/// </summary>
public static class NativeAnimationResolver
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    public static HavokClipInfo? ResolveNamedClip(
        IReadOnlyList<HavokClipInfo> clips,
        string? clipName,
        bool allowPartial = true)
    {
        if (clips.Count == 0 || string.IsNullOrWhiteSpace(clipName))
            return null;

        string target = clipName.Trim();
        foreach (var clip in clips)
            if (clip.Name.Equals(target, IgnoreCase))
                return clip;

        if (!allowPartial)
            return null;

        foreach (var clip in clips)
            if (clip.Name.StartsWith(target, IgnoreCase))
                return clip;

        foreach (var clip in clips)
            if (clip.Name.Contains(target, IgnoreCase))
                return clip;

        return null;
    }

    public static HavokClipInfo? ResolveEnemyClip(
        IReadOnlyList<HavokClipInfo> clips,
        EnemyArchetype archetype,
        EnemyAnimIntent intent,
        string? pawnClassName = null)
    {
        if (clips.Count == 0) return null;

        return archetype switch
        {
            EnemyArchetype.BigDaddy => ResolveBigDaddyClip(clips, intent),
            EnemyArchetype.Turret => ResolveTurretClip(clips, intent),
            EnemyArchetype.SecurityBot => ResolveSecurityBotClip(clips, intent),
            _ => ResolveSplicerClip(clips, intent, pawnClassName)
        };
    }

    private static HavokClipInfo? ResolveSplicerClip(
        IReadOnlyList<HavokClipInfo> clips,
        EnemyAnimIntent intent,
        string? pawnClassName)
    {
        string preferredGroup = SelectSplicerGroup(pawnClassName);
        string[] groupOrder = preferredGroup switch
        {
            "Ceiling" => ["Ceiling", "Melee", "Pistol", "Default"],
            "Pistol" => ["Pistol", "Melee", "Ceiling", "Default"],
            _ => ["Melee", "Pistol", "Ceiling", "Default"]
        };

        switch (intent)
        {
            case EnemyAnimIntent.Shocked:
                return FindExact(clips, "ShockedLOOP")
                    ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Shocked", IgnoreCase))
                    ?? ResolveSplicerClip(clips, EnemyAnimIntent.Idle, pawnClassName);

            case EnemyAnimIntent.Death:
                return FindExact(clips, "Death_StumbleBWD", "Death_GrabHead", "Death_StumbleFWD", "Death_SpinLeft")
                    ?? FindMatching(clips, c => !c.IsAdditive && c.Name.StartsWith("Death_", IgnoreCase) &&
                                                !c.Name.Equals("DeathPoses", IgnoreCase));

            case EnemyAnimIntent.Idle:
                foreach (string grp in groupOrder)
                {
                    var exact = grp switch
                    {
                        "Ceiling" => FindExact(clips, "CR_fidget_A_agg", "CR_fidget_A_idle"),
                        "Pistol" => FindExact(clips, "PI_Fidget_A_idle", "PI_fidget_A_agg"),
                        "Melee" => FindExact(clips, "ME_Fidget_A_idle", "ME_fidget_A_agg"),
                        _ => null
                    };
                    if (exact is not null) return exact;
                    var byGroup = FindMatching(clips, c =>
                        !c.IsAdditive && c.Group.Equals(grp, IgnoreCase) &&
                        c.Name.Contains("fidget", IgnoreCase) &&
                        !IsSingleFrameOrScripted(c));
                    if (byGroup is not null) return byGroup;
                }
                return FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("idle", IgnoreCase) && !IsSingleFrameOrScripted(c))
                    ?? FirstNonAdditive(clips);

            case EnemyAnimIntent.Walk:
                foreach (string grp in groupOrder)
                {
                    var exact = grp switch
                    {
                        "Ceiling" => FindExact(clips, "CR_walkFWD_idle", "CR_walkFWD_agg"),
                        "Pistol" => FindExact(clips, "PI_WalkFWD_A_idle", "PI_WalkFWD_A_Agg"),
                        "Melee" => FindExact(clips, "ME_WalkFWD_A_idle", "ME_WalkFWD_A_agg"),
                        _ => null
                    };
                    if (exact is not null) return exact;
                    var byGroup = FindMatching(clips, c =>
                        !c.IsAdditive && c.Group.Equals(grp, IgnoreCase) &&
                        c.Name.Contains("walkFWD", IgnoreCase) &&
                        !c.Name.Contains("turn", IgnoreCase) &&
                        !IsSingleFrameOrScripted(c));
                    if (byGroup is not null) return byGroup;
                }
                return FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("walkFWD", IgnoreCase) && !c.Name.Contains("turn", IgnoreCase))
                    ?? ResolveSplicerClip(clips, EnemyAnimIntent.Idle, pawnClassName);

            case EnemyAnimIntent.Chase:
                foreach (string grp in groupOrder)
                {
                    var exact = grp switch
                    {
                        "Ceiling" => FindExact(clips, "CR_runFWD_agg"),
                        "Pistol" => FindExact(clips, "PI_runFWD_agg"),
                        "Melee" => FindExact(clips, "ME_runFWD_A_agg", "ME_RunFWD_B_agg"),
                        _ => null
                    };
                    if (exact is not null) return exact;
                    var byGroup = FindMatching(clips, c =>
                        !c.IsAdditive && c.Group.Equals(grp, IgnoreCase) &&
                        c.Name.Contains("runFWD", IgnoreCase) &&
                        !c.Name.Contains("turn", IgnoreCase) &&
                        !c.Name.Contains("ceiling", IgnoreCase) &&
                        !c.Name.Contains("burning", IgnoreCase) &&
                        !IsSingleFrameOrScripted(c));
                    if (byGroup is not null) return byGroup;
                }
                return FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("runFWD", IgnoreCase) && !c.Name.Contains("turn", IgnoreCase))
                    ?? ResolveSplicerClip(clips, EnemyAnimIntent.Walk, pawnClassName);

            case EnemyAnimIntent.Attack:
                foreach (string grp in groupOrder)
                {
                    var exact = grp switch
                    {
                        "Ceiling" => FindExact(clips, "CR_AttackMelee_A", "CR_AttackMelee_B"),
                        "Pistol" => FindExact(clips, "PI_AttackMelee_A", "PI_AttackMelee_B"),
                        "Melee" => FindExact(clips, "ME_attackMelee_A", "ME_attackMelee_B"),
                        _ => null
                    };
                    if (exact is not null) return exact;
                    var byGroup = FindMatching(clips, c =>
                        !c.IsAdditive && c.Group.Equals(grp, IgnoreCase) &&
                        c.Name.Contains("attack", IgnoreCase) &&
                        !c.Name.Contains("ceiling", IgnoreCase) &&
                        !c.Name.EndsWith("_start", IgnoreCase) &&
                        !c.Name.EndsWith("_miss", IgnoreCase) &&
                        !IsSingleFrameOrScripted(c));
                    if (byGroup is not null) return byGroup;
                }
                return FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("attack", IgnoreCase))
                    ?? ResolveSplicerClip(clips, EnemyAnimIntent.Idle, pawnClassName);

            case EnemyAnimIntent.Hit:
                foreach (string grp in groupOrder)
                {
                    var exact = grp switch
                    {
                        "Ceiling" => FindExact(clips, "CR_hitFWD_D", "CR_hitBWD_C"),
                        "Pistol" => FindExact(clips, "PI_hitFWD_C", "PI_hitBWD_D"),
                        "Melee" => FindExact(clips, "ME_hitFWD_A", "ME_hitBWD_A"),
                        _ => null
                    };
                    if (exact is not null) return exact;
                    var byGroup = FindMatching(clips, c =>
                        !c.IsAdditive && c.Group.Equals(grp, IgnoreCase) &&
                        (c.Name.Contains("hitFWD", IgnoreCase) || c.Name.Contains("hitBWD", IgnoreCase)) &&
                        !c.Name.Contains("ceiling", IgnoreCase) &&
                        !IsSingleFrameOrScripted(c));
                    if (byGroup is not null) return byGroup;
                }
                return FindMatching(clips, c => !c.IsAdditive && (c.Name.Contains("hitFWD", IgnoreCase) || c.Name.Contains("hitBWD", IgnoreCase)))
                    ?? ResolveSplicerClip(clips, EnemyAnimIntent.Idle, pawnClassName);

            default:
                return FirstNonAdditive(clips);
        }
    }

    private static string SelectSplicerGroup(string? pawnClassName)
    {
        if (string.IsNullOrWhiteSpace(pawnClassName)) return "Melee";
        if (pawnClassName.Contains("Crawler", IgnoreCase) || pawnClassName.Contains("Spider", IgnoreCase))
            return "Ceiling";
        if (pawnClassName.Contains("Pistol", IgnoreCase) || pawnClassName.Contains("Ranged", IgnoreCase) ||
            pawnClassName.Contains("Leadhead", IgnoreCase))
            return "Pistol";
        return "Melee";
    }

    private static HavokClipInfo? ResolveBigDaddyClip(IReadOnlyList<HavokClipInfo> clips, EnemyAnimIntent intent) => intent switch
    {
        EnemyAnimIntent.Idle => FindExact(clips, "BO_fidget_idle_A", "RO_fidget_idle_A")
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("fidget_idle", IgnoreCase) && !IsSingleFrameOrScripted(c))
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("fidget", IgnoreCase) && !IsSingleFrameOrScripted(c))
            ?? FirstNonAdditive(clips),

        EnemyAnimIntent.Walk => FindExact(clips, "BO_walkFWD_idle", "RO_walkFWD_idle")
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("walkFWD", IgnoreCase) && !c.Name.Contains("turn", IgnoreCase))
            ?? ResolveBigDaddyClip(clips, EnemyAnimIntent.Idle),

        EnemyAnimIntent.Chase => FindExact(clips, "BO_runFWD_agg", "RO_runFWD_agg")
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("runFWD", IgnoreCase) && !c.Name.Contains("turn", IgnoreCase))
            ?? ResolveBigDaddyClip(clips, EnemyAnimIntent.Walk),

        EnemyAnimIntent.Attack => FindExact(clips, "BO_AttackMelee_F", "BO_AttackMelee_H", "RO_AttackMelee_A")
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("AttackMelee", IgnoreCase))
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Attack", IgnoreCase))
            ?? ResolveBigDaddyClip(clips, EnemyAnimIntent.Idle),

        EnemyAnimIntent.Hit or EnemyAnimIntent.Shocked =>
            FindMatching(clips, c => !c.IsAdditive && (c.Name.Contains("Shocked", IgnoreCase) || c.Name.Contains("hit", IgnoreCase)))
            ?? FindExact(clips, "BO_fidget_agg_A")
            ?? ResolveBigDaddyClip(clips, EnemyAnimIntent.Idle),

        EnemyAnimIntent.Death =>
            FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Death", IgnoreCase))
            ?? ResolveBigDaddyClip(clips, EnemyAnimIntent.Idle),

        _ => FirstNonAdditive(clips)
    };

    private static HavokClipInfo? ResolveTurretClip(IReadOnlyList<HavokClipInfo> clips, EnemyAnimIntent intent) => intent switch
    {
        EnemyAnimIntent.Attack => FindExact(clips, "Fire") ?? FindExact(clips, "EngineOn") ?? FirstNonAdditive(clips),
        _ => FindExact(clips, "EngineOn") ?? FirstNonAdditive(clips)
    };

    private static HavokClipInfo? ResolveSecurityBotClip(IReadOnlyList<HavokClipInfo> clips, EnemyAnimIntent intent) =>
        FindExact(clips, "hover", "BladesTurning") ?? FirstNonAdditive(clips);

    public static HavokClipInfo? ResolveWeaponClip(
        IReadOnlyList<HavokClipInfo> clips,
        ActiveWeaponKind weapon,
        WeaponAnimIntent intent)
    {
        if (clips.Count == 0) return null;

        if (weapon == ActiveWeaponKind.Wrench)
        {
            return intent switch
            {
                WeaponAnimIntent.Idle => FindExact(clips, "FidgetWrench") ?? FindInGroup(clips, "Wrench", "Fidget"),
                WeaponAnimIntent.Draw => FindExact(clips, "EquipWrench") ?? FindInGroup(clips, "Wrench", "Equip"),
                WeaponAnimIntent.Holster => FindExact(clips, "UnEquipWrench", "UnequipWrench") ?? FindInGroup(clips, "Wrench", "UnEquip"),
                WeaponAnimIntent.Attack => FindExact(clips, "Swing_A_Wrench", "Swing_B_Wrench") ?? FindInGroup(clips, "Wrench", "Swing"),
                WeaponAnimIntent.Reload => FindExact(clips, "FidgetWrench"),
                _ => null
            };
        }

        if (weapon == ActiveWeaponKind.Pistol)
        {
            return intent switch
            {
                WeaponAnimIntent.Idle => FindExact(clips, "FidgetPistol") ?? FindInGroup(clips, "Pistol", "Fidget"),
                WeaponAnimIntent.Draw => FindExact(clips, "EquipPistol") ?? FindInGroup(clips, "Pistol", "Equip"),
                WeaponAnimIntent.Holster => FindExact(clips, "UnequipPistol", "UnEquipPistol") ?? FindInGroup(clips, "Pistol", "Unequip"),
                WeaponAnimIntent.Attack => FindExact(clips, "FireSinglePistol", "FireSingle") ?? FindInGroup(clips, "Pistol", "Fire"),
                WeaponAnimIntent.Reload => FindExact(clips, "FastReloadPistol", "FastReload") ?? FindInGroup(clips, "Pistol", "Reload"),
                _ => null
            };
        }

        return null;
    }

    public static HavokClipInfo? ResolvePlasmidClip(
        IReadOnlyList<HavokClipInfo> clips,
        string? plasmidName,
        PlasmidAnimIntent intent)
    {
        if (clips.Count == 0) return null;

        string prefix = ResolvePlasmidPrefix(plasmidName);
        return intent switch
        {
            PlasmidAnimIntent.Idle =>
                FindExact(clips, $"{prefix}_Fidget", "ElectrokineticBolt_Fidget", "Generic_Fidget")
                ?? FindMatching(clips, c => c.Name.StartsWith(prefix, IgnoreCase) && c.Name.Contains("Fidget", IgnoreCase)),
            PlasmidAnimIntent.Draw =>
                FindExact(clips, $"{prefix}_Equip", $"{prefix}_HandEquip", "ElectrokineticBolt_Equip", "Generic_Equip")
                ?? FindMatching(clips, c => c.Name.StartsWith(prefix, IgnoreCase) && c.Name.Contains("Equip", IgnoreCase) && !c.Name.Contains("UnEquip", IgnoreCase)),
            PlasmidAnimIntent.Holster =>
                FindExact(clips, $"{prefix}_UnEquip", "Generic_UnEquip", "Generic_HandUnEquip"),
            PlasmidAnimIntent.Cast =>
                FindExact(clips, $"{prefix}_Fire", "ElectrokineticBolt_Fire", "Generic_Fire")
                ?? FindMatching(clips, c => c.Name.StartsWith(prefix, IgnoreCase) && c.Name.Contains("Fire", IgnoreCase)),
            _ => null
        };
    }

    private static string ResolvePlasmidPrefix(string? plasmidName)
    {
        if (string.IsNullOrWhiteSpace(plasmidName)) return "ElectrokineticBolt";
        if (plasmidName.Contains("Electro", IgnoreCase) || plasmidName.Contains("Bolt", IgnoreCase)) return "ElectrokineticBolt";
        if (plasmidName.Contains("Incinerat", IgnoreCase) || plasmidName.Contains("Fire", IgnoreCase)) return "Incineration";
        if (plasmidName.Contains("Telekinesis", IgnoreCase) || plasmidName.Contains("TK", IgnoreCase)) return "TK";
        if (plasmidName.Contains("Winter", IgnoreCase) || plasmidName.Contains("Shard", IgnoreCase) || plasmidName.Contains("Ice", IgnoreCase)) return "Shards";
        if (plasmidName.Contains("Swarm", IgnoreCase) || plasmidName.Contains("Insect", IgnoreCase)) return "InsectSwarm";
        if (plasmidName.Contains("Cyclone", IgnoreCase) || plasmidName.Contains("Vortex", IgnoreCase)) return "Vortex";
        if (plasmidName.Contains("Enrage", IgnoreCase) || plasmidName.Contains("Irritant", IgnoreCase)) return "Irritant";
        return "Generic";
    }

    public static (HavokClipInfo? OpenClip, HavokClipInfo? CloseClip) ResolveDoorClips(
        IReadOnlyList<HavokClipInfo> clips,
        string? openHint,
        string? closeHint)
    {
        if (clips.Count == 0) return (null, null);

        HavokClipInfo? open = ResolveNamedClip(clips, openHint, allowPartial: false)
            ?? ResolveNamedClip(clips, openHint, allowPartial: true)
            ?? FindMatching(clips, c => c.Name.EndsWith("Open", IgnoreCase) && !c.Name.EndsWith("Opened", IgnoreCase))
            ?? FindMatching(clips, c => c.Name.Contains("Open", IgnoreCase) && !c.Name.Contains("Opened", IgnoreCase))
            ?? FirstNonAdditive(clips);

        HavokClipInfo? close = ResolveNamedClip(clips, closeHint, allowPartial: false)
            ?? ResolveNamedClip(clips, closeHint, allowPartial: true)
            ?? FindMatching(clips, c => c.Name.EndsWith("Close", IgnoreCase) && !c.Name.EndsWith("Closed", IgnoreCase))
            ?? FindMatching(clips, c => c.Name.Contains("Close", IgnoreCase) && !c.Name.Contains("Closed", IgnoreCase));

        return (open, close);
    }

    public static HavokClipInfo? ResolveInitialSetpieceClip(
        IReadOnlyList<HavokClipInfo> clips,
        string? startingPose,
        string? firstScriptedClip,
        bool isAmbient)
    {
        if (clips.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(startingPose) &&
            ResolveNamedClip(clips, startingPose, allowPartial: false) is { } exactStart)
            return exactStart;

        if (!string.IsNullOrWhiteSpace(firstScriptedClip) &&
            ResolveNamedClip(clips, firstScriptedClip, allowPartial: false) is { } exactStep)
            return exactStep;

        if (isAmbient)
        {
            return FindMatching(clips, c => !c.IsAdditive && (c.Name.Contains("Loop", IgnoreCase) || c.Name.Contains("Stat", IgnoreCase) || c.Name.Contains("Anim", IgnoreCase)) && c.DurationSeconds > 0.1f)
                ?? FirstNonAdditive(clips);
        }

        return FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("CLOSED", IgnoreCase))
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Norm", IgnoreCase))
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Fidget", IgnoreCase) && !IsSingleFrameOrScripted(c))
            ?? FindMatching(clips, c => !c.IsAdditive && c.Name.Contains("Idle", IgnoreCase) && !IsSingleFrameOrScripted(c))
            ?? FirstNonAdditive(clips);
    }

    private static HavokClipInfo? FindExact(IReadOnlyList<HavokClipInfo> clips, params string[] names)
    {
        foreach (string name in names)
            foreach (var clip in clips)
                if (clip.Name.Equals(name, IgnoreCase))
                    return clip;
        return null;
    }

    private static HavokClipInfo? FindInGroup(IReadOnlyList<HavokClipInfo> clips, string group, string substring)
    {
        foreach (var clip in clips)
            if (clip.Group.Equals(group, IgnoreCase) && clip.Name.Contains(substring, IgnoreCase))
                return clip;
        return null;
    }

    private static HavokClipInfo? FindMatching(IReadOnlyList<HavokClipInfo> clips, Func<HavokClipInfo, bool> predicate)
    {
        foreach (var clip in clips)
            if (predicate(clip))
                return clip;
        return null;
    }

    private static HavokClipInfo? FirstNonAdditive(IReadOnlyList<HavokClipInfo> clips)
    {
        foreach (var clip in clips)
            if (!clip.IsAdditive)
                return clip;
        return clips[0];
    }

    private static bool IsSingleFrameOrScripted(HavokClipInfo clip) =>
        clip.Name.Contains("SingleFrame", IgnoreCase) ||
        clip.Name.StartsWith("CS_", IgnoreCase) ||
        clip.Group.StartsWith("SCRIPTED_", IgnoreCase);
}
