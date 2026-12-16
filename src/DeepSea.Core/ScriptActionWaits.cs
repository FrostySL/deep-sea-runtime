namespace DeepSea.Core;

/// <summary>Tracks the world conditions that let a suspended level script resume.</summary>
public sealed class ScriptActionWaits(
    CutsceneDirector cutscenes, RadioLogAndViewTriggerDirector story, WorldEffectsDirector effects)
{
    private readonly List<long> _startedSequenceIds = new();
    private readonly Dictionary<(int ScriptRef, int ActionRef), (WorldActionRequest Request, long[] SequenceIds)> _sequenceWaits = new();
    private readonly HashSet<int> _completedForceMoveRefs = new();
    private readonly HashSet<string> _completedGoals = new(StringComparer.OrdinalIgnoreCase);

    public bool DispatchCutsceneAction(WorldActionRequest request)
    {
        _startedSequenceIds.Clear();
        bool handled = cutscenes.HandleWorldAction(request);
        string? flag = request.ActionClass switch
        {
            "ActionPlayAnimation" => "bWaitForCompletion",
            "ActionPlayScriptedHandAnimation" => "WaitForAnimationToFinish",
            _ => null
        };
        if (_startedSequenceIds.Count > 0 && flag is not null &&
            request.Args.TryGetValue(flag, out var value) && bool.TryParse(value?.ToString(), out bool wait) && wait)
        {
            _sequenceWaits[(request.ScriptRef, request.ActionRef)] = (request, _startedSequenceIds.ToArray());
        }
        return handled;
    }

    public void RecordSequenceStarted(long sequenceId) => _startedSequenceIds.Add(sequenceId);

    public void RecordForcedMoveStarted(int actionRef) => _completedForceMoveRefs.Remove(actionRef);

    public void RecordForcedMoveCompleted(int actionRef) => _completedForceMoveRefs.Add(actionRef);

    public void RecordMovementGoalReached(string enemyLabel, string? goalName)
    {
        if (!string.IsNullOrWhiteSpace(goalName))
            _completedGoals.Add(goalName);
        if (!string.IsNullOrWhiteSpace(enemyLabel))
            _completedGoals.Add(enemyLabel);
    }

    public double? GetExpectedDuration(WorldActionRequest request, double? radioLogDuration,
        Func<IReadOnlyList<long>, double> getDoorSequenceDuration)
    {
        if (request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie" &&
            cutscenes.GetExpectedMovieDuration(request) is double movieDuration)
            return movieDuration;

        if (request.ActionClass == "ActionWaitForQuestLogToFinish" && !story.IsWorldActionComplete(request))
            return radioLogDuration;

        if (request.ActionClass == "ActionPlayAnimation" && FindSequenceIds(request) is { } sequenceIds)
        {
            double duration = getDoorSequenceDuration(sequenceIds);
            if (duration > 0) return duration;
        }

        return cutscenes.GetExpectedHandActionDuration(request);
    }

    public bool IsComplete(WorldActionRequest request, bool playerOnFloor)
    {
        if (story.IsWorldActionComplete(request) || cutscenes.IsWorldActionComplete(request))
            return true;

        if (request.ActionClass.Equals("ActionForcePlayerMove", StringComparison.OrdinalIgnoreCase))
            return _completedForceMoveRefs.Contains(request.ActionRef);

        if (request.ActionClass.Equals("ActionWaitUntilActorHasLanded", StringComparison.OrdinalIgnoreCase))
            return playerOnFloor;

        if (request.ActionClass.Equals("ActionPlayEffectAndWaitForStart", StringComparison.OrdinalIgnoreCase))
            return effects.HasEffectStarted(request);

        if (request.ActionClass.Equals("ActionStopScriptedHandAnimationSequence", StringComparison.OrdinalIgnoreCase))
            return !cutscenes.ActiveSequenceActors.Any(actor => actor.IsFirstPersonHands);

        if (request.ActionClass.Equals("ActionWaitForGoal", StringComparison.OrdinalIgnoreCase))
        {
            string? goal = request.Args.TryGetValue("GoalName", out var goalName) ? goalName?.ToString() : null;
            string? target = request.Args.TryGetValue("Target", out var targetLabel) ? targetLabel?.ToString()
                : (request.Args.TryGetValue("AILabel", out var aiLabel) ? aiLabel?.ToString() : null);
            return (!string.IsNullOrWhiteSpace(goal) && _completedGoals.Contains(goal)) ||
                   (!string.IsNullOrWhiteSpace(target) && _completedGoals.Contains(target));
        }

        if (request.ActionClass is "ActionPlayAnimation" or "ActionPlayScriptedHandAnimation")
        {
            var sequenceIds = FindSequenceIds(request);
            return sequenceIds is null || !cutscenes.ActiveSequenceActors.Any(actor => sequenceIds.Contains(actor.SequenceId));
        }

        return false;
    }

    private long[]? FindSequenceIds(WorldActionRequest request) =>
        // The same script action can run again with a new request.
        _sequenceWaits.TryGetValue((request.ScriptRef, request.ActionRef), out var wait) &&
        ReferenceEquals(wait.Request, request) ? wait.SequenceIds : null;
}
