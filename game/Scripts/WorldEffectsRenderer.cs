using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Renders particles and dynamic lights for active world effects.
/// </summary>
public sealed class WorldEffectsRenderer
{
    private sealed class EffectVisualNode
    {
        public long InstanceId { get; }
        public VisualEffectKind Kind { get; }
        public Node3D Root { get; }
        public OmniLight3D? Light { get; }
        public float BaseEnergy { get; }
        public bool HasPackageEmitter { get; }
        public float? DurationSeconds { get; }
        public float Age { get; set; }

        public EffectVisualNode(
            long id, VisualEffectKind kind, Node3D root, OmniLight3D? light, float baseEnergy,
            bool hasPackageEmitter = false, float? durationSeconds = null)
        {
            InstanceId = id; Kind = kind; Root = root; Light = light; BaseEnergy = baseEnergy;
            HasPackageEmitter = hasPackageEmitter;
            DurationSeconds = durationSeconds;
        }
    }

    private readonly Node3D _effectsRoot;
    private readonly Dictionary<long, EffectVisualNode> _active = new();
    private readonly ImageTexture _softCircleTex;
    private readonly StandardMaterial3D _sparkMat;
    private readonly StandardMaterial3D _fireMat;
    private readonly StandardMaterial3D _waterMat;
    private readonly StandardMaterial3D _dustMat;
    private readonly StandardMaterial3D _bloodMat;
    private PackageEmitterPlayer? _packagePlayer;
    private IReadOnlyDictionary<string, EffectEmitterTemplate>? _effectTemplates;

    public int ActiveVisualCount =>
        _active.Values.Count(v => !v.HasPackageEmitter) + (_packagePlayer?.ActiveEmitterCount ?? 0);

    public PackageEmitterPlayer? PackageEmitters => _packagePlayer;

    public WorldEffectsRenderer(
        Node3D levelRoot,
        PackageEmitterPlayer? packagePlayer = null,
        IReadOnlyDictionary<string, EffectEmitterTemplate>? effectTemplates = null)
    {
        _effectsRoot = new Node3D { Name = "WorldEffects" };
        levelRoot.AddChild(_effectsRoot);

        _softCircleTex = MakeSoftCircleTexture();
        _sparkMat = MakeParticleMat(new Color(0.55f, 0.90f, 1.0f), emission: 5.0f, additive: true, _softCircleTex);
        _fireMat = MakeParticleMat(new Color(1.0f, 0.52f, 0.14f), emission: 3.6f, additive: true, _softCircleTex);
        _waterMat = MakeParticleMat(new Color(0.55f, 0.78f, 0.84f, 0.24f), emission: 0f, additive: false, _softCircleTex);
        _dustMat = MakeParticleMat(new Color(0.58f, 0.54f, 0.46f, 0.52f), emission: 0f, additive: false, _softCircleTex);
        _bloodMat = MakeParticleMat(new Color(0.55f, 0.04f, 0.04f, 0.80f), emission: 0f, additive: false, _softCircleTex);
        _packagePlayer = packagePlayer;
        _effectTemplates = effectTemplates;
    }

    public void AttachPackageEmitters(
        PackageEmitterPlayer player,
        IReadOnlyDictionary<string, EffectEmitterTemplate> templates)
    {
        _packagePlayer = player;
        _effectTemplates = templates;
    }

    public void OnEffectStarted(ActiveVisualEffect effect, Vector3 worldPos, Node3D? attachParent = null)
    {
        if (effect.Kind == VisualEffectKind.FadeOut)
            return;

        if (TryResolveEffectTemplate(effect, out string templateKey, out var template) &&
            _packagePlayer is not null &&
            _packagePlayer.SpawnEffectEmitter(templateKey, template, worldPos, attachParent, effect.AttachToSource, effect.InstanceId))
        {
            // Package spark emitters author their own separate SpawnedLight entries (e.g. short-range
            // palette-animated wire lights) when dynamic illumination is intended; do not invent a wide
            // synthetic cyan floodlight on top of every package spark emitter.
            if (effect.Kind is VisualEffectKind.Fire or VisualEffectKind.Explosion or
                VisualEffectKind.ElectricFlash or VisualEffectKind.LightPulse)
            {
                var lightRoot = CreateEffectRoot(effect, worldPos, attachParent);
                var (lightNode, energy) = AttachDynamicLight(lightRoot, effect.Kind);
                _active[effect.InstanceId] = new EffectVisualNode(
                    effect.InstanceId, effect.Kind, lightRoot, lightNode, energy,
                    hasPackageEmitter: true, durationSeconds: effect.DurationSeconds);
            }
            return;
        }

        if (effect.Kind == VisualEffectKind.Generic)
            return;

        var root = CreateEffectRoot(effect, worldPos, attachParent);

        OmniLight3D? light = null;
        float baseEnergy = 0f;

        switch (effect.Kind)
        {
            case VisualEffectKind.Sparks:
            case VisualEffectKind.ElectricFlash:
                light = AddLight(root, new Color(0.42f, 0.86f, 1.0f), effect.Kind == VisualEffectKind.ElectricFlash ? 5.2f : 3.2f, 6.5f);
                baseEnergy = light.LightEnergy;
                AddParticles(root, _sparkMat, size: 0.045f, amount: 18, lifetime: 0.55f,
                    oneShot: effect.DurationSeconds is not null, gravity: new Vector3(0f, -9.5f, 0f),
                    dir: Vector3.Up, spread: 75f, minVel: 1.6f, maxVel: 4.5f);
                break;

            case VisualEffectKind.Fire:
                light = AddLight(root, new Color(1.0f, 0.52f, 0.16f), 2.8f, 7.5f);
                baseEnergy = light.LightEnergy;
                AddParticles(root, _fireMat, size: 0.16f, amount: 22, lifetime: 0.9f,
                    oneShot: false, gravity: new Vector3(0f, 2.2f, 0f),
                    dir: Vector3.Up, spread: 28f, minVel: 0.4f, maxVel: 1.4f);
                break;

            case VisualEffectKind.Explosion:
                light = AddLight(root, new Color(1.0f, 0.68f, 0.25f), 8.5f, 14f);
                baseEnergy = light.LightEnergy;
                AddParticles(root, _fireMat, size: 0.28f, amount: 30, lifetime: 0.85f,
                    oneShot: true, gravity: new Vector3(0f, 1.2f, 0f),
                    dir: Vector3.Up, spread: 180f, minVel: 2.2f, maxVel: 7.5f);
                AddParticles(root, _dustMat, size: 0.24f, amount: 20, lifetime: 1.3f,
                    oneShot: true, gravity: new Vector3(0f, -4.5f, 0f),
                    dir: Vector3.Up, spread: 150f, minVel: 1.5f, maxVel: 5.0f);
                break;

            case VisualEffectKind.WaterSplash:
                AddParticles(root, _waterMat, size: 0.048f, amount: 22, lifetime: 0.85f,
                    oneShot: effect.DurationSeconds is not null, gravity: new Vector3(0f, -9.0f, 0f),
                    dir: Vector3.Down, spread: 48f, minVel: 0.6f, maxVel: 2.2f);
                break;

            case VisualEffectKind.WaterDrip:
                AddParticles(root, _waterMat, size: 0.05f, amount: 12, lifetime: 1.2f,
                    oneShot: false, gravity: new Vector3(0f, -9.0f, 0f),
                    dir: Vector3.Down, spread: 18f, minVel: 0.2f, maxVel: 0.9f);
                break;

            case VisualEffectKind.DustDebris:
                AddParticles(root, _dustMat, size: 0.14f, amount: 22, lifetime: 1.5f,
                    oneShot: effect.DurationSeconds is not null, gravity: new Vector3(0f, -4.8f, 0f),
                    dir: Vector3.Down, spread: 60f, minVel: 0.4f, maxVel: 2.2f);
                break;

            case VisualEffectKind.Blood:
                AddParticles(root, _bloodMat, size: 0.08f, amount: 16, lifetime: 0.65f,
                    oneShot: true, gravity: new Vector3(0f, -9.0f, 0f),
                    dir: Vector3.Up, spread: 95f, minVel: 0.8f, maxVel: 3.2f);
                break;

            case VisualEffectKind.LightPulse:
                light = AddLight(root, new Color(0.95f, 0.86f, 0.58f), 2.4f, 6.5f);
                baseEnergy = light.LightEnergy;
                break;
        }

        _active[effect.InstanceId] = new EffectVisualNode(
            effect.InstanceId, effect.Kind, root, light, baseEnergy,
            hasPackageEmitter: false, durationSeconds: effect.DurationSeconds);
    }

    public void OnEffectStopped(ActiveVisualEffect effect)
    {
        _packagePlayer?.StopEffectEmitter(effect.InstanceId);
        RemoveVisual(effect.InstanceId);
    }

    public void Update(float dt, Vector3? cameraPos = null)
    {
        if (_packagePlayer is not null)
        {
            Vector3 cam = cameraPos ??
                (_effectsRoot.IsInsideTree() ? _effectsRoot.GetViewport()?.GetCamera3D()?.GlobalPosition : null) ??
                Vector3.Zero;
            _packagePlayer.Update(dt, cam);
        }

        List<long>? expiredIds = null;
        foreach (var v in _active.Values)
        {
            v.Age += dt;
            if (!v.HasPackageEmitter && v.DurationSeconds is float dur && dur > 0f && v.Age >= dur)
            {
                expiredIds ??= new List<long>();
                expiredIds.Add(v.InstanceId);
                continue;
            }
            if (v.Light is null || !GodotObject.IsInstanceValid(v.Light)) continue;

            v.Light.LightEnergy = v.Kind switch
            {
                VisualEffectKind.Sparks or VisualEffectKind.ElectricFlash =>
                    v.BaseEnergy * (0.35f + 0.65f * MathF.Abs(MathF.Sin(v.Age * 37f) * MathF.Cos(v.Age * 19f))),
                VisualEffectKind.Fire =>
                    v.BaseEnergy * (0.78f + 0.22f * MathF.Sin(v.Age * 14f) + 0.12f * MathF.Sin(v.Age * 29f)),
                VisualEffectKind.Explosion =>
                    v.BaseEnergy * MathF.Exp(-v.Age * 4.5f),
                VisualEffectKind.LightPulse =>
                    v.BaseEnergy * (0.55f + 0.45f * MathF.Sin(v.Age * 4.2f)),
                _ => v.BaseEnergy
            };
        }
        if (expiredIds is not null)
        {
            foreach (long id in expiredIds)
                RemoveVisual(id);
        }
    }

    public void Clear()
    {
        _packagePlayer?.ClearEffectEmitters();
        foreach (long id in _active.Keys.ToArray())
            RemoveVisual(id);
    }

    private Node3D CreateEffectRoot(ActiveVisualEffect effect, Vector3 worldPos, Node3D? attachParent)
    {
        var root = new Node3D { Name = $"VFX_{effect.Kind}_{effect.InstanceId}" };
        bool parented = attachParent is not null && GodotObject.IsInstanceValid(attachParent) && effect.AttachToSource;
        if (parented)
        {
            root.Position = Vector3.Zero;
            attachParent!.AddChild(root);
        }
        else
        {
            root.Position = worldPos;
            _effectsRoot.AddChild(root);
        }
        return root;
    }

    private static (OmniLight3D? Light, float BaseEnergy) AttachDynamicLight(Node3D root, VisualEffectKind kind)
    {
        OmniLight3D? light = kind switch
        {
            VisualEffectKind.Sparks or VisualEffectKind.ElectricFlash =>
                AddLight(root, new Color(0.42f, 0.86f, 1.0f), kind == VisualEffectKind.ElectricFlash ? 5.2f : 3.2f, 6.5f),
            VisualEffectKind.Fire =>
                AddLight(root, new Color(1.0f, 0.52f, 0.16f), 2.8f, 7.5f),
            VisualEffectKind.Explosion =>
                AddLight(root, new Color(1.0f, 0.68f, 0.25f), 8.5f, 14f),
            VisualEffectKind.LightPulse =>
                AddLight(root, new Color(0.95f, 0.86f, 0.58f), 2.4f, 6.5f),
            _ => null
        };
        return (light, light?.LightEnergy ?? 0f);
    }

    private bool TryResolveEffectTemplate(
        ActiveVisualEffect effect,
        out string matchedKey,
        out EffectEmitterTemplate template)
    {
        matchedKey = "";
        template = null!;
        if (_effectTemplates is null || _effectTemplates.Count == 0)
            return false;

        string?[] candidates = !string.IsNullOrWhiteSpace(effect.EffectClassName)
            ? [effect.EffectClassName, effect.SpecName, effect.Tag]
            : [effect.SpecName, effect.Tag];
        foreach (string? candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            if (_effectTemplates.TryGetValue(candidate, out var found))
            {
                matchedKey = candidate;
                template = found;
                return true;
            }
            int dot = candidate.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < candidate.Length)
            {
                string leaf = candidate[(dot + 1)..];
                if (_effectTemplates.TryGetValue(leaf, out found))
                {
                    matchedKey = leaf;
                    template = found;
                    return true;
                }
            }
        }
        return false;
    }

    private void RemoveVisual(long id)
    {
        if (_active.Remove(id, out var v) && GodotObject.IsInstanceValid(v.Root))
            v.Root.QueueFree();
    }

    private static OmniLight3D AddLight(Node3D parent, Color color, float energy, float range)
    {
        var lt = new OmniLight3D
        {
            LightColor = color,
            LightEnergy = energy,
            OmniRange = range,
            OmniAttenuation = 1.15f
        };
        parent.AddChild(lt);
        return lt;
    }

    private static void AddParticles(
        Node3D parent, Material mat, float size, int amount, float lifetime, bool oneShot,
        Vector3 gravity, Vector3 dir, float spread, float minVel, float maxVel)
    {
        var quad = new QuadMesh { Size = new Vector2(size, size), Material = mat };
        var p = new CpuParticles3D
        {
            Mesh = quad,
            Amount = amount,
            Lifetime = lifetime,
            OneShot = oneShot,
            Explosiveness = oneShot ? 0.85f : 0.15f,
            Gravity = gravity,
            Direction = dir,
            Spread = spread,
            InitialVelocityMin = minVel,
            InitialVelocityMax = maxVel,
            Emitting = true
        };
        parent.AddChild(p);
    }

    private static StandardMaterial3D MakeParticleMat(Color color, float emission, bool additive, Texture2D alphaTex) => new()
    {
        AlbedoColor = color,
        AlbedoTexture = alphaTex,
        EmissionEnabled = emission > 0f,
        Emission = color,
        EmissionEnergyMultiplier = emission,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
        NoDepthTest = false
    };

    private static ImageTexture MakeSoftCircleTexture()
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
