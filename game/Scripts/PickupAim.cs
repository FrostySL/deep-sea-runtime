using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class PickupAim
{
    private const float ReachMeters = 3.5f;
    private readonly MeshInstance3D _instance;
    private readonly Mesh _mesh;
    private TriangleMesh? _triangles;

    private PickupAim(MeshInstance3D instance, Mesh mesh) => (_instance, _mesh) = (instance, mesh);

    public static bool IsCollectible(InteractableKind kind) =>
        kind is not (InteractableKind.Switch or InteractableKind.VendingOrStation);

    public static PickupAim? ForStaticMesh(InteractableKind kind, MeshInstance3D? instance)
    {
        if (!IsCollectible(kind) || instance?.Mesh is not { } mesh) return null;
        // An offset prop can leave empty space around its actor pivot. Aim at its drawn faces.
        return mesh.GetAabb().HasPoint(Vector3.Zero) ? null : new PickupAim(instance, mesh);
    }

    public static bool TryGetScore(PickupAim? shape, Vector3 anchor, Vector3 eye, Vector3 forward, out float score)
    {
        score = float.PositiveInfinity;
        if (shape is null)
        {
            var offset = anchor - eye;
            float distance = offset.Length();
            if (distance > ReachMeters) return false;
            float dot = forward.Dot(offset.Normalized());
            if (dot < 0.76f) return false;
            score = Score(distance, dot);
            return true;
        }

        if (!GodotObject.IsInstanceValid(shape._instance) || !shape._instance.IsVisibleInTree()) return false;
        var transform = shape._instance.GlobalTransform;
        var inverse = transform.AffineInverse();
        var localEye = inverse * eye;
        var localEnd = inverse * (eye + forward * ReachMeters);
        if (!shape._mesh.GetAabb().IntersectsSegment(localEye, localEnd)) return false;

        shape._triangles ??= shape._mesh.GenerateTriangleMesh();
        if (shape._triangles is null) return false;
        using var hit = shape._triangles.IntersectSegment(localEye, localEnd);
        if (!hit.TryGetValue("position", out var localHit)) return false;
        score = Score(eye.DistanceTo(transform * localHit.AsVector3()), 1f);
        return true;
    }

    private static float Score(float distance, float alignment) => distance * (1.25f - alignment) * 0.85f;
}
