using System.Numerics;
using System.Runtime.CompilerServices;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ActiveVisualEffect(
    long InstanceId, string Tag, int ActorRef, string ActorLabel, VisualEffectKind Kind,
    string? AttachmentBone, bool AttachToSource, float ElapsedSeconds)
{
    public string? SpecName { get; init; }
    public string? EffectClassName { get; init; }
    public CameraAnimationBinding? CameraAnimation { get; init; }
    public FacingEmissionEffectBinding? FacingEmission { get; init; }
    public DepthOfFieldEffectBinding? DepthOfField { get; init; }
    public VisualEffectLightBinding? Light { get; init; }
    public VisualEffectMeshBinding? Mesh { get; init; }
    public float? DepthOfFieldReleaseTime { get; init; }

    /// <summary>The lifetime of a one-shot effect. A null lifetime requires an explicit stop.</summary>
    public float? DurationSeconds { get; init; }
}

public sealed record SoundEffectRequest(
    long RequestId, string Tag, string SpecName, IReadOnlyList<string> CandidateSoundNames,
    int ActorRef, string ActorLabel, float Volume, float InnerRadiusMeters, float OuterRadiusMeters,
    bool Looping, bool IsVoiceOrSpeech)
{
    public bool AttachToSource { get; init; }
    public bool IsLocal { get; init; }
    public EffectScalarRange DelaySeconds { get; init; }
    public bool TrackCompletion { get; init; }
    public int VolumeCategory { get; init; }
}

public sealed record DepthOfFieldFrame(float NearDepthMeters, float FocusDepthMeters, float FarDepthMeters, float Radius);

public sealed record CameraFeedbackState(
    Vector3 ShakeOffsetMeters, float ShakeRollRadians, float ScreenBlurIntensity, bool IsShaking)
{
    public DepthOfFieldFrame? DepthOfField { get; init; }
}

/// <summary>Translation and yaw of the camera clip channels applied to the pawn.</summary>
public readonly record struct CameraRootPose(Vector3 Position, float Yaw)
{
    public CameraRootPose RelativeTo(CameraRootPose origin) => new(
        Vector3.Transform(Position - origin.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -origin.Yaw)),
        MathF.IEEERemainder(Yaw - origin.Yaw, MathF.Tau));

    private CameraRootPose Append(CameraRootPose local) => new(
        Position + Vector3.Transform(local.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw)),
        MathF.IEEERemainder(Yaw + local.Yaw, MathF.Tau));

    public static CameraRootPose LoopDelta(CameraRootPose previous, CameraRootPose next,
        CameraRootPose start, CameraRootPose end, double crossings)
    {
        if (!double.IsFinite(crossings) || crossings < 0 || crossings != Math.Floor(crossings))
            throw new ArgumentOutOfRangeException(nameof(crossings));
        var result = start.RelativeTo(previous);
        var cycle = end.RelativeTo(start);
        // Each cycle starts in the heading reached by the preceding one.
        for (double repeats = crossings; repeats >= 1; repeats = Math.Floor(repeats / 2))
        {
            if (repeats % 2 == 1) result = result.Append(cycle);
            cycle = cycle.Append(cycle);
        }
        return result.Append(next.RelativeTo(start));
    }
}

public sealed record ActiveCameraEffect(
    string Tag, string SpecName, int ActorRef, string ActorLabel,
    float ShakeIntensity, float BlurIntensity, float DurationSeconds, float ElapsedSeconds);

public sealed record WorldEffectsSnapshot(IReadOnlyList<ActiveVisualEffect> ActiveVisuals, float ScreenBlurIntensity)
{
    public IReadOnlyList<ActiveCameraEffect> CameraEffects { get; init; } = [];
}

public sealed class WorldEffectsDirector(EffectsCatalog? catalog = null,
    Func<SoundEffectRequest, EffectPlaybackStart?, Task>? playSound = null,
    IReadOnlyDictionary<string, EffectEmitterTemplate>? effectEmitters = null,
    Func<int, string, IReadOnlyList<string>>? resolveActorClasses = null,
    Func<string, string, bool>? isClassDerivedFrom = null)
{
    private sealed class PeriodicSoundState(
        string tag, int actorRef, string actorLabel, SoundEffectBinding binding,
        bool voice, float nextDelaySeconds, long lastRequestId)
    {
        public string Tag { get; } = tag;
        public int ActorRef { get; } = actorRef;
        public string ActorLabel { get; } = actorLabel;
        public SoundEffectBinding Binding { get; } = binding;
        public bool Voice { get; } = voice;
        public float DelayRemaining { get; set; } = nextDelaySeconds;
        public long LastRequestId { get; set; } = lastRequestId;
        public int PlayIndex { get; set; } = 1;
    }

    private readonly Dictionary<long, ActiveVisualEffect> _visuals = [];
    private readonly Dictionary<long, SoundEffectRequest> _sounds = [];
    private readonly List<PeriodicSoundState> _periodicSounds = [];
    private readonly List<ActiveCameraEffect> _cameraEffects = [];
    private readonly ConditionalWeakTable<WorldActionRequest, EffectPlaybackStart> _effectStarts = new();
    private readonly List<WorldActionRequest> _pendingStarts = [];
    private long _lastVisualId;
    private long _lastSoundId;

    public event Action<ActiveVisualEffect>? VisualEffectStarted;
    public event Action<ActiveVisualEffect>? VisualEffectStopped;
    public event Action<SoundEffectRequest>? SoundEffectRequested;

    /// <summary>A request ID of zero stops speech by the supplied actor and tag scope.</summary>
    public event Action<SoundEffectRequest>? SoundEffectStopRequested;

    public event Action<string>? ScreenWaterEffectTriggered;

    public static bool IsWaterScreenEffect(string? tagOrClassName)
    {
        if (string.IsNullOrWhiteSpace(tagOrClassName))
            return false;
        string name = tagOrClassName.Trim();
        int dot = name.LastIndexOf('.');
        if (dot >= 0)
            name = name[(dot + 1)..];
        return name.Equals("WaveWash", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Int_SheetingWater", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("UnderwaterScreenTrigger", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("WaterOnCamera", StringComparison.OrdinalIgnoreCase);
    }

    public bool TryGetEmitterTemplate(string? tagOrClassName, out EffectEmitterTemplate? template)
    {
        template = null;
        if (effectEmitters is null || string.IsNullOrWhiteSpace(tagOrClassName))
            return false;
        string key = tagOrClassName.Trim();
        if (effectEmitters.TryGetValue(key, out template))
            return true;
        if (!key.Contains('.'))
            return effectEmitters.TryGetValue("FXClass." + key, out template);
        int dot = key.LastIndexOf('.');
        return dot >= 0 && effectEmitters.TryGetValue(key[(dot + 1)..], out template);
    }

    public bool HasEffectStarted(WorldActionRequest request) =>
        _effectStarts.TryGetValue(request, out var start) && start.TryStart();

    public bool HandleWorldAction(WorldActionRequest request)
    {
        switch (request.ActionClass)
        {
            case "ActionPlayEffect":
            case "ActionPlayEffectAndWaitForStart":
                return ReadEffectTag(request.Args) is { } playTag && PlayEffects(request, playTag);
            case "ActionStopEffect":
                if (ReadEffectTag(request.Args) is not { } stopTag) return false;
                StopEffects(request, stopTag, speechOnly: false);
                return true;
            case "ActionAISpeech":
                return HandleSpeech(request);
            default:
                return false;
        }
    }

    public void HandleHandSoundNotify(AnimationEffectNotify notify)
    {
        const string actor = "PlayerHands";
        if (notify.Untrigger)
        {
            foreach (var request in _sounds.Values.Where(sound =>
                SameName(sound.ActorLabel, actor) && SameName(sound.Tag, notify.EventName)).ToArray())
            {
                _sounds.Remove(request.RequestId);
                SoundEffectStopRequested?.Invoke(request);
            }
            return;
        }

        foreach (var sound in catalog?.TryGetEventSounds(notify.EventName) ?? [])
            if (sound.IsLocalHandSound)
                RequestSound(notify.EventName, 0, actor, sound, voice: false);
    }

    public bool HandleActorEffectNotify(double timeSeconds, int actorRef, string actorLabel,
        AnimationEffectNotify notify, float? fallbackDurationSeconds = null)
    {
        string eventName = notify.EventName?.Trim() ?? "";
        if (eventName.Length == 0) return false;
        int[] targets = actorRef != 0 ? [actorRef] : [];
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["EffectTag"] = eventName,
            ["ActorLabel"] = actorLabel
        };
        if (fallbackDurationSeconds is float fb && PositiveFinite(fb))
            args["FallbackDurationSeconds"] = fb;

        var request = new WorldActionRequest(timeSeconds, 0, 0,
            notify.Untrigger ? "ActionStopEffect" : "ActionPlayEffect", args, targets);
        if (notify.Untrigger)
        {
            StopEffects(request, eventName, speechOnly: false);
            return true;
        }

        var rawSounds = catalog?.TryGetEventSounds(eventName) ?? [];
        return PlayResolvedEffects(request, eventName, rawSounds, allowVoiceFallback: false);
    }

    public bool PlayRadioLogEffect(string effectTag)
    {
        if (string.IsNullOrWhiteSpace(effectTag)) return false;
        string tag = effectTag.Trim();
        var logSounds = catalog?.TryGetLogPlayedSounds(tag) ?? [];
        IReadOnlyList<SoundEffectBinding> sounds;
        if (logSounds.Count > 0)
        {
            sounds = FilterBindingsBySourceClass(logSounds, 0, "Player", out _);
            if (sounds.Count == 0)
                sounds = DeduplicateBindings(logSounds);
        }
        else
        {
            var fallback = catalog?.TryGetScriptTriggerSounds(tag);
            if (fallback is not { Count: > 0 })
                fallback = catalog?.TryGetEventSounds(tag);
            if (fallback is { Count: > 0 })
                sounds = DeduplicateBindings(fallback);
            else if (catalog?.TryGetSoundSpec(tag) is { SoundNames.Count: > 0 } directSpec)
                sounds = [directSpec];
            else
                sounds = [SpeechFallback(tag)];
        }

        bool started = false;
        foreach (var sound in sounds)
        {
            if (sound.SoundNames.Count == 0) continue;
            RequestSound(tag, 0, "Player", sound, voice: true);
            started = true;
        }
        return started;
    }

    private bool PlayEffects(WorldActionRequest request, string tag)
    {
        var rawSounds = catalog?.TryGetScriptTriggerSounds(tag) ?? [];
        return PlayResolvedEffects(request, tag, rawSounds, allowVoiceFallback: true);
    }

    private bool PlayResolvedEffects(WorldActionRequest request, string tag,
        IReadOnlyList<SoundEffectBinding> rawSounds, bool allowVoiceFallback)
    {
        var visuals = catalog?.TryGetVisuals(tag) ?? [];
        var mods = catalog?.TryGetMods(tag) ?? [];
        if (visuals.Count == 0)
        {
            var kind = EffectsCatalogReader.ClassifyVisualEffect(tag);
            if (TryGetEmitterTemplate(tag, out var emitterTemplate) && emitterTemplate is not null)
                visuals = [new(tag, tag, emitterTemplate.ClassName, kind, null, AttachToSource: false)];
            else if (kind != VisualEffectKind.Generic)
                visuals = [new(tag, "", null, kind, null, AttachToSource: false)];
            else if (IsWaterScreenEffect(tag))
                visuals = [new(tag, tag, tag, VisualEffectKind.WaterSplash, null, AttachToSource: false)];
        }

        bool hasCameraEffect = mods.Any(HasCameraFeedback);
        if (!hasCameraEffect && GetCameraFallback(tag) is { } fallback)
        {
            mods = [fallback];
            hasCameraEffect = true;
        }

        bool voice = IsVoice(tag);
        string label = ReadActorLabel(request.Args);
        var references = ReadActorRefs(request);
        int[] targetRefs = references.Count > 0 ? references.ToArray() : [0];
        var perTargetSounds = new IReadOnlyList<SoundEffectBinding>[targetRefs.Length];
        bool hasSound = false;
        for (int i = 0; i < targetRefs.Length; i++)
        {
            var filtered = FilterBindingsBySourceClass(rawSounds, targetRefs[i], label, out bool rejectedBySourceClass);
            if (!filtered.Any(sound => sound.SoundNames.Count > 0) && allowVoiceFallback && voice &&
                !rejectedBySourceClass && rawSounds.Count == 0)
            {
                filtered = [SpeechFallback(tag)];
            }
            perTargetSounds[i] = filtered;
            if (filtered.Any(sound => sound.SoundNames.Count > 0))
                hasSound = true;
        }

        if (visuals.Count == 0 && !hasSound && !hasCameraEffect) return false;

        var start = request.ActionClass == "ActionPlayEffectAndWaitForStart" ? new EffectPlaybackStart() : null;
        for (int i = 0; i < targetRefs.Length; i++)
        {
            int actorRef = targetRefs[i];
            foreach (var visual in visuals)
                StartVisual(request.Args, tag, actorRef, label, visual, mods);
            foreach (var sound in perTargetSounds[i])
            {
                var preparation = RequestSound(tag, actorRef, label, sound, voice, start);
                start?.Track(preparation);
            }
            foreach (var mod in mods)
                StartCameraEffect(tag, actorRef, label, mod);
        }
        if (start is not null)
        {
            _effectStarts.AddOrUpdate(request, start);
            _pendingStarts.Add(request);
        }

        string? waterScreenName = IsWaterScreenEffect(tag) ? tag : null;
        if (waterScreenName is null)
        {
            foreach (var v in visuals)
            {
                if (IsWaterScreenEffect(v.EffectClassName)) { waterScreenName = v.EffectClassName; break; }
                if (IsWaterScreenEffect(v.SpecName)) { waterScreenName = v.SpecName; break; }
            }
        }
        if (waterScreenName is not null)
            ScreenWaterEffectTriggered?.Invoke(waterScreenName);

        return true;
    }

    private bool HandleSpeech(WorldActionRequest request)
    {
        var args = request.Args;
        string? tag = ReadText(args, "SpeechEventLabel", "SpeechKey", "Schema_Name", "SchemaName");
        if ((ScriptActionArgs.Boolean(args.GetValueOrDefault("bStopSpeech"))
            ?? ScriptActionArgs.Boolean(args.GetValueOrDefault("StopSpeech"))) == true)
        {
            StopEffects(request, tag, speechOnly: true);
            return true;
        }
        if (tag is null) return false;

        var eventSounds = catalog?.TryGetEventSounds(tag);
        IReadOnlyList<SoundEffectBinding> sounds;
        if (eventSounds is { Count: > 0 } && eventSounds.Any(sound => sound.SoundNames.Count > 0))
            sounds = DeduplicateBindings(eventSounds);
        else if (catalog?.TryGetSoundSpec("vo_S_" + tag) is { SoundNames.Count: > 0 } prefixedSpec)
            sounds = [prefixedSpec];
        else if (catalog?.TryGetSoundSpec(tag) is { SoundNames.Count: > 0 } exactSpec)
            sounds = [exactSpec];
        else
            sounds = [SpeechFallback(tag)];

        string label = ReadActorLabel(args);
        foreach (int actorRef in ReadActorRefs(request).DefaultIfEmpty(0))
            foreach (var sound in sounds)
                RequestSound(tag, actorRef, label, sound, voice: true);
        return true;
    }

    private IReadOnlyList<string> ResolveTargetClasses(int actorRef, string label)
    {
        if (SameName(label, "Player"))
            return ["ShockPlayer"];
        return resolveActorClasses?.Invoke(actorRef, label) ?? Array.Empty<string>();
    }

    private bool MatchesSourceClass(string? sourceClassName, IReadOnlyList<string> actorClasses)
    {
        if (string.IsNullOrWhiteSpace(sourceClassName) || actorClasses.Count == 0)
            return true;
        for (int i = 0; i < actorClasses.Count; i++)
        {
            string actorClass = actorClasses[i];
            bool derived = isClassDerivedFrom is not null
                ? isClassDerivedFrom(actorClass, sourceClassName)
                : (catalog?.IsClassDerivedFrom(actorClass, sourceClassName) ?? SameName(actorClass, sourceClassName));
            if (derived) return true;
        }
        return false;
    }

    private IReadOnlyList<SoundEffectBinding> FilterBindingsBySourceClass(
        IReadOnlyList<SoundEffectBinding> bindings, int actorRef, string label, out bool rejectedBySourceClass)
    {
        rejectedBySourceClass = false;
        if (bindings.Count == 0) return bindings;

        var actorClasses = ResolveTargetClasses(actorRef, label);
        var matched = new List<SoundEffectBinding>(bindings.Count);
        var seenSpecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            if (!MatchesSourceClass(binding.SourceClassName, actorClasses)) continue;
            if (seenSpecs.Add(binding.SpecName))
                matched.Add(binding);
        }

        if (matched.Count == 0 && actorClasses.Count > 0)
            rejectedBySourceClass = true;
        return matched;
    }

    private static IReadOnlyList<SoundEffectBinding> DeduplicateBindings(IReadOnlyList<SoundEffectBinding> bindings)
    {
        if (bindings.Count <= 1) return bindings;
        var result = new List<SoundEffectBinding>(bindings.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bindings.Count; i++)
        {
            if (seen.Add(bindings[i].SpecName))
                result.Add(bindings[i]);
        }
        return result;
    }

    private void StartVisual(IReadOnlyDictionary<string, object?> args, string tag, int actorRef,
        string label, VisualEffectBinding binding, IReadOnlyList<ModEffectBinding> mods)
    {
        bool playerEffect = SameName(label, "Player");
        var cameraAnimation = playerEffect ? binding.CameraAnimation : null;
        var depthOfField = playerEffect ? binding.DepthOfField : null;
        double duration = ScriptActionArgs.Number(args, 0, "DurationSeconds", "Duration", "EffectDuration");
        double fallbackDuration = ScriptActionArgs.Number(args, 0, "FallbackDurationSeconds");
        bool? looping = ScriptActionArgs.Boolean(args.GetValueOrDefault("Loop"))
            ?? ScriptActionArgs.Boolean(args.GetValueOrDefault("bLoop"))
            ?? ScriptActionArgs.Boolean(args.GetValueOrDefault("Looping"));
        float? lifetime = null;
        if (duration is > 0 and <= float.MaxValue)
            lifetime = (float)duration;
        else if (depthOfField is not null)
            lifetime = looping != true ? depthOfField.DurationSeconds : null;
        else if (binding.SpawnedLight is { } spawnedLight)
            lifetime = PositiveFinite(spawnedLight.LifeSpanSeconds) ? spawnedLight.LifeSpanSeconds : null;
        else if (binding.SpawnedMesh is { } spawnedMesh)
            lifetime = PositiveFinite(spawnedMesh.LifeSpanSeconds) ? spawnedMesh.LifeSpanSeconds : null;
        else if (looping != true && cameraAnimation is null)
        {
            // Derive finite or continuous emitter lifetime from the authored UE2 package template
            // before falling back to heuristic visual-kind durations so multi-second dynamic wakes
            // (e.g. plunging underwater bubbles/foam) are never cut short at 1.25s.
            EffectEmitterTemplate? emitterTpl = null;
            bool hasEmitterTpl =
                (!string.IsNullOrWhiteSpace(binding.EffectClassName) &&
                 TryGetEmitterTemplate(binding.EffectClassName, out emitterTpl) &&
                 emitterTpl is { SubEmitters.Count: > 0 }) ||
                (TryGetEmitterTemplate(tag, out emitterTpl) &&
                 emitterTpl is { SubEmitters.Count: > 0 });
            if (hasEmitterTpl)
            {
                lifetime = ComputeEmitterTemplateLifetime(emitterTpl);
            }
            else
            {
                // Rumble and screen classes are catalogued as visuals as well as camera feedback.
                float? feedbackDuration = mods.FirstOrDefault(mod => SameName(mod.SpecName, binding.SpecName) &&
                    HasCameraFeedback(mod) && PositiveFinite(mod.DurationSeconds))?.DurationSeconds;
                lifetime = GetVisualLifetime(binding.Kind) ?? feedbackDuration ?? (looping == false ? 1f : null);
            }
        }

        // Fallback duration applies only to spawned dynamic lights lacking an authored LifeSpan
        // (e.g., looping animation-notify spark lights), never cutting short multi-second particle emitters.
        if (lifetime is null && binding.SpawnedLight is not null && fallbackDuration is > 0 and <= float.MaxValue)
            lifetime = (float)fallbackDuration;

        // Deduplicate re-triggered spawned lights/meshes and untriggered animation-notify visuals
        // for the same actor + spec so looping animation notifies never stack leaked lights or emitters.
        bool shouldDeduplicate = binding.SpawnedLight is not null ||
                                 binding.SpawnedMesh is not null ||
                                 lifetime is null ||
                                 fallbackDuration > 0;
        if (shouldDeduplicate)
        {
            List<ActiveVisualEffect>? replaced = null;
            foreach (var existing in _visuals.Values)
            {
                if (existing.ActorRef == actorRef &&
                    SameName(existing.ActorLabel, label) &&
                    SameName(existing.Tag, tag) &&
                    SameName(existing.SpecName, binding.SpecName) &&
                    SameName(existing.EffectClassName, binding.EffectClassName))
                {
                    replaced ??= [];
                    replaced.Add(existing);
                }
            }
            if (replaced is not null)
            {
                foreach (var prev in replaced)
                {
                    _visuals.Remove(prev.InstanceId);
                    VisualEffectStopped?.Invoke(prev);
                }
            }
        }

        var effect = new ActiveVisualEffect(++_lastVisualId, tag, actorRef, label, binding.Kind,
            binding.AttachmentBone, binding.AttachToSource, ElapsedSeconds: 0)
        {
            SpecName = binding.SpecName,
            EffectClassName = binding.EffectClassName,
            CameraAnimation = cameraAnimation,
            FacingEmission = binding.FacingEmission,
            DepthOfField = depthOfField,
            Light = binding.SpawnedLight,
            Mesh = binding.SpawnedMesh,
            DurationSeconds = lifetime
        };
        _visuals.Add(effect.InstanceId, effect);
        VisualEffectStarted?.Invoke(effect);
    }

    /// <summary>Releases a visual when its native or host-side presentation finishes.</summary>
    public bool CompleteVisualEffect(long instanceId)
    {
        if (!_visuals.Remove(instanceId, out var effect)) return false;
        VisualEffectStopped?.Invoke(effect);
        return true;
    }

    private Task RequestSound(string tag, int actorRef, string label, SoundEffectBinding binding, bool voice,
        EffectPlaybackStart? start = null)
    {
        if (binding.SoundNames.Count == 0) return Task.CompletedTask;

        bool preventDuplicate = !binding.Retriggerable || binding.Looping || binding.LoopSoundLimit == 1;
        if (preventDuplicate && HasActiveSoundInstance(tag, binding.SpecName, actorRef, label))
            return Task.CompletedTask;

        bool isPeriodic = !binding.Looping && binding.RepeatIntervalSeconds.Max > 0f;
        var playback = DispatchSoundRequest(tag, actorRef, label, binding, voice, clipOffset: 0, start, out long requestId);
        if (isPeriodic)
        {
            float nextDelay = ComputePeriodicDelay(binding.RepeatIntervalSeconds, binding.SpecName, 1);
            _periodicSounds.Add(new PeriodicSoundState(tag, actorRef, label, binding, voice, nextDelay, requestId));
        }
        return playback;
    }

    private bool HasActiveSoundInstance(string tag, string specName, int actorRef, string label)
    {
        foreach (var active in _sounds.Values)
        {
            if (SameName(active.Tag, tag) && SameName(active.SpecName, specName) &&
                active.ActorRef == actorRef && SameName(active.ActorLabel, label))
                return true;
        }
        foreach (var periodic in _periodicSounds)
        {
            if (SameName(periodic.Tag, tag) && SameName(periodic.Binding.SpecName, specName) &&
                periodic.ActorRef == actorRef && SameName(periodic.ActorLabel, label))
                return true;
        }
        return false;
    }

    private Task DispatchSoundRequest(
        string tag, int actorRef, string label, SoundEffectBinding binding, bool voice,
        int clipOffset, EffectPlaybackStart? start, out long requestId)
    {
        IReadOnlyList<string> candidates = RotateCandidates(binding.SoundNames, clipOffset);
        var sound = new SoundEffectRequest(++_lastSoundId, tag, binding.SpecName, candidates,
            actorRef, label, binding.Volume, binding.InnerRadiusMeters, binding.OuterRadiusMeters,
            binding.Looping, voice || IsVoice(binding.SpecName) || binding.SoundNames.Any(IsVoice))
        {
            AttachToSource = binding.AttachToSource,
            IsLocal = binding.IsLocal,
            DelaySeconds = clipOffset == 0 ? binding.DelaySeconds : default,
            TrackCompletion = !binding.Looping &&
                              (!binding.Retriggerable || binding.LoopSoundLimit == 1 || binding.RepeatIntervalSeconds.Max > 0f),
            VolumeCategory = binding.VolumeCategory
        };
        requestId = sound.RequestId;
        _sounds.Add(sound.RequestId, sound);
        SoundEffectRequested?.Invoke(sound);
        return playSound?.Invoke(sound, start) ?? Task.CompletedTask;
    }

    private static IReadOnlyList<string> RotateCandidates(IReadOnlyList<string> names, int offset)
    {
        if (names.Count <= 1 || offset <= 0)
            return names;
        int shift = offset % names.Count;
        if (shift == 0)
            return names;
        var rotated = new string[names.Count];
        for (int i = 0; i < names.Count; i++)
            rotated[i] = names[(i + shift) % names.Count];
        return rotated;
    }

    private static float ComputePeriodicDelay(EffectScalarRange range, string specName, int step)
    {
        float min = MathF.Max(0.25f, range.Min);
        float max = MathF.Max(min, range.Max);
        if (max - min <= 1e-4f)
            return min;
        uint hash = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(specName ?? "");
        hash = unchecked(hash * 2654435761u + (uint)step * 2246822519u);
        float frac = (hash & 0xFFFFu) / 65535f;
        return min + (max - min) * frac;
    }

    /// <summary>Releases a request after the audio host finishes playback or fails to resolve a clip.</summary>
    public bool CompleteSoundEffect(long requestId) => _sounds.Remove(requestId);

    private void StartCameraEffect(string tag, int actorRef, string label, ModEffectBinding binding)
    {
        float shake = binding.IsCameraShake ? ClampIntensity(binding.ShakeIntensity) : 0f;
        float blur = binding.IsScreenBlur ? ClampIntensity(binding.BlurIntensity) : 0f;
        if (shake == 0f && blur == 0f) return;

        float duration = PositiveFinite(binding.DurationSeconds) ? binding.DurationSeconds : 1f;
        _cameraEffects.Add(new(tag, binding.SpecName, actorRef, label, shake, blur, duration, 0f));
    }

    private void StopEffects(WorldActionRequest request, string? tag, bool speechOnly)
    {
        var references = ReadActorRefs(request);
        string label = ReadActorLabel(request.Args);
        bool Matches(string effectTag, string? specName, int actorRef, string actorLabel)
        {
            if (tag is not null && !SameName(tag, effectTag) && !SameName(tag, specName))
                return false;
            if (references.Count == 0)
                return label.Length == 0 || SameName(label, actorLabel);
            return references.Contains(actorRef) || (actorRef == 0 && label.Length != 0 && SameName(label, actorLabel));
        }

        // Some temporary screen-effect stops address the effect tag as the source label.
        bool targetsScreenEffect = references.Count == 0 && tag is not null && SameName(tag, label);
        var stoppedVisuals = speechOnly ? [] : _visuals.Values.Where(effect =>
            Matches(effect.Tag, effect.SpecName, effect.ActorRef, effect.ActorLabel) ||
            (targetsScreenEffect && effect.DepthOfField is not null &&
             (SameName(tag, effect.Tag) || SameName(tag, effect.SpecName)))).ToArray();
        var stoppedSounds = _sounds.Values.Where(sound => (!speechOnly || sound.IsVoiceOrSpeech) &&
            Matches(sound.Tag, sound.SpecName, sound.ActorRef, sound.ActorLabel)).ToArray();
        _periodicSounds.RemoveAll(periodic =>
            (!speechOnly || periodic.Voice || IsVoice(periodic.Binding.SpecName)) &&
            Matches(periodic.Tag, periodic.Binding.SpecName, periodic.ActorRef, periodic.ActorLabel));
        if (!speechOnly)
            _cameraEffects.RemoveAll(effect => Matches(effect.Tag, effect.SpecName, effect.ActorRef, effect.ActorLabel));

        var endedVisuals = new List<ActiveVisualEffect>(stoppedVisuals.Length);
        foreach (var effect in stoppedVisuals)
        {
            if (BeginDepthOfFieldRelease(effect)) continue;
            _visuals.Remove(effect.InstanceId);
            endedVisuals.Add(effect);
        }
        foreach (var sound in stoppedSounds)
            _sounds.Remove(sound.RequestId);
        foreach (var effect in endedVisuals)
            VisualEffectStopped?.Invoke(effect);
        foreach (var sound in stoppedSounds)
            SoundEffectStopRequested?.Invoke(sound);

        if (speechOnly && stoppedSounds.Length == 0)
            foreach (int actorRef in references.DefaultIfEmpty(0))
                SoundEffectStopRequested?.Invoke(new(0, tag ?? "", "", [], actorRef, label,
                    0f, 0f, 0f, Looping: false, IsVoiceOrSpeech: true));
    }

    private bool BeginDepthOfFieldRelease(ActiveVisualEffect effect)
    {
        if (effect.DepthOfField is not { FadeOutSeconds: > 0f } depth) return false;
        float end = effect.ElapsedSeconds + depth.FadeOutSeconds;
        if (effect.DepthOfFieldReleaseTime is not null ||
            effect.DurationSeconds is float scheduledEnd && scheduledEnd <= end) return true;

        _visuals[effect.InstanceId] = effect with
        {
            DepthOfFieldReleaseTime = effect.ElapsedSeconds,
            DurationSeconds = end
        };
        return true;
    }

    public CameraFeedbackState Update(float dt, Predicate<WorldActionRequest>? isWaiting = null)
    {
        if (!float.IsFinite(dt) || dt < 0f) throw new ArgumentOutOfRangeException(nameof(dt));
        if (dt == 0f) return GetCameraFeedback();
        // A timeout or script restart ends the wait, while its play request can still finish preparing.
        for (int i = _pendingStarts.Count - 1; i >= 0; i--)
        {
            var request = _pendingStarts[i];
            if (isWaiting?.Invoke(request) != true && HasEffectStarted(request)) _pendingStarts.RemoveAt(i);
        }

        foreach (long id in _visuals.Keys.ToArray())
        {
            if (!_visuals.TryGetValue(id, out var effect)) continue;
            float elapsed = Math.Min(float.MaxValue, effect.ElapsedSeconds + dt);
            if (effect.DurationSeconds is float lifetime && elapsed >= lifetime)
            {
                _visuals.Remove(id);
                VisualEffectStopped?.Invoke(effect with { ElapsedSeconds = lifetime });
            }
            else
                _visuals[id] = effect with { ElapsedSeconds = elapsed };
        }

        for (int i = 0; i < _periodicSounds.Count; i++)
        {
            var periodic = _periodicSounds[i];
            if (periodic.Binding.LoopSoundLimit == 1 && _sounds.ContainsKey(periodic.LastRequestId))
                continue;
            periodic.DelayRemaining -= dt;
            if (periodic.DelayRemaining <= 0f)
            {
                DispatchSoundRequest(periodic.Tag, periodic.ActorRef, periodic.ActorLabel,
                    periodic.Binding, periodic.Voice, periodic.PlayIndex, start: null, out long nextReqId);
                periodic.LastRequestId = nextReqId;
                periodic.PlayIndex++;
                periodic.DelayRemaining = ComputePeriodicDelay(
                    periodic.Binding.RepeatIntervalSeconds, periodic.Binding.SpecName, periodic.PlayIndex);
            }
        }

        for (int i = _cameraEffects.Count - 1; i >= 0; i--)
        {
            var effect = _cameraEffects[i];
            float elapsed = effect.ElapsedSeconds + dt;
            if (elapsed >= effect.DurationSeconds)
                _cameraEffects.RemoveAt(i);
            else
                _cameraEffects[i] = effect with { ElapsedSeconds = elapsed };
        }
        return GetCameraFeedback();
    }

    private CameraFeedbackState GetCameraFeedback()
    {
        float shake = 0f;
        float shakeTime = 0f;
        float blur = 0f;
        foreach (var effect in _cameraEffects)
        {
            float remaining = 1f - effect.ElapsedSeconds / effect.DurationSeconds;
            float gain = remaining * remaining;
            float amplitude = effect.ShakeIntensity * gain;
            if (amplitude > shake)
            {
                shake = amplitude;
                shakeTime = effect.ElapsedSeconds;
            }
            blur = Math.Max(blur, effect.BlurIntensity * gain);
        }

        double phase = shakeTime * Math.Tau;
        var offset = new Vector3(
            (float)Math.Sin(phase * 11.1 + 0.8),
            (float)Math.Sin(phase * 13.7 + 1.6),
            (float)Math.Sin(phase * 9.3 + 0.4)) * (0.04f * shake);
        float roll = (float)Math.Sin(phase * 10.3 + 0.6) * (0.035f * shake);
        return new(offset, roll, blur, IsShaking: shake > 0f) { DepthOfField = GetDepthOfField() };
    }

    private DepthOfFieldFrame? GetDepthOfField()
    {
        DepthOfFieldFrame? frame = null;
        foreach (var effect in _visuals.Values)
        {
            if (effect.DepthOfField is not { } depth) continue;
            float release = effect.DepthOfFieldReleaseTime ??
                (effect.DurationSeconds is float end ? Math.Max(0f, end - depth.FadeOutSeconds) : float.PositiveInfinity);
            float fadeIn = depth.FadeInSeconds > 0f
                ? Math.Clamp(Math.Min(effect.ElapsedSeconds, release) / depth.FadeInSeconds, 0f, 1f) : 1f;
            float fadeOut = depth.FadeOutSeconds > 0f
                ? Math.Clamp(1f - (effect.ElapsedSeconds - release) / depth.FadeOutSeconds, 0f, 1f) : 1f;
            float radius = depth.Radius * fadeIn * fadeOut;
            if (radius > (frame?.Radius ?? 0f))
                frame = new(depth.NearDepthMeters, depth.FocusDepthMeters, depth.FarDepthMeters, radius);
        }
        return frame;
    }

    public void StopAll()
    {
        var visuals = _visuals.Values.ToArray();
        var sounds = _sounds.Values.ToArray();
        _visuals.Clear();
        _sounds.Clear();
        _periodicSounds.Clear();
        _pendingStarts.Clear();
        _effectStarts.Clear();
        _cameraEffects.Clear();
        foreach (var visual in visuals)
            VisualEffectStopped?.Invoke(visual);
        foreach (var sound in sounds)
            SoundEffectStopRequested?.Invoke(sound);
    }

    public WorldEffectsSnapshot CaptureSnapshot() => new(
        _visuals.Values.ToArray(), GetCameraFeedback().ScreenBlurIntensity)
    {
        CameraEffects = _cameraEffects.ToArray()
    };

    public void RestoreSnapshot(WorldEffectsSnapshot snapshot)
    {
        StopAll();
        foreach (var effect in snapshot.CameraEffects)
            if (PositiveFinite(effect.DurationSeconds) && float.IsFinite(effect.ElapsedSeconds) &&
                effect.ElapsedSeconds >= 0f && effect.ElapsedSeconds < effect.DurationSeconds)
                _cameraEffects.Add(effect with
                {
                    ShakeIntensity = ClampIntensity(effect.ShakeIntensity),
                    BlurIntensity = ClampIntensity(effect.BlurIntensity)
                });

        float blur = ClampIntensity(snapshot.ScreenBlurIntensity);
        if (_cameraEffects.Count == 0 && blur > 0f)
            _cameraEffects.Add(new("", "", 0, "", 0f, blur, 1f, 0f));

        foreach (var visual in snapshot.ActiveVisuals)
        {
            if (visual.InstanceId <= 0 || !float.IsFinite(visual.ElapsedSeconds) || visual.ElapsedSeconds < 0f ||
                visual.DurationSeconds is float duration &&
                (!PositiveFinite(duration) || visual.ElapsedSeconds >= duration))
                continue;
            var restored = visual;
            if (catalog?.TryGetVisuals(visual.Tag).FirstOrDefault(binding =>
                    SameName(binding.SpecName, visual.SpecName) && SameName(binding.EffectClassName, visual.EffectClassName))
                is { } authored)
            {
                var depth = SameName(visual.ActorLabel, "Player") ? authored.DepthOfField : null;
                restored = visual with
                {
                    FacingEmission = visual.FacingEmission ?? authored.FacingEmission,
                    DepthOfField = visual.DepthOfField ?? depth,
                    DurationSeconds = visual.DurationSeconds ?? (visual.DepthOfField is null ? depth?.DurationSeconds : null)
                };
                if (restored.DurationSeconds is float authoredEnd && visual.ElapsedSeconds >= authoredEnd) continue;
            }
            if (!_visuals.TryAdd(restored.InstanceId, restored)) continue;
            _lastVisualId = Math.Max(_lastVisualId, restored.InstanceId);
            VisualEffectStarted?.Invoke(restored);
        }
    }

    private static IReadOnlyList<int> ReadActorRefs(WorldActionRequest request)
    {
        var refs = request.TargetActorRefs.Where(reference => reference > 0).ToHashSet();
        foreach (string key in new[] { "ActorRef", "TargetActorRef" })
            if (ScriptActionArgs.TryNumber(request.Args.GetValueOrDefault(key), out double value) &&
                value is > 0 and <= int.MaxValue && value == Math.Truncate(value))
                refs.Add((int)value);
        return refs.ToArray();
    }

    private static string? ReadEffectTag(IReadOnlyDictionary<string, object?> args) =>
        ReadText(args, "EffectTag", "Tag", "EffectName");

    private static string ReadActorLabel(IReadOnlyDictionary<string, object?> args) =>
        ReadText(args, "ActorLabel", "AILabel", "SpeakerLabel", "TargetLabel", "Speaker") ?? "";

    private static string? ReadText(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
            if (args.GetValueOrDefault(key) is string raw && raw.Trim() is { Length: > 0 } text &&
                !SameName(text, "None"))
                return text;
        return null;
    }

    private static bool SameName(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsVoice(string name) =>
        name.StartsWith("vo_S_", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("1_at_", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("1_Ryan", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Speech", StringComparison.OrdinalIgnoreCase);

    private static SoundEffectBinding SpeechFallback(string tag)
    {
        IReadOnlyList<string> names = tag.StartsWith("vo_S_", StringComparison.OrdinalIgnoreCase)
            ? [tag] : ["vo_S_" + tag, tag];
        return new(tag, tag, names, 1f, 0f, 0f, Looping: false, AttachToSource: false) { IsLocal = true };
    }

    /// <summary>
    /// Computes the authored finite lifetime of a UE2 EffectEmitterTemplate from its sub-emitters,
    /// or returns null if any sub-emitter is continuous and respawns dead particles.
    /// </summary>
    public static float? ComputeEmitterTemplateLifetime(EffectEmitterTemplate? template)
    {
        if (template is not { SubEmitters.Count: > 0 })
            return null;

        float maxDuration = 0f;
        foreach (var sub in template.SubEmitters)
        {
            if (!sub.IsOneShot && sub.RespawnDeadParticles)
                return null;

            float emitSeconds = sub.ParticlesPerSecond > 0.01f && sub.MaxParticles > 0
                ? Math.Clamp(sub.MaxParticles / sub.ParticlesPerSecond, 0f, 12f)
                : 0f;
            float lifeSeconds = sub.LifetimeMax > 0f
                ? Math.Clamp(sub.LifetimeMax, 0.25f, 10f)
                : 1f;
            maxDuration = MathF.Max(maxDuration, emitSeconds + lifeSeconds);
        }

        return maxDuration > 0f ? Math.Clamp(maxDuration, 0.5f, 18f) : null;
    }

    private static float? GetVisualLifetime(VisualEffectKind kind) => kind switch
    {
        VisualEffectKind.ElectricFlash => 0.35f,
        VisualEffectKind.LightPulse => 0.5f,
        VisualEffectKind.Blood => 0.75f,
        VisualEffectKind.Sparks or VisualEffectKind.FadeOut => 1f,
        VisualEffectKind.WaterSplash or VisualEffectKind.Explosion => 1.25f,
        VisualEffectKind.DustDebris => 2f,
        _ => null
    };

    private static ModEffectBinding? GetCameraFallback(string tag)
    {
        string name = string.Concat(tag.Where(char.IsLetterOrDigit));
        bool rumble = name.Contains("Rumble", StringComparison.OrdinalIgnoreCase);
        bool shake = rumble || name.Contains("CameraShake", StringComparison.OrdinalIgnoreCase);
        bool blur = name.Contains("DoubleVision", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ScreenBlur", StringComparison.OrdinalIgnoreCase);
        if (!shake && !blur) return null;

        bool strong = name.Contains("Big", StringComparison.OrdinalIgnoreCase);
        bool longEffect = name.Contains("Long", StringComparison.OrdinalIgnoreCase);
        return new(tag, tag, shake, strong ? 0.8f : 0.45f, longEffect ? 3f : 1.25f, blur, 0.65f);
    }

    private static bool HasCameraFeedback(ModEffectBinding effect) =>
        (effect.IsCameraShake && ClampIntensity(effect.ShakeIntensity) > 0f) ||
        (effect.IsScreenBlur && ClampIntensity(effect.BlurIntensity) > 0f);

    private static bool PositiveFinite(float value) => float.IsFinite(value) && value > 0f;

    private static float ClampIntensity(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}
