using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record VolumeStateSnapshot(
    IReadOnlyList<int> DisabledTriggerRefs,
    IReadOnlyList<int> DisabledVolumeRefs,
    IReadOnlyList<int> EnabledVolumeRefs,
    IReadOnlyList<int> CollisionDisabledVolumeRefs,
    IReadOnlyList<int> CollisionEnabledVolumeRefs)
{
    public IReadOnlyList<int>? EnabledTriggerRefs { get; init; }
    /// <summary>Blocking volumes whose swept-shape switch differs from the map; null in saves that predate it.</summary>
    public IReadOnlyDictionary<int, bool>? SweepOverrides { get; init; }
}

/// <summary>
/// Tracks runtime enablement and collision states for level volumes and trigger zones.
/// </summary>
public sealed class VolumeStateDirector
{
    private static readonly Vector3 ParityRayDirection =
        Vector3.Normalize(new Vector3(0.37139067f, 0.55708601f, 0.74278135f));

    private readonly LevelVolume[] _volumes;
    private readonly LevelVolume[] _fluidVolumes;
    private readonly LevelVolume[] _damageVolumes;
    private readonly Dictionary<int, LevelVolume> _volumesByRef = new();
    private readonly Dictionary<int, LevelTriggerZone> _triggersByRef = new();
    private readonly Dictionary<string, List<int>> _volumeRefsByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _triggerRefsByLabel = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<int, bool> _initialVolumeEnabled = new();
    private readonly Dictionary<int, bool> _initialBlockingEnabled = new();
    private readonly Dictionary<int, bool> _initialTriggerDisabled = new();

    private readonly Dictionary<int, bool> _volumeEnabled = new();
    private readonly Dictionary<int, bool> _blockingEnabled = new();
    private readonly Dictionary<int, bool> _triggerDisabled = new();
    private readonly Dictionary<int, bool> _blocksSweeps = new();

    public VolumeStateDirector(BsmLevelData level)
        : this(level?.Volumes ?? throw new ArgumentNullException(nameof(level)),
            level.TriggerZones,
            level.PlacementMetadata)
    {
    }

    public VolumeStateDirector(
        IReadOnlyList<LevelVolume> volumes,
        IReadOnlyList<LevelTriggerZone>? triggerZones = null,
        IReadOnlyList<ActorPlacementMetadata>? placementMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        _volumes = volumes.ToArray();

        var fluid = new List<LevelVolume>();
        var damage = new List<LevelVolume>();

        foreach (var vol in _volumes)
        {
            _volumesByRef[vol.ExportRef] = vol;
            bool enabled = !vol.InitiallyDisabled;
            bool blocking = vol.Kind == LevelVolumeKind.Blocking &&
                            !vol.InitiallyDisabled &&
                            vol.CollideActors &&
                            (vol.BlockPlayers || vol.BlockActors);

            _initialVolumeEnabled[vol.ExportRef] = enabled;
            _volumeEnabled[vol.ExportRef] = enabled;
            _initialBlockingEnabled[vol.ExportRef] = blocking;
            _blockingEnabled[vol.ExportRef] = blocking;
            if (vol.Kind == LevelVolumeKind.Blocking)
                _blocksSweeps[vol.ExportRef] = BlockingVolumeTraceRules.BlocksSweeps(vol);

            if (vol.Kind == LevelVolumeKind.Fluid || vol.WaterVolume)
                fluid.Add(vol);
            if (vol.Kind == LevelVolumeKind.ShockDamage && vol.DamagePerSec > 0f)
                damage.Add(vol);

            RegisterLabel(_volumeRefsByLabel, vol.Label, vol.ExportRef);
            RegisterLabel(_volumeRefsByLabel, vol.Name, vol.ExportRef);
        }

        _fluidVolumes = fluid.ToArray();
        _damageVolumes = damage.ToArray();

        Dictionary<int, ActorPlacementMetadata>? placementByRef = null;
        if (placementMetadata is { Count: > 0 })
        {
            placementByRef = new Dictionary<int, ActorPlacementMetadata>(placementMetadata.Count);
            foreach (var meta in placementMetadata)
                placementByRef.TryAdd(meta.Actor.Index, meta);
        }

        if (triggerZones is not null)
        {
            foreach (var tz in triggerZones)
            {
                _triggersByRef[tz.ActorExportRef] = tz;
                bool initiallyDisabled = false;
                if (placementByRef is not null &&
                    placementByRef.TryGetValue(tz.ActorExportRef, out var meta))
                {
                    var props = meta.EffectiveProperties.Properties;
                    initiallyDisabled = props.GetBool("Disabled", false) ||
                                        props.GetBool("bDisabled", false) ||
                                        props.GetBool("bInitiallyDisabled", false) ||
                                        (props.TryGet("bEnabled", out var enabledProp) &&
                                         enabledProp.Value is bool bEnabled && !bEnabled);
                }

                _initialTriggerDisabled[tz.ActorExportRef] = initiallyDisabled;
                _triggerDisabled[tz.ActorExportRef] = initiallyDisabled;

                RegisterLabel(_triggerRefsByLabel, tz.Label, tz.ActorExportRef);
                RegisterLabel(_triggerRefsByLabel, tz.ActorName, tz.ActorExportRef);
            }
        }
    }

    public event Action<int, bool>? BlockingVolumeCollisionChanged;
    /// <summary>A script changed whether a blocking volume stops swept shapes, including the player.</summary>
    public event Action<int, bool>? BlockingVolumeSweepsChanged;
    public event Action<int, bool>? TriggerZoneDisabledChanged;
    public event Action<int, bool>? VolumeEnabledChanged;

    public IReadOnlyList<LevelVolume> Volumes => _volumes;

    public bool IsTriggerDisabled(int actorRef) =>
        _triggerDisabled.GetValueOrDefault(actorRef, false);

    public bool IsBlockingEnabled(int actorRef) =>
        _blockingEnabled.GetValueOrDefault(actorRef, false);

    /// <summary>Whether an enabled blocking volume stops swept shapes. Scripts can change the authored value.</summary>
    public bool BlocksSweeps(int actorRef) =>
        _blocksSweeps.GetValueOrDefault(actorRef, false);

    public bool IsVolumeEnabled(int actorRef) =>
        _volumeEnabled.GetValueOrDefault(actorRef, true);

    public void SetTriggerDisabled(int actorRef, bool disabled)
    {
        if (_triggerDisabled.TryGetValue(actorRef, out bool current) && current == disabled)
            return;

        _triggerDisabled[actorRef] = disabled;
        TriggerZoneDisabledChanged?.Invoke(actorRef, disabled);
    }

    public void SetCollisionEnabled(int actorRef, bool enabled)
    {
        if (_volumesByRef.TryGetValue(actorRef, out var vol))
        {
            if (vol.Kind == LevelVolumeKind.Blocking)
            {
                if (!_blockingEnabled.TryGetValue(actorRef, out bool current) || current != enabled)
                {
                    _blockingEnabled[actorRef] = enabled;
                    BlockingVolumeCollisionChanged?.Invoke(actorRef, enabled);
                }
            }

            if (vol.Kind is LevelVolumeKind.Fluid or LevelVolumeKind.ShockDamage or LevelVolumeKind.Physics)
            {
                SetVolumeEnabled(actorRef, enabled);
            }
            return;
        }

        if (!_blockingEnabled.TryGetValue(actorRef, out bool cur) || cur != enabled)
        {
            _blockingEnabled[actorRef] = enabled;
            BlockingVolumeCollisionChanged?.Invoke(actorRef, enabled);
        }
    }

    private void SetBlocksSweeps(int actorRef, bool blocks)
    {
        if (!_blocksSweeps.TryGetValue(actorRef, out bool current) || current == blocks)
            return;
        _blocksSweeps[actorRef] = blocks;
        BlockingVolumeSweepsChanged?.Invoke(actorRef, blocks);
    }

    public void SetVolumeEnabled(int actorRef, bool enabled)
    {
        if (!_volumeEnabled.TryGetValue(actorRef, out bool current) || current != enabled)
        {
            _volumeEnabled[actorRef] = enabled;
            VolumeEnabledChanged?.Invoke(actorRef, enabled);
        }

        if (_volumesByRef.TryGetValue(actorRef, out var vol) && vol.Kind == LevelVolumeKind.Blocking)
        {
            bool targetBlocking = enabled && vol.CollideActors && (vol.BlockPlayers || vol.BlockActors);
            if (!_blockingEnabled.TryGetValue(actorRef, out bool curBlocking) || curBlocking != targetBlocking)
            {
                _blockingEnabled[actorRef] = targetBlocking;
                BlockingVolumeCollisionChanged?.Invoke(actorRef, targetBlocking);
            }
        }
    }

    public void ApplyActorCollisionChange(ActorCollisionChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var p = change.Properties;
        bool? enabled = null;
        if (p.CollideActors == CollisionChange.SetToFalse ||
            p.BlockPlayers == CollisionChange.SetToFalse ||
            p.BlockActors == CollisionChange.SetToFalse)
        {
            enabled = false;
        }
        else if (p.CollideActors == CollisionChange.SetToTrue ||
                 p.BlockPlayers == CollisionChange.SetToTrue ||
                 p.BlockActors == CollisionChange.SetToTrue)
        {
            enabled = true;
        }

        // The sweep switch is independent: some actions change only this flag.
        ApplySweepChange(change);
        if (enabled is not bool targetEnabled)
            return;

        foreach (int r in ResolveVolumes(change.Target))
            SetCollisionEnabled(r, targetEnabled);
    }

    private void ApplySweepChange(ActorCollisionChange change)
    {
        if (change.Properties.BlockNonZeroExtentTraces == CollisionChange.DoNotChange)
            return;
        foreach (int r in ResolveVolumes(change.Target))
            SetBlocksSweeps(r, change.Properties.BlockNonZeroExtentTraces == CollisionChange.SetToTrue);
    }

    private HashSet<int> ResolveVolumes(ActorStateTarget target)
    {
        var resolved = new HashSet<int>();
        if (target.ActorRef is int directRef && _volumesByRef.ContainsKey(directRef))
            resolved.Add(directRef);
        if (!string.IsNullOrWhiteSpace(target.Label) &&
            _volumeRefsByLabel.TryGetValue(target.Label, out var byLabel))
        {
            foreach (int r in byLabel)
                resolved.Add(r);
        }
        return resolved;
    }

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionEnableOrDisableDamageVolume":
            case "ActionEnableOrDisableCascadingWaterVolume":
            {
                var targets = ResolveRefs(request, _volumeRefsByLabel,
                    "VolumeLabel", "TargetLabel", "Target", "Object", "ActorLabel", "Label");
                if (targets.Count == 0)
                    return false;

                bool enable = ReadBool(args, "EnableVolume", "bEnable", "Enable", "Enabled") ?? false;
                foreach (int actorRef in targets)
                    SetVolumeEnabled(actorRef, enable);
                return true;
            }

            case "ActionSetProperty":
            {
                string? prop = ScriptActionArgs.Text(args, "Property", "PropertyName");
                if (prop is null ||
                    (!prop.Equals("Disabled", StringComparison.OrdinalIgnoreCase) &&
                     !prop.Equals("bDisabled", StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                bool? disabled = ReadBool(args, "NewValue", "Value");
                if (disabled is null)
                    return false;

                var triggerTargets = ResolveRefs(request, _triggerRefsByLabel,
                    "Object", "Target", "TargetLabel", "ActorLabel", "Actor", "Label");
                bool handled = false;
                foreach (int actorRef in triggerTargets)
                {
                    if (!_triggersByRef.ContainsKey(actorRef)) continue;
                    SetTriggerDisabled(actorRef, disabled.Value);
                    handled = true;
                }

                var volumeTargets = ResolveRefs(request, _volumeRefsByLabel,
                    "Object", "Target", "TargetLabel", "ActorLabel", "Actor", "Label");
                foreach (int actorRef in volumeTargets)
                {
                    if (!_volumesByRef.ContainsKey(actorRef)) continue;
                    SetVolumeEnabled(actorRef, !disabled.Value);
                    handled = true;
                }

                return handled;
            }

            default:
                return false;
        }
    }

    public bool TryQueryWaterAt(Vector3 godotPos, out float waterSurfaceY)
    {
        bool found = false;
        float highestSurfaceY = float.NegativeInfinity;

        foreach (var vol in _fluidVolumes)
        {
            if (!IsVolumeEnabled(vol.ExportRef))
                continue;
            if (!ContainsPoint(vol, godotPos))
                continue;

            float surfaceY = ComputeWaterSurfaceY(vol, godotPos);
            if (!found || surfaceY > highestSurfaceY)
            {
                highestSurfaceY = surfaceY;
                found = true;
            }
        }

        waterSurfaceY = found ? highestSurfaceY : 0f;
        return found;
    }

    public float? QueryWaterAt(Vector3 godotPos) =>
        TryQueryWaterAt(godotPos, out float surfaceY) ? surfaceY : null;

    public float QueryDamagePerSecondAt(Vector3 godotPos)
    {
        float maxDps = 0f;
        foreach (var vol in _damageVolumes)
        {
            if (!IsVolumeEnabled(vol.ExportRef))
                continue;
            if (!ContainsPoint(vol, godotPos))
                continue;

            if (vol.DamagePerSec > maxDps)
                maxDps = vol.DamagePerSec;
        }
        return maxDps;
    }

    public float QueryDamageAt(Vector3 godotPos) => QueryDamagePerSecondAt(godotPos);

    public VolumeStateSnapshot CaptureSnapshot()
    {
        var disabledTriggers = new List<int>();
        var enabledTriggers = new List<int>();
        foreach (var (actorRef, disabled) in _triggerDisabled)
        {
            bool initial = _initialTriggerDisabled.GetValueOrDefault(actorRef, false);
            if (disabled == initial) continue;
            if (disabled) disabledTriggers.Add(actorRef);
            else enabledTriggers.Add(actorRef);
        }

        var disabledVolumes = new List<int>();
        var enabledVolumes = new List<int>();
        foreach (var (actorRef, enabled) in _volumeEnabled)
        {
            bool initial = _initialVolumeEnabled.GetValueOrDefault(actorRef, true);
            if (enabled == initial) continue;
            if (enabled) enabledVolumes.Add(actorRef);
            else disabledVolumes.Add(actorRef);
        }

        var colDisabled = new List<int>();
        var colEnabled = new List<int>();
        foreach (var (actorRef, enabled) in _blockingEnabled)
        {
            bool initial = _initialBlockingEnabled.GetValueOrDefault(actorRef, false);
            if (enabled == initial) continue;
            if (enabled) colEnabled.Add(actorRef);
            else colDisabled.Add(actorRef);
        }

        return new VolumeStateSnapshot(
            disabledTriggers,
            disabledVolumes,
            enabledVolumes,
            colDisabled,
            colEnabled)
        {
            EnabledTriggerRefs = enabledTriggers.Count > 0 ? enabledTriggers : null,
            SweepOverrides = _blocksSweeps
                .Where(pair => pair.Value != BlockingVolumeTraceRules.BlocksSweeps(_volumesByRef[pair.Key]))
                .ToDictionary()
        };
    }

    /// <param name="snapshot">The saved volume state.</param>
    /// <param name="actorStates">Saved script changes; supplies the sweep switch for saves without <see
    /// cref="VolumeStateSnapshot.SweepOverrides"/>.</param>
    public void RestoreSnapshot(VolumeStateSnapshot snapshot, ActorStateSnapshot? actorStates = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        foreach (var (actorRef, initial) in _initialTriggerDisabled)
            SetTriggerDisabled(actorRef, initial);
        foreach (var (actorRef, initial) in _initialVolumeEnabled)
            SetVolumeEnabled(actorRef, initial);
        foreach (var (actorRef, initial) in _initialBlockingEnabled)
            SetCollisionEnabled(actorRef, initial);
        foreach (int actorRef in _blocksSweeps.Keys.ToArray())
            SetBlocksSweeps(actorRef, BlockingVolumeTraceRules.BlocksSweeps(_volumesByRef[actorRef]));

        foreach (int actorRef in snapshot.DisabledTriggerRefs)
            SetTriggerDisabled(actorRef, true);
        if (snapshot.EnabledTriggerRefs is not null)
        {
            foreach (int actorRef in snapshot.EnabledTriggerRefs)
                SetTriggerDisabled(actorRef, false);
        }

        foreach (int actorRef in snapshot.DisabledVolumeRefs)
            SetVolumeEnabled(actorRef, false);
        foreach (int actorRef in snapshot.EnabledVolumeRefs)
            SetVolumeEnabled(actorRef, true);

        foreach (int actorRef in snapshot.CollisionDisabledVolumeRefs)
            SetCollisionEnabled(actorRef, false);
        foreach (int actorRef in snapshot.CollisionEnabledVolumeRefs)
            SetCollisionEnabled(actorRef, true);

        if (snapshot.SweepOverrides is { } sweeps)
        {
            foreach (var (actorRef, blocks) in sweeps)
                SetBlocksSweeps(actorRef, blocks);
        }
        else if (actorStates is not null)
        {
            foreach (var state in actorStates.Actors)
                if (state.Collision is { } collision)
                    ApplySweepChange(new(state.Target, collision));
        }
    }

    public (IReadOnlyList<string> DisabledTriggers, IReadOnlyList<string> DisabledVolumes, IReadOnlyList<string> EnabledVolumes) CaptureDeltaLabels()
    {
        var disabledTriggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (actorRef, disabled) in _triggerDisabled)
        {
            if (disabled && _triggersByRef.TryGetValue(actorRef, out var tz))
                disabledTriggers.Add(string.IsNullOrWhiteSpace(tz.Label) ? tz.ActorName : tz.Label);
        }

        var disabledVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enabledVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (actorRef, enabled) in _volumeEnabled)
        {
            bool initial = _initialVolumeEnabled.GetValueOrDefault(actorRef, true);
            if (enabled == initial || !_volumesByRef.TryGetValue(actorRef, out var vol))
                continue;
            string label = string.IsNullOrWhiteSpace(vol.Label) ? vol.Name : vol.Label;
            if (enabled) enabledVolumes.Add(label);
            else disabledVolumes.Add(label);
        }

        return (disabledTriggers.ToArray(), disabledVolumes.ToArray(), enabledVolumes.ToArray());
    }

    public void RestoreDeltaLabels(
        IReadOnlyList<string>? disabledTriggers,
        IReadOnlyList<string>? disabledVolumes,
        IReadOnlyList<string>? enabledVolumes)
    {
        if (disabledTriggers is not null)
        {
            foreach (string label in disabledTriggers)
            {
                if (_triggerRefsByLabel.TryGetValue(label, out var refs))
                    foreach (int r in refs)
                        SetTriggerDisabled(r, true);
            }
        }

        if (disabledVolumes is not null)
        {
            foreach (string label in disabledVolumes)
            {
                if (_volumeRefsByLabel.TryGetValue(label, out var refs))
                    foreach (int r in refs)
                        SetVolumeEnabled(r, false);
            }
        }

        if (enabledVolumes is not null)
        {
            foreach (string label in enabledVolumes)
            {
                if (_volumeRefsByLabel.TryGetValue(label, out var refs))
                    foreach (int r in refs)
                        SetVolumeEnabled(r, true);
            }
        }
    }

    private static bool ContainsPoint(LevelVolume vol, Vector3 godotPos)
    {
        if (MathF.Abs(godotPos.X - vol.Position.X) > vol.HalfExtents.X + 1e-4f ||
            MathF.Abs(godotPos.Y - vol.Position.Y) > vol.HalfExtents.Y + 1e-4f ||
            MathF.Abs(godotPos.Z - vol.Position.Z) > vol.HalfExtents.Z + 1e-4f)
        {
            return false;
        }

        var tris = vol.CollisionTriangles;
        if (tris.Length < 3)
            return true;

        int hits = 0;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            if (RayIntersectsTriangle(godotPos, ParityRayDirection, tris[i], tris[i + 1], tris[i + 2], out float t) &&
                t > 1e-5f)
            {
                hits++;
            }
        }
        return (hits & 1) == 1;
    }

    private static float ComputeWaterSurfaceY(LevelVolume vol, Vector3 godotPos)
    {
        float aabbTop = vol.Position.Y + vol.HalfExtents.Y;
        var tris = vol.CollisionTriangles;
        if (tris.Length < 3)
            return aabbTop;

        var origin = new Vector3(godotPos.X, vol.Position.Y - vol.HalfExtents.Y - 0.1f, godotPos.Z);
        float maxSurfaceY = float.NegativeInfinity;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            if (RayIntersectsTriangle(origin, Vector3.UnitY, tris[i], tris[i + 1], tris[i + 2], out float t) &&
                t > 0f)
            {
                float hitY = origin.Y + t;
                if (hitY <= aabbTop + 0.01f && hitY > maxSurfaceY)
                    maxSurfaceY = hitY;
            }
        }
        return float.IsFinite(maxSurfaceY) ? maxSurfaceY : aabbTop;
    }

    private static bool RayIntersectsTriangle(
        Vector3 origin, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
    {
        t = 0f;
        var edge1 = v1 - v0;
        var edge2 = v2 - v0;
        var pvec = Vector3.Cross(dir, edge2);
        float det = Vector3.Dot(edge1, pvec);
        if (MathF.Abs(det) < 1e-8f)
            return false;

        float invDet = 1f / det;
        var tvec = origin - v0;
        float u = Vector3.Dot(tvec, pvec) * invDet;
        if (u < 0f || u > 1f)
            return false;

        var qvec = Vector3.Cross(tvec, edge1);
        float v = Vector3.Dot(dir, qvec) * invDet;
        if (v < 0f || u + v > 1f)
            return false;

        t = Vector3.Dot(edge2, qvec) * invDet;
        return float.IsFinite(t);
    }

    private static HashSet<int> ResolveRefs(
        WorldActionRequest request,
        Dictionary<string, List<int>> byLabel,
        params string[] labelKeys)
    {
        var result = new HashSet<int>();
        foreach (int r in request.TargetActorRefs)
        {
            if (r > 0)
                result.Add(r);
        }

        foreach (string key in labelKeys)
        {
            if (request.Args.TryGetValue(key, out var raw))
            {
                if (raw is int r && r > 0)
                    result.Add(r);
                else if (raw is string label && !string.IsNullOrWhiteSpace(label) &&
                         !label.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                         byLabel.TryGetValue(label.Trim(), out var refs))
                {
                    foreach (int id in refs)
                        result.Add(id);
                }
            }
        }
        return result;
    }

    private static bool? ReadBool(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (args.TryGetValue(key, out var raw) && ScriptActionArgs.Boolean(raw) is bool b)
                return b;
        }
        return null;
    }

    private static void RegisterLabel(Dictionary<string, List<int>> map, string? label, int actorRef)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        string trimmed = label.Trim();
        if (!map.TryGetValue(trimmed, out var list))
            map[trimmed] = list = new List<int>(2);
        if (!list.Contains(actorRef))
            list.Add(actorRef);
    }
}
