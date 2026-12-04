using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Skins an installed skeletal mesh to the animation skeleton driven by a ragdoll.</summary>
internal sealed class NativeRagdollSkin
{
    public Node3D Root { get; }
    public Skeleton3D Skeleton { get; }

    private NativeRagdollSkin(HavokLocalRig rig, ArrayMesh mesh)
    {
        Root = new Node3D { Name = "NativeRagdollSkin" };
        Skeleton = new Skeleton3D { Name = "RagdollSkeleton" };
        Root.AddChild(Skeleton);
        foreach (var bone in rig.Bones)
            Skeleton.AddBone(bone.Name);
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var bone = rig.Bones[i];
            var pose = bone.ReferencePose;
            var rotation = new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W);
            var basis = new Basis(rotation) * Basis.FromScale(ToGodot(pose.Scale));
            Skeleton.SetBoneParent(i, bone.ParentIndex);
            Skeleton.SetBoneRest(i, new Transform3D(basis, ToGodot(pose.PositionMeters)));
        }
        Skeleton.ResetBonePoses();

        var skin = new Skin();
        for (int i = 0; i < rig.Bones.Count; i++)
            skin.AddBind(i, Skeleton.GetBoneGlobalRest(i).AffineInverse());

        var skinnedMesh = new MeshInstance3D
        {
            Name = "RagdollMesh",
            Mesh = mesh,
            Skin = skin,
            Skeleton = new NodePath("..")
        };
        Skeleton.AddChild(skinnedMesh);
    }

    public static NativeRagdollSkin? TryCreate(HavokLocalRig rig, SkeletalMeshData mesh,
        BsmLevelData level, GodotMaterialFactory materials)
    {
        if (mesh.Skin is not { } skin || mesh.Sections.Length == 0) return null;

        var arrayMesh = new ArrayMesh { ResourceName = mesh.Name };
        var vertices = mesh.Positions.Select(ToGodot).ToArray();
        var normals = mesh.Normals.Select(ToGodot).ToArray();
        var uvs = mesh.Uvs.Select(uv => new Vector2(uv.X, uv.Y)).ToArray();
        foreach (var section in mesh.Sections)
        {
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Godot.Mesh.ArrayType.Max);
            arrays[(int)Godot.Mesh.ArrayType.Vertex] = vertices;
            arrays[(int)Godot.Mesh.ArrayType.Normal] = normals;
            arrays[(int)Godot.Mesh.ArrayType.TexUV] = uvs;
            arrays[(int)Godot.Mesh.ArrayType.Bones] = skin.BoneIndices;
            arrays[(int)Godot.Mesh.ArrayType.Weights] = skin.Weights;
            arrays[(int)Godot.Mesh.ArrayType.Index] =
                mesh.Indices.AsSpan(section.FirstIndex, section.TriangleCount * 3).ToArray();
            arrayMesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);
            arrayMesh.SurfaceSetMaterial(arrayMesh.GetSurfaceCount() - 1,
                materials.GetOrCreate(section.MaterialRef, level));
        }

        return new NativeRagdollSkin(rig, arrayMesh);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
