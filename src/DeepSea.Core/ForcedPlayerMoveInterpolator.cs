using System.Numerics;

namespace DeepSea.Core;

/// <summary>Interpolates timed ActionForcePlayerMove motion and rotation at authored Unreal rates.</summary>
public sealed class ForcedPlayerMoveInterpolator
{
    public const float UnrealUnitsToMeters = 0.01f;
    public const float UnrealRotatorToRadians = MathF.Tau / 65536f;
    private const float PosEps = 0.005f;
    private const float AngEps = 0.005f;

    public bool IsActive { get; private set; }
    public ForcedPlayerMoveRequest? ActiveRequest { get; private set; }
    public float LinearSpeedMetersPerSecond { get; private set; }
    public float AngularSpeedRadiansPerSecond { get; private set; }

    public bool Begin(ForcedPlayerMoveRequest request)
    {
        float linear = request.LocationDeltaPerSecond is float l && float.IsFinite(l) && l > 0f ? l * UnrealUnitsToMeters : 0f;
        float angular = request.RotationDeltaPerSecond is float r && float.IsFinite(r) && r > 0f ? r * UnrealRotatorToRadians : 0f;
        if (linear <= 0f && angular <= 0f) { Cancel(); return false; }

        ActiveRequest = request;
        LinearSpeedMetersPerSecond = linear;
        AngularSpeedRadiansPerSecond = angular;
        IsActive = true;
        return true;
    }

    public bool Step(float dt, Vector3 currentPos, float currentYaw, float currentPitch,
        Vector3 targetPos, float targetYaw, float targetPitch,
        out Vector3 nextPos, out float nextYaw, out float nextPitch)
    {
        float safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        if (!IsActive) { nextPos = targetPos; nextYaw = targetYaw; nextPitch = targetPitch; return true; }

        Vector3 delta = targetPos - currentPos;
        float dist = delta.Length();
        bool posDone = LinearSpeedMetersPerSecond <= 0f || !float.IsFinite(dist) || dist <= PosEps ||
            LinearSpeedMetersPerSecond * safeDt >= dist - PosEps;
        nextPos = posDone ? targetPos : currentPos + delta * (LinearSpeedMetersPerSecond * safeDt / dist);

        float maxAng = AngularSpeedRadiansPerSecond * safeDt;
        float yawDiff = float.IsFinite(targetYaw) && float.IsFinite(currentYaw)
            ? MathF.IEEERemainder(targetYaw - currentYaw, MathF.Tau) : 0f;
        bool yawDone = AngularSpeedRadiansPerSecond <= 0f || MathF.Abs(yawDiff) <= AngEps || maxAng >= MathF.Abs(yawDiff) - AngEps;
        nextYaw = yawDone ? targetYaw : MathF.IEEERemainder(currentYaw + MathF.Sign(yawDiff) * maxAng, MathF.Tau);

        float pitchDiff = float.IsFinite(targetPitch) && float.IsFinite(currentPitch) ? targetPitch - currentPitch : 0f;
        bool pitchDone = AngularSpeedRadiansPerSecond <= 0f || MathF.Abs(pitchDiff) <= AngEps || maxAng >= MathF.Abs(pitchDiff) - AngEps;
        nextPitch = pitchDone ? targetPitch : currentPitch + MathF.Sign(pitchDiff) * maxAng;

        if (posDone && yawDone && pitchDone) { Cancel(); return true; }
        return false;
    }

    public int? Cancel()
    {
        int? cancelledRef = IsActive ? ActiveRequest?.ActionRef : null;
        IsActive = false;
        ActiveRequest = null;
        LinearSpeedMetersPerSecond = 0f;
        AngularSpeedRadiansPerSecond = 0f;
        return cancelledRef;
    }
}
