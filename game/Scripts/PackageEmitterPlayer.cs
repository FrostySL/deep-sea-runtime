using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Renders UE 141/56 placed Emitter actors and scripted FXClass Emitter templates
/// using decoded package textures, static meshes, and flipbook sub-uv sheets.
/// </summary>
public sealed class PackageEmitterPlayer
{
    private sealed class ParentTrajectoryFollower
    {
        public CpuParticles3D Child { get; }
        public Vector3 BaseLocalOffset { get; }
        public Vector3 ParentOffset { get; }
        public Vector3 ParentVelocity { get; }
        public Vector3 ParentAccel { get; }
        public Vector3 ParentLossAxes { get; }
        public float ParentLifetime { get; }
        public float Elapsed { get; set; }
        public bool Finished { get; set; }

        public ParentTrajectoryFollower(
            CpuParticles3D child,
            Vector3 baseLocalOffset,
            Vector3 parentOffset,
            Vector3 parentVelocity,
            Vector3 parentAccel,
            Vector3 parentLossAxes,
            float parentLifetime)
        {
            Child = child;
            BaseLocalOffset = baseLocalOffset;
            ParentOffset = parentOffset;
            ParentVelocity = parentVelocity;
            ParentAccel = parentAccel;
            ParentLossAxes = parentLossAxes;
            ParentLifetime = MathF.Max(0.1f, parentLifetime);
        }

        public void Reset()
        {
            Elapsed = 0f;
            Finished = false;
            if (GodotObject.IsInstanceValid(Child))
                Child.Position = BaseLocalOffset + ParentOffset;
        }

        public Vector3 EvaluateOffset(float t)
        {
            static float AxisPos(float v0, float acc, float loss, float time)
            {
                if (loss > 0.05f)
                {
                    float vTerm = acc / loss;
                    return vTerm * time + ((v0 - vTerm) / loss) * (1f - MathF.Exp(-loss * time));
                }
                return v0 * time + 0.5f * acc * time * time;
            }

            return BaseLocalOffset + ParentOffset + new Vector3(
                AxisPos(ParentVelocity.X, ParentAccel.X, ParentLossAxes.X, t),
                AxisPos(ParentVelocity.Y, ParentAccel.Y, ParentLossAxes.Y, t),
                AxisPos(ParentVelocity.Z, ParentAccel.Z, ParentLossAxes.Z, t));
        }
    }

    private sealed class PlacedEmitterEntry
    {
        public PlacedEmitterActor Data { get; }
        public Node3D Root { get; }
        public Vector3 WorldPosition { get; }
        public List<CpuParticles3D> Particles { get; }
        public List<ParentTrajectoryFollower> Followers { get; }
        public float CullDistanceMeters { get; }
        public bool ScriptVisible { get; set; }
        public bool DistancePaused { get; set; }

        public PlacedEmitterEntry(
            PlacedEmitterActor data,
            Node3D root,
            Vector3 worldPosition,
            List<CpuParticles3D> particles,
            List<ParentTrajectoryFollower> followers,
            bool scriptVisible,
            float cullDistanceMeters)
        {
            Data = data;
            Root = root;
            WorldPosition = worldPosition;
            Particles = particles;
            Followers = followers;
            ScriptVisible = scriptVisible;
            CullDistanceMeters = cullDistanceMeters;
        }
    }

    private sealed class EffectEmitterEntry
    {
        public long InstanceId { get; }
        public Node3D Root { get; }
        public List<CpuParticles3D> Particles { get; }
        public Node3D? FollowTarget { get; }
        public float? AutoDestroyAge { get; }
        public float Age { get; set; }

        public EffectEmitterEntry(
            long instanceId,
            Node3D root,
            List<CpuParticles3D> particles,
            Node3D? followTarget,
            float? autoDestroyAge)
        {
            InstanceId = instanceId;
            Root = root;
            Particles = particles;
            FollowTarget = followTarget;
            AutoDestroyAge = autoDestroyAge;
        }
    }

    private const float MaxActiveDistanceMeters = 220f;
    private const float MinUniformSpriteMeters = 0.032f;

    private readonly Node3D _placedRoot;
    private readonly Node3D _effectRoot;
    private readonly ImageTexture _fallbackTexture;
    private readonly Shader? _alphaShader;
    private readonly Shader? _alphaLitShader;
    private readonly Shader? _addShader;
    private readonly Shader? _addLitShader;
    private readonly Shader? _distortionShader;
    private readonly Dictionary<(int MatRef, int TexRef, EmitterBlendMode Blend, int SubU, int SubV, bool Loop, bool Lit, bool UnlitAddLift, bool IsDynamic, bool RadialSoftMask, bool LargeTexturedSprite, bool UseNormal, int Nx, int Ny, int Nz), Material> _materialCache = new();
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
        _alphaShader = ResourceLoader.Load<Shader>("res://shaders/ParticleAlpha.gdshader");
        _alphaLitShader = ResourceLoader.Load<Shader>("res://shaders/ParticleAlphaLit.gdshader");
        _addShader = ResourceLoader.Load<Shader>("res://shaders/ParticleAdd.gdshader");
        _addLitShader = ResourceLoader.Load<Shader>("res://shaders/ParticleAddLit.gdshader");
        _distortionShader = ResourceLoader.Load<Shader>("res://shaders/ParticleDistortion.gdshader");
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

        var cullDistancesMeters = new Dictionary<int, float>();
        foreach (var meta in level.PlacementMetadata)
        {
            float cullUu = meta.EffectiveProperties.Properties.GetFloat("CullDistance", 0f);
            if (float.IsFinite(cullUu) && cullUu > 0f)
                cullDistancesMeters[meta.Actor.Index] = cullUu * 0.01f;
        }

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
            float cullMeters = cullDistancesMeters.GetValueOrDefault(placed.ActorExportRef);
            var followers = new List<ParentTrajectoryFollower>();
            var particles = BuildSubEmitterNodes(root, placed.SubEmitters, startVisible, cullMeters, isEffectSpawn: false, followers);
            if (particles.Count == 0)
            {
                root.QueueFree();
                continue;
            }

            if (placed.SpecialLitChannel != 0)
            {
                GodotLevelBuilder.ApplyVisualLayersRecursive(
                    root,
                    Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(placed.SpecialLitChannel));
            }

            root.Visible = startVisible;
            _placedRoot.AddChild(root);

            var entry = new PlacedEmitterEntry(placed, root, pos, particles, followers, startVisible, cullMeters);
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
        long instanceId,
        float cullDistanceMeters = 0f)
    {
        if (template.SubEmitters.Count == 0)
            return false;

        StopEffectEmitter(instanceId);

        bool needsParentBasis = template.SubEmitters.Any(s =>
            s.CoordinateSystem is EmitterCoordinateSystem.Relative or EmitterCoordinateSystem.Camera);
        Node3D? followTarget = null;
        var root = new Node3D { Name = $"FXEmitter_{template.ClassName}_{instanceId}" };
        if (attachToSource && attachParent is not null && GodotObject.IsInstanceValid(attachParent))
        {
            if (needsParentBasis)
            {
                root.Position = Vector3.Zero;
                attachParent.AddChild(root);
            }
            else
            {
                // UE2 Independent/World sub-emitters author offsets and velocities in upright world
                // space even when attached to rotated or inverted skeleton sockets (e.g. BatBubbles).
                root.Position = attachParent.IsInsideTree() ? attachParent.GlobalPosition : worldPos;
                _effectRoot.AddChild(root);
                followTarget = attachParent;
            }
        }
        else
        {
            root.Position = worldPos;
            _effectRoot.AddChild(root);
        }

        var particles = BuildSubEmitterNodes(root, template.SubEmitters, emitting: true, cullDistanceMeters, isEffectSpawn: true);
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
            bool isRibbon = sub.ClassName.Equals("RibbonEmitter", StringComparison.OrdinalIgnoreCase);
            if (!sub.IsOneShot || isRibbon)
            {
                allFinite = false;
                break;
            }
            maxDuration = MathF.Max(maxDuration, sub.LifetimeMax + 0.35f);
        }

        float? autoDestroyAge = allFinite ? MathF.Max(0.5f, maxDuration) : null;
        if (template.LifeSpanSeconds > 0.05f)
            autoDestroyAge = autoDestroyAge is float finiteAge
                ? MathF.Min(finiteAge, template.LifeSpanSeconds)
                : template.LifeSpanSeconds;

        _effectEmitters[instanceId] = new EffectEmitterEntry(
            instanceId,
            root,
            particles,
            followTarget,
            autoDestroyAge);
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
            float maxDist = entry.CullDistanceMeters > 0f
                ? MathF.Min(MaxActiveDistanceMeters, entry.CullDistanceMeters + 3f)
                : MaxActiveDistanceMeters;
            bool inRange = pos.DistanceSquaredTo(cameraPos) <= maxDist * maxDist;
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
                        bool finishedFollower = false;
                        foreach (var f in entry.Followers)
                        {
                            if (ReferenceEquals(f.Child, p) && f.Finished)
                            {
                                finishedFollower = true;
                                break;
                            }
                        }
                        if (!p.OneShot && !finishedFollower)
                            p.Emitting = true;
                    }
                    else
                    {
                        p.Emitting = false;
                    }
                }
            }

            if (dt > 0f && inRange && entry.Followers.Count > 0)
            {
                foreach (var follower in entry.Followers)
                {
                    if (follower.Finished || !GodotObject.IsInstanceValid(follower.Child))
                        continue;
                    follower.Elapsed += dt;
                    if (follower.Elapsed >= follower.ParentLifetime)
                    {
                        follower.Finished = true;
                        follower.Child.Emitting = false;
                    }
                    else
                    {
                        follower.Child.Position = follower.EvaluateOffset(follower.Elapsed);
                    }
                }
            }
        }

        if (_effectEmitters.Count > 0)
        {
            List<long>? expired = null;
            foreach (var (id, entry) in _effectEmitters)
            {
                if (entry.FollowTarget is { } target &&
                    GodotObject.IsInstanceValid(target) &&
                    target.IsInsideTree() &&
                    GodotObject.IsInstanceValid(entry.Root))
                {
                    entry.Root.GlobalPosition = target.GlobalPosition;
                }
                if (dt > 0f)
                {
                    entry.Age += dt;
                    if (entry.AutoDestroyAge is float maxAge && entry.Age >= maxAge)
                    {
                        expired ??= new List<long>();
                        expired.Add(id);
                    }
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
        if (visible)
        {
            foreach (var follower in entry.Followers)
                follower.Reset();
        }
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
        bool emitting,
        float cullDistanceMeters,
        bool isEffectSpawn,
        List<ParentTrajectoryFollower>? followers = null)
    {
        var nodes = new List<CpuParticles3D>(subEmitters.Count);
        for (int i = 0; i < subEmitters.Count; i++)
        {
            var sub = subEmitters[i];
            SubEmitterTemplate? parentSub = (sub.AddLocationFromOtherEmitter >= 0 &&
                                             sub.AddLocationFromOtherEmitter < subEmitters.Count &&
                                             sub.AddLocationFromOtherEmitter != i)
                ? subEmitters[sub.AddLocationFromOtherEmitter]
                : null;
            bool followsFiniteParent = parentSub is not null &&
                                       (parentSub.IsOneShot || !parentSub.RespawnDeadParticles);
            var p = CreateSubEmitterNode(sub, i, emitting, cullDistanceMeters, isEffectSpawn, suppressPreprocess: followsFiniteParent);
            if (p is null)
                continue;
            if (followsFiniteParent && parentSub is not null)
            {
                var baseOffset = ToGodot(sub.StartLocationOffset);
                var parentOffset = ToGodot(parentSub.StartLocationOffset);
                var parentVel = (ToGodot(parentSub.VelocityMin) + ToGodot(parentSub.VelocityMax)) * 0.5f;
                var parentAccel = ToGodot(parentSub.Acceleration);
                var parentLoss = ToGodot(parentSub.VelocityLossAxes);
                float parentLife = (MathF.Max(0.05f, parentSub.LifetimeMin) + MathF.Max(0.05f, parentSub.LifetimeMax)) * 0.5f;
                p.Position = baseOffset + parentOffset;
                followers?.Add(new ParentTrajectoryFollower(p, baseOffset, parentOffset, parentVel, parentAccel, parentLoss, parentLife));
            }
            parent.AddChild(p);
            nodes.Add(p);
        }
        return nodes;
    }

    private CpuParticles3D? CreateSubEmitterNode(
        SubEmitterTemplate sub, int index, bool emitting, float cullDistanceMeters, bool isEffectSpawn, bool suppressPreprocess = false)
    {
        float lifeMin = MathF.Max(0.05f, sub.LifetimeMin);
        float lifeMax = MathF.Max(lifeMin, sub.LifetimeMax);
        float avgLife = (lifeMin + lifeMax) * 0.5f;
        float lifeRandomness = lifeMax > 1e-4f ? Math.Clamp((lifeMax - lifeMin) / lifeMax, 0f, 1f) : 0f;

        bool isRibbon = sub.ClassName.Equals("RibbonEmitter", StringComparison.OrdinalIgnoreCase);
        bool oneShot = !isRibbon && (sub.IsOneShot || (sub.ParticlesPerSecond <= 0.01f && !sub.RespawnDeadParticles));
        int maxCount = Math.Clamp(sub.MaxParticles, 1, 512);
        // CpuParticles3D emits at Amount / Lifetime; for continuous streams where sustained
        // ParticlesPerSecond * Lifetime > MaxParticles, shorten Godot Lifetime to
        // MaxParticles / ParticlesPerSecond so emission rate is preserved. Never shrink one-shot bursts.
        float simLife = (!oneShot && !isRibbon && !sub.RespawnDeadParticles && sub.ParticlesPerSecond > 0.01f &&
                         sub.ParticlesPerSecond * avgLife > maxCount)
            ? MathF.Max(0.25f, maxCount / sub.ParticlesPerSecond)
            : (isRibbon ? Math.Clamp(avgLife, 1.2f, 4.5f) : avgLife);
        int amount = isRibbon
            ? Math.Clamp((int)MathF.Ceiling(simLife * 32f), 32, 160)
            : (oneShot
                ? maxCount
                : (sub.ParticlesPerSecond > 0.01f
                    ? Math.Clamp((int)MathF.Ceiling(sub.ParticlesPerSecond * simLife), 1, maxCount)
                    : maxCount));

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
            var (width, height, sMin, sMax) = ComputeSpriteQuadSizeAndScale(sub);
            bool isLargeTexturedSprite = MathF.Max(width, height) >= 0.25f;
            bool ribbonNeedsRadialFallback = isRibbon && sub.MaterialRef == 0 && sub.TextureRef == 0;
            var mat = GetOrCreateParticleMaterial(sub, !oneShot, isEffectSpawn, radialSoftMask: ribbonNeedsRadialFallback, isLargeTexturedSprite: isLargeTexturedSprite);
            bool isBrightSpark = sub.BlendMode == EmitterBlendMode.Additive &&
                                 sub.MaterialRef > 0 && _level is not null &&
                                 _level.Materials.TryGetValue(sub.MaterialRef, out var sparkMat) &&
                                 sparkMat.EmissiveBrightness > 2.0f;
            if (isBrightSpark)
            {
                width = MathF.Max(width, 0.055f);
                height = MathF.Max(height, 0.055f);
            }
            if (isRibbon)
            {
                float ribbonMin = isEffectSpawn ? 0.24f : 0.16f;
                float ribbonMax = isEffectSpawn ? 0.48f : 0.34f;
                float ribbonWidth = Math.Clamp(MathF.Max(width, ribbonMin), ribbonMin, ribbonMax);
                width = ribbonWidth;
                height = ribbonWidth;
                sMin = isEffectSpawn ? 0.55f : 0.45f;
                sMax = 1.0f;
            }
            mesh = new QuadMesh { Size = new Vector2(width, height), Material = mat };
            scaleMin = sMin;
            scaleMax = sMax;
        }

        var velMin = ToGodot(sub.VelocityMin);
        var velMax = ToGodot(sub.VelocityMax);
        var gravity = ToGodot(sub.Acceleration);
        var lossAxes = ToGodot(sub.VelocityLossAxes);
        float linearDamping = 0f;

        // UE2 VelocityLoss is exponential per-axis drag (dv/dt = acc - loss*v), which approaches
        // terminal velocity acc/loss instead of accelerating linearly forever. Fold damped axes
        // into their analytical UE2 average displacement velocity so rising smoke/embers stay bounded.
        if (lossAxes.LengthSquared() > 1e-4f)
        {
            static float DampedAxisVelocity(float v0, float acc, float loss, float duration)
            {
                if (loss <= 0.05f) return v0;
                float vTerm = acc / loss;
                float expTerm = 1f - MathF.Exp(-loss * duration);
                return vTerm + (v0 - vTerm) * (expTerm / MathF.Max(1e-4f, loss * duration));
            }

            if (lossAxes.X > 0.05f)
            {
                velMin.X = DampedAxisVelocity(velMin.X, gravity.X, lossAxes.X, avgLife);
                velMax.X = DampedAxisVelocity(velMax.X, gravity.X, lossAxes.X, avgLife);
                gravity.X = 0f;
            }
            if (lossAxes.Y > 0.05f)
            {
                velMin.Y = DampedAxisVelocity(velMin.Y, gravity.Y, lossAxes.Y, avgLife);
                velMax.Y = DampedAxisVelocity(velMax.Y, gravity.Y, lossAxes.Y, avgLife);
                gravity.Y = 0f;
            }
            if (lossAxes.Z > 0.05f)
            {
                velMin.Z = DampedAxisVelocity(velMin.Z, gravity.Z, lossAxes.Z, avgLife);
                velMax.Z = DampedAxisVelocity(velMax.Z, gravity.Z, lossAxes.Z, avgLife);
                gravity.Z = 0f;
            }
            float avgDampedSpeed = ((velMin + velMax) * 0.5f).Length();
            linearDamping = Math.Clamp(avgDampedSpeed * 0.18f / MathF.Max(0.5f, avgLife), 0.05f, 1.5f);
        }
        else if (sub.VelocityLoss > 0.01f)
        {
            linearDamping = sub.VelocityLoss;
        }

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
        bool isAdditive = sub.BlendMode == EmitterBlendMode.Additive;
        if (sub.ColorStops is { Count: > 0 } stops)
        {
            var sorted = stops.OrderBy(s => s.Time).ToArray();
            var offsets = new float[sorted.Length];
            var colors = new Color[sorted.Length];
            for (int s = 0; s < sorted.Length; s++)
            {
                offsets[s] = Math.Clamp(sorted[s].Time, 0f, 1f);
                var sc = sorted[s].Color;
                float a = isAdditive ? ComputeAdditiveAlphaFactor(sc) : sc.Af;
                colors[s] = new Color(sc.Rf, sc.Gf, sc.Bf, a);
            }
            gradient.Offsets = offsets;
            gradient.Colors = colors;
        }
        else
        {
            float a0 = isAdditive ? ComputeAdditiveAlphaFactor(sub.ColorStart) : sub.ColorStart.Af;
            float a1 = isAdditive ? ComputeAdditiveAlphaFactor(sub.ColorEnd) : sub.ColorEnd.Af;
            var c0 = new Color(sub.ColorStart.Rf, sub.ColorStart.Gf, sub.ColorStart.Bf, a0);
            var c1 = new Color(sub.ColorEnd.Rf, sub.ColorEnd.Gf, sub.ColorEnd.Bf, a1);
            gradient.SetOffset(0, 0f);
            gradient.SetColor(0, c0);
            gradient.SetOffset(1, 1f);
            gradient.SetColor(1, c1);
        }

        bool isCameraSpace = sub.CoordinateSystem == EmitterCoordinateSystem.Camera;
        float warmupSeconds = sub.RelativeWarmupTime > 0.01f
            ? MathF.Min(avgLife * sub.RelativeWarmupTime, 12f)
            : (isEffectSpawn ? 0f : MathF.Min(avgLife, 2.5f));
        bool hasExplicitSpinRange = MathF.Abs(sub.StartSpinMinDegrees) > 1e-3f ||
                                    MathF.Abs(sub.StartSpinMaxDegrees) > 1e-3f ||
                                    MathF.Abs(sub.SpinSpeedMinDegPerSec) > 1e-3f ||
                                    MathF.Abs(sub.SpinSpeedMaxDegPerSec) > 1e-3f;
        bool keepUprightDirection = sub.DirectionUsage == ParticleDirectionUsage.Up;
        if (sub.SpinParticles && !hasExplicitSpinRange && !keepUprightDirection && scaleMin > 0.88f)
            scaleMin *= 0.72f;
        bool fastBurst = oneShot && (sub.ParticlesPerSecond >= maxCount * 10f || (maxCount <= 4 && sub.ParticlesPerSecond >= maxCount * 2f));
        float explosiveness = DeepSea.Core.Ue2PbrMaterialRules.ComputeParticleExplosiveness(oneShot, fastBurst, maxCount, sub.ParticlesPerSecond);
        if (isRibbon)
            spread = MathF.Max(spread, 22f);
        var p = new CpuParticles3D
        {
            Name = $"{sub.ClassName}_{index}",
            Position = ToGodot(sub.StartLocationOffset),
            Mesh = mesh,
            Amount = amount,
            Lifetime = simLife,
            LifetimeRandomness = lifeRandomness,
            OneShot = oneShot,
            Preprocess = (!oneShot && !suppressPreprocess && emitting && !isCameraSpace) ? warmupSeconds : 0f,
            Explosiveness = explosiveness,
            LocalCoords = sub.CoordinateSystem is EmitterCoordinateSystem.Relative or EmitterCoordinateSystem.Camera,
            Gravity = gravity,
            Direction = dir,
            Spread = spread,
            InitialVelocityMin = initVelMin,
            InitialVelocityMax = initVelMax,
            ScaleAmountMin = scaleMin,
            ScaleAmountMax = scaleMax,
            ColorRamp = gradient,
            Emitting = emitting
        };

        if (sub.SizeStops is { Count: > 0 } sizeStops)
        {
            float peak = 1f;
            foreach (var stop in sizeStops)
                if (stop.Size > peak) peak = stop.Size;
            var curve = new Curve { MinValue = 0f, MaxValue = MathF.Max(1f, peak) };
            foreach (var stop in sizeStops)
                curve.AddPoint(new Vector2(Math.Clamp(stop.Time, 0f, 1f), Math.Clamp(stop.Size, 0.01f, curve.MaxValue)));
            p.ScaleAmountCurve = curve;
        }

        if (linearDamping > 0.01f)
        {
            p.DampingMin = linearDamping * 0.5f;
            p.DampingMax = linearDamping;
        }

        if (sub.SpinParticles)
        {
            // UE2 PTDU_Right aligns sprite +X along particle velocity (+90 deg for upward streams),
            // which compensates authored -90 deg StartSpinRange on vertical streak sprites.
            float directionAngleOffset = sub.DirectionUsage == ParticleDirectionUsage.Right && MathF.Abs(dir.Y) > 0.7f
                ? 90f
                : 0f;
            if (!hasExplicitSpinRange && directionAngleOffset == 0f && !keepUprightDirection)
            {
                p.AngleMin = -22f;
                p.AngleMax = 22f;
            }
            else
            {
                p.AngleMin = sub.StartSpinMinDegrees + directionAngleOffset;
                p.AngleMax = sub.StartSpinMaxDegrees + directionAngleOffset;
                p.AngularVelocityMin = sub.SpinSpeedMinDegPerSec;
                p.AngularVelocityMax = sub.SpinSpeedMaxDegPerSec;
            }
        }

        else if (isRibbon)
        {
            p.AngleMin = 0f;
            p.AngleMax = 360f;
        }

        var spreadVec = ToGodot(sub.StartLocationSpread);
        if (spreadVec.LengthSquared() > 1e-6f)
        {
            p.EmissionShape = CpuParticles3D.EmissionShapeEnum.Box;
            p.EmissionBoxExtents = new Vector3(
                MathF.Max(0.01f, MathF.Abs(spreadVec.X)),
                MathF.Max(0.01f, MathF.Abs(spreadVec.Y)),
                MathF.Max(0.01f, MathF.Abs(spreadVec.Z)));
        }
        else if (isRibbon)
        {
            // Scatter ribbon trail sprites subtly around the trail axis so consecutive sprites blend
            // into organic underwater bubble plumes instead of rigid vertical comb-stripe columns.
            p.EmissionShape = CpuParticles3D.EmissionShapeEnum.Box;
            p.EmissionBoxExtents = new Vector3(0.10f, 0.06f, 0.10f);
        }

        if (sub.SubdivisionsU > 1 || sub.SubdivisionsV > 1)
        {
            if (sub.UseRandomSubdivision)
            {
                p.AnimOffsetMin = 0f;
                p.AnimOffsetMax = 1f;
                p.AnimSpeedMin = 0f;
                p.AnimSpeedMax = 0f;
            }
            else
            {
                p.AnimSpeedMin = 1f;
                p.AnimSpeedMax = 1f;
            }
        }

        if (cullDistanceMeters > 0f)
        {
            p.VisibilityRangeEnd = cullDistanceMeters;
            p.VisibilityRangeEndMargin = 0f;
            // Disable Godot Self fade (Bayer screen-door halftone dithering) on particle clouds;
            // PackageEmitterPlayer.Update() pauses emission cleanly outside cull distance.
            p.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
        }
        else
        {
            p.VisibilityRangeEnd = 0f;
        }

        return p;
    }

    private static (float Width, float Height, float ScaleMin, float ScaleMax) ComputeSpriteQuadSizeAndScale(
        SubEmitterTemplate sub)
    {
        float rawMinX = MathF.Abs(sub.SizeMin.X);
        float rawMaxX = MathF.Abs(sub.SizeMax.X);
        float rawMinZ = MathF.Abs(sub.SizeMin.Z);
        float rawMaxZ = MathF.Abs(sub.SizeMax.Z);

        // UE SpriteEmitter authors width in UE.X (Godot.X) and height in UE.Y (Godot.Z),
        // while UE.Z (Godot.Y) is an unused 3D axis default (0.0 or 1.0 m).
        // When UE.Y was left untouched at 0 or 100 UU (1.0 m), size the quad uniformly from X.
        bool untouchedZ =
            (rawMinZ < 1e-4f && rawMaxZ < 1e-4f) ||
            (MathF.Abs(rawMinZ - 1f) < 1e-3f && MathF.Abs(rawMaxZ - 1f) < 1e-3f);

        float maxW = MathF.Max(rawMinX, rawMaxX);
        float minW = MathF.Min(rawMinX, rawMaxX);
        if (maxW < 1e-4f)
        {
            maxW = untouchedZ ? 0.25f : MathF.Max(rawMinZ, rawMaxZ);
            minW = untouchedZ ? maxW : MathF.Min(rawMinZ, rawMaxZ);
        }

        float maxH;
        float minH;
        if (untouchedZ)
        {
            float minUniform = sub.CoordinateSystem == EmitterCoordinateSystem.Camera ? 0.008f : MinUniformSpriteMeters;
            if (maxW < minUniform)
            {
                float ratio = minW > 1e-5f ? Math.Clamp(minW / maxW, 0.25f, 1f) : 0.7f;
                maxW = minUniform;
                minW = maxW * ratio;
            }
            maxH = maxW;
            minH = minW;
        }
        else
        {
            maxH = MathF.Max(rawMinZ, rawMaxZ);
            minH = MathF.Min(rawMinZ, rawMaxZ);
            if (maxH < 1e-4f)
            {
                maxH = maxW;
                minH = minW;
            }
        }

        float width = Math.Clamp(maxW, 0.008f, 24f);
        float height = Math.Clamp(maxH, 0.008f, 24f);
        float minRatioW = width > 1e-4f ? minW / width : 1f;
        float minRatioH = height > 1e-4f ? minH / height : 1f;
        float scaleMin = Math.Clamp(untouchedZ ? minRatioW : (minRatioW + minRatioH) * 0.5f, 0.1f, 1f);
        return (width, height, scaleMin, 1f);
    }

    private Material GetOrCreateParticleMaterial(SubEmitterTemplate sub, bool loopFlipbook, bool isDynamicEffect = false, bool radialSoftMask = false, bool isLargeTexturedSprite = false)
    {
        bool effectiveLoop = loopFlipbook && !sub.UseRandomSubdivision;
        bool wantsLit = sub.EnablePerPixelLighting || (!sub.ActorUnlit && sub.EnableVertexLighting);
        bool unlitAddLift = sub.BlendMode == EmitterBlendMode.Additive && (!wantsLit || sub.ActorUnlit || isDynamicEffect);
        bool useProjectionNormal = sub.DirectionUsage is ParticleDirectionUsage.Normal
            or ParticleDirectionUsage.UpAndNormal
            or ParticleDirectionUsage.RightAndNormal;
        var pn = sub.ProjectionNormal;
        int nx = useProjectionNormal ? (int)MathF.Round(pn.X * 100f) : 0;
        int ny = useProjectionNormal ? (int)MathF.Round(pn.Y * 100f) : 100;
        int nz = useProjectionNormal ? (int)MathF.Round(pn.Z * 100f) : 0;
        var key = (sub.MaterialRef, sub.TextureRef, sub.BlendMode, sub.SubdivisionsU, sub.SubdivisionsV, effectiveLoop, wantsLit, unlitAddLift, isDynamicEffect, radialSoftMask, isLargeTexturedSprite, useProjectionNormal, nx, ny, nz);
        if (_materialCache.TryGetValue(key, out var cached))
            return cached;

        ResolvedMaterial? resolvedMat = (sub.MaterialRef > 0 && _level is not null &&
                                         _level.Materials.TryGetValue(sub.MaterialRef, out var rm))
            ? rm
            : null;

        // Only route a material to the refraction-only shader when it carries no diffuse/emissive
        // texture of its own (e.g. AirBlast_Shader lens drips). Textured additive/translucent effects
        // with DistortionStrength (e.g. Bubbles_sequence) must keep their authored blend and texture.
        bool isRefractionOnly = resolvedMat is { DistortionStrength: > 0f, AlbedoTextureRef: 0, EmissionTextureRef: 0 };
        var effectiveBlend = (sub.BlendMode == EmitterBlendMode.Distortion || isRefractionOnly)
            ? EmitterBlendMode.Distortion
            : sub.BlendMode;

        if (effectiveBlend == EmitterBlendMode.Distortion && _distortionShader is not null)
        {
            var distMat = new ShaderMaterial { Shader = _distortionShader };
            Texture2D? normTex = (resolvedMat is { NormalTextureRef: > 0 } && _level is not null && _matFactory is not null)
                ? _matFactory.GetTexture(resolvedMat.NormalTextureRef, _level)
                : null;
            distMat.SetShaderParameter("has_normal_tex", normTex is not null);
            if (normTex is not null)
                distMat.SetShaderParameter("normal_tex", normTex);
            float strength = resolvedMat is { DistortionStrength: > 0f }
                ? Math.Clamp(resolvedMat.DistortionStrength * 0.016f, 0.006f, 0.025f)
                : 0.016f;
            distMat.SetShaderParameter("distortion_strength", strength);
            distMat.SetShaderParameter("particles_anim_h_frames", Math.Max(1, sub.SubdivisionsU));
            distMat.SetShaderParameter("particles_anim_v_frames", Math.Max(1, sub.SubdivisionsV));
            distMat.SetShaderParameter("particles_anim_loop", effectiveLoop);
            return _materialCache[key] = distMat;
        }

        if (effectiveBlend == EmitterBlendMode.Opaque)
        {
            Texture2D? tex = null;
            bool hasAlpha = false;
            if (sub.TextureRef > 0 && _level is not null && _matFactory is not null)
            {
                tex = _matFactory.GetTexture(sub.TextureRef, _level);
                hasAlpha = _level.Textures.TryGetValue(sub.TextureRef, out var dt) &&
                           dt.Format != PackagePixelFormat.Dxt1;
            }
            tex ??= _fallbackTexture;

            var opaqueMat = new StandardMaterial3D
            {
                AlbedoColor = Colors.White,
                AlbedoTexture = tex,
                VertexColorUseAsAlbedo = true,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                Transparency = hasAlpha
                    ? BaseMaterial3D.TransparencyEnum.AlphaScissor
                    : BaseMaterial3D.TransparencyEnum.Disabled,
                AlphaScissorThreshold = 0.35f,
                DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly,
                NoDepthTest = false
            };
            if (sub.SubdivisionsU > 1 || sub.SubdivisionsV > 1)
            {
                opaqueMat.ParticlesAnimHFrames = Math.Max(1, sub.SubdivisionsU);
                opaqueMat.ParticlesAnimVFrames = Math.Max(1, sub.SubdivisionsV);
                opaqueMat.ParticlesAnimLoop = effectiveLoop;
            }
            return _materialCache[key] = opaqueMat;
        }

        // Dynamic normal-mapped non-emissive translucent effects (e.g. Int_YBubbles using
        // HeavyBubbles_Shader) must route through ParticleAlphaLit so they shade with ambient/direct
        // light and normal detail instead of glowing as unshaded white blobs.
        bool isDynamicNormalMappedTranslucent = isDynamicEffect &&
                                                resolvedMat is { NormalTextureRef: > 0, EmissionTextureRef: 0 };
        bool useLitAlpha = effectiveBlend != EmitterBlendMode.Additive &&
                           (wantsLit || isDynamicNormalMappedTranslucent) &&
                           (!isDynamicEffect || isDynamicNormalMappedTranslucent) &&
                           resolvedMat is { EmissionTextureRef: 0 } &&
                           _alphaLitShader is not null;
        bool useLitAdd = effectiveBlend == EmitterBlendMode.Additive &&
                         wantsLit &&
                         !isDynamicEffect &&
                         resolvedMat is not { EmissiveBrightness: > 1.2f } &&
                         _addLitShader is not null;
        Shader? chosenShader = effectiveBlend == EmitterBlendMode.Additive
            ? (useLitAdd ? _addLitShader : _addShader)
            : (useLitAlpha ? _alphaLitShader : _alphaShader);
        if (chosenShader is not null)
        {
            var shMat = new ShaderMaterial { Shader = chosenShader };
            bool hasAlbedo = false;
            bool hasOpacity = false;
            Texture2D? albTex = null;
            Texture2D? opTex = null;
            int opChannel = 0;
            Color tint = Colors.White;

            if (resolvedMat is not null && _level is not null && _matFactory is not null)
            {
                int albRef = resolvedMat.AlbedoTextureRef > 0
                    ? resolvedMat.AlbedoTextureRef
                    : resolvedMat.EmissionTextureRef;
                int opRef = resolvedMat.OpacityTextureRef;
                if (albRef > 0) albTex = _matFactory.GetTexture(albRef, _level);
                if (opRef > 0) opTex = _matFactory.GetTexture(opRef, _level);

                if (albTex is null && opTex is not null)
                {
                    // Opacity-only particle shader (e.g. LowMist_Shader, HeavyBubbles_Shader):
                    // never feed the grayscale opacity mask as RGB albedo; tint by DiffuseColor/white.
                    hasAlbedo = false;
                    hasOpacity = true;
                    opChannel = resolvedMat.OpacityChannel;
                    tint = PickNonBlackTint(resolvedMat.DiffuseColor, resolvedMat.EmissiveColor);
                }
                else if (albTex is not null && opTex is not null && opRef != albRef)
                {
                    // Separate diffuse + opacity mask (e.g. BrineSparse_Shader, Foam_Shader).
                    hasAlbedo = true;
                    hasOpacity = true;
                    opChannel = resolvedMat.OpacityChannel;
                    tint = resolvedMat.AlbedoTextureRef > 0
                        ? PickNonBlackTint(resolvedMat.DiffuseColor, Colors.White)
                        : PickNonBlackTint(resolvedMat.EmissiveColor, resolvedMat.DiffuseColor);
                }
                else if (albTex is not null)
                {
                    hasAlbedo = true;
                    hasOpacity = false;
                    if (opRef == albRef)
                    {
                        opChannel = resolvedMat.OpacityChannel;
                    }
                    else if (effectiveBlend != EmitterBlendMode.Additive &&
                             _level.Textures.TryGetValue(albRef, out var albDt) &&
                             albDt.Format == PackagePixelFormat.Dxt1)
                    {
                        // DXT1 has no alpha channel; derive alpha from luminance on translucent sprites
                        // so dark borders do not render as opaque boxes.
                        opChannel = 4;
                    }
                    else
                    {
                        opChannel = 0;
                    }

                    bool preferEmissiveTint = effectiveBlend == EmitterBlendMode.Additive &&
                                              resolvedMat.EmissionTextureRef > 0 &&
                                              resolvedMat.EmissiveBrightness > 1.2f;
                    tint = (resolvedMat.AlbedoTextureRef == 0 && resolvedMat.EmissionTextureRef > 0) || preferEmissiveTint
                        ? PickNonBlackTint(resolvedMat.EmissiveColor, PickNonBlackTint(resolvedMat.DiffuseColor, Colors.White))
                        : PickNonBlackTint(resolvedMat.DiffuseColor, Colors.White);
                }
            }

            if (!hasAlbedo && !hasOpacity)
            {
                if (sub.TextureRef > 0 && _level is not null && _matFactory is not null)
                    albTex = _matFactory.GetTexture(sub.TextureRef, _level);
                albTex ??= _fallbackTexture;
                hasAlbedo = true;
                if (effectiveBlend != EmitterBlendMode.Additive &&
                    sub.TextureRef > 0 && _level is not null &&
                    _level.Textures.TryGetValue(sub.TextureRef, out var subDt) &&
                    subDt.Format == PackagePixelFormat.Dxt1)
                {
                    opChannel = 4;
                }
            }

            shMat.SetShaderParameter("has_albedo_tex", hasAlbedo);
            if (albTex is not null)
                shMat.SetShaderParameter("albedo_tex", albTex);
            shMat.SetShaderParameter("has_opacity_tex", hasOpacity);
            if (opTex is not null)
                shMat.SetShaderParameter("opacity_tex", opTex);
            if (useLitAlpha)
            {
                Texture2D? normTex = (resolvedMat is { NormalTextureRef: > 0 } && _level is not null && _matFactory is not null)
                    ? _matFactory.GetTexture(resolvedMat.NormalTextureRef, _level)
                    : null;
                shMat.SetShaderParameter("has_normal_tex", normTex is not null);
                if (normTex is not null)
                {
                    var surf = Ue2PbrMaterialRules.ComputeLitParticleSurfaceParams(
                        resolvedMat?.Glossiness ?? 0f,
                        resolvedMat?.SpecularBrightness ?? 0f);
                    shMat.SetShaderParameter("normal_tex", normTex);
                    shMat.SetShaderParameter("particle_roughness", surf.Roughness);
                    shMat.SetShaderParameter("particle_specular", surf.Specular);
                    shMat.SetShaderParameter("normal_map_depth", surf.NormalDepth);
                    shMat.SetShaderParameter("soft_depth_dist", surf.SoftDepthMeters);
                    shMat.RenderPriority = 3;
                }
            }
            else if (isDynamicEffect && effectiveBlend == EmitterBlendMode.Translucent)
            {
                shMat.RenderPriority = 3;
            }
            shMat.SetShaderParameter("opacity_channel", opChannel);
            shMat.SetShaderParameter("material_tint", tint);
            shMat.SetShaderParameter("particles_anim_h_frames", Math.Max(1, sub.SubdivisionsU));
            shMat.SetShaderParameter("particles_anim_v_frames", Math.Max(1, sub.SubdivisionsV));
            shMat.SetShaderParameter("particles_anim_loop", effectiveLoop);
            shMat.SetShaderParameter("use_projection_normal", useProjectionNormal);
            shMat.SetShaderParameter("projection_normal", ToGodot(pn));
            if (effectiveBlend == EmitterBlendMode.Additive)
            {
                if (!useLitAdd)
                {
                    bool moderateLargeFireCore = isLargeTexturedSprite && hasAlbedo && resolvedMat is { AlbedoTextureRef: > 0 };
                    float emGain = DeepSea.Core.Ue2PbrMaterialRules.ComputeParticleEmissiveGain(
                        resolvedMat?.EmissiveBrightness ?? 0f, moderateLargeFireCore);
                    shMat.SetShaderParameter("albedo_gamma_lift", unlitAddLift ? 0.55f : (isDynamicEffect ? 0.62f : 1.0f));
                    shMat.SetShaderParameter("emissive_gain", emGain);
                    if (isDynamicEffect)
                        shMat.RenderPriority = 3;
                }
                shMat.SetShaderParameter("radial_soft_mask", radialSoftMask);
            }
            return _materialCache[key] = shMat;
        }

        Texture2D? fallbackTex = null;
        if (sub.TextureRef > 0 && _level is not null && _matFactory is not null)
            fallbackTex = _matFactory.GetTexture(sub.TextureRef, _level);
        fallbackTex ??= _fallbackTexture;

        var mat = new StandardMaterial3D
        {
            AlbedoColor = Colors.White,
            AlbedoTexture = fallbackTex,
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = effectiveBlend == EmitterBlendMode.Additive
                ? BaseMaterial3D.BlendModeEnum.Add
                : BaseMaterial3D.BlendModeEnum.Mix,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false
        };

        if (sub.SubdivisionsU > 1 || sub.SubdivisionsV > 1)
        {
            mat.ParticlesAnimHFrames = Math.Max(1, sub.SubdivisionsU);
            mat.ParticlesAnimVFrames = Math.Max(1, sub.SubdivisionsV);
            mat.ParticlesAnimLoop = effectiveLoop;
        }

        return _materialCache[key] = mat;
    }

    private static float ComputeAdditiveAlphaFactor(UnrealColor sc)
    {
        float maxRgb = MathF.Max(sc.Rf, MathF.Max(sc.Gf, sc.Bf));
        if (maxRgb <= 1e-4f)
            return 1f;
        return Math.Clamp(sc.Af / maxRgb, 0f, 1f);
    }

    private static Color PickNonBlackTint(UnrealColor primary, UnrealColor secondary)
    {
        if (primary.R > 0 || primary.G > 0 || primary.B > 0)
            return new Color(primary.Rf, primary.Gf, primary.Bf, 1f);
        if (secondary.R > 0 || secondary.G > 0 || secondary.B > 0)
            return new Color(secondary.Rf, secondary.Gf, secondary.Bf, 1f);
        return Colors.White;
    }

    private static Color PickNonBlackTint(UnrealColor primary, Color fallback)
    {
        if (primary.R > 0 || primary.G > 0 || primary.B > 0)
            return new Color(primary.Rf, primary.Gf, primary.Bf, 1f);
        return fallback;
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
