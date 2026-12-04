using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Renders the original dry-surface light and flash at the collision point.</summary>
internal sealed partial class EquippedElectroBoltImpact : Node3D
{
    private readonly List<FirstPersonEmitterPlayback> _emitters = [];
    private OmniLight3D? _light;
    private float _lightRemaining;

    public static bool TryPlay(Node3D world, BsmLevelData level, GodotMaterialFactory materials, Vector3 hit, Vector3 normal)
    {
        if (level.ElectroBoltSurfaceImpact is not { } binding || normal.LengthSquared() < 0.5f) return false;
        var impact = new EquippedElectroBoltImpact { Name = "ElectroBoltSurfaceImpact" };
        foreach (var emitter in binding.FlashEmitters)
        {
            if (!FirstPersonEmitterPlayback.CanPlayImpactSprite(emitter) ||
                !level.PlayerHandEffectMaterials.TryGetValue(emitter.Material, out int id) ||
                materials.GetFirstPersonEffect(id, level, emitter.Blend) is not ShaderMaterial source) continue;
            var material = (ShaderMaterial)source.Duplicate();
            material.SetShaderParameter("particle_translucent_rgb", true);
            var node = new FirstPersonEmitterPlayback(emitter, material, Random.Shared.Next(), burst: true, impactSprite: true);
            impact._emitters.Add(node);
            impact.AddChild(node);
        }
        if (binding.Light is { } light)
        {
            impact._light = new OmniLight3D
            {
                LightColor = new Color(light.Color.Rf, light.Color.Gf, light.Color.Bf),
                LightEnergy = light.Brightness,
                OmniRange = light.RadiusMeters
            };
            impact._lightRemaining = light.LifetimeSeconds;
            impact.AddChild(impact._light);
        }
        if (impact._emitters.Count == 0 && impact._light is null)
        {
            impact.Free();
            return false;
        }
        var forward = normal.Normalized();
        var referenceUp = MathF.Abs(forward.Dot(Vector3.Up)) > 0.95f ? Vector3.Right : Vector3.Up;
        var right = forward.Cross(referenceUp).Normalized();
        var up = right.Cross(forward);
        impact.Transform = world.GlobalTransform.AffineInverse() * new Transform3D(new Basis(forward, up, right), hit);
        world.AddChild(impact);
        return true;
    }

    public override void _Ready() => Advance(0f);

    internal static void Clear(Node3D world)
    {
        foreach (var impact in world.GetChildren().OfType<EquippedElectroBoltImpact>())
        {
            impact.Hide();
            impact.QueueFree();
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _lightRemaining -= dt;
        if (_light is not null && _lightRemaining <= 0f)
        {
            _light.QueueFree();
            _light = null;
        }
        Advance(dt);
        if (_light is null && _emitters.All(emitter => emitter.IsBurstComplete)) QueueFree();
    }

    private void Advance(float dt)
    {
        if (GetViewport().GetCamera3D() is not { } camera) return;
        foreach (var emitter in _emitters) emitter.Advance(dt, camera.GlobalPosition);
    }
}
