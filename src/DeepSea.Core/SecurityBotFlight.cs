using System.Numerics;

namespace DeepSea.Core;

public static class SecurityBotFlight
{
    public static Vector3 Follow(Vector3 position, Vector3 target, float range, float height, float travel)
    {
        var radial = new Vector3(position.X - target.X, 0, position.Z - target.Z);
        if (radial.LengthSquared() > 0) radial = Vector3.Normalize(radial);
        var delta = target + radial * range + Vector3.UnitY * height - position;
        return delta.LengthSquared() > travel * travel ? position + Vector3.Normalize(delta) * travel : position + delta;
    }
}
