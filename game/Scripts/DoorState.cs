using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Keeps a placed door's animation, pose and collider in sync.</summary>
internal sealed class DoorState
{
    public LevelDoor Data { get; }
    public Node3D Root { get; }
    public Node3D Panel => _panel;
    public Vector3 LocalCenter { get; }
    public ScriptedDoorPlayback? ScriptedPlayback { get; }
    public bool Locked { get; private set; }
    public bool Open { get; private set; }
    public float OpenFraction { get; private set; }

    private readonly Node3D _panel;
    private readonly CollisionShape3D _collider;
    private readonly StandardMaterial3D _statusMaterial;
    private readonly Vector3 _slideOffset;
    private readonly AnimationPlayer? _animPlayer;
    private readonly NativeRigPlayer? _nativeRig;
    private readonly string? _openClipName;
    private readonly string? _closeClipName;
    private readonly List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)> _splitLeaves;

    private bool UsesSkeletalAnim =>
        (_nativeRig is not null || _animPlayer is not null) && !string.IsNullOrEmpty(_openClipName);

    public DoorState(
        LevelDoor data, Node3D root, Node3D panel, CollisionShape3D collider,
        StandardMaterial3D statusMat, Vector3 localCenter, Vector3 slideOffset,
        AnimationPlayer? animPlayer, string? openClipName, string? closeClipName,
        List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)> splitLeaves,
        NativeRigPlayer? nativeRig, ScriptedDoorPlayback? scriptedPlayback)
    {
        Data = data;
        Root = root;
        LocalCenter = localCenter;
        ScriptedPlayback = scriptedPlayback;
        Locked = data.InitiallyLocked;
        _panel = panel;
        _collider = collider;
        _statusMaterial = statusMat;
        _slideOffset = slideOffset;
        _animPlayer = animPlayer;
        _nativeRig = nativeRig;
        _openClipName = openClipName;
        _closeClipName = closeClipName;
        _splitLeaves = splitLeaves;
    }

    public void InitializeInitiallyOpen()
    {
        Open = true;
        OpenFraction = 1f;
    }

    public bool TryStartScriptedSequence(ActiveSequenceActor sequence)
    {
        if (ScriptedPlayback?.TryStart(sequence) != true) return false;
        if (ScriptedPlayback.DestinationOpen is bool open)
            Open = open;
        return true;
    }

    public ActiveSequenceActor? Advance(float dt)
    {
        _nativeRig?.Advance(dt);
        if (ScriptedPlayback is { } playback)
        {
            bool canPass = playback.CanPass(Open);
            _collider.Disabled = !Data.BlocksPlayers ? !Data.CanBeUsed : canPass;
            OpenFraction = canPass ? 1f : 0f;
            return playback.CompletedSequence;
        }

        float target = Open ? 1f : 0f;
        if (MathF.Abs(OpenFraction - target) > 0.001f)
        {
            OpenFraction = Mathf.MoveToward(OpenFraction, target, dt * 1.15f);
            if (!UsesSkeletalAnim)
                ApplySlidePose();
        }
        _collider.Disabled = !Data.BlocksPlayers ? !Data.CanBeUsed : OpenFraction > 0.55f;
        return null;
    }

    public void SetLocked(bool locked)
    {
        Locked = locked;
        var color = locked
            ? (Data.IsShockable ? new Color(0.25f, 0.80f, 1.0f) : new Color(1f, 0.20f, 0.14f))
            : new Color(0.20f, 0.95f, 0.50f);
        _statusMaterial.AlbedoColor = color;
        _statusMaterial.Emission = color;
    }

    public bool TrySetOpen(bool open, CutsceneDirector cutscenes)
    {
        if (Open == open) return false;
        if (ScriptedPlayback?.Active is { } sequence)
        {
            if (!sequence.Loop) return false;
            cutscenes.CompleteSequence(sequence);
        }
        Open = open;
        if (UsesSkeletalAnim && _nativeRig is { } nativeDoor)
        {
            if (open)
                nativeDoor.Play(_openClipName, loop: false, blendSeconds: 0.08f, forceRestart: true, allowPartial: false);
            else if (!string.IsNullOrEmpty(_closeClipName))
                nativeDoor.Play(_closeClipName, loop: false, blendSeconds: 0.08f, forceRestart: true, allowPartial: false);
            else if (!string.IsNullOrEmpty(_openClipName))
                nativeDoor.PlayBackwards(_openClipName, blendSeconds: 0.08f, allowPartial: false);
        }
        else if (UsesSkeletalAnim && _animPlayer is not null)
        {
            if (open)
                GltfRigLoader.PlayClip(_animPlayer, _openClipName, loop: false, blendSeconds: 0.08f, forceRestart: true);
            else if (!string.IsNullOrEmpty(_closeClipName))
                GltfRigLoader.PlayClip(_animPlayer, _closeClipName, loop: false, blendSeconds: 0.08f, forceRestart: true);
            else if (!string.IsNullOrEmpty(_openClipName))
                _animPlayer.PlayBackwards(_openClipName);
        }
        return true;
    }

    public void RestoreOpenState(bool open)
    {
        ScriptedPlayback?.Reset();
        Open = open;
        OpenFraction = open ? 1f : 0f;
        if (_nativeRig is { } nativeDoor && !string.IsNullOrEmpty(_openClipName))
        {
            double targetTime = open && nativeDoor.Rig.TryReadClip(_openClipName, out var clip) ? clip.DurationSeconds : 0.0;
            nativeDoor.Park(_openClipName, targetTime, allowPartial: false);
        }
        else if (_animPlayer is not null && !string.IsNullOrEmpty(_openClipName))
        {
            var animation = _animPlayer.GetAnimation(_openClipName);
            _animPlayer.Play(_openClipName, customBlend: 0f);
            _animPlayer.Seek(open && animation is not null ? animation.Length : 0.0, update: true);
            _animPlayer.Pause();
        }
        else
        {
            ApplySlidePose();
        }
        _collider.Disabled = !Data.BlocksPlayers ? !Data.CanBeUsed : open;
    }

    private void ApplySlidePose()
    {
        if (_splitLeaves.Count == 0)
        {
            _panel.Position = _slideOffset * OpenFraction;
            return;
        }

        foreach (var (node, closedPos, slideDelta) in _splitLeaves)
            node.Position = closedPos + slideDelta * OpenFraction;
    }
}
