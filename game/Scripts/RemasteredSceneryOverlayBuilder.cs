using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal static class RemasteredSceneryOverlayBuilder
{
    private sealed record MeshVariant(ArrayMesh Mesh, IReadOnlyList<int> Skins, bool CastsShadow);

    internal static (int Static, int Skeletal) Attach(Node3D levelRoot, RemasteredSceneryOverlay? overlay,
        SkyZoneInfoData? skyZone, SubViewport? skyViewport)
    {
        if (overlay is null || (overlay.StaticInstances.Count == 0 && overlay.SkeletalInstances.Count == 0))
            return default;

        // Export indices are local to the Remastered package, including material and texture keys.
        var materials = new GodotMaterialFactory();
        Node3D? root = null, skyRoot = null;
        int statics = AddInstances(overlay.StaticInstances, (meshRef, skins, inSky) =>
        {
            var data = overlay.StaticMeshes[meshRef];
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, skins, inSky,
                data.Sections.Select(s => (s.MaterialIndex, s.MaterialRef, s.FirstIndex, s.TriangleCount)));
        });
        int skeletals = AddInstances(overlay.SkeletalInstances, (meshRef, skins, inSky) =>
        {
            var data = overlay.SkeletalMeshes[meshRef];
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, skins, inSky,
                data.Sections.Select(s => (s.MaterialIndex, s.MaterialRef, s.FirstIndex, s.TriangleCount)));
        });
        if (root is not null)
            levelRoot.AddChild(root);
        if (skyRoot is not null && skyZone is not null && overlay.SkyZonePosition is { } sourceOrigin)
        {
            // Sky geometry is authored relative to each edition's sky camera.
            skyRoot.Position = ToGodot(skyZone.Position - sourceOrigin);
            skyViewport!.AddChild(skyRoot);
        }
        return (statics, skeletals);

        int AddInstances(IReadOnlyList<RemasteredSceneryPlacement> placements,
            Func<int, IReadOnlyList<int>, bool, MeshVariant> buildMesh)
        {
            int count = 0;
            foreach (var group in placements.GroupBy(p => (p.MeshRef,
                         InSky: skyViewport is not null && skyZone is not null &&
                             SkyZoneRenderer.IsSkyZonePosition(p.Position, overlay.SkyZonePosition))))
            {
                var variants = new List<MeshVariant>();
                foreach (var placement in group)
                {
                    var basis = new Basis(ToGodot(placement.BasisX), ToGodot(placement.BasisY), ToGodot(placement.BasisZ));
                    var transform = new Transform3D(basis, ToGodot(placement.Position));
                    if (!transform.IsFinite() || basis.Determinant() == 0f)
                        continue;

                    var skins = placement.MaterialOverrideRefs;
                    var variant = variants.Find(v => v.Skins.SequenceEqual(skins));
                    if (variant is null)
                    {
                        variant = buildMesh(group.Key.MeshRef, skins, group.Key.InSky);
                        variants.Add(variant);
                    }
                    if (variant.Mesh.GetSurfaceCount() == 0)
                        continue;

                    var target = group.Key.InSky ? skyRoot ??= new Node3D { Name = "RemasteredSceneryOverlay" }
                        : root ??= new Node3D { Name = "RemasteredSceneryOverlay" };
                    target.AddChild(new MeshInstance3D
                    {
                        Name = placement.ActorName,
                        Transform = transform,
                        Layers = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(placement.SpecialLitChannel),
                        Mesh = variant.Mesh,
                        CastShadow = variant.CastsShadow ? GeometryInstance3D.ShadowCastingSetting.On
                            : GeometryInstance3D.ShadowCastingSetting.Off
                    });
                    count++;
                }
            }
            return count;
        }

        MeshVariant BuildMesh(System.Numerics.Vector3[] positions, System.Numerics.Vector3[] normals,
            System.Numerics.Vector2[] uvs, int[] indices, IReadOnlyList<int> skins, bool inSky,
            IEnumerable<(int Slot, int MaterialRef, int Start, int Triangles)> sections)
        {
            var mesh = new ArrayMesh();
            bool partialSkyPatch = inSky && SkyZoneRenderer.IsPartialSkyPatch(positions);
            bool castsShadow = false;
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
                // Use the portal renderer's dome and cloud materials in its independent world.
                // Other surfaces (including modulating decals) keep their authored blend mode.
                var surfaceMaterial = inSky && material?.BlendMode is MaterialBlendMode.Opaque or
                    MaterialBlendMode.Transparent or MaterialBlendMode.Translucent
                    ? SkyZoneRenderer.BuildSkyMaterial(materialRef, overlay, skyZone!, partialSkyPatch, materials)
                    : materials.GetOrCreate(materialRef, overlay);
                mesh.SurfaceSetMaterial(surface, surfaceMaterial);
                if (material is null || (material.ShaderKind is not (MaterialShaderKind.LightBeam or MaterialShaderKind.Fluid) &&
                    material.BlendMode is not (MaterialBlendMode.Translucent or MaterialBlendMode.Additive)))
                    castsShadow = true;
            }
            return new MeshVariant(mesh, skins, castsShadow && !inSky);
        }
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 vector) => new(vector.X, vector.Y, vector.Z);
}
