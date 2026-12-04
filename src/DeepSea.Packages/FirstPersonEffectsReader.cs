using System.Numerics;

namespace DeepSea.Packages;

public enum FirstPersonEmitterKind { Beam, Sprite }

public readonly record struct EffectScalarRange(float Min, float Max);

public readonly record struct EffectVectorRange(Vector3 Min, Vector3 Max);

public readonly record struct FirstPersonParticleColorKey(float Time, UnrealColor Color);

public readonly record struct FirstPersonParticleSizeKey(float Time, float Scale);

public sealed record FirstPersonBeamEndpoint(
    string? ActorTag, EffectVectorRange OffsetMeters, float Weight, bool OverrideEndPointTypeWithActor);

public sealed record FirstPersonEmitter(
    FirstPersonEmitterKind Kind, PackageObjectReference Material, int FramesAcross, int FramesDown)
{
    public EffectVectorRange StartLocationMeters { get; init; }
    public Vector3 StartLocationOffsetMeters { get; init; }
    public EffectVectorRange StartSizeMeters { get; init; }
    public EffectVectorRange StartVelocityMetersPerSecond { get; init; }
    public EffectScalarRange LifetimeSeconds { get; init; }
    public EffectScalarRange InitialDelaySeconds { get; init; }
    public float ParticlesPerSecond { get; init; }
    public float InitialParticlesPerSecond { get; init; }
    public bool AutomaticInitialSpawning { get; init; } = true;
    public bool RespawnDeadParticles { get; init; } = true;
    public int MaxParticles { get; init; }
    public int CoordinateSystem { get; init; }
    public bool UniformSize { get; init; }
    public MaterialBlendMode Blend { get; init; }
    public int EndPointMode { get; init; }
    public EffectScalarRange BeamDistanceMeters { get; init; }
    public IReadOnlyList<FirstPersonBeamEndpoint> BeamEndPoints { get; init; } = [];
    public int LowFrequencyPoints { get; init; }
    public int HighFrequencyPoints { get; init; }
    public EffectVectorRange LowFrequencyNoiseMeters { get; init; }
    public EffectVectorRange HighFrequencyNoiseMeters { get; init; }
    public IReadOnlyList<FirstPersonParticleColorKey> ColorScale { get; init; } = [];
    public IReadOnlyList<FirstPersonParticleSizeKey> SizeScale { get; init; } = [];
}

public sealed record FirstPersonVisualEffectBinding(
    string Tag, string SpecName, string EffectClassName, string? AttachmentBone, bool AttachToSource,
    Vector3 LocationOffsetMeters, UnrealRotator RotationOffset, PackageObjectReference? OverlayMaterial,
    IReadOnlyList<FirstPersonEmitter> Emitters)
{
    public EffectScalarRange? AutoResetDelaySeconds { get; init; }
}

public static partial class EffectsCatalogReader
{
    private sealed record FirstPersonEffectClass(
        PackageObjectReference? OverlayMaterial, IReadOnlyList<FirstPersonEmitter> Emitters,
        EffectScalarRange? AutoResetDelaySeconds);

    private static FirstPersonEffectClass? ReadFirstPersonEffectClass(
        UnrealPackage map, ClassDefaultsReader defaults, int reference)
    {
        var visited = new HashSet<PackageObjectReference>();
        var current = new PackageObjectReference(map, reference);
        IReadOnlyList<FirstPersonEmitter>? emitters = null;
        PackageObjectReference? overlayMaterial = null;
        bool hasOverlayProperty = false;
        bool? autoReset = null;
        EffectScalarRange? resetDelay = null;
        while (defaults.ResolveExport(current, map) is { } source && visited.Add(source) &&
            source.Package.GetExport(source.Index) is { ClassIndex: 0 } export)
        {
            current = new(source.Package, export.SuperIndex);
            if (ClassDefaultsReader.ReadDefaults(source.Package, export) is not { } properties) continue;

            if (!hasOverlayProperty && properties.TryGet("OverlayMaterial", out var overlay))
            {
                hasOverlayProperty = true;
                if (overlay is { Kind: PropertyKind.Object, Value: int materialRef })
                    overlayMaterial = defaults.ResolveExport(new(source.Package, materialRef), map);
            }
            if (emitters is null && properties.TryGet("Emitters", out var array) && array.Kind == PropertyKind.Array)
                emitters = ReadFirstPersonEmitters(map, defaults, source.Package, array.RawBytes);
            if (autoReset is null && properties.TryGet("AutoReset", out var reset))
                autoReset = reset.Value is true;
            if (resetDelay is null && ReadStruct(source.Package, properties, "TimeTillResetRange") is { } range)
                resetDelay = new(Number(range, "Min"), Number(range, "Max"));
        }

        return overlayMaterial is not null || emitters is { Count: > 0 }
            ? new(overlayMaterial, emitters ?? [], autoReset == true ? resetDelay : null) : null;
    }

    private static IReadOnlyList<FirstPersonEmitter> ReadFirstPersonEmitters(
        UnrealPackage map, ClassDefaultsReader defaults, UnrealPackage owner, byte[] payload)
    {
        var reader = new UnrealReader(payload);
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining) return [];
        var emitters = new List<FirstPersonEmitter>();
        for (int i = 0; i < count; i++)
        {
            int reference = reader.ReadCompactIndex();
            if (defaults.ResolveExport(new(owner, reference), map) is not { } emitter) continue;
            try
            {
                if (ReadFirstPersonEmitter(map, defaults, emitter) is { } entry)
                    emitters.Add(entry);
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // Continue with the remaining emitter templates after a malformed entry.
            }
        }
        return reader.Remaining == 0 ? emitters.AsReadOnly() : [];
    }

    private static FirstPersonEmitter? ReadFirstPersonEmitter(
        UnrealPackage map, ClassDefaultsReader defaults, PackageObjectReference source)
    {
        var owner = source.Package;
        if (owner.GetExport(source.Index) is not { } export) return null;
        FirstPersonEmitterKind? kind = owner.GetClassName(export) switch
        {
            "BeamEmitter" => FirstPersonEmitterKind.Beam,
            "SpriteEmitter" => FirstPersonEmitterKind.Sprite,
            _ => null
        };
        if (kind is null) return null;
        var properties = PropertyReader.ReadObjectProperties(owner, export, out _);
        if (defaults.ResolveExport(new(owner, properties.GetObjectRef("Material")), map) is not { } material) return null;

        var emitter = new FirstPersonEmitter(kind.Value, material,
            Math.Max(1, properties.GetInt("TextureUSubdivisions", 1)),
            Math.Max(1, properties.GetInt("TextureVSubdivisions", 1)))
        {
            StartLocationMeters = ReadEffectVectorRange(owner, properties, "StartLocationRange"),
            StartLocationOffsetMeters = UnrealCoords.ToGodotPoint(properties.GetVector3("StartLocationOffset") ?? Vector3.Zero),
            StartSizeMeters = ReadEffectVectorRange(owner, properties, "StartSizeRange"),
            StartVelocityMetersPerSecond = ReadEffectVectorRange(owner, properties, "StartVelocityRange"),
            LifetimeSeconds = ReadEffectRange(owner, properties, "LifetimeRange"),
            InitialDelaySeconds = ReadEffectRange(owner, properties, "InitialDelayRange"),
            ParticlesPerSecond = Number(properties, "ParticlesPerSecond"),
            InitialParticlesPerSecond = Number(properties, "InitialParticlesPerSecond"),
            AutomaticInitialSpawning = properties.GetBool("AutomaticInitialSpawning", true),
            RespawnDeadParticles = properties.GetBool("RespawnDeadParticles", true),
            MaxParticles = properties.GetInt("MaxParticles"),
            CoordinateSystem = properties.GetInt("CoordinateSystem"),
            UniformSize = properties.GetBool("UniformSize"),
            ColorScale = properties.GetBool("UseColorScale") ? Array.AsReadOnly(ReadTaggedArray(owner, properties, "ColorScale")
                .Select(key => new FirstPersonParticleColorKey(Number(key, "RelativeTime"), key.GetColor("Color") ?? default))
                .Where(key => float.IsFinite(key.Time)).OrderBy(key => key.Time).ToArray()) : [],
            SizeScale = properties.GetBool("UseSizeScale") && !properties.GetBool("UseRegularSizeScale", true)
                ? Array.AsReadOnly(ReadTaggedArray(owner, properties, "SizeScale")
                    .Select(key => new FirstPersonParticleSizeKey(Number(key, "RelativeTime"), Number(key, "RelativeSize")))
                    .Where(key => float.IsFinite(key.Time) && float.IsFinite(key.Scale)).OrderBy(key => key.Time).ToArray()) : [],
            // Both native beam and sprite emitters inherit FB_Translucent from ParticleEmitter.
            Blend = properties.GetInt("Blending", 2) switch
            {
                1 => MaterialBlendMode.Transparent,
                2 => MaterialBlendMode.Translucent,
                3 => MaterialBlendMode.Modulate,
                _ => MaterialBlendMode.Opaque
            }
        };
        if (kind != FirstPersonEmitterKind.Beam) return emitter;

        var distance = ReadEffectRange(owner, properties, "BeamDistanceRange");
        return emitter with
        {
            EndPointMode = properties.GetInt("DetermineEndPointBy"),
            BeamDistanceMeters = new(distance.Min * UnrealCoords.UnitToMeters, distance.Max * UnrealCoords.UnitToMeters),
            BeamEndPoints = Array.AsReadOnly(ReadTaggedArray(owner, properties, "BeamEndPoints")
                .Select(point => new FirstPersonBeamEndpoint(CleanName(point.GetString("ActorTag")),
                    ReadEffectVectorRange(owner, point, "Offset"), Number(point, "Weight"),
                    point.GetBool("OverrideEndPointTypeWithActor"))).ToArray()),
            LowFrequencyPoints = properties.GetInt("LowFrequencyPoints"),
            HighFrequencyPoints = properties.GetInt("HighFrequencyPoints"),
            LowFrequencyNoiseMeters = ReadEffectVectorRange(owner, properties, "LowFrequencyNoiseRange"),
            HighFrequencyNoiseMeters = ReadEffectVectorRange(owner, properties, "HighFrequencyNoiseRange")
        };
    }

    private static EffectScalarRange ReadEffectRange(UnrealPackage owner, PropertyBag? properties, string name)
    {
        if (ReadStruct(owner, properties, name) is not { } range) return default;
        return new(Number(range, "Min"), Number(range, "Max"));
    }

    private static EffectVectorRange ReadEffectVectorRange(UnrealPackage owner, PropertyBag properties, string name)
    {
        if (ReadStruct(owner, properties, name) is not { } range) return default;
        var x = ReadEffectRange(owner, range, "X");
        var y = ReadEffectRange(owner, range, "Y");
        var z = ReadEffectRange(owner, range, "Z");
        return new(UnrealCoords.ToGodotPoint(new(x.Min, y.Min, z.Min)),
            UnrealCoords.ToGodotPoint(new(x.Max, y.Max, z.Max)));
    }
}
