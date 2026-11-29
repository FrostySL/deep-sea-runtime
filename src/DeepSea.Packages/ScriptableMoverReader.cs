using System.Numerics;

namespace DeepSea.Packages;

/// <summary>Placed Mover data. The base pose is key zero. List index i describes key i + 1.</summary>
public sealed record LevelMover(
    int ActorExportRef,
    string ActorName,
    string ClassName,
    string Label,
    string? Tag,
    int StaticMeshRef,
    Vector3 BasePositionMeters,
    UnrealRotator BaseRotation,
    IReadOnlyList<Vector3> KeyOffsetsMeters,
    IReadOnlyList<UnrealRotator> KeyRotations,
    float MoveTimeSeconds,
    string InitialState,
    IReadOnlyList<string> TriggeredByLabels)
{
    /// <summary>Mesh reference with its owning package, including inherited meshes.</summary>
    public PackageObjectReference? MeshReference { get; init; }

    public float StayOpenTimeSeconds { get; init; } = 4f;
}

public static class ScriptableMoverReader
{
    private const uint FlagPlacedActor = 0x02000000;
    private const int LastTargetKey = 7;

    public static IReadOnlyList<LevelMover> Read(UnrealPackage package, ClassDefaultsReader? classDefaults = null)
    {
        var level = BspModelReader.ReadLevelLink(package);
        classDefaults ??= BsmLevelLoader.CreateClassDefaultsReader(
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(package.FilePath)!, "..", "..")));
        var actorRefs = level.ActorRefs.Where(reference => reference > 0)
            .Concat(package.Exports.Where(export => (export.ObjectFlags & FlagPlacedActor) != 0)
                .Select(export => export.Index))
            .Distinct();

        var templates = new Dictionary<int, MoverTemplate?>();
        var movers = new List<LevelMover>();
        foreach (int actorRef in actorRefs)
        {
            if (package.GetExport(actorRef) is not { } actor || actor.ClassIndex == 0)
                continue;

            if (!templates.TryGetValue(actor.ClassIndex, out var template))
                templates[actor.ClassIndex] = template = ReadTemplate(package, actor.ClassIndex, classDefaults);
            if (template is null)
                continue;

            var instance = PropertyReader.ReadObjectProperties(package, actor, out _, isActor: true);
            var properties = new PropertyBag();
            foreach (var property in template.Properties.All)
                properties.Add(property);
            foreach (var property in instance.All)
                properties.Add(property);

            var mesh = instance.Contains("StaticMesh")
                ? ReadMeshReference(package, instance)
                : template.MeshReference;
            var (offsets, rotations) = ReadKeyframes(properties);
            movers.Add(new LevelMover(
                actor.Index,
                actor.Name,
                package.GetClassName(actor),
                ReadLabel(properties.GetString("Label")) ?? actor.Name,
                ReadLabel(properties.GetString("Tag")),
                mesh is { } reference && reference.Package == package ? reference.Index : 0,
                UnrealCoords.ToGodotPoint(properties.GetVector3("BasePos") ?? properties.GetVector3("Location") ?? Vector3.Zero),
                properties.GetRotator("BaseRot") ?? properties.GetRotator("Rotation") ?? default,
                offsets,
                rotations,
                properties.GetFloat("MoveTime", 1f),
                properties.GetString("InitialState") ?? "BumpOpenTimed",
                ReadTriggerLabels(properties.GetString("TriggeredBy")))
            {
                MeshReference = mesh,
                StayOpenTimeSeconds = properties.GetFloat("StayOpenTime", 4f)
            });
        }
        return movers;
    }

    private sealed record MoverTemplate(PropertyBag Properties, PackageObjectReference? MeshReference);

    private static MoverTemplate? ReadTemplate(UnrealPackage package, int classIndex, ClassDefaultsReader classDefaults)
    {
        var lineage = new List<(UnrealPackage Package, ExportEntry Class)>();
        var visited = new HashSet<PackageObjectReference>();
        var reference = new PackageObjectReference(package, classIndex);
        bool isMover = false;
        while (reference.Index != 0)
        {
            reference = classDefaults.ResolveExport(reference) ?? reference;
            if (!visited.Add(reference))
                break;

            string name = reference.Package.GetObjectName(reference.Index);
            isMover |= name.Equals("Mover", StringComparison.OrdinalIgnoreCase)
                || name.Equals("ScriptableMover", StringComparison.OrdinalIgnoreCase);
            if (reference.Package.GetExport(reference.Index) is not { ClassIndex: 0 } cls)
                break;

            lineage.Add((reference.Package, cls));
            reference = new PackageObjectReference(reference.Package, cls.SuperIndex);
        }
        if (!isMover)
            return null;

        var properties = new PropertyBag();
        PackageObjectReference? mesh = null;
        for (int index = lineage.Count - 1; index >= 0; index--)
        {
            var (owner, cls) = lineage[index];
            if (ClassDefaultsReader.ReadDefaults(owner, cls) is not { } defaults)
                continue;

            foreach (var property in defaults.All)
                properties.Add(property);
            if (defaults.Contains("StaticMesh"))
                mesh = ReadMeshReference(owner, defaults);
        }
        return new MoverTemplate(properties, mesh);
    }

    private static PackageObjectReference? ReadMeshReference(UnrealPackage package, PropertyBag properties)
    {
        int index = properties.GetObjectRef("StaticMesh");
        return index == 0 ? null : new PackageObjectReference(package, index);
    }

    private static (Vector3[] Offsets, UnrealRotator[] Rotations) ReadKeyframes(PropertyBag properties)
    {
        // UE serializes only changed entries of the fixed arrays. NumKeys includes the base key.
        int targetCount = Math.Clamp(properties.GetInt("NumKeys", 2), 1, LastTargetKey + 1) - 1;
        var keys = properties.All.Where(property => property.ArrayIndex is > 0 and <= LastTargetKey
            && (property.Name.Equals("KeyPos", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("KeyRot", StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var property in keys)
            targetCount = Math.Max(targetCount, property.ArrayIndex);

        var offsets = new Vector3[targetCount];
        var rotations = new UnrealRotator[targetCount];
        foreach (var property in keys)
        {
            int index = property.ArrayIndex - 1;
            if (property.Name.Equals("KeyPos", StringComparison.OrdinalIgnoreCase) && property.Value is Vector3 position)
                offsets[index] = UnrealCoords.ToGodotPoint(position);
            else if (property.Name.Equals("KeyRot", StringComparison.OrdinalIgnoreCase) && property.Value is UnrealRotator rotation)
                rotations[index] = rotation;
        }
        return (offsets, rotations);
    }

    private static string? ReadLabel(string? value)
    {
        value = value?.Trim();
        return string.IsNullOrEmpty(value) || value.Equals("None", StringComparison.OrdinalIgnoreCase) ? null : value;
    }

    private static string[] ReadTriggerLabels(string? value) =>
        value?.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(label => !label.Equals("None", StringComparison.OrdinalIgnoreCase))
            .ToArray() ?? [];
}
