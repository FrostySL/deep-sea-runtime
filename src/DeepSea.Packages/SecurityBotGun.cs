namespace DeepSea.Packages;

public sealed record SecurityBotGunSound(SoundEffectBinding Binding, float LoopStartSeconds, float LoopEndSeconds)
{
    public bool HasRelease => LoopEndSeconds > LoopStartSeconds;
}

public sealed record SecurityBotGun(float MinimumBurstInterval, float MaximumBurstInterval, float FireRate, int BurstShots,
    float MaximumRangeMeters, float TraceDistanceMeters, float MinimumPitchDegrees, float MaximumPitchDegrees, float MaximumYawDegrees,
    IReadOnlyList<SecurityBotGunSound> Sounds);

public static partial class EffectsCatalogReader
{
    internal static SecurityBotGun? ReadSecurityBotGun(UnrealPackage map, ClassDefaultsReader defaults,
        ActorPropertyMetadata pawn)
    {
        if (pawn.GetPropertyOwner("WeaponClass") is not { } weaponOwner ||
            defaults.ResolveExport(new(weaponOwner, pawn.Properties.GetObjectRef("WeaponClass")), map) is not { } weapon)
            return null;

        var weaponMetadata = defaults.ResolveClass(weapon.Package, weapon.Index);
        var weaponDefaults = weaponMetadata.Properties;
        var ammo = weaponMetadata.GetPropertyOwner("DefaultAmmoSelection") is { } ammoOwner
            ? defaults.ResolveExport(new(ammoOwner, weaponDefaults.GetObjectRef("DefaultAmmoSelection")), map) : null;
        var ammunition = ammo is { } selected ? defaults.ResolveClass(selected.Package, selected.Index).Properties : null;
        int shots = ammunition?.GetInt("NumBurstShots", 1) ?? 1;
        float trace = ammunition is null ? 0f : Number(ammunition, "TraceDistance") * UnrealCoords.UnitToMeters;
        var intervals = pawn.GetPropertyOwner("BurstIntervalRange") is { } intervalOwner
            ? ReadStruct(intervalOwner, pawn.Properties, "BurstIntervalRange") : null;
        float range = Number(pawn.Properties, "MaximumAttackRange") * UnrealCoords.UnitToMeters;
        float rate = Number(weaponDefaults, "BaseFireRate");
        float minimumInterval = intervals is null ? 0f : Number(intervals, "Min");
        float maximumInterval = intervals is null ? 0f : Number(intervals, "Max");
        if (range <= 0f || rate <= 0f || minimumInterval <= 0f || maximumInterval < minimumInterval) return null;

        return new(minimumInterval, maximumInterval, rate, Math.Max(1, shots), range, trace,
            Number(pawn.Properties, "WeaponLowerPitchLimit"), Number(pawn.Properties, "WeaponUpperPitchLimit"),
            Number(pawn.Properties, "WeaponYawLimit"), ReadBotFiringSounds(map, defaults, weapon));
    }

    private static IReadOnlyList<SecurityBotGunSound> ReadBotFiringSounds(UnrealPackage map,
        ClassDefaultsReader defaults, PackageObjectReference weapon)
    {
        const string fireEvent = "BotFiring";
        var specs = map.Exports.Where(e => map.GetClassName(e).Equals(SoundSpecClass, StringComparison.OrdinalIgnoreCase))
            .ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var sounds = new List<SecurityBotGunSound>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var response in map.Exports.Where(e =>
                     map.GetClassName(e).Equals("EventResponse_SoundEffectsSubsystem", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var properties = PropertyReader.ReadObjectProperties(map, response, out _);
                if (!fireEvent.Equals(properties.GetString("Event"), StringComparison.OrdinalIgnoreCase)) continue;
                string? source = CleanName(properties.GetString("SourceClassName")) ??
                    GetObjectName(map, properties.GetObjectRef("SourceClass"));
                if (source is null || !defaults.IsDerivedFrom(weapon.Package, weapon.Index, source)) continue;

                foreach (string name in ReadSpecificationNames(map, properties, SoundSpecClass))
                {
                    if (!seen.Add(name) || specs[name].FirstOrDefault() is not { } spec ||
                        ReadSound(map, spec, defaults.ResolveClass(map, spec.ClassIndex).Properties) is not { } binding)
                        continue;
                    var data = PropertyReader.ReadObjectProperties(map, spec, out _);
                    var loop = data.GetBool("IsThreePartSound") ? ReadStruct(map, data, "ThreePartLoopPoints") : null;
                    float start = loop is null ? 0f : Number(loop, "Min") / 1000f;
                    float end = loop is null ? 0f : Number(loop, "Max") / 1000f;
                    var volume = ReadStruct(map, data, "VolumeRange");
                    float minimum = volume is null ? -1f : Number(volume, "Min", -1f);
                    if (volume is not null && minimum >= 0f &&
                        minimum == Number(volume, "Max", -1f))
                        binding = binding with { Volume = Math.Clamp(minimum / 100f, 0f, 1f) };
                    sounds.Add(new(binding with { Tag = fireEvent }, start, end));
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // A missing sound response cannot keep the bot or the level from loading.
            }
        }
        return sounds.AsReadOnly();
    }
}
