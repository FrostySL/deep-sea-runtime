using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Renders relative, socket-mounted beam and sprite emitters with their package materials.</summary>
internal sealed partial class FirstPersonEmitterPlayback : Node3D
{
    private sealed record Particle(float Birth, float Life, Vector3 Start, Vector3 End, Vector3 Size, Vector3 Velocity, int Seed);

    private readonly FirstPersonEmitter _source;
    private readonly Material _material;
    private readonly Random _random;
    private readonly List<Particle> _particles = [];
    private readonly ImmediateMesh _geometry = new();
    private readonly float _delay;
    private readonly float _interval;
    private readonly int _limit;
    private readonly bool _burst;
    private readonly EffectScalarRange? _resetDelay;
    private readonly bool _impactSprite;
    private float? _resetAt;
    private float _age;
    private float _nextEmission;
    private int _emitted;

    public FirstPersonEmitterPlayback(FirstPersonEmitter source, Material material, int seed, bool burst = false,
        EffectScalarRange? resetDelay = null, bool impactSprite = false)
    {
        _source = source;
        _material = material;
        _random = new Random(seed);
        _burst = burst;
        _resetDelay = resetDelay;
        _impactSprite = impactSprite;
        _delay = Math.Max(0f, Choose(source.InitialDelaySeconds));
        _nextEmission = _delay;
        float rate = burst ? source.InitialParticlesPerSecond : source.ParticlesPerSecond;
        _interval = rate > 0f ? 1f / Math.Min(rate, 240f) : float.PositiveInfinity;
        _limit = Math.Clamp(source.MaxParticles, 1, 64);
        AddChild(new MeshInstance3D
        {
            Name = "EmitterMesh",
            Mesh = _geometry,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 2f
        });
    }

    public static bool CanPlay(FirstPersonEmitter source) =>
        source.CoordinateSystem == 1 && (source.Kind == FirstPersonEmitterKind.Sprite ||
            (source.EndPointMode == 2 && source.BeamEndPoints.Count == 1 && source.BeamEndPoints[0].ActorTag is null));

    public static bool CanPlayBurst(FirstPersonEmitter source) =>
        CanPlay(source) && HasFiniteInitialBurst(source);

    public static bool CanPlayImpactSprite(FirstPersonEmitter source) =>
        source.Kind == FirstPersonEmitterKind.Sprite && source.CoordinateSystem is 0 or 1 && HasFiniteInitialBurst(source);

    private static bool HasFiniteInitialBurst(FirstPersonEmitter source) =>
        !source.AutomaticInitialSpawning && !source.RespawnDeadParticles &&
        source.MaxParticles > 0 && float.IsFinite(source.InitialParticlesPerSecond) && source.InitialParticlesPerSecond > 0f;

    public bool IsBurstComplete => _burst && _emitted == _limit && _particles.Count == 0;

    public void Advance(float dt, Vector3 eye)
    {
        _age += dt;
        if (_age < _delay) return;
        _particles.RemoveAll(p => _age - p.Birth >= p.Life);
        if (_resetDelay is { } reset && IsBurstComplete)
        {
            _resetAt ??= _age + Choose(reset);
            if (_age >= _resetAt.Value)
            {
                _emitted = 0;
                _nextEmission = _resetAt.Value + _delay;
                _resetAt = null;
            }
        }
        int batch = 0;
        while (_nextEmission <= _age && batch++ < 64 && (!_burst || _emitted < _limit))
        {
            if (_particles.Count < _limit)
            {
                var start = Choose(_source.StartLocationMeters);
                if (_burst) start += Vector(_source.StartLocationOffsetMeters);
                var end = _source.Kind == FirstPersonEmitterKind.Beam
                    ? start + Choose(_source.BeamEndPoints[0].OffsetMeters) : start;
                var life = Math.Max(1f / 60f, Choose(_source.LifetimeSeconds));
                var size = Choose(_source.StartSizeMeters).Abs();
                var velocity = Choose(_source.StartVelocityMetersPerSecond);
                int seed = _random.Next();
                if (!_burst || _age - _nextEmission < life)
                    _particles.Add(new(_nextEmission, life, start, end, size, velocity, seed));
                if (_burst) _emitted++;
            }
            _nextEmission += _interval;
        }

        _geometry.ClearSurfaces();
        if (_particles.Count == 0) return;
        var localEye = ToLocal(eye);
        var eyeBasis = GetViewport().GetCamera3D()?.GlobalBasis ?? Basis.Identity;
        var localBasis = GlobalBasis.Inverse() * eyeBasis;
        _geometry.SurfaceBegin(Godot.Mesh.PrimitiveType.Triangles, _material);
        foreach (var particle in _particles)
        {
            if (_source.Kind == FirstPersonEmitterKind.Beam)
                AddBeam(particle, localEye);
            else
                AddSprite(particle, localBasis);
        }
        _geometry.SurfaceEnd();
    }

    private void AddBeam(Particle particle, Vector3 eye)
    {
        int segments = Math.Clamp(_source.LowFrequencyPoints + _source.HighFrequencyPoints - 1, 1, 31);
        float width = Math.Max(0.001f, particle.Size.X);
        if (_resetDelay is not null)
        {
            float phase = (_age - particle.Birth) / particle.Life;
            width *= ApplyParticleCurves(phase);
        }
        var shift = _burst ? (_age - particle.Birth) * particle.Velocity : Vector3.Zero;
        var start = particle.Start + shift;
        var end = particle.End + shift;
        var axis = (end - start).Normalized();
        var side = axis.Cross(eye - start).Normalized() * width * 0.5f;
        if (side.LengthSquared() < 1e-8f) side = Vector3.Right * width * 0.5f;
        var noise = new Random(particle.Seed);
        var previous = start;
        for (int i = 1; i <= segments; i++)
        {
            float t = (float)i / segments;
            var next = start.Lerp(end, t);
            if (i < segments)
                next += (Choose(_source.LowFrequencyNoiseMeters, noise) +
                         Choose(_source.HighFrequencyNoiseMeters, noise)) * Mathf.Sin(Mathf.Pi * t);
            AddQuad(previous - side, previous + side, next - side, next + side,
                (float)(i - 1) / segments, t, 0f, 1f);
            previous = next;
        }
    }

    private void AddSprite(Particle particle, Basis view)
    {
        int columns = Math.Clamp(_source.FramesAcross, 1, 64);
        int rows = Math.Clamp(_source.FramesDown, 1, 64);
        float elapsed = _age - particle.Birth;
        float phase = elapsed / particle.Life;
        int frame = Math.Min((int)(phase * columns * rows), columns * rows - 1);
        float scale = _impactSprite ? ApplyParticleCurves(phase) : 1f;
        var center = particle.Start + elapsed * particle.Velocity;
        var right = view.X.Normalized() * Math.Max(0.001f, particle.Size.X) * (0.5f * scale);
        var up = view.Y.Normalized() * Math.Max(0.001f, _source.UniformSize ? particle.Size.X : particle.Size.Y) * (0.5f * scale);
        AddQuad(center - right + up, center - right - up, center + right + up, center + right - up,
            (float)(frame % columns) / columns, (float)(frame % columns + 1) / columns,
            (float)(frame / columns) / rows, (float)(frame / columns + 1) / rows);
    }

    private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u, float nextU, float v, float nextV)
    {
        var normal = (c - a).Cross(b - a).Normalized();
        Vertex(a, u, v, normal);
        Vertex(b, u, nextV, normal);
        Vertex(c, nextU, v, normal);
        Vertex(c, nextU, v, normal);
        Vertex(b, u, nextV, normal);
        Vertex(d, nextU, nextV, normal);
    }

    private void Vertex(Vector3 position, float u, float v, Vector3 normal)
    {
        _geometry.SurfaceSetUV(new Vector2(u, v));
        _geometry.SurfaceSetNormal(normal);
        _geometry.SurfaceAddVertex(position);
    }

    private float ApplyParticleCurves(float phase)
    {
        _geometry.SurfaceSetColor(SampleScale(_source.ColorScale, phase, Colors.White, key => key.Time,
            key => new Color(key.Color.Rf, key.Color.Gf, key.Color.Bf), (from, to, weight) => from.Lerp(to, weight)));
        return Math.Max(0f, SampleScale(_source.SizeScale, phase, 1f, key => key.Time, key => key.Scale, Mathf.Lerp));
    }

    private static TValue SampleScale<TKey, TValue>(IReadOnlyList<TKey> keys, float phase, TValue fallback,
        Func<TKey, float> time, Func<TKey, TValue> value, Func<TValue, TValue, float, TValue> interpolate)
    {
        if (keys.Count == 0) return fallback;
        if (phase <= time(keys[0])) return value(keys[0]);
        for (int i = 1; i < keys.Count; i++)
        {
            float end = time(keys[i]);
            if (phase > end) continue;
            float start = time(keys[i - 1]);
            return interpolate(value(keys[i - 1]), value(keys[i]), (phase - start) / (end - start));
        }
        return value(keys[^1]);
    }

    private float Choose(EffectScalarRange range) => range.Min + (range.Max - range.Min) * _random.NextSingle();

    private static Vector3 Vector(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private Vector3 Choose(EffectVectorRange range, Random? random = null)
    {
        random ??= _random;
        return new(
            Mathf.Lerp(range.Min.X, range.Max.X, random.NextSingle()),
            Mathf.Lerp(range.Min.Y, range.Max.Y, random.NextSingle()),
            Mathf.Lerp(range.Min.Z, range.Max.Z, random.NextSingle()));
    }
}
