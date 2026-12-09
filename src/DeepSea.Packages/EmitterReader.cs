using System.Numerics;

namespace DeepSea.Packages;

public enum EmitterCoordinateSystem { World, Relative, Independent, Camera }

public enum EmitterBlendMode { Translucent, Additive, Modulate, Opaque, Distortion }

public enum ParticleDirectionUsage
{
    None = 0,
    Up = 1,
    Right = 2,
    Forward = 3,
    Normal = 4,
    UpAndNormal = 5,
    RightAndNormal = 6,
    Scale = 7
}

public readonly record struct EmitterColorStop(float Time, UnrealColor Color);

public readonly record struct EmitterSizeStop(float Time, float Size);

public sealed record SubEmitterTemplate(
    string ClassName,
    int MaxParticles,
    float ParticlesPerSecond,
    EmitterCoordinateSystem CoordinateSystem,
    EmitterBlendMode BlendMode,
    int TextureRef,
    int StaticMeshRef,
    float LifetimeMin,
    float LifetimeMax,
    Vector3 SizeMin,
    Vector3 SizeMax,
    Vector3 VelocityMin,
    Vector3 VelocityMax,
    Vector3 Acceleration,
    UnrealColor ColorStart,
    UnrealColor ColorEnd,
    bool AutoDestroy,
    bool RespawnDeadParticles,
    Vector3 StartLocationOffset,
    Vector3 StartLocationSpread,
    int SubdivisionsU,
    int SubdivisionsV,
    float SecondsBeforeInactive)
{
    public IReadOnlyList<EmitterColorStop>? ColorStops { get; init; }
    public IReadOnlyList<EmitterSizeStop>? SizeStops { get; init; }
    public int MaterialRef { get; init; }
    public float VelocityLoss { get; init; }
    public Vector3 VelocityLossAxes { get; init; }
    public bool UseRandomSubdivision { get; init; }
    public bool SpinParticles { get; init; }
    public float StartSpinMinDegrees { get; init; }
    public float StartSpinMaxDegrees { get; init; }
    public float SpinSpeedMinDegPerSec { get; init; }
    public float SpinSpeedMaxDegPerSec { get; init; }
    public bool IsOneShot { get; init; }
    public float RelativeWarmupTime { get; init; }
    public bool EnablePerPixelLighting { get; init; }
    public bool EnableVertexLighting { get; init; } = true;
    public bool ActorUnlit { get; init; } = true;
    public ParticleDirectionUsage DirectionUsage { get; init; }
    public Vector3 ProjectionNormal { get; init; } = Vector3.UnitY;
    public int AddLocationFromOtherEmitter { get; init; } = -1;
}

public sealed record PlacedEmitterActor(
    int ActorExportRef,
    string ActorName,
    string? Label,
    string? Tag,
    string? AttachTag,
    Vector3 Position,
    Vector3 BasisX,
    Vector3 BasisY,
    Vector3 BasisZ,
    bool InitiallyHidden,
    IReadOnlyList<SubEmitterTemplate> SubEmitters)
{
    public int SpecialLitChannel { get; init; }
}

public sealed record EffectEmitterTemplate(
    string ClassName,
    IReadOnlyList<SubEmitterTemplate> SubEmitters)
{
    public float LifeSpanSeconds { get; init; }
}

/// <summary>Reads placed UE 141/56 Emitter actors and FXClass particle emitter templates.</summary>
public sealed class EmitterReader
{
    private static readonly UnrealColor DefaultWhite = new(255, 255, 255, 255);

    private readonly ClassDefaultsReader _defaults;
    private readonly Dictionary<PackageObjectReference, PropertyBag?> _classDefaultsCache = new();
    private readonly Dictionary<(UnrealPackage Package, int ClassIndex), PropertyBag> _mergedClassCache = new();

    public EmitterReader(ClassDefaultsReader defaults)
    {
        _defaults = defaults;
    }

    public static IReadOnlyList<PlacedEmitterActor> ReadPlacedEmitters(
        UnrealPackage pkg,
        IReadOnlyList<int> actorRefs,
        ClassDefaultsReader defaults,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh,
        Func<UnrealPackage, int, int>? resolveMaterial = null)
    {
        var reader = new EmitterReader(defaults);
        var result = new List<PlacedEmitterActor>();
        foreach (int actorRef in actorRefs)
        {
            var exp = pkg.GetExport(actorRef);
            if (exp is null || !defaults.IsDerivedFrom(pkg, exp.ClassIndex, "Emitter"))
                continue;

            try
            {
                var instProps = PropertyReader.ReadObjectProperties(pkg, exp, out _, isActor: true);
                if (reader.TryReadPlacedEmitter(pkg, exp, instProps, resolveMaterialTexture, loadStaticMesh, resolveMaterial) is { } placed)
                    result.Add(placed);
            }
            catch (InvalidDataException) { }
        }
        return result;
    }

    public static IReadOnlyDictionary<string, EffectEmitterTemplate> ReadEffectEmitters(
        UnrealPackage pkg,
        ClassDefaultsReader defaults,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh,
        Func<UnrealPackage, int, int>? resolveMaterial = null)
    {
        var reader = new EmitterReader(defaults);
        var result = new Dictionary<string, EffectEmitterTemplate>(StringComparer.OrdinalIgnoreCase);

        foreach (var exp in pkg.Exports)
        {
            if (exp.ClassIndex != 0)
                continue;

            string fullName = pkg.GetFullName(exp.Index);
            if (!fullName.StartsWith("FXClass.", StringComparison.OrdinalIgnoreCase) &&
                !defaults.IsDerivedFrom(pkg, exp.Index, "Emitter"))
                continue;

            try
            {
                var merged = reader.ResolveMergedClass(pkg, exp.Index);
                if (!merged.TryGet("Emitters", out var emittersProp) || emittersProp.Kind != PropertyKind.Array)
                    continue;

                var ownerPkg = FindPropertyOwner(pkg, exp.Index, "Emitters", defaults) ?? pkg;
                bool autoDestroy = merged.GetBool("AutoDestroy", false);
                bool actorUnlit = merged.GetBool("bUnlit", true);
                float rawLifeSpan = Number(merged, "LifeSpan", 0f);
                float lifeSpan = rawLifeSpan > 0f ? rawLifeSpan : 0f;
                var subEmitters = reader.ReadSubEmitters(
                    pkg, ownerPkg, emittersProp.RawBytes, autoDestroy, actorUnlit, resolveMaterialTexture, loadStaticMesh, resolveMaterial);
                if (subEmitters.Count == 0)
                    continue;

                var template = new EffectEmitterTemplate(exp.Name, subEmitters)
                {
                    LifeSpanSeconds = lifeSpan
                };
                result.TryAdd(exp.Name, template);
                result.TryAdd(fullName, template);
            }
            catch (InvalidDataException) { }
        }

        return result;
    }

    public PlacedEmitterActor? TryReadPlacedEmitter(
        UnrealPackage pkg,
        ExportEntry exp,
        PropertyBag instanceProps,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh,
        Func<UnrealPackage, int, int>? resolveMaterial = null)
    {
        var effective = ResolveEffectiveProperties(pkg, exp.ClassIndex, instanceProps);

        byte[]? rawEmitters = null;
        UnrealPackage emittersOwner = pkg;
        if (instanceProps.TryGet("Emitters", out var instArr) && instArr.Kind == PropertyKind.Array)
        {
            rawEmitters = instArr.RawBytes;
            emittersOwner = pkg;
        }
        else if (effective.TryGet("Emitters", out var clsArr) && clsArr.Kind == PropertyKind.Array)
        {
            rawEmitters = clsArr.RawBytes;
            emittersOwner = FindPropertyOwner(pkg, exp.ClassIndex, "Emitters", _defaults) ?? pkg;
        }

        if (rawEmitters is null)
            return null;

        bool autoDestroy = effective.GetBool("AutoDestroy", false);
        bool actorUnlit = effective.GetBool("bUnlit", true);
        var subEmitters = ReadSubEmitters(
            pkg, emittersOwner, rawEmitters, autoDestroy, actorUnlit, resolveMaterialTexture, loadStaticMesh, resolveMaterial);
        if (subEmitters.Count == 0)
            return null;

        var location = effective.GetVector3("Location") ?? Vector3.Zero;
        var rotation = effective.GetRotator("Rotation") ?? default;
        var prePivot = effective.GetVector3("PrePivot") ?? Vector3.Zero;

        // UE2 AEmitter ignores DrawScale/DrawScale3D during particle simulation; those only scale
        // the editor icon sprite. Keep particle transforms strictly rigid (unit scale).
        var (pos, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            location, rotation, 1f, Vector3.One, prePivot);

        string? label = CleanName(effective.GetString("Label"));
        string? tag = CleanName(effective.GetString("Tag"));
        string? attachTag = CleanName(effective.GetString("AttachTag"));
        bool hidden = effective.GetBool("bHidden", false) || effective.GetBool("bStartHidden", false);

        return new PlacedEmitterActor(
            exp.Index,
            exp.Name,
            label,
            tag,
            attachTag,
            pos,
            bx,
            by,
            bz,
            hidden,
            subEmitters)
        {
            SpecialLitChannel = effective.GetInt("SpecialLitChannel", 0)
        };
    }

    private IReadOnlyList<SubEmitterTemplate> ReadSubEmitters(
        UnrealPackage mapPkg,
        UnrealPackage arrayOwner,
        byte[] rawBytes,
        bool autoDestroy,
        bool actorUnlit,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh,
        Func<UnrealPackage, int, int>? resolveMaterial)
    {
        var reader = new UnrealReader(rawBytes);
        int count = reader.ReadCompactIndex();
        if (count <= 0 || count > 64 || count > reader.Remaining)
            return [];

        var list = new List<SubEmitterTemplate>(count);
        for (int i = 0; i < count; i++)
        {
            int subRef = reader.ReadCompactIndex();
            if (_defaults.ResolveExport(new(arrayOwner, subRef), mapPkg) is not { } resolved)
                continue;
            if (resolved.Package.GetExport(resolved.Index) is not { } subExp)
                continue;

            try
            {
                var inst = PropertyReader.ReadObjectProperties(resolved.Package, subExp, out _);
                var sub = TryBuildSubEmitter(
                    mapPkg, resolved.Package, subExp, inst, autoDestroy, actorUnlit, resolveMaterialTexture, loadStaticMesh, resolveMaterial);
                if (sub is not null)
                    list.Add(sub);
            }
            catch (InvalidDataException) { }
        }
        return list.AsReadOnly();
    }

    private SubEmitterTemplate? TryBuildSubEmitter(
        UnrealPackage mapPkg,
        UnrealPackage subPkg,
        ExportEntry subExp,
        PropertyBag instanceProps,
        bool actorAutoDestroy,
        bool actorUnlit,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh,
        Func<UnrealPackage, int, int>? resolveMaterial)
    {
        string cls = subPkg.GetClassName(subExp);
        var props = ResolveEffectiveProperties(subPkg, subExp.ClassIndex, instanceProps);

        int maxParticles = Math.Clamp(props.GetInt("MaxParticles", 10), 1, 8192);
        float sustainedPps = Number(props, "ParticlesPerSecond", 0f);
        float initPps = Number(props, "InitialParticlesPerSecond", 0f);
        float pps = sustainedPps > 0f ? sustainedPps : initPps;

        var coordSystem = props.GetInt("CoordinateSystem", 0) switch
        {
            1 => EmitterCoordinateSystem.Relative,
            2 => EmitterCoordinateSystem.World,
            3 => EmitterCoordinateSystem.Camera,
            _ => EmitterCoordinateSystem.Independent
        };
        bool cameraSpace = coordSystem == EmitterCoordinateSystem.Camera;

        int defaultBlending = cls.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase) ? 0 : 2;
        var blendMode = props.GetInt("Blending", defaultBlending) switch
        {
            0 => EmitterBlendMode.Opaque,
            1 => EmitterBlendMode.Translucent,
            2 => EmitterBlendMode.Additive,
            3 => EmitterBlendMode.Distortion,
            _ => EmitterBlendMode.Translucent
        };

        int textureRef = 0;
        int resolvedMaterialRef = 0;
        int matRef = props.GetObjectRef("Material", 0);
        if (matRef == 0)
            matRef = props.GetObjectRef("Texture", 0);
        if (matRef != 0)
        {
            var matSource = _defaults.ResolveExport(new(subPkg, matRef), mapPkg);
            if (matSource is { } resolvedMat)
            {
                textureRef = resolveMaterialTexture(resolvedMat.Package, resolvedMat.Index);
                if (resolveMaterial is not null)
                    resolvedMaterialRef = resolveMaterial(resolvedMat.Package, resolvedMat.Index);
            }
        }

        int staticMeshRef = 0;
        int smRef = props.GetObjectRef("StaticMesh", 0);
        if (smRef != 0)
            staticMeshRef = loadStaticMesh(_defaults.ResolveExport(new(subPkg, smRef), mapPkg));

        var (lifeMin, lifeMax) = ReadRange(subPkg, props, "LifetimeRange", 1f, 1f);
        if (lifeMin <= 0f && lifeMax <= 0f)
        {
            lifeMin = 1f;
            lifeMax = 1f;
        }
        lifeMin = MathF.Max(0.01f, lifeMin);
        lifeMax = MathF.Max(lifeMin, lifeMax);

        bool isMeshEmitter = cls.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase);
        var (sizeMin, sizeMax) = isMeshEmitter
            ? ReadRawVectorRange(subPkg, props, "StartSizeRange", Vector3.One, Vector3.One)
            : ReadVectorRange(subPkg, props, "StartSizeRange", new Vector3(0.25f), new Vector3(0.25f));
        if (props.GetBool("UniformSize", false) &&
            (MathF.Abs(sizeMin.X) > 1e-6f || MathF.Abs(sizeMax.X) > 1e-6f))
        {
            // UE2 UniformSize uses StartSizeRange.X for all axes and ignores stale Y/Z defaults.
            sizeMin = new Vector3(sizeMin.X);
            sizeMax = new Vector3(sizeMax.X);
        }

        var (velMin, velMax) = ReadVectorRange(subPkg, props, "StartVelocityRange", Vector3.Zero, Vector3.Zero, cameraSpace);
        var rawAcc = props.GetVector3("Acceleration") ?? Vector3.Zero;
        var acceleration = cameraSpace ? ToGodotCameraVector(rawAcc) : UnrealCoords.ToGodotPoint(rawAcc);

        var (colorStops, colorStart, colorEnd) = ReadColorStopsAndRange(subPkg, props, blendMode);
        (colorStops, colorStart, colorEnd) = ApplyFadeInOut(
            props, (lifeMin + lifeMax) * 0.5f, colorStops, colorStart, colorEnd);

        var sizeStops = ReadSizeStops(subPkg, props);
        var velocityLossAxes = ReadVelocityLossAxes(subPkg, props, cameraSpace);
        float velocityLoss = MathF.Max(velocityLossAxes.X, MathF.Max(velocityLossAxes.Y, velocityLossAxes.Z));
        float relativeWarmupTime = Math.Clamp(Number(props, "RelativeWarmupTime", 0f), 0f, 4f);
        bool enablePerPixelLighting = props.GetBool("EnablePerPixelLighting", false);
        bool enableVertexLighting = props.GetBool("EnableVertexLighting", true);
        int addLocationFromOtherEmitter = props.GetInt("AddLocationFromOtherEmitter", -1);
        var directionUsage = (ParticleDirectionUsage)Math.Clamp(props.GetInt("UseDirectionAs", 0), 0, 7);
        Vector3 projectionNormal = Vector3.UnitY;
        if (props.GetVector3("ProjectionNormal") is { } rawProjNormal && rawProjNormal.LengthSquared() > 1e-6f)
        {
            var gNormal = UnrealCoords.ToGodotPoint(rawProjNormal);
            float len = gNormal.Length();
            if (len > 1e-6f)
                projectionNormal = gNormal / len;
        }
        bool spinParticles = props.GetBool("SpinParticles", false);
        float startSpinMin = 0f, startSpinMax = 0f, spinSpeedMin = 0f, spinSpeedMax = 0f;
        if (spinParticles)
        {
            (startSpinMin, startSpinMax) = ReadVectorXRangeRaw(subPkg, props, "StartSpinRange", 0f, 0f);
            var (spsMin, spsMax) = ReadVectorXRangeRaw(subPkg, props, "SpinsPerSecondRange", 0f, 0f);
            spinSpeedMin = spsMin * 360f;
            spinSpeedMax = spsMax * 360f;
        }

        bool autoDestroy = actorAutoDestroy || props.GetBool("AutoDestroy", false);
        bool respawnDead = props.GetBool("RespawnDeadParticles", true);
        bool autoInitialSpawn = props.GetBool("AutomaticInitialSpawning", true);
        // UE2/BioShock emitters with no sustained ParticlesPerSecond (<= 0.01) that disable
        // RespawnDeadParticles emit only their finite initial burst once and never respawn.
        bool isFiniteBurst = sustainedPps <= 0.01f && !respawnDead && (!autoInitialSpawn || initPps > 0f);
        bool isOneShot = autoDestroy || pps <= 0.01f || isFiniteBurst;

        var rawLocOffset = props.GetVector3("StartLocationOffset") ?? Vector3.Zero;
        var locOffset = cameraSpace ? ToGodotCameraVector(rawLocOffset) : UnrealCoords.ToGodotPoint(rawLocOffset);
        var (locMin, locMax) = ReadVectorRange(subPkg, props, "StartLocationRange", Vector3.Zero, Vector3.Zero, cameraSpace);
        locOffset += (locMin + locMax) * 0.5f;
        var locSpread = Vector3.Abs(locMax - locMin) * 0.5f;

        int subdivU = Math.Max(1, props.GetInt("TextureUSubdivisions", 1));
        int subdivV = Math.Max(1, props.GetInt("TextureVSubdivisions", 1));
        bool useRandomSubdivision = props.GetBool("UseRandomSubdivision", false);
        float secInactive = MathF.Max(0f, Number(props, "SecondsBeforeInactive", 1f));

        return new SubEmitterTemplate(
            cls,
            maxParticles,
            pps,
            coordSystem,
            blendMode,
            textureRef,
            staticMeshRef,
            lifeMin,
            lifeMax,
            sizeMin,
            sizeMax,
            velMin,
            velMax,
            acceleration,
            colorStart,
            colorEnd,
            autoDestroy,
            respawnDead,
            locOffset,
            locSpread,
            subdivU,
            subdivV,
            secInactive)
        {
            ColorStops = colorStops,
            SizeStops = sizeStops,
            MaterialRef = resolvedMaterialRef,
            VelocityLoss = velocityLoss,
            VelocityLossAxes = velocityLossAxes,
            UseRandomSubdivision = useRandomSubdivision,
            SpinParticles = spinParticles,
            StartSpinMinDegrees = startSpinMin,
            StartSpinMaxDegrees = startSpinMax,
            SpinSpeedMinDegPerSec = spinSpeedMin,
            SpinSpeedMaxDegPerSec = spinSpeedMax,
            IsOneShot = isOneShot,
            RelativeWarmupTime = relativeWarmupTime,
            EnablePerPixelLighting = enablePerPixelLighting,
            EnableVertexLighting = enableVertexLighting,
            ActorUnlit = actorUnlit,
            DirectionUsage = directionUsage,
            ProjectionNormal = projectionNormal,
            AddLocationFromOtherEmitter = addLocationFromOtherEmitter
        };
    }

    private PropertyBag ResolveMergedClass(UnrealPackage pkg, int classIndex)
    {
        if (_mergedClassCache.TryGetValue((pkg, classIndex), out var cached))
            return cached;

        var classBag = new PropertyBag();
        var chain = new List<PropertyBag>();
        var visited = new HashSet<PackageObjectReference>();
        var current = new PackageObjectReference(pkg, classIndex);

        while (current.Index != 0)
        {
            current = _defaults.ResolveExport(current) ?? current;
            if (!visited.Add(current))
                break;
            if (current.Package.GetExport(current.Index) is not { ClassIndex: 0 } cls)
                break;

            if (!_classDefaultsCache.TryGetValue(current, out var defaults))
            {
                defaults = ClassDefaultsReader.ReadDefaults(current.Package, cls);
                _classDefaultsCache[current] = defaults;
            }
            if (defaults is not null)
                chain.Add(defaults);

            current = new PackageObjectReference(current.Package, cls.SuperIndex);
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            foreach (var prop in chain[i].All)
                classBag.Add(prop);
        }

        _mergedClassCache[(pkg, classIndex)] = classBag;
        return classBag;
    }

    private PropertyBag ResolveEffectiveProperties(UnrealPackage pkg, int classIndex, PropertyBag instanceProps)
    {
        var classBag = ResolveMergedClass(pkg, classIndex);
        var merged = new PropertyBag();
        foreach (var prop in classBag.All)
            merged.Add(prop);
        foreach (var prop in instanceProps.All)
            merged.Add(prop);
        return merged;
    }

    private static UnrealPackage? FindPropertyOwner(
        UnrealPackage pkg, int classIndex, string propName, ClassDefaultsReader defaults)
    {
        var visited = new HashSet<PackageObjectReference>();
        var current = new PackageObjectReference(pkg, classIndex);
        while (current.Index != 0)
        {
            current = defaults.ResolveExport(current) ?? current;
            if (!visited.Add(current))
                break;
            if (current.Package.GetExport(current.Index) is not { ClassIndex: 0 } cls)
                break;
            if (ClassDefaultsReader.ReadDefaults(current.Package, cls) is { } d && d.Contains(propName))
                return current.Package;
            current = new PackageObjectReference(current.Package, cls.SuperIndex);
        }
        return null;
    }

    private static (float Min, float Max) ReadRange(
        UnrealPackage owner, PropertyBag props, string name, float defaultMin, float defaultMax)
    {
        if (ReadStruct(owner, props, name) is not { } range)
            return (defaultMin, defaultMax);
        float min = Number(range, "Min", defaultMin);
        float max = Number(range, "Max", min);
        return (min, max);
    }

    private static (Vector3 Min, Vector3 Max) ReadVectorRange(
        UnrealPackage owner, PropertyBag props, string name, Vector3 defaultMin, Vector3 defaultMax,
        bool cameraSpace = false)
    {
        if (ReadStruct(owner, props, name) is not { } range)
            return (defaultMin, defaultMax);
        var (xMin, xMax) = ReadRange(owner, range, "X", 0f, 0f);
        var (yMin, yMax) = ReadRange(owner, range, "Y", 0f, 0f);
        var (zMin, zMax) = ReadRange(owner, range, "Z", 0f, 0f);
        var rawMin = new Vector3(xMin, yMin, zMin);
        var rawMax = new Vector3(xMax, yMax, zMax);
        var minG = cameraSpace ? ToGodotCameraVector(rawMin) : UnrealCoords.ToGodotPoint(rawMin);
        var maxG = cameraSpace ? ToGodotCameraVector(rawMax) : UnrealCoords.ToGodotPoint(rawMax);
        return (Vector3.Min(minG, maxG), Vector3.Max(minG, maxG));
    }

    private static (Vector3 Min, Vector3 Max) ReadRawVectorRange(
        UnrealPackage owner, PropertyBag props, string name, Vector3 defaultMin, Vector3 defaultMax)
    {
        if (ReadStruct(owner, props, name) is not { } range)
            return (defaultMin, defaultMax);
        var (xMin, xMax) = ReadRange(owner, range, "X", 0f, 0f);
        var (yMin, yMax) = ReadRange(owner, range, "Y", 0f, 0f);
        var (zMin, zMax) = ReadRange(owner, range, "Z", 0f, 0f);
        var rawMin = new Vector3(xMin, zMin, yMin);
        var rawMax = new Vector3(xMax, zMax, yMax);
        return (Vector3.Min(rawMin, rawMax), Vector3.Max(rawMin, rawMax));
    }

    private static Vector3 ToGodotCameraVector(Vector3 ueCam) =>
        new(ueCam.X * UnrealCoords.UnitToMeters,
            ueCam.Y * UnrealCoords.UnitToMeters,
            -ueCam.Z * UnrealCoords.UnitToMeters);

    private static (float Min, float Max) ReadVectorXRangeRaw(
        UnrealPackage owner, PropertyBag props, string name, float defaultMin, float defaultMax)
    {
        if (ReadStruct(owner, props, name) is not { } range)
            return (defaultMin, defaultMax);
        var (lo, hi) = ReadRange(owner, range, "X", defaultMin, defaultMax);
        return (MathF.Min(lo, hi), MathF.Max(lo, hi));
    }

    private static Vector3 ReadVelocityLossAxes(UnrealPackage owner, PropertyBag props, bool cameraSpace)
    {
        if (ReadStruct(owner, props, "VelocityLossRange") is not { } range)
            return Vector3.Zero;
        var (x0, x1) = ReadRange(owner, range, "X", 0f, 0f);
        var (y0, y1) = ReadRange(owner, range, "Y", 0f, 0f);
        var (z0, z1) = ReadRange(owner, range, "Z", 0f, 0f);
        float ueX = MathF.Max(0f, (MathF.Abs(x0) + MathF.Abs(x1)) * 0.5f);
        float ueY = MathF.Max(0f, (MathF.Abs(y0) + MathF.Abs(y1)) * 0.5f);
        float ueZ = MathF.Max(0f, (MathF.Abs(z0) + MathF.Abs(z1)) * 0.5f);
        if (!float.IsFinite(ueX)) ueX = 0f;
        if (!float.IsFinite(ueY)) ueY = 0f;
        if (!float.IsFinite(ueZ)) ueZ = 0f;
        // Map UE axes to Godot axes (world: UE X,Y,Z -> Godot X,Z,Y; camera: UE X,Y,Z -> Godot X,Y,Z).
        return cameraSpace ? new Vector3(ueX, ueY, ueZ) : new Vector3(ueX, ueZ, ueY);
    }

    private static IReadOnlyList<EmitterSizeStop>? ReadSizeStops(UnrealPackage owner, PropertyBag props)
    {
        if (!props.GetBool("UseSizeScale", false) ||
            !props.TryGet("SizeScale", out var arr) || arr.Kind != PropertyKind.Array)
            return null;

        try
        {
            var reader = new UnrealReader(arr.RawBytes);
            int count = reader.ReadCompactIndex();
            if (count <= 0 || count > 64 || count > reader.Remaining / 4)
                return null;

            var stops = new List<EmitterSizeStop>(count);
            for (int i = 0; i < count; i++)
            {
                var key = PropertyReader.ReadTaggedProperties(owner, ref reader);
                float t = Math.Clamp(Number(key, "RelativeTime", 0f), 0f, 1f);
                float sz = Math.Clamp(Number(key, "RelativeSize", 1f), 0.01f, 12f);
                stops.Add(new EmitterSizeStop(t, sz));
            }
            if (stops.Count == 0)
                return null;
            stops.Sort((a, b) => a.Time.CompareTo(b.Time));
            return Array.AsReadOnly(stops.ToArray());
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static (IReadOnlyList<EmitterColorStop>? Stops, UnrealColor Start, UnrealColor End) ApplyFadeInOut(
        PropertyBag props,
        float avgLife,
        IReadOnlyList<EmitterColorStop>? stops,
        UnrealColor colorStart,
        UnrealColor colorEnd)
    {
        bool fadeIn = props.GetBool("FadeIn", false);
        bool fadeOut = props.GetBool("FadeOut", false);
        if (!fadeIn && !fadeOut)
            return (stops, colorStart, colorEnd);

        float safeLife = MathF.Max(0.05f, avgLife);
        float fadeInEnd = fadeIn ? Math.Clamp(Number(props, "FadeInEndTime", 0f) / safeLife, 0f, 0.95f) : 0f;
        float fadeOutStart = fadeOut ? Math.Clamp(Number(props, "FadeOutStartTime", safeLife * 0.7f) / safeLife, 0.05f, 1f) : 1f;
        if (fadeInEnd <= 1e-4f && fadeOutStart >= 1f - 1e-4f)
            return (stops, colorStart, colorEnd);

        float FadeFactor(float t)
        {
            float f = 1f;
            if (fadeIn && fadeInEnd > 1e-4f && t < fadeInEnd)
                f *= Math.Clamp(t / fadeInEnd, 0f, 1f);
            if (fadeOut && fadeOutStart < 1f - 1e-4f && t > fadeOutStart)
                f *= Math.Clamp((1f - t) / MathF.Max(1e-4f, 1f - fadeOutStart), 0f, 1f);
            return f;
        }

        var sampleTimes = new SortedSet<float> { 0f, 1f };
        if (fadeIn && fadeInEnd > 1e-4f) sampleTimes.Add(fadeInEnd);
        if (fadeOut && fadeOutStart < 1f - 1e-4f) sampleTimes.Add(fadeOutStart);
        if (stops is { Count: > 0 })
            foreach (var s in stops)
                sampleTimes.Add(Math.Clamp(s.Time, 0f, 1f));

        UnrealColor SampleBase(float t)
        {
            if (stops is not { Count: > 0 })
            {
                float u = Math.Clamp(t, 0f, 1f);
                return new UnrealColor(
                    (byte)Math.Clamp(MathF.Round(colorStart.R + (colorEnd.R - colorStart.R) * u), 0, 255),
                    (byte)Math.Clamp(MathF.Round(colorStart.G + (colorEnd.G - colorStart.G) * u), 0, 255),
                    (byte)Math.Clamp(MathF.Round(colorStart.B + (colorEnd.B - colorStart.B) * u), 0, 255),
                    (byte)Math.Clamp(MathF.Round(colorStart.A + (colorEnd.A - colorStart.A) * u), 0, 255));
            }
            if (t <= stops[0].Time) return stops[0].Color;
            if (t >= stops[^1].Time) return stops[^1].Color;
            for (int i = 0; i < stops.Count - 1; i++)
            {
                var a = stops[i];
                var b = stops[i + 1];
                if (t >= a.Time && t <= b.Time)
                {
                    float span = b.Time - a.Time;
                    float u = span > 1e-5f ? (t - a.Time) / span : 0f;
                    return new UnrealColor(
                        (byte)Math.Clamp(MathF.Round(a.Color.R + (b.Color.R - a.Color.R) * u), 0, 255),
                        (byte)Math.Clamp(MathF.Round(a.Color.G + (b.Color.G - a.Color.G) * u), 0, 255),
                        (byte)Math.Clamp(MathF.Round(a.Color.B + (b.Color.B - a.Color.B) * u), 0, 255),
                        (byte)Math.Clamp(MathF.Round(a.Color.A + (b.Color.A - a.Color.A) * u), 0, 255));
                }
            }
            return stops[^1].Color;
        }

        var result = new List<EmitterColorStop>(sampleTimes.Count);
        foreach (float t in sampleTimes)
        {
            var c = SampleBase(t);
            float f = FadeFactor(t);
            byte a = (byte)Math.Clamp(MathF.Round(c.A * f), 0, 255);
            result.Add(new EmitterColorStop(t, c with { A = a }));
        }
        var ro = Array.AsReadOnly(result.ToArray());
        return (ro, ro[0].Color, ro[^1].Color);
    }

    private static (IReadOnlyList<EmitterColorStop>? Stops, UnrealColor Start, UnrealColor End) ReadColorStopsAndRange(
        UnrealPackage owner, PropertyBag props, EmitterBlendMode blendMode)
    {
        if (props.GetBool("UseColorScale", false) &&
            props.TryGet("ColorScale", out var arr) && arr.Kind == PropertyKind.Array)
        {
            try
            {
                var reader = new UnrealReader(arr.RawBytes);
                int count = reader.ReadCompactIndex();
                if (count > 0 && count <= 64 && count <= reader.Remaining / 5)
                {
                    var keys = new List<EmitterColorStop>(count);
                    for (int i = 0; i < count; i++)
                    {
                        var key = PropertyReader.ReadTaggedProperties(owner, ref reader);
                        float t = Math.Clamp(Number(key, "RelativeTime", 0f), 0f, 1f);
                        if (key.GetColor("Color") is { } col)
                            keys.Add(new EmitterColorStop(t, col));
                    }
                    if (keys.Count > 0)
                    {
                        keys.Sort((a, b) => a.Time.CompareTo(b.Time));

                        bool allAlphaZero = blendMode == EmitterBlendMode.Translucent &&
                                            keys.All(k => k.Color.A == 0);
                        for (int i = 0; i < keys.Count; i++)
                        {
                            var c = keys[i].Color;
                            byte maxRgb = Math.Max(c.R, Math.Max(c.G, c.B));
                            byte a = blendMode == EmitterBlendMode.Additive
                                ? Math.Max(c.A, maxRgb)
                                : allAlphaZero
                                    ? maxRgb
                                    : c.A;
                            if (a != c.A)
                                keys[i] = keys[i] with { Color = c with { A = a } };
                        }

                        var stops = Array.AsReadOnly(keys.ToArray());
                        var colorStart = stops[0].Color;
                        var colorEnd = stops[^1].Color;

                        if (IsZeroColor(colorStart) && IsZeroColor(colorEnd) && stops.Count > 2)
                        {
                            EmitterColorStop peak = stops[0];
                            int bestScore = -1;
                            foreach (var s in stops)
                            {
                                int score = s.Color.R + s.Color.G + s.Color.B + s.Color.A;
                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    peak = s;
                                }
                            }
                            if (bestScore > 0)
                                colorStart = peak.Color;
                        }

                        return (stops, colorStart, colorEnd);
                    }
                }
            }
            catch (InvalidDataException) { }
        }

        return (null, DefaultWhite, DefaultWhite);
    }

    private static bool IsZeroColor(UnrealColor c) =>
        c.R == 0 && c.G == 0 && c.B == 0 && c.A == 0;

    private static PropertyBag? ReadStruct(UnrealPackage owner, PropertyBag props, string name)
    {
        if (!props.TryGet(name, out var val) || val.Kind != PropertyKind.Struct || val.RawBytes.Length == 0)
            return null;
        try
        {
            var reader = new UnrealReader(val.RawBytes);
            return PropertyReader.ReadTaggedProperties(owner, ref reader);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static float Number(PropertyBag props, string name, float fallback)
    {
        float v = props.GetFloat(name, fallback);
        return float.IsFinite(v) ? v : fallback;
    }

    private static string? CleanName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string trimmed = value.Trim();
        return trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }
}
