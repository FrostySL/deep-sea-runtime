using System.Numerics;

namespace DeepSea.Packages;

/// <summary>Static and skeletal vertices share a position followed by the tangent frame.</summary>
internal readonly struct MeshVertexLayout(ushort packageVersion)
{
    private readonly int _axisSize = packageVersion >= 142 ? 12 : 4;

    // Skeletal vertices also carry one UV pair, followed by their bone influence data.
    public int StaticStride => 12 + 3 * _axisSize;
    public int SkinOffset => StaticStride + 8;
    public int RigidStride => SkinOffset + 1;
    public int SoftStride => SkinOffset + 8;

    public Vector3 ReadNormal(ref UnrealReader reader)
    {
        reader.Skip(2 * _axisSize); // tangent X and tangent Y
        if (_axisSize == 12)
            return UnrealCoords.ToGodotDirection(reader.ReadVector3());

        uint packed = reader.ReadUInt32();
        return UnrealCoords.ToGodotDirection(new Vector3(
            ((packed & 0xFF) - 127.5f) / 127.5f,
            (((packed >> 8) & 0xFF) - 127.5f) / 127.5f,
            (((packed >> 16) & 0xFF) - 127.5f) / 127.5f));
    }
}
