using System.Numerics;

namespace DeepSea.Core;

public enum EnemyArchetype { Splicer, Turret, SecurityBot, BigDaddy }
public enum EnemyBehaviorState { Patrol, Alert, Chase, Attack, Shocked, Dead }

public sealed record EnemyStepOutput(
    Vector3 NewPosition,
    float NewYawRadians,
    bool PerformedAttack,
    float AttackDamage,
    bool BecameAlert,
    bool DiedThisTick);

/// <summary>
/// Waypoint navigation graph constructed from a map's authored PathNode actors.
/// </summary>
public sealed class PathNodeNavGraph
{
    private readonly Vector3[] _nodes;
    private readonly List<int>[] _adj;

    public int NodeCount => _nodes.Length;

    public PathNodeNavGraph(IReadOnlyList<Vector3> nodes, float maxEdgeDistanceMeters = 10.5f, float maxStepHeightMeters = 2.6f)
    {
        _nodes = nodes.ToArray();
        _adj = new List<int>[_nodes.Length];
        for (int i = 0; i < _nodes.Length; i++)
            _adj[i] = new List<int>(6);

        float maxD2 = maxEdgeDistanceMeters * maxEdgeDistanceMeters;
        for (int i = 0; i < _nodes.Length; i++)
        {
            for (int j = i + 1; j < _nodes.Length; j++)
            {
                var diff = _nodes[i] - _nodes[j];
                if (MathF.Abs(diff.Y) > maxStepHeightMeters) continue;
                float d2 = diff.LengthSquared();
                if (d2 > 0.25f && d2 <= maxD2)
                {
                    _adj[i].Add(j);
                    _adj[j].Add(i);
                }
            }
        }
    }

    public Vector3 GetPosition(int index) => _nodes[index];

    public int FindNearestNode(Vector3 pos, float maxDistance = 24f)
    {
        int best = -1;
        float bestD2 = maxDistance * maxDistance;
        for (int i = 0; i < _nodes.Length; i++)
        {
            float d2 = Vector3.DistanceSquared(pos, _nodes[i]);
            if (d2 < bestD2) { bestD2 = d2; best = i; }
        }
        return best;
    }

    public int PickPatrolNeighbor(int currentNode, Random rng)
    {
        if ((uint)currentNode >= (uint)_adj.Length || _adj[currentNode].Count == 0)
            return currentNode;
        var list = _adj[currentNode];
        return list[rng.Next(list.Count)];
    }

    /// <summary>A* shortest path between two PathNode indices.</summary>
    public List<int> FindPath(int startIdx, int goalIdx, int maxExpanded = 160)
    {
        if (startIdx < 0 || goalIdx < 0 || startIdx >= _nodes.Length || goalIdx >= _nodes.Length)
            return new List<int>();
        if (startIdx == goalIdx) return new List<int> { startIdx };

        var open = new PriorityQueue<int, float>();
        var cameFrom = new Dictionary<int, int>();
        var gScore = new Dictionary<int, float> { [startIdx] = 0f };
        open.Enqueue(startIdx, Vector3.Distance(_nodes[startIdx], _nodes[goalIdx]));

        int expanded = 0;
        while (open.Count > 0 && expanded++ < maxExpanded)
        {
            int cur = open.Dequeue();
            if (cur == goalIdx)
            {
                var path = new List<int>();
                while (cameFrom.TryGetValue(cur, out int prev))
                {
                    path.Add(cur);
                    cur = prev;
                }
                path.Reverse();
                return path;
            }

            float curG = gScore[cur];
            foreach (int nb in _adj[cur])
            {
                float candG = curG + Vector3.Distance(_nodes[cur], _nodes[nb]);
                if (!gScore.TryGetValue(nb, out float oldG) || candG < oldG)
                {
                    cameFrom[nb] = cur;
                    gScore[nb] = candG;
                    open.Enqueue(nb, candG + Vector3.Distance(_nodes[nb], _nodes[goalIdx]));
                }
            }
        }
        return new List<int>();
    }
}

/// <summary>
/// Updates enemy movement, awareness, attacks and the effects of combat hits.
/// </summary>
public sealed class EnemyAiUnit
{
    public string Id { get; }
    public EnemyArchetype Archetype { get; }
    public Vector3 Position { get; private set; }
    public float YawRadians { get; private set; }
    public float Health { get; private set; }
    public float MaxHealth { get; }
    public EnemyBehaviorState State { get; private set; } = EnemyBehaviorState.Patrol;
    public float ShockRemaining { get; private set; }
    public bool IsShocked => ShockRemaining > 0f && State != EnemyBehaviorState.Dead;
    public bool IsDead => State == EnemyBehaviorState.Dead;
    public bool LootCollected { get; set; }
    public bool ScriptedLock { get; set; }
    public bool IsPassiveScriptedAi { get; set; }
    public bool HasScriptedMoveGoal => _scriptedGoal is not null;
    public string? ActiveGoalName => _scriptedGoal?.Name;

    public event Action<string, string?>? MovementGoalReached;

    private sealed record ScriptedMoveGoal(Vector3 Destination, bool ShouldRun, bool ShouldBeAggressive, string? Name);

    private readonly float _moveSpeed;
    private readonly float _attackRange;
    private readonly float _aggroRange;
    private readonly float _attackDamage;
    private readonly float _attackCooldownDuration;
    private bool _provoked;
    private float _attackCooldown;
    private float _repathTimer;
    private int _patrolNode = -1;
    private readonly Queue<Vector3> _waypoints = new();
    private readonly Random _rng;
    private ScriptedMoveGoal? _scriptedGoal;
    private PathNodeNavGraph? _scriptedPathGraph;
    private bool _scriptedPathBlocked;
    private const float ScriptedGoalArrivalRadius = 0.75f;

    public EnemyAiUnit(string id, EnemyArchetype archetype, Vector3 startPos, float startYaw, int seed = 1)
    {
        Id = id;
        Archetype = archetype;
        Position = startPos;
        YawRadians = startYaw;
        _rng = new Random(seed);

        switch (archetype)
        {
            case EnemyArchetype.Turret:
                MaxHealth = 95f; _moveSpeed = 0f; _attackRange = 18f; _aggroRange = 19f;
                _attackDamage = 7f; _attackCooldownDuration = 0.85f; _provoked = true;
                break;
            case EnemyArchetype.SecurityBot:
                MaxHealth = 80f; _moveSpeed = 4.2f; _attackRange = 14f; _aggroRange = 18f;
                _attackDamage = 6f; _attackCooldownDuration = 0.75f; _provoked = true;
                break;
            case EnemyArchetype.BigDaddy:
                MaxHealth = 380f; _moveSpeed = 3.1f; _attackRange = 2.8f; _aggroRange = 16f;
                _attackDamage = 24f; _attackCooldownDuration = 1.45f; _provoked = false; // Classic BioShock: Big Daddies are peaceful until provoked!
                break;
            default: // Splicer
                MaxHealth = 110f; _moveSpeed = 3.7f; _attackRange = 2.3f; _aggroRange = 15f;
                _attackDamage = 11f; _attackCooldownDuration = 1.15f; _provoked = true;
                break;
        }
        Health = MaxHealth;
    }

    public (float AppliedDamage, bool Killed, bool WasShockBonus) ApplyHit(float baseDamage, bool isShock, bool isWrench, float wrenchShockMultiplier = 4.0f, float shockDuration = 3.5f)
    {
        if (IsDead) return (0f, false, false);
        if (!IsPassiveScriptedAi) _provoked = true;
        bool wasShocked = IsShocked;
        bool bonus = isWrench && wasShocked;
        float dmg = bonus ? baseDamage * wrenchShockMultiplier : baseDamage;
        Health = MathF.Max(0f, Health - dmg);

        if (Health <= 0f)
        {
            State = EnemyBehaviorState.Dead;
            ShockRemaining = 0f;
            return (dmg, true, bonus);
        }

        if (isShock)
        {
            ShockRemaining = shockDuration;
            State = EnemyBehaviorState.Shocked;
        }
        else if (!IsPassiveScriptedAi && State == EnemyBehaviorState.Patrol)
        {
            State = EnemyBehaviorState.Chase;
        }

        return (dmg, false, bonus);
    }

    public void ForceDead()
    {
        Health = 0f;
        ShockRemaining = 0f;
        State = EnemyBehaviorState.Dead;
        LootCollected = true;
    }

    public void SnapFloorY(float y) => Position = new Vector3(Position.X, y, Position.Z);

    public void SetScriptedMoveGoal(Vector3 destination, bool shouldRun, bool shouldBeAggressive, string? goalName = null)
    {
        _scriptedGoal = new ScriptedMoveGoal(destination, shouldRun, shouldBeAggressive, goalName);
        ResetNavigation();
    }

    public void ClearScriptedMoveGoal()
    {
        if (_scriptedGoal is null) return;
        _scriptedGoal = null;
        ResetNavigation();
    }

    public RootMotionInstance? StartSequenceMotion(ActiveSequenceActor sequence, RootMotionTrack? track,
        PawnPhysicsChangeRequest? physics)
    {
        if (track is null || physics is { PhysicsDisabled: true, EnableRootMotionWhenPhysicsDisabled: false })
            return null;
        return new RootMotionInstance(Position, YawRadians, track, sequence.AnimationRate, sequence.Loop, sequence.HoldFinalPose);
    }

    public void Teleport(Vector3 position, float? yawRadians = null)
    {
        Position = position;
        if (yawRadians is float yaw) YawRadians = yaw;
        ResetNavigation();
    }

    public EnemyStepOutput Step(float dt, Vector3 playerPos, bool playerVisible, PathNodeNavGraph? nav)
    {
        if (ScriptedLock)
        {
            if (ShockRemaining > 0f) ShockRemaining = MathF.Max(0f, ShockRemaining - dt);
            return new EnemyStepOutput(Position, YawRadians, false, 0f, false, false);
        }

        if (IsDead) return new EnemyStepOutput(Position, YawRadians, false, 0f, false, false);

        if (_attackCooldown > 0f) _attackCooldown = MathF.Max(0f, _attackCooldown - dt);
        if (_repathTimer > 0f) _repathTimer = MathF.Max(0f, _repathTimer - dt);

        if (ShockRemaining > 0f)
        {
            ShockRemaining = MathF.Max(0f, ShockRemaining - dt);
            State = ShockRemaining > 0f
                ? EnemyBehaviorState.Shocked
                : (IsPassiveScriptedAi ? EnemyBehaviorState.Patrol : EnemyBehaviorState.Chase);
            return new EnemyStepOutput(Position, YawRadians, false, 0f, false, false);
        }

        // A shock can expire while the scripted lock still holds the behavior state.
        if (State == EnemyBehaviorState.Shocked)
            State = IsPassiveScriptedAi ? EnemyBehaviorState.Patrol : EnemyBehaviorState.Chase;

        float distToPlayer = Vector3.Distance(Position, playerPos);
        if (_scriptedGoal is { } goal)
            return StepScriptedMove(goal, dt, playerPos, !IsPassiveScriptedAi && playerVisible && distToPlayer <= _attackRange, nav);

        if (IsPassiveScriptedAi)
        {
            if (State != EnemyBehaviorState.Patrol)
                State = EnemyBehaviorState.Patrol;
            return new EnemyStepOutput(Position, YawRadians, false, 0f, false, false);
        }

        bool becameAlert = false;

        if (_provoked && playerVisible && distToPlayer <= _aggroRange)
        {
            if (State == EnemyBehaviorState.Patrol)
            {
                State = EnemyBehaviorState.Alert;
                becameAlert = true;
            }
            else
            {
                State = distToPlayer <= _attackRange ? EnemyBehaviorState.Attack : EnemyBehaviorState.Chase;
            }
        }
        else if (State is EnemyBehaviorState.Chase or EnemyBehaviorState.Attack && distToPlayer > _aggroRange * 1.65f)
        {
            State = EnemyBehaviorState.Patrol;
        }

        if (State is EnemyBehaviorState.Alert or EnemyBehaviorState.Attack && distToPlayer <= _attackRange && playerVisible)
            return AttackPlayer(playerPos, becameAlert);

        if (State is EnemyBehaviorState.Alert or EnemyBehaviorState.Chase && _moveSpeed > 0f)
        {
            State = EnemyBehaviorState.Chase;
            if (nav is not null && _repathTimer <= 0f && distToPlayer > 3.5f)
            {
                _repathTimer = 1.2f;
                int s = nav.FindNearestNode(Position, 16f);
                int g = nav.FindNearestNode(playerPos, 16f);
                _waypoints.Clear();
                if (s >= 0 && g >= 0 && s != g)
                {
                    foreach (int idx in nav.FindPath(s, g, 90).Take(8))
                        _waypoints.Enqueue(nav.GetPosition(idx));
                }
            }

            Vector3 target = _waypoints.Count > 0 ? _waypoints.Peek() : playerPos;
            MoveToward(target, dt);
            if (_waypoints.Count > 0 && HorizontalDist(Position, _waypoints.Peek()) < 1.1f)
                _waypoints.Dequeue();
        }
        else if (State == EnemyBehaviorState.Patrol && _moveSpeed > 0f && nav is not null && nav.NodeCount > 1)
        {
            if (_patrolNode < 0)
                _patrolNode = nav.FindNearestNode(Position, 18f);
            if (_patrolNode >= 0)
            {
                var wp = nav.GetPosition(_patrolNode);
                if (HorizontalDist(Position, wp) < 1.2f)
                    _patrolNode = nav.PickPatrolNeighbor(_patrolNode, _rng);
                MoveToward(nav.GetPosition(_patrolNode), dt * 0.45f);
            }
        }

        return new EnemyStepOutput(Position, YawRadians, false, 0f, becameAlert, false);
    }

    private EnemyStepOutput StepScriptedMove(ScriptedMoveGoal goal, float dt, Vector3 playerPos,
        bool playerInAttackRange, PathNodeNavGraph? nav)
    {
        bool aggressive = goal.ShouldBeAggressive && !IsPassiveScriptedAi;
        if (aggressive) _provoked = true;
        State = aggressive ? EnemyBehaviorState.Chase : EnemyBehaviorState.Patrol;

        const float arrivalRadiusSquared = ScriptedGoalArrivalRadius * ScriptedGoalArrivalRadius;
        if (Vector3.DistanceSquared(Position, goal.Destination) > arrivalRadiusSquared)
        {
            if (aggressive && playerInAttackRange)
                return AttackPlayer(playerPos);

            if (_scriptedPathGraph != nav)
            {
                _scriptedPathGraph = nav;
                _waypoints.Clear();
                var path = nav?.FindPath(nav.FindNearestNode(Position), nav.FindNearestNode(goal.Destination));
                _scriptedPathBlocked = path is { Count: 0 };
                if (nav is not null && path is not null)
                    foreach (int index in path)
                        _waypoints.Enqueue(nav.GetPosition(index));
            }

            if (!_scriptedPathBlocked)
                AdvanceScriptedMove(goal.Destination, _moveSpeed * (goal.ShouldRun ? 1.15f : 0.65f) * dt);
        }

        if (Vector3.DistanceSquared(Position, goal.Destination) <= arrivalRadiusSquared)
        {
            ClearScriptedMoveGoal();
            MovementGoalReached?.Invoke(Id, goal.Name);
        }
        return new EnemyStepOutput(Position, YawRadians, false, 0f, false, false);
    }

    private void AdvanceScriptedMove(Vector3 destination, float distanceLeft)
    {
        if (distanceLeft <= 0f) return;

        while (_waypoints.TryPeek(out Vector3 waypoint))
        {
            float distance = Vector3.Distance(Position, waypoint);
            if (distance > distanceLeft) break;
            FaceToward(waypoint);
            Position = _waypoints.Dequeue();
            distanceLeft -= distance;
        }

        Vector3 target = _waypoints.TryPeek(out Vector3 next) ? next : destination;
        Vector3 delta = target - Position;
        float remaining = delta.Length();
        if (remaining <= 0f) return;
        FaceToward(target);
        Position += delta * MathF.Min(1f, distanceLeft / remaining);
    }

    private void ResetNavigation()
    {
        _waypoints.Clear();
        _repathTimer = 0f;
        _patrolNode = -1;
        _scriptedPathGraph = null;
        _scriptedPathBlocked = false;
    }

    private EnemyStepOutput AttackPlayer(Vector3 playerPos, bool becameAlert = false)
    {
        FaceToward(playerPos);
        State = EnemyBehaviorState.Attack;
        bool attacked = _attackCooldown <= 0f;
        if (attacked) _attackCooldown = _attackCooldownDuration;
        return new EnemyStepOutput(Position, YawRadians, attacked, attacked ? _attackDamage : 0f, becameAlert, false);
    }

    private void MoveToward(Vector3 target, float dt)
    {
        var delta = target - Position;
        var flat = new Vector3(delta.X, 0f, delta.Z);
        float len = flat.Length();
        if (len < 0.05f) return;
        var dir = flat / len;
        float step = MathF.Min(len, _moveSpeed * dt);
        float dy = Math.Clamp(delta.Y, -step * 0.8f, step * 0.8f);
        Position += new Vector3(dir.X * step, dy, dir.Z * step);
        YawRadians = MathF.Atan2(-dir.X, -dir.Z);
    }

    private void FaceToward(Vector3 target)
    {
        var delta = target - Position;
        if (delta.X * delta.X + delta.Z * delta.Z > 1e-4f)
            YawRadians = MathF.Atan2(-delta.X, -delta.Z);
    }

    private static float HorizontalDist(Vector3 a, Vector3 b) =>
        MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
}
