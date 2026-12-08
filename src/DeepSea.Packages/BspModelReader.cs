using System.Numerics;

namespace DeepSea.Packages;

/// <summary>Coordinate conversions between BioShock UE 2.5 (cm, Z-up, LH) and Godot (m, Y-up, RH).</summary>
public static class UnrealCoords
{
    public const float UnitToMeters = 0.01f;

    public static Vector3 ToGodotPoint(Vector3 ue) =>
        new(ue.X * UnitToMeters, ue.Z * UnitToMeters, ue.Y * UnitToMeters);

    public static Vector3 ToGodotDirection(Vector3 ue) =>
        new(ue.X, ue.Z, ue.Y);

    /// <summary>
    /// Computes Godot world position and 3x3 basis columns (BasisX, BasisY, BasisZ) from UE Actor properties.
    /// </summary>
    public static (Vector3 Position, Vector3 BasisX, Vector3 BasisY, Vector3 BasisZ) ComputeActorTransform(
        Vector3 location, UnrealRotator rotation, float drawScale, Vector3 drawScale3D, Vector3 prePivot)
    {
        const double toRad = Math.Tau / 65536.0;
        double pitch = rotation.Pitch * toRad;
        double yaw = rotation.Yaw * toRad;
        double roll = rotation.Roll * toRad;

        double sp = Math.Sin(pitch), cp = Math.Cos(pitch);
        double sy = Math.Sin(yaw), cy = Math.Cos(yaw);
        double sr = Math.Sin(roll), cr = Math.Cos(roll);

        // UE basis columns in UE space (X, Y, Z)
        double[,] cols =
        {
            { cp * cy, cp * sy, sp },
            { sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, -sr * cp },
            { -cr * sp * cy - sr * sy, -cr * sp * sy + sr * cy, cr * cp }
        };

        double[] scales =
        {
            drawScale * drawScale3D.X,
            drawScale * drawScale3D.Y,
            drawScale * drawScale3D.Z
        };

        double[] pivot = { prePivot.X, prePivot.Y, prePivot.Z };
        double[] loc = { location.X, location.Y, location.Z };

        // Apply reflection permutation (0, 2, 1) on both rows and columns
        int[] perm = { 0, 2, 1 };
        Vector3[] basis = new Vector3[3];
        for (int gc = 0; gc < 3; gc++)
        {
            int uc = perm[gc];
            double s = scales[uc];
            basis[gc] = new Vector3(
                (float)(cols[uc, 0] * s),
                (float)(cols[uc, 2] * s),
                (float)(cols[uc, 1] * s));
        }

        double[] translated = new double[3];
        for (int a = 0; a < 3; a++)
        {
            double offset = 0;
            for (int c = 0; c < 3; c++)
                offset += cols[c, a] * scales[c] * pivot[c];
            translated[a] = loc[a] - offset;
        }

        var pos = new Vector3(
            (float)(translated[0] * UnitToMeters),
            (float)(translated[2] * UnitToMeters),
            (float)(translated[1] * UnitToMeters));

        return (pos, basis[0], basis[1], basis[2]);
    }
}

public sealed record LevelLink(int LevelExportRef, int[] ActorRefs, int ModelExportRef);

public sealed record BspNode(
    Vector4 Plane, int FirstVertex, int SurfaceIndex, int Back, int Front,
    byte FrontZone, byte BackZone, byte VertexCount, byte Flags, int LightMap);

public sealed record BspSurface(
    int MaterialRef, uint PolyFlags, int BasePoint, int NormalVector,
    int TextureU, int TextureV, int BrushPoly, int ActorRef);

public sealed record BspZone(int ZoneActorRef, ulong Connectivity, ulong Visibility);

public sealed record BspModel(
    int ExportRef,
    Vector3[] Vectors,
    Vector3[] Points,
    BspNode[] Nodes,
    BspSurface[] Surfaces,
    int[] VertPointIndices)
{
    public BspZone[]? Zones { get; init; }
}

public enum BspGroupKind { Architecture, NonSolid, InvisibleCollision }

public sealed record BspRenderSurface(
    BspGroupKind Group,
    int MaterialRef,
    uint PolyFlags,
    Vector3[] Vertices,
    Vector3[] Normals,
    Vector2[] Uvs,
    int[] Indices)
{
    public bool TwoSided => (PolyFlags & 0x100u) != 0;
}

/// <summary>Reads ULevel links and UModel::SerializeVengeance (4,7) BSP geometry.</summary>
public static class BspModelReader
{
    public static LevelLink ReadLevelLink(UnrealPackage pkg)
    {
        ExportEntry? levelExp = null;
        foreach (var exp in pkg.Exports)
        {
            if (string.Equals(pkg.GetClassName(exp), "Level", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(exp.Name, "MyLevel", StringComparison.OrdinalIgnoreCase))
            {
                levelExp = exp;
                break;
            }
        }
        levelExp ??= pkg.Exports.FirstOrDefault(e => string.Equals(pkg.GetClassName(e), "Level", StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidDataException($"No ULevel export found in {pkg.FilePath}");

        _ = PropertyReader.ReadObjectProperties(pkg, levelExp, out int nativeStart);
        var payload = pkg.GetPayload(levelExp);
        var r = new UnrealReader(payload, nativeStart);

        int count = r.ReadInt32();
        int max = r.ReadInt32();
        if (count < 0 || count > max || count > 200_000)
            throw new InvalidDataException($"Invalid ULevel actor count {count}/{max}");

        var actorRefs = new int[count];
        for (int i = 0; i < count; i++)
            actorRefs[i] = r.ReadCompactIndex();

        // FURL: protocol, host, map, portal, options[], port, valid
        for (int i = 0; i < 4; i++) _ = r.ReadFString();
        int optCount = r.ReadCompactIndex();
        for (int i = 0; i < optCount; i++) _ = r.ReadFString();
        _ = r.ReadInt32(); // port
        _ = r.ReadInt32(); // valid

        int va = r.ReadInt32(), vb = r.ReadInt32();
        if (va != 4 || vb != 19)
            throw new InvalidDataException($"Unexpected ULevel Vengeance header ({va},{vb}) in {pkg.FilePath}");

        int modelRef = r.ReadCompactIndex();
        return new LevelLink(levelExp.Index, actorRefs, modelRef);
    }

    public static BspModel ReadBspModel(UnrealPackage pkg, int modelRef)
    {
        var exp = pkg.GetExport(modelRef) ?? throw new InvalidDataException($"Invalid Model export {modelRef}");
        _ = PropertyReader.ReadObjectProperties(pkg, exp, out int nativeStart);
        var payload = pkg.GetPayload(exp);
        var r = new UnrealReader(payload, nativeStart);

        // UPrimitive bounding box (6 floats + byte) + bounding sphere (4 floats) = 41 bytes
        r.Skip(41);

        int va = r.ReadInt32(), vb = r.ReadInt32();
        if (va != 4 || vb != 7)
            throw new InvalidDataException($"Unexpected UModel Vengeance header ({va},{vb})");

        int vecCount = r.ReadCompactIndex();
        var vectors = new Vector3[vecCount];
        for (int i = 0; i < vecCount; i++) vectors[i] = r.ReadVector3();

        int ptCount = r.ReadCompactIndex();
        var points = new Vector3[ptCount];
        for (int i = 0; i < ptCount; i++) points[i] = r.ReadVector3();

        int nodeCount = r.ReadCompactIndex();
        var nodes = new BspNode[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            int start = r.Position;
            var plane = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            r.Position = start + 32;
            int firstVert = r.ReadInt32();
            int surfIdx = r.ReadInt32();
            int back = r.ReadInt32();
            int front = r.ReadInt32();
            r.Position = start + 76;
            byte fZone = r.ReadByte();
            byte bZone = r.ReadByte();
            byte vCount = r.ReadByte();
            byte flags = r.ReadByte();
            r.Position = start + 96;
            int lightMap = r.ReadInt32();
            r.Position = start + 100;
            nodes[i] = new BspNode(plane, firstVert, surfIdx, back, front, fZone, bZone, vCount, flags, lightMap);
        }

        int surfCount = r.ReadCompactIndex();
        var surfaces = new BspSurface[surfCount];
        for (int i = 0; i < surfCount; i++)
        {
            int sa = r.ReadInt32(), sb = r.ReadInt32();
            if (sa != 4 || sb != 1)
                throw new InvalidDataException($"Unexpected FBspSurf header ({sa},{sb}) at surface {i}");
            int matRef = r.ReadCompactIndex();
            uint polyFlags = r.ReadUInt32();
            int basePt = r.ReadInt32();
            int normalVec = r.ReadInt32();
            int texU = r.ReadInt32();
            int texV = r.ReadInt32();
            int brushPoly = r.ReadInt32();
            int actorRef = r.ReadCompactIndex();
            r.Skip(20); // 5 floats planeScale
            surfaces[i] = new BspSurface(matRef, polyFlags, basePt, normalVec, texU, texV, brushPoly, actorRef);
        }

        int vertCount = r.ReadCompactIndex();
        var vertPoints = new int[vertCount];
        for (int i = 0; i < vertCount; i++)
        {
            vertPoints[i] = r.ReadInt32();
            _ = r.ReadInt32(); // iSide
        }

        BspZone[]? zones = null;
        if (r.Remaining >= 8)
        {
            try
            {
                _ = r.ReadInt32(); // NumSharedSides
                int numZones = r.ReadInt32();
                if (numZones == 0)
                {
                    zones = [];
                }
                else if (numZones > 0 && numZones <= 256 && r.Remaining >= numZones * 37)
                {
                    var parsedZones = new BspZone[numZones];
                    for (int i = 0; i < numZones; i++)
                    {
                        int zoneActorRef = r.ReadCompactIndex();
                        ulong connectivity = r.ReadUInt64();
                        ulong visibility = r.ReadUInt64();
                        r.Skip(20);
                        parsedZones[i] = new BspZone(zoneActorRef, connectivity, visibility);
                    }
                    zones = parsedZones;
                }
            }
            catch (InvalidDataException)
            {
                zones = null;
            }
        }

        return new BspModel(modelRef, vectors, points, nodes, surfaces, vertPoints)
        {
            Zones = zones
        };
    }

    /// <summary>Builds Godot-ready render surfaces and solid collision triangles from BSP.</summary>
    public static int FindZoneNumberAt(BspModel? bsp, Vector3 godotPos)
    {
        if (bsp is not { Nodes.Length: > 0 })
            return -1;

        const float metersToUe = 1f / UnrealCoords.UnitToMeters;
        var uePos = new Vector3(
            godotPos.X * metersToUe,
            godotPos.Z * metersToUe,
            godotPos.Y * metersToUe);

        int idx = 0;
        byte leafZone = 0;
        int steps = 0;
        int maxSteps = bsp.Nodes.Length;
        while ((uint)idx < (uint)bsp.Nodes.Length && steps++ < maxSteps)
        {
            var node = bsp.Nodes[idx];
            float dist = node.Plane.X * uePos.X +
                         node.Plane.Y * uePos.Y +
                         node.Plane.Z * uePos.Z -
                         node.Plane.W;
            if (dist >= 0f)
            {
                leafZone = node.BackZone;
                idx = node.Front;
            }
            else
            {
                leafZone = node.FrontZone;
                idx = node.Back;
            }
        }

        return leafZone > 0 ? leafZone : -1;
    }

    public static (List<BspRenderSurface> RenderSurfaces, Vector3[] SolidCollisionTriangles) BuildGeometry(
        BspModel model, Func<int, (int Width, int Height)> getMaterialDimensions) =>
        BuildGeometryCore(model, getMaterialDimensions, fakeBackdropOnly: false);

    /// <summary>Builds render surfaces exclusively for PF_FakeBackdrop (0x80) skybox cutouts.</summary>
    public static List<BspRenderSurface> BuildFakeBackdropGeometry(
        BspModel model, Func<int, (int Width, int Height)> getMaterialDimensions) =>
        BuildGeometryCore(model, getMaterialDimensions, fakeBackdropOnly: true).RenderSurfaces;

    private static (List<BspRenderSurface> RenderSurfaces, Vector3[] SolidCollisionTriangles) BuildGeometryCore(
        BspModel model, Func<int, (int Width, int Height)> getMaterialDimensions, bool fakeBackdropOnly)
    {
        var buckets = new Dictionary<(BspGroupKind Group, int MatRef, uint Flags), (List<Vector3> V, List<Vector3> N, List<Vector2> Uv, List<int> Idx)>();
        var collisionTris = fakeBackdropOnly ? null : new List<Vector3>(model.Nodes.Length * 6);

        Span<Vector3> polygon = stackalloc Vector3[byte.MaxValue];
        foreach (var node in model.Nodes)
        {
            int n = node.VertexCount;
            if (n < 3 || (uint)node.SurfaceIndex >= (uint)model.Surfaces.Length ||
                node.FirstVertex < 0 || node.FirstVertex > model.VertPointIndices.Length - n) continue;
            var surf = model.Surfaces[node.SurfaceIndex];
            uint flags = surf.PolyFlags;

            BspGroupKind group;
            if (fakeBackdropOnly)
            {
                // PF_FakeBackdrop is 0x80u; exclude PF_Portal (0x04000000u).
                if ((flags & 0x80u) == 0 || (flags & 0x04000000u) != 0) continue;
                group = (flags & 8u) != 0 ? BspGroupKind.NonSolid : BspGroupKind.Architecture;
            }
            else
            {
                // Skip portal, zone, fake-backdrop skybox, and invisible-non-solid helper surfaces
                if ((flags & (0x04u | 0x80u | 0x04000000u)) != 0) continue;

                if ((flags & 1u) != 0)
                {
                    if ((flags & 8u) != 0) continue;
                    group = BspGroupKind.InvisibleCollision;
                }
                else
                {
                    group = (flags & 8u) != 0 ? BspGroupKind.NonSolid : BspGroupKind.Architecture;
                }
            }

            var pointIndices = model.VertPointIndices.AsSpan(node.FirstVertex, n);
            Span<Vector3> loop = polygon[..n];
            int vertex = 0;
            foreach (int pointIndex in pointIndices)
            {
                if ((uint)pointIndex >= (uint)model.Points.Length) break;
                loop[vertex++] = UnrealCoords.ToGodotPoint(model.Points[pointIndex]);
            }
            if (vertex != n) continue;

            var polygonNormal = GetClockwiseNormal(loop);
            float areaSquared = polygonNormal.LengthSquared();
            if (!float.IsFinite(areaSquared) || areaSquared == 0) continue;
            var plane = UnrealCoords.ToGodotDirection(new Vector3(node.Plane.X, node.Plane.Y, node.Plane.Z));
            if ((!float.IsFinite(plane.LengthSquared()) || plane.LengthSquared() == 0)
                && (uint)surf.NormalVector < (uint)model.Vectors.Length)
                plane = UnrealCoords.ToGodotDirection(model.Vectors[surf.NormalVector]);
            if (!float.IsFinite(plane.LengthSquared()) || plane.LengthSquared() == 0)
                plane = polygonNormal;
            var faceNormal = Vector3.Normalize(plane);
            if (!float.IsFinite(faceNormal.X)) continue;
            bool flipForCw = Vector3.Dot(polygonNormal, faceNormal) < 0f;

            if (collisionTris is not null && group is BspGroupKind.Architecture or BspGroupKind.InvisibleCollision)
            {
                for (int j = 1; j < n - 1; j++)
                {
                    if (Vector3.Cross(loop[j] - loop[0], loop[j + 1] - loop[0]).LengthSquared() == 0) continue;
                    collisionTris.Add(loop[0]);
                    collisionTris.Add(loop[flipForCw ? j + 1 : j]);
                    collisionTris.Add(loop[flipForCw ? j : j + 1]);
                }
            }

            if (!fakeBackdropOnly && group == BspGroupKind.InvisibleCollision) continue;

            var (w, h) = getMaterialDimensions(surf.MaterialRef);
            float invW = w > 0 ? 1f / w : 1f / 256f;
            float invH = h > 0 ? 1f / h : 1f / 256f;

            var basePt = (uint)surf.BasePoint < (uint)model.Points.Length ? model.Points[surf.BasePoint] : Vector3.Zero;
            var uAxis = (uint)surf.TextureU < (uint)model.Vectors.Length ? model.Vectors[surf.TextureU] : Vector3.UnitX;
            var vAxis = (uint)surf.TextureV < (uint)model.Vectors.Length ? model.Vectors[surf.TextureV] : Vector3.UnitY;

            var key = (group, surf.MaterialRef, flags);
            if (!buckets.TryGetValue(key, out var b))
            {
                b = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<int>());
                buckets[key] = b;
            }

            int first = b.V.Count;
            for (int j = 0; j < n; j++)
            {
                var pt = model.Points[model.VertPointIndices[node.FirstVertex + j]];
                var delta = pt - basePt;
                float u = Vector3.Dot(delta, uAxis) * invW;
                float v = Vector3.Dot(delta, vAxis) * invH;
                b.V.Add(loop[j]);
                b.N.Add(faceNormal);
                b.Uv.Add(new Vector2(float.IsFinite(u) ? u : 0f, float.IsFinite(v) ? v : 0f));
            }
            for (int j = 1; j < n - 1; j++)
            {
                if (Vector3.Cross(loop[j] - loop[0], loop[j + 1] - loop[0]).LengthSquared() == 0) continue;
                b.Idx.Add(first);
                if (flipForCw)
                {
                    b.Idx.Add(first + j + 1);
                    b.Idx.Add(first + j);
                }
                else
                {
                    b.Idx.Add(first + j);
                    b.Idx.Add(first + j + 1);
                }
            }
        }

        var renderSurfaces = new List<BspRenderSurface>(buckets.Count);
        foreach (var ((group, matRef, flags), b) in buckets)
        {
            if (b.Idx.Count == 0) continue;
            renderSurfaces.Add(new BspRenderSurface(group, matRef, flags, b.V.ToArray(), b.N.ToArray(), b.Uv.ToArray(), b.Idx.ToArray()));
        }

        return (renderSurfaces, collisionTris is not null ? collisionTris.ToArray() : []);
    }

    private static Vector3 GetClockwiseNormal(ReadOnlySpan<Vector3> polygon)
    {
        // Newell's normal with reversed edge order for clockwise front faces.
        var normal = Vector3.Zero;
        var origin = polygon[0];
        var previous = polygon[^1] - origin;
        foreach (var point in polygon)
        {
            var current = point - origin;
            normal += Vector3.Cross(current, previous);
            previous = current;
        }
        return normal;
    }
}
