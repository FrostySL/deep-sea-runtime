using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Connects the pure-.NET PlaytestScriptRunner to live Godot player, world, and enemy controllers.
/// </summary>
public sealed class PlaytestHostAdapter : IPlaytestHost
{
    private readonly record struct ObservedEvent(string EventType, string Target, string Summary);

    private readonly PlaytestScriptRunner _runner;
    private readonly PlayerController _player;
    private readonly PlayerState _playerState;
    private readonly HandControlProfile _handProfile;
    private readonly WorldRuntimeController _worldRuntime;
    private readonly EnemyManager _enemyManager;
    private readonly Action _interact;
    private readonly Action _primaryAttack;
    private readonly Action _castPlasmid;
    private readonly Action<ActiveWeaponKind> _selectWeapon;
    private readonly Action _skipCutscene;
    private readonly List<ObservedEvent> _events = new();

    public bool IsFinished => _runner.IsFinished;
    public bool Succeeded => _runner.Succeeded;
    public string? FailureReason => _runner.FailureReason;
    public PlaytestScriptRunner Runner => _runner;

    public PlaytestHostAdapter(
        PlaytestScriptRunner runner,
        PlayerController player,
        PlayerState playerState,
        HandControlProfile handProfile,
        WorldRuntimeController worldRuntime,
        EnemyManager enemyManager,
        Action interact,
        Action primaryAttack,
        Action castPlasmid,
        Action<ActiveWeaponKind> selectWeapon,
        Action skipCutscene)
    {
        _runner = runner;
        _player = player;
        _playerState = playerState;
        _handProfile = handProfile;
        _worldRuntime = worldRuntime;
        _enemyManager = enemyManager;
        _interact = interact;
        _primaryAttack = primaryAttack;
        _castPlasmid = castPlasmid;
        _selectWeapon = selectWeapon;
        _skipCutscene = skipCutscene;

        _worldRuntime.WorldActionDispatched += OnWorldActionDispatched;
        _worldRuntime.InventoryDirector.InventoryReceived += OnInventoryReceived;
        _enemyManager.EnemyDied += OnEnemyDied;
    }

    public void Detach()
    {
        _worldRuntime.WorldActionDispatched -= OnWorldActionDispatched;
        _worldRuntime.InventoryDirector.InventoryReceived -= OnInventoryReceived;
        _enemyManager.EnemyDied -= OnEnemyDied;
        _player.ClearScriptedMoveInput();
    }

    public void Step(float dt)
    {
        if (_runner.IsFinished) return;

        var obs = CaptureObservation();
        _runner.Step(dt, obs, this);
        if (_runner.IsFinished)
            _player.ClearScriptedMoveInput();
    }

    public void WriteTelemetry(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _runner.WriteTelemetryJson(path);
    }

    public PlaytestWorldObservation CaptureObservation()
    {
        var pos = _player.GlobalPosition;
        var cs = _worldRuntime.CutsceneDirector;
        string? activeCutscene = cs.ActiveSequenceActors.FirstOrDefault(a => a.IsFirstPersonHands && !string.IsNullOrWhiteSpace(a.ClipName))?.ClipName
            ?? cs.ActiveSequenceActors.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.ClipName))?.ClipName
            ?? (cs.IsScriptedHandSequenceActive ? "ScriptedHandSequence" : null);

        return new PlaytestWorldObservation
        {
            TimeSeconds = (float)_worldRuntime.ScriptRuntime.TimeSeconds,
            Position = new System.Numerics.Vector3(pos.X, pos.Y, pos.Z),
            EyeHeightMeters = _player.Camera.Position.Y,
            YawRadians = _player.Yaw,
            PitchRadians = _player.Pitch,
            OnFloor = _player.IsOnFloor(),
            Health = _playerState.Health,
            Eve = _playerState.Eve,
            HasWrench = _playerState.HasWrench,
            HasPistol = _playerState.HasPistol,
            HasElectroBolt = _playerState.HasElectroBolt,
            ActiveWeapon = _playerState.ActiveWeapon,
            ActiveHand = _handProfile.ActiveHand,
            MovementLocked = _player.MovementDisabled,
            InputLocked = _player.InputLocked,
            ActiveCutscene = activeCutscene,
            ActiveHandAttachment = cs.ActiveHandAttachment?.AttachmentClassName,
            EnemiesAlive = _enemyManager.AliveCount,
            FiredScriptActions = _worldRuntime.FiredScriptActions,
            CurrentPrompt = _worldRuntime.CurrentPrompt,
            ActiveSubtitle = cs.ActiveSubtitle?.Text,
            CurrentObjective = cs.CurrentObjective?.Text
        };
    }

    public bool TryResolveTargetPosition(string label, out System.Numerics.Vector3 position, out bool isActive)
    {
        if (_enemyManager.TryGetActiveEnemyPosition(label, out var enemyPos))
        {
            position = new System.Numerics.Vector3(enemyPos.X, enemyPos.Y, enemyPos.Z);
            isActive = true;
            return true;
        }
        if (_worldRuntime.TryResolvePlaytestTarget(label, out var worldPos, out isActive))
        {
            position = new System.Numerics.Vector3(worldPos.X, worldPos.Y, worldPos.Z);
            return true;
        }
        position = System.Numerics.Vector3.Zero;
        isActive = false;
        return false;
    }

    public bool IsDoorOpen(string label) => _worldRuntime.IsDoorOpen(label);

    public bool IsDoorUnlocked(string label) => _worldRuntime.IsDoorUnlocked(label);

    public bool HasObservedEvent(string? eventType, string? target, string? contains)
    {
        if (string.Equals(eventType, "DoorOpen", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(target))
            return _worldRuntime.IsDoorOpen(target);
        if (string.Equals(eventType, "DoorUnlocked", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(target))
            return _worldRuntime.IsDoorUnlocked(target);

        foreach (var ev in _events)
        {
            if (!string.IsNullOrWhiteSpace(eventType) &&
                !ev.EventType.Equals(eventType, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(target) &&
                !ev.Target.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                !ev.Summary.Contains(target, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(contains) &&
                !ev.Summary.Contains(contains, StringComparison.OrdinalIgnoreCase) &&
                !ev.Target.Contains(contains, StringComparison.OrdinalIgnoreCase))
                continue;
            return true;
        }
        return false;
    }

    public void SetMoveCommand(System.Numerics.Vector3 worldHorizontalDir, bool jump, bool crouch)
    {
        if (worldHorizontalDir == System.Numerics.Vector3.Zero && !jump && !crouch)
            _player.ClearScriptedMoveInput();
        else
            _player.SetScriptedMoveInput(new Vector3(worldHorizontalDir.X, 0f, worldHorizontalDir.Z), jump, crouch);
    }

    public void SetLookAngles(float yawRadians, float pitchRadians) =>
        _player.SetLookAngles(yawRadians, pitchRadians);

    public void TriggerInteract() => _interact();

    public void TriggerPrimaryAttack()
    {
        if (_handProfile.ActiveHand != ActiveHandMode.Weapon && _playerState.HasAnyWeapon)
            _handProfile.ForceActiveHand(ActiveHandMode.Weapon);
        _primaryAttack();
    }

    public bool IsCastPlasmidPending => _player.ViewModel.IsEquippedElectroBoltCasting;
    public bool CanTriggerCastPlasmid => !IsCastPlasmidPending && _playerState.PlasmidCooldown <= 0f;

    public void TriggerCastPlasmid()
    {
        if (_handProfile.ActiveHand != ActiveHandMode.Plasmid && _playerState.HasAnyPlasmid)
            _handProfile.ForceActiveHand(ActiveHandMode.Plasmid);
        _castPlasmid();
    }

    public void TriggerSwapHand(ActiveHandMode? desiredHand)
    {
        if (desiredHand is { } mode)
            _handProfile.ForceActiveHand(mode);
        else
            _handProfile.PressSecondary();
    }

    public void TriggerSelectWeapon(ActiveWeaponKind weapon) => _selectWeapon(weapon);

    public void TriggerSkipCutscene() => _skipCutscene();

    public void InjectScriptEvent(string messageClass, string senderLabel, IReadOnlyDictionary<string, object?>? fields)
    {
        _events.Add(new ObservedEvent(messageClass, senderLabel, $"{messageClass} {senderLabel}"));
        _worldRuntime.ScriptRuntime.PublishMessage(messageClass, senderLabel, null, fields);
        _worldRuntime.ScriptRuntime.Advance(0);
    }

    private void OnWorldActionDispatched(WorldActionRequest req)
    {
        string target = "";
        foreach (string key in new[] { "DoorLabel", "TargetLabel", "ActorLabel", "Target", "Object", "MarkerLabel", "SpawnedAILabel", "AILabel", "Command", "HandAnimation", "AttachmentClass_Name", "ItemClass" })
        {
            if (req.Args.TryGetValue(key, out var val) && val is string s && !string.IsNullOrWhiteSpace(s))
            {
                target = s;
                break;
            }
        }
        string summary = string.Join(" ", req.Args.Where(kv => kv.Value is not null).Select(kv => $"{kv.Key}={kv.Value}"));
        _events.Add(new ObservedEvent(req.ActionClass, target, summary));
    }

    private void OnInventoryReceived(InventoryReceivedNotification note) =>
        _events.Add(new ObservedEvent("MessageReceivedInventory", note.ItemClassName, $"{note.ItemClassName} x{note.Amount}"));

    private void OnEnemyDied(string label, int actorRef, string pawnClass, string instigator) =>
        _events.Add(new ObservedEvent("MessagePawnDied", label, $"{label} {pawnClass} by {instigator}"));
}
