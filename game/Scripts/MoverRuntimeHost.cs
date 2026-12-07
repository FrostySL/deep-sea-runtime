using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Owns Godot-side mover visuals, AttachTag followers, collision RIDs, and mover script event bridging.
/// </summary>
internal sealed class MoverRuntimeHost
{
    private sealed class MoverVisual
    {
        public LevelMover Definition { get; }
        public List<(Node3D Node, System.Numerics.Vector3 ScaleUe, Vector3 InitialOffsetFromBase)> Nodes { get; } = new();
        public List<Node3D> AttachedFollowers { get; } = new();
        public List<string> AttachedMarkerKeys { get; } = new();
        public HashSet<Rid> BodyRids { get; } = new();
        public MoverVisual(LevelMover definition) => Definition = definition;
    }

    private readonly BsmLevelData _level;
    private readonly Node3D _runtimeRoot;
    private readonly Dictionary<int, List<Node3D>> _actorNodes;
    private readonly Dictionary<int, ArrayMesh> _sharedStaticMeshes;
    private readonly Dictionary<ulong, RaycastColliderMetadata> _dynamicColliderMetadata;
    private readonly Dictionary<string, Vector3> _liveMarkerPositions;

    private readonly Dictionary<int, MoverVisual> _moversByRef = new();
    private readonly Dictionary<Rid, int> _moverRefByBodyRid = new();
    private readonly Dictionary<int, MoverState> _lastMoverStates = new();

    private LevelScriptRuntime? _scriptRuntime;

    private readonly MoverControllerCore _controller;
    public int Count => _moversByRef.Count;

    public event Action<string, Vector3>? TagMoved;

    public MoverRuntimeHost(
        BsmLevelData level,
        IReadOnlyList<LevelMover> movers,
        Node3D runtimeRoot,
        Dictionary<int, List<Node3D>> actorNodes,
        Dictionary<int, ArrayMesh> sharedStaticMeshes,
        Dictionary<ulong, RaycastColliderMetadata> dynamicColliderMetadata,
        Dictionary<string, Vector3> liveMarkerPositions,
        Func<int, Node3D?> tryGetSetpieceRoot)
    {
        _level = level;
        _runtimeRoot = runtimeRoot;
        _actorNodes = actorNodes;
        _sharedStaticMeshes = sharedStaticMeshes;
        _dynamicColliderMetadata = dynamicColliderMetadata;
        _liveMarkerPositions = liveMarkerPositions;

        _controller = new MoverControllerCore(movers);
        BuildMovers(movers, tryGetSetpieceRoot);
    }

    public bool ContainsActor(int actorExportRef) => _moversByRef.ContainsKey(actorExportRef);

    public void BindScriptRuntime(LevelScriptRuntime scriptRuntime)
    {
        _scriptRuntime = scriptRuntime;
        _controller.MoverReachedKey += OnMoverReachedKey;
    }

    public bool HandleWorldAction(WorldActionRequest req)
    {
        bool handled = _controller.HandleWorldAction(req);
        if (handled)
            ObserveCommands();
        return handled;
    }

    public bool TryBump(Rid bodyRid)
    {
        if (_moverRefByBodyRid.TryGetValue(bodyRid, out int actorRef))
        {
            bool bumped = _controller.Bump(actorRef);
            if (bumped) ObserveCommands();
            return bumped;
        }
        return false;
    }

    public void Advance(float dt, Vector3 playerPos, Rid? playerFloorRid, Action<Vector3>? carryPlayer)
    {
        var movedMovers = _controller.Advance(dt);
        foreach (var ms in movedMovers)
        {
            if (!_moversByRef.TryGetValue(ms.ActorExportRef, out var mv)) continue;
            ApplyMoverPose(mv, ms);

            if (carryPlayer is not null && ms.FrameDeltaMeters != System.Numerics.Vector3.Zero)
            {
                bool standingOn = playerFloorRid is Rid fr && mv.BodyRids.Contains(fr);
                if (!standingOn)
                {
                    var mPos = ToGodot(ms.Position);
                    float horizDist = new Vector2(playerPos.X - mPos.X, playerPos.Z - mPos.Z).Length();
                    float dy = playerPos.Y - mPos.Y;
                    standingOn = horizDist < 3.2f && dy >= -1.2f && dy <= 3.0f;
                }
                if (standingOn)
                    carryPlayer(ToGodot(ms.FrameDeltaMeters));
            }
        }
    }

    public MoverControllerSnapshot CaptureSnapshot() => _controller.CaptureSnapshot();

    public void RestoreSnapshot(MoverControllerSnapshot snapshot)
    {
        _controller.RestoreSnapshot(snapshot);
        foreach (var (actorRef, mv) in _moversByRef)
            if (_controller.TryGetState(actorRef, out var ms))
                ApplyMoverPose(mv, ms);
    }

    private void BuildMovers(IReadOnlyList<LevelMover> movers, Func<int, Node3D?> tryGetSetpieceRoot)
    {
        var moversByTag = new Dictionary<string, MoverVisual>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in movers)
        {
            var mv = new MoverVisual(m);
            if (_actorNodes.TryGetValue(m.ActorExportRef, out var existingNodes))
            {
                foreach (var n in existingNodes)
                {
                    var b = n.Basis;
                    var scaleUe = new System.Numerics.Vector3(
                        MathF.Max(1e-3f, b.Column0.Length()),
                        MathF.Max(1e-3f, b.Column2.Length()),
                        MathF.Max(1e-3f, b.Column1.Length()));
                    mv.Nodes.Add((n, scaleUe, n.Position - ToGodot(m.BasePositionMeters)));
                    if (n is StaticBody3D sb)
                    {
                        var rid = sb.GetRid();
                        mv.BodyRids.Add(rid);
                        _moverRefByBodyRid[rid] = m.ActorExportRef;
                        _dynamicColliderMetadata.TryAdd(sb.GetInstanceId(),
                            new(m.Label, m.ClassName, m.ActorExportRef, null, 0, m.StaticMeshRef));
                    }
                }
            }
            else if (m.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(m.StaticMeshRef, out var mesh))
            {
                var (_, bx, by, bz) = UnrealCoords.ComputeActorTransform(
                    System.Numerics.Vector3.Zero, m.BaseRotation, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
                var basis = new Basis(ToGodot(bx), ToGodot(by), ToGodot(bz));
                if (MathF.Abs(basis.Determinant()) < 1e-6f) basis = Basis.Identity;
                var xform = new Transform3D(basis, ToGodot(m.BasePositionMeters));

                var mi = new MeshInstance3D { Name = $"Mover_{m.Label}", Mesh = mesh, Transform = xform };
                _runtimeRoot.AddChild(mi);
                mv.Nodes.Add((mi, System.Numerics.Vector3.One, Vector3.Zero));
                if (!_actorNodes.TryGetValue(m.ActorExportRef, out var list))
                    _actorNodes[m.ActorExportRef] = list = new List<Node3D>(2);
                list.Add(mi);
            }
            _moversByRef[m.ActorExportRef] = mv;
            if (_controller.TryGetState(m.ActorExportRef, out var initState))
                _lastMoverStates[m.ActorExportRef] = initState;

            if (!string.IsNullOrWhiteSpace(m.Tag)) moversByTag.TryAdd(m.Tag, mv);
            if (!string.IsNullOrWhiteSpace(m.Label)) moversByTag.TryAdd(m.Label, mv);
            if (!string.IsNullOrWhiteSpace(m.ActorName)) moversByTag.TryAdd(m.ActorName, mv);
        }

        // Track followers of the mover identified by their AttachTag.
        static void AttachFollowerNode(MoverVisual mv, Node3D node)
        {
            if (mv.Nodes.Any(entry => ReferenceEquals(entry.Node, node))) return;
            if (!mv.AttachedFollowers.Contains(node))
                mv.AttachedFollowers.Add(node);
        }

        foreach (var sk in _level.PlacedSkeletalInstances)
        {
            if (string.IsNullOrWhiteSpace(sk.AttachTag) || !moversByTag.TryGetValue(sk.AttachTag, out var mv)) continue;
            if (tryGetSetpieceRoot(sk.ActorExportRef) is { } spRoot)
                AttachFollowerNode(mv, spRoot);
            if (_actorNodes.TryGetValue(sk.ActorExportRef, out var nodes))
                foreach (var n in nodes) AttachFollowerNode(mv, n);
        }

        foreach (var inst in _level.Instances)
        {
            if (string.IsNullOrWhiteSpace(inst.AttachTag) || !moversByTag.TryGetValue(inst.AttachTag, out var mv)) continue;
            if (_actorNodes.TryGetValue(inst.ActorExportRef, out var nodes))
                foreach (var n in nodes) AttachFollowerNode(mv, n);
        }

        foreach (var (key, marker) in _level.MarkersByLabel)
        {
            if (string.IsNullOrWhiteSpace(marker.AttachTag) || !moversByTag.TryGetValue(marker.AttachTag, out var mv)) continue;
            if (!mv.AttachedMarkerKeys.Contains(key))
                mv.AttachedMarkerKeys.Add(key);
            if (_actorNodes.TryGetValue(marker.ActorExportRef, out var nodes))
                foreach (var n in nodes) AttachFollowerNode(mv, n);
        }
    }

    private void ObserveCommands()
    {
        if (_scriptRuntime is null) return;
        foreach (var (actorRef, previous) in _lastMoverStates.ToArray())
        {
            if (!_controller.TryGetState(actorRef, out var pose) || !pose.IsMoving ||
                pose.TargetKeyIndex == previous.TargetKeyIndex)
                continue;
            _lastMoverStates[actorRef] = pose;
            if (pose.TargetKeyIndex < previous.TargetKeyIndex)
                _scriptRuntime.PublishMessage("MessageMoverClosing", pose.Label, actorRef,
                    new Dictionary<string, object?> { ["KeyIndex"] = pose.TargetKeyIndex });
        }
    }

    private void OnMoverReachedKey(int actorRef, string label, int keyIndex)
    {
        if (_controller.TryGetState(actorRef, out var pose))
            _lastMoverStates[actorRef] = pose;
        if (_scriptRuntime is null) return;
        string msg = keyIndex == 0 ? "MessageMoverClosed" : "MessageMoverOpened";
        _scriptRuntime.PublishMessage(msg, label, actorRef, new Dictionary<string, object?> { ["KeyIndex"] = keyIndex });
        _scriptRuntime.PublishMessage("MessageMoverReachedKey", label, actorRef, new Dictionary<string, object?> { ["KeyIndex"] = keyIndex });
    }

    private void ApplyMoverPose(MoverVisual mv, MoverState state)
    {
        _lastMoverStates[state.ActorExportRef] = state;
        foreach (var (node, scaleUe, offsetFromBase) in mv.Nodes)
        {
            if (!GodotObject.IsInstanceValid(node)) continue;
            var (_, bx, by, bz) = UnrealCoords.ComputeActorTransform(
                System.Numerics.Vector3.Zero, state.Rotation, 1f, scaleUe, System.Numerics.Vector3.Zero);
            var basis = new Basis(ToGodot(bx), ToGodot(by), ToGodot(bz));
            if (MathF.Abs(basis.Determinant()) > 1e-6f)
                node.Basis = basis;
            node.Position = ToGodot(state.Position) + offsetFromBase;
        }

        if (state.FrameDeltaMeters != System.Numerics.Vector3.Zero)
        {
            var deltaG = ToGodot(state.FrameDeltaMeters);
            foreach (var follower in mv.AttachedFollowers)
                if (GodotObject.IsInstanceValid(follower))
                    follower.GlobalPosition += deltaG;
            foreach (string mkey in mv.AttachedMarkerKeys)
                if (_liveMarkerPositions.TryGetValue(mkey, out var mp))
                    _liveMarkerPositions[mkey] = mp + deltaG;
            if (!string.IsNullOrWhiteSpace(mv.Definition.Tag))
                TagMoved?.Invoke(mv.Definition.Tag, deltaG);
        }
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
