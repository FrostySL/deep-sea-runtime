namespace DeepSea.Packages;

public sealed record SecurityCameraBot(string PawnClass, string Label, int MeshRef, float AirSpeed,
    float AttackRange, float AttackHeight, float CollisionRadius, float CollisionHeight)
{
    public IReadOnlyList<SecurityBotLamp> Lamps { get; init; } = [];
    public IReadOnlyDictionary<string, SecurityBotSocket> Sockets { get; init; } = new Dictionary<string, SecurityBotSocket>();
    public string MeshName { get; init; } = "";
    public SecurityBotGun? Gun { get; init; }
    public SecurityBotMuzzle? Muzzle { get; init; }

    internal static Dictionary<int, SecurityCameraBot> Read(UnrealPackage map, ClassDefaultsReader defaults,
        IReadOnlyList<ActorPlacementMetadata> placements, Func<PackageObjectReference?, int> loadMesh,
        Func<UnrealPackage, int, int> loadMaterial)
    {
        var bots = new Dictionary<int, SecurityCameraBot>();
        var byPawn = new Dictionary<PackageObjectReference, SecurityCameraBot>();
        foreach (var actor in placements)
        {
            var spawner = actor.EffectiveProperties.Properties;
            if (ScriptedSequenceReader.ReadCleanName(spawner, "SpawnedCameraLabel") is null ||
                spawner.GetObjectRef("Spotlight") <= 0 || !spawner.GetBool("StartHackedByPlayer")) continue;
            if (ClassProperty(actor.EffectiveProperties, "CameraType") is not { } camera) continue;
            var cameraDefaults = defaults.ResolveClass(camera.Package, camera.Index);
            if (ClassProperty(cameraDefaults, "SecurityBotClass") is not { } pawn) continue;
            if (byPawn.TryGetValue(pawn, out var cached))
            {
                bots.Add(actor.Actor.Index, cached);
                continue;
            }
            var props = defaults.ResolveClass(pawn.Package, pawn.Index);
            if (defaults.ResolveExport(props.SkeletalMesh, map) is not { } meshSource) continue;
            int mesh = loadMesh(meshSource);
            if (mesh == 0) continue;
            string className = pawn.Package.GetFullName(pawn.Index);
            var sockets = SecurityBotSocket.Read(meshSource.Package, meshSource.Index);
            var bot = new SecurityCameraBot(className, BsmLevelLoader.ResolveClassLabel(defaults, pawn)
                ?? pawn.Package.GetObjectName(pawn.Index), mesh,
                props.Properties.GetFloat("AirSpeed") * UnrealCoords.UnitToMeters,
                RangeMinimum(props, "DesiredRangeWhileAttacking"), RangeMinimum(props, "DesiredHeightWhileAttacking"),
                props.Properties.GetFloat("CollisionRadius") * UnrealCoords.UnitToMeters,
                props.Properties.GetFloat("CollisionHeight") * 2 * UnrealCoords.UnitToMeters)
            {
                Lamps = EffectsCatalogReader.ReadSecurityBotLamps(map, defaults, pawn, loadMaterial),
                Sockets = sockets,
                MeshName = meshSource.Package.GetFullName(meshSource.Index),
                Gun = EffectsCatalogReader.ReadSecurityBotGun(map, defaults, props),
                Muzzle = EffectsCatalogReader.ReadSecurityBotMuzzle(map, defaults, pawn, sockets, loadMesh, loadMaterial)
            };
            byPawn.Add(pawn, bot);
            bots.Add(actor.Actor.Index, bot);
        }
        return bots;

        PackageObjectReference? ClassProperty(ActorPropertyMetadata metadata, string name) =>
            metadata.GetPropertyOwner(name) is { } owner &&
            defaults.ResolveExport(new(owner, metadata.Properties.GetObjectRef(name)), map) is { } resolved &&
            resolved.Package.GetExport(resolved.Index) is { ClassIndex: 0 } ? resolved : null;
    }

    private static float RangeMinimum(ActorPropertyMetadata metadata, string field)
    {
        if (metadata.GetPropertyOwner(field) is not { } owner ||
            !metadata.Properties.TryGet(field, out var value) || value.StructName != "Range") return 0f;
        var reader = new UnrealReader(value.RawBytes);
        var range = PropertyReader.ReadTaggedProperties(owner, ref reader);
        return range.GetFloat("Min") * UnrealCoords.UnitToMeters;
    }
}
