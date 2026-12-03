using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class SkeletalMeshSkinTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var directory = Directory.CreateTempSubdirectory("deepsea-lod0-skin-");
        string path = Path.Combine(directory.FullName, "SkinFixture.bsm");
        ushort[] palette = [257, 8, 2, 91];
        byte[] fourInfluences = [3, 80, 1, 70, 0, 60, 2, 45];
        try
        {
            var package = WriteFixture(path, palette, 0, fourInfluences);
            var geometry = SkeletalMeshReader.TryRead(package, 1);
            var skinned = SkeletalMeshReader.TryRead(package, 1, skinBoneCount: 300);
            check("lod0_skin_opt_in_preserves_geometry_and_rigid_first_order",
                geometry is { Skin: null } && skinned is not null &&
                skinned.Positions.SequenceEqual([Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY]) &&
                skinned.Positions.SequenceEqual(geometry.Positions) && skinned.Normals.SequenceEqual(geometry.Normals) &&
                skinned.Uvs.SequenceEqual(geometry.Uvs) && skinned.Indices.SequenceEqual(geometry.Indices) &&
                skinned.Sections.SequenceEqual(geometry.Sections) && skinned.MinY == geometry.MinY && skinned.MaxY == geometry.MaxY, null);
            check("lod0_skin_resolves_ushort_palette_and_all_four_pairs",
                skinned?.Skin is { } skin && skin.BoneIndices.SequenceEqual([257, 0, 0, 0, 91, 8, 257, 2, 2, 0, 0, 0]) &&
                skin.Weights.SequenceEqual([1f, 0f, 0f, 0f, 80 / 255f, 70 / 255f, 60 / 255f, 45 / 255f, 1f, 0f, 0f, 0f]),
                null);
            check("lod0_skin_rejects_empty_rig_or_out_of_range_palette",
                SkeletalMeshReader.TryRead(package, 1, skinBoneCount: 0) is null &&
                SkeletalMeshReader.TryRead(package, 1, skinBoneCount: 257) is null, null);
            check("lod0_mesh_origin_is_decoded_in_runtime_axes_for_both_readers",
                geometry is { LocalOriginMeters: { } origin } && origin == new Vector3(-2, -3, 1) &&
                skinned?.LocalOriginMeters == origin, null);
            var rotated = WriteFixture(path, palette, 0, fourInfluences, meshPitch: 8192);
            check("lod0_unsupported_mesh_rotation_leaves_geometry_available",
                SkeletalMeshReader.TryRead(rotated, 1) is { LocalOriginMeters: null, Positions.Length: 3 }, null);

            CheckInvalid("empty_palette", [], 0, fourInfluences);
            CheckInvalid("rigid_slot", palette, 4, fourInfluences);
            CheckInvalid("active_soft_slot", palette, 0, [4, 80, 1, 70, 0, 60, 2, 45]);
            CheckInvalid("soft_weight_sum", palette, 0, [3, 80, 1, 70, 0, 60, 2, 44]);

            void CheckInvalid(string reason, ushort[] slots, byte rigidSlot, byte[] softPairs)
            {
                var invalid = WriteFixture(path, slots, rigidSlot, softPairs);
                check($"lod0_skin_rejects_{reason}_without_breaking_geometry",
                    SkeletalMeshReader.TryRead(invalid, 1) is { Skin: null } &&
                    SkeletalMeshReader.TryRead(invalid, 1, skinBoneCount: 300) is null, null);
            }
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private static UnrealPackage WriteFixture(string path, ushort[] palette, byte rigidSlot, byte[] softPairs,
        int meshPitch = 0)
    {
        using var payloadStream = new MemoryStream();
        using var payload = new BinaryWriter(payloadStream);
        payload.Write(4);
        payload.Write(0);
        WriteName(payload, 0);
        payload.Write(new byte[25 + 16]); // FBox and FSphere
        payload.Write(4);
        payload.Write(5);
        payload.Write((byte)1); // One material with a null reference.
        payload.Write((byte)0);
        payload.Write(1f);
        payload.Write(1f);
        payload.Write(1f);
        payload.Write(-200f);
        payload.Write(100f);
        payload.Write(-300f);
        payload.Write(meshPitch);
        payload.Write(new byte[16]); // Remaining rotation components and LOD metadata.
        payload.Write(4);
        payload.Write(3);
        payload.Write((byte)1); // One section with all three vertices and one triangle.
        payload.Write((ushort)0); // material
        payload.Write((ushort)0); // first index
        payload.Write((ushort)0); // first vertex
        payload.Write((ushort)2); // max vertex
        payload.Write((ushort)3); // vertex count
        payload.Write(0u); // hash
        payload.Write((ushort)0); // first triangle
        payload.Write((ushort)1); // triangle count
        payload.Write((byte)palette.Length);
        foreach (ushort bone in palette) payload.Write(bone);
        payload.Write((byte)3);
        payload.Write((ushort)0);
        payload.Write((ushort)1);
        payload.Write((ushort)2);
        payload.Write(0); // revision
        payload.Write((byte)2); // two soft vertices, serialized before the rigid vertex
        WriteVertex(payload, new Vector3(0, 100, 0));
        payload.Write(softPairs);
        WriteVertex(payload, new Vector3(0, 0, 100));
        payload.Write(new byte[] { 2, 255, 255, 0, 254, 0, 253, 0 });
        payload.Write((byte)1); // one rigid vertex
        WriteVertex(payload, new Vector3(100, 0, 0));
        payload.Write(rigidSlot);

        const int nameOffset = 56, importOffset = 192, exportOffset = 224, payloadOffset = 256;
        string[] names = ["None", "Core", "Class", "SkeletalMesh", "Fixture"];
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(UnrealPackage.Magic);
            file.Write((ushort)141);
            file.Write((ushort)56);
            file.Write(0u);
            file.Write(names.Length);
            file.Write(nameOffset);
            file.Write(1);
            file.Write(exportOffset);
            file.Write(1);
            file.Write(importOffset);
            file.Write(new byte[16]); // GUID
            file.Write(0); // generation count

            foreach (string name in names)
            {
                file.Write((byte)(name.Length + 1));
                file.Write(Encoding.Unicode.GetBytes(name + '\0'));
                file.Write(0UL);
            }

            file.BaseStream.Position = importOffset;
            WriteName(file, 1);
            WriteName(file, 2);
            file.Write(0); // outer
            WriteName(file, 3);

            file.BaseStream.Position = exportOffset;
            file.Write((byte)0x81); // class import -1
            file.Write((byte)0); // super
            file.Write(0); // outer
            file.Write(0);
            WriteName(file, 4);
            file.Write(0UL); // flags
            WriteTwoByteCompactIndex(file, (int)payloadStream.Length);
            WriteTwoByteCompactIndex(file, payloadOffset);
            file.Write(0);

            file.BaseStream.Position = payloadOffset;
            file.Write(payloadStream.ToArray());
        }
        return new UnrealPackage(path);
    }

    private static void WriteVertex(BinaryWriter writer, Vector3 position)
    {
        writer.Write(position.X);
        writer.Write(position.Y);
        writer.Write(position.Z);
        writer.Write(0u); // tangent X
        writer.Write(0u); // tangent Y
        writer.Write(0x00FFFFFFu); // normal Z
        writer.Write(0.25f);
        writer.Write(0.75f);
    }

    private static void WriteName(BinaryWriter writer, byte index)
    {
        writer.Write(index);
        writer.Write(0); // instance
    }

    private static void WriteTwoByteCompactIndex(BinaryWriter writer, int value)
    {
        writer.Write((byte)(0x40 | (value & 0x3F)));
        writer.Write((byte)(value >> 6));
    }
}
