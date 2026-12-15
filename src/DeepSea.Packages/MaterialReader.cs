namespace DeepSea.Packages;

public enum MaterialBlendMode { Opaque, Cutout, Transparent, Additive, Modulate, Translucent }
public enum MaterialShaderKind { Standard, Fluid, LightBeam, Glass, Facing, Plant }

public sealed record MaterialSequenceFrame(int MaterialRef, float DurationSeconds, byte Action);

public sealed record MaterialUvAnimator(
    float UPan,
    float VPan,
    float ScaleU,
    float ScaleV,
    byte ScaleWaveformU,
    byte ScaleWaveformV,
    float RotateSpeedRadPerSec,
    byte PanWaveform = 0,
    float PanPeriodSeconds = 0f);

public sealed record MaterialColorCycle(float DurationSeconds, IReadOnlyList<UnrealColor> Colors);

public sealed record ResolvedMaterial(
    int ExportRef,
    string FullName,
    string ClassName,
    MaterialShaderKind ShaderKind,
    MaterialBlendMode BlendMode,
    bool TwoSided,
    int AlbedoTextureRef,
    int NormalTextureRef,
    int SpecularTextureRef,
    int SpecularMaskRef,
    int SpecularMaskChannel,
    int GlossMaskRef,
    int GlossMaskChannel,
    int EmissionTextureRef,
    int EmissiveMaskRef,
    int EmissiveMaskChannel,
    int OpacityTextureRef,
    int OpacityChannel,
    UnrealColor DiffuseColor,
    UnrealColor EmissiveColor,
    float EmissiveBrightness,
    float SpecularBrightness,
    float Glossiness,
    float Opacity,
    int SourceWidth,
    int SourceHeight)
{
    public UnrealColor SpecularColor { get; init; } = new(255, 255, 255, 255);
    public bool HasFacingColorEmission { get; init; }
    public bool HasWindowColorEmission { get; init; }
    public int RimTextureRef { get; init; }
    public float RimBrightness { get; init; }
    public int DustTextureRef { get; init; }
    public float BackFadeDistance { get; init; }
    public float NearClipFadeDistance { get; init; }
    public int SubsurfaceTextureRef { get; init; }
    public int SubsurfaceMaskRef { get; init; }
    public int SubsurfaceMaskChannel { get; init; }
    public UnrealColor SubsurfaceColor { get; init; } = new(255, 255, 255, 255);
    public float DistortionStrength { get; init; }
    public string? SurfaceType { get; init; }
    public IReadOnlyList<MaterialSequenceFrame>? SequenceFrames { get; init; }
    public bool LoopSequence { get; init; } = true;
    public IReadOnlyList<int>? SwitchMaterialRefs { get; init; }
    public MaterialUvAnimator? DiffuseUvAnimator { get; init; }
    public MaterialUvAnimator? EmissiveUvAnimator { get; init; }
    public MaterialColorCycle? EmissiveColorCycle { get; init; }
    public float PlantTimeScale { get; init; }
    public float PlantVertDisplacement { get; init; }
}

/// <summary>Resolves BioShock UE 2.5 shader/material graphs into PBR-friendly material descriptors.</summary>
public static class MaterialReader
{
    private static readonly HashSet<string> MaterialClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shader", "Texture", "MaterialSwitch", "FluidShader", "WindowShader",
        "FacingShader", "LightBeamShader", "TargetedShader", "LayeredShader",
        "PlantShader", "CausticShader", "MaterialSequence"
    };

    public static bool IsMaterialClass(string className) => MaterialClasses.Contains(className);

    public static ResolvedMaterial Resolve(
        UnrealPackage pkg,
        int materialRef,
        Dictionary<int, ResolvedMaterial> cache,
        Dictionary<int, (int W, int H)> textureSizes,
        HashSet<int>? visiting = null,
        Func<UnrealPackage, int, int>? resolveExternalTexture = null)
    {
        if (cache.TryGetValue(materialRef, out var cached))
            return cached;

        visiting ??= new HashSet<int>();
        if (materialRef <= 0 || !visiting.Add(materialRef))
            return Neutral(materialRef, materialRef == 0 ? "None" : pkg.GetFullName(materialRef));

        try
        {
            var exp = pkg.GetExport(materialRef);
            if (exp is null) return Neutral(materialRef, pkg.GetFullName(materialRef));

            string cls = pkg.GetClassName(exp);
            string fullName = pkg.GetFullName(materialRef);
            if (!MaterialClasses.Contains(cls))
            {
                if (IsUvAnimatorClass(cls))
                {
                    var modPayload = pkg.GetPayload(exp);
                    var mr = new UnrealReader(modPayload);
                    if (mr.Remaining >= 8 && mr.ReadInt32() == 4)
                    {
                        _ = mr.ReadInt32();
                        var modProps = PropertyReader.ReadTaggedProperties(pkg, ref mr, isMaterialObject: true);
                        int innerMat = modProps.GetObjectRef("Material", 0);
                        if (innerMat > 0 && !visiting.Contains(innerMat))
                        {
                            var inner = Resolve(pkg, innerMat, cache, textureSizes, visiting, resolveExternalTexture);
                            var anim = ParseUvAnimator(cls, modProps);
                            return cache[materialRef] = inner with
                            {
                                ExportRef = materialRef,
                                FullName = fullName,
                                DiffuseUvAnimator = anim ?? inner.DiffuseUvAnimator
                            };
                        }
                    }
                }
                return cache[materialRef] = Neutral(materialRef, fullName, cls);
            }

            var payload = pkg.GetPayload(exp);
            var r = new UnrealReader(payload);
            if (r.Remaining < 8 || r.ReadInt32() != 4)
                return cache[materialRef] = Neutral(materialRef, fullName, cls);
            _ = r.ReadInt32(); // header B

            var props = PropertyReader.ReadTaggedProperties(pkg, ref r, isMaterialObject: true);

            if (cls.Equals("Texture", StringComparison.OrdinalIgnoreCase))
            {
                int w = props.GetInt("USize", 256);
                int h = props.GetInt("VSize", 256);
                textureSizes[materialRef] = (w, h);
                bool masked = props.GetBool("bMasked") || props.GetBool("Masked");
                bool alpha = props.GetBool("bAlphaTexture", false);
                var mode = masked ? MaterialBlendMode.Cutout : alpha ? MaterialBlendMode.Transparent : MaterialBlendMode.Opaque;
                return cache[materialRef] = new ResolvedMaterial(
                    materialRef, fullName, cls, MaterialShaderKind.Standard, mode, false,
                    materialRef, 0, 0, 0, 0, 0, 0, 0, 0, 0, alpha || masked ? materialRef : 0, 0,
                    new UnrealColor(255, 255, 255, 255), new UnrealColor(0, 0, 0, 255),
                    0f, 0f, 16f, 1f, w, h)
                {
                    SurfaceType = ResolveSurfaceType(pkg, props)
                };
            }

            if (cls.Equals("MaterialSwitch", StringComparison.OrdinalIgnoreCase))
            {
                var matArray = props.GetObjectRefArray("Materials");
                int target = props.GetObjectRef("Material", 0);
                if (target == 0 && matArray is { Count: > 0 })
                    target = matArray[0];

                int[]? switchRefs = null;
                if (matArray is { Count: > 0 })
                {
                    switchRefs = new int[matArray.Count];
                    for (int i = 0; i < matArray.Count; i++)
                    {
                        int mRef = matArray[i];
                        switchRefs[i] = mRef > 0 ? mRef : 0;
                        if (mRef > 0 && !visiting.Contains(mRef))
                            Resolve(pkg, mRef, cache, textureSizes, visiting, resolveExternalTexture);
                    }
                }

                if (target > 0)
                {
                    var inner = Resolve(pkg, target, cache, textureSizes, visiting, resolveExternalTexture);
                    return cache[materialRef] = inner with
                    {
                        ExportRef = materialRef,
                        FullName = fullName,
                        SurfaceType = ResolveSurfaceType(pkg, props) ?? inner.SurfaceType,
                        SwitchMaterialRefs = switchRefs
                    };
                }
            }

            if (cls.Equals("MaterialSequence", StringComparison.OrdinalIgnoreCase))
            {
                var seq = props.GetStructArray("SequenceItems");
                int target = props.GetObjectRef("Material", 0);
                if (target == 0 && seq is { Count: > 0 })
                    target = seq[0].GetObjectRef("Material", 0);

                MaterialSequenceFrame[]? frames = null;
                if (seq is { Count: > 0 })
                {
                    var frameList = new List<MaterialSequenceFrame>(seq.Count);
                    foreach (var item in seq)
                    {
                        int frameMatRef = item.GetObjectRef("Material", 0);
                        float rawTime = item.GetFloat("Time", 0.05f);
                        float duration = float.IsFinite(rawTime) && rawTime > 0f ? rawTime : 0.05f;
                        byte action = (byte)Math.Clamp(item.GetInt("Action", 0), 0, 255);
                        int validRef = frameMatRef > 0 ? frameMatRef : 0;
                        if (validRef > 0 && !visiting.Contains(validRef))
                            Resolve(pkg, validRef, cache, textureSizes, visiting, resolveExternalTexture);
                        frameList.Add(new MaterialSequenceFrame(validRef, duration, action));
                    }
                    frames = frameList.ToArray();
                }

                bool loopSequence = props.GetBool("Loop", true) && props.GetBool("bLoop", true);
                if (target > 0)
                {
                    var inner = Resolve(pkg, target, cache, textureSizes, visiting, resolveExternalTexture);
                    return cache[materialRef] = inner with
                    {
                        ExportRef = materialRef,
                        FullName = fullName,
                        SurfaceType = ResolveSurfaceType(pkg, props) ?? inner.SurfaceType,
                        SequenceFrames = frames,
                        LoopSequence = loopSequence
                    };
                }
            }

            int ResolveTex(int mref, bool allowImport = true)
            {
                if (mref < 0)
                    return allowImport && resolveExternalTexture is not null ? resolveExternalTexture(pkg, mref) : 0;
                if (mref == 0) return 0;
                if (visiting.Contains(mref)) return 0;
                var m = Resolve(pkg, mref, cache, textureSizes, visiting, resolveExternalTexture);
                return m.AlbedoTextureRef;
            }

            bool isFacing = cls.Equals("FacingShader", StringComparison.OrdinalIgnoreCase);
            var shaderKind = cls switch
            {
                "FluidShader" => MaterialShaderKind.Fluid,
                "LightBeamShader" => MaterialShaderKind.LightBeam,
                "WindowShader" => MaterialShaderKind.Glass,
                "PlantShader" => MaterialShaderKind.Plant,
                _ when isFacing => MaterialShaderKind.Facing,
                _ => MaterialShaderKind.Standard
            };

            string albedoField = cls switch
            {
                "PlantShader" => "AliveDiffuse",
                "LayeredShader" => "DiffuseMap0",
                "LightBeamShader" => "FalloffMap",
                "FluidShader" => "WaterDiffuseMap",
                _ when isFacing => "FacingDiffuse",
                _ => "Diffuse"
            };
            int primaryAlbedoRef = props.GetObjectRef(albedoField, 0);
            int diffuseAlbedoRef = albedoField == "Diffuse" ? 0 : props.GetObjectRef("Diffuse", 0);
            int albedoTex = primaryAlbedoRef > 0 ? ResolveTex(primaryAlbedoRef) : 0;
            if (albedoTex == 0 && diffuseAlbedoRef > 0)
                albedoTex = ResolveTex(diffuseAlbedoRef);
            int rawNegativeAlbedoRef = primaryAlbedoRef < 0
                ? primaryAlbedoRef
                : (diffuseAlbedoRef < 0 ? diffuseAlbedoRef : 0);

            int normalTex = isFacing ? ResolveTex(props.GetObjectRef("FacingNormalMap")) : 0;
            if (normalTex == 0) normalTex = ResolveTex(props.GetObjectRef("NormalMap", 0));
            if (normalTex == 0) normalTex = ResolveTex(props.GetObjectRef("AliveNormalMap", 0));
            if (normalTex == 0) normalTex = ResolveTex(props.GetObjectRef("NormalMap0", 0));
            if (normalTex == 0) normalTex = ResolveTex(props.GetObjectRef("WaterNormalMap", 0));

            int specTex = isFacing ? ResolveTex(props.GetObjectRef("FacingSpecularColorMap")) : 0;
            if (specTex == 0) specTex = ResolveTex(props.GetObjectRef("SpecularColorMap", 0));
            if (specTex == 0) specTex = ResolveTex(props.GetObjectRef("Specular", 0));

            var (specMaskRef, specMaskCh) = isFacing ? ResolveMask("FacingSpecularMask") : (0, 0);
            if (isFacing && specMaskRef == 0)
                (specMaskRef, specMaskCh) = ResolveMask("SpecularMask");
            if (specMaskRef == 0 &&
                (props.GetMaskMaterial("SpecularMask") ?? props.GetMaskMaterial("SpecularityMask")) is { MaterialRef: not 0 } sm)
            {
                specMaskRef = ResolveTex(sm.MaterialRef);
                specMaskCh = sm.Channel;
            }

            var (glossMaskRef, glossMaskCh) = isFacing ? ResolveMask("FacingGlossinessMask") : (0, 0);
            if (isFacing && glossMaskRef == 0)
                (glossMaskRef, glossMaskCh) = ResolveMask("GlossinessMask");
            else if (!isFacing && props.GetMaskMaterial("GlossinessMask") is { MaterialRef: not 0 } gm)
            {
                glossMaskRef = ResolveTex(gm.MaterialRef);
                glossMaskCh = gm.Channel;
            }

            string emField = isFacing ? "FacingEmissive" : "Emissive";
            int emissiveRef = props.GetObjectRef(emField);
            int emTex = ResolveTex(emissiveRef);
            bool duplicateFacingEmission = isFacing && emissiveRef != 0 &&
                (emissiveRef == props.GetObjectRef("FacingDiffuse") || (emTex > 0 && emTex == albedoTex));
            if (duplicateFacingEmission) emTex = 0;
            else if (emTex == 0) emTex = ResolveTex(props.GetObjectRef("SelfIllumination", 0));

            int rimTex = 0;
            float rimBrightness = 0f;
            if (isFacing)
            {
                rimTex = ResolveTex(props.GetObjectRef("EdgeEmissive"));
                if (rimTex == 0) rimTex = ResolveTex(props.GetObjectRef("RimTexture"));
                if (rimTex == 0)
                {
                    int edgeDiffuse = ResolveTex(props.GetObjectRef("EdgeDiffuse"));
                    if (edgeDiffuse != albedoTex) rimTex = edgeDiffuse;
                }
                if (rimTex > 0) rimBrightness = props.GetFloat("EdgeEmissiveBrightness", 0.35f);
            }

            var (emMaskRef, emMaskCh) = isFacing ? ResolveMask("FacingEmissiveMask") : (0, 0);
            if (emMaskRef == 0 &&
                (props.GetMaskMaterial("EmissiveMask") ?? props.GetMaskMaterial("SelfIlluminationMask")) is { MaterialRef: not 0 } emm)
            {
                emMaskRef = ResolveTex(emm.MaterialRef);
                emMaskCh = emm.Channel;
            }

            int subTex = ResolveTex(props.GetObjectRef("Subsurface", 0));
            var (subMaskRef, subMaskCh) = ResolveMask("SubsurfaceMask");
            var subColor = props.GetColor("SubsurfaceColor2x") ?? new UnrealColor(255, 255, 255, 255);

            int blendVal = props.GetInt("OutputBlending", 0);
            bool maskedFlag = props.GetBool("Masked", false) || props.GetBool("bMasked", false);
            var outputBlendMode = blendVal switch
            {
                1 => MaterialBlendMode.Transparent,
                2 => MaterialBlendMode.Translucent,
                3 => MaterialBlendMode.Modulate,
                _ => MaterialBlendMode.Opaque
            };
            var blendMode = maskedFlag ? MaterialBlendMode.Cutout : outputBlendMode;

            string opField = cls switch
            {
                "PlantShader" => "AliveOpacity",
                "FluidShader" => "CoverageMask",
                _ when isFacing => "FacingOpacity",
                _ => "Opacity"
            };
            var (opTex, opCh) = ResolveMask(opField);
            if (opTex == 0 && blendMode == MaterialBlendMode.Cutout)
                (opTex, opCh) = ResolveMask("ClipMask");

            // Resolve negative imported diffuse textures only when the shader does not already have
            // a local positive opacity texture (opacity-masked particle shaders like LowMist_Shader
            // and HeavyBubbles_Shader borrow flat white filler imports for Diffuse while driving
            // sprite shape solely from their local Opacity map).
            bool hasLocalPositiveOpacity = (props.GetMaskMaterial(opField) is { MaterialRef: > 0 }) ||
                                           (props.TryGet(opField, out var opRawProp) && opRawProp is { Kind: PropertyKind.Object, Value: int opRawRef } && opRawRef > 0);
            if (albedoTex == 0 && rawNegativeAlbedoRef < 0 && !hasLocalPositiveOpacity)
                albedoTex = ResolveTex(rawNegativeAlbedoRef);

            if (blendMode == MaterialBlendMode.Cutout && opTex == 0)
            {
                // A wrapper can inherit a diffuse texture's explicit alpha declaration.
                if (albedoTex > 0 && cache.TryGetValue(albedoTex, out var diffuse) && diffuse.OpacityTextureRef == albedoTex)
                {
                    opTex = albedoTex;
                    opCh = diffuse.OpacityChannel;
                }
                else
                {
                    blendMode = outputBlendMode;
                    opCh = 0;
                }
            }

            if (opTex == 0 && blendMode == MaterialBlendMode.Transparent)
            {
                opTex = albedoTex;
                opCh = 0;
            }

            (int Texture, int Channel) ResolveMask(string field)
            {
                if (props.GetMaskMaterial(field) is { MaterialRef: not 0 } mask)
                    return (ResolveTex(mask.MaterialRef), mask.Channel);
                return props.TryGet(field, out var property) && property is { Kind: PropertyKind.Object, Value: int textureRef } && textureRef != 0
                    ? (ResolveTex(textureRef), 0)
                    : (0, 0);
            }

            var diffuseColor = props.GetColor("DiffuseColor") ?? new UnrealColor(255, 255, 255, 255);
            var specularColor = props.GetColor(isFacing ? "FacingSpecularColor" : "SpecularColor")
                ?? props.GetColor("SpecularColor")
                ?? new UnrealColor(255, 255, 255, 255);
            var explicitEmissiveColor = props.GetColor("EmissiveColor");
            var emissiveColor = explicitEmissiveColor ?? new UnrealColor(255, 255, 255, 255);
            bool windowColorEmission = shaderKind == MaterialShaderKind.Glass &&
                                       emissiveRef == 0 && emTex == 0 && emMaskRef > 0 &&
                                       explicitEmissiveColor is { } wc && (wc.R > 0 || wc.G > 0 || wc.B > 0);
            float emissiveBrightness = props.GetFloat("EmissiveBrightness", (emTex > 0 || windowColorEmission) ? 1f : 0f);
            float specBrightness = props.GetFloat("SpecularBrightness", specTex > 0 || specMaskRef > 0 ? 0.5f : 0.15f);
            float glossiness = props.GetFloat("Glossiness", 24f);
            float opacity = 1f;
            bool twoSided = props.GetBool("TwoSided", false) || props.GetBool("bTwoSided", false);

            // A facing mask can emit an independently animated color without a texture.
            bool maskedColorEmission = isFacing && emissiveRef == 0 && emTex == 0 && emMaskRef > 0;
            if (isFacing)
            {
                emissiveColor = props.GetColor("FacingEmissiveColor") ?? (maskedColorEmission
                    ? props.GetColor("EmissiveColor") ?? new UnrealColor(0, 0, 0, 255)
                    : emissiveColor);
                emissiveBrightness = duplicateFacingEmission ? 0f :
                    props.GetFloat("FacingEmissiveBrightness", emissiveBrightness);
                specBrightness = props.GetFloat("FacingSpecularBrightness", specBrightness);
                glossiness = props.GetFloat("FacingGlossiness", glossiness);
            }
            else if (shaderKind == MaterialShaderKind.Fluid)
            {
                blendMode = MaterialBlendMode.Transparent;
                opacity = props.Contains("WaterOpacity") ? props.GetInt("WaterOpacity", 180) / 255f : 0.72f;
                diffuseColor = props.GetColor("BaseColor") ?? new UnrealColor(22, 68, 72, 255);
                twoSided = true;
            }
            int dustTex = 0;
            float backFadeDistance = 0f;
            float nearClipFadeDistance = 0f;
            if (shaderKind == MaterialShaderKind.LightBeam)
            {
                blendMode = MaterialBlendMode.Additive;
                diffuseColor = props.GetColor("BeamColor") ?? new UnrealColor(110, 210, 200, 255);
                emissiveColor = diffuseColor;
                emissiveBrightness = props.GetFloat("BeamBrightness", 0.8f);
                emTex = albedoTex;
                dustTex = ResolveTex(props.GetObjectRef("DustMap", 0));
                float rawBack = props.GetFloat("BackFadeDistance", 0f);
                float rawNear = props.GetFloat("NearClipFadeDistance", 0f);
                backFadeDistance = float.IsFinite(rawBack) && rawBack > 0f ? rawBack : 0f;
                nearClipFadeDistance = float.IsFinite(rawNear) && rawNear > 0f ? rawNear : 0f;
                twoSided = true;
            }

            props.TryGet("DistortionStrength", out var distortion);
            float distortionStrength = distortion?.Value switch
            {
                byte strength => strength,
                float strength => strength,
                _ => 0f
            };
            var (sw, sh) = albedoTex > 0 && textureSizes.TryGetValue(albedoTex, out var dim) ? dim : (256, 256);
            string? surfaceType = ResolveSurfaceType(pkg, props)
                ?? (albedoTex > 0 && cache.TryGetValue(albedoTex, out var albedoMat) ? albedoMat.SurfaceType : null);

            var diffuseUvAnim = TryReadFirstUvAnimator(pkg, props,
                "DiffuseTextureAnimator", "DiffuseTextureAnimator1", "FacingDiffuseTextureAnimator",
                "OpacityTextureAnimator", "NormalTextureAnimator1");
            var emissiveUvAnim = TryReadFirstUvAnimator(pkg, props,
                "SelfIllumTextureAnimator", "EmissiveTextureAnimator", "DustTextureAnimator",
                "FacingEmissiveTextureAnimator");
            var emissiveCycle = TryReadFirstColorCycle(pkg, props,
                "SelfIllumColorAnimator", "EdgeSelfIllumColorAnimator", "FacingSelfIllumColorAnimator");
            float plantTimeScale = 0f;
            float plantVertDisp = 0f;
            if (shaderKind == MaterialShaderKind.Plant)
            {
                float rawTimeScale = props.GetFloat("TimeScale", 0f);
                float rawVertDisp = props.GetFloat("VertDisplacement", 0f);
                if (float.IsFinite(rawTimeScale)) plantTimeScale = rawTimeScale;
                if (float.IsFinite(rawVertDisp) && rawVertDisp > 0f) plantVertDisp = rawVertDisp;
            }

            return cache[materialRef] = new ResolvedMaterial(
                materialRef, fullName, cls, shaderKind, blendMode, twoSided,
                albedoTex, normalTex, specTex, specMaskRef, specMaskCh, glossMaskRef, glossMaskCh,
                emTex, emMaskRef, emMaskCh, opTex, opCh, diffuseColor, emissiveColor, emissiveBrightness,
                specBrightness, glossiness, opacity, sw, sh)
            {
                SpecularColor = specularColor,
                HasFacingColorEmission = maskedColorEmission,
                HasWindowColorEmission = windowColorEmission,
                RimTextureRef = rimTex,
                RimBrightness = rimBrightness,
                DustTextureRef = dustTex,
                BackFadeDistance = backFadeDistance,
                NearClipFadeDistance = nearClipFadeDistance,
                SubsurfaceTextureRef = subTex,
                SubsurfaceMaskRef = subMaskRef,
                SubsurfaceMaskChannel = subMaskCh,
                SubsurfaceColor = subColor,
                DistortionStrength = distortionStrength,
                SurfaceType = surfaceType,
                DiffuseUvAnimator = diffuseUvAnim,
                EmissiveUvAnimator = emissiveUvAnim,
                EmissiveColorCycle = emissiveCycle,
                PlantTimeScale = plantTimeScale,
                PlantVertDisplacement = plantVertDisp
            };
        }
        catch
        {
            return cache[materialRef] = Neutral(materialRef, pkg.GetFullName(materialRef));
        }
        finally
        {
            visiting.Remove(materialRef);
        }
    }

    public static ResolvedMaterial Neutral(int exportRef, string fullName, string cls = "None") =>
        new(exportRef, fullName, cls, MaterialShaderKind.Standard, MaterialBlendMode.Opaque, false,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            new UnrealColor(150, 158, 166, 255), new UnrealColor(0, 0, 0, 255),
            0f, 0.1f, 16f, 1f, 256, 256);

    private static bool IsUvAnimatorClass(string cls) =>
        cls.Equals("TexturePanner", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TextureScalar", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TextureRotator", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TextureOscillator", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TexPanner", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TexScaler", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TexRotator", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("TexOscillator", StringComparison.OrdinalIgnoreCase);

    private static MaterialUvAnimator? TryReadFirstUvAnimator(UnrealPackage pkg, PropertyBag props, params string[] fieldNames)
    {
        foreach (string field in fieldNames)
        {
            int animRef = props.GetObjectRef(field, 0);
            if (animRef > 0 && TryReadUvAnimator(pkg, animRef) is { } anim)
                return anim;
        }
        return null;
    }

    private static MaterialUvAnimator? TryReadUvAnimator(UnrealPackage pkg, int animRef)
    {
        if (pkg.GetExport(animRef) is not { } exp) return null;
        string cls = pkg.GetClassName(exp);
        if (!IsUvAnimatorClass(cls)) return null;
        try
        {
            var r = new UnrealReader(pkg.GetPayload(exp));
            if (r.Remaining < 8 || r.ReadInt32() != 4) return null;
            _ = r.ReadInt32();
            var bag = PropertyReader.ReadTaggedProperties(pkg, ref r, isMaterialObject: true);
            return ParseUvAnimator(cls, bag);
        }
        catch { return null; }
    }

    private static MaterialUvAnimator? ParseUvAnimator(string cls, PropertyBag bag)
    {
        if (cls.Equals("TexturePanner", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("TexPanner", StringComparison.OrdinalIgnoreCase))
        {
            float u = bag.GetFloat("UPan", 0f);
            float v = bag.GetFloat("VPan", 0f);
            float panTime = bag.GetFloat("PanTime", 0f);
            byte waveform = (byte)Math.Clamp(bag.GetInt("Waveform", 0), 0, 255);
            if (!float.IsFinite(u)) u = 0f;
            if (!float.IsFinite(v)) v = 0f;
            if (MathF.Abs(u) < 1e-6f && MathF.Abs(v) < 1e-6f) return null;
            if (waveform == 1)
            {
                float period = float.IsFinite(panTime) && panTime > 0.01f ? panTime : 1f;
                return new MaterialUvAnimator(u, v, 0f, 0f, 0, 0, 0f, waveform, period);
            }
            if (float.IsFinite(panTime) && panTime > 0.01f)
            {
                u /= panTime;
                v /= panTime;
            }
            return new MaterialUvAnimator(u, v, 0f, 0f, 0, 0, 0f);
        }

        if (cls.Equals("TextureScalar", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("TexScaler", StringComparison.OrdinalIgnoreCase))
        {
            float su = bag.GetFloat("ScaleU", 1f);
            float sv = bag.GetFloat("ScaleV", 1f);
            if (!float.IsFinite(su)) su = 1f;
            if (!float.IsFinite(sv)) sv = 1f;
            byte wu = (byte)Math.Clamp(bag.GetInt("WaveformU", 0), 0, 255);
            byte wv = (byte)Math.Clamp(bag.GetInt("WaveformV", 0), 0, 255);
            return new MaterialUvAnimator(0f, 0f, su, sv, wu, wv, 0f);
        }

        if (cls.Equals("TextureRotator", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("TexRotator", StringComparison.OrdinalIgnoreCase))
        {
            var rot = bag.GetRotator("Rotation") ?? default;
            int rawUnits = rot.Yaw != 0 ? rot.Yaw : (rot.Pitch != 0 ? rot.Pitch : rot.Roll);
            float duration = bag.GetFloat("Duration", 1f);
            if (!float.IsFinite(duration) || duration <= 0.01f) duration = 1f;
            float radPerSec = rawUnits * (MathF.Tau / 65536f) / duration;
            if (!float.IsFinite(radPerSec) || MathF.Abs(radPerSec) < 1e-6f) return null;
            return new MaterialUvAnimator(0f, 0f, 0f, 0f, 0, 0, radPerSec);
        }

        return null;
    }

    private static MaterialColorCycle? TryReadFirstColorCycle(UnrealPackage pkg, PropertyBag props, params string[] fieldNames)
    {
        foreach (string field in fieldNames)
        {
            int cycleRef = props.GetObjectRef(field, 0);
            if (cycleRef > 0 && TryReadColorCycle(pkg, cycleRef) is { } cycle)
                return cycle;
        }
        return null;
    }

    private static MaterialColorCycle? TryReadColorCycle(UnrealPackage pkg, int cycleRef)
    {
        if (pkg.GetExport(cycleRef) is not { } exp ||
            !pkg.GetClassName(exp).Equals("ColorCycle", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var r = new UnrealReader(pkg.GetPayload(exp));
            if (r.Remaining < 8 || r.ReadInt32() != 4) return null;
            _ = r.ReadInt32();
            var bag = PropertyReader.ReadTaggedProperties(pkg, ref r, isMaterialObject: true);
            float duration = bag.GetFloat("Duration", 1f);
            if (!float.IsFinite(duration) || duration <= 0.01f) duration = 1f;
            if (!bag.TryGet("ColorItems", out var items) || items.Kind != PropertyKind.Array || items.RawBytes.Length == 0)
                return null;

            var cr = new UnrealReader(items.RawBytes);
            int count = cr.ReadCompactIndex();
            if (count <= 0 || count > 256 || cr.Remaining < count * 4)
                return null;

            var colors = new UnrealColor[count];
            for (int i = 0; i < count; i++)
            {
                byte b = cr.ReadByte(), g = cr.ReadByte(), red = cr.ReadByte(), a = cr.ReadByte();
                colors[i] = new UnrealColor(red, g, b, a);
            }
            return new MaterialColorCycle(duration, Array.AsReadOnly(colors));
        }
        catch { return null; }
    }

    private static string? ResolveSurfaceType(UnrealPackage pkg, PropertyBag props)
    {
        foreach (string key in new[] { "SurfaceType", "FootstepMaterial", "MaterialVisualType", "MaterialType" })
        {
            if (!props.TryGet(key, out var prop))
                continue;

            if (prop.Value is string str)
            {
                string trimmed = str.Trim();
                if (trimmed.Length > 0 &&
                    !trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                    !trimmed.Equals("MVT_Default", StringComparison.OrdinalIgnoreCase) &&
                    !trimmed.Equals("EST_Default", StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed.StartsWith("MVT_", StringComparison.OrdinalIgnoreCase) ? trimmed[4..] : trimmed;
                }
            }
            else if (prop.Kind == PropertyKind.Object && prop.Value is int objRef && objRef != 0)
            {
                string name = pkg.GetObjectName(objRef);
                if (!string.IsNullOrWhiteSpace(name) && !name.Equals("None", StringComparison.OrdinalIgnoreCase))
                    return name;
            }
            else if (prop.Value is byte or int)
            {
                int val = prop.Value is byte b ? b : (int)prop.Value;
                if (key.Equals("MaterialVisualType", StringComparison.OrdinalIgnoreCase))
                {
                    string? mapped = MapMaterialVisualType(val);
                    if (mapped is not null) return mapped;
                }
                else if (key.Equals("SurfaceType", StringComparison.OrdinalIgnoreCase))
                {
                    string? mapped = MapLegacySurfaceType(val);
                    if (mapped is not null) return mapped;
                }
            }
        }
        return null;
    }

    private static string? MapMaterialVisualType(int index) => index switch
    {
        1 => "Concrete",
        2 => "Stone",
        3 => "ThinGlass",
        4 => "ThickGlass",
        5 => "ThinCloth",
        6 => "ThickCloth",
        7 => "ThinMetal",
        8 => "ThickMetal",
        9 => "Wood",
        10 => "Plastic",
        11 => "Cardboard",
        12 => "Plaster",
        13 => "Water",
        14 => "Flesh",
        15 => "Carpet",
        16 => "Dirt",
        17 => "WaterPipe",
        18 => "Plant",
        19 => "FleshAlternate",
        20 => "OpaqueGlass",
        21 => "ElectricalGlass",
        22 => "ElectricalMetal",
        23 => "ExteriorGlass",
        24 => "Mud",
        25 => "BreakableGlass",
        26 => "Paper",
        27 => "Trash",
        _ => null
    };

    private static string? MapLegacySurfaceType(int index) => index switch
    {
        1 => "Rock",
        2 => "Dirt",
        3 => "Metal",
        4 => "Wood",
        5 => "Plant",
        6 => "Flesh",
        7 => "Ice",
        8 => "Snow",
        9 => "Water",
        10 => "Glass",
        11 => "Carpet",
        _ => null
    };
}
