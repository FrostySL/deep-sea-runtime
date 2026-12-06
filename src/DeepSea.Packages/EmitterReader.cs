using System.Numerics;

namespace DeepSea.Packages;

public enum EmitterCoordinateSystem { World, Relative, Independent }

public enum EmitterBlendMode { Translucent, Additive, Modulate, Opaque }

public readonly record struct EmitterColorStop(float Time, UnrealColor Color);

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
    public bool IsOneShot { get; init; }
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
    IReadOnlyList<SubEmitterTemplate> SubEmitters);

public sealed record EffectEmitterTemplate(
    string ClassName,
    IReadOnlyList<SubEmitterTemplate> SubEmitters);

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
        Func<PackageObjectReference?, int> loadStaticMesh)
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
                if (reader.TryReadPlacedEmitter(pkg, exp, instProps, resolveMaterialTexture, loadStaticMesh) is { } placed)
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
        Func<PackageObjectReference?, int> loadStaticMesh)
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
                var subEmitters = reader.ReadSubEmitters(
                    pkg, ownerPkg, emittersProp.RawBytes, autoDestroy, resolveMaterialTexture, loadStaticMesh);
                if (subEmitters.Count == 0)
                    continue;

                var template = new EffectEmitterTemplate(exp.Name, subEmitters);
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
        Func<PackageObjectReference?, int> loadStaticMesh)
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
        var subEmitters = ReadSubEmitters(
            pkg, emittersOwner, rawEmitters, autoDestroy, resolveMaterialTexture, loadStaticMesh);
        if (subEmitters.Count == 0)
            return null;

        var location = effective.GetVector3("Location") ?? Vector3.Zero;
        var rotation = effective.GetRotator("Rotation") ?? default;
        float drawScale = effective.GetFloat("DrawScale", 1f);
        if (!float.IsFinite(drawScale) || MathF.Abs(drawScale) < 1e-4f)
            drawScale = 1f;
        var drawScale3D = effective.GetVector3("DrawScale3D") ?? Vector3.One;
        var prePivot = effective.GetVector3("PrePivot") ?? Vector3.Zero;

        var (pos, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            location, rotation, drawScale, drawScale3D, prePivot);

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
            subEmitters);
    }

    private IReadOnlyList<SubEmitterTemplate> ReadSubEmitters(
        UnrealPackage mapPkg,
        UnrealPackage arrayOwner,
        byte[] rawBytes,
        bool autoDestroy,
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh)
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
                    mapPkg, resolved.Package, subExp, inst, autoDestroy, resolveMaterialTexture, loadStaticMesh);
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
        Func<UnrealPackage, int, int> resolveMaterialTexture,
        Func<PackageObjectReference?, int> loadStaticMesh)
    {
        string cls = subPkg.GetClassName(subExp);
        var props = ResolveEffectiveProperties(subPkg, subExp.ClassIndex, instanceProps);

        int maxParticles = Math.Clamp(props.GetInt("MaxParticles", 10), 1, 8192);
        float pps = Number(props, "ParticlesPerSecond", 0f);
        float initPps = Number(props, "InitialParticlesPerSecond", 0f);
        if (pps <= 0f && initPps > 0f)
            pps = initPps;

        var coordSystem = props.GetInt("CoordinateSystem", 0) switch
        {
            1 => EmitterCoordinateSystem.Relative,
            2 => EmitterCoordinateSystem.World,
            _ => EmitterCoordinateSystem.Independent
        };

        int defaultBlending = cls.Equals("MeshEmitter", StringComparison.OrdinalIgnoreCase) ? 0 : 2;
        var blendMode = props.GetInt("Blending", defaultBlending) switch
        {
            0 => EmitterBlendMode.Opaque,
            1 => EmitterBlendMode.Translucent,
            2 => EmitterBlendMode.Additive,
            3 => EmitterBlendMode.Modulate,
            _ => EmitterBlendMode.Translucent
        };

        int textureRef = 0;
        int matRef = props.GetObjectRef("Material", 0);
        if (matRef == 0)
            matRef = props.GetObjectRef("Texture", 0);
        if (matRef != 0)
        {
            var matSource = _defaults.ResolveExport(new(subPkg, matRef), mapPkg);
            if (matSource is { } resolvedMat)
                textureRef = resolveMaterialTexture(resolvedMat.Package, resolvedMat.Index);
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

        var (sizeMin, sizeMax) = ReadVectorRange(subPkg, props, "StartSizeRange", new Vector3(0.25f), new Vector3(0.25f));
        if (props.GetBool("UniformSize", false) &&
            sizeMin.Y == 0f && sizeMin.Z == 0f && sizeMax.Y == 0f && sizeMax.Z == 0f)
        {
            sizeMin = new Vector3(sizeMin.X);
            sizeMax = new Vector3(sizeMax.X);
        }

        var (velMin, velMax) = ReadVectorRange(subPkg, props, "StartVelocityRange", Vector3.Zero, Vector3.Zero);
        var acceleration = UnrealCoords.ToGodotPoint(props.GetVector3("Acceleration") ?? Vector3.Zero);

        var (colorStops, colorStart, colorEnd) = ReadColorStopsAndRange(subPkg, props, blendMode);

        bool autoDestroy = actorAutoDestroy || props.GetBool("AutoDestroy", false);
        bool respawnDead = props.GetBool("RespawnDeadParticles", true);
        bool isOneShot = autoDestroy || pps <= 0.01f;

        var locOffset = UnrealCoords.ToGodotPoint(props.GetVector3("StartLocationOffset") ?? Vector3.Zero);
        var (locMin, locMax) = ReadVectorRange(subPkg, props, "StartLocationRange", Vector3.Zero, Vector3.Zero);
        locOffset += (locMin + locMax) * 0.5f;
        var locSpread = Vector3.Abs(locMax - locMin) * 0.5f;

        int subdivU = Math.Max(1, props.GetInt("TextureUSubdivisions", 1));
        int subdivV = Math.Max(1, props.GetInt("TextureVSubdivisions", 1));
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
            IsOneShot = isOneShot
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
        UnrealPackage owner, PropertyBag props, string name, Vector3 defaultMin, Vector3 defaultMax)
    {
        if (ReadStruct(owner, props, name) is not { } range)
            return (defaultMin, defaultMax);
        var (xMin, xMax) = ReadRange(owner, range, "X", 0f, 0f);
        var (yMin, yMax) = ReadRange(owner, range, "Y", 0f, 0f);
        var (zMin, zMax) = ReadRange(owner, range, "Z", 0f, 0f);
        var minG = UnrealCoords.ToGodotPoint(new Vector3(xMin, yMin, zMin));
        var maxG = UnrealCoords.ToGodotPoint(new Vector3(xMax, yMax, zMax));
        return (Vector3.Min(minG, maxG), Vector3.Max(minG, maxG));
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
