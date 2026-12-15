using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays and advances setpiece animations, scripted steps, and root motion.</summary>
internal sealed class SetpiecePlayback(
    IReadOnlyList<SetpieceRigState> setpieces, CutsceneDirector cutscenes, LevelScriptRuntime scripts,
    Func<string?, RootMotionTrack?> findRootMotion,
    Action<SetpieceRigState, string> enableNativeClip,
    Action<SetpieceRigState, NativeRigPlayer, float> advanceNativeRig)
{
    public void StartSequence(SetpieceRigState sp, ActiveSequenceActor seq)
    {
        if (string.IsNullOrWhiteSpace(seq.ClipName) && sp.ScriptedSteps.Count > 0)
        {
            // Do not restart an in-progress non-looping scripted root-motion track from mid-flight;
            // re-anchoring to the moved position would stack root-motion displacement.
            if (sp.ActiveSequence is not null &&
                sp.ScriptedStepIndex >= 0 && sp.ScriptedStepIndex < sp.ScriptedSteps.Count &&
                sp.ActiveRootMotion is { Loop: false, IsFinished: false })
            {
                cutscenes.CompleteSequence(seq);
                return;
            }
            sp.Root.Visible = true;
            sp.ActiveSequence = seq;
            sp.AmbientLoopSuppressed = true;
            sp.ActiveRootMotion = null;
            sp.ScriptedStepIndex = 0;
            sp.ScriptedWaitRemaining = 0f;
            StartScriptedStep(sp);
            return;
        }

        if (sp.NativeRig is { } spNative)
        {
            string? resolvedNative = !string.IsNullOrWhiteSpace(seq.ClipName)
                ? spNative.ResolveClipName(seq.ClipName, allowPartial: !sp.UseExactClipNames)
                : null;
            if (resolvedNative is null) return;

            if (!seq.Loop && sp.ActiveRootMotion is { Loop: false, IsFinished: false } activeRm &&
                (activeRm.Track.ClipName.Equals(seq.ClipName, StringComparison.OrdinalIgnoreCase) ||
                 activeRm.Track.ClipName.Equals(resolvedNative, StringComparison.OrdinalIgnoreCase)))
            {
                cutscenes.CompleteSequence(seq);
                return;
            }

            sp.Root.Visible = true;
            sp.ScriptedStepIndex = -1;
            if (!spNative.Play(resolvedNative, loop: seq.Loop,
                    blendSeconds: seq.TweenSeconds ?? 0.1f, forceRestart: true,
                    speedScale: seq.AnimationRate, allowPartial: false))
                return;
            sp.ActiveSequence = seq;
            if (!seq.Loop) sp.AmbientLoopSuppressed = true;
            sp.HeldPose = null;

            if (sp.Colliders.Count > 0 && SetpieceRigState.IsOpeningClip(resolvedNative))
            {
                foreach (var col in sp.Colliders)
                    if (GodotObject.IsInstanceValid(col))
                        col.Disabled = true;
            }

            if (!sp.IsChildAttachment &&
                (findRootMotion(seq.ClipName) ?? findRootMotion(resolvedNative)) is { } nativeTrack)
            {
                var origin = ResolveRootMotionOrigin(sp, nativeTrack);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, nativeTrack,
                    seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
            }
            else
            {
                sp.ActiveRootMotion = null;
                if (sp.NativeClipSource is not null || sp.IsChildAttachment && sp.StartingPoseAnimation is not null)
                    sp.HeldPose = new SetpiecePoseSnapshot(sp.ActorExportRef, resolvedNative, 0);
            }
            return;
        }

        if (sp.NativeClipSource is not null && !string.IsNullOrWhiteSpace(seq.ClipName) &&
            (sp.Player is null || NativeSetpieceAnimation.ResolveAnimName(sp.Player, seq.ClipName, allowPartial: false) is null))
            enableNativeClip(sp, seq.ClipName);

        if (sp.Player is null)
        {
            if (string.IsNullOrWhiteSpace(seq.ClipName)) return;

            sp.Root.Visible = true;
            sp.ScriptedStepIndex = -1;
            sp.ActiveSequence = seq;
            if (!seq.Loop) sp.AmbientLoopSuppressed = true;

            if (SetpieceRigState.IsOpeningClip(seq.ClipName))
            {
                foreach (var col in sp.Colliders)
                    if (GodotObject.IsInstanceValid(col))
                        col.Disabled = true;
                // Native fallback child doors have no animation player; clear visual door once opened.
                if (sp.IsChildAttachment)
                    sp.Root.Visible = false;
            }

            if (!sp.IsChildAttachment && findRootMotion(seq.ClipName) is { } nativeRmTrack)
            {
                var origin = new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, nativeRmTrack,
                    seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
            }
            else
            {
                sp.ActiveRootMotion = null;
            }
            return;
        }

        string? resolved = !string.IsNullOrWhiteSpace(seq.ClipName)
            ? NativeSetpieceAnimation.ResolveAnimName(sp.Player, seq.ClipName, allowPartial: !sp.UseExactClipNames)
            : null;
        if (resolved is null) return;

        sp.Root.Visible = true;
        sp.Player.Active = true;
        sp.ScriptedStepIndex = -1;
        NativeSetpieceAnimation.PlayClip(sp.Player, resolved, loop: seq.Loop,
            blendSeconds: seq.TweenSeconds ?? 0.1f, forceRestart: true, speedScale: seq.AnimationRate);
        if (sp.NativeAnimation is not null)
            sp.Player.Seek(0, update: true);
        sp.ActiveSequence = seq;
        if (!seq.Loop) sp.AmbientLoopSuppressed = true;
        sp.HeldPose = null;

        // Release attached door collision (e.g. Wel_BathDoorCollision on Wel_BatDoor) once an opening clip plays.
        if (sp.Colliders.Count > 0 && SetpieceRigState.IsOpeningClip(resolved))
        {
            foreach (var col in sp.Colliders)
                if (GodotObject.IsInstanceValid(col))
                    col.Disabled = true;
        }

        // Apply the current clip's root motion to the placed rig.
        if (!sp.IsChildAttachment &&
            (findRootMotion(seq.ClipName) ?? findRootMotion(resolved)) is { } rmTrack)
        {
            var origin = new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
            sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, rmTrack,
                seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
        }
        else
        {
            sp.ActiveRootMotion = null;
            if (sp.NativeClipSource is not null || sp.IsChildAttachment && sp.StartingPoseAnimation is not null)
                sp.HeldPose = new SetpiecePoseSnapshot(sp.ActorExportRef, resolved, 0);
        }
    }

    public void StopSequence(ActiveSequenceActor seq)
    {
        foreach (var sp in setpieces)
        {
            if (sp.ActiveSequence?.SequenceId == seq.SequenceId)
            {
                sp.HeldPose = sp.CapturePose();
                sp.ActiveSequence = null;
                sp.ActiveRootMotion = null;
                sp.ScriptedStepIndex = -1;
                if (!seq.HoldFinalPose)
                {
                    sp.NativeRig?.Pause();
                    sp.Player?.Pause();
                }
            }
        }
    }

    public void Advance(float dt, Vector3 playerPos)
    {
        foreach (var sp in setpieces)
        {
            if (sp.ActiveRootMotion is { } rm)
            {
                var (worldPos, worldYaw, _, completed) = rm.Advance(dt);
                sp.Root.Position = ToGodot(worldPos);
                float deltaYaw = worldYaw - rm.OriginYawRadians;
                sp.Root.Basis = new Basis(Vector3.Up, deltaYaw) * sp.BaseBasis;
                if (completed && !rm.IsPoseActive)
                    sp.ActiveRootMotion = null;
            }

            if (sp.ActiveSequence is { } activeSeq)
            {
                if (sp.NativeRig is { } seqNative)
                {
                    seqNative.Active = true;
                    advanceNativeRig(sp, seqNative, dt);
                }

                if (sp.ScriptedStepIndex >= 0 && sp.ScriptedStepIndex < sp.ScriptedSteps.Count)
                {
                    var step = sp.ScriptedSteps[sp.ScriptedStepIndex];
                    if (sp.ScriptedWaitRemaining > 0f)
                        sp.ScriptedWaitRemaining = MathF.Max(0f, sp.ScriptedWaitRemaining - dt);
                    bool animFinished = (!sp.HasPlayer || string.IsNullOrWhiteSpace(step.AnimationName) || step.Loop || !sp.IsAnimPlaying) &&
                                        (sp.ActiveRootMotion is null || step.Loop || sp.ActiveRootMotion.IsFinished);
                    if (animFinished && sp.ScriptedWaitRemaining <= 0f && !step.Loop)
                    {
                        sp.ScriptedStepIndex++;
                        StartScriptedStep(sp);
                    }
                }
                else if (!activeSeq.Loop &&
                         (!sp.HasPlayer || !sp.IsAnimPlaying) &&
                         (sp.ActiveRootMotion is null || sp.ActiveRootMotion.IsFinished))
                {
                    if (sp.HeldPose is { } pose)
                    {
                        if (sp.NativeRig is { } nr && nr.Rig.TryReadClip(pose.ClipName, out var nativeClip))
                            sp.HeldPose = pose with { PositionSeconds = activeSeq.AnimationRate < 0f ? 0 : nativeClip.DurationSeconds };
                        else if (sp.Player?.GetAnimation(pose.ClipName) is { } animation)
                            sp.HeldPose = pose with { PositionSeconds = activeSeq.AnimationRate < 0f ? 0 : animation.Length };
                    }
                    sp.ActiveSequence = null;
                    if (!activeSeq.HoldFinalPose)
                    {
                        if (sp.NativeRig is not null) sp.NativeRig.Active = false;
                        if (sp.Player is not null) sp.Player.Active = false;
                        sp.ActiveRootMotion = null;
                    }
                    cutscenes.CompleteSequence(activeSeq);
                }
            }
            else if (sp.NativeRig is { } ambientNative && sp.IsAmbientLoop && !sp.AmbientLoopSuppressed)
            {
                float ambientRange = sp.IsVistaAmbient ? 220f : 45f;
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < ambientRange;
                ambientNative.Active = shouldRun;
                if (shouldRun)
                {
                    if (!ambientNative.IsPlaying && sp.AmbientLoopClipName is { } ambClip)
                        ambientNative.Play(ambClip, loop: true, blendSeconds: 0f, allowPartial: false);
                    advanceNativeRig(sp, ambientNative, dt);
                }
            }
            else if (sp.Player is not null && sp.IsAmbientLoop && !sp.AmbientLoopSuppressed)
            {
                float ambientRange = sp.IsVistaAmbient ? 220f : 45f;
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < ambientRange;
                if (sp.Player.Active != shouldRun) sp.Player.Active = shouldRun;
            }
            else if (sp.NativeRig is { IsPlaying: true } playingNative)
            {
                advanceNativeRig(sp, playingNative, dt);
            }
        }
    }

    public void AdvanceAnimationPlayers(float dt)
    {
        foreach (var sp in setpieces)
            if (sp.Player is not null && sp.Player.Active && sp.Player.IsPlaying())
                sp.Player.Advance(dt);
    }

    private void StartScriptedStep(SetpieceRigState sp)
    {
        if (sp.ScriptedStepIndex < 0 || sp.ScriptedStepIndex >= sp.ScriptedSteps.Count)
        {
            sp.ScriptedStepIndex = -1;
            if (sp.ActiveSequence is { } doneSeq)
            {
                sp.ActiveSequence = null;
                cutscenes.CompleteSequence(doneSeq);
            }
            return;
        }

        var step = sp.ScriptedSteps[sp.ScriptedStepIndex];
        if (!string.IsNullOrWhiteSpace(step.TriggerEvent))
            scripts.PublishMessage("MessageTrigger", step.TriggerEvent, sp.ActorExportRef);

        if (sp.NativeRig is { } stepNative && !string.IsNullOrWhiteSpace(step.AnimationName) &&
            stepNative.ResolveClipName(step.AnimationName) is { } resolvedNativeStep)
        {
            sp.ScriptedWaitRemaining = step.WaitSeconds;
            stepNative.Play(resolvedNativeStep, loop: step.Loop, blendSeconds: 0.08f, forceRestart: true,
                speedScale: step.Rate, allowPartial: false);
            if (!sp.IsChildAttachment &&
                (findRootMotion(step.AnimationName) ?? findRootMotion(resolvedNativeStep)) is { } stepTrack)
            {
                var origin = sp.ScriptedStepIndex == 0
                    ? sp.SpawnPosition
                    : new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, stepTrack,
                    step.Rate > 0.001f ? step.Rate : 1f, step.Loop, holdFinalPose: !step.Loop);
            }
            else
            {
                sp.ActiveRootMotion = null;
            }
        }
        else if (sp.Player is not null && !string.IsNullOrWhiteSpace(step.AnimationName) &&
            NativeSetpieceAnimation.ResolveAnimName(sp.Player, step.AnimationName) is { } resolved)
        {
            sp.Player.Active = true;
            sp.ScriptedWaitRemaining = step.WaitSeconds;
            NativeSetpieceAnimation.PlayClip(sp.Player, resolved, loop: step.Loop,
                blendSeconds: 0.08f, forceRestart: true, speedScale: step.Rate);
            if (!sp.IsChildAttachment &&
                (findRootMotion(step.AnimationName) ?? findRootMotion(resolved)) is { } stepTrack)
            {
                var origin = sp.ScriptedStepIndex == 0
                    ? sp.SpawnPosition
                    : new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, stepTrack,
                    step.Rate > 0.001f ? step.Rate : 1f, step.Loop, holdFinalPose: !step.Loop);
            }
            else
            {
                sp.ActiveRootMotion = null;
            }
        }
        else if (step.WaitSeconds > 0f)
        {
            sp.ActiveRootMotion = null;
            sp.ScriptedWaitRemaining = step.WaitSeconds;
        }
        else
        {
            sp.ActiveRootMotion = null;
            sp.ScriptedStepIndex++;
            StartScriptedStep(sp);
        }
    }

    private static System.Numerics.Vector3 ResolveRootMotionOrigin(SetpieceRigState sp, RootMotionTrack track)
    {
        if (sp.ActiveRootMotion is { } active &&
            active.Track.ClipName.Equals(track.ClipName, StringComparison.OrdinalIgnoreCase))
            return active.OriginPosition;
        return new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
