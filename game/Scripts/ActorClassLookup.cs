using DeepSea.Packages;

namespace DeepSea.Game;

/// <summary>Tracks placed, Alive/Spawned, and dynamic actor classes for SourceClass effect filtering.</summary>
internal sealed class ActorClassLookup
{
    private readonly UnrealPackage _package;
    private readonly Dictionary<int, string> _byRef = new();
    private readonly Dictionary<string, List<string>> _byLabel = new(StringComparer.OrdinalIgnoreCase);

    public ActorClassLookup(BsmLevelData level, EffectsCatalog catalog)
    {
        _package = level.Package;
        foreach (var (label, refs) in level.ActorsByLabel)
            foreach (int actorRef in refs)
                if (_package.GetExport(actorRef) is { } export && _package.GetClassName(export) is { Length: > 0 } cls)
                    RegisterActor(actorRef, label, cls);

        foreach (var b in catalog.AliveVisualSpawnBindings) RegisterLabel(b.SpawnedLabel, b.EffectClassName);
        foreach (var b in catalog.SpawnedVisualSpawnBindings) RegisterLabel(b.SpawnedLabel, b.EffectClassName);
    }

    public void RegisterActor(int actorRef, string? label, string? className, params string[] fallbackAncestors)
    {
        string? normalized = Normalize(className);
        if (actorRef != 0 && normalized is not null) _byRef[actorRef] = normalized;
        RegisterLabel(label, normalized, fallbackAncestors);
    }

    public void RegisterLabel(string? label, string? className, params string[] fallbackAncestors)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        string key = label.Trim();
        AddClass(key, Normalize(className));
        foreach (string ancestor in fallbackAncestors) AddClass(key, Normalize(ancestor));
    }

    public IReadOnlyList<string> Resolve(int actorRef, string actorLabel)
    {
        if (actorRef != 0)
        {
            if (_byRef.TryGetValue(actorRef, out var refClass)) return [refClass];
            if (actorRef > 0 && _package.GetExport(actorRef) is { } exp && _package.GetClassName(exp) is { Length: > 0 } cls)
                return [_byRef[actorRef] = cls];
        }
        return !string.IsNullOrWhiteSpace(actorLabel) && _byLabel.TryGetValue(actorLabel.Trim(), out var list)
            ? list : Array.Empty<string>();
    }

    private void AddClass(string label, string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return;
        if (!_byLabel.TryGetValue(label, out var list)) _byLabel[label] = list = new List<string>(2);
        if (!list.Contains(className, StringComparer.OrdinalIgnoreCase)) list.Add(className);
    }

    private static string? Normalize(string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return null;
        string trimmed = className.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
        int dot = trimmed.LastIndexOf('.');
        return dot >= 0 && dot + 1 < trimmed.Length ? trimmed[(dot + 1)..] : trimmed;
    }
}
