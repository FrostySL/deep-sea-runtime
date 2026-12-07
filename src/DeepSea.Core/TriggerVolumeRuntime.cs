using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>Tracks player overlap with placed trigger volumes and their once-only activation.</summary>
public sealed class TriggerVolumeRuntime(IReadOnlyList<LevelTriggerZone> zones, LevelScriptRuntime scripts)
{
    private readonly HashSet<int> _inside = new();
    private readonly HashSet<string> _triggeredOnce = new(StringComparer.OrdinalIgnoreCase);

    public void Update(Vector3 playerFeet, Vector3? playerCollisionCenter)
    {
        foreach (var zone in zones)
        {
            if (zone.TriggerOnlyOnce && _triggeredOnce.Contains(zone.Label)) continue;

            bool inside = IsPlayerInside(zone, playerFeet, playerCollisionCenter);
            if (inside && _inside.Add(zone.ActorExportRef))
            {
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

    public void RestoreTriggeredOnceZones(IEnumerable<string> labels)
    {
        _triggeredOnce.Clear();
        foreach (string label in labels)
            _triggeredOnce.Add(label);
    }

    private static bool IsPlayerInside(LevelTriggerZone zone, Vector3 feet, Vector3? collisionCenter) =>
        IsInside(zone, feet) ||
        (zone.SphereRadius <= 0f && collisionCenter is { } center && IsInside(zone, center));

    private static bool IsInside(LevelTriggerZone zone, Vector3 position)
    {
        var offset = position - zone.Center;
        if (zone.SphereRadius > 0f)
        {
            float distanceSquared = offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z;
            return distanceSquared <= zone.SphereRadius * zone.SphereRadius;
        }

        return MathF.Abs(offset.X) <= zone.HalfExtents.X &&
               MathF.Abs(offset.Y) <= zone.HalfExtents.Y &&
               MathF.Abs(offset.Z) <= zone.HalfExtents.Z;
    }
}
