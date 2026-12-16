using System.Numerics;

namespace DeepSea.Packages;

public sealed record RemasteredSceneryPlacement(
    string ActorName, string ClassName, int MeshRef, Vector3 Position, Vector3 BasisX, Vector3 BasisY,
    Vector3 BasisZ, IReadOnlyList<int> MaterialOverrideRefs, int SpecialLitChannel, string? DefaultAnimation)
{
    public bool Collidable => false;
}

public sealed record RemasteredSceneryOverlay(
    IReadOnlyList<RemasteredSceneryPlacement> StaticInstances,
    IReadOnlyList<RemasteredSceneryPlacement> SkeletalInstances,
    IReadOnlyDictionary<int, StaticMeshData> StaticMeshes,
    IReadOnlyDictionary<int, SkeletalMeshData> SkeletalMeshes,
    IReadOnlyDictionary<int, ResolvedMaterial> Materials,
    IReadOnlyDictionary<int, DecodedTexture> Textures) : ILevelMaterialAssets
{
    public Vector3? SkyZonePosition { get; init; }
    public IReadOnlyDictionary<int, HavokLocalRig> SkeletalRigs { get; init; } = new Dictionary<int, HavokLocalRig>();
}

/// <summary>Reads additional visual placements from the corresponding Remastered level.</summary>
public static class RemasteredSceneryOverlayReader
{
    private enum ActorKind { Other, Static, Skeletal, SkyZone }

    private const float LocationTolerance = 2f; // Native Unreal units, before applying PrePivot.
    private static readonly HashSet<string> PlacementFields = new(StringComparer.OrdinalIgnoreCase)
        { "DefaultAnimation", "SpecialLitChannel", "Location", "Rotation" };

    public static RemasteredSceneryOverlay? Read(BsmLevelData original, string? remasteredRoot,
        bool enabled, BulkTextureCatalog? remasteredBulk = null)
    {
        if (!enabled || string.IsNullOrWhiteSpace(remasteredRoot)) return null;
        string content = Path.Combine(remasteredRoot, "ContentBaked", "pc");
        string path = Path.Combine(content, "Maps", Path.GetFileName(original.MapPath));
        if (!File.Exists(path)) return null;

        try
        {
            var package = new UnrealPackage(path);
            if (package.Version != 142) return null;
            var link = BspModelReader.ReadLevelLink(package);
            string catalog = Path.Combine(content, "BulkContent", "Catalog.bdc");
            if (remasteredBulk is null && File.Exists(catalog))
                remasteredBulk = new BulkTextureCatalog(catalog);

            var locations = new List<Vector3>();
            var originalActors = new Dictionary<string, (string Class, string Mesh)>(StringComparer.OrdinalIgnoreCase);
            foreach (var actor in original.PlacementMetadata)
            {
                if (!actor.StaticMesh.HasValue && !actor.SkeletalMesh.HasValue) continue;
                locations.Add(actor.EffectiveProperties.Properties.GetVector3("Location") ?? Vector3.Zero);
                bool isStatic = actor.ClassName.Equals("StaticMeshActor", StringComparison.OrdinalIgnoreCase);
                if ((isStatic ? actor.StaticMesh : actor.SkeletalMesh).HasValue)
                    originalActors[original.Package.GetFullName(actor.Actor.Index)] = (
                        ObjectPath(new(original.Package, actor.Actor.ClassIndex), original.Package),
                        ObjectPath(isStatic ? actor.EffectiveProperties.StaticMesh : actor.EffectiveProperties.SkeletalMesh, original.Package));
            }
            return Read(package, ReadClassDependencies(remasteredRoot), link.ActorRefs.Distinct(), locations, remasteredBulk,
                originalActors);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static ClassDefaultsReader ReadClassDependencies(string root)
    {
        string directory = Path.Combine(root, "Build", "Final", "BakedScripts", "pc");
        if (!Directory.Exists(directory)) return new ClassDefaultsReader();
        var files = Directory.EnumerateFiles(directory)
            .Where(file => Path.GetExtension(file).Equals(".u", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(file => Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase);
        var packages = new Dictionary<string, UnrealPackage>(StringComparer.OrdinalIgnoreCase);
        return new ClassDefaultsReader(name => packages.TryGetValue(name, out var cached) ? cached :
            files.TryGetValue(name, out var file) ? packages[name] = new UnrealPackage(file) : null);
    }

    private static RemasteredSceneryOverlay Read(UnrealPackage package, ClassDefaultsReader defaults,
        IEnumerable<int> actorRefs, IEnumerable<Vector3> originalLocations, BulkTextureCatalog? remasteredBulk,
        IReadOnlyDictionary<string, (string Class, string Mesh)> originalActors)
    {
        var locations = originalLocations.ToLookup(Cell);
        var statics = new List<RemasteredSceneryPlacement>();
        var skeletal = new List<RemasteredSceneryPlacement>();
        var assets = new Assets(package, defaults, remasteredBulk);
        var classKinds = new Dictionary<int, ActorKind>();
        Vector3? skyZonePosition = null;
        foreach (int actorRef in actorRefs)
        {
            if (package.GetExport(actorRef) is not { ClassIndex: not 0 } actor) continue;
            string cls = package.GetClassName(actor);
            // StaticMeshActor subclasses also include interactive controls.
            if (!classKinds.TryGetValue(actor.ClassIndex, out var kind))
            {
                if (cls.Equals("StaticMeshActor", StringComparison.OrdinalIgnoreCase)) kind = ActorKind.Static;
                else if (defaults.IsDerivedFrom(package, actor.ClassIndex, "SkeletalDecoration")) kind = ActorKind.Skeletal;
                else if (defaults.IsDerivedFrom(package, actor.ClassIndex, "SkyZoneInfo")) kind = ActorKind.SkyZone;
                else kind = ActorKind.Other;
                classKinds[actor.ClassIndex] = kind;
            }
            if (kind == ActorKind.Other || (kind == ActorKind.SkyZone && skyZonePosition.HasValue)) continue;

            PropertyBag instance;
            try { instance = PropertyReader.ReadObjectProperties(package, actor, out _, isActor: true); }
            catch (InvalidDataException) { continue; }
            if (kind == ActorKind.SkyZone)
            {
                skyZonePosition = new VolumeReader(defaults).ReadSkyZoneInfo(package, actor, instance).Position;
                continue;
            }
            bool isStatic = kind == ActorKind.Static;
            var metadata = defaults.ResolveProperties(package, actor.ClassIndex, instance, PlacementFields);
            var props = metadata.Properties;
            if (props.GetBool("bHidden")) continue;
            var location = props.GetVector3("Location") ?? Vector3.Zero;
            if (OverlapsOriginal(location)) continue;
            var meshReference = isStatic ? metadata.StaticMesh : metadata.SkeletalMesh;
            var source = defaults.ResolveExport(meshReference, package);
            if (source is null) continue;
            // Some shared props moved by more than two units or changed backing files.
            if (originalActors.TryGetValue(package.GetFullName(actorRef), out var prior) &&
                ObjectPath(new(package, actor.ClassIndex), package).Equals(prior.Class, StringComparison.OrdinalIgnoreCase) &&
                ObjectPath(meshReference, package).Equals(prior.Mesh, StringComparison.OrdinalIgnoreCase))
                continue;
            int mesh = isStatic ? assets.LoadStatic(source.Value) : assets.LoadSkeletal(source.Value);
            if (mesh == 0) continue;

            var (position, x, y, z) = UnrealCoords.ComputeActorTransform(location, props.GetRotator("Rotation") ?? default,
                props.GetFloat("DrawScale", 1f),
                props.GetVector3("DrawScale3D") ?? Vector3.One, props.GetVector3("PrePivot") ?? Vector3.Zero);
            (isStatic ? statics : skeletal).Add(new(actor.Name, cls, mesh, position, x, y, z,
                metadata.Skins.Select(assets.LoadMaterial).ToArray(), props.GetInt("SpecialLitChannel"),
                ScriptedSequenceReader.ReadCleanName(props, "DefaultAnimation")));
        }

        return new(statics.AsReadOnly(), skeletal.AsReadOnly(), assets.StaticMeshes.AsReadOnly(),
            assets.SkeletalMeshes.AsReadOnly(), assets.Materials.AsReadOnly(), assets.Textures.AsReadOnly())
            { SkyZonePosition = skyZonePosition, SkeletalRigs = assets.SkeletalRigs.AsReadOnly() };

        static int Cell(Vector3 point) => (int)MathF.Floor(point.X / LocationTolerance);

        bool OverlapsOriginal(Vector3 point)
        {
            int cell = Cell(point);
            for (int offset = -1; offset <= 1; offset++)
                foreach (var original in locations[cell + offset])
                    if (Vector3.DistanceSquared(original, point) <= LocationTolerance * LocationTolerance) return true;
            return false;
        }
    }

    private static string ObjectPath(PackageObjectReference reference, UnrealPackage map)
    {
        var (owner, index) = reference;
        string path = owner.GetFullName(index);
        // Imports name their package explicitly. Baked maps also embed exports under
        // their original package outers. A standalone package's local groups need its name.
        if (index < 0 || (owner == map && owner.GetExport(index) is { Outer: not 0 }) ||
            path.StartsWith(owner.PackageName + ".", StringComparison.OrdinalIgnoreCase))
            return path;
        return $"{owner.PackageName}.{path}";
    }

    // The map and its imported script packages have separate export tables. Give every
    // referenced asset a stable key in this overlay, including textures reached through skins.
    private sealed class Assets(UnrealPackage map, ClassDefaultsReader defaults, BulkTextureCatalog? bulk)
    {
        public readonly Dictionary<int, StaticMeshData> StaticMeshes = new();
        public readonly Dictionary<int, SkeletalMeshData> SkeletalMeshes = new();
        public readonly Dictionary<int, HavokLocalRig> SkeletalRigs = new();
        public readonly Dictionary<int, ResolvedMaterial> Materials = new();
        public readonly Dictionary<int, DecodedTexture> Textures = new();
        private readonly Dictionary<PackageObjectReference, int> _externalKeys = new();
        private readonly Dictionary<UnrealPackage,
            (Dictionary<int, ResolvedMaterial> Materials, Dictionary<int, (int, int)> Sizes)> _nativeMaterials = new();
        private readonly HashSet<int> _attemptedTextures = [];

        private int Key(PackageObjectReference source)
        {
            if (source.Package == map) return source.Index;
            if (!_externalKeys.TryGetValue(source, out int id))
                _externalKeys[source] = id = map.Exports.Count + _externalKeys.Count + 1;
            return id;
        }

        public int LoadStatic(PackageObjectReference source)
        {
            int id = Key(source);
            if (StaticMeshes.ContainsKey(id)) return id;
            if (StaticMeshReader.TryRead(source.Package, source.Index) is not { Sections.Length: > 0 } mesh) return 0;
            StaticMeshes[id] = mesh with
            {
                ExportRef = id, NeverCollide = true,
                Sections = mesh.Sections.Select(section => section with
                    { EnableCollision = false, MaterialRef = LoadMaterial(new(source.Package, section.MaterialRef)) }).ToArray()
            };
            return id;
        }

        public int LoadSkeletal(PackageObjectReference source)
        {
            int id = Key(source);
            if (SkeletalMeshes.ContainsKey(id)) return id;
            var rig = HavokRootMotionReader.ReadLocalRig(source.Package, source.Index, resolveRagdollPair: true);
            SkeletalMeshData? mesh = rig is not null
                ? SkeletalMeshReader.TryRead(source.Package, source.Index, rig.Bones.Count)
                : null;
            if (mesh is not null && rig is not null)
                SkeletalRigs[id] = rig;
            else
                mesh = SkeletalMeshReader.TryRead(source.Package, source.Index);
            if (mesh is null) return 0;
            SkeletalMeshes[id] = mesh with
            {
                ExportRef = id,
                Sections = mesh.Sections.Select(section => section with
                    { MaterialRef = LoadMaterial(new(source.Package, section.MaterialRef)) }).ToArray()
            };
            return id;
        }

        public int LoadMaterial(PackageObjectReference reference)
        {
            if (defaults.ResolveExport(reference, map) is not { } source) return 0;
            int id = Key(source);
            if (Materials.ContainsKey(id)) return id;
            var owner = source.Package;
            if (!_nativeMaterials.TryGetValue(owner, out var native))
                _nativeMaterials[owner] = native = (new(), new());
            // Encode imported textures beyond this owner's local indices while resolving the graph.
            var material = MaterialReader.Resolve(owner, source.Index, native.Materials, native.Sizes,
                resolveExternalTexture: (pkg, import) => pkg.Exports.Count - import);
            Materials[id] = material; // Sequences and switches can refer back to this material.
            Materials[id] = material with
            {
                ExportRef = id,
                AlbedoTextureRef = Texture(material.AlbedoTextureRef),
                NormalTextureRef = Texture(material.NormalTextureRef),
                SpecularTextureRef = Texture(material.SpecularTextureRef),
                SpecularMaskRef = Texture(material.SpecularMaskRef),
                GlossMaskRef = Texture(material.GlossMaskRef),
                EmissionTextureRef = Texture(material.EmissionTextureRef),
                EmissiveMaskRef = Texture(material.EmissiveMaskRef),
                OpacityTextureRef = Texture(material.OpacityTextureRef),
                RimTextureRef = Texture(material.RimTextureRef),
                DustTextureRef = Texture(material.DustTextureRef),
                SubsurfaceTextureRef = Texture(material.SubsurfaceTextureRef),
                SubsurfaceMaskRef = Texture(material.SubsurfaceMaskRef),
                SwitchMaterialRefs = material.SwitchMaterialRefs?.Select(r => LoadMaterial(new(owner, r))).ToArray(),
                SequenceFrames = material.SequenceFrames?.Select(frame => frame with
                    { MaterialRef = LoadMaterial(new(owner, frame.MaterialRef)) }).ToArray()
            };
            return id;

            int Texture(int index)
            {
                if (index > owner.Exports.Count) index = owner.Exports.Count - index;
                if (index == 0 || defaults.ResolveExport(new(owner, index), map) is not { } texture) return 0;
                int key = Key(texture);
                if (_attemptedTextures.Add(key) && TextureReader.TryDecode(texture.Package, texture.Index, null, bulk) is { } data)
                    Textures[key] = data with { ExportRef = key };
                return Textures.ContainsKey(key) ? key : 0;
            }
        }
    }
}
