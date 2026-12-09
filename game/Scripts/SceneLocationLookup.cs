using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Resolves scene locations for scripted movement, spawns and effects.</summary>
internal sealed class SceneLocationLookup
{
    private readonly Dictionary<string, (Vector3 Position, float YawRadians)> _markers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _markerKeysByRef = new();
    private readonly BsmLevelData _level;
    private readonly ActorNodeLookup _actors;
    private readonly Func<string, (Vector3 Position, Node3D Root)?> _findDoorByLabel;
    private readonly Func<int, (Vector3 Position, Node3D Root)?> _findDoorByRef;
    private readonly Func<int, Node3D?> _findSetpieceByRef;
    private readonly Func<string, Node3D?> _findSetpieceByLabel;

    public SceneLocationLookup(
        BsmLevelData level,
        ActorNodeLookup actors,
        Func<string, (Vector3 Position, Node3D Root)?> findDoorByLabel,
        Func<int, (Vector3 Position, Node3D Root)?> findDoorByRef,
        Func<int, Node3D?> findSetpieceByRef,
        Func<string, Node3D?> findSetpieceByLabel)
    {
        _level = level;
        _actors = actors;
        _findDoorByLabel = findDoorByLabel;
        _findDoorByRef = findDoorByRef;
        _findSetpieceByRef = findSetpieceByRef;
        _findSetpieceByLabel = findSetpieceByLabel;
        foreach (var (key, marker) in level.MarkersByLabel)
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
            if (_findSetpieceByRef(actorRef) is { } spNode)
                return (spNode.GlobalPosition, spNode);
            if (_actors.FindNode(actorRef) is { } node)
                return (node.GlobalPosition, node);
            if (resolveMarkerByRef && _markerKeysByRef.TryGetValue(actorRef, out var key))
                return (_markers[key].Position, null);
        }

        if (!string.IsNullOrWhiteSpace(actorLabel))
        {
            if (_findSetpieceByLabel(actorLabel) is { } spByLabel)
                return (spByLabel.GlobalPosition, spByLabel);
            if (_actors.FindDynamicNode(actorLabel) is { } dynamicNode)
                return (dynamicNode.GlobalPosition, dynamicNode);
            if (_findDoorByLabel(actorLabel) is { } door)
                return (door.Position, door.Root);
            if (_level.ActorsByLabel.TryGetValue(actorLabel, out var refs))
            {
                foreach (int r in refs)
                {
                    if (_findSetpieceByRef(r) is { } spByRef)
                        return (spByRef.GlobalPosition, spByRef);
                    if (_actors.FindNode(r) is { } placedNode)
                        return (placedNode.GlobalPosition, placedNode);
                }
            }
            if (TryGetMarker(actorLabel, out var marker))
                return (marker.Position, null);
            foreach (var sk in _level.PlacedSkeletalInstances)
            {
                if ((string.Equals(sk.Tag, actorLabel, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(sk.AttachTag, actorLabel, StringComparison.OrdinalIgnoreCase)) &&
                    _findSetpieceByRef(sk.ActorExportRef) is { } spByTag)
                {
                    return (spByTag.GlobalPosition, spByTag);
                }
            }
            foreach (var inst in _level.Instances)
            {
                if ((string.Equals(inst.Tag, actorLabel, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(inst.AttachTag, actorLabel, StringComparison.OrdinalIgnoreCase)) &&
                    _actors.FindNode(inst.ActorExportRef) is { } taggedNode)
                {
                    return (taggedNode.GlobalPosition, taggedNode);
                }
            }
        }
        return (null, null);
    }
}
