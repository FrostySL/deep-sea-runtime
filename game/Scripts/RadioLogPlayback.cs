using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Game;

/// <summary>Connects story radio logs to sound playback, subtitles, and script wait timing.</summary>
internal sealed class RadioLogPlayback(
    RadioLogAndViewTriggerDirector story,
    WorldEffectsDirector effects,
    CutsceneDirector cutscenes,
    LocalizationReader localization,
    LevelScriptRuntime scripts)
{
    private const double FallbackPlaybackSeconds = 5.5;

    private double _remaining;
    private string? _subtitle;
    private RadioLogPlaybackRequest? _dispatchingLog;
    private RadioLogAndViewTriggerSnapshot? _pendingRestore;

    public string? Summary { get; private set; }
    public double? Duration { get; private set; }

    public void Start(RadioLogPlaybackRequest request)
    {
        Duration = null;
        _remaining = FallbackPlaybackSeconds;
        _dispatchingLog = request;
        try
        {
            effects.HandleWorldAction(new WorldActionRequest(
                scripts.TimeSeconds, 0, 0, "ActionPlayEffect",
                new Dictionary<string, object?> { ["EffectTag"] = request.EffectTag, ["ActorLabel"] = "Player" },
                Array.Empty<int>()));
        }
        finally
        {
            _dispatchingLog = null;
        }

        string? body = localization.TryGetDiaryText(request.ClassName);
        string title = !string.IsNullOrWhiteSpace(request.FriendlyTitle)
            ? request.FriendlyTitle : localization.ResolveDisplayName(request.ClassName);
        string speaker = !string.IsNullOrWhiteSpace(request.SpeakerName) ? request.SpeakerName : "Radio";
        Summary = $"{speaker}: {title}";
        string subtitle = !string.IsNullOrWhiteSpace(body) ? $"{speaker}: \"{body}\"" : $"{speaker}: {title}";
        _subtitle = subtitle;
        cutscenes.ShowTimedSubtitle(subtitle,
            Duration is double rd && double.IsFinite(rd) && rd > 0 ? (float)rd : 0f);
    }

    public (Action Complete, Action<double>? Prepared, Action<double>? Started) BindSoundCallbacks(Action completeEffect)
    {
        var radio = Duration is null ? _dispatchingLog : null;
        if (radio is null) return (completeEffect, null, null);

        void Complete()
        {
            completeEffect();
            if (ReferenceEquals(story.ActiveRadioLog, radio) && Duration is not null && _remaining <= 0)
                _remaining = FallbackPlaybackSeconds;
        }

        void Prepared(double duration)
        {
            if (!ReferenceEquals(story.ActiveRadioLog, radio) || !double.IsFinite(duration) || duration <= 0)
                return;
            Duration = duration;
            _remaining = 0;
        }

        void Started(double duration)
        {
            if (!ReferenceEquals(story.ActiveRadioLog, radio))
                return;
            _remaining = double.IsFinite(duration) && duration > 0 ? duration : FallbackPlaybackSeconds;
            if (double.IsFinite(duration) && duration > 0 && !string.IsNullOrWhiteSpace(_subtitle))
                cutscenes.ShowTimedSubtitle(_subtitle, (float)duration);
        }

        return (Complete, Prepared, Started);
    }

    public void Advance(float dt)
    {
        // The clock starts with the selected stream, or with its metadata in a silent run.
        if (_remaining > 0)
        {
            _remaining -= dt;
            if (_remaining <= 0)
            {
                Summary = null;
                Duration = null;
                story.CompleteActiveRadioLog();
            }
        }
    }

    public void ResetOnRestore()
    {
        _subtitle = null;
    }

    public void QueueRestore(RadioLogAndViewTriggerSnapshot snapshot)
    {
        Summary = null;
        _subtitle = null;
        // The app binds the map's sound sources before the first update.
        _pendingRestore = snapshot;
    }

    public void ApplyPendingRestore()
    {
        if (_pendingRestore is not { } snapshot) return;
        _pendingRestore = null;
        story.RestoreSnapshot(snapshot);
    }
}
