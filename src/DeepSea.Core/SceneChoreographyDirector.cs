namespace DeepSea.Core;

public sealed record AiSpawnRequest(long SpawnId, string AiTypeName, EnemyArchetype Archetype,
    string SpawnLocationLabel, string SpawnedAiLabel, string? PatrolLabel, string? LootContainerName)
{
    public int? SecurityCameraRef { get; init; }
    public string? SecurityTargetId { get; init; }
    public SecurityBotPose? SecurityBotPose { get; init; }
}

public sealed record SecurityBotPose(float X, float Y, float Z, float Yaw)
{
    public SecurityBotAttackSnapshot? Attack { get; init; }
}

public sealed record ReactiveActorSpawnRequest(long SpawnId, string ActorClassName, string TargetActorLabel,
    string ActorLabel, bool StartsPhysical);

public sealed record PickupSpawnRequest(long SpawnId, string PickupClassName, string? ItemClassName,
    int StackSize, string TargetActorLabel, bool StartsPhysical)
{
    public string? ActorLabel { get; init; }
}

public sealed record MovementGoalRequest(long GoalId, string TargetLabel, IReadOnlyList<int> TargetActorRefs,
    string DestinationLabel, bool ShouldRun, bool ShouldBeAggressive, string? GoalName, float Priority);

public sealed record PawnTeleportRequest(string PawnLabel, IReadOnlyList<int> TargetActorRefs, string MarkerLabel);

public sealed record PawnPhysicsChangeRequest(string TargetLabel, IReadOnlyList<int> TargetActorRefs, string? PhysicsMode)
{
    public bool DisablePhysics { get; init; }
    public bool EnableRootMotionWhenPhysicsDisabled { get; init; }
    public bool? ExplicitEnableRootMotionWhenPhysicsDisabled { get; init; }
    public bool PhysicsDisabled => DisablePhysics || string.Equals(PhysicsMode, "PHYS_None", StringComparison.OrdinalIgnoreCase);
}

public sealed record ForcedPlayerMoveRequest(string MarkerLabel, string? MarkerBoneName,
    float? LocationDeltaPerSecond, float? RotationDeltaPerSecond)
{
    public int ActionRef { get; init; }
}

public sealed record ChoreographySnapshot(bool IsPlayerMovementDisabled, bool IsHudHidden,
    IReadOnlyList<AiSpawnRequest> SpawnedAi, IReadOnlyList<ReactiveActorSpawnRequest> SpawnedReactiveActors)
{
    public string? NextSecurityBotSpawnLocation { get; init; }
    public PawnPhysicsChangeRequest? PlayerPhysics { get; init; }
}

/// <summary>Interprets scene actions and delegates actor creation and world transforms to the host.</summary>
public sealed class SceneChoreographyDirector
{
    private readonly List<AiSpawnRequest> _spawnedAi = [];
    private readonly List<ReactiveActorSpawnRequest> _spawnedReactive = [];
    private long _lastSpawnId;
    private long _lastGoalId;

    public SceneChoreographyDirector()
    {
        SpawnedAiHistory = _spawnedAi.AsReadOnly();
        SpawnedReactiveHistory = _spawnedReactive.AsReadOnly();
    }

    public bool IsPlayerMovementDisabled { get; private set; }
    public bool IsHudHidden { get; private set; }
    public string? NextSecurityBotSpawnLocation { get; private set; }
    public PawnPhysicsChangeRequest? PlayerPhysics { get; private set; }
    public IReadOnlyList<AiSpawnRequest> SpawnedAiHistory { get; }
    public IReadOnlyList<ReactiveActorSpawnRequest> SpawnedReactiveHistory { get; }

    public event Action<AiSpawnRequest>? AiSpawnRequested;
    public Func<AiSpawnRequest, AiSpawnRequest>? CaptureCameraBotPose { get; set; }
    public event Action? RestoringCameraBots;
    public event Action? SecurityBotSpawnLocationChanged;
    public event Action<ReactiveActorSpawnRequest>? ReactiveActorSpawnRequested;
    public event Action<PickupSpawnRequest>? PickupSpawnRequested;
    public event Action<MovementGoalRequest>? MovementGoalPosted;
    public event Action<PawnTeleportRequest>? PawnTeleportRequested;
    public event Action<PawnPhysicsChangeRequest>? PawnPhysicsChanged;
    public event Action<ForcedPlayerMoveRequest>? ForcedPlayerMoveRequested;
    public event Action<bool>? PlayerMovementLockChanged;
    public event Action<bool>? HudDisplayStateChanged;

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionSpawnAI":
                return SpawnAi(args);
            case "ActionAssignNextSecurityBotSpawnLocation":
                NextSecurityBotSpawnLocation = ScriptActionArgs.Text(args, "SpawnLocationLabel");
                SecurityBotSpawnLocationChanged?.Invoke();
                return true;
            case "ActionSpawnReactiveActor":
                return SpawnReactiveActor(args);
            case "ActionSpawnPickup":
                return SpawnPickup(args);
            case "ActionPostMovementGoal":
                return PostMovementGoal(request);
            case "ActionTeleportPawnToLocation":
                return TeleportPawn(request);
            case "ActionChangePawnPhysics":
                return ChangePawnPhysics(request);
            case "ActionForcePlayerMove":
                return ForcePlayerMove(request);
            case "ActionDisablePlayerMovement":
                IsPlayerMovementDisabled = ReadBoolean(args, "DisableMovement", "bDisable") ?? false;
                PlayerMovementLockChanged?.Invoke(IsPlayerMovementDisabled);
                return true;
            case "ActionSetHUDDisplayState":
                IsHudHidden = ReadHudHidden(args);
                HudDisplayStateChanged?.Invoke(IsHudHidden);
                return true;
            default:
                return false;
        }
    }

    public void ReleasePlayerLocks()
    {
        ApplyPlayerLocks(false, false);
        RestorePlayerPhysics(null);
    }

    public ChoreographySnapshot CaptureSnapshot() => new(IsPlayerMovementDisabled, IsHudHidden,
        Array.AsReadOnly(_spawnedAi.Select(spawn => spawn.SecurityCameraRef.HasValue && CaptureCameraBotPose is { } capture
            ? capture(spawn) : spawn).ToArray()), Array.AsReadOnly(_spawnedReactive.ToArray()))
        { NextSecurityBotSpawnLocation = NextSecurityBotSpawnLocation, PlayerPhysics = PlayerPhysics };

    /// <summary>Replays stored spawns with their original IDs so the host can restore actor identity.</summary>
    public void RestoreSnapshot(ChoreographySnapshot snapshot)
    {
        AiSpawnRequest[] restoredAi = snapshot.SpawnedAi.ToArray();
        ReactiveActorSpawnRequest[] restoredReactive = snapshot.SpawnedReactiveActors.ToArray();
        RestoringCameraBots?.Invoke();
        _spawnedAi.Clear();
        _spawnedAi.AddRange(restoredAi);
        _spawnedReactive.Clear();
        _spawnedReactive.AddRange(restoredReactive);
        NextSecurityBotSpawnLocation = snapshot.NextSecurityBotSpawnLocation;

        foreach (var spawn in restoredAi)
            _lastSpawnId = Math.Max(_lastSpawnId, spawn.SpawnId);
        foreach (var spawn in restoredReactive)
            _lastSpawnId = Math.Max(_lastSpawnId, spawn.SpawnId);

        ApplyPlayerLocks(snapshot.IsPlayerMovementDisabled, snapshot.IsHudHidden);
        RestorePlayerPhysics(snapshot.PlayerPhysics);
        // Spawn IDs share a sequence across actor types. Restore in original order.
        int ai = 0;
        int reactive = 0;
        while (ai < restoredAi.Length || reactive < restoredReactive.Length)
        {
            if (reactive == restoredReactive.Length ||
                (ai < restoredAi.Length && restoredAi[ai].SpawnId < restoredReactive[reactive].SpawnId))
                AiSpawnRequested?.Invoke(restoredAi[ai++]);
            else
                ReactiveActorSpawnRequested?.Invoke(restoredReactive[reactive++]);
        }
    }

    public AiSpawnRequest? AcquireCameraBotTarget(int cameraRef, string pawnClass, string botLabel, string targetId,
        long? liveBotId = null)
    {
        if (liveBotId is long existingId)
        {
            int index = _spawnedAi.FindIndex(spawn => spawn.SpawnId == existingId && spawn.SecurityCameraRef == cameraRef);
            if (index >= 0) _spawnedAi[index] = _spawnedAi[index] with { SecurityTargetId = targetId };
            return null;
        }
        if (NextSecurityBotSpawnLocation is not { } marker) return null;
        NextSecurityBotSpawnLocation = null;
        var spawn = new AiSpawnRequest(++_lastSpawnId, pawnClass, EnemyArchetype.SecurityBot, marker, botLabel, null, null)
            { SecurityCameraRef = cameraRef, SecurityTargetId = targetId };
        _spawnedAi.Add(spawn);
        AiSpawnRequested?.Invoke(spawn);
        return spawn;
    }

    private bool SpawnAi(IReadOnlyDictionary<string, object?> args)
    {
        string? aiType = ScriptActionArgs.Text(args, "AITypeToSpawn_Name", "AITypeToSpawn");
        string? location = ScriptActionArgs.Text(args, "SpawnLocationLabel");
        if (aiType is null || location is null) return false;

        var spawn = new AiSpawnRequest(++_lastSpawnId, aiType, ClassifyArchetype(aiType), location,
            ScriptActionArgs.Text(args, "SpawnedAILabel") ?? "",
            ScriptActionArgs.Text(args, "SpawnedAIPatrol"),
            ScriptActionArgs.Text(args, "SpawnedAILootContainer_Name"));
        _spawnedAi.Add(spawn);
        AiSpawnRequested?.Invoke(spawn);
        return true;
    }

    private bool SpawnReactiveActor(IReadOnlyDictionary<string, object?> args)
    {
        string? actorClass = ScriptActionArgs.Text(args, "ReactiveActorClass_Name", "ReactiveActorClass");
        string? target = ScriptActionArgs.Text(args, "TargetActorLabel");
        if (actorClass is null || target is null) return false;

        var spawn = new ReactiveActorSpawnRequest(++_lastSpawnId, actorClass, target,
            ScriptActionArgs.Text(args, "ActorLabel") ?? "", ReadBoolean(args, "StartsPhysical") ?? false);
        _spawnedReactive.Add(spawn);
        ReactiveActorSpawnRequested?.Invoke(spawn);
        return true;
    }

    private bool SpawnPickup(IReadOnlyDictionary<string, object?> args)
    {
        string? pickupClass = ScriptActionArgs.Text(args, "PickupClass_Name", "PickupClass");
        if (pickupClass is null) return false;

        double stackSize = ScriptActionArgs.Number(args, 1, "StackSize");
        var spawn = new PickupSpawnRequest(++_lastSpawnId, pickupClass,
            ScriptActionArgs.Text(args, "ItemClass_Name", "ItemClass"),
            (int)Math.Clamp(stackSize, 1, int.MaxValue), ScriptActionArgs.Text(args, "TargetActorLabel") ?? "",
            ReadBoolean(args, "StartsPhysical") ?? false)
        {
            ActorLabel = ScriptActionArgs.Text(args, "ActorLabel")
        };
        PickupSpawnRequested?.Invoke(spawn);
        return true;
    }

    private bool PostMovementGoal(WorldActionRequest request)
    {
        var args = request.Args;
        string? target = ScriptActionArgs.Text(args, "Target", "TargetLabel", "AILabel");
        string? destination = ScriptActionArgs.Text(args, "DestinationLabel", "Destination");
        if (destination is null || (target is null && request.TargetActorRefs.Count == 0)) return false;

        var goal = new MovementGoalRequest(++_lastGoalId, target ?? "", CopyActorRefs(request),
            destination, ReadBoolean(args, "bShouldRun") ?? false, ReadBoolean(args, "bShouldBeAggressive") ?? false,
            ScriptActionArgs.Text(args, "goalName"), ReadFloat(args, "Priority") ?? 0f);
        MovementGoalPosted?.Invoke(goal);
        return true;
    }

    private bool TeleportPawn(WorldActionRequest request)
    {
        var args = request.Args;
        string? pawn = ScriptActionArgs.Text(args, "PawnLabel", "TargetLabel", "ActorLabel");
        string? marker = ScriptActionArgs.Text(args, "MarkerLabel", "DestinationLabel");
        if (marker is null || (pawn is null && request.TargetActorRefs.Count == 0)) return false;
        PawnTeleportRequested?.Invoke(new PawnTeleportRequest(pawn ?? "", CopyActorRefs(request), marker));
        return true;
    }

    private bool ChangePawnPhysics(WorldActionRequest request)
    {
        var args = request.Args;
        string? target = ScriptActionArgs.Text(args, "Target", "TargetLabel");
        if (target is null && request.TargetActorRefs.Count == 0) return false;

        bool? explicitRootMotion = ReadBoolean(args, "EnableRootMotionWhenPhysicsDisabled");
        var change = new PawnPhysicsChangeRequest(target ?? "", CopyActorRefs(request),
            ScriptActionArgs.Text(args, "NewPhysics", "Physics"))
        {
            DisablePhysics = ReadBoolean(args, "DisablePhysics") ?? false,
            EnableRootMotionWhenPhysicsDisabled = explicitRootMotion ?? false,
            ExplicitEnableRootMotionWhenPhysicsDisabled = explicitRootMotion
        };
        if (string.Equals(target, "Player", StringComparison.OrdinalIgnoreCase))
            PlayerPhysics = change.DisablePhysics ? change : null;
        PawnPhysicsChanged?.Invoke(change);
        return true;
    }

    public void RestorePlayerPhysics(PawnPhysicsChangeRequest? change)
    {
        if (PlayerPhysics is null && change is null) return;
        PlayerPhysics = change;
        PawnPhysicsChanged?.Invoke(change ?? new("Player", [], null));
    }

    private bool ForcePlayerMove(WorldActionRequest request)
    {
        var args = request.Args;
        if (ScriptActionArgs.Text(args, "MarkerLabel", "DestinationLabel") is not { } marker) return false;
        ForcedPlayerMoveRequested?.Invoke(new ForcedPlayerMoveRequest(marker, ScriptActionArgs.Text(args, "MarkerBoneName"),
            ReadFloat(args, "LocationDeltaPerSecond"), ReadFloat(args, "RotationDeltaPerSecond"))
        {
            ActionRef = request.ActionRef
        });
        return true;
    }

    private void ApplyPlayerLocks(bool movementDisabled, bool hudHidden)
    {
        IsPlayerMovementDisabled = movementDisabled;
        IsHudHidden = hudHidden;
        PlayerMovementLockChanged?.Invoke(movementDisabled);
        HudDisplayStateChanged?.Invoke(hudHidden);
    }

    private static IReadOnlyList<int> CopyActorRefs(WorldActionRequest request) =>
        Array.AsReadOnly(request.TargetActorRefs.ToArray());

    private static bool ReadHudHidden(IReadOnlyDictionary<string, object?> args)
    {
        if (ReadBoolean(args, "EnableHUD") is bool enabled) return !enabled;
        if (ReadBoolean(args, "HideHUD", "bHideHUD") is bool hide) return hide;
        if (ReadBoolean(args, "ShowHUD", "bShowHUD") is bool show) return !show;
        return ScriptActionArgs.Text(args, "HUDState")?.Trim().ToUpperInvariant() switch
        {
            "HIDE" or "HIDDEN" or "DISABLED" or "OFF" => true,
            "SHOW" or "SHOWN" or "VISIBLE" or "ENABLED" or "ON" => false,
            // The native EnableHUD property defaults to false and is omitted by the serializer.
            _ => !(ReadBoolean(args, "HUDState") ?? false)
        };
    }

    private static bool? ReadBoolean(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
            if (ScriptActionArgs.Boolean(args.GetValueOrDefault(key)) is bool value)
                return value;
        return null;
    }

    private static float? ReadFloat(IReadOnlyDictionary<string, object?> args, string key) =>
        ScriptActionArgs.TryNumber(args.GetValueOrDefault(key), out double value) &&
        value is >= -float.MaxValue and <= float.MaxValue ? (float)value : null;

    private static EnemyArchetype ClassifyArchetype(string aiType)
    {
        string name = aiType[(aiType.LastIndexOf('.') + 1)..];
        bool Has(string token) => name.Contains(token, StringComparison.OrdinalIgnoreCase);
        if (Has("Bouncer") || Has("Rosie") || Has("Protector") || Has("BigDaddy")) return EnemyArchetype.BigDaddy;
        if (Has("Turret")) return EnemyArchetype.Turret;
        if (Has("Bot")) return EnemyArchetype.SecurityBot;
        return EnemyArchetype.Splicer;
    }
}
