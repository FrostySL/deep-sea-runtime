using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Converts BioShock UE 2.5 ResolvedMaterials &amp; DecodedTextures directly into
/// Godot Forward+ Vulkan PBR ShaderMaterials with native DXT VRAM mip-chain upload,
/// per-channel EmissiveMask / SpecularMask / GlossinessMask / OpacityMask sampling,
/// GPU DirectX->Vulkan normal-map Y-flip, animated Rapture water, and soft light beams.
/// </summary>
public sealed class GodotMaterialFactory
{
    private readonly Dictionary<int, ImageTexture?> _textureCache = new();
    private readonly Dictionary<(int MaterialRef, bool ForceTwoSided), Material> _materialCache = new();
    private readonly Dictionary<(int MaterialRef, MaterialBlendMode Blend), Material> _firstPersonEffectMaterials = new();
    private readonly Dictionary<string, int> _namedTextureRefCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Shader _pbrOpaque;
    private readonly Shader _pbrOpaque2S;
    private readonly Shader _pbrCutout;
    private readonly Shader _pbrTransparent;
    private readonly Shader _pbrTransparent2S;
    private readonly Shader _pbrAdditive;
    private readonly Shader _modulate;
    private readonly Shader _waterShader;
    private readonly Shader _oceanSurfaceShader;
    private readonly Shader _beamShader;
    private readonly Shader _refractionShader;
    private readonly Shader _highlightOutlineShader;
    private readonly Shader _projector35mmShader;
    internal const string FacingColorEmissionMeta = "facing_color_emission";
    private ImageTexture? _emissionWhite;
    private ShaderMaterial? _highlightOutlineMaterial;
    private BsmLevelData? _namedCacheLevel;

    public int DirectVramDxtCount { get; private set; }
    public int CpuFallbackTextureCount { get; private set; }

    public GodotMaterialFactory()
    {
        _pbrOpaque = GD.Load<Shader>("res://shaders/PbrOpaque.gdshader");
        _pbrOpaque2S = GD.Load<Shader>("res://shaders/PbrOpaque2S.gdshader");
        _pbrCutout = GD.Load<Shader>("res://shaders/PbrCutout.gdshader");
        _pbrTransparent = GD.Load<Shader>("res://shaders/PbrTransparent.gdshader");
        _pbrTransparent2S = GD.Load<Shader>("res://shaders/PbrTransparent2S.gdshader");
        _pbrAdditive = GD.Load<Shader>("res://shaders/PbrAdditive.gdshader");
        _modulate = GD.Load<Shader>("res://shaders/Modulate.gdshader");
        _waterShader = GD.Load<Shader>("res://shaders/Water.gdshader");
        _oceanSurfaceShader = GD.Load<Shader>("res://shaders/OceanSurface.gdshader");
        _beamShader = GD.Load<Shader>("res://shaders/LightBeam.gdshader");
        _refractionShader = GD.Load<Shader>("res://shaders/Refraction.gdshader");
        _highlightOutlineShader = GD.Load<Shader>("res://shaders/HighlightOutline.gdshader");
        _projector35mmShader = GD.Load<Shader>("res://shaders/Projector35mm.gdshader");
    }

    public static bool IsHiddenEditorMaterial(ResolvedMaterial m) =>
        m.FullName.StartsWith("Editor_res.", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.StartsWith("Engine_res.", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.Contains("UtilityTexture", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.Contains("PortalBrush", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.Contains("ZoningOnly", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.Contains("FakeBackdrop", StringComparison.OrdinalIgnoreCase) ||
        m.FullName.Contains("AntiPortal", StringComparison.OrdinalIgnoreCase);

    public Material GetOrCreate(int materialRef, BsmLevelData level, bool forceTwoSided = false) =>
        GetOrCreate(materialRef, (ILevelMaterialAssets)level, forceTwoSided);

    internal Material GetOrCreate(int materialRef, ILevelMaterialAssets level, bool forceTwoSided = false)
    {
        var key = (materialRef, forceTwoSided);
        if (_materialCache.TryGetValue(key, out var cached))
            return cached;

        if (!level.Materials.TryGetValue(materialRef, out var resolved))
        {
            var fallback = new ShaderMaterial { Shader = forceTwoSided ? _pbrOpaque2S : _pbrOpaque };
            fallback.SetShaderParameter("diffuse_color", new Color(0.45f, 0.48f, 0.52f, 1f));
            fallback.SetShaderParameter("base_roughness", 0.80f);
            return _materialCache[key] = fallback;
        }

        if (forceTwoSided && !resolved.TwoSided)
            resolved = resolved with { TwoSided = true };
        if (level is RemasteredSceneryOverlay && resolved.BlendMode == MaterialBlendMode.Translucent)
            resolved = AsAdditiveTranslucent(resolved);

        Material created = resolved.ShaderKind switch
        {
            MaterialShaderKind.Fluid => BuildWaterMaterial(resolved, level),
            MaterialShaderKind.LightBeam => BuildBeamMaterial(resolved, level),
            _ when resolved.DistortionStrength > 0.5f && resolved.AlbedoTextureRef == 0 => BuildRefractionMaterial(resolved, level),
            _ => BuildPbrMaterial(resolved, level)
        };

        return _materialCache[key] = created;
    }

    public static Material CloneForDynamicLightBinding(Material source)
    {
        if (source is ShaderMaterial shaderMat)
            return (ShaderMaterial)shaderMat.Duplicate(false);
        return (Material)source.Duplicate(false);
    }

    public ShaderMaterial CreateHighlightOutlineMaterial()
    {
        if (_highlightOutlineMaterial is not null && GodotObject.IsInstanceValid(_highlightOutlineMaterial))
            return _highlightOutlineMaterial;

        var mat = new ShaderMaterial { Shader = _highlightOutlineShader };
        mat.SetShaderParameter("outline_color", new Color(1.0f, 0.82f, 0.38f, 1.0f));
        mat.SetShaderParameter("highlight_intensity", 1.0f);
        mat.SetShaderParameter("rim_power", 2.6f);
        return _highlightOutlineMaterial = mat;
    }

    public ShaderMaterial CreateProjector35mmMaterial()
    {
        var mat = new ShaderMaterial { Shader = _projector35mmShader };
        mat.SetShaderParameter("has_slide_tex", false);
        mat.SetShaderParameter("has_mask_tex", false);
        mat.SetShaderParameter("lamp_on", 0f);
        mat.SetShaderParameter("shutter_open", 0f);
        mat.SetShaderParameter("flash_white", 0f);
        mat.SetShaderParameter("time_sec", 0f);
        mat.SetShaderParameter("invert_v", false);
        return mat;
    }

    public ImageTexture? GetOrResolveEmissiveMaskByMaterialName(string materialName, BsmLevelData level)
    {
        if (string.IsNullOrWhiteSpace(materialName) || level is null)
            return null;

        string normalized = NormalizeObjectLookupName(materialName);
        if (normalized.Length == 0)
            return null;
        string leaf = ExtractLeafName(normalized);

        foreach (var mat in level.Materials.Values)
        {
            if (mat.EmissiveMaskRef > 0 &&
                (string.Equals(mat.FullName, normalized, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(ExtractLeafName(mat.FullName), leaf, StringComparison.OrdinalIgnoreCase)))
            {
                return GetTexture(mat.EmissiveMaskRef, level);
            }
        }
        return null;
    }

    public ImageTexture? GetOrResolveTextureByName(string materialOrTextureName, BsmLevelData level)
    {
        if (string.IsNullOrWhiteSpace(materialOrTextureName) || level is null)
            return null;

        if (!ReferenceEquals(_namedCacheLevel, level))
        {
            _namedTextureRefCache.Clear();
            _namedCacheLevel = level;
        }

        string normalized = NormalizeObjectLookupName(materialOrTextureName);
        if (normalized.Length == 0)
            return null;

        if (_namedTextureRefCache.TryGetValue(normalized, out int cachedTexRef))
            return cachedTexRef > 0 ? GetTexture(cachedTexRef, level) : null;

        int resolvedTexRef = FindTextureRefByName(normalized, level);
        _namedTextureRefCache[normalized] = resolvedTexRef;
        return resolvedTexRef > 0 ? GetTexture(resolvedTexRef, level) : null;
    }

    private static int FindTextureRefByName(string normalized, BsmLevelData level)
    {
        string leaf = ExtractLeafName(normalized);

        // 1) Exact FullName match in decoded textures
        foreach (var (texRef, tex) in level.Textures)
        {
            if (string.Equals(tex.FullName, normalized, StringComparison.OrdinalIgnoreCase))
                return texRef;
        }

        // 2) Exact FullName match in resolved materials
        foreach (var mat in level.Materials.Values)
        {
            if (!string.Equals(mat.FullName, normalized, StringComparison.OrdinalIgnoreCase))
                continue;
            int matTex = PickMaterialTextureRef(mat);
            if (matTex > 0)
                return matTex;
        }

        // 3) Leaf name match in decoded textures
        foreach (var (texRef, tex) in level.Textures)
        {
            if (string.Equals(ExtractLeafName(tex.FullName), leaf, StringComparison.OrdinalIgnoreCase))
                return texRef;
        }

        // 4) Leaf name match in resolved materials
        foreach (var mat in level.Materials.Values)
        {
            if (!string.Equals(ExtractLeafName(mat.FullName), leaf, StringComparison.OrdinalIgnoreCase))
                continue;
            int matTex = PickMaterialTextureRef(mat);
            if (matTex > 0)
                return matTex;
        }

        return 0;
    }

    private static int PickMaterialTextureRef(ResolvedMaterial m)
    {
        if (m.AlbedoTextureRef > 0) return m.AlbedoTextureRef;
        if (m.EmissionTextureRef > 0) return m.EmissionTextureRef;
        if (m.OpacityTextureRef > 0) return m.OpacityTextureRef;
        return 0;
    }

    private static string NormalizeObjectLookupName(string raw)
    {
        string trimmed = raw.Trim();
        int quoteStart = trimmed.IndexOf('\'');
        if (quoteStart >= 0)
        {
            int quoteEnd = trimmed.LastIndexOf('\'');
            if (quoteEnd > quoteStart + 1)
                trimmed = trimmed[(quoteStart + 1)..quoteEnd].Trim();
        }
        return trimmed;
    }

    private static string ExtractLeafName(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot >= 0 && dot + 1 < name.Length ? name[(dot + 1)..] : name;
    }

    internal Material GetFirstPersonEffect(int materialRef, BsmLevelData level, MaterialBlendMode? emitterBlend)
    {
        if (!level.Materials.TryGetValue(materialRef, out var source))
            return GetOrCreate(materialRef, level, forceTwoSided: true);

        var blend = emitterBlend ?? source.BlendMode;
        var key = (materialRef, blend);
        if (_firstPersonEffectMaterials.TryGetValue(key, out var cached)) return cached;

        // Translucent first-person emitters accumulate light over the scene. The native
        // unlit shaders can use an emission texture without a diffuse input.
        var display = source with { BlendMode = blend, TwoSided = true };
        if (blend == MaterialBlendMode.Translucent)
            display = AsAdditiveTranslucent(display);
        var material = BuildPbrMaterial(display, level, isFirstPersonEffect: true);
        material.ResourceName = source.FullName;
        return _firstPersonEffectMaterials[key] = material;
    }

    private static ResolvedMaterial AsAdditiveTranslucent(ResolvedMaterial source) => source with
    {
        BlendMode = MaterialBlendMode.Additive,
        AlbedoTextureRef = source.AlbedoTextureRef != 0 ? source.AlbedoTextureRef : source.EmissionTextureRef,
        OpacityTextureRef = source.OpacityTextureRef != 0 ? source.OpacityTextureRef : source.EmissiveMaskRef,
        OpacityChannel = source.OpacityTextureRef != 0 ? source.OpacityChannel : source.EmissiveMaskChannel
    };

    private Material BuildRefractionMaterial(ResolvedMaterial m, ILevelMaterialAssets level)
    {
        var mat = new ShaderMaterial { Shader = _refractionShader };
        var norm = GetTexture(m.NormalTextureRef, level);
        mat.SetShaderParameter("has_normal", norm is not null);
        if (norm is not null)
        {
            mat.SetShaderParameter("normal_tex", norm);
            mat.SetShaderParameter("normal_is_dxt5n", IsDxt5nTexture(m.NormalTextureRef, level));
        }
        var op = GetTexture(m.OpacityTextureRef, level);
        mat.SetShaderParameter("has_opacity", op is not null);
        if (op is not null)
        {
            mat.SetShaderParameter("opacity_tex", op);
            mat.SetShaderParameter("opacity_ch", m.OpacityChannel);
        }
        mat.SetShaderParameter("distortion_scale", Math.Clamp(m.DistortionStrength / 255f * 0.016f, 0.004f, 0.020f));
        return mat;
    }

    private Material BuildWaterMaterial(ResolvedMaterial m, ILevelMaterialAssets level)
    {
        var norm = GetTexture(m.NormalTextureRef, level);
        var pan = m.DiffuseUvAnimator is { } anim
            ? new Vector2(anim.UPan, anim.VPan)
            : Vector2.Zero;

        // 1) Opaque dark reflective ocean surface (e.g. OilyOcean_Shader / Ocean_Cube):
        //    no albedo or opacity mask, dark authored DiffuseColor, animated wave normals ->
        //    opaque depth draw conceals sunken submerged props and enables real Forward+ SSR reflections.
        bool isOpaqueDarkOcean =
            m.AlbedoTextureRef == 0 &&
            m.OpacityTextureRef == 0 &&
            m.NormalTextureRef > 0 &&
            m.DiffuseColor.R < 32 &&
            m.DiffuseColor.G < 32 &&
            m.DiffuseColor.B < 32;
        if (isOpaqueDarkOcean)
        {
            var oceanMat = new ShaderMaterial { Shader = _oceanSurfaceShader };
            oceanMat.SetShaderParameter("has_normal", norm is not null);
            if (norm is not null)
            {
                oceanMat.SetShaderParameter("normal_tex", norm);
                oceanMat.SetShaderParameter("normal_is_dxt5n", IsDxt5nTexture(m.NormalTextureRef, level));
            }
            var spec = GetTexture(m.SpecularTextureRef, level);
            oceanMat.SetShaderParameter("has_spec", spec is not null);
            if (spec is not null) oceanMat.SetShaderParameter("spec_tex", spec);
            if (pan.LengthSquared() > 1e-6f)
                oceanMat.SetShaderParameter("uv_pan_speed", pan);
            return oceanMat;
        }

        var mat = new ShaderMaterial { Shader = _waterShader };
        mat.SetShaderParameter("has_normal", norm is not null);
        if (norm is not null)
        {
            mat.SetShaderParameter("normal_tex", norm);
            mat.SetShaderParameter("normal_is_dxt5n", IsDxt5nTexture(m.NormalTextureRef, level));
        }
        if (pan.LengthSquared() > 1e-6f)
            mat.SetShaderParameter("uv_pan_speed", pan);

        // 2) Underwater surface underside (e.g. OceanUnderwater_Shader):
        //    no albedo/opacity mask, specular map present, mid-gray DiffuseColor ->
        //    Snell's window wavy refractive ocean ceiling from beneath the water.
        bool isUnderwaterUnderside =
            m.AlbedoTextureRef == 0 &&
            m.OpacityTextureRef == 0 &&
            m.SpecularTextureRef > 0 &&
            m.DiffuseColor.R >= 64;
        if (isUnderwaterUnderside)
        {
            mat.RenderPriority = 2;
            mat.SetShaderParameter("is_underwater_underside", true);
            mat.SetShaderParameter("water_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf, Math.Clamp(m.Opacity, 0.65f, 0.96f)));
            return mat;
        }

        // 3) Textured swirling foam / bubble / cascade fluids (e.g. BubblesIntro_Shader, WindowSpew, StairPour)
        //    and opacity-masked floor puddles/sheets (e.g. RoundPuddleCalm, FloorFlowA).
        var alb = GetTexture(m.AlbedoTextureRef, level);
        var op = GetTexture(m.OpacityTextureRef, level);
        mat.SetShaderParameter("has_albedo", alb is not null);
        if (alb is not null) mat.SetShaderParameter("albedo_tex", alb);
        mat.SetShaderParameter("has_opacity", op is not null);
        if (op is not null)
        {
            mat.SetShaderParameter("opacity_tex", op);
            mat.SetShaderParameter("opacity_ch", m.OpacityChannel);
        }
        bool isTexturedFoam = alb is not null && op is not null;
        if (isTexturedFoam)
            mat.RenderPriority = 3;
        mat.SetShaderParameter("is_textured_foam", isTexturedFoam);
        mat.SetShaderParameter("water_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf, Math.Clamp(m.Opacity, 0.55f, 0.92f)));
        return mat;
    }

    private Material BuildBeamMaterial(ResolvedMaterial m, ILevelMaterialAssets level)
    {
        var mat = new ShaderMaterial { Shader = _beamShader };
        var tex = GetTexture(m.AlbedoTextureRef, level);
        mat.SetShaderParameter("has_beam_tex", tex is not null);
        if (tex is not null) mat.SetShaderParameter("beam_tex", tex);

        var dustTex = GetTexture(m.DustTextureRef, level);
        mat.SetShaderParameter("has_dust_tex", dustTex is not null);
        if (dustTex is not null) mat.SetShaderParameter("dust_tex", dustTex);

        bool isConeBeam = m.DustTextureRef == 0 && m.NearClipFadeDistance > 0f &&
                          m.BackFadeDistance > 0f && m.BackFadeDistance <= 500f;
        bool hasAnimator = m.EmissiveUvAnimator is not null || m.DiffuseUvAnimator is not null;
        bool isStaticCard = !isConeBeam && m.DustTextureRef == 0 && !hasAnimator &&
                            (m.BackFadeDistance <= 0f || m.BackFadeDistance > 500f);

        mat.SetShaderParameter("is_cone_beam", isConeBeam);
        mat.SetShaderParameter("is_static_card", isStaticCard);
        if (m.BackFadeDistance > 0f)
            mat.SetShaderParameter("soft_depth", Math.Clamp(m.BackFadeDistance * 0.01f, 0.35f, 4.0f));
        if (m.NearClipFadeDistance > 0f)
            mat.SetShaderParameter("near_clip_fade", Math.Clamp(m.NearClipFadeDistance * 0.01f, 0f, 16.0f));

        mat.SetShaderParameter("beam_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf, 1f));
        float beamEnergy = isConeBeam
            ? Math.Clamp(m.EmissiveBrightness * 0.55f, 0.28f, 0.65f)
            : (m.EmissiveBrightness <= 0.85f
                ? Math.Clamp(m.EmissiveBrightness * 0.48f, 0.14f, 0.58f)
                : (m.EmissiveBrightness <= 1.5f
                    ? Math.Clamp(0.68f + (m.EmissiveBrightness - 0.85f) * 0.40f, 0.68f, 0.80f)
                    : (m.EmissiveBrightness >= 2.5f
                        ? Math.Clamp(0.28f + MathF.Log2(m.EmissiveBrightness) * 0.040f, 0.28f, 0.39f)
                        : Math.Clamp(0.58f + (m.EmissiveBrightness - 1.5f) * 0.08f, 0.58f, 0.66f))));
        mat.SetShaderParameter("beam_energy", beamEnergy);
        ApplyMaterialAnimators(mat, m, preferEmissiveAnimator: true);
        return mat;
    }

    private Material BuildPbrMaterial(ResolvedMaterial m, ILevelMaterialAssets level, bool isFirstPersonEffect = false)
    {
        bool isRemasteredOverlay = level is RemasteredSceneryOverlay;
        bool isGlass = m.ShaderKind == MaterialShaderKind.Glass ||
                       (m.BlendMode == MaterialBlendMode.Transparent &&
                        m.SurfaceType is "ThickGlass" or "ThinGlass" or "ExteriorGlass" or "Glass");

        if (m.BlendMode == MaterialBlendMode.Modulate)
        {
            var modulate = new ShaderMaterial { Shader = _modulate };
            var texture = GetTexture(m.AlbedoTextureRef, level);
            modulate.SetShaderParameter("missing_albedo", m.AlbedoTextureRef > 0 && texture is null);
            if (texture is not null) modulate.SetShaderParameter("albedo_tex", texture);
            modulate.SetShaderParameter("diffuse_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf));
            modulate.SetShaderParameter("two_sided", m.TwoSided);
            return modulate;
        }

        if (m.BlendMode == MaterialBlendMode.Additive)
        {
            var addMat = new ShaderMaterial { Shader = _pbrAdditive };
            var alb = GetTexture(m.AlbedoTextureRef, level);
            addMat.SetShaderParameter("has_albedo", alb is not null);
            if (alb is not null) addMat.SetShaderParameter("albedo_tex", alb);
            var op = GetTexture(m.OpacityTextureRef, level);
            addMat.SetShaderParameter("has_opacity", op is not null);
            if (op is not null)
            {
                addMat.SetShaderParameter("opacity_tex", op);
                addMat.SetShaderParameter("opacity_ch", m.OpacityChannel);
            }
            float maxEnergy = isFirstPersonEffect ? 1.85f : 4.0f;
            if (isRemasteredOverlay && m.EmissionTextureRef > 0 && m.EmissiveBrightness > 0.01f)
            {
                var emParams = DeepSea.Core.Ue2PbrMaterialRules.ComputeEmissiveParameters(
                    m.EmissiveColor, m.EmissiveBrightness, m.EmissiveMaskRef > 0, isMaskedColorEmission: false);
                addMat.SetShaderParameter("diffuse_color", new Color(emParams.ColorR, emParams.ColorG, emParams.ColorB, 1f));
                addMat.SetShaderParameter("energy", Math.Clamp(emParams.Energy, 0.12f, maxEnergy));
            }
            else
            {
                addMat.SetShaderParameter("diffuse_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf, 1f));
                addMat.SetShaderParameter("energy", Math.Clamp(m.EmissiveBrightness > 0 ? m.EmissiveBrightness * 0.45f : 0.45f, 0.12f, maxEnergy));
            }
            addMat.SetShaderParameter("compress_hdr", !isFirstPersonEffect);
            ApplyMaterialAnimators(addMat, m, preferEmissiveAnimator: true, isAdditive: true, isRemasteredOverlay: isRemasteredOverlay);
            return addMat;
        }

        // Opaque-backed emissive neon signs authored with BlendMode.Transparent (e.g. NeonA_New)
        // must write to the depth buffer so additive LightBeams behind the sign never bleed through.
        bool isOpaqueBackedEmissiveSign = !isGlass &&
                                          m.BlendMode == MaterialBlendMode.Transparent &&
                                          m.EmissionTextureRef > 0 &&
                                          m.EmissiveBrightness >= 2.0f;

        Shader shader = m.BlendMode switch
        {
            MaterialBlendMode.Cutout => _pbrCutout,
            MaterialBlendMode.Transparent when isOpaqueBackedEmissiveSign => _pbrCutout,
            MaterialBlendMode.Transparent => m.TwoSided ? _pbrTransparent2S : _pbrTransparent,
            _ when isGlass => m.TwoSided ? _pbrTransparent2S : _pbrTransparent,
            _ when m.TwoSided => _pbrOpaque2S,
            _ => _pbrOpaque
        };

        var mat = new ShaderMaterial { Shader = shader };
        if (isOpaqueBackedEmissiveSign)
            mat.SetShaderParameter("alpha_scissor", 0.06f);
        mat.SetShaderParameter("diffuse_color", new Color(m.DiffuseColor.Rf, m.DiffuseColor.Gf, m.DiffuseColor.Bf, 1f));

        if (GetTexture(m.AlbedoTextureRef, level) is { } albedo)
        {
            mat.SetShaderParameter("has_albedo", true);
            mat.SetShaderParameter("albedo_tex", albedo);
        }

        if (GetTexture(m.NormalTextureRef, level) is { } normal)
        {
            mat.SetShaderParameter("has_normal", true);
            mat.SetShaderParameter("normal_tex", normal);
            mat.SetShaderParameter("normal_is_dxt5n", IsDxt5nTexture(m.NormalTextureRef, level));
        }

        bool hasBoundSpecMask = false;
        if (!IsDxt5nTexture(m.SpecularMaskRef, level) && GetTexture(m.SpecularMaskRef, level) is { } specMask)
        {
            mat.SetShaderParameter("has_spec_mask", true);
            mat.SetShaderParameter("spec_mask_tex", specMask);
            mat.SetShaderParameter("spec_mask_ch", ResolveMaskChannel(m.SpecularMaskRef, m.SpecularMaskChannel, m.NormalTextureRef, level));
            hasBoundSpecMask = true;
        }
        else if (!IsDxt5nTexture(m.SpecularTextureRef, level) && GetTexture(m.SpecularTextureRef, level) is { } specTex)
        {
            // UE2.5 materials can store specular intensity in SpecularColorMap.
            // Bind it with channel = -1 (luminance) so matte cloth/skin stays matte while buckles/highlights stay crisp!
            mat.SetShaderParameter("has_spec_mask", true);
            mat.SetShaderParameter("spec_mask_tex", specTex);
            mat.SetShaderParameter("spec_mask_ch", -1);
            hasBoundSpecMask = true;
        }

        if (!IsDxt5nTexture(m.GlossMaskRef, level) && GetTexture(m.GlossMaskRef, level) is { } glossMask)
        {
            mat.SetShaderParameter("has_gloss_mask", true);
            mat.SetShaderParameter("gloss_mask_tex", glossMask);
            mat.SetShaderParameter("gloss_mask_ch", ResolveMaskChannel(m.GlossMaskRef, m.GlossMaskChannel, m.NormalTextureRef, level));
        }

        if (shader == _pbrOpaque || shader == _pbrOpaque2S || shader == _pbrCutout)
        {
            mat.SetShaderParameter("glossiness", Math.Clamp(m.Glossiness, 1f, 512f));
        }

        if ((shader == _pbrOpaque || shader == _pbrOpaque2S) &&
            DeepSea.Core.Ue2PbrMaterialRules.HasDistinctSpecularColorMap(
                m.SpecularTextureRef, m.AlbedoTextureRef, m.NormalTextureRef, IsDxt5nTexture(m.SpecularTextureRef, level)) &&
            GetTexture(m.SpecularTextureRef, level) is { } specColorTex)
        {
            mat.SetShaderParameter("has_spec_color_map", true);
            mat.SetShaderParameter("spec_color_tex", specColorTex);
        }

        // Convert BioShock UE2.5 Glossiness + SpecularBrightness into physically-grounded PBR Roughness, Metallic & Specular.
        // Weight gloss by SpecularBrightness so matte surfaces with leftover Phong gloss (e.g. Burgandy_Carpet specBr=0.05) stay matte!
        float specFactor = Math.Clamp(m.SpecularBrightness / 2.5f, 0f, 1f);
        float glossNorm = Math.Clamp((float)Math.Log2(Math.Max(2f, m.Glossiness)) / 8.0f, 0f, 1f) * MathF.Sqrt(specFactor);
        float roughness = Math.Clamp(0.94f - glossNorm * 0.56f - specFactor * 0.10f, 0.24f, 0.96f);

        string leafName = ExtractLeafName(m.FullName);
        bool isMetalSurfaceType = m.SurfaceType is "ThickMetal" or "ThinMetal" or "ElectricalMetal" or "Metal";
        bool isStoneSurfaceType = m.SurfaceType is "Stone" or "Concrete";
        bool looksStatueOrDecorativeMetal = ContainsAny(leafName, "bust", "statue", "plaque", "medallion", "trophy");
        bool looksCharacterOrSkin = !isMetalSurfaceType && !looksStatueOrDecorativeMetal &&
                                    (m.ShaderKind == MaterialShaderKind.Facing ||
                                     ContainsAny(leafName, "agg_", "aggressor", "toasty", "rosebud", "ladysmith",
                                         "babyjane", "thug", "splicer", "gatherer", "cohen", "steinman", "atlas",
                                         "ryan", "skin", "face", "hair", "hand", "human", "corpse", "body"));
        bool looksExplicitNonMetal = ContainsAny(leafName, "travertine", "granite", "marble", "stone", "slate",
                                         "concrete", "plaster", "stucco", "brick", "carpet", "rug", "cloth",
                                         "fabric", "wood", "mahogany", "oak", "paper", "cardboard", "wall_",
                                         "bench", "seat", "cushion", "interior");
        bool hasSpecDetail = m.SpecularBrightness >= 1.5f || m.SpecularTextureRef > 0 || m.SpecularMaskRef > 0;
        bool looksMatteTextileOrStone = ContainsAny(leafName, "carpet", "rug", "cloth", "fabric", "velvet",
                                            "curtain", "drape", "paper", "poster", "cardboard", "book", "wood",
                                            "mahogany", "oak", "plaster", "stucco", "brick", "dirt", "rubble", "debris",
                                            "leather", "luggage", "suitcase", "couch", "sofa", "chair", "bench", "bed",
                                            "towel", "pillow", "mattress", "canvas", "chalk", "wall_") ||
                                        (ContainsAny(leafName, "concrete") && !hasSpecDetail);
        bool looksRoughMasonryOrConcrete = ContainsAny(leafName, "masonry", "scumble", "heavygranite", "granitebrick",
                                               "granite", "travertine", "slate", "stone", "concrete") &&
                                           !ContainsAny(leafName, "polished", "wet", "marble", "tile", "porcelain", "ceramic");
        bool isClothSurfaceType = m.SurfaceType is "ThickCloth" or "ThinCloth" or "Carpet";
        bool looksWetOrPolishedStone = !isClothSurfaceType &&
                                       (ContainsAny(leafName, "marble", "tile", "porcelain", "ceramic", "wet", "polished") ||
                                        (isStoneSurfaceType && hasSpecDetail && !looksRoughMasonryOrConcrete));
        bool looksWetCloth = isClothSurfaceType && ContainsAny(leafName, "wet");
        bool looksMetallic = !looksCharacterOrSkin && !looksMatteTextileOrStone &&
                             ((isMetalSurfaceType && !looksExplicitNonMetal) ||
                              looksStatueOrDecorativeMetal ||
                              ContainsAny(leafName, "metal", "brass", "gold", "chrome", "steel", "pipe",
                                  "iron", "copper", "bronze", "bathysphere", "bouncer", "drill", "wrench",
                                  "pistol", "gunmetal", "shutter", "elevator", "grate", "grille", "railing", "gear"));
        bool isArchitecturalStoneOrTile = isStoneSurfaceType || looksWetOrPolishedStone || looksRoughMasonryOrConcrete ||
                                          ContainsAny(leafName, "marble", "tile", "stone", "granite", "travertine", "brick", "concrete");
        var subsurface = DeepSea.Core.Ue2PbrMaterialRules.ComputeSubsurfaceParameters(
            m.SubsurfaceTextureRef, m.SubsurfaceColor, isArchitecturalStoneOrTile);
        bool looksWetSeaFauna = !looksCharacterOrSkin && !looksMetallic && !looksWetCloth &&
                                DeepSea.Core.Ue2PbrMaterialRules.IsWetSeaFaunaMaterial(
                                    m.FullName, subsurface.Enabled, isArchitecturalStoneOrTile || looksMatteTextileOrStone);

        if (isGlass)
        {
            bool selfChannelGlassMask = m.OpacityTextureRef > 0 &&
                                        m.OpacityTextureRef == m.AlbedoTextureRef &&
                                        m.OpacityChannel != 0;
            var glass = DeepSea.Core.Ue2PbrMaterialRules.ComputeGlassParameters(m.DistortionStrength, selfChannelGlassMask);
            mat.SetShaderParameter("base_roughness", glass.Roughness);
            mat.SetShaderParameter("base_metallic", glass.Metallic);
            mat.SetShaderParameter("base_specular", glass.Specular);
            mat.SetShaderParameter("opacity_scale", glass.OpacityScale);
            mat.SetShaderParameter("glass_fresnel", glass.Fresnel);
            mat.SetShaderParameter("glass_grime_power", glass.GrimePower);
            mat.SetShaderParameter("glass_backlight", glass.Backlight);
            mat.SetShaderParameter("glass_tint", new Vector3(glass.TintR, glass.TintG, glass.TintB));
        }
        else if (looksWetCloth)
        {
            // Waterlogged cloth/leather debris (e.g. Debris_Luggage*_Wet with high legacy Phong
            // specBr=20, gloss=512) retains subtle damp sheen without turning into glowing plastic.
            mat.SetShaderParameter("base_roughness", 0.78f);
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", 0.12f);
        }
        else if (looksMatteTextileOrStone && !looksWetOrPolishedStone)
        {
            mat.SetShaderParameter("base_roughness", Math.Clamp(MathF.Max(roughness, 0.85f), 0.85f, 0.96f));
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", Math.Clamp(0.06f + specFactor * 0.14f, 0.06f, 0.22f));
        }
        else if (looksCharacterOrSkin)
        {
            // Characters: weathered skin & cloth stay soft satin/matte; spec maps highlight buckles/blood without plastic sheen.
            mat.SetShaderParameter("base_roughness", Math.Clamp(0.86f - glossNorm * 0.22f, 0.64f, 0.90f));
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", Math.Clamp(0.16f + specFactor * 0.20f, 0.14f, 0.36f));
        }
        else if (looksMetallic)
        {
            // Keep weathered UE2-to-PBR metals moderate in metallic response when no baked
            // environment reflection probes exist so dark interiors and shafts retain diffuse detail.
            // High-gloss colored-specular metals (e.g. gold/bronze embossed doors with SpecularColor
            // tint, SpecularBrightness >= 5, Glossiness >= 64) use decorative brass/bronze tuning.
            var scMetal = m.SpecularColor;
            float metalSpecSpread = MathF.Max(
                MathF.Abs(scMetal.Rf - scMetal.Gf),
                MathF.Max(MathF.Abs(scMetal.Gf - scMetal.Bf), MathF.Abs(scMetal.Rf - scMetal.Bf)));
            bool highGlossTintedMetal = isMetalSurfaceType && m.SpecularBrightness >= 5.0f &&
                                        m.Glossiness >= 64f && metalSpecSpread > 0.15f;
            bool decorativeMetal = looksStatueOrDecorativeMetal ||
                                   highGlossTintedMetal ||
                                   ContainsAny(leafName, "brass", "bronze", "gold", "chrome", "lamp");
            float metalBase = highGlossTintedMetal ? 0.46f : (decorativeMetal ? 0.42f : 0.28f);
            mat.SetShaderParameter("base_roughness", Math.Clamp(roughness * (highGlossTintedMetal ? 0.58f : 0.68f), 0.22f, 0.52f));
            mat.SetShaderParameter("base_metallic", metalBase);
            mat.SetShaderParameter("base_specular", Math.Clamp((highGlossTintedMetal ? 0.48f : 0.42f) + specFactor * 0.18f, 0.40f, 0.64f));
        }
        else if (looksWetOrPolishedStone)
        {
            mat.SetShaderParameter("base_roughness", Math.Clamp(roughness * 0.84f, 0.34f, 0.66f));
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", Math.Clamp(0.24f + specFactor * 0.20f, 0.22f, 0.44f));
        }
        else if (looksRoughMasonryOrConcrete)
        {
            // Keep architectural stone/granite masonry blocks subtly satin-matte so nearby point
            // lights do not stamp mirror-like circular specular glare hotspots onto stone walls.
            mat.SetShaderParameter("base_roughness", Math.Clamp(0.62f + (1f - glossNorm) * 0.24f, 0.60f, 0.86f));
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", Math.Clamp(0.14f + specFactor * 0.14f, 0.12f, 0.28f));
        }
        else if (looksWetSeaFauna)
        {
            var fauna = DeepSea.Core.Ue2PbrMaterialRules.ComputeWetSeaFaunaSurface(m.Glossiness, m.SpecularBrightness);
            mat.SetShaderParameter("base_roughness", fauna.Roughness);
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", fauna.Specular);
        }
        else
        {
            // Generic dielectric architecture/props: never metallic unless explicitly metal!
            mat.SetShaderParameter("base_roughness", Math.Clamp(roughness, 0.52f, 0.95f));
            mat.SetShaderParameter("base_metallic", 0.0f);
            mat.SetShaderParameter("base_specular", Math.Clamp(0.12f + specFactor * 0.28f, 0.10f, 0.42f));
        }

        if (!isGlass && !isOpaqueBackedEmissiveSign && m.BlendMode == MaterialBlendMode.Transparent)
            mat.SetShaderParameter("opacity_scale", Math.Clamp(m.Opacity, 0.25f, 0.92f));

        if (m.BlendMode is MaterialBlendMode.Cutout or MaterialBlendMode.Transparent || isGlass)
        {
            if (GetTexture(m.OpacityTextureRef, level) is { } opTex)
            {
                mat.SetShaderParameter("has_opacity", true);
                mat.SetShaderParameter("opacity_tex", opTex);
                mat.SetShaderParameter("opacity_ch", m.OpacityChannel);
            }
        }

        // Exact masked emission: never light up entire pillars/frames when EmissiveMask selects only a tiny sconce!
        bool boundEmissiveMask = false;
        bool maskedColorEmission = m.HasFacingColorEmission && m.EmissiveMaskRef > 0;
        bool windowColorEmission = isGlass && m.HasWindowColorEmission && m.EmissiveMaskRef > 0;
        if ((m.EmissionTextureRef > 0 || maskedColorEmission || windowColorEmission) && m.EmissiveBrightness > 0.01f)
        {
            var emTex = (maskedColorEmission || windowColorEmission) ? GetEmissionWhite() : GetTexture(m.EmissionTextureRef, level);
            var emMask = m.EmissiveMaskRef > 0 ? GetTexture(m.EmissiveMaskRef, level) : null;
            bool maskMissing = m.EmissiveMaskRef > 0 && emMask is null;

            if (emTex is not null && !maskMissing)
            {
                bool hasDedicatedEmissionMap = m.EmissionTextureRef > 0 && m.EmissionTextureRef != m.AlbedoTextureRef;
                Color emissiveColor;
                float emissiveEnergy;
                if (windowColorEmission)
                {
                    // Architectural frosted WindowShader materials (e.g. TunnelGlassDist_Shader) author a
                    // dark sRGB EmissiveColor + EmissiveMask to provide subtle backlit seafoam-teal glow.
                    float r = Math.Clamp(m.EmissiveColor.Rf, 0f, 1f);
                    float g = Math.Clamp(m.EmissiveColor.Gf, 0f, 1f);
                    float b = Math.Clamp(m.EmissiveColor.Bf, 0f, 1f);
                    float peak = MathF.Max(0.01f, MathF.Max(r, MathF.Max(g, b)));
                    emissiveColor = new Color(r / peak, g / peak, b / peak, 1f);
                    emissiveEnergy = Math.Clamp(peak * m.EmissiveBrightness * 1.45f, 0.12f, 0.42f);
                }
                else
                {
                    var emParams = DeepSea.Core.Ue2PbrMaterialRules.ComputeEmissiveParameters(
                        m.EmissiveColor, m.EmissiveBrightness, emMask is not null || hasDedicatedEmissionMap, maskedColorEmission);
                    emissiveColor = new Color(emParams.ColorR, emParams.ColorG, emParams.ColorB, 1f);
                    emissiveEnergy = emParams.Energy;
                }

                mat.SetShaderParameter("has_emissive", true);
                mat.SetShaderParameter("emissive_tex", emTex);
                mat.SetShaderParameter("emissive_color", emissiveColor);
                mat.SetShaderParameter("emissive_energy", emissiveEnergy);
                if (maskedColorEmission) mat.SetMeta(FacingColorEmissionMeta, true);
                if (emMask is not null)
                {
                    mat.SetShaderParameter("has_emissive_mask", true);
                    mat.SetShaderParameter("emissive_mask_tex", emMask);
                    mat.SetShaderParameter("emissive_mask_ch", ResolveEmissiveMaskChannel(m, level));
                    boundEmissiveMask = true;
                }
            }
        }

        if (!boundEmissiveMask && m.EmissiveMaskRef > 0 && (shader == _pbrOpaque || shader == _pbrOpaque2S) &&
            GetTexture(m.EmissiveMaskRef, level) is { } dynamicEmMask)
        {
            mat.SetShaderParameter("has_emissive_mask", true);
            mat.SetShaderParameter("emissive_mask_tex", dynamicEmMask);
            mat.SetShaderParameter("emissive_mask_ch", ResolveEmissiveMaskChannel(m, level));
        }

        // FacingShader grazing-angle Fresnel rim highlight — keep subtle so skin/cloth doesn't look like shiny latex!
        if (m.RimTextureRef > 0 && m.RimBrightness > 0.001f &&
            (shader == _pbrOpaque || shader == _pbrOpaque2S || shader == _pbrCutout))
        {
            if (GetTexture(m.RimTextureRef, level) is { } rimTex)
            {
                mat.SetShaderParameter("has_rim", true);
                mat.SetShaderParameter("rim_tex", rimTex);
                mat.SetShaderParameter("rim_energy", Math.Clamp(m.RimBrightness * 0.16f, 0.02f, 0.16f));
            }
        }

        if (shader == _pbrOpaque || shader == _pbrOpaque2S)
        {
            if (subsurface.Enabled &&
                GetTexture(m.SubsurfaceTextureRef, level) is { } sssTex)
            {
                mat.SetShaderParameter("has_subsurface", true);
                mat.SetShaderParameter("subsurface_tex", sssTex);
                mat.SetShaderParameter("subsurface_color", new Vector3(subsurface.ColorR, subsurface.ColorG, subsurface.ColorB));
                mat.SetShaderParameter("subsurface_strength", subsurface.Strength);
                if (!IsDxt5nTexture(m.SubsurfaceMaskRef, level) && GetTexture(m.SubsurfaceMaskRef, level) is { } sssMask)
                {
                    mat.SetShaderParameter("has_subsurface_mask", true);
                    mat.SetShaderParameter("subsurface_mask_tex", sssMask);
                    mat.SetShaderParameter("subsurface_mask_ch", ResolveMaskChannel(m.SubsurfaceMaskRef, m.SubsurfaceMaskChannel, m.NormalTextureRef, level));
                }
            }
            if (hasBoundSpecMask)
            {
                float maskGain = DeepSea.Core.Ue2PbrMaterialRules.ComputeSpecularMaskGain(m.SpecularBrightness);
                if (looksWetCloth)
                    maskGain = MathF.Min(maskGain, 1.15f);
                mat.SetShaderParameter("spec_mask_gain", maskGain);
            }
            // UE2 tinted SpecularColor (e.g. warm golden specular on wet shaft stone/relief metal
            // and brass medallions) tints direct specular reflection in light() without altering
            // neutral white materials.
            var sc = m.SpecularColor;
            float specTintSpread = MathF.Max(MathF.Abs(sc.Rf - sc.Gf), MathF.Max(MathF.Abs(sc.Gf - sc.Bf), MathF.Abs(sc.Rf - sc.Bf)));
            if (specTintSpread > 0.08f && m.SpecularBrightness >= 1.0f && (sc.R > 0 || sc.G > 0 || sc.B > 0))
            {
                float peak = MathF.Max(0.001f, MathF.Max(sc.Rf, MathF.Max(sc.Gf, sc.Bf)));
                mat.SetShaderParameter("specular_color_tint", new Vector3(sc.Rf / peak, sc.Gf / peak, sc.Bf / peak));
                mat.SetShaderParameter("specular_tint_strength", Math.Clamp(0.55f + specFactor * 0.38f, 0.55f, 0.93f));
                float specBoost = 1.0f + Math.Clamp(MathF.Log2(MathF.Max(1.0f, m.SpecularBrightness)) * 0.38f, 0f, 1.45f);
                mat.SetShaderParameter("specular_energy_boost", specBoost);
            }
            ApplyMaterialAnimators(mat, m, preferEmissiveAnimator: false, isAdditive: false, isRemasteredOverlay: isRemasteredOverlay);
            if (isRemasteredOverlay && shader == _pbrOpaque2S && m.ShaderKind == MaterialShaderKind.Plant &&
                m.PlantVertDisplacement > 0.01f && MathF.Abs(m.PlantTimeScale) > 0.001f)
            {
                mat.SetShaderParameter("plant_sway_amp", Math.Clamp(m.PlantVertDisplacement * UnrealCoords.UnitToMeters, 0f, 0.65f));
                mat.SetShaderParameter("plant_sway_speed", Math.Clamp(MathF.Abs(m.PlantTimeScale) * 1.25f, 0.2f, 6.0f));
            }
        }
        else if (shader == _pbrCutout)
        {
            ApplyMaterialAnimators(mat, m, preferEmissiveAnimator: false, isAdditive: false, isRemasteredOverlay: isRemasteredOverlay);
            if (isRemasteredOverlay && m.ShaderKind == MaterialShaderKind.Plant &&
                m.PlantVertDisplacement > 0.01f && MathF.Abs(m.PlantTimeScale) > 0.001f)
            {
                mat.SetShaderParameter("plant_sway_amp", Math.Clamp(m.PlantVertDisplacement * UnrealCoords.UnitToMeters, 0f, 0.65f));
                mat.SetShaderParameter("plant_sway_speed", Math.Clamp(MathF.Abs(m.PlantTimeScale) * 1.25f, 0.2f, 6.0f));
            }
        }
        else if (isRemasteredOverlay && (shader == _pbrTransparent || shader == _pbrTransparent2S))
        {
            ApplyMaterialAnimators(mat, m, preferEmissiveAnimator: true, isAdditive: false, isRemasteredOverlay: true);
        }

        return mat;
    }

    private static void ApplyMaterialAnimators(
        ShaderMaterial mat, ResolvedMaterial m, bool preferEmissiveAnimator, bool isAdditive = false, bool isRemasteredOverlay = false)
    {
        var anim = preferEmissiveAnimator
            ? (m.EmissiveUvAnimator ?? m.DiffuseUvAnimator)
            : (m.DiffuseUvAnimator ?? m.EmissiveUvAnimator);
        if (anim is not null)
        {
            if (anim.PanWaveform == 1 && anim.PanPeriodSeconds > 0.01f)
            {
                if (isRemasteredOverlay)
                {
                    mat.SetShaderParameter("uv_pan_speed", Vector2.Zero);
                    mat.SetShaderParameter("uv_pan_osc_amp", new Vector2(anim.UPan, anim.VPan));
                    mat.SetShaderParameter("uv_pan_osc_freq", 1f / anim.PanPeriodSeconds);
                }
                else
                {
                    mat.SetShaderParameter("uv_pan_speed", new Vector2(anim.UPan / anim.PanPeriodSeconds, anim.VPan / anim.PanPeriodSeconds));
                }
            }
            else
            {
                mat.SetShaderParameter("uv_pan_speed", new Vector2(anim.UPan, anim.VPan));
            }
            float oscU = anim.ScaleWaveformU > 0 ? Math.Clamp(anim.ScaleU, 0f, 2f) : 0f;
            float oscV = anim.ScaleWaveformV > 0 ? Math.Clamp(anim.ScaleV, 0f, 2f) : 0f;
            mat.SetShaderParameter("uv_scale_amp", new Vector2(oscU, oscV));
            mat.SetShaderParameter("uv_rotate_speed", anim.RotateSpeedRadPerSec);
        }

        if (m.EmissiveColorCycle is { Colors.Count: >= 2 } cycle)
        {
            var pair = DeepSea.Core.Ue2PbrMaterialRules.ComputeColorCyclePair(cycle.Colors, isAdditive);
            mat.SetShaderParameter("color_cycle_a", new Color(pair.ColorA.Rf, pair.ColorA.Gf, pair.ColorA.Bf, 1f));
            mat.SetShaderParameter("color_cycle_b", new Color(pair.ColorB.Rf, pair.ColorB.Gf, pair.ColorB.Bf, 1f));
            mat.SetShaderParameter("color_cycle_freq", 1f / Math.Max(0.05f, cycle.DurationSeconds));
        }
    }

    private ImageTexture GetEmissionWhite()
    {
        if (_emissionWhite is not null) return _emissionWhite;
        var pixel = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
        pixel.Fill(Colors.White);
        return _emissionWhite = ImageTexture.CreateFromImage(pixel);
    }

    private static int ResolveMaskChannel(int textureRef, int rawChannel, int normalTextureRef, ILevelMaterialAssets level)
    {
        PackagePixelFormat? format = level.Textures.TryGetValue(textureRef, out var tex) ? tex.Format : null;
        return DeepSea.Core.Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(textureRef, rawChannel, normalTextureRef, format);
    }

    private static int ResolveEmissiveMaskChannel(ResolvedMaterial m, ILevelMaterialAssets level)
    {
        PackagePixelFormat? format = level.Textures.TryGetValue(m.EmissiveMaskRef, out var tex) ? tex.Format : null;
        return DeepSea.Core.Ue2PbrMaterialRules.ResolveEmissiveMaskChannel(
            m.EmissiveMaskRef, m.EmissiveMaskChannel, m.EmissionTextureRef, m.AlbedoTextureRef, m.NormalTextureRef, format);
    }

    private static bool IsDxt5nTexture(int textureRef, ILevelMaterialAssets level) =>
        textureRef > 0 && level.Textures.TryGetValue(textureRef, out var tex) && tex.Format == PackagePixelFormat.Dxt5n;

    private static bool ContainsAny(string text, params string[] tokens)
    {
        foreach (string tok in tokens)
            if (text.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal ImageTexture? GetTexture(int texRef, ILevelMaterialAssets level)
    {
        if (texRef <= 0) return null;
        if (_textureCache.TryGetValue(texRef, out var cached))
            return cached;

        if (!level.Textures.TryGetValue(texRef, out var decoded))
            return _textureCache[texRef] = null;

        try
        {
            var img = CreateGodotImage(decoded);
            if (img is null) return _textureCache[texRef] = null;
            var tex = ImageTexture.CreateFromImage(img);
            return _textureCache[texRef] = tex;
        }
        catch
        {
            return _textureCache[texRef] = null;
        }
    }

    private Image? CreateGodotImage(DecodedTexture d)
    {
        byte[] data = d.Data;
        Image.Format fmt;

        switch (d.Format)
        {
            case PackagePixelFormat.Dxt1: fmt = Image.Format.Dxt1; break;
            case PackagePixelFormat.Dxt3: fmt = Image.Format.Dxt3; break;
            case PackagePixelFormat.Dxt5:
            case PackagePixelFormat.Dxt5n: fmt = Image.Format.Dxt5; break;
            case PackagePixelFormat.Rgba8:
                // UE2.5 stores BGRA8; swap B <-> R for Godot RGBA8
                var rgba = new byte[data.Length];
                for (int i = 0; i + 3 < data.Length; i += 4)
                {
                    rgba[i] = data[i + 2];
                    rgba[i + 1] = data[i + 1];
                    rgba[i + 2] = data[i];
                    rgba[i + 3] = data[i + 3];
                }
                data = rgba;
                fmt = Image.Format.Rgba8;
                break;
            case PackagePixelFormat.L8: fmt = Image.Format.L8; break;
            default:
                return null;
        }

        // Fast Path: Native hardware DXT BC1/BC2/BC3 mip-chain directly into Vulkan VRAM (0 CPU decompress, 6-8x less VRAM!)
        if (d.HasFullMipChain && fmt is Image.Format.Dxt1 or Image.Format.Dxt3 or Image.Format.Dxt5)
        {
            var dxtImg = Image.CreateFromData(d.Width, d.Height, useMipmaps: true, fmt, data);
            if (dxtImg is not null && !dxtImg.IsEmpty())
            {
                DirectVramDxtCount++;
                return dxtImg;
            }
        }

        // Fallback path for rare RGBA8/L8 inline textures
        var img = Image.CreateFromData(d.Width, d.Height, useMipmaps: false, fmt, data);
        if (img is null || img.IsEmpty()) return null;
        if (img.IsCompressed()) img.Decompress();
        img.GenerateMipmaps();
        CpuFallbackTextureCount++;
        return img;
    }
}
