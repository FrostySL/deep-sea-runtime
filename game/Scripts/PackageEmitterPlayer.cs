using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Renders UE 141/56 placed Emitter actors and scripted FXClass Emitter templates
/// using decoded package textures, static meshes, and flipbook sub-uv sheets.
/// </summary>
public sealed class PackageEmitterPlayer
{
    private sealed class PlacedEmitterEntry
    {
        public PlacedEmitterActor Data { get; }
        public Node3D Root { get; }
        public Vector3 WorldPosition { get; }
        public List<CpuParticles3D> Particles { get; }
        public bool ScriptVisible { get; set; }
        public bool DistancePaused { get; set; }

        public PlacedEmitterEntry(
            PlacedEmitterActor data,
            Node3D root,
            Vector3 worldPosition,
            List<CpuParticles3D> particles,
            bool scriptVisible)
        {
            Data = data;
            Root = root;
            WorldPosition = worldPosition;
            Particles = particles;
            ScriptVisible = scriptVisible;
        }
    }

    private sealed class EffectEmitterEntry
    {
        public long InstanceId { get; }
        public Node3D Root { get; }
        public List<CpuParticles3D> Particles { get; }
        public float? AutoDestroyAge { get; }
        public float Age { get; set; }

        public EffectEmitterEntry(long instanceId, Node3D root, List<CpuParticles3D> particles, float? autoDestroyAge)
        {
            InstanceId = instanceId;
            Root = root;
            Particles = particles;
            AutoDestroyAge = autoDestroyAge;
        }
    }

    private const float MaxActiveDistanceMeters = 220f;
    private const float MaxActiveDistanceSq = MaxActiveDistanceMeters * MaxActiveDistanceMeters;

    private readonly Node3D _placedRoot;
    private readonly Node3D _effectRoot;
    private readonly ImageTexture _fallbackTexture;
    private readonly Dictionary<(int TexRef, EmitterBlendMode Blend, int SubU, int SubV, bool Respawn), StandardMaterial3D> _materialCache = new();
    private readonly List<PlacedEmitterEntry> _placed = new();
    private readonly Dictionary<int, PlacedEmitterEntry> _placedByActorRef = new();
    private readonly Dictionary<string, List<PlacedEmitterEntry>> _placedByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PlacedEmitterEntry>> _placedByTag = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, EffectEmitterEntry> _effectEmitters = new();

    private BsmLevelData? _level;
    private GodotMaterialFactory? _matFactory;
    private IReadOnlyDictionary<int, ArrayMesh>? _sharedStaticMeshes;

    public PackageEmitterPlayer(Node3D levelRoot, ImageTexture? fallbackParticleTexture = null)
    {
        var container = new Node3D { Name = "PackageEmitters" };
        levelRoot.AddChild(container);
        _placedRoot = new Node3D { Name = "PlacedEmitters" };
        _effectRoot = new Node3D { Name = "EffectEmitters" };
        container.AddChild(_placedRoot);
        container.AddChild(_effectRoot);
        _fallbackTexture = fallbackParticleTexture ?? CreateSoftCircleTexture();
    }

    public int ActiveEmitterCount
    {
        get
        {
            int count = _effectEmitters.Count;
            foreach (var entry in _placed)
            {
                if (entry.ScriptVisible && !entry.DistancePaused)
                    count++;
            }
            return count;
        }
    }

    public void ConfigureResources(
        BsmLevelData level,
        GodotMaterialFactory matFactory,
        IReadOnlyDictionary<int, ArrayMesh> sharedStaticMeshes)
    {
        _level = level;
        _matFactory = matFactory;
        _sharedStaticMeshes = sharedStaticMeshes;
    }

    public void BuildPlacedEmitters(
        BsmLevelData level,
        GodotMaterialFactory matFactory,
        IReadOnlyDictionary<int, ArrayMesh> sharedStaticMeshes)
    {
        ConfigureResources(level, matFactory, sharedStaticMeshes);
        ClearPlacedEmitters();

        foreach (var placed in level.PlacedEmitters)
        {
            if (placed.SubEmitters.Count == 0)
                continue;

            var pos = ToGodot(placed.Position);
            var bx = ToGodot(placed.BasisX);
            var by = ToGodot(placed.BasisY);
            var bz = ToGodot(placed.BasisZ);
            var basis = (bx.LengthSquared() > 1e-8f && by.LengthSquared() > 1e-8f && bz.LengthSquared() > 1e-8f)
                ? new Basis(bx, by, bz)
                : Basis.Identity;

            var root = new Node3D
            {
                Name = $"PlacedEmitter_{placed.ActorName}_{placed.ActorExportRef}",
                Transform = new Transform3D(basis, pos)
            };

            bool startVisible = !placed.InitiallyHidden;
            var particles = BuildSubEmitterNodes(root, placed.SubEmitters, startVisible);
            if (particles.Count == 0)
            {
                root.QueueFree();
                continue;
            }

            root.Visible = startVisible;
            _placedRoot.AddChild(root);

            var entry = new PlacedEmitterEntry(placed, root, pos, particles, startVisible);
            _placed.Add(entry);
            _placedByActorRef[placed.ActorExportRef] = entry;

            if (!string.IsNullOrWhiteSpace(placed.Label))
            {
                if (!_placedByLabel.TryGetValue(placed.Label, out var list))
                    _placedByLabel[placed.Label] = list = new List<PlacedEmitterEntry>();
                list.Add(entry);
            }

            if (!string.IsNullOrWhiteSpace(placed.Tag))
            {
                if (!_placedByTag.TryGetValue(placed.Tag, out var list))
                    _placedByTag[placed.Tag] = list = new List<PlacedEmitterEntry>();
                list.Add(entry);
            }
        }
    }

    public bool SpawnEffectEmitter(
        string key,
        EffectEmitterTemplate template,
        Vector3 worldPos,
        Node3D? attachParent,
        bool attachToSource,
        long instanceId)
    {
        if (template.SubEmitters.Count == 0)
            return false;

        StopEffectEmitter(instanceId);

        var root = new Node3D { Name = $"FXEmitter_{template.ClassName}_{instanceId}" };
        if (attachToSource && attachParent is not null && GodotObject.IsInstanceValid(attachParent))
        {
            root.Position = Vector3.Zero;
            attachParent.AddChild(root);
        }
        else
        {
            root.Position = worldPos;
            _effectRoot.AddChild(root);
        }

        var particles = BuildSubEmitterNodes(root, template.SubEmitters, emitting: true);
        if (particles.Count == 0)
        {
            root.QueueFree();
            return false;
        }

        _ = key;
        bool allFinite = true;
        float maxDuration = 0f;
        foreach (var sub in template.SubEmitters)
        {
            if (!sub.IsOneShot && (sub.ParticlesPerSecond > 0.01f || sub.RespawnDeadParticles))
            {
                allFinite = false;
                break;
            }
            maxDuration = MathF.Max(maxDuration, sub.LifetimeMax + 0.35f);
        }

        _effectEmitters[instanceId] = new EffectEmitterEntry(
            instanceId,
            root,
            particles,
            allFinite ? MathF.Max(0.5f, maxDuration) : null);
        return true;
    }

    public void StopEffectEmitter(long instanceId)
    {
        if (!_effectEmitters.Remove(instanceId, out var entry))
            return;

        foreach (var p in entry.Particles)
        {
            if (GodotObject.IsInstanceValid(p))
                p.Emitting = false;
        }
        if (GodotObject.IsInstanceValid(entry.Root))
            entry.Root.QueueFree();
    }

    public bool SetActorVisibility(int actorRef, bool visible)
    {
        if (!_placedByActorRef.TryGetValue(actorRef, out var entry))
            return false;

        ApplyScriptVisibility(entry, visible);
        return true;
    }

    public bool SetActorVisibility(string label, bool visible)
    {
        if (string.IsNullOrWhiteSpace(label))
            return false;

        bool any = false;
        if (_placedByLabel.TryGetValue(label, out var byLabel))
        {
            foreach (var entry in byLabel)
            {
                ApplyScriptVisibility(entry, visible);
                any = true;
            }
        }
        if (_placedByTag.TryGetValue(label, out var byTag))
        {
            foreach (var entry in byTag)
            {
                ApplyScriptVisibility(entry, visible);
                any = true;
            }
        }
        return any;
    }

    public void Update(float dt, Vector3 cameraPos)
    {
        foreach (var entry in _placed)
        {
            if (!GodotObject.IsInstanceValid(entry.Root))
                continue;

            if (!entry.ScriptVisible)
            {
                if (entry.Root.Visible)
                    entry.Root.Visible = false;
                continue;
            }

            Vector3 pos = entry.Root.IsInsideTree() ? entry.Root.GlobalPosition : entry.WorldPosition;
            bool inRange = pos.DistanceSquaredTo(cameraPos) <= MaxActiveDistanceSq;
            if (inRange != !entry.DistancePaused)
            {
                entry.DistancePaused = !inRange;
                entry.Root.Visible = inRange;
                foreach (var p in entry.Particles)
                {
                    if (!GodotObject.IsInstanceValid(p))
                        continue;
                    if (inRange)
                    {
                        if (!p.OneShot)
                            p.Emitting = true;
                    }
                    else
                    {
                        p.Emitting = false;
                    }
                }
            }
        }

        if (_effectEmitters.Count > 0 && dt > 0f)
        {
            List<long>? expired = null;
            foreach (var (id, entry) in _effectEmitters)
            {
                entry.Age += dt;
                if (entry.AutoDestroyAge is float maxAge && entry.Age >= maxAge)
                {
                    expired ??= new List<long>();
                    expired.Add(id);
                }
            }

            if (expired is not null)
            {
                foreach (long id in expired)
                    StopEffectEmitter(id);
            }
        }
    }

    public void ClearEffectEmitters()
    {
        foreach (long id in _effectEmitters.Keys.ToArray())
            StopEffectEmitter(id);
    }

    private void ClearPlacedEmitters()
    {
        foreach (var entry in _placed)
        {
            if (GodotObject.IsInstanceValid(entry.Root))
                entry.Root.QueueFree();
        }
        _placed.Clear();
        _placedByActorRef.Clear();
        _placedByLabel.Clear();
        _placedByTag.Clear();
    }

    private static void ApplyScriptVisibility(PlacedEmitterEntry entry, bool visible)
    {
        entry.ScriptVisible = visible;
        if (!GodotObject.IsInstanceValid(entry.Root))
            return;

        bool active = visible && !entry.DistancePaused;
        entry.Root.Visible = active;
        foreach (var p in entry.Particles)
        {
            if (!GodotObject.IsInstanceValid(p))
                continue;
            p.Emitting = active;
            if (active && p.OneShot)
                p.Restart();
        }
    }

    private List<CpuParticles3D> BuildSubEmitterNodes(
        Node3D parent,
        IReadOnlyList<SubEmitterTemplate> subEmitters,
        bool emitting)
    {
        var nodes = new List<CpuParticles3D>(subEmitters.Count);
        for (int i = 0; i < subEmitters.Count; i++)
        {
            var sub = subEmitters[i];
            var p = CreateSubEmitterNode(sub, i, emitting);
            if (p is null)
                continue;
            parent.AddChild(p);
            nodes.Add(p);
        }
        return nodes;
    }

    private CpuParticles3D? CreateSubEmitterNode(SubEmitterTemplate sub, int index, bool emitting)
    {
        float lifeMin = MathF.Max(0.05f, sub.LifetimeMin);
        float lifeMax = MathF.Max(lifeMin, sub.LifetimeMax);
        float avgLife = (lifeMin + lifeMax) * 0.5f;
        float lifeRandomness = lifeMax > 1e-4f ? Math.Clamp((lifeMax - lifeMin) / lifeMax, 0f, 1f) : 0f;

        bool oneShot = sub.IsOneShot || (!sub.IsOneShot && sub.ParticlesPerSecond <= 0.01f && !sub.RespawnDeadParticles);
        int maxCount = Math.Clamp(sub.MaxParticles, 1, 512);
        int amount = sub.ParticlesPerSecond > 0.01f
            ? Math.Clamp((int)MathF.Ceiling(sub.ParticlesPerSecond * avgLife), 1, maxCount)
            : maxCount;

        Mesh? mesh = null;
        float scaleMin = 1f;
        float scaleMax = 1f;

        if (sub.StaticMeshRef > 0 &&
            _sharedStaticMeshes is not null &&
            _sharedStaticMeshes.TryGetValue(sub.StaticMeshRef, out var staticMesh) &&
            staticMesh.GetSurfaceCount() > 0)
        {
            mesh = staticMesh;
            float sMin = MaxAxis(sub.SizeMin, 1f);
            float sMax = MaxAxis(sub.SizeMax, sMin);
            scaleMin = Math.Clamp(MathF.Min(sMin, sMax), 0.05f, 8f);
            scaleMax = Math.Clamp(MathF.Max(sMin, sMax), scaleMin, 8f);
        }
        else
        {
            var mat = GetOrCreateParticleMaterial(sub, !oneShot);
            float maxX = MathF.Max(MathF.Abs(sub.SizeMin.X), MathF.Abs(sub.SizeMax.X));
            float maxY = MathF.Max(MathF.Abs(sub.SizeMin.Y), MathF.Abs(sub.SizeMax.Y));
            float maxZ = MathF.Max(MathF.Abs(sub.SizeMin.Z), MathF.Abs(sub.SizeMax.Z));
            float width = maxX > 1e-4f ? maxX : (maxZ > 1e-4f ? maxZ : 0.25f);
            float height = maxY > 1e-4f ? maxY : width;
            width = Math.Clamp(width, 0.01f, 24f);
            height = Math.Clamp(height, 0.01f, 24f);

            mesh = new QuadMesh { Size = new Vector2(width, height), Material = mat };

            float minMag = MathF.Max(MathF.Abs(sub.SizeMin.X), MathF.Abs(sub.SizeMin.Y));
            float maxMag = MathF.Max(width, height);
            scaleMax = 1f;
            scaleMin = (minMag > 1e-4f && maxMag > 1e-4f) ? Math.Clamp(minMag / maxMag, 0.1f, 1f) : 1f;
        }

        var velMin = ToGodot(sub.VelocityMin);
        var velMax = ToGodot(sub.VelocityMax);
        Vector3 avgVel = (velMin + velMax) * 0.5f;
        Vector3 velHalf = (velMax - velMin) * 0.5f;
        float avgSpeed = avgVel.Length();
        float halfLen = velHalf.Length();

        Vector3 dir;
        float spread;
        float initVelMin;
        float initVelMax;
        if (avgSpeed < 0.02f)
        {
            dir = Vector3.Up;
            spread = 180f;
            initVelMin = 0f;
            initVelMax = halfLen;
        }
        else
        {
            dir = avgVel / avgSpeed;
            initVelMin = MathF.Max(0f, avgSpeed - halfLen);
            initVelMax = avgSpeed + halfLen;
            spread = Math.Clamp(MathF.Atan2(halfLen, avgSpeed) * 180f / MathF.PI, 4f, 180f);
        }

        var gradient = new Gradient();
        if (sub.ColorStops is { Count: > 0 } stops)
        {
            var sorted = stops.OrderBy(s => s.Time).ToArray();
            var offsets = new float[sorted.Length];
            var colors = new Color[sorted.Length];
            for (int s = 0; s < sorted.Length; s++)
            {
                offsets[s] = Math.Clamp(sorted[s].Time, 0f, 1f);
                var sc = sorted[s].Color;
                colors[s] = new Color(sc.Rf, sc.Gf, sc.Bf, sc.Af);
            }
            gradient.Offsets = offsets;
            gradient.Colors = colors;
        }
        else
        {
            var c0 = new Color(sub.ColorStart.Rf, sub.ColorStart.Gf, sub.ColorStart.Bf, sub.ColorStart.Af);
            var c1 = new Color(sub.ColorEnd.Rf, sub.ColorEnd.Gf, sub.ColorEnd.Bf, sub.ColorEnd.Af);
            gradient.SetOffset(0, 0f);
            gradient.SetColor(0, c0);
            gradient.SetOffset(1, 1f);
            gradient.SetColor(1, c1);
        }

        var p = new CpuParticles3D
        {
            Name = $"{sub.ClassName}_{index}",
            Position = ToGodot(sub.StartLocationOffset),
            Mesh = mesh,
            Amount = amount,
            Lifetime = avgLife,
            LifetimeRandomness = lifeRandomness,
            OneShot = oneShot,
            Preprocess = (!oneShot && emitting) ? MathF.Min(avgLife, 2.5f) : 0f,
            Explosiveness = oneShot ? 0.85f : 0.1f,
            LocalCoords = sub.CoordinateSystem == EmitterCoordinateSystem.Relative,
            Gravity = ToGodot(sub.Acceleration),
            Direction = dir,
            Spread = spread,
            InitialVelocityMin = initVelMin,
            InitialVelocityMax = initVelMax,
            ScaleAmountMin = scaleMin,
            ScaleAmountMax = scaleMax,
            ColorRamp = gradient,
            Emitting = emitting
        };

        var spreadVec = ToGodot(sub.StartLocationSpread);
        if (spreadVec.LengthSquared() > 1e-6f)
        {
            p.EmissionShape = CpuParticles3D.EmissionShapeEnum.Box;
            p.EmissionBoxExtents = new Vector3(
                MathF.Max(0.01f, MathF.Abs(spreadVec.X)),
                MathF.Max(0.01f, MathF.Abs(spreadVec.Y)),
                MathF.Max(0.01f, MathF.Abs(spreadVec.Z)));
        }

        if (sub.SubdivisionsU > 1 || sub.SubdivisionsV > 1)
        {
            p.AnimSpeedMin = 1f;
            p.AnimSpeedMax = 1f;
        }

        return p;
    }

    private StandardMaterial3D GetOrCreateParticleMaterial(SubEmitterTemplate sub, bool loopFlipbook)
    {
        var key = (sub.TextureRef, sub.BlendMode, sub.SubdivisionsU, sub.SubdivisionsV, loopFlipbook);
        if (_materialCache.TryGetValue(key, out var cached))
            return cached;

        Texture2D? tex = null;
        if (sub.TextureRef > 0 && _level is not null && _matFactory is not null)
            tex = _matFactory.GetTexture(sub.TextureRef, _level);
        tex ??= _fallbackTexture;

        bool opaque = sub.BlendMode == EmitterBlendMode.Opaque;
        var mat = new StandardMaterial3D
        {
            AlbedoColor = Colors.White,
            AlbedoTexture = tex,
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            Transparency = opaque ? BaseMaterial3D.TransparencyEnum.Disabled : BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = sub.BlendMode switch
            {
                EmitterBlendMode.Additive => BaseMaterial3D.BlendModeEnum.Add,
                EmitterBlendMode.Modulate => BaseMaterial3D.BlendModeEnum.Mul,
                _ => BaseMaterial3D.BlendModeEnum.Mix
            },
            DepthDrawMode = opaque ? BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly : BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false
        };

        if (sub.SubdivisionsU > 1 || sub.SubdivisionsV > 1)
        {
            mat.ParticlesAnimHFrames = Math.Max(1, sub.SubdivisionsU);
            mat.ParticlesAnimVFrames = Math.Max(1, sub.SubdivisionsV);
            mat.ParticlesAnimLoop = loopFlipbook;
        }

        return _materialCache[key] = mat;
    }

    private static float MaxAxis(System.Numerics.Vector3 v, float fallback)
    {
        float m = MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));
        return m > 1e-4f ? m : fallback;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static ImageTexture CreateSoftCircleTexture()
    {
        const int sz = 32;
        var data = new byte[sz * sz * 4];
        float half = (sz - 1) * 0.5f;
        for (int y = 0; y < sz; y++)
        {
            for (int x = 0; x < sz; x++)
            {
                float dx = (x - half) / half;
                float dy = (y - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float a = Math.Clamp(1f - r, 0f, 1f);
                a = a * a * (3f - 2f * a);
                int idx = (y * sz + x) * 4;
                data[idx] = 255;
                data[idx + 1] = 255;
                data[idx + 2] = 255;
                data[idx + 3] = (byte)(a * 255f);
            }
        }
        var img = Image.CreateFromData(sz, sz, useMipmaps: false, Image.Format.Rgba8, data);
        return ImageTexture.CreateFromImage(img);
    }
}
