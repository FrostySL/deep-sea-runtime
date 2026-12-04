using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class SecurityBotTracerPlayback(Node3D owner, BsmLevelData level, GodotMaterialFactory materials)
{
    private readonly List<Streak> _streaks = [];
    private readonly List<Ribbon> _ribbons = [];
    private readonly Dictionary<Texture2D, StandardMaterial3D> _materials = [];

    private sealed class Streak(Sprite3D sprite, SecurityBotTracerSprite emitter, Basis launch, Vector3 velocity, float lifetime, float distance)
    {
        public Sprite3D Sprite { get; } = sprite;
        public SecurityBotTracerSprite Emitter { get; } = emitter;
        public Basis Launch { get; } = launch;
        public Vector3 Velocity { get; } = velocity;
        public float Lifetime { get; } = lifetime;
        public float Distance { get; } = distance;
        public float Traveled { get; set; }
        public Vector3 Scale { get; } = sprite.Scale;
        public float Age { get; set; }
    }

    private sealed class Ribbon(MeshInstance3D node, ImmediateMesh mesh, Material material, SecurityBotTracerRibbon data,
        Vector3 origin, Vector3 velocity, float flight, float segmentLifetime)
    {
        public MeshInstance3D Node { get; } = node;
        public ImmediateMesh Mesh { get; } = mesh;
        public Material Material { get; } = material;
        public SecurityBotTracerRibbon Data { get; } = data;
        public Vector3 Origin { get; } = origin;
        public Vector3 Velocity { get; } = velocity;
        public float Flight { get; } = flight;
        public float SegmentLifetime { get; } = segmentLifetime;
        public float Age { get; set; }
    }

    public void Fire(SecurityBotTracer tracer, Transform3D launch, float distance, Random random)
    {
        foreach (var source in tracer.Sprites)
        {
            var emitter = source.Emitter;
            if (source.UseDirectionAs != 1 || emitter.CoordinateSystem != 0 ||
                !level.Materials.TryGetValue(source.MaterialRef, out var material) ||
                materials.GetTexture(material.AlbedoTextureRef, level) is not { } texture) continue;

            var velocity = Choose(emitter.StartVelocityMetersPerSecond, random);
            if (velocity.LengthSquared() <= 1e-8f || distance <= 0f) continue;
            float lifetime = Choose(emitter.LifetimeSeconds, random);
            var size = Choose(emitter.StartSizeMeters, random).Abs();
            if (lifetime <= 0f || size.X <= 0f || size.Z <= 0f) continue;
            var sprite = new Sprite3D
            {
                Name = "SecurityBotTracer",
                Texture = texture,
                Hframes = Math.Max(1, emitter.FramesAcross),
                Vframes = Math.Max(1, emitter.FramesDown),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = TracerMaterial(texture),

                TopLevel = true
            };
            sprite.PixelSize = size.X * sprite.Hframes / texture.GetWidth();
            sprite.Scale = new(1f, size.Z * sprite.Vframes / (texture.GetHeight() * sprite.PixelSize), 1f);
            owner.AddChild(sprite);
            sprite.GlobalPosition = launch * Choose(emitter.StartLocationMeters, random);
            _streaks.Add(new(sprite, source, launch.Basis.Orthonormalized(), velocity, lifetime, distance));
        }
        foreach (var source in tracer.Ribbons)
        {
            if (source.CoordinateSystem != 0 || !source.BillboardSheets || source.InitialSegmentsPerSecond <= 0f ||
                !level.Materials.TryGetValue(source.MaterialRef, out var authored) ||
                materials.GetTexture(authored.AlbedoTextureRef, level) is not { } texture) continue;
            var velocity = launch.Basis.Orthonormalized() * Choose(source.StartVelocityMetersPerSecond, random);
            if (velocity.LengthSquared() <= 1e-8f || distance <= 0f) continue;
            float flight = Math.Min(Choose(source.LifetimeSeconds, random), distance / velocity.Length());
            float life = Choose(source.SegmentLifetimeSeconds, random);
            if (flight <= 0f || life <= 0f) continue;
            var mesh = new ImmediateMesh();
            var node = new MeshInstance3D
            {
                Name = "SecurityBotTracerRibbon", Mesh = mesh, TopLevel = true,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            owner.AddChild(node);
            node.GlobalTransform = Transform3D.Identity;
            _ribbons.Add(new(node, mesh, TracerMaterial(texture), source, launch.Origin, velocity, flight, life));
        }
    }

    public void Advance(float dt)
    {
        for (int i = _streaks.Count - 1; i >= 0; i--)
        {
            var shot = _streaks[i];
            shot.Age += dt;
            if (shot.Age >= shot.Lifetime || shot.Traveled >= shot.Distance)
            {
                shot.Sprite.QueueFree();
                _streaks.RemoveAt(i);
                continue;
            }
            float phase = shot.Age / shot.Lifetime;
            var velocity = shot.Launch * (shot.Velocity * VelocityAt(shot.Emitter.VelocityScale, phase));
            var step = velocity * dt;
            shot.Sprite.GlobalPosition += step.LimitLength(Math.Max(0f, shot.Distance - shot.Traveled));
            shot.Traveled += step.Length();
            if (velocity.LengthSquared() > 1e-8f) AimSprite(shot.Sprite, velocity.Normalized());
            int frames = shot.Sprite.Hframes * shot.Sprite.Vframes;
            shot.Sprite.Frame = Math.Min(frames - 1, (int)(frames * phase));
            if (shot.Emitter.UseColorScale) shot.Sprite.Modulate = ColorAt(shot.Emitter.ColorScale, phase);
            if (shot.Emitter.UseRegularSizeScale) shot.Sprite.Scale = shot.Scale * SizeAt(shot.Emitter.SizeScale, phase);
        }
        for (int i = _ribbons.Count - 1; i >= 0; i--)
        {
            var ribbon = _ribbons[i];
            ribbon.Age += dt;
            if (ribbon.Age >= ribbon.Flight + ribbon.SegmentLifetime)
            {
                ribbon.Node.QueueFree();
                _ribbons.RemoveAt(i);
            }
            else DrawRibbon(ribbon);
        }
    }

    private static void DrawRibbon(Ribbon ribbon)
    {
        var mesh = ribbon.Mesh;
        mesh.ClearSurfaces();
        float first = Math.Max(0f, ribbon.Age - ribbon.SegmentLifetime);
        float last = Math.Min(ribbon.Age, ribbon.Flight);
        if (last <= first || ribbon.Node.GetViewport().GetCamera3D() is not { } eye) return;

        int segments = Math.Clamp((int)MathF.Ceiling((last - first) * ribbon.Data.InitialSegmentsPerSecond), 1, 64);
        mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, ribbon.Material);
        for (int i = 0; i < segments; i++)
        {
            float from = Mathf.Lerp(first, last, (float)i / segments);
            float to = Mathf.Lerp(first, last, (float)(i + 1) / segments);
            float u = (from - first) * ribbon.Velocity.Length() * ribbon.Data.TextureUScale;
            float endU = (to - first) * ribbon.Velocity.Length() * ribbon.Data.TextureUScale;
            if (ribbon.Data.ClampUCoordToRibbonSegment) (u, endU) = (0f, Math.Min(1f, endU - u));
            Vertex(from, u, -1f);
            Vertex(from, u, 1f);
            Vertex(to, endU, -1f);
            Vertex(to, endU, -1f);
            Vertex(from, u, 1f);
            Vertex(to, endU, 1f);
        }
        mesh.SurfaceEnd();

        void Vertex(float born, float u, float sign)
        {
            var center = ribbon.Origin + ribbon.Velocity * born;
            var side = ribbon.Velocity.Cross(eye.GlobalPosition - center).Normalized() * ribbon.Data.WidthMeters * 0.5f;
            float phase = (ribbon.Age - born) / ribbon.SegmentLifetime;
            var color = ribbon.Data.UseSegmentColorScale ? ColorAt(ribbon.Data.SegmentColorScale, phase) : Colors.White;
            mesh.SurfaceSetColor(color);
            mesh.SurfaceSetUV(new(u, sign < 0f ? 0f : ribbon.Data.TextureVScale));
            mesh.SurfaceAddVertex(center + side * sign);
        }
    }

    private StandardMaterial3D TracerMaterial(Texture2D texture)
    {
        if (_materials.TryGetValue(texture, out var cached)) return cached;
        var material = new StandardMaterial3D
        {
            AlbedoTexture = texture,
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
        _materials.Add(texture, material);
        return material;
    }

    private static float SizeAt(IReadOnlyList<SecurityBotTracerSizeKey> keys, float phase)
    {
        float time = 0f, value = 1f;
        foreach (var key in keys)
        {
            if (phase <= key.RelativeTime && key.RelativeTime > time)
                return Mathf.Lerp(value, key.RelativeSize, (phase - time) / (key.RelativeTime - time));
            (time, value) = (key.RelativeTime, key.RelativeSize);
        }
        return value;
    }

    private static Vector3 VelocityAt(IReadOnlyList<SecurityBotTracerVelocityKey> keys, float phase)
    {
        float time = 0f;
        var value = Vector3.One;
        foreach (var key in keys)
        {
            var next = new Vector3(key.RelativeVelocity.X, key.RelativeVelocity.Y, key.RelativeVelocity.Z);
            if (phase <= key.RelativeTime && key.RelativeTime > time)
                return value.Lerp(next, (phase - time) / (key.RelativeTime - time));
            (time, value) = (key.RelativeTime, next);
        }
        return value;
    }

    private static void AimSprite(Sprite3D sprite, Vector3 direction)
    {
        var eye = sprite.GetViewport().GetCamera3D()?.GlobalPosition ?? sprite.GlobalPosition + Vector3.Up;
        var right = direction.Cross((eye - sprite.GlobalPosition).Normalized()).Normalized();
        if (right.LengthSquared() < 1e-8f) right = direction.Cross(Vector3.Up).Normalized();
        if (right.LengthSquared() < 1e-8f) right = Vector3.Right;
        var basis = new Basis(right, direction, right.Cross(direction));
        sprite.Quaternion = basis.GetRotationQuaternion();
    }

    private static Color ColorAt(IReadOnlyList<SecurityBotTracerColorKey> keys, float phase)
    {
        if (keys.Count == 0) return Colors.White;
        var before = keys[0];
        foreach (var after in keys)
        {
            if (phase <= after.RelativeTime)
            {
                float span = after.RelativeTime - before.RelativeTime;
                return span > 0f ? Color(before.Color).Lerp(Color(after.Color), (phase - before.RelativeTime) / span) : Color(after.Color);
            }
            before = after;
        }
        return Color(before.Color);
    }

    private static Color Color(UnrealColor color) => new(color.Rf, color.Gf, color.Bf, color.Af);
    private static float Choose(EffectScalarRange range, Random random) => Mathf.Lerp(range.Min, range.Max, random.NextSingle());
    private static Vector3 Choose(EffectVectorRange range, Random random) =>
        new Vector3(range.Min.X, range.Min.Y, range.Min.Z).Lerp(new(range.Max.X, range.Max.Y, range.Max.Z), random.NextSingle());
}
