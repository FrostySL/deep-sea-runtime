using System.Numerics;
using System.Text;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave9PropImpulseTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var center = new Vector3(3, 5, 7);
        var actor = new ActorPlacementMetadata(new(1, -1, 0, 0, "TestForce", 0, 0, 0, 0),
            "HavokForceActor", null, new(new(), default, default, []), null, null, center,
            Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, null, false, false, false, false);
        var type = new PropertyBag();
        type.Add(new("Impulse", 0, PropertyKind.Float, null, 1200f, []));
        var shape = new PropertyBag();
        shape.Add(new("Breadth", 0, PropertyKind.Float, null, 400f, []));
        shape.Add(new("Width", 0, PropertyKind.Float, null, 600f, []));
        shape.Add(new("Height", 0, PropertyKind.Float, null, 100f, []));
        shape.Add(new("ForceDirection", 0, PropertyKind.Rotator, null, new UnrealRotator(-8192, 16384, 0), []));

        var decoded = PropImpulseBox.FromNative(actor, type, shape);
        var expectedImpulse = Vector3.Normalize(new Vector3(0, -1, 1)) * 12f;
        check("wave9_prop_impulse_converts_pitch_yaw_and_units",
            decoded is { } force && Vector3.Distance(force.Impulse, expectedImpulse) < 0.0001f,
            $"impulse = {decoded?.Impulse}, expected {expectedImpulse}");
        check("wave9_prop_impulse_converts_full_dimensions_to_half_extents",
            decoded is { } box && box.Center == center && box.HalfExtents == new Vector3(2f, 0.5f, 3f),
            $"center = {decoded?.Center}, half extents = {decoded?.HalfExtents}");

        var oriented = new PropImpulseBox(center, new(1, 2, 3),
            Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ * 4f);
        var pivot = center + Vector3.UnitZ * 1.5f;
        var bodyCenter = pivot - Vector3.UnitZ;
        check("wave9_prop_impulse_tests_current_center_in_rotated_box",
            !oriented.Contains(pivot) && oriented.Contains(bodyCenter) &&
            oriented.Contains(center + Vector3.UnitX * 2.5f) &&
            !oriented.Contains(bodyCenter + Vector3.UnitZ * 2f), null);

        shape.Add(new("Height", 0, PropertyKind.Float, null, float.NaN, []));
        check("wave9_prop_impulse_rejects_nonfinite_box", PropImpulseBox.FromNative(actor, type, shape) is null, null);

        var material = new PropBodyMaterial(400, 0.25f, 0.4f, 0.2f, 0.1f, 0.1f, 12);
        check("wave9_prop_body_mass_uses_solid_volume", material.MassKg(0.5f) == 50f, null);
        check("wave9_prop_body_mass_falls_back_for_empty_geometry", material.MassKg(0f) == 12f, null);
        CheckPlacements(actor, check);
        CheckSave(check);
    }

    private static void CheckPlacements(ActorPlacementMetadata template, Action<string, bool, string?> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            WritePackage(path);
            var package = new UnrealPackage(path);
            var defaults = new ClassDefaultsReader();
            var force = new PropertyBag();
            force.Add(new("ForceType", 0, PropertyKind.Object, null, 7, []));
            force.Add(new("ForceShape", 0, PropertyKind.Object, null, 8, []));
            var body = new PropertyBag();
            body.Add(new("bBlockHavok", 0, PropertyKind.Bool, null, true, []));
            body.Add(new("HavokDataClass", 0, PropertyKind.Object, null, 6, []));
            var active = Place(11, 1, force);
            force.Add(new("ForceFilter", 0, PropertyKind.Object, null, 6, []));
            var filtered = Place(12, 1, force);
            force.Add(new("ForceFilter", 0, PropertyKind.Object, null, 0, []));
            force.Add(new("IsEnabled", 0, PropertyKind.Bool, null, false, []));
            var disabled = Place(13, 1, force);
            force.Add(new("IsEnabled", 0, PropertyKind.Bool, null, true, []));
            force.Add(new("ForceType", 0, PropertyKind.Object, null, 8, []));
            var wrongType = Place(17, 1, force);
            var movable = Place(14, 5, body);
            var stationary = Place(15, 6, body);
            body.Add(new("Physics", 0, PropertyKind.Byte, null, (byte)1, []));
            var physicalContainer = Place(18, 11, body);
            body.Add(new("Physics", 0, PropertyKind.Byte, null, (byte)0, []));
            var staticContainer = Place(19, 11, body);
            body.Add(new("bBlockHavok", 0, PropertyKind.Bool, null, false, []));
            var unblocked = Place(16, 5, body);

            var (forces, bodies) = PropDynamicsReader.Read(package, defaults,
                [active, filtered, disabled, wrongType, movable, stationary, unblocked]);
            check("wave9_prop_reader_accepts_unfiltered_enabled_box_only",
                forces.Count == 1 && forces.TryGetValue(11, out var box) &&
                box.Impulse == Vector3.UnitX * 5 && box.HalfExtents == Vector3.One, $"boxes = {forces.Count}");
            check("wave9_prop_reader_requires_physical_ancestry_and_havok_blocking",
                bodies.Count == 1 && bodies.ContainsKey(14), $"bodies = {bodies.Count}");
            var (_, containers) = PropDynamicsReader.Read(package, defaults, [physicalContainer, staticContainer]);
            check("wave9_prop_reader_requires_havok_physics_for_physical_static_mesh_containers",
                containers.Count == 1 && containers.ContainsKey(18), $"container bodies = {containers.Count}");

            ActorPlacementMetadata Place(int id, int classRef, PropertyBag values)
            {
                var export = template.Actor with { Index = id, ClassIndex = classRef };
                return template with { Actor = export, StaticMesh = new(package, 9),
                    EffectiveProperties = defaults.ResolveActor(package, export, values) };
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Tiny uncompressed package. Two instance payloads contain the force's type and box dimensions.
    private static void WritePackage(string path)
    {
        string[] names = ["None", "HavokForceActor", "HavokForceTypeTriggeredImpulse", "HavokForceBox",
            "PhysicalReactiveActor", "FixtureDebris", "FixtureProps", "Type", "Box", "Mesh",
            "PhysicalStaticMeshContainer", "FixtureContainer", "Impulse", "Height", "Width", "Breadth"];
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        stream.Position = 64;
        var type = Payload(("Impulse", 500f));
        var box = Payload(("Height", 200f), ("Width", 200f), ("Breadth", 200f));
        int namesStart = (int)stream.Position;
        foreach (string name in names)
        {
            writer.Write((byte)(name.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(name + '\0'));
            writer.Write(0L);
        }
        int exportsStart = (int)stream.Position;
        for (byte id = 1; id <= 11; id++)
        {
            writer.Write((byte)(id == 7 ? 2 : id == 8 ? 3 : 0));
            writer.Write((byte)(id == 5 ? 4 : id == 11 ? 10 : 0));
            writer.Write(0L);
            WriteName(id);
            writer.Write(0L);
            var (offset, length) = id == 7 ? type : id == 8 ? box : default;
            writer.Write((byte)length);
            if (length > 0)
            {
                writer.Write((byte)(0x40 | (offset & 0x3f)));
                writer.Write((byte)(offset >> 6));
            }
            writer.Write(0);
        }
        stream.Position = 0;
        writer.Write(UnrealPackage.Magic);
        writer.Write((ushort)141);
        writer.Write((ushort)56);
        writer.Write(0);
        writer.Write(names.Length);
        writer.Write(namesStart);
        writer.Write(11);
        writer.Write(exportsStart);
        writer.Write(0);
        writer.Write(exportsStart);

        (int Offset, int Size) Payload(params (string Name, float Value)[] fields)
        {
            int offset = (int)stream.Position;
            writer.Write(4);
            writer.Write(3);
            foreach (var (name, value) in fields)
            {
                WriteName((byte)Array.IndexOf(names, name));
                writer.Write((byte)0x24); // Four-byte float.
                writer.Write(value);
            }
            WriteName(0);
            return (offset, (int)stream.Position - offset);
        }

        void WriteName(byte index)
        {
            writer.Write(index);
            writer.Write(0);
        }
    }

    private static void CheckSave(Action<string, bool, string?> check)
    {
        var legacy = JsonSerializer.Deserialize<PlayerSaveState>("""{"MapName":"Synthetic"}""")!;
        var moving = new ScriptedPropSnapshot(2, new(1, 0, 3), new(0, 0.3f, 0), new(-4, 5, 6), new(3, 0, 1), false);
        var resting = moving with { ActorRef = 7, Sleeping = true, LinearVelocity = default, AngularVelocity = default };
        var restored = JsonSerializer.Deserialize<PlayerSaveState>(JsonSerializer.Serialize(legacy with
        {
            ScriptedProps = [moving, resting]
        }));
        check("wave9_prop_save_preserves_motion_and_sleep_state",
            restored?.ScriptedProps?.SequenceEqual([moving, resting]) == true && legacy.ScriptedProps is null, null);
    }
}
