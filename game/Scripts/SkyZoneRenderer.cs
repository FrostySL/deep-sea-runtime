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

        void fragment() {
            ALBEDO = texture(sky_tex, SCREEN_UV).rgb;
        }
        """;

    private const string SkyPortalTwoSidedShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, fog_disabled;

        uniform sampler2D sky_tex : source_color, filter_linear;

        void fragment() {
            ALBEDO = texture(sky_tex, SCREEN_UV).rgb;
        }
        """;

    private SubViewport? _subViewport;
    private Camera3D? _skyCamera;
    private Vector3 _skyOrigin;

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
            Far = 250f,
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
                int surf = 0;
                foreach (var sec in smData.Sections)
                {
                    int matRef = inst.EffectiveMaterialRef(sec);
                    if (level.Materials.TryGetValue(matRef, out var rm) &&
                        GodotMaterialFactory.IsHiddenEditorMaterial(rm))
                        continue;
                    if (surf >= mesh.GetSurfaceCount()) break;
                    mi.SetSurfaceOverrideMaterial(surf, BuildUnshadedSkyMaterial(matRef, level, matFactory));
                    surf++;
                }
            }
            skyMeshesRoot.AddChild(mi);
            if (inst.Visible) SkyboxMeshCount++;
        }

        var skyTex = viewport.GetTexture();
        var portalMat = CreatePortalMaterial(SkyPortalShaderCode, skyTex);
        var portalMatTwoSided = CreatePortalMaterial(SkyPortalTwoSidedShaderCode, skyTex);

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

    private static ShaderMaterial CreatePortalMaterial(string code, ViewportTexture skyTex)
    {
        var shader = new Shader { Code = code };
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("sky_tex", skyTex);
        return mat;
    }

    private static Material BuildUnshadedSkyMaterial(int materialRef, BsmLevelData level, GodotMaterialFactory matFactory)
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
