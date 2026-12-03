namespace DeepSea.Packages;

/// <summary>Source assets for a skinned first-person rig in the installed game data.</summary>
public sealed record NativeFirstPersonRig(
    SkeletalMeshData Mesh,
    HavokLocalRig Rig,
    IReadOnlyDictionary<string, SecurityBotSocket> Sockets,
    IReadOnlyList<int> MaterialOverrideRefs)
{
    internal static PackageObjectReference? ResolvePlayerHands(UnrealPackage package, ClassDefaultsReader defaults,
        out ActorPropertyMetadata? actor)
    {
        const string handsClass = "FirstPersonHands.PlayerHands";
        var export = package.Exports.FirstOrDefault(e => e.ClassIndex == 0 &&
            package.GetFullName(e.Index).Equals(handsClass, StringComparison.OrdinalIgnoreCase));
        int classRef = export?.Index ?? package.Imports.FirstOrDefault(i =>
            i.ClassName.Equals("Class", StringComparison.OrdinalIgnoreCase) &&
            package.GetFullName(i.Index).Equals(handsClass, StringComparison.OrdinalIgnoreCase))?.Index ?? 0;
        actor = classRef != 0 ? defaults.ResolveClass(package, classRef) : null;
        return actor is not null ? defaults.ResolveExport(actor.SkeletalMesh, package) : null;
    }

    internal static NativeFirstPersonRig? TryRead(PackageObjectReference source,
        IReadOnlyList<int> materialOverrides, Func<UnrealPackage, int, int> loadMaterial)
    {
        var rig = HavokRootMotionReader.ReadLocalRig(source.Package, source.Index);
        if (rig is null || SkeletalMeshReader.TryRead(source.Package, source.Index, rig.Bones.Count) is not { Skin: not null } mesh)
            return null;

        mesh = mesh with
        {
            Sections = mesh.Sections.Select(section => section with
                { MaterialRef = loadMaterial(source.Package, section.MaterialRef) }).ToArray()
        };
        return new(mesh, rig, SecurityBotSocket.Read(source.Package, source.Index), materialOverrides);
    }
}
