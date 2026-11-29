using System.Numerics;

namespace DeepSea.Packages;

public sealed record SkeletalMeshSection(
    int MaterialIndex,
    int MaterialRef,
    int FirstIndex,
    int TriangleCount);

public sealed record SkeletalMeshData(
    int ExportRef,
    string Name,
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] Uvs,
    int[] Indices,
    SkeletalMeshSection[] Sections,
    float MinY,
    float MaxY);

/// <summary>
/// Reads USkeletalMesh exports from UE 141/56 maps, including LOD0 material sections
/// and the 40-byte soft and 33-byte rigid vertex streams.
/// </summary>
public static class SkeletalMeshReader
{
    public static SkeletalMeshData? TryRead(UnrealPackage pkg, int exportRef)
    {
        var exp = pkg.GetExport(exportRef);
        if (exp is null || !string.Equals(pkg.GetClassName(exp), "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var payload = pkg.GetPayload(exp);
            var props = PropertyReader.ReadObjectProperties(pkg, exp, out int nativeStart, isActor: false);
            var r = new UnrealReader(payload, nativeStart);

            // 1) FBox (25 bytes) + FSphere (16 bytes)
            if (r.Remaining < 52) return null;
            r.Skip(25 + 16);

            int va = r.ReadInt32(), vb = r.ReadInt32();
            if (va != 4 || vb != 5) return null;

            // Material table
            int matCount = r.ReadCompactIndex();
            if (matCount < 0 || matCount > 64) return null;
            var materialRefs = new int[matCount];
            for (int i = 0; i < matCount; i++)
                materialRefs[i] = r.ReadCompactIndex();

            // 2) Locate LOD0 Vengeance (4, 3) header cleanly
            int lodPos = -1;
            int searchStart = Math.Min(payload.Length - 24, r.Position + 44);
            for (int i = searchStart; i <= payload.Length - 24; i++)
            {
                if (BitConverter.ToInt32(payload, i) == 4 && BitConverter.ToInt32(payload, i + 4) == 3)
                {
                    // Sanity check SectionCount right after (4,3)
                    int candSec = payload[i + 8];
                    if (candSec >= 1 && candSec <= 32)
                    {
                        lodPos = i;
                        break;
                    }
                }
            }
            if (lodPos < 0) return null;

            r.Position = lodPos + 8;
            int sectionCount = r.ReadCompactIndex();
            if (sectionCount <= 0 || sectionCount > 32) return null;

            var rawSections = new List<(int MatIdx, int FirstIdx, int TriCount, int VertCount)>(sectionCount);
            int expectedTotalVerts = 0;
            int expectedTotalTris = 0;
            for (int s = 0; s < sectionCount; s++)
            {
                if (r.Remaining < 18) return null;
                int matIdx = r.ReadUInt16();
                int firstIdx = r.ReadUInt16();
                _ = r.ReadUInt16(); // firstVertex
                _ = r.ReadUInt16(); // maxVertex
                int vertCnt = r.ReadUInt16();
                _ = r.ReadUInt32(); // hash
                _ = r.ReadUInt16(); // firstTri
                int triCnt = r.ReadUInt16();

                rawSections.Add((matIdx, firstIdx, triCnt, vertCnt));
                expectedTotalVerts += vertCnt;
                expectedTotalTris += triCnt;
            }

            // BoneMap (CompactIndex count + count * uint16)
            int boneMapCount = r.ReadCompactIndex();
            if (boneMapCount < 0 || boneMapCount > 512 || r.Remaining < boneMapCount * 2 + 4) return null;
            r.Skip(boneMapCount * 2);

            // Triangle IndexBuffer
            int indexCount = r.ReadCompactIndex();
            if (indexCount <= 0 || indexCount > 200000 || r.Remaining < indexCount * 2 + 6) return null;
            var indices = new int[indexCount];
            for (int i = 0; i < indexCount; i++)
                indices[i] = r.ReadUInt16();

            // Revision + SoftVertices[40B] + RigidVertices[33B]
            _ = r.ReadInt32(); // revision
            int softCount = r.ReadCompactIndex();
            if (softCount < 0 || softCount > 65535 || r.Remaining < softCount * 40 + 1) return null;

            int softStart = r.Position;
            r.Skip(softCount * 40);

            int rigidCount = r.ReadCompactIndex();
            if (rigidCount < 0 || rigidCount > 65535 || r.Remaining < rigidCount * 33) return null;

            int totalVerts = softCount + rigidCount;
            if (totalVerts <= 0) return null;

            var positions = new Vector3[totalVerts];
            var unpackedNormals = new Vector3[totalVerts];
            var uvs = new Vector2[totalVerts];
            bool hasValidNormals = true;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;

            void ReadVertexBlock(ref UnrealReader vr, int dstIdx, int extraTailBytes)
            {
                var uePos = vr.ReadVector3();
                var gp = UnrealCoords.ToGodotPoint(uePos);
                positions[dstIdx] = gp;
                if (gp.Y < minY) minY = gp.Y;
                if (gp.Y > maxY) maxY = gp.Y;

                _ = vr.ReadUInt32(); // tangent X
                _ = vr.ReadUInt32(); // tangent Y
                uint packedN = vr.ReadUInt32(); // normal Z
                float nx = ((packedN & 0xFF) - 127.5f) / 127.5f;
                float ny = (((packedN >> 8) & 0xFF) - 127.5f) / 127.5f;
                float nz = (((packedN >> 16) & 0xFF) - 127.5f) / 127.5f;
                var gn = UnrealCoords.ToGodotDirection(new Vector3(nx, ny, nz));
                float len = gn.Length();
                if (len > 0.1f && float.IsFinite(len)) unpackedNormals[dstIdx] = gn / len;
                else hasValidNormals = false;

                float u = vr.ReadSingle();
                float v = vr.ReadSingle();
                uvs[dstIdx] = new Vector2(float.IsFinite(u) ? u : 0f, float.IsFinite(v) ? v : 0f);
                vr.Skip(extraTailBytes);
            }

            // CRITICAL BioShock USkeletalMesh index order:
            // IndexBuffer indexes [0 .. rigidCount-1] = RigidVertices (33B), [rigidCount .. total-1] = SoftVertices (40B),
            // even though SoftVertices are serialized before RigidVertices in the stream!
            for (int i = 0; i < rigidCount; i++)
                ReadVertexBlock(ref r, i, 1);

            var sr = new UnrealReader(payload, softStart);
            for (int i = 0; i < softCount; i++)
                ReadVertexBlock(ref sr, rigidCount + i, 8);

            var sections = new List<SkeletalMeshSection>(rawSections.Count);
            foreach (var (matIdx, firstIdx, triCnt, _) in rawSections)
            {
                if (triCnt <= 0 || firstIdx + triCnt * 3 > indexCount) continue;
                int matRef = matIdx >= 0 && matIdx < materialRefs.Length ? materialRefs[matIdx] : 0;
                sections.Add(new SkeletalMeshSection(matIdx, matRef, firstIdx, triCnt));
            }
            if (sections.Count == 0) return null;

            // Align triangle winding to Godot 4 CW front-faces using packed normals!
            var cwNormals = ComputeGodotCwNormals(positions, indices, sections);
            if (hasValidNormals)
            {
                double dotSum = 0;
                for (int i = 0; i < totalVerts; i++)
                    dotSum += Vector3.Dot(cwNormals[i], unpackedNormals[i]);
                if (dotSum < 0)
                {
                    foreach (var sec in sections)
                    {
                        int end = sec.FirstIndex + sec.TriangleCount * 3;
                        for (int t = sec.FirstIndex; t < end; t += 3)
                            (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);
                    }
                }
                cwNormals = unpackedNormals;
            }

            if (!float.IsFinite(minY)) { minY = 0f; maxY = 1.8f; }
            return new SkeletalMeshData(exp.Index, exp.Name, positions, cwNormals, uvs, indices, sections.ToArray(), minY, maxY);
        }
        catch
        {
            return null;
        }
    }

    private static Vector3[] ComputeGodotCwNormals(Vector3[] positions, int[] indices, List<SkeletalMeshSection> sections)
    {
        var acc = new Vector3[positions.Length];
        foreach (var sec in sections)
        {
            int end = sec.FirstIndex + sec.TriangleCount * 3;
            for (int t = sec.FirstIndex; t < end; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length || (uint)i2 >= (uint)positions.Length)
                    continue;
                var n = Vector3.Cross(positions[i2] - positions[i0], positions[i1] - positions[i0]);
                acc[i0] += n; acc[i1] += n; acc[i2] += n;
            }
        }
        for (int i = 0; i < acc.Length; i++)
        {
            float len = acc[i].Length();
            acc[i] = len > 1e-6f ? acc[i] / len : Vector3.UnitY;
        }
        return acc;
    }
}
