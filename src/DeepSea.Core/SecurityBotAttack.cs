using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record SecurityBotAttackSnapshot(float UntilBurst, float UntilShot, int ShotsRemaining, int BurstCount, bool IsFiring);

public sealed class SecurityBotAttack(SecurityBotGun gun, int seed)
{
    private float _untilBurst;
    private float _untilShot;
    private int _shotsRemaining;
    private int _burstCount;

    public bool IsFiring { get; private set; }
    public float BurstAgeSeconds => IsFiring ? Math.Max(0f, (gun.BurstShots - _shotsRemaining) / gun.FireRate - _untilShot) : 0f;

    public SecurityBotAttackSnapshot Capture() => new(_untilBurst, _untilShot, _shotsRemaining, _burstCount, IsFiring);

    public void Restore(SecurityBotAttackSnapshot snapshot)
    {
        _untilBurst = snapshot.UntilBurst;
        _untilShot = snapshot.UntilShot;
        _shotsRemaining = snapshot.ShotsRemaining;
        _burstCount = snapshot.BurstCount;
        IsFiring = snapshot.IsFiring;
    }

    public bool CanAim(Vector3 offset)
    {
        if (offset.LengthSquared() > gun.MaximumRangeMeters * gun.MaximumRangeMeters) return false;
        float horizontal = new Vector2(offset.X, offset.Z).Length();
        float pitch = MathF.Atan2(offset.Y, horizontal) * (180f / MathF.PI);
        float yaw = MathF.Atan2(offset.X, -offset.Z) * (180f / MathF.PI);
        return pitch >= gun.MinimumPitchDegrees && pitch <= gun.MaximumPitchDegrees && MathF.Abs(yaw) <= gun.MaximumYawDegrees;
    }

    /// <summary>Step the live-target gate and report a weapon shot on this tick.</summary>
    public bool Step(float dt, bool hasShot)
    {
        _untilBurst = Math.Max(0f, _untilBurst - dt);
        if (!hasShot)
        {
            IsFiring = false;
            return false;
        }
        if (IsFiring)
        {
            _untilShot -= dt;
            if (_untilShot > 0f) return false;
            if (_shotsRemaining > 0)
            {
                _untilShot += 1f / gun.FireRate;
                _shotsRemaining--;
                return true;
            }
            IsFiring = false;
        }
        if (_untilBurst > 0f) return false;

        IsFiring = true;
        var random = new Random(unchecked(seed + _burstCount++));
        _untilBurst = gun.MinimumBurstInterval + (gun.MaximumBurstInterval - gun.MinimumBurstInterval) * random.NextSingle();
        _untilShot = 1f / gun.FireRate;
        _shotsRemaining = gun.BurstShots - 1;
        return true;
    }
}
