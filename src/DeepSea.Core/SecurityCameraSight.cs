using System.Numerics;

namespace DeepSea.Core;

/// <summary>Range, view angle and continuous inspection time for a security camera.</summary>
public sealed class SecurityCameraSight(float rangeMeters, float fieldOfViewDegrees, float inspectionSeconds)
{
    private readonly float _minimumDot = MathF.Cos(Math.Clamp(fieldOfViewDegrees, 0, 360) * MathF.PI / 360);
    private ulong _inspecting;
    private float _elapsed;
    public bool Identified { get; private set; }

    public bool InView(Vector3 offset, Vector3 forward)
    {
        float distance = offset.Length();
        return distance > 0 && distance <= rangeMeters && Vector3.Dot(offset, forward) >= distance * _minimumDot;
    }

    /// <summary>Signals a newly identified target, or repeats identification after a spawn assignment. Zero denotes loss of sight.</summary>
    public bool Inspect(ulong target, float delta, bool retryIdentified = false)
    {
        if (target != _inspecting)
        {
            _inspecting = target;
            _elapsed = 0;
            Identified = false;
        }
        if (target == 0) return false;
        if (Identified) return retryIdentified;
        _elapsed += delta;
        Identified = _elapsed >= inspectionSeconds;
        return Identified;
    }
}
