using System.Numerics;

namespace DeepSea.Packages;

/// <summary>Collision switches of a placed volume, with the Engine.BlockingVolume class defaults.</summary>
public sealed record BlockingVolumeFlags(
    bool CollideActors = true,
    bool BlockPlayers = true,
    bool BlockNonZeroExtentTraces = true,
    bool BlockZeroExtentTraces = false);

/// <summary>An invisible brush collision actor. Triangles are in runtime world space.</summary>
public sealed record LevelBlockingVolume(
    int ExportRef, string Name, Vector3[] Triangles, BlockingVolumeFlags Flags);

public static class BlockingVolumeReader
{
    public static LevelBlockingVolume? Read(UnrealPackage pkg, ExportEntry exp, PropertyBag props)
    {
        int brushRef = props.GetObjectRef("Brush", 0);
        if (brushRef <= 0) return null;
        var offset = (props.GetVector3("Location") ?? Vector3.Zero) - (props.GetVector3("PrePivot") ?? Vector3.Zero);
        var triangles = Triangulate(BspModelReader.ReadBspModel(pkg, brushRef), offset);
        if (triangles.Length == 0) return null;
        return new(exp.Index, exp.Name, triangles, new(
            props.GetBool("bCollideActors", true),
            props.GetBool("bBlockPlayers", true),
            props.GetBool("bBlockNonZeroExtentTraces", true),
            props.GetBool("bBlockZeroExtentTraces", false)));
    }

    /// <summary>Fans every brush polygon into triangles. Winding is kept as authored.</summary>
    public static Vector3[] Triangulate(BspModel model, Vector3 offset)
    {
        var triangles = new List<Vector3>();
        foreach (var node in model.Nodes)
        {
            int count = node.VertexCount;
            if (count < 3 || node.FirstVertex < 0 || node.FirstVertex > model.VertPointIndices.Length - count) continue;
            var loop = model.VertPointIndices.AsSpan(node.FirstVertex, count).ToArray();
            if (loop.Any(i => (uint)i >= (uint)model.Points.Length)) continue;
            for (int i = 2; i < count; i++)
                foreach (int index in (ReadOnlySpan<int>)[loop[0], loop[i - 1], loop[i]])
                    triangles.Add(UnrealCoords.ToGodotPoint(model.Points[index] + offset));
        }
        return triangles.ToArray();
    }
}
