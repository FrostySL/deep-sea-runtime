using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays the native equipped hand and announces the authored release before returning to idle.</summary>
internal sealed class EquippedElectroBoltIdle(
    string clip, EquippedElectroBoltCastBinding? cast, NativeFirstPersonRig source, BsmLevelData level, GodotMaterialFactory materials)
{
    private readonly NativeScriptedHands _hands = new(source, level, materials, equippedIdle: true);
    private const float CastEffectSeconds = 0.35f;
    private float? _castElapsed;
    private bool _castPose;

    public Node3D Root => _hands.Root;
    public bool IsPlaying => _hands.IsPlaying;
    public bool IsCasting => _castElapsed.HasValue;
    public Node3D? FindSocket(string name) => _hands.FindSocket(name);

    public bool SetActive(bool active)
    {
        if (active && !IsPlaying)
            Root.Visible = _hands.TryPlay(clip, rate: 1f, loop: true);
        else if (!active && IsPlaying)
        {
            _hands.Stop(resetEffects: true);
            _castElapsed = null;
            _castPose = false;
        }
        return IsPlaying;
    }

    public bool TryBeginCast()
    {
        if (cast is null || IsCasting) return false;
        SetActive(false);
        if (!_hands.TryPlay(cast.ClipName, rate: 1f, loop: false)) return false;
        _castElapsed = 0f;
        _castPose = true;
        Root.Show();
        return true;
    }

    public bool Advance(float dt)
    {
        if (_castElapsed is not { } before || cast is null)
        {
            _hands.Advance(dt);
            return false;
        }

        float after = before + dt;
        _castElapsed = after;
        _hands.Advance(dt, processEffects: false);
        bool release = before < cast.ReleaseSeconds && after >= cast.ReleaseSeconds;
        if (_castPose && _hands.ClipTimeSeconds >= _hands.DurationSeconds)
        {
            _castPose = false;
            _hands.TryPlay(clip, rate: 1f, loop: true);
        }
        if (after >= cast.ReleaseSeconds + CastEffectSeconds) _castElapsed = null;
        return release;
    }
}
