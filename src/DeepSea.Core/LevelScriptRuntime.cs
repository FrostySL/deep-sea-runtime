using System.Globalization;
using System.Text.Json;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ScriptActionNode(
    int ExportRef,
    string ClassName,
    IReadOnlyDictionary<string, object?> Properties,
    IReadOnlyDictionary<string, IReadOnlyList<int>> Arrays)
{
    public IReadOnlyList<ScriptValueBinding> Bindings { get; init; } = [];
}

public sealed record ScriptValueBinding(string PropertyName, int? ActionRef = null, string? Variable = null);

public sealed record ScriptDefinition(
    int ExportRef,
    string Label,
    bool InitiallyEnabled,
    string? MessageClass,
    string? TriggeredBy,
    int? MessageFilterRef,
    IReadOnlyList<int> ActionRefs);

public sealed record WorldActionRequest(
    double TimeSeconds,
    int ScriptRef,
    int ActionRef,
    string ActionClass,
    IReadOnlyDictionary<string, object?> Args,
    IReadOnlyList<int> TargetActorRefs);

public sealed record ScriptFactHistory(int AssertionCount, double LastAssertedAt)
{
    public double FirstAssertedAt { get; init; } = LastAssertedAt;
}

public sealed record ScriptRuntimeSnapshot(
    double TimeSeconds,
    Dictionary<string, object> Globals,
    Dictionary<int, bool> EnabledScripts,
    HashSet<int> ReactedActors,
    HashSet<string>? Facts = null,
    Dictionary<string, ScriptFactHistory>? FactHistory = null)
{
    public IReadOnlyList<QuestLogWaitExecutionSnapshot>? QuestLogWaitExecutions { get; init; }
    public Dictionary<string, object>? ConceptKnowledge { get; init; }
}

public interface IScriptWorldHost
{
    IReadOnlyList<int> ResolveActorsByLabel(string label);
    void OnWorldAction(WorldActionRequest request);
    void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass);
    bool IsWorldActionComplete(WorldActionRequest request) => false;
    double? GetExpectedWorldActionDuration(WorldActionRequest request) => null;
    int GetPlayerInventoryCount(string itemClass) => 0;
    bool TryGetWorldActionValue(string actionClass, IReadOnlyDictionary<string, object?> args, out object? value)
    {
        value = null;
        return false;
    }
}

/// <summary>
/// Executes data-driven script graphs and dispatches host-specific actions.
/// </summary>
public sealed partial class LevelScriptRuntime
{
    private readonly Dictionary<int, ScriptDefinition> _scripts = new();
    private readonly Dictionary<string, int> _scriptsByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _scriptsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, ScriptActionNode> _nodes = new();
    private readonly Dictionary<string, object> _globals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, bool> _enabled = new();
    private readonly HashSet<int> _reactedActors = new();
    private sealed record MessageContext(int? SourceRef, IReadOnlyDictionary<string, object?> Fields);

    private enum StepResult { Action, Yield, Finished }

    private sealed class LoopState(double startTime, int? counter, int last, string counterName)
    {
        public double StartTime { get; set; } = startTime;
        public int? Counter { get; set; } = counter;
        public int Last { get; } = last;
        public string CounterName { get; } = counterName;
    }

    private sealed class StepFrame(int branchRef, IReadOnlyList<int> actions, LoopState? loop = null)
    {
        public int BranchRef { get; } = branchRef;
        public IReadOnlyList<int> Actions { get; } = actions;
        public LoopState? Loop { get; } = loop;
        public int NextIndex { get; set; }
    }

    private sealed class Execution
    {
        private readonly Stack<StepFrame> _frames = new();

        public Execution(IReadOnlyList<int> actions, MessageContext? message)
        {
            _frames.Push(new StepFrame(0, actions));
            Message = message;
        }

        public Guid Token { get; } = Guid.NewGuid();
        public MessageContext? Message { get; }
        public int? WaitingOnScript { get; set; }
        public WorldActionRequest? WaitingOnWorld { get; set; }
        public double WaitDeadline { get; set; }
        public bool RefreshQuestLogDeadline { get; set; }

        public QuestLogWaitFrameSnapshot[] CaptureFrames() => _frames.Reverse().Select(frame =>
            new QuestLogWaitFrameSnapshot(frame.BranchRef, frame.Actions.ToArray(), frame.NextIndex,
                frame.Loop is null ? null : new(frame.Loop.StartTime, frame.Loop.Counter,
                    frame.Loop.Last, frame.Loop.CounterName))).ToArray();

        public void RestoreFrames(IEnumerable<QuestLogWaitFrameSnapshot> frames)
        {
            _frames.Clear();
            foreach (var frame in frames)
            {
                var loop = frame.Loop;
                _frames.Push(new StepFrame(frame.BranchRef, frame.Actions, loop is null ? null :
                    new(loop.StartTime, loop.Counter, loop.Last, loop.CounterName)) { NextIndex = frame.NextIndex });
            }
        }

        public StepResult TakeStep(double time, Dictionary<string, object> globals, out int actionRef)
        {
            actionRef = 0;
            while (_frames.TryPeek(out var frame))
            {
                if (frame.NextIndex < frame.Actions.Count)
                {
                    actionRef = frame.Actions[frame.NextIndex++];
                    return StepResult.Action;
                }

                if (frame.Loop is not { } loop || loop.Counter == loop.Last)
                {
                    _frames.Pop();
                    continue;
                }

                frame.NextIndex = 0;
                if (loop.Counter is int counter)
                {
                    loop.Counter = counter + 1;
                    globals[loop.CounterName] = counter + 1;
                }
                else if (time <= loop.StartTime)
                {
                    loop.StartTime = time;
                    return StepResult.Yield;
                }
                loop.StartTime = time;
            }
            return StepResult.Finished;
        }

        public bool ContinuesToLevelChange(IReadOnlyDictionary<int, ScriptActionNode> nodes)
        {
            if (!_frames.TryPeek(out var frame)) return false;
            for (int i = frame.NextIndex; i < frame.Actions.Count; i++)
            {
                string? action = nodes.GetValueOrDefault(frame.Actions[i])?.ClassName;
                if (action == "ActionChangeLevel") return true;
                if (action is "ActionCinematicFadeView" or "ActionPlayAnimation" or "ActionPlayScriptedHandAnimation" or
                    "ActionPlayEffectAndWaitForStart" or "ActionStopScriptedHandAnimationSequence" or "ActionForcePlayerMove" or
                    "ActionBlockingExecuteScript" or "ActionIf" or "ActionTestFact" or "ActionLoop" or "ActionFor" or
                    "ActionExitScript" or "ActionExitLoop" || action?.StartsWith("ActionWait", StringComparison.Ordinal) == true)
                    return false;
            }
            return false;
        }

        public bool EnterBranch(int actionRef, IReadOnlyList<int> actions, LoopState? loop = null)
        {
            if (actions.Count == 0 || _frames.Any(frame => frame.BranchRef == actionRef)) return false;
            _frames.Push(new StepFrame(actionRef, actions, loop));
            return true;
        }

        public void ExitLoop()
        {
            if (!_frames.Any(frame => frame.Loop is not null)) return;
            while (_frames.Pop().Loop is null) { }
        }
    }

    private const int ExecutionBudget = 10_000;
    private const int ValueDepthLimit = 32;

    private static readonly string[] ActorTargetKeys =
    [
        "DoorLabel", "Target", "TargetLabel", "ActorLabel", "Label", "Object", "Actor", "TargetActor",
        "ActorRef", "TargetActorRef", "Speaker", "SpeakerLabel", "SourceActor", "SequenceActor",
        "LightLabel", "EffectLabel", "AILabel", "SpawnLocationLabel", "AttackTargetLabel",
        "DestinationLabel", "DesiredFocusLabel", "MarkerLabel", "CameraLabel", "ContainerLabel"
    ];

    private static readonly string[] ActorTargetArrayKeys = ["Actors", "TargetActors", "TargetActorRefs"];

    private static readonly HashSet<string> SupportedActions = new(StringComparer.Ordinal)
    {
        "ActionWait", "ActionWaitRandom", "ActionIf", "ActionSetProperty", "ActionLoop", "ActionFor", "ActionExitLoop",
        "ActionVariableAssign", "ActionVariableAssignIfNotExist", "ActionVariableIncrement",
        "ActionVariableDecrement", "ActionExitScript", "ActionBlockingExecuteScript",
        "ActionNonBlockingExecuteScript", "ActionExecuteScript", "ActionTriggerScript",
        "ActionEnableScript", "ActionDisableScript", "ActionLog", "ActionScriptNote",
        "ActionAssertFact", "ActionRetractFact", "ActionTestFact", "ActionGetMessageValue",
        "ActionGetLevelLabel", "ActionGetNumItemsInPlayersInventory", "ActionWaitForGoal",
        "ActionWaitForQuestLogToFinish", "ActionPlayAnimation", "ActionControlScriptedSequence",
        "ActionCinematicFadeView", "ActionSetOrUnsetInputContext", "ActionAISpeech",
        "ActionShowTrainingMessage", "ActionInitiateQuest", "ActionCompleteQuest", "ActionPlayMovie",
        "ActionSpawnAI", "ActionSpawnPickup", "ActionSetLightProperties", "ActionPlayEffect", "ActionStopEffect",
        "ActionGiveItemsToPlayer", "ActionDealDamage", "ActionChangeLevel", "ActionHideOrShowActor",
        "ActionDestroyActor", "ActionAttackTarget", "ActionChangeCollision", "ActionPostMovementGoal",
        "ActionUnlockDoor", "ActionLockDoor", "ActionOpenDoor", "ActionCloseDoor",
        "ActionPlaySound", "ActionPlaySchema", "ActionPlayBinkMovie",
        "ActionMoveMover", "ActionSetMoverKeyframe", "ActionTriggerEvent", "ActionTrigger",
        "ActionSendMessage", "ActionSendTriggerMessage",
        "ActionApplyImpulse", "ActionChangePawnPhysics", "ActionChangePressure", "ActionChangeSkinAtIndex", "ActionClearTrainingMessage",
        "ActionDisableOrEnableConcept", "ActionDisablePlayerMovement", "ActionEnableOrDisableDamageVolume",
        "ActionEnableOrDisableLevelSaving", "ActionEnableOrDisableTrainingMessages", "ActionFadeVolumeOverride",
        "ActionFreezeHavokActor", "ActionMuteAI", "ActionSetHUDDisplayState", "ActionSetMaterialSwitchIndex",
        "ActionSetPawnInvincibility", "ActionSetPlayerInvincibility", "actionSetQuestHint", "ActionSpawnReactiveActor",
        "ActionStartScriptedHandAnimationSequence", "ActionToggleAIAttacking", "ActionToggleAIReactions",
        "ActionTweakAIHearing", "ActionTweakAIVision", "ActionWaitUntilActorHasLanded", "ActionPlayEffectAndWaitForStart",
        "ActionGetProperty", "ActionGetNumAIsInSpawnZone", "ActionGetNumItemsInContainer", "ActionRandomNumber",
        "ActionFactDuration", "ActionFactTotalDuration", "ActionFactTimesAsserted", "ActionGetConceptKnowledge",
        // World requests for story actions with native inputs that are interpreted by the adapter.
        "ActionApplyScriptedHandAttachment", "ActionForcePlayerMove", "ActionPlayScriptedHandAnimation",
        "ActionRemoveScriptedHandAttachment", "ActionRunConsoleCommand", "ActionSetTipPriority",
        "ActionStopScriptedHandAnimationSequence", "ActionToggleSecurityCameraSpotlight",
        "ActionActivateResurrectionStation", "ActionAssignNextGathererBooty", "ActionAssignNextGathererLabel",
        "ActionAssignNextSecurityBotSpawnLocation", "ActionAttachCollisionDamageListener",
        "ActionAwardAchievement", "ActionChangeQuestArrowActor", "ActionChangeResistanceSet", "ActionClearContainer",
        "ActionCompleteQuestObjective", "ActionDealDamageInRadius",
        "ActionDisplayMapHUDRegion", "ActionDisplayOnScreenDebugMessage", "ActionDoorKeypadUsed",
        "ActionEnableBathysphereModeForPlayer", "ActionEnableOrDisableCascadingWaterVolume",
        "ActionFilterItem", "ActionGrenadierUseLiveGrenadeWeapon",
        "ActionInitiateDamage", "ActionMakeBotsAttack", "ActionManipulateSpawnZoneRepopulation",
        "ActionModifyLocomotionKeyword", "ActionPlaceItemInContainerSlot", "ActionRemoveGoal",
        "ActionRemoveItemFromContainer", "ActionRemoveItemsFromPlayer", "ActionReplaceQuest", "ActionSetActorLabel",
        "ActionSetAINormalLODOverrideTime", "ActionSetAIPatrol", "ActionSetAIRangedWeaponAccuracy", "ActionSetAIState",
        "ActionSetAIVulnerability", "ActionSetCollisionAvoidance", "ActionSetConceptKnowledge", "ActionShowBathysphereUI",
        "ActionSpawnLinkedGathererAndProtector", "ActionSpawnPlayerEscortedGatherer", "ActionSpawnSecurityBot",
        "ActionSpawnTurret", "ActionStartSecurityAlarm", "ActionStopSecurityAlarm", "ActionTelekinesisDropObject",
        "ActionTeleportPawnToLocation", "ActionTellAIToSendWeaponFireMessage", "ActionTellAIToWait",
        "ActionToggleAIWeaponVisibility", "ActionTriggerHavokForceActor", "ActionUnlockBathysphereDestination"
    };

    private readonly Dictionary<string, ScriptFactHistory> _facts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, object> _conceptKnowledge = new(StringComparer.OrdinalIgnoreCase);
    private (UnrealPackage Package, ClassDefaultsReader Defaults)? _classScope;
    private readonly Dictionary<int, Execution> _active = new();
    private readonly Dictionary<int, Queue<MessageContext>> _queued = new();
    private readonly PriorityQueue<(int ScriptRef, Guid Token), (double DueTime, long Serial)> _timers = new();
    private readonly IScriptWorldHost _host;
    private readonly string _levelLabel;
    private long _serial;
    private bool _levelLoaded;

    /// <summary>Reports explicit runtime handling or forwarding to a world adapter.</summary>
    public static bool SupportsAction(string actionClass) => SupportedActions.Contains(actionClass);

    public bool HasFact(string fact) => _facts.ContainsKey(EncodeFact(fact, null, null));

    public bool HasFact(string slot1, string? slot2, string? slot3 = null) =>
        _facts.ContainsKey(EncodeFact(slot1, slot2, slot3));

    public double TimeSeconds { get; private set; }
    public IReadOnlyDictionary<string, object> Globals => _globals;
    public IReadOnlyDictionary<int, bool> EnabledScripts => _enabled;
    public event Action<double, string, string, int?>? MessagePublished;

    public LevelScriptRuntime(
        IEnumerable<ScriptDefinition> scripts,
        IEnumerable<ScriptActionNode> nodes,
        IScriptWorldHost host,
        string levelLabel = "")
    {
        _host = host;
        _levelLabel = levelLabel;
        foreach (var node in nodes)
            _nodes[node.ExportRef] = node;
        foreach (var script in scripts)
        {
            _scripts[script.ExportRef] = script;
            if (!string.IsNullOrWhiteSpace(script.Label))
                _scriptsByLabel[script.Label] = script.ExportRef;
            _enabled[script.ExportRef] = script.InitiallyEnabled;
        }
    }

    /// <summary>Loads the extracted graph and its serialized action and variable bindings.</summary>
    public static LevelScriptRuntime FromPackage(UnrealPackage package, IScriptWorldHost host,
        string? levelLabel = null, ClassDefaultsReader? classDefaults = null)
        => FromGraph(ReadGraph(package), host, levelLabel ?? package.PackageName, package, classDefaults);

    internal static LevelScriptRuntime FromGraph(ScriptGraphData graph, IScriptWorldHost host, string levelLabel,
        UnrealPackage? package = null, ClassDefaultsReader? classDefaults = null)
    {
        var scripts = graph.Scripts.Select(script => new ScriptDefinition(script.ExportRef, script.Label,
            script.Enabled, HasNativeSubscription(script.TriggeredByLabel) ? script.MessageClass : null,
            script.TriggeredByLabel, script.MessageFilterRef, script.RootActionRefs));
        var nodes = graph.Nodes.Select(node => new ScriptActionNode(node.ExportRef, node.ClassName,
            node.Properties, node.ChildRefArrays)
            {
                Bindings = package is null || node.ClassName.StartsWith("Message", StringComparison.OrdinalIgnoreCase)
                    ? [] : ReadBindings(package, node.ExportRef)
            });
        var runtime = new LevelScriptRuntime(scripts, nodes, host, levelLabel);
        foreach (var script in graph.Scripts)
            runtime._scriptsByName[script.Name] = script.ExportRef;

        if (package is not null)
        {
            classDefaults ??= BsmLevelLoader.CreateClassDefaultsReader(
                Path.GetFullPath(Path.Combine(Path.GetDirectoryName(package.FilePath)!, "..", "..")));
            runtime._classScope = (package, classDefaults);
        }

        return runtime;
    }

    /// <summary>Reads the script graph with its native message filters and loop bodies.</summary>
    public static ScriptGraphData ReadGraph(UnrealPackage package)
    {
        var graph = ScriptGraphReader.Extract(package);
        var nodes = graph.Nodes.ToDictionary(node => node.ExportRef);
        foreach (int filterRef in graph.Scripts.Select(script => script.MessageFilterRef ?? 0).Distinct())
        {
            if (filterRef <= 0 || nodes.ContainsKey(filterRef) || package.GetExport(filterRef) is not { } export)
                continue;
            string className = package.GetClassName(export);
            if (!className.StartsWith("Message", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var bag = PropertyReader.ReadObjectProperties(package, export, out _);
                var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in bag.All)
                {
                    if (property.Value is null) continue;
                    properties[property.Name] = property.Value;
                    if (property.Kind == PropertyKind.Object && property.Value is int reference && reference != 0)
                        properties[property.Name + "_Name"] = package.GetFullName(reference);
                }
                nodes.Add(filterRef, new ExtractedActionNode(filterRef, className, properties,
                    new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase)));
            }
            catch (InvalidDataException)
            {
                // A listener with an unreadable filter cannot establish that its message matches.
            }
        }
        foreach (var node in graph.Nodes)
        {
            string? arrayName = node.ClassName switch
            {
                "ActionLoop" => "loopActions",
                "ActionFor" => "forActions",
                _ => null
            };
            if (arrayName is null || node.ChildRefArrays.ContainsKey(arrayName) ||
                package.GetExport(node.ExportRef) is not { } export)
                continue;

            var children = ReadLoopActions(package, export, arrayName);
            if (children.Count == 0) continue;
            var arrays = new Dictionary<string, IReadOnlyList<int>>(node.ChildRefArrays, StringComparer.OrdinalIgnoreCase)
            {
                [arrayName] = children
            };
            nodes[node.ExportRef] = node with { ChildRefArrays = arrays };
        }
        return new ScriptGraphData(graph.Scripts, nodes.Values.ToArray());
    }

    private static IReadOnlyList<int> ReadLoopActions(UnrealPackage package, ExportEntry export, string arrayName)
    {
        try
        {
            var bag = PropertyReader.ReadObjectProperties(package, export, out _);
            if (!bag.TryGet(arrayName, out var property) || property.Kind != PropertyKind.Array ||
                property.RawBytes.Length == 0)
                return [];

            var reader = new UnrealReader(property.RawBytes);
            int count = reader.ReadCompactIndex();
            if (count is < 1 or > 4096) return [];
            var children = new int[count];
            for (int i = 0; i < count; i++)
                children[i] = reader.ReadCompactIndex();
            return reader.Remaining == 0 ? children : [];
        }
        catch (InvalidDataException)
        {
            return [];
        }
    }

    private static IReadOnlyList<ScriptValueBinding> ReadBindings(UnrealPackage package, int exportRef)
    {
        var export = package.GetExport(exportRef);
        if (export is null) return [];

        try
        {
            var properties = PropertyReader.ReadObjectProperties(package, export, out _);
            if (!properties.TryGet("resolveInfoList", out var array) || array.Kind != PropertyKind.Array ||
                array.RawBytes.Length == 0)
                return [];

            var payload = package.GetPayload(export);
            // Compact object refs can make the tagged entries larger than the declared array size.
            int start = payload.AsSpan().IndexOf(array.RawBytes);
            if (start < 0) return [];
            var reader = new UnrealReader(payload, start);
            int count = reader.ReadCompactIndex();
            if (count <= 0 || count > 2048) return [];

            var bindings = new List<ScriptValueBinding>(count);
            for (int i = 0; i < count; i++)
            {
                var binding = PropertyReader.ReadTaggedProperties(package, ref reader);
                if (binding.GetString("PropertyName") is not { Length: > 0 } property) continue;
                int action = binding.GetObjectRef("Action");
                if (action > 0)
                    bindings.Add(new ScriptValueBinding(property, ActionRef: action));
                else if (binding.GetString("Variable") is { Length: > 0 } variable &&
                    !variable.Equals("None", StringComparison.OrdinalIgnoreCase))
                    bindings.Add(new ScriptValueBinding(property, Variable: variable));
            }
            return bindings;
        }
        catch (InvalidDataException)
        {
            return [];
        }
    }

    public void Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        double target = TimeSeconds + deltaSeconds;
        if (!double.IsFinite(target))
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));

        int budget = ExecutionBudget;
        while (budget-- > 0 && _timers.TryPeek(out var item, out var prio) && prio.DueTime <= target)
        {
            _timers.Dequeue();
            TimeSeconds = Math.Max(TimeSeconds, prio.DueTime);
            if (_active.TryGetValue(item.ScriptRef, out var state) && state.Token == item.Token)
                RunScript(item.ScriptRef);
        }
        TimeSeconds = target;
    }

    public bool StartScript(int scriptRef)
    {
        if (!Admit(scriptRef)) return false;
        RunScript(scriptRef);
        return true;
    }

    public void PublishLevelLoaded()
    {
        if (_levelLoaded) return;
        _levelLoaded = true;
        PublishMessage("MessageLevelLoaded", _levelLabel);
        PublishMessage("MessageLevelStarted", _levelLabel);
    }

    public void PublishMessage(string messageClass, string senderLabel, int? sourceRef = null,
        IReadOnlyDictionary<string, object?>? fields = null) =>
        DeliverMessage(messageClass, senderLabel, sourceRef, fields);

    private void DeliverMessage(string messageClass, string senderLabel, int? sourceRef,
        IReadOnlyDictionary<string, object?>? fields, bool deferExecution = false)
    {
        MessagePublished?.Invoke(TimeSeconds, messageClass, senderLabel, sourceRef);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (fields is not null)
            foreach (var field in fields)
                values[field.Key] = field.Value;
        values.TryAdd("SenderLabel", senderLabel);
        if (sourceRef.HasValue) values.TryAdd("SourceRef", sourceRef.Value);
        var message = new MessageContext(sourceRef, values);

        foreach (var script in _scripts.Values)
        {
            if (!MatchesMessageClass(script.MessageClass, messageClass) ||
                !MatchesSender(script.TriggeredBy, senderLabel))
                continue;
            if (!_enabled.GetValueOrDefault(script.ExportRef))
                continue;
            if (script.MessageFilterRef is int filterRef && !MatchesFilter(filterRef, senderLabel, values))
                continue;

            if (_active.ContainsKey(script.ExportRef))
            {
                if (!_queued.TryGetValue(script.ExportRef, out var q))
                    _queued[script.ExportRef] = q = new Queue<MessageContext>();
                q.Enqueue(message);
            }
            else if (Admit(script.ExportRef, message))
            {
                if (deferExecution) Schedule(0, script.ExportRef, _active[script.ExportRef].Token);
                else RunScript(script.ExportRef);
            }
        }
    }

    internal static bool MatchesSender(string? triggeredBy, string senderLabel)
    {
        if (string.IsNullOrWhiteSpace(triggeredBy)) return true;
        foreach (string sender in triggeredBy.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (sender.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                sender.Equals("Any", StringComparison.OrdinalIgnoreCase) ||
                sender.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                sender.Equals(senderLabel, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool HasNativeSubscription(string? sender) => !string.IsNullOrWhiteSpace(sender) &&
        !sender.Trim().Equals("None", StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesMessageClass(string? subscribedClass, string publishedClass) =>
        string.Equals(subscribedClass, publishedClass, StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(subscribedClass, "Message", StringComparison.OrdinalIgnoreCase) &&
            publishedClass.StartsWith("Message", StringComparison.OrdinalIgnoreCase)) ||
        (string.Equals(subscribedClass, "MessageTriggerVolume", StringComparison.OrdinalIgnoreCase) &&
            (publishedClass.Equals("MessageTriggerVolumeEnter", StringComparison.OrdinalIgnoreCase) ||
             publishedClass.Equals("MessageTriggerVolumeExit", StringComparison.OrdinalIgnoreCase))) ||
        (string.Equals(subscribedClass, "MessageSomethingDoneToItem", StringComparison.OrdinalIgnoreCase) &&
            publishedClass.Equals("MessageReceivedInventory", StringComparison.OrdinalIgnoreCase));

    public bool IsWaitingForWorldAction(WorldActionRequest request) =>
        _active.TryGetValue(request.ScriptRef, out var execution) && ReferenceEquals(execution.WaitingOnWorld, request);

    /// <summary>Returns true if any script triggered by <paramref name="senderLabel"/> is currently executing.</summary>
    public bool IsSenderScriptActive(string? senderLabel)
    {
        if (string.IsNullOrWhiteSpace(senderLabel) || _active.Count == 0)
            return false;
        foreach (int scriptRef in _active.Keys)
        {
            if (_scripts.TryGetValue(scriptRef, out var script) &&
                HasNativeSubscription(script.TriggeredBy) &&
                MatchesSender(script.TriggeredBy, senderLabel))
                return true;
        }
        return false;
    }

    public ScriptRuntimeSnapshot CaptureSnapshot() => new(
        TimeSeconds,
        new Dictionary<string, object>(_globals, StringComparer.OrdinalIgnoreCase),
        new Dictionary<int, bool>(_enabled),
        new HashSet<int>(_reactedActors),
        new HashSet<string>(_facts.Keys, StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, ScriptFactHistory>(_facts, StringComparer.OrdinalIgnoreCase))
    {
        QuestLogWaitExecutions = CaptureQuestLogWaitExecutions(),
        ConceptKnowledge = _conceptKnowledge.Count > 0
            ? new Dictionary<string, object>(_conceptKnowledge, StringComparer.OrdinalIgnoreCase)
            : null
    };

    public void RestoreSnapshot(ScriptRuntimeSnapshot snapshot)
    {
        TimeSeconds = snapshot.TimeSeconds;
        _globals.Clear();
        foreach (var (name, value) in snapshot.Globals)
            if (value is not null)
                _globals[name] = value is JsonElement json ? RestoreScalar(json) : value;
        _enabled.Clear();
        foreach (var kv in snapshot.EnabledScripts) _enabled[kv.Key] = kv.Value;
        _reactedActors.Clear();
        foreach (var id in snapshot.ReactedActors) _reactedActors.Add(id);
        _facts.Clear();
        if (snapshot.Facts is not null)
        {
            foreach (string fact in snapshot.Facts)
                _facts[fact] = snapshot.FactHistory?.GetValueOrDefault(fact) ?? new ScriptFactHistory(1, TimeSeconds);
        }
        _conceptKnowledge.Clear();
        if (snapshot.ConceptKnowledge is not null)
        {
            foreach (var (name, value) in snapshot.ConceptKnowledge)
            {
                if (value is null) continue;
                object scalar = value is JsonElement json ? RestoreScalar(json) : value;
                if (scalar is int or long or float)
                    _conceptKnowledge[name] = scalar;
                else if (ScriptActionArgs.TryNumber(scalar, out double num))
                    _conceptKnowledge[name] = (float)num;
                else if (ScriptActionArgs.Boolean(scalar) is bool b)
                    _conceptKnowledge[name] = b ? 1f : 0f;
            }
        }
        _active.Clear();
        _queued.Clear();
        _timers.Clear();
        RestoreQuestLogWaitExecutions(snapshot.QuestLogWaitExecutions);
    }

    private bool Admit(int scriptRef, MessageContext? message = null, bool explicitCall = false)
    {
        if (!_scripts.TryGetValue(scriptRef, out var script) || _active.ContainsKey(scriptRef)) return false;
        // Enabled gates message listeners. Native ExecuteScript actions also call disabled scripts.
        if (!explicitCall && !_enabled.GetValueOrDefault(scriptRef)) return false;
        _active[scriptRef] = new Execution(script.ActionRefs, message);
        return true;
    }

    private void Schedule(double delay, int scriptRef, Guid token) =>
        _timers.Enqueue((scriptRef, token), (Math.Min(double.MaxValue, TimeSeconds + delay), ++_serial));

    private bool MatchesFilter(int filterRef, string senderLabel, IReadOnlyDictionary<string, object?> fields)
    {
        if (!_nodes.TryGetValue(filterRef, out var filter)) return false;
        foreach (var (key, expected) in filter.Properties)
        {
            if (expected is null or 0 or 0f or (byte)0 ||
                expected is string text && (string.IsNullOrWhiteSpace(text) ||
                    text.Equals("None", StringComparison.OrdinalIgnoreCase) || text is "0" or "0.000000"))
                continue;
            if (key.EndsWith("_Name", StringComparison.OrdinalIgnoreCase) && filter.Properties.ContainsKey(key[..^5]))
                continue;

            object? actual = fields.GetValueOrDefault(key);
            if (actual is null && (key.Equals("PawnLabel", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("RA", StringComparison.OrdinalIgnoreCase) || key.Equals("Trigger", StringComparison.OrdinalIgnoreCase)))
                actual = senderLabel;

            if (FilterValueMatches(expected, actual)) continue;
            if (filter.Properties.GetValueOrDefault(key + "_Name") is string objectName)
            {
                string? actualName = fields.GetValueOrDefault(key + "_Name") as string ?? actual as string;
                if (ObjectNameMatches(objectName, actualName)) continue;
                if (key.Equals("ActualClass", StringComparison.OrdinalIgnoreCase) && expected is int expectedClass &&
                    IsInventorySubclass(actual, actualName, expectedClass))
                    continue;
            }
            return false;
        }
        return true;
    }

    private static bool FilterValueMatches(object expected, object? actual)
    {
        if (Equals(expected, actual)) return true;
        if (actual is null) return false;
        string? expectedText = Convert.ToString(expected, CultureInfo.InvariantCulture);
        string? actualText = Convert.ToString(actual, CultureInfo.InvariantCulture);
        if (string.Equals(expectedText, actualText, StringComparison.OrdinalIgnoreCase)) return true;
        return expectedText is not null && actualText is not null &&
            (expectedText.Contains(',') || expectedText.Contains(';')) &&
            MatchesSender(expectedText, actualText);
    }

    private static bool ObjectNameMatches(string expected, string? actual) =>
        actual is not null && (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase) ||
            (!actual.Contains('.') && string.Equals(expected[(expected.LastIndexOf('.') + 1)..], actual,
                StringComparison.OrdinalIgnoreCase)));

    private bool IsInventorySubclass(object? actual, string? actualName, int expectedClass)
    {
        if (_classScope is not { } scope) return false;
        var (package, defaults) = scope;
        var expected = new PackageObjectReference(package, expectedClass);
        expected = defaults.ResolveExport(expected) ?? expected;
        var classRef = actual switch
        {
            PackageObjectReference reference => reference,
            int index => new PackageObjectReference(package, index),
            _ => new PackageObjectReference(package, FindClass(package, actualName))
        };
        var visited = new HashSet<PackageObjectReference>();
        while (classRef.Index != 0)
        {
            classRef = defaults.ResolveExport(classRef) ?? classRef;
            if (classRef == expected) return true;
            if (!visited.Add(classRef) ||
                classRef.Package.GetExport(classRef.Index) is not { ClassIndex: 0 } cls)
                return false;
            classRef = new PackageObjectReference(classRef.Package, cls.SuperIndex);
        }
        return false;
    }

    private static int FindClass(UnrealPackage package, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        string leaf = name[(name.LastIndexOf('.') + 1)..];
        var candidates = package.Exports.Where(entry => entry.ClassIndex == 0 &&
                string.Equals(entry.Name, leaf, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Index)
            .Concat(package.Imports.Where(entry => entry.ClassName.Equals("Class", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Name, leaf, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Index))
            .Where(index => !name.Contains('.') ||
                string.Equals(package.GetFullName(index), name, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : 0;
    }

    private void RunScript(int scriptRef)
    {
        var execution = _active[scriptRef];
        if (execution.WaitingOnScript.HasValue) return;
        var token = execution.Token;
        if (execution.WaitingOnWorld is { } pending)
        {
            if (execution.RefreshQuestLogDeadline)
            {
                execution.RefreshQuestLogDeadline = false;
                if (_host.GetExpectedWorldActionDuration(pending) is double expected && double.IsFinite(expected) && expected > 0)
                    execution.WaitDeadline = TimeSeconds + Math.Min(expected + 1, 300);
            }
            bool done = TimeSeconds >= execution.WaitDeadline || _host.IsWorldActionComplete(pending);
            if (!IsCurrent(scriptRef, execution)) return;
            if (!done)
            {
                Schedule(Math.Min(0.05, execution.WaitDeadline - TimeSeconds), scriptRef, token);
                return;
            }
            execution.WaitingOnWorld = null;
        }

        for (int steps = 0; steps < ExecutionBudget; steps++)
        {
            var step = execution.TakeStep(TimeSeconds, _globals, out int actionRef);
            if (step == StepResult.Finished)
            {
                Finish(scriptRef);
                return;
            }
            if (step == StepResult.Yield)
            {
                Schedule(1.0 / 60, scriptRef, token);
                return;
            }
            if (!_nodes.TryGetValue(actionRef, out var node)) continue;

            var p = ResolveProperties(node, execution.Message);
            switch (node.ClassName)
            {
                case "ActionWait":
                    double secs = ScriptActionArgs.Number(p, 1, "Seconds");
                    Schedule(Math.Max(0, secs), scriptRef, token);
                    return;

                case "ActionWaitRandom":
                    {
                        double minS = ScriptActionArgs.Number(p, 0.2, "MinSeconds");
                        double maxS = ScriptActionArgs.Number(p, Math.Max(minS, 1), "MaxSeconds");
                        Schedule(Math.Max(0, minS * 0.5 + maxS * 0.5), scriptRef, token);
                        return;
                    }

                case "ActionVariableAssignIfNotExist":
                    if (p.TryGetValue("lhs", out var lhsInit) && lhsInit is string kInit &&
                        p.TryGetValue("rhs", out var rhsInit))
                    {
                        if (!_globals.ContainsKey(kInit))
                            Assign(kInit, rhsInit, parse: !HasBoundValue(node, "rhs"));
                    }
                    break;

                case "ActionVariableAssign":
                    if (p.TryGetValue("lhs", out var lhsSet) && lhsSet is string kSet &&
                        p.TryGetValue("rhs", out var rhsSet))
                    {
                        Assign(kSet, rhsSet, parse: !HasBoundValue(node, "rhs"));
                    }
                    break;

                case "ActionVariableIncrement":
                    if (p.TryGetValue("Target", out var tgtInc) && tgtInc is string kInc)
                    {
                        int prev = _globals.TryGetValue(kInc, out var cur) && cur is int ci ? ci : 0;
                        _globals[kInc] = prev + 1;
                    }
                    break;

                case "ActionVariableDecrement":
                    if (p.TryGetValue("Target", out var tgtDec) && tgtDec is string kDec)
                    {
                        int prev = _globals.TryGetValue(kDec, out var cur) && cur is int ci ? ci : 0;
                        _globals[kDec] = prev - 1;
                    }
                    break;

                case "ActionAssertFact":
                case "ActionRetractFact":
                    if (FactKey(p) is { } fact)
                    {
                        if (node.ClassName == "ActionAssertFact")
                        {
                            var existing = _facts.GetValueOrDefault(fact);
                            int count = existing?.AssertionCount ?? 0;
                            double first = existing?.FirstAssertedAt ?? TimeSeconds;
                            _facts[fact] = new ScriptFactHistory(count == int.MaxValue ? count : count + 1, TimeSeconds)
                            {
                                FirstAssertedAt = first
                            };
                        }
                        else _facts.Remove(fact);
                    }
                    break;

                case "ActionSetConceptKnowledge":
                    {
                        string? concept = ScriptActionArgs.Text(p, "Concept", "ConceptName", "Concept_Name");
                        if (concept is not null)
                        {
                            object stored = 0f;
                            bool found = false;
                            foreach (string key in new[] { "KnowledgeLevel", "Value", "Knowledge", "NewValue" })
                            {
                                if (!p.TryGetValue(key, out var rawVal) || rawVal is null)
                                    continue;
                                if (rawVal is int i)
                                {
                                    stored = i;
                                    found = true;
                                    break;
                                }
                                if (ScriptActionArgs.TryNumber(rawVal, out double num))
                                {
                                    stored = rawVal is string && int.TryParse(rawVal.ToString()?.Trim(),
                                        NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv)
                                        ? iv
                                        : (float)num;
                                    found = true;
                                    break;
                                }
                            }
                            if (!found && p.TryGetValue("bKnows", out var rawKnows) &&
                                ScriptActionArgs.Boolean(rawKnows) is bool bKnows)
                            {
                                stored = bKnows ? 1f : 0f;
                            }
                            _conceptKnowledge[concept] = stored;
                        }
                        _host.OnWorldAction(CreateWorldRequest(scriptRef, node, p));
                        break;
                    }

                case "ActionGetLevelLabel":
                case "ActionGetMessageValue":
                case "ActionGetNumItemsInPlayersInventory":
                case "ActionGetProperty":
                case "ActionGetNumAIsInSpawnZone":
                case "ActionGetNumItemsInContainer":
                case "ActionRandomNumber":
                case "ActionFactDuration":
                case "ActionFactTotalDuration":
                case "ActionFactTimesAsserted":
                case "ActionGetConceptKnowledge":
                    if (TryResolveValue(node.ClassName, p, execution.Message, out var result))
                        SetResult(p, result);
                    break;

                case "ActionWaitForQuestLogToFinish":
                case "ActionWaitForGoal":
                case "ActionWaitUntilActorHasLanded":
                case "ActionPlayEffectAndWaitForStart":
                case "ActionCinematicFadeView":
                case "ActionPlayAnimation":
                case "ActionPlayScriptedHandAnimation":
                case "ActionStopScriptedHandAnimationSequence":
                case "ActionForcePlayerMove":
                case "ActionPlayMovie":
                case "ActionPlayBinkMovie":
                    {
                        var request = CreateWorldRequest(scriptRef, node, p);
                        _host.OnWorldAction(request);
                        if (!IsCurrent(scriptRef, execution)) return;
                        string? waitFlag = node.ClassName switch
                        {
                            "ActionPlayAnimation" => "bWaitForCompletion",
                            "ActionPlayScriptedHandAnimation" => "WaitForAnimationToFinish",
                            _ => null
                        };
                        if (waitFlag is not null && ScriptActionArgs.Boolean(p.GetValueOrDefault(waitFlag)) != true)
                            break;
                        // A transition can start its fade alongside the outgoing level's final actions.
                        if (node.ClassName == "ActionCinematicFadeView" && CutsceneDirector.ReadFadeHoldDuration(request.Args) == 0 &&
                            execution.ContinuesToLevelChange(_nodes))
                            break;
                        if (_host.IsWorldActionComplete(request)) break;
                        if (!IsCurrent(scriptRef, execution)) return;
                        bool questLog = node.ClassName == "ActionWaitForQuestLogToFinish";
                        bool shortWait = node.ClassName == "ActionWaitForGoal";
                        bool movie = node.ClassName is "ActionPlayMovie" or "ActionPlayBinkMovie";
                        double defaultTimeout = shortWait || questLog ? 0.25 : 5;
                        if (movie)
                        {
                            double? expected = _host.GetExpectedWorldActionDuration(request);
                            defaultTimeout = expected is double d && double.IsFinite(d) && d > 0
                                ? Math.Clamp(d + 5.0, 5.0, 300.0)
                                : 120.0;
                        }
                        else if ((waitFlag is not null || questLog) && _host.GetExpectedWorldActionDuration(request) is double expected &&
                            double.IsFinite(expected) && expected > 0)
                        {
                            defaultTimeout = Math.Max(defaultTimeout, expected + (questLog ? 1 : 0.1));
                        }
                        double timeout = node.ClassName == "ActionCinematicFadeView"
                            ? CutsceneDirector.GetFadeWaitDuration(request.Args)
                            : Math.Clamp(ScriptActionArgs.Number(p, defaultTimeout,
                                "TimeoutSeconds", "TimeOut", "Timeout"), 0, shortWait ? 5 : 300);
                        if (timeout == 0) break;
                        execution.WaitingOnWorld = request;
                        execution.WaitDeadline = TimeSeconds + timeout;
                        Schedule(Math.Min(0.05, timeout), scriptRef, token);
                        return;
                    }

                case "ActionTestFact":
                case "ActionIf":
                    {
                        bool matched = node.ClassName == "ActionTestFact" && FactKey(p) is { } key && _facts.ContainsKey(key);
                        if (node.ClassName == "ActionTestFact") SetResult(p, matched);
                        if (node.ClassName == "ActionIf" && node.Arrays.TryGetValue("testsOr", out var tests))
                        {
                            foreach (int testRef in tests)
                                if (EvaluateTest(testRef, execution.Message, 0) == true) { matched = true; break; }
                        }
                        string branchKey = matched ? "trueActions" : "elseActions";
                        if (node.Arrays.TryGetValue(branchKey, out var branch))
                            execution.EnterBranch(actionRef, branch);
                        break;
                    }

                case "ActionLoop":
                    if (node.Arrays.TryGetValue("loopActions", out var body))
                        execution.EnterBranch(actionRef, body, new LoopState(TimeSeconds, null, 0, ""));
                    break;

                case "ActionFor":
                    {
                        double first = ScriptActionArgs.Number(p, 0, "BeginValue");
                        double last = ScriptActionArgs.Number(p, 0, "EndValue");
                        if (first < int.MinValue || last > int.MaxValue || first > last ||
                            !node.Arrays.TryGetValue("forActions", out var bodyActions)) break;

                        string counter = ScriptActionArgs.Text(p, "CounterName") ?? "forCounter";
                        if (execution.EnterBranch(actionRef, bodyActions, new LoopState(TimeSeconds, (int)first, (int)last, counter)))
                            _globals[counter] = (int)first;
                        break;
                    }

                case "ActionExitLoop":
                    execution.ExitLoop();
                    break;

                case "ActionSetProperty":
                    {
                        var request = CreateWorldRequest(scriptRef, node, p);
                        if (ScriptActionArgs.Text(request.Args, "Property")?.Equals("enabled", StringComparison.OrdinalIgnoreCase) == true &&
                            ResolveScript(request.Args, "Object") is int targetScript &&
                            ScriptActionArgs.Boolean(request.Args.GetValueOrDefault("NewValue") ?? false) is bool enabled)
                            _enabled[targetScript] = enabled;
                        _host.OnWorldAction(request);
                        break;
                    }

                case "ActionSendTriggerMessage":
                case "ActionTriggerEvent":
                case "ActionTrigger":
                case "ActionSendMessage":
                    {
                        var request = CreateWorldRequest(scriptRef, node, p);
                        _host.OnWorldAction(request);
                        if (IsCurrent(scriptRef, execution) && ScriptActionArgs.Text(request.Args, "TriggerLabel") is { } label)
                            DeliverMessage(GetDispatchMessageClass(node.ClassName, request.Args), label, scriptRef,
                                request.Args, deferExecution: true);
                        break;
                    }

                case "ActionExitScript":
                    {
                        int? targetRef = ResolveScript(p, "targetScript", "ScriptLabel");
                        if (targetRef is null &&
                            (p.GetValueOrDefault("targetScript") is not int targetExport || targetExport == 0) &&
                            ScriptActionArgs.Text(p, "targetScript", "ScriptLabel") is null)
                            targetRef = scriptRef;
                        if (targetRef is int target)
                        {
                            Finish(target, discardQueued: true);
                            if (target == scriptRef) return;
                        }
                        break;
                    }

                case "ActionBlockingExecuteScript":
                    if (ResolveScript(p, "targetScript", "ScriptLabel") is int child &&
                        CanWaitFor(scriptRef, child))
                    {
                        bool admitted = Admit(child, execution.Message, explicitCall: true);
                        if (!_active.ContainsKey(child)) break;
                        execution.WaitingOnScript = child;
                        if (admitted) Schedule(0, child, _active[child].Token);
                        return;
                    }
                    break;

                case "ActionNonBlockingExecuteScript":
                case "ActionExecuteScript":
                case "ActionTriggerScript":
                    {
                        if (ResolveScript(p, "targetScript", "ScriptLabel") is int targetRef &&
                            Admit(targetRef, execution.Message, explicitCall: node.ClassName == "ActionNonBlockingExecuteScript"))
                            Schedule(0, targetRef, _active[targetRef].Token);
                        break;
                    }

                case "ActionEnableScript":
                case "ActionDisableScript":
                    {
                        if (ResolveScript(p, "targetScript", "Target") is int targetRef)
                            _enabled[targetRef] = node.ClassName.Equals("ActionEnableScript", StringComparison.OrdinalIgnoreCase);
                        break;
                    }

                case "ActionScriptNote":
                case "ActionLog":
                    break;

                default:
                    _host.OnWorldAction(CreateWorldRequest(scriptRef, node, p));
                    if (IsCurrent(scriptRef, execution) && !SupportsAction(node.ClassName))
                        _host.OnUnimplementedAction(scriptRef, actionRef, node.ClassName);
                    break;
            }

            if (!IsCurrent(scriptRef, execution)) return;
        }

        Schedule(0, scriptRef, token);
    }

    private bool IsCurrent(int scriptRef, Execution execution) =>
        _active.GetValueOrDefault(scriptRef) == execution;

    private void Finish(int scriptRef, bool discardQueued = false)
    {
        if (discardQueued || !_enabled.GetValueOrDefault(scriptRef))
            _queued.Remove(scriptRef);

        if (!_active.Remove(scriptRef)) return;
        foreach (var (parent, execution) in _active)
        {
            if (execution.WaitingOnScript != scriptRef) continue;
            execution.WaitingOnScript = null;
            Schedule(0, parent, execution.Token);
        }

        if (_queued.TryGetValue(scriptRef, out var queue))
        {
            var next = queue.Dequeue();
            if (queue.Count == 0) _queued.Remove(scriptRef);
            if (Admit(scriptRef, next))
                Schedule(0, scriptRef, _active[scriptRef].Token);
        }
    }

    private bool CanWaitFor(int parent, int child)
    {
        int? next = child;
        while (next is int target)
        {
            if (target == parent) return false;
            next = _active.GetValueOrDefault(target)?.WaitingOnScript;
        }
        return true;
    }

    private int? ResolveScript(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (args.GetValueOrDefault(key) is int reference && _scripts.ContainsKey(reference))
                return reference;
            if (ScriptActionArgs.Text(args, key) is { } label &&
                (_scriptsByLabel.TryGetValue(label, out var target) || _scriptsByName.TryGetValue(label, out target)))
                return target;
        }
        return null;
    }

    private WorldActionRequest CreateWorldRequest(int scriptRef, ScriptActionNode node,
        IReadOnlyDictionary<string, object?> properties)
    {
        var args = NormalizeWorldArgs(node.ClassName, properties, _scripts[scriptRef].Label);
        if (node.Arrays.Count > 0)
        {
            var withArrays = new Dictionary<string, object?>(args, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, values) in node.Arrays)
                withArrays.TryAdd(name, values);
            args = withArrays;
        }
        var targets = new HashSet<int>();
        foreach (string key in ActorTargetKeys)
            AddTargets(args.GetValueOrDefault(key));
        if (IsMessageDispatch(node.ClassName))
            AddTargets(args.GetValueOrDefault("TriggerLabel"));

        foreach (string key in ActorTargetArrayKeys)
            if (node.Arrays.TryGetValue(key, out var references))
                targets.UnionWith(references.Where(reference => reference > 0));

        return new WorldActionRequest(TimeSeconds, scriptRef, node.ExportRef, node.ClassName, args, targets.ToArray());

        void AddTargets(object? value)
        {
            switch (value)
            {
                case int reference when reference > 0:
                    targets.Add(reference);
                    break;
                case string label when !string.IsNullOrWhiteSpace(label) &&
                    !label.Equals("None", StringComparison.OrdinalIgnoreCase):
                    targets.UnionWith(_host.ResolveActorsByLabel(label));
                    break;
            }
        }
    }

    internal static bool IsMessageDispatch(string actionClass) =>
        actionClass is "ActionSendTriggerMessage" or "ActionTriggerEvent" or "ActionTrigger" or "ActionSendMessage";

    internal static string? GetDispatchLabel(string actionClass, IReadOnlyDictionary<string, object?> args, string scriptLabel) =>
        !IsMessageDispatch(actionClass) ? null :
            ScriptActionArgs.Text(args, "TriggerLabel", "SenderLabel", "Event", "EventName", "EventLabel", "TargetLabel", "Target")
            ?? (actionClass == "ActionSendTriggerMessage" && !string.IsNullOrWhiteSpace(scriptLabel) ? scriptLabel : null);

    internal static string GetDispatchMessageClass(string actionClass, IReadOnlyDictionary<string, object?> args)
    {
        string? name = ScriptActionArgs.Text(args, "MessageClass_Name", "MessageClass", "MessageType_Name", "MessageType");
        return name is null ? (actionClass == "ActionSendMessage" ? "Message" : "MessageTrigger")
            : name[(name.LastIndexOf('.') + 1)..];
    }

    private static IReadOnlyDictionary<string, object?> NormalizeWorldArgs(string actionClass,
        IReadOnlyDictionary<string, object?> properties, string scriptLabel)
    {
        Dictionary<string, object?>? args = null;
        if (IsMessageDispatch(actionClass))
        {
            string? label = GetDispatchLabel(actionClass, properties, scriptLabel);
            string messageClass = GetDispatchMessageClass(actionClass, properties);
            Add("TriggerLabel", label);
            Add("MessageClass", messageClass);
            if (string.Equals(messageClass, "MessageTrigger", StringComparison.OrdinalIgnoreCase))
            {
                Add("Trigger", label);
                Add("Instigator", ScriptActionArgs.Text(properties, "Instigator") ?? scriptLabel);
            }
        }

        switch (actionClass)
        {
            case "ActionChangeSkinAtIndex":
                Alias("TargetLabel", "Target", "ActorLabel", "Object", "Actor", "Label");
                Alias("Index", "SkinIndex", "MaterialIndex", "SlotIndex");
                if (properties.GetValueOrDefault("Material") is int skinMatRef && skinMatRef > 0)
                {
                    Add("MaterialRef", skinMatRef);
                    if (!properties.ContainsKey("Material_Name") &&
                        !properties.ContainsKey("Skin_Name") &&
                        !properties.ContainsKey("Texture_Name"))
                    {
                        Add("Material_Name", $"#{skinMatRef}");
                    }
                }
                break;
            case "ActionSetMaterialSwitchIndex":
                Alias("Index", "SwitchIndex", "MaterialIndex", "SkinIndex", "Value");
                Alias("TargetLabel", "Target", "Object", "MaterialLabel");
                if (properties.GetValueOrDefault("Material") is int switchMatRef && switchMatRef > 0)
                {
                    Add("MaterialRef", switchMatRef);
                    if (!properties.ContainsKey("Material_Name") && !properties.ContainsKey("MaterialLabel"))
                        Add("MaterialLabel", $"#{switchMatRef}");
                }
                break;
            case "ActionEnableBathysphereModeForPlayer":
                Alias("EnableBathysphereMode", "BathysphereMode", "bEnableBathysphereMode", "bEnable", "Enable", "Enabled");
                break;
            case "ActionChangePressure":
                Alias("DesiredPressure", "Pressure", "TargetPressure", "NewPressure");
                break;
            case "ActionForcePlayerMove":
                Alias("MarkerLabel", "DestinationLabel", "TargetActorLabel", "TargetLabel", "Target");
                Alias("MarkerBoneName", "MarkerBone", "BoneName", "SocketName");
                break;
            case "ActionSetProperty":
                Alias("Object", "Target", "TargetLabel", "Actor", "ActorLabel");
                Alias("Property", "PropertyName");
                Alias("NewValue", "Value");
                break;
            case "ActionMoveMover":
            case "ActionSetMoverKeyframe":
                Alias("TargetLabel", "MoverLabel", "Mover", "MoverRef");
                Alias("KeyIndex", "KeyframeIndex", "Keyframe", "KeyNum", "Key", "TargetKey");
                Alias("MoveTime", "MoveTimeSeconds", "OverrideMoveTime", "Duration");
                break;
            case "ActionGiveItemsToPlayer":
            case "ActionRemoveItemsFromPlayer":
                if (properties.GetValueOrDefault("ItemClass") is int itemRef &&
                    ScriptActionArgs.Text(properties, "ItemClass_Name") is { } itemClass)
                {
                    Add("ItemClassRef", itemRef);
                    Add("ItemClass", itemClass);
                }
                else
                {
                    Alias("ItemClass", "ItemClass_Name", "InventoryClass_Name", "InventoryClass", "Item");
                }
                break;
            case "ActionChangeLevel":
                Alias("LevelName", "MapName", "URL", "TargetLevel");
                break;
            case "ActionDisablePlayerMovement":
                if (!properties.ContainsKey("DisableMovement")) Add("DisableMovement", false);
                break;
            case "ActionPlayAnimation":
                if (!properties.ContainsKey("AnimationRate")) Add("AnimationRate", 1f);
                break;
            case "ActionToggleSecurityCameraSpotlight":
                if (!properties.ContainsKey("SpotlightOn")) Add("SpotlightOn", false);
                break;
        }
        return args ?? properties;

        void Alias(string name, params string[] alternatives)
        {
            if (properties.ContainsKey(name)) return;
            foreach (string alternative in alternatives)
            {
                if (!properties.TryGetValue(alternative, out var value) || value is null) continue;
                Add(name, value);
                return;
            }
        }

        void Add(string key, object? value)
        {
            if (value is null || Equals(properties.GetValueOrDefault(key), value)) return;
            args ??= new Dictionary<string, object?>(properties, StringComparer.OrdinalIgnoreCase);
            args[key] = value;
        }
    }

    private static string? FactKey(IReadOnlyDictionary<string, object?> args)
    {
        if (ScriptActionArgs.Text(args, "Slot1") is { } slot1)
            return EncodeFact(slot1, ScriptActionArgs.Text(args, "Slot2"), ScriptActionArgs.Text(args, "Slot3"));
        return ScriptActionArgs.Text(args, "Fact", "FactName", "FactLabel", "Key", "lhs") is { } fact
            ? EncodeFact(fact, null, null) : null;
    }

    private ScriptFactHistory? FindFact(IReadOnlyDictionary<string, object?> args)
    {
        if (FactKey(args) is not { } key) return null;
        if (_facts.TryGetValue(key, out var fact)) return fact;

        string? slot1 = ScriptActionArgs.Text(args, "Slot1");
        if (slot1 is null || ScriptActionArgs.Text(args, "Slot3") is not null) return null;
        string prefix = ScriptActionArgs.Text(args, "Slot2") is null ? $"\u001F{slot1.Length}:{slot1}" : key;
        foreach (var (candidate, history) in _facts)
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return history;
        return null;
    }

    private static string EncodeFact(string slot1, string? slot2, string? slot3)
    {
        const char separator = '\u001F';
        if (slot2 is null && slot3 is null)
            return slot1.StartsWith(separator) ? separator + slot1 : slot1;
        return $"{separator}{slot1.Length}:{slot1}{slot2?.Length ?? 0}:{slot2}{slot3}";
    }

    private void SetResult(IReadOnlyDictionary<string, object?> args, object? value)
    {
        string? destination = ScriptActionArgs.Text(args, "lhs", "ResultVariable", "DestinationVariable",
            "Destination", "OutputVariable", "VariableName", "Variable", "StoreIn", "Result", "Target");
        if (destination is not null) Assign(destination, value, parse: false);
    }

    private void Assign(string variable, object? value, bool parse = true)
    {
        if (value is null) _globals.Remove(variable);
        else _globals[variable] = parse ? ParseScalar(value) : value;
    }

    private bool HasBoundValue(ScriptActionNode node, string property) => node.Bindings.Any(binding =>
        binding.PropertyName.Equals(property, StringComparison.OrdinalIgnoreCase) &&
        (binding.ActionRef is int || binding.Variable is { } name && _globals.ContainsKey(name)));

    private IReadOnlyDictionary<string, object?> ResolveProperties(ScriptActionNode node, MessageContext? message, int depth = 0)
    {
        if (node.Bindings.Count == 0 || depth >= ValueDepthLimit) return node.Properties;

        var resolved = new Dictionary<string, object?>(node.Properties, StringComparer.OrdinalIgnoreCase);
        foreach (var binding in node.Bindings)
        {
            if (binding.ActionRef is int child && _nodes.TryGetValue(child, out var source))
            {
                if (IsTest(source.ClassName))
                    resolved[binding.PropertyName] = EvaluateTest(child, message, depth + 1);
                else if (TryResolveValue(source.ClassName, ResolveProperties(source, message, depth + 1), message, out var value))
                    resolved[binding.PropertyName] = value;
            }
            else if (binding.Variable is { } variable && _globals.TryGetValue(variable, out var value))
            {
                resolved[binding.PropertyName] = value;
            }
            else if (binding.Variable is { } operation &&
                binding.PropertyName.Equals("logicOp", StringComparison.OrdinalIgnoreCase) &&
                !resolved.ContainsKey("logicOp"))
            {
                resolved[binding.PropertyName] = operation;
            }
        }
        return resolved;
    }

    private bool TryResolveValue(string actionClass, IReadOnlyDictionary<string, object?> args,
        MessageContext? message, out object? value)
    {
        switch (actionClass)
        {
            case "ActionGetLevelLabel":
                value = _levelLabel;
                return true;
            case "ActionGetMessageValue":
                var field = ScriptActionArgs.Text(args, "Property", "MessageField", "FieldName", "Field", "ValueName", "MessageValue", "rhs");
                if (message is not null && field is not null)
                {
                    if (message.Fields.TryGetValue(field, out value)) return true;
                    if (field.Equals("SourceRef", StringComparison.OrdinalIgnoreCase))
                    {
                        value = message.SourceRef;
                        return true;
                    }
                }
                break;
            case "ActionGetNumItemsInPlayersInventory":
                value = _host.GetPlayerInventoryCount(
                    ScriptActionArgs.Text(args, "ItemClass_Name", "ItemClass", "InventoryClass_Name", "Item") ?? "");
                return true;
            case "ActionGetProperty":
            case "ActionGetNumAIsInSpawnZone":
            case "ActionGetNumItemsInContainer":
                return _host.TryGetWorldActionValue(actionClass, args, out value);
            case "ActionRandomNumber":
                double minimum = Math.Clamp(ScriptActionArgs.Number(args, 0, "Minimum"), -float.MaxValue, float.MaxValue);
                double maximum = Math.Clamp(ScriptActionArgs.Number(args, 1, "Maximum"), -float.MaxValue, float.MaxValue);
                value = (float)(minimum + Random.Shared.NextDouble() * (maximum - minimum));
                return true;
            case "ActionFactDuration":
            case "ActionFactTotalDuration":
            case "ActionFactTimesAsserted":
                var fact = FindFact(args);
                value = actionClass switch
                {
                    "ActionFactDuration" => (object)(fact is null ? 0d : TimeSeconds - fact.LastAssertedAt),
                    "ActionFactTotalDuration" => (object)(fact is null ? 0d : TimeSeconds - fact.FirstAssertedAt),
                    _ => fact?.AssertionCount ?? 0
                };
                return true;
            case "ActionGetConceptKnowledge":
                string? conceptKey = ScriptActionArgs.Text(args, "Concept", "ConceptName", "Concept_Name");
                value = conceptKey is not null && _conceptKnowledge.TryGetValue(conceptKey, out var knowledge)
                    ? knowledge
                    : 0f;
                return true;
        }
        value = null;
        return false;
    }

    private static bool IsTest(string actionClass) =>
        actionClass.EndsWith("Statement", StringComparison.OrdinalIgnoreCase) || actionClass == "ActionTestFact";

    private bool? EvaluateTest(int testRef, MessageContext? message, int depth)
    {
        if (depth >= ValueDepthLimit || !_nodes.TryGetValue(testRef, out var node)) return null;

        var properties = ResolveProperties(node, message, depth);
        switch (node.ClassName)
        {
            case "AndStatement":
            case "OrStatement":
                bool conjunction = node.ClassName == "AndStatement";
                if (node.Arrays.TryGetValue(conjunction ? "testsAnd" : "testsOr", out var tests) && tests.Count > 0)
                    return CombineTests(tests, message, depth, conjunction);
                bool? lhs = ScriptActionArgs.Boolean(properties.GetValueOrDefault("lhs"));
                bool? rhs = ScriptActionArgs.Boolean(properties.GetValueOrDefault("rhs"));
                return conjunction ? lhs & rhs : lhs | rhs;
            case "NotStatement":
                var test = properties.GetValueOrDefault("Test") ?? properties.GetValueOrDefault("Statement");
                if (test is null && node.Arrays.TryGetValue("testsOr", out var nestedTests) && nestedTests.Count == 1)
                    test = nestedTests[0];
                return test is int nested ? !EvaluateTest(nested, message, depth + 1)
                    : !ScriptActionArgs.Boolean(properties.GetValueOrDefault("rhs"));
            case "FactStatement":
            case "ActionTestFact":
                return FactKey(properties) is { } fact && _facts.ContainsKey(fact);
        }

        var left = properties.GetValueOrDefault("lhs");
        if (!HasBoundValue(node, "lhs") && left is string variable)
            left = _globals.GetValueOrDefault(variable);
        if (left is null) return false;
        object? right = properties.TryGetValue("rhs", out var rhsObj) ? rhsObj : false;
        string? op = properties.GetValueOrDefault("logicOp")?.ToString();
        int? comparison = Compare(left, right);
        return op?.ToUpperInvariant() switch
        {
            "0" or "<" or "LOGICOP_LESS" => comparison < 0,
            "1" or "<=" or "LOGICOP_LESSEQUAL" => comparison <= 0,
            "3" or "!=" or "LOGICOP_NOTEQUAL" => comparison != 0,
            "4" or ">=" or "LOGICOP_GREATEREQUAL" => comparison >= 0,
            "5" or ">" or "LOGICOP_GREATER" => comparison > 0,
            _ => comparison == 0
        };
    }

    private bool? CombineTests(IReadOnlyList<int> tests, MessageContext? message, int depth, bool conjunction)
    {
        bool invalid = false;
        foreach (int child in tests)
        {
            bool? result = EvaluateTest(child, message, depth + 1);
            if (result == !conjunction) return !conjunction;
            if (!result.HasValue) invalid = true;
        }
        return invalid ? null : conjunction;
    }

    private static int? Compare(object left, object? right)
    {
        if (left is bool || right is bool)
            return ScriptActionArgs.Boolean(left) is bool a && ScriptActionArgs.Boolean(right) is bool b && a == b
                ? 0 : null;
        if (decimal.TryParse(Convert.ToString(left, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var exact) &&
            decimal.TryParse(Convert.ToString(right, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var otherExact))
            return exact.CompareTo(otherExact);
        if (ScriptActionArgs.TryNumber(left, out double number) && ScriptActionArgs.TryNumber(right, out double otherNumber))
            return number.CompareTo(otherNumber);
        if (left is string text && right is string other)
            return string.CompareOrdinal(text, other);
        return Equals(left, right) ? 0 : null;
    }

    private static object RestoreScalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out int integer) => integer,
        JsonValueKind.Number when value.TryGetInt64(out long integer) => integer,
        JsonValueKind.Number when value.TryGetDouble(out double number) => number,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => value.GetString() ?? "",
        _ => value
    };

    private static object ParseScalar(object? raw)
    {
        if (raw is bool or byte or int or long or float or double or decimal) return raw;
        string s = raw?.ToString()?.Trim() ?? "";
        if (s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv)) return iv;
        return s;
    }
}

internal static class ScriptActionArgs
{
    public static string? Text(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
            if (args.GetValueOrDefault(key) is string text && !string.IsNullOrWhiteSpace(text) &&
                !text.Equals("None", StringComparison.OrdinalIgnoreCase))
                return text;
        return null;
    }

    public static bool? Boolean(object? raw) => bool.TryParse(raw?.ToString(), out bool value)
        ? value
        : TryNumber(raw, out double number) ? number != 0 : null;

    public static double Number(IReadOnlyDictionary<string, object?> args, double fallback, params string[] keys)
    {
        foreach (string key in keys)
            if (TryNumber(args.GetValueOrDefault(key), out double value))
                return value;
        return fallback;
    }

    public static bool TryNumber(object? raw, out double value) =>
        double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}
