using System.Numerics;

namespace DeepSea.Packages;

/// <summary>A manually triggered impulse in kg·m/s, with its oriented selection box in meters.</summary>
public sealed record PropImpulseBox(Vector3 Center, Vector3 HalfExtents,
    Vector3 AxisX, Vector3 AxisY, Vector3 AxisZ, Vector3 Impulse)
{
    public bool Contains(Vector3 currentWorldCenter)
    {
        var delta = currentWorldCenter - Center;
        return Math.Abs(Vector3.Dot(delta, AxisX)) <= HalfExtents.X &&
            Math.Abs(Vector3.Dot(delta, AxisY)) <= HalfExtents.Y &&
            Math.Abs(Vector3.Dot(delta, AxisZ)) <= HalfExtents.Z;
    }

    public static PropImpulseBox? FromNative(ActorPlacementMetadata actor, PropertyBag type, PropertyBag shape)
    {
        var scale = new Vector3(actor.BasisX.Length(), actor.BasisY.Length(), actor.BasisZ.Length());
        var size = new Vector3(shape.GetFloat("Breadth"), shape.GetFloat("Height"), shape.GetFloat("Width"));
        var half = size * scale * (0.5f * UnrealCoords.UnitToMeters);
        float impulse = type.GetFloat("Impulse") * UnrealCoords.UnitToMeters;
        if (!(half.X > 0 && half.Y > 0 && half.Z > 0) || !float.IsFinite(half.LengthSquared()) ||
            !float.IsFinite(impulse) || impulse == 0) return null;

        var rotation = shape.GetRotator("ForceDirection") ?? default;
        var (_, direction, _, _) = UnrealCoords.ComputeActorTransform(Vector3.Zero, rotation, 1, Vector3.One, Vector3.Zero);
        var offset = UnrealCoords.ToGodotPoint(actor.EffectiveProperties.Properties.GetVector3("ShapeOffset") ?? Vector3.Zero);
        var center = actor.Position + offset.X * actor.BasisX + offset.Y * actor.BasisY + offset.Z * actor.BasisZ;
        if (!float.IsFinite(center.LengthSquared())) return null;
        return new(center, half, actor.BasisX / scale.X, actor.BasisY / scale.Y, actor.BasisZ / scale.Z, direction * impulse);
    }
}

public sealed record PropBodyMaterial(float Density, float SolidsFraction, float Friction,
    float Restitution, float LinearDamping, float AngularDamping, float FallbackMass)
{
    public float MassKg(float volumeM3)
    {
        float mass = volumeM3 * Density * SolidsFraction;
        return float.IsFinite(mass) && mass > 0 ? mass : FallbackMass;
    }
}

public static class PropDynamicsReader
{
    private const byte PhysicsHavok = 1; // Engine.Actor.EPhysics.PHYS_Havok.

    public static (Dictionary<int, PropImpulseBox> Forces, Dictionary<int, PropBodyMaterial> Bodies) Read(
        UnrealPackage package, ClassDefaultsReader defaults, IReadOnlyList<ActorPlacementMetadata> placements)
    {
        var forces = new Dictionary<int, PropImpulseBox>();
        var bodies = new Dictionary<int, PropBodyMaterial>();
        foreach (var actor in placements)
        {
            var effective = actor.EffectiveProperties;
            var properties = effective.Properties;
            if (properties.GetObjectRef("ForceShape") != 0 && properties.GetBool("IsEnabled", true) &&
                (!properties.TryGet("ForceFilter", out var filter) || filter is { Kind: PropertyKind.Object, Value: 0 }) &&
                defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "HavokForceActor") &&
                ReadObject(effective, "ForceType", "HavokForceTypeTriggeredImpulse") is { } type &&
                ReadObject(effective, "ForceShape", "HavokForceBox") is { } shape &&
                PropImpulseBox.FromNative(actor, type, shape) is { } force)
                forces.Add(actor.Actor.Index, force);

            if (actor.StaticMesh is null || !properties.GetBool("bBlockHavok") || !UsesPropPhysics(actor) ||
                ReadClass(effective, "HavokDataClass") is not { } data) continue;

            var material = ReadClass(data, "Material")?.Properties;
            float fallback = properties.GetFloat("Mass", 1);
            bodies.Add(actor.Actor.Index, new(material?.GetFloat("Density") ?? 0,
                data.Properties.GetFloat("SolidsFraction", 1), material?.GetFloat("Friction") ?? 0.5f,
                material?.GetFloat("Restitution") ?? 0, material?.GetFloat("LinearDamping") ?? 0,
                material?.GetFloat("AngularDamping") ?? 0, float.IsFinite(fallback) && fallback > 0 ? fallback : 1));
        }
        return (forces, bodies);

        bool UsesPropPhysics(ActorPlacementMetadata actor) =>
            defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "PhysicalReactiveActor") ||
            (actor.EffectiveProperties.Properties.TryGet("Physics", out var physics) &&
             physics is { Kind: PropertyKind.Byte, Value: PhysicsHavok } &&
             defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "PhysicalStaticMeshContainer"));

        PackageObjectReference? Resolve(ActorPropertyMetadata owner, string field) =>
            owner.Properties.TryGet(field, out var value) && value is { Kind: PropertyKind.Object, Value: int index } &&
            index != 0 && owner.GetPropertyOwner(field) is { } source
                ? defaults.ResolveExport(new(source, index), package) : null;

        ActorPropertyMetadata? ReadClass(ActorPropertyMetadata owner, string field) =>
            Resolve(owner, field) is { } reference && reference.Package.GetExport(reference.Index) is { ClassIndex: 0 }
                ? defaults.ResolveClass(reference.Package, reference.Index) : null;

        PropertyBag? ReadObject(ActorPropertyMetadata owner, string field, string ancestor)
        {
            if (Resolve(owner, field) is not { } refValue || refValue.Package.GetExport(refValue.Index) is not { } obj ||
                !defaults.IsDerivedFrom(refValue.Package, obj.ClassIndex, ancestor)) return null;
            try
            {
                var properties = PropertyReader.ReadObjectProperties(refValue.Package, obj, out _);
                return defaults.ResolveActor(refValue.Package, obj, properties).Properties;
            }
            catch (InvalidDataException) { return null; }
        }
    }
}
