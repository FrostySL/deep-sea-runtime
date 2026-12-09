using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Exposes the front faces of static geometry to moving props, preserving two-sided player collision.</summary>
internal sealed class ScriptedPropSurfaces(BsmLevelData level, Dictionary<int, List<Node3D>> actorNodes,
    IReadOnlyDictionary<int, ConcavePolygonShape3D> shapes, Node3D runtimeRoot, Func<int, bool> isMover)
{
    internal const uint PropLayer = 1u << 1;
    internal const uint PawnLayer = 1u << 2;
    internal const uint WorldLayer = 1u << 3;
    internal const uint BlockingVolumeLayer = 1u << 4;
    // Blocking volumes authored with bBlockZeroExtentTraces. Only GameTraceMask includes this layer.
    internal const uint BlockingVolumeTraceLayer = 1u << 5;
    internal const uint PlayerCollisionMask = 1u | BlockingVolumeLayer;
    internal const uint GameRayMask = ~(WorldLayer | BlockingVolumeLayer | BlockingVolumeTraceLayer);
    // Zero-extent line traces: weapon fire, use and sight checks.
    internal const uint GameTraceMask = GameRayMask | BlockingVolumeTraceLayer;
    private readonly Dictionary<CollisionShape3D, uint> _owners = [];
    private readonly List<StaticBody3D> _movingSurfaces = [];
    private StaticBody3D? _world;
    private bool _active;

    public void Prepare()
    {
        if (_world is not null) return;
        var blocking = level.PlacementMetadata.Where(a => a.EffectiveProperties.Properties.GetBool("bBlockHavok"))
            .Select(a => a.Actor.Index).ToHashSet();
        var frontFaces = new Dictionary<int, ConcavePolygonShape3D>();
        var world = new StaticBody3D { Name = "ScriptedPropWorld", CollisionLayer = WorldLayer, CollisionMask = PropLayer,
            InputRayPickable = false };
        var toLocal = runtimeRoot.GlobalTransform.AffineInverse();
        foreach (var instance in level.Instances)
        {
            int actorRef = instance.ActorExportRef;
            if (!blocking.Contains(actorRef) || !actorNodes.TryGetValue(actorRef, out var nodes) ||
                nodes.OfType<StaticBody3D>().FirstOrDefault() is not { } body) continue;
            if (isMover(actorRef) || !string.IsNullOrEmpty(instance.AttachTag) || level.PhysicalProps.ContainsKey(actorRef))
            {
                _movingSurfaces.Add(body);
                continue;
            }
            if (body.GetChildren().OfType<CollisionShape3D>().FirstOrDefault() is not { } source ||
                !shapes.TryGetValue(instance.StaticMeshRef, out var meshShape)) continue;
            if (!frontFaces.TryGetValue(instance.StaticMeshRef, out var shape))
                frontFaces.Add(instance.StaticMeshRef, shape = new ConcavePolygonShape3D { Data = meshShape.Data });
            uint owner = world.CreateShapeOwner(body);
            world.ShapeOwnerAddShape(owner, shape);
            world.ShapeOwnerSetTransform(owner, toLocal * source.GlobalTransform);
            _owners.Add(source, owner);
        }
        _world = world;
        runtimeRoot.TreeExiting += FreeDetachedWorld;
    }

    public void Initialize()
    {
        if (_active) return;
        Prepare();
        // Operated doors and attached setpieces retain their live moving or switchable shapes.
        foreach (var body in runtimeRoot.FindChildren("*", "StaticBody3D", owned: false).OfType<StaticBody3D>()
                     .Concat(_movingSurfaces))
        {
            body.CollisionLayer |= WorldLayer;
            body.CollisionMask |= PropLayer;
        }
        var world = _world!;
        foreach (var (source, owner) in _owners)
            if (source.Disabled) world.ShapeOwnerSetDisabled(owner, true);
        runtimeRoot.AddChild(world);
        _active = true;
        runtimeRoot.TreeExiting -= FreeDetachedWorld;
    }

    private void FreeDetachedWorld()
    {
        _world!.Free();
        _world = null;
    }

    public void SetDisabled(CollisionShape3D source, bool disabled)
    {
        if (_active && _owners.TryGetValue(source, out uint owner)) _world!.ShapeOwnerSetDisabled(owner, disabled);
    }
}
