namespace DeepSea.Packages;

public sealed record DepthOfFieldEffectBinding(float NearDepthMeters, float FocusDepthMeters, float FarDepthMeters,
    float Radius, float? DurationSeconds, float FadeInSeconds, float FadeOutSeconds);

public static partial class EffectsCatalogReader
{
    private static DepthOfFieldEffectBinding? ReadDepthOfField(UnrealPackage package, ClassDefaultsReader defaults, int reference)
    {
        if (!defaults.IsDerivedFrom(package, reference, "TemporaryScreenEffect")) return null;

        var effect = defaults.ResolveClass(package, reference);
        int settings = effect.Properties.GetObjectRef("Settings");
        if (effect.GetPropertyOwner("Settings") is not { } owner ||
            !defaults.IsDerivedFrom(owner, settings, "DepthOfFieldEffect")) return null;

        var fields = defaults.ResolveClass(owner, settings).Properties;
        float near = fields.GetFloat("MaxBlurNearDepth");
        float focus = fields.GetFloat("FocalDepth");
        float far = fields.GetFloat("MaxBlurFarDepth");
        float radius = fields.GetFloat("BlurMultiplier");
        if (!(near >= 0f && near < focus && focus < far && float.IsFinite(far)) ||
            !(radius > 0f && float.IsFinite(radius))) return null;

        float duration = effect.Properties.GetFloat("Duration");
        return new(near * 0.01f, focus * 0.01f, far * 0.01f, radius,
            duration > 0f && float.IsFinite(duration) ? duration : null,
            ReadFadeTime("FadeInTime"), ReadFadeTime("FadeOutTime"));

        float ReadFadeTime(string name)
        {
            float seconds = effect.Properties.GetFloat(name);
            return seconds > 0f && float.IsFinite(seconds) ? seconds : 0f;
        }
    }
}
