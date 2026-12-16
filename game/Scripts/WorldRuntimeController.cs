using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Connects level scripts, cutscenes and saved state to the actors in a loaded scene.
/// </summary>
public sealed class WorldRuntimeController : IScriptWorldHost
{
    private readonly BsmLevelData _level;
    private readonly GodotLevelBuilder.BuiltLevel? _builtLevel;
    private readonly Dictionary<int, List<Node3D>> _actorNodes;
    private readonly ScriptedPropDynamics _propDynamics;
    private readonly Dictionary<int, ArrayMesh> _sharedStaticMeshes;
    private readonly Dictionary<int, ConcavePolygonShape3D> _sharedStaticShapes;
    private readonly Dictionary<int, ArrayMesh> _sharedSkeletalMeshes;
    private readonly GodotMaterialFactory _matFactory;
    private readonly AudioManager _audio;
    private readonly PlayerState _playerState;
    private readonly Action<string> _toast;
    private readonly Dictionary<int, string> _scriptLabelsByRef;
    private readonly Dictionary<ulong, RaycastColliderMetadata> _dynamicColliderMetadata = new();

    private readonly Node3D _runtimeRoot;
    private readonly Dictionary<int, DoorState> _doorsByRef = new();
    private readonly Dictionary<string, DoorState> _doorsByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DoorState> _doors = new();
    private readonly List<PickupState> _interactables;
    private readonly MoverRuntimeHost _movers;
    private readonly DestructiblePropRuntime _destructibles;
    private readonly AudioDiaryPlayback _diaries;
    private readonly PickupInteraction _pickupInteraction;
    private readonly SetpieceSceneBuilder _setpieceBuilder;
    private readonly AliveSetpieceSpawner _aliveSpawner;
    private readonly SetpiecePlayback _setpiecePlayback;
    private readonly List<SetpieceRigState> _setpieces = new();
    private readonly Dictionary<int, SetpieceRigState> _setpiecesByRef = new();
    private readonly Dictionary<string, List<SetpieceRigState>> _setpiecesByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly ActorNodeLookup _actors;
    private readonly SceneLocationLookup _locations;
    private readonly RootMotionTrackLookup _rootMotionTracks;
    private readonly AnimatedLightRuntime _animatedLights;
    private readonly Dictionary<long, (Light3D Node, int LightRef)> _effectLights = new();
    private readonly Dictionary<long, Node3D> _effectMeshes = new();
    private readonly Dictionary<long, Node3D> _effectBoneAnchors = new();
    private readonly Dictionary<Node3D, SpotLight3D> _cameraSpotlights = new();
    private readonly ScriptActionWaits _actionWaits;
    private readonly Predicate<WorldActionRequest> _isWaitingForAction;
    private readonly HashSet<int> _dispatchedWorldActions = new();
    private readonly HashSet<int> _triggerRefs = new();
    private readonly TriggerVolumeRuntime _triggerVolumes;
    private readonly List<(OmniLight3D Light, float Remaining)> _tempSparks = new();

    private readonly SoundZoneRuntime _soundZones;
    private readonly AmbientSoundRuntime _ambientSounds;
    private readonly ActorClassLookup _actorClasses;
    private readonly ForcedPlayerMoveInterpolator _forcedPlayerMove = new();
    private float _bobTime;
    private readonly RadioLogPlayback _radioLogs;
    private Vector3 _lastPlayerPos;
    private bool _playerOnFloor = true;
    private readonly List<MeshInstance3D> _highlightedMeshes = new();
    private ShaderMaterial? _highlightOutlineMat;

    private sealed class ProjectorSurfaceBinding
    {
        public MeshInstance3D Instance { get; }
        public int SurfaceSlot { get; }
        public ShaderMaterial Material { get; }
        public Vector3 SurfaceLocalCenter { get; }
        public Vector3 SurfaceLocalRight { get; }
        public bool OverrideActive { get; set; }

        public ProjectorSurfaceBinding(MeshInstance3D instance, int surfaceSlot, ShaderMaterial material)
        {
            Instance = instance;
            SurfaceSlot = surfaceSlot;
            Material = material;
            (SurfaceLocalCenter, SurfaceLocalRight) = ComputeSurfaceLocalFrame(instance, surfaceSlot);
        }

        private static (Vector3 Center, Vector3 Right) ComputeSurfaceLocalFrame(MeshInstance3D instance, int surfaceSlot)
        {
            Vector3 fallbackCenter = instance.GetAabb().GetCenter();
            if (instance.Mesh is null || surfaceSlot < 0 || surfaceSlot >= instance.Mesh.GetSurfaceCount())
                return (fallbackCenter, Vector3.Right);

            var arrays = instance.Mesh.SurfaceGetArrays(surfaceSlot);
            if (arrays.Count <= (int)Mesh.ArrayType.Vertex)
                return (fallbackCenter, Vector3.Right);

            var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (verts is null || verts.Length == 0)
                return (fallbackCenter, Vector3.Right);

            Vector3 min = verts[0];
            Vector3 max = verts[0];
            for (int i = 1; i < verts.Length; i++)
            {
                min = min.Min(verts[i]);
                max = max.Max(verts[i]);
            }
            Vector3 center = (min + max) * 0.5f;

            Vector3 localRight = Vector3.Right;
            if (arrays.Count > (int)Mesh.ArrayType.TexUV)
            {
                var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
                if (uvs is not null && uvs.Length == verts.Length)
                {
                    Vector3 leftSum = Vector3.Zero, rightSum = Vector3.Zero;
                    int leftCnt = 0, rightCnt = 0;
                    for (int i = 0; i < verts.Length; i++)
                    {
                        if (uvs[i].X <= 0.35f) { leftSum += verts[i]; leftCnt++; }
                        else if (uvs[i].X >= 0.65f) { rightSum += verts[i]; rightCnt++; }
                    }
                    if (leftCnt > 0 && rightCnt > 0)
                    {
                        Vector3 diff = (rightSum / rightCnt) - (leftSum / leftCnt);
                        if (diff.LengthSquared() > 1e-6f)
                            localRight = diff.Normalized();
                    }
                }
            }
            return (center, localRight);
        }
    }

    private readonly List<ProjectorSurfaceBinding> _projectorBindings = new();
    private string? _lastProjectorSlideKey;
    private readonly ClassDefaultsReader _classDefaults;
    private readonly Dictionary<(UnrealPackage Package, string OuterName), IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>>> _setpieceNotifyCache = new();
    private readonly Dictionary<int, List<(MeshInstance3D Instance, int SurfaceIndex, bool ForceTwoSided)>> _dynamicMaterialTargets = new();
    private readonly Dictionary<string, List<int>> _materialSequenceRefsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _materialSwitchRefsByKey = new(StringComparer.OrdinalIgnoreCase);

    public LevelScriptRuntime ScriptRuntime { get; }
    public DiagnosticEventRingBuffer DiagnosticsBuffer { get; } = new();
    public string ActiveSoundZone => _soundZones.ActiveLabel;
    public int ActiveAmbientSoundCount => _ambientSounds.ActiveVoiceCount;
    public IReadOnlyList<string> GetActiveAmbientSpecNames() => _ambientSounds.GetActiveSpecNames();
    public bool IsForcedPlayerMoveActive => _forcedPlayerMove.IsActive;
    public string? ActiveRadioLogSummary => _radioLogs.Summary;
    public PlayerInventoryDirector InventoryDirector { get; }
    public CutsceneDirector CutsceneDirector { get; }
    public SceneChoreographyDirector ChoreographyDirector { get; }
    public ActorStateDirector ActorStateDirector { get; }
    public VolumeStateDirector VolumeDirector { get; }
    public AtmosphereDirector AtmosphereDirector { get; }
    public SecurityCameraRig SecurityCameras { get; }
    public RadioLogAndViewTriggerDirector StoryDirector { get; }
    public RootMotionLibrary RootMotionLibrary { get; }
    public WorldEffectsDirector EffectsDirector { get; }
    public PackageEmitterPlayer PackageEmitters { get; }
    private readonly WeatherEffectRuntime _weatherEffects;
    public WorldEffectsRenderer EffectsRenderer { get; }
    public EffectsCatalog EffectsCatalog { get; }
    public LocalizationReader Localization { get; }
    public VehicleAttachmentDirector VehicleDirector { get; } = new();
    public MaterialRuntimeDirector MaterialDirector { get; } = new();
    public CameraFeedbackState LatestCameraFeedback { get; private set; } = new(System.Numerics.Vector3.Zero, 0f, 0f, false);
    public string CurrentPrompt { get; private set; } = "";
    public int FiredScriptActions { get; private set; }
    public int DoorCount => _doors.Count;
    public int AuthenticMeshDoorCount { get; private set; }
    public int AnimatedDoorCount { get; private set; }
    public int DoorAttachmentCount { get; private set; }
    public int SetpieceAttachmentCount { get; private set; }
    public int AliveSpawnCount => _aliveSpawner.SpawnCount;
    public int AnimatedSetpieceCount => _setpieces.Count;
    public int MoverCount => _movers.Count;
    public int InteractableCount => _interactables.Count;

    public event Action<string>? LevelChangeRequested;
    public event Action<string>? ScreenWaterEffectTriggered;
    public event Action<ActiveSequenceActor>? SequenceStarted;
    public event Action<ActiveSequenceActor>? SequenceStopped;
    public event Action<IReadOnlyList<int>, string?, bool>? ActorVisibilityChanged;
    public event Action<string, Vector3>? MoverTagMoved;
    public event Action<ForcedPlayerMoveRequest>? ForcedPlayerMoveRequested;
    public event Action<WorldActionRequest>? WorldActionDispatched;

    public WorldRuntimeController(
        BsmLevelData level,
        Node3D levelRoot,
        Dictionary<int, List<Node3D>> actorNodes,
        Dictionary<int, ArrayMesh> sharedStaticMeshes,
        Dictionary<int, ConcavePolygonShape3D> sharedStaticShapes,
        Dictionary<int, ArrayMesh> sharedSkeletalMeshes,
        GodotMaterialFactory matFactory,
        AudioManager audio,
        PlayerState playerState,
        string originalRoot,
        Action<string> toast,
        HandControlProfile? handProfile = null,
        CharacterBody3D? player = null,
        ConfigIniArchive? config = null,
        GodotLevelBuilder.BuiltLevel? builtLevel = null)
    {
        _level = level;
        _builtLevel = builtLevel;
        _actorNodes = actorNodes;
        _actors = new ActorNodeLookup(level.ActorsByLabel, actorNodes);
        _sharedStaticMeshes = sharedStaticMeshes;
        _sharedStaticShapes = sharedStaticShapes;
        _sharedSkeletalMeshes = sharedSkeletalMeshes;
        _matFactory = matFactory;
        _audio = audio;
        _soundZones = new SoundZoneRuntime(level.SoundZones, audio);
        _playerState = playerState;
        _toast = toast;
        _scriptLabelsByRef = level.ScriptGraph.Scripts.ToDictionary(s => s.ExportRef,
            s => string.IsNullOrWhiteSpace(s.Label) ? s.Name : s.Label);

        InventoryDirector = new PlayerInventoryDirector(playerState, handProfile);
        InventoryDirector.InventoryReceived += OnInventoryReceived;

        _destructibles = new DestructiblePropRuntime(level.Destructibles);

        var classDefaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        _classDefaults = classDefaults;

        string contentDir = Path.Combine(originalRoot, "Content");
        string lbfPath = Path.Combine(contentDir, "Localizedint.lbf");
        string mapStem = Path.GetFileNameWithoutExtension(level.MapPath);
        string localizedMap = Path.Combine(contentDir, "Maps", mapStem + "_int.bsm");
        Localization = new LocalizationReader(
            File.Exists(lbfPath) ? lbfPath : null,
            File.Exists(localizedMap) ? new[] { localizedMap } : null, config);
        RootMotionLibrary = HavokRootMotionReader.ReadFromPackage(level.Package);
        _rootMotionTracks = new RootMotionTrackLookup(RootMotionLibrary);
        CutsceneDirector = new CutsceneDirector(Localization, Directory.Exists(contentDir) ? contentDir : null,
            RootMotionLibrary.GetAnimationDuration, config);

        VolumeDirector = new VolumeStateDirector(level);
        foreach (var tz in level.TriggerZones)
            _triggerRefs.Add(tz.ActorExportRef);

        BspModel? bsp = null;
        try
        {
            var link = BspModelReader.ReadLevelLink(level.Package);
            bsp = BspModelReader.ReadBspModel(level.Package, link.ModelExportRef);
        }
        catch
        {
        }
        AtmosphereDirector = new AtmosphereDirector(level, bsp);

        ChoreographyDirector = new SceneChoreographyDirector();
        ChoreographyDirector.ReactiveActorSpawnRequested += OnReactiveActorSpawnRequested;
        ChoreographyDirector.PickupSpawnRequested += OnPickupSpawnRequested;
        ChoreographyDirector.ForcedPlayerMoveRequested += OnForcedPlayerMoveRequested;

        ActorStateDirector = new ActorStateDirector(level.Package);
        ActorStateDirector.VisibilityChanged += OnActorStateVisibilityChanged;
        ActorStateDirector.LightChanged += OnActorStateLightChanged;
        ActorStateDirector.CameraSpotlightChanged += OnCameraSpotlightChanged;
        ActorStateDirector.CollisionChanged += OnActorStateCollisionChanged;
        ActorStateDirector.CollisionChanged += ch => VolumeDirector.ApplyActorCollisionChange(ch);
        ActorStateDirector.PropertyChanged += OnActorStatePropertyChanged;

        var radioLogs = StoryTriggerAndLogReader.ReadRadioLogs(level.Package, classDefaults);
        var viewTriggers = StoryTriggerAndLogReader.ReadViewTriggers(level.Package, classDefaults);
        StoryDirector = new RadioLogAndViewTriggerDirector(radioLogs, viewTriggers);
        StoryDirector.ViewTriggerFired += OnViewTriggerFired;
        StoryDirector.SetHudHidden(ChoreographyDirector.IsHudHidden);
        ChoreographyDirector.HudDisplayStateChanged += StoryDirector.SetHudHidden;

        EffectsCatalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package, classDefaults);
        _actorClasses = new ActorClassLookup(level, EffectsCatalog);
        ChoreographyDirector.AiSpawnRequested += req =>
            _actorClasses.RegisterLabel(req.SpawnedAiLabel, req.AiTypeName, "ShockAI", "Pawn", "Actor");
        _audio.SetEffectsCatalog(EffectsCatalog);
        EffectsDirector = new WorldEffectsDirector(EffectsCatalog, OnSoundEffectRequested, level.EffectEmitters,
            _actorClasses.Resolve);
        _actionWaits = new ScriptActionWaits(CutsceneDirector, StoryDirector, EffectsDirector);
        CutsceneDirector.SequenceStarted += OnCutsceneSequenceStarted;
        CutsceneDirector.SequenceStopped += OnCutsceneSequenceStopped;
        PackageEmitters = new PackageEmitterPlayer(levelRoot);
        EffectsRenderer = new WorldEffectsRenderer(levelRoot, PackageEmitters, level.EffectEmitters);
        PackageEmitters.BuildPlacedEmitters(level, matFactory, sharedStaticMeshes);
        _weatherEffects = new WeatherEffectRuntime(levelRoot, level, matFactory);
        EffectsDirector.VisualEffectStarted += OnVisualEffectStarted;
        EffectsDirector.VisualEffectStopped += OnVisualEffectStopped;
        EffectsDirector.SoundEffectStopRequested += _audio.StopWorldSound;
        EffectsDirector.ScreenWaterEffectTriggered += tag => ScreenWaterEffectTriggered?.Invoke(tag);

        _runtimeRoot = new Node3D { Name = "InteractiveRuntime" };
        levelRoot.AddChild(_runtimeRoot);
        _ambientSounds = new AmbientSoundRuntime(level.AmbientSounds, EffectsCatalog, audio, _runtimeRoot);

        _locations = new SceneLocationLookup(
            level, _actors, FindDoorLocation, FindDoorLocation, FindSetpieceRootByRef, FindSetpieceRootByLabel);
        _animatedLights = new AnimatedLightRuntime(level, builtLevel);

        BuildDoors();
        _interactables = PickupSceneBuilder.BuildPlaced(level, _actorNodes, _dynamicColliderMetadata, _runtimeRoot);
        _setpieceBuilder = new SetpieceSceneBuilder(level, _matFactory, _runtimeRoot,
            _sharedStaticMeshes, _sharedSkeletalMeshes, RootMotionLibrary);
        SetpieceAttachmentCount = _setpieceBuilder.BuildPlaced(RegisterPlacedSetpiece);
        SecurityCameras = new(level, classDefaults, RootMotionLibrary, _runtimeRoot, _actorNodes, _matFactory);
        ActorStateDirector.VisionChanged += SecurityCameras.SetVision;
        _aliveSpawner = new AliveSetpieceSpawner(
            level, _matFactory, RootMotionLibrary, Localization, PackageEmitters,
            _sharedStaticMeshes, _sharedSkeletalMeshes, _sharedStaticShapes,
            _dynamicColliderMetadata, _interactables, _actors.AllocateDynamicRef,
            RegisterAliveNode, RegisterSetpieceState, AttachSpawnedLight, SetCollisionShapesDisabledRecursive);
        _aliveSpawner.Build(_setpieces);
        _animatedLights.Initialize(_actorNodes);
        MaterialDirector.MaterialSequenceFrameChanged += OnMaterialSequenceFrameChanged;
        MaterialDirector.MaterialSwitchChanged += OnMaterialSwitchChanged;
        MaterialDirector.SkinOverrideChanged += OnSkinOverrideChanged;
        MaterialDirector.ProjectorStateChanged += UpdateProjector35mmVisuals;
        InitializeDynamicMaterials();

        var movers = ScriptableMoverReader.Read(level.Package, classDefaults);
        _movers = new MoverRuntimeHost(
            level,
            movers,
            _runtimeRoot,
            _actorNodes,
            _sharedStaticMeshes,
            _dynamicColliderMetadata,
            _locations.OffsetMarker,
            actorRef => _setpiecesByRef.TryGetValue(actorRef, out var sp) ? sp.Root : null);
        _movers.TagMoved += (tag, delta) => MoverTagMoved?.Invoke(tag, delta);
        var propSurfaces = new ScriptedPropSurfaces(level, actorNodes, sharedStaticShapes, _runtimeRoot, _movers.ContainsActor);
        // Build the detached surfaces during load. Their collision layers become active
        // when the first scripted force requests them.
        if (level.PropForces.Count > 0 && level.PhysicalProps.Count > 0)
            propSurfaces.Prepare();
        _propDynamics = new ScriptedPropDynamics(level, actorNodes, player, propSurfaces);

        ScriptRuntime = LevelScriptRuntime.FromPackage(level.Package, this, level.MapName, classDefaults);
        _triggerVolumes = new TriggerVolumeRuntime(level.TriggerZones, ScriptRuntime);
        _radioLogs = new RadioLogPlayback(StoryDirector, EffectsDirector, CutsceneDirector, Localization);
        StoryDirector.RadioLogStarted += _radioLogs.Start;
        _diaries = new AudioDiaryPlayback(_audio, Localization, CutsceneDirector, ScriptRuntime);
        _pickupInteraction = new PickupInteraction(_interactables, _actorNodes, _audio, _diaries, _playerState,
            InventoryDirector, Localization, ScriptRuntime, ShowToast);
        _setpiecePlayback = new SetpiecePlayback(_setpieces, CutsceneDirector, ScriptRuntime,
            TryGetRootMotionTrack, _setpieceBuilder.TryEnableNativeClip, AdvanceSetpieceNativeRig);
        _isWaitingForAction = ScriptRuntime.IsWaitingForWorldAction;
        ScriptRuntime.MessagePublished += (time, messageClass, senderLabel, sourceRef) =>
            DiagnosticsBuffer.RecordWorldMessage(time, "Message", messageClass, senderLabel,
                sourceRef is int actorRef ? $"Source export {actorRef}" : "");
        _movers.BindScriptRuntime(ScriptRuntime);
    }

    internal void RecordToast(string message) =>
        DiagnosticsBuffer.RecordWorldMessage(ScriptRuntime.TimeSeconds, "Toast", "", "", message);

    private void ShowToast(string message)
    {
        RecordToast(message);
        _toast(message);
    }

    public RootMotionTrack? TryGetRootMotionTrack(string? clipName) => _rootMotionTracks.FindTrack(clipName);

    private void RegisterPlacedSetpiece(PlacedSkeletalInstance sk, SetpieceRigState state)
    {
        // Retain existing actor nodes for lookups and hide the static mesh replaced by the rig.
        if (_actorNodes.TryGetValue(sk.ActorExportRef, out var existing))
        {
            foreach (var n in existing)
                if (n is MeshInstance3D mi && GodotObject.IsInstanceValid(mi))
                    mi.Visible = false;
            existing.Add(state.Root);
        }
        else
        {
            _actorNodes[sk.ActorExportRef] = new List<Node3D> { state.Root };
        }

        if (!sk.Visible)
            SetCollisionShapesDisabledRecursive(state.Root, true);
        RegisterSetpieceState(state, sk.Label, sk.ActorName, sk.Tag);
    }

    private int RegisterAliveNode(string label, string effectClassName, Node3D root)
    {
        int actorRef = _actors.RegisterDynamicNode(label, root);
        _actorClasses.RegisterActor(actorRef, label, effectClassName);
        if (!string.Equals(effectClassName, label, StringComparison.OrdinalIgnoreCase))
            _actors.RegisterDynamicAlias(effectClassName, root, actorRef);
        return actorRef;
    }

    private void RegisterSetpieceState(SetpieceRigState state, params string?[] keys)
    {
        _setpieces.Add(state);
        if (state.ActorExportRef != 0)
            _setpiecesByRef[state.ActorExportRef] = state;
        _actorClasses.RegisterActor(state.ActorExportRef, state.Label, state.ClassName);
        foreach (string? key in keys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!_setpiecesByLabel.TryGetValue(key, out var list))
                _setpiecesByLabel[key] = list = new List<SetpieceRigState>(2);
            if (!list.Contains(state)) list.Add(state);
        }
    }

    private void OnForcedPlayerMoveRequested(ForcedPlayerMoveRequest req)
    {
        CancelForcedPlayerMove();
        if (_forcedPlayerMove.Begin(req))
        {
            if (req.ActionRef > 0) _actionWaits.RecordForcedMoveStarted(req.ActionRef);
            return;
        }
        ForcedPlayerMoveRequested?.Invoke(req);
        if (req.ActionRef > 0)
            _actionWaits.RecordForcedMoveCompleted(req.ActionRef);
    }

    public void CancelForcedPlayerMove()
    {
        if (_forcedPlayerMove.Cancel() is int actionRef && actionRef > 0)
            _actionWaits.RecordForcedMoveCompleted(actionRef);
    }

    private void OnCutsceneSequenceStarted(ActiveSequenceActor seq)
    {
        _actionWaits.RecordSequenceStarted(seq.SequenceId);
        if (!seq.IsFirstPersonHands)
        {
            DoorState? door = seq.ActorRef != 0
                ? _doorsByRef.GetValueOrDefault(seq.ActorRef)
                : _doorsByLabel.GetValueOrDefault(seq.ActorLabel);
            if (door?.TryStartScriptedSequence(seq) == true)
                return;

            var targets = new List<SetpieceRigState>();
            if (seq.ActorRef != 0 && _setpiecesByRef.TryGetValue(seq.ActorRef, out var byRef))
                targets.Add(byRef);
            if (targets.Count == 0 && !string.IsNullOrWhiteSpace(seq.ActorLabel) &&
                _setpiecesByLabel.TryGetValue(seq.ActorLabel, out var byLabel))
                targets.AddRange(byLabel);

            foreach (var sp in targets)
                _setpiecePlayback.StartSequence(sp, seq);
        }
        SequenceStarted?.Invoke(seq);
    }

    private void OnCutsceneSequenceStopped(ActiveSequenceActor seq)
    {
        DoorState? door = seq.ActorRef != 0
            ? _doorsByRef.GetValueOrDefault(seq.ActorRef)
            : _doorsByLabel.GetValueOrDefault(seq.ActorLabel);
        door?.ScriptedPlayback?.Stop(seq);
        _setpiecePlayback.StopSequence(seq);
        SequenceStopped?.Invoke(seq);
    }

    private void OnReactiveActorSpawnRequested(ReactiveActorSpawnRequest req)
    {
        string label = !string.IsNullOrWhiteSpace(req.ActorLabel) ? req.ActorLabel : req.ActorClassName;
        _actorClasses.RegisterLabel(label, req.ActorClassName, "ReactiveActor", "Actor");
        var (pos, yaw) = ResolveMarkerTransform(req.TargetActorLabel);

        string classLeaf = req.ActorClassName[(req.ActorClassName.LastIndexOf('.') + 1)..];
        if (_setpieceBuilder.TrySpawnNative(label, req.ActorClassName, classLeaf, pos, yaw,
                (name, node) => _actors.RegisterDynamicNode(name, node), RegisterSetpieceState) is { } spawnedNative)
        {
            _aliveSpawner.AttachForDynamic(spawnedNative);
            return;
        }

        var anchor = new Node3D
        {
            Name = $"Reactive_{label}",
            Position = pos,
            Rotation = new Vector3(0f, yaw, 0f)
        };
        _runtimeRoot.AddChild(anchor);
        _actors.RegisterDynamicNode(label, anchor);
        _locations.SetMarker(label, pos, yaw);

        // Only spawn authored package EffectEmitterTemplates for non-mesh reactive FX actors
        // (never synthesize generic white-dot particle clouds when a class is a static/mesh effect).
        var reactiveFx = new ActiveVisualEffect(
            _actors.AllocateDynamicRef(), label, 0, label, VisualEffectKind.Generic,
            AttachmentBone: null, AttachToSource: true, ElapsedSeconds: 0f)
        {
            SpecName = classLeaf,
            EffectClassName = req.ActorClassName
        };
        EffectsRenderer.OnEffectStarted(reactiveFx, pos, anchor);
    }

    private void OnPickupSpawnRequested(PickupSpawnRequest req)
    {
        var (pos, yaw) = ResolveMarkerTransform(req.TargetActorLabel);
        int dynRef = _actors.AllocateDynamicRef();
        var pickup = PickupSceneBuilder.BuildSpawned(req, dynRef, pos, yaw, _runtimeRoot);
        _interactables.Add(pickup);
        _actors.RegisterDynamicNode(pickup.Data.Label, pickup.Root, dynRef);
        _actorClasses.RegisterActor(dynRef, pickup.Data.Label, req.PickupClassName, "Pickup", "Actor");
    }

    public (Vector3 Position, float YawRadians) ResolveMarkerTransform(string? label, string? boneName = null)
    {
        if (!string.IsNullOrWhiteSpace(label) &&
            !string.IsNullOrWhiteSpace(boneName) &&
            !boneName.Equals("None", StringComparison.OrdinalIgnoreCase) &&
            ResolveNativeRigByLabel(label) is { } boneRig &&
            boneRig.TryGetBoneWorldTransform(boneName, out var boneXform))
        {
            float socketYaw = ExtractSocketForwardYaw(boneXform,
                GodotObject.IsInstanceValid(boneRig.Root) ? boneRig.Root.GlobalRotation.Y : 0f);
            return (boneXform.Origin, socketYaw);
        }
        return _locations.ResolveMarkerTransform(label, _lastPlayerPos);
    }

    private NativeRigPlayer? ResolveNativeRigByLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return null;
        string trimmed = label.Trim();
        if (_setpiecesByLabel.TryGetValue(trimmed, out var sps))
        {
            foreach (var sp in sps)
                if (sp.NativeRig is { } nr && GodotObject.IsInstanceValid(nr.Root))
                    return nr;
        }
        if (_level.ActorsByLabel.TryGetValue(trimmed, out var refs))
        {
            foreach (int r in refs)
                if (_setpiecesByRef.TryGetValue(r, out var sp) && sp.NativeRig is { } nr && GodotObject.IsInstanceValid(nr.Root))
                    return nr;
        }
        foreach (var sp in _setpieces)
        {
            if (sp.NativeRig is { } nr && GodotObject.IsInstanceValid(nr.Root) &&
                (string.Equals(sp.Label, trimmed, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(sp.ClassName, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                return nr;
            }
        }
        return null;
    }

    private Node3D? FindSetpieceRootByRef(int actorRef) =>
        _setpiecesByRef.TryGetValue(actorRef, out var sp) && GodotObject.IsInstanceValid(sp.Root) ? sp.Root : null;

    private Node3D? FindSetpieceRootByLabel(string label) =>
        _setpiecesByLabel.TryGetValue(label, out var sps)
            ? sps.FirstOrDefault(sp => GodotObject.IsInstanceValid(sp.Root))?.Root
            : null;

    private (Vector3 Position, Node3D Root)? FindDoorLocation(string label) =>
        _doorsByLabel.TryGetValue(label, out var door) ? (GetDoorWorldCenter(door), door.Root) : null;

    private (Vector3 Position, Node3D Root)? FindDoorLocation(int actorRef) =>
        _doorsByRef.TryGetValue(actorRef, out var door) ? (GetDoorWorldCenter(door), door.Root) : null;

    private void OnVisualEffectStarted(ActiveVisualEffect effect)
    {
        if (effect.Light is { } lightSpec)
        {
            SpawnEffectLight(effect, lightSpec);
            return;
        }

        if (effect.Mesh is { } meshSpec)
        {
            SpawnEffectMesh(effect, meshSpec);
            return;
        }

        Node3D? attachParent = null;
        Vector3? effectPos = null;
        if (effect.AttachToSource && !string.IsNullOrWhiteSpace(effect.AttachmentBone))
        {
            SetpieceRigState? targetRig = _setpieces.FirstOrDefault(sp =>
                (effect.ActorRef > 0 && sp.ActorExportRef == effect.ActorRef) ||
                (!string.IsNullOrWhiteSpace(effect.ActorLabel) &&
                 (string.Equals(sp.Label, effect.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(sp.ClassName, effect.ActorLabel, StringComparison.OrdinalIgnoreCase))));
            if (targetRig?.NativeRig is { } rig)
            {
                Node3D? resolvedAttach = rig.FindSocket(effect.AttachmentBone);
                if (resolvedAttach is null)
                {
                    var boneAnchor = new Node3D { Name = $"EffectAnchor_{effect.AttachmentBone}_{effect.InstanceId}" };
                    if (rig.AttachChildNodeToBone(effect.AttachmentBone, boneAnchor, System.Numerics.Vector3.Zero,
                            new UnrealRotator(0, 0, 0), $"EffectBoneHolder_{effect.AttachmentBone}_{effect.InstanceId}") is { } holder)
                    {
                        _effectBoneAnchors[effect.InstanceId] = holder;
                        resolvedAttach = boneAnchor;
                    }
                    else
                    {
                        boneAnchor.QueueFree();
                    }
                }
                if (resolvedAttach is not null)
                {
                    rig.SyncBoneAttachments();
                    attachParent = resolvedAttach;
                    effectPos = resolvedAttach.IsInsideTree() ? resolvedAttach.GlobalPosition : targetRig.Root.GlobalPosition;
                }
            }
        }

        if (attachParent is null)
        {
            Node3D? playerHead = effect.AttachToSource && _audio.IsInsideTree()
                ? _audio.GetViewport()?.GetCamera3D()
                : null;
            (effectPos, attachParent) = ResolveEffectLocation(effect.ActorRef, effect.ActorLabel, playerHead);
        }

        EffectsRenderer.OnEffectStarted(effect, effectPos ?? _lastPlayerPos + new Vector3(0f, 1.4f, 0f), attachParent);
    }

    private void OnVisualEffectStopped(ActiveVisualEffect effect)
    {
        if (_effectLights.Remove(effect.InstanceId, out var spawned))
        {
            _animatedLights.RemoveLight(spawned.LightRef);
            if (GodotObject.IsInstanceValid(spawned.Node))
                spawned.Node.QueueFree();
        }
        if (_effectMeshes.Remove(effect.InstanceId, out var spawnedMesh) &&
            GodotObject.IsInstanceValid(spawnedMesh))
        {
            spawnedMesh.QueueFree();
        }
        if (_effectBoneAnchors.Remove(effect.InstanceId, out var boneHolder) &&
            GodotObject.IsInstanceValid(boneHolder))
        {
            boneHolder.QueueFree();
        }
        EffectsRenderer.OnEffectStopped(effect);
    }

    private void AttachSpawnedLight(SetpieceRigState parent, AliveVisualSpawnBinding binding, string label)
    {
        var unrealColor = binding.SpawnedLightColor ?? new UnrealColor(255, 255, 255, 255);
        var lightColor = new Color(unrealColor.Rf, unrealColor.Gf, unrealColor.Bf);
        float brightness = Math.Max(0f, binding.SpawnedLightBrightness);
        // In UE2/BioShock, only LightEffect == LE_Spotlight (2) creates a spotlight; LE_None (0) is an omni light.
        bool isSpot = binding.SpawnedLightEffect == 2;
        bool enabled = binding.SpawnedLightType != 0 && brightness > 0.001f;
        var scaling = Ue2PbrMaterialRules.ComputeAttachedSpawnedLightScaling(
            isSpot, enabled, binding.AttachmentBone, binding.SpawnedLightType, binding.SpawnedLightRadius, brightness);
        float range = scaling.RangeMeters;
        float baseEnergy = (isSpot
            ? GodotLevelBuilder.SpotEnergy(brightness)
            : GodotLevelBuilder.OmniEnergy(brightness)) * scaling.EnergyScale;

        Light3D lightNode = isSpot
            ? new SpotLight3D
            {
                Name = $"SpawnedSpot_{label}",
                LightColor = lightColor,
                LightEnergy = enabled ? baseEnergy : 0f,
                SpotRange = range,
                SpotAngle = GodotLevelBuilder.SpotAngle(binding.SpawnedLightConeDegrees),
                SpotAttenuation = GodotLevelBuilder.SpotAttenuation(range),
                Basis = Basis.FromEuler(new Vector3(0f, -MathF.PI * 0.5f, 0f)),
                Visible = enabled
            }
            : new OmniLight3D
            {
                Name = $"SpawnedOmni_{label}",
                LightColor = lightColor,
                LightEnergy = enabled ? baseEnergy : 0f,
                OmniRange = range,
                OmniAttenuation = scaling.AttenuationOverride ?? GodotLevelBuilder.OmniAttenuation(range),
                LightVolumetricFogEnergy = !string.IsNullOrWhiteSpace(binding.AttachmentBone) ? 0f : 1f,
                ShadowEnabled = scaling.EnableShadows,
                OmniShadowMode = OmniLight3D.ShadowMode.Cube,
                ShadowBias = 0.03f,
                ShadowNormalBias = 0.85f,
                ShadowBlur = 1.4f,
                Visible = enabled
            };

        AliveSetpieceSpawner.AttachAliveChildNode(parent, binding, lightNode, $"AliveLight_{label}", label);
        parent.NativeRig?.SyncBoneAttachments();

        int lightRef = RegisterAliveNode(label, binding.EffectClassName, lightNode);
        var levelLight = new LevelLight(
            lightRef, label, isSpot ? LevelLightKind.Spot : LevelLightKind.Omni,
            System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ,
            unrealColor, brightness, range, binding.SpawnedLightConeDegrees, CastShadows: scaling.EnableShadows)
        {
            LightType = binding.SpawnedLightType,
            LightPeriod = binding.SpawnedLightPeriod,
            LightPhase = 0,
            PaletteTextureRef = binding.SpawnedLightPaletteRef
        };

        int dot = binding.EffectClassName.LastIndexOf('.');
        string? classLeaf = dot >= 0 && dot + 1 < binding.EffectClassName.Length
            ? binding.EffectClassName[(dot + 1)..]
            : null;
        _animatedLights.RegisterDynamicLight(
            lightRef, levelLight, lightNode, isSpot, baseEnergy, lightColor,
            binding.SpawnedLightPaletteRef, null, scaling.EnergyScale, _bobTime,
            label, binding.SpawnedLabel, binding.EffectClassName, classLeaf);
    }

    private void SpawnEffectMesh(ActiveVisualEffect effect, VisualEffectMeshBinding spec)
    {
        if (spec.StaticMeshRef <= 0 || !_sharedStaticMeshes.TryGetValue(spec.StaticMeshRef, out var arrayMesh) ||
            arrayMesh.GetSurfaceCount() == 0)
            return;

        string label = !string.IsNullOrWhiteSpace(spec.SpawnedLabel) ? spec.SpawnedLabel : (effect.EffectClassName ?? effect.Tag);
        var meshNode = new MeshInstance3D
        {
            Name = $"EffectMesh_{label}_{effect.InstanceId}",
            Mesh = arrayMesh,
            Scale = new Vector3(
                spec.DrawScale * spec.DrawScale3D.X,
                spec.DrawScale * spec.DrawScale3D.Y,
                spec.DrawScale * spec.DrawScale3D.Z),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };

        Node3D trackedNode = meshNode;
        bool attached = false;
        if (effect.AttachToSource && !string.IsNullOrWhiteSpace(effect.AttachmentBone))
        {
            SetpieceRigState? targetRig = _setpieces.FirstOrDefault(sp =>
                (effect.ActorRef > 0 && sp.ActorExportRef == effect.ActorRef) ||
                (!string.IsNullOrWhiteSpace(effect.ActorLabel) &&
                 (string.Equals(sp.Label, effect.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(sp.ClassName, effect.ActorLabel, StringComparison.OrdinalIgnoreCase))));
            if (targetRig?.NativeRig is { } rig &&
                rig.AttachChildNodeToBone(effect.AttachmentBone, meshNode, System.Numerics.Vector3.Zero,
                    new UnrealRotator(0, 0, 0), $"EffectMeshHolder_{label}_{effect.InstanceId}", label) is { } holder)
            {
                rig.SyncBoneAttachments();
                trackedNode = holder;
                attached = true;
            }
        }

        if (!attached)
        {
            Node3D? playerHead = effect.AttachToSource && _audio.IsInsideTree()
                ? _audio.GetViewport()?.GetCamera3D()
                : null;
            var (pos, parent) = ResolveEffectLocation(effect.ActorRef, effect.ActorLabel, playerHead);
            if (effect.AttachToSource && parent is not null && GodotObject.IsInstanceValid(parent))
            {
                parent.AddChild(meshNode);
            }
            else
            {
                meshNode.Position = pos ?? _lastPlayerPos + new Vector3(0f, 1.4f, 0f);
                _runtimeRoot.AddChild(meshNode);
            }
        }

        _effectMeshes[effect.InstanceId] = trackedNode;
    }

    private void SpawnEffectLight(ActiveVisualEffect effect, VisualEffectLightBinding spec)
    {
        var lightColor = new Color(spec.Color.Rf, spec.Color.Gf, spec.Color.Bf);
        float brightness = Math.Max(0f, spec.Brightness);
        bool isSpot = spec.LightEffect == 2;
        bool enabled = spec.LightType != 0 && brightness > 0.001f;
        var scaling = Ue2PbrMaterialRules.ComputeEffectLightScaling(isSpot, spec.RadiusMeters);
        float range = scaling.RangeMeters;
        float baseEnergy = (isSpot
            ? GodotLevelBuilder.SpotEnergy(brightness)
            : GodotLevelBuilder.OmniEnergy(brightness)) * scaling.EnergyScale;
        string label = !string.IsNullOrWhiteSpace(spec.SpawnedLabel) ? spec.SpawnedLabel : (effect.EffectClassName ?? effect.Tag);

        Light3D lightNode = isSpot
            ? new SpotLight3D
            {
                Name = $"EffectSpot_{label}_{effect.InstanceId}",
                LightColor = lightColor,
                LightEnergy = enabled ? baseEnergy : 0f,
                SpotRange = range,
                SpotAngle = GodotLevelBuilder.SpotAngle(spec.ConeDegrees),
                SpotAttenuation = scaling.AttenuationOverride ?? GodotLevelBuilder.SpotAttenuation(range),
                SpotAngleAttenuation = scaling.SpotAngleAttenuationOverride ?? 1.0f,
                LightVolumetricFogEnergy = scaling.VolumetricFogEnergy,
                ShadowEnabled = scaling.EnableShadows,
                ShadowBias = 0.05f,
                ShadowNormalBias = 1.25f,
                ShadowBlur = 1.6f,
                Basis = Basis.FromEuler(new Vector3(0f, -MathF.PI * 0.5f, 0f)),
                Visible = enabled
            }
            : new OmniLight3D
            {
                Name = $"EffectOmni_{label}_{effect.InstanceId}",
                LightColor = lightColor,
                LightEnergy = enabled ? baseEnergy : 0f,
                OmniRange = range,
                OmniAttenuation = GodotLevelBuilder.OmniAttenuation(range),
                Visible = enabled
            };

        bool attached = false;
        if (effect.AttachToSource && !string.IsNullOrWhiteSpace(effect.AttachmentBone))
        {
            SetpieceRigState? targetRig = _setpieces.FirstOrDefault(sp =>
                (effect.ActorRef > 0 && sp.ActorExportRef == effect.ActorRef) ||
                (!string.IsNullOrWhiteSpace(effect.ActorLabel) &&
                 (string.Equals(sp.Label, effect.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(sp.ClassName, effect.ActorLabel, StringComparison.OrdinalIgnoreCase))));
            if (targetRig?.NativeRig is { } rig &&
                rig.AttachChildNodeToBone(effect.AttachmentBone, lightNode, System.Numerics.Vector3.Zero,
                    new UnrealRotator(0, 0, 0), $"EffectLight_{label}_{effect.InstanceId}", label) is { } lightHolder)
            {
                _effectBoneAnchors[effect.InstanceId] = lightHolder;
                rig.SyncBoneAttachments();
                attached = true;
            }
        }

        if (!attached)
        {
            Node3D? playerHead = effect.AttachToSource && _audio.IsInsideTree()
                ? _audio.GetViewport()?.GetCamera3D()
                : null;
            var (pos, parent) = ResolveEffectLocation(effect.ActorRef, effect.ActorLabel, playerHead);
            if (effect.AttachToSource && parent is not null && GodotObject.IsInstanceValid(parent))
            {
                parent.AddChild(lightNode);
            }
            else
            {
                lightNode.Position = pos ?? _lastPlayerPos + new Vector3(0f, 1.4f, 0f);
                _runtimeRoot.AddChild(lightNode);
            }
        }

        int lightRef = _actors.RegisterDynamicNode(label, lightNode);
        var levelLight = new LevelLight(
            lightRef, label, isSpot ? LevelLightKind.Spot : LevelLightKind.Omni,
            System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ,
            spec.Color, brightness, range, spec.ConeDegrees, CastShadows: scaling.EnableShadows)
        {
            LightType = spec.LightType,
            LightPeriod = spec.LightPeriod,
            LightPhase = 0,
            PaletteTextureRef = spec.PaletteTextureRef
        };
        _animatedLights.RegisterDynamicLight(
            lightRef, levelLight, lightNode, isSpot, baseEnergy, lightColor,
            spec.PaletteTextureRef, spec.PaletteTextureReference, scaling.EnergyScale, _bobTime,
            label, effect.Tag);
        _effectLights[effect.InstanceId] = (lightNode, lightRef);
    }

    private void ResetLightsToInitial()
    {
        foreach (var (_, (node, lightRef)) in _effectLights)
        {
            _animatedLights.RemoveLight(lightRef);
            if (GodotObject.IsInstanceValid(node))
                node.QueueFree();
        }
        _effectLights.Clear();
        foreach (var (_, node) in _effectMeshes)
        {
            if (GodotObject.IsInstanceValid(node))
                node.QueueFree();
        }
        _effectMeshes.Clear();
        foreach (var (_, anchor) in _effectBoneAnchors)
        {
            if (GodotObject.IsInstanceValid(anchor))
                anchor.QueueFree();
        }
        _effectBoneAnchors.Clear();
        _animatedLights.ResetToInitial();
    }

    private Task OnSoundEffectRequested(SoundEffectRequest req, EffectPlaybackStart? start)
    {
        Vector3? LocateSource() => ResolveEffectLocation(req.ActorRef, req.ActorLabel,
            _audio.GetViewport().GetCamera3D(), resolveMarkerByRef: true).Position;
        var callbacks = _radioLogs.BindSoundCallbacks(() => EffectsDirector.CompleteSoundEffect(req.RequestId));
        bool started = _audio.TryPlayWorldSound(req, LocateSource, start, callbacks.Complete, out var playback,
            callbacks.Prepared, callbacks.Started);
        if (!started)
            EffectsDirector.CompleteSoundEffect(req.RequestId);
        return playback;
    }

    private (Vector3? Position, Node3D? Parent) ResolveEffectLocation(int actorRef, string actorLabel,
        Node3D? playerHead = null, bool resolveMarkerByRef = false) =>
        _locations.ResolveEffectLocation(actorRef, actorLabel, _lastPlayerPos, playerHead, resolveMarkerByRef);

    public void TriggerLevelIntro(bool silentToast = false)
    {
        ScriptRuntime.PublishMessage("MessageLevelStarted", _level.MapName, 0);
        ScriptRuntime.Advance(0);
        if (!silentToast)
            ShowToast($"Triggered MessageLevelStarted on {_level.MapName} ({FiredScriptActions} actions)");
    }

    public bool TryBumpMover(Rid bodyRid) => _movers.TryBump(bodyRid);

    private void BuildDoors()
    {
        var builder = new DoorSceneBuilder(_level, _matFactory, _sharedStaticMeshes, _sharedSkeletalMeshes);
        foreach (var d in _level.Doors)
        {
            var door = builder.Build(d, _runtimeRoot);
            if (door.HasAuthenticMesh) AuthenticMeshDoorCount++;
            if (door.IsAnimated) AnimatedDoorCount++;
            DoorAttachmentCount += door.AttachmentCount;
            _doors.Add(door.State);
            _level.SkeletalMeshes.TryGetValue(d.SkeletalMeshRef, out var diagnosticMesh);
            int doorMaterialRef = diagnosticMesh?.Sections.FirstOrDefault()?.MaterialRef ?? 0;
            _dynamicColliderMetadata.Add(door.Body.GetInstanceId(),
                new(d.Label, d.ClassName, d.ActorExportRef, diagnosticMesh?.Name, doorMaterialRef, d.StaticMeshRef));
            _doorsByRef[d.ActorExportRef] = door.State;
            _doorsByLabel[d.Label] = door.State;
            _doorsByLabel[d.ActorName] = door.State;
        }
    }

    public void Update(
        float dt,
        Vector3 playerPos,
        Vector3 camPos,
        Vector3 camForward,
        Action<Vector3>? carryPlayer = null,
        Rid? playerFloorRid = null,
        bool playerOnFloor = true,
        Vector3? playerCollisionCenter = null,
        Action<Vector3, float, float, bool>? carryVehicleSocket = null,
        float playerYaw = 0f,
        float playerPitch = 0f,
        float playerStandingHeight = 1.8f,
        float playerCurrentHeight = 1.8f,
        Action<Vector3, float, float>? applyForcedMove = null)
    {
        _lastPlayerPos = playerPos;
        _playerOnFloor = playerOnFloor;
        _bobTime += dt;
        _radioLogs.ApplyPendingRestore();
        ScriptRuntime.Advance(dt);
        CutsceneDirector.Update(dt);
        MaterialDirector.Update(dt);
        UpdateProjector35mmVisuals();
        AtmosphereDirector.Update(dt, ToNumerics(camPos));
        LatestCameraFeedback = EffectsDirector.Update(dt, _isWaitingForAction);

        _radioLogs.Advance(dt);

        // Evaluate placed InPlayerViewTriggers against the live camera frustum.
        StoryDirector.UpdateViewTriggers(
            dt,
            new System.Numerics.Vector3(camPos.X, camPos.Y, camPos.Z),
            new System.Numerics.Vector3(camForward.X, camForward.Y, camForward.Z));

        _animatedLights.Update(dt, _bobTime);

        _setpiecePlayback.Advance(dt, playerPos);

        // Update particle/visual effects after setpiece root motion & bone sockets advance
        // so socket-followed world emitters track moving vehicles with zero frame lag.
        EffectsRenderer.Update(dt, camPos);
        _weatherEffects.Update(dt, camPos, AtmosphereDirector.ActiveZoneNumber, AtmosphereDirector.FogColor);

        _movers.Advance(dt, playerPos, playerFloorRid,
            VehicleDirector.IsAttachedToVehicle || _forcedPlayerMove.IsActive ? null : carryPlayer);

        if (_forcedPlayerMove.IsActive && _forcedPlayerMove.ActiveRequest is { } moveReq)
        {
            var (targetPos, targetYaw) = ResolveMarkerTransform(moveReq.MarkerLabel, moveReq.MarkerBoneName);
            bool hasBone = !string.IsNullOrWhiteSpace(moveReq.MarkerBoneName) &&
                           !moveReq.MarkerBoneName.Equals("None", StringComparison.OrdinalIgnoreCase);
            bool isFreeMarker = !hasBone &&
                _level.MarkersByLabel.TryGetValue(moveReq.MarkerLabel, out var marker) &&
                marker.ClassName.Equals("Marker", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(marker.AttachTag);
            if (hasBone || isFreeMarker)
                targetPos.Y -= (hasBone ? playerStandingHeight : playerCurrentHeight) * 0.5f;

            bool completed = _forcedPlayerMove.Step(
                dt,
                ToNumerics(playerPos), playerYaw, playerPitch,
                ToNumerics(targetPos), targetYaw, 0f,
                out var nextPos, out float nextYaw, out float nextPitch);
            Vector3 godotNext = ToGodot(nextPos);
            applyForcedMove?.Invoke(godotNext, nextYaw, nextPitch);
            playerPos = godotNext;
            _lastPlayerPos = godotNext;
            if (completed && moveReq.ActionRef > 0)
                _actionWaits.RecordForcedMoveCompleted(moveReq.ActionRef);
        }

        if (VehicleDirector.IsAttachedToVehicle && !_forcedPlayerMove.IsActive &&
            ResolveNativeRigByLabel(VehicleDirector.TargetActorLabel) is { } vehicleRig &&
            vehicleRig.TryGetBoneWorldTransform(VehicleDirector.MarkerBoneName ?? "PlayerSocket", out var socketXform))
        {
            var socketPos = socketXform.Origin;
            float socketYaw = ExtractSocketForwardYaw(socketXform,
                GodotObject.IsInstanceValid(vehicleRig.Root) ? vehicleRig.Root.GlobalRotation.Y : 0f);
            bool snap = VehicleDirector.HasPendingTeleportSnap;
            if (VehicleDirector.ComputeStepCarry(ToNumerics(playerPos), ToNumerics(socketPos), socketYaw, out _, out _, out float yawDelta))
                carryVehicleSocket?.Invoke(socketPos, socketYaw, yawDelta, snap);
        }

        foreach (var door in _doors)
            if (door.Advance(dt) is { } sequence)
                CutsceneDirector.CompleteSequence(sequence);

        foreach (var item in _interactables)
        {
            if (item.Collected || item.HasOriginalMesh || item.Data.Kind is InteractableKind.Switch or InteractableKind.VendingOrStation)
                continue;
            item.Root.Rotation = new Vector3(0f, _bobTime * 1.2f, 0f);
        }

        for (int i = _tempSparks.Count - 1; i >= 0; i--)
        {
            var (lt, rem) = _tempSparks[i];
            rem -= dt;
            if (rem <= 0f)
            {
                lt.QueueFree();
                _tempSparks.RemoveAt(i);
            }
            else
            {
                lt.LightEnergy = rem * 18f;
                _tempSparks[i] = (lt, rem);
            }
        }

        _triggerVolumes.Update(ToNumerics(playerPos),
            playerCollisionCenter is Vector3 center ? ToNumerics(center) : null,
            VolumeDirector.IsTriggerDisabled);
        _soundZones.Update(playerPos, playerCollisionCenter);
        _ambientSounds.Update(dt, camPos);
        UpdateCrosshairPrompt(camPos, camForward);
    }

    public bool TryQueryWaterAt(Vector3 playerPos, out float surfaceY) =>
        VolumeDirector.TryQueryWaterAt(ToNumerics(playerPos), out surfaceY);

    public float QueryDamagePerSecondAt(Vector3 playerPos) =>
        VolumeDirector.QueryDamagePerSecondAt(ToNumerics(playerPos));

    public bool IsCameraInDenseUnderwaterZone =>
        AtmosphereDirector.DistanceFogEnabled &&
        float.IsFinite(AtmosphereDirector.FogEndMeters) &&
        AtmosphereDirector.FogEndMeters > 0f &&
        AtmosphereDirector.FogEndMeters <= 30f &&
        AtmosphereDirector.MaxFogContribution >= 0.85f &&
        string.IsNullOrWhiteSpace(AtmosphereDirector.ActiveReverbName);

    public void ApplyCurrentAtmosphere()
    {
        if (_builtLevel is null || AtmosphereDirector.ActiveZone is null)
            return;

        var amb = new UnrealColor(
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.AmbientColor.X * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.AmbientColor.Y * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.AmbientColor.Z * 255f), 0f, 255f),
            255);
        var fog = new UnrealColor(
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.FogColor.X * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.FogColor.Y * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(AtmosphereDirector.FogColor.Z * 255f), 0f, 255f),
            255);
        bool isOutdoorZone = string.IsNullOrWhiteSpace(AtmosphereDirector.ActiveReverbName);
        bool suppressOutdoorAmbient = VehicleDirector.IsAttachedToVehicle && MaterialDirector.IsProjectorLampOn;
        _builtLevel.ApplyAtmosphere(
            amb,
            fog,
            AtmosphereDirector.DistanceFogEnabled,
            AtmosphereDirector.FogStartMeters,
            AtmosphereDirector.FogEndMeters,
            AtmosphereDirector.MaxFogContribution,
            isOutdoorZone,
            AtmosphereDirector.AmbientEnergyScale,
            suppressOutdoorAmbient);

        _animatedLights.ApplyDirectionalZoneVisibility(AtmosphereDirector.ActiveZoneNumber);
    }

    public void OnPlayerFootstep(
        ulong? floorColliderId,
        Vector3 playerPos,
        bool isInWater,
        float waterSurfaceY,
        float currentWetness)
    {
        string? surfaceType = floorColliderId is ulong id ? _builtLevel?.GetColliderSurfaceType(id) : null;
        bool inFluidVolume = TryQueryWaterAt(playerPos, out float queriedSurfaceY);
        bool isInFluid = isInWater || inFluidVolume;
        float waterDepthMeters = isInWater
            ? MathF.Max(0f, waterSurfaceY - playerPos.Y)
            : (inFluidVolume ? MathF.Max(0f, queriedSurfaceY - playerPos.Y) : 0f);
        bool isWetSurface = currentWetness > 0.12f || isInFluid;
        _audio.PlaySurfaceFootstep(surfaceType, isWetSurface, waterDepthMeters);
    }

    public void UpdateAcoustics(
        float dt,
        PhysicsDirectSpaceState3D? spaceState,
        Vector3 listenerEyePos,
        bool isEyeSubmerged)
    {
        _ = listenerEyePos;
        Func<Vector3, Vector3, float>? occlusionProbe = null;
        if (spaceState is not null)
        {
            const uint mask = ScriptedPropSurfaces.WorldLayer | ScriptedPropSurfaces.BlockingVolumeLayer;
            occlusionProbe = (listenerPos, sourcePos) =>
            {
                Vector3 delta = sourcePos - listenerPos;
                float dist = delta.Length();
                if (!float.IsFinite(dist) || dist <= 0.65f)
                    return 0f;

                Vector3 dir = delta / dist;
                var horiz = new Vector3(dir.X, 0f, dir.Z);
                Vector3 lateral = horiz.LengthSquared() > 1e-6f
                    ? new Vector3(-horiz.Z, 0f, horiz.X).Normalized() * 0.30f
                    : Vector3.Right * 0.30f;

                int hits = 0;
                for (int s = -1; s <= 1; s++)
                {
                    Vector3 origin = listenerPos + lateral * s;
                    float rayLen = (sourcePos - origin).Length();
                    if (!float.IsFinite(rayLen) || rayLen <= 0.65f)
                        continue;

                    var query = PhysicsRayQueryParameters3D.Create(origin, sourcePos, mask);
                    var hit = spaceState.IntersectRay(query);
                    if (hit.Count > 0 && hit.TryGetValue("position", out var posVar))
                    {
                        Vector3 hitPos = posVar.AsVector3();
                        if (origin.DistanceTo(hitPos) >= 0.25f && sourcePos.DistanceTo(hitPos) >= 0.40f)
                            hits++;
                    }
                }
                return hits / 3f;
            };
        }

        _audio.UpdateAcoustics(dt, AtmosphereDirector.ActiveReverbName, isEyeSubmerged, occlusionProbe);
    }

    public IReadOnlyList<string> GetInsideTriggerLabels(Vector3 playerPos, Vector3? playerCollisionCenter) =>
        _triggerVolumes.GetInsideLabels(ToNumerics(playerPos),
            playerCollisionCenter is Vector3 center ? ToNumerics(center) : null);

    public IReadOnlyList<NearbyDoorInfo> CaptureNearbyDoors(Vector3 origin, float radiusMeters = 12f, int maxCount = 5) =>
        _doors.Select(door => new NearbyDoorInfo(door.Data.Label, door.Data.ClassName, door.Data.ActorExportRef,
                origin.DistanceTo(GetDoorWorldCenter(door)), door.Locked, door.Open, door.OpenFraction))
            .Where(door => door.DistanceMeters <= radiusMeters).OrderBy(door => door.DistanceMeters).Take(maxCount).ToArray();

    public IReadOnlyList<NearbyInteractableInfo> CaptureNearbyInteractables(Vector3 origin, float radiusMeters = 12f, int maxCount = 5)
    {
        var pickups = _interactables.Select(pickup => new NearbyInteractableInfo(pickup.Data.Label,
            pickup.Data.ClassName, pickup.Data.ActorExportRef, pickup.Data.Kind.ToString(),
            origin.DistanceTo(pickup.Root.GlobalPosition), pickup.Collected, false, pickup.IsShockable));
        var shockableRefs = _level.PlacementMetadata.Where(actor => actor.IsShockable).Select(actor => actor.Actor.Index).ToHashSet();
        var destructibles = _destructibles.States.Select(prop => new NearbyInteractableInfo(prop.Data.Label,
            prop.Data.ClassName, prop.Data.ActorExportRef, "Destructible", origin.DistanceTo(ResolveDestructiblePosition(prop.Data)),
            false, prop.Destroyed, shockableRefs.Contains(prop.Data.ActorExportRef)));
        return pickups.Concat(destructibles).Where(item => item.DistanceMeters <= radiusMeters)
            .OrderBy(item => item.DistanceMeters).Take(maxCount).ToArray();
    }

    public RaycastColliderMetadata? TryResolveDynamicCollider(ulong colliderId) =>
        _dynamicColliderMetadata.GetValueOrDefault(colliderId);

    private Vector3 GetDoorWorldCenter(DoorState d) => d.Root.ToGlobal(d.LocalCenter);

    private (DoorState? Door, PickupState? Pickup) FindLookTarget(Vector3 camPos, Vector3 camForward)
    {
        DoorState? bestDoor = null;
        float bestScore = float.PositiveInfinity;

        foreach (var d in _doors)
        {
            if (!d.Data.CanBeUsed) continue;
            var center = GetDoorWorldCenter(d);
            float dist = camPos.DistanceTo(center);
            if (dist > 4.0f) continue;
            float dot = camForward.Dot((center - camPos).Normalized());
            if (dot < 0.72f) continue;
            float score = dist * (1.25f - dot);
            if (score < bestScore) { bestScore = score; bestDoor = d; }
        }

        var pickup = _pickupInteraction.FindLookTarget(camPos, camForward, bestScore);
        return pickup is null ? (bestDoor, null) : (null, pickup);
    }

    private void UpdateCrosshairPrompt(Vector3 camPos, Vector3 camForward)
    {
        if (CutsceneDirector.IsPlayerInputLocked)
        {
            ClearLookHighlight();
            CurrentPrompt = "";
            return;
        }
        var (door, pickup) = FindLookTarget(camPos, camForward);
        ApplyLookHighlight(door, pickup);
        if (door is not null)
        {
            string niceName = Localization.ResolveDisplayName(door.Data.Label);
            if (door.Locked)
            {
                string hint = !string.IsNullOrEmpty(door.Data.LinkedSwitchLabel)
                    ? $"Shock {Localization.ResolveDisplayName(door.Data.LinkedSwitchLabel)} with Electro Bolt"
                    : "Zap with Electro Bolt or find Switch";
                CurrentPrompt = GameplayHud.FormatTwoLinePrompt(niceName, hint, "LOCKED");
            }
            else
            {
                CurrentPrompt = GameplayHud.FormatTwoLinePrompt(niceName, door.Open ? "Close" : "Open");
            }
        }
        else if (pickup is not null)
        {
            CurrentPrompt = _pickupInteraction.GetPrompt(pickup);
        }
        else
        {
            CurrentPrompt = "";
        }
    }

    private void ClearLookHighlight()
    {
        if (_highlightedMeshes.Count == 0)
            return;
        foreach (var mi in _highlightedMeshes)
        {
            if (GodotObject.IsInstanceValid(mi) && mi.MaterialOverlay == _highlightOutlineMat)
                mi.MaterialOverlay = null;
        }
        _highlightedMeshes.Clear();
    }

    private void ApplyLookHighlight(DoorState? door, PickupState? pickup)
    {
        var nextMeshes = new List<MeshInstance3D>(4);
        if (door is not null && door.Data.CanBeUsed)
        {
            CollectVisibleMeshes(door.Panel, nextMeshes);
        }
        else if (pickup is not null)
        {
            if (_actorNodes.TryGetValue(pickup.Data.ActorExportRef, out var origNodes))
            {
                foreach (var n in origNodes)
                    CollectVisibleMeshes(n, nextMeshes);
            }
            if (nextMeshes.Count == 0)
                CollectVisibleMeshes(pickup.Root, nextMeshes);
        }

        if (nextMeshes.Count == 0)
        {
            ClearLookHighlight();
            return;
        }

        _highlightOutlineMat ??= _matFactory.CreateHighlightOutlineMaterial();

        for (int i = _highlightedMeshes.Count - 1; i >= 0; i--)
        {
            var oldMi = _highlightedMeshes[i];
            if (!GodotObject.IsInstanceValid(oldMi) || !nextMeshes.Contains(oldMi))
            {
                if (GodotObject.IsInstanceValid(oldMi) && oldMi.MaterialOverlay == _highlightOutlineMat)
                    oldMi.MaterialOverlay = null;
                _highlightedMeshes.RemoveAt(i);
            }
        }

        foreach (var mi in nextMeshes)
        {
            if (mi.MaterialOverlay != _highlightOutlineMat)
                mi.MaterialOverlay = _highlightOutlineMat;
            if (!_highlightedMeshes.Contains(mi))
                _highlightedMeshes.Add(mi);
        }
    }

    private static void CollectVisibleMeshes(Node node, List<MeshInstance3D> output)
    {
        if (!GodotObject.IsInstanceValid(node))
            return;
        if (node is MeshInstance3D mi)
        {
            if (mi.Visible && mi.Mesh is not null && !output.Contains(mi))
                output.Add(mi);
        }
        foreach (Node child in node.GetChildren())
            CollectVisibleMeshes(child, output);
    }

    private static void CollectMeshes(Node node, List<MeshInstance3D> output)
    {
        if (!GodotObject.IsInstanceValid(node))
            return;
        if (node is MeshInstance3D mi)
            output.Add(mi);
        foreach (Node child in node.GetChildren())
            CollectMeshes(child, output);
    }

    public void TryInteract(Vector3 camPos, Vector3 camForward)
    {
        var (door, pickup) = FindLookTarget(camPos, camForward);
        if (door is not null)
        {
            if (door.Locked)
            {
                _audio.PlaySfx("door_locked");
                string hint = !string.IsNullOrEmpty(door.Data.LinkedSwitchLabel)
                    ? $"Shock {door.Data.LinkedSwitchLabel} with Electro Bolt!"
                    : "Try Electro Bolt or a nearby switch!";
                ShowToast($"{door.Data.Label} is locked — {hint}");
                return;
            }
            SetDoorOpen(door, !door.Open);
            ScriptRuntime.PublishMessage("MessageRAReacted", door.Data.Label, door.Data.ActorExportRef,
                new Dictionary<string, object?> { ["Reason"] = "Used" });
            return;
        }

        if (pickup is null) return;
        if (pickup.Data.Kind == InteractableKind.Switch)
            ActivateSwitch(pickup, viaShock: false);
        else
        {
            if (pickup.Data.Kind != InteractableKind.VendingOrStation)
                ClearLookHighlight();
            _pickupInteraction.Use(pickup);
        }
    }

    private void OnInventoryReceived(InventoryReceivedNotification note)
    {
        var fields = new Dictionary<string, object?>
        {
            ["ActualClass"] = note.ItemClassRef is int r && r != 0 ? (object)r : note.ItemClassName,
            ["ActualClass_Name"] = note.ItemClassName,
            ["ItemClass"] = note.ItemClassName,
            ["ItemClass_Name"] = note.ItemClassName,
            ["Amount"] = note.Amount
        };
        ScriptRuntime.PublishMessage("MessageReceivedInventory", "Player", null, fields);
        ScriptRuntime.Advance(0);
    }

    public void NotifyEnemyDied(string label, int actorExportRef, string pawnClassName, string instigator = "Player")
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        string leafClass = !string.IsNullOrWhiteSpace(pawnClassName)
            ? pawnClassName[(pawnClassName.LastIndexOf('.') + 1)..]
            : "SpawnedMeleeThug";
        var fields = new Dictionary<string, object?>
        {
            ["PawnLabel"] = label,
            ["PawnClass"] = leafClass,
            ["PawnClass_Name"] = pawnClassName,
            ["Instigator"] = instigator
        };
        ScriptRuntime.PublishMessage("MessagePawnDied", label, actorExportRef > 0 ? actorExportRef : null, fields);
        ScriptRuntime.Advance(0);
    }

    public void OnCombatImpact(Vector3 hitPos, bool isShock, bool isMelee, float damage, bool showImpactSpark = true)
    {
        if (showImpactSpark)
            SpawnImpactSpark(hitPos, isShock ? new Color(0.35f, 0.88f, 1.0f) : new Color(1.0f, 0.76f, 0.32f));

        if (TryDamageDestructible(hitPos, isShock, isMelee))
            return;

        if (isShock)
        {
            // Priority 1: Shocking a DoorSwitch (e.g. LoungeDoorControl!) unlocks its linked door immediately
            if (_pickupInteraction.FindNearbySwitch(hitPos, 3.8f) is { } shockedSwitch)
            {
                ActivateSwitch(shockedSwitch, viaShock: true);
                return;
            }
            // Priority 2: Direct Electro Bolt on a locked/shockable door
            foreach (var d in _doors)
            {
                var center = GetDoorWorldCenter(d);
                if (d.Locked && center.DistanceTo(hitPos) < 3.8f)
                {
                    d.SetLocked(false);
                    SetDoorOpen(d, true);
                    ShowToast($"Short-circuited & unlocked {d.Data.Label}!");
                    ScriptRuntime.PublishMessage("MessageRAReacted", d.Data.Label, d.Data.ActorExportRef,
                        new Dictionary<string, object?> { ["Reason"] = "Shocked" });
                    return;
                }
            }
        }

        if (_pickupInteraction.FindNearbySwitch(hitPos, 2.5f) is { } hitSwitch)
            ActivateSwitch(hitSwitch, viaShock: false);
    }

    private bool TryDamageDestructible(Vector3 hitPos, bool isShock, bool isMelee)
    {
        var prop = _destructibles.TryDamage(
            data => ResolveDestructiblePosition(data).DistanceTo(hitPos),
            isShock, isMelee, HideDestroyedProp, EffectsDirector, ScriptRuntime);
        if (prop is null) return false;

        ShowToast(prop.DestroysOnDamage ? $"Smashed {prop.Label}!" : $"Damaged {prop.Label}");
        return true;
    }

    private void HideDestroyedProp(int actorRef)
    {
        if (!_actorNodes.TryGetValue(actorRef, out var nodes)) return;
        foreach (var node in nodes)
        {
            if (!GodotObject.IsInstanceValid(node)) continue;
            node.Visible = false;
            SetCollisionShapesDisabledRecursive(node, true);
        }
    }

    private Vector3 ResolveDestructiblePosition(LevelDestructible prop)
    {
        if (_actorNodes.TryGetValue(prop.ActorExportRef, out var nodes) &&
            nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } node)
            return node.GlobalPosition;
        return ToGodot(prop.Position);
    }

    public void MarkOneShotSwitchTriggered(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        foreach (var item in _interactables)
        {
            if (item.IsOneShotSwitch &&
                (string.Equals(item.Data.Label, label, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(item.Data.ActorName, label, StringComparison.OrdinalIgnoreCase)))
            {
                item.Activated = true;
            }
        }
    }

    private void ActivateSwitch(PickupState sw, bool viaShock)
    {
        if (!_pickupInteraction.ActivateSwitch(sw, viaShock))
            return;
        ClearLookHighlight();

        // First unlock any door explicitly linked to this switch via ClassDefaults / ScriptGraph metadata!
        var linkedDoors = _doors.Where(d =>
            !string.IsNullOrEmpty(d.Data.LinkedSwitchLabel) &&
            (d.Data.LinkedSwitchLabel.Equals(sw.Data.Label, StringComparison.OrdinalIgnoreCase) ||
             d.Data.LinkedSwitchLabel.Equals(sw.Data.ActorName, StringComparison.OrdinalIgnoreCase))).ToList();

        if (linkedDoors.Count > 0)
        {
            foreach (var ld in linkedDoors)
            {
                ld.SetLocked(false);
                SetDoorOpen(ld, true);
            }
            string verb = viaShock ? "Short-circuited" : "Activated";
            ShowToast($"{verb} {sw.Data.Label} -> Opened {string.Join(", ", linkedDoors.Select(x => x.Data.Label))}");
            ScriptRuntime.Advance(0);
            return;
        }

        var nearestLocked = _doors
            .Where(d => d.Locked)
            .OrderBy(d => GetDoorWorldCenter(d).DistanceTo(sw.Root.GlobalPosition))
            .FirstOrDefault();
        if (nearestLocked is not null && GetDoorWorldCenter(nearestLocked).DistanceTo(sw.Root.GlobalPosition) < 18f)
        {
            nearestLocked.SetLocked(false);
            SetDoorOpen(nearestLocked, true);
            ShowToast($"Activated {sw.Data.Label} -> Unlocked {nearestLocked.Data.Label}");
        }
        else
        {
            ShowToast($"Activated {sw.Data.Label}");
        }
        ScriptRuntime.Advance(0);
    }

    private void SetDoorOpen(DoorState d, bool open)
    {
        if (!d.TrySetOpen(open, CutsceneDirector)) return;
        _audio.PlayDoorSound(open ? d.Data.OpenSoundSchema : d.Data.CloseSoundSchema, open);
        ShowToast($"{(open ? "Opened" : "Closed")} {d.Data.Label}");
    }

    private void SpawnImpactSpark(Vector3 worldPos, Color color)
    {
        var light = new OmniLight3D
        {
            LightColor = color,
            LightEnergy = 4.2f,
            OmniRange = 5.5f
        };
        _runtimeRoot.AddChild(light);
        light.GlobalPosition = worldPos;
        _tempSparks.Add((light, 0.22f));
    }

    // --- IScriptWorldHost implementation (VengeanceScript + CutsceneDirector + SceneChoreographyDirector!) ---

    public void AdvanceActiveAnimations(float dt) => _setpiecePlayback.AdvanceAnimationPlayers(dt);

    public void NotifyMovementGoalReached(string enemyLabel, string? goalName)
    {
        _actionWaits.RecordMovementGoalReached(enemyLabel, goalName);
        if (!string.IsNullOrWhiteSpace(enemyLabel))
        {
            ScriptRuntime.PublishMessage("MessageGoalComplete", enemyLabel, null,
                new Dictionary<string, object?> { ["GoalName"] = goalName ?? "", ["AILabel"] = enemyLabel });
        }
    }

    public IReadOnlyList<int> ResolveActorsByLabel(string label) => _actors.ResolveActorsByLabel(label);

    public void OnWorldAction(WorldActionRequest req)
    {
        FiredScriptActions++;
        DiagnosticsBuffer.RecordScriptAction(req.TimeSeconds, req.ScriptRef,
            _scriptLabelsByRef.GetValueOrDefault(req.ScriptRef, ""), req.ActionRef, req.ActionClass,
            DiagnosticEventRingBuffer.FormatActionSummary(req));
        if (req.ActionRef > 0) _dispatchedWorldActions.Add(req.ActionRef);
        WorldActionDispatched?.Invoke(req);

        // Route cutscene, choreography, world effects, and movers cleanly!
        bool cutsceneHandled = _actionWaits.DispatchCutsceneAction(req);
        bool choreographyHandled = ChoreographyDirector.HandleWorldAction(req);
        bool vehicleHandled = VehicleDirector.HandleWorldAction(req);
        bool actorStateHandled = ActorStateDirector.HandleWorldAction(req);
        bool materialHandled = MaterialDirector.HandleWorldAction(req);
        bool volumeHandled = VolumeDirector.HandleWorldAction(req);
        _propDynamics.HandleWorldAction(req);
        bool storyHandled = StoryDirector.HandleWorldAction(req);
        bool inventoryHandled = (!storyHandled && req.ActionClass == "ActionGiveItemsToPlayer") ||
                                req.ActionClass == "ActionRemoveItemsFromPlayer" ||
                                (!cutsceneHandled && req.ActionClass == "ActionRunConsoleCommand")
            ? InventoryDirector.HandleWorldAction(req)
            : false;
        bool effectsHandled = EffectsDirector.HandleWorldAction(req);

        bool moverHandled = _movers.HandleWorldAction(req);
        _ = choreographyHandled || vehicleHandled || actorStateHandled || materialHandled || volumeHandled;

        switch (req.ActionClass)
        {
            case "ActionOpenDoor":
            case "ActionCloseDoor":
            case "ActionLockDoor":
            case "ActionUnlockDoor":
                {
                    string doorLabel = req.Args.TryGetValue("DoorLabel", out var dl) ? dl?.ToString() ?? "" : "";
                    DoorState? target = _doorsByLabel.TryGetValue(doorLabel, out var byLbl) ? byLbl : null;
                    if (target is null && req.TargetActorRefs.Count > 0)
                        _doorsByRef.TryGetValue(req.TargetActorRefs[0], out target);
                    if (target is not null)
                    {
                        if (req.ActionClass == "ActionUnlockDoor") target.SetLocked(false);
                        else if (req.ActionClass == "ActionLockDoor") target.SetLocked(true);
                        else if (req.ActionClass == "ActionOpenDoor") { target.SetLocked(false); SetDoorOpen(target, true); }
                        else if (req.ActionClass == "ActionCloseDoor") SetDoorOpen(target, false);
                    }
                    break;
                }

            case "ActionGiveItemsToPlayer":
                {
                    if (storyHandled || !inventoryHandled) break;
                    string itemClass = req.Args.TryGetValue("ItemClass", out var ic) ? ic?.ToString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(itemClass))
                        ShowToast($"Received {Localization.ResolveDisplayName(itemClass[(itemClass.LastIndexOf('.') + 1)..])}");
                    _audio.PlaySfx("pickup");
                    break;
                }

            case "ActionAISpeech":
            case "ActionPlaySound":
            case "ActionPlaySchema":
                {
                    if (!effectsHandled)
                    {
                        string? soundName = null;
                        foreach (string k in new[] { "SoundSchema", "SchemaName", "Schema_Name", "SpeechKey", "SpeechEventLabel", "Sound", "Sound_Name" })
                            if (req.Args.TryGetValue(k, out var v) && v is string s && !string.IsNullOrWhiteSpace(s))
                            { soundName = s; break; }
                        if (soundName is not null)
                            _audio.TryPlaySchemaSound(soundName);
                    }
                    if (req.ActionClass == "ActionAISpeech" &&
                        TryResolveAudioSyncedSpeechSubtitle(req.Args, out var speechSubtitle, out float streamDuration))
                    {
                        CutsceneDirector.ShowTimedSubtitle(speechSubtitle, streamDuration);
                    }
                    break;
                }

            case "ActionSetProperty":
                {
                    _animatedLights.HandleSetProperty(req, ResolveTargetNodes, _bobTime);
                    HandleSwitchSetProperty(req);
                    break;
                }

            case "ActionFadeVolumeOverride":
                {
                    if (req.Args.ContainsKey("FadeToVolume") || req.Args.ContainsKey("Time"))
                    {
                        float targetVol = ReadActionFloat(req.Args, 0f,
                            "TargetVolume", "Volume", "FadeToVolume", "VolumeOverride", "NewVolume", "TargetLinearVolume");
                        if (targetVol > 1f) targetVol = Math.Clamp(targetVol / 100f, 0f, 1f);
                        float duration = ReadActionFloat(req.Args, 0f,
                            "Duration", "FadeTime", "Time", "DurationSeconds", "Seconds");
                        _audio.FadeVolumeOverride(targetVol, duration);
                    }
                    else
                    {
                        _audio.Director.HandleWorldAction(req);
                    }
                    break;
                }

            case "ActionSendTriggerMessage":
            case "ActionTriggerEvent":
            case "ActionTrigger":
                {
                    _animatedLights.ToggleMatchingTriggerLights(req);
                    break;
                }

            case "ActionChangeLevel":
                {
                    string? nextMap = null;
                    foreach (string k in new[] { "LevelName", "MapName", "URL", "TargetLevel" })
                        if (req.Args.TryGetValue(k, out var v) && v is string s && !string.IsNullOrWhiteSpace(s))
                        { nextMap = s; break; }
                    if (nextMap is not null)
                    {
                        if (!nextMap.EndsWith(".bsm", StringComparison.OrdinalIgnoreCase)) nextMap += ".bsm";
                        LevelChangeRequested?.Invoke(nextMap);
                    }
                    break;
                }

            default:
                _ = cutsceneHandled;
                break;
        }
    }

    private IEnumerable<Node3D> ResolveTargetNodes(ActorStateTarget target) =>
        _actors.ResolveTargetNodes(target, FindSetpieceRoots);

    private IEnumerable<Node3D> FindSetpieceRoots(string label) =>
        _setpiecesByLabel.TryGetValue(label, out var setpieces)
            ? setpieces.Select(setpiece => setpiece.Root)
            : Array.Empty<Node3D>();

    private void OnActorStateVisibilityChanged(ActorVisibilityChange ch)
    {
        bool visible = !ch.IsHidden && !ch.IsDestroyed;
        if (ch.Target.ActorRef is int emitterRef && emitterRef != 0)
            PackageEmitters.SetActorVisibility(emitterRef, visible);
        if (!string.IsNullOrWhiteSpace(ch.Target.Label))
            PackageEmitters.SetActorVisibility(ch.Target.Label, visible);
        foreach (var n in ResolveTargetNodes(ch.Target))
        {
            n.Visible = visible;
            if (ch.IsDestroyed || _setpieces.Any(sp => ReferenceEquals(sp.Root, n)))
                SetCollisionShapesDisabledRecursive(n, ch.IsDestroyed || !visible);
        }

        if (!string.IsNullOrWhiteSpace(ch.Target.Label))
        {
            string lbl = ch.Target.Label;
            foreach (var p in _interactables)
            {
                if (p.Data.Label.Equals(lbl, StringComparison.OrdinalIgnoreCase) ||
                    p.Data.ActorName.Equals(lbl, StringComparison.OrdinalIgnoreCase) ||
                    p.Data.ClassName.Equals(lbl, StringComparison.OrdinalIgnoreCase))
                {
                    p.SetScriptVisibility(visible, ch.IsDestroyed);
                }
            }
        }
        else if (ch.Target.ActorRef is int aref)
        {
            foreach (var p in _interactables)
            {
                if (p.Data.ActorExportRef == aref)
                {
                    p.SetScriptVisibility(visible, ch.IsDestroyed);
                }
            }
        }

        if (ch.IsDestroyed)
            _destructibles.MarkDestroyed(ch.Target);

        IReadOnlyList<int> refList = ch.Target.ActorRef is int r ? new[] { r } : Array.Empty<int>();
        ActorVisibilityChanged?.Invoke(refList, ch.Target.Label, visible);
    }

    private void OnActorStateLightChanged(ActorLightChange change) =>
        _animatedLights.Apply(change, ResolveTargetNodes(change.Target), _bobTime);

    private void OnCameraSpotlightChanged(ActorCameraSpotlightChange ch)
    {
        if (SecurityCameras.SetSpotlight(ch)) return;
        foreach (var n in ResolveTargetNodes(ch.Target))
        {
            if (!_cameraSpotlights.TryGetValue(n, out var spot) || !GodotObject.IsInstanceValid(spot))
            {
                // Placed BioShock setpieces face local +X; rotate SpotLight3D (-Z beam) by -90° Y to aim along +X, pitched down 25°.
                var aimBasis = Basis.FromEuler(new Vector3(0f, -MathF.PI * 0.5f, 0f)) *
                               Basis.FromEuler(new Vector3(Mathf.DegToRad(-25f), 0f, 0f));
                spot = new SpotLight3D
                {
                    Name = "SecurityCameraSpotlight",
                    LightColor = new Color(0.82f, 0.95f, 1.0f),
                    LightEnergy = 11.0f,
                    SpotRange = 24.0f,
                    SpotAngle = 24.0f,
                    SpotAttenuation = 1.15f,
                    Transform = new Transform3D(aimBasis, new Vector3(0.25f, -0.20f, 0f))
                };
                n.AddChild(spot);
                _cameraSpotlights[n] = spot;
            }
            spot.Visible = ch.SpotlightOn;
            spot.LightEnergy = ch.SpotlightOn ? 11.0f : 0f;
        }
    }

    private void OnActorStateCollisionChanged(ActorCollisionChange ch)
    {
        var p = ch.Properties;
        bool? disable = null;
        if (p.CollideActors == CollisionChange.SetToFalse ||
            p.BlockPlayers == CollisionChange.SetToFalse ||
            p.BlockActors == CollisionChange.SetToFalse)
            disable = true;
        else if (p.CollideActors == CollisionChange.SetToTrue ||
                 p.BlockPlayers == CollisionChange.SetToTrue ||
                 p.BlockActors == CollisionChange.SetToTrue)
            disable = false;
        if (disable is not bool d) return;

        foreach (var n in ResolveTargetNodes(ch.Target))
            SetCollisionShapesDisabledRecursive(n, d);
    }

    private void OnActorStatePropertyChanged(ActorPropertyChange ch)
    {
        if ((!ch.PropertyName.Equals("Disabled", StringComparison.OrdinalIgnoreCase) &&
             !ch.PropertyName.Equals("bDisabled", StringComparison.OrdinalIgnoreCase)) ||
            ch.Value is not bool disabled)
        {
            return;
        }

        if (ch.Target.ActorRef is int directRef && _triggerRefs.Contains(directRef))
            VolumeDirector.SetTriggerDisabled(directRef, disabled);

        if (!string.IsNullOrWhiteSpace(ch.Target.Label))
        {
            foreach (int r in ResolveActorsByLabel(ch.Target.Label))
            {
                if (_triggerRefs.Contains(r))
                    VolumeDirector.SetTriggerDisabled(r, disabled);
            }
            foreach (var tz in _level.TriggerZones)
            {
                if (tz.Label.Equals(ch.Target.Label, StringComparison.OrdinalIgnoreCase) ||
                    tz.ActorName.Equals(ch.Target.Label, StringComparison.OrdinalIgnoreCase))
                {
                    VolumeDirector.SetTriggerDisabled(tz.ActorExportRef, disabled);
                }
            }
        }
    }

    private static float ReadActionFloat(IReadOnlyDictionary<string, object?> args, float fallback, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (args.TryGetValue(key, out var raw) && raw is not null &&
                double.TryParse(Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double d) &&
                double.IsFinite(d))
            {
                return (float)d;
            }
        }
        return fallback;
    }

    private void SetCollisionShapesDisabledRecursive(Node node, bool disabled)
    {
        if (node is CollisionShape3D cs)
        {
            cs.Disabled = disabled;
            _propDynamics?.SetSurfaceDisabled(cs, disabled);
        }
        foreach (Node child in node.GetChildren())
            SetCollisionShapesDisabledRecursive(child, disabled);
    }

    private void OnViewTriggerFired(LevelViewTrigger trigger)
    {
        ScriptRuntime.PublishMessage("MessageTrigger", trigger.Label, trigger.ActorExportRef);
    }

    public int GetPlayerInventoryCount(string itemClass) => InventoryDirector.GetPlayerInventoryCount(itemClass);

    public bool IsDoorOpen(string label) =>
        !string.IsNullOrWhiteSpace(label) && _doorsByLabel.TryGetValue(label, out var door) && door.Open;

    public bool IsDoorUnlocked(string label) =>
        !string.IsNullOrWhiteSpace(label) && _doorsByLabel.TryGetValue(label, out var door) && !door.Locked;

    public bool TryResolvePlaytestTarget(string label, out Vector3 position, out bool isActive)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            foreach (var p in _interactables)
            {
                if (p.Data.Label.Equals(label, StringComparison.OrdinalIgnoreCase) ||
                    p.Data.ActorName.Equals(label, StringComparison.OrdinalIgnoreCase))
                {
                    position = p.Root.GlobalPosition;
                    isActive = !p.Collected && p.Root.Visible;
                    return true;
                }
            }
            if (_destructibles.FindPlaytestTarget(label) is { } prop)
            {
                position = ResolveDestructiblePosition(prop.Data);
                isActive = !prop.Destroyed;
                return true;
            }
            if (_doorsByLabel.TryGetValue(label, out var door))
            {
                position = GetDoorWorldCenter(door);
                isActive = true;
                return true;
            }
            if (_locations.TryGetMarker(label, out var marker))
            {
                position = marker.Position;
                isActive = true;
                return true;
            }
            if ((_actors.FindDynamicNode(label) ?? _actors.FindPlacedNode(label)) is { } node)
            {
                position = node.GlobalPosition;
                isActive = node.Visible;
                return true;
            }
        }
        position = Vector3.Zero;
        isActive = false;
        return false;
    }

    public double? GetExpectedWorldActionDuration(WorldActionRequest request) =>
        _actionWaits.GetExpectedDuration(request, _radioLogs.Duration, GetExpectedDoorSequenceDuration);

    private double GetExpectedDoorSequenceDuration(IReadOnlyList<long> sequenceIds) =>
        _doors.Select(door => door.ScriptedPlayback)
            .Where(playback => playback?.Active is { } sequence && sequenceIds.Contains(sequence.SequenceId))
            .Select(playback => playback!.ExpectedDuration)
            .DefaultIfEmpty(0)
            .Max();

    public bool IsWorldActionComplete(WorldActionRequest request) =>
        _actionWaits.IsComplete(request, _playerOnFloor);

    public void OnUnimplementedAction(int scriptRef, int actionRef, string actionClass) =>
        DiagnosticsBuffer.RecordUnimplementedAction(ScriptRuntime.TimeSeconds, scriptRef, actionRef, actionClass);

    // --- Universal Save / Load ---

    public PlayerSaveState CaptureSave(string mapName, Vector3 pos, float yaw, float pitch, List<string>? defeatedEnemies = null) => new(
        mapName, pos.X, pos.Y, pos.Z, yaw, pitch,
        _playerState.Health, _playerState.Eve,
        _playerState.MedKits, _playerState.EveHypos,
        _playerState.Dollars, _playerState.Adam,
        _playerState.PistolMag, _playerState.PistolReserve,
        _playerState.ActiveWeapon.ToString(),
        _doors.Where(d => !d.Locked).Select(d => d.Data.Label).Distinct().ToList(),
        _doors.Where(d => d.Open).Select(d => d.Data.Label).Distinct().ToList(),
        _interactables.Where(i => i.Collected).Select(i => i.Data.Label).Distinct().ToList(),
        _triggerVolumes.CaptureTriggeredOnceZones(),
        defeatedEnemies,
        ScriptRuntime.CaptureSnapshot(),
        _movers.CaptureSnapshot(),
        EffectsDirector.CaptureSnapshot(),
        ChoreographyDirector.CaptureSnapshot(),
        ActorStateDirector.CaptureSnapshot(),
        StoryDirector.CaptureSnapshot(),
        InventoryDirector.CaptureSnapshot(),
        CutsceneDirector.CaptureHandSnapshot(),
        _propDynamics.CaptureSnapshot(),
        _setpieces.Select(setpiece => setpiece.CapturePose()).OfType<SetpiecePoseSnapshot>().ToList())
    {
        VolumeSnapshot = VolumeDirector.CaptureSnapshot(),
        ActivatedSwitches = _interactables
            .Where(i => i.Data.Kind == InteractableKind.Switch && i.Activated)
            .Select(i => i.Data.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
        TriggerEnterCounts = _triggerVolumes.CaptureEnterCounts()
    };

    public void RestoreSave(PlayerSaveState save)
    {
        DiagnosticsBuffer.Clear();
        ClearLookHighlight();
        VehicleDirector.ResetOnMapLoad();
        MaterialDirector.ResetOnMapLoad();
        RegisterMaterialSequencesInDirector();
        UpdateProjector35mmVisuals();
        _radioLogs.ResetOnRestore();
        SecurityCameras.Reset();
        CutsceneDirector.ResetPlayerRestrictions();
        foreach (var setpiece in _setpieces)
            setpiece.RestorePose(save.SetpiecePoses, _setpieceBuilder.TryEnableNativeClip);
        _playerState.RestoreFromSave(save);
        if (save.InventorySnapshot is not null)
            InventoryDirector.RestoreSnapshot(save.InventorySnapshot);
        if (save.ScriptedHandSnapshot is not null)
            CutsceneDirector.RestoreHandSnapshot(save.ScriptedHandSnapshot);
        var unlocked = new HashSet<string>(save.UnlockedDoors, StringComparer.OrdinalIgnoreCase);
        var opened = new HashSet<string>(save.OpenedDoors, StringComparer.OrdinalIgnoreCase);
        foreach (var d in _doors)
        {
            d.SetLocked(!unlocked.Contains(d.Data.Label));
            d.RestoreOpenState(opened.Contains(d.Data.Label));
        }
        var collected = new HashSet<string>(save.CollectedPickups, StringComparer.OrdinalIgnoreCase);
        var activatedSwitches = save.ActivatedSwitches is not null
            ? new HashSet<string>(save.ActivatedSwitches, StringComparer.OrdinalIgnoreCase)
            : null;
        foreach (var p in _interactables)
        {
            p.Collected = collected.Contains(p.Data.Label);
            if (p.Data.Kind == InteractableKind.Switch)
            {
                p.Activated = activatedSwitches is not null
                    ? activatedSwitches.Contains(p.Data.Label)
                    : !p.Data.InitiallyUsable;
                p.LastActivatedTime = double.NegativeInfinity;
            }
            p.Root.Visible = !p.Collected && p.InitiallyHiddenPickupMesh is null;
            if (_actorNodes.TryGetValue(p.Data.ActorExportRef, out var nodes))
                foreach (var node in nodes)
                {
                    node.Visible = p.Root.Visible;
                    // The saved actor state below reapplies destruction and collision overrides.
                    if (p.InitiallyHiddenPickupMesh is not null && node is StaticBody3D body)
                        SetCollisionShapesDisabledRecursive(body, false);
                }
        }
        CancelForcedPlayerMove();
        _triggerVolumes.RestoreTriggeredOnceZones(save.TriggeredOnceZones, save.TriggerEnterCounts);
        if (save.ScriptSnapshot is not null)
            ScriptRuntime.RestoreSnapshot(save.ScriptSnapshot);
        if (save.MoverSnapshot is not null)
            _movers.RestoreSnapshot(save.MoverSnapshot);
        _propDynamics.RestoreSnapshot(save.ScriptedProps);
        if (save.ChoreographySnapshot is not null)
            ChoreographyDirector.RestoreSnapshot(save.ChoreographySnapshot);
        else
            ChoreographyDirector.RestorePlayerPhysics(null);
        StoryDirector.SetHudHidden(ChoreographyDirector.IsHudHidden);
        if (save.EffectsSnapshot is not null)
            EffectsDirector.RestoreSnapshot(save.EffectsSnapshot);
        else
            EffectsDirector.StopAll();
        LatestCameraFeedback = EffectsDirector.Update(0f);
        ResetLightsToInitial();
        _weatherEffects.Reset();
        if (save.ActorStateSnapshot is not null)
        {
            ActorStateDirector.RestoreSnapshot(save.ActorStateSnapshot);
            foreach (var st in save.ActorStateSnapshot.Actors)
            {
                if (st.IsHidden is bool hid)
                    OnActorStateVisibilityChanged(new ActorVisibilityChange(st.Target, hid, st.IsDestroyed));
                if (st.Light is { } lt)
                    OnActorStateLightChanged(new ActorLightChange(st.Target, lt));
                if (st.SpotlightOn is bool sp)
                    OnCameraSpotlightChanged(new ActorCameraSpotlightChange(st.Target, sp));
                if (st.VisionOn is bool vision)
                    SecurityCameras.SetVision(st.Target, vision);
                if (st.Collision is { } col)
                    OnActorStateCollisionChanged(new ActorCollisionChange(st.Target, col));
            }
        }
        if (save.VolumeSnapshot is not null)
            VolumeDirector.RestoreSnapshot(save.VolumeSnapshot, save.ActorStateSnapshot);
        else if (save.DisabledTriggers is not null || save.DisabledVolumes is not null || save.EnabledVolumes is not null)
            VolumeDirector.RestoreDeltaLabels(save.DisabledTriggers, save.DisabledVolumes, save.EnabledVolumes);
        if (save.StorySnapshot is not null)
            _radioLogs.QueueRestore(save.StorySnapshot);
        ScriptRuntime.PublishMessage("MessageSavegameRestored", Path.GetFileNameWithoutExtension(_level.MapPath), null);
    }

    private void InitializeDynamicMaterials()
    {
        _dynamicMaterialTargets.Clear();
        _materialSequenceRefsByKey.Clear();
        _materialSwitchRefsByKey.Clear();
        _projectorBindings.Clear();
        _lastProjectorSlideKey = null;

        // Projector screen surfaces are bound lazily using the exact authored SkinIndex from
        // ActionChangeSkinAtIndex so multi-surface frames (e.g. surface 0 Art-Deco surround) keep
        // their native material while only the slide canvas surface receives the 35mm shader.
        UpdateProjector35mmVisuals();

        // 2) Index surfaces using MaterialSequence / MaterialSwitch for live runtime frame and switch updates.
        var materialLookup = new Dictionary<Material, (int MatRef, bool ForceTwoSided)>();
        foreach (var rm in _level.Materials.Values)
        {
            bool hasSeq = rm.SequenceFrames is { Count: > 0 };
            bool hasSw = rm.SwitchMaterialRefs is { Count: > 0 };
            if (!hasSeq && !hasSw) continue;

            var mat1 = _matFactory.GetOrCreate(rm.ExportRef, _level, forceTwoSided: false);
            materialLookup.TryAdd(mat1, (rm.ExportRef, false));
            if (!rm.TwoSided)
            {
                var mat2 = _matFactory.GetOrCreate(rm.ExportRef, _level, forceTwoSided: true);
                materialLookup.TryAdd(mat2, (rm.ExportRef, true));
            }

            if (hasSw)
                IndexDynamicMaterialKeys(_materialSwitchRefsByKey, rm.FullName, rm.ExportRef);
        }

        RegisterMaterialSequencesInDirector();

        if (materialLookup.Count > 0 && _builtLevel is not null && GodotObject.IsInstanceValid(_builtLevel.Root))
            ScanSceneDynamicMaterialTargets(_builtLevel.Root, materialLookup);
    }

    private void RegisterMaterialSequencesInDirector()
    {
        foreach (var rm in _level.Materials.Values)
        {
            if (rm.SequenceFrames is not { Count: > 0 } frames) continue;
            var coreFrames = new DeepSea.Core.MaterialSequenceFrame[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                coreFrames[i] = new DeepSea.Core.MaterialSequenceFrame(
                    f.MaterialRef > 0 ? $"#{f.MaterialRef}" : "",
                    f.DurationSeconds,
                    f.Action.ToString());
            }
            MaterialDirector.RegisterMaterialSequence(rm.FullName, coreFrames, looping: rm.LoopSequence, startPaused: false);
            IndexDynamicMaterialKeys(_materialSequenceRefsByKey, rm.FullName, rm.ExportRef);
        }
    }

    private static void IndexDynamicMaterialKeys(Dictionary<string, List<int>> dict, string fullName, int matRef)
    {
        void AddKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            if (!dict.TryGetValue(key, out var list))
                dict[key] = list = new List<int>(1);
            if (!list.Contains(matRef))
                list.Add(matRef);
        }
        AddKey(fullName);
        AddKey($"#{matRef}");
        int dot = fullName.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < fullName.Length)
            AddKey(fullName[(dot + 1)..]);
    }

    private void ScanSceneDynamicMaterialTargets(
        Node root,
        Dictionary<Material, (int MatRef, bool ForceTwoSided)> materialLookup)
    {
        if (root is MeshInstance3D mi && mi.Mesh is { } mesh)
        {
            int count = mesh.GetSurfaceCount();
            for (int s = 0; s < count; s++)
            {
                Material? mat = mi.GetSurfaceOverrideMaterial(s) ?? mesh.SurfaceGetMaterial(s);
                if (mat is not null && materialLookup.TryGetValue(mat, out var info))
                {
                    if (!_dynamicMaterialTargets.TryGetValue(info.MatRef, out var targets))
                        _dynamicMaterialTargets[info.MatRef] = targets = new List<(MeshInstance3D, int, bool)>(4);
                    targets.Add((mi, s, info.ForceTwoSided));
                }
            }
        }
        foreach (Node child in root.GetChildren())
            ScanSceneDynamicMaterialTargets(child, materialLookup);
    }

    private void BindProjectorSurface(string targetLabel, int skinIndex)
    {
        if (string.IsNullOrWhiteSpace(targetLabel) || skinIndex < 0)
            return;

        var candidates = new List<MeshInstance3D>(4);
        foreach (var sp in _setpieces)
        {
            if (sp.NativeRig is not { } nr) continue;
            foreach (var root in nr.GetLabeledAttachments(targetLabel))
                CollectMeshes(root, candidates);
        }
        if (_level.ActorsByLabel.TryGetValue(targetLabel, out var screenRefs))
        {
            foreach (int r in screenRefs)
            {
                if (!_actorNodes.TryGetValue(r, out var nodes)) continue;
                foreach (var n in nodes)
                    CollectMeshes(n, candidates);
            }
        }
        if (_actors.FindDynamicNodes(targetLabel) is { } dynNodes)
        {
            foreach (var n in dynNodes)
                CollectMeshes(n, candidates);
        }

        bool addedAny = false;
        foreach (var mi in candidates)
        {
            if (!GodotObject.IsInstanceValid(mi) || mi.Mesh is null) continue;
            int surfaceCount = mi.Mesh.GetSurfaceCount();
            if (skinIndex >= surfaceCount) continue;

            bool alreadyBound = false;
            for (int i = 0; i < _projectorBindings.Count; i++)
            {
                if (ReferenceEquals(_projectorBindings[i].Instance, mi) && _projectorBindings[i].SurfaceSlot == skinIndex)
                {
                    alreadyBound = true;
                    break;
                }
            }
            if (alreadyBound) continue;

            var projMat = _matFactory.CreateProjector35mmMaterial();
            _projectorBindings.Add(new ProjectorSurfaceBinding(mi, skinIndex, projMat));
            addedAny = true;
        }

        if (addedAny)
            _lastProjectorSlideKey = null;
    }

    public bool TryGetProjectorFraming(
        Vector3 eyeWorldPos,
        Vector3 levelCamForward,
        Vector3 levelCamRight,
        out float rollRadians,
        out float yawBiasRadians)
    {
        rollRadians = 0f;
        yawBiasRadians = 0f;
        if (_projectorBindings.Count == 0)
            return false;

        foreach (var binding in _projectorBindings)
        {
            if (!binding.OverrideActive || !GodotObject.IsInstanceValid(binding.Instance))
                continue;

            Vector3 screenRight = (binding.Instance.GlobalBasis * binding.SurfaceLocalRight).Normalized();
            float rightAlign = screenRight.Dot(levelCamRight);
            if (rightAlign < 0f)
            {
                screenRight = -screenRight;
                rightAlign = -rightAlign;
            }
            if (rightAlign >= 0.70f)
                rollRadians = Math.Clamp(MathF.Atan2(screenRight.Y, rightAlign), -0.18f, 0.18f);

            // Compute exact horizontal alignment toward the projected 4:3 surface center
            // (SurfaceSlot vertices) when the player faces the screen, fading smoothly to zero
            // if the player looks away with mouse look.
            Vector3 slideCenter = binding.Instance.GlobalTransform * binding.SurfaceLocalCenter;
            Vector3 toSlide = slideCenter - eyeWorldPos;
            Vector3 toSlideHoriz = new Vector3(toSlide.X, 0f, toSlide.Z);
            float horizLen = toSlideHoriz.Length();
            if (horizLen > 0.05f)
            {
                Vector3 horizDir = toSlideHoriz / horizLen;
                float fwdDot = horizDir.Dot(levelCamForward);
                if (fwdDot > 0.65f)
                {
                    float facingWeight = Math.Clamp((fwdDot - 0.65f) / 0.20f, 0f, 1f);
                    float rawYaw = -MathF.Atan2(horizDir.Dot(levelCamRight), fwdDot);
                    yawBiasRadians = Math.Clamp(rawYaw, -0.35f, 0.35f) * facingWeight;
                }
            }
            return true;
        }

        return false;
    }

    private void UpdateProjector35mmVisuals()
    {
        if (_projectorBindings.Count == 0)
            return;

        bool lampIsOn = MaterialDirector.IsProjectorLampOn;
        string? slideKey = MaterialDirector.ActiveSlideKey;
        bool slideChanged = !string.Equals(_lastProjectorSlideKey, slideKey, StringComparison.OrdinalIgnoreCase);
        ImageTexture? slideTex = null;
        ImageTexture? maskTex = null;
        if (slideChanged)
        {
            _lastProjectorSlideKey = slideKey;
            if (!string.IsNullOrWhiteSpace(slideKey))
            {
                slideTex = _matFactory.GetOrResolveTextureByName(slideKey, _level);
                maskTex = _matFactory.GetOrResolveEmissiveMaskByMaterialName(slideKey, _level);
            }
        }

        float lampOn = lampIsOn ? 1f : 0f;
        float shutter = MaterialDirector.ShutterProgress;
        float flash = MaterialDirector.FlashAlpha;
        _animatedLights.UpdateProjectorCabinDimming(lampIsOn, CollectProjectorVehicleRoots);

        foreach (var binding in _projectorBindings)
        {
            if (!GodotObject.IsInstanceValid(binding.Instance) || !GodotObject.IsInstanceValid(binding.Material))
                continue;

            if (lampIsOn)
            {
                if (!binding.OverrideActive)
                {
                    binding.Instance.SetSurfaceOverrideMaterial(binding.SurfaceSlot, binding.Material);
                    binding.OverrideActive = true;
                }
            }
            else if (binding.OverrideActive)
            {
                // Restore the authored default canvas material (e.g. invisible_shader) once the projector lamp shuts off.
                binding.Instance.SetSurfaceOverrideMaterial(binding.SurfaceSlot, null);
                binding.OverrideActive = false;
            }

            binding.Material.SetShaderParameter("lamp_on", lampOn);
            binding.Material.SetShaderParameter("shutter_open", shutter);
            binding.Material.SetShaderParameter("flash_white", flash);
            binding.Material.SetShaderParameter("time_sec", _bobTime);
            if (slideChanged)
            {
                if (slideTex is not null)
                {
                    binding.Material.SetShaderParameter("slide_tex", slideTex);
                    binding.Material.SetShaderParameter("has_slide_tex", true);
                }
                else
                {
                    binding.Material.SetShaderParameter("has_slide_tex", false);
                }
                if (maskTex is not null)
                {
                    binding.Material.SetShaderParameter("mask_tex", maskTex);
                    binding.Material.SetShaderParameter("has_mask_tex", true);
                }
                else
                {
                    binding.Material.SetShaderParameter("has_mask_tex", false);
                }
            }
        }
    }

    private HashSet<Node3D> CollectProjectorVehicleRoots()
    {
        var projectorRoots = new HashSet<Node3D>();
        foreach (var binding in _projectorBindings)
        {
            if (!GodotObject.IsInstanceValid(binding.Instance)) continue;
            foreach (var sp in _setpieces)
            {
                if (GodotObject.IsInstanceValid(sp.Root) && IsDescendantOf(binding.Instance, sp.Root))
                    projectorRoots.Add(sp.Root);
            }
        }
        return projectorRoots;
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

    private void AdvanceSetpieceNativeRig(SetpieceRigState sp, NativeRigPlayer rig, float dt)
    {
        rig.Advance(dt);

        if (!sp.AnimNotifiesResolved)
        {
            sp.AnimNotifiesResolved = true;
            sp.AnimNotifies = ResolveSetpieceAnimNotifies(sp.NativeClipSource);
        }
        if (sp.AnimNotifies is not { Count: > 0 } notifies)
            return;
        if (rig.CurrentClipName is not { } currClip || !notifies.TryGetValue(currClip, out var events) || events.Count == 0)
            return;

        float currTime = rig.CurrentTimeSeconds;
        bool clipChanged = !string.Equals(sp.LastNotifyClipName, currClip, StringComparison.OrdinalIgnoreCase);
        bool loopedOrReset = clipChanged || currTime < sp.LastNotifyTimeSeconds - 1e-4f;

        for (int i = 0; i < events.Count; i++)
        {
            var notify = events[i];
            bool crossed = loopedOrReset
                ? notify.TimeSeconds <= currTime + 1e-4f
                : notify.TimeSeconds > sp.LastNotifyTimeSeconds + 1e-4f && notify.TimeSeconds <= currTime + 1e-4f;
            if (crossed)
            {
                float? fallbackDuration = null;
                if (!notify.Untrigger)
                {
                    bool hasMatchingUntrigger = false;
                    for (int j = 0; j < events.Count; j++)
                    {
                        if (events[j].Untrigger &&
                            string.Equals(events[j].EventName, notify.EventName, StringComparison.OrdinalIgnoreCase))
                        {
                            hasMatchingUntrigger = true;
                            break;
                        }
                    }
                    if (!hasMatchingUntrigger)
                    {
                        float clipDur = rig.DurationSeconds > 0.05f ? rig.DurationSeconds : 1.0f;
                        fallbackDuration = Math.Clamp(clipDur * 0.55f, 0.30f, 1.20f);
                    }
                }
                EffectsDirector.HandleActorEffectNotify(
                    ScriptRuntime.TimeSeconds, sp.ActorExportRef, sp.Label, notify, fallbackDuration);
            }
        }

        sp.LastNotifyClipName = currClip;
        sp.LastNotifyTimeSeconds = currTime;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>>? ResolveSetpieceAnimNotifies(PackageObjectReference? source)
    {
        if (source is not { Index: > 0 } src)
            return null;
        if (src.Package.GetExport(src.Index) is not { } exp || exp.Outer == 0)
            return null;
        string outerName = src.Package.GetFullName(exp.Outer);
        if (string.IsNullOrWhiteSpace(outerName))
            return null;
        var key = (src.Package, outerName);
        if (_setpieceNotifyCache.TryGetValue(key, out var cached))
            return cached;
        var parsed = AnimationEffectNotifyReader.Read(src.Package, outerName, _classDefaults);
        _setpieceNotifyCache[key] = parsed;
        return parsed;
    }

    private void OnMaterialSequenceFrameChanged(string sequenceKey, int frameIndex, string activeMaterialRef)
    {
        if (!_materialSequenceRefsByKey.TryGetValue(sequenceKey, out var matRefs))
            return;
        if (!TryParseMaterialRefToken(activeMaterialRef, out int frameMatRef) || frameMatRef <= 0)
            return;
        foreach (int ownerRef in matRefs)
        {
            if (!_dynamicMaterialTargets.TryGetValue(ownerRef, out var targets)) continue;
            foreach (var (mi, surfIdx, twoSided) in targets)
            {
                if (!GodotObject.IsInstanceValid(mi)) continue;
                mi.SetSurfaceOverrideMaterial(surfIdx, _matFactory.GetOrCreate(frameMatRef, _level, twoSided));
            }
        }
    }

    private void OnMaterialSwitchChanged(string materialKey, int index)
    {
        string normalized = AnimatedLightRuntime.NormalizeMaterialLookupName(materialKey);
        if (!_materialSwitchRefsByKey.TryGetValue(normalized, out var matRefs))
        {
            int dot = normalized.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < normalized.Length)
                _materialSwitchRefsByKey.TryGetValue(normalized[(dot + 1)..], out matRefs);
        }
        if (matRefs is null) return;

        foreach (int ownerRef in matRefs)
        {
            if (!_level.Materials.TryGetValue(ownerRef, out var rm) || rm.SwitchMaterialRefs is not { Count: > 0 } switchRefs)
                continue;
            int clamped = Math.Clamp(index, 0, switchRefs.Count - 1);
            int targetMatRef = switchRefs[clamped];
            if (targetMatRef <= 0 || !_dynamicMaterialTargets.TryGetValue(ownerRef, out var targets))
                continue;
            foreach (var (mi, surfIdx, twoSided) in targets)
            {
                if (!GodotObject.IsInstanceValid(mi)) continue;
                mi.SetSurfaceOverrideMaterial(surfIdx, _matFactory.GetOrCreate(targetMatRef, _level, twoSided));
            }
        }
    }

    private void OnSkinOverrideChanged(ActorSkinOverride ch)
    {
        bool isProjectorTarget =
            ch.TargetLabel.Contains("SlideShow", StringComparison.OrdinalIgnoreCase) ||
            ch.TargetLabel.Contains("SlideScreen", StringComparison.OrdinalIgnoreCase) ||
            ch.TargetLabel.Contains("ProjectorScreen", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(ch.MaterialOrTextureRef) &&
             ch.MaterialOrTextureRef.Contains("IntroSlide", StringComparison.OrdinalIgnoreCase));
        if (isProjectorTarget)
        {
            if (!string.IsNullOrWhiteSpace(ch.MaterialOrTextureRef))
                BindProjectorSurface(ch.TargetLabel, ch.SkinIndex);
            UpdateProjector35mmVisuals();
            return;
        }

        if (string.IsNullOrWhiteSpace(ch.MaterialOrTextureRef))
            return;
        var mat = ResolveSkinMaterial(ch.MaterialOrTextureRef);
        if (mat is null) return;

        bool appliedLabeled = false;
        foreach (var sp in _setpieces)
        {
            if (sp.NativeRig is { } nr)
                appliedLabeled |= nr.ApplyMaterialOverrideToLabeledSubtree(ch.TargetLabel, ch.SkinIndex, mat);
        }

        if (_setpiecesByLabel.TryGetValue(ch.TargetLabel, out var sps))
        {
            foreach (var sp in sps)
            {
                if (sp.NativeRig is { } nr && nr.Mesh is { } rigMi)
                    ApplySurfaceOverride(rigMi, ch.SkinIndex, mat);
                else if (!appliedLabeled)
                    ApplySurfaceOverrideRecursive(sp.Root, ch.SkinIndex, mat);
            }
        }

        if (_actors.FindDynamicNodes(ch.TargetLabel) is { } dnodes)
        {
            foreach (var n in dnodes)
                ApplySurfaceOverrideRecursive(n, ch.SkinIndex, mat);
        }
        if (_level.ActorsByLabel.TryGetValue(ch.TargetLabel, out var refs))
        {
            foreach (int r in refs)
                if (_actorNodes.TryGetValue(r, out var nodes))
                    foreach (var n in nodes)
                        ApplySurfaceOverrideRecursive(n, ch.SkinIndex, mat);
        }
    }

    private Material? ResolveSkinMaterial(string materialOrTextureRef)
    {
        string normalized = AnimatedLightRuntime.NormalizeMaterialLookupName(materialOrTextureRef);
        if (normalized.Length == 0)
            return null;
        if (TryParseMaterialRefToken(normalized, out int directRef) && _level.Materials.ContainsKey(directRef))
            return _matFactory.GetOrCreate(directRef, _level);

        foreach (var rm in _level.Materials.Values)
        {
            if (string.Equals(rm.FullName, normalized, StringComparison.OrdinalIgnoreCase))
                return _matFactory.GetOrCreate(rm.ExportRef, _level);
        }
        int dot = normalized.LastIndexOf('.');
        string leaf = dot >= 0 && dot + 1 < normalized.Length ? normalized[(dot + 1)..] : normalized;
        foreach (var rm in _level.Materials.Values)
        {
            int rdot = rm.FullName.LastIndexOf('.');
            string rleaf = rdot >= 0 && rdot + 1 < rm.FullName.Length ? rm.FullName[(rdot + 1)..] : rm.FullName;
            if (string.Equals(rleaf, leaf, StringComparison.OrdinalIgnoreCase))
                return _matFactory.GetOrCreate(rm.ExportRef, _level);
        }

        if (_matFactory.GetOrResolveTextureByName(normalized, _level) is { } tex)
            return new StandardMaterial3D { AlbedoTexture = tex };

        return null;
    }

    private static void ApplySurfaceOverride(MeshInstance3D mi, int surfaceSlot, Material mat)
    {
        if (!GodotObject.IsInstanceValid(mi) || mi.Mesh is null) return;
        int count = mi.Mesh.GetSurfaceCount();
        if (surfaceSlot >= 0 && surfaceSlot < count)
            mi.SetSurfaceOverrideMaterial(surfaceSlot, mat);
    }

    private static void ApplySurfaceOverrideRecursive(Node node, int surfaceSlot, Material mat)
    {
        if (node is MeshInstance3D mi)
            ApplySurfaceOverride(mi, surfaceSlot, mat);
        foreach (Node child in node.GetChildren())
            ApplySurfaceOverrideRecursive(child, surfaceSlot, mat);
    }

    private static bool TryParseMaterialRefToken(string token, out int matRef)
    {
        if (!string.IsNullOrWhiteSpace(token) && token[0] == '#' && int.TryParse(token.AsSpan(1), out matRef))
            return true;
        matRef = 0;
        return false;
    }

    private void HandleSwitchSetProperty(WorldActionRequest req)
    {
        string? prop = req.Args.TryGetValue("Property", out var pr) ? pr?.ToString()
                     : (req.Args.TryGetValue("PropertyName", out var prn) ? prn?.ToString() : null);
        if (string.IsNullOrWhiteSpace(prop) ||
            (!prop.Equals("bShowHudElements", StringComparison.OrdinalIgnoreCase) &&
             !prop.Equals("bCanBeUsed", StringComparison.OrdinalIgnoreCase) &&
             !prop.Equals("CanBeUsed", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        object? rawVal = req.Args.TryGetValue("NewValue", out var nv) ? nv
                       : (req.Args.TryGetValue("Value", out var v) ? v : null);
        if (rawVal is null)
            return;

        bool parsedBool;
        if (rawVal is bool b) parsedBool = b;
        else if (bool.TryParse(rawVal.ToString()?.Trim(), out bool bp)) parsedBool = bp;
        else if (int.TryParse(rawVal.ToString()?.Trim(), out int ip)) parsedBool = ip != 0;
        else return;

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

        foreach (var p in _interactables)
        {
            if (p.Data.Kind != InteractableKind.Switch)
                continue;
            bool match = (directRef is int r && p.Data.ActorExportRef == r) ||
                         (label is not null && p.Data.Label.Equals(label, StringComparison.OrdinalIgnoreCase));
            if (!match)
                continue;
            p.Activated = !parsedBool;
            if (p.Activated)
                ClearLookHighlight();
        }
    }

    private bool TryResolveAudioSyncedSpeechSubtitle(
        IReadOnlyDictionary<string, object?> args,
        out string subtitleText,
        out float streamDurationSeconds)
    {
        subtitleText = "";
        streamDurationSeconds = 0f;

        if ((args.TryGetValue("bStopSpeech", out var bs) && bool.TryParse(bs?.ToString(), out bool bsb) && bsb) ||
            (args.TryGetValue("StopSpeech", out var ss) && bool.TryParse(ss?.ToString(), out bool ssb) && ssb))
        {
            return false;
        }

        string? speechKey = null;
        foreach (string k in new[] { "SpeechKey", "SpeechEventLabel", "SchemaKey", "Schema_Name", "Schema", "Speech" })
        {
            if (args.TryGetValue(k, out var raw) && raw is string s &&
                !string.IsNullOrWhiteSpace(s) && !s.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                speechKey = s.Trim();
                break;
            }
        }

        string? explicitSub = null;
        foreach (string k in new[] { "Subtitle", "Text" })
        {
            if (args.TryGetValue(k, out var raw) && raw is string s && !string.IsNullOrWhiteSpace(s))
            {
                explicitSub = s.Trim();
                break;
            }
        }

        subtitleText = explicitSub
            ?? (speechKey is not null ? Localization.TryGetSubtitle(speechKey) : null)
            ?? "";
        if (string.IsNullOrWhiteSpace(subtitleText) || string.IsNullOrWhiteSpace(speechKey))
            return false;

        var candidates = new List<string>(4);
        foreach (var sound in EffectsCatalog.TryGetSounds(speechKey))
            candidates.AddRange(sound.SoundNames);
        candidates.Add(speechKey);

        foreach (string candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (_audio.TryGetEmbeddedOneShot(candidate, out var stream))
            {
                double len = stream.GetLength();
                if (double.IsFinite(len) && len > 0.0)
                {
                    streamDurationSeconds = (float)len;
                    return true;
                }
            }
        }
        return false;
    }

    private static float ExtractSocketForwardYaw(Transform3D socketWorldTransform, float fallbackYaw)
    {
        // UE2 sockets use +X as forward; PlayerController's forward is -Z at yaw = 0.
        Vector3 fwd = socketWorldTransform.Basis.X;
        float horizSq = fwd.X * fwd.X + fwd.Z * fwd.Z;
        if (horizSq < 1e-6f || !float.IsFinite(horizSq))
            return float.IsFinite(fallbackYaw) ? fallbackYaw : 0f;
        return MathF.Atan2(-fwd.X, -fwd.Z);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
}
