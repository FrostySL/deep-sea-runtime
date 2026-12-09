using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Selects the nearest containing sound zone for the player's position.</summary>
internal sealed class SoundZoneRuntime(IReadOnlyList<LevelSoundZone> zones, AudioManager audio)
{
    public string ActiveLabel { get; private set; } = "";

    public void Update(Vector3 playerPosition)
    {
        LevelSoundZone? nearest = null;
        float nearestDistanceSquared = float.PositiveInfinity;
        foreach (var zone in zones)
        {
            var center = new Vector3(zone.Position.X, zone.Position.Y, zone.Position.Z);
            float distanceSquared = playerPosition.DistanceSquaredTo(center);
            if (distanceSquared <= zone.RadiusMeters * zone.RadiusMeters && distanceSquared < nearestDistanceSquared)
            {
                nearestDistanceSquared = distanceSquared;
                nearest = zone;
            }
        }
        if (nearest is not null && !string.Equals(ActiveLabel, nearest.Label, StringComparison.OrdinalIgnoreCase))
        {
            ActiveLabel = nearest.Label;
            audio.EnterSoundZone(nearest.Schema1, nearest.Schema2);
        }
    }
}
