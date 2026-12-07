using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>Advances setpiece animations, scripted steps, and root motion.</summary>
internal sealed class SetpiecePlayback(
    IReadOnlyList<SetpieceRigState> setpieces, CutsceneDirector cutscenes, LevelScriptRuntime scripts)
{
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
                    seqNative.Advance(dt);
                }

                if (sp.ScriptedStepIndex >= 0 && sp.ScriptedStepIndex < sp.ScriptedSteps.Count)
                {
                    var step = sp.ScriptedSteps[sp.ScriptedStepIndex];
                    if (sp.ScriptedWaitRemaining > 0f)
                        sp.ScriptedWaitRemaining = MathF.Max(0f, sp.ScriptedWaitRemaining - dt);
                    bool animFinished = !sp.HasPlayer || string.IsNullOrWhiteSpace(step.AnimationName) || step.Loop || !sp.IsAnimPlaying;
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
            else if (sp.NativeRig is { } ambientNative && sp.IsAmbientLoop)
            {
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < 34f;
                ambientNative.Active = shouldRun;
                if (shouldRun)
                {
                    if (!ambientNative.IsPlaying && ambientNative.CurrentClipName is { } ambClip)
                        ambientNative.Play(ambClip, loop: true, blendSeconds: 0f, allowPartial: false);
                    ambientNative.Advance(dt);
                }
            }
            else if (sp.Player is not null && sp.IsAmbientLoop)
            {
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < 34f;
                if (sp.Player.Active != shouldRun) sp.Player.Active = shouldRun;
            }
        }
    }

    public void AdvanceAnimationPlayers(float dt)
    {
        foreach (var sp in setpieces)
            if (sp.Player is not null && sp.Player.Active && sp.Player.IsPlaying())
                sp.Player.Advance(dt);
    }

    public void StartScriptedStep(SetpieceRigState sp)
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
        }
        else if (sp.Player is not null && !string.IsNullOrWhiteSpace(step.AnimationName) &&
            GltfRigLoader.ResolveAnimName(sp.Player, step.AnimationName) is { } resolved)
        {
            sp.Player.Active = true;
            sp.ScriptedWaitRemaining = step.WaitSeconds;
            GltfRigLoader.PlayClip(sp.Player, resolved, loop: step.Loop,
                blendSeconds: 0.08f, forceRestart: true, speedScale: step.Rate);
        }
        else if (step.WaitSeconds > 0f)
        {
            sp.ScriptedWaitRemaining = step.WaitSeconds;
        }
        else
        {
            sp.ScriptedStepIndex++;
            StartScriptedStep(sp);
        }
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
