namespace DeepSea.Core;

public sealed record MaterialSequenceFrame(string MaterialRef, float DurationSeconds, string? ActionName = null);

public sealed class MaterialSequenceState
{
    public MaterialSequenceState(
        string sequenceKey,
        IReadOnlyList<MaterialSequenceFrame> frames,
        bool looping = true,
        bool paused = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sequenceKey);
        ArgumentNullException.ThrowIfNull(frames);

        SequenceKey = sequenceKey;
        Frames = frames.ToArray();
        IsLooping = looping;
        IsPaused = paused;
    }

    public string SequenceKey { get; }
    public IReadOnlyList<MaterialSequenceFrame> Frames { get; }
    public int CurrentFrameIndex { get; internal set; }
    public float ElapsedSeconds { get; internal set; }
    public bool IsPaused { get; internal set; }
    public bool IsLooping { get; set; }
    public string ActiveMaterialRef => Frames.Count > 0 ? Frames[CurrentFrameIndex].MaterialRef : "";
}

public sealed record ActorSkinOverride(string TargetLabel, int SkinIndex, string MaterialOrTextureRef);

/// <summary>
/// Manages runtime MaterialSequence playback, MaterialSwitch indices, actor skin overrides,
/// and 35mm slide-projector presentation state generically across maps.
/// </summary>
public sealed class MaterialRuntimeDirector
{
    public const float ProjectorShutterDurationSeconds = 0.45f;
    public const float ProjectorFlashDurationSeconds = 0.200f;

    private readonly Dictionary<string, MaterialSequenceState> _sequences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _materialSwitchIndices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string TargetLabel, int SkinIndex), string> _skinOverrides =
        new(TargetSkinComparer.Instance);

    private float _targetShutterProgress;
    private float _flashRemaining;
    private bool _lastSlideWasBlankFlash;

    public event Action<string, int, string>? MaterialSequenceFrameChanged;
    public event Action<string, int>? MaterialSwitchChanged;
    public event Action<ActorSkinOverride>? SkinOverrideChanged;
    public event Action? ProjectorStateChanged;

    public IReadOnlyDictionary<string, int> MaterialSwitchIndices => _materialSwitchIndices;
    public IReadOnlyDictionary<(string TargetLabel, int SkinIndex), string> SkinOverrides => _skinOverrides;

    public bool IsProjectorLampOn { get; private set; }
    public float ShutterProgress { get; private set; }
    public float FlashAlpha { get; private set; }
    public string? ActiveSlideKey { get; private set; }
    public string? ProjectorTargetLabel { get; private set; }

    public MaterialSequenceState RegisterMaterialSequence(
        string sequenceKey,
        IReadOnlyList<MaterialSequenceFrame> frames,
        bool looping = true,
        bool startPaused = false)
    {
        var state = new MaterialSequenceState(sequenceKey, frames, looping, startPaused);
        _sequences[sequenceKey.Trim()] = state;
        return state;
    }

    public bool TryGetSequenceState(string sequenceKey, out MaterialSequenceState? state)
    {
        if (string.IsNullOrWhiteSpace(sequenceKey))
        {
            state = null;
            return false;
        }
        return _sequences.TryGetValue(sequenceKey.Trim(), out state);
    }

    public bool TriggerMaterialSequence(string sequenceKey, bool? pause = null, bool resetToStart = false)
    {
        if (string.IsNullOrWhiteSpace(sequenceKey) ||
            !_sequences.TryGetValue(sequenceKey.Trim(), out var state))
        {
            return false;
        }

        int prevFrame = state.CurrentFrameIndex;
        if (resetToStart)
        {
            state.CurrentFrameIndex = 0;
            state.ElapsedSeconds = 0f;
        }

        if (pause.HasValue)
        {
            state.IsPaused = pause.Value;
        }
        else if (!resetToStart)
        {
            if (state.IsPaused)
            {
                state.IsPaused = false;
            }
            else if (state.Frames.Count > 1)
            {
                int next = state.CurrentFrameIndex + 1;
                if (next < state.Frames.Count)
                {
                    state.CurrentFrameIndex = next;
                    state.ElapsedSeconds = 0f;
                }
                else if (state.IsLooping)
                {
                    state.CurrentFrameIndex = 0;
                    state.ElapsedSeconds = 0f;
                }
            }
        }

        if (state.CurrentFrameIndex != prevFrame || resetToStart)
            MaterialSequenceFrameChanged?.Invoke(state.SequenceKey, state.CurrentFrameIndex, state.ActiveMaterialRef);

        return true;
    }

    public void SetMaterialSwitchIndex(string materialKey, int index)
    {
        if (string.IsNullOrWhiteSpace(materialKey))
            return;

        string key = materialKey.Trim();
        int clamped = Math.Max(0, index);
        if (_materialSwitchIndices.TryGetValue(key, out int existing) && existing == clamped)
            return;

        _materialSwitchIndices[key] = clamped;
        MaterialSwitchChanged?.Invoke(key, clamped);
    }

    public int GetMaterialSwitchIndex(string materialKey, int fallback = 0) =>
        !string.IsNullOrWhiteSpace(materialKey) && _materialSwitchIndices.TryGetValue(materialKey.Trim(), out int idx)
            ? idx
            : fallback;

    public void ApplySkinAtIndex(string targetLabel, int skinIndex, string materialOrTextureRef)
    {
        if (string.IsNullOrWhiteSpace(targetLabel))
            return;

        string label = targetLabel.Trim();
        int idx = Math.Max(0, skinIndex);
        string material = CleanMaterialRef(materialOrTextureRef);

        _skinOverrides[(label, idx)] = material;
        SkinOverrideChanged?.Invoke(new ActorSkinOverride(label, idx, material));

        if (IsProjectorScreenTarget(label, material))
            UpdateProjectorFromSkin(label, material);
    }

    public bool TryGetSkinOverride(string targetLabel, int skinIndex, out string? materialOrTextureRef)
    {
        if (string.IsNullOrWhiteSpace(targetLabel))
        {
            materialOrTextureRef = null;
            return false;
        }
        return _skinOverrides.TryGetValue((targetLabel.Trim(), Math.Max(0, skinIndex)), out materialOrTextureRef);
    }

    public void SetProjectorScreenVisible(string targetLabel, bool visible)
    {
        if (string.IsNullOrWhiteSpace(targetLabel))
            return;

        if (!IsProjectorScreenTarget(targetLabel, null) &&
            !string.Equals(ProjectorTargetLabel, targetLabel.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!visible)
            TurnProjectorLampOff();
    }

    public void NotifyProjectorScreenEffect(string effectTag)
    {
        if (string.IsNullOrWhiteSpace(effectTag))
            return;

        if (effectTag.Equals("SlideScreenUp", StringComparison.OrdinalIgnoreCase))
        {
            _targetShutterProgress = 1f;
            ProjectorStateChanged?.Invoke();
        }
        else if (effectTag.Equals("SlideScreenDown", StringComparison.OrdinalIgnoreCase))
        {
            _targetShutterProgress = 0f;
            TurnProjectorLampOff();
        }
    }

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionChangeSkinAtIndex":
            {
                string? targetLabel = ScriptActionArgs.Text(args,
                    "TargetLabel", "Target", "ActorLabel", "Object", "Actor", "Label");
                if (string.IsNullOrWhiteSpace(targetLabel) && request.TargetActorRefs.Count > 0)
                    targetLabel = $"#{request.TargetActorRefs[0]}";
                if (string.IsNullOrWhiteSpace(targetLabel))
                    return false;

                int skinIndex = (int)Math.Clamp(
                    ScriptActionArgs.Number(args, 0.0, "Index", "SkinIndex", "SlotIndex"),
                    0.0, int.MaxValue);
                string material = ScriptActionArgs.Text(args,
                    "Material_Name", "Material", "Skin_Name", "Skin", "Texture_Name", "Texture") ?? "";

                ApplySkinAtIndex(targetLabel, skinIndex, material);
                return true;
            }

            case "ActionSetMaterialSwitchIndex":
            {
                string? materialKey = ScriptActionArgs.Text(args,
                    "Material_Name", "Material", "MaterialLabel", "TargetLabel", "Object");
                if (string.IsNullOrWhiteSpace(materialKey))
                    return false;

                int index = (int)Math.Clamp(
                    ScriptActionArgs.Number(args, 0.0, "Index", "SwitchIndex", "Value"),
                    0.0, int.MaxValue);
                SetMaterialSwitchIndex(materialKey, index);
                return true;
            }

            case "ActionSetProperty":
            {
                string? prop = ScriptActionArgs.Text(args, "Property", "PropertyName");
                if (prop is null || !prop.Equals("Skins", StringComparison.OrdinalIgnoreCase))
                    return false;

                string? targetLabel = ScriptActionArgs.Text(args,
                    "Object", "Target", "TargetLabel", "ActorLabel", "Actor", "Label");
                if (string.IsNullOrWhiteSpace(targetLabel))
                    return false;

                string material = ScriptActionArgs.Text(args, "NewValue", "Value") ?? "";
                ApplySkinAtIndex(targetLabel, 0, material);
                return true;
            }

            case "ActionHideOrShowActor":
            {
                string? targetLabel = ScriptActionArgs.Text(args,
                    "ActorLabel", "TargetLabel", "Target", "Actor", "Object", "Label");
                if (string.IsNullOrWhiteSpace(targetLabel))
                    return false;

                if (!IsProjectorScreenTarget(targetLabel, null) &&
                    !string.Equals(ProjectorTargetLabel, targetLabel, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                bool hide = ScriptActionArgs.Boolean(args.GetValueOrDefault("HideActor"))
                    ?? ScriptActionArgs.Boolean(args.GetValueOrDefault("bHide"))
                    ?? ScriptActionArgs.Boolean(args.GetValueOrDefault("Hide"))
                    ?? true;
                SetProjectorScreenVisible(targetLabel, !hide);
                return true;
            }

            case "ActionPlayEffect":
            case "ActionPlayEffectAndWaitForStart":
            {
                string? tag = ScriptActionArgs.Text(args, "EffectTag", "Tag", "EffectName");
                if (tag is null)
                    return false;
                if (tag.Equals("SlideScreenUp", StringComparison.OrdinalIgnoreCase) ||
                    tag.Equals("SlideScreenDown", StringComparison.OrdinalIgnoreCase))
                {
                    NotifyProjectorScreenEffect(tag);
                    return true;
                }
                return false;
            }

            default:
                return false;
        }
    }

    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));
        if (dt == 0f)
            return;

        foreach (var state in _sequences.Values)
        {
            if (state.IsPaused || state.Frames.Count == 0)
                continue;

            int prevFrame = state.CurrentFrameIndex;
            state.ElapsedSeconds += dt;
            while (state.Frames.Count > 0)
            {
                float frameDuration = state.Frames[state.CurrentFrameIndex].DurationSeconds;
                if (!float.IsFinite(frameDuration) || frameDuration <= 0f || state.ElapsedSeconds < frameDuration)
                    break;

                state.ElapsedSeconds -= frameDuration;
                int next = state.CurrentFrameIndex + 1;
                if (next < state.Frames.Count)
                {
                    state.CurrentFrameIndex = next;
                }
                else if (state.IsLooping)
                {
                    state.CurrentFrameIndex = 0;
                }
                else
                {
                    state.IsPaused = true;
                    state.ElapsedSeconds = 0f;
                    break;
                }
            }

            if (state.CurrentFrameIndex != prevFrame)
                MaterialSequenceFrameChanged?.Invoke(state.SequenceKey, state.CurrentFrameIndex, state.ActiveMaterialRef);
        }

        if (MathF.Abs(ShutterProgress - _targetShutterProgress) > 1e-5f)
        {
            float step = dt / ProjectorShutterDurationSeconds;
            ShutterProgress = _targetShutterProgress > ShutterProgress
                ? MathF.Min(_targetShutterProgress, ShutterProgress + step)
                : MathF.Max(_targetShutterProgress, ShutterProgress - step);
        }

        if (_flashRemaining > 0f)
        {
            _flashRemaining = MathF.Max(0f, _flashRemaining - dt);
            FlashAlpha = Math.Clamp(_flashRemaining / ProjectorFlashDurationSeconds, 0f, 1f);
        }
    }

    public void ResetOnMapLoad()
    {
        _sequences.Clear();
        _materialSwitchIndices.Clear();
        _skinOverrides.Clear();

        IsProjectorLampOn = false;
        ShutterProgress = 0f;
        _targetShutterProgress = 0f;
        FlashAlpha = 0f;
        _flashRemaining = 0f;
        _lastSlideWasBlankFlash = false;
        ActiveSlideKey = null;
        ProjectorTargetLabel = null;
    }

    private void UpdateProjectorFromSkin(string targetLabel, string material)
    {
        ProjectorTargetLabel = targetLabel;
        if (string.IsNullOrWhiteSpace(material))
        {
            TurnProjectorLampOff();
            return;
        }

        bool wasLampOn = IsProjectorLampOn;
        string? prevSlide = ActiveSlideKey;
        bool isBlankFlashFrame = IsProjectorFlashMaterial(material);

        IsProjectorLampOn = true;
        _targetShutterProgress = 1f;

        if (isBlankFlashFrame)
        {
            // Explicit blank white flash frame (e.g. IntroSlide00_Shader) preceding the next slide.
            _flashRemaining = ProjectorFlashDurationSeconds;
            FlashAlpha = 1f;
            _lastSlideWasBlankFlash = true;
        }
        else
        {
            ActiveSlideKey = material;
            bool isSlideSwap = !wasLampOn || !string.Equals(prevSlide, material, StringComparison.OrdinalIgnoreCase);
            if (isSlideSwap && !_lastSlideWasBlankFlash)
            {
                _flashRemaining = ProjectorFlashDurationSeconds;
                FlashAlpha = 1f;
            }
            else if (_lastSlideWasBlankFlash)
            {
                _flashRemaining = 0f;
                FlashAlpha = 0f;
            }
            _lastSlideWasBlankFlash = false;
        }

        ProjectorStateChanged?.Invoke();
    }

    private void TurnProjectorLampOff()
    {
        IsProjectorLampOn = false;
        ActiveSlideKey = null;
        _flashRemaining = 0f;
        FlashAlpha = 0f;
        _lastSlideWasBlankFlash = false;
        ProjectorStateChanged?.Invoke();
    }

    private static bool IsProjectorScreenTarget(string targetLabel, string? material) =>
        targetLabel.Contains("SlideShow", StringComparison.OrdinalIgnoreCase) ||
        targetLabel.Contains("SlideScreen", StringComparison.OrdinalIgnoreCase) ||
        targetLabel.Contains("ProjectorScreen", StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrWhiteSpace(material) && material.Contains("IntroSlide", StringComparison.OrdinalIgnoreCase));

    private static bool IsProjectorFlashMaterial(string material) =>
        material.Contains("Slide00", StringComparison.OrdinalIgnoreCase) ||
        material.Contains("SlideBlank", StringComparison.OrdinalIgnoreCase);

    private static string CleanMaterialRef(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        string trimmed = raw.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
            return "";

        int quoteStart = trimmed.IndexOf('\'');
        int quoteEnd = trimmed.LastIndexOf('\'');
        if (quoteStart > 0 && quoteEnd > quoteStart + 1)
            return trimmed[(quoteStart + 1)..quoteEnd].Trim();

        return trimmed;
    }

    private sealed class TargetSkinComparer : IEqualityComparer<(string TargetLabel, int SkinIndex)>
    {
        public static readonly TargetSkinComparer Instance = new();

        public bool Equals((string TargetLabel, int SkinIndex) x, (string TargetLabel, int SkinIndex) y) =>
            x.SkinIndex == y.SkinIndex &&
            string.Equals(x.TargetLabel, y.TargetLabel, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string TargetLabel, int SkinIndex) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TargetLabel ?? ""), obj.SkinIndex);
    }
}
