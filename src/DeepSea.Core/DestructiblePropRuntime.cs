using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>Tracks placed props that react to combat impacts or script destruction.</summary>
public sealed class DestructiblePropRuntime
{
    private sealed class PropState(LevelDestructible data)
    {
        public LevelDestructible Data { get; } = data;
        public bool Destroyed { get; set; }
        public bool Notified { get; set; }
    }

    private readonly PropState[] _props;

    public DestructiblePropRuntime(IEnumerable<LevelDestructible> props) =>
        _props = props.Select(prop => new PropState(prop)).ToArray();

    public IEnumerable<(LevelDestructible Data, bool Destroyed)> States =>
        _props.Select(prop => (prop.Data, prop.Destroyed));

    public LevelDestructible? TryDamage(
        Func<LevelDestructible, float> distanceToImpact, bool isShock, bool isMelee,
        Action<int> hideDestroyedProp, WorldEffectsDirector effects, LevelScriptRuntime scripts)
    {
        PropState? best = null;
        float bestDistance = isMelee ? 2.8f : (isShock ? 2.2f : 1.8f);
        foreach (var prop in _props)
        {
            if (prop.Destroyed) continue;
            float distance = distanceToImpact(prop.Data);
            if (distance < bestDistance)
            {
                best = prop;
                bestDistance = distance;
            }
        }
        if (best is null) return null;

        var data = best.Data;
        if (data.DestroysOnDamage)
        {
            best.Destroyed = true;
            hideDestroyedProp(data.ActorExportRef);
        }

        if (!string.IsNullOrWhiteSpace(data.EffectTag))
        {
            effects.HandleWorldAction(new WorldActionRequest(
                scripts.TimeSeconds, 0, 0, "ActionPlayEffect",
                new Dictionary<string, object?> { ["EffectTag"] = data.EffectTag, ["ActorLabel"] = data.Label },
                new[] { data.ActorExportRef }));
        }

        if (data.NotifiesScriptingOnDamage && !best.Notified)
        {
            best.Notified = true;
            string reason = !string.IsNullOrWhiteSpace(data.NotifyReason)
                ? data.NotifyReason
                : (isShock ? "Shocked" : "Damaged");
            var fields = new Dictionary<string, object?>
            {
                ["RA"] = data.Label,
                ["Reason"] = reason,
                ["Instigator"] = "Player"
            };
            scripts.PublishMessage("MessageRAReacted", data.Label, data.ActorExportRef, fields);
            scripts.Advance(0);
        }

        return data;
    }

    public void MarkDestroyed(ActorStateTarget target)
    {
        foreach (var prop in _props)
        {
            bool matches = !string.IsNullOrWhiteSpace(target.Label)
                ? MatchesLabel(prop.Data, target.Label)
                : prop.Data.ActorExportRef == target.ActorRef;
            if (matches)
                prop.Destroyed = true;
        }
    }

    public (LevelDestructible Data, bool Destroyed)? FindPlaytestTarget(string label)
    {
        PropState? firstMatch = null;
        foreach (var prop in _props)
        {
            if (!MatchesLabel(prop.Data, label)) continue;
            if (!prop.Destroyed)
                return (prop.Data, false);
            firstMatch ??= prop;
        }

        return firstMatch is null ? null : (firstMatch.Data, true);
    }

    private static bool MatchesLabel(LevelDestructible data, string label) =>
        data.Label.Equals(label, StringComparison.OrdinalIgnoreCase) ||
        data.ActorName.Equals(label, StringComparison.OrdinalIgnoreCase);
}
