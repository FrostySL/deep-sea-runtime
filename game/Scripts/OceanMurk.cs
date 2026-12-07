using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Applies the underwater zone fog while the camera is below the underside of an ocean surface.</summary>
public partial class OceanMurk : Node
{
    private readonly Vector3[] _triangles;
    private Godot.Environment? _murked;

    private readonly Func<Vector3, LevelZoneFog?> _fogAt;

    // The original draws the zone colour untonemapped and shows it about this much brighter than authored
    // (measured on screenshots of the original: authored 9,13,11 appears as 30,40,34).
    private const float Brightness = 3.1f / 255f;

    private (Godot.Environment.ToneMapper Mode, float Exposure, bool Volumetric) _dry;

    public bool Submerged { get; private set; }

    public OceanMurk() : this([], _ => null) { }

    public OceanMurk(Vector3[] triangles, Func<Vector3, LevelZoneFog?> fogAt)
    {
        Name = "OceanMurk";
        _triangles = triangles;
        _fogAt = fogAt;
    }

    public override void _Process(double delta)
    {
        var camera = GetViewport().GetCamera3D();
        var environment = camera?.GetWorld3D().Environment;
        bool submerged = Submerged = camera is not null && IsBelow(camera.GlobalPosition);

        var fog = submerged ? _fogAt(camera!.GlobalPosition) : null;

        if (_murked is not null && (fog is null || _murked != environment))
        {
            _murked.FogEnabled = false;
            (_murked.TonemapMode, _murked.TonemapExposure, _murked.VolumetricFogEnabled) = _dry;
            _murked = null;
        }
        if (fog is null || environment is null) return;
        if (_murked is null)
            _dry = (environment.TonemapMode, environment.TonemapExposure, environment.VolumetricFogEnabled);
        environment.TonemapMode = Godot.Environment.ToneMapper.Linear;
        environment.TonemapExposure = 1f;
        environment.VolumetricFogEnabled = false;

        environment.FogEnabled = true;
        environment.FogMode = Godot.Environment.FogModeEnum.Depth;
        environment.FogLightColor = new Color(fog.Color.R * Brightness, fog.Color.G * Brightness, fog.Color.B * Brightness);
        environment.FogDensity = 1f;
        environment.FogDepthCurve = 1f;
        environment.FogDepthBegin = fog.StartMeters;
        environment.FogDepthEnd = fog.EndMeters;
        environment.FogSkyAffect = 1f;
        _murked = environment;
    }

    private bool IsBelow(Vector3 point)
    {
        for (int i = 0; i + 2 < _triangles.Length; i += 3)
            if (Geometry3D.RayIntersectsTriangle(point, Vector3.Up, _triangles[i], _triangles[i + 1], _triangles[i + 2]).VariantType != Variant.Type.Nil)
                return true;
        return false;
    }
}
