using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal static class RemasteredSceneryOverlayBuilder
{
    private sealed record MeshVariant(ArrayMesh Mesh, IReadOnlyList<int> Skins, bool CastsShadow, Aabb BaseAabb);

    internal static (int Static, int Skeletal, RemasteredSceneryAnimator? Animator) Attach(
        Node3D levelRoot, RemasteredSceneryOverlay? overlay, SkyZoneInfoData? skyZone, SubViewport? skyViewport)
    {
        if (overlay is null || (overlay.StaticInstances.Count == 0 && overlay.SkeletalInstances.Count == 0))
            return default;

        // Export indices are local to the Remastered package, including material and texture keys.
        var materials = new GodotMaterialFactory();
        var animator = new RemasteredSceneryAnimator();
        var clipAabbCache = new Dictionary<(HavokLocalClip Clip, Aabb BaseAabb), Aabb>();
        Node3D? root = null, skyRoot = null;
        int statics = AddInstances(overlay.StaticInstances, animated: false, (meshRef, skins, inSky) =>
        {
            var data = overlay.StaticMeshes[meshRef];
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, null, skins, inSky,
                data.Sections.Select(s => (s.MaterialIndex, s.MaterialRef, s.FirstIndex, s.TriangleCount)));
        });
        int skeletals = AddInstances(overlay.SkeletalInstances, animated: true, (meshRef, skins, inSky) =>
        {
            var data = overlay.SkeletalMeshes[meshRef];
            var skinData = overlay.SkeletalRigs.ContainsKey(meshRef) ? data.Skin : null;
            return BuildMesh(data.Positions, data.Normals, data.Uvs, data.Indices, skinData, skins, inSky,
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
        return (statics, skeletals, animator.AnimatedCount > 0 ? animator : null);

        int AddInstances(IReadOnlyList<RemasteredSceneryPlacement> placements, bool animated,
            Func<int, IReadOnlyList<int>, bool, MeshVariant> buildMesh)
        {
            int count = 0;
            foreach (var group in placements.GroupBy(p => (p.MeshRef,
                         InSky: skyViewport is not null && skyZone is not null &&
                             SkyZoneRenderer.IsSkyZonePosition(p.Position, overlay.SkyZonePosition))))
            {
                var variants = new List<MeshVariant>();
                HavokLocalRig? rig = animated && overlay.SkeletalRigs.TryGetValue(group.Key.MeshRef, out var foundRig) &&
                    overlay.SkeletalMeshes[group.Key.MeshRef].Skin is not null
                    ? foundRig : null;
                Skin? sharedSkin = null;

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
                    uint layers = Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(placement.SpecialLitChannel);
                    var shadow = variant.CastsShadow ? GeometryInstance3D.ShadowCastingSetting.On
                        : GeometryInstance3D.ShadowCastingSetting.Off;

                    if (rig is not null && TryResolveOverlayClip(rig, placement.DefaultAnimation, out var clip))
                    {
                        var skeleton = BuildSkeleton(placement.ActorName, transform, rig, ref sharedSkin);
                        var cacheKey = (clip, variant.BaseAabb);
                        if (!clipAabbCache.TryGetValue(cacheKey, out var customAabb))
                            clipAabbCache[cacheKey] = customAabb =
                                RemasteredSceneryAnimator.ComputeClipLocalAabb(clip, rig.Bones, variant.BaseAabb);

                        var meshNode = new MeshInstance3D
                        {
                            Name = "SkinnedMesh",
                            Layers = layers,
                            Mesh = variant.Mesh,
                            Skin = sharedSkin,
                            Skeleton = new NodePath(".."),
                            CastShadow = shadow,
                            CustomAabb = customAabb,
                            ExtraCullMargin = 2.0f
                        };
                        skeleton.AddChild(meshNode);
                        target.AddChild(skeleton);

                        float phase = RemasteredSceneryAnimator.ComputeDeterministicPhaseSeconds(
                            placement.Position, placement.ActorName, clip.DurationSeconds);
                        animator.Register(skeleton, rig, clip, phase);
                    }
                    else
                    {
                        target.AddChild(new MeshInstance3D
                        {
                            Name = placement.ActorName,
                            Transform = transform,
                            Layers = layers,
                            Mesh = variant.Mesh,
                            CastShadow = shadow
                        });
                    }
                    count++;
                }
            }
            return count;
        }

        MeshVariant BuildMesh(System.Numerics.Vector3[] positions, System.Numerics.Vector3[] normals,
            System.Numerics.Vector2[] uvs, int[] indices, SkeletalMeshSkinData? skinData, IReadOnlyList<int> skins, bool inSky,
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
            if (skinData is not null)
            {
                arrays[(int)Mesh.ArrayType.Bones] = skinData.BoneIndices;
                arrays[(int)Mesh.ArrayType.Weights] = skinData.Weights;
            }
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
            var baseAabb = mesh.GetSurfaceCount() > 0 ? mesh.GetAabb() : default;
            return new MeshVariant(mesh, skins, castsShadow && !inSky, baseAabb);
        }
    }

    private static bool TryResolveOverlayClip(HavokLocalRig rig, string? defaultAnimation, out HavokLocalClip clip)
    {
        clip = null!;
        var clipInfo = NativeAnimationResolver.ResolveNamedClip(rig.Clips, defaultAnimation, allowPartial: false) ??
            NativeAnimationResolver.ResolveInitialSetpieceClip(rig.Clips, defaultAnimation, null, isAmbient: true);
        return clipInfo is not null && rig.TryReadClip(clipInfo.Name, out clip!);
    }

    private static Skeleton3D BuildSkeleton(string name, Transform3D transform, HavokLocalRig rig, ref Skin? sharedSkin)
    {
        var skeleton = new Skeleton3D { Name = name, Transform = transform };
        int boneCount = rig.Bones.Count;
        for (int i = 0; i < boneCount; i++)
            skeleton.AddBone(rig.Bones[i].Name);
        for (int i = 0; i < boneCount; i++)
        {
            var bone = rig.Bones[i];
            var pose = bone.ReferencePose;
            skeleton.SetBoneParent(i, bone.ParentIndex);
            var rot = new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W);
            skeleton.SetBoneRest(i, new Transform3D(new Basis(rot) * Basis.FromScale(ToGodot(pose.Scale)), ToGodot(pose.PositionMeters)));
        }
        skeleton.ResetBonePoses();
        if (sharedSkin is null)
        {
            sharedSkin = new Skin();
            for (int i = 0; i < boneCount; i++)
                sharedSkin.AddBind(i, skeleton.GetBoneGlobalRest(i).AffineInverse());
        }
        return skeleton;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 vector) => new(vector.X, vector.Y, vector.Z);
}
