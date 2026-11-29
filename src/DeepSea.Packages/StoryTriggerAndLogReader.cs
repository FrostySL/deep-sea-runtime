using System.Numerics;

namespace DeepSea.Packages;

public sealed record RadioLogDefinition(
    string ClassName,
    string FullName,
    string EffectTag,
    string LogType,
    string SpeakerName,
    string FriendlyTitle,
    bool AutoPlayWhenReceived);

public sealed record LevelViewTrigger(
    int ActorExportRef,
    string ActorName,
    string Label,
    Vector3 PositionMeters,
    float MinimumDistanceMeters,
    float ViewBoundsPercentage,
    float ViewTimeSeconds,
    bool TriggerWhenNotSeen,
    bool InitiallyEnabled);

/// <summary>Reads playable log class defaults and placed view triggers from a level package.</summary>
public static class StoryTriggerAndLogReader
{
    private const uint FlagPlacedActor = 0x02000000;

    public static IReadOnlyList<RadioLogDefinition> ReadRadioLogs(
        UnrealPackage package, ClassDefaultsReader? defaults = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        defaults ??= CreateDefaultsReader(package);
        var declaredProperties = new Dictionary<PackageObjectReference, PropertyBag?>();
        var definitions = new List<RadioLogDefinition>();
        var fullNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var classRefs = package.Exports.Where(export => export.ClassIndex == 0).Select(export => export.Index)
            .Concat(package.Imports.Where(import => import.ClassName.Equals("Class", StringComparison.OrdinalIgnoreCase))
                .Select(import => import.Index));

        foreach (int classRef in classRefs)
        {
            var properties = ReadInheritedProperties(package, classRef, defaults, declaredProperties, forRadioLogs: true);
            string? effectTag = ReadText(properties, "EffectTag");
            string? logType = ReadText(properties, "LogType");
            string? speaker = ReadText(properties, "CreatorFriendlyName");
            if (effectTag is null || string.Equals(logType, "Formula", StringComparison.OrdinalIgnoreCase) ||
                (logType is null && speaker is null && !properties.Contains("AutoPlayWhenReceived")))
                continue;

            string fullName = package.GetFullName(classRef);
            if (fullNames.Add(fullName))
                definitions.Add(new RadioLogDefinition(
                    package.GetObjectName(classRef), fullName, effectTag, logType ?? "", speaker ?? "",
                    ReadText(properties, "FriendlyName") ?? "", properties.GetBool("AutoPlayWhenReceived")));
        }
        return definitions;
    }

    public static IReadOnlyList<LevelViewTrigger> ReadViewTriggers(
        UnrealPackage package, ClassDefaultsReader? defaults = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        defaults ??= CreateDefaultsReader(package);
        var declaredProperties = new Dictionary<PackageObjectReference, PropertyBag?>();
        var templates = new Dictionary<int, PropertyBag?>();
        var triggers = new List<LevelViewTrigger>();
        var level = BspModelReader.ReadLevelLink(package);
        var actorRefs = level.ActorRefs.Where(reference => reference > 0)
            .Concat(package.Exports.Where(export => (export.ObjectFlags & FlagPlacedActor) != 0)
                .Select(export => export.Index)).Distinct();

        foreach (int actorRef in actorRefs)
        {
            if (package.GetExport(actorRef) is not { ClassIndex: not 0 } actor)
                continue;
            if (!templates.TryGetValue(actor.ClassIndex, out var inherited))
            {
                templates[actor.ClassIndex] = inherited = defaults.IsDerivedFrom(package, actor.ClassIndex, "InPlayerViewTrigger")
                    ? ReadInheritedProperties(package, actor.ClassIndex, defaults, declaredProperties)
                    : null;
            }
            if (inherited is null)
                continue;

            PropertyBag properties;
            try { properties = PropertyReader.ReadObjectProperties(package, actor, out _, isActor: true); }
            catch (InvalidDataException) { continue; }

            foreach (var property in inherited.All)
                if (!properties.Contains(property.Name, property.ArrayIndex))
                    properties.Add(property);

            triggers.Add(new LevelViewTrigger(
                actor.Index,
                actor.Name,
                ReadText(properties, "Label") ?? actor.Name,
                UnrealCoords.ToGodotPoint(properties.GetVector3("Location") ?? Vector3.Zero),
                properties.GetFloat("MinimumDistance", 2000) * UnrealCoords.UnitToMeters,
                properties.GetFloat("ViewBoundsPercentage", 0.8f),
                properties.GetFloat("ViewTime"),
                properties.GetBool("TriggerWhenNotSeen"),
                properties.GetBool("enabled", true)));
        }
        return triggers;
    }

    private static PropertyBag ReadInheritedProperties(
        UnrealPackage package, int classRef, ClassDefaultsReader defaults,
        Dictionary<PackageObjectReference, PropertyBag?> declaredProperties, bool forRadioLogs = false)
    {
        var inherited = new PropertyBag();
        var visited = new HashSet<PackageObjectReference>();
        var reference = new PackageObjectReference(package, classRef);
        while (defaults.ResolveExport(reference) is { } source && visited.Add(source) &&
            source.Package.GetExport(source.Index) is { ClassIndex: 0 } cls)
        {
            if (!declaredProperties.TryGetValue(source, out var declared))
                declaredProperties[source] = declared = ClassDefaultsReader.ReadDefaults(source.Package, cls);
            if (declared is not null)
            {
                // Native QuestLog's speaker is a placeholder also inherited by crafting recipes.
                bool skipPlaceholder = forRadioLogs && cls.Name.Equals("QuestLog", StringComparison.OrdinalIgnoreCase);
                foreach (var property in declared.All)
                {
                    if (skipPlaceholder && property.Name.Equals("CreatorFriendlyName", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!inherited.Contains(property.Name, property.ArrayIndex))
                        inherited.Add(property);
                }
            }
            reference = new PackageObjectReference(source.Package, cls.SuperIndex);
        }
        return inherited;
    }

    private static string? ReadText(PropertyBag properties, string field)
    {
        string? value = properties.GetString(field)?.Trim();
        return string.IsNullOrEmpty(value) || value.Equals("None", StringComparison.OrdinalIgnoreCase) ? null : value;
    }

    private static ClassDefaultsReader CreateDefaultsReader(UnrealPackage package)
    {
        string mapDirectory = Path.GetDirectoryName(package.FilePath)!;
        return BsmLevelLoader.CreateClassDefaultsReader(Path.GetFullPath(Path.Combine(mapDirectory, "..", "..")));
    }
}
