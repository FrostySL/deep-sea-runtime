using Godot;

namespace DeepSea.Game;

/// <summary>
/// Fullscreen post-FX overlay beneath the gameplay HUD for waterline wave-trough refraction
/// and refractive water droplets on the camera lens.
/// </summary>
internal sealed partial class WaterPostFxOverlay : CanvasLayer
{
    private const int OverlayLayer = 8;
    private const float DefaultWetnessDecaySeconds = 10.0f;

    private ColorRect? _underwaterRect;
    private ShaderMaterial? _underwaterMaterial;
    private BackBufferCopy? _underwaterBackBuffer;
    private ColorRect? _waveRect;
    private ShaderMaterial? _waveMaterial;
    private BackBufferCopy? _backBufferCopy;
    private ColorRect? _dropletsRect;
    private ShaderMaterial? _dropletsMaterial;

    private bool _waveDipActive;
    private float _waveDipDuration = 0.75f;
    private float _waveDipElapsed;
    private float _waveIntensity;
    private float _wetness;
    private float _submersion;
    private float _shaderTime;

    public float WaveIntensity => _waveIntensity;
    public float Wetness => _wetness;
    public float Submersion => _submersion;

    public override void _Ready()
    {
        Layer = OverlayLayer;
        EnsureVisuals();
        SyncVisualState();
    }

    public override void _Process(double delta)
    {
        Advance(delta);
    }

    public void TriggerWaveDip(float durationSeconds = 0.75f)
    {
        EnsureVisuals();
        _waveDipDuration = float.IsFinite(durationSeconds) ? Math.Max(0.05f, durationSeconds) : 0.75f;
        _waveDipElapsed = 0f;
        _waveDipActive = true;
        _waveIntensity = 0.35f;
        SyncVisualState();
    }

    public void SetWetness(float wetness)
    {
        EnsureVisuals();
        _wetness = float.IsFinite(wetness) ? Math.Clamp(wetness, 0f, 1f) : 0f;
        SyncVisualState();
    }

    public void SetUnderwaterImmersion(float target, float delta = 0f)
    {
        EnsureVisuals();
        float clampedTarget = float.IsFinite(target) ? Math.Clamp(target, 0f, 1f) : 0f;
        if (delta > 0f && float.IsFinite(delta))
        {
            float rate = clampedTarget > _submersion ? 7.0f : 9.0f;
            _submersion = Mathf.MoveToward(_submersion, clampedTarget, delta * rate);
        }
        else
        {
            _submersion = clampedTarget;
        }
        SyncVisualState();
    }

    public void TriggerSplash(float amount = 1f)
    {
        EnsureVisuals();
        float clamped = float.IsFinite(amount) ? Math.Clamp(amount, 0f, 1f) : 1f;
        _wetness = Math.Max(_wetness, clamped);
        SyncVisualState();
    }

    public void Advance(double delta)
    {
        EnsureVisuals();

        float dt = delta > 0.0 && double.IsFinite(delta) ? (float)delta : 0f;
        if (dt > 0f)
        {
            _shaderTime += dt;

            if (_waveDipActive)
            {
                _waveDipElapsed += dt;
                float u = _waveDipDuration > 0f ? Math.Clamp(_waveDipElapsed / _waveDipDuration, 0f, 1f) : 1f;
                if (u >= 1f)
                {
                    _waveDipActive = false;
                    _waveIntensity = 0f;
                }
                else
                {
                    _waveIntensity = u < 0.2f
                        ? 0.35f + 0.65f * (u / 0.2f)
                        : MathF.Pow(1f - (u - 0.2f) / 0.8f, 1.4f);
                }
            }

            if (_wetness > 0f)
                _wetness = MathF.Max(0f, _wetness - dt / DefaultWetnessDecaySeconds);
        }

        SyncVisualState();
    }

    public void Reset()
    {
        _waveDipActive = false;
        _waveDipElapsed = 0f;
        _waveIntensity = 0f;
        _wetness = 0f;
        _submersion = 0f;
        _shaderTime = 0f;
        SyncVisualState();
    }

    private void EnsureVisuals()
    {
        Layer = OverlayLayer;

        if (_underwaterRect is null || !GodotObject.IsInstanceValid(_underwaterRect))
        {
            var uwShader = GD.Load<Shader>("res://shaders/UnderwaterPostFx.gdshader");
            _underwaterMaterial = new ShaderMaterial { Shader = uwShader };
            _underwaterMaterial.SetShaderParameter("submersion", 0f);
            _underwaterMaterial.SetShaderParameter("time_sec", 0f);

            _underwaterRect = new ColorRect
            {
                Name = "UnderwaterPostFxRect",
                Color = Colors.White,
                AnchorLeft = 0f,
                AnchorTop = 0f,
                AnchorRight = 1f,
                AnchorBottom = 1f,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Material = _underwaterMaterial,
                Visible = false
            };
            AddChild(_underwaterRect);
        }

        if (_underwaterBackBuffer is null || !GodotObject.IsInstanceValid(_underwaterBackBuffer))
        {
            _underwaterBackBuffer = new BackBufferCopy
            {
                Name = "UnderwaterPostFxBackBuffer",
                CopyMode = BackBufferCopy.CopyModeEnum.Viewport,
                Visible = false
            };
            AddChild(_underwaterBackBuffer);
        }

        if (_waveRect is null || !GodotObject.IsInstanceValid(_waveRect))
        {
            var waveShader = GD.Load<Shader>("res://shaders/WaveRefraction.gdshader");
            _waveMaterial = new ShaderMaterial { Shader = waveShader };
            _waveMaterial.SetShaderParameter("intensity", 0f);
            _waveMaterial.SetShaderParameter("wave_height", 0.42f);
            _waveMaterial.SetShaderParameter("time_sec", 0f);

            _waveRect = new ColorRect
            {
                Name = "WaveRefractionRect",
                Color = Colors.White,
                AnchorLeft = 0f,
                AnchorTop = 0f,
                AnchorRight = 1f,
                AnchorBottom = 1f,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Material = _waveMaterial,
                Visible = false
            };
            AddChild(_waveRect);
        }

        if (_backBufferCopy is null || !GodotObject.IsInstanceValid(_backBufferCopy))
        {
            _backBufferCopy = new BackBufferCopy
            {
                Name = "WaterPostFxBackBuffer",
                CopyMode = BackBufferCopy.CopyModeEnum.Viewport,
                Visible = false
            };
            AddChild(_backBufferCopy);
        }

        if (_dropletsRect is null || !GodotObject.IsInstanceValid(_dropletsRect))
        {
            var dropletsShader = GD.Load<Shader>("res://shaders/LensDroplets.gdshader");
            _dropletsMaterial = new ShaderMaterial { Shader = dropletsShader };
            _dropletsMaterial.SetShaderParameter("wetness", 0f);
            _dropletsMaterial.SetShaderParameter("time_sec", 0f);

            _dropletsRect = new ColorRect
            {
                Name = "LensDropletsRect",
                Color = Colors.White,
                AnchorLeft = 0f,
                AnchorTop = 0f,
                AnchorRight = 1f,
                AnchorBottom = 1f,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Material = _dropletsMaterial,
                Visible = false
            };
            AddChild(_dropletsRect);
        }
    }

    private void SyncVisualState()
    {
        bool showUnderwater = _submersion > 0.001f;
        bool showWave = _waveIntensity > 0.001f;
        bool showDroplets = _wetness > 0.001f;

        if (_underwaterMaterial is not null && GodotObject.IsInstanceValid(_underwaterMaterial))
        {
            _underwaterMaterial.SetShaderParameter("submersion", _submersion);
            _underwaterMaterial.SetShaderParameter("time_sec", _shaderTime);
        }
        if (_underwaterRect is not null && GodotObject.IsInstanceValid(_underwaterRect))
            _underwaterRect.Visible = showUnderwater;
        if (_underwaterBackBuffer is not null && GodotObject.IsInstanceValid(_underwaterBackBuffer))
            _underwaterBackBuffer.Visible = showUnderwater && (showWave || showDroplets);

        if (_waveMaterial is not null && GodotObject.IsInstanceValid(_waveMaterial))
        {
            _waveMaterial.SetShaderParameter("intensity", _waveIntensity);
            _waveMaterial.SetShaderParameter("time_sec", _shaderTime);
        }
        if (_waveRect is not null && GodotObject.IsInstanceValid(_waveRect))
            _waveRect.Visible = showWave;

        if (_backBufferCopy is not null && GodotObject.IsInstanceValid(_backBufferCopy))
            _backBufferCopy.Visible = showWave && showDroplets;

        if (_dropletsMaterial is not null && GodotObject.IsInstanceValid(_dropletsMaterial))
        {
            _dropletsMaterial.SetShaderParameter("wetness", _wetness);
            _dropletsMaterial.SetShaderParameter("time_sec", _shaderTime);
        }
        if (_dropletsRect is not null && GodotObject.IsInstanceValid(_dropletsRect))
            _dropletsRect.Visible = showDroplets;

        Visible = showUnderwater || showWave || showDroplets;
    }
}
