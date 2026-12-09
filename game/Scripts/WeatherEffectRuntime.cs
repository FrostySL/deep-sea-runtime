using System;
using System.Collections.Generic;
using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Generic runtime for placed Engine.xWeatherEffect actors (e.g. OceanBrineWeather).
/// Maintains camera-centered world-anchored drifting particle volumes gated by authored
/// BSP zone membership (OnlyPlayInZone) with smooth cabin-clearance and boundary fades.
/// </summary>
public sealed class WeatherEffectRuntime
{
    private const float CabinClearanceMinMeters = 2.05f;
    private const float CabinClearanceFullMeters = 3.05f;
    private const float FadeInRatePerSec = 1.35f;
    private const float FadeOutRatePerSec = 1.80f;

    private readonly Node3D _root;
    private readonly List<WeatherLayer> _layers = [];

    private sealed class WeatherLayer
    {
        public required MultiMeshInstance3D Instance { get; init; }
        public required MultiMesh MultiMesh { get; init; }
        public required ShaderMaterial Material { get; init; }
        public required HashSet<int> ActiveZones { get; init; }
        public required bool OnlyPlayInZone { get; init; }
        public required float HalfExtentMeters { get; init; }
        public required Vector3 DriftDirection { get; init; }
        public required ParticleState[] Particles { get; init; }
        public float FadeWeight;
        public float ElapsedSeconds;
        public bool Initialized;
    }

    private struct ParticleState
    {
        public Vector3 WorldPos;
        public float Speed;
        public float Size;
        public float Age;
        public float Lifetime;
        public float SpinRadians;
        public float SpinRateRadians;
        public float Phase;
        public float TileNormalized;
    }

    public int LayerCount => _layers.Count;

    public WeatherEffectRuntime(Node3D parent, BsmLevelData level, GodotMaterialFactory matFactory)
    {
        _root = new Node3D { Name = "WeatherEffects" };
        parent.AddChild(_root);

        if (level.WeatherEffects.Count == 0)
            return;

        Shader? shader = ResourceLoader.Load<Shader>("res://shaders/WeatherParticle.gdshader");
        if (shader is null)
            return;

        var grouped = new Dictionary<(string ClassName, int MaterialRef, bool OnlyInZone), (PlacedWeatherEffect First, HashSet<int> Zones)>();
        foreach (var effect in level.WeatherEffects)
        {
            var key = (effect.ClassName.ToLowerInvariant(), effect.MaterialRef, effect.OnlyPlayInZone);
            if (!grouped.TryGetValue(key, out var entry))
            {
                entry = (effect, new HashSet<int>());
                grouped[key] = entry;
            }
            if (effect.ZoneNumber >= 0)
                entry.Zones.Add(effect.ZoneNumber);
        }

        foreach (var (_, (effect, zones)) in grouped)
        {
            var layer = CreateLayer(effect, zones, level, matFactory, shader);
            if (layer is not null)
                _layers.Add(layer);
        }
    }

    public void Reset()
    {
        foreach (var layer in _layers)
        {
            layer.FadeWeight = 0f;
            layer.ElapsedSeconds = 0f;
            layer.Instance.Visible = false;
        }
    }

    public void Update(float dt, Vector3 cameraPos, int activeZoneNumber, System.Numerics.Vector3 zoneFogColor)
    {
        if (_layers.Count == 0)
            return;

        float safeDt = Math.Clamp(dt, 0f, 0.1f);
        var ambientTint = new Color(
            Math.Clamp(zoneFogColor.X * 1.75f + 0.16f, 0.16f, 0.80f),
            Math.Clamp(zoneFogColor.Y * 1.85f + 0.24f, 0.22f, 0.92f),
            Math.Clamp(zoneFogColor.Z * 1.85f + 0.26f, 0.24f, 0.95f));

        foreach (var layer in _layers)
        {
            bool shouldPlay = !layer.OnlyPlayInZone ||
                              (activeZoneNumber >= 0 && layer.ActiveZones.Contains(activeZoneNumber));
            float target = shouldPlay ? 1f : 0f;
            float rate = shouldPlay ? FadeInRatePerSec : FadeOutRatePerSec;
            layer.FadeWeight = MoveToward(layer.FadeWeight, target, rate * safeDt);

            if (layer.FadeWeight <= 1e-4f)
            {
                layer.Instance.Visible = false;
                continue;
            }

            layer.Instance.Visible = true;
            layer.Instance.GlobalPosition = cameraPos;
            layer.Material.SetShaderParameter("ambient_tint", ambientTint);
            layer.ElapsedSeconds += safeDt;

            float half = layer.HalfExtentMeters;
            float span = half * 2f;
            float outerFadeStart = half * 0.68f;
            float outerFadeEnd = half * 0.98f;
            var particles = layer.Particles;

            if (!layer.Initialized)
            {
                for (int i = 0; i < particles.Length; i++)
                    particles[i].WorldPos += cameraPos;
                layer.Initialized = true;
            }

            for (int i = 0; i < particles.Length; i++)
            {
                ref var p = ref particles[i];
                p.Age += safeDt;
                if (p.Age >= p.Lifetime)
                    p.Age -= p.Lifetime;
                p.SpinRadians += p.SpinRateRadians * safeDt;

                // Gentle deep-sea drift plus slow multi-frequency eddy so suspended brine feels alive.
                float swayPhase = layer.ElapsedSeconds * 0.45f + p.Phase;
                var eddy = new Vector3(
                    MathF.Sin(swayPhase) * 0.045f,
                    MathF.Cos(swayPhase * 0.73f + 1.1f) * 0.032f,
                    MathF.Sin(swayPhase * 0.61f + 2.3f) * 0.045f);
                p.WorldPos += (layer.DriftDirection * p.Speed + eddy) * safeDt;

                // Seamless modulo wrap around cameraPos so particles stay world-anchored with true parallax.
                float dx = WrapDelta(p.WorldPos.X - cameraPos.X, half, span);
                float dy = WrapDelta(p.WorldPos.Y - cameraPos.Y, half, span);
                float dz = WrapDelta(p.WorldPos.Z - cameraPos.Z, half, span);
                p.WorldPos = new Vector3(cameraPos.X + dx, cameraPos.Y + dy, cameraPos.Z + dz);

                float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                float innerFade = Smoothstep(CabinClearanceMinMeters, CabinClearanceFullMeters, dist);
                float outerFade = 1f - Smoothstep(outerFadeStart, outerFadeEnd, dist);
                float lifePhase = MathF.Sin(MathF.PI * Math.Clamp(p.Age / p.Lifetime, 0f, 1f));
                float alpha = Math.Clamp(layer.FadeWeight * innerFade * outerFade * lifePhase, 0f, 1f);

                var xform = new Transform3D(
                    Basis.Identity.Scaled(new Vector3(p.Size, p.Size, p.Size)),
                    new Vector3(dx, dy, dz));
                layer.MultiMesh.SetInstanceTransform(i, xform);
                layer.MultiMesh.SetInstanceColor(i, new Color(1f, 1f, 1f, alpha));
                layer.MultiMesh.SetInstanceCustomData(i, new Color(p.SpinRadians, p.TileNormalized, 0f, 0f));
            }
        }
    }

    private WeatherLayer? CreateLayer(
        PlacedWeatherEffect effect,
        HashSet<int> activeZones,
        BsmLevelData level,
        GodotMaterialFactory matFactory,
        Shader shader)
    {
        if (effect.OnlyPlayInZone && activeZones.Count == 0)
            return null;

        int count = Math.Clamp(effect.NumParticles, 24, 320);
        float halfExtent = Math.Clamp(MathF.Max(effect.MaxEyeDistanceMeters * 1.45f, effect.FadeInDistanceMeters * 0.90f), 6.0f, 12.0f);

        var shMat = new ShaderMaterial { Shader = shader, RenderPriority = 1 };
        bool hasAlbedo = false;
        bool hasOpacity = false;
        int opChannel = 1;
        Color tint = Colors.White;

        if (effect.MaterialRef > 0 && level.Materials.TryGetValue(effect.MaterialRef, out var rm))
        {
            Texture2D? albTex = rm.AlbedoTextureRef > 0 ? matFactory.GetTexture(rm.AlbedoTextureRef, level) : null;
            Texture2D? opTex = rm.OpacityTextureRef > 0 ? matFactory.GetTexture(rm.OpacityTextureRef, level) : null;
            if (albTex is not null)
            {
                shMat.SetShaderParameter("albedo_tex", albTex);
                hasAlbedo = true;
            }
            if (opTex is not null)
            {
                shMat.SetShaderParameter("opacity_tex", opTex);
                hasOpacity = true;
                PackagePixelFormat? opFormat = level.Textures.TryGetValue(rm.OpacityTextureRef, out var opData)
                    ? opData.Format
                    : null;
                opChannel = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(
                    rm.OpacityTextureRef, rm.OpacityChannel, rm.NormalTextureRef, opFormat);
            }
            else if (albTex is not null)
            {
                PackagePixelFormat? albFormat = level.Textures.TryGetValue(rm.AlbedoTextureRef, out var albData)
                    ? albData.Format
                    : null;
                opChannel = Ue2PbrMaterialRules.ResolveOpaqueMaskChannel(
                    rm.AlbedoTextureRef, rm.OpacityChannel, rm.NormalTextureRef, albFormat);
            }
            if (rm.DiffuseColor.R > 0 || rm.DiffuseColor.G > 0 || rm.DiffuseColor.B > 0)
                tint = new Color(rm.DiffuseColor.Rf, rm.DiffuseColor.Gf, rm.DiffuseColor.Bf, 1f);
        }

        shMat.SetShaderParameter("has_albedo_tex", hasAlbedo);
        shMat.SetShaderParameter("has_opacity_tex", hasOpacity);
        shMat.SetShaderParameter("opacity_channel", opChannel);
        shMat.SetShaderParameter("material_tint", tint);
        shMat.SetShaderParameter("num_cols", Math.Max(1, effect.NumCols));
        shMat.SetShaderParameter("num_rows", Math.Max(1, effect.NumRows));

        var quad = new QuadMesh { Size = Vector2.One, Material = shMat };
        var multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            Mesh = quad,
            InstanceCount = count
        };

        var rng = new Random(effect.ActorExportRef * 73856093 ^ count * 19349663);
        var particles = new ParticleState[count];
        float sizeMin = Math.Clamp(effect.SizeMinMeters, 0.15f, 3.0f);
        float sizeMax = Math.Clamp(MathF.Max(sizeMin, effect.SizeMaxMeters), sizeMin, 3.5f);
        float speedMin = Math.Clamp(effect.SpeedMinMetersPerSec, 0.01f, 3.0f);
        float speedMax = Math.Clamp(MathF.Max(speedMin, effect.SpeedMaxMetersPerSec), speedMin, 4.0f);
        float lifeMin = Math.Clamp(effect.LifeMinSeconds, 1.0f, 15.0f);
        float lifeMax = Math.Clamp(MathF.Max(lifeMin, effect.LifeMaxSeconds), lifeMin, 20.0f);

        for (int i = 0; i < count; i++)
        {
            float life = Lerp(lifeMin, lifeMax, (float)rng.NextDouble());
            particles[i] = new ParticleState
            {
                WorldPos = new Vector3(
                    Lerp(-halfExtent, halfExtent, (float)rng.NextDouble()),
                    Lerp(-halfExtent, halfExtent, (float)rng.NextDouble()),
                    Lerp(-halfExtent, halfExtent, (float)rng.NextDouble())),
                Speed = Lerp(speedMin, speedMax, (float)rng.NextDouble()),
                Size = Lerp(sizeMin, sizeMax, (float)rng.NextDouble()),
                Age = (float)rng.NextDouble() * life,
                Lifetime = life,
                SpinRadians = (float)rng.NextDouble() * MathF.Tau,
                SpinRateRadians = Lerp(-0.18f, 0.18f, (float)rng.NextDouble()),
                Phase = (float)rng.NextDouble() * MathF.Tau,
                TileNormalized = (float)rng.NextDouble()
            };
        }

        var drift = new Vector3(effect.SpawnVelocity.X, effect.SpawnVelocity.Y, effect.SpawnVelocity.Z);
        drift = drift.LengthSquared() > 1e-6f ? drift.Normalized() : new Vector3(0.4f, 0.7f, 0.4f).Normalized();

        float aabbHalf = halfExtent + sizeMax;
        var instance = new MultiMeshInstance3D
        {
            Name = $"Weather_{effect.ClassName}",
            Multimesh = multiMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(
                new Vector3(-aabbHalf, -aabbHalf, -aabbHalf),
                new Vector3(aabbHalf * 2f, aabbHalf * 2f, aabbHalf * 2f)),
            Visible = false
        };
        _root.AddChild(instance);

        return new WeatherLayer
        {
            Instance = instance,
            MultiMesh = multiMesh,
            Material = shMat,
            ActiveZones = activeZones,
            OnlyPlayInZone = effect.OnlyPlayInZone,
            HalfExtentMeters = halfExtent,
            DriftDirection = drift,
            Particles = particles
        };
    }

    private static float WrapDelta(float delta, float half, float span)
    {
        if (delta > half || delta < -half)
        {
            delta = ((delta + half) % span + span) % span - half;
        }
        return delta;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float MoveToward(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta)
            return target;
        return current + MathF.Sign(target - current) * maxDelta;
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
