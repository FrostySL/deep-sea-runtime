using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Renders UE2.5 SkyZoneInfo skybox meshes inside an isolated SubViewport synced to the
/// main camera orientation, and projects it behind PF_FakeBackdrop BSP cutouts.
/// </summary>
public sealed partial class SkyZoneRenderer : Node3D
{
    private const float SkyClusterRadiusMeters = 15f;

    private const string SkyPortalShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_back, fog_disabled;

        uniform sampler2D sky_tex : source_color, filter_linear;
        uniform float underwater_fog_mix : hint_range(0.0, 1.0) = 0.0;
        uniform vec3 underwater_fog_color : source_color = vec3(0.085, 0.175, 0.142);

        void fragment() {
            vec3 sky = texture(sky_tex, SCREEN_UV).rgb;
            ALBEDO = mix(sky, underwater_fog_color, underwater_fog_mix);
        }
        """;

    private const string SkyPortalTwoSidedShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, fog_disabled;

        uniform sampler2D sky_tex : source_color, filter_linear;
        uniform float underwater_fog_mix : hint_range(0.0, 1.0) = 0.0;
        uniform vec3 underwater_fog_color : source_color = vec3(0.085, 0.175, 0.142);

        void fragment() {
            vec3 sky = texture(sky_tex, SCREEN_UV).rgb;
            ALBEDO = mix(sky, underwater_fog_color, underwater_fog_mix);
        }
        """;

    private const string SkyCloudPatchShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, blend_mix, depth_draw_never;

        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_enable;
        uniform vec4 tint_color : source_color = vec4(1.0);
        uniform float alpha_scale = 0.52;
        uniform float pan_speed_u = 0.014;
        uniform bool feather_edges = true;

        float dither_hash(vec2 p) {
            return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453);
        }

        void fragment() {
            vec2 sample_uv = vec2(UV.x + TIME * pan_speed_u, UV.y);
            // 9-tap alpha-weighted (premultiplied) filter eliminates both 4-bit DXT3 alpha stair-steps
            // and bright halo ribbons where dark clouds meet white transparent DXT3 padding blocks.
            vec2 ofs = vec2(0.010, 0.010);
            vec4 s0 = texture(albedo_tex, sample_uv);
            vec4 s1 = texture(albedo_tex, sample_uv + vec2( ofs.x,  0.0));
            vec4 s2 = texture(albedo_tex, sample_uv + vec2(-ofs.x,  0.0));
            vec4 s3 = texture(albedo_tex, sample_uv + vec2( 0.0,  ofs.y));
            vec4 s4 = texture(albedo_tex, sample_uv + vec2( 0.0, -ofs.y));
            vec4 s5 = texture(albedo_tex, sample_uv + vec2( ofs.x,  ofs.y));
            vec4 s6 = texture(albedo_tex, sample_uv + vec2(-ofs.x,  ofs.y));
            vec4 s7 = texture(albedo_tex, sample_uv + vec2( ofs.x, -ofs.y));
            vec4 s8 = texture(albedo_tex, sample_uv + vec2(-ofs.x, -ofs.y));

            float avg_a = s0.a * 0.24
                + (s1.a + s2.a + s3.a + s4.a) * 0.12
                + (s5.a + s6.a + s7.a + s8.a) * 0.07;

            float w0 = 0.24 * pow(clamp(s0.a, 0.0, 1.0), 2.4);
            float w1 = 0.12 * pow(clamp(s1.a, 0.0, 1.0), 2.4);
            float w2 = 0.12 * pow(clamp(s2.a, 0.0, 1.0), 2.4);
            float w3 = 0.12 * pow(clamp(s3.a, 0.0, 1.0), 2.4);
            float w4 = 0.12 * pow(clamp(s4.a, 0.0, 1.0), 2.4);
            float w5 = 0.07 * pow(clamp(s5.a, 0.0, 1.0), 2.4);
            float w6 = 0.07 * pow(clamp(s6.a, 0.0, 1.0), 2.4);
            float w7 = 0.07 * pow(clamp(s7.a, 0.0, 1.0), 2.4);
            float w8 = 0.07 * pow(clamp(s8.a, 0.0, 1.0), 2.4);
            float w_sum = w0 + w1 + w2 + w3 + w4 + w5 + w6 + w7 + w8;
            vec3 weighted_rgb = w_sum > 0.0005
                ? (s0.rgb * w0 + s1.rgb * w1 + s2.rgb * w2 + s3.rgb * w3 + s4.rgb * w4
                   + s5.rgb * w5 + s6.rgb * w6 + s7.rgb * w7 + s8.rgb * w8) / w_sum
                : vec3(0.06, 0.08, 0.12);
            // Suppress white fringe color bleed where DXT3 edge blocks interpolate toward RGB=(1,1,1).
            float core_confidence = smoothstep(0.18, 0.72, avg_a);
            vec3 cloud_rgb = mix(min(weighted_rgb, vec3(0.24, 0.28, 0.36)), weighted_rgb, core_confidence);

            float edge_fade = feather_edges
                ? (smoothstep(0.0, 0.24, UV.x) * smoothstep(1.0, 0.76, UV.x)
                   * smoothstep(0.0, 0.14, UV.y) * smoothstep(1.0, 0.86, UV.y))
                : 1.0;
            float smooth_a = pow(smoothstep(0.05, 0.96, avg_a), 1.45);
            float dither = (dither_hash(FRAGCOORD.xy) - 0.5) / 96.0;
            ALBEDO = max(cloud_rgb * tint_color.rgb + vec3(dither), vec3(0.0));
            ALPHA = clamp(smooth_a * alpha_scale * edge_fade, 0.0, 1.0);
        }
        """;

    private const string SkyDomeOpaqueShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled;

        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_enable;
        uniform bool has_tex = false;
        uniform vec4 tint_color : source_color = vec4(1.0);
        uniform vec3 night_floor = vec3(0.0);
        uniform float dark_contrast = 1.0;

        void fragment() {
            vec3 tex = has_tex ? texture(albedo_tex, UV).rgb : vec3(1.0);
            if (dark_contrast > 1.001) {
                tex = pow(max(tex, vec3(0.0)), vec3(dark_contrast));
            }
            ALBEDO = max(tex * tint_color.rgb, night_floor);
        }
        """;

    private SubViewport? _subViewport;
    private Camera3D? _skyCamera;
    private Vector3 _skyOrigin;
    private readonly List<ShaderMaterial> _portalMaterials = new();

    public int FakeBackdropSurfaceCount { get; private set; }
    public int SkyboxMeshCount { get; private set; }
    public SubViewport? SkyViewport => _subViewport;

    internal static bool IsSkyZoneInstance(PlacedMeshInstance inst, SkyZoneInfoData? skyZone)
    {
        if (skyZone is null) return false;
        var pos = new Vector3(inst.Position.X, inst.Position.Y, inst.Position.Z);
        var skyPos = new Vector3(skyZone.Position.X, skyZone.Position.Y, skyZone.Position.Z);
        return pos.DistanceTo(skyPos) <= SkyClusterRadiusMeters;
    }

    internal static bool IsSkyZoneLight(LevelLight light, SkyZoneInfoData? skyZone)
    {
        if (skyZone is null) return false;
        var pos = new Vector3(light.Position.X, light.Position.Y, light.Position.Z);
        var skyPos = new Vector3(skyZone.Position.X, skyZone.Position.Y, skyZone.Position.Z);
        return pos.DistanceTo(skyPos) <= SkyClusterRadiusMeters;
    }

    internal void Initialize(
        BsmLevelData level,
        SkyZoneInfoData skyZone,
        IReadOnlyList<BspRenderSurface> fakeBackdropSurfaces,
        IReadOnlyList<(PlacedMeshInstance Inst, ArrayMesh Mesh)> skyInstances,
        GodotMaterialFactory matFactory)
    {
        Name = "SkyZoneRenderer";
        _skyOrigin = ToGodot(skyZone.Position);

        if (fakeBackdropSurfaces.Count == 0 || skyInstances.Count == 0)
            return;

        var viewport = new SubViewport
        {
            Name = "SkyZoneViewport",
            OwnWorld3D = true,
            TransparentBg = false,
            Size = new Vector2I(1280, 720),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            HandleInputLocally = false,
            GuiDisableInput = true
        };
        AddChild(viewport);
        _subViewport = viewport;

        var skyBgColor = new Color(skyZone.FogColor.Rf, skyZone.FogColor.Gf, skyZone.FogColor.Bf);
        float fogBegin = MathF.Max(0f, skyZone.FogStartMeters);
        float fogEnd = MathF.Max(fogBegin + 1f, skyZone.FogEndMeters);
        var skyEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = skyBgColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = Colors.White,
            AmbientLightEnergy = 1.0f,
            TonemapMode = Godot.Environment.ToneMapper.Linear,
            TonemapExposure = 1.0f,
            FogEnabled = true,
            FogMode = Godot.Environment.FogModeEnum.Depth,
            FogLightColor = skyBgColor,
            FogLightEnergy = 1.0f,
            FogDepthBegin = fogBegin,
            FogDepthEnd = fogEnd,
            FogDepthCurve = 1.0f,
            FogSkyAffect = 0f
        };
        viewport.AddChild(new WorldEnvironment { Name = "SkyZoneEnvironment", Environment = skyEnv });

        var skyCam = new Camera3D
        {
            Name = "SkyZoneCamera",
            Position = _skyOrigin,
            Fov = 62f,
            Near = 0.05f,
            Far = 2000f,
            Current = true
        };
        viewport.AddChild(skyCam);
        _skyCamera = skyCam;

        var skyMeshesRoot = new Node3D { Name = "SkyZoneMeshes" };
        viewport.AddChild(skyMeshesRoot);

        foreach (var (inst, mesh) in skyInstances)
        {
            var basis = new Basis(ToGodot(inst.BasisX), ToGodot(inst.BasisY), ToGodot(inst.BasisZ));
            if (MathF.Abs(basis.Determinant()) < 1e-6f) continue;
            var mi = new MeshInstance3D
            {
                Name = inst.ActorName,
                Mesh = mesh,
                Transform = new Transform3D(basis, ToGodot(inst.Position)),
                Visible = inst.Visible,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            if (level.StaticMeshes.TryGetValue(inst.StaticMeshRef, out var smData))
            {
                bool isPartialPatch = IsPartialSkyPatch(smData);
                int surf = 0;
                foreach (var sec in smData.Sections)
                {
                    int matRef = inst.EffectiveMaterialRef(sec);
                    if (level.Materials.TryGetValue(matRef, out var rm) &&
                        GodotMaterialFactory.IsHiddenEditorMaterial(rm))
                        continue;
                    if (surf >= mesh.GetSurfaceCount()) break;
                    mi.SetSurfaceOverrideMaterial(surf,
                        BuildSkyMaterial(matRef, level, skyZone, isPartialPatch, matFactory));
                    surf++;
                }
            }
            skyMeshesRoot.AddChild(mi);
            if (inst.Visible) SkyboxMeshCount++;
        }

        var skyTex = viewport.GetTexture();
        var portalMat = CreatePortalMaterial(SkyPortalShaderCode, skyTex);
        var portalMatTwoSided = CreatePortalMaterial(SkyPortalTwoSidedShaderCode, skyTex);
        _portalMaterials.Clear();
        _portalMaterials.Add(portalMat);
        _portalMaterials.Add(portalMatTwoSided);

        var cutoutsRoot = new Node3D { Name = "FakeBackdropCutouts" };
        AddChild(cutoutsRoot);

        int idx = 0;
        foreach (var surf in fakeBackdropSurfaces)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = ToGodotVectors(surf.Vertices);
            arrays[(int)Mesh.ArrayType.Normal] = ToGodotVectors(surf.Normals);
            arrays[(int)Mesh.ArrayType.TexUV] = ToGodotUvs(surf.Uvs);
            arrays[(int)Mesh.ArrayType.Index] = surf.Indices;

            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(0, surf.TwoSided ? portalMatTwoSided : portalMat);

            cutoutsRoot.AddChild(new MeshInstance3D
            {
                Name = $"FakeBackdrop_{idx++}",
                Mesh = mesh,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            FakeBackdropSurfaceCount++;
        }
    }

    public override void _Ready()
    {
        SyncToMainViewport();
    }

    public override void _Process(double delta)
    {
        SyncToMainViewport();
    }

    public void SyncToCamera(Camera3D mainCamera)
    {
        if (_skyCamera is null || !GodotObject.IsInstanceValid(_skyCamera)) return;
        _skyCamera.Fov = mainCamera.Fov;
        _skyCamera.GlobalTransform = new Transform3D(mainCamera.GlobalBasis, _skyOrigin);
    }

    /// <summary>
    /// Blends PF_FakeBackdrop sky portals into the dense underwater zone fog so submerged cameras
    /// looking past the ocean underside plane never see an unfogged sharp sky/moon through seawater.
    /// </summary>
    public void SetUnderwaterFog(float mixAmount, Color fogColor)
    {
        float clamped = Math.Clamp(mixAmount, 0f, 1f);
        foreach (var mat in _portalMaterials)
        {
            if (!GodotObject.IsInstanceValid(mat)) continue;
            mat.SetShaderParameter("underwater_fog_mix", clamped);
            mat.SetShaderParameter("underwater_fog_color", fogColor);
        }
    }

    private void SyncToMainViewport()
    {
        if (_subViewport is null || _skyCamera is null) return;
        var mainViewport = GetViewport();
        if (mainViewport is null) return;

        var rectSize = mainViewport.GetVisibleRect().Size;
        int w = Math.Clamp((int)MathF.Round(rectSize.X), 64, 2560);
        int h = Math.Clamp((int)MathF.Round(rectSize.Y), 64, 2560);
        if (_subViewport.Size.X != w || _subViewport.Size.Y != h)
            _subViewport.Size = new Vector2I(w, h);

        if (mainViewport.GetCamera3D() is { } mainCam && GodotObject.IsInstanceValid(mainCam))
            SyncToCamera(mainCam);
    }

    private static bool IsPartialSkyPatch(StaticMeshData mesh)
    {
        if (mesh.Positions.Length == 0) return false;
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        foreach (var p in mesh.Positions)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
        }
        return minX > -0.15f || maxX < 0.15f || minZ > -0.15f || maxZ < 0.15f;
    }

    private static ShaderMaterial CreatePortalMaterial(string code, ViewportTexture skyTex)
    {
        var shader = new Shader { Code = code };
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("sky_tex", skyTex);
        return mat;
    }

    private static Material BuildSkyMaterial(
        int materialRef,
        BsmLevelData level,
        SkyZoneInfoData skyZone,
        bool isPartialPatch,
        GodotMaterialFactory matFactory)
    {
        if (!level.Materials.TryGetValue(materialRef, out var rm))
        {
            return new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                AlbedoColor = new Color(0.05f, 0.08f, 0.10f, 1f)
            };
        }

        var tex = matFactory.GetTexture(rm.AlbedoTextureRef, level)
                  ?? matFactory.GetTexture(rm.EmissionTextureRef, level);

        if (rm.BlendMode is MaterialBlendMode.Transparent or MaterialBlendMode.Translucent && tex is not null)
        {
            var shader = new Shader { Code = SkyCloudPatchShaderCode };
            var cloudMat = new ShaderMaterial { Shader = shader };
            cloudMat.SetShaderParameter("albedo_tex", tex);
            // Softly tint clouds toward a cool nocturnal silver-slate tone and filter DXT3 alpha smoothly.
            var tint = new Color(
                Math.Clamp(rm.DiffuseColor.Rf * 0.72f + skyZone.FogColor.Rf * 0.20f, 0.16f, 0.90f),
                Math.Clamp(rm.DiffuseColor.Gf * 0.75f + skyZone.FogColor.Gf * 0.20f, 0.18f, 0.92f),
                Math.Clamp(rm.DiffuseColor.Bf * 0.80f + skyZone.FogColor.Bf * 0.22f, 0.22f, 0.96f),
                1f);
            cloudMat.SetShaderParameter("tint_color", tint);
            cloudMat.SetShaderParameter("alpha_scale", isPartialPatch ? 0.44f : 0.56f);
            float panU = rm.DiffuseUvAnimator is { } uvAnim && MathF.Abs(uvAnim.UPan) > 1e-4f
                ? uvAnim.UPan
                : 0.014f;
            cloudMat.SetShaderParameter("pan_speed_u", panU);
            cloudMat.SetShaderParameter("feather_edges", isPartialPatch);
            return cloudMat;
        }

        if (rm.BlendMode == MaterialBlendMode.Opaque)
        {
            bool nightExteriorSky = skyZone.FogEndMeters >= 100f;
            var domeShader = new Shader { Code = SkyDomeOpaqueShaderCode };
            var domeMat = new ShaderMaterial { Shader = domeShader };
            domeMat.SetShaderParameter("has_tex", tex is not null);
            if (tex is not null)
                domeMat.SetShaderParameter("albedo_tex", tex);

            var tint = nightExteriorSky
                ? new Color(
                    Math.Clamp(rm.DiffuseColor.Rf * (0.86f + rm.EmissiveColor.Rf * 0.14f), 0.5f, 1.08f),
                    Math.Clamp(rm.DiffuseColor.Gf * (0.88f + rm.EmissiveColor.Gf * 0.14f), 0.5f, 1.10f),
                    Math.Clamp(rm.DiffuseColor.Bf * (0.90f + rm.EmissiveColor.Bf * 0.16f), 0.5f, 1.14f),
                    1f)
                : new Color(rm.DiffuseColor.Rf, rm.DiffuseColor.Gf, rm.DiffuseColor.Bf, 1f);
            domeMat.SetShaderParameter("tint_color", tint);
            domeMat.SetShaderParameter("night_floor", nightExteriorSky
                ? new Vector3(0.0012f, 0.0018f, 0.0032f)
                : Vector3.Zero);
            domeMat.SetShaderParameter("dark_contrast", nightExteriorSky ? 1.28f : 1.0f);
            return domeMat;
        }

        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableAmbientLight = true,
            DisableFog = false,
            AlbedoColor = new Color(rm.DiffuseColor.Rf, rm.DiffuseColor.Gf, rm.DiffuseColor.Bf, 1f),
            AlbedoTexture = tex
        };

        switch (rm.BlendMode)
        {
            case MaterialBlendMode.Transparent:
            case MaterialBlendMode.Translucent:
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                break;
            case MaterialBlendMode.Cutout:
                mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                mat.AlphaScissorThreshold = 0.5f;
                break;
            case MaterialBlendMode.Additive:
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                mat.BlendMode = BaseMaterial3D.BlendModeEnum.Add;
                break;
        }

        return mat;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3[] ToGodotVectors(System.Numerics.Vector3[] src)
    {
        var dst = new Vector3[src.Length];
        for (int i = 0; i < src.Length; i++)
            dst[i] = new Vector3(src[i].X, src[i].Y, src[i].Z);
        return dst;
    }

    private static Vector2[] ToGodotUvs(System.Numerics.Vector2[] src)
    {
        var dst = new Vector2[src.Length];
        for (int i = 0; i < src.Length; i++)
            dst[i] = new Vector2(src[i].X, src[i].Y);
        return dst;
    }
}
