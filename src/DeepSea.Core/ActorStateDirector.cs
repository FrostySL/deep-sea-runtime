using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record ActorStateTarget(string? Label, int? ActorRef);

public readonly record struct ActorLightColor(byte R, byte G, byte B, byte A);

/// <summary>Light changes specified by a script. Null fields leave the current value in place.</summary>
/// <param name="LightBrightness">Authored brightness value.</param>
/// <param name="LightColor">Authored RGBA color.</param>
/// <param name="LightPeriod">Authored animation period byte.</param>
/// <param name="LightPhase">Authored animation phase byte.</param>
/// <param name="LightType">Serialized Engine.Actor.ELightType ordinal.</param>
/// <param name="CastsShadowMapShadows">Whether the light casts shadow-map shadows.</param>
public sealed record ActorLightProperties(
    float? LightBrightness = null,
    ActorLightColor? LightColor = null,
    byte? LightPeriod = null,
    byte? LightPhase = null,
    byte? LightType = null,
    bool? CastsShadowMapShadows = null)
{
    internal ActorLightProperties Apply(ActorLightProperties change) => new(
        change.LightBrightness ?? LightBrightness, change.LightColor ?? LightColor,
        change.LightPeriod ?? LightPeriod, change.LightPhase ?? LightPhase, change.LightType ?? LightType,
        change.CastsShadowMapShadows ?? CastsShadowMapShadows);
}

/// <summary>Serialized ordinals of Scripting.ActionChangeCollision.CollisionChangeType.</summary>
public enum CollisionChange : byte
{
    SetToTrue = 0,
    SetToFalse = 1,
    DoNotChange = 2
}

/// <summary>Collision flag values requested by a script. The native action skips WorldGeometry on the local player pawn.</summary>
public sealed record ActorCollisionProperties(
    CollisionChange CollideActors = CollisionChange.DoNotChange,
    CollisionChange CollideWorld = CollisionChange.DoNotChange,
    CollisionChange BlockActors = CollisionChange.DoNotChange,
    CollisionChange BlockPlayers = CollisionChange.DoNotChange,
    CollisionChange BlockHavok = CollisionChange.DoNotChange,
    CollisionChange BlockNonZeroExtentTraces = CollisionChange.DoNotChange,
    CollisionChange WorldGeometry = CollisionChange.DoNotChange)
{
    internal ActorCollisionProperties Apply(ActorCollisionProperties change) => new(
        Select(CollideActors, change.CollideActors), Select(CollideWorld, change.CollideWorld),
        Select(BlockActors, change.BlockActors), Select(BlockPlayers, change.BlockPlayers),
        Select(BlockHavok, change.BlockHavok), Select(BlockNonZeroExtentTraces, change.BlockNonZeroExtentTraces),
        Select(WorldGeometry, change.WorldGeometry));

    private static CollisionChange Select(CollisionChange current, CollisionChange change) =>
        change == CollisionChange.DoNotChange ? current : change;
}

public sealed record ActorVisibilityChange(ActorStateTarget Target, bool IsHidden, bool IsDestroyed);
public sealed record ActorLightChange(ActorStateTarget Target, ActorLightProperties Properties);
public sealed record ActorCameraSpotlightChange(ActorStateTarget Target, bool SpotlightOn);
public sealed record ActorCollisionChange(ActorStateTarget Target, ActorCollisionProperties Properties);
public sealed record ActorPropertyChange(ActorStateTarget Target, string PropertyName, object? Value);

public sealed record ActorState(
    ActorStateTarget Target,
    bool? IsHidden = null,
    bool IsDestroyed = false,
    ActorLightProperties? Light = null,
    bool? SpotlightOn = null,
    ActorCollisionProperties? Collision = null,
    bool? VisionOn = null)
{
    public bool? Disabled { get; init; }
    public string? SkinOverride { get; init; }
}

public sealed record ActorStateSnapshot(IReadOnlyList<ActorState> Actors);

/// <summary>Applies VengeanceScript actor state changes for one level.</summary>
/// <param name="scriptPackage">The level's script package, used to read the native light property structs.</param>
public sealed class ActorStateDirector(UnrealPackage? scriptPackage = null)
{
    private static readonly ActorLightProperties EmptyLight = new();
    private static readonly ActorCollisionProperties EmptyCollision = new();
    private readonly Dictionary<int, ActorState> _byRef = [];
    private readonly Dictionary<string, ActorState> _byLabel = new(StringComparer.OrdinalIgnoreCase);

    public event Action<ActorVisibilityChange>? VisibilityChanged;
    public event Action<ActorLightChange>? LightChanged;
    public event Action<ActorCameraSpotlightChange>? CameraSpotlightChanged;
    public event Action<ActorStateTarget, bool>? VisionChanged;
    public event Action<ActorCollisionChange>? CollisionChanged;
    public event Action<ActorPropertyChange>? PropertyChanged;

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        string[]? targetKeys = request.ActionClass switch
        {
            "ActionHideOrShowActor" or "ActionDestroyActor" =>
                ["ActorLabel", "TargetLabel", "Target", "Actor", "Object", "Label"],
            "ActionSetLightProperties" => ["Object", "LightLabel", "TargetLabel", "Target"],
            "ActionToggleSecurityCameraSpotlight" => ["CameraLabel", "TargetLabel", "Target"],
            "ActionTweakAIVision" => ["AILabel"],
            "ActionChangeCollision" => ["Target", "TargetLabel"],
            "ActionSetProperty" => ["Object", "Target", "TargetLabel", "Actor", "ActorLabel", "Label"],
            _ => null
        };
        if (targetKeys is null) return false;

        string? setPropertyName = null;
        if (request.ActionClass == "ActionSetProperty")
        {
            setPropertyName = Arg(args, "Property") as string ?? Arg(args, "PropertyName") as string;
            if (string.IsNullOrWhiteSpace(setPropertyName) ||
                (!setPropertyName.Equals("Disabled", StringComparison.OrdinalIgnoreCase) &&
                 !setPropertyName.Equals("bDisabled", StringComparison.OrdinalIgnoreCase) &&
                 !setPropertyName.Equals("Skins", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        string? label = targetKeys.Select(key => Arg(args, key) as string).FirstOrDefault(value =>
            !string.IsNullOrWhiteSpace(value) && !value.Equals("None", StringComparison.OrdinalIgnoreCase));
        int[] refs = request.TargetActorRefs.Concat(targetKeys.Concat(["ActorRef", "TargetActorRef"])
            .Select(key => Arg(args, key) is int reference ? reference : 0))
            .Where(reference => reference > 0).Distinct().ToArray();
        if (label is null && refs.Length == 0) return false;
        ActorState[] targets = ResolveTargets(label, refs);

        switch (request.ActionClass)
        {
            case "ActionHideOrShowActor":
                bool hide = ReadBool(args, "HideActor") ?? ReadBool(args, "bHide") ?? ReadBool(args, "Hide") ?? true;
                foreach (var state in targets)
                    SetVisibility(state, hide, destroy: false);
                break;
            case "ActionDestroyActor":
                foreach (var state in targets)
                    SetVisibility(state, hidden: true, destroy: true);
                break;
            case "ActionSetLightProperties":
                var light = ReadLight(request);
                if (light == EmptyLight) break;
                foreach (var state in targets)
                {
                    if (state.IsDestroyed) continue;
                    Store(state with { Light = (state.Light ?? EmptyLight).Apply(light) });
                    LightChanged?.Invoke(new(state.Target, light));
                }
                break;
            case "ActionToggleSecurityCameraSpotlight":
                bool on = ReadBool(args, "SpotlightOn") ?? false;
                foreach (var state in targets)
                {
                    if (state.IsDestroyed || state.SpotlightOn == on) continue;
                    Store(state with { SpotlightOn = on });
                    CameraSpotlightChanged?.Invoke(new(state.Target, on));
                }
                break;
            case "ActionTweakAIVision":
                bool enabled = ReadBool(args, "bTurnVisionOn") ?? false;
                foreach (var state in targets)
                {
                    if (state.IsDestroyed || state.VisionOn == enabled) continue;
                    Store(state with { VisionOn = enabled });
                    VisionChanged?.Invoke(state.Target, enabled);
                }
                break;
            case "ActionChangeCollision":
                var collision = new ActorCollisionProperties(
                    ReadCollision(args, "CollideActors"), ReadCollision(args, "CollideWorld"),
                    ReadCollision(args, "BlockActors"), ReadCollision(args, "BlockPlayers"),
                    ReadCollision(args, "BlockHavok"), ReadCollision(args, "BlockNonZeroExtentTraces"),
                    ReadCollision(args, "WorldGeometry"));
                if (collision == EmptyCollision) break;
                foreach (var state in targets)
                {
                    if (state.IsDestroyed) continue;
                    Store(state with { Collision = (state.Collision ?? EmptyCollision).Apply(collision) });
                    CollisionChanged?.Invoke(new(state.Target, collision));
                }
                break;
            case "ActionSetProperty":
                object? rawValue = Arg(args, "NewValue") ?? Arg(args, "Value");
                return ApplyPropertyToTargets(targets, setPropertyName!, rawValue);
        }
        return true;
    }

    public bool SetProperty(string? label, int? actorRef, string propertyName, object? value)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
            return false;
        int[] refs = actorRef is int r && r > 0 ? [r] : [];
        if (string.IsNullOrWhiteSpace(label) && refs.Length == 0)
            return false;
        return ApplyPropertyToTargets(ResolveTargets(label, refs), propertyName, value);
    }

    private bool ApplyPropertyToTargets(ActorState[] targets, string propertyName, object? rawValue)
    {
        if (propertyName.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ||
            propertyName.Equals("bDisabled", StringComparison.OrdinalIgnoreCase))
        {
            if (ScriptActionArgs.Boolean(rawValue) is not bool disabled)
                return false;

            foreach (var state in targets)
            {
                if (state.IsDestroyed || state.Disabled == disabled) continue;
                Store(state with { Disabled = disabled });
                PropertyChanged?.Invoke(new(state.Target, "Disabled", disabled));
            }
            return true;
        }

        if (propertyName.Equals("Skins", StringComparison.OrdinalIgnoreCase))
        {
            string? skinValue = rawValue?.ToString();
            foreach (var state in targets)
            {
                if (state.IsDestroyed) continue;
                Store(state with { SkinOverride = skinValue });
                PropertyChanged?.Invoke(new(state.Target, "Skins", rawValue));
            }
            return true;
        }

        return false;
    }

    public bool IsActorHidden(int actorRef, bool defaultHidden) =>
        IsActorHidden(actorRef, null, defaultHidden);

    public bool IsActorHidden(int actorRef, string? label = null, bool defaultHidden = false)
    {
        if (_byRef.TryGetValue(actorRef, out var state))
        {
            if (state.IsDestroyed) return true;
            if (state.IsHidden is bool hidden) return hidden;
        }
        if (!string.IsNullOrWhiteSpace(label) && _byLabel.TryGetValue(label, out var byLabel))
        {
            if (byLabel.IsDestroyed) return true;
            if (byLabel.IsHidden is bool hidden) return hidden;
        }
        return defaultHidden;
    }

    public ActorStateSnapshot CaptureSnapshot() => new(_byRef.Values.Concat(_byLabel.Values).ToArray());

    /// <summary>Replaces the saved actor deltas without dispatching script events.</summary>
    public void RestoreSnapshot(ActorStateSnapshot snapshot)
    {
        _byRef.Clear();
        _byLabel.Clear();
        foreach (var state in snapshot.Actors)
            Store(state.IsDestroyed ? state with { IsHidden = true } : state);
    }

    private ActorState[] ResolveTargets(string? label, int[] references)
    {
        if (references.Length == 0)
        {
            if (_byLabel.TryGetValue(label!, out var unresolved)) return [unresolved];
            var known = _byRef.Values.Where(state => string.Equals(
                state.Target.Label, label, StringComparison.OrdinalIgnoreCase)).ToArray();
            return known.Length > 0 ? known : [new(new(label, null))];
        }

        ActorState? pending = label is null ? null : _byLabel.GetValueOrDefault(label);
        var states = new ActorState[references.Length];
        for (int i = 0; i < references.Length; i++)
        {
            int reference = references[i];
            ActorState? current = _byRef.GetValueOrDefault(reference);
            var target = new ActorStateTarget(label ?? current?.Target.Label, reference);
            var state = (current ?? new(target)) with { Target = target };
            if (pending is not null)
            {
                // A newly resolved label fills gaps in state already recorded for an explicit reference.
                bool destroyed = state.IsDestroyed || pending.IsDestroyed;
                state = state with
                {
                    IsDestroyed = destroyed,
                    IsHidden = destroyed ? true : state.IsHidden ?? pending.IsHidden,
                    Light = state.Light is null ? pending.Light : (pending.Light ?? EmptyLight).Apply(state.Light),
                    SpotlightOn = state.SpotlightOn ?? pending.SpotlightOn,
                    VisionOn = state.VisionOn ?? pending.VisionOn,
                    Collision = state.Collision is null ? pending.Collision :
                        (pending.Collision ?? EmptyCollision).Apply(state.Collision),
                    Disabled = state.Disabled ?? pending.Disabled,
                    SkinOverride = state.SkinOverride ?? pending.SkinOverride
                };
                Store(state);
            }
            else if (current is not null)
            {
                Store(state);
            }
            states[i] = state;
        }
        if (pending is not null) _byLabel.Remove(label!);
        return states;
    }

    private void Store(ActorState state)
    {
        if (state.Target.ActorRef is int reference)
            _byRef[reference] = state;
        else if (state.Target.Label is string label)
            _byLabel[label] = state;
    }

    private void SetVisibility(ActorState state, bool hidden, bool destroy)
    {
        if (state.IsDestroyed || (!destroy && state.IsHidden == hidden)) return;
        Store(state with { IsHidden = hidden, IsDestroyed = destroy });
        VisibilityChanged?.Invoke(new(state.Target, hidden, destroy));
    }

    private ActorLightProperties ReadLight(WorldActionRequest request)
    {
        PropertyBag? native = null;
        if (scriptPackage?.GetExport(request.ActionRef) is { } export &&
            scriptPackage.GetClassName(export).Equals(request.ActionClass, StringComparison.OrdinalIgnoreCase))
            native = PropertyReader.ReadObjectProperties(scriptPackage, export, out _);

        return new(
            ReadValue("LightBrightness", 0f) is { } brightness && ScriptActionArgs.TryNumber(brightness, out double number) &&
                number is >= -float.MaxValue and <= float.MaxValue ? (float)number : null,
            ReadValue("LightColor", default(ActorLightColor)) switch
            {
                ActorLightColor color => color,
                UnrealColor color => new(color.R, color.G, color.B, color.A),
                _ => null
            },
            ReadByte("LightPeriod"), ReadByte("LightPhase"), ReadByte("LightType"),
            ScriptActionArgs.Boolean(ReadValue("bCastsShadowMapShadows", false)));

        byte? ReadByte(string name) =>
            ScriptActionArgs.TryNumber(ReadValue(name, (byte)0), out double value) &&
            value is >= byte.MinValue and <= byte.MaxValue && value == Math.Truncate(value) ? (byte)value : null;

        object? ReadValue(string name, object defaultValue)
        {
            // Bound args can supply a value at runtime. The graph reader omits the native wrappers.
            if (Arg(request.Args, name) is { } argument) return argument;
            if (scriptPackage is null || native?.TryGet(name, out var property) != true ||
                property.Kind != PropertyKind.Struct || property.RawBytes.Length == 0)
                return null;

            var reader = new UnrealReader(property.RawBytes);
            var fields = PropertyReader.ReadTaggedProperties(scriptPackage, ref reader);
            if (!fields.GetBool("ChangeProperty")) return null;
            return fields.TryGet(name, out var value) ? value.Value : defaultValue;
        }
    }

    private static bool? ReadBool(IReadOnlyDictionary<string, object?> args, string name) =>
        ScriptActionArgs.Boolean(Arg(args, name));

    private static CollisionChange ReadCollision(IReadOnlyDictionary<string, object?> args, string name)
    {
        object? raw = Arg(args, name);
        return raw switch
        {
            CollisionChange value when Enum.IsDefined(value) => value,
            bool enabled => enabled ? CollisionChange.SetToTrue : CollisionChange.SetToFalse,
            _ => ScriptActionArgs.TryNumber(raw, out double value) ? value switch
            {
                0 => CollisionChange.SetToTrue,
                1 => CollisionChange.SetToFalse,
                _ => CollisionChange.DoNotChange
            } : CollisionChange.DoNotChange
        };
    }

    private static object? Arg(IReadOnlyDictionary<string, object?> args, string name)
    {
        if (args.TryGetValue(name, out var value)) return value;
        foreach (var pair in args)
            if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        return null;
    }
}
