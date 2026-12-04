using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class NativeHandEffects(
    BsmLevelData level, GodotMaterialFactory materials, NativeScriptedHands hands,
    Action<AnimationEffectNotify>? notifySound)
{
    private sealed record ActiveEffect(List<FirstPersonEmitterPlayback> Emitters, Material? Overlay);
    private readonly Dictionary<string, ActiveEffect> _active = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AnimationEffectNotify> _notifies = [];
    private int _nextNotify;

    public void StartClip(string clipName)
    {
        _notifies = level.PlayerHandEffectNotifies.GetValueOrDefault(clipName) ?? [];
        _nextNotify = 0;
    }

    public void Advance(float time, bool wrapped, float dt)
    {
        if (wrapped)
        {
            DispatchThrough(float.PositiveInfinity);
            _nextNotify = 0;
        }
        DispatchThrough(time);
        var camera = hands.Root.GetViewport()?.GetCamera3D();
        if (camera is null) return;
        foreach (var active in _active.Values)
        foreach (var emitter in active.Emitters)
            emitter.Advance(dt, camera.GlobalPosition);
    }

    public void Clear()
    {
        foreach (string effect in _active.Keys.ToArray()) Stop(effect);
        _notifies = [];
        _nextNotify = 0;
    }

    private void DispatchThrough(float time)
    {
        while (_nextNotify < _notifies.Count && _notifies[_nextNotify].TimeSeconds <= time)
        {
            var cue = _notifies[_nextNotify++];
            if (cue.Untrigger) Stop(cue.EventName);
            else Start(cue.EventName);
            notifySound?.Invoke(cue);
        }
    }

    private void Start(string tag)
    {
        if (_active.ContainsKey(tag) || level.PlayerHandEffectsCatalog?.TryGetFirstPersonVisuals(tag) is not { Count: > 0 } bindings)
            return;

        var emitters = new List<FirstPersonEmitterPlayback>();
        Material? overlay = null;
        foreach (var binding in bindings)
        {
            if (binding.OverlayMaterial is { } source) overlay = Resolve(source) ?? overlay;
            if (!binding.AttachToSource || binding.AttachmentBone is not { } bone ||
                hands.FindSocket(bone) is not { } mount) continue;

            var (offset, x, y, z) = UnrealCoords.ComputeActorTransform(
                System.Numerics.Vector3.Zero, binding.RotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
            var basis = new Basis(Vector(x), Vector(y), Vector(z));
            var origin = Vector(binding.LocationOffsetMeters + offset);
            foreach (var emitter in binding.Emitters)
            {
                if (!FirstPersonEmitterPlayback.CanPlay(emitter) || Resolve(emitter.Material, emitter.Blend) is not { } material) continue;
                var playback = new FirstPersonEmitterPlayback(emitter, material, emitters.Count + 37)
                {
                    Name = $"{tag}_{emitter.Kind}_{emitters.Count}",
                    Transform = new Transform3D(basis, origin)
                };
                playback.SetMeta("native_effect", tag);
                playback.SetMeta("native_material", emitter.Material.Package.GetFullName(emitter.Material.Index));
                mount.AddChild(playback);
                emitters.Add(playback);
            }
        }
        if (emitters.Count == 0 && overlay is null) return;
        _active.Add(tag, new(emitters, overlay));
        if (overlay is not null) hands.Mesh.MaterialOverlay = overlay;
    }

    private void Stop(string tag)
    {
        if (!_active.Remove(tag, out var previous)) return;
        foreach (var emitter in previous.Emitters)
        {
            emitter.GetParent().RemoveChild(emitter);
            emitter.QueueFree();
        }
        if (previous.Overlay is not null)
            hands.Mesh.MaterialOverlay = _active.Values.LastOrDefault(effect => effect.Overlay is not null)?.Overlay;
    }

    private Material? Resolve(PackageObjectReference material, MaterialBlendMode? emitterBlend = null) =>
        level.PlayerHandEffectMaterials.TryGetValue(material, out int id)
            ? materials.GetFirstPersonEffect(id, level, emitterBlend) : null;

    private static Vector3 Vector(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
