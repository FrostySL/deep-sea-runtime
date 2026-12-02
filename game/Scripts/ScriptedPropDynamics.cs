using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Wakes placed physical props inside a scripted force and lets them collide with the level.</summary>
internal sealed class ScriptedPropDynamics(BsmLevelData level, Dictionary<int, List<Node3D>> actorNodes,
    CharacterBody3D? player, ScriptedPropSurfaces surfaces)
{
    private sealed record ActiveBody(RigidBody3D Body, MeshInstance3D Mesh, Node Parent, Transform3D InitialTransform,
        StaticBody3D? StaticBody, uint OriginalLayer, uint OriginalMask);

    private readonly Dictionary<int, ActiveBody> _active = [];
    private readonly Dictionary<int, ActorPlacementMetadata> _placements = level.PlacementMetadata
        .Where(instance => level.PhysicalProps.ContainsKey(instance.Actor.Index))
        .ToDictionary(instance => instance.Actor.Index);

    public void SetSurfaceDisabled(CollisionShape3D shape, bool disabled) => surfaces.SetDisabled(shape, disabled);

    public void HandleWorldAction(WorldActionRequest request)
    {
        if (request.ActionClass != "ActionTriggerHavokForceActor") return;
        foreach (int target in request.TargetActorRefs)
        {
            if (!level.PropForces.TryGetValue(target, out var force)) continue;
            foreach (var (actorRef, placement) in _placements)
            {
                var mesh = FindMesh(actorRef);
                if (mesh is null || !mesh.IsVisibleInTree()) continue;
                var center = mesh.ToGlobal(mesh.GetAabb().GetCenter());
                if (!force.Contains(new(center.X, center.Y, center.Z))) continue;
                var active = GetOrCreate(placement, mesh);
                if (active is not null)
                {
                    active.Body.Sleeping = false;
                    // The force can arrive in the same frame the hull enters the physics world.
                    // Set its central velocity change using the authored mass immediately.
                    var impulse = new Vector3(force.Impulse.X, force.Impulse.Y, force.Impulse.Z);
                    active.Body.LinearVelocity += impulse / active.Body.Mass;
                }
            }
        }
    }

    private MeshInstance3D? FindMesh(int actorRef) => actorNodes.GetValueOrDefault(actorRef)?
        .OfType<MeshInstance3D>().FirstOrDefault(mesh => GodotObject.IsInstanceValid(mesh) && mesh.Mesh is not null);

    private ActiveBody? GetOrCreate(ActorPlacementMetadata placement, MeshInstance3D mesh)
    {
        int actorRef = placement.Actor.Index;
        if (_active.TryGetValue(actorRef, out var existing)) return existing;
        var transform = mesh.GlobalTransform;
        var bounds = mesh.GetAabb();
        if (!bounds.HasVolume()) return null;
        var localCenter = bounds.GetCenter();
        // Bake rotation and non-uniform instance scale into the hull so the rigid body stays orthonormal.
        var points = mesh.Mesh.GetFaces().Distinct().Select(point => transform.Basis * (point - localCenter)).ToArray();
        if (points.Length < 4) return null;
        surfaces.Initialize();
        var flags = placement.EffectiveProperties.Properties;
        bool collidesWithActors = flags.GetBool("bCollideActors");
        var material = level.PhysicalProps[actorRef];
        var body = new RigidBody3D
        {
            Name = $"{placement.Actor.Name}_Physics",
            CollisionLayer = ScriptedPropSurfaces.PropLayer,
            CollisionMask = ScriptedPropSurfaces.PropLayer | ScriptedPropSurfaces.WorldLayer |
                (collidesWithActors && flags.GetBool("bBlockActors") ? ScriptedPropSurfaces.PawnLayer : 0u),
            Mass = material.MassKg(bounds.Volume * MathF.Abs(transform.Basis.Determinant())),
            ContinuousCd = true,
            LinearDampMode = RigidBody3D.DampMode.Replace, LinearDamp = material.LinearDamping,
            AngularDampMode = RigidBody3D.DampMode.Replace, AngularDamp = material.AngularDamping,
            PhysicsMaterialOverride = new PhysicsMaterial { Friction = material.Friction, Bounce = material.Restitution }
        };
        var nodes = actorNodes[actorRef];
        var originalBody = nodes.OfType<StaticBody3D>().FirstOrDefault();
        var parent = mesh.GetParent<Node3D>();
        var active = new ActiveBody(body, mesh, parent, mesh.Transform, originalBody,
            originalBody?.CollisionLayer ?? 0, originalBody?.CollisionMask ?? 0);
        if (originalBody is not null)
        {
            originalBody.CollisionLayer = 0;
            originalBody.CollisionMask = 0;
        }
        body.AddChild(new CollisionShape3D { Shape = new ConvexPolygonShape3D { Points = points } });
        body.Transform = parent.GlobalTransform.AffineInverse() * new Transform3D(Basis.Identity, transform * localCenter);
        parent.AddChild(body);
        if (player is not null)
        {
            player.CollisionMask |= ScriptedPropSurfaces.PropLayer;
            if (!collidesWithActors || !flags.GetBool("bBlockPlayers")) body.AddCollisionExceptionWith(player);
        }
        // Reparent the existing visual so instance materials, the actor pivot and attached effects follow the body.
        mesh.Reparent(body);
        nodes.Add(body);
        _active.Add(actorRef, active);
        return active;
    }

    public IReadOnlyList<ScriptedPropSnapshot> CaptureSnapshot() => _active.Select(entry =>
    {
        var body = entry.Value.Body;
        return new ScriptedPropSnapshot(entry.Key, Save(body.GlobalPosition), Save(body.GlobalRotation),
            Save(body.LinearVelocity), Save(body.AngularVelocity), body.Sleeping);
    }).ToArray();

    public void RestoreSnapshot(IReadOnlyList<ScriptedPropSnapshot>? snapshot)
    {
        foreach (var (actorRef, active) in _active)
        {
            active.Mesh.Reparent(active.Parent);
            active.Mesh.Transform = active.InitialTransform;
            actorNodes[actorRef].Remove(active.Body);
            active.Parent.RemoveChild(active.Body);
            active.Body.QueueFree();
            if (active.StaticBody is not null)
            {
                active.StaticBody.CollisionLayer = active.OriginalLayer;
                active.StaticBody.CollisionMask = active.OriginalMask;
            }
        }
        _active.Clear();
        foreach (var saved in snapshot ?? [])
        {
            if (!_placements.TryGetValue(saved.ActorRef, out var placement) || FindMesh(saved.ActorRef) is not { } mesh ||
                GetOrCreate(placement, mesh) is not { } active) continue;
            var body = active.Body;
            body.GlobalTransform = new Transform3D(Basis.FromEuler(Load(saved.Rotation)), Load(saved.Position));
            body.LinearVelocity = Load(saved.LinearVelocity);
            body.AngularVelocity = Load(saved.AngularVelocity);
            body.Sleeping = saved.Sleeping;
        }
    }

    private static SavedPropVector Save(Vector3 value) => new(value.X, value.Y, value.Z);
    private static Vector3 Load(SavedPropVector value) => new(value.X, value.Y, value.Z);
}
