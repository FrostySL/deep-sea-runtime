using System.Numerics;

namespace DeepSea.Packages;

public enum LevelVolumeKind { Physics, Fluid, Blocking, ShockDamage }

public sealed record LevelVolume(
    int ExportRef,
    string Name,
    string? Label,
    string ClassName,
    LevelVolumeKind Kind,
    Vector3 Position,
    Vector3 HalfExtents,
    Vector3[] CollisionTriangles,
    bool WaterVolume,
    bool BlockPlayers,
    bool BlockActors,
    bool CollideActors,
    float DamagePerSec,
    int DamageType,
    bool InitiallyDisabled,
    // Swept shapes such as the player's collider. Zero-extent traces are line checks (weapon fire, sight).
    bool BlockNonZeroExtentTraces = true,
    bool BlockZeroExtentTraces = false);

public sealed record ZoneAtmosphereProfile(
    int ExportRef,
    string Name,
    int ZoneNumber,
    Vector3 Position,
    UnrealColor AmbientColor,
    UnrealColor FogColor,
    float FogStartMeters,
    float FogEndMeters,
    float MaxFogContribution,
    bool DistanceFogEnabled,
    string? ReverbName)
{
    public float AmbientHighMultiplier { get; init; } = 1f;
    public float AmbientLowMultiplier { get; init; } = 1f;
    public float AmbientContrastPower { get; init; } = 1f;
    public float AmbientGroundRatio { get; init; } = 0.5f;
}

public sealed record SkyZoneInfoData(
    int ExportRef,
    string Name,
    Vector3 Position,
    UnrealColor FogColor,
    float FogStartMeters,
    float FogEndMeters);

/// <summary>Reads UE 141/56 Volume, ZoneInfo, and SkyZoneInfo actors with inherited defaults and transformed Brush geometry.</summary>
public sealed class VolumeReader
{
    private static readonly UnrealColor DefaultAmbient = new(28, 42, 50, 255);
    private static readonly UnrealColor DefaultFog = new(20, 32, 30, 255);

    private readonly ClassDefaultsReader _defaults;
    private readonly Dictionary<PackageObjectReference, PropertyBag?> _classDefaultsCache = new();
    private readonly Dictionary<(UnrealPackage Package, int ClassIndex), PropertyBag> _mergedClassCache = new();

    public VolumeReader(ClassDefaultsReader defaults)
    {
        _defaults = defaults;
    }

    public static Dictionary<int, int> BuildZoneNumberMap(BspModel model)
    {
        var map = new Dictionary<int, int>();
        if (model.Zones is null)
            return map;

        for (int i = 0; i < model.Zones.Length; i++)
        {
            int actorRef = model.Zones[i].ZoneActorRef;
            if (actorRef > 0)
                map.TryAdd(actorRef, i);
        }
        return map;
    }

    internal bool TryComputeTransformedBrushBounds(
        UnrealPackage pkg, ExportEntry exp, PropertyBag instanceProps,
        out Vector3 center, out Vector3 halfExtents) =>
        TryComputeTransformedBrushGeometry(pkg, exp, instanceProps, 0.25f, out center, out halfExtents, out _, out _);

    private bool TryComputeTransformedBrushGeometry(
        UnrealPackage pkg, ExportEntry exp, PropertyBag instanceProps, float minHalfExtent,
        out Vector3 center, out Vector3 halfExtents, out Vector3[] worldTris, out PropertyBag effective)
    {
        center = default;
        halfExtents = default;
        worldTris = [];

        int brushRef = instanceProps.GetObjectRef("Brush", 0);
        effective = ResolveEffectiveProperties(pkg, exp.ClassIndex, instanceProps);
        if (brushRef <= 0)
            brushRef = effective.GetObjectRef("Brush", 0);
        if (brushRef <= 0)
            return false;

        BspModel brushModel;
        try
        {
            brushModel = BspModelReader.ReadBspModel(pkg, brushRef);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        var location = effective.GetVector3("Location") ?? Vector3.Zero;
        var rotation = effective.GetRotator("Rotation") ?? default;
        float drawScale = effective.GetFloat("DrawScale", 1f);
        if (!float.IsFinite(drawScale) || MathF.Abs(drawScale) < 1e-4f)
            drawScale = 1f;
        var drawScale3D = effective.GetVector3("DrawScale3D") ?? Vector3.One;
        var prePivot = effective.GetVector3("PrePivot") ?? Vector3.Zero;

        var (origin, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            location, rotation, drawScale, drawScale3D, prePivot);

        var (_, localTris) = BspModelReader.BuildGeometry(brushModel, _ => (256, 256));
        if (localTris.Length == 0 && brushModel.Nodes.Length > 0)
            localTris = BuildFallbackBrushTriangles(brushModel);

        worldTris = new Vector3[localTris.Length];
        if (localTris.Length > 0)
        {
            float det = Vector3.Dot(bx, Vector3.Cross(by, bz));
            bool flipWinding = det < 0f;
            for (int i = 0; i + 2 < localTris.Length; i += 3)
            {
                var p0 = TransformPoint(localTris[i], origin, bx, by, bz);
                var p1 = TransformPoint(localTris[i + 1], origin, bx, by, bz);
                var p2 = TransformPoint(localTris[i + 2], origin, bx, by, bz);
                worldTris[i] = p0;
                worldTris[i + 1] = flipWinding ? p2 : p1;
                worldTris[i + 2] = flipWinding ? p1 : p2;
            }
        }

        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        if (worldTris.Length > 0)
        {
            foreach (var v in worldTris)
            {
                if (!IsFinite(v)) continue;
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        }
        else
        {
            foreach (var pt in brushModel.Points)
            {
                var v = TransformPoint(UnrealCoords.ToGodotPoint(pt), origin, bx, by, bz);
                if (!IsFinite(v)) continue;
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        }

        if (!IsFinite(min) || !IsFinite(max))
            return false;

        center = (min + max) * 0.5f;
        halfExtents = Vector3.Max((max - min) * 0.5f, new Vector3(minHalfExtent, minHalfExtent, minHalfExtent));
        return true;
    }

    public LevelVolume? TryReadVolume(UnrealPackage pkg, ExportEntry exp, PropertyBag instanceProps, string? label)
    {
        if (!TryComputeTransformedBrushGeometry(
                pkg, exp, instanceProps, 0.05f,
                out var position, out var halfExtents, out var worldTris, out var effective))
            return null;

        float damagePerSec = effective.TryGet("DamagePerSec", out var dpsProp) && dpsProp.Value is float dps
            ? dps
            : effective.GetFloat("DamagePerSecond", 0f);
        if (!float.IsFinite(damagePerSec) || damagePerSec < 0f)
            damagePerSec = 0f;

        int damageType = effective.GetInt("DamageType", 0);
        bool waterVolumeProp = effective.GetBool("bWaterVolume", false);
        bool blockPlayers = effective.GetBool("bBlockPlayers", false);
        bool blockActors = effective.GetBool("bBlockActors", false);
        bool collideActors = effective.GetBool("bCollideActors", false);
        bool blockNonZeroExtentTraces = effective.GetBool("bBlockNonZeroExtentTraces", true);
        bool blockZeroExtentTraces = effective.GetBool("bBlockZeroExtentTraces", false);
        bool initiallyDisabled = effective.GetBool("bInitiallyDisabled", false) ||
                                 effective.GetBool("Disabled", false) ||
                                 (effective.TryGet("bEnabled", out var enabledProp) && enabledProp.Value is bool bEnabled && !bEnabled);

        string className = pkg.GetClassName(exp);
        LevelVolumeKind kind;
        if (_defaults.IsDerivedFrom(pkg, exp.ClassIndex, "ShockDamageVolume") ||
            className.Contains("DamageVolume", StringComparison.OrdinalIgnoreCase) ||
            damagePerSec > 0f)
        {
            kind = LevelVolumeKind.ShockDamage;
        }
        else if (_defaults.IsDerivedFrom(pkg, exp.ClassIndex, "FluidVolume") || waterVolumeProp)
        {
            kind = LevelVolumeKind.Fluid;
        }
        else if (_defaults.IsDerivedFrom(pkg, exp.ClassIndex, "BlockingVolume") ||
                 ((blockPlayers || blockActors) && collideActors))
        {
            kind = LevelVolumeKind.Blocking;
        }
        else
        {
            kind = LevelVolumeKind.Physics;
        }

        bool waterVolume = waterVolumeProp || kind == LevelVolumeKind.Fluid;

        return new LevelVolume(
            exp.Index,
            exp.Name,
            label,
            className,
            kind,
            position,
            halfExtents,
            worldTris,
            waterVolume,
            blockPlayers,
            blockActors,
            collideActors,
            damagePerSec,
            damageType,
            initiallyDisabled,
            blockNonZeroExtentTraces,
            blockZeroExtentTraces);
    }

    public ZoneAtmosphereProfile ReadZoneInfo(
        UnrealPackage pkg, ExportEntry exp, PropertyBag instanceProps, int zoneNumber)
    {
        var effective = ResolveEffectiveProperties(pkg, exp.ClassIndex, instanceProps);
        var pos = UnrealCoords.ToGodotPoint(effective.GetVector3("Location") ?? Vector3.Zero);
        var ambient = effective.GetColor("CurrentAmbientColorHigh")
                      ?? effective.GetColor("NormalPressureAmbientColorHigh")
                      ?? DefaultAmbient;
        var fog = effective.GetColor("DistanceFogColor")
                  ?? effective.GetColor("NormalDistanceFogColor")
                  ?? DefaultFog;

        float fogStartUu = effective.TryGet("DistanceFogStart", out var startProp) && startProp.Value is float startVal
            ? startVal
            : effective.GetFloat("NormalDistanceFogStart", 3000f);
        if (!float.IsFinite(fogStartUu))
            fogStartUu = 3000f;

        float fogEndUu = effective.TryGet("DistanceFogEnd", out var endProp) && endProp.Value is float endVal
            ? endVal
            : effective.GetFloat("NormalDistanceFogEnd", 8000f);
        if (!float.IsFinite(fogEndUu) || fogEndUu <= 0f)
            fogEndUu = 8000f;

        float maxFogContribution = effective.TryGet("MaxFogContribution", out var maxProp) && maxProp.Value is float maxVal
            ? maxVal
            : effective.GetFloat("NormalMaxFogContribution", 0.35f);
        if (!float.IsFinite(maxFogContribution))
            maxFogContribution = 0.35f;

        bool distanceFogEnabled = effective.GetBool("bDistanceFog",
            effective.GetBool("NormalEnableDistanceFog", false));

        string? reverbName = ReadReverbName(pkg, effective);

        float ambientHighMult = effective.GetFloat("CurrentAmbientColorHighMultiplier", 1f);
        if (!float.IsFinite(ambientHighMult) || ambientHighMult < 0f)
            ambientHighMult = 1f;

        float ambientLowMult = effective.GetFloat("CurrentAmbientColorLowMultiplier", 1f);
        if (!float.IsFinite(ambientLowMult) || ambientLowMult < 0f)
            ambientLowMult = 1f;

        float ambientContrast = effective.GetFloat("CurrentAmbientContrastPower", 1f);
        if (!float.IsFinite(ambientContrast) || ambientContrast <= 0f)
            ambientContrast = 1f;

        float ambientGroundRatio = effective.GetFloat("CurrentAmbientXGroundRatio", 0.5f);
        if (!float.IsFinite(ambientGroundRatio))
            ambientGroundRatio = 0.5f;
        ambientGroundRatio = Math.Clamp(ambientGroundRatio, 0f, 1f);

        return new ZoneAtmosphereProfile(
            exp.Index,
            exp.Name,
            zoneNumber,
            pos,
            ambient,
            fog,
            fogStartUu * UnrealCoords.UnitToMeters,
            fogEndUu * UnrealCoords.UnitToMeters,
            maxFogContribution,
            distanceFogEnabled,
            reverbName)
        {
            AmbientHighMultiplier = ambientHighMult,
            AmbientLowMultiplier = ambientLowMult,
            AmbientContrastPower = ambientContrast,
            AmbientGroundRatio = ambientGroundRatio
        };
    }

    public SkyZoneInfoData ReadSkyZoneInfo(UnrealPackage pkg, ExportEntry exp, PropertyBag instanceProps)
    {
        var effective = ResolveEffectiveProperties(pkg, exp.ClassIndex, instanceProps);
        var pos = UnrealCoords.ToGodotPoint(effective.GetVector3("Location") ?? Vector3.Zero);
        var fog = effective.GetColor("DistanceFogColor")
                  ?? effective.GetColor("NormalDistanceFogColor")
                  ?? DefaultFog;

        float fogStartUu = effective.TryGet("DistanceFogStart", out var startProp) && startProp.Value is float startVal
            ? startVal
            : effective.GetFloat("NormalDistanceFogStart", 0f);
        if (!float.IsFinite(fogStartUu))
            fogStartUu = 0f;

        float fogEndUu = effective.TryGet("DistanceFogEnd", out var endProp) && endProp.Value is float endVal
            ? endVal
            : effective.GetFloat("NormalDistanceFogEnd", 8000f);
        if (!float.IsFinite(fogEndUu) || fogEndUu <= 0f)
            fogEndUu = 8000f;

        return new SkyZoneInfoData(
            exp.Index,
            exp.Name,
            pos,
            fog,
            fogStartUu * UnrealCoords.UnitToMeters,
            fogEndUu * UnrealCoords.UnitToMeters);
    }

    private PropertyBag ResolveEffectiveProperties(UnrealPackage pkg, int classIndex, PropertyBag instanceProps)
    {
        if (!_mergedClassCache.TryGetValue((pkg, classIndex), out var classBag))
        {
            classBag = new PropertyBag();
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
        }

        var merged = new PropertyBag();
        foreach (var prop in classBag.All)
            merged.Add(prop);
        foreach (var prop in instanceProps.All)
            merged.Add(prop);
        return merged;
    }

    private static string? ReadReverbName(UnrealPackage pkg, PropertyBag props)
    {
        if (props.GetString("ReverbEffect") is { Length: > 0 } reverbEffectStr &&
            !reverbEffectStr.Equals("None", StringComparison.OrdinalIgnoreCase))
            return reverbEffectStr;

        int reverbEffectRef = props.GetObjectRef("ReverbEffect", 0);
        if (reverbEffectRef != 0)
        {
            string name = pkg.GetObjectName(reverbEffectRef);
            if (!string.IsNullOrWhiteSpace(name) && !name.Equals("None", StringComparison.OrdinalIgnoreCase))
                return name;
        }

        if (props.GetString("SoundZone") is { Length: > 0 } soundZoneStr &&
            !soundZoneStr.Equals("None", StringComparison.OrdinalIgnoreCase))
            return soundZoneStr;

        int soundZoneRef = props.GetObjectRef("SoundZone", 0);
        if (soundZoneRef != 0)
        {
            string name = pkg.GetObjectName(soundZoneRef);
            if (!string.IsNullOrWhiteSpace(name) && !name.Equals("None", StringComparison.OrdinalIgnoreCase))
                return name;
        }

        int reverbType = props.GetInt("ReverbType", -1);
        return reverbType switch
        {
            1 => "ReverbType_Room",
            2 => "ReverbType_BathRoom",
            3 => "ReverbType_Hall",
            4 => "ReverbType_Cathedral",
            _ => null
        };
    }

    private static Vector3 TransformPoint(Vector3 localGodot, Vector3 origin, Vector3 bx, Vector3 by, Vector3 bz) =>
        origin + bx * localGodot.X + by * localGodot.Y + bz * localGodot.Z;

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static Vector3[] BuildFallbackBrushTriangles(BspModel model)
    {
        var tris = new List<Vector3>(model.Nodes.Length * 6);
        Span<Vector3> loop = stackalloc Vector3[byte.MaxValue];
        foreach (var node in model.Nodes)
        {
            int n = node.VertexCount;
            if (n < 3 || node.FirstVertex < 0 || node.FirstVertex > model.VertPointIndices.Length - n)
                continue;

            int count = 0;
            for (int i = 0; i < n; i++)
            {
                int ptIdx = model.VertPointIndices[node.FirstVertex + i];
                if ((uint)ptIdx >= (uint)model.Points.Length)
                    break;
                loop[count++] = UnrealCoords.ToGodotPoint(model.Points[ptIdx]);
            }
            if (count != n) continue;

            for (int j = 1; j < n - 1; j++)
            {
                if (Vector3.Cross(loop[j] - loop[0], loop[j + 1] - loop[0]).LengthSquared() == 0)
                    continue;
                tris.Add(loop[0]);
                tris.Add(loop[j]);
                tris.Add(loop[j + 1]);
            }
        }
        return tris.ToArray();
    }
}
