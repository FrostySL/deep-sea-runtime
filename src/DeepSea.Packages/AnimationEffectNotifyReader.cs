namespace DeepSea.Packages;

public sealed record AnimationEffectNotify(float TimeSeconds, string EventName, bool Untrigger);
public sealed record EquippedElectroBoltCastBinding(string ClipName, float ReleaseSeconds);

/// <summary>Reads effect notifications from shared skeleton animation metadata exports.</summary>
public static class AnimationEffectNotifyReader
{
    private const string MetadataClass = "SharedSkeletonAnimationMetadata";
    private const string MetadataNamePrefix = "USharedSkeletonAnimationMetadata_";
    private const string EffectEventClass = "AnimNotify_EffectEvent";
    private const string UseAbilityClass = "AnimNotify_UseAbility";

    public static IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>> Read(
        UnrealPackage package, string skeletonPackageName, ClassDefaultsReader? defaults = null)
    {
        var clips = new Dictionary<string, IReadOnlyList<AnimationEffectNotify>>(StringComparer.OrdinalIgnoreCase);
        foreach (var export in package.Exports)
        {
            if (!package.GetClassName(export).Equals(MetadataClass, StringComparison.OrdinalIgnoreCase) ||
                !export.Name.StartsWith(MetadataNamePrefix, StringComparison.OrdinalIgnoreCase) ||
                !package.GetFullName(export.Outer).Equals(skeletonPackageName, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var events = ReadClip(package, export, defaults);
                if (events.Count != 0)
                    clips.TryAdd(export.Name[MetadataNamePrefix.Length..], events);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException)
            {
                // Continue with the remaining clips after a malformed metadata object.
            }
        }
        return clips;
    }

    private static IReadOnlyList<AnimationEffectNotify> ReadClip(
        UnrealPackage package, ExportEntry export, ClassDefaultsReader? defaults)
    {
        var result = new List<AnimationEffectNotify>();
        foreach (var (time, source) in ReadReferences(package, export, defaults))
        {
            if (source.Package.GetExport(source.Index) is not { } notify ||
                !source.Package.GetClassName(notify).Equals(EffectEventClass, StringComparison.OrdinalIgnoreCase))
                continue;

            var properties = PropertyReader.ReadObjectProperties(source.Package, notify, out _);
            string? eventName = properties.GetString("EffectEvent");
            if (!string.IsNullOrWhiteSpace(eventName) && !eventName.Equals("None", StringComparison.OrdinalIgnoreCase))
                result.Add(new(time, eventName, properties.GetBool("UnTrigger")));
        }
        return Array.AsReadOnly(result.OrderBy(notify => notify.TimeSeconds).ToArray());
    }

    internal static float? ReadAbilityRelease(UnrealPackage package, string skeletonPackageName, string clipName,
        ClassDefaultsReader defaults)
    {
        var export = package.Exports.FirstOrDefault(e =>
            e.Name.Equals(MetadataNamePrefix + clipName, StringComparison.OrdinalIgnoreCase) &&
            package.GetClassName(e).Equals(MetadataClass, StringComparison.OrdinalIgnoreCase) &&
            package.GetFullName(e.Outer).Equals(skeletonPackageName, StringComparison.OrdinalIgnoreCase));
        if (export is null) return null;
        try
        {
            var times = ReadReferences(package, export, defaults).Where(entry =>
                entry.Source.Package.GetExport(entry.Source.Index) is { } notify &&
                entry.Source.Package.GetClassName(notify).Equals(UseAbilityClass, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.Time).Take(2).ToArray();
            return times.Length == 1 ? times[0] : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static IReadOnlyList<(float Time, PackageObjectReference Source)> ReadReferences(
        UnrealPackage package, ExportEntry export, ClassDefaultsReader? defaults)
    {
        PropertyReader.ReadObjectProperties(package, export, out int endOffset);
        if (endOffset == 0) return [];
        var reader = new UnrealReader(package.GetPayload(export), endOffset);
        if (reader.Remaining < 9 || reader.ReadInt32() != 4 || reader.ReadInt32() != 9) return [];
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining / (sizeof(float) + 1)) return [];

        var result = new List<(float, PackageObjectReference)>();
        for (int i = 0; i < count; i++)
        {
            float time = reader.ReadSingle();
            int reference = reader.ReadCompactIndex();
            if (!float.IsFinite(time) || time < 0f) return [];
            var source = defaults?.ResolveExport(new(package, reference), package) ?? new(package, reference);
            result.Add((time, source));
        }
        return result;
    }
}
