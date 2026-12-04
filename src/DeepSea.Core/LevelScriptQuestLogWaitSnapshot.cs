using System.Text.Json;

namespace DeepSea.Core;

public sealed record QuestLogWaitLoopSnapshot(double StartTime, int? Counter, int Last, string CounterName);

public sealed record QuestLogWaitFrameSnapshot(int BranchRef, IReadOnlyList<int> Actions, int NextIndex,
    QuestLogWaitLoopSnapshot? Loop);

public sealed record QuestLogWaitMessageSnapshot(int? SourceRef, IReadOnlyDictionary<string, object?> Fields);

public sealed record QuestLogWaitExecutionSnapshot(int ScriptRef, IReadOnlyList<QuestLogWaitFrameSnapshot> Frames,
    QuestLogWaitMessageSnapshot? Message, IReadOnlyList<QuestLogWaitMessageSnapshot> Queued,
    int? WaitingOnScript, WorldActionRequest? QuestLogWait, double Deadline);

public sealed partial class LevelScriptRuntime
{
    private QuestLogWaitExecutionSnapshot[]? CaptureQuestLogWaitExecutions()
    {
        var scripts = _active.Where(entry => entry.Value.WaitingOnWorld?.ActionClass == "ActionWaitForQuestLogToFinish")
            .Select(entry => entry.Key).ToHashSet();
        if (scripts.Count == 0) return null;

        // A blocking parent must resume with the child it was waiting for.
        bool expanded;
        do
        {
            expanded = false;
            foreach (var (script, execution) in _active)
                if (execution.WaitingOnScript is int child && scripts.Contains(child))
                    expanded |= scripts.Add(script);
        }
        while (expanded);

        return scripts.Select(script =>
        {
            var execution = _active[script];
            var message = execution.Message;
            return new QuestLogWaitExecutionSnapshot(script, execution.CaptureFrames(),
                message is null ? null : SaveMessage(message),
                _queued.TryGetValue(script, out var queue) ? queue.Select(SaveMessage).ToArray() : [],
                execution.WaitingOnScript, execution.WaitingOnWorld, execution.WaitDeadline);
        }).ToArray();
    }

    private void RestoreQuestLogWaitExecutions(IReadOnlyList<QuestLogWaitExecutionSnapshot>? snapshots)
    {
        if (snapshots is null) return;
        foreach (var snapshot in snapshots)
        {
            if (!_scripts.TryGetValue(snapshot.ScriptRef, out var script) || snapshot.Frames.Count == 0 ||
                snapshot.Frames.Any(frame => frame.NextIndex < 0 || frame.NextIndex > frame.Actions.Count))
                continue;

            var execution = new Execution(script.ActionRefs,
                snapshot.Message is null ? null : ReadMessage(snapshot.Message));
            execution.RestoreFrames(snapshot.Frames);
            execution.WaitingOnScript = snapshot.WaitingOnScript;
            if (snapshot.QuestLogWait is { ActionClass: "ActionWaitForQuestLogToFinish" } wait &&
                _nodes.TryGetValue(wait.ActionRef, out var node) && node.ClassName == wait.ActionClass)
            {
                execution.WaitingOnWorld = wait with { Args = ReadFields(wait.Args) };
                execution.WaitDeadline = double.IsFinite(snapshot.Deadline) ? snapshot.Deadline : TimeSeconds;
                // The story snapshot replays an active log when the map reloads.
                execution.RefreshQuestLogDeadline = !new[] { "TimeoutSeconds", "TimeOut", "Timeout" }
                    .Any(key => ScriptActionArgs.TryNumber(execution.WaitingOnWorld.Args.GetValueOrDefault(key), out _));
            }
            if (!_active.TryAdd(script.ExportRef, execution)) continue;
            if (snapshot.Queued.Count > 0)
                _queued[script.ExportRef] = new Queue<MessageContext>(snapshot.Queued.Select(ReadMessage));
        }

        foreach (var (script, execution) in _active)
        {
            if (execution.WaitingOnScript is int child && _active.ContainsKey(child)) continue;
            execution.WaitingOnScript = null;
            Schedule(0, script, execution.Token);
        }
    }

    private static QuestLogWaitMessageSnapshot SaveMessage(MessageContext message) =>
        new(message.SourceRef, message.Fields);

    private static MessageContext ReadMessage(QuestLogWaitMessageSnapshot snapshot) =>
        new(snapshot.SourceRef, ReadFields(snapshot.Fields));

    private static IReadOnlyDictionary<string, object?> ReadFields(IReadOnlyDictionary<string, object?> fields) =>
        fields.ToDictionary(entry => entry.Key,
            entry => entry.Value is JsonElement json ? RestoreScalar(json) : entry.Value, StringComparer.OrdinalIgnoreCase);
}
