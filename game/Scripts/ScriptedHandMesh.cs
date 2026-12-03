using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class ScriptedHandMesh(BsmLevelData level, GodotLevelBuilder.BuiltLevel rendered)
{
    private static readonly Basis ToCamera = new(Vector3.Forward, Vector3.Up, Vector3.Right);
    public MeshInstance3D? Instantiate(ScriptedHandAttachment attachment, bool procedural)
    {
        if (attachment.AttachmentClassRef is not int id ||
            !level.ScriptedHandAttachmentVisuals.TryGetValue(id, out var visual)) return null;

        ArrayMesh? mesh = visual.SkeletalMeshRef != 0
            ? rendered.SharedSkeletalMeshes.GetValueOrDefault(visual.SkeletalMeshRef)
            : rendered.SharedStaticMeshes.GetValueOrDefault(visual.StaticMeshRef);
        if (mesh is null || mesh.GetSurfaceCount() == 0) return null;

        var instance = new MeshInstance3D
        {
            Name = "AttachmentProp",
            Mesh = mesh,
            Basis = procedural ? ToCamera : Basis.Identity,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        IEnumerable<int> slots = visual.SkeletalMeshRef != 0
            ? level.SkeletalMeshes[visual.SkeletalMeshRef].Sections.Select(section => section.MaterialIndex)
            : level.StaticMeshes[visual.StaticMeshRef].Sections.Where(section =>
                !level.Materials.TryGetValue(section.MaterialRef, out var material) ||
                !GodotMaterialFactory.IsHiddenEditorMaterial(material)).Select(section => section.MaterialIndex);
        int surface = 0;
        foreach (int slot in slots)
        {
            if (surface >= mesh.GetSurfaceCount()) break;
            int material = (uint)slot < (uint)visual.MaterialOverrideRefs.Count ? visual.MaterialOverrideRefs[slot] : 0;
            if (material != 0)
                instance.SetSurfaceOverrideMaterial(surface, rendered.MaterialFactory.GetOrCreate(material, level));
            surface++;
        }
        return instance;
    }
}
