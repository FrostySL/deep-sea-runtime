using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class SecurityBotMuzzlePlayback
{
    private const int DirectionUp = 1;
    private const int DirectionNormal = 4;
    private readonly Node3D _mount;
    private readonly Basis _rest;
    private readonly List<Flash> _flashes = [];
    private readonly List<(OmniLight3D Node, SecurityBotMuzzleLight Data)> _lights = [];
    private readonly Random _random;
    private readonly SecurityBotTracer? _tracer;
    private readonly SecurityBotTracerPlayback _streaks;
    private Node3D? _muzzle;
    private float _age = float.PositiveInfinity;

    private sealed class Flash(Sprite3D node, SecurityBotMuzzleSprite source)
    {
        public Sprite3D Node { get; } = node;
        public SecurityBotMuzzleSprite Source { get; } = source;
        public Vector3 Start { get; set; }
        public Vector3 Velocity { get; set; }
        public float Delay { get; set; }
        public float Lifetime { get; set; }
    }

    public Node3D Source => _mount;
    public Vector3 MuzzlePosition => (_muzzle ?? _mount).GlobalPosition;

    public SecurityBotMuzzlePlayback(Node3D body, SkeletonBonePose attachment, SecurityBotMuzzle muzzle,
        ArrayMesh weapon, GodotMaterialFactory materials, BsmLevelData level, int seed)
    {
        _random = new(seed);
        _tracer = muzzle.Tracer;
        _streaks = new(body, level, materials);
        var socket = muzzle.WeaponMount;
        var basis = new Basis(Rotation(attachment.ModelRotation));
        _rest = basis * new Basis(Vector(socket.AxisX), Vector(socket.AxisY), Vector(socket.AxisZ));
        _mount = new Node3D
        {
            Name = "SecurityBotWeapon",
            Transform = new(_rest, Vector(attachment.ModelPositionMeters) + basis * Vector(socket.Origin))
        };
        body.AddChild(_mount);
        _mount.AddChild(new MeshInstance3D { Name = "WeaponModel", Mesh = weapon });
        foreach (var effect in muzzle.Effects)
        {
            // EmitterAction 0 is the weapon's normal on-fired attachment.
            if (effect.EmitterAction != 0) continue;
            int bone = muzzle.WeaponRig.FindBone(effect.AttachmentBone);
            if (bone < 0) continue;
            var (_, x, y, z) = UnrealCoords.ComputeActorTransform(System.Numerics.Vector3.Zero,
                effect.RotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
            var effectNode = new Node3D
            {
                Name = $"Muzzle_{effect.AttachmentBone}",
                Transform = RestPose(muzzle.WeaponRig, bone) *
                    new Transform3D(new Basis(Vector(x), Vector(y), Vector(z)), Vector(effect.LocationOffsetMeters))
            };
            _mount.AddChild(effectNode);
            _muzzle ??= effectNode;
            foreach (var layer in effect.Sprites)
            {
                if (layer.UseDirectionAs is not (DirectionUp or DirectionNormal) ||
                    !level.Materials.TryGetValue(layer.MaterialRef, out var source) ||
                    materials.GetTexture(source.AlbedoTextureRef, level) is not { } texture) continue;
                var sprite = new Sprite3D
                {
                    Name = $"MuzzleSprite{_flashes.Count}",
                    Texture = texture,
                    MaterialOverride = materials.GetFirstPersonEffect(layer.MaterialRef, level, layer.Emitter.Blend),
                    Hframes = Math.Max(1, layer.Emitter.FramesAcross),
                    Vframes = Math.Max(1, layer.Emitter.FramesDown),
                    Visible = false,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                };
                effectNode.AddChild(sprite);
                _flashes.Add(new(sprite, layer));
            }
            if (effect.Light is { LightType: 2 } light)
            {
                var node = new OmniLight3D
                {
                    Name = "MuzzlePulse",
                    LightColor = new(light.Color.Rf, light.Color.Gf, light.Color.Bf),
                    OmniRange = light.RadiusMeters,
                    LightEnergy = 0f
                };
                effectNode.AddChild(node);
                _lights.Add((node, light));
            }
        }
    }

    public void Aim(Vector3 target)
    {
        var parent = (Node3D)_mount.GetParent();
        var offset = parent.ToLocal(target) - _mount.Position;
        if (offset.LengthSquared() <= 1e-8f) return;
        var turn = new Quaternion(_rest.X.Normalized(), offset.Normalized());
        _mount.Basis = new Basis(turn) * _rest;
    }

    public void Fire(float traceDistance)
    {
        if (_tracer is { } tracer) _streaks.Fire(tracer, (_muzzle ?? _mount).GlobalTransform, traceDistance, _random);
        _age = 0f;
        foreach (var flash in _flashes)
        {
            var emitter = flash.Source.Emitter;
            flash.Delay = Choose(emitter.InitialDelaySeconds);
            flash.Lifetime = Choose(emitter.LifetimeSeconds);
            flash.Start = Choose(emitter.StartLocationMeters);
            flash.Velocity = Choose(emitter.StartVelocityMetersPerSecond);
            var size = Choose(emitter.StartSizeMeters).Abs();
            var texture = flash.Node.Texture;
            float width = size.X;
            float height = emitter.UniformSize ? width : size.Z;
            flash.Node.PixelSize = width * flash.Node.Hframes / texture.GetWidth();
            flash.Node.Scale = new(1f, height * flash.Node.Vframes / (texture.GetHeight() * flash.Node.PixelSize), 1f);
        }
    }

    public void Advance(float dt)
    {
        _streaks.Advance(dt);
        foreach (var flash in _flashes)
        {
            float time = _age - flash.Delay;
            var sprite = flash.Node;
            sprite.Visible = time >= 0f && time < flash.Lifetime;
            if (!sprite.Visible) continue;
            sprite.Position = flash.Start + flash.Velocity * time;
            int frames = sprite.Hframes * sprite.Vframes;
            sprite.Frame = Math.Min(frames - 1, (int)(frames * time / flash.Lifetime));
            Orient(flash);
        }
        foreach (var (node, light) in _lights)
            node.LightEnergy = _age < light.LifetimeSeconds ? Math.Clamp(light.Brightness * 1.35f, 0f, 4.8f) : 0f;
        _age += dt;
    }

    private static void Orient(Flash flash)
    {
        var sprite = flash.Node;
        var parent = (Node3D)sprite.GetParent();
        var towardEye = parent.GetViewport().GetCamera3D() is { } camera
            ? (parent.ToLocal(camera.GlobalPosition) - sprite.Position).Normalized() : Vector3.Up;
        if (flash.Source.UseDirectionAs == DirectionNormal)
        {
            sprite.Rotation = new(0f, MathF.PI * 0.5f, 0f);
            return;
        }
        var right = Vector3.Right.Cross(towardEye).Normalized();
        if (right.LengthSquared() < 1e-8f) right = Vector3.Up;
        var basis = new Basis(right, Vector3.Right, right.Cross(Vector3.Right));
        if (basis.Z.Dot(towardEye) < 0f) basis = new(-basis.X, basis.Y, -basis.Z);
        sprite.Quaternion = basis.GetRotationQuaternion();
    }

    private static Transform3D RestPose(HavokLocalRig rig, int bone)
    {
        var joint = rig.Bones[bone];
        var local = new Transform3D(new Basis(Rotation(joint.ReferencePose.Rotation)), Vector(joint.ReferencePose.PositionMeters));
        return joint.ParentIndex >= 0 ? RestPose(rig, joint.ParentIndex) * local : local;
    }

    private float Choose(EffectScalarRange range) => Mathf.Lerp(range.Min, range.Max, _random.NextSingle());
    private Vector3 Choose(EffectVectorRange range) => Vector(range.Min).Lerp(Vector(range.Max), _random.NextSingle());
    private static Vector3 Vector(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static Quaternion Rotation(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}
