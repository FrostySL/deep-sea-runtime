using DeepSea.Core;

namespace DeepSea.Game;

/// <summary>Plays exact script clips on a native load-room door.</summary>
internal sealed class ScriptedDoorPlayback(NativeRigPlayer rig)
{
    public ActiveSequenceActor? Active { get; private set; }
    public bool? DestinationOpen { get; private set; }
    public ActiveSequenceActor? CompletedSequence => Active is { Loop: false } && !rig.IsPlaying ? Active : null;
    public double ExpectedDuration =>
        Active is { Loop: false } sequence && MathF.Abs(sequence.AnimationRate) > 0.001f
            ? rig.DurationSeconds / MathF.Abs(sequence.AnimationRate)
            : 0;

    public bool TryStart(ActiveSequenceActor sequence)
    {
        string? clip = rig.ResolveClipName(sequence.ClipName, allowPartial: false);
        if (clip is null || !rig.Play(clip, loop: sequence.Loop, blendSeconds: sequence.TweenSeconds ?? 0f,
                forceRestart: true, speedScale: sequence.AnimationRate, allowPartial: false))
            return false;

        Active = sequence;
        DestinationOpen = DoorDestination(clip, sequence.AnimationRate < 0);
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
