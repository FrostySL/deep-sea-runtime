namespace DeepSea.Core;

public static class SoundEffectRange
{
    public static bool IsBounded(SoundEffectRequest request) =>
        !request.IsLocal && float.IsFinite(request.OuterRadiusMeters) && request.OuterRadiusMeters > 0f;

    public static float Gain(SoundEffectRequest request, float distanceMeters)
    {
        if (!IsBounded(request)) return 1f;
        float outer = request.OuterRadiusMeters;
        if (distanceMeters >= outer) return 0f;
        float inner = float.IsFinite(request.InnerRadiusMeters) ? Math.Clamp(request.InnerRadiusMeters, 0f, outer) : 0f;
        if (distanceMeters <= inner) return 1f;
        return (outer - distanceMeters) / (outer - inner);
    }
}
