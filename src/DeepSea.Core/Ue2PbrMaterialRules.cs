using DeepSea.Packages;

namespace DeepSea.Core;

public readonly record struct EmissiveMaterialParameters(
    float ColorR,
    float ColorG,
    float ColorB,
    float Energy);

public readonly record struct SpawnedLightScaling(
    float RangeMeters,
    float EnergyScale,
    float? AttenuationOverride,
    float? SpotAngleAttenuationOverride,
    bool EnableShadows);

/// <summary>
/// Pure UE2-to-PBR material and dynamic light conversion rules shared by the Godot adapter
/// and pure .NET unit tests (zero Godot dependencies).
/// </summary>
public static class Ue2PbrMaterialRules
{
    /// <summary>
    /// Resolves the shader mask channel for UE2 MaskMaterialValue entries.
    /// Opaque DXT1 / L8 textures carry no independent alpha channel (GPU samples c.a == 1.0),
    /// so when Channel == 0 targets a non-normal DXT1/L8 specular or gloss mask, sample RGB luminance (-1).
    /// </summary>
    public static int ResolveOpaqueMaskChannel(
        int textureRef,
        int rawChannel,
        int normalTextureRef,
        PackagePixelFormat? format)
    {
        if (rawChannel == 0 &&
            textureRef > 0 &&
            textureRef != normalTextureRef &&
            format is PackagePixelFormat.Dxt1 or PackagePixelFormat.L8)
        {
            return -1;
        }

        return rawChannel;
    }

    /// <summary>
    /// Computes the specular mask multiplier for UE2 materials that pair low-value grayscale
    /// specular maps with high SpecularBrightness (&gt; 1.0) so weathered brass/bronze retains
    /// specular response while zero-mask rust and matte areas remain completely matte.
    /// </summary>
    public static float ComputeSpecularMaskGain(float specularBrightness)
    {
        if (!float.IsFinite(specularBrightness) || specularBrightness <= 1.0f)
            return 1.0f;

        return Math.Clamp(MathF.Pow(specularBrightness, 0.42f), 1.0f, 2.25f);
    }

    /// <summary>
    /// Converts UE2 gamma-space EmissiveColor * EmissiveBrightness into continuous linear-space
    /// sRGB color + energy parameters without clipping or discontinuities across EmissiveColor peak values.
    /// </summary>
    public static EmissiveMaterialParameters ComputeEmissiveParameters(
        UnrealColor emissiveColor,
        float emissiveBrightness,
        bool hasEmissiveMask,
        bool isMaskedColorEmission)
    {
        float r = Math.Clamp(emissiveColor.Rf, 0f, 1f);
        float g = Math.Clamp(emissiveColor.Gf, 0f, 1f);
        float b = Math.Clamp(emissiveColor.Bf, 0f, 1f);
        float br = float.IsFinite(emissiveBrightness) ? Math.Max(0f, emissiveBrightness) : 0f;

        if (isMaskedColorEmission)
            return new EmissiveMaterialParameters(r, g, b, br);

        float rawBaseEnergy = hasEmissiveMask ? br * 0.95f : br * 0.45f;
        float baseEnergy = hasEmissiveMask
            ? Math.Clamp(rawBaseEnergy, 0.35f, 4.0f)
            : Math.Clamp(rawBaseEnergy, 0.22f, 3.0f);

        float emPeak = MathF.Max(r, MathF.Max(g, b));
        if (br > 1.0f && emPeak > 0.01f && emPeak < 1.0f)
        {
            // In UE2 gamma space, (emPeak * br)^2.2 exceeds Godot's linear (emPeak^2.2 * br)
            // by br^1.2 while emPeak * br <= 1.0. Compensate smoothly up to sRGB peak = 1.0
            // so dark-tinted high-brightness emissives (e.g. backlit skylights) match UE2 brightness
            // with C0 continuity at emPeak == 1.0 and br == 1.0.
            float liftBr = MathF.Min(br, 1.0f / MathF.Max(emPeak, 0.05f));
            float gammaLift = liftBr > 1.0f ? MathF.Pow(liftBr, 1.2f) : 1.0f;
            float linearPeak = MathF.Pow(emPeak, 2.2f) * baseEnergy * gammaLift;
            float clampedEnergy = hasEmissiveMask
                ? Math.Clamp(linearPeak, 0.22f, 4.0f)
                : Math.Clamp(linearPeak, 0.22f, 3.0f);
            return new EmissiveMaterialParameters(r / emPeak, g / emPeak, b / emPeak, clampedEnergy);
        }

        return new EmissiveMaterialParameters(r, g, b, baseEnergy);
    }

    /// <summary>
    /// Computes range, energy scale, attenuation, and shadow rules for skeletal-bone-attached
    /// lights spawned via Alive/Spawned visual bindings (e.g. moving vehicle cabin lights).
    /// </summary>
    public static SpawnedLightScaling ComputeAttachedSpawnedLightScaling(
        bool isSpot,
        bool enabled,
        string? attachmentBone,
        byte lightType,
        float radiusMeters,
        float brightness)
    {
        bool steadyBoneOmni = !isSpot && enabled && !string.IsNullOrWhiteSpace(attachmentBone) &&
                              lightType == 1 && radiusMeters >= 2.5f;
        bool lowBrightnessCabinOmni = steadyBoneOmni && brightness <= 0.45f;
        float range = Math.Clamp(
            radiusMeters > 0.1f
                ? radiusMeters * (steadyBoneOmni ? 1.0f : 1.25f)
                : 5.12f,
            0.5f, 45f);

        return new SpawnedLightScaling(
            RangeMeters: range,
            EnergyScale: lowBrightnessCabinOmni ? 2.45f : 1.0f,
            AttenuationOverride: lowBrightnessCabinOmni ? 0.92f : null,
            SpotAngleAttenuationOverride: null,
            EnableShadows: steadyBoneOmni);
    }

    /// <summary>
    /// Computes range, energy scale, and cone falloff for runtime visual effect lights
    /// (e.g. long-range vehicle headlights illuminating distant walls without blowing out near signs).
    /// </summary>
    public static SpawnedLightScaling ComputeEffectLightScaling(
        bool isSpot,
        float radiusMeters)
    {
        bool longRangeSpot = isSpot && radiusMeters >= 20f;
        float range = Math.Clamp(
            radiusMeters > 0.1f
                ? radiusMeters * (longRangeSpot ? 1.65f : 1.25f)
                : 6.4f,
            0.5f, 52f);

        float? spotAngleAtten = isSpot
            ? (longRangeSpot ? 0.56f : (radiusMeters >= 15f ? 0.72f : 1.0f))
            : null;

        return new SpawnedLightScaling(
            RangeMeters: range,
            EnergyScale: longRangeSpot ? 1.15f : 1.0f,
            AttenuationOverride: longRangeSpot ? 0.26f : null,
            SpotAngleAttenuationOverride: spotAngleAtten,
            EnableShadows: false);
    }
}
