using System.Numerics;

namespace DeepSea.Packages;

public sealed record StaticMeshSection(
    int MaterialIndex,
    int MaterialRef,
    bool EnableCollision,
    int FirstIndex,
    int TriangleCount);

public sealed record StaticMeshData(
    int ExportRef,
    string Name,
    bool NeverCollide,
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] Uvs,
    int[] Indices,
    StaticMeshSection[] Sections);

/// <summary>Reads BioShock UE 141/56 and 142/56 UStaticMesh (4,8) render and collision data.</summary>
public static class StaticMeshReader
{
    public static StaticMeshData? TryRead(UnrealPackage pkg, int exportRef)
    {
        var exp = pkg.GetExport(exportRef);
        if (exp is null || !string.Equals(pkg.GetClassName(exp), "StaticMesh", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return Read(pkg, exp);
        }
        catch
        {
            return null;
        }
    }

    public static StaticMeshData Read(UnrealPackage pkg, ExportEntry exp)
    {
        var props = PropertyReader.ReadObjectProperties(pkg, exp, out int nativeStart);
        bool neverCollide = props.GetBool("NeverCollide", false);

        var matSlots = new List<(int MatRef, bool EnableCollision)>();
        if (props.GetStructArray("Materials") is { } matBags)
        {
            foreach (var mb in matBags)
            {
                int mref = mb.GetObjectRef("Material", 0);
                bool col = mb.GetBool("EnableCollision", false);
                matSlots.Add((mref, col));
            }
        }

        var payload = pkg.GetPayload(exp);
        var r = new UnrealReader(payload, nativeStart);

        // Primitive box (25) + sphere (16) = 41 bytes
        r.Skip(41);

        int va = r.ReadInt32(), vb = r.ReadInt32();
        if (va != 4 || vb != 8)
            throw new InvalidDataException($"Unsupported UStaticMesh header ({va},{vb}) on {exp.Name}");

        int sectionCount = ReadArrayCount(ref r, 14);
        var rawSections = new (int MatIdx, int FirstIdx, int TriCount)[sectionCount];
        for (int i = 0; i < sectionCount; i++)
        {
            _ = r.ReadInt32(); // unknown
            ushort firstIdx = r.ReadUInt16();
            _ = r.ReadUInt16(); // firstVert
            _ = r.ReadUInt16(); // lastVert
            _ = r.ReadUInt16(); // auxFaces
            ushort faces = r.ReadUInt16();
            rawSections[i] = (i, firstIdx, faces);
        }

        // Declared render bounding box (6 floats + 1 byte = 25 bytes)
        r.Skip(25);

        var layout = new MeshVertexLayout(pkg.Version);
        int vertexCount = ReadArrayCount(ref r, layout.StaticStride);
        var positions = new Vector3[vertexCount];
        var unpackedNormals = new Vector3[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            var uePos = r.ReadVector3();
            positions[i] = UnrealCoords.ToGodotPoint(uePos);
            var gn = layout.ReadNormal(ref r);
            float len = gn.Length();
            if (len > 0.9f && len < 1.1f)
                unpackedNormals[i] = gn / len;
        }

        int uvStreamCount = ReadArrayCount(ref r, 5); // At least the compact count and revision per stream.
        var uvs = new Vector2[vertexCount];
        for (int s = 0; s < uvStreamCount; s++)
        {
            int uvCount = ReadArrayCount(ref r, 8);
            for (int i = 0; i < uvCount; i++)
            {
                float u = r.ReadSingle();
                float v = r.ReadSingle();
                if (s == 0 && i < vertexCount)
                    uvs[i] = new Vector2(float.IsFinite(u) ? u : 0f, float.IsFinite(v) ? v : 0f);
            }
            _ = r.ReadInt32(); // revision
        }

        int indexCount = ReadArrayCount(ref r, 2);
        var indices = new int[indexCount];
        for (int i = 0; i < indexCount; i++)
            indices[i] = r.ReadUInt16();

        var sections = new List<StaticMeshSection>(sectionCount);
        for (int i = 0; i < sectionCount; i++)
        {
            var (matIdx, firstIdx, triCount) = rawSections[i];
            if (triCount <= 0 || firstIdx + triCount * 3 > indexCount) continue;
            int matRef = matIdx < matSlots.Count ? matSlots[matIdx].MatRef : 0;
            bool col = !neverCollide && matIdx < matSlots.Count && matSlots[matIdx].EnableCollision;
            sections.Add(new StaticMeshSection(matIdx, matRef, col, firstIdx, triCount));
        }

        // Infer winding per section from the available author normals.
        var flippedTriangles = new HashSet<int>();
        foreach (var section in sections)
        {
            int end = section.FirstIndex + section.TriangleCount * 3;
            double agreement = 0;
            for (int t = section.FirstIndex; t < end; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                if ((uint)i0 >= (uint)vertexCount || (uint)i1 >= (uint)vertexCount || (uint)i2 >= (uint)vertexCount)
                    continue;
                var n = Vector3.Cross(positions[i2] - positions[i0], positions[i1] - positions[i0]);
                float vote = Vector3.Dot(n, unpackedNormals[i0] + unpackedNormals[i1] + unpackedNormals[i2]);
                if (float.IsFinite(vote))
                    agreement += vote;
            }
            // BioShock's native section order needs reversal after the axis swap unless the authored normals disagree.
            if (agreement > 0) continue;
            for (int t = section.FirstIndex; t < end; t += 3)
                flippedTriangles.Add(t);
        }

        // Section votes inspect the original indices. Shared triangles are reversed only once.
        foreach (int t in flippedTriangles)
            (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);

        var normals = ComputeGodotCwNormals(positions, indices, sections);
        for (int i = 0; i < vertexCount; i++)
            if (unpackedNormals[i] != Vector3.Zero)
                normals[i] = unpackedNormals[i];

        return new StaticMeshData(exp.Index, exp.Name, neverCollide, positions, normals, uvs, indices, sections.ToArray());
    }

    private static int ReadArrayCount(ref UnrealReader reader, int elementSize)
    {
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining / elementSize)
            throw new InvalidDataException($"Invalid static mesh array count {count} for {reader.Remaining} remaining bytes and stride {elementSize}.");
        return count;
    }

    private static Vector3[] ComputeGodotCwNormals(Vector3[] positions, int[] indices, List<StaticMeshSection> sections)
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
                // Godot 4 ArrayMesh front-face is CW => outward normal is Cross(v2 - v0, v1 - v0)
                var n = Vector3.Cross(positions[i2] - positions[i0], positions[i1] - positions[i0]);
                acc[i0] += n;
                acc[i1] += n;
                acc[i2] += n;
            }
        }
        for (int i = 0; i < acc.Length; i++)
        {
            float len = acc[i].Length();
            acc[i] = float.IsFinite(len) && len > 1e-6f ? acc[i] / len : Vector3.UnitY;
        }
        return acc;
    }
}
