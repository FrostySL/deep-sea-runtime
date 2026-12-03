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
    private float _age;
    private float _nextEmission;

    public FirstPersonEmitterPlayback(FirstPersonEmitter source, Material material, int seed)
    {
        _source = source;
        _material = material;
        _random = new Random(seed);
        _delay = Math.Max(0f, Choose(source.InitialDelaySeconds));
        _nextEmission = _delay;
        _interval = source.ParticlesPerSecond > 0f ? 1f / Math.Min(source.ParticlesPerSecond, 240f) : float.PositiveInfinity;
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

    public void Advance(float dt, Vector3 eye)
    {
        _age += dt;
        if (_age < _delay) return;
        _particles.RemoveAll(p => _age - p.Birth >= p.Life);
        int batch = 0;
        while (_nextEmission <= _age && batch++ < 64)
        {
            if (_particles.Count < _limit)
            {
                var start = Choose(_source.StartLocationMeters);
                var end = _source.Kind == FirstPersonEmitterKind.Beam
                    ? start + Choose(_source.BeamEndPoints[0].OffsetMeters) : start;
                _particles.Add(new(_nextEmission, Math.Max(1f / 60f, Choose(_source.LifetimeSeconds)), start, end,
                    Choose(_source.StartSizeMeters).Abs(), Choose(_source.StartVelocityMetersPerSecond), _random.Next()));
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
        var axis = (particle.End - particle.Start).Normalized();
        var side = axis.Cross(eye - particle.Start).Normalized() * width * 0.5f;
        if (side.LengthSquared() < 1e-8f) side = Vector3.Right * width * 0.5f;
        var noise = new Random(particle.Seed);
        var previous = particle.Start;
        for (int i = 1; i <= segments; i++)
        {
            float t = (float)i / segments;
            var next = particle.Start.Lerp(particle.End, t);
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
        int frame = Math.Min((int)(elapsed / particle.Life * columns * rows), columns * rows - 1);
        var center = particle.Start + elapsed * particle.Velocity;
        var right = view.X.Normalized() * Math.Max(0.001f, particle.Size.X) * 0.5f;
        var up = view.Y.Normalized() * Math.Max(0.001f, _source.UniformSize ? particle.Size.X : particle.Size.Y) * 0.5f;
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

    private float Choose(EffectScalarRange range) => range.Min + (range.Max - range.Min) * _random.NextSingle();

    private Vector3 Choose(EffectVectorRange range, Random? random = null)
    {
        random ??= _random;
        return new(
            Mathf.Lerp(range.Min.X, range.Max.X, random.NextSingle()),
            Mathf.Lerp(range.Min.Y, range.Max.Y, random.NextSingle()),
            Mathf.Lerp(range.Min.Z, range.Max.Z, random.NextSingle()));
    }
}
