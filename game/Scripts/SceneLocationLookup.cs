using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Resolves scene locations for scripted movement, spawns and effects.</summary>
internal sealed class SceneLocationLookup
{
    private readonly Dictionary<string, (Vector3 Position, float YawRadians)> _markers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _markerKeysByRef = new();
    private readonly ActorNodeLookup _actors;
    private readonly Func<string, (Vector3 Position, Node3D Root)?> _findDoorByLabel;
    private readonly Func<int, (Vector3 Position, Node3D Root)?> _findDoorByRef;

    public SceneLocationLookup(
        IReadOnlyDictionary<string, LevelActorMarker> markers,
        ActorNodeLookup actors,
        Func<string, (Vector3 Position, Node3D Root)?> findDoorByLabel,
        Func<int, (Vector3 Position, Node3D Root)?> findDoorByRef)
    {
        _actors = actors;
        _findDoorByLabel = findDoorByLabel;
        _findDoorByRef = findDoorByRef;
        foreach (var (key, marker) in markers)
        {
            var position = marker.Position;
            SetMarker(key, new Vector3(position.X, position.Y, position.Z), marker.YawRadians);
            _markerKeysByRef.TryAdd(marker.ActorExportRef, key);
        }
    }

    public void SetMarker(string label, Vector3 position, float yawRadians) =>
        _markers[label] = (position, yawRadians);

    public void OffsetMarker(string label, Vector3 delta)
    {
        if (_markers.TryGetValue(label, out var marker))
            _markers[label] = (marker.Position + delta, marker.YawRadians);
    }

    public bool TryGetMarker(string label, out (Vector3 Position, float YawRadians) marker) =>
        _markers.TryGetValue(label, out marker);

    public (Vector3 Position, float YawRadians) ResolveMarkerTransform(string? label, Vector3 fallback)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            if (TryGetMarker(label, out var marker))
                return marker;
            if (_actors.FindDynamicNode(label) is { } dynamicNode)
                return (dynamicNode.GlobalPosition, dynamicNode.GlobalRotation.Y);
            if (_findDoorByLabel(label) is { } door)
                return (door.Position, door.Root.GlobalRotation.Y);
            if (_actors.FindPlacedNode(label) is { } placedNode)
                return (placedNode.GlobalPosition, placedNode.GlobalRotation.Y);
        }
        return (fallback, 0f);
    }

    public (Vector3? Position, Node3D? Parent) ResolveEffectLocation(
        int actorRef, string actorLabel, Vector3 playerPosition, Node3D? playerHead, bool resolveMarkerByRef)
    {
        if (actorLabel.Equals("Player", StringComparison.OrdinalIgnoreCase) ||
            actorLabel.Equals("PlayerHead", StringComparison.OrdinalIgnoreCase))
            return (playerHead?.GlobalPosition ?? playerPosition + new Vector3(0f, 1.3f, 0f), playerHead);

        if (actorRef != 0)
        {
            if (_findDoorByRef(actorRef) is { } door)
                return (door.Position, door.Root);
            if (_actors.FindNode(actorRef) is { } node)
                return (node.GlobalPosition, node);
            if (resolveMarkerByRef && _markerKeysByRef.TryGetValue(actorRef, out var key))
                return (_markers[key].Position, null);
        }

        if (!string.IsNullOrWhiteSpace(actorLabel))
        {
            if (_actors.FindDynamicNode(actorLabel) is { } dynamicNode)
                return (dynamicNode.GlobalPosition, dynamicNode);
            if (TryGetMarker(actorLabel, out var marker))
                return (marker.Position, null);
            if (_findDoorByLabel(actorLabel) is { } door)
                return (door.Position, door.Root);
            if (_actors.FindPlacedNode(actorLabel) is { } placedNode)
                return (placedNode.GlobalPosition, placedNode);
        }
        return (null, null);
    }
}
