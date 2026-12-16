using System.Numerics;
using static DeepSea.Packages.ScriptedSequenceReader;

namespace DeepSea.Packages;

public readonly record struct MaterialLightBinding(int LightExportRef, int MaterialSlot);

public sealed record PlacedMeshInstance(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string? Label,
    int StaticMeshRef,
    Vector3 Position,
    Vector3 BasisX,
    Vector3 BasisY,
    Vector3 BasisZ,
    bool Visible,
    bool Collidable)
{
    /// <summary>Level material keys by native mesh slot. Missing and zero slots use the mesh material.</summary>
    public IReadOnlyList<int> MaterialOverrideRefs { get; init; } = [];
    public IReadOnlyList<MaterialLightBinding>? MaterialLightBindings { get; init; }
    public string? Tag { get; init; }
    public string? AttachTag { get; init; }
    public int SpecialLitChannel { get; init; }

    public int EffectiveMaterialRef(StaticMeshSection section)
    {
        int slot = section.MaterialIndex;
        if ((uint)slot >= (uint)MaterialOverrideRefs.Count) return section.MaterialRef;
        int material = MaterialOverrideRefs[slot];
        return material > 0 ? material : section.MaterialRef;
    }
}

public sealed record PlacedSkeletalInstance(
    int ActorExportRef, string ActorName, string ClassName, string? Label,
    int SkeletalMeshRef, Vector3 Position, Vector3 BasisX, Vector3 BasisY, Vector3 BasisZ,
    bool Visible, bool Collidable)
{
    /// <summary>The export owner and reference, including for meshes outside the level package.</summary>
    public PackageObjectReference? MeshReference { get; init; }
    public IReadOnlyList<PackageObjectReference> MaterialReferences { get; init; } = [];
    public IReadOnlyList<int> MaterialOverrideRefs { get; init; } = [];
    public string? Tag { get; init; }
    public string? AttachTag { get; init; }
    public int SpecialLitChannel { get; init; }
    public IReadOnlyList<ActorAttachment> Attachments { get; init; } = [];
    public IReadOnlyList<ScriptedSequenceStep> ScriptedSequenceSteps { get; init; } = [];
    public string? StartingPoseAnimation { get; init; }
    public Vector3? VisualMeshOriginMeters { get; init; }
    public bool IsSkeletalDecoration { get; init; }
    public bool PlaysOnStartup { get; init; }
    public bool HasStartupLoopGroup { get; init; }
}

public sealed record ActorPlacementMetadata(
    ExportEntry Actor,
    string ClassName,
    string? Label,
    ActorPropertyMetadata EffectiveProperties,
    PackageObjectReference? StaticMesh,
    PackageObjectReference? SkeletalMesh,
    Vector3 Position,
    Vector3 BasisX,
    Vector3 BasisY,
    Vector3 BasisZ,
    Vector3? BoundsSizeMeters,
    bool Visible,
    bool Collidable,
    bool IsDoor,
    bool IsSwitch)
{
    public bool IsLocked => EffectiveProperties.Properties.GetBool("bLocked");
    public IReadOnlyList<PackageObjectReference> SkeletalMaterialReferences { get; init; } = [];
    public string? LinkedSwitchLabel { get; init; }
    public bool IsShockable { get; init; }
    public IReadOnlyList<ScriptedSequenceStep> ScriptedSequenceSteps { get; init; } = [];
}

public enum LevelLightKind { Omni, Spot, Directional }

public sealed record LevelLight(
    int ActorExportRef,
    string ActorName,
    LevelLightKind Kind,
    Vector3 Position,
    Vector3 Direction,
    UnrealColor Color,
    float Brightness,
    float RangeMeters,
    float ConeDegrees,
    bool CastShadows)
{
    public byte LightType { get; init; } = 1;
    public byte LightPeriod { get; init; } = 32;
    public byte LightPhase { get; init; }
    public int ProjectionTextureRef { get; init; }
    public int PaletteTextureRef { get; init; }
    public string? AttachTag { get; init; }
    public Vector3? RotationRateDegreesPerSec { get; init; }
    public bool IsHeroBeacon { get; init; }
    public int ZoneNumber { get; init; } = -1;
    public int SpecialLitChannel { get; init; }
}

public sealed record LevelAtmosphere(
    UnrealColor AmbientColor,
    UnrealColor FogColor,
    float MaxFogContribution);

public sealed record LevelPlayerStart(
    int ActorExportRef,
    string ActorName,
    Vector3 Position,
    float YawRadians)
{
    public bool Enabled { get; init; } = true;
    public string? Label { get; init; }
    public bool IsBacktrack { get; init; }
}

/// <summary>An asset keyed in the level mesh dictionaries, with its transform relative to the named socket.</summary>
public sealed record ActorAttachment(
    int StaticMeshRef,
    int SkeletalMeshRef,
    string SocketName,
    Vector3 LocationOffsetMeters,
    UnrealRotator RotationOffset)
{
    public string? Label { get; init; }
    public bool ShouldCollide { get; init; }
}

/// <summary>Mesh and skin keys in the level dictionaries for a scripted hand attachment class.</summary>
public sealed record ScriptedHandAttachmentVisual(
    int SkeletalMeshRef,
    int StaticMeshRef,
    IReadOnlyList<int> MaterialOverrideRefs);

public sealed record LevelDoor(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    Vector3 Position,
    float YawRadians,
    float WidthMeters,
    float HeightMeters,
    bool InitiallyLocked,
    int StaticMeshRef = 0,
    int SkeletalMeshRef = 0,
    Vector3? BasisX = null,
    Vector3? BasisY = null,
    Vector3? BasisZ = null,
    Vector3? BoundsSizeMeters = null,
    string? LinkedSwitchLabel = null,
    bool IsShockable = false)
{
    public IReadOnlyList<ActorAttachment> Attachments { get; init; } = [];
    public PackageObjectReference? MeshReference { get; init; }
    public IReadOnlyList<int> MaterialOverrideRefs { get; init; } = [];
    public string? OpenAnimationName { get; init; }
    public string? CloseAnimationName { get; init; }
    public int SpecialLitChannel { get; init; }
    public bool CanBeUsed { get; init; } = true;
    public bool BlocksPlayers { get; init; } = true;
    public string? OpenSoundSchema { get; init; }
    public string? CloseSoundSchema { get; init; }
    public IReadOnlyList<ScriptedSequenceStep> ScriptedSequenceSteps { get; init; } = [];
}

public enum InteractableKind
{
    Switch, AudioDiary, MedKit, EveHypo, Adam, FoodOrDrink, AmmoOrCash, VendingOrStation,
    Weapon, Plasmid, KeyOrQuestItem
}

public sealed record LevelInteractable(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    InteractableKind Kind,
    Vector3 Position,
    float YawRadians)
{
    public string? ItemClassName { get; init; }
    /// <summary>The signed object reference in the loot specification's owning package.</summary>
    public int ItemClassRef { get; init; }
    public int StackSize { get; init; } = 1;
    public string? FriendlyName { get; init; }
    public string? UseVerbText { get; init; }
    public bool IsHealingStation { get; init; }
    public bool InitiallyUsable { get; init; } = true;
}

public sealed record LevelDestructible(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    Vector3 Position,
    bool DestroysOnDamage,
    bool NotifiesScriptingOnDamage,
    string? NotifyReason,
    string? EffectTag,
    string? DamageResistanceSetName);

public sealed record LevelTriggerZone(
    int ActorExportRef,
    string ActorName,
    string Label,
    bool TriggerOnlyOnce,
    Vector3 Center,
    Vector3 HalfExtents,
    float SphereRadius)
{
    public int MaxEnterCount { get; init; }
}

public sealed record LevelSoundZone(
    int ActorExportRef,
    string ActorName,
    string Label,
    Vector3 Position,
    float RadiusMeters,
    string? Schema1,
    string? Schema2)
{
    public float HalfHeightMeters { get; init; } = 1f;
}

/// <summary>A placed AmbientSound actor driven by Event="Spawned" SoundEffectSpecifications.</summary>
public sealed record LevelAmbientSound(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    string Tag,
    Vector3 Position);

/// <summary>A placed Engine.xWeatherEffect actor (e.g. OceanBrineWeather) driving zone-scoped ambient particles.</summary>
public sealed record PlacedWeatherEffect(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string? Label,
    Vector3 Position,
    int ZoneNumber,
    byte WeatherType,
    int NumParticles,
    float MaxEyeDistanceMeters,
    float SpawnDistanceMeters,
    float FadeInDistanceMeters,
    float MinClipDistanceMeters,
    float SpeedMinMetersPerSec,
    float SpeedMaxMetersPerSec,
    float LifeMinSeconds,
    float LifeMaxSeconds,
    float SizeMinMeters,
    float SizeMaxMeters,
    Vector3 SpawnVelocity,
    int NumCols,
    int NumRows,
    bool OnlyPlayInZone,
    bool Unlit,
    int MaterialRef,
    float DrawScale);

public enum EnemySpawnKind { Splicer, Turret, SecurityBot, BigDaddy }

public sealed record LevelEnemySpawn(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    EnemySpawnKind Kind,
    Vector3 Position,
    float YawRadians,
    int SkeletalMeshRef)
{
    public IReadOnlyList<ActorAttachment> Attachments { get; init; } = [];
    public PackageObjectReference? MeshReference { get; init; }
    public IReadOnlyList<int> MaterialOverrideRefs { get; init; } = [];
    public string? MeshPackageName { get; init; }
    public bool IsScriptedActor { get; init; }
    public bool InitiallyHidden { get; init; }
    public string? AttachTag { get; init; }
    public string? Tag { get; init; }
    public bool IsPassiveScriptedAi { get; init; }
    public float DrawScale { get; init; } = 1f;
}

/// <summary>Authored visual mesh, skins and attachments for a pawn class spawned dynamically by scripting.</summary>
public sealed record SpawnedAiVisualBinding(
    string AiTypeName,
    int SkeletalMeshRef,
    PackageObjectReference? MeshReference,
    string? MeshPackageName,
    IReadOnlyList<ActorAttachment> Attachments,
    IReadOnlyList<int> MaterialOverrideRefs)
{
    public bool IsPassiveScriptedAi { get; init; }
    public float DrawScale { get; init; } = 1f;
}

public sealed record LevelLoadStats(
    string MapName,
    int TotalActors,
    int StaticMeshCount,
    int PlacedInstanceCount,
    int BspSurfaceCount,
    int SolidCollisionTriangles,
    int LightCount,
    int MaterialCount,
    int TextureCount,
    int RemasteredTextureCount,
    int OriginalBulkTextureCount,
    int InlineTextureCount,
    int ScriptCount,
    double LoadMilliseconds);

/// <summary>Material and texture references are local to the same set of decoded assets.</summary>
public interface ILevelMaterialAssets
{
    IReadOnlyDictionary<int, ResolvedMaterial> Materials { get; }
    IReadOnlyDictionary<int, DecodedTexture> Textures { get; }
}

public sealed record BsmLevelData(
    string MapName,
    string MapPath,
    UnrealPackage Package,
    List<BspRenderSurface> BspSurfaces,
    Vector3[] BspCollisionTriangles,
    Dictionary<int, StaticMeshData> StaticMeshes,
    List<PlacedMeshInstance> Instances,
    List<LevelLight> Lights,
    List<LevelPlayerStart> PlayerStarts,
    List<Vector3> WalkableNodes,
    List<LevelDoor> Doors,
    List<LevelInteractable> Interactables,
    List<LevelTriggerZone> TriggerZones,
    List<LevelSoundZone> SoundZones,
    List<LevelEnemySpawn> EnemySpawns,
    Dictionary<int, SkeletalMeshData> SkeletalMeshes,
    int? WrenchMeshRef,
    int? PistolMeshRef,
    Dictionary<string, List<int>> ActorsByLabel,
    ScriptGraphData ScriptGraph,
    Dictionary<int, ResolvedMaterial> Materials,
    Dictionary<int, DecodedTexture> Textures,
    LevelLoadStats Stats) : ILevelMaterialAssets
{
    IReadOnlyDictionary<int, ResolvedMaterial> ILevelMaterialAssets.Materials => Materials;
    IReadOnlyDictionary<int, DecodedTexture> ILevelMaterialAssets.Textures => Textures;
    public IReadOnlyList<ActorPlacementMetadata> PlacementMetadata { get; init; } = [];
    public IReadOnlyDictionary<int, SecurityCameraBot> SecurityCameraBots { get; init; } = new Dictionary<int, SecurityCameraBot>();
    public IReadOnlyDictionary<string, AiRagdollBinding> SpawnedAiRagdolls { get; init; } =
        new Dictionary<string, AiRagdollBinding>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, SpawnedAiVisualBinding> SpawnedAiVisuals { get; init; } =
        new Dictionary<string, SpawnedAiVisualBinding>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<int, PropImpulseBox> PropForces { get; init; } = new Dictionary<int, PropImpulseBox>();
    public IReadOnlyDictionary<int, PropBodyMaterial> PhysicalProps { get; init; } = new Dictionary<int, PropBodyMaterial>();
    public IReadOnlyList<LevelDestructible> Destructibles { get; init; } = [];
    public IReadOnlyList<PlacedSkeletalInstance> PlacedSkeletalInstances { get; init; } = [];
    public IReadOnlyDictionary<int, ScriptedHandAttachmentVisual> ScriptedHandAttachmentVisuals { get; init; } =
        new Dictionary<int, ScriptedHandAttachmentVisual>();
    public NativeFirstPersonRig? NativePlayerHands { get; init; }
    public string? EquippedElectroBoltIdleClip { get; init; }
    public EquippedElectroBoltCastBinding? EquippedElectroBoltCast { get; init; }
    public FirstPersonVisualEffectBinding? EquippedElectroBoltDischarge { get; init; }
    public ElectroBoltImpactBinding? ElectroBoltSurfaceImpact { get; init; }
    public EffectsCatalog? PlayerHandEffectsCatalog { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>> PlayerHandEffectNotifies { get; init; } =
        new Dictionary<string, IReadOnlyList<AnimationEffectNotify>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<PackageObjectReference, int> PlayerHandEffectMaterials { get; init; } =
        new Dictionary<PackageObjectReference, int>();
    /// <summary>Class-triggered visual spawns with mesh keys in this level's mesh dictionaries.</summary>
    public IReadOnlyList<AliveVisualSpawnBinding> AliveVisualSpawnBindings { get; init; } = [];
    public IReadOnlyList<AliveVisualSpawnBinding> SpawnedVisualSpawnBindings { get; init; } = [];
    public IReadOnlyDictionary<string, LevelActorMarker> MarkersByLabel { get; init; } =
        new Dictionary<string, LevelActorMarker>(StringComparer.OrdinalIgnoreCase);
    public LevelAtmosphere? Atmosphere { get; init; }
    public IReadOnlyList<LevelVolume> Volumes { get; init; } = [];
    public IReadOnlyList<ZoneAtmosphereProfile> Zones { get; init; } = [];
    public SkyZoneInfoData? SkyZone { get; init; }
    public IReadOnlyList<PlacedEmitterActor> PlacedEmitters { get; init; } = [];
    public IReadOnlyDictionary<string, EffectEmitterTemplate> EffectEmitters { get; init; } =
        new Dictionary<string, EffectEmitterTemplate>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<PlacedWeatherEffect> WeatherEffects { get; init; } = [];
    public IReadOnlyList<LevelAmbientSound> AmbientSounds { get; init; } = [];

    public LevelPlayerStart? SelectPrimaryPlayerStart() =>
        PlayerStarts.Find(start => start.Enabled && !start.IsBacktrack) ??
        PlayerStarts.Find(start => start.Enabled) ??
        PlayerStarts.FirstOrDefault();
}

public sealed record CampaignActionSummary(
    int MapsScanned,
    int TotalScripts,
    int TotalActions,
    Dictionary<string, int> ActionClassCounts,
    Dictionary<string, int> ReactionClassCounts,
    Dictionary<string, int> MessageClassCounts);

/// <summary>
/// Resolves scene geometry, actors and scripts from a campaign map and its referenced packages.
/// </summary>
public static class BsmLevelLoader
{
    private const uint FlagPlacedActor = 0x02000000;
    private static readonly string[] SceneDefaultFields =
    [
        "ScriptedSequence", "AnimSequence", "DefaultAnim", "DefaultAnimation", "bEnabled", "bStartHidden", "Tag", "AttachTag", "Label",
        "LootSlot", "FriendlyName", "UseVerbText", "StartingPose", "bPlayOnStartup",
        "Location", "Rotation", "DrawScale", "DrawScale3D", "PrePivot",
        "CollisionRadius", "CollisionHeight", "Schema1", "Schema2"
    ];

    private sealed record EnemyArchetype(string Name, PackageObjectReference Pawn, PropertyBag Properties);

    public static IReadOnlyList<string> DiscoverCampaignMaps(string originalRoot)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        if (!Directory.Exists(mapsDir)) return Array.Empty<string>();
        return Directory.EnumerateFiles(mapsDir, "*.bsm")
            .Select(Path.GetFileName)
            .Where(f => f is not null &&
                        !f.EndsWith("_int.bsm", StringComparison.OrdinalIgnoreCase) &&
                        !f.Equals("Entry.bsm", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    /// <summary>Finds script packages in an Original installation, including uppercase retail extensions.</summary>
    public static IEnumerable<string> EnumerateReleasePackages(string originalRoot)
    {
        string directory = Path.Combine(originalRoot, "Builds", "Release");
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory)
                .Where(path => Path.GetExtension(path).Equals(".u", StringComparison.OrdinalIgnoreCase))
            : [];
    }

    /// <summary>Resolves script dependencies from an Original installation's release directory.</summary>
    public static ClassDefaultsReader CreateClassDefaultsReader(string originalRoot)
    {
        var paths = EnumerateReleasePackages(originalRoot).ToDictionary(
            path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);
        var loaded = new Dictionary<string, UnrealPackage>(StringComparer.OrdinalIgnoreCase);
        return new ClassDefaultsReader(name =>
        {
            if (loaded.TryGetValue(name, out var package)) return package;
            return paths.TryGetValue(name, out var path) ? loaded[name] = new UnrealPackage(path) : null;
        });
    }

    /// <summary>Reads actor and mesh metadata without decoding vertex or texture data.</summary>
    public static IReadOnlyList<ActorPlacementMetadata> ReadPlacementMetadata(
        UnrealPackage package, ClassDefaultsReader defaults, ConfigIniArchive? config = null) =>
        ReadPlacementMetadata(package, BspModelReader.ReadLevelLink(package), defaults, config);

    private static IReadOnlyList<ActorPlacementMetadata> ReadPlacementMetadata(
        UnrealPackage package, LevelLink link, ClassDefaultsReader defaults, ConfigIniArchive? config = null,
        ScriptGraphData? scriptGraph = null)
    {
        var actorRefs = GetPlacedActorRefs(package, link);
        var output = new List<ActorPlacementMetadata>();
        var primitives = new Dictionary<PackageObjectReference,
            (Vector3? Size, IReadOnlyList<PackageObjectReference> Materials)>();
        var classProperties = new Dictionary<PackageObjectReference, PropertyBag?>();
        var sceneDefaults = new Dictionary<int, IReadOnlyCollection<(PropertyValue Value, UnrealPackage Owner)>>();

        foreach (int actorRef in actorRefs)
        {
            if (package.GetExport(actorRef) is not { ClassIndex: not 0 } actor) continue;
            PropertyBag instance;
            try
            {
                instance = PropertyReader.ReadObjectProperties(package, actor, out _, isActor: true);
            }
            catch (InvalidDataException) { continue; }

            var effective = WithSceneDefaults(defaults.ResolveActor(package, actor, instance), actor.ClassIndex);
            var properties = effective.Properties;
            var staticMesh = ResolveMesh(effective.StaticMesh, "StaticMesh");
            var skeletalMesh = ResolveMesh(effective.SkeletalMesh, "SkeletalMesh");
            var location = properties.GetVector3("Location") ?? Vector3.Zero;
            float scale = properties.GetFloat("DrawScale", 1);
            if (!float.IsFinite(scale) || Math.Abs(scale) < 1e-4f) scale = 1;
            var (position, basisX, basisY, basisZ) = UnrealCoords.ComputeActorTransform(
                location, properties.GetRotator("Rotation") ?? default, scale,
                properties.GetVector3("DrawScale3D") ?? Vector3.One,
                properties.GetVector3("PrePivot") ?? Vector3.Zero);

            var skeletal = GetPrimitive(skeletalMesh);
            var size = GetPrimitive(staticMesh).Size ?? skeletal.Size;

            string className = package.GetClassName(actor);
            bool isSwitch = defaults.IsDerivedFrom(package, actor.ClassIndex, "DoorSwitch") ||
                defaults.IsDerivedFrom(package, actor.ClassIndex, "DoorAccessControl");
            bool isDoor = !isSwitch && (defaults.IsDerivedFrom(package, actor.ClassIndex, "ShockDoor") ||
                (className.Contains("Door", StringComparison.OrdinalIgnoreCase) &&
                 !className.Contains("Buckle", StringComparison.OrdinalIgnoreCase) &&
                 defaults.IsDerivedFrom(package, actor.ClassIndex, "ReactiveAnimatedMesh")));
            bool collidable = properties.GetBool("bCollideActors") &&
                (properties.GetBool("bBlockActors") || properties.GetBool("bBlockPlayers"));
            output.Add(new(actor, className, ReadCleanName(properties, "Label"), effective, staticMesh, skeletalMesh,
                position, basisX, basisY, basisZ, size, !properties.GetBool("bHidden"), collidable, isDoor, isSwitch)
            {
                SkeletalMaterialReferences = skeletal.Materials,
                ScriptedSequenceSteps = ReadSteps(effective.GetPropertyOwner("ScriptedSequence") ?? package, properties)
            });
        }

        var switches = output.Where(actor => actor.IsSwitch)
            .SelectMany(actor => new[] { (actor.Actor.Name, Actor: actor), (actor.Label, Actor: actor) })
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Item1))
            .ToLookup(entry => entry.Item1!, entry => entry.Actor, StringComparer.OrdinalIgnoreCase);
        if (!output.Any(actor => actor.IsDoor))
            return output;

        var links = new Dictionary<string, HashSet<ActorPlacementMetadata>>(StringComparer.OrdinalIgnoreCase);
        var shockLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (switches.Count > 0)
        {
            scriptGraph ??= ScriptGraphReader.Extract(package);
            var actions = scriptGraph.Nodes.ToDictionary(action => action.ExportRef);
            foreach (var script in scriptGraph.Scripts)
                LinkSwitch(script, actions);
        }

        for (int i = 0; i < output.Count; i++)
        {
            var actor = output[i];
            if (actor.IsSwitch)
            {
                output[i] = actor with { IsShockable = HasElectricDamageReaction(actor) || NotifiesOnShock(actor) };
                continue;
            }
            if (!actor.IsDoor) continue;

            string label = actor.Label ?? actor.Actor.Name;
            var sources = (links.GetValueOrDefault(label) ?? [])
                .Concat(links.GetValueOrDefault(actor.Actor.Name) ?? []).Distinct().ToArray();
            output[i] = actor with
            {
                LinkedSwitchLabel = sources.Length == 1 ? sources[0].Label ?? sources[0].Actor.Name : null,
                IsShockable = HasElectricDamageReaction(actor) || shockLinks.Contains(label) ||
                    shockLinks.Contains(actor.Actor.Name)
            };
        }
        return output;

        ActorPropertyMetadata WithSceneDefaults(ActorPropertyMetadata effective, int classIndex)
        {
            if (!sceneDefaults.TryGetValue(classIndex, out var inherited))
            {
                // Keep these scene fields alongside the existing resolver's geometry and collision fields.
                var fields = new Dictionary<string, (PropertyValue, UnrealPackage)>(StringComparer.OrdinalIgnoreCase);
                foreach (var (bag, owner) in ReadClassDefaultProperties(defaults, new(package, classIndex), classProperties))
                {
                    foreach (string field in SceneDefaultFields)
                    {
                        if (field == "Label" && ReadCleanName(bag, field) is null) continue;
                        if (bag.TryGet(field, out var property))
                            fields.TryAdd(field, (property, owner));
                    }
                }
                sceneDefaults[classIndex] = inherited = fields.Values;
            }

            Dictionary<(string Name, int Index), UnrealPackage>? owners = null;
            foreach (var (value, owner) in inherited)
            {
                bool hasOverride = value.Name.Equals("Label", StringComparison.OrdinalIgnoreCase)
                    ? ReadCleanName(effective.Properties, value.Name) is not null
                    : effective.Properties.Contains(value.Name, value.ArrayIndex);
                if (hasOverride) continue;
                effective.Properties.Add(value);
                owners ??= new(effective.PropertyOwners);
                owners[(value.Name, value.ArrayIndex)] = owner;
            }
            return owners is null ? effective : effective with { PropertyOwners = owners };
        }

        void LinkSwitch(ExtractedScript script, Dictionary<int, ExtractedActionNode> actions)
        {
            if (script.TriggeredByLabel is not { } trigger) return;
            var sources = switches[trigger].DistinctBy(actor => actor.Actor.Index).Take(2).ToArray();
            if (sources.Length != 1) return;

            var source = sources[0];
            bool triggeredByShock = HasElectricDamageReaction(source) ||
                (script.MessageClass == "MessageReactiveActorAcquiredState" && NotifiesOnShock(source));
            var pending = new Stack<int>(script.RootActionRefs);
            var visited = new HashSet<int>();
            while (pending.TryPop(out int reference))
            {
                if (!visited.Add(reference) || !actions.TryGetValue(reference, out var action)) continue;
                if (action.ClassName is "ActionOpenDoor" or "ActionUnlockDoor" or "ActionLockDoor" or "ActionCloseDoor" &&
                    action.Properties.TryGetValue("DoorLabel", out var label) && label is string doorLabel)
                {
                    if (!links.TryGetValue(doorLabel, out var linkedSwitches))
                        links[doorLabel] = linkedSwitches = [];
                    linkedSwitches.Add(source);
                    if (triggeredByShock) shockLinks.Add(doorLabel);
                }

                foreach (var children in action.ChildRefArrays.Values)
                    foreach (int child in children)
                        pending.Push(child);
            }
        }

        bool HasElectricDamageReaction(ActorPlacementMetadata actor)
        {
            var effective = actor.EffectiveProperties;
            var properties = effective.Properties;
            var owner = effective.GetPropertyOwner("DamagedReactions") ?? package;
            return properties.GetBool("bShockable") ||
                (properties.GetStructArray("DamagedReactions") ?? []).Any(reaction =>
                {
                    string? name = reaction.GetString("DamageType");
                    if (reaction.TryGet("DamageType", out var type) &&
                        type is { Kind: PropertyKind.Object, Value: int reference } && reference != 0)
                        name = owner.GetObjectName(reference);
                    return name is not null &&
                        (name.Contains("Electric", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("ElectroBolt", StringComparison.OrdinalIgnoreCase));
                });
        }

        bool NotifiesOnShock(ActorPlacementMetadata actor)
        {
            var effective = actor.EffectiveProperties;
            var properties = effective.Properties;
            var owner = effective.GetPropertyOwner("DamagedReactions") ?? package;
            if (properties.GetString("DamageResistanceSetName") is not { } set ||
                !(properties.GetStructArray("DamagedReactions") ?? []).Any(reaction =>
                    owner.GetObjectName(reaction.GetObjectRef("Reaction")) == "ReactionNotifyScriptingSystem"))
                return false;

            config ??= ReadPlacementConfig(GetOriginalRoot(package.FilePath));
            if (config?.GetSection("Weapons.ini", set) is not { } section ||
                !section.TryGetValue("Resistance", out var values))
                return false;
            return values.Any(line => IsEnabledResistance(line, "STIMULUS_Electric")) &&
                values.Any(line => IsEnabledResistance(line, "STIMULUS_Shocked"));
        }

        (Vector3? Size, IReadOnlyList<PackageObjectReference> Materials) GetPrimitive(PackageObjectReference? reference)
        {
            if (reference is not { } mesh) return (null, []);
            if (!primitives.TryGetValue(mesh, out var result))
                primitives[mesh] = result = ReadPrimitiveMetadata(mesh);
            return result;
        }

        PackageObjectReference? ResolveMesh(PackageObjectReference reference, string className)
        {
            var resolved = defaults.ResolveExport(reference, package);
            return resolved is { } mesh && mesh.Package.GetClassName(mesh.Index)
                .Equals(className, StringComparison.OrdinalIgnoreCase) ? mesh : null;
        }
    }

    internal static string? ResolveClassLabel(ClassDefaultsReader defaults, PackageObjectReference classReference)
    {
        foreach (var (properties, _) in ReadClassDefaultProperties(defaults, classReference))
            if (ReadCleanName(properties, "Label") is { } label)
                return label;
        return null;
    }

    private static IEnumerable<(PropertyBag Properties, UnrealPackage Owner)> ReadClassDefaultProperties(
        ClassDefaultsReader defaults, PackageObjectReference reference,
        Dictionary<PackageObjectReference, PropertyBag?>? cache = null)
    {
        var visited = new HashSet<PackageObjectReference>();
        while (defaults.ResolveExport(reference) is { } source && visited.Add(source) &&
            source.Package.GetExport(source.Index) is { ClassIndex: 0 } cls)
        {
            if (cache is null || !cache.TryGetValue(source, out var properties))
            {
                properties = ClassDefaultsReader.ReadDefaults(source.Package, cls);
                if (cache is not null) cache[source] = properties;
            }
            if (properties is not null) yield return (properties, source.Package);
            reference = new(source.Package, cls.SuperIndex);
        }
    }

    private static IEnumerable<int> GetPlacedActorRefs(UnrealPackage package, LevelLink link) =>
        link.ActorRefs.Where(reference => reference > 0).Concat(package.Exports
            .Where(export => (export.ObjectFlags & FlagPlacedActor) != 0)
            .Select(export => export.Index)).Distinct();

    private static string GetOriginalRoot(string mapPath) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mapPath)!, "..", ".."));

    private static ConfigIniArchive? ReadPlacementConfig(string originalRoot)
    {
        string path = Path.Combine(originalRoot, "Content", "ConfigINI.IBF");
        return File.Exists(path) ? new ConfigIniArchive(path) : null;
    }

    private static bool IsEnabledResistance(string line, string stimulus)
    {
        string? type = null;
        float amount = 0, chance = 0;
        int end = line.IndexOf(')');
        if (line.Length == 0 || line[0] != '(' || end < 0) return false;
        foreach (string field in line[1..end].Split(','))
        {
            int separator = field.IndexOf('=');
            if (separator < 0) continue;
            string key = field[..separator].Trim();
            string value = field[(separator + 1)..].Trim();
            if (key.Equals("Type", StringComparison.OrdinalIgnoreCase))
                type = value;
            else if (key.Equals("AmountModification", StringComparison.OrdinalIgnoreCase))
                amount = ParseModifier(value);
            else if (key.Equals("ChanceModification", StringComparison.OrdinalIgnoreCase))
                chance = ParseModifier(value);
        }
        return string.Equals(type, stimulus, StringComparison.OrdinalIgnoreCase) && amount > 0 && chance > 0;

        static float ParseModifier(string value) => float.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float result) && float.IsFinite(result) ? result : 0;
    }

    private static (Vector3? Size, IReadOnlyList<PackageObjectReference> Materials) ReadPrimitiveMetadata(
        PackageObjectReference reference)
    {
        var (package, index) = reference;
        if (package.GetExport(index) is not { } export) return (null, []);
        try
        {
            _ = PropertyReader.ReadObjectProperties(package, export, out int nativeOffset);
            const int primitiveHeaderSize = 25 + 16 + 8;
            bool skeletal = package.GetClassName(export).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase);
            const int maxSkeletalMaterials = 64;
            int remaining = export.SerialSize - nativeOffset;
            if (nativeOffset == 0 || remaining < primitiveHeaderSize) return (null, []);
            int readSize = skeletal ? Math.Min(remaining, primitiveHeaderSize + 5 * (1 + maxSkeletalMaterials)) :
                primitiveHeaderSize;
            var reader = new UnrealReader(package.ReadVirtual(export.SerialOffset + nativeOffset, readSize));
            var cornerA = reader.ReadVector3();
            var cornerB = reader.ReadVector3();
            byte boxValid = reader.ReadByte();
            reader.Skip(16); // Bounding sphere
            if (reader.ReadInt32() != 4 || reader.ReadInt32() != (skeletal ? 5 : 8)) return (null, []);

            // Some meshes retain opposite corners even when the serialized FBox is marked invalid.
            var extent = UnrealCoords.ToGodotPoint(Vector3.Abs(cornerB - cornerA));
            float lengthSquared = extent.LengthSquared();
            Vector3? size = boxValid <= 1 && lengthSquared > 0 && float.IsFinite(lengthSquared) ? extent : null;
            if (!skeletal || reader.Remaining == 0) return (size, []);

            int count = reader.ReadCompactIndex();
            if (count < 0 || count > maxSkeletalMaterials || count > reader.Remaining) return (size, []);
            var materials = new PackageObjectReference[count];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = new(package, reader.ReadCompactIndex());
            return (size, materials);
        }
        catch (InvalidDataException) { return (null, []); }
    }

    public static BsmLevelData LoadMap(
        string mapPath,
        BulkTextureCatalog? originalBulk = null,
        BulkTextureCatalog? remasteredBulk = null,
        bool decodeTextures = true)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var pkg = new UnrealPackage(mapPath);
        var link = BspModelReader.ReadLevelLink(pkg);
        var bspModel = BspModelReader.ReadBspModel(pkg, link.ModelExportRef);

        var materials = new Dictionary<int, ResolvedMaterial>();
        var textureSizes = new Dictionary<int, (int W, int H)>();
        var defaults = CreateClassDefaultsReader(GetOriginalRoot(pkg.FilePath));
        var externalRefs = new Dictionary<PackageObjectReference, int>();
        var textureOwners = new Dictionary<int, PackageObjectReference>();
        const int ImportedTextureAliasBase = 1 << 29;
        var importedTextureAliases = new Dictionary<int, int>();
        var importedTextureAliasByLevelId = new Dictionary<int, int>();
        var externalMaterials = new Dictionary<UnrealPackage,
            (Dictionary<int, ResolvedMaterial> Materials, Dictionary<int, (int W, int H)> TextureSizes)>();

        // 1) Walk placed actors cleanly from ULevel's actual actor list + placed flag
        var staticMeshes = new Dictionary<int, StaticMeshData>();
        var instances = new List<PlacedMeshInstance>(4096);
        var lights = new List<LevelLight>(512);
        var zeroRadiusLightCandidates = new Dictionary<int, LevelLight>();
        var playerStarts = new List<LevelPlayerStart>(8);
        var walkableNodes = new List<Vector3>(512);
        var doors = new List<LevelDoor>(64);
        var triggerZones = new List<LevelTriggerZone>(128);
        var soundZones = new List<LevelSoundZone>(64);
        var ambientSounds = new List<LevelAmbientSound>(64);
        var enemySpawns = new List<LevelEnemySpawn>(64);
        var skeletalMeshes = new Dictionary<int, SkeletalMeshData>();
        var actorsByLabel = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

        // Resolve actor defaults and the script graph before collecting scene metadata and mesh materials.
        var scriptGraph = ScriptGraphReader.Extract(pkg);
        var placement = ReadPlacementMetadata(pkg, link, defaults, scriptGraph: scriptGraph);
        var (propForces, physicalProps) = PropDynamicsReader.Read(pkg, defaults, placement);
        var (interactables, destructibles) = InteractableMetadataReader.Read(pkg, defaults, placement);
        var placementByActor = placement.ToDictionary(actor => actor.Actor.Index);
        var (scriptedNames, scriptedRefs) = FindScriptedActorTargets(scriptGraph);

        // Pre-scan character SkeletalMeshes & first-person weapon StaticMeshes (WP_AI_Wrench / WP_AI_Pistol) in this map
        var splicerMeshPool = new List<int>();
        int turretMeshRef = 0, botMeshRef = 0, bigDaddyMeshRef = 0;
        int? wrenchMeshRef = null, pistolMeshRef = null;

        foreach (var exp in pkg.Exports)
        {
            string ecls = pkg.GetClassName(exp);
            if (ecls.Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
            {
                string fn = pkg.GetFullName(exp.Index);
                bool isSplicer = fn.Contains("Agg_", StringComparison.OrdinalIgnoreCase) ||
                                 fn.Contains("SanderCohen", StringComparison.OrdinalIgnoreCase) ||
                                 fn.Contains("BabyJane", StringComparison.OrdinalIgnoreCase);
                bool isTurret = fn.Contains("TurretMachineGun", StringComparison.OrdinalIgnoreCase);
                bool isBot = fn.Contains("SecurityBot", StringComparison.OrdinalIgnoreCase);
                bool isBigDaddy = fn.Contains("BigDaddy", StringComparison.OrdinalIgnoreCase) ||
                                  fn.Contains("Bouncer", StringComparison.OrdinalIgnoreCase) ||
                                  fn.Contains("Rosie", StringComparison.OrdinalIgnoreCase);
                if ((isSplicer || isTurret || isBot || isBigDaddy) && LoadSkeletalMesh(new(pkg, exp.Index)) > 0)
                {
                    if (isSplicer && !fn.Contains("Corpse", StringComparison.OrdinalIgnoreCase)) splicerMeshPool.Add(exp.Index);
                    if (isTurret && turretMeshRef == 0) turretMeshRef = exp.Index;
                    if (isBot && botMeshRef == 0) botMeshRef = exp.Index;
                    if (isBigDaddy && bigDaddyMeshRef == 0) bigDaddyMeshRef = exp.Index;
                }
            }
            else if (ecls.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase))
            {
                if (wrenchMeshRef is null && exp.Name.Equals("WP_AI_Wrench", StringComparison.OrdinalIgnoreCase))
                    wrenchMeshRef = exp.Index;
                else if (pistolMeshRef is null && exp.Name.Equals("WP_AI_Pistol", StringComparison.OrdinalIgnoreCase))
                    pistolMeshRef = exp.Index;
            }
        }

        // Ensure Wrench & Pistol StaticMeshes and their materials are loaded for first-person viewmodel
        foreach (int? wref in new[] { wrenchMeshRef, pistolMeshRef })
            if (wref is int wr) LoadStaticMesh(new(pkg, wr));

        void RegisterLabel(string? lbl, int exportRef)
        {
            if (string.IsNullOrWhiteSpace(lbl)) return;
            if (!actorsByLabel.TryGetValue(lbl, out var list))
                actorsByLabel[lbl] = list = new List<int>(2);
            list.Add(exportRef);
        }

        var actorSet = GetPlacedActorRefs(pkg, link).ToArray();
        LevelAtmosphere? atmosphere = null;
        var volumes = new List<LevelVolume>(64);
        var zones = new List<ZoneAtmosphereProfile>(32);
        var weatherEffects = new List<PlacedWeatherEffect>(8);
        SkyZoneInfoData? skyZone = null;
        var volumeReader = new VolumeReader(defaults);
        var zoneNumberByActor = VolumeReader.BuildZoneNumberMap(bspModel);

        foreach (int actorRef in actorSet)
        {
            var exp = pkg.GetExport(actorRef);
            if (exp is null) continue;
            placementByActor.TryGetValue(exp.Index, out var actorInfo);
            RegisterLabel(actorInfo?.Label, exp.Index);
            string cls = pkg.GetClassName(exp);

            if (cls.Contains("Script", StringComparison.OrdinalIgnoreCase))
                continue;

            // Skip obvious non-render/non-interactive helper actors for fast map loading
            if (cls is "Model" or "Polys" or "Brush" or "Level" or "LevelInfo"
                or "VisualFXProxyReactiveActor")
                continue;

            PropertyBag props;
            try
            {
                props = PropertyReader.ReadObjectProperties(pkg, exp, out _, isActor: true);
            }
            catch
            {
                continue;
            }

            var sceneProps = actorInfo?.EffectiveProperties.Properties ?? props;
            string? actorLabel = actorInfo is null ? ReadCleanName(props, "Label") : actorInfo.Label;
            if (actorInfo is null) RegisterLabel(actorLabel, exp.Index);
            if (!exp.Name.Equals(actorLabel, StringComparison.OrdinalIgnoreCase))
                RegisterLabel(exp.Name, exp.Index);

            if (cls.Equals("SkyZoneInfo", StringComparison.OrdinalIgnoreCase) ||
                defaults.IsDerivedFrom(pkg, exp.ClassIndex, "SkyZoneInfo"))
            {
                skyZone ??= volumeReader.ReadSkyZoneInfo(pkg, exp, props);
                continue;
            }

            if (cls.Equals("ZoneInfo", StringComparison.OrdinalIgnoreCase) ||
                defaults.IsDerivedFrom(pkg, exp.ClassIndex, "ZoneInfo"))
            {
                if (atmosphere is null)
                {
                    var amb = props.GetColor("CurrentAmbientColorHigh") ?? props.GetColor("NormalPressureAmbientColorHigh");
                    var fog = props.GetColor("DistanceFogColor") ?? props.GetColor("NormalDistanceFogColor");
                    if (amb is not null || fog is not null)
                    {
                        atmosphere = new LevelAtmosphere(
                            amb ?? new UnrealColor(28, 42, 50, 255),
                            fog ?? new UnrealColor(20, 32, 30, 255),
                            props.GetFloat("MaxFogContribution", 0.016f));
                    }
                }
                zones.Add(volumeReader.ReadZoneInfo(pkg, exp, props, zoneNumberByActor.GetValueOrDefault(exp.Index, -1)));
                continue;
            }

            if (cls is "PathNode" or "NavigationPoint")
            {
                if (props.GetVector3("Location") is { } nloc)
                    walkableNodes.Add(UnrealCoords.ToGodotPoint(nloc));
                continue;
            }

            if (cls.Equals("PlayerStart", StringComparison.OrdinalIgnoreCase))
            {
                var loc = props.GetVector3("Location") ?? Vector3.Zero;
                playerStarts.Add(new LevelPlayerStart(exp.Index, exp.Name, UnrealCoords.ToGodotPoint(loc), ReadYaw(props))
                {
                    Enabled = sceneProps.GetBool("bEnabled", true),
                    Label = actorLabel,
                    IsBacktrack = exp.Name.Contains("Backtrack", StringComparison.OrdinalIgnoreCase) ||
                        actorLabel?.Contains("Backtrack", StringComparison.OrdinalIgnoreCase) == true
                });
                continue;
            }

            if (defaults.IsDerivedFrom(pkg, exp.ClassIndex, "Light") ||
                cls.Equals("Light", StringComparison.OrdinalIgnoreCase) ||
                cls.EndsWith("Light", StringComparison.OrdinalIgnoreCase))
            {
                var light = TryBuildLight(exp, sceneProps, allowZeroRadius: true);
                if (light is not null && actorInfo?.EffectiveProperties is { } metadata)
                {
                    if (metadata.GetPropertyOwner("ShadowProjectionMask") is { } owner &&
                        defaults.ResolveExport(new(owner, metadata.Properties.GetObjectRef("ShadowProjectionMask")), pkg) is { } mask)
                    {
                        int textureId = LevelRef(mask);
                        textureOwners.TryAdd(textureId, mask);
                        light = light with
                        {
                            ProjectionTextureRef = textureId,
                            Kind = light.Kind == LevelLightKind.Omni ? LevelLightKind.Spot : light.Kind
                        };
                    }
                    if (metadata.Skins.Count > 0 && metadata.Skins[0].Index != 0 &&
                        defaults.ResolveExport(metadata.Skins[0], pkg) is { Index: > 0 } palette &&
                        palette.Package.GetExport(palette.Index) is { } paletteExp &&
                        palette.Package.GetClassName(paletteExp).Equals("Texture", StringComparison.OrdinalIgnoreCase))
                    {
                        int paletteId = LevelRef(palette);
                        textureOwners.TryAdd(paletteId, palette);
                        light = light with { PaletteTextureRef = paletteId };
                    }
                }
                if (light is not null)
                {
                    light = light with { ZoneNumber = BspModelReader.FindZoneNumberAt(bspModel, light.Position) };

                    if (light.RangeMeters > 0.01f || light.Kind == LevelLightKind.Directional)
                        lights.Add(light);
                    else
                        zeroRadiusLightCandidates[light.ActorExportRef] = light;
                }
                continue;
            }

            if (cls.Equals("TriggerVolume", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("TriggerRadius", StringComparison.OrdinalIgnoreCase))
            {
                var tz = TryBuildTriggerZone(pkg, exp, cls, props, actorLabel, volumeReader);
                if (tz is not null) triggerZones.Add(tz);
                continue;
            }

            if (defaults.IsDerivedFrom(pkg, exp.ClassIndex, "Volume") ||
                cls is "PhysicsVolume" or "FluidVolume" or "BlockingVolume" or "ShockDamageVolume"
                    or "CascadingWaterVolume" or "PathBlockingVolume" or "Volume")
            {
                if (volumeReader.TryReadVolume(pkg, exp, props, actorLabel) is { } vol)
                    volumes.Add(vol);
                continue;
            }

            if (cls.Equals("xWeatherEffect", StringComparison.OrdinalIgnoreCase) ||
                defaults.IsDerivedFrom(pkg, exp.ClassIndex, "xWeatherEffect"))
            {
                var effMeta = actorInfo?.EffectiveProperties ?? defaults.ResolveActor(pkg, exp, props);
                var effProps = effMeta.Properties;
                var wloc = effProps.GetVector3("Location") ?? props.GetVector3("Location") ?? Vector3.Zero;
                var wpos = UnrealCoords.ToGodotPoint(wloc);
                int wZone = BspModelReader.FindZoneNumberAt(bspModel, wpos);
                byte weatherType = (byte)Math.Clamp(effProps.GetInt("WeatherType", 1), 0, 255);
                int numParticles = Math.Clamp(effProps.GetInt("numParticles", 200), 1, 2048);
                float maxEyeDist = MathF.Max(0.5f, effProps.GetFloat("maxPclEyeDist", 590f) * UnrealCoords.UnitToMeters);
                float spawnDist = MathF.Max(1.0f, effProps.GetFloat("SpawnDistance", 1000f) * UnrealCoords.UnitToMeters);
                float fadeInDist = MathF.Max(0f, effProps.GetFloat("FadeInDistance", 0f) * UnrealCoords.UnitToMeters);
                float minClipDist = MathF.Max(0f, effProps.GetFloat("MinClipDistance", 0f) * UnrealCoords.UnitToMeters);
                var (speedMinUu, speedMaxUu) = ReadRangeStruct(effMeta.GetPropertyOwner("speed") ?? pkg, effProps, "speed", 5f, 10f);
                var (lifeMin, lifeMax) = ReadRangeStruct(effMeta.GetPropertyOwner("Life") ?? pkg, effProps, "Life", 5f, 6f);
                var (sizeMinUu, sizeMaxUu) = ReadRangeStruct(effMeta.GetPropertyOwner("Size") ?? pkg, effProps, "Size", 100f, 200f);
                var rawSpawnVel = effProps.GetVector3("spawnVel") ?? new Vector3(0f, 0f, -1f);
                var spawnVel = UnrealCoords.ToGodotPoint(rawSpawnVel);
                int numCols = Math.Max(1, (int)MathF.Round(effProps.GetFloat("numCols", effProps.GetInt("numCols", 1))));
                int numRows = Math.Max(1, (int)MathF.Round(effProps.GetFloat("numRows", effProps.GetInt("numRows", 1))));
                bool onlyInZone = effProps.GetBool("OnlyPlayInZone", false);
                bool unlit = effProps.GetBool("bUnlit", true);
                float wDrawScale = effProps.GetFloat("DrawScale", 1f);
                if (!float.IsFinite(wDrawScale) || MathF.Abs(wDrawScale) < 1e-4f) wDrawScale = 1f;
                var skinMats = LoadSkinMaterials(effMeta);
                int matRef = skinMats.FirstOrDefault(id => id > 0);
                weatherEffects.Add(new PlacedWeatherEffect(
                    exp.Index,
                    exp.Name,
                    cls,
                    actorLabel,
                    wpos,
                    wZone,
                    weatherType,
                    numParticles,
                    maxEyeDist,
                    spawnDist,
                    fadeInDist,
                    minClipDist,
                    MathF.Max(0.01f, speedMinUu * UnrealCoords.UnitToMeters),
                    MathF.Max(0.01f, speedMaxUu * UnrealCoords.UnitToMeters),
                    MathF.Max(0.25f, lifeMin),
                    MathF.Max(0.25f, lifeMax),
                    MathF.Max(0.02f, sizeMinUu * UnrealCoords.UnitToMeters),
                    MathF.Max(0.02f, sizeMaxUu * UnrealCoords.UnitToMeters),
                    spawnVel,
                    numCols,
                    numRows,
                    onlyInZone,
                    unlit,
                    matRef,
                    wDrawScale));
                continue;
            }

            if (cls.Equals("SoundMarker", StringComparison.OrdinalIgnoreCase))
            {
                if (sceneProps.GetVector3("Location") is { } sloc)
                {
                    float rad = Math.Clamp(sceneProps.GetFloat("CollisionRadius", 40f) * UnrealCoords.UnitToMeters, 0.15f, 45f);
                    float halfH = Math.Clamp(sceneProps.GetFloat("CollisionHeight", 40f) * UnrealCoords.UnitToMeters, 0.15f, 45f);
                    string? s1 = CleanSchema(sceneProps.GetString("Schema1"));
                    string? s2 = CleanSchema(sceneProps.GetString("Schema2"));
                    if (s1 is not null || s2 is not null)
                        soundZones.Add(new LevelSoundZone(exp.Index, exp.Name, actorLabel ?? exp.Name,
                            UnrealCoords.ToGodotPoint(sloc), rad, s1, s2)
                        { HalfHeightMeters = halfH });
                }
                continue;
            }

            if (cls.Equals("AmbientSound", StringComparison.OrdinalIgnoreCase) ||
                defaults.IsDerivedFrom(pkg, exp.ClassIndex, "AmbientSound"))
            {
                if (sceneProps.GetVector3("Location") is { } aloc)
                {
                    string? tag = CleanSchema(sceneProps.GetString("Tag")) ?? CleanSchema(actorLabel);
                    if (tag is not null)
                        ambientSounds.Add(new LevelAmbientSound(exp.Index, exp.Name, cls,
                            actorLabel ?? exp.Name, tag, UnrealCoords.ToGodotPoint(aloc)));
                }
                continue;
            }

            // Detect placed Door actors (BulkheadDoors, WelcomeDoors, AccordianGateDoor, SlidingStoreDoors, LoadRoomDoor, etc.)
            if (cls.Contains("Door", StringComparison.OrdinalIgnoreCase) &&
                !cls.Contains("Switch", StringComparison.OrdinalIgnoreCase) &&
                !cls.Contains("Buckle", StringComparison.OrdinalIgnoreCase) &&
                props.GetVector3("Location") is { } dloc)
            {
                var drot = props.GetRotator("Rotation") ?? new UnrealRotator(0, 0, 0);
                var (_, dfwd, _, _) = UnrealCoords.ComputeActorTransform(Vector3.Zero, drot, 1f, Vector3.One, Vector3.Zero);
                float dyaw = MathF.Atan2(-dfwd.X, -dfwd.Z);
                float width = Math.Clamp(props.GetFloat("PathCollisionRadius", 85f) * 2f * UnrealCoords.UnitToMeters, 1.4f, 4.2f);
                float height = Math.Clamp(props.GetFloat("CollisionHeight", 125f) * 2f * UnrealCoords.UnitToMeters, 2.2f, 4.2f);
                bool locked = props.GetBool("bLocked", false);
                doors.Add(new LevelDoor(exp.Index, exp.Name, cls, actorLabel ?? exp.Name, UnrealCoords.ToGodotPoint(dloc), dyaw, width, height, locked)
                {
                    BlocksPlayers = sceneProps.GetBool("bBlockPlayers", true),
                    SpecialLitChannel = sceneProps.GetInt("SpecialLitChannel", 0)
                });
            }
            else if (TryClassifyEnemySpawn(cls) is { } ekind && props.GetVector3("Location") is { } eloc)
            {
                var erot = props.GetRotator("Rotation") ?? new UnrealRotator(0, 0, 0);
                var (_, efwd, _, _) = UnrealCoords.ComputeActorTransform(Vector3.Zero, erot, 1f, Vector3.One, Vector3.Zero);
                float eyaw = MathF.Atan2(-efwd.X, -efwd.Z);
                int skelRef = props.GetObjectRef("Mesh", 0);
                if (skelRef <= 0 || !skeletalMeshes.ContainsKey(skelRef))
                {
                    skelRef = ekind switch
                    {
                        EnemySpawnKind.Turret => turretMeshRef,
                        EnemySpawnKind.SecurityBot => botMeshRef,
                        EnemySpawnKind.BigDaddy => bigDaddyMeshRef != 0 ? bigDaddyMeshRef : (splicerMeshPool.Count > 0 ? splicerMeshPool[0] : 0),
                        _ => splicerMeshPool.Count > 0 ? splicerMeshPool[enemySpawns.Count % splicerMeshPool.Count] : 0
                    };
                }
                enemySpawns.Add(new LevelEnemySpawn(exp.Index, exp.Name, cls, actorLabel ?? exp.Name, ekind,
                    UnrealCoords.ToGodotPoint(eloc), eyaw, skelRef)
                {
                    IsScriptedActor = !cls.EndsWith("Spawner", StringComparison.OrdinalIgnoreCase) ||
                        scriptedRefs.Contains(exp.Index) || scriptedNames.Contains(exp.Name) ||
                        actorLabel is not null && scriptedNames.Contains(actorLabel),
                    InitiallyHidden = sceneProps.GetBool("bHidden") || sceneProps.GetBool("bStartHidden"),
                    AttachTag = ReadCleanName(sceneProps, "AttachTag"),
                    Tag = ReadCleanName(sceneProps, "Tag")
                });
            }

            int meshRef = LoadStaticMesh(new(pkg, props.GetObjectRef("StaticMesh")));
            if (meshRef <= 0) continue;
            var mesh = staticMeshes[meshRef];

            bool hidden = props.GetBool("bHidden", false);
            bool blockActors = props.GetBool("bBlockActors", true);
            bool blockPlayers = props.GetBool("bBlockPlayers", true);
            bool collideActors = props.GetBool("bCollideActors", true);
            bool collidable = !mesh.NeverCollide && collideActors && (blockActors || blockPlayers) &&
                              mesh.Sections.Any(s => s.EnableCollision);

            var locVec = props.GetVector3("Location") ?? Vector3.Zero;
            var rotVal = props.GetRotator("Rotation") ?? new UnrealRotator(0, 0, 0);
            float scale = props.GetFloat("DrawScale", 1f);
            var scale3 = props.GetVector3("DrawScale3D") ?? Vector3.One;
            var prePivot = props.GetVector3("PrePivot") ?? Vector3.Zero;
            if (!float.IsFinite(scale) || Math.Abs(scale) < 1e-4f) scale = 1f;

            var (pos, bx, by, bz) = UnrealCoords.ComputeActorTransform(locVec, rotVal, scale, scale3, prePivot);
            instances.Add(new PlacedMeshInstance(
                exp.Index, exp.Name, cls, actorLabel, meshRef,
                pos, bx, by, bz, !hidden, collidable)
            {
                MaterialOverrideRefs = LoadSkinMaterials(actorInfo?.EffectiveProperties),
                MaterialLightBindings = ReadMaterialLightBindings(pkg, defaults, sceneProps),
                AttachTag = ReadCleanName(sceneProps, "AttachTag"),
                Tag = ReadCleanName(sceneProps, "Tag"),
                SpecialLitChannel = sceneProps.GetInt("SpecialLitChannel", 0)
            });
        }

        var seenStaticActors = new HashSet<int>();
        foreach (var inst in instances)
            seenStaticActors.Add(inst.ActorExportRef);

        // 2) Resolve remaining meshes, including attachments, before decoding their textures.
        var doorActorRefs = new HashSet<int>(doors.Select(d => d.ActorExportRef));
        var enemyActorRefs = new HashSet<int>(enemySpawns.Select(e => e.ActorExportRef));

        foreach (var info in placement)
        {
            var props = info.EffectiveProperties.Properties;
            if (info.StaticMesh is { } smRef && smRef.Package == pkg)
            {
                int meshRef = LoadStaticMesh(smRef);
                if (meshRef > 0 && !doorActorRefs.Contains(info.Actor.Index) &&
                    !enemyActorRefs.Contains(info.Actor.Index) && seenStaticActors.Add(info.Actor.Index))
                {
                    var smData = staticMeshes[meshRef];
                    bool col = !smData.NeverCollide && info.Collidable && smData.Sections.Any(s => s.EnableCollision);
                    instances.Add(new PlacedMeshInstance(
                        info.Actor.Index, info.Actor.Name, info.ClassName, info.Label, meshRef,
                        info.Position, info.BasisX, info.BasisY, info.BasisZ, info.Visible, col)
                    {
                        MaterialOverrideRefs = LoadSkinMaterials(info.EffectiveProperties),
                        MaterialLightBindings = ReadMaterialLightBindings(pkg, defaults, props),
                        AttachTag = ReadCleanName(props, "AttachTag"),
                        Tag = ReadCleanName(props, "Tag"),
                        SpecialLitChannel = props.GetInt("SpecialLitChannel", 0)
                    });
                }
            }

            if (info.SkeletalMesh is { } skRef && skRef.Package == pkg)
                LoadSkeletalMesh(skRef);
        }

        // Preserve zero-radius Light actors referenced by MaterialColorFromLight bindings
        // (e.g. emissive docking-ring / fixture drivers with LightRadius == 0 and LightBrightness > 0).
        if (zeroRadiusLightCandidates.Count > 0)
        {
            var promotedBoundLights = new HashSet<int>();
            foreach (var inst in instances)
            {
                if (inst.MaterialLightBindings is not { Count: > 0 } bindings) continue;
                foreach (var binding in bindings)
                {
                    if (zeroRadiusLightCandidates.TryGetValue(binding.LightExportRef, out var driverLight) &&
                        promotedBoundLights.Add(binding.LightExportRef))
                    {
                        lights.Add(driverLight);
                    }
                }
            }
        }

        var doorSoundSchemas = ReadDoorSoundSchemas(pkg);

        for (int i = 0; i < doors.Count; i++)
        {
            var door = doors[i];
            if (placementByActor.TryGetValue(door.ActorExportRef, out var info) && info.IsDoor)
                doors[i] = WithDoorMetadata(door, info);
        }

        // Also register any door discovered via ClassDefaults inheritance (e.g. ShockDoor subclasses whose name didn't contain "Door")
        foreach (var info in placement)
        {
            if (!info.IsDoor || doorActorRefs.Contains(info.Actor.Index)) continue;
            doorActorRefs.Add(info.Actor.Index);
            var rot = info.EffectiveProperties.Properties.GetRotator("Rotation") ?? new UnrealRotator(0, 0, 0);
            var (_, dfwd, _, _) = UnrealCoords.ComputeActorTransform(Vector3.Zero, rot, 1f, Vector3.One, Vector3.Zero);
            float dyaw = MathF.Atan2(-dfwd.X, -dfwd.Z);
            float width = info.BoundsSizeMeters is { } bs ? Math.Clamp(MathF.Max(bs.X, bs.Z), 1.0f, 6.0f) : 2.0f;
            float height = info.BoundsSizeMeters is { } bh ? Math.Clamp(bh.Y, 1.8f, 5.0f) : 2.5f;
            doors.Add(WithDoorMetadata(new LevelDoor(
                info.Actor.Index, info.Actor.Name, info.ClassName, info.Label ?? info.Actor.Name,
                info.Position, dyaw, width, height, info.IsLocked), info));
        }

        var archetypeList = ReadArchetypes().ToList();
        var archetypes = archetypeList.ToLookup(archetype => archetype.Pawn);
        var archetypesByName = archetypeList.ToLookup(archetype => archetype.Name, StringComparer.OrdinalIgnoreCase);
        var spawnedAiRagdolls = AiRagdollBinding.Read(pkg, scriptGraph, defaults,
            pawn => archetypes[pawn].Select(archetype => new PackageObjectReference(pkg, archetype.Properties.GetObjectRef("Mesh"))),
            source => skeletalMeshes.GetValueOrDefault(LoadSkeletalMesh(source)));
        var spawnedAiVisuals = ReadSpawnedAiVisuals();
        for (int i = 0; i < enemySpawns.Count; i++)
        {
            var spawn = enemySpawns[i];
            if (!placementByActor.TryGetValue(spawn.ActorExportRef, out var info)) continue;
            enemySpawns[i] = WithEnemyMetadata(spawn, info);
        }

        var aliveBindings = EffectsCatalogReader.ReadAliveVisualSpawns(pkg, defaults);
        var aliveSources = aliveBindings.Select(binding => binding.SourceClassName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var actorAnchors = placement.Select(info => ReadCleanName(info.EffectiveProperties.Properties, "AttachTag"))
            .Concat(scriptGraph.Nodes.SelectMany(node => node.Properties)
                .Where(field => field.Key is "MarkerLabel" or "DestinationLabel" or "TargetActorLabel" or "SpawnLocationLabel")
                .Select(field => field.Value as string))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skeletalPlacements = new List<PlacedSkeletalInstance>();
        foreach (var info in placement)
        {
            if (info.SkeletalMesh is not { } mesh) continue;
            if (doorActorRefs.Contains(info.Actor.Index) || enemyActorRefs.Contains(info.Actor.Index)) continue;
            var effective = info.EffectiveProperties;
            string? attachTag = ReadCleanName(effective.Properties, "AttachTag");
            string? tag = ReadCleanName(effective.Properties, "Tag");
            Vector3? visualOrigin = ReadVisualOrigin(info, mesh, attachTag, tag);
            bool isSkeletalDecoration = defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "SkeletalDecoration");
            bool playsOnStartup = effective.Properties.GetBool("bPlayOnStartup");
            bool hasStartupLoopGroup = HasStartupLoopGroup(
                effective.GetPropertyOwner("ScriptedSequence") ?? pkg, effective.Properties);
            skeletalPlacements.Add(new(info.Actor.Index, info.Actor.Name, info.ClassName, info.Label,
                mesh.Index, info.Position, info.BasisX, info.BasisY, info.BasisZ, info.Visible, info.Collidable)
            {
                MeshReference = mesh,
                MaterialReferences = info.SkeletalMaterialReferences,
                MaterialOverrideRefs = LoadSkinMaterials(effective),
                AttachTag = attachTag,
                Tag = tag,
                Attachments = LoadAttachments(effective),
                ScriptedSequenceSteps = info.ScriptedSequenceSteps,
                StartingPoseAnimation = ReadStartingAnimation(effective.GetPropertyOwner("StartingPose") ?? pkg,
                    effective.Properties) ?? ReadCleanName(effective.Properties, "DefaultAnimation"),
                VisualMeshOriginMeters = visualOrigin,
                SpecialLitChannel = effective.Properties.GetInt("SpecialLitChannel", 0),
                IsSkeletalDecoration = isSkeletalDecoration,
                PlaysOnStartup = playsOnStartup,
                HasStartupLoopGroup = hasStartupLoopGroup
            });
        }

        var cameraBots = SecurityCameraBot.Read(pkg, defaults, placement, LoadSkeletalMesh, LoadMeshMaterial);
        var aliveVisualSpawns = aliveBindings.Select(ResolveSpawnBinding).ToArray();
        var spawnedVisualSpawns = EffectsCatalogReader.ReadSpawnedVisualSpawns(pkg, defaults)
            .Select(ResolveSpawnBinding).ToArray();

        // Preload script-referenced swap/switch materials (e.g. ActionChangeSkinAtIndex, ActionSetMaterialSwitchIndex)
        foreach (var node in scriptGraph.Nodes)
        {
            if (node.Properties.TryGetValue("Material", out var matObj) && matObj is int matRef && matRef > 0)
                LoadMeshMaterial(pkg, matRef);
        }

        AliveVisualSpawnBinding ResolveSpawnBinding(AliveVisualSpawnBinding binding)
        {
            IReadOnlyList<int>? skinMaterialRefs = binding.DefaultSkinReferences is { Count: > 0 } skinRefs
                ? skinRefs.Select(s => s.Index != 0 ? Math.Max(0, LoadMeshMaterial(s.Package, s.Index)) : 0).ToArray()
                : binding.DefaultSkinMaterialRefs;
            int paletteRef = binding.SpawnedLightPaletteRef;
            if (binding.SpawnedLightPaletteReference is { Index: > 0 } paletteSource)
            {
                paletteRef = LevelRef(paletteSource);
                textureOwners.TryAdd(paletteRef, paletteSource);
            }
            return binding with
            {
                SkeletalMeshRef = LoadSkeletalMesh(binding.SkeletalMeshReference),
                StaticMeshRef = LoadStaticMesh(binding.StaticMeshReference),
                SpawnedLightPaletteRef = paletteRef,
                DefaultSkinMaterialRefs = skinMaterialRefs
            };
        }

        Vector3? ReadVisualOrigin(ActorPlacementMetadata info, PackageObjectReference mesh, string? attachTag, string? tag)
        {
            bool Matches(HashSet<string> names) => names.Contains(info.Actor.Name) ||
                info.Label is not null && names.Contains(info.Label) || tag is not null && names.Contains(tag);

            if (info.Collidable || attachTag is not null || physicalProps.ContainsKey(info.Actor.Index) ||
                aliveSources.Contains(info.ClassName) || Matches(actorAnchors) ||
                !(info.ScriptedSequenceSteps.Count > 0 || scriptedRefs.Contains(info.Actor.Index) || Matches(scriptedNames)) ||
                !defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "ReactiveAnimatedMesh") ||
                defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "Pawn") ||
                defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "Mover") ||
                defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "ScriptableMover"))
                return null;

            var geometry = mesh.Package == pkg ? skeletalMeshes.GetValueOrDefault(mesh.Index)
                : SkeletalMeshReader.TryRead(mesh.Package, mesh.Index);
            return geometry?.LocalOriginMeters is { } origin && origin != Vector3.Zero ? origin : null;
        }
        var scriptedHandAttachmentVisuals = LoadScriptedHandAttachmentVisuals();
        const string dischargeSpec = "ElectricBoltUsed";
        const string idleClip = "ElectrokineticBolt_Fidget";
        const string castClip = "ElectrokineticBolt_Fire";
        bool hasDischargeSpec = pkg.Exports.Any(export =>
            export.Name.Equals(dischargeSpec, StringComparison.OrdinalIgnoreCase) &&
            pkg.GetClassName(export).Equals("VisualEffectSpecification", StringComparison.OrdinalIgnoreCase));
        string? equippedIdle = null;
        EquippedElectroBoltCastBinding? equippedCast = null;
        NativeFirstPersonRig? nativePlayerHands = null;
        EffectsCatalog? handEffects = null;
        IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>> handNotifies =
            new Dictionary<string, IReadOnlyList<AnimationEffectNotify>>(StringComparer.OrdinalIgnoreCase);
        var handEffectMaterials = new Dictionary<PackageObjectReference, int>();
        if (NativeFirstPersonRig.ResolvePlayerHands(pkg, defaults, out var handsClass) is { } hands)
        {
            nativePlayerHands = NativeFirstPersonRig.TryRead(hands, LoadSkinMaterials(handsClass), LoadMeshMaterial);
            if (nativePlayerHands is not null && hands.Package.GetExport(hands.Index) is { } handMesh &&
                (hasDischargeSpec || scriptGraph.Nodes.Any(node => node.ClassName == "ActionPlayScriptedHandAnimation")))
            {
                handEffects = EffectsCatalogReader.Read(pkg, defaults);
                string skeleton = hands.Package.GetFullName(handMesh.Outer);
                handNotifies = AnimationEffectNotifyReader.Read(hands.Package, skeleton, defaults);
                if (hasDischargeSpec && nativePlayerHands.Rig.TryReadClip(castClip, out var fire) &&
                    AnimationEffectNotifyReader.ReadAbilityRelease(hands.Package, skeleton, castClip, defaults) is > 0f and var release &&
                    release < fire.DurationSeconds)
                    equippedCast = new(castClip, release);
                var authoredClips = scriptGraph.Nodes.Where(node => node.ClassName == "ActionPlayScriptedHandAnimation")
                    .Select(node => node.Properties.GetValueOrDefault("HandAnimation")?.ToString())
                    .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (hasDischargeSpec && handNotifies.TryGetValue(idleClip, out var idleNotifies) &&
                    idleNotifies.Where(notify => !notify.Untrigger)
                        .SelectMany(notify => handEffects.TryGetFirstPersonVisuals(notify.EventName))
                        .Any(binding => binding.AutoResetDelaySeconds is not null &&
                                        binding.Emitters.Any(emitter => emitter.Kind == FirstPersonEmitterKind.Beam)) &&
                    nativePlayerHands.Rig.TryReadClip(idleClip, out _))
                {
                    authoredClips.Add(idleClip);
                    equippedIdle = idleClip;
                }
                foreach (var binding in handNotifies.Where(pair => authoredClips.Contains(pair.Key)).SelectMany(pair => pair.Value)
                             .SelectMany(notify => handEffects.TryGetFirstPersonVisuals(notify.EventName)).Distinct())
                {
                    if (binding.OverlayMaterial is { } overlay) LoadHandEffectMaterial(overlay);
                    foreach (var emitter in binding.Emitters) LoadHandEffectMaterial(emitter.Material);
                }
            }
        }

        if (handEffects is null &&
            (hasDischargeSpec || scriptGraph.Nodes.Any(node => node.ClassName == "ActionPlayEffect")))
            handEffects = EffectsCatalogReader.Read(pkg, defaults);
        if (handEffects is not null)
        {
            foreach (var list in handEffects.VisualEffects.Values)
            {
                foreach (var v in list)
                {
                    if (v.SpawnedMesh is { } spawnedMesh)
                        LoadStaticMesh(spawnedMesh.StaticMeshReference);
                }
            }
        }
        var equippedDischarge = handEffects?.TryGetFirstPersonVisuals("ElectricBoltAbility")
            .FirstOrDefault(binding => binding.SpecName.Equals(dischargeSpec, StringComparison.OrdinalIgnoreCase));
        if (equippedDischarge is not null)
            foreach (var emitter in equippedDischarge.Emitters)
                LoadHandEffectMaterial(emitter.Material);
        var electroBoltImpact = hasDischargeSpec ? EffectsCatalogReader.ReadElectroBoltSurfaceImpact(pkg, defaults) : null;
        if (electroBoltImpact is not null)
            foreach (var emitter in electroBoltImpact.FlashEmitters)
                LoadHandEffectMaterial(emitter.Material);

        // 3) Resolve all BSP materials and build BSP render + collision geometry
        foreach (var surf in bspModel.Surfaces)
            if (surf.MaterialRef > 0)
                MaterialReader.Resolve(pkg, surf.MaterialRef, materials, textureSizes, resolveExternalTexture: ResolveImportTexture);

        var (bspSurfaces, bspCollision) = BspModelReader.BuildGeometry(bspModel, matRef =>
        {
            if (matRef > 0 && materials.TryGetValue(matRef, out var mat))
                return (mat.SourceWidth, mat.SourceHeight);
            return (256, 256);
        });

        var placedEmitters = EmitterReader.ReadPlacedEmitters(
            pkg, actorSet, defaults, ResolveEmitterMaterialTexture, LoadStaticMesh, LoadMeshMaterial);
        var effectEmitters = EmitterReader.ReadEffectEmitters(
            pkg, defaults, ResolveEmitterMaterialTexture, LoadStaticMesh, LoadMeshMaterial);

        // 4) Decode all unique referenced textures directly into DXT/RGBA (Remastered HiRes overlay -> Original Bulk -> Inline)
        var textures = new Dictionary<int, DecodedTexture>();
        int remCount = 0, origBulkCount = 0, inlineCount = 0;

        if (decodeTextures)
        {
            var projectorRefs = lights.Select(light => light.ProjectionTextureRef).Where(id => id > 0).ToArray();
            var lightPaletteRefs = new HashSet<int>();
            foreach (var l in lights)
                if (l.PaletteTextureRef > 0) lightPaletteRefs.Add(l.PaletteTextureRef);
            foreach (var spawn in aliveVisualSpawns.Concat(spawnedVisualSpawns))
                if (spawn.SpawnedLightPaletteRef > 0) lightPaletteRefs.Add(spawn.SpawnedLightPaletteRef);
            // Also decode 1D Skins[0] light-palette textures referenced by Light subclasses in this package
            // (used by dynamically spawned LT_TextureLoop/LT_TextureOnce visual effect lights).
            foreach (var exp in pkg.Exports)
            {
                if (exp.ClassIndex != 0 || !defaults.IsDerivedFrom(pkg, exp.Index, "Light"))
                    continue;
                var clsDefaults = defaults.ResolveClass(pkg, exp.Index);
                if (clsDefaults.Skins.Count > 0 && clsDefaults.Skins[0].Index != 0 &&
                    defaults.ResolveExport(clsDefaults.Skins[0], pkg) is { Index: > 0 } pal &&
                    pal.Package.GetExport(pal.Index) is { } palExp &&
                    pal.Package.GetClassName(palExp).Equals("Texture", StringComparison.OrdinalIgnoreCase))
                {
                    int palId = LevelRef(pal);
                    textureOwners.TryAdd(palId, pal);
                    lightPaletteRefs.Add(palId);
                }
            }
            // Also decode any Texture exports assigned dynamically to light Skins via ActionSetProperty.
            var dynamicSkinTexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in scriptGraph.Nodes)
            {
                if (!node.ClassName.Equals("ActionSetProperty", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? prop = node.Properties.TryGetValue("Property", out var pr) ? pr?.ToString() : null;
                if (!string.Equals(prop, "Skins", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? rawVal = node.Properties.TryGetValue("NewValue", out var nv) ? nv?.ToString() : null;
                if (string.IsNullOrWhiteSpace(rawVal))
                    continue;
                string trimmed = rawVal.Trim();
                int q0 = trimmed.IndexOf('\'');
                int q1 = trimmed.LastIndexOf('\'');
                if (q0 >= 0 && q1 > q0 + 1)
                    trimmed = trimmed[(q0 + 1)..q1].Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                    dynamicSkinTexNames.Add(trimmed);
            }
            if (dynamicSkinTexNames.Count > 0)
            {
                foreach (var exp in pkg.Exports)
                {
                    if (!pkg.GetClassName(exp).Equals("Texture", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (dynamicSkinTexNames.Contains(exp.Name) ||
                        dynamicSkinTexNames.Contains(pkg.GetFullName(exp.Index)))
                    {
                        lightPaletteRefs.Add(exp.Index);
                    }
                }
            }
            var emitterTexRefs = placedEmitters.SelectMany(emitter => emitter.SubEmitters).Select(sub => sub.TextureRef)
                .Concat(effectEmitters.Values.SelectMany(template => template.SubEmitters).Select(sub => sub.TextureRef));
            var texRefs = projectorRefs.Concat(lightPaletteRefs)
                .Concat(materials.Values.SelectMany(MaterialTextureRefs))
                .Concat(emitterTexRefs)
                .Where(id => id > 0).ToHashSet();

            var rejectedRemasteredRefs = new HashSet<int>();
            foreach (int tref in texRefs)
            {
                var source = textureOwners.GetValueOrDefault(tref, new(pkg, tref));
                var decoded = TextureReader.TryDecode(source.Package, source.Index, originalBulk, remasteredBulk, out bool remRejected);
                if (remRejected) rejectedRemasteredRefs.Add(tref);
                if (decoded is null) continue;
                textures[tref] = source.Package == pkg ? decoded : decoded with { ExportRef = tref };
            }

            if (rejectedRemasteredRefs.Count > 0)
            {
                ApplyRejectedMaterialTextureFallbacks(materials, textures, rejectedRemasteredRefs,
                    projectorRefs, pkg.Exports.Count + externalRefs.Count + 1,
                    tref =>
                    {
                        var source = textureOwners.GetValueOrDefault(tref, new(pkg, tref));
                        return TextureReader.TryDecode(source.Package, source.Index, originalBulk, null);
                    });
            }

            foreach (var texture in textures.Values)
            {
                switch (texture.Origin)
                {
                    case TextureDataOrigin.RemasteredBulk: remCount++; break;
                    case TextureDataOrigin.OriginalBulk: origBulkCount++; break;
                    case TextureDataOrigin.Inline: inlineCount++; break;
                }
            }
        }

        var markers = BuildMarkers(pkg, defaults, placement);
        sw.Stop();
        var stats = new LevelLoadStats(
            pkg.PackageName,
            actorSet.Length,
            staticMeshes.Count,
            instances.Count,
            bspSurfaces.Count,
            bspCollision.Length / 3,
            lights.Count,
            materials.Count,
            textures.Count,
            remCount,
            origBulkCount,
            inlineCount,
            scriptGraph.Scripts.Count,
            sw.Elapsed.TotalMilliseconds);

        return new BsmLevelData(
            pkg.PackageName, pkg.FilePath, pkg,
            bspSurfaces, bspCollision, staticMeshes, instances, lights, playerStarts, walkableNodes,
            doors, interactables, triggerZones, soundZones, enemySpawns, skeletalMeshes,
            wrenchMeshRef, pistolMeshRef, actorsByLabel, scriptGraph,
            materials, textures, stats)
        {
            PlacementMetadata = placement,
            SecurityCameraBots = cameraBots,
            SpawnedAiRagdolls = spawnedAiRagdolls,
            SpawnedAiVisuals = spawnedAiVisuals,
            PropForces = propForces,
            PhysicalProps = physicalProps,
            Destructibles = destructibles,
            PlacedSkeletalInstances = skeletalPlacements,
            ScriptedHandAttachmentVisuals = scriptedHandAttachmentVisuals,
            NativePlayerHands = nativePlayerHands,
            EquippedElectroBoltIdleClip = equippedIdle,
            EquippedElectroBoltCast = equippedCast,
            EquippedElectroBoltDischarge = equippedDischarge,
            ElectroBoltSurfaceImpact = electroBoltImpact,
            PlayerHandEffectsCatalog = handEffects,
            PlayerHandEffectNotifies = handNotifies,
            PlayerHandEffectMaterials = handEffectMaterials,
            AliveVisualSpawnBindings = Array.AsReadOnly(aliveVisualSpawns),
            SpawnedVisualSpawnBindings = Array.AsReadOnly(spawnedVisualSpawns),
            MarkersByLabel = markers,
            Atmosphere = atmosphere,
            Volumes = volumes,
            Zones = zones,
            SkyZone = skyZone,
            PlacedEmitters = placedEmitters,
            EffectEmitters = effectEmitters,
            WeatherEffects = weatherEffects,
            AmbientSounds = ambientSounds
        };

        static string? CleanSchema(string? raw) =>
            string.IsNullOrWhiteSpace(raw) || raw.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)
                ? null : raw.Trim();

        LevelDoor WithDoorMetadata(LevelDoor door, ActorPlacementMetadata info)
        {
            var metadata = info.EffectiveProperties;
            var fullDoorProps = ResolveActorFullProperties(pkg, info.Actor, metadata.Properties);
            bool isShockDoor = defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "ShockDoor");
            bool hasUsedReactions = fullDoorProps.Contains("UsedReactions");
            bool showHudElements = !fullDoorProps.TryGet("bShowHudElements", out var hudProp) ||
                                   hudProp.Value is not bool bHud || bHud;
            bool canBeUsed = fullDoorProps.GetBool("bCanBeUsed", true) &&
                             !fullDoorProps.GetBool("bOnlyOpenWithScript", false) &&
                             !fullDoorProps.GetBool("bDisabled", false) &&
                             (isShockDoor || hasUsedReactions || showHudElements);
            bool blocksPlayers = fullDoorProps.GetBool("bBlockPlayers", true);

            var (openSchema, closeSchema) = ResolveDoorSoundSchemas(pkg, info.Actor.ClassIndex, doorSoundSchemas, fullDoorProps);

            return door with
            {
                InitiallyLocked = info.IsLocked,
                StaticMeshRef = LoadStaticMesh(info.StaticMesh),
                SkeletalMeshRef = LoadSkeletalMesh(info.SkeletalMesh),
                MeshReference = info.SkeletalMesh,
                MaterialOverrideRefs = LoadSkinMaterials(metadata),
                BasisX = info.BasisX,
                BasisY = info.BasisY,
                BasisZ = info.BasisZ,
                BoundsSizeMeters = info.BoundsSizeMeters,
                LinkedSwitchLabel = info.LinkedSwitchLabel,
                IsShockable = info.IsShockable,
                Attachments = LoadAttachments(metadata),
                OpenAnimationName = ReadCleanName(metadata.Properties, "OpenAnimationName"),
                CloseAnimationName = ReadCleanName(metadata.Properties, "CloseAnimationName"),
                CanBeUsed = canBeUsed,
                BlocksPlayers = blocksPlayers,
                OpenSoundSchema = openSchema,
                CloseSoundSchema = closeSchema,
                ScriptedSequenceSteps = info.ScriptedSequenceSteps,
                SpecialLitChannel = fullDoorProps.GetInt("SpecialLitChannel", door.SpecialLitChannel)
            };
        }

        LevelEnemySpawn WithEnemyMetadata(LevelEnemySpawn spawn, ActorPlacementMetadata info)
        {
            bool isPassive = defaults.IsDerivedFrom(pkg, info.Actor.ClassIndex, "ScriptedAI");
            ActorPropertyMetadata metadata = info.EffectiveProperties;
            EnemyArchetype? chosenArchetype = null;
            var mesh = info.SkeletalMesh;
            int meshRef = LoadSkeletalMesh(mesh);
            if (meshRef == 0)
            {
                var overrideNames = ReadArchetypeOverrides(metadata);
                foreach (var pawn in ReadSpawnClasses(metadata))
                {
                    var pawnMetadata = defaults.ResolveClass(pawn.Package, pawn.Index);
                    var candidates = archetypes[pawn];
                    var preferred = overrideNames.SelectMany(name => candidates.Where(candidate =>
                        candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                    foreach (var candidate in preferred.Concat(candidates).Distinct())
                    {
                        var candidateMesh = defaults.ResolveExport(new(pkg, candidate.Properties.GetObjectRef("Mesh")), pkg);
                        int candidateRef = LoadSkeletalMesh(candidateMesh);
                        if (candidateRef == 0) continue;
                        mesh = candidateMesh;
                        meshRef = candidateRef;
                        chosenArchetype = candidate;
                        break;
                    }

                    if (meshRef == 0)
                    {
                        mesh = defaults.ResolveExport(pawnMetadata.SkeletalMesh, pkg);
                        meshRef = LoadSkeletalMesh(mesh);
                    }
                    if (meshRef > 0)
                    {
                        isPassive |= defaults.IsDerivedFrom(pawn.Package, pawn.Index, "ScriptedAI");
                        metadata = pawnMetadata;
                        break;
                    }
                }
            }

            if (meshRef == 0 && spawn.SkeletalMeshRef > 0)
            {
                meshRef = spawn.SkeletalMeshRef;
                mesh = new(pkg, meshRef);
            }

            string? meshPackage = null;
            if (mesh is { } source && skeletalMeshes.TryGetValue(meshRef, out var body))
            {
                // Multiple variants can share a mesh package while keeping their own Facing materials.
                string fullName = body.Sections.Select(section => materials.GetValueOrDefault(section.MaterialRef))
                    .FirstOrDefault(material => material?.ShaderKind == MaterialShaderKind.Facing)?.FullName ??
                    source.Package.GetFullName(source.Index);
                int separator = fullName.IndexOf('.');
                meshPackage = separator > 0 ? fullName[..separator] : source.Package.PackageName;
            }

            var attachments = LoadAttachments(metadata);
            if (chosenArchetype is not null)
                attachments = attachments.Concat(LoadArchetypeAttachments(chosenArchetype.Properties)).Distinct().ToArray();

            float enemyScale = metadata.Properties.GetFloat("DrawScale", 1f);
            float clampedEnemyScale = float.IsFinite(enemyScale) && enemyScale > 0f
                ? Math.Clamp(enemyScale, 0.2f, 8.0f)
                : 1f;

            return spawn with
            {
                SkeletalMeshRef = meshRef,
                MeshReference = mesh,
                MaterialOverrideRefs = LoadSkinMaterials(metadata),
                MeshPackageName = meshPackage,
                Attachments = attachments,
                IsPassiveScriptedAi = isPassive,
                DrawScale = clampedEnemyScale
            };
        }

        Dictionary<string, SpawnedAiVisualBinding> ReadSpawnedAiVisuals()
        {
            var bindings = new Dictionary<string, SpawnedAiVisualBinding>(StringComparer.OrdinalIgnoreCase);
            var actionNodes = scriptGraph.Nodes
                .Where(node => node.ClassName.Equals("ActionSpawnAI", StringComparison.OrdinalIgnoreCase));
            foreach (var node in actionNodes)
            {
                if (node.Properties.GetValueOrDefault("AITypeToSpawn") is not int pawnRef) continue;
                string aiTypeName = pkg.GetFullName(pawnRef);
                if (bindings.ContainsKey(aiTypeName)) continue;

                if (defaults.ResolveExport(new(pkg, pawnRef), pkg) is not { } pawn ||
                    pawn.Package.GetExport(pawn.Index) is not { ClassIndex: 0 }) continue;

                var pawnMetadata = defaults.ResolveClass(pawn.Package, pawn.Index);
                EnemyArchetype? chosenArchetype = null;
                var mesh = defaults.ResolveExport(pawnMetadata.SkeletalMesh, pkg);
                int meshRef = LoadSkeletalMesh(mesh);
                if (meshRef == 0)
                {
                    string[] overrideNames = pkg.GetExport(node.ExportRef) is { } actionExp &&
                                             TryReadActorProperties(actionExp) is { } actionProps
                        ? ReadArchetypeOverrideNames(pkg, actionProps)
                        : [];
                    var pawnCandidates = archetypes[pawn];
                    var preferredByPawn = overrideNames.SelectMany(name => pawnCandidates.Where(candidate =>
                        candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                    var preferredByName = overrideNames.SelectMany(name => archetypesByName[name]);
                    foreach (var candidate in preferredByPawn.Concat(preferredByName).Concat(pawnCandidates).Distinct())
                    {
                        var candidateMesh = defaults.ResolveExport(new(pkg, candidate.Properties.GetObjectRef("Mesh")), pkg);
                        int candidateRef = LoadSkeletalMesh(candidateMesh);
                        if (candidateRef == 0) continue;
                        mesh = candidateMesh;
                        meshRef = candidateRef;
                        chosenArchetype = candidate;
                        break;
                    }
                }
                if (meshRef == 0 || mesh is not { } resolvedMesh) continue;

                string? meshPackage = null;
                if (skeletalMeshes.TryGetValue(meshRef, out var body))
                {
                    string fullName = body.Sections.Select(section => materials.GetValueOrDefault(section.MaterialRef))
                        .FirstOrDefault(material => material?.ShaderKind == MaterialShaderKind.Facing)?.FullName ??
                        resolvedMesh.Package.GetFullName(resolvedMesh.Index);
                    int separator = fullName.IndexOf('.');
                    meshPackage = separator > 0 ? fullName[..separator] : resolvedMesh.Package.PackageName;
                }

                var attachments = LoadAttachments(pawnMetadata);
                if (chosenArchetype is not null)
                    attachments = attachments.Concat(LoadArchetypeAttachments(chosenArchetype.Properties)).Distinct().ToArray();

                bool isPassive = defaults.IsDerivedFrom(pawn.Package, pawn.Index, "ScriptedAI");
                float rawScale = pawnMetadata.Properties.GetFloat("DrawScale", 1f);
                float drawScale = float.IsFinite(rawScale) && rawScale > 0f
                    ? Math.Clamp(rawScale, 0.2f, 8.0f)
                    : 1f;
                bindings.TryAdd(aiTypeName, new SpawnedAiVisualBinding(
                    aiTypeName, meshRef, resolvedMesh, meshPackage, attachments, LoadSkinMaterials(pawnMetadata))
                {
                    IsPassiveScriptedAi = isPassive,
                    DrawScale = drawScale
                });
            }
            return bindings;

            PropertyBag? TryReadActorProperties(ExportEntry export)
            {
                try { return PropertyReader.ReadObjectProperties(pkg, export, out _); }
                catch (InvalidDataException) { return null; }
            }
        }

        IEnumerable<PackageObjectReference> ReadSpawnClasses(ActorPropertyMetadata metadata)
        {
            var seen = new HashSet<PackageObjectReference>();
            foreach (string field in new[] { "InitialAITypes", "GlobalAITypes", "RepopulationAITypes" })
            {
                if (!metadata.Properties.TryGet(field, out var property) || property.Kind != PropertyKind.Array ||
                    metadata.GetPropertyOwner(field) is not { } owner)
                    continue;

                foreach (int index in ReadCompactReferences(property.RawBytes))
                {
                    var resolved = defaults.ResolveExport(new(owner, index), pkg);
                    if (resolved is { } pawn && pawn.Package.GetExport(pawn.Index) is { ClassIndex: 0 } && seen.Add(pawn))
                        yield return pawn;
                }
            }
        }

        IEnumerable<EnemyArchetype> ReadArchetypes()
        {
            // LoadedAIArchetypes keeps the map's default variants ahead of scripted variants.
            var archetypeRefs = new List<int>();
            foreach (var export in pkg.Exports)
            {
                if (pkg.GetClassName(export) != "SpawningManager") continue;
                var manager = TryReadProperties(export);
                if (manager is not null && manager.TryGet("LoadedAIArchetypes", out var references))
                    archetypeRefs.AddRange(ReadCompactReferences(references.RawBytes));
            }

            var exports = pkg.Exports.Where(export => pkg.GetClassName(export) == "AIArchetype");
            foreach (int index in archetypeRefs.Concat(exports.Select(export => export.Index)).Distinct())
            {
                if (pkg.GetExport(index) is not { } export || pkg.GetClassName(export) != "AIArchetype" ||
                    TryReadProperties(export) is not { } properties)
                    continue;
                if (defaults.ResolveExport(new(pkg, properties.GetObjectRef("AIType")), pkg) is { } pawn)
                    yield return new EnemyArchetype(export.Name, pawn, properties);
            }

            PropertyBag? TryReadProperties(ExportEntry export)
            {
                try { return PropertyReader.ReadObjectProperties(pkg, export, out _); }
                catch (InvalidDataException) { return null; }
            }
        }

        IEnumerable<ActorAttachment> LoadArchetypeAttachments(PropertyBag properties)
        {
            for (int slot = 1; slot <= 4; slot++)
            {
                if (!properties.TryGet($"AttachmentSlot{slot}", out var property) || property.Kind != PropertyKind.Array)
                    continue;

                // A slot contains alternatives for one piece of gear. Use its most likely choice for the preview.
                int classRef = ReadArchetypeAttachment(pkg, property.RawBytes);
                if (defaults.ResolveExport(new(pkg, classRef), pkg) is not { } attachmentClass) continue;
                var attachment = defaults.ResolveClass(attachmentClass.Package, attachmentClass.Index);
                string? socket = ReadCleanName(attachment.Properties, "TargetAttachmentBone");
                if (socket is null) continue;

                int staticRef = LoadStaticMesh(defaults.ResolveExport(attachment.StaticMesh, pkg));
                int skeletalRef = LoadSkeletalMesh(defaults.ResolveExport(attachment.SkeletalMesh, pkg));
                if (staticRef != 0 || skeletalRef != 0)
                    yield return new ActorAttachment(staticRef, skeletalRef, socket, Vector3.Zero, default);
            }
        }

        IReadOnlyList<ActorAttachment> LoadAttachments(ActorPropertyMetadata metadata)
        {
            var attachments = new List<ActorAttachment>();
            AddAttachments("Attachments", "AttachSocket");
            AddAttachments("AnimatedMeshAttachments", "Socket");
            return attachments;

            void AddAttachments(string field, string socketField)
            {
                if (metadata.Properties.GetStructArray(field) is not { Count: > 0 } entries ||
                    metadata.GetPropertyOwner(field) is not { } owner)
                    return;

                foreach (var entry in entries)
                {
                    string? socket = ReadCleanName(entry, socketField);
                    if (socket is null) continue;

                    int assetRef = entry.GetObjectRef("Attachment");
                    string assetClass = owner.GetClassName(assetRef);
                    int staticRef = entry.GetObjectRef("StaticMesh", assetClass == "StaticMesh" ? assetRef : 0);
                    int skeletalRef = entry.GetObjectRef("SkeletalMesh",
                        entry.GetObjectRef("Mesh", assetClass == "SkeletalMesh" ? assetRef : 0));
                    staticRef = LoadStaticMesh(defaults.ResolveExport(new(owner, staticRef), pkg));
                    skeletalRef = LoadSkeletalMesh(defaults.ResolveExport(new(owner, skeletalRef), pkg));
                    if (staticRef == 0 && skeletalRef == 0) continue;

                    string? attachLabel = ReadCleanName(entry, "Label") ??
                                          ReadCleanName(entry, "Tag") ??
                                          ReadCleanName(entry, "Group");
                    bool shouldCollide = entry.GetBool("ShouldCollide", false);
                    attachments.Add(new ActorAttachment(staticRef, skeletalRef, socket,
                        UnrealCoords.ToGodotPoint(entry.GetVector3("AttachLocationOffset") ?? Vector3.Zero),
                        entry.GetRotator("AttachRotationOffset") ?? default)
                    {
                        Label = attachLabel,
                        ShouldCollide = shouldCollide
                    });
                }
            }
        }

        IReadOnlyDictionary<int, ScriptedHandAttachmentVisual> LoadScriptedHandAttachmentVisuals()
        {
            var visuals = new Dictionary<int, ScriptedHandAttachmentVisual>();
            var classRefs = scriptGraph.Nodes
                .Where(node => node.ClassName.Equals("ActionApplyScriptedHandAttachment", StringComparison.OrdinalIgnoreCase))
                .Select(node => node.Properties.GetValueOrDefault("AttachmentClass"))
                .OfType<int>().Distinct();
            foreach (int classRef in classRefs)
            {
                if (defaults.ResolveExport(new(pkg, classRef), pkg) is not { } resolved ||
                    resolved.Package.GetExport(resolved.Index) is not { ClassIndex: 0 })
                    continue;

                var attachment = defaults.ResolveClass(resolved.Package, resolved.Index);
                var skeletal = defaults.ResolveExport(attachment.SkeletalMesh, pkg);
                int skeletalRef = LoadSkeletalMesh(skeletal);
                // Skeletal attachment classes can inherit a static placeholder from their base class.
                int staticRef = skeletal is null ? LoadStaticMesh(defaults.ResolveExport(attachment.StaticMesh, pkg)) : 0;
                if (skeletalRef != 0 || staticRef != 0)
                    visuals.Add(classRef, new(skeletalRef, staticRef, LoadSkinMaterials(attachment)));
            }
            return visuals;
        }

        int LoadStaticMesh(PackageObjectReference? source)
        {
            if (source is not { Index: > 0 } mesh) return 0;
            int id = LevelRef(mesh);
            if (staticMeshes.ContainsKey(id)) return id;
            if (StaticMeshReader.TryRead(mesh.Package, mesh.Index) is not { } parsed) return 0;
            staticMeshes[id] = parsed with
            {
                ExportRef = id,
                Sections = parsed.Sections.Select(section => section with
                    { MaterialRef = LoadMeshMaterial(mesh.Package, section.MaterialRef) }).ToArray()
            };
            return id;
        }

        int LoadSkeletalMesh(PackageObjectReference? source)
        {
            if (source is not { Index: > 0 } mesh) return 0;
            int id = LevelRef(mesh);
            if (skeletalMeshes.ContainsKey(id)) return id;
            if (SkeletalMeshReader.TryRead(mesh.Package, mesh.Index) is not { } parsed) return 0;
            skeletalMeshes[id] = parsed with
            {
                ExportRef = id,
                Sections = parsed.Sections.Select(section => section with
                    { MaterialRef = LoadMeshMaterial(mesh.Package, section.MaterialRef) }).ToArray()
            };
            return id;
        }

        IReadOnlyList<int> LoadSkinMaterials(ActorPropertyMetadata? actor)
        {
            if (actor?.Skins is not { Count: > 0 } skins) return [];
            var slots = new int[skins.Count];
            for (int i = 0; i < slots.Length; i++)
            {
                var skin = skins[i];
                if (skin.Index != 0)
                    slots[i] = Math.Max(0, LoadMeshMaterial(skin.Package, skin.Index));
            }
            return slots;
        }

        void LoadHandEffectMaterial(PackageObjectReference material)
        {
            if (!handEffectMaterials.ContainsKey(material) &&
                LoadMeshMaterial(material.Package, material.Index) is int id && id != 0)
                handEffectMaterials.Add(material, id);
        }

        int ResolveEmitterMaterialTexture(UnrealPackage owner, int matRef)
        {
            int resolvedId = LoadMeshMaterial(owner, matRef);
            if (resolvedId > 0 && materials.TryGetValue(resolvedId, out var mat))
            {
                if (mat.AlbedoTextureRef > 0) return mat.AlbedoTextureRef;
                if (mat.EmissionTextureRef > 0) return mat.EmissionTextureRef;
                if (mat.OpacityTextureRef > 0) return mat.OpacityTextureRef;
            }
            return 0;
        }

        PropertyBag ResolveActorFullProperties(UnrealPackage ownerPkg, ExportEntry actorExp, PropertyBag instanceBag)
        {
            var merged = new PropertyBag();
            var chain = new List<PropertyBag>();
            var visited = new HashSet<PackageObjectReference>();
            var cur = new PackageObjectReference(ownerPkg, actorExp.ClassIndex);
            while (cur.Index != 0)
            {
                cur = defaults.ResolveExport(cur) ?? cur;
                if (!visited.Add(cur)) break;
                if (cur.Package.GetExport(cur.Index) is not { ClassIndex: 0 } clsExp) break;
                if (ClassDefaultsReader.ReadDefaults(cur.Package, clsExp) is { } d) chain.Add(d);
                cur = new PackageObjectReference(cur.Package, clsExp.SuperIndex);
            }
            for (int c = chain.Count - 1; c >= 0; c--)
                foreach (var p in chain[c].All)
                    merged.Add(p);
            foreach (var p in instanceBag.All)
                merged.Add(p);
            return merged;
        }

        (string? Open, string? Close) ResolveDoorSoundSchemas(
            UnrealPackage ownerPkg,
            int classIndex,
            Dictionary<string, (string? Open, string? Close)> mapDoorSchemas,
            PropertyBag doorProps)
        {
            string? openSchema = ReadCleanName(doorProps, "OpenSoundSchema") ?? ReadCleanName(doorProps, "OpenSound");
            string? closeSchema = ReadCleanName(doorProps, "CloseSoundSchema") ?? ReadCleanName(doorProps, "CloseSound");

            var visited = new HashSet<PackageObjectReference>();
            var cur = new PackageObjectReference(ownerPkg, classIndex);
            while (cur.Index != 0 && (openSchema is null || closeSchema is null))
            {
                cur = defaults.ResolveExport(cur) ?? cur;
                if (!visited.Add(cur)) break;
                if (cur.Package.GetExport(cur.Index) is not { ClassIndex: 0 } clsExp) break;
                if (mapDoorSchemas.TryGetValue(clsExp.Name, out var entry))
                {
                    openSchema ??= entry.Open;
                    closeSchema ??= entry.Close;
                }
                cur = new PackageObjectReference(cur.Package, clsExp.SuperIndex);
            }

            return (openSchema, closeSchema);
        }

        int LoadMeshMaterial(UnrealPackage owner, int index)
        {
            if (defaults.ResolveExport(new(owner, index), pkg) is not { } source)
                return owner == pkg ? index : 0;
            int id = LevelRef(source);
            if (materials.ContainsKey(id)) return id;
            if (source.Package == pkg)
            {
                MaterialReader.Resolve(pkg, source.Index, materials, textureSizes, resolveExternalTexture: ResolveImportTexture);
                return id;
            }

            // Keep the material reader's caches in their native package index space.
            if (!externalMaterials.TryGetValue(source.Package, out var cache))
                externalMaterials[source.Package] = cache = (new(), new());
            var material = MaterialReader.Resolve(source.Package, source.Index, cache.Materials, cache.TextureSizes,
                resolveExternalTexture: ResolveExternalPackageImportTexture);
            materials[id] = material with
            {
                ExportRef = id,
                AlbedoTextureRef = MapTexture(material.AlbedoTextureRef),
                NormalTextureRef = MapTexture(material.NormalTextureRef),
                SpecularTextureRef = MapTexture(material.SpecularTextureRef),
                SpecularMaskRef = MapTexture(material.SpecularMaskRef),
                GlossMaskRef = MapTexture(material.GlossMaskRef),
                EmissionTextureRef = MapTexture(material.EmissionTextureRef),
                EmissiveMaskRef = MapTexture(material.EmissiveMaskRef),
                OpacityTextureRef = MapTexture(material.OpacityTextureRef),
                RimTextureRef = MapTexture(material.RimTextureRef),
                DustTextureRef = MapTexture(material.DustTextureRef),
                SubsurfaceTextureRef = MapTexture(material.SubsurfaceTextureRef),
                SubsurfaceMaskRef = MapTexture(material.SubsurfaceMaskRef)
            };
            return id;

            int MapTexture(int textureRef)
            {
                if (textureRef <= 0) return 0;
                if (importedTextureAliases.TryGetValue(textureRef, out int importedId)) return importedId;
                var texture = new PackageObjectReference(source.Package, textureRef);
                int textureId = LevelRef(texture);
                textureOwners.TryAdd(textureId, texture);
                return textureId;
            }
        }

        int ResolveExternalPackageImportTexture(UnrealPackage owner, int importRef)
        {
            int levelTextureId = ResolveImportTexture(owner, importRef);
            if (levelTextureId <= 0) return 0;
            if (!importedTextureAliasByLevelId.TryGetValue(levelTextureId, out int alias))
            {
                alias = ImportedTextureAliasBase + importedTextureAliases.Count;
                importedTextureAliases[alias] = levelTextureId;
                importedTextureAliasByLevelId[levelTextureId] = alias;
            }
            return alias;
        }

        int ResolveImportTexture(UnrealPackage owner, int importRef)
        {
            if (importRef >= 0) return importRef;
            var resolved = defaults.ResolveExportWithFallbackPackages(new(owner, importRef), pkg, "ShockGame", "ShockAI", "Engine");
            if (resolved is not { Index: > 0 } ext) return 0;
            var extExp = ext.Package.GetExport(ext.Index);
            if (extExp is null) return 0;
            string extCls = ext.Package.GetClassName(extExp);
            if (extCls.Equals("Texture", StringComparison.OrdinalIgnoreCase))
            {
                int textureId = LevelRef(ext);
                textureOwners.TryAdd(textureId, ext);
                return textureId;
            }
            if (MaterialReader.IsMaterialClass(extCls))
            {
                int matId = LoadMeshMaterial(ext.Package, ext.Index);
                if (matId > 0 && materials.TryGetValue(matId, out var resolvedMat))
                    return resolvedMat.AlbedoTextureRef > 0 ? resolvedMat.AlbedoTextureRef : resolvedMat.EmissionTextureRef;
            }
            return 0;
        }

        // Additional package exports get level-only keys beyond the map's own export range.
        int LevelRef(PackageObjectReference source)
        {
            if (source.Package == pkg) return source.Index;
            if (!externalRefs.TryGetValue(source, out int id))
                externalRefs[source] = id = pkg.Exports.Count + externalRefs.Count + 1;
            return id;
        }
    }

    internal static void ApplyRejectedMaterialTextureFallbacks(
        Dictionary<int, ResolvedMaterial> materials, Dictionary<int, DecodedTexture> textures,
        IReadOnlySet<int> rejectedRefs, IEnumerable<int> projectorRefs, int firstAlias,
        Func<int, DecodedTexture?> decodeOriginal)
    {
        var originalMaterials = materials.Values.Where(RequiresOriginalTextures).ToArray();
        var overlayRefs = projectorRefs.Concat(materials.Values.Where(material => !RequiresOriginalTextures(material))
            .SelectMany(MaterialTextureRefs)).ToHashSet();
        var originalRefs = new Dictionary<int, int>();
        int nextAlias = firstAlias;

        foreach (var material in originalMaterials)
        {
            materials[material.ExportRef] = material with
            {
                AlbedoTextureRef = OriginalRef(material.AlbedoTextureRef),
                NormalTextureRef = OriginalRef(material.NormalTextureRef),
                SpecularTextureRef = OriginalRef(material.SpecularTextureRef),
                SpecularMaskRef = OriginalRef(material.SpecularMaskRef),
                GlossMaskRef = OriginalRef(material.GlossMaskRef),
                EmissionTextureRef = OriginalRef(material.EmissionTextureRef),
                EmissiveMaskRef = OriginalRef(material.EmissiveMaskRef),
                OpacityTextureRef = OriginalRef(material.OpacityTextureRef),
                RimTextureRef = OriginalRef(material.RimTextureRef),
                DustTextureRef = OriginalRef(material.DustTextureRef),
                SubsurfaceTextureRef = OriginalRef(material.SubsurfaceTextureRef),
                SubsurfaceMaskRef = OriginalRef(material.SubsurfaceMaskRef)
            };
        }

        bool RequiresOriginalTextures(ResolvedMaterial material) =>
            rejectedRefs.Contains(material.AlbedoTextureRef) || rejectedRefs.Contains(material.NormalTextureRef);

        int OriginalRef(int sourceRef)
        {
            if (originalRefs.TryGetValue(sourceRef, out int originalRef)) return originalRef;
            if (textures.GetValueOrDefault(sourceRef)?.Origin != TextureDataOrigin.RemasteredBulk) return sourceRef;

            // Other materials and projectors can keep the overlay under the original level key.
            originalRef = overlayRefs.Contains(sourceRef) ? nextAlias++ : sourceRef;
            originalRefs[sourceRef] = originalRef;
            if (decodeOriginal(sourceRef) is { } original)
                textures[originalRef] = original with { ExportRef = originalRef };
            else
                textures.Remove(originalRef);
            return originalRef;
        }
    }

    private static int[] MaterialTextureRefs(ResolvedMaterial material) =>
    [
        material.AlbedoTextureRef, material.NormalTextureRef, material.SpecularTextureRef, material.SpecularMaskRef,
        material.GlossMaskRef, material.EmissionTextureRef, material.EmissiveMaskRef, material.OpacityTextureRef, material.RimTextureRef,
        material.DustTextureRef, material.SubsurfaceTextureRef, material.SubsurfaceMaskRef
    ];

    internal static float ReadYaw(PropertyBag properties)
    {
        var (_, forward, _, _) = UnrealCoords.ComputeActorTransform(
            Vector3.Zero, properties.GetRotator("Rotation") ?? default, 1f, Vector3.One, Vector3.Zero);
        return MathF.Atan2(-forward.X, -forward.Z);
    }

    private static (HashSet<string> Names, HashSet<int> References) FindScriptedActorTargets(ScriptGraphData graph)
    {
        string[] targetFields =
        [
            "TargetLabel", "ActorLabel", "Target", "Actor", "Object", "Label", "TargetActor",
            "ActorRef", "TargetActorRef", "SequenceActor"
        ];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new HashSet<int>();
        foreach (var node in graph.Nodes)
        {
            if (node.ClassName is not ("ActionPlayAnimation" or "ActionControlScriptedSequence")) continue;
            foreach (string field in targetFields)
            {
                var value = node.Properties.GetValueOrDefault(field);
                if (value is string name) names.Add(name.Trim());
                if (value is int reference && reference > 0) references.Add(reference);
            }
        }
        return (names, references);
    }

    private static IReadOnlyDictionary<string, LevelActorMarker> BuildMarkers(
        UnrealPackage package, ClassDefaultsReader defaults, IReadOnlyList<ActorPlacementMetadata> placement)
    {
        var labels = new Dictionary<string, LevelActorMarker>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, LevelActorMarker>(StringComparer.OrdinalIgnoreCase);
        foreach (var actor in placement)
        {
            var props = actor.EffectiveProperties.Properties;
            string? label = actor.Label;
            if (label is null && actor.ClassName is not ("Marker" or "PathNode" or "NavigationPoint") &&
                !actor.ClassName.EndsWith("Spawner", StringComparison.OrdinalIgnoreCase) &&
                !defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "Marker") &&
                !defaults.IsDerivedFrom(package, actor.Actor.ClassIndex, "NavigationPoint"))
                continue;

            string name = actor.Actor.Name;
            var marker = new LevelActorMarker(actor.Actor.Index, name, actor.ClassName, label ?? name,
                UnrealCoords.ToGodotPoint(props.GetVector3("Location") ?? Vector3.Zero), ReadYaw(props),
                ReadCleanName(props, "AttachTag"), ReadCleanName(props, "Tag"));
            names.TryAdd(name, marker);
            // Keep the first duplicate label, preferring a marker with an authored attachment.
            if (label is not null && (!labels.TryGetValue(label, out var existing) ||
                existing.AttachTag is null && marker.AttachTag is not null))
                labels[label] = marker;
        }

        foreach (var (name, marker) in names)
            labels.TryAdd(name, marker);
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, LevelActorMarker>(labels);
    }

    private static int[] ReadCompactReferences(byte[] bytes)
    {
        try
        {
            var reader = new UnrealReader(bytes);
            int count = reader.ReadCompactIndex();
            if (count < 0 || count > reader.Remaining) return [];
            var references = new int[count];
            for (int i = 0; i < count; i++) references[i] = reader.ReadCompactIndex();
            return reader.Remaining == 0 ? references : [];
        }
        catch (InvalidDataException) { return []; }
    }

    private static string[] ReadArchetypeOverrides(ActorPropertyMetadata metadata)
    {
        const string field = "OverriddenAIArchetypeNames";
        if (metadata.GetPropertyOwner(field) is not { } owner)
            return [];
        return ReadArchetypeOverrideNames(owner, metadata.Properties);
    }

    private static string[] ReadArchetypeOverrideNames(UnrealPackage owner, PropertyBag properties)
    {
        const string field = "OverriddenAIArchetypeNames";
        if (!properties.TryGet(field, out var property) || property.Kind != PropertyKind.Array)
            return [];

        try
        {
            var reader = new UnrealReader(property.RawBytes);
            int count = reader.ReadCompactIndex();
            if (count < 0 || count > reader.Remaining / 5) return [];
            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = reader.ReadFName(owner.Names);
            return reader.Remaining == 0 ? names : [];
        }
        catch (InvalidDataException) { return []; }
    }

    private static int ReadArchetypeAttachment(UnrealPackage package, byte[] bytes)
    {
        try
        {
            var reader = new UnrealReader(bytes);
            int count = reader.ReadCompactIndex();
            if (count < 0 || count > reader.Remaining / 5) return 0;
            int bestClass = 0;
            float bestChance = 0f;
            for (int i = 0; i < count; i++)
            {
                var entry = PropertyReader.ReadTaggedProperties(package, ref reader);
                float chance = entry.GetFloat("Chance");
                if (!float.IsFinite(chance) || chance <= bestChance) continue;
                bestChance = chance;
                bestClass = entry.GetObjectRef("AIAttachmentClass");
            }
            return reader.Remaining == 0 ? bestClass : 0;
        }
        catch (InvalidDataException) { return 0; }
    }

    private static EnemySpawnKind? TryClassifyEnemySpawn(string cls)
    {
        if (cls.Equals("AggressorSpawner", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("BabyJaneCrawler", StringComparison.OrdinalIgnoreCase))
            return EnemySpawnKind.Splicer;
        if (cls.Equals("TurretSpawner", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("TennisTurret", StringComparison.OrdinalIgnoreCase))
            return EnemySpawnKind.Turret;
        if (cls.Equals("SecurityBotSpawner", StringComparison.OrdinalIgnoreCase))
            return EnemySpawnKind.SecurityBot;
        if (cls.Equals("ProtectorSpawner", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Bouncer", StringComparison.OrdinalIgnoreCase))
            return EnemySpawnKind.BigDaddy;
        return null;
    }

    private static LevelTriggerZone? TryBuildTriggerZone(
        UnrealPackage pkg, ExportEntry exp, string cls, PropertyBag props, string? label, VolumeReader volumeReader)
    {
        var loc = props.GetVector3("Location") ?? Vector3.Zero;
        int maxEnterCount = Math.Max(0, props.GetInt("MaxEnterCount", 0));
        bool onlyOnce = props.GetBool("TriggerOnlyOnce", false) || maxEnterCount == 1;
        string effectiveLabel = string.IsNullOrWhiteSpace(label) ? exp.Name : label;

        if (cls.Equals("TriggerRadius", StringComparison.OrdinalIgnoreCase))
        {
            float rad = Math.Clamp(props.GetFloat("CollisionRadius", 220f) * UnrealCoords.UnitToMeters, 0.8f, 30f);
            return new LevelTriggerZone(exp.Index, exp.Name, effectiveLabel, onlyOnce,
                UnrealCoords.ToGodotPoint(loc), new Vector3(rad, rad, rad), rad)
            {
                MaxEnterCount = maxEnterCount
            };
        }

        if (volumeReader.TryComputeTransformedBrushBounds(pkg, exp, props, out var center, out var half) &&
            float.IsFinite(center.X) && half.X < 150f && half.Y < 150f && half.Z < 150f)
        {
            return new LevelTriggerZone(exp.Index, exp.Name, effectiveLabel, onlyOnce, center, half, 0f)
            {
                MaxEnterCount = maxEnterCount
            };
        }

        // Fallback box around Location
        float cr = Math.Clamp(props.GetFloat("CollisionRadius", 180f) * UnrealCoords.UnitToMeters, 1.0f, 20f);
        float ch = Math.Clamp(props.GetFloat("CollisionHeight", 160f) * UnrealCoords.UnitToMeters, 1.0f, 15f);
        return new LevelTriggerZone(exp.Index, exp.Name, effectiveLabel, onlyOnce,
            UnrealCoords.ToGodotPoint(loc), new Vector3(cr, ch, cr), 0f)
        {
            MaxEnterCount = maxEnterCount
        };
    }

    private static IReadOnlyList<MaterialLightBinding>? ReadMaterialLightBindings(
        UnrealPackage pkg, ClassDefaultsReader defaults, PropertyBag props)
    {
        var modifierRefs = props.GetObjectRefArray("MaterialModifiers");
        if (modifierRefs is null || modifierRefs.Count == 0)
            return null;

        List<MaterialLightBinding>? bindings = null;
        foreach (int modRef in modifierRefs)
        {
            if (modRef <= 0 || pkg.GetExport(modRef) is not { } modExp)
                continue;

            string cls = pkg.GetClassName(modExp);
            if (!cls.Equals("MaterialColorFromLight", StringComparison.OrdinalIgnoreCase) &&
                !defaults.IsDerivedFrom(pkg, modExp.ClassIndex, "MaterialColorFromLight"))
                continue;

            try
            {
                var modProps = PropertyReader.ReadObjectProperties(pkg, modExp, out _, isActor: false);
                int lightRef = modProps.GetObjectRef("LightActor", 0);
                if (lightRef <= 0)
                    continue;

                int slot = Math.Max(0, modProps.GetInt("MaterialSlot", 0));
                bindings ??= new List<MaterialLightBinding>(modifierRefs.Count);
                bindings.Add(new MaterialLightBinding(lightRef, slot));
            }
            catch (InvalidDataException) { }
        }

        return bindings?.AsReadOnly();
    }

    /// <summary>
    /// Converts a serialized UE2/BioShock LightCone byte (0..255, cosine threshold 1 - c/255)
    /// into the spotlight outer half-angle in degrees.
    /// </summary>
    public static float ComputeSpotConeHalfAngleDegrees(int coneByte)
    {
        int clamped = Math.Clamp(coneByte, 1, 254);
        float cosHalf = 1f - clamped / 255f;
        float deg = MathF.Acos(Math.Clamp(cosHalf, -1f, 1f)) * (180f / MathF.PI);
        return Math.Clamp(deg, 8f, 82f);
    }

    private static LevelLight? TryBuildLight(ExportEntry exp, PropertyBag props, bool allowZeroRadius = false)
    {
        int lightType = props.GetInt("LightType", 1); // LT_Steady = 1 (keep LT_None = 0 and dim lights so scripts can turn them on!)
        float brightness = props.GetFloat("LightBrightness", 1.0f);
        float radiusUu = props.GetFloat("LightRadius", 512f);
        if (!float.IsFinite(brightness) || brightness < 0f || !float.IsFinite(radiusUu) ||
            radiusUu < 0f || (!allowZeroRadius && radiusUu <= 1f))
            return null;

        var loc = props.GetVector3("Location") ?? Vector3.Zero;
        var rot = props.GetRotator("Rotation") ?? new UnrealRotator(0, 0, 0);
        var color = props.GetColor("LightColor") ?? new UnrealColor(255, 255, 255, 255);
        int effect = props.GetInt("LightEffect", 0);
        int coneByte = props.GetInt("LightCone", 128);
        int projMaskRef = props.GetObjectRef("ShadowProjectionMask", 0);
        byte period = (byte)Math.Clamp(props.GetInt("LightPeriod", 32), 0, 255);
        byte phase = (byte)Math.Clamp(props.GetInt("LightPhase", 0), 0, 255);
        bool castShadows = props.GetBool("bCastsShadowMapShadows", false) ||
                           props.GetBool("bCastShadows", false) ||
                           props.GetBool("bCastDynamicShadows", false) ||
                           props.GetBool("bCastStaticShadow", false);

        // In UE2/BioShock, LE_Sunlight (1) is a global directional light, LE_Spotlight (2) or a projection mask
        // creates a spotlight, and LE_NonIncidence (3) is a local non-incidence omni light.
        bool isSpot = effect == 2 || (effect != 1 && projMaskRef != 0);
        var kind = effect switch
        {
            1 => LevelLightKind.Directional,
            2 => LevelLightKind.Spot,
            _ => isSpot ? LevelLightKind.Spot : LevelLightKind.Omni
        };

        var (_, bx, _, _) = UnrealCoords.ComputeActorTransform(Vector3.Zero, rot, 1f, Vector3.One, Vector3.Zero);
        var dir = bx.LengthSquared() > 1e-6f ? Vector3.Normalize(bx) : -Vector3.UnitZ;
        var attachTag = ReadCleanName(props, "AttachTag");
        Vector3? rotationRateDeg = null;
        if (props.GetRotator("RotationRate") is { } rr && (rr.Pitch != 0 || rr.Yaw != 0 || rr.Roll != 0))
        {
            const float toDeg = 360f / 65536f;
            rotationRateDeg = new Vector3(rr.Roll * toDeg, -rr.Yaw * toDeg, rr.Pitch * toDeg);
        }

        bool isHeroBeacon = radiusUu >= 4500f ||
                            (kind == LevelLightKind.Spot && radiusUu >= 3000f) ||
                            rotationRateDeg is not null ||
                            props.GetBool("bDirectionalCorona", false);

        float rangeMeters = radiusUu <= 1f
            ? 0f
            : Math.Clamp(radiusUu * UnrealCoords.UnitToMeters, 0.5f, isHeroBeacon ? 500f : 45f);
        float coneDeg = ComputeSpotConeHalfAngleDegrees(coneByte);

        return new LevelLight(
            exp.Index, exp.Name, kind, UnrealCoords.ToGodotPoint(loc), dir,
            color, brightness, rangeMeters, coneDeg, castShadows)
        {
            LightType = (byte)Math.Clamp(lightType, 0, 255),
            LightPeriod = period,
            LightPhase = phase,
            AttachTag = attachTag,
            RotationRateDegreesPerSec = rotationRateDeg,
            IsHeroBeacon = isHeroBeacon,
            SpecialLitChannel = props.GetInt("SpecialLitChannel", 0)
        };
    }

    private static Dictionary<string, (string? Open, string? Close)> ReadDoorSoundSchemas(UnrealPackage pkg)
    {
        var map = new Dictionary<string, (string? Open, string? Close)>(StringComparer.OrdinalIgnoreCase);
        foreach (var exp in pkg.Exports)
        {
            if (!pkg.GetClassName(exp).Equals("EventResponse_SoundEffectsSubsystem", StringComparison.OrdinalIgnoreCase))
                continue;

            PropertyBag props;
            try { props = PropertyReader.ReadObjectProperties(pkg, exp, out _); }
            catch (InvalidDataException) { continue; }

            string? sourceClass = ReadCleanName(props, "SourceClassName");
            if (sourceClass is null)
            {
                int srcRef = props.GetObjectRef("SourceClass", 0);
                if (srcRef != 0)
                {
                    string objName = pkg.GetObjectName(srcRef);
                    if (!string.IsNullOrWhiteSpace(objName) && !objName.Equals("None", StringComparison.OrdinalIgnoreCase))
                        sourceClass = objName;
                }
            }
            if (sourceClass is null) continue;

            string? ev = ReadCleanName(props, "Event") ?? ReadCleanName(props, "Tag");
            if (ev is null) continue;

            bool isOpen = ev.Equals("DoorOpened", StringComparison.OrdinalIgnoreCase) ||
                          ev.Equals("AccGateOpen", StringComparison.OrdinalIgnoreCase) ||
                          ev.Equals("LoadRoomDoorOpen", StringComparison.OrdinalIgnoreCase) ||
                          ev.Equals("SmallDoorOpened", StringComparison.OrdinalIgnoreCase);
            bool isClose = ev.Equals("DoorClosed", StringComparison.OrdinalIgnoreCase) ||
                           ev.Equals("AccGateClose", StringComparison.OrdinalIgnoreCase) ||
                           ev.Equals("SmallDoorClosed", StringComparison.OrdinalIgnoreCase);
            if (!isOpen && !isClose) continue;

            if (!props.TryGet("Specification", out var specArr) || specArr.Kind != PropertyKind.Array)
                continue;

            string? schema = null;
            try
            {
                var reader = new UnrealReader(specArr.RawBytes);
                int count = reader.ReadCompactIndex();
                if (count > 0 && count <= 64 && count <= reader.Remaining / 5)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var item = PropertyReader.ReadTaggedProperties(pkg, ref reader);
                        string? specType = ReadCleanName(item, "SpecificationType");
                        if (specType is not null && schema is null)
                            schema = specType;
                    }
                }
            }
            catch (InvalidDataException) { continue; }

            if (schema is null) continue;
            map.TryGetValue(sourceClass, out var existing);
            map[sourceClass] = (isOpen ? (existing.Open ?? schema) : existing.Open,
                                isClose ? (existing.Close ?? schema) : existing.Close);
        }
        return map;
    }

    private static (float Min, float Max) ReadRangeStruct(
        UnrealPackage owner,
        PropertyBag props,
        string name,
        float defaultMin,
        float defaultMax)
    {
        if (!props.TryGet(name, out var val) || val.Kind != PropertyKind.Struct || val.RawBytes.Length == 0)
            return (defaultMin, defaultMax);
        try
        {
            var reader = new UnrealReader(val.RawBytes);
            var bag = PropertyReader.ReadTaggedProperties(owner, ref reader);
            float min = bag.GetFloat("Min", defaultMin);
            float max = bag.GetFloat("Max", defaultMax);
            if (!float.IsFinite(min)) min = defaultMin;
            if (!float.IsFinite(max)) max = defaultMax;
            return min <= max ? (min, max) : (max, min);
        }
        catch (InvalidDataException)
        {
            return (defaultMin, defaultMax);
        }
    }

    /// <summary>Counts action, reaction and message classes across the discovered campaign maps.</summary>
    public static CampaignActionSummary ScanCampaignActions(string originalRoot)
    {
        var maps = DiscoverCampaignMaps(originalRoot);
        var actionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reactionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var messageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int totalScripts = 0, totalActions = 0;

        foreach (string mapFile in maps)
        {
            string fullPath = Path.Combine(originalRoot, "Content", "Maps", mapFile);
            var pkg = new UnrealPackage(fullPath);
            foreach (var exp in pkg.Exports)
            {
                string cls = pkg.GetClassName(exp);
                if (cls.StartsWith("Action", StringComparison.OrdinalIgnoreCase))
                {
                    actionCounts[cls] = actionCounts.GetValueOrDefault(cls) + 1;
                    totalActions++;
                }
                else if (cls.StartsWith("Reaction", StringComparison.OrdinalIgnoreCase))
                {
                    reactionCounts[cls] = reactionCounts.GetValueOrDefault(cls) + 1;
                }
                else if (cls.StartsWith("Message", StringComparison.OrdinalIgnoreCase))
                {
                    messageCounts[cls] = messageCounts.GetValueOrDefault(cls) + 1;
                }
                else if (cls.Equals("Script", StringComparison.OrdinalIgnoreCase) ||
                         cls.EndsWith("Script", StringComparison.OrdinalIgnoreCase))
                {
                    totalScripts++;
                }
            }
        }

        return new CampaignActionSummary(maps.Count, totalScripts, totalActions, actionCounts, reactionCounts, messageCounts);
    }
}
