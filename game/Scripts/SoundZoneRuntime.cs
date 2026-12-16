using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Selects the nearest containing SoundMarker cylinder for the player's position.</summary>
internal sealed class SoundZoneRuntime(IReadOnlyList<LevelSoundZone> zones, AudioManager audio)
{
    private int _activeZoneRef;

    public string ActiveLabel { get; private set; } = "";
    public int ActiveZoneRef => _activeZoneRef;

    public void Update(Vector3 playerPosition, Vector3? playerCollisionCenter = null)
    {
        var feet = new System.Numerics.Vector3(playerPosition.X, playerPosition.Y, playerPosition.Z);
        System.Numerics.Vector3? center = playerCollisionCenter is Vector3 c
            ? new System.Numerics.Vector3(c.X, c.Y, c.Z)
            : null;
        var nearest = SoundZoneGeometry.FindNearestContainingZone(zones, feet, center);
        if (nearest is not null && nearest.ActorExportRef != _activeZoneRef)
        {
            _activeZoneRef = nearest.ActorExportRef;
            ActiveLabel = nearest.Label;
            audio.EnterSoundZone(nearest.Schema1, nearest.Schema2);
        }
    }
}
