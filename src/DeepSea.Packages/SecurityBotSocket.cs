using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeepSea.Packages;

public sealed record SecurityBotSocket(string Bone, Vector3 Origin, Vector3 AxisX, Vector3 AxisY, Vector3 AxisZ)
{
    private static readonly ConditionalWeakTable<UnrealPackage, ConcurrentDictionary<int, IReadOnlyDictionary<string, SecurityBotSocket>>>
        SocketCache = new();

    public static IReadOnlyDictionary<string, SecurityBotSocket> Read(UnrealPackage package, int meshRef)
    {
        ArgumentNullException.ThrowIfNull(package);
        return SocketCache.GetOrCreateValue(package).GetOrAdd(meshRef, id => ReadUncached(package, id));
    }

    private static IReadOnlyDictionary<string, SecurityBotSocket> ReadUncached(UnrealPackage package, int meshRef)
    {
        var sockets = new Dictionary<string, SecurityBotSocket>(StringComparer.OrdinalIgnoreCase);
        if (package.GetExport(meshRef) is not { } mesh || package.GetClassName(mesh) != "SkeletalMesh") return sockets;
        try
        {
            PropertyReader.ReadObjectProperties(package, mesh, out int start);
            // The socket arrays precede LOD0. A bounded read avoids copying the vertex streams.
            int length = Math.Min(mesh.SerialSize - start, 64 * 1024);
            if (start == 0 || length < 49) return sockets;
            var reader = new UnrealReader(package.ReadVirtual(mesh.SerialOffset + start, length));
            reader.Skip(41); // FBox and FSphere.
            if (reader.ReadInt32() != 4 || reader.ReadInt32() != 5) return sockets;
            int materials = reader.ReadCompactIndex();
            if (materials is < 0 or > 64) return sockets;
            for (int i = 0; i < materials; i++) reader.ReadCompactIndex();
            reader.Skip(52); // Scale (12), Origin (12), RotOrigin (12) + 4 mesh header scalars (16).
            int boneCount = reader.ReadCompactIndex();
            if (boneCount < 0 || boneCount > 512 || boneCount > reader.Remaining / 61) return sockets;
            for (int i = 0; i < boneCount; i++)
            {
                reader.ReadFName(package.Names);
                reader.Skip(56); // Flags (4), VJointPos (44), NumChildren (4), ParentIndex (4).
            }
            _ = reader.ReadInt32(); // SkeletalDepth.
            if (reader.ReadCompactIndex() != 0) return sockets;
            int count = reader.ReadCompactIndex();
            if (count < 1 || count > reader.Remaining / (2 * 5 + 48)) return sockets;
            var names = ReadNames(ref reader);
            if (reader.ReadCompactIndex() != count) return sockets;
            var bones = ReadNames(ref reader);
            if (reader.ReadCompactIndex() != count) return sockets;
            for (int i = 0; i < count; i++)
            {
                var location = UnrealCoords.ToGodotPoint(reader.ReadVector3());
                var x = UnrealCoords.ToGodotDirection(reader.ReadVector3());
                var y = UnrealCoords.ToGodotDirection(reader.ReadVector3());
                var z = UnrealCoords.ToGodotDirection(reader.ReadVector3());
                float determinant = Vector3.Dot(Vector3.Cross(x, y), z);
                if (!float.IsFinite(location.LengthSquared()) || !float.IsFinite(determinant) || Math.Abs(determinant) < 1e-5f ||
                    !sockets.TryAdd(names[i], new(bones[i], location, x, z, y))) throw new InvalidDataException("Invalid mesh socket.");
            }
            if (reader.ReadCompactIndex() is < 1 or > 32 || reader.ReadInt32() != 4 || reader.ReadInt32() != 3)
                sockets.Clear();

            string[] ReadNames(ref UnrealReader data)
            {
                var entries = new string[count];
                for (int i = 0; i < count; i++)
                {
                    entries[i] = data.ReadFName(package.Names);
                    if (entries[i] == "None") throw new InvalidDataException("Missing socket or bone name.");
                }
                return entries;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException)
        {
            sockets.Clear();
        }
        return sockets;
    }
}
