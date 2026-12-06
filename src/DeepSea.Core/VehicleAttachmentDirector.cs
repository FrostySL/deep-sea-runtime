using System.Numerics;

namespace DeepSea.Core;

/// <summary>
/// Tracks persistent vehicle/socket attachments (such as bathysphere rides),
/// bathysphere mode toggles, and pressure region transitions generically across maps.
/// </summary>
public sealed class VehicleAttachmentDirector
{
    private bool _hasAnchorPos;
    private bool _hasAnchorYaw;

    public event Action<bool>? BathysphereModeChanged;
    public event Action<string?, string?>? VehicleAttachmentChanged;
    public event Action<float>? PressureChanged;

    public bool IsBathysphereMode { get; private set; }
    public bool IsAttachedToVehicle { get; private set; }
    public string? TargetActorLabel { get; private set; }
    public string? MarkerBoneName { get; private set; }
    public float CurrentPressure { get; private set; }
    public string? CurrentPressureRegion { get; private set; }
    public Vector3 CurrentVehicleAnchorWorldPos { get; private set; }
    public float CurrentVehicleAnchorWorldYawRadians { get; private set; }
    public bool HasPendingTeleportSnap { get; private set; }

    public void AttachToVehicle(string targetActorLabel, string? markerBoneName, bool enableBathysphereMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetActorLabel);

        TargetActorLabel = targetActorLabel.Trim();
        MarkerBoneName = string.IsNullOrWhiteSpace(markerBoneName) ? null : markerBoneName.Trim();
        IsAttachedToVehicle = true;
        HasPendingTeleportSnap = true;
        _hasAnchorPos = false;
        _hasAnchorYaw = false;
        CurrentVehicleAnchorWorldPos = Vector3.Zero;
        CurrentVehicleAnchorWorldYawRadians = 0f;

        if (enableBathysphereMode)
            SetBathysphereMode(true);

        VehicleAttachmentChanged?.Invoke(TargetActorLabel, MarkerBoneName);
    }

    public void DetachFromVehicle()
    {
        if (!IsAttachedToVehicle && TargetActorLabel is null && MarkerBoneName is null)
            return;

        IsAttachedToVehicle = false;
        TargetActorLabel = null;
        MarkerBoneName = null;
        HasPendingTeleportSnap = false;
        _hasAnchorPos = false;
        _hasAnchorYaw = false;
        CurrentVehicleAnchorWorldPos = Vector3.Zero;
        CurrentVehicleAnchorWorldYawRadians = 0f;
        VehicleAttachmentChanged?.Invoke(null, null);
    }

    public void SetBathysphereMode(bool enabled)
    {
        if (IsBathysphereMode == enabled)
            return;

        IsBathysphereMode = enabled;
        BathysphereModeChanged?.Invoke(enabled);
    }

    public void SetPressure(float pressure)
    {
        if (!float.IsFinite(pressure))
            return;

        CurrentPressure = pressure;
        PressureChanged?.Invoke(pressure);
    }

    public bool ComputeStepCarry(
        Vector3 currentPlayerPos,
        Vector3 newSocketWorldPos,
        out Vector3 newPlayerPos,
        out Vector3 worldDelta) =>
        ComputeStepCarry(currentPlayerPos, newSocketWorldPos, float.NaN, out newPlayerPos, out worldDelta, out _);

    public bool ComputeStepCarry(
        Vector3 currentPlayerPos,
        Vector3 newSocketWorldPos,
        float newSocketWorldYawRadians,
        out Vector3 newPlayerPos,
        out Vector3 worldDelta,
        out float yawDeltaRadians)
    {
        if (!IsAttachedToVehicle)
        {
            worldDelta = Vector3.Zero;
            newPlayerPos = currentPlayerPos;
            yawDeltaRadians = 0f;
            return false;
        }

        bool validYaw = float.IsFinite(newSocketWorldYawRadians);

        if (HasPendingTeleportSnap || !_hasAnchorPos)
        {
            HasPendingTeleportSnap = false;
            _hasAnchorPos = true;
            CurrentVehicleAnchorWorldPos = newSocketWorldPos;
            if (validYaw)
            {
                CurrentVehicleAnchorWorldYawRadians = NormalizeAngle(newSocketWorldYawRadians);
                _hasAnchorYaw = true;
            }
            else
            {
                CurrentVehicleAnchorWorldYawRadians = 0f;
                _hasAnchorYaw = false;
            }
            worldDelta = newSocketWorldPos - currentPlayerPos;
            newPlayerPos = newSocketWorldPos;
            yawDeltaRadians = 0f;
            return true;
        }

        Vector3 oldAnchorPos = CurrentVehicleAnchorWorldPos;
        float deltaYaw = 0f;
        if (validYaw)
        {
            if (_hasAnchorYaw)
                deltaYaw = ShortestAngleDelta(CurrentVehicleAnchorWorldYawRadians, newSocketWorldYawRadians);
            CurrentVehicleAnchorWorldYawRadians = NormalizeAngle(newSocketWorldYawRadians);
            _hasAnchorYaw = true;
        }

        Vector3 localOffset = currentPlayerPos - oldAnchorPos;
        if (MathF.Abs(deltaYaw) > 1e-6f && (localOffset.X != 0f || localOffset.Z != 0f))
        {
            (float sinYaw, float cosYaw) = MathF.SinCos(deltaYaw);
            localOffset = new Vector3(
                cosYaw * localOffset.X + sinYaw * localOffset.Z,
                localOffset.Y,
                -sinYaw * localOffset.X + cosYaw * localOffset.Z);
        }

        CurrentVehicleAnchorWorldPos = newSocketWorldPos;
        newPlayerPos = newSocketWorldPos + localOffset;
        worldDelta = newPlayerPos - currentPlayerPos;
        yawDeltaRadians = deltaYaw;
        return true;
    }

    private static float NormalizeAngle(float radians) =>
        (float)Math.IEEERemainder(radians, Math.Tau);

    private static float ShortestAngleDelta(float fromRadians, float toRadians) =>
        (float)Math.IEEERemainder((double)toRadians - fromRadians, Math.Tau);

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionEnableBathysphereModeForPlayer":
            {
                bool enable = ReadBool(args, "EnableBathysphereMode", "bEnable", "Enable", "Enabled") ?? false;
                SetBathysphereMode(enable);
                if (!enable && IsAttachedToVehicle)
                    DetachFromVehicle();
                return true;
            }

            case "ActionChangePressure":
            {
                float pressure = (float)ScriptActionArgs.Number(args, 0.0,
                    "DesiredPressure", "Pressure", "TargetPressure");
                CurrentPressureRegion = ScriptActionArgs.Text(args, "RegionName", "Region");
                SetPressure(pressure);
                return true;
            }

            case "ActionForcePlayerMove":
            {
                string? targetLabel = ScriptActionArgs.Text(args,
                    "TargetActorLabel", "MarkerLabel", "DestinationLabel", "TargetLabel", "Target");
                string? boneName = ScriptActionArgs.Text(args, "MarkerBoneName", "BoneName", "SocketName");
                if (string.IsNullOrWhiteSpace(targetLabel))
                    return false;

                bool disablePhysics = ReadBool(args, "DisablePhysics", "bDisablePhysics") ?? false;
                if (string.IsNullOrWhiteSpace(boneName) && !IsBathysphereMode && !disablePhysics)
                    return false;

                AttachToVehicle(targetLabel, boneName, IsBathysphereMode);
                return true;
            }

            default:
                return false;
        }
    }

    public void ResetOnMapLoad()
    {
        bool wasAttached = IsAttachedToVehicle;
        bool wasBathysphere = IsBathysphereMode;

        IsBathysphereMode = false;
        IsAttachedToVehicle = false;
        TargetActorLabel = null;
        MarkerBoneName = null;
        CurrentPressure = 0f;
        CurrentPressureRegion = null;
        CurrentVehicleAnchorWorldPos = Vector3.Zero;
        CurrentVehicleAnchorWorldYawRadians = 0f;
        HasPendingTeleportSnap = false;
        _hasAnchorPos = false;
        _hasAnchorYaw = false;

        if (wasBathysphere)
            BathysphereModeChanged?.Invoke(false);
        if (wasAttached)
            VehicleAttachmentChanged?.Invoke(null, null);
    }

    private static bool? ReadBool(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (args.TryGetValue(key, out var raw) && ScriptActionArgs.Boolean(raw) is bool b)
                return b;
        }
        return null;
    }
}
