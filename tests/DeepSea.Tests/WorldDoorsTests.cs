using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class WorldDoorsTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        TestBspWinding(check);
    }

    private static void TestBspWinding(Action<string, bool, string?> check)
    {
        Vector3[] points =
        [
            new(0, 0, 0), new(100, 0, 0), new(200, 0, 0),
            new(200, -100, 0), new(0, -100, 0)
        ];
        var plane = new Vector4(0, 0, 1, 0);
        var node = new BspNode(plane, 0, 0, 0, 0, 0, 0, (byte)points.Length, 0, 0);
        var surface = new BspSurface(1, 0x100, 0, 2, 0, 1, 0, 0);
        var model = new BspModel(1, [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ], points,
            [node], [surface], [0, 1, 2, 3, 4]);
        var (render, collision) = BspModelReader.BuildGeometry(model, _ => (256, 256));

        check("bsp_collinear_start_keeps_upward_front_faces", render.Count == 1 &&
            render[0].Indices.Length == 6 && render[0].Normals.All(normal => normal == Vector3.UnitY) &&
            render[0].Indices.Select(index => render[0].Vertices[index]).Chunk(3).All(FacesUp), null);
        check("bsp_collision_keeps_nondegenerate_upward_faces",
            collision.Length == 6 && collision.Chunk(3).All(FacesUp), null);

        var (mixedSidedness, _) = BspModelReader.BuildGeometry(model with
        {
            Nodes = [node, node with { Plane = Vector4.Zero, SurfaceIndex = 1 }],
            Surfaces = [surface, surface with { PolyFlags = 0 }]
        }, _ => (256, 256));
        check("bsp_keeps_same_material_surfaces_with_different_sidedness_separate",
            mixedSidedness.Count == 2 && mixedSidedness.Count(item => item.TwoSided) == 1, null);
        var oneSided = mixedSidedness.FirstOrDefault(item => !item.TwoSided);
        check("bsp_uses_surface_normal_if_node_plane_is_invalid",
            oneSided is not null && oneSided.Normals.All(normal => normal == Vector3.UnitY), null);

        var (nonSolid, nonSolidCollision) = BspModelReader.BuildGeometry(
            model with { Surfaces = [surface with { PolyFlags = 0x08u }] }, _ => (256, 256));
        check("bsp_nonsolid_visible_faces_do_not_collide",
            nonSolid.Count == 1 && nonSolid[0].Group == BspGroupKind.NonSolid && nonSolidCollision.Length == 0, null);

        var (invisible, invisibleCollision) = BspModelReader.BuildGeometry(
            model with { Surfaces = [surface with { PolyFlags = 0x01u }] }, _ => (256, 256));
        check("bsp_invisible_solid_faces_still_collide",
            invisible.Count == 0 && invisibleCollision.Length == 6 && invisibleCollision.Chunk(3).All(FacesUp), null);

        var (fakeBackdrop, backdropCollision) = BspModelReader.BuildGeometry(
            model with { Surfaces = [surface with { PolyFlags = 0x80u }] }, _ => (256, 256));
        check("bsp_fake_backdrop_is_skipped", fakeBackdrop.Count == 0 && backdropCollision.Length == 0, null);

        static bool FacesUp(Vector3[] triangle) =>
            Vector3.Cross(triangle[2] - triangle[0], triangle[1] - triangle[0]).Y > 0;
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string mapDir = Path.Combine(root, "Content", "Maps");

        var defaults = BsmLevelLoader.CreateClassDefaultsReader(root);
        string[] maps = ["0-Lighthouse", "1-Welcome", "1-Medical", "4-Recreation"];
        foreach (var map in maps)
        {
            string path = Path.Combine(mapDir, map + ".bsm");
            if (!File.Exists(path))
            {
                check($"world_door_metadata_{map}", false, "Map missing");
                continue;
            }

            var package = new UnrealPackage(path);

            var actors = BsmLevelLoader.ReadPlacementMetadata(package, defaults);
            var doors = actors.Where(actor => actor.IsDoor).ToArray();
            int withMesh = doors.Count(HasMesh);
            int withBounds = doors.Count(HasBounds);
            check($"world_door_metadata_{map}",
                defaults.ParsedClassCount > 0 && withMesh > 0 && withMesh == doors.Length && withBounds == doors.Length,
                $"{withMesh}/{doors.Length} resolved, {withBounds} bounds, {defaults.ParsedClassCount} class defaults");

            if (map == "1-Medical")
                check("world_medical_storage_closet_door_is_shockable",
                    doors.Any(door => door.Label == "ShockedStorageClosetDoor" && door.IsShockable), null);

            if (map != "1-Welcome") continue;
            string[] expectedLabels = ["TunnelEntranceDoor", "TunnelExitDoor", "ElevatorAreaDoor", "KitchenDoors", "MedicalGate"];
            string[] missing = expectedLabels
                .Where(label => !doors.Any(door => door.Label == label && HasMesh(door) && HasBounds(door)))
                .ToArray();
            check("world_welcome_named_doors_have_resolved_meshes_and_local_bounds", missing.Length == 0,
                string.Join(", ", missing));
            check("world_welcome_reactive_actors_have_skeletal_meshes_and_material_refs",
                actors.Any(actor => actor.ClassName == "ReactiveAnimatedMesh" && actor.SkeletalMesh is { } mesh &&
                    actor.SkeletalMaterialReferences.Any(material =>
                        material.Package == mesh.Package && material.Index != 0)), null);

            var inheritedDoor = doors.SingleOrDefault(door => door.Label == "TunnelEntranceDoor");
            var linkedSwitch = actors.SingleOrDefault(actor => actor.IsSwitch && actor.Label == "LoungeDoorControl");
            check("world_welcome_tunnel_door_links_shockable_switch",
                inheritedDoor is { SkeletalMesh: not null, LinkedSwitchLabel: "LoungeDoorControl", IsShockable: true }, null);
            var switchMeshPath = linkedSwitch?.StaticMesh is { } switchMesh
                ? switchMesh.Package.GetFullName(switchMesh.Index)
                : null;
            check("world_welcome_lounge_control_inherits_switch_mesh",
                linkedSwitch is not null && HasBounds(linkedSwitch) &&
                string.Equals(switchMeshPath, "Gen_Decor.switchbox", StringComparison.OrdinalIgnoreCase), switchMeshPath);
            if (inheritedDoor is null) continue;

            var instance = PropertyReader.ReadObjectProperties(package, inheritedDoor.Actor, out _, isActor: true);
            check("world_door_class_default_fills_missing_instance_mesh",
                !instance.Contains("Mesh") && inheritedDoor.EffectiveProperties.SkeletalMesh.Index != 0, null);

            instance.Add(new PropertyValue("Mesh", 0, PropertyKind.Object, null, 0, [0]));
            instance.Add(new PropertyValue("bCollideActors", 0, PropertyKind.Bool, null, false, []));
            instance.Add(new PropertyValue("DrawScale", 0, PropertyKind.Float, null, 0.5f, []));
            var overridden = defaults.ResolveActor(package, inheritedDoor.Actor, instance);
            check("world_door_instance_explicit_values_override_class_defaults",
                overridden.SkeletalMesh == new PackageObjectReference(package, 0) &&
                !overridden.Properties.GetBool("bCollideActors", true) &&
                overridden.Properties.GetFloat("DrawScale") == 0.5f, null);
        }

        static bool HasMesh(ActorPlacementMetadata actor) =>
            actor.StaticMesh is not null || actor.SkeletalMesh is not null;

        static bool HasBounds(ActorPlacementMetadata actor) =>
            actor.BoundsSizeMeters is { } size && size.LengthSquared() > 0;


    }
}
