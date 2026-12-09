using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>Resolves placed actors and runtime-spawned nodes in one loaded scene.</summary>
internal sealed class ActorNodeLookup(
    IReadOnlyDictionary<string, List<int>> placedRefsByLabel,
    Dictionary<int, List<Node3D>> nodesByRef)
{
    private readonly Dictionary<string, List<Node3D>> _dynamicNodesByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _dynamicRefsByLabel = new(StringComparer.OrdinalIgnoreCase);
    private int _nextDynamicRef = -100;

    public int AllocateDynamicRef() => --_nextDynamicRef;

    public int RegisterDynamicNode(string label, Node3D node, int? explicitRef = null)
    {
        int actorRef = explicitRef ?? AllocateDynamicRef();
        nodesByRef[actorRef] = [node];
        RegisterDynamicAlias(label, node, actorRef);
        return actorRef;
    }

    public void RegisterDynamicAlias(string? label, Node3D node, int actorRef)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        if (!_dynamicNodesByLabel.TryGetValue(label, out var nodes))
            _dynamicNodesByLabel[label] = nodes = new List<Node3D>(2);
        if (!nodes.Contains(node)) nodes.Add(node);

        if (!_dynamicRefsByLabel.TryGetValue(label, out var refs))
            _dynamicRefsByLabel[label] = refs = new List<int>(2);
        if (!refs.Contains(actorRef)) refs.Add(actorRef);
    }

    public IReadOnlyList<int> ResolveActorsByLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return Array.Empty<int>();
        var placed = placedRefsByLabel.GetValueOrDefault(label);
        var dynamic = _dynamicRefsByLabel.GetValueOrDefault(label);
        if (placed is null) return dynamic is null ? Array.Empty<int>() : dynamic;
        if (dynamic is null) return placed;
        return placed.Concat(dynamic).Distinct().ToArray();
    }

    public Node3D? FindNode(int actorRef) =>
        nodesByRef.GetValueOrDefault(actorRef)?.FirstOrDefault(GodotObject.IsInstanceValid);

    public Node3D? FindDynamicNode(string label) =>
        _dynamicNodesByLabel.GetValueOrDefault(label)?.FirstOrDefault(GodotObject.IsInstanceValid);

    public IReadOnlyList<Node3D>? FindDynamicNodes(string label) =>
        _dynamicNodesByLabel.GetValueOrDefault(label);

    public Node3D? FindPlacedNode(string label) =>
        EnumeratePlacedNodes(label).FirstOrDefault(GodotObject.IsInstanceValid);

    public IEnumerable<Node3D> ResolveTargetNodes(
        ActorStateTarget target, Func<string, IEnumerable<Node3D>> findSetpieceRoots)
    {
        var seen = new HashSet<Node3D>();
        foreach (var node in EnumerateTargetNodes(target, findSetpieceRoots))
            if (GodotObject.IsInstanceValid(node) && seen.Add(node))
                yield return node;
    }

    private IEnumerable<Node3D> EnumerateTargetNodes(
        ActorStateTarget target, Func<string, IEnumerable<Node3D>> findSetpieceRoots)
    {
        if (target.ActorRef is int actorRef && nodesByRef.TryGetValue(actorRef, out var directNodes))
            foreach (var node in directNodes)
                yield return node;

        if (string.IsNullOrWhiteSpace(target.Label)) yield break;

        if (_dynamicNodesByLabel.TryGetValue(target.Label, out var dynamicNodes))
            foreach (var node in dynamicNodes)
                yield return node;

        foreach (var node in findSetpieceRoots(target.Label))
            yield return node;

        foreach (var node in EnumeratePlacedNodes(target.Label))
            yield return node;
    }

    private IEnumerable<Node3D> EnumeratePlacedNodes(string label)
    {
        if (!placedRefsByLabel.TryGetValue(label, out var refs)) yield break;
        foreach (int actorRef in refs)
            if (nodesByRef.TryGetValue(actorRef, out var nodes))
                foreach (var node in nodes)
                    yield return node;
    }
}
