using System.Numerics;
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

            var remastered = WriteFixture(path, palette, 0, fourInfluences, version: 142);
            var restPose = SkeletalMeshReader.TryRead(remastered, 1);
            var withSkin = SkeletalMeshReader.TryRead(remastered, 1, skinBoneCount: 300);
            check("remastered_lod0_rest_pose_normals_uvs_and_skin_tails",
                restPose is { Skin: null } && skinned?.Skin is { } originalSkin && withSkin?.Skin is { } remasteredSkin &&
                restPose.Positions.SequenceEqual([Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY]) &&
                restPose.Normals.All(IsRemasteredNormal) && restPose.Uvs.All(uv => uv == new Vector2(0.25f, 0.75f)) &&
                remasteredSkin.BoneIndices.SequenceEqual(originalSkin.BoneIndices) &&
                remasteredSkin.Weights.SequenceEqual(originalSkin.Weights),
                $"rest vertices={restPose?.Positions.Length ?? 0}, skin weights={withSkin?.Skin?.Weights.Length ?? 0}");
            var scenery = StaticMeshReader.TryRead(SingleExportPackageFixture.Write(path, 142, "StaticMesh", BuildStaticPayload()), 1);
            check("remastered_static_mesh_float_basis_uv_stream_and_triangle",
                scenery is not null && scenery.Positions.SequenceEqual([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ]) &&
                scenery.Normals.All(IsRemasteredNormal) && scenery.Uvs.SequenceEqual([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]) &&
                scenery.Indices.SequenceEqual([0, 1, 2]) && scenery.Sections is [{ TriangleCount: 1 }],
                $"vertices={scenery?.Positions.Length ?? 0}, sections={scenery?.Sections.Length ?? 0}");
            check("remastered_static_mesh_rejects_invalid_vertex_counts",
                RejectsVertexCount(0x81) && RejectsVertexCount(5), null);

            bool RejectsVertexCount(byte count)
            {
                var invalid = SingleExportPackageFixture.Write(path, 142, "StaticMesh", BuildStaticPayload(count));
                try { StaticMeshReader.Read(invalid, invalid.Exports[0]); }
                catch (InvalidDataException) { return true; }
                catch (OverflowException) { } // A negative count reached the array allocation.
                return false;
            }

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
        int meshPitch = 0, ushort version = 141) =>
        SingleExportPackageFixture.Write(path, version, "SkeletalMesh", BuildSkeletalPayload(palette, rigidSlot, softPairs, meshPitch, version));

    internal static byte[] BuildSkeletalPayload(ushort[] palette, byte rigidSlot, byte[] softPairs,
        int meshPitch = 0, ushort version = 141)
    {
        using var payloadStream = new MemoryStream();
        using var payload = new BinaryWriter(payloadStream);
        payload.Write(4);
        payload.Write(0);
        SingleExportPackageFixture.WriteName(payload, 0);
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
        WriteVertex(payload, new Vector3(0, 100, 0), version);
        payload.Write(softPairs);
        WriteVertex(payload, new Vector3(0, 0, 100), version);
        payload.Write(new byte[] { 2, 255, 255, 0, 254, 0, 253, 0 });
        payload.Write((byte)1); // one rigid vertex
        WriteVertex(payload, new Vector3(100, 0, 0), version);
        payload.Write(rigidSlot);
        return payloadStream.ToArray();
    }

    private static bool IsRemasteredNormal(Vector3 normal) =>
        Vector3.Distance(normal, new Vector3(0f, 0.8f, -0.6f)) < 1e-5f;

    internal static byte[] BuildStaticPayload(byte vertexCount = 3)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(4);
        writer.Write(0);
        SingleExportPackageFixture.WriteName(writer, 0);
        writer.Write(new byte[41]); // bounds
        writer.Write(4);
        writer.Write(8);
        writer.Write((byte)1); // one section
        writer.Write(new byte[12]); // material, index and vertex ranges
        writer.Write((ushort)1); // triangle count
        writer.Write(new byte[25]); // render bounds
        writer.Write(vertexCount);
        foreach (var vertex in new[] { Vector3.Zero, Vector3.UnitX * 100, Vector3.UnitY * 100 })
        {
            WriteVector(writer, vertex);
            WriteFloatBasis(writer);
        }
        writer.Write((byte)1); // UV stream
        writer.Write((byte)3);
        foreach (var uv in new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY })
        {
            writer.Write(uv.X);
            writer.Write(uv.Y);
        }
        writer.Write(0); // revision
        writer.Write((byte)3);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        return stream.ToArray();
    }

    private static void WriteVertex(BinaryWriter writer, Vector3 position, ushort version)
    {
        WriteVector(writer, position);
        if (version == 142)
            WriteFloatBasis(writer);
        else
        {
            writer.Write(0u); // tangent X
            writer.Write(0u); // tangent Y
            writer.Write(0x00FFFFFFu); // normal Z
        }
        writer.Write(0.25f);
        writer.Write(0.75f);
    }

    private static void WriteFloatBasis(BinaryWriter writer)
    {
        WriteVector(writer, Vector3.UnitX);
        WriteVector(writer, new Vector3(0, 0.8f, 0.6f));
        WriteVector(writer, new Vector3(0, -0.6f, 0.8f));
    }

    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
