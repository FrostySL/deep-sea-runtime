using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Game;

/// <summary>Plays exact script clips or authored ScriptedSequence steps on a native door.</summary>
internal sealed class ScriptedDoorPlayback(
    NativeRigPlayer rig,
    IReadOnlyList<ScriptedSequenceStep>? scriptedSteps = null,
    string? closeClipName = null)
{
    private readonly IReadOnlyList<ScriptedSequenceStep> _scriptedSteps = scriptedSteps ?? [];
    private int _nextStepIndex;

    public ActiveSequenceActor? Active { get; private set; }
    public bool? DestinationOpen { get; private set; }
    public ActiveSequenceActor? CompletedSequence => Active is { Loop: false } && !rig.IsPlaying ? Active : null;
    public double ExpectedDuration =>
        Active is { Loop: false } sequence && MathF.Abs(sequence.AnimationRate) > 0.001f
            ? rig.DurationSeconds / MathF.Abs(sequence.AnimationRate)
            : 0;

    public bool TryStart(ActiveSequenceActor sequence)
    {
        if (string.IsNullOrWhiteSpace(sequence.ClipName))
            return TryStartAuthoredSequenceStep(sequence);

        string? clip = rig.ResolveClipName(sequence.ClipName, allowPartial: false);
        if (clip is null || !rig.Play(clip, loop: sequence.Loop, blendSeconds: sequence.TweenSeconds ?? 0f,
                forceRestart: true, speedScale: sequence.AnimationRate, allowPartial: false))
            return false;

        Active = sequence;
        DestinationOpen = DoorDestination(clip, sequence.AnimationRate < 0);
        return true;
    }

    private bool TryStartAuthoredSequenceStep(ActiveSequenceActor sequence)
    {
        string? currentClip = rig.CurrentClipName;
        string? chosenClip = null;
        bool loop = sequence.Loop;
        float rate = sequence.AnimationRate;

        // Advance past a static starting pose that already matches the door's parked clip (e.g. FrontDoor_Open -> FrontDoor_Close).
        while (_nextStepIndex < _scriptedSteps.Count)
        {
            var step = _scriptedSteps[_nextStepIndex++];
            if (string.IsNullOrWhiteSpace(step.AnimationName))
                continue;
            string? resolved = rig.ResolveClipName(step.AnimationName, allowPartial: false);
            if (resolved is null)
                continue;
            if (!rig.IsPlaying &&
                currentClip is not null &&
                resolved.Equals(currentClip, StringComparison.OrdinalIgnoreCase) &&
                _nextStepIndex < _scriptedSteps.Count)
                continue;

            chosenClip = resolved;
            loop = step.Loop;
            if (float.IsFinite(step.Rate) && MathF.Abs(step.Rate) > 0.001f)
                rate = step.Rate;
            break;
        }

        if (chosenClip is null && !string.IsNullOrWhiteSpace(closeClipName))
            chosenClip = rig.ResolveClipName(closeClipName, allowPartial: false);
        if (chosenClip is null || !rig.Play(chosenClip, loop: loop, blendSeconds: sequence.TweenSeconds ?? 0.05f,
                forceRestart: true, speedScale: rate, allowPartial: false))
            return false;

        Active = sequence;
        DestinationOpen = DoorDestination(chosenClip, rate < 0f);
        return true;
    }

    public bool CanPass(bool open) =>
        open && (!rig.IsPlaying || Active is not null && DestinationOpen != true ||
                 rig.CurrentClipName?.EndsWith("Opened", StringComparison.OrdinalIgnoreCase) == true);

    public void Stop(ActiveSequenceActor sequence)
    {
        if (Active?.SequenceId != sequence.SequenceId) return;
        rig.Pause();
        Reset();
    }

    public void Reset()
    {
        Active = null;
        DestinationOpen = null;
        _nextStepIndex = 0;
    }

    private static bool? DoorDestination(string clip, bool reversed)
    {
        if (clip.EndsWith("Opened", StringComparison.OrdinalIgnoreCase)) return true;
        if (clip.EndsWith("Closed", StringComparison.OrdinalIgnoreCase)) return false;
        if (clip.EndsWith("Open", StringComparison.OrdinalIgnoreCase)) return !reversed;
        if (clip.EndsWith("Close", StringComparison.OrdinalIgnoreCase)) return reversed;
        return null;
    }
}
