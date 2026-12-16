using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Tracks a placed or spawned setpiece's rig, active animation, and held pose.</summary>
internal sealed class SetpieceRigState
{
    public int ActorExportRef { get; }
    public string Label { get; }
    public string ClassName { get; }
    public string MeshHint { get; }
    public Node3D Root { get; }
    public HavokSkeleton? NativeSkeleton { get; }
    public AnimationPlayer? Player { get; set; }
    public NativeRigPlayer? NativeRig { get; set; }
    public bool HasPlayer => NativeRig is not null || Player is not null;
    public bool IsAnimPlaying => NativeRig?.IsPlaying == true || Player?.IsPlaying() == true;
    public Basis BaseBasis { get; }
    public float BaseYawRadians { get; }
    public System.Numerics.Vector3 SpawnPosition { get; }
    public bool IsChildAttachment { get; }
    public bool IsAmbientLoop { get; }
    public bool IsVistaAmbient { get; init; }
    public string? AmbientLoopClipName { get; init; }
    public bool AmbientLoopSuppressed { get; set; }
    public bool UseExactClipNames { get; init; }
    public string? StartingPoseAnimation { get; init; }
    public PackageObjectReference? NativeClipSource { get; init; }
    public Vector3 NativeVisualOffset { get; init; }
    public NativeSetpieceAnimation? NativeAnimation { get; set; }
    public IReadOnlyList<ScriptedSequenceStep> ScriptedSteps { get; }
    public List<CollisionShape3D> Colliders { get; } = new();
    public ActiveSequenceActor? ActiveSequence { get; set; }
    public SetpiecePoseSnapshot? HeldPose { get; set; }
    public RootMotionInstance? ActiveRootMotion { get; set; }
    public int ScriptedStepIndex { get; set; } = -1;
    public float ScriptedWaitRemaining { get; set; }
    public IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>>? AnimNotifies { get; set; }
    public bool AnimNotifiesResolved { get; set; }
    public string? LastNotifyClipName { get; set; }
    public float LastNotifyTimeSeconds { get; set; } = -1f;

    public SetpieceRigState(
        int actorExportRef, string label, string className, string meshHint, Node3D root,
        AnimationPlayer? player,
        Basis baseBasis, float baseYawRadians, bool isChildAttachment,
        bool isAmbientLoop,
        IReadOnlyList<ScriptedSequenceStep>? scriptedSteps = null,
        HavokSkeleton? nativeSkeleton = null)
    {
        ActorExportRef = actorExportRef; Label = label; ClassName = className; MeshHint = meshHint;
        Root = root; NativeSkeleton = nativeSkeleton; Player = player;
        BaseBasis = baseBasis; BaseYawRadians = baseYawRadians;
        SpawnPosition = new System.Numerics.Vector3(root.Position.X, root.Position.Y, root.Position.Z);
        IsChildAttachment = isChildAttachment;
        IsAmbientLoop = isAmbientLoop;
        ScriptedSteps = scriptedSteps ?? Array.Empty<ScriptedSequenceStep>();
    }

    public SetpiecePoseSnapshot? CapturePose()
    {
        if (HeldPose is not { } pose) return null;
        if (NativeRig is { IsPlaying: true } native)
            return pose with { PositionSeconds = native.CurrentTimeSeconds };
        if (Player is { } player && player.IsPlaying())
            return pose with { PositionSeconds = player.CurrentAnimationPosition };
        return pose;
    }

    public void RestorePose(IReadOnlyList<SetpiecePoseSnapshot>? poses, Action<SetpieceRigState, string> enableNativeClip)
    {
        var pose = poses?.FirstOrDefault(candidate => candidate.ActorRef == ActorExportRef &&
            !string.IsNullOrWhiteSpace(candidate.ClipName) && double.IsFinite(candidate.PositionSeconds));

        HeldPose = null;
        ActiveSequence = null;
        ActiveRootMotion = null;
        ScriptedStepIndex = -1;
        ScriptedWaitRemaining = 0f;
        AmbientLoopSuppressed = pose is not null;

        if (NativeClipSource is null && !IsChildAttachment)
            return;

        string? requested = pose?.ClipName ?? StartingPoseAnimation ?? AmbientLoopClipName;
        if (string.IsNullOrWhiteSpace(requested))
        {
            NativeRig?.Pause();
            Player?.Pause();
            return;
        }

        if (NativeRig is { } nr)
        {
            if (nr.ResolveClipName(requested, allowPartial: false) is not { } nativeClip)
                return;
            nr.Park(nativeClip, pose?.PositionSeconds ?? 0, allowPartial: false);
            HeldPose = pose;
            if (IsChildAttachment)
                foreach (var collider in Colliders)
                    if (GodotObject.IsInstanceValid(collider))
                        collider.Disabled = pose is not null && IsOpeningClip(nativeClip);
            return;
        }
        if (Player is null || NativeSetpieceAnimation.ResolveAnimName(Player, requested, allowPartial: false) is null)
            enableNativeClip(this, requested);

        if (Player is not { } player ||
            NativeSetpieceAnimation.ResolveAnimName(player, requested, allowPartial: false) is not { } clip)
            return;

        ParkPose(player, clip, pose?.PositionSeconds ?? 0);
        HeldPose = pose;
        if (IsChildAttachment)
            foreach (var collider in Colliders)
                if (GodotObject.IsInstanceValid(collider))
                    collider.Disabled = pose is not null && IsOpeningClip(clip);
    }

    public static void ParkPose(AnimationPlayer player, string clip, double position = 0)
    {
        var animation = player.GetAnimation(clip);
        if (animation is not null) animation.LoopMode = Animation.LoopModeEnum.None;
        player.Active = true;
        player.Play(clip, customBlend: 0f);
        player.Seek(Math.Clamp(position, 0.0, animation?.Length ?? 0), update: true);
        player.Pause();
        player.Active = false;
    }

    public static bool IsOpeningClip(string name) =>
        name.Contains("Door", StringComparison.OrdinalIgnoreCase) || name.Contains("Open", StringComparison.OrdinalIgnoreCase);
}
