using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays the installed Electro Bolt discharge on the equipped hand rig.</summary>
internal sealed partial class EquippedElectroBoltEffect : Node3D
{
    private Node3D? _mount;
    private readonly List<FirstPersonEmitterPlayback> _emitters = [];

    public static bool TryPlay(FirstPersonVisualEffectBinding binding, BsmLevelData level,
        GodotMaterialFactory materials, GltfRigLoader.RigInstance rig)
    {
        if (binding.AttachmentBone is not { } socket || Create(binding, level, materials) is not { } effect)
            return false;
        if (GltfRigLoader.AttachNodeToSocket(rig, socket, effect, binding.LocationOffsetMeters,
                binding.RotationOffset, out var attachmentRoot, "EquippedElectroBoltMount") is null)
        {
            effect.Free();
            return false;
        }
        effect._mount = attachmentRoot;
        return true;
    }

    public static bool TryPlay(FirstPersonVisualEffectBinding binding, BsmLevelData level,
        GodotMaterialFactory materials, Node3D socket)
    {
        if (Create(binding, level, materials) is not { } effect) return false;
        var (offset, x, y, z) = UnrealCoords.ComputeActorTransform(System.Numerics.Vector3.Zero,
            binding.RotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
        var mount = new Node3D
        {
            Name = "EquippedElectroBoltMount",
            Transform = new Transform3D(new Basis(Vector(x), Vector(y), Vector(z)), Vector(binding.LocationOffsetMeters + offset))
        };
        effect._mount = mount;
        mount.AddChild(effect);
        socket.AddChild(mount);
        return true;
    }

    private static EquippedElectroBoltEffect? Create(FirstPersonVisualEffectBinding binding, BsmLevelData level,
        GodotMaterialFactory materials)
    {
        if (!binding.AttachToSource || binding.Emitters.Count == 0 ||
            binding.Emitters.Any(source => !FirstPersonEmitterPlayback.CanPlayBurst(source) ||
                                           !level.PlayerHandEffectMaterials.ContainsKey(source.Material)))
            return null;

        var effect = new EquippedElectroBoltEffect { Name = "EquippedElectroBoltEffect" };
        foreach (var source in binding.Emitters)
        {
            int materialId = level.PlayerHandEffectMaterials[source.Material];
            var material = materials.GetFirstPersonEffect(materialId, level, source.Blend);
            var emitter = new FirstPersonEmitterPlayback(source, material, Random.Shared.Next(), burst: true);
            effect.AddChild(emitter);
            effect._emitters.Add(emitter);
        }

        return effect;
    }

    private static Vector3 Vector(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    internal static void ClearBelow(Node parent)
    {
        foreach (var effect in parent.FindChildren("EquippedElectroBoltEffect", recursive: true, owned: false)
                     .OfType<EquippedElectroBoltEffect>())
        {
            var root = effect._mount ?? effect;
            root.Hide();
            root.QueueFree();
        }
    }

    public override void _Ready() => Advance(0f);

    public override void _Process(double delta)
    {
        Advance((float)delta);
        if (_emitters.All(emitter => emitter.IsBurstComplete))
            _mount?.QueueFree();
    }

    private void Advance(float dt)
    {
        if (GetViewport().GetCamera3D() is not { } camera) return;
        foreach (var emitter in _emitters)
            emitter.Advance(dt, camera.GlobalPosition);
    }
}
