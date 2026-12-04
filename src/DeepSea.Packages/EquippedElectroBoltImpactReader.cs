namespace DeepSea.Packages;

public sealed record ElectroBoltImpactLight(UnrealColor Color, float RadiusMeters, float Brightness, float LifetimeSeconds);

public sealed record ElectroBoltImpactBinding(ElectroBoltImpactLight? Light, IReadOnlyList<FirstPersonEmitter> FlashEmitters);

public static partial class EffectsCatalogReader
{
    internal static ElectroBoltImpactBinding? ReadElectroBoltSurfaceImpact(UnrealPackage package, ClassDefaultsReader defaults)
    {
        var responses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var export in package.Exports)
        {
            if (!package.GetClassName(export).Equals(VisualResponseClass, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var p = PropertyReader.ReadObjectProperties(package, export, out _);
                if (string.Equals(p.GetString("Event"), "WeaponImpacted", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.GetString("Tag"), "ElectricBoltAbility", StringComparison.OrdinalIgnoreCase))
                    responses.UnionWith(ReadSpecificationNames(package, p, VisualSpecClass));
            }
            catch (Exception ex) when (IsMalformedPayload(ex)) { continue; }
        }

        ElectroBoltImpactLight? light = null;
        IReadOnlyList<FirstPersonEmitter> flash = [];
        foreach (var export in package.Exports)
        {
            if (!responses.Contains(export.Name) ||
                !package.GetClassName(export).Equals(VisualSpecClass, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var specification = ReadVisualSpecification(package, export);
                foreach (var effect in specification.EffectClasses)
                {
                    if (specification.Name.Equals("ElectricBoltLightHit", StringComparison.OrdinalIgnoreCase) &&
                        defaults.IsDerivedFrom(package, effect.Reference, "DynamicLightEffect"))
                        light = ReadImpactLight(defaults.ResolveClass(package, effect.Reference).Properties);
                    if (specification.Name.Equals("ElectricBoltHit", StringComparison.OrdinalIgnoreCase) &&
                        effect.Name.Equals("HitSpang_ElectroBolt", StringComparison.OrdinalIgnoreCase) &&
                        ReadFirstPersonEffectClass(package, defaults, effect.Reference) is { } hit)
                        flash = Array.AsReadOnly(hit.Emitters.Where(IsSurfaceFlashEmitter).ToArray());
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex)) { continue; }
        }
        return light is not null || flash.Count > 0 ? new(light, flash) : null;
    }

    private static bool IsSurfaceFlashEmitter(FirstPersonEmitter emitter) => emitter.Kind == FirstPersonEmitterKind.Sprite &&
        emitter.Material.Package.GetObjectName(emitter.Material.Index).Equals("WeldFlare_Shader", StringComparison.OrdinalIgnoreCase);

    private static ElectroBoltImpactLight? ReadImpactLight(PropertyBag p)
    {
        float radius = Number(p, "LightRadius", p.GetInt("LightRadius")) * UnrealCoords.UnitToMeters;
        float brightness = Number(p, "LightBrightness", p.GetInt("LightBrightness"));
        float lifetime = Number(p, "LifeSpan");
        return p.GetColor("LightColor") is { } color && float.IsFinite(radius) && float.IsFinite(brightness) &&
               float.IsFinite(lifetime) && radius > 0f && brightness > 0f && lifetime > 0f
            ? new(color, radius, brightness, lifetime) : null;
    }
}
