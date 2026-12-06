using DeepSea.Packages;

namespace DeepSea.Core;

public enum AudioReverbPreset
{
    None,
    Room,
    BathRoom,
    Hall,
    Cathedral
}

public sealed record AudioReverbSettings(
    float RoomSize,
    float Damping,
    float Spread,
    float Wet,
    float Dry,
    float PredelayFeedback);

public enum FootstepAcousticKind
{
    Default,
    ShallowWater,
    WetStone,
    Stone,
    MetalGrate,
    BrassMetal,
    Wood
}

/// <summary>
/// Manages data-driven acoustic zone reverb presets, underwater low-pass filtering,
/// spatial 3D channel occlusion damping, surface footsteps, and ActionFadeVolumeOverride state.
/// </summary>
public sealed class AudioDirector
{
    public const float DryCutoffHz = 22000f;
    public const float SubmergedCutoffHz = 650f;
    public const float OccludedGainLinear = 0.20f;
    public const float OccludedCutoffHz = 900f;

    private const float ReverbTransitionRate = 4.0f;
    private const float UnderwaterTransitionRate = 8.0f;
    private const float OcclusionTransitionRate = 10.0f;

    private static readonly AudioReverbSettings NoneSettings = new(0.00f, 0.50f, 0.00f, 0.00f, 1.00f, 0.00f);
    private static readonly AudioReverbSettings RoomSettings = new(0.35f, 0.58f, 0.72f, 0.22f, 1.00f, 0.12f);
    private static readonly AudioReverbSettings BathRoomSettings = new(0.42f, 0.24f, 0.85f, 0.42f, 0.96f, 0.22f);
    private static readonly AudioReverbSettings HallSettings = new(0.68f, 0.46f, 0.90f, 0.36f, 0.95f, 0.28f);
    private static readonly AudioReverbSettings CathedralSettings = new(0.88f, 0.35f, 0.96f, 0.50f, 0.90f, 0.38f);

    private float _fadeStartLinearVolume = 1f;

    public event Action<float>? MasterVolumeChanged;

    public AudioReverbPreset TargetReverbPreset { get; private set; } = AudioReverbPreset.None;
    public AudioReverbSettings TargetReverb { get; private set; } = NoneSettings;
    public AudioReverbSettings CurrentReverb { get; private set; } = NoneSettings;
    public bool IsReverbActive => CurrentReverb.Wet > 0.005f;

    public bool IsSubmerged { get; private set; }
    public float UnderwaterBlend { get; private set; }
    public float UnderwaterCutoffHz { get; private set; } = DryCutoffHz;

    public float MasterLinearVolume { get; private set; } = 1f;
    public float TargetLinearVolume { get; private set; } = 1f;
    public float FadeDurationSeconds { get; private set; }
    public float ElapsedSeconds { get; private set; }
    public bool IsVolumeFadeActive { get; private set; }

    public static AudioReverbPreset ParseReverbPreset(string? reverbName)
    {
        if (string.IsNullOrWhiteSpace(reverbName))
            return AudioReverbPreset.None;

        string trimmed = reverbName.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
            return AudioReverbPreset.None;
        if (trimmed.Contains("BathRoom", StringComparison.OrdinalIgnoreCase))
            return AudioReverbPreset.BathRoom;
        if (trimmed.Contains("Cathedral", StringComparison.OrdinalIgnoreCase))
            return AudioReverbPreset.Cathedral;
        if (trimmed.Contains("Hall", StringComparison.OrdinalIgnoreCase))
            return AudioReverbPreset.Hall;
        if (trimmed.Contains("Room", StringComparison.OrdinalIgnoreCase))
            return AudioReverbPreset.Room;

        return AudioReverbPreset.None;
    }

    public static AudioReverbSettings GetPresetSettings(AudioReverbPreset preset) => preset switch
    {
        AudioReverbPreset.Room => RoomSettings,
        AudioReverbPreset.BathRoom => BathRoomSettings,
        AudioReverbPreset.Hall => HallSettings,
        AudioReverbPreset.Cathedral => CathedralSettings,
        _ => NoneSettings
    };

    public static FootstepAcousticKind ClassifyFootstep(
        string? surfaceType,
        bool isWetSurface = false,
        float waterDepthMeters = 0f)
    {
        if (float.IsFinite(waterDepthMeters) && waterDepthMeters > 0.02f)
            return FootstepAcousticKind.ShallowWater;

        if (!string.IsNullOrWhiteSpace(surfaceType))
        {
            string s = surfaceType.Trim();
            if (s.StartsWith("MVT_", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("EST_", StringComparison.OrdinalIgnoreCase))
            {
                s = s[4..];
            }

            if (s.Equals("Water", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Fluid", StringComparison.OrdinalIgnoreCase))
                return FootstepAcousticKind.ShallowWater;

            if (s.Equals("ThinMetal", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("MetalGrate", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Grate", StringComparison.OrdinalIgnoreCase))
                return FootstepAcousticKind.MetalGrate;

            if (s.Equals("ThickMetal", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("ElectricalMetal", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("WaterPipe", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Metal", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Brass", StringComparison.OrdinalIgnoreCase))
                return FootstepAcousticKind.BrassMetal;

            if (s.Equals("Wood", StringComparison.OrdinalIgnoreCase))
                return FootstepAcousticKind.Wood;

            if (s.Equals("Stone", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Concrete", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Plaster", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Rock", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Marble", StringComparison.OrdinalIgnoreCase))
                return isWetSurface ? FootstepAcousticKind.WetStone : FootstepAcousticKind.Stone;
        }

        return isWetSurface ? FootstepAcousticKind.WetStone : FootstepAcousticKind.Default;
    }

    public static void ComputeOccludedChannelGainAndCutoff(
        float currentOcclusion,
        float targetOcclusion,
        float dt,
        out float smoothedOcclusion,
        out float attenuationLinear,
        out float cutoffHz)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));

        float current = float.IsFinite(currentOcclusion) ? Math.Clamp(currentOcclusion, 0f, 1f) : 0f;
        float target = float.IsFinite(targetOcclusion) ? Math.Clamp(targetOcclusion, 0f, 1f) : 0f;
        float blend = dt == 0f ? 0f : 1f - MathF.Exp(-dt * OcclusionTransitionRate);
        smoothedOcclusion = Math.Clamp(current + (target - current) * blend, 0f, 1f);
        attenuationLinear = 1f + (OccludedGainLinear - 1f) * smoothedOcclusion;
        cutoffHz = DryCutoffHz * MathF.Pow(OccludedCutoffHz / DryCutoffHz, smoothedOcclusion);
    }

    public void SetReverbZone(string? reverbName)
    {
        var preset = ParseReverbPreset(reverbName);
        TargetReverbPreset = preset;
        TargetReverb = GetPresetSettings(preset);
    }

    public void SetSubmerged(bool isSubmerged) => IsSubmerged = isSubmerged;

    public void StartVolumeOverrideFade(float targetLinearVolume, float durationSeconds)
    {
        float clampedTarget = float.IsFinite(targetLinearVolume) ? Math.Clamp(targetLinearVolume, 0f, 1f) : 1f;
        float safeDuration = float.IsFinite(durationSeconds) ? Math.Max(0f, durationSeconds) : 0f;

        if (safeDuration <= 0.0001f)
        {
            IsVolumeFadeActive = false;
            _fadeStartLinearVolume = clampedTarget;
            TargetLinearVolume = clampedTarget;
            FadeDurationSeconds = 0f;
            ElapsedSeconds = 0f;
            if (MathF.Abs(MasterLinearVolume - clampedTarget) > 1e-6f)
            {
                MasterLinearVolume = clampedTarget;
                MasterVolumeChanged?.Invoke(MasterLinearVolume);
            }
            else
            {
                MasterLinearVolume = clampedTarget;
            }
            return;
        }

        _fadeStartLinearVolume = MasterLinearVolume;
        TargetLinearVolume = clampedTarget;
        FadeDurationSeconds = safeDuration;
        ElapsedSeconds = 0f;
        IsVolumeFadeActive = true;
    }

    public bool HandleWorldAction(WorldActionRequest request)
    {
        if (!string.Equals(request.ActionClass, "ActionFadeVolumeOverride", StringComparison.OrdinalIgnoreCase))
            return false;

        var args = request.Args;
        double rawVolume = ScriptActionArgs.Number(args, 0.0,
            "Volume", "TargetVolume", "VolumeOverride", "NewVolume", "TargetLinearVolume");
        float targetLinear = rawVolume > 1.0
            ? (float)Math.Clamp(rawVolume / 100.0, 0.0, 1.0)
            : (float)Math.Clamp(rawVolume, 0.0, 1.0);
        float duration = (float)Math.Clamp(
            ScriptActionArgs.Number(args, 0.0, "Duration", "DurationSeconds", "FadeTime", "Seconds"),
            0.0, float.MaxValue);

        StartVolumeOverrideFade(targetLinear, duration);
        return true;
    }

    public void ResetOnMapLoad()
    {
        TargetReverbPreset = AudioReverbPreset.None;
        TargetReverb = NoneSettings;
        CurrentReverb = NoneSettings;

        IsSubmerged = false;
        UnderwaterBlend = 0f;
        UnderwaterCutoffHz = DryCutoffHz;

        IsVolumeFadeActive = false;
        _fadeStartLinearVolume = 1f;
        TargetLinearVolume = 1f;
        FadeDurationSeconds = 0f;
        ElapsedSeconds = 0f;
        MasterLinearVolume = 1f;
        MasterVolumeChanged?.Invoke(1f);
    }

    public void Update(float dt, string? reverbName, bool isSubmerged)
    {
        SetReverbZone(reverbName);
        SetSubmerged(isSubmerged);
        Update(dt);
    }

    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));

        float reverbBlend = dt == 0f ? 0f : 1f - MathF.Exp(-dt * ReverbTransitionRate);
        if (reverbBlend > 0f)
        {
            CurrentReverb = new AudioReverbSettings(
                Lerp(CurrentReverb.RoomSize, TargetReverb.RoomSize, reverbBlend),
                Lerp(CurrentReverb.Damping, TargetReverb.Damping, reverbBlend),
                Lerp(CurrentReverb.Spread, TargetReverb.Spread, reverbBlend),
                Lerp(CurrentReverb.Wet, TargetReverb.Wet, reverbBlend),
                Lerp(CurrentReverb.Dry, TargetReverb.Dry, reverbBlend),
                Lerp(CurrentReverb.PredelayFeedback, TargetReverb.PredelayFeedback, reverbBlend));
        }

        float targetUnderwater = IsSubmerged ? 1f : 0f;
        float underwaterBlend = dt == 0f ? 0f : 1f - MathF.Exp(-dt * UnderwaterTransitionRate);
        if (underwaterBlend > 0f)
        {
            UnderwaterBlend = Math.Clamp(Lerp(UnderwaterBlend, targetUnderwater, underwaterBlend), 0f, 1f);
            UnderwaterCutoffHz = DryCutoffHz * MathF.Pow(SubmergedCutoffHz / DryCutoffHz, UnderwaterBlend);
        }

        if (IsVolumeFadeActive && dt > 0f)
        {
            ElapsedSeconds += dt;
            float t = FadeDurationSeconds > 0f ? Math.Clamp(ElapsedSeconds / FadeDurationSeconds, 0f, 1f) : 1f;
            MasterLinearVolume = Lerp(_fadeStartLinearVolume, TargetLinearVolume, t);
            if (t >= 1f)
                IsVolumeFadeActive = false;
            MasterVolumeChanged?.Invoke(MasterLinearVolume);
        }
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
