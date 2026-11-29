namespace DeepSea.Core;

/// <summary>
/// Player collision dimensions and movement parameters in meters and seconds.
/// </summary>
public interface IMovementProfile
{
    string Name { get; }
    float StandingHeightMeters { get; }
    float CrouchHeightMeters { get; }
    float CapsuleRadiusMeters { get; }
    float EyeHeightStandingMeters { get; }
    float EyeHeightCrouchMeters { get; }
    float WalkSpeedMetersPerSec { get; }
    float CrouchSpeedMetersPerSec { get; }
    float JumpSpeedMetersPerSec { get; }
    float GravityMetersPerSecSq { get; }
    float AirControl { get; }
    float MaxStepHeightMeters { get; }
}

/// <summary>
/// BioShock 1 classic player parameters from Engine.Pawn / ShockPlayer defaults
/// (CollisionHeight 78 UU half-height = 1.56 m full, BaseEyeHeight +64 UU above center = 1.42 m above feet,
/// CollisionRadius 34 UU = 0.34 m, CrouchHeight 40 UU half-height = 0.80 m full,
/// JumpZ 525 UU/s = 5.25 m/s, Gravity -1500 UU/s^2 = -15 m/s^2).
/// </summary>
public sealed class ClassicMovementProfile : IMovementProfile
{
    public static ClassicMovementProfile Instance { get; } = new();

    public string Name => "Classic";
    public float StandingHeightMeters => 1.56f;
    public float CrouchHeightMeters => 0.80f;
    public float CapsuleRadiusMeters => 0.34f;
    public float EyeHeightStandingMeters => 1.42f;
    public float EyeHeightCrouchMeters => 0.72f;
    public float WalkSpeedMetersPerSec => 4.4f;
    public float CrouchSpeedMetersPerSec => 2.2f;
    public float JumpSpeedMetersPerSec => 5.25f;
    public float GravityMetersPerSecSq => 15.0f;
    public float AirControl => 0.15f;
    public float MaxStepHeightMeters => 0.42f;
}
