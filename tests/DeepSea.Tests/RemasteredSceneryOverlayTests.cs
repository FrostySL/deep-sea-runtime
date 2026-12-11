using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class RemasteredSceneryOverlayTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var directory = Directory.CreateTempSubdirectory("deepsea-scenery-");
        try
        {
            var names = new List<string> { "None" };
            var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();
            var actors = new List<int>();
            string originalMaps = Directory.CreateDirectory(Path.Combine(directory.FullName, "Content", "Maps")).FullName;
            string originalPath = Path.Combine(originalMaps, "Fixture.bsm");
            int originalClass = Add("DerivedDecoration", super: Add("SkeletalDecoration"));
            int skeletalMeshClass = Add("SkeletalMesh");
            byte[] originalMesh = SkeletalMeshSkinTests.BuildSkeletalPayload([0, 1, 2], 0, [0, 255, 0, 0, 0, 0, 0, 0]);
            int plantMesh = Add("PlantMesh", skeletalMeshClass, payload: originalMesh);
            int oldMesh = Add("OtherMesh", skeletalMeshClass, payload: originalMesh);
            Actor("OriginalPlacement", originalClass, "Mesh", plantMesh, 0);
            Actor("MovedPlant", originalClass, "Mesh", plantMesh, 200);
            Actor("Plant", originalClass, "Mesh", oldMesh, 300);
            WriteMap(originalPath, 141);
            var original = BsmLevelLoader.LoadMap(originalPath, decodeTextures: false);
            check("remastered_scenery_disabled_or_missing_returns_before_package_loading",
                RemasteredSceneryOverlayReader.Read(null!, directory.FullName, enabled: false) is null &&
                RemasteredSceneryOverlayReader.Read(original, directory.FullName, enabled: true) is null, null);

            names.Clear();
            names.Add("None");
            exports.Clear();
            actors.Clear();
            int staticClass = Add("StaticMeshActor");
            int decoration = Add("SkeletalDecoration");
            int derived = Add("DerivedDecoration", super: Add("AmbientDecoration", super: decoration));
            int mesh = Add("RockMesh", Add("StaticMesh"), payload: SkeletalMeshSkinTests.BuildStaticPayload());
            int skeleton = Add("PlantMesh", Add("SkeletalMesh"), payload: SkeletalMeshSkinTests.BuildSkeletalPayload(
                [0, 1, 2], 0, [0, 255, 0, 0, 0, 0, 0, 0], version: 142));
            byte[] emptyObject = Encode(w => { w.Write(4); w.Write(0); Name(w, "None"); });
            int shader = Add("Shader");
            int skin = Add("Paint", shader, payload: emptyObject);
            Add("UnreferencedMaterial", shader, payload: emptyObject);
            Add("UnreferencedMesh", exports[mesh - 1].Class, payload: SkeletalMeshSkinTests.BuildStaticPayload());

            Actor("Rock", staticClass, "StaticMesh", mesh, 4);
            Actor("Plant", derived, "Mesh", skeleton, 20, w =>
            {
                Name(w, "DefaultAnimation"); w.Write((byte)0x56); w.Write((byte)5); Name(w, "Sway");
                Name(w, "SpecialLitChannel"); w.Write((byte)0x01); w.Write((byte)2);
                Name(w, "Skins"); w.Write((byte)0x19); w.Write((byte)1); Compact(w, skin);
                Name(w, "DrawScale"); w.Write((byte)0x24); w.Write(2f);
                Vector(w, "DrawScale3D", new Vector3(1, 2, 3));
                Vector(w, "PrePivot", Vector3.UnitX);
                Name(w, "Rotation"); w.Write((byte)0x3A); Name(w, "Rotator");
                w.Write(0); w.Write(16384); w.Write(0);
            });
            Actor("HiddenRock", staticClass, "StaticMesh", mesh, 30, w => Bool(w, "bHidden"));
            Actor("HiddenPlant", decoration, "Mesh", skeleton, 40, w => Bool(w, "bHidden"));
            Actor("ReplacedRock", staticClass, "StaticMesh", mesh, 0);
            Actor("NearbyPlant", decoration, "Mesh", skeleton, 1.5f);
            Actor("MovedPlant", derived, "Mesh", skeleton, 55);
            Actor("WrongMesh", decoration, "Mesh", mesh, 70);
            Actor("UnplacedRock", staticClass, "StaticMesh", mesh, 80);
            actors.RemoveAt(actors.Count - 1);
            foreach (string gameplay in new[] { "DeadBodyContainer", "Pickup", "DeveloperFilm", "NonPhysicalReactiveActor" })
                Actor("Instance" + gameplay, Add(gameplay), "Mesh", skeleton, 100 + actors.Count * 5);

            string maps = Directory.CreateDirectory(Path.Combine(directory.FullName, "ContentBaked", "pc", "Maps")).FullName;
            WriteMap(Path.Combine(maps, "Fixture.bsm"), 142);
            var overlay = RemasteredSceneryOverlayReader.Read(original, directory.FullName, enabled: true);
            check("remastered_scenery_includes_only_additional_visible_level_decorations",
                overlay is not null && overlay.StaticInstances.Select(p => p.ActorName).SequenceEqual(["Rock"]) &&
                overlay.SkeletalInstances.Select(p => p.ActorName).SequenceEqual(["Plant"]) &&
                overlay.StaticMeshes.Count == 1 && overlay.SkeletalMeshes.Count == 1 &&
                overlay.StaticInstances.Concat(overlay.SkeletalInstances).All(p => !p.Collidable),
                $"statics={overlay?.StaticInstances.Count}, skeletal={overlay?.SkeletalInstances.Count}");
            var expected = UnrealCoords.ComputeActorTransform(new Vector3(20, 0, 0), new UnrealRotator(0, 16384, 0),
                2f, new Vector3(1, 2, 3), Vector3.UnitX);
            check("remastered_scenery_preserves_authored_transform_material_lighting_and_animation",
                overlay?.SkeletalInstances.SingleOrDefault(p => p.ActorName == "Plant") is { } plant &&
                (plant.Position, plant.BasisX, plant.BasisY, plant.BasisZ) == expected &&
                plant.SpecialLitChannel == 2 && plant.DefaultAnimation == "Sway" &&
                plant.MaterialOverrideRefs.Count == 1 && overlay.Materials.Count == 1 &&
                overlay.Materials.ContainsKey(plant.MaterialOverrideRefs[0]), null);

            void WriteMap(string path, ushort version)
            {
                int model = Add("LevelModel", Add("Model"), payload: Encode(w =>
                {
                    w.Write(4); w.Write(0); Name(w, "None");
                    w.Write(new byte[41]); // Bounds and sphere.
                    w.Write(4); w.Write(7); w.Write(new byte[5]); // Empty geometry arrays.
                }));
                Add("MyLevel", Add("Level"), payload: Encode(w =>
                {
                    w.Write(4); w.Write(0); Name(w, "None");
                    w.Write(actors.Count); w.Write(actors.Count);
                    foreach (int actor in actors) Compact(w, actor);
                    w.Write(new byte[13]); // Empty URL strings/options, port and valid flag.
                    w.Write(4); w.Write(19); Compact(w, model);
                }));
                WritePackage(path, version, names, exports);
            }

            int Add(string name, int cls = 0, int super = 0, byte[]? payload = null)
            {
                NameIndex(name);
                exports.Add((name, cls, super, payload ?? []));
                return exports.Count;
            }

            void Actor(string name, int cls, string field, int meshRef, float x, Action<BinaryWriter>? extra = null)
            {
                byte[] payload = Encode(w =>
                {
                    w.Write(4); w.Write(3);
                    Vector(w, "Location", new Vector3(x, 0, 0));
                    Name(w, field); w.Write((byte)PropertyKind.Object); Compact(w, meshRef);
                    Bool(w, "bCollideActors");
                    Bool(w, "bBlockActors");
                    extra?.Invoke(w);
                    Name(w, "None");
                });
                actors.Add(Add(name, cls, payload: payload));
            }

            void Vector(BinaryWriter writer, string field, Vector3 value)
            {
                Name(writer, field); writer.Write((byte)0x3A); Name(writer, "Vector");
                writer.Write(value.X); writer.Write(value.Y); writer.Write(value.Z);
            }

            void Bool(BinaryWriter writer, string field)
            {
                Name(writer, field);
                writer.Write((byte)(0x80 | (int)PropertyKind.Bool));
            }

            int NameIndex(string name)
            {
                int index = names.IndexOf(name);
                if (index >= 0) return index;
                names.Add(name);
                return names.Count - 1;
            }

            void Name(BinaryWriter writer, string name)
            {
                Compact(writer, NameIndex(name));
                writer.Write(0);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void WritePackage(string path, ushort version, List<string> names,
        List<(string Name, int Class, int Super, byte[] Payload)> exports)
    {
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.BaseStream.Position = 64;
            int nameOffset = (int)file.BaseStream.Position;
            foreach (string name in names)
            {
                Compact(file, name.Length + 1);
                file.Write(Encoding.Unicode.GetBytes(name + '\0'));
                file.Write(0L);
            }
            int importOffset = (int)file.BaseStream.Position;
            byte[] table = Encode(w =>
            {
                foreach (var export in exports)
                {
                    Compact(w, export.Class); Compact(w, export.Super); w.Write(0L);
                    Compact(w, names.IndexOf(export.Name)); w.Write(0); w.Write(0L);
                    Compact(w, export.Payload.Length);
                    if (export.Payload.Length > 0) Compact(w, (int)file.BaseStream.Position);
                    w.Write(0);
                    file.Write(export.Payload);
                }
            });
            int exportOffset = (int)file.BaseStream.Position;
            file.Write(table);
            file.BaseStream.Position = 0;
            file.Write(UnrealPackage.Magic); file.Write(version); file.Write((ushort)56); file.Write(0);
            file.Write(names.Count); file.Write(nameOffset); file.Write(exports.Count); file.Write(exportOffset);
            file.Write(0); file.Write(importOffset);
        }
    }

    private static byte[] Encode(Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        write(writer);
        return buffer.ToArray();
    }

    private static void Compact(BinaryWriter writer, int value)
    {
        writer.Write((byte)((value & 63) | (value > 63 ? 64 : 0)));
        for (value >>= 6; value > 0; value >>= 7)
            writer.Write((byte)((value & 127) | (value > 127 ? 128 : 0)));
    }
}
