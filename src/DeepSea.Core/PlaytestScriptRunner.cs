using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace DeepSea.Core;

[JsonConverter(typeof(PlaytestStepKindJsonConverter))]
public enum PlaytestStepKind
{
    WaitSeconds,
    WaitUntilUnlocked,
    WaitUntilEvent,
    MoveTo,
    LookAt,
    Interact,
    Attack,
    SwapHand,
    SelectWeapon,
    CastPlasmid,
    InjectEvent,
    SkipCutscene,
    CaptureCheckpoint
}

public readonly record struct PlaytestVector3(
    [property: JsonRequired] float X,
    [property: JsonRequired] float Y,
    [property: JsonRequired] float Z)
{
    public Vector3 ToVector3() => new(X, Y, Z);
}

public sealed record PlaytestScriptDefinition
{
    public string? ScriptName { get; init; }
    public string? MapName { get; init; }
    public float MaxDurationSeconds { get; init; } = 300f;
    public float SampleIntervalSeconds { get; init; } = 0.5f;
    public IReadOnlyList<PlaytestStepDefinition> Steps { get; init; } = [];
}

public sealed record PlaytestStepDefinition
{
    private readonly float? _intervalSeconds;

    public required PlaytestStepKind Kind { get; init; }
    public float? Seconds { get; init; }
    public float? TimeoutSeconds { get; init; }
    public string? EventType { get; init; }
    public string? Target { get; init; }
    public string? Contains { get; init; }
    public PlaytestVector3? Position { get; init; }
    public float ToleranceMeters { get; init; } = 1.2f;
    public bool Crouch { get; init; }
    public bool JumpOnStuck { get; init; }
    public float MaxStuckSeconds { get; init; } = 4f;
    public float? YawDegrees { get; init; }
    public float? PitchDegrees { get; init; }
    public float DurationSeconds { get; init; }
    public int RepeatCount { get; init; } = 1;
    public int Count { get; init; } = 1;
    public bool UntilTargetGone { get; init; }
    public float IntervalSeconds
    {
        get => _intervalSeconds ?? Kind switch
        {
            PlaytestStepKind.Interact => 0.25f,
            PlaytestStepKind.Attack => 0.55f,
            PlaytestStepKind.CastPlasmid => 0.65f,
            _ => 0f
        };
        init => _intervalSeconds = value;
    }

    public string? Hand { get; init; }
    public string? Weapon { get; init; }
    public string? MessageClass { get; init; }
    public string? SenderLabel { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Fields { get; init; }
    public string? Label { get; init; }
    public bool? AssertHasWrench { get; init; }
    public bool? AssertHasPistol { get; init; }
    public bool? AssertHasElectroBolt { get; init; }
    public bool? AssertMovementLocked { get; init; }
    public string? AssertDoorOpen { get; init; }
    public int? AssertEnemiesAliveMax { get; init; }
}

public sealed record PlaytestWorldObservation
{
    public float TimeSeconds { get; init; }
    [JsonConverter(typeof(PlaytestObservationPositionJsonConverter))]
    public Vector3 Position { get; init; }
    public float EyeHeightMeters { get; init; }
    public float YawRadians { get; init; }
    public float PitchRadians { get; init; }
    public bool OnFloor { get; init; }
    public float Health { get; init; }
    public float Eve { get; init; }
    public bool HasWrench { get; init; }
    public bool HasPistol { get; init; }
    public bool HasElectroBolt { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter<ActiveWeaponKind>))]
    public ActiveWeaponKind ActiveWeapon { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter<ActiveHandMode>))]
    public ActiveHandMode ActiveHand { get; init; }
    public bool MovementLocked { get; init; }
    public bool InputLocked { get; init; }
    public string? ActiveCutscene { get; init; }
    public string? ActiveHandAttachment { get; init; }
    public int EnemiesAlive { get; init; }
    public int FiredScriptActions { get; init; }
    public string? CurrentPrompt { get; init; }
    public string? ActiveSubtitle { get; init; }
    public string? CurrentObjective { get; init; }
}

public interface IPlaytestHost
{
    bool TryResolveTargetPosition(string label, out Vector3 position, out bool isActive);
    bool IsDoorOpen(string label);
    bool IsDoorUnlocked(string label);
    bool HasObservedEvent(string? eventType, string? target, string? contains);
    void SetMoveCommand(Vector3 worldHorizontalDir, bool jump, bool crouch);
    void SetLookAngles(float yawRadians, float pitchRadians);
    void TriggerInteract();
    void TriggerPrimaryAttack();
    bool IsCastPlasmidPending { get; }
    bool CanTriggerCastPlasmid { get; }
    void TriggerCastPlasmid();
    void TriggerSwapHand(ActiveHandMode? desiredHand);
    void TriggerSelectWeapon(ActiveWeaponKind weapon);
    void TriggerSkipCutscene();
    void InjectScriptEvent(string messageClass, string senderLabel, IReadOnlyDictionary<string, object?>? fields);
}

public sealed record PlaytestStepResult(
    int StepIndex, PlaytestStepKind Kind, bool Succeeded, float StartedAtSeconds, float EndedAtSeconds, string? FailureReason);

public sealed record PlaytestCheckpoint(
    string Label, float ElapsedSeconds, PlaytestWorldObservation Observation, IReadOnlyList<string> AssertionFailures);

public sealed record PlaytestTelemetrySample(int StepIndex, float ElapsedSeconds, PlaytestWorldObservation Observation);

public sealed record PlaytestTelemetryReport(
    string? ScriptName, string? MapName, bool Succeeded, float TotalDurationSeconds, string? FailureReason,
    PlaytestWorldObservation? FinalObservation, IReadOnlyList<PlaytestStepResult> StepResults,
    IReadOnlyList<PlaytestCheckpoint> Checkpoints, IReadOnlyList<PlaytestTelemetrySample> Samples);

public sealed class PlaytestScriptRunner
{
    private const float StuckWindowSeconds = 0.5f;
    private const float StuckDisplacementMeters = 0.08f;
    private static readonly JsonSerializerOptions ScriptJsonOptions = new()
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddScriptPropertyAliases } }
    };
    private static readonly JsonSerializerOptions TelemetryJsonOptions = new() { WriteIndented = true };

    private readonly List<PlaytestStepResult> _stepResults = [];
    private readonly List<PlaytestCheckpoint> _checkpoints = [];
    private readonly List<PlaytestTelemetrySample> _samples = [];
    private readonly Queue<(double Time, Vector3 Position)> _movementSamples = new();
    private (double Time, Vector3 Position)? _positionBeforeWindow;
    private PlaytestWorldObservation? _lastObservation;
    private double _elapsed;
    private double _stepStartedAt;
    private double _nextSampleAt;
    private double _nextActionAt;
    private double _lastMovementSampleAt = double.NegativeInfinity;
    private double? _lookStartedAt;
    private double? _stallStartedAt;
    private float _nextStuckJumpAt = StuckWindowSeconds;
    private int _actionsTriggered;
    private bool _hasMoveCommand;
    private bool _hasSeenAttackTarget;

    private PlaytestScriptRunner(PlaytestScriptDefinition definition) => Definition = definition;

    public PlaytestScriptDefinition Definition { get; }
    public bool IsFinished { get; private set; }
    public bool Succeeded => IsFinished && FailureReason is null;
    public string? FailureReason { get; private set; }
    public int CurrentStepIndex { get; private set; }
    public float StuckSeconds { get; private set; }

    public static PlaytestScriptRunner LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    public static PlaytestScriptRunner LoadFromJson(string json)
    {
        var definition = JsonSerializer.Deserialize<PlaytestScriptDefinition>(json, ScriptJsonOptions)
            ?? throw new JsonException("Expected a playtest script object.");
        Validate(definition);
        return new PlaytestScriptRunner(definition with { Steps = Array.AsReadOnly(definition.Steps.ToArray()) });
    }

    // The host supplies one fresh observation per tick. A step transition leaves the next
    // step for the next tick so it can observe the effects of commands issued this tick.
    public void Step(float dt, PlaytestWorldObservation obs, IPlaytestHost host)
    {
        if (IsFinished) return;
        ArgumentOutOfRangeException.ThrowIfNegative(dt);
        if (!float.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt));
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(host);

        bool firstObservation = _lastObservation is null;
        _lastObservation = obs;
        _elapsed += dt;
        if (firstObservation) Sample(obs);

        var step = Definition.Steps[CurrentStepIndex];
        float elapsed = (float)_elapsed;
        float stepElapsed = (float)(_elapsed - _stepStartedAt);
        if (elapsed > Definition.MaxDurationSeconds || stepElapsed > step.TimeoutSeconds)
        {
            FinishStep(step, obs, host, TimeoutReason(step));
            return;
        }

        bool completed = ExecuteStep(step, obs, host, stepElapsed, out string? failure);
        if (completed || failure is not null)
            FinishStep(step, obs, host, failure);
        else if (elapsed >= Definition.MaxDurationSeconds || stepElapsed >= step.TimeoutSeconds)
            FinishStep(step, obs, host, TimeoutReason(step));

        if (!IsFinished && _elapsed >= _nextSampleAt)
        {
            Sample(obs);
            double interval = Definition.SampleIntervalSeconds;
            _nextSampleAt = (Math.Floor(_elapsed / interval) + 1) * interval;
        }
    }

    public PlaytestTelemetryReport BuildTelemetryReport() => new(
        Definition.ScriptName, Definition.MapName, Succeeded, (float)_elapsed, FailureReason,
        _lastObservation, _stepResults.ToArray(), _checkpoints.ToArray(), _samples.ToArray());

    public void WriteTelemetryJson(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (Path.GetDirectoryName(fullPath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, JsonSerializer.Serialize(BuildTelemetryReport(), TelemetryJsonOptions));
    }

    private bool ExecuteStep(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host,
        float stepElapsed, out string? failure)
    {
        failure = null;
        switch (step.Kind)
        {
            case PlaytestStepKind.WaitSeconds:
                return stepElapsed >= step.Seconds!.Value;
            case PlaytestStepKind.WaitUntilUnlocked:
                return !obs.MovementLocked && !obs.InputLocked;
            case PlaytestStepKind.WaitUntilEvent:
                return host.HasObservedEvent(step.EventType, step.Target, step.Contains);
            case PlaytestStepKind.MoveTo:
                return MoveTo(step, obs, host, out failure);
            case PlaytestStepKind.LookAt:
                if (obs.InputLocked || !TryAim(step, obs, host, out failure)) return false;
                _lookStartedAt ??= _elapsed;
                return (float)(_elapsed - _lookStartedAt.Value) >= step.DurationSeconds;
            case PlaytestStepKind.Interact:
                return RepeatAction(step, obs, host, step.RepeatCount, host.TriggerInteract, out failure);
            case PlaytestStepKind.Attack:
                return Attack(step, obs, host, out failure);
            case PlaytestStepKind.SwapHand:
                if (obs.InputLocked) return false;
                host.TriggerSwapHand(step.Hand is null ? null : Enum.Parse<ActiveHandMode>(step.Hand, ignoreCase: true));
                return true;
            case PlaytestStepKind.SelectWeapon:
                if (obs.InputLocked) return false;
                host.TriggerSelectWeapon(Enum.Parse<ActiveWeaponKind>(step.Weapon!, ignoreCase: true));
                return true;
            case PlaytestStepKind.CastPlasmid:
                if (_actionsTriggered >= step.Count) return !host.IsCastPlasmidPending;
                return host.CanTriggerCastPlasmid &&
                       RepeatAction(step, obs, host, step.Count, host.TriggerCastPlasmid, out failure) &&
                       !host.IsCastPlasmidPending;
            case PlaytestStepKind.InjectEvent:
                host.InjectScriptEvent(step.MessageClass!, step.SenderLabel!,
                    step.Fields?.ToDictionary(field => field.Key, field => ReadEventField(field.Value)));
                return true;
            case PlaytestStepKind.SkipCutscene:
                host.TriggerSkipCutscene();
                return true;
            case PlaytestStepKind.CaptureCheckpoint:
                failure = CaptureCheckpoint(step, obs, host);
                return failure is null;
            default:
                throw new InvalidOperationException($"Unsupported playtest step {step.Kind}.");
        }
    }

    private bool MoveTo(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host,
        out string? failure)
    {
        failure = null;
        if (obs.MovementLocked || obs.InputLocked)
        {
            StopMoving(host);
            ResetMotionHistory();
            return false;
        }

        if (!TryResolvePosition(step, host, out Vector3 destination))
        {
            failure = $"Target '{step.Target}' could not be resolved as an active position.";
            return false;
        }

        Vector3 offset = Horizontal(destination - obs.Position);
        float distance = offset.Length();
        if (distance <= step.ToleranceMeters) return true;

        TrackStuck(obs.Position);
        if (StuckSeconds >= step.MaxStuckSeconds)
        {
            failure = FormattableString.Invariant($"Movement was stuck for {StuckSeconds:0.##} seconds.");
            return false;
        }

        bool jump = step.JumpOnStuck && obs.OnFloor && StuckSeconds >= _nextStuckJumpAt;
        if (jump) _nextStuckJumpAt = StuckSeconds + StuckWindowSeconds;
        host.SetMoveCommand(offset / distance, jump, step.Crouch);
        _hasMoveCommand = true;
        return false;
    }

    private void TrackStuck(Vector3 position)
    {
        if (_elapsed == _lastMovementSampleAt) return;
        _lastMovementSampleAt = _elapsed;
        position = Horizontal(position);
        _movementSamples.Enqueue((_elapsed, position));
        double windowStart = _elapsed - StuckWindowSeconds;
        while (_movementSamples.TryPeek(out var sample) && (float)(_elapsed - sample.Time) >= StuckWindowSeconds)
            _positionBeforeWindow = _movementSamples.Dequeue();

        if (_positionBeforeWindow is not { } beforeWindow) return;

        Vector3 windowPosition = beforeWindow.Position;
        if (beforeWindow.Time < windowStart && _movementSamples.TryPeek(out var afterWindow))
        {
            float fraction = (float)((windowStart - beforeWindow.Time) / (afterWindow.Time - beforeWindow.Time));
            windowPosition = Vector3.Lerp(beforeWindow.Position, afterWindow.Position, fraction);
        }

        if (Vector3.DistanceSquared(windowPosition, position) < StuckDisplacementMeters * StuckDisplacementMeters)
        {
            _stallStartedAt ??= windowStart;
            StuckSeconds = (float)(_elapsed - _stallStartedAt.Value);
        }
        else
        {
            _stallStartedAt = null;
            StuckSeconds = 0f;
            _nextStuckJumpAt = StuckWindowSeconds;
        }
    }

    private void ResetMotionHistory()
    {
        _movementSamples.Clear();
        _positionBeforeWindow = null;
        _lastMovementSampleAt = double.NegativeInfinity;
        _stallStartedAt = null;
        StuckSeconds = 0f;
        _nextStuckJumpAt = StuckWindowSeconds;
    }

    private void StopMoving(IPlaytestHost host)
    {
        if (!_hasMoveCommand) return;
        host.SetMoveCommand(Vector3.Zero, jump: false, crouch: false);
        _hasMoveCommand = false;
    }

    private bool Attack(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host,
        out string? failure)
    {
        if (!step.UntilTargetGone)
            return RepeatAction(step, obs, host, step.Count, host.TriggerPrimaryAttack, out failure);

        failure = null;
        bool resolved = host.TryResolveTargetPosition(step.Target!, out var position, out bool active);
        if (!resolved && !_hasSeenAttackTarget)
        {
            failure = $"Target '{step.Target}' could not be resolved.";
            return false;
        }

        if (!resolved || !active) return true;
        _hasSeenAttackTarget = true;
        if (obs.InputLocked || (float)_elapsed < (float)_nextActionAt) return false;
        AimAt(position, obs, host);
        host.TriggerPrimaryAttack();
        _nextActionAt = _elapsed + step.IntervalSeconds;
        return false;
    }

    private bool RepeatAction(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host,
        int count, Action trigger, out string? failure)
    {
        failure = null;
        if (obs.InputLocked || (float)_elapsed < (float)_nextActionAt || !TryAim(step, obs, host, out failure)) return false;
        trigger();
        _nextActionAt = _elapsed + step.IntervalSeconds;
        return ++_actionsTriggered >= count;
    }

    private static bool TryAim(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host,
        out string? failure)
    {
        failure = null;
        if (step.YawDegrees is float yaw && step.PitchDegrees is float pitch)
        {
            host.SetLookAngles(yaw * (MathF.PI / 180f), pitch * (MathF.PI / 180f));
            return true;
        }

        if (step.Target is null && step.Position is null) return true;
        if (!TryResolvePosition(step, host, out var position))
        {
            failure = $"Target '{step.Target}' could not be resolved as an active position.";
            return false;
        }

        AimAt(position, obs, host);
        return true;
    }

    private static bool TryResolvePosition(PlaytestStepDefinition step, IPlaytestHost host, out Vector3 position)
    {
        if (step.Position is PlaytestVector3 explicitPosition)
        {
            position = explicitPosition.ToVector3();
            return true;
        }
        return host.TryResolveTargetPosition(step.Target!, out position, out bool active) && active;
    }

    private static void AimAt(Vector3 position, PlaytestWorldObservation obs, IPlaytestHost host)
    {
        Vector3 eyePosition = obs.Position + new Vector3(0f, obs.EyeHeightMeters, 0f);
        Vector3 offset = position - eyePosition;
        if (offset == Vector3.Zero) return;
        float horizontalDistance = Horizontal(offset).Length();
        float yaw = horizontalDistance > 0f ? MathF.Atan2(-offset.X, -offset.Z) : obs.YawRadians;
        host.SetLookAngles(yaw, MathF.Atan2(offset.Y, horizontalDistance));
    }

    private static Vector3 Horizontal(Vector3 value) => new(value.X, 0f, value.Z);

    private string? CaptureCheckpoint(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host)
    {
        var failures = new List<string>();
        Expect(step.AssertHasWrench, obs.HasWrench, nameof(step.AssertHasWrench));
        Expect(step.AssertHasPistol, obs.HasPistol, nameof(step.AssertHasPistol));
        Expect(step.AssertHasElectroBolt, obs.HasElectroBolt, nameof(step.AssertHasElectroBolt));
        Expect(step.AssertMovementLocked, obs.MovementLocked, nameof(step.AssertMovementLocked));
        if (step.AssertDoorOpen is string door && !host.IsDoorOpen(door))
            failures.Add($"{nameof(step.AssertDoorOpen)} expected door '{door}' to be open.");
        if (step.AssertEnemiesAliveMax is int max && obs.EnemiesAlive > max)
            failures.Add($"{nameof(step.AssertEnemiesAliveMax)} expected at most {max} but observed {obs.EnemiesAlive}.");

        _checkpoints.Add(new(step.Label!, (float)_elapsed, obs, failures.AsReadOnly()));
        Sample(obs);
        return failures.Count == 0 ? null : $"Checkpoint '{step.Label}': {string.Join(" ", failures)}";

        void Expect(bool? expected, bool actual, string assertion)
        {
            if (expected is bool value && actual != value)
                failures.Add($"{assertion} expected {value} but observed {actual}.");
        }
    }

    private string TimeoutReason(PlaytestStepDefinition step) =>
        step.TimeoutSeconds is float timeout && _stepStartedAt + timeout < Definition.MaxDurationSeconds
            ? FormattableString.Invariant($"The playtest step timed out after {timeout} seconds.")
            : FormattableString.Invariant($"The playtest exceeded MaxDurationSeconds ({Definition.MaxDurationSeconds} seconds).");

    private void FinishStep(PlaytestStepDefinition step, PlaytestWorldObservation obs, IPlaytestHost host, string? failure)
    {
        StopMoving(host);
        string? reason = failure is null ? null : $"Step {CurrentStepIndex + 1} ({step.Kind}): {failure}";
        _stepResults.Add(new(CurrentStepIndex, step.Kind, reason is null, (float)_stepStartedAt, (float)_elapsed, reason));
        if (reason is not null)
        {
            FailureReason = reason;
            IsFinished = true;
        }
        else
        {
            CurrentStepIndex++;
            IsFinished = CurrentStepIndex == Definition.Steps.Count;
            _stepStartedAt = _elapsed;
            _nextActionAt = _elapsed;
            _lookStartedAt = null;
            _actionsTriggered = 0;
            _hasSeenAttackTarget = false;
            ResetMotionHistory();
        }
        Sample(obs);
    }

    private void Sample(PlaytestWorldObservation obs)
    {
        var sample = new PlaytestTelemetrySample(CurrentStepIndex, (float)_elapsed, obs);
        if (_samples.Count == 0 || _samples[^1] != sample) _samples.Add(sample);
    }

    private static object? ReadEventField(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt32(out int integer) => integer,
        JsonValueKind.Number when value.TryGetInt64(out long integer) => integer,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.Array => value.EnumerateArray().Select(ReadEventField).ToArray(),
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(field => field.Name, field => ReadEventField(field.Value)),
        _ => throw new JsonException("Unsupported playtest event field value.")
    };

    private static void AddScriptPropertyAliases(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Type != typeof(PlaytestScriptDefinition) && typeInfo.Type != typeof(PlaytestStepDefinition)) return;
        foreach (var property in typeInfo.Properties.ToArray())
        {
            string snakeCase = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
            if (!string.Equals(snakeCase, property.Name, StringComparison.OrdinalIgnoreCase)) AddAlias(property, snakeCase);
            if (property.Name == nameof(PlaytestScriptDefinition.ScriptName)) AddAlias(property, "name");
            if (property.Name == nameof(PlaytestScriptDefinition.MapName)) AddAlias(property, "map");
        }

        void AddAlias(JsonPropertyInfo original, string name)
        {
            var alias = typeInfo.CreateJsonPropertyInfo(original.PropertyType, name);
            alias.Set = original.Set;
            typeInfo.Properties.Add(alias);
        }
    }

    private static void Validate(PlaytestScriptDefinition definition)
    {
        Require(Positive(definition.MaxDurationSeconds), "MaxDurationSeconds must be finite and positive.");
        Require(Positive(definition.SampleIntervalSeconds), "SampleIntervalSeconds must be finite and positive.");
        Require(definition.Steps is { Count: > 0 }, "A playtest script must have at least one step.");

        for (int index = 0; index < definition.Steps!.Count; index++)
        {
            var step = definition.Steps[index] ?? throw new JsonException($"Step {index + 1} must be an object.");
            void Check(bool condition, string message) => Require(condition, $"Step {index + 1} ({step.Kind}): {message}");

            Check(step.TimeoutSeconds is not float timeout || Positive(timeout), "TimeoutSeconds must be finite and positive.");
            Check(step.Target is null || HasText(step.Target), "Target must be a non-empty label when supplied.");
            if (step.Position is PlaytestVector3 position)
                Check(float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z),
                    "Position must have finite coordinates.");

            switch (step.Kind)
            {
                case PlaytestStepKind.WaitSeconds:
                    Check(step.Seconds is float seconds && NonNegative(seconds), "Seconds is required and must be finite and nonnegative.");
                    break;
                case PlaytestStepKind.WaitUntilEvent:
                    Check(HasText(step.EventType) || HasText(step.Target) || HasText(step.Contains),
                        "Specify at least one of EventType, Target, or Contains.");
                    Check(step.EventType is null || HasText(step.EventType), "EventType must be non-empty when supplied.");
                    Check(step.Contains is null || HasText(step.Contains), "Contains must be non-empty when supplied.");
                    break;
                case PlaytestStepKind.MoveTo:
                    Check(HasText(step.Target) ^ step.Position.HasValue, "Specify either Target or Position.");
                    Check(NonNegative(step.ToleranceMeters), "ToleranceMeters must be finite and nonnegative.");
                    Check(Positive(step.MaxStuckSeconds), "MaxStuckSeconds must be finite and positive.");
                    break;
                case PlaytestStepKind.LookAt:
                    int positions = (HasText(step.Target) ? 1 : 0) + (step.Position.HasValue ? 1 : 0);
                    bool hasAngles = step.YawDegrees.HasValue || step.PitchDegrees.HasValue;
                    Check(positions + (hasAngles ? 1 : 0) == 1, "Specify Target, Position, or YawDegrees and PitchDegrees.");
                    if (hasAngles)
                        Check(step.YawDegrees is float yaw && float.IsFinite(yaw) &&
                            step.PitchDegrees is float pitch && float.IsFinite(pitch), "Both look angles must be finite.");
                    Check(NonNegative(step.DurationSeconds), "DurationSeconds must be finite and nonnegative.");
                    break;
                case PlaytestStepKind.Interact:
                    Check(step.RepeatCount > 0, "RepeatCount must be positive.");
                    Check(NonNegative(step.IntervalSeconds), "IntervalSeconds must be finite and nonnegative.");
                    break;
                case PlaytestStepKind.Attack:
                case PlaytestStepKind.CastPlasmid:
                    Check(step.Count > 0, "Count must be positive.");
                    Check(NonNegative(step.IntervalSeconds), "IntervalSeconds must be finite and nonnegative.");
                    if (step.Kind == PlaytestStepKind.Attack && step.UntilTargetGone)
                        Check(HasText(step.Target), "UntilTargetGone requires a Target.");
                    break;
                case PlaytestStepKind.SwapHand:
                    Check(step.Hand is null || IsNamed<ActiveHandMode>(step.Hand), "Hand must be Weapon or Plasmid.");
                    break;
                case PlaytestStepKind.SelectWeapon:
                    Check(IsNamed<ActiveWeaponKind>(step.Weapon), "Weapon is required and must be Wrench or Pistol.");
                    break;
                case PlaytestStepKind.InjectEvent:
                    Check(HasText(step.MessageClass) && HasText(step.SenderLabel), "MessageClass and SenderLabel are required.");
                    break;
                case PlaytestStepKind.CaptureCheckpoint:
                    Check(HasText(step.Label), "Label is required.");
                    Check(step.AssertDoorOpen is null || HasText(step.AssertDoorOpen), "AssertDoorOpen must be a non-empty door label.");
                    Check(step.AssertEnemiesAliveMax is null or >= 0, "AssertEnemiesAliveMax must be nonnegative.");
                    break;
            }
        }

        static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);
        static bool NonNegative(float value) => float.IsFinite(value) && value >= 0f;
        static bool Positive(float value) => float.IsFinite(value) && value > 0f;
        static bool IsNamed<T>(string? value) where T : struct, Enum =>
            value is not null && Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new JsonException(message);
        }
    }
}

internal sealed class PlaytestStepKindJsonConverter : JsonConverter<PlaytestStepKind>
{
    public override PlaytestStepKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Playtest step kind must be a string.");
        string? name = reader.GetString();
        foreach (var kind in Enum.GetValues<PlaytestStepKind>())
        {
            if (string.Equals(name, kind.ToString(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()), StringComparison.OrdinalIgnoreCase))
                return kind;
        }
        throw new JsonException($"Unknown playtest step kind '{name}'.");
    }

    public override void Write(Utf8JsonWriter writer, PlaytestStepKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()));
}

internal sealed class PlaytestObservationPositionJsonConverter : JsonConverter<Vector3>
{
    public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<PlaytestVector3>(ref reader, options).ToVector3();

    public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new PlaytestVector3(value.X, value.Y, value.Z), options);
}
