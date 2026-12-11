using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal static class RemasteredSceneryOverlayBuilder
{
    internal static (int Static, int Skeletal) Attach(Node3D levelRoot, RemasteredSceneryOverlay? overlay)
    {
        if (overlay is null || (overlay.StaticInstances.Count == 0 && overlay.SkeletalInstances.Count == 0))
            return default;

        // Export indices are local to the Remastered package, including material and texture keys.
        var materials = new GodotMaterialFactory();
        Node3D? root = null;
        int statics = AddInstances(overlay.StaticInstances, (meshRef, skins) =>
        {
            var data = overlay.StaticMeshes[meshRef];
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, skins,
                data.Sections.Select(s => (s.MaterialIndex, s.MaterialRef, s.FirstIndex, s.TriangleCount)));
        });
        int skeletals = AddInstances(overlay.SkeletalInstances, (meshRef, skins) =>
        {
            var data = overlay.SkeletalMeshes[meshRef];
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, skins,
                data.Sections.Select(s => (s.MaterialIndex, s.MaterialRef, s.FirstIndex, s.TriangleCount)));
        });
        if (root is not null)
            levelRoot.AddChild(root);
        return (statics, skeletals);

        int AddInstances(IReadOnlyList<RemasteredSceneryPlacement> placements,
            Func<int, IReadOnlyList<int>, ArrayMesh> buildMesh)
        {
            int count = 0;
            foreach (var group in placements.GroupBy(p => p.MeshRef))
            {
                var variants = new List<(IReadOnlyList<int> Skins, ArrayMesh Mesh)>();
                foreach (var placement in group)
                {
                    var basis = new Basis(ToGodot(placement.BasisX), ToGodot(placement.BasisY), ToGodot(placement.BasisZ));
                    var transform = new Transform3D(basis, ToGodot(placement.Position));
                    if (!transform.IsFinite() || basis.Determinant() == 0f)
                        continue;

                    var skins = placement.MaterialOverrideRefs;
                    var mesh = variants.Find(v => v.Skins.SequenceEqual(skins)).Mesh;
                    if (mesh is null)
                    {
                        mesh = buildMesh(group.Key, skins);
                        variants.Add((skins, mesh));
                    }
                    if (mesh.GetSurfaceCount() == 0)
                        continue;

                    root ??= new Node3D { Name = "RemasteredSceneryOverlay" };
                    root.AddChild(new MeshInstance3D
                    {
                        Name = placement.ActorName,
                        Transform = transform,
                        Layers = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(placement.SpecialLitChannel),
                        Mesh = mesh
                    });
                    count++;
                }
            }
            return count;
        }

        ArrayMesh BuildMesh(System.Numerics.Vector3[] positions, System.Numerics.Vector3[] normals,
            System.Numerics.Vector2[] uvs, int[] indices, IReadOnlyList<int> skins,
            IEnumerable<(int Slot, int MaterialRef, int Start, int Triangles)> sections)
        {
            var mesh = new ArrayMesh();
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Array.ConvertAll(positions, ToGodot);
            arrays[(int)Mesh.ArrayType.Normal] = Array.ConvertAll(normals, ToGodot);
            arrays[(int)Mesh.ArrayType.TexUV] = Array.ConvertAll(uvs, uv => new Vector2(uv.X, uv.Y));
            foreach (var section in sections)
            {
                int materialRef = (uint)section.Slot < (uint)skins.Count && skins[section.Slot] > 0
                    ? skins[section.Slot] : section.MaterialRef;
                if (overlay.Materials.TryGetValue(materialRef, out var material) && GodotMaterialFactory.IsHiddenEditorMaterial(material))
                    continue;

                var surfaceIndices = indices.AsSpan(section.Start, section.Triangles * 3).ToArray();
                if (Array.Exists(surfaceIndices, i => (uint)i >= (uint)positions.Length))
                    continue;
                arrays[(int)Mesh.ArrayType.Index] = surfaceIndices;
                int surface = mesh.GetSurfaceCount();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetMaterial(surface, materials.GetOrCreate(materialRef, overlay));
            }
            return mesh;
        }
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 vector) => new(vector.X, vector.Y, vector.Z);
}
