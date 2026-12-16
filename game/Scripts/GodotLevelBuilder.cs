using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Builds a complete Godot Forward+ 3D scene directly from BsmLevelData:
/// BSP geometry + collision, shared StaticMesh ArrayMeshes + colliders, clustered lights,
/// and modern Remastered+ WorldEnvironment (ACES, SDFGI, SSR, SSAO, VolumetricFog, Bloom).
/// </summary>
public static class GodotLevelBuilder
{
    private sealed record StaticMeshLayout(StaticMeshSection[] Sections, ArrayMesh Mesh);

    public sealed record LevelLandmark(string Label, Vector3 Position, float Yaw);

    public sealed record RotatingLightNode(Light3D Light, Vector3 RotationRateDegreesPerSec);

    public sealed record LightBoundMaterialTarget(
        ShaderMaterial Material,
        Color BaseEmissiveColor,
        float BaseEmissiveEnergy,
        bool HasStaticEmissive);

    public sealed record BuiltLevel(
        Node3D Root,
        WorldEnvironment Environment,
        DirectionalLight3D FillLight,
        Vector3 SpawnPosition,
        float SpawnYawRadians,
        IReadOnlyList<LevelLandmark> Landmarks,
        Dictionary<int, List<Node3D>> ActorNodes,
        Dictionary<int, ArrayMesh> SharedStaticMeshes,
        Dictionary<int, ConcavePolygonShape3D> SharedStaticShapes,
        Dictionary<int, ArrayMesh> SharedSkeletalMeshes,
        GodotMaterialFactory MaterialFactory,
        ArrayMesh? WrenchMesh,
        ArrayMesh? PistolMesh,
        int RenderedMeshInstances,
        int PlacedLights,
        int ShadowedLights,
        Dictionary<ulong, RaycastColliderMetadata> ColliderMetadata)
    {
        public int RemasteredSceneryStaticCount { get; init; }
        public int RemasteredScenerySkeletalCount { get; init; }
        public RemasteredSceneryAnimator? RemasteredSceneryAnimator { get; init; }
        public IReadOnlyDictionary<int, CollisionObject3D> BlockingVolumeBodies { get; init; } =
            new Dictionary<int, CollisionObject3D>();
        public IReadOnlyDictionary<int, CollisionShape3D> BlockingVolumeShapes { get; init; } =
            new Dictionary<int, CollisionShape3D>();
        public SkyZoneRenderer? SkyZone { get; init; }
        public IReadOnlyList<Light3D> HeroBeaconLights { get; init; } = [];
        public IReadOnlyList<RotatingLightNode> RotatingLights { get; init; } = [];
        public IReadOnlyList<MeshInstance3D> LightBeamMeshes { get; init; } = [];
        public IReadOnlyList<FogVolume> CoastalFogVolumes { get; init; } = [];
        public IReadOnlyList<FogVolume> MistFogVolumes { get; init; } = [];
        public IReadOnlyDictionary<int, IReadOnlyList<LightBoundMaterialTarget>> LightBoundMaterials { get; init; } =
            new Dictionary<int, IReadOnlyList<LightBoundMaterialTarget>>();
        public IReadOnlyDictionary<ulong, string> ColliderSurfaceTypes { get; init; } =
            new Dictionary<ulong, string>();

        public string? GetColliderSurfaceType(ulong colliderId) =>
            ColliderSurfaceTypes.TryGetValue(colliderId, out var surfaceType) ? surfaceType : null;

        public void AdvanceRemasteredScenery(float delta) => RemasteredSceneryAnimator?.Advance(delta);

        public void AdvanceRotatingLights(float delta)
        {
            if (!float.IsFinite(delta) || delta <= 0f || RotatingLights.Count == 0)
                return;

            foreach (var entry in RotatingLights)
            {
                if (!GodotObject.IsInstanceValid(entry.Light)) continue;
                var rateRad = new Vector3(
                    Mathf.DegToRad(entry.RotationRateDegreesPerSec.X * delta),
                    Mathf.DegToRad(entry.RotationRateDegreesPerSec.Y * delta),
                    Mathf.DegToRad(entry.RotationRateDegreesPerSec.Z * delta));
                entry.Light.RotateX(rateRad.X);
                entry.Light.RotateY(rateRad.Y);
                entry.Light.RotateZ(rateRad.Z);
            }
        }

        public bool SetBlockingVolumeDisabled(int exportRef, bool disabled)
        {
            if (!BlockingVolumeShapes.TryGetValue(exportRef, out var shape) || !GodotObject.IsInstanceValid(shape))
                return false;
            shape.Disabled = disabled;
            return true;
        }

        /// <summary>Moves a blocking volume on or off the layer the player collides with.</summary>
        public bool SetBlockingVolumeSweeps(int exportRef, bool blocks)
        {
            if (!BlockingVolumeBodies.TryGetValue(exportRef, out var body) || !GodotObject.IsInstanceValid(body))
                return false;
            body.CollisionLayer = blocks
                ? body.CollisionLayer | ScriptedPropSurfaces.BlockingVolumeLayer
                : body.CollisionLayer & ~ScriptedPropSurfaces.BlockingVolumeLayer;
            return true;
        }

        public void ApplyAtmosphere(UnrealColor ambientColor, UnrealColor fogColor,
            float fogDensity = 0.0085f, float fogLength = 38f, float ambientEnergyScale = 1f) =>
            ApplyZoneAtmosphere(Environment.Environment, ambientColor, fogColor, fogDensity, fogLength, ambientEnergyScale);

        public void ApplyAtmosphere(
            UnrealColor ambientColor,
            UnrealColor fogColor,
            bool distanceFogEnabled,
            float fogStartMeters,
            float fogEndMeters,
            float maxFogContribution,
            bool isOutdoorZone,
            float ambientEnergyScale = 1f,
            bool suppressOutdoorAmbient = false) =>
            ApplyZoneAtmosphere(
                Environment.Environment,
                ambientColor,
                fogColor,
                distanceFogEnabled,
                fogStartMeters,
                fogEndMeters,
                maxFogContribution,
                isOutdoorZone,
                ambientEnergyScale,
                suppressOutdoorAmbient,
                SkyZone);

        public void ApplyAtmosphere(ZoneAtmosphereProfile profile, float ambientEnergyScale = 1f) =>
            ApplyZoneAtmosphere(Environment.Environment, profile, ambientEnergyScale, SkyZone);

        public void SetBoundMaterialLightState(int lightExportRef, bool enabled, float brightness, Color lightColor)
        {
            if (LightBoundMaterials.TryGetValue(lightExportRef, out var targets))
                ApplyBoundMaterialLightState(targets, enabled, brightness, lightColor);
        }
    }

    public static BuiltLevel Build(BsmLevelData level, RemasteredSceneryOverlay? overlay = null)
    {
        var root = new Node3D { Name = $"Level_{level.MapName}" };
        var matFactory = new GodotMaterialFactory();
        var colliderMetadata = new Dictionary<ulong, RaycastColliderMetadata>();
        var colliderSurfaceTypes = new Dictionary<ulong, string>();

        // 1) WorldEnvironment — Remastered+ Forward+ Vulkan look (deep Rapture chiaroscuro, ZoneInfo fog/ambient, SSAO, SSR, Bloom)
        var worldEnv = new WorldEnvironment { Name = "RemasteredEnvironment", Environment = CreateRemasteredEnvironment(enableSdfgi: false, level.Atmosphere) };
        root.AddChild(worldEnv);

        // Directional fill stays OFF (0.0) in Remastered+ modes so underwater Rapture rooms keep authentic pitch-dark shadows;
        // enabled only in Neutral Debug mode (F7 debug menu).
        var fillLight = new DirectionalLight3D
        {
            Name = "SubtleAmbientFill",
            LightColor = new Color(0.55f, 0.78f, 0.84f),
            LightEnergy = 0.0f,
            ShadowEnabled = false,
            RotationDegrees = new Vector3(-55f, 35f, 0f)
        };
        root.AddChild(fillLight);

        // 2) BSP Render World + Solid BSP Collision
        var bspRoot = new Node3D { Name = "BspWorld" };
        root.AddChild(bspRoot);

        foreach (var surf in level.BspSurfaces)
        {
            if (level.Materials.TryGetValue(surf.MaterialRef, out var rm) && GodotMaterialFactory.IsHiddenEditorMaterial(rm))
                continue;
            var mesh = BuildArrayMesh(surf.Vertices, surf.Normals, surf.Uvs, surf.Indices,
                matFactory.GetOrCreate(surf.MaterialRef, level, forceTwoSided: surf.TwoSided));
            var mi = new MeshInstance3D { Mesh = mesh };
            if (surf.Group == BspGroupKind.NonSolid)
                mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            bspRoot.AddChild(mi);
        }

        if (level.BspCollisionTriangles.Length >= 3)
        {
            var bspBody = new StaticBody3D { Name = "BspSolidCollision",
                CollisionLayer = 1u | ScriptedPropSurfaces.WorldLayer, CollisionMask = 1u | ScriptedPropSurfaces.PropLayer };
            var shape = new ConcavePolygonShape3D { Data = ToGodotVectors(level.BspCollisionTriangles), BackfaceCollision = true };
            bspBody.AddChild(new CollisionShape3D { Shape = shape });
            bspRoot.AddChild(bspBody);
            colliderMetadata.Add(bspBody.GetInstanceId(),
                new(null, "WorldBSP", null, "BspSolidCollision", 0, IsBspWorld: true));

            string? bspSurfaceType = level.BspSurfaces
                .Where(s => s.Group == BspGroupKind.Architecture &&
                            level.Materials.TryGetValue(s.MaterialRef, out var rm) &&
                            !string.IsNullOrWhiteSpace(rm.SurfaceType))
                .GroupBy(s => level.Materials[s.MaterialRef].SurfaceType!)
                .OrderByDescending(g => g.Sum(s => s.Indices.Length))
                .Select(g => g.Key)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(bspSurfaceType))
                colliderSurfaceTypes[bspBody.GetInstanceId()] = bspSurfaceType;
        }

        // 3) The default mesh and its collision are independent of actor skins.
        var sharedMeshes = new Dictionary<int, ArrayMesh>(level.StaticMeshes.Count);
        var sharedShapes = new Dictionary<int, ConcavePolygonShape3D>();
        var meshLayouts = new Dictionary<int, List<StaticMeshLayout>>(level.StaticMeshes.Count);

        foreach (var (meshRef, data) in level.StaticMeshes)
        {
            var colTris = new List<Vector3>();
            var sections = data.Sections.Where(s => IsDrawable(s.MaterialRef)).ToArray();
            var layout = BuildLayout(data, sections, colTris);
            meshLayouts[meshRef] = [layout];
            if (layout.Mesh.GetSurfaceCount() > 0)
                sharedMeshes[meshRef] = layout.Mesh;
            if (colTris.Count >= 3)
                sharedShapes[meshRef] = new ConcavePolygonShape3D { Data = colTris.ToArray(), BackfaceCollision = true };
        }

        bool IsDrawable(int materialRef) => !level.Materials.TryGetValue(materialRef, out var material) ||
                                             !GodotMaterialFactory.IsHiddenEditorMaterial(material);

        StaticMeshLayout BuildLayout(StaticMeshData data, StaticMeshSection[] sections, List<Vector3>? colTris = null)
        {
            var arrayMesh = new ArrayMesh();
            var gVerts = ToGodotVectors(data.Positions);
            var gNorms = ToGodotVectors(data.Normals);
            var gUvs = ToGodotUvs(data.Uvs);

            foreach (var sec in sections)
            {
                int idxCount = sec.TriangleCount * 3;
                var secIdx = new int[idxCount];
                Array.Copy(data.Indices, sec.FirstIndex, secIdx, 0, idxCount);

                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = gVerts;
                arrays[(int)Mesh.ArrayType.Normal] = gNorms;
                arrays[(int)Mesh.ArrayType.TexUV] = gUvs;
                arrays[(int)Mesh.ArrayType.Index] = secIdx;

                int surfIdx = arrayMesh.GetSurfaceCount();
                arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                if (IsDrawable(sec.MaterialRef))
                    arrayMesh.SurfaceSetMaterial(surfIdx, matFactory.GetOrCreate(sec.MaterialRef, level));

                if (colTris is not null && sec.EnableCollision)
                {
                    for (int i = 0; i < secIdx.Length; i++)
                        colTris.Add(gVerts[secIdx[i]]);
                }
            }

            return new StaticMeshLayout(sections, arrayMesh);
        }

        // 3b) Build shared Godot ArrayMeshes for extracted USkeletalMeshes (Splicers, Turrets, Bots, Big Daddies!)
        var sharedSkelMeshes = new Dictionary<int, ArrayMesh>(level.SkeletalMeshes.Count);
        foreach (var (skelRef, skel) in level.SkeletalMeshes)
        {
            var arrayMesh = new ArrayMesh();
            var gVerts = ToGodotVectors(skel.Positions);
            var gNorms = ToGodotVectors(skel.Normals);
            var gUvs = ToGodotUvs(skel.Uvs);

            foreach (var sec in skel.Sections)
            {
                int idxCount = sec.TriangleCount * 3;
                var secIdx = new int[idxCount];
                Array.Copy(skel.Indices, sec.FirstIndex, secIdx, 0, idxCount);

                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = gVerts;
                arrays[(int)Mesh.ArrayType.Normal] = gNorms;
                arrays[(int)Mesh.ArrayType.TexUV] = gUvs;
                arrays[(int)Mesh.ArrayType.Index] = secIdx;

                int surfIdx = arrayMesh.GetSurfaceCount();
                arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                arrayMesh.SurfaceSetMaterial(surfIdx, matFactory.GetOrCreate(sec.MaterialRef, level));
            }
            if (arrayMesh.GetSurfaceCount() > 0)
                sharedSkelMeshes[skelRef] = arrayMesh;
        }

        ArrayMesh? wrenchMesh = level.WrenchMeshRef is int wr && sharedMeshes.TryGetValue(wr, out var wm) ? wm : null;
        ArrayMesh? pistolMesh = level.PistolMeshRef is int pr && sharedMeshes.TryGetValue(pr, out var pm) ? pm : null;

        // 4) Instantiate placed StaticMeshActors cleanly
        var propsRoot = new Node3D { Name = "StaticMeshes" };
        root.AddChild(propsRoot);
        var actorNodes = new Dictionary<int, List<Node3D>>(level.Instances.Count + level.Lights.Count);
        void RegisterNode(int actorRef, Node3D node)
        {
            if (!actorNodes.TryGetValue(actorRef, out var list))
                actorNodes[actorRef] = list = new List<Node3D>(2);
            list.Add(node);
        }
        int meshInstances = 0;
        var pickupRefs = level.Interactables.Where(item => PickupAim.IsCollectible(item.Kind))
            .Select(item => item.ActorExportRef).ToHashSet();
        var doorRefs = level.Doors.Select(d => d.ActorExportRef).ToHashSet();
        var skyInstances = new List<(PlacedMeshInstance Inst, ArrayMesh Mesh)>();
        var lightBeamMeshes = new List<MeshInstance3D>();
        var lightBoundRaw = new Dictionary<int, List<LightBoundMaterialTarget>>();
        var lightClonedCache = new Dictionary<(int LightExportRef, Material SourceMaterial), LightBoundMaterialTarget>();

        foreach (var inst in level.Instances)
        {
            if (!meshLayouts.TryGetValue(inst.StaticMeshRef, out var layouts))
                continue;

            var basis = new Basis(ToGodot(inst.BasisX), ToGodot(inst.BasisY), ToGodot(inst.BasisZ));
            if (MathF.Abs(basis.Determinant()) < 1e-6f) continue;

            var xform = new Transform3D(basis, ToGodot(inst.Position));
            var layout = layouts[0];
            if (inst.MaterialOverrideRefs.Count > 0)
            {
                var data = level.StaticMeshes[inst.StaticMeshRef];
                var drawable = data.Sections.Where(s => IsDrawable(inst.EffectiveMaterialRef(s))).ToArray();
                var cached = layouts.Find(candidate => drawable.AsSpan().SequenceEqual(candidate.Sections));
                if (cached is null)
                {
                    cached = BuildLayout(data, drawable);
                    layouts.Add(cached);
                }
                layout = cached;
            }
            var sections = layout.Sections;
            if (sections.Length == 0 && layouts[0].Sections.Length == 0) continue;

            if (!pickupRefs.Contains(inst.ActorExportRef) &&
                !doorRefs.Contains(inst.ActorExportRef) &&
                SkyZoneRenderer.IsSkyZonePosition(inst.Position, level.SkyZone?.Position))
            {
                if (layout.Mesh.GetSurfaceCount() > 0)
                    skyInstances.Add((inst, layout.Mesh));
                continue;
            }

            // Scripts can reveal a hidden pickup after its animated counterpart disappears.
            if (inst.Visible || pickupRefs.Contains(inst.ActorExportRef))
            {
                var mi = new MeshInstance3D
                {
                    Name = inst.ActorName,
                    Mesh = layout.Mesh,
                    Transform = xform,
                    Visible = inst.Visible,
                    Layers = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(inst.SpecialLitChannel)
                };
                bool castsShadow = false;
                bool hasLightBeam = false;
                for (int surface = 0; surface < sections.Length; surface++)
                {
                    var section = sections[surface];
                    int materialRef = inst.EffectiveMaterialRef(section);
                    if (materialRef != section.MaterialRef)
                        mi.SetSurfaceOverrideMaterial(surface, matFactory.GetOrCreate(materialRef, level));
                    if (level.Materials.TryGetValue(materialRef, out var material))
                    {
                        if (material.ShaderKind == MaterialShaderKind.LightBeam)
                            hasLightBeam = true;
                        if (material.ShaderKind is not (MaterialShaderKind.LightBeam or MaterialShaderKind.Fluid))
                            castsShadow = true;
                    }
                    else
                    {
                        castsShadow = true;
                    }
                }
                if (!castsShadow)
                    mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                if (hasLightBeam)
                    lightBeamMeshes.Add(mi);

                if (inst.MaterialLightBindings is { Count: > 0 })
                {
                    int surfaceCount = layout.Mesh.GetSurfaceCount();
                    foreach (var binding in inst.MaterialLightBindings)
                    {
                        int surface = -1;
                        for (int s = 0; s < sections.Length; s++)
                        {
                            if (sections[s].MaterialIndex == binding.MaterialSlot)
                            {
                                surface = s;
                                break;
                            }
                        }
                        if (surface < 0 && (uint)binding.MaterialSlot < (uint)surfaceCount)
                            surface = binding.MaterialSlot;
                        if ((uint)surface >= (uint)surfaceCount)
                            continue;

                        Material? sourceMat = mi.GetSurfaceOverrideMaterial(surface) ?? layout.Mesh.SurfaceGetMaterial(surface);
                        if (sourceMat is null)
                            continue;

                        var cloneKey = (binding.LightExportRef, sourceMat);
                        if (!lightClonedCache.TryGetValue(cloneKey, out var target))
                        {
                            if (GodotMaterialFactory.CloneForDynamicLightBinding(sourceMat) is not ShaderMaterial clonedShader)
                                continue;

                            Variant hasEmVar = clonedShader.GetShaderParameter("has_emissive");
                            Variant emEnergyVar = clonedShader.GetShaderParameter("emissive_energy");
                            Variant emColorVar = clonedShader.GetShaderParameter("emissive_color");
                            float baseEmEnergy = emEnergyVar.VariantType is Variant.Type.Float or Variant.Type.Int
                                ? emEnergyVar.AsSingle()
                                : 0f;
                            bool hasStaticEmissive = hasEmVar.VariantType == Variant.Type.Bool
                                && hasEmVar.AsBool()
                                && baseEmEnergy > 0.001f;
                            Color baseEmColor = emColorVar.VariantType == Variant.Type.Color
                                ? emColorVar.AsColor()
                                : Colors.White;

                            target = new LightBoundMaterialTarget(clonedShader, baseEmColor, baseEmEnergy, hasStaticEmissive);
                            lightClonedCache[cloneKey] = target;
                            if (!lightBoundRaw.TryGetValue(binding.LightExportRef, out var list))
                                lightBoundRaw[binding.LightExportRef] = list = new List<LightBoundMaterialTarget>(2);
                            list.Add(target);
                        }

                        mi.SetSurfaceOverrideMaterial(surface, target.Material);
                    }
                }

                propsRoot.AddChild(mi);
                RegisterNode(inst.ActorExportRef, mi);
                if (inst.Visible && sections.Length > 0) meshInstances++;
            }

            if (inst.Collidable && sharedShapes.TryGetValue(inst.StaticMeshRef, out var colShape))
            {
                var body = new StaticBody3D { Transform = xform };
                body.AddChild(new CollisionShape3D { Shape = colShape });
                propsRoot.AddChild(body);
                RegisterNode(inst.ActorExportRef, body);
                ulong bodyId = body.GetInstanceId();
                colliderMetadata.Add(bodyId, new(inst.Label ?? inst.ActorName, inst.ClassName,
                    inst.ActorExportRef, level.StaticMeshes[inst.StaticMeshRef].Name,
                    sections.Length > 0 ? inst.EffectiveMaterialRef(sections[0]) : 0, inst.StaticMeshRef));
                string? surfaceType = ResolveInstanceSurfaceType(inst, sections, level);
                if (!string.IsNullOrWhiteSpace(surfaceType))
                    colliderSurfaceTypes[bodyId] = surfaceType;
            }
        }

        // 4b) Instantiate placed world SkeletalMesh actors (ReactiveAnimatedMesh, Turnstiles, SecurityCameras, etc.)
        foreach (var sk in level.PlacedSkeletalInstances)
        {
            if (sk.ClassName.Contains("DeadBody", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!sharedSkelMeshes.TryGetValue(sk.SkeletalMeshRef, out var skMesh))
                continue;
            var basis = new Basis(ToGodot(sk.BasisX), ToGodot(sk.BasisY), ToGodot(sk.BasisZ));
            if (MathF.Abs(basis.Determinant()) < 1e-6f) continue;
            var xform = new Transform3D(basis, ToGodot(sk.Position));
            if (sk.Visible)
            {
                var mi = new MeshInstance3D
                {
                    Name = sk.ActorName,
                    Mesh = skMesh,
                    Transform = xform,
                    Layers = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(sk.SpecialLitChannel)
                };
                propsRoot.AddChild(mi);
                RegisterNode(sk.ActorExportRef, mi);
                meshInstances++;
            }
        }

        // 4c) Build BlockingVolume colliders. BlockingVolumeLayer (player collision) takes volumes that stop swept
        // shapes; BlockingVolumeTraceLayer (GameTraceMask) takes volumes that stop zero-extent traces.
        var blockingVolumeBodies = new Dictionary<int, CollisionObject3D>();
        var blockingVolumeShapes = new Dictionary<int, CollisionShape3D>();
        var blockingVolumesRoot = new Node3D { Name = "BlockingVolumes" };
        root.AddChild(blockingVolumesRoot);

        foreach (var vol in level.Volumes)
        {
            if (vol.Kind != LevelVolumeKind.Blocking)
                continue;

            bool initiallyDisabled = vol.InitiallyDisabled || (!vol.BlockPlayers && !vol.BlockActors);
            Shape3D shape;
            Vector3 shapePos = Vector3.Zero;
            if (vol.CollisionTriangles.Length >= 3)
            {
                shape = new ConcavePolygonShape3D
                {
                    Data = ToGodotVectors(vol.CollisionTriangles),
                    BackfaceCollision = true
                };
            }
            else
            {
                shape = new BoxShape3D
                {
                    Size = new Vector3(
                        MathF.Max(0.1f, vol.HalfExtents.X * 2f),
                        MathF.Max(0.1f, vol.HalfExtents.Y * 2f),
                        MathF.Max(0.1f, vol.HalfExtents.Z * 2f))
                };
                shapePos = ToGodot(vol.Position);
            }

            var body = new StaticBody3D
            {
                Name = vol.Name,
                CollisionLayer =
                    (BlockingVolumeTraceRules.BlocksSweeps(vol) ? ScriptedPropSurfaces.BlockingVolumeLayer : 0u) |
                    (BlockingVolumeTraceRules.BlocksLines(vol) ? ScriptedPropSurfaces.BlockingVolumeTraceLayer : 0u),
                CollisionMask = 0u,
                InputRayPickable = false
            };
            var shapeNode = new CollisionShape3D
            {
                Shape = shape,
                Position = shapePos,
                Disabled = initiallyDisabled
            };
            body.AddChild(shapeNode);
            blockingVolumesRoot.AddChild(body);
            blockingVolumeBodies[vol.ExportRef] = body;
            blockingVolumeShapes[vol.ExportRef] = shapeNode;
            RegisterNode(vol.ExportRef, body);
            colliderMetadata.Add(body.GetInstanceId(), new(
                vol.Label ?? vol.Name,
                vol.ClassName,
                vol.ExportRef,
                vol.Name,
                0));
        }

        // 4d) Build SkyZone SubViewport + PF_FakeBackdrop sky portal cutouts
        BspModel? loadedBspModel = null;
        if (level.Package is not null)
        {
            try
            {
                var link = BspModelReader.ReadLevelLink(level.Package);
                loadedBspModel = BspModelReader.ReadBspModel(level.Package, link.ModelExportRef);
            }
            catch (InvalidDataException)
            {
                // Synthetic test packages without full BSP data skip BSP zone/sky portal extraction cleanly.
            }
        }

        SkyZoneRenderer? skyZoneRenderer = null;
        if (level.SkyZone is { } skyZoneData && skyInstances.Count > 0 && loadedBspModel is not null)
        {
            try
            {
                var fakeBackdropSurfaces = BspModelReader.BuildFakeBackdropGeometry(loadedBspModel, matRef =>
                {
                    if (matRef > 0 && level.Materials.TryGetValue(matRef, out var mat))
                        return (mat.SourceWidth, mat.SourceHeight);
                    return (256, 256);
                });
                if (fakeBackdropSurfaces.Count > 0)
                {
                    skyZoneRenderer = new SkyZoneRenderer();
                    skyZoneRenderer.Initialize(level, skyZoneData, fakeBackdropSurfaces, skyInstances, matFactory);
                    root.AddChild(skyZoneRenderer);
                }
            }
            catch (InvalidDataException)
            {
                // Synthetic test packages without full BSP data skip sky portal extraction cleanly.
            }
        }

        // 4e) Build localized coastal FogVolumes for deep exterior FluidVolumes (e.g. shoreline mist above water)
        var coastalFogVolumes = new List<FogVolume>();
        var coastalFogRoot = new Node3D { Name = "CoastalFog" };
        root.AddChild(coastalFogRoot);
        FogMaterial? sharedCoastalFogMat = null;
        foreach (var vol in level.Volumes)
        {
            if (vol.Kind != LevelVolumeKind.Fluid || vol.InitiallyDisabled)
                continue;
            if (vol.HalfExtents.X < 8f || vol.HalfExtents.Z < 8f || vol.HalfExtents.Y < 0.8f)
                continue;

            sharedCoastalFogMat ??= new FogMaterial
            {
                Albedo = new Color(0.18f, 0.22f, 0.28f),
                Emission = new Color(0.002f, 0.003f, 0.004f),
                Density = 0.004f,
                EdgeFade = 0.75f
            };

            float waterTopY = vol.Position.Y + vol.HalfExtents.Y;
            var fogVol = new FogVolume
            {
                Name = $"CoastalFog_{vol.Name}",
                Shape = RenderingServer.FogVolumeShape.Box,
                Size = new Vector3(vol.HalfExtents.X * 2f, 2.0f, vol.HalfExtents.Z * 2f),
                Position = new Vector3(vol.Position.X, waterTopY + 0.35f, vol.Position.Z),
                Material = sharedCoastalFogMat
            };
            coastalFogRoot.AddChild(fogVol);
            coastalFogVolumes.Add(fogVol);
        }

        // 4f) Build low-lying dock/floor mist FogVolumes data-driven from placed MistLow / Arc_KillFog emitters
        var zonesByNumber = new Dictionary<int, ZoneAtmosphereProfile>(level.Zones.Count);
        foreach (var z in level.Zones)
            if (z.ZoneNumber >= 0) zonesByNumber.TryAdd(z.ZoneNumber, z);

        var mistFogVolumes = new List<FogVolume>();
        var mistFogRoot = new Node3D { Name = "MistLowFog" };
        root.AddChild(mistFogRoot);
        AtmosphereDirector? zoneResolver = loadedBspModel is not null && level.Zones.Count > 0
            ? new AtmosphereDirector(level, loadedBspModel)
            : null;
        FogMaterial? sharedMistFogMat = null;
        FogMaterial? sharedShorelineMistMat = null;
        foreach (var em in level.PlacedEmitters)
        {
            if (em.InitiallyHidden)
                continue;

            bool isLowMist =
                (em.Tag?.Contains("MistLow", StringComparison.OrdinalIgnoreCase) ?? false) ||
                (em.Label?.Contains("MistLow", StringComparison.OrdinalIgnoreCase) ?? false) ||
                ((em.Tag?.Equals("Arc_KillFog", StringComparison.OrdinalIgnoreCase) ?? false) &&
                 !em.ActorName.Contains("Dust", StringComparison.OrdinalIgnoreCase));
            if (!isLowMist)
                continue;

            ZoneAtmosphereProfile? emZone = zoneResolver?.ResolveZoneAt(em.Position)
                                            ?? ResolveNearestZone(em.Position, level.Zones);
            bool isOutdoorShorelineMist = IsOutdoorNightOceanZone(emZone) &&
                                          (em.Tag?.Equals("Arc_KillFog", StringComparison.OrdinalIgnoreCase) ?? false);
            FogMaterial mistMat;
            Vector3 mistSize;
            Vector3 mistOffset;
            if (isOutdoorShorelineMist)
            {
                sharedShorelineMistMat ??= new FogMaterial
                {
                    Albedo = new Color(0.38f, 0.46f, 0.58f),
                    Emission = new Color(0.028f, 0.036f, 0.048f),
                    Density = 0.034f,
                    EdgeFade = 0.88f
                };
                mistMat = sharedShorelineMistMat;
                mistSize = new Vector3(15.5f, 2.8f, 15.5f);
                mistOffset = new Vector3(0f, 0.35f, 0f);
            }
            else
            {
                sharedMistFogMat ??= new FogMaterial
                {
                    Albedo = new Color(0.48f, 0.52f, 0.56f),
                    Emission = new Color(0.03f, 0.035f, 0.04f),
                    Density = 0.075f,
                    EdgeFade = 0.75f
                };
                mistMat = sharedMistFogMat;
                mistSize = new Vector3(6.0f, 1.4f, 6.0f);
                mistOffset = new Vector3(0f, 0.45f, 0f);
            }

            var mistVol = new FogVolume
            {
                Name = $"MistLow_{em.ActorName}",
                Shape = RenderingServer.FogVolumeShape.Box,
                Size = mistSize,
                Position = ToGodot(em.Position) + mistOffset,
                Material = mistMat
            };
            mistFogRoot.AddChild(mistVol);
            mistFogVolumes.Add(mistVol);
        }

        // 5) Clustered Forward+ Lighting — place ALL map lights with GPU DistanceFade culling!
        // Only lights within ~38m of the camera shade fragments, so every room has full Rapture lighting at high FPS.
        // Hero beacons (IsHeroBeacon) bypass DistanceFade and keep their long authored range.
        var lightsRoot = new Node3D { Name = "Lights" };
        root.AddChild(lightsRoot);

        var orderedLights = level.Lights
            .OrderByDescending(l => (l.IsHeroBeacon ? 3.0f : l.CastShadows ? 2.2f : 1f) * l.Brightness * l.RangeMeters)
            .ToList();

        int placedLights = 0, shadowedLights = 0;
        const int MaxLights = 1200;
        const int MaxShadowedLights = 12;
        var heroBeaconLights = new List<Light3D>();
        var rotatingLights = new List<RotatingLightNode>();

        foreach (var l in orderedLights)
        {
            if (placedLights >= MaxLights) break;
            bool isDirectional = l.Kind == LevelLightKind.Directional;
            if (!isDirectional && l.RangeMeters <= 0.01f) continue;
            if (isDirectional && l.SpecialLitChannel != 0) continue;
            if (SkyZoneRenderer.IsSkyZoneLight(l, level.SkyZone)) continue;
            var color = new Color(l.Color.Rf, l.Color.Gf, l.Color.Bf);
            bool isSpot = !isDirectional && (l.Kind == LevelLightKind.Spot || l.ProjectionTextureRef > 0);
            bool isExtendedLight = l.IsHeroBeacon || l.RangeMeters >= 22f;
            ZoneAtmosphereProfile? lightZone = isDirectional ? null : ResolveLightZone(l, level.Zones, zonesByNumber);
            bool isLongVistaLight = !isDirectional && IsLongVistaZone(lightZone);
            bool isDeepSeaVistaLight = !isDirectional && IsDeepSeaVistaZone(lightZone);
            bool isNightOceanLight = !isDirectional && IsOutdoorNightOceanZone(lightZone);
            bool isDenseUnderwaterLight = !isDirectional && IsDenseUnderwaterZone(lightZone);
            bool isNightOceanCompactFixture = isNightOceanLight && !isSpot && !l.IsHeroBeacon &&
                                              l.RangeMeters <= 6.0f && l.Brightness is >= 0.35f and <= 1.5f;
            bool bypassDistanceFade = l.IsHeroBeacon || isLongVistaLight;
            float distanceFadeBegin = isExtendedLight
                ? MathF.Max(68f, l.RangeMeters * 1.6f)
                : 26f;
            float distanceFadeLength = isExtendedLight
                ? MathF.Max(18f, distanceFadeBegin * 0.25f)
                : 10f;
            var compactFixture = isNightOceanCompactFixture
                ? Ue2PbrMaterialRules.ComputeNightOceanCompactFixtureLight(l.RangeMeters, l.Brightness)
                : default;
            float range = l.IsHeroBeacon
                ? Math.Clamp(l.RangeMeters, 1.5f, 500f)
                : (isNightOceanCompactFixture
                    ? compactFixture.RangeMeters
                    : (isDeepSeaVistaLight
                        ? Math.Clamp(l.RangeMeters * Ue2PbrMaterialRules.ComputeLongVistaRangeScale(l.RangeMeters), 1.5f, 120f)
                        : (isDenseUnderwaterLight
                            ? Math.Clamp(l.RangeMeters, 1.5f, 26f)
                            : (isNightOceanLight
                                ? Math.Clamp(l.RangeMeters * 1.12f, 1.5f, 44f)
                                : Math.Clamp(l.RangeMeters * (isExtendedLight ? 1.35f : 1.18f),
                                    1.5f, isExtendedLight ? 56f : 34f)))));
            bool initialEnabled = l.LightType != 0 && l.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;
            float vistaEnergyMult = ComputePlacedLightEnergyScale(l, lightZone);
            float energy = initialEnabled
                ? (isDirectional ? DirectionalEnergy(l.Brightness) : OmniEnergy(l.Brightness) * vistaEnergyMult)
                : 0f;
            float effectiveEnergy = isSpot && initialEnabled ? SpotEnergy(l.Brightness) * vistaEnergyMult : energy;
            bool enableShadow = shadowedLights < MaxShadowedLights && initialEnabled && l.CastShadows &&
                                l.RangeMeters >= 4.0f && effectiveEnergy >= 0.85f;
            uint lightCullMask = Ue2PbrMaterialRules.ComputeSpecialLitLightCullMask(l.SpecialLitChannel);
            float volFogEnergy = l.SpecialLitChannel != 0
                ? 0f
                : (isDeepSeaVistaLight
                    ? Ue2PbrMaterialRules.ComputeDeepSeaVistaVolumetricFogEnergy(isSpot, enableShadow, l.RangeMeters, l.SpecialLitChannel)
                    : (isNightOceanCompactFixture ? compactFixture.VolumetricFogEnergy : 1.0f));

            Light3D placedLightNode;
            if (isDirectional)
            {
                var sun = new DirectionalLight3D
                {
                    Name = l.ActorName,
                    LightColor = color,
                    LightEnergy = energy,
                    ShadowEnabled = true,
                    ShadowBlur = 1.4f,
                    DirectionalShadowMaxDistance = 120f,
                    Visible = initialEnabled
                };
                var dir = ToGodot(l.Direction);
                if (dir.LengthSquared() > 1e-4f)
                {
                    var up = MathF.Abs(dir.Normalized().Dot(Vector3.Up)) > 0.95f ? Vector3.Right : Vector3.Up;
                    sun.LookAtFromPosition(Vector3.Zero, dir, up);
                }
                lightsRoot.AddChild(sun);
                RegisterNode(l.ActorExportRef, sun);
                placedLightNode = sun;
            }
            else if (isSpot)
            {
                var projectorTex = l.ProjectionTextureRef > 0 ? matFactory.GetTexture(l.ProjectionTextureRef, level) : null;
                bool isArchitecturalSpot = l.RangeMeters >= 16f && projectorTex is null;
                float effectiveSpotAngle = isArchitecturalSpot
                    ? SpotAngle(l.ConeDegrees * 1.38f)
                    : SpotAngle(l.ConeDegrees);
                var spot = new SpotLight3D
                {
                    Name = l.ActorName,
                    Position = ToGodot(l.Position),
                    LightColor = color,
                    LightEnergy = effectiveEnergy,
                    SpotRange = range,
                    SpotAngle = effectiveSpotAngle,
                    SpotAngleAttenuation = isArchitecturalSpot ? 0.45f : 0.65f,
                    SpotAttenuation = isDeepSeaVistaLight && !l.IsHeroBeacon
                        ? Ue2PbrMaterialRules.ComputeLongVistaSpotAttenuation(l.RangeMeters, projectorTex is not null)
                        : SpotAttenuation(l.RangeMeters, l.IsHeroBeacon, projectorTex is not null),
                    LightProjector = projectorTex,
                    LightCullMask = lightCullMask,
                    LightVolumetricFogEnergy = volFogEnergy,
                    ShadowEnabled = enableShadow,
                    ShadowBlur = 1.3f,
                    Visible = initialEnabled,
                    DistanceFadeEnabled = !bypassDistanceFade,
                    DistanceFadeBegin = distanceFadeBegin,
                    DistanceFadeShadow = 18f,
                    DistanceFadeLength = distanceFadeLength,
                };
                var dir = ToGodot(l.Direction);
                if (dir.LengthSquared() > 1e-4f)
                {
                    var up = MathF.Abs(dir.Normalized().Dot(Vector3.Up)) > 0.95f ? Vector3.Right : Vector3.Up;
                    spot.LookAtFromPosition(spot.Position, spot.Position + dir, up);
                }
                lightsRoot.AddChild(spot);
                RegisterNode(l.ActorExportRef, spot);
                placedLightNode = spot;
            }
            else
            {
                var omni = new OmniLight3D
                {
                    Name = l.ActorName,
                    Position = ToGodot(l.Position),
                    LightColor = color,
                    LightEnergy = energy,
                    OmniRange = range,
                    OmniAttenuation = isDeepSeaVistaLight && !l.IsHeroBeacon
                        ? Ue2PbrMaterialRules.ComputeLongVistaOmniAttenuation(l.RangeMeters)
                        : (isNightOceanCompactFixture
                            ? compactFixture.Attenuation
                            : OmniAttenuation(l.RangeMeters, l.IsHeroBeacon)),
                    LightSpecular = isNightOceanCompactFixture ? compactFixture.SpecularScale : 0.5f,
                    LightCullMask = lightCullMask,
                    LightVolumetricFogEnergy = volFogEnergy,
                    OmniShadowMode = OmniLight3D.ShadowMode.DualParaboloid,
                    ShadowEnabled = enableShadow,
                    ShadowBlur = 1.3f,
                    Visible = initialEnabled,
                    DistanceFadeEnabled = !bypassDistanceFade,
                    DistanceFadeBegin = distanceFadeBegin,
                    DistanceFadeShadow = 18f,
                    DistanceFadeLength = distanceFadeLength,
                };
                lightsRoot.AddChild(omni);
                RegisterNode(l.ActorExportRef, omni);
                placedLightNode = omni;
            }

            if (l.IsHeroBeacon)
                heroBeaconLights.Add(placedLightNode);
            if (l.RotationRateDegreesPerSec is { } rotRate)
                rotatingLights.Add(new RotatingLightNode(placedLightNode, ToGodot(rotRate)));

            placedLights++;
            if (enableShadow) shadowedLights++;
        }

        // 6) Collect spawn landmarks: Primary PlayerStart at index 0 + remaining starts + well-lit walkable PathNodes (F7 landmark tour!)
        // In UE2.5, PlayerStart.Location is the capsule center (~0.80m above feet); DeepSeaApp snaps onto a solid floor if present.
        var landmarks = new List<LevelLandmark>();
        var primaryStart = level.SelectPrimaryPlayerStart();
        if (primaryStart is not null)
        {
            string startLabel = !string.IsNullOrWhiteSpace(primaryStart.Label) ? primaryStart.Label : primaryStart.ActorName;
            landmarks.Add(new LevelLandmark(startLabel, ToGodot(primaryStart.Position), primaryStart.YawRadians));
        }
        foreach (var ps in level.PlayerStarts)
        {
            if (primaryStart is not null && ps.ActorExportRef == primaryStart.ActorExportRef) continue;
            string psLabel = !string.IsNullOrWhiteSpace(ps.Label) ? ps.Label : ps.ActorName;
            landmarks.Add(new LevelLandmark(psLabel, ToGodot(ps.Position), ps.YawRadians));
        }

        if (level.WalkableNodes.Count > 0)
        {
            var gNodes = level.WalkableNodes.Select(ToGodot).ToList();
            var gLights = level.Lights.Select(l => (Pos: ToGodot(l.Position), Score: l.Brightness * Math.Min(l.RangeMeters, 15f))).ToList();

            // Rank PathNodes by local nearby light richness so the landmark tour jumps directly into iconic lit Rapture rooms!
            var rankedNodes = gNodes
                .Select((pos, idx) =>
                {
                    float lightSum = 0f;
                    foreach (var lt in gLights)
                    {
                        float d2 = pos.DistanceSquaredTo(lt.Pos);
                        if (d2 < 144f) lightSum += lt.Score / (1f + d2 * 0.15f);
                    }
                    return (Pos: pos, Score: lightSum);
                })
                .OrderByDescending(x => x.Score)
                .ToList();

            int roomNum = 1;
            foreach (var cand in rankedNodes)
            {
                if (landmarks.Count >= 10) break;
                if (landmarks.Any(existing => existing.Position.DistanceTo(cand.Pos) < 22f))
                    continue;

                // Aim horizontally toward a neighboring PathNode 5..18m away (looks straight down the room/hall!)
                float yaw = 0f;
                var lookTarget = gNodes
                    .Where(other =>
                    {
                        float d = cand.Pos.DistanceTo(other);
                        return d >= 5f && d <= 18f && MathF.Abs(other.Y - cand.Pos.Y) < 2.2f;
                    })
                    .OrderBy(other => cand.Pos.DistanceTo(other))
                    .FirstOrDefault();
                if (lookTarget != Vector3.Zero)
                {
                    var dir = lookTarget - cand.Pos;
                    yaw = MathF.Atan2(-dir.X, -dir.Z);
                }

                landmarks.Add(new LevelLandmark($"Room {roomNum++}", cand.Pos + new Vector3(0, 0.15f, 0), yaw));
            }
        }
        else
        {
            var interiorRoomLights = level.Lights
                .Where(l => l.RangeMeters is >= 4.0f and <= 18.0f && l.Brightness >= 0.75f)
                .OrderByDescending(l => l.Brightness * l.RangeMeters);
            foreach (var l in interiorRoomLights)
            {
                if (landmarks.Count >= 8) break;
                var lp = ToGodot(l.Position);
                if (landmarks.All(existing => existing.Position.DistanceTo(lp) > 20f))
                    landmarks.Add(new LevelLandmark($"Room ({l.ActorName})", lp - new Vector3(0, 1.35f, 0), 0f));
            }
        }

        // Prefer PlayerStart1 if present (in Welcome/Medical, PlayerStart0 is often inside an unspawned Bathysphere/airlock!)
        // Also append one landmark facing a live Splicer/Enemy spawn for easy combat testing via the landmark tour!
        var firstSkelEnemy = level.EnemySpawns.FirstOrDefault(e => e.SkeletalMeshRef > 0 && e.Kind == EnemySpawnKind.Splicer)
                          ?? level.EnemySpawns.FirstOrDefault(e => e.SkeletalMeshRef > 0);
        if (firstSkelEnemy is not null)
        {
            var ep = ToGodot(firstSkelEnemy.Position);
            var forward = new Vector3(-MathF.Sin(firstSkelEnemy.YawRadians), 0f, -MathF.Cos(firstSkelEnemy.YawRadians));
            var viewPos = ep + forward * 3.8f + new Vector3(0f, 0.25f, 0f);
            float lookYaw = MathF.Atan2(-(ep.X - viewPos.X), -(ep.Z - viewPos.Z));
            landmarks.Add(new LevelLandmark($"Enemy ({firstSkelEnemy.Label})", viewPos, lookYaw));
        }

        // Add a landmark facing a Big Daddy when present on the map (for landmark tour & visual shader/attachment checks)
        var firstBigDaddy = level.EnemySpawns.FirstOrDefault(e => e.Kind == EnemySpawnKind.BigDaddy);
        if (firstBigDaddy is not null)
        {
            var bp = ToGodot(firstBigDaddy.Position);
            var bFwd = new Vector3(-MathF.Sin(firstBigDaddy.YawRadians), 0f, -MathF.Cos(firstBigDaddy.YawRadians));
            var viewPos = bp + bFwd * 4.2f + new Vector3(0f, 0.35f, 0f);
            float lookYaw = MathF.Atan2(-(bp.X - viewPos.X), -(bp.Z - viewPos.Z));
            landmarks.Add(new LevelLandmark($"BigDaddy ({firstBigDaddy.Label})", viewPos, lookYaw));
        }

        // Add a landmark facing the first shockable door (e.g. TunnelEntranceDoor + LoungeDoorControl) for easy inspection!
        var shockDoor = level.Doors.FirstOrDefault(d => d.IsShockable)
                     ?? level.Doors.FirstOrDefault(d => d.SkeletalMeshRef > 0 || d.StaticMeshRef > 0);
        if (shockDoor is not null)
        {
            var dp = ToGodot(shockDoor.Position);
            Vector3 doorFwd = shockDoor.BasisX is { } dbx && dbx.LengthSquared() > 1e-4f
                ? ToGodot(dbx).Normalized()
                : new Vector3(-MathF.Sin(shockDoor.YawRadians), 0f, -MathF.Cos(shockDoor.YawRadians));
            var viewPos = dp + doorFwd * 3.6f + new Vector3(0f, 0.35f, 0f);
            float lookYaw = MathF.Atan2(-(dp.X - viewPos.X), -(dp.Z - viewPos.Z));
            landmarks.Add(new LevelLandmark($"Door ({shockDoor.Label})", viewPos, lookYaw));
        }

        // Add a landmark for a multi-leaf door (e.g. WelcomeDoors / SlidingStoreDoors) if distinct from shockDoor
        var doubleDoor = level.Doors.FirstOrDefault(d => d.Attachments.Count >= 2 && d != shockDoor);
        if (doubleDoor is not null)
        {
            var dp = ToGodot(doubleDoor.Position);
            Vector3 doorFwd = doubleDoor.BasisX is { } dbx && dbx.LengthSquared() > 1e-4f
                ? ToGodot(dbx).Normalized()
                : new Vector3(-MathF.Sin(doubleDoor.YawRadians), 0f, -MathF.Cos(doubleDoor.YawRadians));
            var viewPos = dp + doorFwd * 3.8f + new Vector3(0f, 0.35f, 0f);
            float lookYaw = MathF.Atan2(-(dp.X - viewPos.X), -(dp.Z - viewPos.Z));
            landmarks.Add(new LevelLandmark($"DoubleDoor ({doubleDoor.Label})", viewPos, lookYaw));
        }

        // Add a landmark facing an iconic animated world setpiece (e.g. AnimatedShutters, GathererGirl, ElevatorFall, BHDoorBuckle)
        var setpiece = level.PlacedSkeletalInstances.FirstOrDefault(sk =>
            sk.Visible &&
            ((sk.Label ?? sk.ActorName).Contains("Shutter", StringComparison.OrdinalIgnoreCase) ||
             (sk.Label ?? sk.ActorName).Contains("Gatherer", StringComparison.OrdinalIgnoreCase) ||
             (sk.Label ?? sk.ActorName).Contains("ElevatorFall", StringComparison.OrdinalIgnoreCase) ||
             (sk.Label ?? sk.ActorName).Contains("BHDoorBuckle", StringComparison.OrdinalIgnoreCase)));
        if (setpiece is not null)
        {
            var spPos = ToGodot(setpiece.Position);
            var spFwd = ToGodot(setpiece.BasisX).LengthSquared() > 1e-4f ? ToGodot(setpiece.BasisX).Normalized() : Vector3.Forward;
            var viewPos = spPos + spFwd * 3.6f + new Vector3(0f, 0.45f, 0f);
            float lookYaw = MathF.Atan2(-(spPos.X - viewPos.X), -(spPos.Z - viewPos.Z));
            landmarks.Add(new LevelLandmark($"Setpiece ({setpiece.Label ?? setpiece.ActorName})", viewPos, lookYaw));
        }

        var lightBoundMaterials = new Dictionary<int, IReadOnlyList<LightBoundMaterialTarget>>(lightBoundRaw.Count);
        if (lightBoundRaw.Count > 0)
        {
            var lightsByRef = new Dictionary<int, LevelLight>(level.Lights.Count);
            foreach (var l in level.Lights)
                lightsByRef.TryAdd(l.ActorExportRef, l);

            foreach (var (lightRef, targets) in lightBoundRaw)
            {
                lightBoundMaterials[lightRef] = targets;
                if (lightsByRef.TryGetValue(lightRef, out var boundLight))
                {
                    ApplyBoundMaterialLightState(
                        targets,
                        boundLight.LightType != 0 && boundLight.Brightness > 0.01f,
                        boundLight.Brightness,
                        new Color(boundLight.Color.Rf, boundLight.Color.Gf, boundLight.Color.Bf));
                }
            }
        }

        var initial = landmarks.Count > 0 ? landmarks[0] : new LevelLandmark("Origin", new Vector3(0, 2, 0), 0f);

        var scenery = RemasteredSceneryOverlayBuilder.Attach(root, overlay, level.SkyZone, skyZoneRenderer?.SkyViewport);
        return new BuiltLevel(root, worldEnv, fillLight, initial.Position, initial.Yaw, landmarks, actorNodes,
            sharedMeshes, sharedShapes, sharedSkelMeshes, matFactory, wrenchMesh, pistolMesh, meshInstances,
            placedLights, shadowedLights, colliderMetadata)
        {
            RemasteredSceneryStaticCount = scenery.Static,
            RemasteredScenerySkeletalCount = scenery.Skeletal,
            RemasteredSceneryAnimator = scenery.Animator,
            BlockingVolumeBodies = blockingVolumeBodies,
            BlockingVolumeShapes = blockingVolumeShapes,
            SkyZone = skyZoneRenderer,
            HeroBeaconLights = heroBeaconLights,
            RotatingLights = rotatingLights,
            LightBeamMeshes = lightBeamMeshes,
            CoastalFogVolumes = coastalFogVolumes,
            MistFogVolumes = mistFogVolumes,
            LightBoundMaterials = lightBoundMaterials,
            ColliderSurfaceTypes = colliderSurfaceTypes
        };
    }

    internal static void ApplyBoundMaterialLightState(
        IReadOnlyList<LightBoundMaterialTarget> targets,
        bool enabled,
        float brightness,
        Color lightColor)
    {
        bool active = enabled && float.IsFinite(brightness) && brightness > 0.01f;
        float staticMult = active ? Math.Clamp(brightness * 1.35f, 0.35f, 4.2f) : 0.0f;
        float dynScale = active ? Math.Clamp(brightness * 1.4f, 0.45f, 3.2f) : 0.0f;
        var tint = new Vector3(lightColor.R, lightColor.G, lightColor.B);
        var dynColor = active ? tint * dynScale : Vector3.Zero;

        foreach (var target in targets)
        {
            if (!GodotObject.IsInstanceValid(target.Material))
                continue;

            if (!active)
            {
                target.Material.SetShaderParameter("emissive_override_multiplier", 0.0f);
                target.Material.SetShaderParameter("dynamic_light_emissive", Vector3.Zero);
            }
            else if (target.HasStaticEmissive)
            {
                target.Material.SetShaderParameter("emissive_override_multiplier", staticMult);
                target.Material.SetShaderParameter("emissive_override_tint", tint);
                target.Material.SetShaderParameter("dynamic_light_emissive", Vector3.Zero);
            }
            else
            {
                target.Material.SetShaderParameter("emissive_override_multiplier", 1.0f);
                target.Material.SetShaderParameter("dynamic_light_emissive", dynColor);
            }
        }
    }

    public static FogVolume CreateCoastalFogVolume(
        Vector3 center,
        Vector3 size,
        Color? albedo = null,
        float density = 0.014f,
        float edgeFade = 0.70f)
    {
        var fogColor = albedo ?? new Color(0.24f, 0.34f, 0.42f);
        return new FogVolume
        {
            Shape = RenderingServer.FogVolumeShape.Box,
            Size = new Vector3(MathF.Max(0.5f, size.X), MathF.Max(0.5f, size.Y), MathF.Max(0.5f, size.Z)),
            Position = center,
            Material = new FogMaterial
            {
                Albedo = fogColor,
                Emission = new Color(fogColor.R * 0.14f, fogColor.G * 0.15f, fogColor.B * 0.17f),
                Density = Math.Clamp(density, 0.001f, 0.1f),
                EdgeFade = Math.Clamp(edgeFade, 0.05f, 1.0f)
            }
        };
    }

    private static string? ResolveInstanceSurfaceType(
        PlacedMeshInstance inst,
        StaticMeshSection[] sections,
        BsmLevelData level)
    {
        foreach (var section in sections)
        {
            if (!section.EnableCollision) continue;
            int matRef = inst.EffectiveMaterialRef(section);
            if (level.Materials.TryGetValue(matRef, out var rm) && !string.IsNullOrWhiteSpace(rm.SurfaceType))
                return rm.SurfaceType;
        }
        foreach (var section in sections)
        {
            int matRef = inst.EffectiveMaterialRef(section);
            if (level.Materials.TryGetValue(matRef, out var rm) && !string.IsNullOrWhiteSpace(rm.SurfaceType))
                return rm.SurfaceType;
        }
        return null;
    }

    public static void ApplyZoneAtmosphere(
        Godot.Environment? environment,
        UnrealColor ambientColor,
        UnrealColor fogColor,
        float fogDensity = 0.0085f,
        float fogLength = 38f,
        float ambientEnergyScale = 1f)
    {
        if (environment is null || environment.TonemapMode == Godot.Environment.ToneMapper.Linear)
            return;

        var ambColor = ClampAmbientColor(ambientColor);
        var clampedFog = ClampFogColor(fogColor);
        environment.AmbientLightColor = ambColor;
        if (float.IsFinite(ambientEnergyScale))
        {
            float baseEnergy = Math.Clamp(0.30f * ambientEnergyScale, 0.04f, 0.55f);
            // Zones that author an explicit non-black AmbientColor (sum >= 60) with low
            // AmbientHighMultiplier (ambientEnergyScale < 0.50, e.g. Lighthouse dock ZoneInfo6/12)
            // retain readable masonry & exterior hull fill without altering indoor reverb zones
            // (whose scale is already >= 0.94) or pitch-black rooms.
            if (ambientEnergyScale < 0.50f && (ambientColor.R + ambientColor.G + ambientColor.B) >= 60)
                baseEnergy = MathF.Max(baseEnergy, 1.35f);
            environment.AmbientLightEnergy = baseEnergy;
        }
        environment.VolumetricFogAlbedo = clampedFog;
        bool isDeepCanyon = float.IsFinite(fogLength) && fogLength >= 120f;
        environment.VolumetricFogEmission = isDeepCanyon
            ? new Color(0.015f, 0.045f, 0.042f)
            : new Color(clampedFog.R * 0.18f, clampedFog.G * 0.22f, clampedFog.B * 0.20f);
        if (float.IsFinite(fogDensity) && fogDensity > 0f)
            environment.VolumetricFogDensity = Math.Clamp(fogDensity, 0.002f, 0.03f);
        if (float.IsFinite(fogLength) && fogLength > 0f)
            environment.VolumetricFogLength = Math.Clamp(fogLength, 16f, 220f);
    }

    public static void ApplyZoneAtmosphere(
        Godot.Environment? environment,
        UnrealColor ambientColor,
        UnrealColor fogColor,
        bool distanceFogEnabled,
        float fogStartMeters,
        float fogEndMeters,
        float maxFogContribution,
        bool isOutdoorZone,
        float ambientEnergyScale = 1f,
        bool suppressOutdoorAmbient = false,
        SkyZoneRenderer? skyZone = null)
    {
        if (environment is null || environment.TonemapMode == Godot.Environment.ToneMapper.Linear)
            return;

        float safeEnd = float.IsFinite(fogEndMeters) && fogEndMeters > 0f ? fogEndMeters : 80f;
        float safeStart = float.IsFinite(fogStartMeters) && fogStartMeters >= 0f ? fogStartMeters : 0f;
        float contrib = float.IsFinite(maxFogContribution) ? Math.Clamp(maxFogContribution, 0f, 1f) : 0f;

        bool isDenseUnderwater = distanceFogEnabled && isOutdoorZone && safeEnd <= 30f && contrib >= 0.85f;
        bool isDeepSeaVista = !isDenseUnderwater && distanceFogEnabled && isOutdoorZone && safeEnd >= 200f &&
                              contrib >= 0.25f && (fogColor.Gf >= 0.20f || fogColor.Bf >= 0.20f);
        bool isDeepCanyon = distanceFogEnabled && safeEnd >= 120f;

        float volLength;
        float volDensity;
        if (isDenseUnderwater)
        {
            volLength = Math.Clamp(safeEnd * 1.25f, 18f, 34f);
            volDensity = 0.024f;
        }
        else if (isDeepCanyon)
        {
            volLength = Math.Clamp(safeEnd, 60f, 220f);
            volDensity = Math.Clamp(0.0032f + contrib * 0.0053f, 0.0032f, 0.0085f);
        }
        else
        {
            skyZone?.SetUnderwaterFog(0f, Colors.Black);
            volLength = distanceFogEnabled ? Math.Clamp(safeEnd, 18f, 60f) : 38f;
            volDensity = distanceFogEnabled
                ? Math.Clamp(0.0085f + contrib * 0.006f, 0.004f, 0.022f)
                : 0.0085f;
        }

        ApplyZoneAtmosphere(environment, ambientColor, fogColor, volDensity, volLength, ambientEnergyScale);

        if (isDenseUnderwater)
        {
            var uwFog = new Color(
                MathF.Max(fogColor.Rf, 0.085f),
                MathF.Max(fogColor.Gf, 0.175f),
                MathF.Max(fogColor.Bf, 0.142f));
            environment.BackgroundColor = uwFog;
            environment.BackgroundEnergyMultiplier = 1.0f;
            environment.AmbientLightColor = new Color(0.10f, 0.20f, 0.17f);
            environment.AmbientLightEnergy = 0.38f;
            environment.VolumetricFogAlbedo = uwFog;
            environment.VolumetricFogEmission = new Color(uwFog.R * 0.42f, uwFog.G * 0.50f, uwFog.B * 0.45f);
            environment.VolumetricFogEmissionEnergy = 0.26f;
            environment.VolumetricFogGIInject = 1.0f;
            environment.VolumetricFogAmbientInject = 0.0f;
            environment.VolumetricFogAnisotropy = 0.55f;
            environment.VolumetricFogSkyAffect = 0.0f;
            environment.FogEnabled = true;
            environment.FogMode = Godot.Environment.FogModeEnum.Depth;
            environment.FogLightColor = uwFog;
            environment.FogLightEnergy = 1.0f;
            environment.FogDensity = 0.94f;
            environment.FogDepthBegin = MathF.Max(0.5f, safeStart);
            environment.FogDepthEnd = Math.Clamp(safeEnd * 1.15f, 12f, 32f);
            environment.FogDepthCurve = 0.78f;
            environment.FogSkyAffect = 0.88f;
            skyZone?.SetUnderwaterFog(0.96f, uwFog);
            ApplyReflectionSkyTuning(environment, ReflectionSkyMode.Default);
        }
        else if (isDeepSeaVista)
        {
            skyZone?.SetUnderwaterFog(0f, Colors.Black);
            // Map UE2 sRGB ZoneInfo FogColor into Godot linear-space ACES fog so deep-sea ocean
            // haze preserves the authored turquoise-green hue (G >= B) at authentic mid-tone
            // luminance instead of collapsing dark green or washing out blue-shifted cyan.
            var vistaRgb = AtmosphereDirector.ComputeDeepSeaVistaFogColor(fogColor);
            var vistaFog = new Color(vistaRgb.X, vistaRgb.Y, vistaRgb.Z);
            if (!suppressOutdoorAmbient && (ambientColor.R + ambientColor.G + ambientColor.B) < 24)
            {
                // Deep-sea city vistas author zero interior ambient and rely on restrained abyssal
                // turquoise scattering so foreground towers keep dramatic Art Deco silhouette contrast
                // while authored vista lights illuminate neon signs, sculptures and skybridges cleanly.
                environment.AmbientLightColor = new Color(0.24f, 0.38f, 0.35f);
                environment.AmbientLightEnergy = 0.50f;
            }
            // Match open ocean background seamlessly to per-pixel depth fog at authentic mid-dark
            // abyssal luminance (0.88 energy). Apply range-limited Forward+ volumetric fog to both
            // scene geometry and sky (VolumetricFogSkyAffect = 1.0) with extinction-compensated
            // horizon/depth-fog energy so active spotlights scatter shafts cleanly while 555m+
            // backdrop enclosures dissolve seamlessly into the ocean horizon with zero cutout seam.
            const float volDensityVista = 0.0045f;
            const float volLengthVista = 115f;
            float horizonEnergy = Ue2PbrMaterialRules.ComputeDeepSeaVistaHorizonEnergy(0.88f, volDensityVista, volLengthVista);
            environment.BackgroundColor = vistaFog;
            environment.BackgroundEnergyMultiplier = horizonEnergy;
            environment.VolumetricFogAlbedo = vistaFog;
            environment.VolumetricFogEmission = Colors.Black;
            environment.VolumetricFogEmissionEnergy = 0.0f;
            environment.VolumetricFogGIInject = 0.0f;
            environment.VolumetricFogAmbientInject = 0.0f;
            environment.VolumetricFogDensity = volDensityVista;
            environment.VolumetricFogAnisotropy = 0.68f;
            environment.VolumetricFogDetailSpread = 2.0f;
            environment.VolumetricFogLength = volLengthVista;
            environment.VolumetricFogSkyAffect = 1.0f;
            environment.FogEnabled = true;
            environment.FogMode = Godot.Environment.FogModeEnum.Depth;
            environment.FogLightColor = vistaFog;
            environment.FogLightEnergy = horizonEnergy;
            // Balanced deep-sea vista extinction starts close to authored FogStartMeters so foreground,
            // mid-ground neon canyon, and distant hero towers separate cleanly into depth layers while
            // reaching full extinction around ~555..575m.
            environment.FogDensity = 1.0f;
            environment.FogDepthBegin = MathF.Max(10.0f, safeStart);
            environment.FogDepthEnd = Math.Clamp(safeEnd * 0.282f, 555f, 575f);
            environment.FogDepthCurve = 1.48f;
            environment.FogSkyAffect = 1.0f;
            ApplyReflectionSkyTuning(environment, ReflectionSkyMode.DeepSeaVista);
        }
        else if (distanceFogEnabled && contrib >= 0.15f)
        {
            skyZone?.SetUnderwaterFog(0f, Colors.Black);
            var stdFog = ClampFogColor(fogColor);
            bool isOutdoorNightOcean = isOutdoorZone && safeEnd >= 150f && (ambientColor.R + ambientColor.G + ambientColor.B) < 24;
            environment.BackgroundEnergyMultiplier = 1.0f;
            if (isOutdoorNightOcean)
            {
                // Outdoor moonlit night ocean zones (zero authored interior ambient) rely on restrained
                // cool skylight fill so moonlit stone bevels stay crisp while shadow sides and floating
                // debris stay dark against the nocturnal sea. Keep global volumetric density near-zero
                // (so distant wreckage never turns into a bright pale-grey cutout against black sky)
                // while localized shoreline MistLow FogVolumes render cleanly.
                environment.AmbientLightColor = new Color(0.11f, 0.14f, 0.20f);
                environment.AmbientLightEnergy = 0.24f;
                environment.VolumetricFogAlbedo = new Color(fogColor.Rf, fogColor.Gf, fogColor.Bf);
                environment.VolumetricFogEmission = Colors.Black;
                environment.VolumetricFogEmissionEnergy = 0.0f;
                environment.VolumetricFogDensity = 0.0005f;
                environment.VolumetricFogLength = 72f;
            }
            else
            {
                environment.VolumetricFogEmissionEnergy = 0.10f;
            }
            ApplyReflectionSkyTuning(environment, isOutdoorNightOcean ? ReflectionSkyMode.OutdoorNightOcean : ReflectionSkyMode.Default);
            environment.VolumetricFogGIInject = 1.0f;
            environment.VolumetricFogAmbientInject = 0.0f;
            environment.VolumetricFogAnisotropy = 0.55f;
            environment.VolumetricFogSkyAffect = 0.0f;
            environment.BackgroundColor = new Color(0.008f, 0.020f, 0.026f);
            environment.FogEnabled = true;
            environment.FogMode = Godot.Environment.FogModeEnum.Depth;
            environment.FogLightColor = isOutdoorNightOcean
                ? new Color(fogColor.Rf, fogColor.Gf, fogColor.Bf)
                : stdFog;
            environment.FogLightEnergy = 1.0f;
            environment.FogDensity = isOutdoorNightOcean
                ? 0.14f
                : Math.Clamp(contrib * 0.55f, 0.10f, 0.45f);
            environment.FogDepthBegin = isOutdoorNightOcean
                ? MathF.Max(48f, safeStart)
                : MathF.Max(isOutdoorZone ? 16f : 12f, safeStart);
            environment.FogDepthEnd = isOutdoorNightOcean
                ? Math.Clamp(safeEnd, 220f, 400f)
                : Math.Clamp(safeEnd, 90f, 320f);
            environment.FogDepthCurve = isOutdoorNightOcean ? 1.15f : 1.0f;
            environment.FogSkyAffect = 0.0f;
        }
        else
        {
            skyZone?.SetUnderwaterFog(0f, Colors.Black);
            ApplyReflectionSkyTuning(environment, ReflectionSkyMode.Default);
            environment.VolumetricFogEmissionEnergy = 0.10f;
            environment.VolumetricFogGIInject = 1.0f;
            environment.VolumetricFogAmbientInject = 0.0f;
            environment.VolumetricFogAnisotropy = 0.55f;
            environment.VolumetricFogSkyAffect = 0.0f;
            environment.BackgroundColor = new Color(0.008f, 0.020f, 0.026f);
            environment.BackgroundEnergyMultiplier = 1.0f;
            environment.FogEnabled = false;
        }

        if (suppressOutdoorAmbient)
        {
            // While inside a vehicle with an active 35mm projector lamp, provide uniform warm
            // dark-sepia cabin fill across the continuous pull-down cloth screen regardless of
            // which exterior zone (shaft vs deep-sea vista) the vehicle is traversing.
            environment.AmbientLightColor = new Color(0.37f, 0.37f, 0.33f);
            environment.AmbientLightEnergy = 0.24f;
        }

        // Sync pure depth-fog transmittance (zero fog in-scattering) for fog_disabled additive
        // particle shaders so above-water flames attenuate cleanly beneath dense underwater fog
        // without re-introducing circular fog discs on black DXT1 quad borders.
        var addFogCore = AtmosphereDirector.ComputeAdditiveFogParams(
            environment.FogEnabled,
            environment.FogDepthBegin,
            environment.FogDepthEnd,
            environment.FogDensity,
            environment.FogDepthCurve);
        RenderingServer.GlobalShaderParameterSet("deepsea_add_fog",
            new Vector4(addFogCore.X, addFogCore.Y, addFogCore.Z, addFogCore.W));
    }

    private enum ReflectionSkyMode { Default, OutdoorNightOcean, DeepSeaVista }

    private static void ApplyReflectionSkyTuning(Godot.Environment environment, ReflectionSkyMode mode)
    {
        if (environment.Sky?.SkyMaterial is not ProceduralSkyMaterial skyMat)
            return;

        if (mode == ReflectionSkyMode.OutdoorNightOcean)
        {
            skyMat.SkyTopColor = new Color(0.10f, 0.15f, 0.24f);
            skyMat.SkyHorizonColor = new Color(0.16f, 0.22f, 0.30f);
            skyMat.GroundHorizonColor = new Color(0.04f, 0.06f, 0.09f);
            skyMat.GroundBottomColor = new Color(0.012f, 0.018f, 0.028f);
            skyMat.EnergyMultiplier = 0.48f;
        }
        else if (mode == ReflectionSkyMode.DeepSeaVista)
        {
            skyMat.SkyTopColor = new Color(0.11f, 0.24f, 0.22f);
            skyMat.SkyHorizonColor = new Color(0.16f, 0.34f, 0.30f);
            skyMat.GroundHorizonColor = new Color(0.08f, 0.18f, 0.16f);
            skyMat.GroundBottomColor = new Color(0.025f, 0.07f, 0.06f);
            skyMat.EnergyMultiplier = 0.62f;
        }
        else
        {
            skyMat.SkyTopColor = new Color(0.015f, 0.048f, 0.062f);
            skyMat.SkyHorizonColor = new Color(0.045f, 0.085f, 0.080f);
            skyMat.GroundHorizonColor = new Color(0.055f, 0.042f, 0.028f);
            skyMat.GroundBottomColor = new Color(0.012f, 0.015f, 0.018f);
            skyMat.EnergyMultiplier = 0.16f;
        }
    }

    public static void ApplyZoneAtmosphere(
        Godot.Environment? environment,
        ZoneAtmosphereProfile profile,
        float ambientEnergyScale = 1f,
        SkyZoneRenderer? skyZone = null)
    {
        ApplyZoneAtmosphere(
            environment,
            profile.AmbientColor,
            profile.FogColor,
            profile.DistanceFogEnabled,
            profile.FogStartMeters,
            profile.FogEndMeters,
            profile.MaxFogContribution,
            string.IsNullOrWhiteSpace(profile.ReverbName),
            ambientEnergyScale,
            suppressOutdoorAmbient: false,
            skyZone: skyZone);
    }

    private static Color ClampAmbientColor(UnrealColor c) => new(
        Math.Clamp(c.Rf, 0.04f, 0.24f),
        Math.Clamp(c.Gf, 0.06f, 0.28f),
        Math.Clamp(c.Bf, 0.06f, 0.30f));

    private static Color ClampFogColor(UnrealColor c) => new(
        Math.Clamp(c.Rf * 1.1f, 0.04f, 0.22f),
        Math.Clamp(c.Gf * 1.15f, 0.08f, 0.28f),
        Math.Clamp(c.Bf * 1.1f, 0.07f, 0.26f));

    public static Godot.Environment CreateRemasteredEnvironment(bool enableSdfgi, LevelAtmosphere? atmosphere = null)
    {
        Color ambColor = atmosphere is not null
            ? ClampAmbientColor(atmosphere.AmbientColor)
            : new Color(0.09f, 0.14f, 0.16f);

        Color fogColor = atmosphere is not null
            ? ClampFogColor(atmosphere.FogColor)
            : new Color(0.08f, 0.14f, 0.13f);

        // Very dim underwater reflection sky so polished brass/marble catch subtle dark-teal/amber reflections
        // without flooding unlit Rapture corners with daylight!
        var skyMat = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.015f, 0.048f, 0.062f),
            SkyHorizonColor = new Color(0.045f, 0.085f, 0.080f),
            GroundHorizonColor = new Color(0.055f, 0.042f, 0.028f),
            GroundBottomColor = new Color(0.012f, 0.015f, 0.018f),
            EnergyMultiplier = 0.16f
        };
        var sky = new Sky { SkyMaterial = skyMat };

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.008f, 0.020f, 0.026f),
            Sky = sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightSkyContribution = 0.0f,
            AmbientLightColor = ambColor,
            AmbientLightEnergy = 0.30f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,

            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.14f,
            TonemapWhite = 5.5f,

            GlowEnabled = true,
            GlowNormalized = true,
            GlowIntensity = 0.56f,
            GlowStrength = 0.88f,
            GlowBloom = 0.10f,
            GlowHdrThreshold = 1.02f,
            GlowHdrScale = 2.0f,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Screen,

            SsaoEnabled = true,
            SsaoRadius = 1.0f,
            SsaoIntensity = 1.55f,

            SsilEnabled = !enableSdfgi,
            SsilRadius = 4.0f,
            SsilIntensity = 0.45f,

            SsrEnabled = true,
            SsrMaxSteps = 64,
            SsrFadeIn = 0.12f,
            SsrFadeOut = 2.0f,
            SsrDepthTolerance = 0.35f,

            SdfgiEnabled = enableSdfgi,
            SdfgiUseOcclusion = enableSdfgi,
            SdfgiBounceFeedback = 0.35f,
            SdfgiCascades = 3,
            SdfgiMinCellSize = 0.4f,
            SdfgiEnergy = 0.6f,

            VolumetricFogEnabled = true,
            VolumetricFogDensity = 0.0085f,
            VolumetricFogAlbedo = fogColor,
            VolumetricFogEmission = new Color(fogColor.R * 0.18f, fogColor.G * 0.22f, fogColor.B * 0.20f),
            VolumetricFogEmissionEnergy = 0.10f,
            VolumetricFogAnisotropy = 0.55f,
            VolumetricFogLength = 38f,
            VolumetricFogSkyAffect = 0.0f,
        };
        env.SetGlowLevel(1, 0.45f);
        env.SetGlowLevel(2, 0.85f);
        env.SetGlowLevel(3, 0.75f);
        env.SetGlowLevel(4, 0.45f);
        env.SetGlowLevel(5, 0.22f);
        env.SetGlowLevel(6, 0.08f);
        return env;
    }

    public static Godot.Environment CreateNeutralDebugEnvironment() => new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        BackgroundColor = new Color(0.24f, 0.27f, 0.32f),
        AmbientLightSource = Godot.Environment.AmbientSource.Color,
        AmbientLightColor = new Color(0.95f, 0.96f, 0.98f),
        AmbientLightEnergy = 2.4f,
        TonemapMode = Godot.Environment.ToneMapper.Linear,
        TonemapExposure = 1.35f,
        GlowEnabled = false,
        SsaoEnabled = false,
        SsrEnabled = false,
        SdfgiEnabled = false,
        VolumetricFogEnabled = false,
    };

    private static ArrayMesh BuildArrayMesh(
        System.Numerics.Vector3[] verts,
        System.Numerics.Vector3[] norms,
        System.Numerics.Vector2[] uvs,
        int[] indices,
        Material mat)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = ToGodotVectors(verts);
        arrays[(int)Mesh.ArrayType.Normal] = ToGodotVectors(norms);
        arrays[(int)Mesh.ArrayType.TexUV] = ToGodotUvs(uvs);
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, mat);
        return mesh;
    }

    internal static bool IsLongVistaZone(ZoneAtmosphereProfile? z) =>
        z is not null && z.DistanceFogEnabled && z.FogEndMeters >= 200f && string.IsNullOrWhiteSpace(z.ReverbName);

    internal static bool IsDeepSeaVistaZone(ZoneAtmosphereProfile? z) =>
        IsLongVistaZone(z) && (z!.FogColor.Gf >= 0.20f || z.FogColor.Bf >= 0.20f);

    internal static bool IsOutdoorNightOceanZone(ZoneAtmosphereProfile? z) =>
        IsLongVistaZone(z) && !IsDeepSeaVistaZone(z);

    internal static bool IsDenseUnderwaterZone(ZoneAtmosphereProfile? z) =>
        z is not null && z.DistanceFogEnabled && z.FogEndMeters <= 30f &&
        z.MaxFogContribution >= 0.85f && string.IsNullOrWhiteSpace(z.ReverbName);

    internal static ZoneAtmosphereProfile? ResolveNearestZone(
        System.Numerics.Vector3 pos,
        IReadOnlyList<ZoneAtmosphereProfile> zones)
    {
        ZoneAtmosphereProfile? nearest = null;
        float bestDistSq = float.PositiveInfinity;
        foreach (var z in zones)
        {
            float d2 = System.Numerics.Vector3.DistanceSquared(z.Position, pos);
            if (d2 < bestDistSq) { bestDistSq = d2; nearest = z; }
        }
        return nearest;
    }

    internal static ZoneAtmosphereProfile? ResolveLightZone(
        LevelLight light,
        IReadOnlyList<ZoneAtmosphereProfile> zones,
        IReadOnlyDictionary<int, ZoneAtmosphereProfile> zonesByNumber)
    {
        if (light.ZoneNumber > 0 && zonesByNumber.TryGetValue(light.ZoneNumber, out var direct))
            return direct;
        return ResolveNearestZone(light.Position, zones);
    }

    internal static bool IsLongVistaLight(
        LevelLight light,
        IReadOnlyList<ZoneAtmosphereProfile> zones,
        IReadOnlyDictionary<int, ZoneAtmosphereProfile> zonesByNumber) =>
        light.Kind != LevelLightKind.Directional && IsLongVistaZone(ResolveLightZone(light, zones, zonesByNumber));

    internal static float ComputePlacedLightEnergyScale(
        LevelLight light,
        IReadOnlyList<ZoneAtmosphereProfile> zones,
        IReadOnlyDictionary<int, ZoneAtmosphereProfile> zonesByNumber) =>
        light.Kind == LevelLightKind.Directional
            ? 1f
            : ComputePlacedLightEnergyScale(light, ResolveLightZone(light, zones, zonesByNumber));

    internal static float ComputePlacedLightEnergyScale(LevelLight light, ZoneAtmosphereProfile? lightZone)
    {
        if (light.Kind == LevelLightKind.Directional)
            return 1f;
        bool isSpot = light.Kind == LevelLightKind.Spot || light.ProjectionTextureRef > 0;
        if (IsDeepSeaVistaZone(lightZone))
            return Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot, light.RangeMeters);
        bool isNightOceanCompactFixture = IsOutdoorNightOceanZone(lightZone) && !isSpot && !light.IsHeroBeacon &&
                                          light.RangeMeters <= 6.0f && light.Brightness is >= 0.35f and <= 1.5f;
        if (isNightOceanCompactFixture)
            return Ue2PbrMaterialRules.ComputeNightOceanCompactFixtureLight(light.RangeMeters, light.Brightness).EnergyMultiplier;
        return 1f;
    }

    internal static void ApplyVisualLayersRecursive(Node node, uint layers)
    {
        if (node is VisualInstance3D visual)
            visual.Layers = layers;
        foreach (Node child in node.GetChildren())
            ApplyVisualLayersRecursive(child, layers);
    }

    internal static float OmniEnergy(float brightness) =>
        Ue2PbrMaterialRules.ComputeOmniEnergy(brightness);
    internal static float SpotEnergy(float brightness) =>
        Ue2PbrMaterialRules.ComputeSpotEnergy(brightness);
    internal static float DirectionalEnergy(float brightness) =>
        Ue2PbrMaterialRules.ComputeDirectionalEnergy(brightness);
    internal static float SpotAngle(float degrees) => Math.Clamp(degrees, 8f, 82f);
    internal static float SpotAttenuation(float rangeMeters, bool isHeroBeacon = false, bool hasProjector = false) =>
        Ue2PbrMaterialRules.ComputeSpotAttenuation(rangeMeters, isHeroBeacon, hasProjector);
    internal static float OmniAttenuation(float rangeMeters, bool isHeroBeacon = false) =>
        Ue2PbrMaterialRules.ComputeOmniAttenuation(rangeMeters, isHeroBeacon);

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
