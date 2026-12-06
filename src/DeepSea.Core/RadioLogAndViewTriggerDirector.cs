using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record RadioLogPlaybackRequest(string EffectTag, string SpeakerName, string FriendlyTitle, string ClassName);

public sealed record ViewTriggerSnapshotEntry(int ActorExportRef, bool Enabled, bool Fired, float DwellSeconds)
{
    public ViewTriggerDefinitionSnapshot? Definition { get; init; }
}

public sealed record ViewTriggerDefinitionSnapshot(string ActorName, string Label,
    float PositionX, float PositionY, float PositionZ, float MinimumDistanceMeters,
    float ViewBoundsPercentage, float ViewTimeSeconds, bool TriggerWhenNotSeen, bool InitiallyEnabled)
{
    internal static ViewTriggerDefinitionSnapshot FromTrigger(LevelViewTrigger trigger) => new(
        trigger.ActorName, trigger.Label, trigger.PositionMeters.X, trigger.PositionMeters.Y, trigger.PositionMeters.Z,
        trigger.MinimumDistanceMeters, trigger.ViewBoundsPercentage, trigger.ViewTimeSeconds, trigger.TriggerWhenNotSeen,
        trigger.InitiallyEnabled);

    internal LevelViewTrigger ToTrigger(int actorExportRef) => new(
        actorExportRef, ActorName, Label, new Vector3(PositionX, PositionY, PositionZ), MinimumDistanceMeters,
        ViewBoundsPercentage, ViewTimeSeconds, TriggerWhenNotSeen, InitiallyEnabled);
}

public sealed record RadioLogAndViewTriggerSnapshot(
    string? ActiveRadioLogClass, IReadOnlyList<ViewTriggerSnapshotEntry> ViewTriggers);

/// <summary>Dispatches story log playback and evaluates placed view triggers for a level.</summary>
public sealed class RadioLogAndViewTriggerDirector
{
    private sealed class ViewTrigger(LevelViewTrigger definition, float coneHalfAngle)
    {
        public LevelViewTrigger Definition { get; set; } = definition;
        public float ViewDotThreshold { get; } =
            MathF.Cos(MathF.Atan2(MathF.Sin(coneHalfAngle) * Math.Max(0f, definition.ViewBoundsPercentage),
                Math.Max(0f, MathF.Cos(coneHalfAngle))));
        public bool Enabled { get; set; } = definition.InitiallyEnabled;
        public bool Fired { get; set; }
        public float DwellSeconds { get; set; }
    }

    private readonly Dictionary<string, RadioLogDefinition> _radioLogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, ViewTrigger> _viewTriggers = [];
    private readonly LevelViewTrigger[] _placedViewTriggers;
    private readonly float _coneHalfAngle;
    private RadioLogDefinition? _activeRadioLog;

    public RadioLogAndViewTriggerDirector(IEnumerable<RadioLogDefinition> radioLogs,
        IEnumerable<LevelViewTrigger> viewTriggers, float viewConeDegrees = 90f)
    {
        if (!float.IsFinite(viewConeDegrees) || viewConeDegrees <= 0f || viewConeDegrees > 180f)
            throw new ArgumentOutOfRangeException(nameof(viewConeDegrees));

        foreach (RadioLogDefinition log in radioLogs)
        {
            _radioLogs.TryAdd(log.ClassName, log);
            _radioLogs.TryAdd(log.FullName, log);
        }

        _coneHalfAngle = viewConeDegrees * MathF.PI / 360f;
        _placedViewTriggers = viewTriggers.ToArray();
        foreach (var definition in _placedViewTriggers)
            _viewTriggers.Add(definition.ActorExportRef, new ViewTrigger(definition, _coneHalfAngle));
    }

    public event Action<RadioLogPlaybackRequest>? RadioLogStarted;
    public event Action<LevelViewTrigger>? ViewTriggerFired;
    public event Action<bool>? HudHiddenChanged;

    public RadioLogPlaybackRequest? ActiveRadioLog { get; private set; }
    public bool IsHudHidden { get; private set; }
    public bool IsRadioPortraitSuppressed => IsHudHidden;
    public bool IsActiveRadioPortraitVisible => ActiveRadioLog is not null && !IsHudHidden;

    public void SetHudHidden(bool hidden)
    {
        if (IsHudHidden == hidden)
            return;

        IsHudHidden = hidden;
        HudHiddenChanged?.Invoke(hidden);
    }

    /// <summary>Registers a view trigger spawned by the host, using a unique actor reference.</summary>
    public bool RegisterViewTrigger(LevelViewTrigger definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return _viewTriggers.TryAdd(definition.ActorExportRef, new ViewTrigger(definition, _coneHalfAngle));
    }

    /// <summary>Consumes a log grant and starts playback when the class is marked for autoplay.</summary>
    public bool TryGiveRadioLog(string className)
    {
        if (!_radioLogs.TryGetValue(className, out var log))
            return false;

        if (log.AutoPlayWhenReceived)
            StartPlayback(log);
        return true;
    }

    /// <summary>Starts playback of a known log, including one selected manually.</summary>
    public bool StartRadioLog(string className)
    {
        if (!_radioLogs.TryGetValue(className, out var log))
            return false;

        StartPlayback(log);
        return true;
    }

    private void StartPlayback(RadioLogDefinition log)
    {
        _activeRadioLog = log;
        var request = new RadioLogPlaybackRequest(log.EffectTag, log.SpeakerName, log.FriendlyTitle, log.ClassName);
        ActiveRadioLog = request;
        RadioLogStarted?.Invoke(request);
    }

    public void CompleteActiveRadioLog()
    {
        _activeRadioLog = null;
        ActiveRadioLog = null;
    }

    /// <summary>A named wait follows the active log by class or effect tag. An unnamed wait follows any playback.</summary>
    public bool IsQuestLogFinished(string? classNameOrEffectTag = null) => _activeRadioLog is not { } log ||
        (!string.IsNullOrWhiteSpace(classNameOrEffectTag) && !Matches(classNameOrEffectTag, "None") &&
            !Matches(classNameOrEffectTag, log.ClassName) && !Matches(classNameOrEffectTag, log.FullName) &&
            !Matches(classNameOrEffectTag, log.EffectTag));

    /// <summary>Handles story log grants and script changes to view triggers.</summary>
    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionGiveItemsToPlayer":
                return ScriptActionArgs.Text(args, "ItemClass_Name", "ItemClass", "InventoryClass_Name",
                    "InventoryClass", "Item") is { } itemClass && TryGiveRadioLog(itemClass);

            case "ActionSetActorLabel":
                if (ScriptActionArgs.Text(args, "NewLabel") is not { } label)
                    return false;

                var relabeled = ResolveViewTriggers(request);
                foreach (ViewTrigger trigger in relabeled)
                    trigger.Definition = trigger.Definition with { Label = label };
                return relabeled.Length > 0;

            case "ActionSetProperty":
                string? property = ScriptActionArgs.Text(args, "Property", "PropertyName");
                object? value = args.GetValueOrDefault("NewValue") ?? args.GetValueOrDefault("Value");
                if (Matches(property, "enabled") && ScriptActionArgs.Boolean(value) is bool enabled)
                {
                    var targets = ResolveViewTriggers(request);
                    foreach (ViewTrigger trigger in targets)
                        SetEnabled(trigger, enabled);
                    return targets.Length > 0;
                }
                if (Matches(property, "MinimumDistance") && ScriptActionArgs.TryNumber(value, out double distance) &&
                    distance * UnrealCoords.UnitToMeters is >= 0 and <= float.MaxValue)
                {
                    var targets = ResolveViewTriggers(request);
                    float distanceMeters = (float)(distance * UnrealCoords.UnitToMeters);
                    foreach (ViewTrigger trigger in targets)
                        trigger.Definition = trigger.Definition with { MinimumDistanceMeters = distanceMeters };
                    return targets.Length > 0;
                }
                return false;

            default:
                return false;
        }
    }

    private ViewTrigger[] ResolveViewTriggers(WorldActionRequest request)
    {
        var referenced = request.TargetActorRefs.Distinct()
            .Select(reference => _viewTriggers.GetValueOrDefault(reference)).OfType<ViewTrigger>().ToArray();
        if (referenced.Length > 0)
            return referenced;

        string? label = ScriptActionArgs.Text(request.Args, "Object", "Target", "TargetLabel", "Actor", "ActorLabel");
        return label is null ? [] : _viewTriggers.Values.Where(trigger => Matches(label, trigger.Definition.Label)).ToArray();
    }

    public bool IsWorldActionComplete(WorldActionRequest request) =>
        request.ActionClass == "ActionWaitForQuestLogToFinish" &&
        IsQuestLogFinished(ScriptActionArgs.Text(request.Args, "QuestLog_Name", "QuestLog", "EffectTag"));

    /// <summary>Changes every view trigger with the given label. A fired trigger remains spent.</summary>
    public bool SetTriggerEnabled(string label, bool enabled)
    {
        bool handled = false;
        foreach (ViewTrigger trigger in _viewTriggers.Values)
        {
            if (!Matches(label, trigger.Definition.Label))
                continue;

            SetEnabled(trigger, enabled);
            handled = true;
        }
        return handled;
    }

    private static void SetEnabled(ViewTrigger trigger, bool enabled)
    {
        trigger.Enabled = enabled;
        if (!enabled)
            trigger.DwellSeconds = 0f;
    }

    /// <summary>
    /// Advances continuous visibility or occlusion time within the trigger's required range.
    /// ViewBoundsPercentage scales the radius of the projected circular view bounds.
    /// </summary>
    public void UpdateViewTriggers(float dt, Vector3 playerPos, Vector3 camForward,
        Func<Vector3, bool>? hasLineOfSight = null)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));

        float forwardLength = camForward.Length();
        if (!float.IsFinite(forwardLength) || forwardLength <= 0f)
            return;

        var forward = camForward / forwardLength;
        List<LevelViewTrigger>? fired = null;
        foreach (ViewTrigger trigger in _viewTriggers.Values)
        {
            if (!trigger.Enabled || trigger.Fired)
                continue;

            var definition = trigger.Definition;
            var offset = definition.PositionMeters - playerPos;
            float distance = offset.Length();
            if (!float.IsFinite(distance) ||
                (definition.MinimumDistanceMeters > 0f && distance > definition.MinimumDistanceMeters))
            {
                trigger.DwellSeconds = 0f;
                continue;
            }

            bool inCone = distance == 0f || Vector3.Dot(forward, offset / distance) >= trigger.ViewDotThreshold;
            bool visible = inCone && (hasLineOfSight?.Invoke(definition.PositionMeters) ?? true);
            if (visible == definition.TriggerWhenNotSeen)
            {
                trigger.DwellSeconds = 0f;
                continue;
            }

            trigger.DwellSeconds += dt;
            if (trigger.DwellSeconds < definition.ViewTimeSeconds)
                continue;

            trigger.Fired = true;
            trigger.DwellSeconds = 0f;
            (fired ??= []).Add(definition);
        }

        // A host may register a new trigger while handling a fired event.
        if (fired is not null)
            foreach (var definition in fired)
                ViewTriggerFired?.Invoke(definition);
    }

    public RadioLogAndViewTriggerSnapshot CaptureSnapshot() => new(
        _activeRadioLog?.FullName,
        Array.AsReadOnly(_viewTriggers.Values.Select(trigger => new ViewTriggerSnapshotEntry(
            trigger.Definition.ActorExportRef, trigger.Enabled, trigger.Fired, trigger.DwellSeconds)
        {
            Definition = ViewTriggerDefinitionSnapshot.FromTrigger(trigger.Definition)
        }).ToArray()));

    /// <summary>Resumes the active playback through the host and restores trigger state without firing triggers.</summary>
    public void RestoreSnapshot(RadioLogAndViewTriggerSnapshot snapshot)
    {
        _viewTriggers.Clear();
        foreach (var definition in _placedViewTriggers)
            RegisterViewTrigger(definition);

        foreach (ViewTriggerSnapshotEntry entry in snapshot.ViewTriggers)
        {
            if (entry.Definition is { } definition)
                _viewTriggers[entry.ActorExportRef] = new ViewTrigger(definition.ToTrigger(entry.ActorExportRef), _coneHalfAngle);

            if (!_viewTriggers.TryGetValue(entry.ActorExportRef, out var trigger))
                continue;

            trigger.Enabled = entry.Enabled;
            trigger.Fired = entry.Fired;
            if (entry.Enabled && !entry.Fired && float.IsFinite(entry.DwellSeconds))
                trigger.DwellSeconds = Math.Max(0f, entry.DwellSeconds);
        }

        CompleteActiveRadioLog();
        if (snapshot.ActiveRadioLogClass is { } activeClass)
            StartRadioLog(activeClass);
    }

    private static bool Matches(string? left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
