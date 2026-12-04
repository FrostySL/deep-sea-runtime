using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>Applies an authored depth blur to the player view beneath the HUD.</summary>
public sealed class DepthOfFieldPresentation
{
    private MeshInstance3D? _surface;
    private ShaderMaterial? _material;

    public void Apply(Camera3D camera, DepthOfFieldFrame? frame)
    {
        if (frame is null)
        {
            if (GodotObject.IsInstanceValid(_surface)) _surface!.Hide();
            return;
        }

        if (!GodotObject.IsInstanceValid(_surface))
        {
            _material = new ShaderMaterial
            {
                Shader = GD.Load<Shader>("res://shaders/ScreenDepthOfField.gdshader"),
                RenderPriority = -128
            };
            _surface = new MeshInstance3D
            {
                Name = "ScreenDepthOfField",
                Mesh = new QuadMesh { Size = new Vector2(2, 2) },
                MaterialOverride = _material,
                ExtraCullMargin = 1f,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            camera.AddChild(_surface);
        }

        _material!.SetShaderParameter("blur_depths", new Vector3(frame.NearDepthMeters, frame.FocusDepthMeters, frame.FarDepthMeters));
        _material.SetShaderParameter("screen_radius", frame.Radius);
        _surface!.Show();
    }
}
