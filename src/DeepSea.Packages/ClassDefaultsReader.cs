using System.Buffers.Binary;

namespace DeepSea.Packages;

/// <summary>An object reference in its owning package's index space.</summary>
public readonly record struct PackageObjectReference(UnrealPackage Package, int Index);

public sealed record ActorPropertyMetadata(
    PropertyBag Properties,
    PackageObjectReference StaticMesh,
    PackageObjectReference SkeletalMesh,
    IReadOnlyList<PackageObjectReference> Skins)
{
    internal IReadOnlyDictionary<(string Name, int Index), UnrealPackage> PropertyOwners { get; init; } =
        new Dictionary<(string, int), UnrealPackage>();

    public UnrealPackage? GetPropertyOwner(string name, int arrayIndex = 0) =>
        Properties.TryGet(name, out var property, arrayIndex)
            ? PropertyOwners.GetValueOrDefault((property.Name, arrayIndex))
            : null;
}

/// <summary>Reads serialized class defaults and resolves inheritance without constructing actors.</summary>
public sealed class ClassDefaultsReader
{
    private const ulong VengeanceClassHeader = 0x00000002_00000004UL;
    private const int StateSuffixSize = 2 * sizeof(ulong) + sizeof(ushort) + sizeof(uint);

    private static readonly HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        "StaticMesh", "Mesh", "Skins", "DrawScale", "DrawScale3D", "PrePivot", "bHidden",
        "bCollideActors", "bBlockActors", "bBlockPlayers", "bLocked", "CollisionRadius", "CollisionHeight", "Physics",
        "bBlockHavok", "HavokDataClass", "Mass", "Material", "SolidsFraction", "Density",
        "Friction", "Restitution", "LinearDamping", "AngularDamping",
        "ForceShape", "ForceType", "ForceFilter", "ShapeOffset", "IsEnabled",
        "Breadth", "Width", "Height", "ForceDirection", "Impulse",
        "bShockable", "DamagedReactions", "DamageResistanceSetName",
        "Local", "InnerRadius", "OuterRadius",
        "Attachments", "AnimatedMeshAttachments", "MeshName", "AttachSocket", "TargetAttachmentBone",
        "OpenAnimationName", "CloseAnimationName", "BlockedAnimationName", "BrokenAnimationName",
        "StartingPose", "bPlayOnStartup",
        "InitialAITypes", "GlobalAITypes", "RepopulationAITypes", "OverriddenAIArchetypeNames",
        "bShouldGoRagdollOnDeath", "DeadRagdollMotorsEaseOutTime",
        "CameraType", "SecurityBotClass", "AirSpeed", "DesiredRangeWhileAttacking", "DesiredHeightWhileAttacking",
        "WeaponClass", "WeaponModel", "AttachBone", "AttackAnimationInfos", "OnFiredEffects", "TracerEffects", "IdlingAnim",
        "Emitters", "LifeSpan", "LightPeriod", "LightType", "BurstIntervalRange", "BaseFireRate",
        "MaximumAttackRange", "WeaponLowerPitchLimit", "WeaponUpperPitchLimit", "WeaponYawLimit",
        "DefaultAmmoSelection", "NumBurstShots", "TraceDistance",
        "RibbonSplineDegree", "RibbonTextureVScale", "AutomaticInitialSpawning", "Blending",
        "FOV", "SightDistance", "DefaultPitchDegrees", "StartHackedByPlayer", "bVisionEnabled",
        "AIBaseInspectionTimerAmount", "LensDamageMultiplierBone", "HackedSearchingSpotlightColor",
        "NotHackedSearchingSpotlightColor", "HackedSearchingSpotlightBrightness", "NotHackedSearchingSpotlightBrightness",
        "LightCone", "LightRadius", "LightBrightness", "LightColor", "LightEffect", "LightPhase", "ShadowProjectionMask", "LifeSpan",
        "StartValue", "DurationValue", "EndValue", "ParameterName", "IntroDuration", "OutroDuration",
        "BioAmmoCost", "Duration", "FadeInTime", "FadeOutTime", "MaxBlurNearDepth", "FocalDepth", "MaxBlurFarDepth", "BlurMultiplier",
        "Settings", "AnimationName", "AnimationBehavior", "CategoryName", "RotationMotionType",
        "XAxisMotionType", "YAxisMotionType", "ZAxisMotionType",
        "WeatherType", "numParticles", "deviation", "maxPclEyeDist", "numCols", "numRows",
        "spawnVel", "speed", "Life", "Size", "OnlyPlayInZone", "FadeInDistance",
        "SpawnDistance", "CollisionFadeDistance", "MinClipDistance", "bUnlit"
    };

    private readonly Func<string, UnrealPackage?> _loadPackage;
    private readonly Dictionary<PackageObjectReference, PropertyBag?> _defaults = new();
    private readonly Dictionary<PackageObjectReference, PackageObjectReference?> _imports = new();
    private readonly Dictionary<UnrealPackage, ILookup<string, ExportEntry>> _paths = new();
    private readonly HashSet<UnrealPackage> _dependencies = new();

    public ClassDefaultsReader(Func<string, UnrealPackage?>? loadPackage = null) =>
        _loadPackage = loadPackage ?? (_ => null);

    public int ParsedClassCount => _defaults.Values.Count(bag => bag is not null);

    public bool IsDerivedFrom(UnrealPackage package, int classIndex, string ancestor) =>
        WalkClasses(package, classIndex).Any(reference =>
            reference.Package.GetObjectName(reference.Index).Equals(ancestor, StringComparison.OrdinalIgnoreCase));

    internal IEnumerable<string> GetClassAncestors(UnrealPackage package, int classIndex) =>
        WalkClasses(package, classIndex)
            .Select(reference => reference.Package.GetObjectName(reference.Index))
            .Where(name => !string.IsNullOrWhiteSpace(name));

    public ActorPropertyMetadata ResolveActor(UnrealPackage package, ExportEntry actor, PropertyBag instance) =>
        ResolveProperties(package, actor.ClassIndex, instance);

    public ActorPropertyMetadata ResolveClass(UnrealPackage package, int classIndex) =>
        ResolveProperties(package, classIndex, instance: null);

    internal ActorPropertyMetadata ResolveProperties(UnrealPackage package, int classIndex, PropertyBag? instance,
        IReadOnlySet<string>? additionalFields = null)
    {
        var properties = new PropertyBag();
        var owners = new Dictionary<(string Name, int Index), UnrealPackage>();
        foreach (var source in WalkClasses(package, classIndex).Reverse())
        {
            if (source.Package.GetExport(source.Index) is not { ClassIndex: 0 } cls) continue;
            if (!_defaults.TryGetValue(source, out var defaults))
                _defaults[source] = defaults = ReadDefaults(source.Package, cls);
            if (defaults is null) continue;
            foreach (var value in defaults.All)
                if (Fields.Contains(value.Name) || additionalFields?.Contains(value.Name) == true)
                    Copy(source.Package, value);
        }
        if (instance is not null)
            foreach (var value in instance.All) Copy(package, value);

        IReadOnlyList<PackageObjectReference> skins = [];
        if (properties.TryGet("Skins", out var skinProperty) && skinProperty.Kind == PropertyKind.Array)
        {
            var owner = owners[(skinProperty.Name, skinProperty.ArrayIndex)];
            try
            {
                var reader = new UnrealReader(skinProperty.RawBytes);
                int count = reader.ReadCompactIndex();
                if (count >= 0 && count <= reader.Remaining)
                {
                    var refs = new PackageObjectReference[count];
                    for (int i = 0; i < count; i++) refs[i] = new(owner, ReadReference(owner, ref reader));
                    if (reader.Remaining == 0) skins = refs;
                }
            }
            catch (InvalidDataException) { }
        }
        return new(properties, GetReference("StaticMesh"), GetReference("Mesh"), skins) { PropertyOwners = owners };

        void Copy(UnrealPackage owner, PropertyValue value)
        {
            properties.Add(value);
            owners[(value.Name, value.ArrayIndex)] = owner;
        }

        PackageObjectReference GetReference(string name) =>
            properties.TryGet(name, out var property) && property.Kind == PropertyKind.Object && property.Value is int index
                ? new(owners[(property.Name, property.ArrayIndex)], index)
                : new(package, 0);
    }

    public PackageObjectReference? ResolveExport(PackageObjectReference reference) =>
        ResolveExport(reference, preferredPackage: null);

    /// <summary>
    /// Resolves an export or import reference, lazily loading well-known embedded asset packages
    /// (such as ShockGame.u) if the import's outer package has no standalone file on disk.
    /// </summary>
    public PackageObjectReference? ResolveExportWithFallbackPackages(
        PackageObjectReference reference,
        UnrealPackage? preferredPackage,
        params string[] fallbackPackages)
    {
        if (ResolveExport(reference, preferredPackage) is { } direct)
            return direct;

        bool loadedNew = false;
        foreach (string packageName in fallbackPackages)
        {
            if (_loadPackage(packageName) is { } external && _dependencies.Add(external))
                loadedNew = true;
        }
        return loadedNew ? ResolveExport(reference, preferredPackage) : null;
    }

    public PackageObjectReference? ResolveExport(PackageObjectReference reference, UnrealPackage? preferredPackage)
    {
        var (package, index) = reference;
        if (package.GetExport(index) is not null) return reference;
        if (index < -package.Imports.Count || package.GetImport(index) is not { } import) return null;
        string path = package.GetFullName(index);
        int separator = path.IndexOf('.');
        if (separator < 0) return null;

        if (preferredPackage is not null && preferredPackage != package &&
            FindByPath(preferredPackage, path, import.ClassName) is { } preferred)
            return preferred;

        if (!_imports.TryGetValue(reference, out var resolved))
        {
            // A level may embed an export under the imported package's outer chain.
            resolved = FindByPath(package, path, import.ClassName);
            if (resolved is null && _loadPackage(path[..separator]) is { } external)
            {
                _dependencies.Add(external);
                resolved = FindByPath(external, path, import.ClassName);
            }
            _imports[reference] = resolved;
        }
        if (resolved is not null) return resolved;

        // Native packages may embed exports under a root without a matching file on disk.
        // Check the dependencies already loaded, since the set grows as classes are visited.
        foreach (var dependency in _dependencies)
        {
            if (dependency == package || FindByPath(dependency, path, import.ClassName) is not { } candidate) continue;
            if (resolved is not null) return null;
            resolved = candidate;
        }
        return resolved;
    }

    private PackageObjectReference? FindByPath(UnrealPackage package, string path, string className)
    {
        if (!_paths.TryGetValue(package, out var lookup))
            _paths[package] = lookup = package.Exports.ToLookup(
                export => package.GetFullName(export.Index), StringComparer.OrdinalIgnoreCase);
        int separator = path.IndexOf('.');
        var candidates = lookup[path];
        if (separator >= 0 && path[..separator].Equals(package.PackageName, StringComparison.OrdinalIgnoreCase))
            candidates = candidates.Concat(lookup[path[(separator + 1)..]]);
        var matches = candidates.Where(e => package.GetClassName(e).Equals(className, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(e => e.Index).Take(2).ToArray();
        return matches.Length == 1 ? new(package, matches[0].Index) : null;
    }

    private IEnumerable<PackageObjectReference> WalkClasses(UnrealPackage package, int index)
    {
        var seen = new HashSet<PackageObjectReference>();
        var reference = new PackageObjectReference(package, index);
        while (reference.Index != 0)
        {
            reference = ResolveExport(reference) ?? reference;
            if (!seen.Add(reference)) yield break;
            yield return reference;
            if (reference.Package.GetExport(reference.Index) is not { ClassIndex: 0 } cls) yield break;
            reference = new(reference.Package, cls.SuperIndex);
        }
    }

    public static PropertyBag? ReadDefaults(UnrealPackage package, ExportEntry cls)
    {
        if (cls.ClassIndex != 0 || cls.SerialSize < 8) return null;
        try
        {
            var payload = package.GetPayload(cls);
            var reader = new UnrealReader(payload);
            if (reader.ReadInt32() != 4 || reader.ReadInt32() != 3 ||
                ReadReference(package, ref reader) != cls.SuperIndex) return null;

            for (int i = 0; i < 3; i++) ReadReference(package, ref reader);
            reader.ReadFName(package.Names); // UStruct.FriendlyName may differ from the export name.
            ReadReference(package, ref reader);
            ReadReference(package, ref reader);
            reader.Skip(4);
            ReadReference(package, ref reader);
            reader.Skip(8);
            int virtualSize = reader.ReadInt32();
            if (virtualSize < 0) return null;

            // Compact references make the stored script shorter than its VM size.
            // Find the unique UClass header in that interval whose entire suffix validates.
            int first = reader.Position + StateSuffixSize;
            int last = (int)Math.Min((long)first + virtualSize, payload.Length - sizeof(ulong));
            PropertyBag? result = null;
            for (int offset = first; offset <= last; offset++)
            {
                if (payload[offset] != 4 ||
                    BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(offset, sizeof(ulong))) != VengeanceClassHeader)
                    continue;
                ushort labelOffset = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset - 6, 2));
                if (labelOffset != ushort.MaxValue && labelOffset > virtualSize) continue;
                try
                {
                    var candidate = ReadClassSuffix(package, payload, offset + sizeof(ulong));
                    if (candidate is null) continue;
                    if (result is not null) return null;
                    result = candidate;
                }
                catch (InvalidDataException) { }
            }
            return result;
        }
        catch (InvalidDataException) { return null; }
    }

    private static PropertyBag? ReadClassSuffix(UnrealPackage package, byte[] payload, int start)
    {
        var reader = new UnrealReader(payload, start);
        reader.Skip(20); // flags and GUID
        int dependencies = ReadCount(ref reader);
        for (int i = 0; i < dependencies; i++)
        {
            ReadReference(package, ref reader);
            if ((uint)reader.ReadInt32() > 1) return null;
            reader.Skip(4);
        }

        ReadArray(package, ref reader, names: true);
        ReadReference(package, ref reader); // Within
        reader.ReadFName(package.Names); // ConfigName
        ReadArray(package, ref reader, names: true);
        reader.Skip(16);
        for (int i = 0; i < 2; i++)
        {
            int length = reader.ReadCompactIndex();
            if (length < 0 || length > reader.Remaining / 2) return null;
            if (length > 0 && BinaryPrimitives.ReadUInt16LittleEndian(reader.ReadSpan(length * 2)[^2..]) != 0)
                return null;
        }

        for (int i = 0; i < 5; i++) ReadArray(package, ref reader, names: i is 0 or 4);
        reader.Skip(8);
        reader.ReadFName(package.Names); // Class author, often None in native packages.

        // Restrict the property reader to bytes before the required outer NAME_None.
        // It accepts end of input, so it must reach this validated tag boundary.
        int propertyStart = reader.Position;
        int end = FindNone(package, payload, propertyStart, payload.Length, requireUnnumbered: true);
        if (end < 0) return null;
        return ReadClassProperties(package, payload.AsMemory(0, end), propertyStart);
    }

    private static PropertyBag? ReadClassProperties(UnrealPackage package, ReadOnlyMemory<byte> data, int start)
    {
        var reader = new UnrealReader(data, start);
        var properties = new PropertyBag();
        while (true)
        {
            int segmentStart = reader.Position;
            var segment = PropertyReader.ReadTaggedProperties(package, ref reader);
            foreach (var property in segment.All) properties.Add(property);
            if (reader.Remaining == 0) return properties;

            // These reaction arrays store tagged structs. Their declared size can end in
            // the last element's terminator, before the next property of this class.
            if (segment.All.LastOrDefault() is not { Kind: PropertyKind.Array } reaction ||
                reaction.Name is not ("UsedReactions" or "FirstMovedReactions"))
                return null;
            int falseEnd = FindNone(package, data, segmentStart, reader.Position, requireUnnumbered: false);
            int arrayStart = falseEnd - reaction.RawBytes.Length;
            if (falseEnd < 0 || arrayStart <= segmentStart) return null;

            var array = new UnrealReader(data, arrayStart);
            int count = ReadCount(ref array);
            var reactions = new List<PropertyBag>(count);
            for (int i = 0; i < count; i++)
                reactions.Add(PropertyReader.ReadTaggedProperties(package, ref array, isMaterialObject: true));
            if (array.Position <= falseEnd || array.Position == data.Length) return null;

            properties.Add(reaction with { Value = reactions });
            reader = array;
        }
    }

    private static int FindNone(UnrealPackage package, ReadOnlyMemory<byte> data, int start, int end, bool requireUnnumbered)
    {
        for (int offset = end - 5; offset >= start && end - offset <= 9; offset--)
        {
            var terminator = new UnrealReader(data[..end], offset);
            try
            {
                terminator.ReadFName(package.Names, out string name, out int number);
                if (terminator.Remaining == 0 && name == "None" && (!requireUnnumbered || number == 0))
                    return offset;
            }
            catch (InvalidDataException) { }
        }
        return -1;
    }

    private static void ReadArray(UnrealPackage package, ref UnrealReader reader, bool names)
    {
        int count = ReadCount(ref reader);
        for (int i = 0; i < count; i++)
            if (names) reader.ReadFName(package.Names);
            else ReadReference(package, ref reader);
    }

    private static int ReadCount(ref UnrealReader reader)
    {
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining) throw new InvalidDataException("Invalid class metadata array length.");
        return count;
    }

    private static int ReadReference(UnrealPackage package, ref UnrealReader reader)
    {
        int reference = reader.ReadCompactIndex();
        if (reference < -package.Imports.Count || reference > package.Exports.Count)
            throw new InvalidDataException("Invalid class metadata object reference.");
        return reference;
    }
}
