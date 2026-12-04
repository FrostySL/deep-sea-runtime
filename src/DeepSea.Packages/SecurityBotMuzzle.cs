using System.Numerics;

namespace DeepSea.Packages;

public sealed record SecurityBotMuzzle(
    int WeaponMeshRef, SecurityBotSocket WeaponMount, HavokLocalRig WeaponRig,
    string? IdleAnimation, string? FireAnimation, IReadOnlyList<SecurityBotMuzzleEffect> Effects)
{
    public SecurityBotTracer? Tracer { get; init; }
}

public sealed record SecurityBotMuzzleEffect(
    string AttachmentBone, Vector3 LocationOffsetMeters, UnrealRotator RotationOffset, int EmitterAction,
    IReadOnlyList<SecurityBotMuzzleSprite> Sprites, SecurityBotMuzzleLight? Light);

public sealed record SecurityBotMuzzleSprite(
    FirstPersonEmitter Emitter, int MaterialRef, int UseDirectionAs, float InitialParticlesPerSecond, bool RespawnDeadParticles);

public sealed record SecurityBotMuzzleLight(
    UnrealColor Color, float RadiusMeters, float Brightness, float LifetimeSeconds, int LightType, int LightPeriod);


public sealed record SecurityBotTracer(
    IReadOnlyList<SecurityBotTracerSprite> Sprites, IReadOnlyList<SecurityBotTracerRibbon> Ribbons);

public readonly record struct SecurityBotTracerColorKey(float RelativeTime, UnrealColor Color);
public readonly record struct SecurityBotTracerSizeKey(float RelativeTime, float RelativeSize);
public readonly record struct SecurityBotTracerVelocityKey(float RelativeTime, Vector3 RelativeVelocity);

public sealed record SecurityBotTracerSprite(FirstPersonEmitter Emitter, int MaterialRef, int UseDirectionAs)
{
    public bool AutomaticInitialSpawning { get; init; }
    public bool ForceMinimumOneFrameLifetime { get; init; }
    public bool UseColorScale { get; init; }
    public bool UseRegularSizeScale { get; init; }
    public EffectScalarRange StartSpinRange { get; init; }
    public EffectScalarRange SpinsPerSecond { get; init; }
    public IReadOnlyList<SecurityBotTracerColorKey> ColorScale { get; init; } = [];
    public IReadOnlyList<SecurityBotTracerSizeKey> SizeScale { get; init; } = [];
    public IReadOnlyList<SecurityBotTracerVelocityKey> VelocityScale { get; init; } = [];
}

public sealed record SecurityBotTracerRibbon(int MaterialRef, MaterialBlendMode Blend)
{
    public int CoordinateSystem { get; init; }
    public int SplineDegree { get; init; }
    public int MaxParticles { get; init; }
    public float WidthMeters { get; init; }
    public float TextureUScale { get; init; }
    public float TextureVScale { get; init; }
    public float InitialSegmentsPerSecond { get; init; }
    public EffectScalarRange LifetimeSeconds { get; init; }
    public EffectScalarRange SegmentLifetimeSeconds { get; init; }
    public EffectVectorRange StartVelocityMetersPerSecond { get; init; }
    public EffectVectorRange VelocityDeviationMetersPerSecond { get; init; }
    public bool AutomaticInitialSpawning { get; init; }
    public bool MatchPawnVelocity { get; init; }
    public bool UseSpawnLocationOffsetFromBaseParticle { get; init; }
    public bool UseSpawnVelocityOffsetFromBaseParticle { get; init; }
    public bool AnchorBaseParticleLocationToOwnerLocation { get; init; }
    public bool BillboardSheets { get; init; }
    public bool ClampUCoordToRibbonSegment { get; init; }
    public bool DecayPoints { get; init; }
    public bool UseColorScale { get; init; }
    public bool UseSegmentColorScale { get; init; }
    public IReadOnlyList<SecurityBotTracerColorKey> ColorScale { get; init; } = [];
    public IReadOnlyList<SecurityBotTracerColorKey> SegmentColorScale { get; init; } = [];
}

public static partial class EffectsCatalogReader
{
    internal static SecurityBotMuzzle? ReadSecurityBotMuzzle(UnrealPackage map, ClassDefaultsReader defaults,
        PackageObjectReference pawn, IReadOnlyDictionary<string, SecurityBotSocket> bodySockets,
        Func<PackageObjectReference?, int> loadMesh, Func<UnrealPackage, int, int> loadMaterial)
    {
        var pawnDefaults = defaults.ResolveClass(pawn.Package, pawn.Index);
        if (ResolveField(pawnDefaults, "WeaponClass") is not { } weapon ||
            weapon.Package.GetExport(weapon.Index) is not { ClassIndex: 0 })
            return null;

        var weaponDefaults = defaults.ResolveClass(weapon.Package, weapon.Index);
        if (ResolveField(weaponDefaults, "WeaponModel") is not { } mesh ||
            CleanName(weaponDefaults.Properties.GetString("AttachBone")) is not { } attachment ||
            weaponDefaults.GetPropertyOwner("OnFiredEffects") is not { } effectsOwner ||
            HavokRootMotionReader.ReadLocalRig(mesh.Package, mesh.Index) is not { } rig)
            return null;

        try
        {
            var effects = new List<SecurityBotMuzzleEffect>();
            foreach (var binding in ReadTaggedArray(effectsOwner, weaponDefaults.Properties, "OnFiredEffects"))
            {
                if (CleanName(binding.GetString("AttachmentBone")) is not { } bone || rig.FindBone(bone) < 0 ||
                    CleanName(binding.GetString("AmmoType")) is not null || binding.GetInt("UpgradeType") != 0)
                    continue;

                var sprites = defaults.ResolveExport(new(effectsOwner, binding.GetObjectRef("EmitterClass")), map) is { } visual
                    ? ReadSecurityBotMuzzleSprites(map, defaults, visual, loadMaterial) : [];
                var light = ReadSecurityBotMuzzleLight(defaults.ResolveExport(
                    new(effectsOwner, binding.GetObjectRef("LightClass")), map), defaults);
                if (sprites.Count == 0 && light is null) continue;

                effects.Add(new(bone,
                    UnrealCoords.ToGodotPoint(binding.GetVector3("LocationOffset") ?? Vector3.Zero),
                    binding.GetRotator("RotationOffset") ?? default, binding.GetInt("EmitterAction"), sprites, light));
            }
            if (effects.Count == 0) return null;
            int meshRef = loadMesh(mesh);
            if (meshRef == 0) return null;

            string? fire = weaponDefaults.GetPropertyOwner("AttackAnimationInfos") is { } animationOwner
                ? ReadTaggedArray(animationOwner, weaponDefaults.Properties, "AttackAnimationInfos")
                    .Select(entry => CleanName(entry.GetString("AttackAnimation"))).FirstOrDefault(name => name is not null)
                : null;
            return new(meshRef, FindSecurityBotWeaponMount(bodySockets, attachment), rig,
                CleanName(weaponDefaults.Properties.GetString("IdlingAnim")), fire, effects.AsReadOnly())
            {
                Tracer = ReadSecurityBotTracer(map, defaults, weaponDefaults, loadMaterial)
            };
        }
        catch (Exception ex) when (IsMalformedPayload(ex))
        {
            return null;
        }

        PackageObjectReference? ResolveField(ActorPropertyMetadata metadata, string field) =>
            metadata.GetPropertyOwner(field) is { } owner
                ? defaults.ResolveExport(new(owner, metadata.Properties.GetObjectRef(field)), map) : null;
    }

    private static SecurityBotSocket FindSecurityBotWeaponMount(
        IReadOnlyDictionary<string, SecurityBotSocket> bodySockets, string attachment)
    {
        if (bodySockets.TryGetValue(attachment, out var socket)) return socket;
        var mounts = bodySockets.Values.Where(candidate =>
            candidate.Bone.Equals(attachment, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return mounts.Length == 1
            ? mounts[0]
            : new(attachment, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
    }

    private static IReadOnlyList<SecurityBotMuzzleSprite> ReadSecurityBotMuzzleSprites(UnrealPackage map,
        ClassDefaultsReader defaults, PackageObjectReference effect, Func<UnrealPackage, int, int> loadMaterial)
    {
        var sprites = new List<SecurityBotMuzzleSprite>();
        foreach (var source in ReadSecurityBotEffectEmitters(map, defaults, effect))
        {
            if (source.Package.GetExport(source.Index) is not { } export ||
                source.Package.GetClassName(export) != "SpriteEmitter")
                continue;

            if (ReadFirstPersonEmitter(map, defaults, source) is not
                { Kind: FirstPersonEmitterKind.Sprite, CoordinateSystem: 1 } emitter)
                continue;

            int material = loadMaterial(emitter.Material.Package, emitter.Material.Index);
            if (material == 0) continue;
            var sprite = PropertyReader.ReadObjectProperties(source.Package, export, out _);
            sprites.Add(new(emitter, material, sprite.GetInt("UseDirectionAs"),
                Number(sprite, "InitialParticlesPerSecond"), sprite.GetBool("RespawnDeadParticles")));
        }
        return sprites.AsReadOnly();
    }


    private static IReadOnlyList<PackageObjectReference> ReadSecurityBotEffectEmitters(
        UnrealPackage map, ClassDefaultsReader defaults, PackageObjectReference effect)
    {
        if (effect.Package.GetExport(effect.Index) is not { ClassIndex: 0 }) return [];
        var properties = defaults.ResolveClass(effect.Package, effect.Index);
        if (properties.GetPropertyOwner("Emitters") is not { } owner ||
            !properties.Properties.TryGet("Emitters", out var array) || array.Kind != PropertyKind.Array)
            return [];

        var reader = new UnrealReader(array.RawBytes);
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > reader.Remaining) return [];
        var emitters = new List<PackageObjectReference>();
        for (int i = 0; i < count; i++)
            if (defaults.ResolveExport(new(owner, reader.ReadCompactIndex()), map) is { } source)
                emitters.Add(source);
        return reader.Remaining == 0 ? emitters.AsReadOnly() : [];
    }


    private static SecurityBotTracer? ReadSecurityBotTracer(UnrealPackage map, ClassDefaultsReader defaults,
        ActorPropertyMetadata weapon, Func<UnrealPackage, int, int> loadMaterial)
    {
        if (weapon.GetPropertyOwner("TracerEffects") is not { } bindingOwner) return null;
        try
        {
            var sprites = new List<SecurityBotTracerSprite>();
            var ribbons = new List<SecurityBotTracerRibbon>();
            foreach (var binding in ReadTaggedArray(bindingOwner, weapon.Properties, "TracerEffects"))
            {
                if (CleanName(binding.GetString("AmmoType")) is not null || binding.GetInt("UpgradeType") != 0 ||
                    defaults.ResolveExport(new(bindingOwner, binding.GetObjectRef("EmitterClass")), map) is not { } effect)
                    continue;

                foreach (var source in ReadSecurityBotEffectEmitters(map, defaults, effect))
                {
                    if (source.Package.GetExport(source.Index) is not { } export) continue;
                    var properties = PropertyReader.ReadObjectProperties(source.Package, export, out _);
                    switch (source.Package.GetClassName(export))
                    {
                        case "SpriteEmitter":
                            if (ReadSecurityBotTracerSprite(map, defaults, source, properties, loadMaterial) is { } sprite)
                                sprites.Add(sprite);
                            break;
                        case "MultipleRibbonEmitter":
                            if (ReadSecurityBotTracerRibbon(map, defaults, source.Package, export, properties, loadMaterial) is { } ribbon)
                                ribbons.Add(ribbon);
                            break;
                    }
                }
            }
            return sprites.Count != 0 || ribbons.Count != 0 ? new(sprites.AsReadOnly(), ribbons.AsReadOnly()) : null;
        }
        catch (Exception ex) when (IsMalformedPayload(ex))
        {
            return null;
        }
    }

    private static SecurityBotTracerSprite? ReadSecurityBotTracerSprite(UnrealPackage map, ClassDefaultsReader defaults,
        PackageObjectReference source, PropertyBag properties, Func<UnrealPackage, int, int> loadMaterial)
    {
        if (ReadFirstPersonEmitter(map, defaults, source) is not { Kind: FirstPersonEmitterKind.Sprite } emitter)
            return null;
        int material = loadMaterial(emitter.Material.Package, emitter.Material.Index);
        if (material == 0) return null;

        var owner = source.Package;
        return new(emitter, material, properties.GetInt("UseDirectionAs"))
        {
            AutomaticInitialSpawning = properties.GetBool("AutomaticInitialSpawning"),
            ForceMinimumOneFrameLifetime = properties.GetBool("ForceMinimumOneFrameLifetime"),
            UseColorScale = properties.GetBool("UseColorScale"),
            UseRegularSizeScale = properties.GetBool("UseRegularSizeScale"),
            StartSpinRange = ReadEffectRange(owner, ReadStruct(owner, properties, "StartSpinRange"), "X"),
            SpinsPerSecond = ReadEffectRange(owner, ReadStruct(owner, properties, "SpinsPerSecondRange"), "X"),
            ColorScale = ReadSecurityBotTracerColors(owner, properties, "ColorScale"),
            SizeScale = Array.AsReadOnly(ReadTaggedArray(owner, properties, "SizeScale")
                .Select(key => new SecurityBotTracerSizeKey(Number(key, "RelativeTime"), Number(key, "RelativeSize"))).ToArray()),
            VelocityScale = Array.AsReadOnly(ReadTaggedArray(owner, properties, "VelocityScale")
                .Select(key => (Time: Number(key, "RelativeTime"), Velocity: key.GetVector3("RelativeVelocity")))
                .Where(key => key.Velocity.HasValue)
                .Select(key => new SecurityBotTracerVelocityKey(key.Time,
                    UnrealCoords.ToGodotDirection(key.Velocity.GetValueOrDefault()))).ToArray())
        };
    }

    private static SecurityBotTracerRibbon? ReadSecurityBotTracerRibbon(UnrealPackage map, ClassDefaultsReader defaults,
        UnrealPackage owner, ExportEntry export, PropertyBag properties, Func<UnrealPackage, int, int> loadMaterial)
    {
        if (defaults.ResolveExport(new(owner, properties.GetObjectRef("Material")), map) is not { } source)
            return null;
        int material = loadMaterial(source.Package, source.Index);
        float width = Number(properties, "RibbonWidth") * UnrealCoords.UnitToMeters;
        if (material == 0 || width <= 0f) return null;

        var effective = defaults.ResolveActor(owner, export, properties).Properties;
        var blend = effective.GetInt("Blending") switch
        {
            1 => MaterialBlendMode.Transparent,
            2 => MaterialBlendMode.Translucent,
            3 => MaterialBlendMode.Modulate,
            _ => MaterialBlendMode.Opaque
        };
        return new(material, blend)
        {
            CoordinateSystem = properties.GetInt("CoordinateSystem"),
            SplineDegree = effective.GetInt("RibbonSplineDegree"),
            MaxParticles = properties.GetInt("MaxParticles"),
            WidthMeters = width,
            TextureUScale = Number(properties, "RibbonTextureUScale"),
            TextureVScale = Number(effective, "RibbonTextureVScale"),
            InitialSegmentsPerSecond = Number(properties, "InitialSegmentsPerSecond"),
            LifetimeSeconds = ReadEffectRange(owner, properties, "LifetimeRange"),
            SegmentLifetimeSeconds = ReadEffectRange(owner, properties, "MaxSegmentLifetimeRange"),
            StartVelocityMetersPerSecond = ReadEffectVectorRange(owner, properties, "StartVelocityRange"),
            VelocityDeviationMetersPerSecond = ReadEffectVectorRange(owner, properties, "VelocityDeviationRange"),
            AutomaticInitialSpawning = effective.GetBool("AutomaticInitialSpawning"),
            MatchPawnVelocity = properties.GetBool("bMatchPawnVelocity"),
            UseSpawnLocationOffsetFromBaseParticle = properties.GetBool("UseSpawnLocationOffsetFromBaseParticle"),
            UseSpawnVelocityOffsetFromBaseParticle = properties.GetBool("UseSpawnVelocityOffsetFromBaseParticle"),
            AnchorBaseParticleLocationToOwnerLocation = properties.GetBool("AnchorBaseParticleLocationToOwnerLocation"),
            BillboardSheets = properties.GetBool("bBillboardSheets"),
            ClampUCoordToRibbonSegment = properties.GetBool("ClampUCoordToRibbonSegment"),
            DecayPoints = properties.GetBool("bDecayPoints"),
            UseColorScale = properties.GetBool("UseColorScale"),
            UseSegmentColorScale = properties.GetBool("UseSegmentColorScale"),
            ColorScale = ReadSecurityBotTracerColors(owner, properties, "ColorScale"),
            SegmentColorScale = ReadSecurityBotTracerColors(owner, properties, "SegmentColorScale")
        };
    }

    private static IReadOnlyList<SecurityBotTracerColorKey> ReadSecurityBotTracerColors(
        UnrealPackage owner, PropertyBag properties, string field) =>
        Array.AsReadOnly(ReadTaggedArray(owner, properties, field)
            .Select(key => (Time: Number(key, "RelativeTime"), Color: key.GetColor("Color")))
            .Where(key => key.Color.HasValue)
            .Select(key => new SecurityBotTracerColorKey(key.Time, key.Color.GetValueOrDefault())).ToArray());


    private static SecurityBotMuzzleLight? ReadSecurityBotMuzzleLight(
        PackageObjectReference? light, ClassDefaultsReader defaults)
    {
        if (light is not { } source || source.Package.GetExport(source.Index) is not { ClassIndex: 0 })
            return null;
        var properties = defaults.ResolveClass(source.Package, source.Index).Properties;
        float radius = Number(properties, "LightRadius") * UnrealCoords.UnitToMeters;
        float brightness = Number(properties, "LightBrightness");
        float lifetime = Number(properties, "LifeSpan");
        return radius > 0f && brightness > 0f && lifetime > 0f && properties.GetColor("LightColor") is { } color
            ? new(color, radius, brightness, lifetime, properties.GetInt("LightType"), properties.GetInt("LightPeriod"))
            : null;
    }
}
