using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

public partial class PlayerController
{
    private sealed class CameraPlayback(long id, CameraAnimationBinding binding, IPlayerCameraAnimation clip,
        float time, WorldEffectsDirector effects)
    {
        public readonly long Id = id;
        public readonly CameraAnimationBinding Binding = binding;
        public readonly IPlayerCameraAnimation Clip = clip;
        public readonly WorldEffectsDirector Effects = effects;
        // A loop holding a fallen pose uses the native pawn origin while pawn Z motion is direct.
        public readonly bool UsesPawnCenter = binding.Loop && binding.MovePawnUp && !binding.ApplyRotationToPlayer &&
            clip is PackageCameraAnimation { HoldsTiltedPose: true };
        public float Time = time;
        public Transform3D Pose = clip.Sample(time);
    }

    private readonly List<CameraPlayback> _cameraEffects = [];
    private Basis _cameraRotation = Basis.Identity;
    private Vector3 _cameraTranslation;
    private bool _cameraUsesPawnCenter;
    private bool _cutscenePhysicsDisabled;
    private bool _allowCutsceneMotion;
    private bool _allowCameraAnimationMotion;

    public void ResetCutscenePhysics()
    {
        ClearCameraEffects();
        _cutscenePhysicsDisabled = _allowCutsceneMotion = _allowCameraAnimationMotion = false;
        _inWater = false;
        _waterTime = 0f;
    }

    public void SetCutscenePhysics(PawnPhysicsChangeRequest change)
    {
        _cutscenePhysicsDisabled = change.DisablePhysics;
        _allowCutsceneMotion = change.DisablePhysics && change.EnableRootMotionWhenPhysicsDisabled;
        _allowCameraAnimationMotion = change.DisablePhysics && change.ExplicitEnableRootMotionWhenPhysicsDisabled != false;
        if (!_allowCameraAnimationMotion) ClearCameraEffects();
        Velocity = Vector3.Zero;
        LastFloorRid = null;
    }

    public void StartCameraEffect(ActiveVisualEffect effect, RootMotionLibrary library, GltfRigLoader loader,
        WorldEffectsDirector effects)
    {
        if (effect.CameraAnimation is not { } settings ||
            !effect.ActorLabel.Equals("Player", StringComparison.OrdinalIgnoreCase)) return;
        IPlayerCameraAnimation? clip = null;
        if (_allowCutsceneMotion || _allowCameraAnimationMotion)
            clip = library.TryGetCameraClip(settings.ClipName, out var native)
                ? new PackageCameraAnimation(native) : CookedCameraAnimation.TryLoad(loader, settings.ClipName);
        if (clip is null ||
            (!settings.Loop && effect.ElapsedSeconds >= clip.DurationSeconds))
        {
            effects.CompleteVisualEffect(effect.InstanceId);
            return;
        }

        var previous = _cameraEffects.Find(track => string.Equals(track.Binding.Category, settings.Category,
            StringComparison.OrdinalIgnoreCase));
        if (previous is not null) previous.Effects.CompleteVisualEffect(previous.Id);
        _cameraEffects.Add(new(effect.InstanceId, settings, clip, effect.ElapsedSeconds % clip.DurationSeconds, effects));
        ComposeCameraEffects();
    }

    public void StopCameraEffect(ActiveVisualEffect effect)
    {
        if (_cameraEffects.RemoveAll(track => track.Id == effect.InstanceId) != 0) ComposeCameraEffects();
    }

    public void AdvanceCameraEffects(float delta)
    {
        if (_cameraEffects.Count == 0) return;
        for (int i = _cameraEffects.Count - 1; i >= 0; i--)
        {
            var track = _cameraEffects[i];
            var previous = track.Pose;
            float next = track.Time + delta;
            track.Time = track.Binding.Loop ? next % track.Clip.DurationSeconds : Math.Min(next, track.Clip.DurationSeconds);
            track.Pose = track.Clip.Sample(track.Time);
            CameraRootPose from = PawnPose(track.Binding, previous);
            CameraRootPose to = PawnPose(track.Binding, track.Pose);
            var movement = to.RelativeTo(from);
            if (track.Binding.Loop && next >= track.Clip.DurationSeconds)
            {
                movement = CameraRootPose.LoopDelta(from, to, PawnPose(track.Binding, track.Clip.Sample(0)),
                    PawnPose(track.Binding, track.Clip.Sample(track.Clip.DurationSeconds)),
                    Math.Floor((double)next / track.Clip.DurationSeconds));
            }
            var deltaPosition = movement.Position;
            GlobalPosition += new Basis(Vector3.Up, _yaw) * new Vector3(deltaPosition.X, deltaPosition.Y, deltaPosition.Z);
            _yaw += movement.Yaw;
            if (!track.Binding.Loop && next >= track.Clip.DurationSeconds)
                track.Effects.CompleteVisualEffect(track.Id);
        }
        ComposeCameraEffects();
    }

    private void ComposeCameraEffects()
    {
        _cameraRotation = Basis.Identity;
        _cameraTranslation = Vector3.Zero;
        _cameraUsesPawnCenter = false;
        foreach (var track in _cameraEffects)
        {
            var rotation = track.Pose.Basis;
            if (track.Binding.ApplyRotationToPlayer)
                rotation = new Basis(Vector3.Up, -rotation.GetEuler().Y) * rotation;
            _cameraRotation *= rotation;
            _cameraTranslation += track.Pose.Origin - PawnOffset(track.Binding, track.Pose.Origin);
            _cameraUsesPawnCenter |= track.UsesPawnCenter;
        }
        ApplyLook();
    }

    private static Vector3 PawnOffset(CameraAnimationBinding settings, Vector3 translation) => new(
        settings.MovePawnRight ? translation.X : 0f, settings.MovePawnUp ? translation.Y : 0f,
        settings.MovePawnForward ? translation.Z : 0f);

    private static CameraRootPose PawnPose(CameraAnimationBinding settings, Transform3D pose)
    {
        var p = PawnOffset(settings, pose.Origin);
        return new(new(p.X, p.Y, p.Z), settings.ApplyRotationToPlayer ? pose.Basis.GetEuler().Y : 0f);
    }

    private void ClearCameraEffects()
    {
        foreach (var track in _cameraEffects.ToArray()) track.Effects.CompleteVisualEffect(track.Id);
        _cameraEffects.Clear();
        _cameraRotation = Basis.Identity;
        _cameraTranslation = Vector3.Zero;
        _cameraUsesPawnCenter = false;
    }
}
