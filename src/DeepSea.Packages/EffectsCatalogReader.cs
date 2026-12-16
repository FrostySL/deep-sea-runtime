using System.Collections.ObjectModel;
using System.Numerics;

namespace DeepSea.Packages;

public enum VisualEffectKind
{
    Generic, Sparks, ElectricFlash, Fire, WaterSplash, WaterDrip, DustDebris, Blood, Explosion, LightPulse, FadeOut
}

public sealed record SoundEffectBinding(string Tag, string SpecName, IReadOnlyList<string> SoundNames,
    float Volume, float InnerRadiusMeters, float OuterRadiusMeters, bool Looping, bool AttachToSource)
{
    public bool IsLocal { get; init; }
    public EffectScalarRange DelaySeconds { get; init; }
    public bool IsLocalHandSound { get; init; }
    public int VolumeCategory { get; init; }
    public EffectScalarRange RepeatIntervalSeconds { get; init; }
    public int LoopSoundLimit { get; init; }
    public bool Retriggerable { get; init; } = true;
    public string? EventName { get; init; }
    public string? ResponseTag { get; init; }
    public string? SourceClassName { get; init; }
    public float FadeInSeconds { get; init; }
    public float FadeOutSeconds { get; init; }
}

public sealed record VisualEffectLightBinding(
    UnrealColor Color,
    float Brightness,
    float RadiusMeters,
    byte LightType,
    byte LightEffect,
    float ConeDegrees,
    byte LightPeriod,
    float LifeSpanSeconds,
    string? SpawnedLabel)
{
    public PackageObjectReference? PaletteTextureReference { get; init; }
    public int PaletteTextureRef { get; init; }
}

public sealed record VisualEffectMeshBinding(
    PackageObjectReference StaticMeshReference,
    int StaticMeshRef,
    float DrawScale,
    Vector3 DrawScale3D,
    float LifeSpanSeconds,
    string? SpawnedLabel);

public sealed record VisualEffectBinding(string Tag, string SpecName, string? EffectClassName,
    VisualEffectKind Kind, string? AttachmentBone, bool AttachToSource)
{
    public CameraAnimationBinding? CameraAnimation { get; init; }
    public FacingEmissionEffectBinding? FacingEmission { get; init; }
    public DepthOfFieldEffectBinding? DepthOfField { get; init; }
    public VisualEffectLightBinding? SpawnedLight { get; init; }
    public VisualEffectMeshBinding? SpawnedMesh { get; init; }
}

public sealed record CameraAnimationBinding(string ClipName, bool Loop, bool ApplyRotationToPlayer)
{
    public string Category { get; init; } = "";
    public bool MovePawnForward { get; init; } = true;
    public bool MovePawnRight { get; init; } = true;
    public bool MovePawnUp { get; init; } = true;
}

/// <summary>
/// A class spawned by an Alive visual response. EffectClassRef belongs to the response package,
/// and mesh indices belong to the packages in the resolved mesh references. Level data maps mesh
/// indices to its own mesh dictionaries.
/// </summary>
public sealed record AliveVisualSpawnBinding(string SourceClassName, string SpecName, string EffectClassName,
    int EffectClassRef, string? SpawnedLabel, string? AttachmentBone, bool AttachToSource,
    Vector3 LocationOffsetMeters, UnrealRotator RotationOffset, int SkeletalMeshRef, int StaticMeshRef)
{
    public string TriggerEvent { get; init; } = "Alive";
    public PackageObjectReference? SkeletalMeshReference { get; init; }
    public PackageObjectReference? StaticMeshReference { get; init; }
    public string? StartingPoseAnimation { get; init; }
    public bool IsSpawnedLight { get; init; }
    public UnrealColor? SpawnedLightColor { get; init; }
    public float SpawnedLightBrightness { get; init; }
    public float SpawnedLightRadius { get; init; }
    public byte SpawnedLightType { get; init; }
    public byte SpawnedLightEffect { get; init; }
    public float SpawnedLightConeDegrees { get; init; }
    public byte SpawnedLightPeriod { get; init; } = 32;
    public PackageObjectReference? SpawnedLightPaletteReference { get; init; }
    public int SpawnedLightPaletteRef { get; init; }
    public IReadOnlyList<PackageObjectReference>? DefaultSkinReferences { get; init; }
    public IReadOnlyList<int>? DefaultSkinMaterialRefs { get; init; }
}

public sealed record ModEffectBinding(string Tag, string SpecName, bool IsCameraShake, float ShakeIntensity,
    float DurationSeconds, bool IsScreenBlur, float BlurIntensity);

public sealed record EffectsCatalog(
    IReadOnlyDictionary<string, IReadOnlyList<SoundEffectBinding>> SoundEffects,
    IReadOnlyDictionary<string, IReadOnlyList<VisualEffectBinding>> VisualEffects,
    IReadOnlyDictionary<string, IReadOnlyList<ModEffectBinding>> ModEffects)
{
    internal const string VoiceSpecPrefix = "vo_S_";

    public IReadOnlyList<AliveVisualSpawnBinding> AliveVisualSpawnBindings { get; init; } = [];
    public IReadOnlyList<AliveVisualSpawnBinding> SpawnedVisualSpawnBindings { get; init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<FirstPersonVisualEffectBinding>> FirstPersonVisualEffects { get; init; } =
        new Dictionary<string, IReadOnlyList<FirstPersonVisualEffectBinding>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, SoundEffectBinding> SoundSpecsByName { get; init; } =
        new Dictionary<string, SoundEffectBinding>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, IReadOnlySet<string>> ClassAncestors { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);

    public SoundEffectBinding? TryGetSoundSpec(string? specName)
    {
        if (string.IsNullOrWhiteSpace(specName)) return null;
        string key = specName.Trim();
        if (SoundSpecsByName.TryGetValue(key, out var direct)) return direct;
        return SoundEffects.Values.SelectMany(bindings => bindings)
            .FirstOrDefault(binding => key.Equals(binding.SpecName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<SoundEffectBinding> TryGetSounds(string tagOrEvent)
    {
        var sounds = Find(SoundEffects, tagOrEvent, binding => binding.SpecName);
        if (sounds.Count > 0 || string.IsNullOrWhiteSpace(tagOrEvent) ||
            tagOrEvent.TrimStart().StartsWith(VoiceSpecPrefix, StringComparison.OrdinalIgnoreCase))
            return sounds;

        return Find(SoundEffects, VoiceSpecPrefix + tagOrEvent.Trim(), binding => binding.SpecName);
    }

    public IReadOnlyList<SoundEffectBinding> TryGetScriptTriggerSounds(string tag) =>
        FilterResponseChannel(tag, static (binding, key) =>
            (binding.EventName is null && binding.ResponseTag is null) ||
            (string.Equals(binding.EventName, "ScriptTrigger", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(binding.ResponseTag, key, StringComparison.OrdinalIgnoreCase)));

    public IReadOnlyList<SoundEffectBinding> TryGetLogPlayedSounds(string tag) =>
        FilterResponseChannel(tag, static (binding, key) =>
            (binding.EventName is null && binding.ResponseTag is null) ||
            (string.Equals(binding.EventName, "LogPlayed", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(binding.ResponseTag, key, StringComparison.OrdinalIgnoreCase)));

    public IReadOnlyList<SoundEffectBinding> TryGetEventSounds(string eventName) =>
        FilterResponseChannel(eventName, static (binding, key) =>
            (binding.EventName is null && binding.ResponseTag is null) ||
            (string.Equals(binding.EventName, key, StringComparison.OrdinalIgnoreCase) &&
             string.IsNullOrWhiteSpace(binding.ResponseTag)));

    public IReadOnlyList<SoundEffectBinding> TryGetSpawnedSounds(string tag, string? sourceClass = null) =>
        FilterResponseChannel(tag, (binding, key) =>
            string.Equals(binding.EventName, "Spawned", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(binding.ResponseTag, key, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(sourceClass) || IsClassDerivedFrom(sourceClass, binding.SourceClassName)));

    public bool IsClassDerivedFrom(string? actorClass, string? ancestorClass)
    {
        if (string.IsNullOrWhiteSpace(ancestorClass)) return true;
        if (string.IsNullOrWhiteSpace(actorClass)) return false;

        string actor = StripClassPrefix(actorClass);
        string ancestor = StripClassPrefix(ancestorClass);
        if (actor.Equals(ancestor, StringComparison.OrdinalIgnoreCase)) return true;

        if (ClassAncestors.TryGetValue(actor, out var ancestors))
            return ancestors.Contains(ancestor);

        return ClassAncestors.Count == 0 && ancestor.Equals("Actor", StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<SoundEffectBinding> FilterResponseChannel(
        string query, Func<SoundEffectBinding, string, bool> predicate)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<SoundEffectBinding>();
        string key = query.Trim();
        var candidates = TryGetSounds(key);
        if (candidates.Count == 0) return candidates;
        return Array.AsReadOnly(candidates.Where(binding => predicate(binding, key)).ToArray());
    }

    private static string StripClassPrefix(string className)
    {
        string trimmed = className.Trim();
        int dot = trimmed.LastIndexOf('.');
        return dot >= 0 && dot + 1 < trimmed.Length ? trimmed[(dot + 1)..] : trimmed;
    }

    public IReadOnlyList<VisualEffectBinding> TryGetVisuals(string tagOrEvent) =>
        Find(VisualEffects, tagOrEvent, binding => binding.SpecName);

    public IReadOnlyList<FirstPersonVisualEffectBinding> TryGetFirstPersonVisuals(string eventName) =>
        Find(FirstPersonVisualEffects, eventName, binding => binding.SpecName);

    public IReadOnlyList<ModEffectBinding> TryGetMods(string tagOrEvent) =>
        Find(ModEffects, tagOrEvent, binding => binding.SpecName);

    private static IReadOnlyList<T> Find<T>(IReadOnlyDictionary<string, IReadOnlyList<T>> effects, string query,
        Func<T, string> getSpecName)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<T>();
        string key = query.Trim();
        if (effects.TryGetValue(key, out var direct)) return direct;

        foreach (var (tag, bindings) in effects)
            if (key.Equals(tag.Trim(), StringComparison.OrdinalIgnoreCase))
                return bindings;

        return Array.AsReadOnly(effects.Values.SelectMany(bindings => bindings)
            .Where(binding => key.Equals(getSpecName(binding).Trim(), StringComparison.OrdinalIgnoreCase))
            .Distinct().ToArray());
    }
}

/// <summary>Reads the tagged effect definitions and response bindings stored in BioShock Original packages.</summary>
public static partial class EffectsCatalogReader
{
    private const string SoundSpecClass = "SoundEffectSpecification";
    private const string VisualSpecClass = "VisualEffectSpecification";
    private const string ModSpecClass = "ModEffectSpecification";
    private const string VisualResponseClass = "EventResponse_VisualEffectsSubsystem";

    private sealed record VisualSpecification(string Name, (int Reference, string Name)[] EffectClasses,
        string? AttachmentBone, bool AttachToSource, Vector3 LocationOffsetMeters, UnrealRotator RotationOffset);

    private readonly record struct EffectClassMetadata(
        string? Label,
        PackageObjectReference? SkeletalMesh,
        PackageObjectReference? StaticMesh,
        string? StartingPoseAnimation,
        bool IsSpawnedLight,
        UnrealColor? SpawnedLightColor,
        float SpawnedLightBrightness,
        float SpawnedLightRadius,
        byte SpawnedLightType,
        byte SpawnedLightEffect,
        float SpawnedLightConeDegrees,
        byte SpawnedLightPeriod,
        PackageObjectReference? SpawnedLightPaletteReference,
        IReadOnlyList<PackageObjectReference>? DefaultSkinReferences);

    public static EffectsCatalog Read(UnrealPackage package) => Read(package, new ClassDefaultsReader());

    public static EffectsCatalog Read(UnrealPackage package, ClassDefaultsReader defaults)
    {
        var sounds = new Dictionary<string, HashSet<SoundEffectBinding>>(StringComparer.OrdinalIgnoreCase);
        var visuals = new Dictionary<string, HashSet<VisualEffectBinding>>(StringComparer.OrdinalIgnoreCase);
        var mods = new Dictionary<string, HashSet<ModEffectBinding>>(StringComparer.OrdinalIgnoreCase);
        var soundSpecs = new Dictionary<string, SoundEffectBinding>(StringComparer.OrdinalIgnoreCase);
        var soundClassDefaults = new Dictionary<int, PropertyBag>();
        var visualSpecs = new Dictionary<string, VisualSpecification>(StringComparer.OrdinalIgnoreCase);
        var aliveSpawns = new List<AliveVisualSpawnBinding>();
        var spawnedSpawns = new List<AliveVisualSpawnBinding>();
        var effectClasses = new Dictionary<int, EffectClassMetadata>();
        var handVisuals = new Dictionary<string, HashSet<FirstPersonVisualEffectBinding>>(StringComparer.OrdinalIgnoreCase);
        var handEffectClasses = new Dictionary<int, FirstPersonEffectClass?>();
        var cameraSettings = new Dictionary<int, CameraAnimationBinding?>();
        var depthOfFieldSettings = new Dictionary<int, DepthOfFieldEffectBinding?>();
        var lightSettings = new Dictionary<int, VisualEffectLightBinding?>();
        var meshSettings = new Dictionary<int, VisualEffectMeshBinding?>();
        var materialCache = new Dictionary<int, ResolvedMaterial>();
        var textureSizeCache = new Dictionary<int, (int Width, int Height)>();
        var modSpecs = new Dictionary<string, ModEffectBinding>(StringComparer.OrdinalIgnoreCase);
        var boundSoundSpecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var responses = new List<(ExportEntry Export, string SpecClass)>();

        foreach (var export in package.Exports)
        {
            try
            {
                switch (package.GetClassName(export).ToUpperInvariant())
                {
                    case "SOUNDEFFECTSPECIFICATION":
                        if (!soundClassDefaults.TryGetValue(export.ClassIndex, out var soundDefaults))
                        {
                            soundDefaults = defaults.ResolveClass(package, export.ClassIndex).Properties;
                            soundClassDefaults.Add(export.ClassIndex, soundDefaults);
                        }
                        if (ReadSound(package, export, soundDefaults) is { } sound) soundSpecs.TryAdd(export.Name, sound);
                        break;
                    case "VISUALEFFECTSPECIFICATION":
                        visualSpecs.TryAdd(export.Name, ReadVisualSpecification(package, export));
                        break;
                    case "MODEFFECTSPECIFICATION":
                        var properties = PropertyReader.ReadObjectProperties(package, export, out _);
                        modSpecs.TryAdd(export.Name, ReadMod(package, export.Name, properties));
                        break;
                    case "EVENTRESPONSE_SOUNDEFFECTSSUBSYSTEM":
                        responses.Add((export, SoundSpecClass));
                        break;
                    case "EVENTRESPONSE_VISUALEFFECTSSUBSYSTEM":
                        responses.Add((export, VisualSpecClass));
                        break;
                    case "EVENTRESPONSE_MODEFFECTSSUBSYSTEM":
                        responses.Add((export, ModSpecClass));
                        break;
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // Response tables may contain definitions with absent or damaged payloads.
            }
        }

        foreach (var (export, specClass) in responses)
        {
            try
            {
                var properties = PropertyReader.ReadObjectProperties(package, export, out _);
                bool filteredOut = (specClass == SoundSpecClass || specClass == VisualSpecClass) &&
                    properties.GetInt("FilteredState", 1) == 0;
                if (filteredOut && specClass == SoundSpecClass)
                {
                    foreach (string name in ReadSpecificationNames(package, properties, SoundSpecClass))
                        boundSoundSpecs.Add(name);
                    continue;
                }
                string? responseTag = CleanName(properties.GetString("Tag"));
                string? eventName = CleanName(properties.GetString("Event"));
                string? tag = responseTag ?? eventName;
                if (tag is null) continue;

                int sourceClassRef = properties.GetObjectRef("SourceClass");
                string? sourceClassName = CleanName(properties.GetString("SourceClassName")) ??
                    GetObjectName(package, sourceClassRef);
                string? aliveSource = specClass == VisualSpecClass ? ReadEventSource(package, properties, "Alive") : null;
                string? spawnedSource = specClass == VisualSpecClass ? ReadEventSource(package, properties, "Spawned") : null;
                if (filteredOut && aliveSource is null && spawnedSource is null)
                    continue;
                bool handSource = specClass != ModSpecClass &&
                    defaults.IsDerivedFrom(package, sourceClassRef, "Hands");
                foreach (string name in ReadSpecificationNames(package, properties, specClass))
                {
                    switch (specClass)
                    {
                        case SoundSpecClass when soundSpecs.TryGetValue(name, out var sound):
                            Add(sounds, tag, sound with
                            {
                                Tag = tag,
                                IsLocalHandSound = handSource && sound.IsLocal,
                                EventName = eventName,
                                ResponseTag = responseTag,
                                SourceClassName = sourceClassName
                            });
                            boundSoundSpecs.Add(name);
                            break;
                        case VisualSpecClass:
                            if (visualSpecs.TryGetValue(name, out var specification))
                            {
                                if (filteredOut)
                                {
                                    if (aliveSource is not null)
                                        AddVisualSpawns(package, defaults, "Alive", aliveSource, specification, effectClasses, aliveSpawns);
                                    if (spawnedSource is not null)
                                        AddVisualSpawns(package, defaults, "Spawned", spawnedSource, specification, effectClasses, spawnedSpawns);
                                    break;
                                }
                                foreach (var effect in specification.EffectClasses.DistinctBy(
                                    effect => effect.Name, StringComparer.OrdinalIgnoreCase))
                                {
                                    var kind = ClassifyVisualEffect(effect.Name);
                                    if (kind == VisualEffectKind.Generic) kind = ClassifyVisualEffect(specification.Name);
                                    if (kind == VisualEffectKind.Generic) kind = ClassifyVisualEffect(tag);
                                    if (!cameraSettings.TryGetValue(effect.Reference, out var camera))
                                        cameraSettings[effect.Reference] = camera = ReadCameraAnimation(package, defaults, effect.Reference);
                                    if (!depthOfFieldSettings.TryGetValue(effect.Reference, out var depthOfField))
                                        depthOfFieldSettings[effect.Reference] = depthOfField =
                                            ReadDepthOfField(package, defaults, effect.Reference);
                                    if (!lightSettings.TryGetValue(effect.Reference, out var spawnedLight))
                                        lightSettings[effect.Reference] = spawnedLight =
                                            ReadVisualEffectLight(package, defaults, effect.Reference);
                                    if (!meshSettings.TryGetValue(effect.Reference, out var spawnedMesh))
                                        meshSettings[effect.Reference] = spawnedMesh =
                                            spawnedLight is null
                                                ? ReadVisualEffectMesh(package, defaults, effect.Reference, materialCache, textureSizeCache)
                                                : null;
                                    Add(visuals, tag, new VisualEffectBinding(tag, specification.Name, effect.Name,
                                        kind, specification.AttachmentBone, specification.AttachToSource)
                                    {
                                        CameraAnimation = camera,
                                        FacingEmission = ReadFacingEmission(package, defaults, specification, effect.Reference),
                                        DepthOfField = depthOfField,
                                        SpawnedLight = spawnedLight,
                                        SpawnedMesh = spawnedMesh
                                    });
                                    AddVisualFeedback(mods, tag, specification.Name, effect.Name);
                                    if (handSource)
                                    {
                                        if (!handEffectClasses.TryGetValue(effect.Reference, out var handEffect))
                                            handEffectClasses[effect.Reference] = handEffect =
                                                ReadFirstPersonEffectClass(package, defaults, effect.Reference);
                                        if (handEffect is not null)
                                            Add(handVisuals, tag, new FirstPersonVisualEffectBinding(tag, specification.Name,
                                                effect.Name, specification.AttachmentBone, specification.AttachToSource,
                                                specification.LocationOffsetMeters, specification.RotationOffset,
                                                handEffect.OverlayMaterial, handEffect.Emitters)
                                            { AutoResetDelaySeconds = handEffect.AutoResetDelaySeconds });
                                    }
                                }
                                if (aliveSource is not null)
                                    AddVisualSpawns(package, defaults, "Alive", aliveSource, specification, effectClasses, aliveSpawns);
                                if (spawnedSource is not null)
                                    AddVisualSpawns(package, defaults, "Spawned", spawnedSource, specification, effectClasses, spawnedSpawns);
                            }
                            else if (!filteredOut)
                            {
                                // Some response tables reference external specifications by name only.
                                AddVisualFeedback(mods, tag, name, null);
                            }
                            break;
                        case ModSpecClass when modSpecs.TryGetValue(name, out var mod):
                            bool shake = mod.IsCameraShake || IsShake(tag);
                            bool blur = mod.IsScreenBlur || IsBlur(tag);
                            Add(mods, tag, mod with
                            {
                                Tag = tag,
                                IsCameraShake = shake,
                                ShakeIntensity = shake && !mod.IsCameraShake ? 0.45f : mod.ShakeIntensity,
                                IsScreenBlur = blur,
                                BlurIntensity = blur && !mod.IsScreenBlur ? 0.55f : mod.BlurIntensity,
                            });
                            break;
                    }
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // A damaged response does not prevent other effect tags from loading.
            }
        }

        foreach (var (name, sound) in soundSpecs)
            if (!boundSoundSpecs.Contains(name))
                Add(sounds, name, sound);

        return new EffectsCatalog(Freeze(sounds), Freeze(visuals), Freeze(mods))
        {
            AliveVisualSpawnBindings = aliveSpawns.AsReadOnly(),
            SpawnedVisualSpawnBindings = spawnedSpawns.AsReadOnly(),
            FirstPersonVisualEffects = Freeze(handVisuals),
            SoundSpecsByName = new ReadOnlyDictionary<string, SoundEffectBinding>(
                new Dictionary<string, SoundEffectBinding>(soundSpecs, StringComparer.OrdinalIgnoreCase)),
            ClassAncestors = BuildClassAncestors(package, defaults)
        };
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildClassAncestors(
        UnrealPackage package, ClassDefaultsReader defaults)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        void Record(string? name, int classRef)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!map.TryGetValue(name, out var ancestors))
                map[name] = ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ancestors.Add(name);
            foreach (string ancestor in defaults.GetClassAncestors(package, classRef))
                ancestors.Add(ancestor);
        }

        foreach (var export in package.Exports)
        {
            if (export.ClassIndex == 0)
                Record(export.Name, export.Index);
        }

        for (int i = 0; i < package.Imports.Count; i++)
        {
            var import = package.Imports[i];
            if (import.ClassName.Equals("Class", StringComparison.OrdinalIgnoreCase))
                Record(import.Name, -(i + 1));
        }

        return new ReadOnlyDictionary<string, IReadOnlySet<string>>(
            map.ToDictionary(entry => entry.Key, entry => (IReadOnlySet<string>)entry.Value, StringComparer.OrdinalIgnoreCase));
    }

    private static VisualEffectLightBinding? ReadVisualEffectLight(
        UnrealPackage package, ClassDefaultsReader defaults, int reference)
    {
        if (defaults.ResolveExport(new(package, reference), package) is not { } resolved ||
            resolved.Package.GetExport(resolved.Index) is not { ClassIndex: 0 } ||
            !defaults.IsDerivedFrom(resolved.Package, resolved.Index, "Light"))
            return null;

        var cls = defaults.ResolveClass(resolved.Package, resolved.Index);
        var props = cls.Properties;
        var color = props.GetColor("LightColor") ?? new UnrealColor(255, 255, 255, 255);
        float rawBright = props.GetFloat("LightBrightness", 0.35f);
        float brightness = float.IsFinite(rawBright) && rawBright >= 0f ? rawBright : 0.35f;
        float rawRad = props.GetFloat("LightRadius", 512f);
        float radius = float.IsFinite(rawRad) && rawRad > 0f
            ? Math.Clamp(rawRad * UnrealCoords.UnitToMeters, 0.5f, 45f)
            : 5.12f;
        byte lightType = (byte)Math.Clamp(props.GetInt("LightType", 1), 0, 255);
        byte lightEffect = (byte)Math.Clamp(props.GetInt("LightEffect", 0), 0, 255);
        float coneDeg = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(props.GetInt("LightCone", 128));
        byte period = (byte)Math.Clamp(props.GetInt("LightPeriod", 32), 0, 255);
        float rawLife = props.GetFloat("LifeSpan", 0f);
        float lifeSpan = float.IsFinite(rawLife) && rawLife > 0f ? rawLife : 0f;
        string? label = BsmLevelLoader.ResolveClassLabel(defaults, resolved);
        PackageObjectReference? paletteRef = ResolveLightPaletteTexture(package, defaults, cls.Skins);
        int localPaletteRef = paletteRef is { Index: > 0 } pr && pr.Package == package ? pr.Index : 0;
        return new(color, brightness, radius, lightType, lightEffect, coneDeg, period, lifeSpan, label)
        {
            PaletteTextureReference = paletteRef,
            PaletteTextureRef = localPaletteRef
        };
    }

    private static VisualEffectMeshBinding? ReadVisualEffectMesh(
        UnrealPackage package,
        ClassDefaultsReader defaults,
        int reference,
        Dictionary<int, ResolvedMaterial> materialCache,
        Dictionary<int, (int Width, int Height)> textureSizeCache)
    {
        if (defaults.ResolveExport(new(package, reference), package) is not { } resolved ||
            resolved.Package.GetExport(resolved.Index) is not { ClassIndex: 0 } ||
            defaults.IsDerivedFrom(resolved.Package, resolved.Index, "Light") ||
            defaults.IsDerivedFrom(resolved.Package, resolved.Index, "Emitter") ||
            defaults.IsDerivedFrom(resolved.Package, resolved.Index, "TemporaryScreenEffect"))
            return null;

        var cls = defaults.ResolveClass(resolved.Package, resolved.Index);
        var props = cls.Properties;
        if (props.GetBool("bHidden", false))
            return null;
        if (props.TryGet("DrawType", out var dtProp) && dtProp.Value is int dt && dt == 0)
            return null;

        int rawMeshRef = props.GetObjectRef("StaticMesh", 0);
        if (rawMeshRef == 0)
            return null;

        var meshOwner = cls.GetPropertyOwner("StaticMesh") ?? resolved.Package;
        if (defaults.ResolveExport(new(meshOwner, rawMeshRef), package) is not { } meshSource ||
            meshSource.Index <= 0 ||
            meshSource.Package.GetExport(meshSource.Index) is not { } meshExport ||
            !meshSource.Package.GetClassName(meshExport).Equals("StaticMesh", StringComparison.OrdinalIgnoreCase))
            return null;

        // Only bind translucent/additive/light-beam static meshes (e.g. volumetric light shafts)
        // so opaque collision helpers or physics props are never spawned as standalone visual effects.
        var smData = StaticMeshReader.TryRead(meshSource.Package, meshSource.Index);
        if (smData is null || smData.Sections.Length == 0)
            return null;

        bool hasVolumetricOrBeamMaterial = false;
        foreach (var sec in smData.Sections)
        {
            if (sec.MaterialRef <= 0)
                continue;
            var mat = meshSource.Package == package
                ? MaterialReader.Resolve(package, sec.MaterialRef, materialCache, textureSizeCache)
                : MaterialReader.Resolve(meshSource.Package, sec.MaterialRef, new Dictionary<int, ResolvedMaterial>(), new Dictionary<int, (int, int)>());
            if (mat.ShaderKind == MaterialShaderKind.LightBeam || mat.BlendMode == MaterialBlendMode.Additive)
            {
                hasVolumetricOrBeamMaterial = true;
                break;
            }
        }
        if (!hasVolumetricOrBeamMaterial)
            return null;

        float rawScale = props.GetFloat("DrawScale", 1f);
        float drawScale = float.IsFinite(rawScale) && rawScale > 0.001f ? Math.Clamp(rawScale, 0.01f, 64f) : 1f;
        var rawScale3D = props.GetVector3("DrawScale3D") ?? Vector3.One;
        var drawScale3D = new Vector3(
            float.IsFinite(rawScale3D.X) && MathF.Abs(rawScale3D.X) > 0.001f ? rawScale3D.X : 1f,
            float.IsFinite(rawScale3D.Z) && MathF.Abs(rawScale3D.Z) > 0.001f ? rawScale3D.Z : 1f,
            float.IsFinite(rawScale3D.Y) && MathF.Abs(rawScale3D.Y) > 0.001f ? rawScale3D.Y : 1f);
        float rawLife = props.GetFloat("LifeSpan", 0f);
        float lifeSpan = float.IsFinite(rawLife) && rawLife > 0f ? rawLife : 0f;
        string? label = BsmLevelLoader.ResolveClassLabel(defaults, resolved);
        int localMeshRef = meshSource.Package == package ? meshSource.Index : 0;
        return new(meshSource, localMeshRef, drawScale, drawScale3D, lifeSpan, label);
    }

    private static CameraAnimationBinding? ReadCameraAnimation(UnrealPackage package, ClassDefaultsReader defaults, int reference)
    {
        if (!defaults.IsDerivedFrom(package, reference, "TemporaryScreenEffect")) return null;
        var effect = defaults.ResolveClass(package, reference);
        if (effect.GetPropertyOwner("Settings") is not { } owner ||
            !effect.Properties.TryGet("Settings", out var settings) || settings is not { Kind: PropertyKind.Object, Value: int index } ||
            !defaults.IsDerivedFrom(owner, index, "CameraAnimationSettings")) return null;

        var fields = defaults.ResolveClass(owner, index).Properties;
        if (CleanName(fields.GetString("AnimationName")) is not { } clip) return null;
        return new(clip, fields.GetInt("AnimationBehavior") == 1, fields.GetInt("RotationMotionType") == 0)
        {
            Category = CleanName(fields.GetString("CategoryName")) ?? "",
            MovePawnForward = fields.GetInt("XAxisMotionType") == 0,
            MovePawnRight = fields.GetInt("YAxisMotionType") == 0,
            MovePawnUp = fields.GetInt("ZAxisMotionType") == 0
        };
    }

    /// <summary>Reads Alive visual attachments without loading the sound or modifier catalogs.</summary>
    public static IReadOnlyList<AliveVisualSpawnBinding> ReadAliveVisualSpawns(UnrealPackage package,
        ClassDefaultsReader? defaults = null) =>
        ReadVisualSpawnsByEvent(package, defaults, "Alive");

    /// <summary>Reads Spawned visual attachments without loading the sound or modifier catalogs.</summary>
    public static IReadOnlyList<AliveVisualSpawnBinding> ReadSpawnedVisualSpawns(UnrealPackage package,
        ClassDefaultsReader? defaults = null) =>
        ReadVisualSpawnsByEvent(package, defaults, "Spawned");

    private static IReadOnlyList<AliveVisualSpawnBinding> ReadVisualSpawnsByEvent(
        UnrealPackage package, ClassDefaultsReader? defaults, string eventName)
    {
        defaults ??= new ClassDefaultsReader();
        var specifications = package.Exports
            .Where(export => package.GetClassName(export).Equals(VisualSpecClass, StringComparison.OrdinalIgnoreCase))
            .ToLookup(export => export.Name, StringComparer.OrdinalIgnoreCase);
        var parsedSpecs = new Dictionary<string, VisualSpecification?>(StringComparer.OrdinalIgnoreCase);
        var effectClasses = new Dictionary<int, EffectClassMetadata>();
        var bindings = new List<AliveVisualSpawnBinding>();

        foreach (var export in package.Exports)
        {
            if (!package.GetClassName(export).Equals(VisualResponseClass, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var properties = PropertyReader.ReadObjectProperties(package, export, out _);
                if (ReadEventSource(package, properties, eventName) is not { } source) continue;
                foreach (string name in ReadSpecificationNames(package, properties, VisualSpecClass))
                {
                    if (!parsedSpecs.TryGetValue(name, out var specification))
                    {
                        foreach (var candidate in specifications[name])
                        {
                            try { specification = ReadVisualSpecification(package, candidate); }
                            catch (Exception ex) when (IsMalformedPayload(ex)) { continue; }
                            break;
                        }
                        parsedSpecs[name] = specification;
                    }
                    if (specification is not null)
                        AddVisualSpawns(package, defaults, eventName, source, specification, effectClasses, bindings);
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // A damaged response does not prevent other bindings from loading.
            }
        }

        return bindings.AsReadOnly();
    }

    private static string? ReadEventSource(UnrealPackage package, PropertyBag properties, string eventName)
    {
        if (!eventName.Equals(CleanName(properties.GetString("Event")), StringComparison.OrdinalIgnoreCase)) return null;
        return CleanName(properties.GetString("SourceClassName")) ?? GetObjectName(package, properties.GetObjectRef("SourceClass"));
    }

    private static IEnumerable<string> ReadSpecificationNames(UnrealPackage package, PropertyBag properties, string specClass)
    {
        // SpecificationClass points at the UClass; SpecificationType names its instance in this package.
        foreach (var spec in ReadTaggedArray(package, properties, "Specification"))
        {
            string? name = CleanName(spec.GetString("SpecificationType"));
            int classRef = spec.GetObjectRef("SpecificationClass");
            if (name is not null && specClass.Equals(GetObjectName(package, classRef), StringComparison.OrdinalIgnoreCase))
                yield return name;
        }
    }

    private static void AddVisualSpawns(UnrealPackage package, ClassDefaultsReader defaults, string triggerEvent,
        string source, VisualSpecification specification, Dictionary<int, EffectClassMetadata> effectClasses,
        List<AliveVisualSpawnBinding> bindings)
    {
        foreach (var effect in specification.EffectClasses)
        {
            if (!effectClasses.TryGetValue(effect.Reference, out var metadata))
            {
                var effectClass = defaults.ResolveExport(new(package, effect.Reference), package);
                if (effectClass is { } resolved && resolved.Package.GetExport(resolved.Index) is { ClassIndex: 0 })
                {
                    var classDefaults = defaults.ResolveClass(resolved.Package, resolved.Index);
                    bool isLight = defaults.IsDerivedFrom(resolved.Package, resolved.Index, "Light");
                    UnrealColor? lightColor = null;
                    float lightBrightness = 0f;
                    float lightRadius = 0f;
                    byte lightType = 0;
                    byte lightEffect = 0;
                    float lightCone = 0f;
                    byte lightPeriod = 32;
                    PackageObjectReference? lightPalette = null;
                    if (isLight)
                    {
                        lightColor = classDefaults.Properties.GetColor("LightColor") ?? new UnrealColor(255, 255, 255, 255);
                        float rawBright = classDefaults.Properties.GetFloat("LightBrightness", 0.35f);
                        lightBrightness = float.IsFinite(rawBright) && rawBright >= 0f ? rawBright : 0.35f;
                        float rawRad = classDefaults.Properties.GetFloat("LightRadius", 512f);
                        lightRadius = float.IsFinite(rawRad) && rawRad > 0f
                            ? Math.Clamp(rawRad * UnrealCoords.UnitToMeters, 0.5f, 45f)
                            : 5.12f;
                        lightType = (byte)Math.Clamp(classDefaults.Properties.GetInt("LightType", 1), 0, 255);
                        lightEffect = (byte)Math.Clamp(classDefaults.Properties.GetInt("LightEffect", 0), 0, 255);
                        lightCone = BsmLevelLoader.ComputeSpotConeHalfAngleDegrees(classDefaults.Properties.GetInt("LightCone", 128));
                        lightPeriod = (byte)Math.Clamp(classDefaults.Properties.GetInt("LightPeriod", 32), 0, 255);
                        lightPalette = ResolveLightPaletteTexture(package, defaults, classDefaults.Skins);
                    }

                    PackageObjectReference[]? skinRefs = classDefaults.Skins.Count > 0
                        ? classDefaults.Skins.Select(skin => defaults.ResolveExport(skin, package) ?? skin).ToArray()
                        : null;

                    metadata = new(
                        BsmLevelLoader.ResolveClassLabel(defaults, resolved),
                        defaults.ResolveExport(classDefaults.SkeletalMesh, package),
                        defaults.ResolveExport(classDefaults.StaticMesh, package),
                        ScriptedSequenceReader.ReadStartingAnimation(
                            classDefaults.GetPropertyOwner("StartingPose") ?? resolved.Package, classDefaults.Properties),
                        isLight,
                        lightColor,
                        lightBrightness,
                        lightRadius,
                        lightType,
                        lightEffect,
                        lightCone,
                        lightPeriod,
                        lightPalette,
                        skinRefs);
                }
                effectClasses[effect.Reference] = metadata;
            }
            int[]? localSkinRefs = metadata.DefaultSkinReferences is { Count: > 0 } sr
                ? sr.Select(r => r.Package == package && r.Index > 0 ? r.Index : 0).ToArray()
                : null;
            int localPaletteRef = metadata.SpawnedLightPaletteReference is { Index: > 0 } lp && lp.Package == package ? lp.Index : 0;
            bindings.Add(new AliveVisualSpawnBinding(source, specification.Name, effect.Name, effect.Reference,
                metadata.Label, specification.AttachmentBone, specification.AttachToSource,
                specification.LocationOffsetMeters, specification.RotationOffset, metadata.SkeletalMesh?.Index ?? 0,
                metadata.StaticMesh?.Index ?? 0)
            {
                TriggerEvent = triggerEvent,
                SkeletalMeshReference = metadata.SkeletalMesh,
                StaticMeshReference = metadata.StaticMesh,
                StartingPoseAnimation = metadata.StartingPoseAnimation,
                IsSpawnedLight = metadata.IsSpawnedLight,
                SpawnedLightColor = metadata.SpawnedLightColor,
                SpawnedLightBrightness = metadata.SpawnedLightBrightness,
                SpawnedLightRadius = metadata.SpawnedLightRadius,
                SpawnedLightType = metadata.SpawnedLightType,
                SpawnedLightEffect = metadata.SpawnedLightEffect,
                SpawnedLightConeDegrees = metadata.SpawnedLightConeDegrees,
                SpawnedLightPeriod = metadata.SpawnedLightPeriod,
                SpawnedLightPaletteReference = metadata.SpawnedLightPaletteReference,
                SpawnedLightPaletteRef = localPaletteRef,
                DefaultSkinReferences = metadata.DefaultSkinReferences,
                DefaultSkinMaterialRefs = localSkinRefs
            });
        }
    }

    private static PackageObjectReference? ResolveLightPaletteTexture(
        UnrealPackage mapPackage, ClassDefaultsReader defaults, IReadOnlyList<PackageObjectReference> skins)
    {
        if (skins.Count == 0 || skins[0].Index == 0)
            return null;
        if (defaults.ResolveExport(skins[0], mapPackage) is not { Index: > 0 } resolved)
            return null;
        if (resolved.Package.GetExport(resolved.Index) is not { } exp)
            return null;
        return resolved.Package.GetClassName(exp).Equals("Texture", StringComparison.OrdinalIgnoreCase)
            ? resolved
            : null;
    }

    public static VisualEffectKind ClassifyVisualEffect(string? name)
    {
        if (name is null) return VisualEffectKind.Generic;
        if (Has(name, "spark")) return VisualEffectKind.Sparks;
        if (Has(name, "electric") && (Has(name, "flash") || Has(name, "light")))
            return VisualEffectKind.ElectricFlash;
        if (Has(name, "explos") || Has(name, "detonat")) return VisualEffectKind.Explosion;
        if (Has(name, "blood") || Has(name, "gore")) return VisualEffectKind.Blood;
        if (Has(name, "drip") || Has(name, "waterleak")) return VisualEffectKind.WaterDrip;
        if (Has(name, "splash") || Has(name, "water")) return VisualEffectKind.WaterSplash;
        if (Has(name, "dust") || Has(name, "debris")) return VisualEffectKind.DustDebris;
        if (Has(name, "fire") || Has(name, "flame") || Has(name, "burning")) return VisualEffectKind.Fire;
        if (Has(name, "fadeout")) return VisualEffectKind.FadeOut;
        if (Has(name, "lightpulse") || Has(name, "dynamiclight")) return VisualEffectKind.LightPulse;
        return VisualEffectKind.Generic;
    }

    private static SoundEffectBinding? ReadSound(UnrealPackage package, ExportEntry export, PropertyBag defaults)
    {
        var properties = PropertyReader.ReadObjectProperties(package, export, out _);
        var names = ReadTaggedArray(package, properties, "SoundSpecs")
            .Select(spec =>
            {
                int reference = spec.GetObjectRef("SoundToPlay");
                if (package.GetClassName(reference).Equals("Sound", StringComparison.OrdinalIgnoreCase) &&
                    GetObjectName(package, reference) is { } soundName)
                    return soundName;

                // Streaming definitions generally have a null SoundToPlay and a literal clip name.
                return CleanName(spec.GetString("SoundName"));
            })
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0) return null;

        bool hasMonoloopProp = properties.Contains("Monoloop");
        var mono = ReadStruct(package, properties, "Monoloop");
        var poly = ReadStruct(package, properties, "Polyloop");
        var polyRange = ReadStruct(package, poly, "PolyLoopRange");
        int loopSoundLimit = Math.Max(0, poly?.GetInt("LoopSoundLimit", 0) ?? 0);
        bool playOnce = properties.GetBool("PlayOnce");
        bool retriggerable = properties.GetBool("Retriggerable", defaults.GetBool("Retriggerable", true));

        // UE2 SoundEffectSpecification defaults Monoloop to (0, 0) (continuous seamless loop) and omits
        // the struct when unchanged; one-shots explicitly serialize Monoloop=(-1, -1). Positive ranges
        // specify periodic retrigger delays in seconds rather than a seamless waveform loop.
        var monoInterval = ReadNonNegativeRange(mono);
        var polyInterval = ReadNonNegativeRange(polyRange);
        bool looping = !playOnce &&
            (properties.GetBool("IsThreePartSound") ||
             !hasMonoloopProp ||
             IsContinuousLoopRange(monoInterval) ||
             IsContinuousLoopRange(polyInterval));
        EffectScalarRange repeatInterval = default;
        if (!playOnce && !looping)
        {
            if (monoInterval is { Max: > 0f } mr) repeatInterval = mr;
            else if (polyInterval is { Max: > 0f } pr) repeatInterval = pr;
        }
        float volumePercent = properties.GetFloat("Volume", properties.GetInt("Volume", 100));
        float Radius(string name) =>
            Math.Max(0f, Number(properties, name, Number(defaults, name))) * UnrealCoords.UnitToMeters;

        var delay = ReadStruct(package, properties, "DelayRange") ?? ReadStruct(package, defaults, "DelayRange");
        float rawFadeIn = Number(properties, "FadeInTime", Number(defaults, "FadeInTime", 0f));
        float rawFadeOut = Number(properties, "FadeOutTime", Number(defaults, "FadeOutTime", 0f));
        return new SoundEffectBinding(export.Name, export.Name, Array.AsReadOnly(names),
            Math.Clamp(float.IsFinite(volumePercent) ? volumePercent / 100f : 1f, 0f, 1f),
            Radius("InnerRadius"), Radius("OuterRadius"), looping, properties.GetBool("AttachToSource"))
        {
            IsLocal = properties.GetBool("Local", defaults.GetBool("Local")),
            DelaySeconds = delay is null ? default : new(Number(delay, "Min"), Number(delay, "Max")),
            VolumeCategory = properties.GetInt("VolumeCategory", defaults.GetInt("VolumeCategory", 0)),
            RepeatIntervalSeconds = repeatInterval,
            LoopSoundLimit = loopSoundLimit,
            Retriggerable = retriggerable,
            FadeInSeconds = rawFadeIn > 0f ? rawFadeIn : 0f,
            FadeOutSeconds = rawFadeOut > 0f ? rawFadeOut : 0f
        };
    }

    private static VisualSpecification ReadVisualSpecification(UnrealPackage package, ExportEntry export)
    {
        var properties = PropertyReader.ReadObjectProperties(package, export, out _);
        var effects = new List<(int Reference, string Name)>();
        if (properties.TryGet("EffectClass", out var classes) && classes.Kind == PropertyKind.Array)
        {
            var reader = new UnrealReader(classes.RawBytes);
            int count = reader.ReadCompactIndex();
            if (count < 0 || count > reader.Remaining) throw new InvalidDataException("Invalid EffectClass array count.");
            for (int i = 0; i < count; i++)
            {
                int reference = reader.ReadCompactIndex();
                if (GetObjectName(package, reference) is { } name) effects.Add((reference, name));
            }
            if (reader.Remaining != 0) throw new InvalidDataException("Trailing bytes in EffectClass array.");
        }

        return new(export.Name, effects.ToArray(), CleanName(properties.GetString("AttachmentBone")),
            properties.GetBool("AttachToSource"),
            UnrealCoords.ToGodotPoint(properties.GetVector3("LocationOffset") ?? Vector3.Zero),
            properties.GetRotator("RotationOffset") ?? default);
    }

    private static ModEffectBinding ReadMod(UnrealPackage package, string name, PropertyBag properties)
    {
        bool shake = IsShake(name);
        bool blur = IsBlur(name);
        float shakeIntensity = 0f, blurIntensity = 0f, duration = 0f;
        foreach (var definition in ReadTaggedArray(package, properties, "ModDefinitions"))
        {
            var group = definition.GetString("GroupName") ?? string.Empty;
            bool groupShake = IsShake(group);
            bool groupBlur = IsBlur(group);
            shake |= groupShake;
            blur |= groupBlur;
            if (groupShake || groupBlur || IsShake(name) || IsBlur(name))
            {
                float value = definition.GetBool("UseExternalValue") ? 0f : Math.Abs(Number(definition, "Value"));
                if (groupShake || IsShake(name)) shakeIntensity = Math.Max(shakeIntensity, value);
                if (groupBlur || IsBlur(name)) blurIntensity = Math.Max(blurIntensity, value);
                if (!definition.GetBool("UseExternalDuration"))
                    duration = Math.Max(duration, Number(definition, "Duration"));
            }
        }

        return new ModEffectBinding(name, name, shake, shake ? Math.Clamp(shakeIntensity > 0f ? shakeIntensity : 0.45f, 0.1f, 1f) : 0f,
            duration > 0f ? duration : 1.5f, blur, blur ? Math.Clamp(blurIntensity > 0f ? blurIntensity : 0.55f, 0f, 1f) : 0f);
    }

    private static void AddVisualFeedback(Dictionary<string, HashSet<ModEffectBinding>> mods,
        string tag, string specName, string? className)
    {
        bool shake = IsShake(tag) || IsShake(specName) || IsShake(className);
        bool blur = IsBlur(tag) || IsBlur(specName) || IsBlur(className);
        if (!shake && !blur) return;
        bool longEffect = Has(tag, "long") || Has(specName, "long") || Has(className, "long");
        bool heavy = Has(tag, "big") || Has(specName, "large") || Has(className, "large");
        Add(mods, tag, new ModEffectBinding(tag, specName, shake, shake ? (heavy ? 0.75f : 0.4f) : 0f,
            longEffect ? 3f : (blur ? 2f : 0.8f), blur, blur ? 0.6f : 0f));
    }

    private static PropertyBag[] ReadTaggedArray(UnrealPackage package, PropertyBag properties, string name)
    {
        if (!properties.TryGet(name, out var array) || array.Kind != PropertyKind.Array)
            return Array.Empty<PropertyBag>();

        var reader = new UnrealReader(array.RawBytes);
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining / 5)
            throw new InvalidDataException($"Invalid {name} tagged struct array count.");

        var entries = new PropertyBag[count];
        for (int i = 0; i < entries.Length; i++)
            entries[i] = PropertyReader.ReadTaggedProperties(package, ref reader);
        if (reader.Remaining != 0) throw new InvalidDataException($"Trailing bytes in {name} array.");
        return entries;
    }

    private static PropertyBag? ReadStruct(UnrealPackage package, PropertyBag? properties, string name)
    {
        if (properties is null || !properties.TryGet(name, out var value) || value.Kind != PropertyKind.Struct)
            return null;
        var reader = new UnrealReader(value.RawBytes);
        return PropertyReader.ReadTaggedProperties(package, ref reader);
    }

    // Negative endpoints are the native disabled-loop sentinel.
    private static EffectScalarRange? ReadNonNegativeRange(PropertyBag? range)
    {
        if (range is null) return null;
        float min = Number(range, "Min", -1f);
        float max = Number(range, "Max", -1f);
        if (Math.Max(min, max) < 0f) return null;
        float lo = Math.Max(0f, min);
        float hi = Math.Max(lo, max);
        return new EffectScalarRange(lo, hi);
    }

    private static bool IsContinuousLoopRange(EffectScalarRange? range) =>
        range is { Min: <= 0f, Max: <= 0f };

    private static float Number(PropertyBag properties, string name, float fallback = 0f)
    {
        float number = properties.GetFloat(name, fallback);
        return float.IsFinite(number) ? number : fallback;
    }

    private static string? CleanName(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)
            ? null : value.Trim();

    private static string? GetObjectName(UnrealPackage package, int reference) => CleanName(
        package.GetExport(reference)?.Name ?? (reference == int.MinValue ? null : package.GetImport(reference)?.Name));

    private static bool IsShake(string? name) => Has(name, "rumble") || Has(name, "camerashake") ||
        name?.EndsWith("shake", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsBlur(string? name) => Has(name, "doublevision") || Has(name, "screenblur") ||
        name?.EndsWith("blur", StringComparison.OrdinalIgnoreCase) == true;

    private static bool Has(string? name, string fragment) =>
        name?.Contains(fragment, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsMalformedPayload(Exception ex) =>
        ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or OverflowException;

    private static void Add<T>(Dictionary<string, HashSet<T>> effects, string tag, T binding)
    {
        if (!effects.TryGetValue(tag, out var bindings))
            effects.Add(tag, bindings = new HashSet<T>());
        bindings.Add(binding);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<T>> Freeze<T>(Dictionary<string, HashSet<T>> effects) =>
        new ReadOnlyDictionary<string, IReadOnlyList<T>>(effects.ToDictionary(entry => entry.Key,
            entry => (IReadOnlyList<T>)Array.AsReadOnly(entry.Value.ToArray()), StringComparer.OrdinalIgnoreCase));
}
