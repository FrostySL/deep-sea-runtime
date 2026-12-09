using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class RaptureRevealVisualsTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        // Commit 1: SpecialLitChannel layer/cull mask mapping.
        {
            uint defaultActor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(0);
            uint defaultLight = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(0);
            uint ch1Actor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(1);
            uint ch1Light = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(1);
            uint ch8Actor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(8);
            uint ch8Light = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(8);
            uint ch15Actor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(15);
            uint ch15Light = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(15);
            uint oobNegActor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(-1);
            uint oobHighActor = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(16);
            uint oobHighLight = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(16);

            check("reveal_c1_special_lit_channel_layers_and_cull_masks",
                defaultActor == 1u && defaultLight == uint.MaxValue &&
                ch1Actor == (1u | (1u << 1)) && ch1Light == (1u << 1) &&
                ch8Actor == (1u | (1u << 8)) && ch8Light == (1u << 8) &&
                ch15Actor == (1u | (1u << 15)) && ch15Light == (1u << 15) &&
                (ch8Actor & ch8Light) != 0u && (defaultActor & ch8Light) == 0u &&
                oobNegActor == 1u && oobHighActor == 1u && oobHighLight == uint.MaxValue,
                $"def=({defaultActor},{defaultLight}) ch8=({ch8Actor},{ch8Light}) oob=({oobNegActor},{oobHighActor},{oobHighLight})");
        }

        // Commit 1: Tiered vista light scaling and restrained volumetric fog energy.
        {
            float dockOmni = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false, rangeMeters: 4.0f);
            float portalOmni = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false, rangeMeters: 9.0f);
            float midOmni = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false, rangeMeters: 16.0f);
            float heroOmni = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: false, rangeMeters: 28.0f);
            float dockSpot = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: true, rangeMeters: 8.0f);
            float heroSpot = Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot: true, rangeMeters: 30.0f);

            float dockRange = Ue2PbrMaterialRules.ComputeLongVistaRangeScale(4.0f);
            float portalRange = Ue2PbrMaterialRules.ComputeLongVistaRangeScale(9.0f);
            float longRange = Ue2PbrMaterialRules.ComputeLongVistaRangeScale(28.0f);

            float fogDockUnshadowed = Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(false, false, 4.0f, 0);
            float fogPortalUnshadowed = Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(false, false, 9.0f, 0);
            float fogSpecialLit = Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(true, true, 30.0f, 8);
            float fogShadowSpot = Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(true, true, 30.0f, 0);
            float fogUnshadowedSpot = Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(true, false, 30.0f, 0);

            float horizonNoFog = Ue2PbrMaterialRules.ComputeDeepSeaVistaHorizonEnergy(0.88f, 0f, 115f);
            float horizonVol = Ue2PbrMaterialRules.ComputeDeepSeaVistaHorizonEnergy(0.88f, 0.0045f, 115f);
            float horizonRecovered = horizonVol * MathF.Exp(-0.0045f * 115f);
            float horizonInvalid = Ue2PbrMaterialRules.ComputeDeepSeaVistaHorizonEnergy(float.NaN, float.NaN, -10f);

            check("reveal_c1_tiered_vista_light_scaling_and_volumetric_fog",
                dockOmni <= 1.0f && portalOmni <= 1.15f && dockOmni < portalOmni && portalOmni < midOmni && midOmni < heroOmni &&
                dockSpot < heroSpot &&
                dockRange <= 1.15f && portalRange <= 1.25f && dockRange < portalRange && portalRange < longRange && longRange >= 1.40f &&
                fogDockUnshadowed == 0f && fogPortalUnshadowed == 0f && fogSpecialLit == 0f &&
                fogShadowSpot is > 0.3f and <= 0.8f && fogUnshadowedSpot > 0f && fogUnshadowedSpot < fogShadowSpot &&
                MathF.Abs(horizonNoFog - 0.88f) < 1e-5f &&
                horizonVol > 1.3f && MathF.Abs(horizonRecovered - 0.88f) < 1e-4f &&
                MathF.Abs(horizonInvalid - 0.88f) < 1e-5f,
                $"omni=({dockOmni:F2},{portalOmni:F2},{midOmni:F2},{heroOmni:F2}) range=({dockRange:F2},{portalRange:F2},{longRange:F2}) fog=({fogDockUnshadowed:F2},{fogSpecialLit:F2},{fogShadowSpot:F2},{fogUnshadowedSpot:F2}) horizon=({horizonVol:F3}->rec={horizonRecovered:F3})");
        }

        // Commit 2: BathLightOut long-range effect spot scaling & volumetric fog contract.
        {
            var headlight = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot: true, radiusMeters: 25f);
            var compactSpot = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot: true, radiusMeters: 10f);
            var compactOmni = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot: false, radiusMeters: 8f);

            check("reveal_c2_bath_light_out_effect_scaling_and_volumetric_fog",
                headlight.EnableShadows &&
                headlight.VolumetricFogEnergy >= 2.0f &&
                headlight.AttenuationOverride is >= 0.85f and <= 1.05f &&
                headlight.EnergyScale is > 1.0f and <= 1.25f &&
                headlight.SpotAngleAttenuationOverride is > 0.40f and < 0.70f &&
                !compactSpot.EnableShadows && MathF.Abs(compactSpot.VolumetricFogEnergy - 1.0f) < 1e-4f &&
                !compactOmni.EnableShadows && MathF.Abs(compactOmni.VolumetricFogEnergy - 1.0f) < 1e-4f,
                $"headlight=({headlight.RangeMeters:F1}m, e={headlight.EnergyScale:F2}, atten={headlight.AttenuationOverride:F2}, fog={headlight.VolumetricFogEnergy:F2}, sh={headlight.EnableShadows})");
        }

        // Commit 3: Foreign-only DXT1 emissive mask channel resolution without regressing self-masked emissives.
        {
            int foreignDxt1 = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 100, rawChannel: 0, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 400, format: PackagePixelFormat.Dxt1);
            int selfEmissiveDxt1 = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 200, rawChannel: 0, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 400, format: PackagePixelFormat.Dxt1);
            int selfAlbedoDxt1 = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 300, rawChannel: 0, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 400, format: PackagePixelFormat.Dxt1);
            int foreignDxt5 = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 100, rawChannel: 0, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 400, format: PackagePixelFormat.Dxt5);
            int foreignExplicitR = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 100, rawChannel: 1, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 400, format: PackagePixelFormat.Dxt1);
            int normalMask = Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                emissiveMaskRef: 100, rawChannel: 0, emissionTextureRef: 200, albedoTextureRef: 300,
                normalTextureRef: 100, format: PackagePixelFormat.Dxt1);

            check("reveal_c3_foreign_emissive_mask_channel_resolution_and_self_guard",
                foreignDxt1 == -1 &&
                selfEmissiveDxt1 == 0 &&
                selfAlbedoDxt1 == 0 &&
                foreignDxt5 == 0 &&
                foreignExplicitR == 1 &&
                normalMask == 0,
                $"foreignDxt1={foreignDxt1} selfEm={selfEmissiveDxt1} selfAlb={selfAlbedoDxt1} dxt5={foreignDxt5} explicitR={foreignExplicitR} norm={normalMask}");
        }

        // Commit 4: Negative import texture resolution, opacity-masked filler guard, and FacingDiffuse->Diffuse fallback.
        CheckMaterialReaderNegativeImportsUnit(check);

        // Commit 5: Wet specular bubble surface parameters from authored Glossiness/SpecularBrightness.
        {
            var matte = Ue2PbrMaterialRules.ComputeLitParticleSurfaceParams(0f, 0f);
            var heavyBubbles = Ue2PbrMaterialRules.ComputeLitParticleSurfaceParams(274.432f, 16.54f);
            var badInputs = Ue2PbrMaterialRules.ComputeLitParticleSurfaceParams(float.NaN, -5f);

            check("reveal_c5_wet_bubble_surface_params",
                matte.Roughness >= 0.45f && matte.Specular <= 0.30f && matte.NormalDepth <= 0.50f &&
                heavyBubbles.Roughness <= 0.20f && heavyBubbles.Specular >= 0.90f &&
                heavyBubbles.NormalDepth >= 1.0f && heavyBubbles.SoftDepthMeters <= 0.40f &&
                float.IsFinite(badInputs.Roughness) && badInputs.Roughness >= 0.45f,
                $"matte={matte}, bubbles={heavyBubbles}");
        }

        // Commit 6: Log-power gloss curve and distinct SpecularColorMap guard.
        {
            float zeroMask = Ue2PbrMaterialRules.ComputeLogPowerGlossFactor(256f, 0f);
            float fullMask = Ue2PbrMaterialRules.ComputeLogPowerGlossFactor(256f, 1f);
            float brassLowAlpha = Ue2PbrMaterialRules.ComputeLogPowerGlossFactor(256f, 17f / 255f);
            float midAlpha = Ue2PbrMaterialRules.ComputeLogPowerGlossFactor(256f, 64f / 255f);
            float nanMask = Ue2PbrMaterialRules.ComputeLogPowerGlossFactor(float.NaN, float.NaN);

            bool distinctSpec = Ue2PbrMaterialRules.HasDistinctSpecularColorMap(4190, 4186, 4187, false);
            bool sameAsAlbedo = Ue2PbrMaterialRules.HasDistinctSpecularColorMap(4186, 4186, 4187, false);
            bool sameAsNormal = Ue2PbrMaterialRules.HasDistinctSpecularColorMap(4187, 4186, 4187, false);
            bool dxt5nSpec = Ue2PbrMaterialRules.HasDistinctSpecularColorMap(4190, 4186, 4187, true);
            bool zeroSpec = Ue2PbrMaterialRules.HasDistinctSpecularColorMap(0, 4186, 4187, false);

            check("reveal_c6_log_power_gloss_curve_and_distinct_spec_color_map",
                zeroMask == 0f && MathF.Abs(fullMask - 1f) < 1e-5f &&
                brassLowAlpha is > 0.48f and < 0.58f &&
                midAlpha > brassLowAlpha && midAlpha < 1f &&
                nanMask == 0f &&
                distinctSpec && !sameAsAlbedo && !sameAsNormal && !dxt5nSpec && !zeroSpec,
                $"zero={zeroMask:F3} brass17={brassLowAlpha:F3} mid64={midAlpha:F3} full={fullMask:F3}");
        }

        // Commit 7: Subsurface texture + stone/chroma gating and wet sea-fauna roughness calibration.
        {
            var squidSss = Ue2PbrMaterialRules.ComputeSubsurfaceParameters(2742, new UnrealColor(181, 181, 181, 0), isArchitecturalStoneOrTile: false);
            var grouperSss = Ue2PbrMaterialRules.ComputeSubsurfaceParameters(4172, new UnrealColor(255, 167, 151, 0), isArchitecturalStoneOrTile: false);
            var marbleStoneGuard = Ue2PbrMaterialRules.ComputeSubsurfaceParameters(22903, new UnrealColor(255, 0, 0, 0), isArchitecturalStoneOrTile: true);
            var marbleChromaGuard = Ue2PbrMaterialRules.ComputeSubsurfaceParameters(22903, new UnrealColor(255, 0, 0, 0), isArchitecturalStoneOrTile: false);
            var noTexGuard = Ue2PbrMaterialRules.ComputeSubsurfaceParameters(0, new UnrealColor(181, 181, 181, 0), isArchitecturalStoneOrTile: false);

            bool squidWet = Ue2PbrMaterialRules.IsWetSeaFaunaMaterial("Gen_Seascape.GiantSquid", squidSss.Enabled, false);
            bool whaleWet = Ue2PbrMaterialRules.IsWetSeaFaunaMaterial("Gau_Decor.whale_stuffed_shader", false, false);
            bool fishMaskRejected = Ue2PbrMaterialRules.IsWetSeaFaunaMaterial("Masks.FishMaskYellowShader", false, false);
            bool stoneRejected = Ue2PbrMaterialRules.IsWetSeaFaunaMaterial("Gen_FloorsWallsAndCeilings.marble_tile_01_Material", false, true);

            var squidSurf = Ue2PbrMaterialRules.ComputeWetSeaFaunaSurface(434.7f, 10.18f);
            var whaleSurf = Ue2PbrMaterialRules.ComputeWetSeaFaunaSurface(128.0f, 1.0f);

            check("reveal_c7_subsurface_gating_stone_chroma_guard_and_wet_fauna",
                squidSss.Enabled && squidSss.Strength is >= 0.45f and <= 0.90f &&
                grouperSss.Enabled && grouperSss.ColorR > grouperSss.ColorG && grouperSss.ColorG >= grouperSss.ColorB &&
                !marbleStoneGuard.Enabled && !marbleChromaGuard.Enabled && !noTexGuard.Enabled &&
                squidWet && whaleWet && !fishMaskRejected && !stoneRejected &&
                squidSurf.Roughness is >= 0.20f and <= 0.28f && whaleSurf.Roughness is >= 0.22f and <= 0.34f,
                $"squidSss={squidSss} grouperSss={grouperSss} marble=({marbleStoneGuard.Enabled},{marbleChromaGuard.Enabled}) surf=({squidSurf.Roughness:F2},{whaleSurf.Roughness:F2})");
        }
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        var origCatalogPath = Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc");
        var origBulk = File.Exists(origCatalogPath) ? new BulkTextureCatalog(origCatalogPath) : null;

        string[] threeMaps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];
        foreach (string mapName in threeMaps)
        {
            string mapPath = Path.Combine(originalRoot, "Content", "Maps", mapName);
            var level = BsmLevelLoader.LoadMap(mapPath, origBulk, null, decodeTextures: true);

            // Commit 6 (Rule of 3 Maps): BathysphereInterior_Mat across all 3 maps; Window_Mat self-channel glass on maps that place it.
            var bathInterior = level.Materials.Values.FirstOrDefault(m =>
                m.FullName.Contains("BathysphereInterior_Mat", StringComparison.OrdinalIgnoreCase));
            var bathWindow = level.Materials.Values.FirstOrDefault(m =>
                m.FullName.Contains("Bat_Bathysphere.Window_Mat", StringComparison.OrdinalIgnoreCase));
            bool hasBathBrass = bathInterior is not null &&
                                bathInterior.GlossMaskRef > 0 &&
                                bathInterior.Glossiness >= 200f &&
                                Ue2PbrMaterialRules.HasDistinctSpecularColorMap(
                                    bathInterior.SpecularTextureRef, bathInterior.AlbedoTextureRef, bathInterior.NormalTextureRef, false);
            bool windowExpected = mapName != "1-Welcome.bsm";
            bool hasBathWindow = !windowExpected ||
                                 (bathWindow is not null &&
                                  bathWindow.OpacityTextureRef > 0 &&
                                  bathWindow.OpacityTextureRef == bathWindow.AlbedoTextureRef &&
                                  bathWindow.OpacityChannel != 0);
            check($"reveal_c6_{mapName}_bathysphere_brass_and_window_mat",
                hasBathBrass && hasBathWindow,
                $"brass={hasBathBrass} (gloss={bathInterior?.Glossiness}, spec={bathInterior?.SpecularTextureRef}, glossMask={bathInterior?.GlossMaskRef}) window={hasBathWindow}");

            if (mapName == "0-Lighthouse.bsm")
            {
                // Commit 1: SpecialLitChannel extraction & compact near-field vista lights.
                int specialLights = level.Lights.Count(l => l.SpecialLitChannel != 0);
                int specialMeshes = level.Instances.Count(m => m.SpecialLitChannel != 0);
                int compactNearLights = level.Lights.Count(l => l.Kind == LevelLightKind.Omni && l.RangeMeters is > 2f and <= 12f);
                check("reveal_c1_0_lighthouse_special_lit_and_compact_lights",
                    specialLights >= 1 && specialMeshes >= 1 && compactNearLights >= 10,
                    $"specialLights={specialLights}, specialMeshes={specialMeshes}, compactNear={compactNearLights}");

                // Commit 2: LightBeamShader DustMap / fade distances / 3D headlight cone LightShaft_Bat.
                var headlightCone = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("LightShaft_Bat", StringComparison.OrdinalIgnoreCase));
                int dustBeams = level.Materials.Values.Count(m =>
                    m.ShaderKind == MaterialShaderKind.LightBeam && m.DustTextureRef > 0 &&
                    level.Textures.ContainsKey(m.DustTextureRef));
                bool coneOk = headlightCone is not null &&
                              headlightCone.ShaderKind == MaterialShaderKind.LightBeam &&
                              headlightCone.DustTextureRef == 0 &&
                              headlightCone.NearClipFadeDistance > 0f &&
                              headlightCone.BackFadeDistance is > 0f and <= 500f;
                check("reveal_c2_0_lighthouse_light_beam_dust_and_headlight_cone",
                    coneOk && dustBeams >= 2,
                    $"coneOk={coneOk} (near={headlightCone?.NearClipFadeDistance}, back={headlightCone?.BackFadeDistance}, dust={headlightCone?.DustTextureRef}), dustBeams={dustBeams}");

                // Commit 3: GateLight foreign DXT1 mask resolves to luminance (-1) while self-masked emissives keep ch=0.
                var gateLight = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("GateLight_shader", StringComparison.OrdinalIgnoreCase));
                bool gateIsForeign = gateLight is not null &&
                                     gateLight.EmissiveMaskRef > 0 &&
                                     gateLight.EmissiveMaskRef != gateLight.EmissionTextureRef &&
                                     gateLight.EmissiveMaskRef != gateLight.AlbedoTextureRef &&
                                     level.Textures.TryGetValue(gateLight.EmissiveMaskRef, out var gateMaskTex) &&
                                     Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                                         gateLight.EmissiveMaskRef, gateLight.EmissiveMaskChannel,
                                         gateLight.EmissionTextureRef, gateLight.AlbedoTextureRef,
                                         gateLight.NormalTextureRef, gateMaskTex.Format) == -1;
                int selfDxt1Preserved = level.Materials.Values.Count(m =>
                    m.EmissionTextureRef > 0 && m.EmissiveMaskRef > 0 &&
                    (m.EmissiveMaskRef == m.EmissionTextureRef || m.EmissiveMaskRef == m.AlbedoTextureRef) &&
                    m.EmissiveMaskChannel == 0 &&
                    level.Textures.TryGetValue(m.EmissiveMaskRef, out var t) && t.Format == PackagePixelFormat.Dxt1 &&
                    Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
                        m.EmissiveMaskRef, m.EmissiveMaskChannel, m.EmissionTextureRef, m.AlbedoTextureRef, m.NormalTextureRef, t.Format) == 0);
                check("reveal_c3_0_lighthouse_foreign_gate_mask_and_self_dxt1_preservation",
                    gateIsForeign && selfDxt1Preserved >= 6,
                    $"gateIsForeign={gateIsForeign}, selfDxt1Preserved={selfDxt1Preserved}");

                // Commit 4: External negative import texture resolved for LiveWireSparkBlur_Shader while keeping bubble/mist AlbedoTextureRef == 0.
                var sparkBlur = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("LiveWireSparkBlur_Shader", StringComparison.OrdinalIgnoreCase));
                var heavyBubbles = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("HeavyBubbles_Shader", StringComparison.OrdinalIgnoreCase));
                var lowMist = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("LowMist_Shader", StringComparison.OrdinalIgnoreCase));
                bool sparkResolved = sparkBlur is not null &&
                                     sparkBlur.EmissionTextureRef > 0 &&
                                     level.Textures.TryGetValue(sparkBlur.EmissionTextureRef, out var sparkTex) &&
                                     sparkTex.Width >= 32;
                check("reveal_c4_0_lighthouse_external_spark_import_and_bubble_mist_contract",
                    sparkResolved &&
                    heavyBubbles is { AlbedoTextureRef: 0, OpacityTextureRef: > 0, NormalTextureRef: > 0 } &&
                    lowMist is { AlbedoTextureRef: 0, OpacityTextureRef: > 0 },
                    $"sparkRef={sparkBlur?.EmissionTextureRef}, heavyBubAlb={heavyBubbles?.AlbedoTextureRef}, lowMistAlb={lowMist?.AlbedoTextureRef}");

                // Commit 5: OceanBrineWeather across BSP zones {2, 9, 10, 11, 12} + Bubbles_512x128 upright direction.
                var brineActors = level.WeatherEffects.Where(w =>
                    w.ClassName.Equals("OceanBrineWeather", StringComparison.OrdinalIgnoreCase)).ToArray();
                var brineZones = brineActors.Select(w => w.ZoneNumber).ToHashSet();
                bool brineMatDecoded = brineActors.Length == 5 &&
                                       brineActors.All(w => w.OnlyPlayInZone && w.MaterialRef > 0 &&
                                                            level.Materials.TryGetValue(w.MaterialRef, out var wm) &&
                                                            wm.AlbedoTextureRef > 0 && level.Textures.ContainsKey(wm.AlbedoTextureRef) &&
                                                            wm.OpacityTextureRef > 0 && level.Textures.ContainsKey(wm.OpacityTextureRef));
                bool bubblesUpright = level.EffectEmitters.TryGetValue("Bubbles_512x128", out var bubTpl) &&
                                      bubTpl.SubEmitters.Any(s => s.DirectionUsage == ParticleDirectionUsage.Up);
                check("reveal_c5_0_lighthouse_ocean_brine_weather_zones_and_upright_bubbles",
                    brineMatDecoded &&
                    brineZones.SetEquals(new[] { 2, 9, 10, 11, 12 }) &&
                    bubblesUpright &&
                    heavyBubbles is { Glossiness: > 200f, SpecularBrightness: > 10f },
                    $"brineCount={brineActors.Length}, zones=[{string.Join(",", brineZones.OrderBy(z => z))}], matDecoded={brineMatDecoded}, upright={bubblesUpright}");

                // Commit 7: GiantSquid & DeepSeaGrouper Subsurface decoded & enabled; non-subsurface masonry stays disabled; wet sea fauna classification.
                var squid = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("Gen_Seascape.GiantSquid", StringComparison.OrdinalIgnoreCase) && m.ClassName == "Shader");
                var grouper = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("DeepSeaGrouper_shader", StringComparison.OrdinalIgnoreCase));
                var whale = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("whale_stuffed_shader", StringComparison.OrdinalIgnoreCase));
                var bulkhead = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("BulkheadDoorShader", StringComparison.OrdinalIgnoreCase));
                var granite = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("granitebrick001_diffuse_shader", StringComparison.OrdinalIgnoreCase));

                bool squidOk = squid is { SubsurfaceTextureRef: > 0 } &&
                               level.Textures.ContainsKey(squid.SubsurfaceTextureRef) &&
                               Ue2PbrMaterialRules.ComputeSubsurfaceParameters(squid.SubsurfaceTextureRef, squid.SubsurfaceColor, false).Enabled &&
                               Ue2PbrMaterialRules.IsWetSeaFaunaMaterial(squid.FullName, true, false);
                bool grouperOk = grouper is { SubsurfaceTextureRef: > 0 } &&
                                 level.Textures.ContainsKey(grouper.SubsurfaceTextureRef) &&
                                 Ue2PbrMaterialRules.ComputeSubsurfaceParameters(grouper.SubsurfaceTextureRef, grouper.SubsurfaceColor, false).Enabled;
                bool whaleOk = whale is not null && Ue2PbrMaterialRules.IsWetSeaFaunaMaterial(whale.FullName, false, false);
                bool nonSssZero = (bulkhead is null || bulkhead.SubsurfaceTextureRef == 0) &&
                                  (granite is null || granite.SubsurfaceTextureRef == 0);
                check("reveal_c7_0_lighthouse_subsurface_fauna_and_wet_roughness",
                    squidOk && grouperOk && whaleOk && nonSssZero,
                    $"squid={squidOk}(sub={squid?.SubsurfaceTextureRef}), grouper={grouperOk}(sub={grouper?.SubsurfaceTextureRef}), whale={whaleOk}, nonSssZero={nonSssZero}");
            }
            else if (mapName == "1-Welcome.bsm")
            {
                // Commit 5 & 7 (Rule of 3 Maps): Zero weather effects and marble_tile_01_Material strictly rejected by stone/chroma guards.
                var marble = level.Materials.Values.FirstOrDefault(m =>
                    m.FullName.Contains("marble_tile_01_Material", StringComparison.OrdinalIgnoreCase));
                bool marbleRejected = marble is not null &&
                                      marble.SubsurfaceTextureRef > 0 &&
                                      !Ue2PbrMaterialRules.ComputeSubsurfaceParameters(marble.SubsurfaceTextureRef, marble.SubsurfaceColor, isArchitecturalStoneOrTile: true).Enabled &&
                                      !Ue2PbrMaterialRules.ComputeSubsurfaceParameters(marble.SubsurfaceTextureRef, marble.SubsurfaceColor, isArchitecturalStoneOrTile: false).Enabled;
                check("reveal_c5_c7_1_welcome_zero_weather_and_marble_subsurface_guard",
                    level.WeatherEffects.Count == 0 && marbleRejected,
                    $"weather={level.WeatherEffects.Count}, marbleSub={marble?.SubsurfaceTextureRef}, marbleCol={marble?.SubsurfaceColor}");
            }
            else if (mapName == "1-Medical.bsm")
            {
                int sssCount = level.Materials.Values.Count(m => m.SubsurfaceTextureRef > 0);
                check("reveal_c5_c7_1_medical_zero_weather_and_zero_subsurface",
                    level.WeatherEffects.Count == 0 && sssCount == 0,
                    $"weather={level.WeatherEffects.Count}, sssCount={sssCount}");
            }
        }
    }

    private static void CheckMaterialReaderNegativeImportsUnit(Action<string, bool, string?> check)
    {
        var fixture = Directory.CreateTempSubdirectory("deepsea-reveal-c4-");
        try
        {
            string pkgPath = Path.Combine(fixture.FullName, "FixtureNegativeImports.u");
            WriteNegativeImportMaterialPackage(pkgPath);
            var pkg = new UnrealPackage(pkgPath);
            var cache = new Dictionary<int, ResolvedMaterial>();
            var sizes = new Dictionary<int, (int W, int H)>();

            const int ExternalSparkId = 9001;
            const int ExternalFillerId = 9002;
            int ResolveExt(UnrealPackage _, int importRef) => importRef switch
            {
                -1 => ExternalSparkId,
                -2 => ExternalFillerId,
                _ => 0
            };

            int localTexIdx = pkg.Exports.Single(e => e.Name == "LocalOpacityTex").Index;
            int localDiffIdx = pkg.Exports.Single(e => e.Name == "LocalDiffuseTex").Index;
            int sparkIdx = pkg.Exports.Single(e => e.Name == "SparkShader").Index;
            int bubbleIdx = pkg.Exports.Single(e => e.Name == "OpacityMaskedShader").Index;
            int plainImpIdx = pkg.Exports.Single(e => e.Name == "ImportedDiffuseShader").Index;
            int facingFallbackIdx = pkg.Exports.Single(e => e.Name == "FacingFallbackShader").Index;

            var sparkMat = MaterialReader.Resolve(pkg, sparkIdx, cache, sizes, resolveExternalTexture: ResolveExt);
            var bubbleMat = MaterialReader.Resolve(pkg, bubbleIdx, cache, sizes, resolveExternalTexture: ResolveExt);
            var plainImpMat = MaterialReader.Resolve(pkg, plainImpIdx, cache, sizes, resolveExternalTexture: ResolveExt);
            var facingFallbackMat = MaterialReader.Resolve(pkg, facingFallbackIdx, cache, sizes, resolveExternalTexture: ResolveExt);

            check("reveal_c4_material_reader_negative_import_and_diffuse_fallback",
                sparkMat.EmissionTextureRef == ExternalSparkId &&
                bubbleMat.AlbedoTextureRef == 0 && bubbleMat.OpacityTextureRef == localTexIdx &&
                plainImpMat.AlbedoTextureRef == ExternalFillerId &&
                facingFallbackMat.AlbedoTextureRef == localDiffIdx,
                $"sparkEm={sparkMat.EmissionTextureRef}, bubble=({bubbleMat.AlbedoTextureRef},{bubbleMat.OpacityTextureRef}), plainImp={plainImpMat.AlbedoTextureRef}, facing={facingFallbackMat.AlbedoTextureRef}");
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void WriteNegativeImportMaterialPackage(string path)
    {
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();

        int texClass = Add("Texture", 0, []);
        int shaderClass = Add("Shader", 0, []);
        int facingClass = Add("FacingShader", 0, []);

        int localOpacity = Add("LocalOpacityTex", texClass, MaterialObject(_ => { }));
        int localDiffuse = Add("LocalDiffuseTex", texClass, MaterialObject(_ => { }));
        Add("SparkShader", shaderClass, MaterialObject(w => Reference(w, "Emissive", -1)));
        Add("OpacityMaskedShader", shaderClass, MaterialObject(w =>
        {
            Reference(w, "Diffuse", -2);
            Reference(w, "Opacity", localOpacity);
        }));
        Add("ImportedDiffuseShader", shaderClass, MaterialObject(w => Reference(w, "Diffuse", -2)));
        Add("FacingFallbackShader", facingClass, MaterialObject(w =>
        {
            Reference(w, "FacingDiffuse", -2);
            Reference(w, "Diffuse", localDiffuse);
        }));

        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        stream.Position = 64;
        byte[] exportTable = Encode(writer =>
        {
            foreach (var export in exports)
            {
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0L);
                Name(writer, export.Name);
                writer.Write(0L);
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, (int)stream.Position);
                writer.Write(0);
                output.Write(export.Payload);
            }
        });

        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + '\0'));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        int exportOffset = (int)stream.Position;
        output.Write(exportTable);

        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Count);
        output.Write(nameOffset);
        output.Write(exports.Count);
        output.Write(exportOffset);
        output.Write(0);
        output.Write(importOffset);

        int Add(string name, int cls, byte[] payload)
        {
            if (!names.ContainsKey(name)) names.Add(name, names.Count);
            exports.Add((name, cls, 0, payload));
            return exports.Count;
        }

        byte[] MaterialObject(Action<BinaryWriter> tags) => Encode(w =>
        {
            w.Write(4);
            w.Write(3);
            tags(w);
            Name(w, "None");
        });

        void Reference(BinaryWriter w, string field, int reference) =>
            Tag(w, field, PropertyKind.Object, body => Compact(body, reference));

        void Tag(BinaryWriter w, string field, PropertyKind kind, Action<BinaryWriter> write)
        {
            byte[] body = Encode(write);
            Name(w, field);
            w.Write((byte)(0x50 | (byte)kind));
            w.Write(checked((byte)body.Length));
            w.Write(body);
        }

        void Name(BinaryWriter w, string name)
        {
            if (!names.TryGetValue(name, out int idx)) names.Add(name, idx = names.Count);
            Compact(w, idx);
            w.Write(0);
        }

        static byte[] Encode(Action<BinaryWriter> write)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            write(writer);
            return buffer.ToArray();
        }

        static void Compact(BinaryWriter w, int value)
        {
            uint abs = (uint)(value < 0 ? -value : value);
            byte first = (byte)(abs & 0x3F);
            if (value < 0) first |= 0x80;
            abs >>= 6;
            if (abs != 0) first |= 0x40;
            w.Write(first);
            while (abs != 0)
            {
                byte next = (byte)(abs & 0x7F);
                abs >>= 7;
                if (abs != 0) next |= 0x80;
                w.Write(next);
            }
        }
    }
}
