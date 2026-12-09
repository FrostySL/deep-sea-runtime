using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Manages placed, spawned, animated, palette-driven, trigger, and scripted Godot lights.</summary>
internal sealed class AnimatedLightRuntime(BsmLevelData level, GodotLevelBuilder.BuiltLevel? builtLevel)
{
    private sealed class RuntimeLightState
    {
        public LevelLight Data { get; }
        public List<Light3D> Nodes { get; } = new();
        public bool IsSpot { get; }
        public bool IsDirectional { get; }
        public bool IsTriggerLight { get; }
        public float EnergyScale { get; }
        public float DimMultiplier { get; set; } = 1f;
        public float BaseEnergy;
        public float Brightness;
        public Color LightColor;
        public byte LightType;
        public byte Period;
        public byte Phase;
        public byte OnLightType;
        public float OnBrightness;
        public float Seed;
        public Color[]? PaletteSamples;
        public float Elapsed;

        public RuntimeLightState(
            LevelLight data, bool isSpot, bool isTriggerLight, float baseEnergy, Color lightColor,
            float seed, Color[]? paletteSamples = null, float energyScale = 1f)
        {
            Data = data;
            IsSpot = isSpot;
            IsDirectional = data.Kind == LevelLightKind.Directional;
            IsTriggerLight = isTriggerLight;
            EnergyScale = energyScale;
            BaseEnergy = baseEnergy;
            Brightness = data.Brightness;
            LightColor = lightColor;
            LightType = data.LightType;
            Period = data.LightPeriod;
            Phase = data.LightPhase;
            OnLightType = data.LightType != 0 ? data.LightType : (byte)1;
            OnBrightness = data.Brightness > 0.01f ? data.Brightness : 1f;
            Seed = seed;
            PaletteSamples = paletteSamples;
        }
    }

    private sealed class AnimatedLightState
    {
        public float BaseEnergy;
        public byte LightType;
        public byte Period;
        public byte Phase;
        public float Seed;
    }

    private readonly Dictionary<int, RuntimeLightState> _lightStatesByRef = new();
    private readonly Dictionary<string, List<int>> _lightRefsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Light3D, AnimatedLightState> _lights = new();
    private readonly Dictionary<(UnrealPackage Package, int Index), Color[]?> _externalLightPaletteCache = new();
    private readonly List<int> _projectorDimmedLightRefs = new();
    private bool _projectorCabinDimmed;

    public void Initialize(IReadOnlyDictionary<int, List<Node3D>> actorNodes)
    {
        var placementByRef = new Dictionary<int, ActorPlacementMetadata>(level.PlacementMetadata.Count);
        foreach (var meta in level.PlacementMetadata)
            placementByRef.TryAdd(meta.Actor.Index, meta);

        var zonesByNumber = new Dictionary<int, ZoneAtmosphereProfile>(level.Zones.Count);
        foreach (var z in level.Zones)
            if (z.ZoneNumber >= 0) zonesByNumber.TryAdd(z.ZoneNumber, z);

        foreach (var l in level.Lights)
        {
            RegisterKey(l.ActorName, l.ActorExportRef);
            RegisterKey(l.AttachTag, l.ActorExportRef);

            bool isTriggerLight = false;
            if (placementByRef.TryGetValue(l.ActorExportRef, out var meta))
            {
                isTriggerLight = meta.ClassName.Contains("TriggerLight", StringComparison.OrdinalIgnoreCase);
                RegisterKey(meta.Label, l.ActorExportRef);
                RegisterKey(meta.Actor.Name, l.ActorExportRef);
                var props = meta.EffectiveProperties.Properties;
                RegisterKey(props.GetString("Tag"), l.ActorExportRef);
                RegisterKey(props.GetString("Group"), l.ActorExportRef);
            }

            bool isDirectional = l.Kind == LevelLightKind.Directional;
            bool isSpot = !isDirectional && (l.Kind == LevelLightKind.Spot || l.ProjectionTextureRef > 0);
            bool isLongVistaLight = !isDirectional && GodotLevelBuilder.IsLongVistaLight(l, level.Zones, zonesByNumber);
            float energyScale = isLongVistaLight
                ? Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot)
                : 1f;
            float baseEnergy = ComputeEnergy(isDirectional, isSpot, l.Brightness, energyScale);
            bool initialEnabled = l.LightType != 0 && l.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;
            var color = new Color(l.Color.Rf, l.Color.Gf, l.Color.Bf);

            var st = new RuntimeLightState(l, isSpot, isTriggerLight, baseEnergy, color, 0f,
                TryExtractLightPalette(l.PaletteTextureRef), energyScale);
            if (actorNodes.TryGetValue(l.ActorExportRef, out var nodes))
            {
                foreach (var n in nodes)
                {
                    if (n is not Light3D lt) continue;
                    st.Nodes.Add(lt);
                    if (st.Seed == 0f)
                        st.Seed = (float)(lt.GetInstanceId() % 997) * 0.13f;
                    lt.Visible = initialEnabled;
                    lt.LightEnergy = initialEnabled ? baseEnergy : 0f;
                }
            }

            _lightStatesByRef[l.ActorExportRef] = st;
            if (initialEnabled && st.LightType is 2 or 3 or 4 or 7 or 8 or 9)
                ApplyAnimatedLightFrame(l.ActorExportRef, st, 0f, 0f);
            else
                builtLevel?.SetBoundMaterialLightState(l.ActorExportRef, initialEnabled, l.Brightness, color);
        }
    }

    public void RegisterDynamicLight(
        int lightRef, LevelLight levelLight, Light3D lightNode, bool isSpot, float baseEnergy,
        Color lightColor, int paletteTextureRef, PackageObjectReference? externalPaletteRef,
        float energyScale, float bobTime, params string?[] keys)
    {
        var st = new RuntimeLightState(
            levelLight, isSpot, isTriggerLight: false, baseEnergy, lightColor,
            (float)(lightNode.GetInstanceId() % 997) * 0.13f,
            TryExtractLightPalette(paletteTextureRef, externalPaletteRef),
            energyScale);
        st.Nodes.Add(lightNode);
        ApplyAnimatedLightFrame(lightRef, st, 0f, bobTime);
        _lightStatesByRef[lightRef] = st;
        foreach (string? key in keys)
            RegisterKey(key, lightRef);
    }

    public void RemoveLight(int lightRef) => _lightStatesByRef.Remove(lightRef);

    public void ResetToInitial()
    {
        _projectorDimmedLightRefs.Clear();
        _projectorCabinDimmed = false;

        foreach (var (lightRef, st) in _lightStatesByRef)
        {
            var l = st.Data;
            st.DimMultiplier = 1f;
            st.LightType = l.LightType;
            st.Brightness = l.Brightness;
            st.LightColor = new Color(l.Color.Rf, l.Color.Gf, l.Color.Bf);
            st.Period = l.LightPeriod;
            st.Phase = l.LightPhase;
            st.BaseEnergy = ComputeEnergy(st.IsDirectional, st.IsSpot, l.Brightness, st.EnergyScale);
            bool enabled = l.LightType != 0 && l.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                lt.LightColor = st.LightColor;
                lt.ShadowEnabled = st.IsDirectional || l.CastShadows;
                lt.Visible = enabled;
                lt.LightEnergy = enabled ? st.BaseEnergy : 0f;
            }
            builtLevel?.SetBoundMaterialLightState(lightRef, enabled, l.Brightness, st.LightColor);
        }
    }

    public void Update(float dt, float bobTime)
    {
        foreach (var (lightRef, st) in _lightStatesByRef)
            ApplyAnimatedLightFrame(lightRef, st, dt, bobTime);

        foreach (var (light, state) in _lights)
        {
            if (!GodotObject.IsInstanceValid(light)) continue;
            if (state.LightType is 3 or 4) // LT_Blink / LT_Flicker
            {
                float wave = 0.5f + 0.5f * MathF.Sin(bobTime * (14f + state.Period * 0.12f) + state.Seed) *
                             MathF.Cos(bobTime * 27.3f + state.Seed * 1.7f);
                light.LightEnergy = state.BaseEnergy * (wave > 0.28f ? 1.0f : 0.12f);
            }
            else if (state.LightType is 2 or 7 or 9) // LT_Pulse / LT_SubtlePulse / LT_TextureLoop fallback
            {
                float frequency = state.Period > 0 ? 64f / state.Period : 2.2f;
                float phase = state.Phase * (MathF.Tau / 256f);
                float depth = state.LightType == 7 ? 0.20f : 0.45f;
                float pulse = (1f - depth) + depth * MathF.Sin(bobTime * frequency + phase);
                light.LightEnergy = state.BaseEnergy * pulse;
            }
        }
    }

    public void ApplyDirectionalZoneVisibility(int activeZone)
    {
        foreach (var (_, st) in _lightStatesByRef)
        {
            if (!st.IsDirectional || st.Nodes.Count == 0)
                continue;
            bool inLightZone = st.Data.ZoneNumber < 0 || activeZone < 0 || activeZone == st.Data.ZoneNumber;
            bool active = inLightZone && st.LightType != 0 && st.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;
            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                lt.Visible = active;
                lt.LightEnergy = active ? st.BaseEnergy * st.DimMultiplier : 0f;
            }
        }
    }

    public void UpdateProjectorCabinDimming(bool lampIsOn, Func<HashSet<Node3D>> collectProjectorRoots)
    {
        if (lampIsOn == _projectorCabinDimmed)
            return;

        if (lampIsOn)
        {
            _projectorDimmedLightRefs.Clear();
            var projectorRoots = collectProjectorRoots();

            foreach (var (lightRef, st) in _lightStatesByRef)
            {
                if (st.IsSpot || st.Nodes.Count == 0) continue;
                bool belongsToProjectorVehicle = false;
                foreach (var lt in st.Nodes)
                {
                    if (!GodotObject.IsInstanceValid(lt)) continue;
                    foreach (var root in projectorRoots)
                    {
                        if (IsDescendantOf(lt, root))
                        {
                            belongsToProjectorVehicle = true;
                            break;
                        }
                    }
                    if (belongsToProjectorVehicle) break;
                }
                if (!belongsToProjectorVehicle) continue;

                st.DimMultiplier = 0.06f;
                _projectorDimmedLightRefs.Add(lightRef);
                foreach (var lt in st.Nodes)
                {
                    if (GodotObject.IsInstanceValid(lt) && lt.Visible)
                        lt.LightEnergy = st.BaseEnergy * st.DimMultiplier;
                }
            }
            _projectorCabinDimmed = true;
        }
        else
        {
            foreach (int lightRef in _projectorDimmedLightRefs)
            {
                if (!_lightStatesByRef.TryGetValue(lightRef, out var st)) continue;
                st.DimMultiplier = 1f;
                foreach (var lt in st.Nodes)
                {
                    if (GodotObject.IsInstanceValid(lt) && lt.Visible)
                        lt.LightEnergy = st.BaseEnergy;
                }
            }
            _projectorDimmedLightRefs.Clear();
            _projectorCabinDimmed = false;
        }
    }

    public void ToggleMatchingTriggerLights(WorldActionRequest req)
    {
        var matchedRefs = new HashSet<int>();
        foreach (int r in req.TargetActorRefs)
        {
            if (_lightStatesByRef.TryGetValue(r, out var st) && st.IsTriggerLight)
                matchedRefs.Add(r);
        }

        foreach (string key in new[] { "TriggerLabel", "Event", "EventName", "EventLabel", "TargetLabel", "Target" })
        {
            if (req.Args.TryGetValue(key, out var raw) && raw is string lbl &&
                !string.IsNullOrWhiteSpace(lbl) && !lbl.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                if (_lightRefsByKey.TryGetValue(lbl.Trim(), out var byKey))
                {
                    foreach (int r in byKey)
                    {
                        if (_lightStatesByRef.TryGetValue(r, out var st) && st.IsTriggerLight)
                            matchedRefs.Add(r);
                    }
                }
            }
        }

        foreach (int lightRef in matchedRefs)
        {
            var st = _lightStatesByRef[lightRef];
            bool turnOn = st.LightType == 0;
            st.LightType = turnOn ? (st.OnLightType != 0 ? st.OnLightType : (byte)1) : (byte)0;
            if (turnOn && st.Brightness <= 0.01f)
                st.Brightness = st.OnBrightness > 0.01f ? st.OnBrightness : 1f;

            st.BaseEnergy = ComputeEnergy(st.IsDirectional, st.IsSpot, st.Brightness, st.EnergyScale);

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                lt.Visible = turnOn;
                lt.LightEnergy = turnOn ? st.BaseEnergy : 0f;
            }
            builtLevel?.SetBoundMaterialLightState(lightRef, turnOn, st.Brightness, st.LightColor);
        }
    }

    public void HandleSetProperty(
        WorldActionRequest req,
        Func<ActorStateTarget, IEnumerable<Node3D>> resolveTargetNodes,
        float bobTime)
    {
        string? prop = req.Args.TryGetValue("Property", out var pr) ? pr?.ToString()
                     : (req.Args.TryGetValue("PropertyName", out var prn) ? prn?.ToString() : null);
        if (string.IsNullOrWhiteSpace(prop))
            return;

        object? rawVal = req.Args.TryGetValue("NewValue", out var nv) ? nv
                       : (req.Args.TryGetValue("Value", out var v) ? v : null);
        if (rawVal is null)
            return;

        string? label = null;
        foreach (string key in new[] { "Object", "Target", "TargetLabel", "ActorLabel", "Actor", "Label" })
        {
            if (req.Args.TryGetValue(key, out var raw) && raw is string s &&
                !string.IsNullOrWhiteSpace(s) && !s.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                label = s.Trim();
                break;
            }
        }
        int? directRef = req.TargetActorRefs.Count > 0 ? req.TargetActorRefs[0] : null;
        if (label is null && directRef is null)
            return;

        if (prop.Equals("Skins", StringComparison.OrdinalIgnoreCase))
        {
            var palette = TryExtractLightPaletteByName(rawVal.ToString());
            if (palette is null)
                return;
            var matchedRefs = new HashSet<int>();
            if (directRef is int dr && _lightStatesByRef.ContainsKey(dr))
                matchedRefs.Add(dr);
            if (label is not null)
            {
                if (_lightRefsByKey.TryGetValue(label, out var byKey))
                    matchedRefs.UnionWith(byKey);
                if (level.ActorsByLabel.TryGetValue(label, out var byActors))
                {
                    foreach (int r in byActors)
                        if (_lightStatesByRef.ContainsKey(r))
                            matchedRefs.Add(r);
                }
            }
            foreach (int lightRef in matchedRefs)
            {
                var st = _lightStatesByRef[lightRef];
                st.PaletteSamples = palette;
                st.Elapsed = 0f;
                if (st.LightType is 8 or 9)
                    ApplyAnimatedLightFrame(lightRef, st, 0f, bobTime);
            }
            return;
        }

        ActorLightProperties? lightChange = null;
        if (prop.Equals("LightType", StringComparison.OrdinalIgnoreCase))
        {
            byte? parsedType = rawVal.ToString()?.Trim().ToUpperInvariant() switch
            {
                "LT_NONE" or "0" => (byte)0,
                "LT_STEADY" or "1" => (byte)1,
                "LT_PULSE" or "2" => (byte)2,
                "LT_BLINK" or "3" => (byte)3,
                "LT_FLICKER" or "4" => (byte)4,
                "LT_SUBTLEPULSE" or "7" => (byte)7,
                "LT_TEXTUREONCE" or "LT_TEXTUREPALETTEONCE" or "8" => (byte)8,
                "LT_TEXTURELOOP" or "LT_TEXTUREPALETTELOOP" or "9" => (byte)9,
                _ => byte.TryParse(rawVal.ToString(), out byte b) ? b : null
            };
            if (parsedType is byte lt)
                lightChange = new ActorLightProperties(LightType: lt);
        }
        else if (prop.Equals("LightBrightness", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(Convert.ToString(rawVal, System.Globalization.CultureInfo.InvariantCulture),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double br) &&
                double.IsFinite(br))
            {
                lightChange = new ActorLightProperties(LightBrightness: (float)br);
            }
        }
        else if (prop.Equals("LightPeriod", StringComparison.OrdinalIgnoreCase))
        {
            if (byte.TryParse(rawVal.ToString(), out byte per))
                lightChange = new ActorLightProperties(LightPeriod: per);
        }
        else if (prop.Equals("LightPhase", StringComparison.OrdinalIgnoreCase))
        {
            if (byte.TryParse(rawVal.ToString(), out byte ph))
                lightChange = new ActorLightProperties(LightPhase: ph);
        }

        if (lightChange is null)
            return;

        var target = new ActorStateTarget(label, directRef);
        Apply(new ActorLightChange(target, lightChange), resolveTargetNodes(target), bobTime);
    }

    public void Apply(ActorLightChange change, IEnumerable<Node3D> targets, float bobTime)
    {
        var matchedLightRefs = new HashSet<int>();
        if (change.Target.ActorRef is int directRef && _lightStatesByRef.ContainsKey(directRef))
            matchedLightRefs.Add(directRef);

        if (!string.IsNullOrWhiteSpace(change.Target.Label))
        {
            string lbl = change.Target.Label.Trim();
            if (_lightRefsByKey.TryGetValue(lbl, out var byKey))
                matchedLightRefs.UnionWith(byKey);
            if (level.ActorsByLabel.TryGetValue(lbl, out var byActors))
            {
                foreach (int r in byActors)
                    if (_lightStatesByRef.ContainsKey(r))
                        matchedLightRefs.Add(r);
            }
        }

        var handledNodes = new HashSet<Light3D>();
        foreach (int lightRef in matchedLightRefs)
        {
            var st = _lightStatesByRef[lightRef];
            if (change.Properties.LightColor is { } col)
                st.LightColor = new Color(col.R / 255f, col.G / 255f, col.B / 255f);
            if (change.Properties.LightBrightness is float br)
            {
                st.Brightness = Math.Max(0f, br);
                if (st.Brightness > 0.01f)
                    st.OnBrightness = st.Brightness;
            }
            if (change.Properties.LightPeriod is byte per)
                st.Period = per;
            if (change.Properties.LightPhase is byte ph)
            {
                st.Phase = ph;
                st.Elapsed = 0f;
            }
            if (change.Properties.LightType is byte ltType)
            {
                if (st.LightType != ltType || ltType is 8 or 9)
                    st.Elapsed = 0f;
                st.LightType = ltType;
                if (ltType != 0)
                {
                    st.OnLightType = ltType;
                    if (change.Properties.LightBrightness is null && st.Brightness <= 0.01f)
                        st.Brightness = st.OnBrightness > 0.01f ? st.OnBrightness : 1f;
                }
            }

            st.BaseEnergy = ComputeEnergy(st.IsDirectional, st.IsSpot, st.Brightness, st.EnergyScale);

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                handledNodes.Add(lt);
                lt.LightColor = st.LightColor;
                if (change.Properties.CastsShadowMapShadows is bool cast)
                    lt.ShadowEnabled = cast;
                lt.Visible = st.LightType != 0;
                lt.LightEnergy = st.LightType == 0 ? 0f : st.BaseEnergy * st.DimMultiplier;
            }

            if (st.LightType is 2 or 3 or 4 or 7 or 8 or 9)
                ApplyAnimatedLightFrame(lightRef, st, 0f, bobTime);
            else
                builtLevel?.SetBoundMaterialLightState(lightRef, st.LightType != 0, st.Brightness, st.LightColor);
        }

        foreach (var node in targets)
        {
            if (node is not Light3D light || handledNodes.Contains(light)) continue;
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
            if (change.Properties.LightColor is { } color)
                light.LightColor = new Color(color.R / 255f, color.G / 255f, color.B / 255f);
            if (change.Properties.CastsShadowMapShadows is bool castsShadows)
                light.ShadowEnabled = castsShadows;
            if (change.Properties.LightBrightness is float brightness)
                state.BaseEnergy = light is SpotLight3D ? GodotLevelBuilder.SpotEnergy(brightness) : GodotLevelBuilder.OmniEnergy(brightness);
            if (change.Properties.LightPeriod is byte period)
                state.Period = period;
            if (change.Properties.LightPhase is byte phase)
                state.Phase = phase;
            if (change.Properties.LightType is byte lightType)
                state.LightType = lightType;

            light.Visible = state.LightType != 0;
            if (state.LightType == 0)
                light.LightEnergy = 0f;
            else if (state.LightType == 1)
                light.LightEnergy = state.BaseEnergy;
        }
    }

    private void RegisterKey(string? key, int lightRef)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Equals("None", StringComparison.OrdinalIgnoreCase))
            return;
        string trimmed = key.Trim();
        if (!_lightRefsByKey.TryGetValue(trimmed, out var refs))
            _lightRefsByKey[trimmed] = refs = new List<int>(2);
        if (!refs.Contains(lightRef))
            refs.Add(lightRef);
    }

    private Color[]? TryExtractLightPalette(int textureRef, PackageObjectReference? externalRef = null)
    {
        if (textureRef > 0 && level.Textures.TryGetValue(textureRef, out var tex))
            return DecodeLightPaletteSamples(tex);

        if (externalRef is { Index: > 0 } ext)
        {
            var key = (ext.Package, ext.Index);
            if (_externalLightPaletteCache.TryGetValue(key, out var cached))
                return cached;

            DecodedTexture? extTex = ext.Package == level.Package && level.Textures.TryGetValue(ext.Index, out var localTex)
                ? localTex
                : TextureReader.TryDecode(ext.Package, ext.Index, null, null);
            Color[]? samples = extTex is not null ? DecodeLightPaletteSamples(extTex) : null;
            _externalLightPaletteCache[key] = samples;
            return samples;
        }

        return null;
    }

    private static Color[]? DecodeLightPaletteSamples(DecodedTexture tex)
    {
        if (tex.Width <= 0 || tex.Data.Length < 4 || tex.Format != PackagePixelFormat.Rgba8)
            return null;

        int count = Math.Min(tex.Width, tex.Data.Length / 4);
        if (count <= 0) return null;

        // UE2.5 inline RGBA8 textures are stored in BGRA byte order (B, G, R, A).
        var samples = new Color[count];
        for (int i = 0; i < count; i++)
        {
            int off = i * 4;
            byte r = tex.Data[off + 2];
            byte g = tex.Data[off + 1];
            byte b = tex.Data[off];
            samples[i] = new Color(r / 255f, g / 255f, b / 255f, 1f);
        }
        return samples;
    }

    private Color[]? TryExtractLightPaletteByName(string? rawTextureRef)
    {
        if (string.IsNullOrWhiteSpace(rawTextureRef))
            return null;
        string target = NormalizeMaterialLookupName(rawTextureRef);
        if (string.IsNullOrWhiteSpace(target) || target.Equals("None", StringComparison.OrdinalIgnoreCase))
            return null;
        int dot = target.LastIndexOf('.');
        string leaf = dot >= 0 && dot + 1 < target.Length ? target[(dot + 1)..] : target;

        foreach (var (texRef, tex) in level.Textures)
        {
            if (tex.Format != PackagePixelFormat.Rgba8 || tex.Height > 4 || tex.Width < 2)
                continue;
            if (tex.FullName.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                tex.FullName.EndsWith("." + leaf, StringComparison.OrdinalIgnoreCase) ||
                tex.FullName.Equals(leaf, StringComparison.OrdinalIgnoreCase))
            {
                return TryExtractLightPalette(texRef);
            }
        }
        return null;
    }

    private void ApplyAnimatedLightFrame(int lightRef, RuntimeLightState st, float dt, float bobTime)
    {
        if (st.LightType is not (2 or 3 or 4 or 7 or 8 or 9) || st.BaseEnergy <= 0.001f)
            return;

        st.Elapsed += dt;
        float mult = 1f;
        Color effectiveColor = st.LightColor;

        switch (st.LightType)
        {
            case 2: // LT_Pulse
            case 7: // LT_SubtlePulse
            {
                float freq = st.Period > 0 ? 64f / st.Period : 2.2f;
                float phase = st.Phase * (MathF.Tau / 256f);
                float depth = st.LightType == 7 ? 0.20f : 0.45f;
                mult = (1f - depth) + depth * MathF.Sin(bobTime * freq + phase);
                break;
            }
            case 3: // LT_Blink (steady docking/fixture beacon with soft shimmer rather than blacking out)
            {
                float freq = st.Period > 0 ? 48f / st.Period : 2.5f;
                float phase = st.Phase * (MathF.Tau / 256f);
                mult = 0.88f + 0.14f * MathF.Sin(bobTime * freq + phase + st.Seed);
                break;
            }
            case 4: // LT_Flicker
            {
                float wave = 0.5f + 0.5f * MathF.Sin(bobTime * (14f + st.Period * 0.12f) + st.Seed) *
                             MathF.Cos(bobTime * 27.3f + st.Seed * 1.7f);
                mult = wave > 0.22f ? (0.86f + 0.18f * wave) : 0.52f;
                break;
            }
            case 8: // LT_TextureOnce
            case 9: // LT_TextureLoop
            {
                if (st.PaletteSamples is { Length: > 0 } palette)
                {
                    float cycleSec = MathF.Max(0.25f, (st.Period > 0 ? st.Period : 32) * 0.04f);
                    float phaseNorm = st.Phase / 256f;
                    float u = st.LightType == 8
                        ? Math.Clamp(st.Elapsed / cycleSec + phaseNorm, 0f, 1f)
                        : ((st.Elapsed / cycleSec + phaseNorm) % 1f + 1f) % 1f;
                    int idx = Math.Clamp((int)(u * (palette.Length - 1)), 0, palette.Length - 1);
                    var sample = palette[idx];
                    float peak = MathF.Max(sample.R, MathF.Max(sample.G, sample.B));
                    float minCh = MathF.Min(sample.R, MathF.Min(sample.G, sample.B));
                    if (peak > 0.001f)
                    {
                        // Preserve authored LightColor when the 1D palette is a grayscale intensity curve.
                        effectiveColor = (peak - minCh) <= 0.04f * peak
                            ? st.LightColor
                            : new Color(sample.R / peak, sample.G / peak, sample.B / peak);
                        mult = peak;
                    }
                    else
                    {
                        mult = 0f;
                    }
                }
                else if (st.LightType == 9)
                {
                    float freq = st.Period > 0 ? 64f / st.Period : 2.2f;
                    float phase = st.Phase * (MathF.Tau / 256f);
                    mult = 0.55f + 0.45f * MathF.Sin(bobTime * freq + phase);
                }
                break;
            }
        }

        foreach (var lt in st.Nodes)
        {
            if (!GodotObject.IsInstanceValid(lt)) continue;
            lt.LightColor = effectiveColor;
            lt.LightEnergy = st.BaseEnergy * mult * st.DimMultiplier;
        }
        builtLevel?.SetBoundMaterialLightState(lightRef, enabled: mult > 0.001f, st.Brightness * mult, effectiveColor);
    }

    private static float ComputeEnergy(bool isDirectional, bool isSpot, float brightness, float energyScale) =>
        (isDirectional
            ? GodotLevelBuilder.DirectionalEnergy(brightness)
            : (isSpot ? GodotLevelBuilder.SpotEnergy(brightness) : GodotLevelBuilder.OmniEnergy(brightness))) * energyScale;

    internal static string NormalizeMaterialLookupName(string raw)
    {
        string trimmed = raw.Trim();
        int quoteStart = trimmed.IndexOf('\'');
        if (quoteStart >= 0)
        {
            int quoteEnd = trimmed.LastIndexOf('\'');
            if (quoteEnd > quoteStart + 1)
                trimmed = trimmed[(quoteStart + 1)..quoteEnd].Trim();
        }
        return trimmed;
    }

    private static bool IsDescendantOf(Node candidate, Node ancestor)
    {
        Node? cur = candidate;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur.GetParent();
        }
        return false;
    }
}
