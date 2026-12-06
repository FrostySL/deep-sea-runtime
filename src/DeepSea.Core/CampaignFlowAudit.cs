using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ScriptFlowTrace(
    IReadOnlyList<ExtractedScript> EntryScripts,
    IReadOnlyList<ExtractedScript> ReachableScripts,
    IReadOnlyList<ExtractedActionNode> ReachableActions,
    IReadOnlyList<ExtractedActionNode> UnimplementedActions);

/// <summary>Inspects statically visible script paths and runtime action coverage.</summary>
public sealed class CampaignFlowAudit
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private static readonly string[] ListenerClasses =
    [
        "MessageTriggerVolumeEnter", "MessageRAReacted", "MessageReactiveActorAcquiredState",
        "MessageReceivedInventory", "MessagePawnDied"
    ];

    private static readonly HashSet<string> ChildArrays = new(NameComparer)
    {
        "Actions", "trueActions", "elseActions", "testsOr", "testsAnd",
        "loopActions", "forActions", "subActions", "onSuccess", "onFailure", "entries"
    };

    private static readonly string[] ScriptTargetKeys = ["targetScript", "ScriptLabel"];

    private readonly IReadOnlyList<ExtractedScript> _scripts;
    private readonly Dictionary<int, ExtractedScript> _scriptsByRef;
    private readonly Dictionary<string, ExtractedScript> _scriptsByLabel = new(NameComparer);
    private readonly Dictionary<int, ExtractedActionNode> _nodes;

    /// <summary>Counts script definitions by message class, including initially disabled scripts.</summary>
    public IReadOnlyDictionary<string, int> ListenerCounts { get; }

    public CampaignFlowAudit(ScriptGraphData graph)
    {
        _scripts = graph.Scripts;
        _scriptsByRef = graph.Scripts.ToDictionary(script => script.ExportRef);
        _nodes = graph.Nodes.ToDictionary(node => node.ExportRef);
        foreach (var script in graph.Scripts)
            _scriptsByLabel[script.Label] = script;

        ListenerCounts = ListenerClasses.ToDictionary(
            messageClass => messageClass,
            messageClass => _scripts.Count(script => NameComparer.Equals(script.MessageClass, messageClass) && LevelScriptRuntime.HasNativeSubscription(script.TriggeredByLabel)),
            NameComparer);
    }

    /// <summary>
    /// Finds potential action paths from the given sender label. A trace without a message class also
    /// includes named script entry points. Traversal considers both branches and all enable states.
    /// Message filters and dynamically bound values can further constrain these paths at runtime.
    /// </summary>
    public ScriptFlowTrace Trace(string triggerLabel, string? messageClass = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(triggerLabel);
        triggerLabel = triggerLabel.Trim();
        var entries = FindListeners(triggerLabel, messageClass);
        if (messageClass is null)
            entries = entries.Concat(_scripts.Where(script => NameComparer.Equals(script.Label, triggerLabel) ||
                NameComparer.Equals(script.Name, triggerLabel)));
        var entryScripts = entries.DistinctBy(script => script.ExportRef).ToArray();
        var reachedScripts = new Dictionary<int, ExtractedScript>();
        var reachedActions = new Dictionary<int, ExtractedActionNode>();
        var visited = new HashSet<(int ScriptRef, int NodeRef)>();
        var pending = new Queue<(ExtractedScript Script, int NodeRef)>();

        void IncludeScript(ExtractedScript script)
        {
            if (reachedScripts.TryAdd(script.ExportRef, script))
                foreach (int nodeRef in script.RootActionRefs)
                    pending.Enqueue((script, nodeRef));
        }

        foreach (var script in entryScripts)
            IncludeScript(script);

        while (pending.TryDequeue(out var step))
        {
            if (!visited.Add((step.Script.ExportRef, step.NodeRef)) ||
                !_nodes.TryGetValue(step.NodeRef, out var node))
                continue;

            foreach (int child in ChildRefs(node))
                pending.Enqueue((step.Script, child));

            if (!node.ClassName.StartsWith("Action", StringComparison.OrdinalIgnoreCase))
                continue;
            reachedActions.TryAdd(node.ExportRef, node);

            if (CallsScript(node.ClassName) && ResolveScriptTarget(node.Properties) is { } childScript)
                IncludeScript(childScript);

            if (LevelScriptRuntime.GetDispatchLabel(node.ClassName, node.Properties, step.Script.Label) is { } label)
            {
                string dispatchedMessage = LevelScriptRuntime.GetDispatchMessageClass(node.ClassName, node.Properties);
                foreach (var listener in FindListeners(label, dispatchedMessage))
                    IncludeScript(listener);
            }
        }

        var actions = reachedActions.Values.ToArray();
        return new ScriptFlowTrace(entryScripts, reachedScripts.Values.ToArray(), actions,
            actions.Where(node => !LevelScriptRuntime.SupportsAction(node.ClassName)).ToArray());
    }

    private IEnumerable<ExtractedScript> FindListeners(string senderLabel, string? messageClass) =>
        _scripts.Where(script => LevelScriptRuntime.HasNativeSubscription(script.TriggeredByLabel) &&
            (messageClass is null || LevelScriptRuntime.MatchesMessageClass(script.MessageClass, messageClass)) &&
            LevelScriptRuntime.MatchesSender(script.TriggeredByLabel, senderLabel) &&
            (messageClass is not null || !LevelScriptRuntime.MatchesSender(script.TriggeredByLabel, "")));

    private static IEnumerable<int> ChildRefs(ExtractedActionNode node)
    {
        foreach (var (name, refs) in node.ChildRefArrays)
            if (ChildArrays.Contains(name))
                foreach (int child in refs)
                    yield return child;

        foreach (var (name, value) in node.Properties)
            if (value is int child && (node.Properties.ContainsKey(name + "_Name") ||
                NameComparer.Equals(name, "test") || NameComparer.Equals(name, "statement")))
                yield return child;
    }

    private static bool CallsScript(string actionClass) => actionClass is
        "ActionBlockingExecuteScript" or "ActionNonBlockingExecuteScript" or "ActionExecuteScript" or "ActionTriggerScript";

    private ExtractedScript? ResolveScriptTarget(IReadOnlyDictionary<string, object?> properties)
    {
        foreach (string key in ScriptTargetKeys)
        {
            object? value = properties.GetValueOrDefault(key);
            if (value is int reference && _scriptsByRef.TryGetValue(reference, out var referencedScript))
                return referencedScript;
            if (value is string label)
            {
                if (_scriptsByLabel.TryGetValue(label, out var byLabel))
                    return byLabel;
                if (_scripts.FirstOrDefault(script => NameComparer.Equals(script.Name, label)) is { } byName)
                    return byName;
            }
        }

        return null;
    }
}

public sealed record ScheduledTimelineEvent(double TimeSeconds, string MessageClass, string SenderLabel,
    int? SourceRef = null, IReadOnlyDictionary<string, object?>? Fields = null);

public sealed record TimelineEntry(double TimeSeconds, string ActionClass, string Summary)
{
    public string? ScriptLabel { get; init; }
    public int? ActionRef { get; init; }
}

public sealed record TimelineActorVisibilityChange(string ActorLabel, bool Hidden);

public sealed record CameraSpotlightChange(string CameraLabel, bool SpotlightOn);

public sealed record TimelineSimulationReport(
    IReadOnlyList<TimelineEntry> Entries,
    IReadOnlyList<string> MovedMovers,
    IReadOnlyList<string> PlayedAnimations,
    IReadOnlyList<string> PlayedEffects,
    IReadOnlyList<string> PlayedSounds,
    IReadOnlyList<string> SpawnedAi,
    IReadOnlyList<string> MovementGoals,
    IReadOnlyList<string> UnlockedOrOpenedDoors,
    bool FinalPlayerMovementLocked,
    int TotalDispatchedActions,
    int UnimplementedActions)
{
    public IReadOnlyList<TimelineActorVisibilityChange> HiddenOrShownActors { get; init; } = [];
    public IReadOnlyList<string> DestroyedActors { get; init; } = [];
    public IReadOnlyList<CameraSpotlightChange> CameraSpotlights { get; init; } = [];
    public IReadOnlyList<string> AppliedHandAttachments { get; init; } = [];
    public IReadOnlyList<string> ForcedPlayerMoves { get; init; } = [];
    public IReadOnlyList<string> GivenItems { get; init; } = [];
    public IReadOnlyList<string> RemovedItems { get; init; } = [];
    public IReadOnlyList<string> ConsoleCommands { get; init; } = [];
    public bool FinalLetterboxed { get; init; }
}

/// <summary>Runs a fresh, headless level timeline with simulated time and optional world messages.</summary>
public sealed class LevelTimelineSimulator(
    ScriptGraphData graph, IReadOnlyList<LevelMover> movers, EffectsCatalog effects,
    IReadOnlyDictionary<string, List<int>> actorsByLabel, string mapName)
{
    private UnrealPackage? _package;
    private ClassDefaultsReader? _classDefaults;

    /// <summary>Preserves native action bindings, message filters and class lookups for a package.</summary>
    public static LevelTimelineSimulator FromPackage(UnrealPackage package, IReadOnlyList<LevelMover> movers,
        EffectsCatalog effects, IReadOnlyDictionary<string, List<int>> actorsByLabel, ClassDefaultsReader? classDefaults = null)
        => new(LevelScriptRuntime.ReadGraph(package), movers, effects, actorsByLabel, package.PackageName)
        {
            _package = package,
            _classDefaults = classDefaults
        };

    /// <summary>
    /// Publishes startup at zero, then samples the world and delivers mover messages at step boundaries.
    /// Injected messages split steps at their exact timestamps and retain input order when tied.
    /// </summary>
    public TimelineSimulationReport Simulate(double durationSeconds, float stepSeconds = 0.1f,
        IEnumerable<ScheduledTimelineEvent>? injectedEvents = null)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        if (!float.IsFinite(stepSeconds) || stepSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(stepSeconds));

        var scheduled = (injectedEvents ?? []).OrderBy(message => message.TimeSeconds).ToArray();
        if (scheduled.Any(message => !double.IsFinite(message.TimeSeconds) || message.TimeSeconds < 0))
            throw new ArgumentOutOfRangeException(nameof(injectedEvents));

        var host = new TimelineHost(graph, movers, effects, actorsByLabel, mapName, _package, _classDefaults);
        var runtime = host.Runtime;
        host.Publish(runtime, new ScheduledTimelineEvent(0, "MessageLevelStarted", mapName));
        runtime.Advance(0);

        int eventIndex = 0;
        double time = 0;
        double stepEnd = stepSeconds;
        while (true)
        {
            host.AdvanceWorld(time);
            host.PublishMoverMessages(runtime);
            while (eventIndex < scheduled.Length && scheduled[eventIndex].TimeSeconds <= time)
            {
                host.Publish(runtime, scheduled[eventIndex++]);
                runtime.Advance(0);
            }
            if (time == durationSeconds)
                return host.CreateReport();

            if (time == stepEnd)
                stepEnd += stepSeconds;
            double nextEvent = eventIndex < scheduled.Length ? scheduled[eventIndex].TimeSeconds : double.PositiveInfinity;
            double next = Math.Min(durationSeconds, Math.Min(stepEnd, nextEvent));
            if (next <= time)
                throw new ArgumentOutOfRangeException(nameof(stepSeconds), "Step cannot advance the simulation clock.");
            runtime.Advance(next - time);
            time = next;
        }
    }

    private sealed class TimelineHost : IScriptWorldHost
    {
        private sealed record WatchedSequence(WorldActionRequest Request, long[] SequenceIds);

        private readonly Dictionary<int, LevelMover> _definitions;
        private readonly Dictionary<int, MoverState> _poses = [];
        private readonly HashSet<int> _moved = [];
        private readonly Queue<ScheduledTimelineEvent> _moverMessages = [];
        private readonly List<TimelineEntry> _entries = [];
        private readonly List<string> _animations = [];
        private readonly List<string> _effects = [];
        private readonly List<string> _sounds = [];
        private readonly List<string> _spawns = [];
        private readonly List<string> _goals = [];
        private readonly HashSet<string> _doors = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<TimelineActorVisibilityChange> _visibilityChanges = [];
        private readonly List<string> _destroyedActors = [];
        private readonly List<CameraSpotlightChange> _cameraSpotlights = [];
        private readonly List<string> _handAttachments = [];
        private readonly List<string> _forcedPlayerMoves = [];
        private readonly List<string> _givenItems = [];
        private readonly List<string> _removedItems = [];
        private readonly List<string> _consoleCommands = [];
        private readonly Dictionary<string, int> _inventory = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<int>> _actors = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, string> _labels = [];
        private readonly Dictionary<int, string> _scripts;
        private readonly UnrealPackage? _package;
        private readonly MoverControllerCore _movers;
        private readonly CutsceneDirector _cutscenes = new();
        private readonly SceneChoreographyDirector _choreography = new();
        private readonly WorldEffectsDirector _worldEffects;
        private readonly List<long> _startedSequences = [];
        private readonly Dictionary<(int ScriptRef, int ActionRef), WatchedSequence> _sequenceWaits = [];
        private WorldActionRequest? _startedEffect;
        private WorldActionRequest? _completedImmediateAction;
        private double _worldTime;
        private bool _movementDisabled;
        private int _dispatched;
        private int _unsupported;

        public LevelScriptRuntime Runtime { get; }

        public TimelineHost(ScriptGraphData graph, IReadOnlyList<LevelMover> movers, EffectsCatalog effects,
            IReadOnlyDictionary<string, List<int>> actorsByLabel, string mapName,
            UnrealPackage? package, ClassDefaultsReader? classDefaults)
        {
            Runtime = LevelScriptRuntime.FromGraph(graph, this, mapName, package, classDefaults);
            _package = package;
            _scripts = graph.Scripts.ToDictionary(script => script.ExportRef, script => script.Label);
            foreach (var (label, actors) in actorsByLabel)
            {
                if (!_actors.TryGetValue(label, out var refs))
                    _actors.Add(label, refs = []);
                refs.AddRange(actors);
                foreach (int actor in actors)
                    _labels.TryAdd(actor, label);
            }
            _definitions = movers.ToDictionary(mover => mover.ActorExportRef);
            _movers = new MoverControllerCore(movers);
            foreach (var mover in movers)
                if (_movers.TryGetState(mover.ActorExportRef, out var pose))
                    _poses.Add(mover.ActorExportRef, pose);
            _movers.MoverReachedKey += OnMoverReachedKey;

            _cutscenes.SequenceStarted += sequence =>
            {
                _startedSequences.Add(sequence.SequenceId);
                if (sequence.ClipName.Length > 0)
                    _animations.Add($"{ActorLabel(sequence.ActorLabel, sequence.ActorRef)} -> {sequence.ClipName}");
            };
            _cutscenes.HandAttachmentApplied += attachment =>
                _handAttachments.Add(attachment.AttachmentClassName);
            _choreography.ForcedPlayerMoveRequested += move =>
                _forcedPlayerMoves.Add(move.MarkerBoneName is { } bone ? $"{move.MarkerLabel} ({bone})" : move.MarkerLabel);
            _worldEffects = new WorldEffectsDirector(effects);
            _worldEffects.VisualEffectStarted += effect =>
                RecordEffect(ActorLabel(effect.ActorLabel, effect.ActorRef), effect.Tag);
            _worldEffects.SoundEffectRequested += sound =>
            {
                _sounds.Add($"{sound.Tag} -> {string.Join(", ", sound.CandidateSoundNames)}");
                RecordEffect(ActorLabel(sound.ActorLabel, sound.ActorRef), sound.Tag);
            };
        }

        public IReadOnlyList<int> ResolveActorsByLabel(string label) =>
            _actors.TryGetValue(label, out var refs) ? refs : [];

        public int GetPlayerInventoryCount(string itemClass) =>
            (int)Math.Min(int.MaxValue, InventoryKeys(itemClass).Sum(key => (long)_inventory.GetValueOrDefault(key)));

        public void OnWorldAction(WorldActionRequest request)
        {
            AdvanceWorld(request.TimeSeconds);
            _dispatched++;
            _entries.Add(new TimelineEntry(request.TimeSeconds, request.ActionClass, Summarize(request.Args))
            {
                ScriptLabel = _scripts[request.ScriptRef],
                ActionRef = request.ActionRef
            });

            var args = request.Args;
            bool waitForHandClip = request.ActionClass == "ActionPlayScriptedHandAnimation" &&
                ScriptActionArgs.Boolean(args.GetValueOrDefault("WaitForAnimationToFinish")) == true;
            bool waitForActorClip = request.ActionClass == "ActionPlayAnimation" &&
                ScriptActionArgs.Boolean(args.GetValueOrDefault("bWaitForCompletion")) == true;
            var cutsceneRequest = request;
            if (waitForHandClip && double.IsNaN(ScriptActionArgs.Number(args, double.NaN,
                "Duration", "DurationSeconds", "FadeTime", "Seconds")))
            {
                var timedArgs = new Dictionary<string, object?>(args, StringComparer.OrdinalIgnoreCase)
                {
                    ["Duration"] = 2f
                };
                cutsceneRequest = request with { Args = timedArgs };
            }
            _startedSequences.Clear();
            _cutscenes.HandleWorldAction(cutsceneRequest);
            if (_startedSequences.Count > 0 && (waitForActorClip || waitForHandClip))
                _sequenceWaits[(request.ScriptRef, request.ActionRef)] = new(request, _startedSequences.ToArray());

            bool effectHandled = _worldEffects.HandleWorldAction(request);
            if (request.ActionClass == "ActionPlayEffectAndWaitForStart" && effectHandled)
                _startedEffect = request;

            if (_movers.HandleWorldAction(request))
                ObserveMoverCommands();

            switch (request.ActionClass)
            {
                case "ActionDisablePlayerMovement":
                    _movementDisabled = ScriptActionArgs.Boolean(args.GetValueOrDefault("DisableMovement")) == true;
                    break;
                case "ActionUnlockDoor":
                case "ActionOpenDoor":
                    if (ScriptActionArgs.Text(args, "DoorLabel", "TargetLabel", "Target") is { } door)
                        _doors.Add(door);
                    else
                        foreach (int actor in request.TargetActorRefs)
                            _doors.Add(ActorLabel("", actor));
                    break;
                case "ActionHideOrShowActor":
                    // The native action hides by default. An explicit false shows the actor.
                    bool hidden = ScriptActionArgs.Boolean(args.GetValueOrDefault("HideActor")) ??
                        ScriptActionArgs.Boolean(args.GetValueOrDefault("bHide")) ??
                        ScriptActionArgs.Boolean(args.GetValueOrDefault("Hide")) ?? true;
                    foreach (string actor in TargetLabels(request))
                        _visibilityChanges.Add(new(actor, hidden));
                    break;
                case "ActionDestroyActor":
                    _destroyedActors.AddRange(TargetLabels(request));
                    break;
                case "ActionToggleSecurityCameraSpotlight":
                    bool spotlightOn = ScriptActionArgs.Boolean(args.GetValueOrDefault("SpotlightOn")) == true;
                    foreach (string camera in TargetLabels(request, ScriptActionArgs.Text(args, "CameraLabel")))
                        _cameraSpotlights.Add(new(camera, spotlightOn));
                    break;
                case "ActionSpawnAI":
                    string? spawn = ScriptActionArgs.Text(args, "SpawnLocationLabel");
                    string? ai = ScriptActionArgs.Text(args, "SpawnedAILabel", "AILabel", "AITypeToSpawn_Name");
                    if (spawn is not null && ai is not null)
                        _spawns.Add($"{spawn} -> {ai}");
                    break;
                case "ActionPostMovementGoal":
                    string? target = ScriptActionArgs.Text(args, "Target", "TargetLabel", "AILabel");
                    string? destination = ScriptActionArgs.Text(args, "DestinationLabel", "MarkerLabel");
                    if (target is not null && destination is not null)
                        _goals.Add($"{target} -> {destination}");
                    break;
                case "ActionForcePlayerMove":
                    if (_choreography.HandleWorldAction(request))
                        _completedImmediateAction = request;
                    break;
                case "ActionWaitUntilActorHasLanded":
                    _completedImmediateAction = request;
                    break;
                case "ActionGiveItemsToPlayer":
                    if (ReadInventoryClass(args, "ItemClass") is { } given)
                    {
                        _givenItems.Add(given);
                        AddInventory(given, ReadInventoryAmount(args));
                    }
                    break;
                case "ActionRemoveItemsFromPlayer":
                    if (ReadInventoryClass(args, "ItemClass") is { } removed)
                    {
                        _removedItems.Add(removed);
                        RemoveInventory(removed, ReadInventoryAmount(args));
                    }
                    break;
                case "ActionRunConsoleCommand":
                    if (ScriptActionArgs.Text(args, "Command", "ConsoleCommand", "CommandString") is { } command)
                        _consoleCommands.Add(command.Trim());
                    break;
            }
        }

        public bool IsWorldActionComplete(WorldActionRequest request)
        {
            AdvanceWorld(Runtime.TimeSeconds);
            if (request.ActionClass == "ActionPlayEffectAndWaitForStart")
                return ReferenceEquals(_startedEffect, request);
            if (request.ActionClass == "ActionCinematicFadeView" ||
                request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie")
                return _cutscenes.IsWorldActionComplete(request);
            if (request.ActionClass is "ActionForcePlayerMove" or "ActionWaitUntilActorHasLanded")
                return ReferenceEquals(_completedImmediateAction, request);
            if (request.ActionClass == "ActionStopScriptedHandAnimationSequence")
                return !_cutscenes.ActiveSequenceActors.Any(sequence => sequence.IsFirstPersonHands);
            if (request.ActionClass is not ("ActionPlayAnimation" or "ActionPlayScriptedHandAnimation"))
                return false;

            return !_sequenceWaits.TryGetValue((request.ScriptRef, request.ActionRef), out var wait) ||
                !ReferenceEquals(wait.Request, request) ||
                !_cutscenes.ActiveSequenceActors.Any(sequence => wait.SequenceIds.Contains(sequence.SequenceId));
        }

        public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass)
        {
            _unsupported++;
            _entries.Add(new TimelineEntry(_worldTime, "UnimplementedAction", actionClass)
            {
                ScriptLabel = _scripts[scriptRef],
                ActionRef = actionRef
            });
        }

        public void AdvanceWorld(double time)
        {
            float dt = (float)Math.Max(0, time - _worldTime);
            _worldTime = Math.Max(time, _worldTime);
            _cutscenes.Update(dt);
            _worldEffects.Update(dt);
            foreach (var pose in _movers.Advance(dt))
                ObservePose(pose);
        }

        private void ObserveMoverCommands()
        {
            foreach ((int actorRef, var previous) in _poses)
            {
                if (!_movers.TryGetState(actorRef, out var pose) || !pose.IsMoving ||
                    pose.TargetKeyIndex == previous.TargetKeyIndex)
                    continue;
                if (pose.TargetKeyIndex < previous.TargetKeyIndex)
                    QueueMoverMessage("MessageMoverClosing", actorRef, pose.Label, pose.TargetKeyIndex);
                _poses[actorRef] = pose;
            }
        }

        private void ObservePose(MoverState pose)
        {
            var previous = _poses[pose.ActorExportRef];
            if (pose.Position != previous.Position || pose.Rotation != previous.Rotation)
                _moved.Add(pose.ActorExportRef);
            _poses[pose.ActorExportRef] = pose;
        }

        private void OnMoverReachedKey(int actorRef, string label, int key)
        {
            var mover = _definitions[actorRef];
            var previous = _poses[actorRef];
            var offset = key > 0 && key <= mover.KeyOffsetsMeters.Count ? mover.KeyOffsetsMeters[key - 1] : default;
            var rotation = key > 0 && key <= mover.KeyRotations.Count ? mover.KeyRotations[key - 1] : default;
            ObservePose(previous with
            {
                Position = mover.BasePositionMeters + offset,
                Rotation = new UnrealRotator(unchecked(mover.BaseRotation.Pitch + rotation.Pitch),
                    unchecked(mover.BaseRotation.Yaw + rotation.Yaw), unchecked(mover.BaseRotation.Roll + rotation.Roll))
            });
            QueueMoverMessage(key == 0 ? "MessageMoverClosed" : "MessageMoverOpened", actorRef, label, key);
            QueueMoverMessage("MessageMoverReachedKey", actorRef, label, key);
        }

        private void QueueMoverMessage(string messageClass, int actorRef, string label, int key) =>
            _moverMessages.Enqueue(new(_worldTime, messageClass, label, actorRef,
                new Dictionary<string, object?> { ["KeyIndex"] = key }));

        public void PublishMoverMessages(LevelScriptRuntime runtime)
        {
            int pending = _moverMessages.Count;
            if (pending == 0) return;
            for (int i = 0; i < pending; i++)
                Publish(runtime, _moverMessages.Dequeue());
            runtime.Advance(0);
        }

        public void Publish(LevelScriptRuntime runtime, ScheduledTimelineEvent message)
        {
            var refs = ResolveActorsByLabel(message.SenderLabel);
            int? source = message.SourceRef ?? (refs.Count == 1 ? refs[0] : null);
            string details = message.Fields is null ? "" : Summarize(message.Fields);
            _entries.Add(new TimelineEntry(runtime.TimeSeconds, message.MessageClass,
                details.Length > 0 ? $"{message.SenderLabel} {details}" : message.SenderLabel));
            if (message.MessageClass.Equals("MessageReceivedInventory", StringComparison.OrdinalIgnoreCase) &&
                message.Fields is { } fields &&
                (ReadInventoryClass(fields, "ActualClass") ?? ReadInventoryClass(fields, "ItemClass")) is { } item)
                AddInventory(item, ReadInventoryAmount(fields));
            runtime.PublishMessage(message.MessageClass, message.SenderLabel, source, message.Fields);
        }

        private string? ReadInventoryClass(IReadOnlyDictionary<string, object?> args, string key)
        {
            if (ScriptActionArgs.Text(args, key, key + "_Name") is { } name)
                return name;

            var reference = (args.GetValueOrDefault(key + "Ref") ?? args.GetValueOrDefault(key)) switch
            {
                PackageObjectReference value => value,
                int index when _package is not null => new PackageObjectReference(_package, index),
                _ => default
            };
            return reference.Index != 0 && reference.Package.GetFullName(reference.Index) is { Length: > 0 } fullName
                ? fullName : null;
        }

        private static int ReadInventoryAmount(IReadOnlyDictionary<string, object?> args) =>
            (int)Math.Clamp(ScriptActionArgs.Number(args, 1, "StackSize", "Amount", "Quantity", "Count",
                "ItemCount", "NumItems", "NumberOfItems"), 0, int.MaxValue);

        private void AddInventory(string itemClass, int amount)
        {
            if (amount > 0)
                _inventory[itemClass] = (int)Math.Min(int.MaxValue, (long)_inventory.GetValueOrDefault(itemClass) + amount);
        }

        private void RemoveInventory(string itemClass, int amount)
        {
            foreach (string key in InventoryKeys(itemClass).ToArray())
            {
                if (amount == 0) break;
                int count = _inventory.GetValueOrDefault(key);
                int removed = Math.Min(amount, count);
                if (removed == count)
                    _inventory.Remove(key);
                else
                    _inventory[key] = count - removed;
                amount -= removed;
            }
        }

        private IEnumerable<string> InventoryKeys(string itemClass)
        {
            yield return itemClass;
            int separator = itemClass.LastIndexOf('.');
            if (separator >= 0)
            {
                yield return itemClass[(separator + 1)..];
                yield break;
            }

            foreach (string key in _inventory.Keys)
            {
                separator = key.LastIndexOf('.');
                if (separator >= 0 && key.AsSpan(separator + 1).Equals(itemClass, StringComparison.OrdinalIgnoreCase))
                    yield return key;
            }
        }

        public TimelineSimulationReport CreateReport() => new(
            _entries.ToArray(),
            _definitions.Values.Where(mover => _moved.Contains(mover.ActorExportRef)).Select(DescribeMover).ToArray(),
            _animations.ToArray(), _effects.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            _sounds.ToArray(), _spawns.ToArray(), _goals.ToArray(),
            _doors.ToArray(), _movementDisabled || _cutscenes.IsPlayerInputLocked, _dispatched, _unsupported)
        {
            HiddenOrShownActors = _visibilityChanges.ToArray(),
            DestroyedActors = _destroyedActors.ToArray(),
            CameraSpotlights = _cameraSpotlights.ToArray(),
            AppliedHandAttachments = _handAttachments.ToArray(),
            ForcedPlayerMoves = _forcedPlayerMoves.ToArray(),
            GivenItems = _givenItems.ToArray(),
            RemovedItems = _removedItems.ToArray(),
            ConsoleCommands = _consoleCommands.ToArray(),
            FinalLetterboxed = _cutscenes.IsLetterboxed
        };

        private string DescribeMover(LevelMover mover)
        {
            var pose = _poses[mover.ActorExportRef];
            var displacement = pose.Position - mover.BasePositionMeters;
            string moving = pose.IsMoving ? FormattableString.Invariant($", moving to key {pose.TargetKeyIndex}") : "";
            return FormattableString.Invariant(
                $"{mover.Label} [ref {mover.ActorExportRef}] -> key {pose.CurrentKeyIndex}{moving} (net XYZ {displacement.X:+0.00;-0.00;0.00}, {displacement.Y:+0.00;-0.00;0.00}, {displacement.Z:+0.00;-0.00;0.00} m)");
        }

        private IEnumerable<string> TargetLabels(WorldActionRequest request, string? label = null)
        {
            label ??= ScriptActionArgs.Text(request.Args, "Target", "ActorLabel", "TargetLabel", "Label", "Actor",
                "TargetActor", "Object");
            if (label is not null)
                yield return label;

            IReadOnlyList<int> labeledRefs = label is null ? [] : ResolveActorsByLabel(label);
            foreach (int actor in request.TargetActorRefs)
                if (!labeledRefs.Contains(actor))
                    yield return ActorLabel("", actor);
        }

        private string ActorLabel(string label, int actorRef) =>
            label.Length > 0 ? label : actorRef == 0 ? "World" : _labels.GetValueOrDefault(actorRef) ?? $"#{actorRef}";

        private void RecordEffect(string actor, string tag) => _effects.Add($"{actor} :: {tag}");

        private static string Summarize(IReadOnlyDictionary<string, object?> args) => string.Join(" ",
            args.Where(pair => pair.Value is not null &&
                !pair.Key.Equals("parentScript", StringComparison.OrdinalIgnoreCase) &&
                !pair.Key.Equals("parentScript_Name", StringComparison.OrdinalIgnoreCase) &&
                !pair.Key.Equals("resolveInfoList", StringComparison.OrdinalIgnoreCase))
                .Select(pair => $"{pair.Key}={FormatValue(pair.Value!)}"));

        private static string FormatValue(object value) => value switch
        {
            IReadOnlyList<int> refs => $"[{string.Join(", ", refs)}]",
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
    }
}
