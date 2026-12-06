using System.Numerics;

namespace DeepSea.Core;

/// <summary>
/// Tracks persistent vehicle/socket attachments (such as bathysphere rides),
/// bathysphere mode toggles, and pressure region transitions generically across maps.
/// </summary>
public sealed class VehicleAttachmentDirector
{
    private bool _hasAnchorPos;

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
    public bool HasPendingTeleportSnap { get; private set; }

    public void AttachToVehicle(string targetActorLabel, string? markerBoneName, bool enableBathysphereMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetActorLabel);

        TargetActorLabel = targetActorLabel.Trim();
        MarkerBoneName = string.IsNullOrWhiteSpace(markerBoneName) ? null : markerBoneName.Trim();
        IsAttachedToVehicle = true;
        HasPendingTeleportSnap = true;
        _hasAnchorPos = false;
        CurrentVehicleAnchorWorldPos = Vector3.Zero;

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
        CurrentVehicleAnchorWorldPos = Vector3.Zero;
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
        out Vector3 worldDelta)
    {
        if (!IsAttachedToVehicle)
        {
            worldDelta = Vector3.Zero;
            newPlayerPos = currentPlayerPos;
            return false;
        }

        if (HasPendingTeleportSnap || !_hasAnchorPos)
        {
            HasPendingTeleportSnap = false;
            _hasAnchorPos = true;
            CurrentVehicleAnchorWorldPos = newSocketWorldPos;
            worldDelta = newSocketWorldPos - currentPlayerPos;
            newPlayerPos = newSocketWorldPos;
            return true;
        }

        worldDelta = newSocketWorldPos - CurrentVehicleAnchorWorldPos;
        CurrentVehicleAnchorWorldPos = newSocketWorldPos;
        newPlayerPos = currentPlayerPos + worldDelta;
        return true;
    }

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
        HasPendingTeleportSnap = false;
        _hasAnchorPos = false;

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
