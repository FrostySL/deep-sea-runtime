using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ActiveSequenceActor(int ActorRef, string ActorLabel, string ClipName, bool Loop, float ElapsedSeconds)
{
    public long SequenceId { get; init; }
    public bool IsScriptedSequence { get; init; }
    public bool RunNow { get; init; }
    public float? TweenSeconds { get; init; }
    public float AnimationRate { get; init; } = 1f;
    public bool HoldFinalPose { get; init; }
    public bool IsFirstPersonHands { get; init; }
}
public sealed record CutsceneCue(string Key, string Text, float RemainingSeconds)
{
    public float FadeOutSeconds { get; init; } = 0.25f;
    public float Opacity => FadeOutSeconds > 0 ? Math.Clamp(RemainingSeconds / FadeOutSeconds, 0, 1) : 1;
}
public sealed record CutsceneObjective(string Key, string Text, bool Completed);
public sealed record CutsceneHudSnapshot(
    float FadeAlpha, Vector3 FadeColor, bool IsLetterboxed, bool IsPlayerInputLocked,
    CutsceneCue? ActiveSubtitle, CutsceneObjective? CurrentObjective, CutsceneCue? ActiveTrainingTip,
    string? PendingMoviePath);

public sealed class CutsceneDirector
{
    private enum SequenceChannel { World, HandAnimation, HandSequence }

    private sealed record Sequence(ActiveSequenceActor Actor, float? Duration);
    private sealed record Fade(
        float OriginAlpha, float TargetAlpha, Vector3 OriginColor, Vector3 TargetColor,
        float Duration, float Elapsed = 0);

    private readonly LocalizationReader? _localization;
    private readonly Dictionary<string, string> _movies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int Ref, string Label, SequenceChannel Channel), Sequence> _sequences = new();
    private readonly Queue<CutsceneCue> _subtitles = new();
    private readonly Queue<CutsceneCue> _tips = new();
    private readonly HashSet<string> _inputContexts = new(StringComparer.OrdinalIgnoreCase);
    private Fade? _fade;
    private long _nextSequenceId;

    public CutsceneDirector(LocalizationReader? localization = null, string? contentDirectory = null)
    {
        _localization = localization;
        if (contentDirectory is not null)
            foreach (string path in DiscoverMovies(contentDirectory))
                _movies.TryAdd(Path.GetFileNameWithoutExtension(path), path);
    }

    public event Action<ActiveSequenceActor>? SequenceStarted;
    public event Action<ActiveSequenceActor>? SequenceStopped;
    public event Action<string>? MovieRequested;
    public event Action<string>? MovieCancelled;

    public float FadeAlpha { get; private set; }
    public Vector3 FadeColor { get; private set; }
    public bool IsLetterboxed { get; private set; }
    public bool IsPlayerInputLocked => _inputContexts.Count != 0;
    public CutsceneCue? ActiveSubtitle { get; private set; }
    public CutsceneCue? ActiveTrainingTip { get; private set; }
    public CutsceneObjective? CurrentObjective { get; private set; }
    public string? PendingMoviePath { get; private set; }
    public IReadOnlyList<ActiveSequenceActor> ActiveSequenceActors => _sequences.Values.Select(value => value.Actor).ToArray();

    public CutsceneHudSnapshot CaptureHudSnapshot() => new(
        FadeAlpha, FadeColor, IsLetterboxed, IsPlayerInputLocked,
        ActiveSubtitle, CurrentObjective, ActiveTrainingTip, PendingMoviePath);

    public static IReadOnlyList<string> DiscoverMovies(string contentDirectory)
    {
        string directory = Path.GetFullPath(Path.Combine(contentDirectory, "BinkMovies"));
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).Where(path => Path.GetExtension(path).Equals(".bik", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();
    }

    public bool RequestMovie(string name)
    {
        string key = Path.GetFileName(name);
        if (Path.GetExtension(key).Equals(".bik", StringComparison.OrdinalIgnoreCase))
            key = Path.GetFileNameWithoutExtension(key);
        if (!_movies.TryGetValue(key, out var path)) return false;
        if (PendingMoviePath is not null) return false;
        PendingMoviePath = path;
        MovieRequested?.Invoke(path);
        return true;
    }

    public bool CompleteMovie(string path)
    {
        if (PendingMoviePath is null || !PendingMoviePath.Equals(path, StringComparison.Ordinal)) return false;
        PendingMoviePath = null;
        return true;
    }

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionCinematicFadeView":
                StartFade(args);
                return true;
            case "ActionSetOrUnsetInputContext":
                {
                    string context = ScriptActionArgs.Text(args, "InputContext", "Context") ?? "";
                    if (ReadFlag(args, !ReadFlag(args, false, "Unset", "Unlock"), "Set", "bSet", "LockInput", "Enabled"))
                        _inputContexts.Add(context);
                    else
                        _inputContexts.Remove(context);
                    return true;
                }
            case "ActionPlayAnimation":
            case "ActionControlScriptedSequence":
            case "ActionPlayScriptedHandAnimation":
            case "ActionStartScriptedHandAnimationSequence":
            case "ActionStopScriptedHandAnimationSequence":
                return UpdateSequences(request);
            case "ActionAISpeech":
                if (ReadFlag(args, false, "bStopSpeech", "StopSpeech"))
                {
                    ActiveSubtitle = null;
                    _subtitles.Clear();
                    return true;
                }
                return QueueCue(args, isSubtitle: true);
            case "ActionShowTrainingMessage":
                return QueueCue(args, isSubtitle: false);
            case "ActionInitiateQuest":
            case "ActionCompleteQuest":
                {
                    string? key = ScriptActionArgs.Text(args, "QuestKey", "QuestName", "Quest", "QuestLabel", "Objective", "Label");
                    if (key is null && request.ActionClass == "ActionCompleteQuest") key = CurrentObjective?.Key;
                    if (key is null) return false;
                    string text = ScriptActionArgs.Text(args, "ObjectiveText", "Text")
                        ?? (CurrentObjective is { } current && current.Key.Equals(key, StringComparison.OrdinalIgnoreCase)
                            ? current.Text : _localization?.TryGetQuestText(key))
                        ?? LocalizationReader.MakeReadable(key);
                    CurrentObjective = new CutsceneObjective(key, text, request.ActionClass == "ActionCompleteQuest");
                    return true;
                }
            case "ActionPlayMovie":
            case "ActionPlayBinkMovie":
                return ScriptActionArgs.Text(args, "Movie", "MovieName", "Path") is { } movie && RequestMovie(movie);
            default:
                return false;
        }
    }

    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));

        if (_fade is { } fade)
        {
            float elapsed = Math.Min(fade.Duration, fade.Elapsed + dt);
            float progress = elapsed / fade.Duration;
            FadeAlpha = fade.OriginAlpha + (fade.TargetAlpha - fade.OriginAlpha) * progress;
            FadeColor = Vector3.Lerp(fade.OriginColor, fade.TargetColor, progress);
            _fade = elapsed >= fade.Duration ? null : fade with { Elapsed = elapsed };
        }

        foreach (var key in _sequences.Keys.ToArray())
        {
            if (!_sequences.TryGetValue(key, out var sequence)) continue;
            var actor = sequence.Actor with
            {
                ElapsedSeconds = Math.Min(float.MaxValue, sequence.Actor.ElapsedSeconds + dt)
            };
            if (!actor.Loop && sequence.Duration is float duration && actor.ElapsedSeconds >= duration)
                StopSequence(key, actor with { ElapsedSeconds = duration });
            else
                _sequences[key] = sequence with { Actor = actor };
        }

        ActiveSubtitle = AdvanceCue(ActiveSubtitle, _subtitles, dt);
        ActiveTrainingTip = AdvanceCue(ActiveTrainingTip, _tips, dt);
    }

    public bool CompleteSequence(int actorRef, string actorLabel)
    {
        var key = SequenceKey(actorRef, actorLabel, SequenceChannel.World);
        if (!_sequences.ContainsKey(key))
            key = SequenceKey(actorRef, actorLabel, SequenceChannel.HandAnimation);
        if (!_sequences.TryGetValue(key, out var sequence)) return false;
        StopSequence(key, sequence.Actor);
        return true;
    }

    public bool CompleteSequence(ActiveSequenceActor actor)
    {
        if (actor.IsFirstPersonHands && actor.IsScriptedSequence) return false;
        var channel = actor.IsFirstPersonHands ? SequenceChannel.HandAnimation : SequenceChannel.World;
        var key = SequenceKey(actor.ActorRef, actor.ActorLabel, channel);
        if (!_sequences.TryGetValue(key, out var sequence) || sequence.Actor.SequenceId != actor.SequenceId)
            return false;
        StopSequence(key, sequence.Actor);
        return true;
    }

    public void SkipActiveCutscene()
    {
        var actors = _sequences.Values.Select(sequence => sequence.Actor).ToArray();
        string? movie = PendingMoviePath;
        _sequences.Clear();
        _subtitles.Clear();
        _tips.Clear();
        ActiveSubtitle = null;
        ActiveTrainingTip = null;
        PendingMoviePath = null;
        _inputContexts.Clear();
        _fade = null;
        FadeAlpha = 0;
        FadeColor = Vector3.Zero;
        IsLetterboxed = false;
        foreach (var actor in actors) SequenceStopped?.Invoke(actor);
        if (movie is not null) MovieCancelled?.Invoke(movie);
    }

    private void StartFade(IReadOnlyDictionary<string, object?> args)
    {
        float alpha = (float)Math.Clamp(ScriptActionArgs.Number(args, 1,
            "TargetAlpha", "FadeAlphaEnd", "fadeAlphaEnd", "FadeAlpha", "Alpha"), 0, 1);
        FadeAlpha = (float)Math.Clamp(ScriptActionArgs.Number(args, FadeAlpha, "FadeAlphaStart", "fadeAlphaStart"), 0, 1);
        float duration = ReadDuration(args, 0);
        Vector3? color = ReadColor(args.GetValueOrDefault("FadeColor") ?? args.GetValueOrDefault("Color"));
        Vector3? origin = ReadColor(args.GetValueOrDefault("fadeStart"));
        Vector3? target = ReadColor(args.GetValueOrDefault("fadeEnd"));
        FadeColor = origin ?? color ?? target ?? FadeColor;
        Vector3 targetColor = target ?? color ?? FadeColor;
        IsLetterboxed = ReadFlag(args, IsLetterboxed, "Letterbox", "IsLetterboxed", "bLetterbox");
        _fade = duration > 0 ? new Fade(FadeAlpha, alpha, FadeColor, targetColor, duration) : null;
        if (_fade is null)
        {
            FadeAlpha = alpha;
            FadeColor = targetColor;
        }
    }

    private static Vector3? ReadColor(object? value) => value switch
    {
        Vector3 rgb when float.IsFinite(rgb.X) && float.IsFinite(rgb.Y) && float.IsFinite(rgb.Z) =>
            Vector3.Clamp(rgb, Vector3.Zero, Vector3.One),
        UnrealColor color => new Vector3(color.R, color.G, color.B) / 255,
        _ => null
    };

    private bool UpdateSequences(WorldActionRequest request)
    {
        var args = request.Args;
        string label = ScriptActionArgs.Text(args, "ActorLabel", "TargetLabel", "Target", "Actor", "Object", "Label") ?? "";
        if (request.ActionClass == "ActionStopScriptedHandAnimationSequence")
        {
            StopHandSequences(request.TargetActorRefs, label);
            return true;
        }

        var channel = request.ActionClass switch
        {
            "ActionPlayScriptedHandAnimation" => SequenceChannel.HandAnimation,
            "ActionStartScriptedHandAnimationSequence" => SequenceChannel.HandSequence,
            _ => SequenceChannel.World
        };
        bool hands = channel != SequenceChannel.World;
        string? clip = (hands ? ScriptActionArgs.Text(args, "HandAnimation") : null) ??
            ScriptActionArgs.Text(args, "ClipName", "Animation", "AnimationName", "AnimName",
                "SequenceName", "Sequence", "ScriptedSequence_Name", "ScriptedSequence");
        string? command = ScriptActionArgs.Text(args, "Command", "Operation", "Control");
        bool stop = ReadFlag(args, false, "Stop", "bStop") ||
            string.Equals(command, "Stop", StringComparison.OrdinalIgnoreCase);
        bool scripted = channel == SequenceChannel.HandSequence || request.ActionClass == "ActionControlScriptedSequence";
        if (!stop && !scripted && clip is null) return false;

        double tween = ReadFlag(args, true, "UseProvidedTweenTime")
            ? ScriptActionArgs.Number(args, -1, "ProvidedTweenTime", "TweenTime")
            : ScriptActionArgs.Number(args, -1, "TweenTime");
        if (hands && tween < 0)
            tween = ScriptActionArgs.Number(args, -1, "EaseIn");
        double endBehavior = ScriptActionArgs.Number(args, -1, "EndBehavior");
        string? endBehaviorName = ScriptActionArgs.Text(args, "EndBehavior");
        bool loop = ReadFlag(args, endBehavior == 1 ||
            string.Equals(endBehaviorName, "EndBehavior_Loop", StringComparison.OrdinalIgnoreCase), "Loop", "bLoop", "Looping");
        bool hold = endBehavior == 3 ||
            string.Equals(endBehaviorName, "EndBehavior_Hold", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(endBehaviorName, "Hold", StringComparison.OrdinalIgnoreCase);
        float rate = (float)Math.Clamp(ScriptActionArgs.Number(args, 1, "AnimationRate"), -float.MaxValue, float.MaxValue);
        float duration = ReadDuration(args, -1);

        IEnumerable<int> targets = request.TargetActorRefs.Count > 0
            ? request.TargetActorRefs.Distinct()
            : hands || label.Length > 0 ? new[] { 0 } : Array.Empty<int>();
        bool handled = false;
        foreach (int actorRef in targets)
        {
            handled = true;
            var key = SequenceKey(actorRef, label, channel);
            if (_sequences.TryGetValue(key, out var current))
                StopSequence(key, current.Actor);
            if (stop) continue;
            var actor = new ActiveSequenceActor(actorRef, label, clip ?? "", loop, 0)
            {
                SequenceId = ++_nextSequenceId,
                IsScriptedSequence = scripted,
                RunNow = ReadFlag(args, true, "RunNow"),
                TweenSeconds = tween >= 0 ? (float)Math.Min(tween, float.MaxValue) : null,
                AnimationRate = rate,
                HoldFinalPose = hold,
                IsFirstPersonHands = hands
            };
            _sequences[key] = new Sequence(actor, channel != SequenceChannel.HandSequence && duration > 0 ? duration : null);
            SequenceStarted?.Invoke(actor);
        }
        return handled;
    }

    private static (int, string, SequenceChannel) SequenceKey(int actorRef, string label, SequenceChannel channel) =>
        (actorRef, actorRef == 0 ? label.ToUpperInvariant() : "", channel);

    private void StopHandSequences(IReadOnlyList<int> actorRefs, string label)
    {
        var stopped = _sequences
            .Where(pair => pair.Key.Channel != SequenceChannel.World &&
                (actorRefs.Count > 0 ? actorRefs.Contains(pair.Key.Ref) :
                    label.Length == 0 || string.Equals(pair.Value.Actor.ActorLabel, label, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(pair => pair.Key.Channel)
            .ToArray();
        foreach (var (key, _) in stopped)
            _sequences.Remove(key);
        foreach (var (_, sequence) in stopped)
            SequenceStopped?.Invoke(sequence.Actor);
    }

    private void StopSequence((int, string, SequenceChannel) key, ActiveSequenceActor actor)
    {
        _sequences.Remove(key);
        SequenceStopped?.Invoke(actor);
    }

    private bool QueueCue(IReadOnlyDictionary<string, object?> args, bool isSubtitle)
    {
        string? key = isSubtitle
            ? ScriptActionArgs.Text(args, "SpeechKey", "SpeechEventLabel", "SchemaKey", "Schema_Name", "Schema", "Speech")
            : ScriptActionArgs.Text(args, "TrainingKey", "MessageKey", "MessageName", "TrainingMessage", "Message");
        string? text = ScriptActionArgs.Text(args, isSubtitle ? "Subtitle" : "TipText", "Text");
        if (text is null && key is not null)
            text = (isSubtitle ? _localization?.TryGetSubtitle(key) : _localization?.TryGetTrainingText(key))
                ?? LocalizationReader.MakeReadable(key);
        if (text is null) return false;

        float duration = Math.Max(0.01f, ReadDuration(args, isSubtitle ? 3 : 5));
        var cue = new CutsceneCue(key ?? "", text, duration) { FadeOutSeconds = Math.Min(duration, 0.25f) };
        if (isSubtitle)
        {
            if (ActiveSubtitle is null) ActiveSubtitle = cue;
            else _subtitles.Enqueue(cue);
        }
        else
        {
            if (ActiveTrainingTip is null) ActiveTrainingTip = cue;
            else _tips.Enqueue(cue);
        }
        return true;
    }

    private static CutsceneCue? AdvanceCue(CutsceneCue? active, Queue<CutsceneCue> queue, float dt)
    {
        while (active is not null && dt >= active.RemainingSeconds)
        {
            dt -= active.RemainingSeconds;
            queue.TryDequeue(out active);
        }
        return active is null ? null : active with { RemainingSeconds = active.RemainingSeconds - dt };
    }

    private static float ReadDuration(IReadOnlyDictionary<string, object?> args, float fallback) =>
        (float)Math.Clamp(ScriptActionArgs.Number(args, fallback, "Duration", "DurationSeconds", "FadeTime", "Seconds"), -1, float.MaxValue);

    private static bool ReadFlag(IReadOnlyDictionary<string, object?> args, bool fallback, params string[] keys)
    {
        foreach (string key in keys)
        {
            var value = args.GetValueOrDefault(key);
            if (bool.TryParse(value?.ToString(), out bool flag)) return flag;
            if (ScriptActionArgs.TryNumber(value, out double number)) return number != 0;
        }
        return fallback;
    }
}
