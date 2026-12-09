using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>
/// Resolves per-zone atmosphere, distance fog, reverb, and skybox metadata using BSP zone traversal.
/// </summary>
public sealed class AtmosphereDirector
{
    private const float TransitionRatePerSecond = 3.5f;
    private static readonly Vector3 DefaultAmbientColor = new(28f / 255f, 42f / 255f, 50f / 255f);
    private static readonly Vector3 DefaultFogColor = new(20f / 255f, 32f / 255f, 30f / 255f);

    private readonly ZoneAtmosphereProfile[] _zones;
    private readonly Dictionary<int, ZoneAtmosphereProfile> _zonesByNumber = new();
    private readonly BspModel? _bspModel;
    private readonly ZoneAtmosphereProfile? _fallbackZone;
    private bool _initialized;

    public AtmosphereDirector(BsmLevelData level, BspModel? bspModel = null)
        : this(level?.Zones ?? throw new ArgumentNullException(nameof(level)),
            bspModel,
            level.SkyZone,
            level.Atmosphere)
    {
    }

    public AtmosphereDirector(
        IReadOnlyList<ZoneAtmosphereProfile> zones,
        BspModel? bspModel = null,
        SkyZoneInfoData? skyZone = null,
        LevelAtmosphere? fallbackAtmosphere = null)
    {
        ArgumentNullException.ThrowIfNull(zones);
        _zones = zones.ToArray();
        _bspModel = bspModel;
        SkyZone = skyZone;

        foreach (var zone in _zones)
        {
            if (zone.ZoneNumber >= 0)
                _zonesByNumber.TryAdd(zone.ZoneNumber, zone);
            _fallbackZone ??= zone;
        }

        if (_fallbackZone is not null)
        {
            ApplyZoneImmediate(_fallbackZone);
        }
        else if (fallbackAtmosphere is not null)
        {
            AmbientColor = ToLinearRgb(fallbackAtmosphere.AmbientColor);
            FogColor = ToLinearRgb(fallbackAtmosphere.FogColor);
            FogStartMeters = 30f;
            FogEndMeters = 80f;
            MaxFogContribution = fallbackAtmosphere.MaxFogContribution;
            DistanceFogEnabled = false;
        }
        else
        {
            AmbientColor = DefaultAmbientColor;
            FogColor = DefaultFogColor;
            FogStartMeters = 30f;
            FogEndMeters = 80f;
            MaxFogContribution = 0.35f;
            DistanceFogEnabled = false;
        }
    }

    public event Action<ZoneAtmosphereProfile?>? ActiveZoneChanged;

    public IReadOnlyList<ZoneAtmosphereProfile> Zones => _zones;
    public BspModel? BspModel => _bspModel;
    public SkyZoneInfoData? SkyZone { get; }

    public int ActiveZoneNumber { get; private set; } = -1;
    public string? ActiveReverbName { get; private set; }
    public ZoneAtmosphereProfile? ActiveZone { get; private set; }

    public Vector3 AmbientColor { get; private set; }
    public Vector3 FogColor { get; private set; }
    public float FogStartMeters { get; private set; }
    public float FogEndMeters { get; private set; }
    public float MaxFogContribution { get; private set; }
    public bool DistanceFogEnabled { get; private set; }
    public float AmbientEnergyScale { get; private set; } = 1f;

    public static float ComputeAmbientEnergyScale(ZoneAtmosphereProfile zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        float multH = zone.AmbientHighMultiplier;
        bool hasReverb = !string.IsNullOrWhiteSpace(zone.ReverbName);
        if (!float.IsFinite(multH) || multH <= 1f)
        {
            bool interiorDarkZone = hasReverb && !zone.DistanceFogEnabled;
            return interiorDarkZone ? 0.35f : 0.65f;
        }

        // Standard indoor Rapture rooms author UE2's default AmbientLightHighMultiplier (40.0)
        // alongside an interior reverb zone; keep them at neutral 1.0 so indoor shadows never wash out,
        // while open exterior zones retain the sky/bounce boost.
        if (hasReverb)
            return Math.Clamp(0.65f + 0.066f * MathF.Log2(multH), 0.65f, 1.0f);

        return Math.Clamp(0.65f + 0.16f * MathF.Log2(multH), 0.65f, 1.55f);
    }

    /// <summary>
    /// Maps a UE2 sRGB ZoneInfo FogColor into Godot sRGB-input linear ACES fog color for
    /// deep-sea vistas so ocean haze preserves authored turquoise-green hue (G &gt;= B) at
    /// mid-tone luminance instead of collapsing murky dark green or desaturating blue-cyan.
    /// </summary>
    public static Vector3 ComputeDeepSeaVistaFogColor(UnrealColor fogColor)
    {
        float fogPeak = MathF.Max(0.01f, MathF.Max(fogColor.Rf, MathF.Max(fogColor.Gf, fogColor.Bf)));
        float targetPeak = Math.Clamp(fogPeak * 1.14f, 0.40f, 0.48f);
        float rRatio = Math.Clamp((fogColor.Rf / fogPeak) * 1.32f, 0.52f, 0.68f);
        float gRatio = Math.Clamp(fogColor.Gf / fogPeak, 0.92f, 1.0f);
        float bRatio = Math.Clamp((fogColor.Bf / fogPeak) * 0.98f, 0.86f, 0.97f);
        return new Vector3(targetPeak * rRatio, targetPeak * gRatio, targetPeak * bRatio);
    }

    public ZoneAtmosphereProfile? ResolveZoneAt(Vector3 godotPos)
    {
        if (TryResolveBspZone(godotPos) is { } bspZone)
            return bspZone;

        return FindNearestZone(godotPos);
    }

    public int ResolveZoneNumberAt(Vector3 godotPos) =>
        ResolveZoneAt(godotPos)?.ZoneNumber ?? -1;

    /// <summary>
    /// Immediately snaps blended atmosphere state to the zone containing <paramref name="cameraGodotPos"/>
    /// (used after discrete teleports or landmark warps so stale origin-zone fog/ambient never lingers).
    /// </summary>
    public void SnapToPosition(Vector3 cameraGodotPos)
    {
        ZoneAtmosphereProfile? target = ResolveZoneAt(cameraGodotPos);
        if (target is null)
            return;

        bool zoneChanged = ActiveZone is null ||
                           ActiveZone.ExportRef != target.ExportRef ||
                           ActiveZoneNumber != target.ZoneNumber;
        _initialized = true;
        ApplyZoneImmediate(target);
        if (zoneChanged)
            ActiveZoneChanged?.Invoke(target);
    }

    public void Update(float dt, Vector3 cameraGodotPos)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));

        // When BSP traversal hits a solid leaf mid-frame (e.g. camera clipping a wall),
        // keep the last valid zone once initialized to avoid sudden atmosphere pops.
        ZoneAtmosphereProfile? target = TryResolveBspZone(cameraGodotPos);
        if (target is null)
        {
            target = (_initialized && _bspModel is { Nodes.Length: > 0 } && ActiveZone is not null)
                ? ActiveZone
                : FindNearestZone(cameraGodotPos);
        }

        if (target is null)
            return;

        bool zoneChanged = ActiveZone is null ||
                           ActiveZone.ExportRef != target.ExportRef ||
                           ActiveZoneNumber != target.ZoneNumber;
        if (zoneChanged)
        {
            ActiveZone = target;
            ActiveZoneNumber = target.ZoneNumber;
            ActiveReverbName = target.ReverbName;
            ActiveZoneChanged?.Invoke(target);
        }

        if (!_initialized)
        {
            _initialized = true;
            ApplyZoneImmediate(target);
            return;
        }

        float blend = dt == 0f ? 0f : 1f - MathF.Exp(-dt * TransitionRatePerSecond);
        AmbientColor = Vector3.Lerp(AmbientColor, ToLinearRgb(target.AmbientColor), blend);
        FogColor = Vector3.Lerp(FogColor, ToLinearRgb(target.FogColor), blend);
        FogStartMeters = Lerp(FogStartMeters, target.FogStartMeters, blend);
        FogEndMeters = Lerp(FogEndMeters, target.FogEndMeters, blend);
        MaxFogContribution = Lerp(MaxFogContribution, target.MaxFogContribution, blend);
        DistanceFogEnabled = target.DistanceFogEnabled;
        AmbientEnergyScale = Lerp(AmbientEnergyScale, ComputeAmbientEnergyScale(target), blend);
    }

    private ZoneAtmosphereProfile? TryResolveBspZone(Vector3 godotPos)
    {
        if (_bspModel is not { Nodes.Length: > 0 } bsp)
            return null;

        // Inverse of UnrealCoords.ToGodotPoint: Godot (X, Y, Z) meters -> UE (X, Z, Y) cm.
        const float metersToUe = 1f / UnrealCoords.UnitToMeters;
        var uePos = new Vector3(
            godotPos.X * metersToUe,
            godotPos.Z * metersToUe,
            godotPos.Y * metersToUe);

        int idx = 0;
        byte leafZone = 0;
        int steps = 0;
        int maxSteps = bsp.Nodes.Length;
        while ((uint)idx < (uint)bsp.Nodes.Length && steps++ < maxSteps)
        {
            var node = bsp.Nodes[idx];
            float dist = node.Plane.X * uePos.X +
                         node.Plane.Y * uePos.Y +
                         node.Plane.Z * uePos.Z -
                         node.Plane.W;
            if (dist >= 0f)
            {
                // BspModelReader stores UE2 FBspNode.iZone[0..1] in (FrontZone, BackZone);
                // in UE2 iZone[0] is back-side and iZone[1] is front-side.
                leafZone = node.BackZone;
                idx = node.Front;
            }
            else
            {
                leafZone = node.FrontZone;
                idx = node.Back;
            }
        }

        if (leafZone > 0 && _zonesByNumber.TryGetValue(leafZone, out var matched))
            return matched;

        return null;
    }

    private ZoneAtmosphereProfile? FindNearestZone(Vector3 godotPos)
    {
        ZoneAtmosphereProfile? bestNumbered = null;
        float bestNumberedDistSq = float.PositiveInfinity;
        ZoneAtmosphereProfile? bestAny = null;
        float bestAnyDistSq = float.PositiveInfinity;

        foreach (var zone in _zones)
        {
            float d2 = Vector3.DistanceSquared(zone.Position, godotPos);
            if (!float.IsFinite(d2))
                continue;

            if (zone.ZoneNumber >= 0 && d2 < bestNumberedDistSq)
            {
                bestNumberedDistSq = d2;
                bestNumbered = zone;
            }
            if (d2 < bestAnyDistSq)
            {
                bestAnyDistSq = d2;
                bestAny = zone;
            }
        }

        return bestNumbered ?? bestAny ?? _fallbackZone;
    }

    private void ApplyZoneImmediate(ZoneAtmosphereProfile zone)
    {
        ActiveZone = zone;
        ActiveZoneNumber = zone.ZoneNumber;
        ActiveReverbName = zone.ReverbName;
        AmbientColor = ToLinearRgb(zone.AmbientColor);
        FogColor = ToLinearRgb(zone.FogColor);
        FogStartMeters = zone.FogStartMeters;
        FogEndMeters = zone.FogEndMeters;
        MaxFogContribution = zone.MaxFogContribution;
        DistanceFogEnabled = zone.DistanceFogEnabled;
        AmbientEnergyScale = ComputeAmbientEnergyScale(zone);
    }

    private static Vector3 ToLinearRgb(UnrealColor c) => new(c.Rf, c.Gf, c.Bf);

    /// <summary>
    /// Computes pure depth-fog transmittance parameters (Begin, End, Density, Curve) for
    /// fog_disabled additive particle shaders so dense underwater fog attenuates above-water
    /// flames smoothly without in-scattering fog color onto transparent black DXT1 quad borders.
    /// </summary>
    public static Vector4 ComputeAdditiveFogParams(
        bool fogEnabled,
        float fogDepthBegin,
        float fogDepthEnd,
        float fogDensity,
        float fogDepthCurve)
    {
        if (!fogEnabled || !float.IsFinite(fogDensity) || fogDensity <= 0f)
            return new Vector4(0f, 100f, 0f, 1f);

        float begin = float.IsFinite(fogDepthBegin) && fogDepthBegin >= 0f ? fogDepthBegin : 0f;
        float end = float.IsFinite(fogDepthEnd) && fogDepthEnd > begin + 0.01f ? fogDepthEnd : begin + 0.01f;
        float density = Math.Clamp(fogDensity, 0f, 1f);
        float curve = float.IsFinite(fogDepthCurve) && fogDepthCurve >= 0.05f ? fogDepthCurve : 1f;
        return new Vector4(begin, end, density, curve);
    }

    public static float ComputeAdditiveFogTransmittance(Vector4 fogParams, float distanceMeters)
    {
        if (!float.IsFinite(distanceMeters) || fogParams.Z <= 0f)
            return 1f;
        float span = MathF.Max(fogParams.Y - fogParams.X, 0.001f);
        float t = Math.Clamp((distanceMeters - fogParams.X) / span, 0f, 1f);
        return Math.Clamp(1f - MathF.Pow(t, MathF.Max(fogParams.W, 0.05f)) * Math.Clamp(fogParams.Z, 0f, 1f), 0f, 1f);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
