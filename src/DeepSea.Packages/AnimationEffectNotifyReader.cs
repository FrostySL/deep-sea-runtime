namespace DeepSea.Packages;

public sealed record AnimationEffectNotify(float TimeSeconds, string EventName, bool Untrigger);

/// <summary>Reads effect notifications from shared skeleton animation metadata exports.</summary>
public static class AnimationEffectNotifyReader
{
    private const string MetadataClass = "SharedSkeletonAnimationMetadata";
    private const string MetadataNamePrefix = "USharedSkeletonAnimationMetadata_";
    private const string EffectEventClass = "AnimNotify_EffectEvent";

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
        PropertyReader.ReadObjectProperties(package, export, out int endOffset);
        if (endOffset == 0) return [];
        var reader = new UnrealReader(package.GetPayload(export), endOffset);
        if (reader.Remaining < 9 || reader.ReadInt32() != 4 || reader.ReadInt32() != 9) return [];
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining / (sizeof(float) + 1)) return [];

        var result = new List<AnimationEffectNotify>();
        for (int i = 0; i < count; i++)
        {
            float time = reader.ReadSingle();
            int reference = reader.ReadCompactIndex();
            if (!float.IsFinite(time) || time < 0f) return [];
            var source = defaults?.ResolveExport(new(package, reference), package) ?? new(package, reference);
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
}
