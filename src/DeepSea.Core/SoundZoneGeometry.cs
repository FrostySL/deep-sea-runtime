using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ResolvedAmbientSource(LevelAmbientSound Actor, SoundEffectBinding Binding);

/// <summary>
/// Pure containment and selection rules for UE2 SoundMarker cylinders and placed AmbientSound emitters.
/// </summary>
public static class SoundZoneGeometry
{
    public const float DefaultPlayerCapsuleRadiusMeters = 0.34f;
    public const float DefaultPlayerCapsuleHalfHeightMeters = 0.78f;

    public static bool ContainsCylinder(
        LevelSoundZone zone,
        Vector3 playerFeet,
        Vector3? playerCollisionCenter = null,
        float playerRadiusMeters = DefaultPlayerCapsuleRadiusMeters,
        float playerHalfHeightMeters = DefaultPlayerCapsuleHalfHeightMeters)
    {
        Vector3 center = playerCollisionCenter ?? (playerFeet + new Vector3(0f, playerHalfHeightMeters, 0f));
        float dx = center.X - zone.Position.X;
        float dz = center.Z - zone.Position.Z;
        float r = MathF.Max(0.05f, zone.RadiusMeters) + MathF.Max(0f, playerRadiusMeters);
        if (dx * dx + dz * dz > r * r)
            return false;

        float h = MathF.Max(0.05f, zone.HalfHeightMeters) + MathF.Max(0f, playerHalfHeightMeters);
        return MathF.Abs(center.Y - zone.Position.Y) <= h;
    }

    public static LevelSoundZone? FindNearestContainingZone(
        IReadOnlyList<LevelSoundZone> zones,
        Vector3 playerFeet,
        Vector3? playerCollisionCenter = null)
    {
        Vector3 center = playerCollisionCenter ?? (playerFeet + new Vector3(0f, DefaultPlayerCapsuleHalfHeightMeters, 0f));
        LevelSoundZone? nearest = null;
        float bestDistSq = float.PositiveInfinity;
        for (int i = 0; i < zones.Count; i++)
        {
            var zone = zones[i];
            if (!ContainsCylinder(zone, playerFeet, center))
                continue;
            float distSq = Vector3.DistanceSquared(center, zone.Position);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = zone;
            }
        }
        return nearest;
    }

    public static IReadOnlyList<ResolvedAmbientSource> ResolveAmbientSources(
        IReadOnlyList<LevelAmbientSound> actors, EffectsCatalog? catalog)
    {
        if (actors.Count == 0 || catalog is null)
            return Array.Empty<ResolvedAmbientSource>();

        var resolved = new List<ResolvedAmbientSource>(actors.Count);
        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i];
            var bindings = catalog.TryGetSpawnedSounds(actor.Tag, actor.ClassName);
            var seenSpecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < bindings.Count; j++)
            {
                var binding = bindings[j];
                if (binding.SoundNames.Count == 0 || !seenSpecs.Add(binding.SpecName))
                    continue;
                resolved.Add(new ResolvedAmbientSource(actor, binding));
            }
        }
        return resolved;
    }

    public static IReadOnlyList<(ResolvedAmbientSource Source, float DistanceMeters)> SelectNearestAmbientSources(
        IReadOnlyList<ResolvedAmbientSource> sources, Vector3 listenerPosition, int maxVoices = 6)
    {
        if (sources.Count == 0 || maxVoices <= 0)
            return Array.Empty<(ResolvedAmbientSource, float)>();

        var inRange = new List<(ResolvedAmbientSource Source, float Distance)>();
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            float outer = source.Binding.OuterRadiusMeters;
            if (!float.IsFinite(outer) || outer <= 0f)
                continue;
            float dist = Vector3.Distance(listenerPosition, source.Actor.Position);
            if (dist < outer)
                inRange.Add((source, dist));
        }
        if (inRange.Count <= 1)
            return inRange;

        inRange.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        // First pick the closest emitter per distinct SpecName so a cluster of identical props
        // cannot starve a nearby distinct emitter (e.g. bubbling water tubes).
        var selected = new List<(ResolvedAmbientSource Source, float Distance)>(Math.Min(maxVoices, inRange.Count));
        var chosenIndices = new HashSet<int>();
        var seenSpecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < inRange.Count && selected.Count < maxVoices; i++)
        {
            if (seenSpecs.Add(inRange[i].Source.Binding.SpecName))
            {
                selected.Add(inRange[i]);
                chosenIndices.Add(i);
            }
        }
        for (int i = 0; i < inRange.Count && selected.Count < maxVoices; i++)
        {
            if (chosenIndices.Add(i))
                selected.Add(inRange[i]);
        }
        return selected;
    }

    public static float ComputeAmbientLinearGain(SoundEffectBinding binding, float distanceMeters)
    {
        float vol = float.IsFinite(binding.Volume) ? Math.Clamp(binding.Volume, 0f, 1f) : 0f;
        if (vol <= 0.0001f) return 0f;
        float outer = binding.OuterRadiusMeters;
        if (!float.IsFinite(outer) || outer <= 0f) return vol;
        if (distanceMeters >= outer) return 0f;
        float inner = float.IsFinite(binding.InnerRadiusMeters) ? Math.Clamp(binding.InnerRadiusMeters, 0f, outer) : 0f;
        if (distanceMeters <= inner) return vol;
        return vol * ((outer - distanceMeters) / (outer - inner));
    }

    public static float ComputePeriodicDelay(EffectScalarRange range, string specName, int step)
    {
        float min = MathF.Max(0.25f, range.Min);
        float max = MathF.Max(min, range.Max);
        if (max - min <= 1e-4f) return min;
        uint hash = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(specName);
        hash = unchecked(hash * 2654435761u + (uint)step * 2246822519u);
        return min + (max - min) * ((hash & 0xFFFFu) / 65535f);
    }
}
