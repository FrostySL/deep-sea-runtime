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
    bool EnableShadows)
{
    public float VolumetricFogEnergy { get; init; } = 1.0f;
}

public readonly record struct LitParticleSurfaceParams(
    float Roughness,
    float Specular,
    float NormalDepth,
    float SoftDepthMeters);

public readonly record struct SubsurfaceMaterialParameters(
    bool Enabled,
    float ColorR,
    float ColorG,
    float ColorB,
    float Strength);

public readonly record struct WetFaunaSurfaceParameters(
    float Roughness,
    float Specular);

public readonly record struct ColorCyclePair(
    UnrealColor ColorA,
    UnrealColor ColorB);

public readonly record struct GlassSurfaceParameters(
    float Roughness,
    float Metallic,
    float Specular,
    float OpacityScale,
    float Fresnel,
    float GrimePower,
    float Backlight,
    float TintR,
    float TintG,
    float TintB);

/// <summary>
/// Pure UE2-to-PBR material and dynamic light conversion rules shared by the Godot adapter
/// and pure .NET unit tests (zero Godot dependencies).
/// </summary>
public static class Ue2PbrMaterialRules
{
    public const float DormantLightBrightnessThreshold = 0.01f;

    /// <summary>
    /// Converts UE2 LightBrightness to Godot OmniLight3D energy using a linear response so
    /// dim accent lights stay moody while bright fixtures retain dynamic range.
    /// </summary>
    public static float ComputeOmniEnergy(float brightness) =>
        !float.IsFinite(brightness) || brightness <= DormantLightBrightnessThreshold
            ? 0f
            : Math.Clamp(brightness * 1.35f, 0f, 5.2f);

    /// <summary>
    /// Converts UE2 LightBrightness to Godot SpotLight3D energy.
    /// </summary>
    public static float ComputeSpotEnergy(float brightness) =>
        !float.IsFinite(brightness) || brightness <= DormantLightBrightnessThreshold
            ? 0f
            : Math.Clamp(brightness * 1.40f, 0f, 6.2f) * 1.25f;

    /// <summary>
    /// Converts UE2 LE_Sunlight LightBrightness to Godot DirectionalLight3D energy.
    /// </summary>
    public static float ComputeDirectionalEnergy(float brightness) =>
        !float.IsFinite(brightness) || brightness <= DormantLightBrightnessThreshold
            ? 0f
            : Math.Clamp(brightness * 1.45f, 0f, 2.8f);

    /// <summary>
    /// Computes Godot OmniAttenuation from UE2 LightRadius. Short-range room lights use steep
    /// falloff (1.65) to preserve chiaroscuro and avoid washing out dense interiors, while
    /// large architectural and beacon lights soften gradually so they reach across tall spaces.
    /// </summary>
    public static float ComputeOmniAttenuation(float rangeMeters, bool isHeroBeacon = false)
    {
        if (isHeroBeacon && rangeMeters >= 40f) return 0.95f;
        if (rangeMeters >= 18f) return 1.15f;
        if (rangeMeters >= 9f) return 1.35f;
        return 1.65f;
    }

    /// <summary>
    /// Computes Godot SpotAttenuation from UE2 LightRadius. Compact room spots preserve steep
    /// falloff (1.50) while tall architectural ceiling spots (&gt;= 18m) carry across shafts and domes.
    /// </summary>
    public static float ComputeSpotAttenuation(float rangeMeters, bool isHeroBeacon = false, bool hasProjector = false)
    {
        if (isHeroBeacon && rangeMeters >= 40f) return 0.85f;
        if (rangeMeters >= 18f) return 0.75f;
        if (rangeMeters >= 12f || hasProjector) return 1.10f;
        return 1.50f;
    }

    /// <summary>
    /// Selects a representative two-color pulse pair from a multi-stop UE2 ColorCycle table.
    /// Always preserves the brightest authored peak stop; for additive FX materials, normalizes
    /// peak intensity so multiplying onto an already-tinted diffuse color never crushes electric glow.
    /// </summary>
    public static ColorCyclePair ComputeColorCyclePair(IReadOnlyList<UnrealColor> colors, bool isAdditive)
    {
        if (colors is null || colors.Count == 0)
            return new(new UnrealColor(255, 255, 255, 255), new UnrealColor(255, 255, 255, 255));
        if (colors.Count == 1)
            return new(colors[0], colors[0]);

        static float Lum(UnrealColor c) => 0.299f * c.Rf + 0.587f * c.Gf + 0.114f * c.Bf;

        UnrealColor brightest = colors[0];
        UnrealColor darkest = colors[0];
        float maxLum = Lum(brightest);
        float minLum = maxLum;
        for (int i = 1; i < colors.Count; i++)
        {
            float lum = Lum(colors[i]);
            if (lum > maxLum) { maxLum = lum; brightest = colors[i]; }
            if (lum < minLum) { minLum = lum; darkest = colors[i]; }
        }

        if (!isAdditive)
            return new(darkest, brightest);

        float peakCh = MathF.Max(0.001f, MathF.Max(brightest.Rf, MathF.Max(brightest.Gf, brightest.Bf)));
        byte ScaleByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        var normBright = new UnrealColor(
            ScaleByte(brightest.Rf / peakCh),
            ScaleByte(brightest.Gf / peakCh),
            ScaleByte(brightest.Bf / peakCh),
            255);

        // Keep additive FX pulsing crisply between full bright peak and a lively lower stop
        // (>= 55% of peak) so hand lightning and plasma effects never dip into muddy dark tints.
        float lowFactor = maxLum > 0.001f ? Math.Clamp(minLum / maxLum, 0.55f, 1.0f) : 0.75f;
        var normLow = new UnrealColor(
            ScaleByte(normBright.Rf * lowFactor),
            ScaleByte(normBright.Gf * lowFactor),
            ScaleByte(normBright.Bf * lowFactor),
            255);
        return new(normLow, normBright);
    }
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
    /// Resolves EmissiveMaskChannel strictly for dedicated foreign DXT1/L8 masks (distinct from
    /// both EmissionTextureRef and AlbedoTextureRef, e.g. GateLight_EMI) so self-referencing DXT1
    /// emissive textures keep channel 0 (1.0) without squaring dark window luminance.
    /// </summary>
    public static int ResolveEmissiveMaskChannel(
        int emissiveMaskRef,
        int rawChannel,
        int emissionTextureRef,
        int albedoTextureRef,
        int normalTextureRef,
        PackagePixelFormat? format)
    {
        if (emissiveMaskRef <= 0 ||
            emissiveMaskRef == emissionTextureRef ||
            emissiveMaskRef == albedoTextureRef)
        {
            return rawChannel;
        }
        return ResolveOpaqueMaskChannel(emissiveMaskRef, rawChannel, normalTextureRef, format);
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
        float maxMaskedEnergy = br > 5.0f
            ? Math.Clamp(4.0f + (br - 5.0f) * 0.38f, 4.0f, 9.5f)
            : 4.0f;
        float maxNonMaskedEnergy = br > 6.66f ? 5.2f : 3.0f;
        float baseEnergy = hasEmissiveMask
            ? Math.Clamp(rawBaseEnergy, 0.35f, maxMaskedEnergy)
            : Math.Clamp(rawBaseEnergy, 0.22f, maxNonMaskedEnergy);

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
                ? Math.Clamp(linearPeak, 0.22f, maxMaskedEnergy)
                : Math.Clamp(linearPeak, 0.22f, maxNonMaskedEnergy);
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
            ? (longRangeSpot ? 0.62f : (radiusMeters >= 15f ? 0.72f : 1.0f))
            : null;

        return new SpawnedLightScaling(
            RangeMeters: range,
            EnergyScale: longRangeSpot ? 1.08f : 1.0f,
            AttenuationOverride: longRangeSpot ? 0.95f : null,
            SpotAngleAttenuationOverride: spotAngleAtten,
            EnableShadows: longRangeSpot)
        {
            VolumetricFogEnergy = longRangeSpot ? 2.4f : 1.0f
        };
    }

    /// <summary>
    /// Classifies transparent glass materials purely from package properties into:
    /// (1) high-distortion architectural underwater glass (e.g. frosted skybridge tunnels that
    /// forward-scatter interior lights),
    /// (2) self-channel DXT1 grime-masked cabin windows (clear center from inside, crisp grazing
    /// reflection from outside), and
    /// (3) standard clear/condensation cabin glass (zero backlit haze flood even when double-paned).
    /// </summary>
    public static GlassSurfaceParameters ComputeGlassParameters(
        float distortionStrength,
        bool selfChannelGlassMask)
    {
        if (float.IsFinite(distortionStrength) && distortionStrength >= 50f)
        {
            return new GlassSurfaceParameters(
                Roughness: 0.22f,
                Metallic: 0.04f,
                Specular: 0.52f,
                OpacityScale: 0.52f,
                Fresnel: 0.42f,
                GrimePower: 1.0f,
                Backlight: 0.95f,
                TintR: 0.58f,
                TintG: 0.88f,
                TintB: 0.80f);
        }

        if (selfChannelGlassMask)
        {
            return new GlassSurfaceParameters(
                Roughness: 0.16f,
                Metallic: 0.04f,
                Specular: 0.58f,
                OpacityScale: 0.22f,
                Fresnel: 0.46f,
                GrimePower: 2.55f,
                Backlight: 0.0f,
                TintR: 0.74f,
                TintG: 0.88f,
                TintB: 0.86f);
        }

        return new GlassSurfaceParameters(
            Roughness: 0.14f,
            Metallic: 0.02f,
            Specular: 0.28f,
            OpacityScale: 0.10f,
            Fresnel: 0.16f,
            GrimePower: 2.0f,
            Backlight: 0.0f,
            TintR: 0.72f,
            TintG: 0.82f,
            TintB: 0.84f);
    }

    /// <summary>
    /// Converts authored UE2 EmissiveBrightness on additive particle shaders (e.g. bright fire
    /// sparks/embers with EmissiveBrightness ~ 15) into an HDR luminance gain for Forward+ bloom.
    /// </summary>
    public static float ComputeParticleEmissiveGain(float emissiveBrightness) =>
        ComputeParticleEmissiveGain(emissiveBrightness, isLargeTexturedSprite: false);

    /// <summary>
    /// Overload that moderates HDR gain on large overlapping textured fire sprites (e.g. 0.5m+
    /// fire-core clouds) so dense flame banks stay rich orange-gold instead of clipping flat white,
    /// while compact sparks and embers retain full HDR bloom gain.
    /// </summary>
    public static float ComputeParticleEmissiveGain(float emissiveBrightness, bool isLargeTexturedSprite)
    {
        if (!float.IsFinite(emissiveBrightness) || emissiveBrightness <= 1.2f)
            return 1.0f;
        float fullGain = Math.Clamp(1.0f + MathF.Log2(emissiveBrightness) * 0.55f, 1.0f, 3.2f);
        return isLargeTexturedSprite
            ? Math.Clamp(1.0f + (fullGain - 1.0f) * 0.22f, 1.0f, 1.45f)
            : fullGain;
    }

    /// <summary>
    /// Computes range, restrained diffuse energy, natural wall falloff, elevated specular reach,
    /// and restrained volumetric fog scattering for compact outdoor night-ocean fixtures (e.g.
    /// exterior stair lanterns) so they illuminate steps and cast warm grazing ocean reflections
    /// far across dark waves without flooding distant masonry or washing out shoreline mist.
    /// </summary>
    public static (float RangeMeters, float EnergyMultiplier, float Attenuation, float SpecularScale, float VolumetricFogEnergy) ComputeNightOceanCompactFixtureLight(
        float rawRangeMeters,
        float brightness)
    {
        float safeRange = float.IsFinite(rawRangeMeters) && rawRangeMeters > 0.1f ? rawRangeMeters : 2.5f;
        float range = Math.Clamp(MathF.Max(safeRange * 8.5f, 44.0f), 40.0f, 52.0f);
        float energyMult = brightness <= 0.60f ? 1.20f : 0.98f;
        return (range, energyMult, 1.85f, 2.20f, 0.45f);
    }

    /// <summary>
    /// Maps UE2 SpecialLitChannel (1..15) to Godot 20-layer VisualInstance3D render layers.
    /// Channel 0 actors sit on layer 1 (1u); special-lit actors add bit (1u &lt;&lt; ch) so they
    /// receive both regular world lights and channel-matched special lights.
    /// </summary>
    public static uint ComputeSpecialLitActorLayers(int specialLitChannel) =>
        specialLitChannel is >= 1 and <= 15 ? 1u | (1u << specialLitChannel) : 1u;

    /// <summary>
    /// Maps UE2 SpecialLitChannel (1..15) to Godot Light3D LightCullMask.
    /// Regular lights (channel 0) illuminate all layers; special-lit lights isolate exclusively
    /// to bit (1u &lt;&lt; ch) so creature, fire, and bubble accent lights never bleed onto world geometry.
    /// </summary>
    public static uint ComputeSpecialLitLightCullMask(int specialLitChannel) =>
        specialLitChannel is >= 1 and <= 15 ? (1u << specialLitChannel) : uint.MaxValue;

    /// <summary>
    /// Computes Godot attenuation, radius-tiered energy, range scaling, and volumetric fog energy
    /// for lights placed inside outdoor long-vista zones (FogEnd &gt;= 200m, no interior reverb)
    /// so distant 3D signs and underwater skybridge interiors illuminate cleanly while compact
    /// near-field lights (&lt;= 12m, e.g. docking and portal fixtures) avoid overexposure.
    /// </summary>
    public static float ComputeLongVistaOmniAttenuation(float rangeMeters) =>
        rangeMeters >= 24f ? 0.45f : (rangeMeters >= 15f ? 0.55f : (rangeMeters >= 8f ? 0.88f : (rangeMeters >= 5.5f ? 1.25f : 1.75f)));

    public static float ComputeLongVistaSpotAttenuation(float rangeMeters, bool hasProjector = false) =>
        hasProjector ? 0.62f : (rangeMeters >= 24f ? 0.45f : 0.52f);

    public static float ComputeLongVistaEnergyMultiplier(bool isSpot) =>
        isSpot ? 1.65f : 2.05f;

    public static float ComputeLongVistaEnergyMultiplier(bool isSpot, float rangeMeters)
    {
        if (!float.IsFinite(rangeMeters) || rangeMeters >= 24f)
            return ComputeLongVistaEnergyMultiplier(isSpot);
        if (rangeMeters >= 14f)
            return isSpot ? 1.45f : 1.65f;
        if (rangeMeters > 9.5f)
            return isSpot ? 1.25f : 1.30f;
        if (rangeMeters > 5.5f)
            return isSpot ? 1.10f : 1.05f;
        return isSpot ? 1.0f : 0.90f;
    }

    public static float ComputeLongVistaRangeScale(float rangeMeters)
    {
        if (!float.IsFinite(rangeMeters) || rangeMeters > 12.5f)
            return 1.45f;
        if (rangeMeters > 5.5f)
            return 1.20f;
        return 1.12f;
    }

    /// <summary>
    /// Restrains volumetric fog scattering on deep-sea vista lights so special-lit lights and
    /// unshadowed near-field fixtures never haze out cabins or docking interiors while distant
    /// canyon spotlights cast subtle atmospheric volume.
    /// </summary>
    public static float ComputeDeepSeaVistaVolumetricFogEnergy(
        bool isSpot,
        bool enableShadow,
        float rangeMeters,
        int specialLitChannel)
    {
        if (specialLitChannel != 0)
            return 0f;
        if (!enableShadow && (!float.IsFinite(rangeMeters) || rangeMeters <= 12.5f))
            return 0f;
        if (enableShadow)
            return isSpot ? 0.65f : 0.40f;
        return isSpot ? 0.24f : 0.10f;
    }

    /// <summary>
    /// Compensates deep-sea vista horizon and depth-fog energy for Forward+ volumetric fog
    /// extinction (exp(-density * length)) so 100% depth-fogged backdrop enclosures and
    /// VolumetricFogSkyAffect=1 background ocean converge to the exact authored horizon luminance
    /// with zero cutout seam.
    /// </summary>
    public static float ComputeDeepSeaVistaHorizonEnergy(
        float targetHorizonEnergy,
        float volumetricFogDensity,
        float volumetricFogLengthMeters)
    {
        float baseEnergy = float.IsFinite(targetHorizonEnergy) && targetHorizonEnergy > 0f ? targetHorizonEnergy : 0.88f;
        if (!float.IsFinite(volumetricFogDensity) || volumetricFogDensity <= 0f ||
            !float.IsFinite(volumetricFogLengthMeters) || volumetricFogLengthMeters <= 0f)
        {
            return baseEnergy;
        }
        float transmittance = MathF.Exp(-volumetricFogDensity * volumetricFogLengthMeters);
        return Math.Clamp(baseEnergy / MathF.Max(0.20f, transmittance), baseEnergy, baseEnergy * 3.0f);
    }

    /// <summary>
    /// Computes Godot CpuParticles3D Explosiveness for one-shot UE2 emitters.
    /// Finite emitters with sustained fill duration (MaxParticles / ParticlesPerSecond &gt;= 0.4s,
    /// e.g. multi-second plunge splash wakes) stream continuously (0.0) instead of dumping
    /// their entire particle budget on frame zero.
    /// </summary>
    public static float ComputeParticleExplosiveness(
        bool isOneShot,
        bool isFastBurst,
        int maxParticles,
        float particlesPerSecond)
    {
        if (!isOneShot)
            return 0f;
        if (isFastBurst)
            return 1.0f;
        if (float.IsFinite(particlesPerSecond) && particlesPerSecond > 0.01f && maxParticles > 1)
        {
            float fillSeconds = maxParticles / particlesPerSecond;
            if (fillSeconds >= 0.40f)
                return 0f;
        }
        return 0.85f;
    }

    /// <summary>
    /// Derives roughness, specular strength, normal-map relief depth, and soft depth fade
    /// distance for normal-mapped translucent particle sheets (e.g. underwater bubble streams)
    /// from authored UE2 Glossiness and SpecularBrightness values.
    /// </summary>
    public static LitParticleSurfaceParams ComputeLitParticleSurfaceParams(
        float glossiness,
        float specularBrightness)
    {
        float safeGloss = float.IsFinite(glossiness) && glossiness > 0f ? glossiness : 0f;
        float safeSpec = float.IsFinite(specularBrightness) && specularBrightness > 0f ? specularBrightness : 0f;
        if (safeGloss <= 0.01f && safeSpec <= 0.01f)
            return new LitParticleSurfaceParams(0.48f, 0.24f, 0.45f, 0.55f);

        float glossNorm = Math.Clamp(MathF.Log2(1f + safeGloss) / MathF.Log2(257f), 0f, 1.0f);
        float specNorm = Math.Clamp(MathF.Log2(1f + safeSpec) / MathF.Log2(17f), 0f, 1.15f);
        float wetness = Math.Clamp(0.55f * glossNorm + 0.45f * MathF.Min(specNorm, 1.0f), 0f, 1.0f);

        float roughness = Math.Clamp(0.46f - 0.30f * wetness, 0.14f, 0.48f);
        float specular = Math.Clamp(0.24f + 0.76f * wetness * Math.Clamp(specNorm, 0.50f, 1.15f), 0.24f, 1.10f);
        float normalDepth = Math.Clamp(0.48f + 0.62f * wetness, 0.45f, 1.15f);
        float softDepth = Math.Clamp(0.60f - 0.24f * wetness, 0.34f, 0.65f);
        return new LitParticleSurfaceParams(roughness, specular, normalDepth, softDepth);
    }

    /// <summary>
    /// Evaluates the normalized log-power gloss mask curve used by PBR opaque/cutout shaders:
    /// log2(1 + glossiness * glossMask) / log2(1 + glossiness), anchored in [0, 1].
    /// Preserves low-alpha DXT3 gloss masks on high-Glossiness surfaces (e.g. 17/255 * 256)
    /// without lifting zero-mask matte regions or pushing gloss-masked materials past base_roughness.
    /// </summary>
    public static float ComputeLogPowerGlossFactor(float glossiness, float glossMask)
    {
        float g = float.IsFinite(glossiness) && glossiness > 1f ? glossiness : 1f;
        float m = Math.Clamp(float.IsFinite(glossMask) ? glossMask : 0f, 0f, 1f);
        if (m <= 0f)
            return 0f;
        return Math.Clamp(MathF.Log2(1f + g * m) / MathF.Log2(1f + g), 0f, 1f);
    }

    /// <summary>
    /// Returns true only when a material authors a genuine separate SpecularColorMap texture
    /// distinct from its diffuse and normal maps (e.g. warm brass _specularinterior).
    /// </summary>
    public static bool HasDistinctSpecularColorMap(
        int specularTextureRef,
        int albedoTextureRef,
        int normalTextureRef,
        bool specularTextureIsDxt5n) =>
        specularTextureRef > 0 &&
        specularTextureRef != albedoTextureRef &&
        specularTextureRef != normalTextureRef &&
        !specularTextureIsDxt5n;

    /// <summary>
    /// Gates UE2 Subsurface transmission strictly on an explicit Subsurface texture while
    /// rejecting architectural stone/marble materials and pathological pure-primary tints
    /// (e.g. 1-Welcome marble_tile_01_Material SubsurfaceColor2x=(255,0,0)), enabling purely
    /// light-driven backlit transmission on organic underwater fauna (GiantSquid, DeepSeaGrouper).
    /// </summary>
    public static SubsurfaceMaterialParameters ComputeSubsurfaceParameters(
        int subsurfaceTextureRef,
        UnrealColor subsurfaceColor,
        bool isArchitecturalStoneOrTile)
    {
        if (subsurfaceTextureRef <= 0 || isArchitecturalStoneOrTile)
            return new SubsurfaceMaterialParameters(false, 0f, 0f, 0f, 0f);

        float r = Math.Clamp(subsurfaceColor.Rf, 0f, 1f);
        float g = Math.Clamp(subsurfaceColor.Gf, 0f, 1f);
        float b = Math.Clamp(subsurfaceColor.Bf, 0f, 1f);
        float maxC = MathF.Max(r, MathF.Max(g, b));
        float minC = MathF.Min(r, MathF.Min(g, b));
        if (maxC <= 0.01f)
            return new SubsurfaceMaterialParameters(false, 0f, 0f, 0f, 0f);

        float saturation = (maxC - minC) / maxC;
        if (saturation > 0.85f)
            return new SubsurfaceMaterialParameters(false, 0f, 0f, 0f, 0f);

        float strength = Math.Clamp(0.45f + maxC * 0.45f, 0.40f, 0.90f);
        return new SubsurfaceMaterialParameters(true, r / maxC, g / maxC, b / maxC, strength);
    }

    /// <summary>
    /// Identifies organic underwater fauna shaders (e.g. GiantSquid, Whale, DeepSeaGrouper, FishSchool)
    /// that require wet dielectric roughness calibration rather than dry architectural concrete floors.
    /// </summary>
    public static bool IsWetSeaFaunaMaterial(
        string? fullName,
        bool hasValidatedSubsurface,
        bool isStoneOrMetalOrCloth)
    {
        if (isStoneOrMetalOrCloth)
            return false;
        if (hasValidatedSubsurface)
            return true;
        if (string.IsNullOrWhiteSpace(fullName))
            return false;
        if (fullName.Contains("mask", StringComparison.OrdinalIgnoreCase))
            return false;
        return fullName.Contains("squid", StringComparison.OrdinalIgnoreCase) ||
               fullName.Contains("whale", StringComparison.OrdinalIgnoreCase) ||
               fullName.Contains("grouper", StringComparison.OrdinalIgnoreCase) ||
               fullName.Contains("wetfish", StringComparison.OrdinalIgnoreCase) ||
               fullName.Contains("fishschool", StringComparison.OrdinalIgnoreCase) ||
               fullName.Contains("shark", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Calibrates wet dielectric roughness and specular response for underwater sea fauna
    /// from authored Glossiness and SpecularBrightness without turning skin metallic.
    /// </summary>
    public static WetFaunaSurfaceParameters ComputeWetSeaFaunaSurface(
        float glossiness,
        float specularBrightness)
    {
        float safeGloss = float.IsFinite(glossiness) && glossiness > 2f ? glossiness : 2f;
        float safeSpec = float.IsFinite(specularBrightness) && specularBrightness > 0f ? specularBrightness : 0f;
        float glossNorm = Math.Clamp(MathF.Log2(safeGloss) / 8.0f, 0f, 1f);
        float specFactor = Math.Clamp(safeSpec / 2.5f, 0f, 1f);
        float roughness = Math.Clamp(0.42f - glossNorm * 0.16f - specFactor * 0.06f, 0.22f, 0.44f);
        float specular = Math.Clamp(0.28f + specFactor * 0.24f, 0.26f, 0.54f);
        return new WetFaunaSurfaceParameters(roughness, specular);
    }
}
