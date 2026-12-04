namespace DeepSea.Packages;

/// <summary>Authored death physics for a pawn class referenced by a map's scripted AI spawns.</summary>
public sealed class AiRagdollBinding
{
    private readonly Lazy<HavokRagdollRig?> _rig;
    private readonly Lazy<SkeletalMeshData?> _mesh;

    private AiRagdollBinding(PackageObjectReference source, SkeletalMeshData? geometry, PropertyBag pawnDefaults)
    {
        _rig = new(() => HavokRootMotionReader.ReadRagdollRig(source.Package, source.Index));
        _mesh = new(() => ReadSkinnedMesh(source, geometry));
        DeadRagdollMotorsEaseOutTime = ReadFloat(pawnDefaults, "DeadRagdollMotorsEaseOutTime");
    }

    public HavokRagdollRig? Rig => _rig.Value;

    /// <summary>A skinned mesh with level material references for use when the active rig has no skin.</summary>
    public SkeletalMeshData? Mesh => _mesh.Value;

    public float? DeadRagdollMotorsEaseOutTime { get; }

    private SkeletalMeshData? ReadSkinnedMesh(PackageObjectReference source, SkeletalMeshData? geometry)
    {
        if (geometry is null || Rig is not { } rig ||
            SkeletalMeshReader.TryRead(source.Package, source.Index, rig.AnimationRig.Bones.Count)?.Skin is not { } skin)
            return null;

        return geometry with { Skin = skin };
    }

    private static float? ReadFloat(PropertyBag properties, string name)
    {
        float value = properties.GetFloat(name, float.NaN);
        return float.IsFinite(value) ? value : null;
    }

    internal static IReadOnlyDictionary<string, AiRagdollBinding> Read(UnrealPackage map, ScriptGraphData scripts,
        ClassDefaultsReader defaults, Func<PackageObjectReference, IEnumerable<PackageObjectReference>> archetypeMeshes,
        Func<PackageObjectReference, SkeletalMeshData?> loadGeometry)
    {
        var bindings = new Dictionary<string, AiRagdollBinding>(StringComparer.OrdinalIgnoreCase);
        var pawnRefs = scripts.Nodes.Where(node => node.ClassName.Equals("ActionSpawnAI", StringComparison.OrdinalIgnoreCase))
            .Select(node => node.Properties.GetValueOrDefault("AITypeToSpawn")).OfType<int>().Distinct();
        foreach (int pawnRef in pawnRefs)
        {
            if (defaults.ResolveExport(new(map, pawnRef), map) is not { } pawn ||
                pawn.Package.GetExport(pawn.Index) is not { ClassIndex: 0 }) continue;

            var metadata = defaults.ResolveClass(pawn.Package, pawn.Index);
            if (!metadata.Properties.GetBool("bShouldGoRagdollOnDeath")) continue;

            // Use an authored pawn mesh first. Otherwise use the map's prioritized archetypes for this class.
            var source = ResolveMesh(metadata.SkeletalMesh) ?? archetypeMeshes(pawn).Select(ResolveMesh)
                .FirstOrDefault(candidate => candidate.HasValue);
            if (source is { } mesh)
                bindings.TryAdd(map.GetFullName(pawnRef), new(mesh, loadGeometry(mesh), metadata.Properties));
        }
        return bindings;

        PackageObjectReference? ResolveMesh(PackageObjectReference reference) =>
            defaults.ResolveExport(reference, map) is { } mesh && mesh.Package.GetExport(mesh.Index) is { } export &&
            mesh.Package.GetClassName(export).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase) ? mesh : null;
    }
}
