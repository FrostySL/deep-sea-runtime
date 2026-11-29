using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Core;

public sealed record MoverState(
    int ActorExportRef,
    string Label,
    int CurrentKeyIndex,
    int TargetKeyIndex,
    float Progress,
    Vector3 Position,
    UnrealRotator Rotation,
    Vector3 FrameDeltaMeters,
    bool IsMoving);

public sealed record MoverSnapshotEntry(
    int ActorExportRef,
    int CurrentKeyIndex,
    int TargetKeyIndex,
    bool IsMoving,
    float StartOffsetX,
    float StartOffsetY,
    float StartOffsetZ,
    UnrealRotator StartRotation,
    double ElapsedSeconds,
    float MoveTimeSeconds,
    float? ConfiguredMoveTimeSeconds = null,
    bool TimedCycle = false,
    double? StayOpenSecondsRemaining = null);

public sealed record MoverControllerSnapshot(IReadOnlyList<MoverSnapshotEntry> Movers);

/// <summary>Advances placed movers using map keyframes in Godot metres and Unreal rotation units.</summary>
public sealed class MoverControllerCore
{
    private sealed class Mover(LevelMover definition)
    {
        public LevelMover Definition { get; } = definition;
        public MoverState State { get; set; } = new(definition.ActorExportRef, definition.Label, 0, 0, 1f,
            definition.BasePositionMeters, definition.BaseRotation, Vector3.Zero, false);
        public Vector3 Offset { get; set; }
        public Vector3 StartOffset { get; set; }
        public UnrealRotator StartRotation { get; set; } = definition.BaseRotation;
        public double ElapsedSeconds { get; set; }
        public float MoveTimeSeconds { get; set; }
        public float? ConfiguredMoveTimeSeconds { get; set; }
        public bool TimedCycle { get; set; }
        public double? StayOpenSecondsRemaining { get; set; }

        public bool UsesBump => Definition.InitialState.Equals("BumpOpenTimed", StringComparison.OrdinalIgnoreCase);
        public bool UsesTimedTrigger => Definition.InitialState.Equals("TriggerOpenTimed", StringComparison.OrdinalIgnoreCase);

        public bool HasKey(int index) =>
            index >= 0 && index <= Math.Max(Definition.KeyOffsetsMeters.Count, Definition.KeyRotations.Count);

        public Vector3 KeyOffset(int index) => index > 0 && index <= Definition.KeyOffsetsMeters.Count
            ? Definition.KeyOffsetsMeters[index - 1]
            : Vector3.Zero;

        public UnrealRotator KeyRotation(int index)
        {
            if (index == 0 || index > Definition.KeyRotations.Count)
                return Definition.BaseRotation;

            var basis = Definition.BaseRotation;
            var offset = Definition.KeyRotations[index - 1];
            return new UnrealRotator(unchecked(basis.Pitch + offset.Pitch),
                unchecked(basis.Yaw + offset.Yaw), unchecked(basis.Roll + offset.Roll));
        }
    }

    private readonly Dictionary<int, Mover> _movers;

    public MoverControllerCore(IEnumerable<LevelMover> movers) =>
        _movers = movers.ToDictionary(mover => mover.ActorExportRef, mover => new Mover(mover));

    public event Action<int, string, int>? MoverReachedKey;

    public bool TryGetState(int actorRef, out MoverState state)
    {
        state = _movers.TryGetValue(actorRef, out var mover) ? mover.State : null!;
        return mover is not null;
    }

    public int TriggerByLabel(string labelOrTrigger)
    {
        if (string.IsNullOrWhiteSpace(labelOrTrigger)) return 0;
        string label = labelOrTrigger.Trim();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;

        int triggered = 0;
        foreach (var mover in _movers.Values)
        {
            var definition = mover.Definition;
            if (!label.Equals(definition.Label, comparison) &&
                !label.Equals(definition.ActorName, comparison) &&
                !label.Equals(definition.Tag, comparison) &&
                !definition.TriggeredByLabels.Contains(label, StringComparer.OrdinalIgnoreCase))
                continue;

            if (Trigger(mover))
                triggered++;
        }
        return triggered;
    }

    /// <summary>Opens a BumpOpenTimed mover after the world adapter has accepted a collision.</summary>
    public bool Bump(int actorRef) =>
        _movers.TryGetValue(actorRef, out var mover) && mover.UsesBump && StartTimedCycle(mover);

    private bool Trigger(Mover mover)
    {
        if (mover.UsesBump) return false;
        if (mover.UsesTimedTrigger) return StartTimedCycle(mover);

        bool toggle = string.Equals(mover.Definition.InitialState, "TriggerToggle", StringComparison.OrdinalIgnoreCase);
        int target = toggle && mover.State.TargetKeyIndex == 1 ? 0 : 1;
        return MoveToKey(mover.State.ActorExportRef, target);
    }

    private static bool StartTimedCycle(Mover mover)
    {
        if (mover.TimedCycle || mover.State.IsMoving || mover.State.CurrentKeyIndex != 0 || !mover.HasKey(1))
            return false;

        mover.TimedCycle = true;
        StartMove(mover, 1);
        return true;
    }

    /// <summary>Changes the default duration for subsequent moves.</summary>
    public bool SetMoveTime(int moverRef, float moveTimeSeconds)
    {
        if (!_movers.TryGetValue(moverRef, out var mover) || !IsValidDuration(moveTimeSeconds))
            return false;

        mover.ConfiguredMoveTimeSeconds = moveTimeSeconds;
        return true;
    }

    /// <summary>Requests a keyframe. A new destination starts at the current pose, including mid-move reversals.</summary>
    public bool MoveToKey(int moverRef, int keyIndex, float? overrideMoveTime = null)
    {
        if (!_movers.TryGetValue(moverRef, out var mover) ||
            !mover.HasKey(keyIndex) || keyIndex == mover.State.TargetKeyIndex)
            return false;

        if (overrideMoveTime is float duration && !IsValidDuration(duration))
            return false;

        mover.TimedCycle = false;
        mover.StayOpenSecondsRemaining = null;
        StartMove(mover, keyIndex, overrideMoveTime);
        return true;
    }

    private static void StartMove(Mover mover, int keyIndex, float? overrideMoveTime = null)
    {
        float moveTime = overrideMoveTime ?? mover.ConfiguredMoveTimeSeconds ?? mover.Definition.MoveTimeSeconds;
        mover.MoveTimeSeconds = IsValidDuration(moveTime) ? moveTime : 0f;
        mover.StartOffset = mover.Offset;
        mover.StartRotation = mover.State.Rotation;
        mover.ElapsedSeconds = 0d;
        mover.State = mover.State with { TargetKeyIndex = keyIndex, Progress = 0f, IsMoving = true };
    }

    /// <summary>Applies resolved world requests that address a mover or emit a mover trigger.</summary>
    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionSendMessage":
                if (ScriptActionArgs.Text(args, "MessageClass") is { } message &&
                    !string.Equals(message, "MessageTrigger", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(message, "MessageTriggered", StringComparison.OrdinalIgnoreCase))
                    return false;
                goto case "ActionSendTriggerMessage";
            case "ActionSendTriggerMessage":
            case "ActionTriggerEvent":
            case "ActionTrigger":
                if (ScriptActionArgs.Text(args, "TriggerLabel") is { } label)
                    return TriggerByLabel(label) > 0;

                bool triggered = false;
                foreach (int actorRef in request.TargetActorRefs.Distinct())
                    if (_movers.TryGetValue(actorRef, out var mover))
                        triggered |= Trigger(mover);
                return triggered;

            case "ActionMoveMover":
            case "ActionSetMoverKeyframe":
                return MoveTargets(request, args.GetValueOrDefault("KeyIndex"));

            case "ActionSetProperty":
                if (ScriptActionArgs.Text(args, "Property") is not { } property) return false;

                object? value = args.GetValueOrDefault("NewValue");
                if (property.Equals("MoveTime", StringComparison.OrdinalIgnoreCase) &&
                    TryReadDuration(value, out float moveTime))
                {
                    bool handled = false;
                    foreach (int actorRef in request.TargetActorRefs)
                        handled |= SetMoveTime(actorRef, moveTime);
                    return handled;
                }

                return (property.Equals("KeyNum", StringComparison.OrdinalIgnoreCase) ||
                    property.Equals("KeyIndex", StringComparison.OrdinalIgnoreCase) ||
                    property.Equals("KeyFrame", StringComparison.OrdinalIgnoreCase)) &&
                    MoveTargets(request, value);
            default:
                return false;
        }
    }

    private bool MoveTargets(WorldActionRequest request, object? keyValue)
    {
        if (!ScriptActionArgs.TryNumber(keyValue, out double key) || key < 0d || key > int.MaxValue ||
            key != Math.Truncate(key))
            return false;

        int keyIndex = (int)key;

        float? overrideMoveTime = null;
        if (request.Args.GetValueOrDefault("MoveTime") is { } duration)
        {
            if (!TryReadDuration(duration, out float moveTime)) return false;
            overrideMoveTime = moveTime;
        }

        bool moved = false;
        foreach (int actorRef in request.TargetActorRefs)
            moved |= MoveToKey(actorRef, keyIndex, overrideMoveTime);
        return moved;
    }

    private static bool TryReadDuration(object? raw, out float duration)
    {
        bool valid = ScriptActionArgs.TryNumber(raw, out double seconds) && seconds >= 0d && seconds <= float.MaxValue;
        duration = valid ? (float)seconds : 0f;
        return valid;
    }

    private static bool IsValidDuration(float duration) => float.IsFinite(duration) && duration >= 0f;

    private readonly record struct Arrival(double FrameSeconds, int ActorRef, string Label, int KeyIndex);

    /// <summary>Returns one final state and net displacement for each mover advanced this frame.</summary>
    public IReadOnlyList<MoverState> Advance(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0f)
            throw new ArgumentOutOfRangeException(nameof(dt));

        List<MoverState>? changed = null;
        var arrivals = new List<Arrival>();
        foreach (var mover in _movers.Values)
        {
            Vector3 previousOffset = mover.Offset;
            bool advanced = AdvanceMover(mover, dt, arrivals);
            if (advanced || mover.State.FrameDeltaMeters != Vector3.Zero)
                mover.State = mover.State with { FrameDeltaMeters = mover.Offset - previousOffset };
            if (advanced)
                (changed ??= []).Add(mover.State);
        }

        // Scripts can request new moves from these callbacks once all frame states are settled.
        foreach (var arrival in arrivals.OrderBy(arrival => arrival.FrameSeconds))
            MoverReachedKey?.Invoke(arrival.ActorRef, arrival.Label, arrival.KeyIndex);

        return changed is null ? [] : changed;
    }

    private static bool AdvanceMover(Mover mover, double dt, List<Arrival> arrivals)
    {
        double consumed = 0d;
        bool advanced = false;
        while (true)
        {
            if (mover.StayOpenSecondsRemaining is double hold)
            {
                double waited = Math.Min(dt - consumed, hold);
                consumed += waited;
                if (hold > waited)
                {
                    mover.StayOpenSecondsRemaining = hold - waited;
                    break;
                }

                mover.StayOpenSecondsRemaining = null;
                StartMove(mover, mover.State.CurrentKeyIndex - 1);
                advanced = true;
            }

            if (!mover.State.IsMoving || (consumed >= dt && mover.MoveTimeSeconds > 0f))
                break;

            int previousKey = mover.State.CurrentKeyIndex;
            double traveled = Math.Min(dt - consumed, mover.MoveTimeSeconds - mover.ElapsedSeconds);
            consumed += traveled;
            mover.ElapsedSeconds += traveled;
            SetPose(mover, Progress(mover));
            advanced = true;

            if (mover.State.IsMoving)
                break;

            int reachedKey = mover.State.CurrentKeyIndex;
            arrivals.Add(new Arrival(consumed, mover.State.ActorExportRef, mover.State.Label, reachedKey));
            if (!mover.TimedCycle)
                break;

            bool opening = reachedKey > previousKey;
            if (opening && !mover.HasKey(reachedKey + 1))
            {
                float stayOpen = mover.Definition.StayOpenTimeSeconds;
                mover.StayOpenSecondsRemaining = IsValidDuration(stayOpen) ? stayOpen : 0f;
            }
            else if (reachedKey > 0)
            {
                StartMove(mover, reachedKey + (opening ? 1 : -1));
            }
            else
            {
                mover.TimedCycle = false;
                break;
            }
        }
        return advanced;
    }

    public MoverControllerSnapshot CaptureSnapshot() => new(_movers.Values
        .Where(mover => mover.State.IsMoving || mover.State.CurrentKeyIndex != 0 ||
            mover.ConfiguredMoveTimeSeconds.HasValue)
        .Select(mover => new MoverSnapshotEntry(
            mover.State.ActorExportRef, mover.State.CurrentKeyIndex, mover.State.TargetKeyIndex, mover.State.IsMoving,
            mover.StartOffset.X, mover.StartOffset.Y, mover.StartOffset.Z, mover.StartRotation,
            mover.ElapsedSeconds, mover.MoveTimeSeconds, mover.ConfiguredMoveTimeSeconds,
            mover.TimedCycle, mover.StayOpenSecondsRemaining))
        .ToArray());

    /// <summary>Restores persistent poses and motion. Frame deltas and arrival events begin on the next advance.</summary>
    public void RestoreSnapshot(MoverControllerSnapshot snapshot)
    {
        var savedMovers = new Dictionary<int, MoverSnapshotEntry>();
        foreach (var entry in snapshot.Movers)
            savedMovers[entry.ActorExportRef] = entry;

        foreach (var (actorRef, mover) in _movers)
        {
            int key = 0;
            if (savedMovers.TryGetValue(actorRef, out var entry) && mover.HasKey(entry.CurrentKeyIndex))
                key = entry.CurrentKeyIndex;

            mover.ConfiguredMoveTimeSeconds = entry?.ConfiguredMoveTimeSeconds is float configured && IsValidDuration(configured)
                ? configured
                : null;
            mover.StartOffset = mover.KeyOffset(key);
            mover.StartRotation = mover.KeyRotation(key);
            mover.ElapsedSeconds = 0d;
            mover.MoveTimeSeconds = 0f;
            int target = key;
            float progress = 1f;

            if (entry is { IsMoving: true } && mover.HasKey(entry.CurrentKeyIndex) &&
                mover.HasKey(entry.TargetKeyIndex) && IsValidDuration(entry.MoveTimeSeconds) &&
                double.IsFinite(entry.ElapsedSeconds) &&
                entry.ElapsedSeconds >= 0d && entry.ElapsedSeconds <= entry.MoveTimeSeconds &&
                float.IsFinite(entry.StartOffsetX) && float.IsFinite(entry.StartOffsetY) &&
                float.IsFinite(entry.StartOffsetZ))
            {
                mover.StartOffset = new Vector3(entry.StartOffsetX, entry.StartOffsetY, entry.StartOffsetZ);
                mover.StartRotation = entry.StartRotation;
                mover.ElapsedSeconds = entry.ElapsedSeconds;
                mover.MoveTimeSeconds = entry.MoveTimeSeconds;
                target = entry.TargetKeyIndex;
                // A queued zero-time move still needs its first Advance to arrive.
                progress = mover.ElapsedSeconds == 0d ? 0f : Progress(mover);
            }

            mover.State = mover.State with { CurrentKeyIndex = key, TargetKeyIndex = target, FrameDeltaMeters = Vector3.Zero };
            SetPose(mover, progress);

            double? hold = entry?.StayOpenSecondsRemaining;
            bool holdingOpen = !mover.State.IsMoving && key > 0 && !mover.HasKey(key + 1) &&
                hold is double seconds && double.IsFinite(seconds) && seconds >= 0d;
            mover.TimedCycle = entry is { TimedCycle: true } && (mover.UsesBump || mover.UsesTimedTrigger) &&
                ((mover.State.IsMoving && Math.Abs(target - key) == 1) || holdingOpen);
            mover.StayOpenSecondsRemaining = mover.TimedCycle && holdingOpen ? hold : null;
        }
    }

    private static float Progress(Mover mover) =>
        mover.ElapsedSeconds >= mover.MoveTimeSeconds ? 1f
            : Math.Min(MathF.BitDecrement(1f), (float)(mover.ElapsedSeconds / mover.MoveTimeSeconds));

    private static void SetPose(Mover mover, float progress)
    {
        var state = mover.State;
        int target = state.TargetKeyIndex;
        bool reached = progress >= 1f;
        float eased = progress * progress * (3f - 2f * progress);

        Vector3 targetOffset = mover.KeyOffset(target);
        Vector3 offset = reached ? targetOffset : Vector3.Lerp(mover.StartOffset, targetOffset, eased);

        var targetRotation = mover.KeyRotation(target);
        var rotation = reached ? targetRotation : new UnrealRotator(
            InterpolateAngle(mover.StartRotation.Pitch, targetRotation.Pitch, eased),
            InterpolateAngle(mover.StartRotation.Yaw, targetRotation.Yaw, eased),
            InterpolateAngle(mover.StartRotation.Roll, targetRotation.Roll, eased));

        mover.State = state with
        {
            CurrentKeyIndex = reached ? target : state.CurrentKeyIndex,
            Progress = progress,
            Position = mover.Definition.BasePositionMeters + offset,
            Rotation = rotation,
            IsMoving = !reached
        };
        mover.Offset = offset;
    }

    private static int InterpolateAngle(int from, int to, float fraction)
    {
        // Unreal rotators use a 16-bit turn. Choose the shortest signed rotation.
        int difference = unchecked((short)(to - from));
        return unchecked(from + (int)MathF.Round(difference * fraction));
    }
}
