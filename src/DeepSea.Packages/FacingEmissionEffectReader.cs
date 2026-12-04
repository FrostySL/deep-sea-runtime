namespace DeepSea.Packages;

public sealed record FacingEmissionEffectBinding(
    UnrealColor? StartColor, UnrealColor ActiveColor, UnrealColor? EndColor,
    float IntroSeconds, float OutroSeconds, FacingEmissionLightBinding? Light);

public sealed record FacingEmissionLightBinding(UnrealColor Color, float Brightness, float RadiusMeters);

public static partial class EffectsCatalogReader
{
    private static FacingEmissionEffectBinding? ReadFacingEmission(UnrealPackage package,
        ClassDefaultsReader defaults, VisualSpecification specification, int reference)
    {
        if (!specification.AttachToSource || !defaults.IsDerivedFrom(package, reference, "MaterialAnimatedColor"))
            return null;

        var properties = defaults.ResolveClass(package, reference).Properties;
        if (!string.Equals(properties.GetString("ParameterName"), "FacingEmissiveColor",
                StringComparison.OrdinalIgnoreCase) || properties.GetColor("DurationValue") is not { } activeColor)
            return null;

        FacingEmissionLightBinding? light = null;
        var lightClasses = specification.EffectClasses.Where(effect =>
            defaults.IsDerivedFrom(package, effect.Reference, "DynamicLightEffect")).Take(2).ToArray();
        if (lightClasses.Length == 1)
        {
            var lightProperties = defaults.ResolveClass(package, lightClasses[0].Reference).Properties;
            float radius = lightProperties.GetFloat("LightRadius");
            float brightness = lightProperties.GetFloat("LightBrightness");
            if (float.IsFinite(radius) && radius > 0 && float.IsFinite(brightness) && brightness > 0 &&
                lightProperties.GetColor("LightColor") is { } color)
                light = new(color, brightness, radius * 0.01f);
        }

        return new(properties.GetColor("StartValue"), activeColor, properties.GetColor("EndValue"),
            ReadSeconds("IntroDuration"), ReadSeconds("OutroDuration"), light);

        float ReadSeconds(string field)
        {
            float seconds = properties.GetFloat(field);
            return float.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
        }
    }
}
