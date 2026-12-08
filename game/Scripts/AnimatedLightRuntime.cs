using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Applies placed and scripted light properties to Godot lights.</summary>
internal sealed class AnimatedLightRuntime
{
    private sealed class AnimatedLightState
    {
        public float BaseEnergy;
        public byte LightType;
        public byte Period;
        public byte Phase;
        public float Seed;
    }

    private readonly Dictionary<Light3D, AnimatedLightState> _lights = new();

    public void Initialize(IReadOnlyList<LevelLight> lights, IReadOnlyDictionary<int, List<Node3D>> actorNodes)
    {
        foreach (var definition in lights)
        {
            if (definition.LightType is not (4 or 9 or 0)) continue;
            if (!actorNodes.TryGetValue(definition.ActorExportRef, out var nodes)) continue;
            foreach (var node in nodes)
            {
                if (node is not Light3D light) continue;
                _lights[light] = new AnimatedLightState
                {
                    BaseEnergy = Math.Clamp(definition.Brightness * 1.35f, 0f, 4.8f),
                    LightType = definition.LightType,
                    Period = definition.LightPeriod,
                    Phase = definition.LightPhase,
                    Seed = (float)(light.GetInstanceId() % 997) * 0.13f
                };
                if (definition.LightType == 0)
                    light.LightEnergy = 0f;
            }
        }
    }

    public void Update(float elapsedSeconds)
    {
        foreach (var (light, state) in _lights)
        {
            if (!GodotObject.IsInstanceValid(light)) continue;
            if (state.LightType == 4) // LT_Flicker
            {
                float wave = 0.5f + 0.5f * MathF.Sin(elapsedSeconds * (14f + state.Period * 0.12f) + state.Seed) *
                             MathF.Cos(elapsedSeconds * 27.3f + state.Seed * 1.7f);
                light.LightEnergy = state.BaseEnergy * (wave > 0.28f ? 1.0f : 0.12f);
            }
            else if (state.LightType == 9) // LT_Pulse
            {
                float frequency = state.Period > 0 ? 64f / state.Period : 2.2f;
                float phase = state.Phase * (MathF.Tau / 256f);
                float pulse = 0.55f + 0.45f * MathF.Sin(elapsedSeconds * frequency + phase);
                light.LightEnergy = state.BaseEnergy * pulse;
            }
        }
    }

    public void Apply(IEnumerable<Node3D> targets, ActorLightProperties properties)
    {
        foreach (var node in targets)
        {
            if (node is not Light3D light) continue;
            if (!_lights.TryGetValue(light, out var state))
            {
                state = new AnimatedLightState
                {
                    BaseEnergy = light.LightEnergy,
                    LightType = 1,
                    Period = 32,
                    Phase = 0,
                    Seed = (float)(light.GetInstanceId() % 997) * 0.13f
                };
                _lights[light] = state;
            }
            if (properties.LightColor is { } color)
                light.LightColor = new Color(color.R / 255f, color.G / 255f, color.B / 255f);
            if (properties.CastsShadowMapShadows is bool castsShadows)
                light.ShadowEnabled = castsShadows;
            if (properties.LightBrightness is float brightness)
                state.BaseEnergy = brightness <= 0.001f ? 0f : Math.Clamp(brightness * 1.45f, 0f, 5.2f);
            if (properties.LightPeriod is byte period)
                state.Period = period;
            if (properties.LightPhase is byte phase)
                state.Phase = phase;
            if (properties.LightType is byte lightType)
                state.LightType = lightType;

            if (state.LightType == 0)
                light.LightEnergy = 0f;
            else if (state.LightType == 1)
                light.LightEnergy = state.BaseEnergy;
        }
    }
}
