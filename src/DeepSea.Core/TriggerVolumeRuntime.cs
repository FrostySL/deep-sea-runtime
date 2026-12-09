using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>Tracks player overlap with placed trigger volumes and their once-only activation.</summary>
public sealed class TriggerVolumeRuntime(IReadOnlyList<LevelTriggerZone> zones, LevelScriptRuntime scripts)
{
    private readonly HashSet<int> _inside = new();
    private readonly HashSet<string> _triggeredOnce = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, int> _enterCounts = new();

    public void Update(Vector3 playerFeet, Vector3? playerCollisionCenter, Func<int, bool>? isTriggerDisabled = null)
    {
        foreach (var zone in zones)
        {
            if (isTriggerDisabled?.Invoke(zone.ActorExportRef) == true) continue;
            if (zone.TriggerOnlyOnce && _triggeredOnce.Contains(zone.Label)) continue;
            if (zone.MaxEnterCount > 0 && _enterCounts.GetValueOrDefault(zone.ActorExportRef) >= zone.MaxEnterCount) continue;

            bool wasInside = _inside.Contains(zone.ActorExportRef);
            bool inside = IsPlayerInside(zone, playerFeet, playerCollisionCenter, exitMarginMeters: wasInside ? 0.35f : 0f);
            if (inside && _inside.Add(zone.ActorExportRef))
            {
                _enterCounts[zone.ActorExportRef] = _enterCounts.GetValueOrDefault(zone.ActorExportRef) + 1;
                if (zone.TriggerOnlyOnce) _triggeredOnce.Add(zone.Label);
                scripts.PublishMessage("MessageTriggerVolumeEnter", zone.Label, zone.ActorExportRef);
                scripts.PublishMessage("MessageTriggerRadiusEnter", zone.Label, zone.ActorExportRef);
                scripts.PublishMessage("MessageTriggerEnter", zone.Label, zone.ActorExportRef);
            }
            else if (!inside && _inside.Remove(zone.ActorExportRef))
            {
                scripts.PublishMessage("MessageTriggerVolumeExit", zone.Label, zone.ActorExportRef);
            }
        }
    }

    public IReadOnlyList<string> GetInsideLabels(Vector3 playerFeet, Vector3? playerCollisionCenter) =>
        zones.Where(zone => IsPlayerInside(zone, playerFeet, playerCollisionCenter))
            .Select(zone => zone.Label).ToArray();

    public List<string> CaptureTriggeredOnceZones() => _triggeredOnce.ToList();

    public Dictionary<int, int>? CaptureEnterCounts() =>
        _enterCounts.Count > 0 ? new Dictionary<int, int>(_enterCounts) : null;

    public void RestoreTriggeredOnceZones(IEnumerable<string> labels, IReadOnlyDictionary<int, int>? enterCounts = null)
    {
        _inside.Clear();
        _enterCounts.Clear();
        _triggeredOnce.Clear();
        foreach (string label in labels)
            _triggeredOnce.Add(label);
        if (enterCounts is not null)
        {
            foreach (var (triggerRef, count) in enterCounts)
                if (count > 0)
                    _enterCounts[triggerRef] = count;
        }
        foreach (var zone in zones)
        {
            if (zone.TriggerOnlyOnce && _triggeredOnce.Contains(zone.Label) &&
                !_enterCounts.ContainsKey(zone.ActorExportRef))
                _enterCounts[zone.ActorExportRef] = Math.Max(1, zone.MaxEnterCount);
        }
    }

    private static bool IsPlayerInside(
        LevelTriggerZone zone, Vector3 feet, Vector3? collisionCenter, float exitMarginMeters = 0f) =>
        IsInside(zone, feet, exitMarginMeters) ||
        (zone.SphereRadius <= 0f && collisionCenter is { } center && IsInside(zone, center, exitMarginMeters));

    private static bool IsInside(LevelTriggerZone zone, Vector3 position, float marginMeters = 0f)
    {
        var offset = position - zone.Center;
        float margin = MathF.Max(0f, marginMeters);
        if (zone.SphereRadius > 0f)
        {
            float radius = zone.SphereRadius + margin;
            float distanceSquared = offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z;
            return distanceSquared <= radius * radius;
        }

        return MathF.Abs(offset.X) <= zone.HalfExtents.X + margin &&
               MathF.Abs(offset.Y) <= zone.HalfExtents.Y + margin &&
               MathF.Abs(offset.Z) <= zone.HalfExtents.Z + margin;
    }
}
