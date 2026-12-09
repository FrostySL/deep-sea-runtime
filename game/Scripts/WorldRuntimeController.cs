using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Connects level scripts, cutscenes and saved state to the actors in a loaded scene.
/// </summary>
public sealed class WorldRuntimeController : IScriptWorldHost
{
    private sealed class DoorState
    {
        public LevelDoor Data { get; }
        public Node3D Root { get; }
        public Node3D Panel { get; }
        public CollisionShape3D Collider { get; }
        public StandardMaterial3D StatusMat { get; }
        public Vector3 LocalCenter { get; }
        public Vector3 SlideOffset { get; }
        public AnimationPlayer? AnimPlayer { get; }
        public NativeRigPlayer? NativeRig { get; }
        public ScriptedDoorPlayback? ScriptedPlayback { get; }
        public string? OpenClipName { get; }
        public string? CloseClipName { get; }
        public List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)> SplitLeaves { get; }
        public bool UsesSkeletalAnim => (NativeRig is not null || AnimPlayer is not null) && !string.IsNullOrEmpty(OpenClipName);
        public bool UsesSplitLeaves => !UsesSkeletalAnim && SplitLeaves.Count > 0;
        public bool Locked { get; set; }
        public bool Open { get; set; }
        public float OpenFraction { get; set; }

        public DoorState(
            LevelDoor data, Node3D root, Node3D panel, CollisionShape3D collider,
            StandardMaterial3D statusMat, Vector3 localCenter, Vector3 slideOffset,
            AnimationPlayer? animPlayer = null, string? openClipName = null, string? closeClipName = null,
            List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)>? splitLeaves = null,
            NativeRigPlayer? nativeRig = null, ScriptedDoorPlayback? scriptedPlayback = null)
        {
            Data = data; Root = root; Panel = panel; Collider = collider; StatusMat = statusMat;
            LocalCenter = localCenter; SlideOffset = slideOffset;
            AnimPlayer = animPlayer; NativeRig = nativeRig; OpenClipName = openClipName; CloseClipName = closeClipName;
            ScriptedPlayback = scriptedPlayback;
            SplitLeaves = splitLeaves ?? new();
            Locked = data.InitiallyLocked;
        }
    }

    private sealed class MoverVisual
    {
        public LevelMover Definition { get; }
        public List<(Node3D Node, System.Numerics.Vector3 ScaleUe, Vector3 InitialOffsetFromBase)> Nodes { get; } = new();
        public List<Node3D> AttachedFollowers { get; } = new();
        public List<string> AttachedMarkerKeys { get; } = new();
        public HashSet<Rid> BodyRids { get; } = new();
        public MoverVisual(LevelMover definition) => Definition = definition;
    }

    private sealed class SetpieceRigState
    {
        public int ActorExportRef { get; }
        public string Label { get; }
        public string ClassName { get; }
        public string MeshHint { get; }
        public Node3D Root { get; }
        public GltfRigLoader.RigInstance? Rig { get; }
        public HavokSkeleton? NativeSkeleton { get; }
        public AnimationPlayer? Player { get; set; }
        public NativeRigPlayer? NativeRig { get; set; }
        public bool HasPlayer => NativeRig is not null || Player is not null;
        public bool IsAnimPlaying => NativeRig?.IsPlaying == true || Player?.IsPlaying() == true;
        public Basis BaseBasis { get; }
        public float BaseYawRadians { get; }
        public System.Numerics.Vector3 SpawnPosition { get; }
        public bool IsChildAttachment { get; }
        public bool IsAmbientLoop { get; }
        public bool IsWildlife { get; init; }
        public bool UseExactClipNames { get; init; }
        public string? StartingPoseAnimation { get; init; }
        public PackageObjectReference? NativeClipSource { get; init; }
        public Vector3 NativeVisualOffset { get; init; }
        public NativeSetpieceAnimation? NativeAnimation { get; set; }
        public IReadOnlyList<ScriptedSequenceStep> ScriptedSteps { get; }
        public List<CollisionShape3D> Colliders { get; } = new();
        public ActiveSequenceActor? ActiveSequence { get; set; }
        public SetpiecePoseSnapshot? HeldPose { get; set; }
        public RootMotionInstance? ActiveRootMotion { get; set; }
        public int ScriptedStepIndex { get; set; } = -1;
        public float ScriptedWaitRemaining { get; set; }
        public IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>>? AnimNotifies { get; set; }
        public bool AnimNotifiesResolved { get; set; }
        public string? LastNotifyClipName { get; set; }
        public float LastNotifyTimeSeconds { get; set; } = -1f;

        public SetpieceRigState(
            int actorExportRef, string label, string className, string meshHint, Node3D root,
            GltfRigLoader.RigInstance? rig, AnimationPlayer? player,
            Basis baseBasis, float baseYawRadians, bool isChildAttachment,
            bool isAmbientLoop,
            IReadOnlyList<ScriptedSequenceStep>? scriptedSteps = null,
            HavokSkeleton? nativeSkeleton = null)
        {
            ActorExportRef = actorExportRef; Label = label; ClassName = className; MeshHint = meshHint;
            Root = root; Rig = rig; NativeSkeleton = nativeSkeleton; Player = player;
            BaseBasis = baseBasis; BaseYawRadians = baseYawRadians;
            SpawnPosition = new System.Numerics.Vector3(root.Position.X, root.Position.Y, root.Position.Z);
            IsChildAttachment = isChildAttachment;
            IsAmbientLoop = isAmbientLoop;
            ScriptedSteps = scriptedSteps ?? Array.Empty<ScriptedSequenceStep>();
        }
    }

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

        public RuntimeLightState(LevelLight data, bool isSpot, bool isTriggerLight, float baseEnergy, Color lightColor, float seed, Color[]? paletteSamples = null, float energyScale = 1f)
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

    private sealed class PickupState
    {
        public LevelInteractable Data { get; }
        public Node3D Root { get; }
        public bool HasOriginalMesh { get; }
        public bool IsShockable { get; }
        public bool Collected { get; set; }
        public bool Activated { get; set; }
        public bool IsOneShotSwitch { get; init; }
        public double LastActivatedTime { get; set; } = double.NegativeInfinity;
        public MeshInstance3D? InitiallyHiddenPickupMesh { get; init; }
        public PickupAim? Aim { get; init; }
        public PickupState(LevelInteractable data, Node3D root, bool hasOriginalMesh, bool isShockable)
        {
            Data = data; Root = root; HasOriginalMesh = hasOriginalMesh; IsShockable = isShockable;
        }

        public void SetScriptVisibility(bool visible, bool destroyed)
        {
            if (destroyed) Collected = true;
            if (InitiallyHiddenPickupMesh is { } mesh)
            {
                visible &= !Collected;
                mesh.Visible = visible;
            }
            Root.Visible = visible;
        }
    }

    private sealed class DestructibleState
    {
        public LevelDestructible Data { get; }
        public bool Destroyed { get; set; }
        public bool Notified { get; set; }
        public DestructibleState(LevelDestructible data) => Data = data;
    }

    private readonly BsmLevelData _level;
    private readonly GodotLevelBuilder.BuiltLevel? _builtLevel;
    private readonly Dictionary<int, List<Node3D>> _actorNodes;
    private readonly ScriptedPropDynamics _propDynamics;
    private readonly Dictionary<int, ArrayMesh> _sharedStaticMeshes;
    private readonly Dictionary<int, ConcavePolygonShape3D> _sharedStaticShapes;
    private readonly Dictionary<int, ArrayMesh> _sharedSkeletalMeshes;
    private readonly GltfRigLoader _rigLoader;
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
    private readonly List<PickupState> _interactables = new();
    private readonly List<DestructibleState> _destructibles = new();
    private readonly HashSet<int> _completedForceMoveRefs = new();
    private readonly Dictionary<int, MoverVisual> _moversByRef = new();
    private readonly Dictionary<Rid, int> _moverRefByBodyRid = new();
    private readonly List<SetpieceRigState> _setpieces = new();
    private readonly Dictionary<int, SetpieceRigState> _setpiecesByRef = new();
    private readonly Dictionary<string, List<SetpieceRigState>> _setpiecesByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Vector3> _liveMarkerPositions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _markerKeysByRef = new();
    private readonly Dictionary<string, float> _liveMarkerYaws = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Node3D>> _dynamicNodesByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _dynamicRefsByLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RootMotionTrack?> _rootMotionTrackCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, RuntimeLightState> _lightStatesByRef = new();
    private readonly Dictionary<string, List<int>> _lightRefsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Light3D, AnimatedLightState> _animatedLights = new();
    private readonly Dictionary<long, (Light3D Node, int LightRef)> _effectLights = new();
    private readonly Dictionary<long, Node3D> _effectMeshes = new();
    private readonly Dictionary<long, Node3D> _effectBoneAnchors = new();
    private readonly Dictionary<Node3D, SpotLight3D> _cameraSpotlights = new();
    private readonly Dictionary<int, MoverState> _lastMoverStates = new();
    private readonly List<long> _startedSequenceIdsThisAction = new();
    private readonly Predicate<WorldActionRequest> _isWaitingForAction;
    private readonly Dictionary<(int ScriptRef, int ActionRef), (WorldActionRequest Request, long[] SequenceIds)> _sequenceWaits = new();
    private readonly HashSet<string> _completedGoals = new(StringComparer.OrdinalIgnoreCase);
    private int _nextDynamicActorRef = -100;
    private readonly HashSet<int> _dispatchedWorldActions = new();
    private readonly HashSet<int> _insideTriggers = new();
    private readonly HashSet<int> _triggerRefs = new();
    private readonly HashSet<string> _triggeredOnce = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, int> _triggerEnterCounts = new();
    private readonly List<(OmniLight3D Light, float Remaining)> _tempSparks = new();

    private string _activeSoundZone = "";
    private float _bobTime;
    private double _activeRadioLogRemaining;
    private double? _activeRadioLogDuration;
    private string? _activeRadioLogSubtitle;
    private RadioLogPlaybackRequest? _dispatchingRadioLog;
    private RadioLogAndViewTriggerSnapshot? _pendingStoryRestore;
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
    private readonly List<int> _projectorDimmedLightRefs = new();
    private bool _projectorCabinDimmed;
    private string? _lastProjectorSlideKey;
    private readonly ClassDefaultsReader _classDefaults;
    private readonly Dictionary<(UnrealPackage Package, string OuterName), IReadOnlyDictionary<string, IReadOnlyList<AnimationEffectNotify>>> _setpieceNotifyCache = new();
    private readonly Dictionary<(UnrealPackage Package, int Index), Color[]?> _externalLightPaletteCache = new();
    private readonly Dictionary<int, List<(MeshInstance3D Instance, int SurfaceIndex, bool ForceTwoSided)>> _dynamicMaterialTargets = new();
    private readonly Dictionary<string, List<int>> _materialSequenceRefsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _materialSwitchRefsByKey = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<AliveVisualSpawnBinding>>? _aliveBindingsBySource;

    public LevelScriptRuntime ScriptRuntime { get; }
    public DiagnosticEventRingBuffer DiagnosticsBuffer { get; } = new();
    public string ActiveSoundZone => _activeSoundZone;
    public string? ActiveRadioLogSummary { get; private set; }
    public PlayerInventoryDirector InventoryDirector { get; }
    public CutsceneDirector CutsceneDirector { get; }
    public SceneChoreographyDirector ChoreographyDirector { get; }
    public ActorStateDirector ActorStateDirector { get; }
    public VolumeStateDirector VolumeDirector { get; }
    public AtmosphereDirector AtmosphereDirector { get; }
    public SecurityCameraRig SecurityCameras { get; }
    public RadioLogAndViewTriggerDirector StoryDirector { get; }
    public RootMotionLibrary RootMotionLibrary { get; }
    public MoverControllerCore MoverController { get; }
    public WorldEffectsDirector EffectsDirector { get; }
    public PackageEmitterPlayer PackageEmitters { get; }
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
    public int AliveSpawnCount { get; private set; }
    public int AnimatedSetpieceCount => _setpieces.Count;
    public int MoverCount => _moversByRef.Count;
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
        GltfRigLoader rigLoader,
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
        _sharedStaticMeshes = sharedStaticMeshes;
        _sharedStaticShapes = sharedStaticShapes;
        _sharedSkeletalMeshes = sharedSkeletalMeshes;
        _rigLoader = rigLoader;
        _matFactory = matFactory;
        _audio = audio;
        _playerState = playerState;
        _toast = toast;
        _scriptLabelsByRef = level.ScriptGraph.Scripts.ToDictionary(s => s.ExportRef,
            s => string.IsNullOrWhiteSpace(s.Label) ? s.Name : s.Label);

        InventoryDirector = new PlayerInventoryDirector(playerState, handProfile);
        InventoryDirector.InventoryReceived += OnInventoryReceived;

        foreach (var d in level.Destructibles)
            _destructibles.Add(new DestructibleState(d));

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
        CutsceneDirector = new CutsceneDirector(Localization, Directory.Exists(contentDir) ? contentDir : null,
            RootMotionLibrary.GetAnimationDuration, config);
        CutsceneDirector.SequenceStarted += OnCutsceneSequenceStarted;
        CutsceneDirector.SequenceStopped += OnCutsceneSequenceStopped;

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
        ChoreographyDirector.ForcedPlayerMoveRequested += req => ForcedPlayerMoveRequested?.Invoke(req);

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
        StoryDirector.RadioLogStarted += OnRadioLogStarted;
        StoryDirector.ViewTriggerFired += OnViewTriggerFired;
        StoryDirector.SetHudHidden(ChoreographyDirector.IsHudHidden);
        ChoreographyDirector.HudDisplayStateChanged += StoryDirector.SetHudHidden;

        EffectsCatalog = level.PlayerHandEffectsCatalog ?? EffectsCatalogReader.Read(level.Package, classDefaults);
        _audio.SetEffectsCatalog(EffectsCatalog);
        EffectsDirector = new WorldEffectsDirector(EffectsCatalog, OnSoundEffectRequested, level.EffectEmitters);
        PackageEmitters = new PackageEmitterPlayer(levelRoot);
        EffectsRenderer = new WorldEffectsRenderer(levelRoot, PackageEmitters, level.EffectEmitters);
        PackageEmitters.BuildPlacedEmitters(level, matFactory, sharedStaticMeshes);
        EffectsDirector.VisualEffectStarted += OnVisualEffectStarted;
        EffectsDirector.VisualEffectStopped += OnVisualEffectStopped;
        EffectsDirector.SoundEffectStopRequested += _audio.StopWorldSound;
        EffectsDirector.ScreenWaterEffectTriggered += tag => ScreenWaterEffectTriggered?.Invoke(tag);

        _runtimeRoot = new Node3D { Name = "InteractiveRuntime" };
        levelRoot.AddChild(_runtimeRoot);

        foreach (var (key, marker) in level.MarkersByLabel)
        {
            _liveMarkerPositions[key] = ToGodot(marker.Position);
            _markerKeysByRef.TryAdd(marker.ActorExportRef, key);
            _liveMarkerYaws[key] = marker.YawRadians;
        }

        BuildDoors();
        BuildInteractables();
        BuildSetpieces();
        SecurityCameras = new(level, classDefaults, RootMotionLibrary, _runtimeRoot, _actorNodes, _matFactory);
        ActorStateDirector.VisionChanged += SecurityCameras.SetVision;
        BuildAliveSpawns();
        InitializeLights();
        MaterialDirector.MaterialSequenceFrameChanged += OnMaterialSequenceFrameChanged;
        MaterialDirector.MaterialSwitchChanged += OnMaterialSwitchChanged;
        MaterialDirector.SkinOverrideChanged += OnSkinOverrideChanged;
        MaterialDirector.ProjectorStateChanged += UpdateProjector35mmVisuals;
        InitializeDynamicMaterials();

        var movers = ScriptableMoverReader.Read(level.Package, classDefaults);
        MoverController = new MoverControllerCore(movers);
        BuildMovers(movers);
        var propSurfaces = new ScriptedPropSurfaces(level, actorNodes, sharedStaticShapes, _runtimeRoot, _moversByRef.ContainsKey);
        // Build the detached surfaces during load. Their collision layers become active
        // when the first scripted force requests them.
        if (level.PropForces.Count > 0 && level.PhysicalProps.Count > 0)
            propSurfaces.Prepare();
        _propDynamics = new ScriptedPropDynamics(level, actorNodes, player, propSurfaces);

        ScriptRuntime = LevelScriptRuntime.FromPackage(level.Package, this, level.MapName, classDefaults);
        _isWaitingForAction = ScriptRuntime.IsWaitingForWorldAction;
        ScriptRuntime.MessagePublished += (time, messageClass, senderLabel, sourceRef) =>
            DiagnosticsBuffer.RecordWorldMessage(time, "Message", messageClass, senderLabel,
                sourceRef is int actorRef ? $"Source export {actorRef}" : "");
        MoverController.MoverReachedKey += OnMoverReachedKey;
    }

    internal void RecordToast(string message) =>
        DiagnosticsBuffer.RecordWorldMessage(ScriptRuntime.TimeSeconds, "Toast", "", "", message);

    private void ShowToast(string message)
    {
        RecordToast(message);
        _toast(message);
    }

    private void InitializeLights()
    {
        var placementByRef = new Dictionary<int, ActorPlacementMetadata>(_level.PlacementMetadata.Count);
        foreach (var meta in _level.PlacementMetadata)
            placementByRef.TryAdd(meta.Actor.Index, meta);

        void RegisterLightKey(string? key, int exportRef)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Equals("None", StringComparison.OrdinalIgnoreCase))
                return;
            string trimmed = key.Trim();
            if (!_lightRefsByKey.TryGetValue(trimmed, out var refs))
                _lightRefsByKey[trimmed] = refs = new List<int>(2);
            if (!refs.Contains(exportRef))
                refs.Add(exportRef);
        }

        var zonesByNumber = new Dictionary<int, ZoneAtmosphereProfile>(_level.Zones.Count);
        foreach (var z in _level.Zones)
            if (z.ZoneNumber >= 0) zonesByNumber.TryAdd(z.ZoneNumber, z);

        foreach (var l in _level.Lights)
        {
            RegisterLightKey(l.ActorName, l.ActorExportRef);
            RegisterLightKey(l.AttachTag, l.ActorExportRef);

            bool isTriggerLight = false;
            if (placementByRef.TryGetValue(l.ActorExportRef, out var meta))
            {
                isTriggerLight = meta.ClassName.Contains("TriggerLight", StringComparison.OrdinalIgnoreCase);
                RegisterLightKey(meta.Label, l.ActorExportRef);
                RegisterLightKey(meta.Actor.Name, l.ActorExportRef);
                var props = meta.EffectiveProperties.Properties;
                RegisterLightKey(props.GetString("Tag"), l.ActorExportRef);
                RegisterLightKey(props.GetString("Group"), l.ActorExportRef);
            }

            bool isDirectional = l.Kind == LevelLightKind.Directional;
            bool isSpot = !isDirectional && (l.Kind == LevelLightKind.Spot || l.ProjectionTextureRef > 0);
            bool isLongVistaLight = !isDirectional && GodotLevelBuilder.IsLongVistaLight(l, _level.Zones, zonesByNumber);
            float energyScale = isLongVistaLight
                ? Ue2PbrMaterialRules.ComputeLongVistaEnergyMultiplier(isSpot)
                : 1f;
            float baseEnergy = (isDirectional
                ? GodotLevelBuilder.DirectionalEnergy(l.Brightness)
                : (isSpot ? GodotLevelBuilder.SpotEnergy(l.Brightness) : GodotLevelBuilder.OmniEnergy(l.Brightness))) * energyScale;
            bool initialEnabled = l.LightType != 0 && l.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;
            var color = new Color(l.Color.Rf, l.Color.Gf, l.Color.Bf);
            float seed = 0f;

            var st = new RuntimeLightState(l, isSpot, isTriggerLight, baseEnergy, color, seed,
                TryExtractLightPalette(l.PaletteTextureRef), energyScale);
            if (_actorNodes.TryGetValue(l.ActorExportRef, out var nodes))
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
                ApplyAnimatedLightFrame(l.ActorExportRef, st, 0f);
            else
                _builtLevel?.SetBoundMaterialLightState(l.ActorExportRef, initialEnabled, l.Brightness, color);
        }
    }

    private void ResetLightsToInitial()
    {
        foreach (var (_, (node, lightRef)) in _effectLights)
        {
            _lightStatesByRef.Remove(lightRef);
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

        foreach (var (lightRef, st) in _lightStatesByRef)
        {
            var l = st.Data;
            st.DimMultiplier = 1f;
            st.LightType = l.LightType;
            st.Brightness = l.Brightness;
            st.LightColor = new Color(l.Color.Rf, l.Color.Gf, l.Color.Bf);
            st.Period = l.LightPeriod;
            st.Phase = l.LightPhase;
            st.BaseEnergy = (st.IsDirectional
                ? GodotLevelBuilder.DirectionalEnergy(l.Brightness)
                : (st.IsSpot ? GodotLevelBuilder.SpotEnergy(l.Brightness) : GodotLevelBuilder.OmniEnergy(l.Brightness))) * st.EnergyScale;
            bool enabled = l.LightType != 0 && l.Brightness > Ue2PbrMaterialRules.DormantLightBrightnessThreshold;

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                lt.LightColor = st.LightColor;
                lt.ShadowEnabled = st.IsDirectional || l.CastShadows;
                lt.Visible = enabled;
                lt.LightEnergy = enabled ? st.BaseEnergy : 0f;
            }
            _builtLevel?.SetBoundMaterialLightState(lightRef, enabled, l.Brightness, st.LightColor);
        }
    }

    public RootMotionTrack? TryGetRootMotionTrack(string? clipName)
    {
        if (string.IsNullOrWhiteSpace(clipName)) return null;
        string key = clipName.Trim();
        if (_rootMotionTrackCache.TryGetValue(key, out var cached))
            return cached;

        if (!RootMotionLibrary.TryGetClip(key, out var clip) ||
            clip.Samples.Count < 2 || clip.DurationSeconds <= 0.001f)
        {
            _rootMotionTrackCache[key] = null;
            return null;
        }

        var s0 = clip.Samples[0];
        var keyframes = new List<RootMotionKeyframe>(clip.Samples.Count);
        float maxDistSq = 0f;
        float maxYawAbs = 0f;
        float prevTime = -1f;
        foreach (var s in clip.Samples)
        {
            float t = Math.Clamp(s.TimeSeconds, 0f, clip.DurationSeconds);
            if (t <= prevTime) continue;
            var dp = s.PositionMeters - s0.PositionMeters;
            // HavokRootMotionReader stores UnrealCoords.ToGodotPoint((hx, hy, hz)) = (UE_X, UE_Z, UE_Y) in meters.
            // RootMotionTrack expects Godot-local space (Right +X = UE_Y, Up +Y = UE_Z, Forward -Z = -UE_X).
            var localOffset = new System.Numerics.Vector3(dp.Z, dp.Y, -dp.X);
            float localYaw = s.YawRadians - s0.YawRadians;
            maxDistSq = MathF.Max(maxDistSq, localOffset.LengthSquared());
            maxYawAbs = MathF.Max(maxYawAbs, MathF.Abs(localYaw));
            keyframes.Add(new RootMotionKeyframe(t, localOffset, localYaw));
            prevTime = t;
        }

        RootMotionTrack? track = (keyframes.Count >= 2 && (maxDistSq > 0.02f * 0.02f || maxYawAbs > 0.015f))
            ? new RootMotionTrack(clip.ClipName, clip.DurationSeconds, keyframes)
            : null;
        _rootMotionTrackCache[key] = track;
        return track;
    }

    private void BuildSetpieces()
    {
        var aliveSourceClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in _level.AliveVisualSpawnBindings)
        {
            if (!string.IsNullOrWhiteSpace(b.SourceClassName))
                aliveSourceClasses.Add(b.SourceClassName);
        }
        foreach (var b in _level.SpawnedVisualSpawnBindings)
        {
            if (!string.IsNullOrWhiteSpace(b.SourceClassName))
                aliveSourceClasses.Add(b.SourceClassName);
        }

        foreach (var sk in _level.PlacedSkeletalInstances)
        {
            if (sk.ClassName.Contains("DeadBody", StringComparison.OrdinalIgnoreCase))
                continue;

            string meshHint = sk.MeshReference is { } mr
                ? mr.Package.GetFullName(mr.Index)
                : _level.Package.GetFullName(sk.SkeletalMeshRef);

            var basis = new Basis(ToGodot(sk.BasisX), ToGodot(sk.BasisY), ToGodot(sk.BasisZ));
            if (MathF.Abs(basis.Determinant()) < 1e-6f) basis = Basis.Identity;
            var spawnPos = ToGodot(sk.Position);

            Node3D setpieceRoot;
            GltfRigLoader.RigInstance? rig = null;
            AnimationPlayer? animPlayer = null;
            NativeRigPlayer? nativeRig = null;
            NativeSetpieceAnimation? nativeAnimation = null;
            HavokSkeleton? nativeSkeleton = null;
            string? firstStepClip = sk.ScriptedSequenceSteps.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.AnimationName))?.AnimationName;
            string? startingPose = sk.ScriptedSequenceSteps.Count == 0 ? sk.StartingPoseAnimation : null;
            var nativeClipSource = sk.MeshReference;
            var nativeVisualOffset = sk.VisualMeshOriginMeters is { } visualOrigin ? -ToGodot(visualOrigin) : Vector3.Zero;
            bool isWildlife = meshHint.Contains("FishSchool", StringComparison.OrdinalIgnoreCase) ||
                              meshHint.Contains("Squid", StringComparison.OrdinalIgnoreCase) ||
                              meshHint.Contains("Whale", StringComparison.OrdinalIgnoreCase) ||
                              sk.ClassName.Contains("FishSchool", StringComparison.OrdinalIgnoreCase) ||
                              sk.ClassName.Contains("AnimatedDecor", StringComparison.OrdinalIgnoreCase) ||
                              sk.ClassName.Contains("Int_Crab", StringComparison.OrdinalIgnoreCase);
            bool isAmbient = isWildlife ||
                             meshHint.Contains("InteriorWires", StringComparison.OrdinalIgnoreCase) ||
                             meshHint.Contains("SecCamera", StringComparison.OrdinalIgnoreCase);
            bool isHumanoidRig = meshHint.Contains("Agg_", StringComparison.OrdinalIgnoreCase) ||
                                 meshHint.Contains("Aggressor", StringComparison.OrdinalIgnoreCase) ||
                                 meshHint.Contains("Gatherer", StringComparison.OrdinalIgnoreCase) ||
                                 meshHint.Contains("Bouncer", StringComparison.OrdinalIgnoreCase) ||
                                 meshHint.Contains("Protector", StringComparison.OrdinalIgnoreCase) ||
                                 meshHint.Contains("Rosie", StringComparison.OrdinalIgnoreCase);

            SkeletalMeshData? levelSkelMesh = sk.SkeletalMeshRef > 0 ? _level.SkeletalMeshes.GetValueOrDefault(sk.SkeletalMeshRef) : null;
            bool allowMeshless = sk.Attachments.Count > 0 || aliveSourceClasses.Contains(sk.ClassName);
            if (sk.MeshReference is { } nativeSource &&
                NativeRigPlayer.TryCreate(nativeSource, _level, _matFactory, levelSkelMesh, sk.MaterialOverrideRefs,
                    allowMeshless, castShadows: true, resolveRagdollPair: true, name: $"NativeRig_{sk.Label ?? sk.ActorName}") is { } createdNative)
            {
                if (sk.VisualMeshOriginMeters is null && isHumanoidRig && createdNative.MinY >= -0.15f)
                    spawnPos += Vector3.Down * 0.86f;

                var wrapperRoot = new Node3D
                {
                    Name = $"Setpiece_{sk.Label ?? sk.ActorName}",
                    Transform = new Transform3D(basis, spawnPos),
                    Visible = sk.Visible
                };
                createdNative.Root.Position = nativeVisualOffset;
                wrapperRoot.AddChild(createdNative.Root);
                _runtimeRoot.AddChild(wrapperRoot);

                int mountedAtt = 0;
                foreach (var att in sk.Attachments)
                {
                    ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                        ? sm
                        : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
                    if (attMesh is null) continue;
                    if (createdNative.AttachMeshToSocket(
                            att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset,
                            $"SetpieceAtt_{att.SocketName}", attachmentLabel: att.Label,
                            shouldCollide: att.ShouldCollide) is not null)
                    {
                        mountedAtt++;
                        SetpieceAttachmentCount++;
                    }
                }

                if (mountedAtt > 0 && createdNative.Mesh?.Mesh is { } rigMesh)
                {
                    var sz = rigMesh.GetAabb().Size;
                    int tinyAxes = (sz.X < 0.14f ? 1 : 0) + (sz.Y < 0.14f ? 1 : 0) + (sz.Z < 0.14f ? 1 : 0);
                    if (tinyAxes >= 2) createdNative.Mesh.Visible = false;
                }

                var initialClip = NativeAnimationResolver.ResolveInitialSetpieceClip(
                    createdNative.Rig.Clips, startingPose, firstStepClip, isAmbient);
                if (initialClip is not null)
                {
                    if (isAmbient && sk.Visible &&
                        (isWildlife || startingPose is null || startingPose.Contains("Loop", StringComparison.OrdinalIgnoreCase)))
                        createdNative.Play(initialClip.Name, loop: true, blendSeconds: 0f, allowPartial: false);
                    else
                        createdNative.Park(initialClip.Name, 0.0, allowPartial: false);
                }

                nativeRig = createdNative;
                setpieceRoot = wrapperRoot;
                if (!RootMotionLibrary.TryGetInitialConstantPose(meshHint, firstStepClip, out nativeSkeleton))
                    RootMotionLibrary.TryGetSkeleton(meshHint, out nativeSkeleton);
            }
            else
            {
                string? glbRel = _rigLoader.Catalog.TryResolveGlbPathForMesh(meshHint);
                if (!string.IsNullOrWhiteSpace(glbRel))
                {
                    string fullPath = Path.Combine(_rigLoader.CacheRoot, glbRel.Replace('/', Path.DirectorySeparatorChar));
                    rig = _rigLoader.InstantiateGlb(fullPath, _level, _matFactory, normalizeMeters: true, applySdkFlip: true);
                }

                var legacyNativeClipSource = startingPose is not null && sk.Attachments.Count == 0 ? sk.MeshReference : null;
                if (rig is not null)
                {
                    var legacyOffset = isHumanoidRig && rig.MinY >= -0.15f ? Vector3.Down * 0.86f : Vector3.Zero;
                    if (sk.VisualMeshOriginMeters is { } origin)
                        rig.ModelRoot.Position -= ToGodot(origin) + basis.Inverse() * legacyOffset;
                    spawnPos += legacyOffset;
                    rig.Root.Name = $"Setpiece_{sk.Label ?? sk.ActorName}";
                    rig.Root.Transform = new Transform3D(basis, spawnPos);
                    rig.Root.Visible = sk.Visible;
                    _runtimeRoot.AddChild(rig.Root);

                    foreach (var att in sk.Attachments)
                    {
                        ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                            ? sm
                            : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
                        if (attMesh is null) continue;
                        if (GltfRigLoader.AttachMeshToSocket(
                                rig, att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset, $"SetpieceAtt_{att.SocketName}") is not null)
                        {
                            SetpieceAttachmentCount++;
                        }
                    }

                    var cachedStartingPose = rig.Player is { } cachedPlayer && startingPose is not null
                        ? GltfRigLoader.ResolveAnimName(cachedPlayer, startingPose, allowPartial: false)
                        : null;
                    if (cachedStartingPose is null && legacyNativeClipSource is { } source && startingPose is { } parkedClip &&
                        NativeSetpieceAnimation.TryCreate(source, parkedClip, _level, _matFactory) is { } animated)
                    {
                        nativeAnimation = animated;
                        animPlayer = animated.Player;
                        rig.ModelRoot.Visible = false;
                        animated.Root.Position = nativeVisualOffset;
                        rig.Root.AddChild(animated.Root);
                        ParkSetpiecePose(animated.Player, parkedClip);
                    }
                    else if (rig.Player is { } player)
                    {
                        animPlayer = player;
                        string? resolved = cachedStartingPose ?? _rigLoader.ResolveInitialAnimation(rig, meshHint, firstStepClip);
                        if (resolved is not null && isAmbient && sk.Visible && (isWildlife || cachedStartingPose is null))
                            GltfRigLoader.PlayClip(player, resolved, loop: true, blendSeconds: 0f);
                        else if (resolved is not null)
                            ParkSetpiecePose(player, resolved);
                    }

                    setpieceRoot = rig.Root;
                }
                else
                {
                    ArrayMesh? nativeSkelMesh = sk.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(sk.SkeletalMeshRef, out var nsm)
                        ? nsm
                        : null;
                    bool needsNativeSetpiece = nativeSkelMesh is not null ||
                                               sk.Attachments.Count > 0 ||
                                               aliveSourceClasses.Contains(sk.ClassName) ||
                                               !string.IsNullOrWhiteSpace(sk.AttachTag) ||
                                               sk.ScriptedSequenceSteps.Count > 0;
                    if (!needsNativeSetpiece) continue;

                    var nativeRoot = new Node3D
                    {
                        Name = $"Setpiece_{sk.Label ?? sk.ActorName}",
                        Transform = new Transform3D(basis, spawnPos),
                        Visible = sk.Visible
                    };
                    _runtimeRoot.AddChild(nativeRoot);
                    if (!RootMotionLibrary.TryGetInitialConstantPose(meshHint, firstStepClip, out var resolvedSkeleton))
                        RootMotionLibrary.TryGetSkeleton(meshHint, out resolvedSkeleton);

                    int mountedNativeAtt = 0;
                    var visualOffset = nativeVisualOffset;
                    foreach (var att in sk.Attachments)
                    {
                        ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                            ? sm
                            : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
                        if (attMesh is null) continue;
                        var attachmentTransform = ComposeNativeBoneTransform(
                            resolvedSkeleton, att.SocketName, att.LocationOffsetMeters, att.RotationOffset);
                        attachmentTransform.Origin += visualOffset;
                        nativeRoot.AddChild(new MeshInstance3D
                        {
                            Name = $"SetpieceAtt_{att.SocketName}",
                            Mesh = attMesh,
                            Transform = attachmentTransform
                        });
                        mountedNativeAtt++;
                        SetpieceAttachmentCount++;
                    }

                    if (legacyNativeClipSource is { } source && startingPose is { } parkedClip &&
                        NativeSetpieceAnimation.TryCreate(source, parkedClip, _level, _matFactory) is { } animated)
                    {
                        nativeAnimation = animated;
                        animPlayer = animated.Player;
                        animated.Root.Position = visualOffset;
                        nativeRoot.AddChild(animated.Root);
                        ParkSetpiecePose(animated.Player, parkedClip);
                    }
                    else if (nativeSkelMesh is not null)
                    {
                        var sz = nativeSkelMesh.GetAabb().Size;
                        int tinyAxes = (sz.X < 0.14f ? 1 : 0) + (sz.Y < 0.14f ? 1 : 0) + (sz.Z < 0.14f ? 1 : 0);
                        if (mountedNativeAtt == 0 || tinyAxes < 2)
                        {
                            nativeRoot.AddChild(new MeshInstance3D
                            {
                                Name = "NativeMesh",
                                Mesh = nativeSkelMesh,
                                Position = visualOffset
                            });
                        }
                    }

                    setpieceRoot = nativeRoot;
                    nativeSkeleton = resolvedSkeleton;
                }
            }

            // Replace static fallback MeshInstance3D in _actorNodes so visibility and mover bindings control setpieceRoot cleanly.
            if (_actorNodes.TryGetValue(sk.ActorExportRef, out var existing))
            {
                foreach (var n in existing)
                    if (n is MeshInstance3D mi && GodotObject.IsInstanceValid(mi))
                        mi.Visible = false;
                existing.Add(setpieceRoot);
            }
            else
            {
                _actorNodes[sk.ActorExportRef] = new List<Node3D> { setpieceRoot };
            }

            string label = sk.Label ?? sk.ActorName;
            float baseYaw = MathF.Atan2(-basis.Column0.X, -basis.Column0.Z);
            var state = new SetpieceRigState(
                sk.ActorExportRef, label, sk.ClassName, meshHint, setpieceRoot, rig, animPlayer,
                basis, baseYaw, isChildAttachment: false, isAmbient, sk.ScriptedSequenceSteps, nativeSkeleton)
            {
                IsWildlife = isWildlife,
                UseExactClipNames = startingPose is not null,
                StartingPoseAnimation = startingPose,
                NativeClipSource = nativeClipSource,
                NativeVisualOffset = nativeVisualOffset,
                NativeRig = nativeRig,
                NativeAnimation = nativeAnimation
            };
            if (!sk.Visible)
                SetCollisionShapesDisabledRecursive(setpieceRoot, true);
            RegisterSetpieceState(state, sk.Label, sk.ActorName, sk.Tag);
        }
    }

    private void BuildAliveSpawns()
    {
        if (_level.AliveVisualSpawnBindings.Count == 0 && _level.SpawnedVisualSpawnBindings.Count == 0) return;

        var bindingsBySource = new Dictionary<string, List<AliveVisualSpawnBinding>>(StringComparer.OrdinalIgnoreCase);
        void AddBindingGroup(IReadOnlyList<AliveVisualSpawnBinding> sourceBindings)
        {
            foreach (var b in sourceBindings)
            {
                if (string.IsNullOrWhiteSpace(b.SourceClassName)) continue;
                if (!bindingsBySource.TryGetValue(b.SourceClassName, out var list))
                    bindingsBySource[b.SourceClassName] = list = new List<AliveVisualSpawnBinding>(4);
                list.Add(b);
            }
        }
        AddBindingGroup(_level.AliveVisualSpawnBindings);
        AddBindingGroup(_level.SpawnedVisualSpawnBindings);
        _aliveBindingsBySource = bindingsBySource;

        // Snapshot initially placed setpieces so recursive Alive/Spawned bindings resolve cleanly.
        var initialSetpieces = _setpieces.ToArray();
        foreach (var sp in initialSetpieces)
        {
            AttachAliveSpawnsRecursive(sp, bindingsBySource, depth: 0);
            if (!sp.Root.Visible)
                SetCollisionShapesDisabledRecursive(sp.Root, true);
        }
    }

    private void AttachAliveSpawnsRecursive(
        SetpieceRigState parent,
        Dictionary<string, List<AliveVisualSpawnBinding>> bindingsBySource,
        int depth)
    {
        if (depth >= 3 || string.IsNullOrWhiteSpace(parent.ClassName)) return;
        if (!bindingsBySource.TryGetValue(parent.ClassName, out var bindings)) return;

        foreach (var binding in bindings)
        {
            string label = !string.IsNullOrWhiteSpace(binding.SpawnedLabel) ? binding.SpawnedLabel : binding.EffectClassName;
            string meshHint = binding.SkeletalMeshReference is { } smr
                ? smr.Package.GetFullName(smr.Index)
                : (binding.SkeletalMeshRef > 0 && _level.SkeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var skm)
                    ? skm.Name
                    : binding.EffectClassName);

            if (binding.IsSpawnedLight)
            {
                AttachSpawnedLight(parent, binding, label);
                if (binding.SkeletalMeshRef == 0 && binding.StaticMeshRef == 0)
                    continue;
            }

            if (binding.SkeletalMeshRef == 0 && binding.StaticMeshRef == 0 && parent.Root.Visible)
            {
                string fxClassLeaf = binding.EffectClassName[(binding.EffectClassName.LastIndexOf('.') + 1)..];
                if ((_level.EffectEmitters.TryGetValue(binding.EffectClassName, out var emTemplate) ||
                     _level.EffectEmitters.TryGetValue(fxClassLeaf, out emTemplate)) &&
                    emTemplate.SubEmitters.Count > 0)
                {
                    var fxAnchor = new Node3D { Name = $"AliveFx_{label}" };
                    AttachAliveChildNode(parent, binding, fxAnchor, $"AliveFx_{label}", label);
                    Vector3 worldPos = fxAnchor.IsInsideTree() ? fxAnchor.GlobalPosition : parent.Root.GlobalPosition;
                    PackageEmitters.SpawnEffectEmitter(
                        binding.EffectClassName, emTemplate, worldPos, fxAnchor, binding.AttachToSource, --_nextDynamicActorRef);
                    AliveSpawnCount++;
                    continue;
                }
            }

            bool isCollisionOnly = binding.EffectClassName.Contains("Collision", StringComparison.OrdinalIgnoreCase) ||
                                   label.Contains("Collision", StringComparison.OrdinalIgnoreCase);

            // A parked spawned rig drives its own skinned mesh and any children attached to its bones.
            string? attachedRigPose = binding.StartingPoseAnimation is { } authoredPose &&
                bindingsBySource.TryGetValue(binding.EffectClassName, out var children) &&
                children.Any(child => child.AttachToSource && !string.IsNullOrWhiteSpace(child.AttachmentBone))
                ? authoredPose : null;

            // Prefer native installed rig for animated alive/spawned rigs (e.g. Wel_BatDoor, wel_radioanim, InteriorWiresAnim).
            var skeletalSource = binding.SkeletalMeshReference ??
                (binding.SkeletalMeshRef > 0 && _level.SkeletalMeshes.ContainsKey(binding.SkeletalMeshRef)
                    ? new PackageObjectReference(_level.Package, binding.SkeletalMeshRef)
                    : null);
            if (!isCollisionOnly && skeletalSource is { } aliveSource &&
                NativeRigPlayer.TryCreate(aliveSource, _level, _matFactory,
                    binding.SkeletalMeshRef > 0 ? _level.SkeletalMeshes.GetValueOrDefault(binding.SkeletalMeshRef) : null,
                    binding.DefaultSkinMaterialRefs, allowMeshless: false, castShadows: true,
                    resolveRagdollPair: true, name: $"AliveRig_{label}") is { } childNative)
            {
                bool isAmbientAlive = meshHint.Contains("InteriorWires", StringComparison.OrdinalIgnoreCase) ||
                                      meshHint.Contains("FishSchool", StringComparison.OrdinalIgnoreCase);
                AttachAliveChildNode(parent, binding, childNative.Root, $"Alive_{label}", label);
                var initialClip = NativeAnimationResolver.ResolveInitialSetpieceClip(
                    childNative.Rig.Clips, attachedRigPose ?? binding.StartingPoseAnimation, null, isAmbientAlive);
                if (initialClip is not null)
                {
                    if (isAmbientAlive && attachedRigPose is null)
                        childNative.Play(initialClip.Name, loop: true, blendSeconds: 0f, allowPartial: false);
                    else
                        childNative.Park(initialClip.Name, 0.0, allowPartial: false);
                }

                int dynRef = RegisterDynamicNode(label, childNative.Root);
                if (!string.Equals(binding.EffectClassName, label, StringComparison.OrdinalIgnoreCase))
                    RegisterDynamicAlias(binding.EffectClassName, childNative.Root, dynRef);

                RootMotionLibrary.TryGetSkeleton(meshHint, out var aliveNativeSkeleton);
                var childState = new SetpieceRigState(
                    dynRef, label, binding.EffectClassName, meshHint, childNative.Root, null, null,
                    Basis.Identity, 0f, isChildAttachment: true, isAmbientLoop: isAmbientAlive,
                    nativeSkeleton: aliveNativeSkeleton)
                {
                    NativeRig = childNative,
                    UseExactClipNames = attachedRigPose is not null,
                    StartingPoseAnimation = attachedRigPose ?? binding.StartingPoseAnimation,
                    NativeClipSource = aliveSource
                };
                RegisterSetpieceState(childState, label, binding.SpawnedLabel, binding.EffectClassName);
                AliveSpawnCount++;

                AttachAliveSpawnsRecursive(childState, bindingsBySource, depth + 1);
                childNative.SyncBoneAttachments();
                parent.NativeRig?.SyncBoneAttachments();
                continue;
            }

            string? glbRel = _rigLoader.Catalog.TryResolveGlbPathForMesh(meshHint)
                          ?? _rigLoader.Catalog.TryResolveGlbPathForMesh(binding.EffectClassName);

            if (!string.IsNullOrWhiteSpace(glbRel))
            {
                string fullPath = Path.Combine(_rigLoader.CacheRoot, glbRel.Replace('/', Path.DirectorySeparatorChar));
                var childRig = _rigLoader.InstantiateGlb(fullPath, _level, _matFactory, normalizeMeters: true, applySdkFlip: true);
                if (childRig is null) continue;

                childRig.Root.Name = $"AliveRig_{label}";
                string? defaultClip = attachedRigPose ?? _rigLoader.Catalog.TryResolveActorClip(meshHint, null)?.Name
                                   ?? (childRig.ClipNames.Count > 0 ? childRig.ClipNames[0] : null);
                if (childRig.Player is not null && !string.IsNullOrEmpty(defaultClip) &&
                    GltfRigLoader.ResolveAnimName(childRig.Player, defaultClip,
                        allowPartial: attachedRigPose is null) is { } resolved)
                {
                    ParkSetpiecePose(childRig.Player, resolved);
                }

                AttachAliveChildNode(parent, binding, childRig.Root, $"Alive_{label}", label);

                int dynRef = RegisterDynamicNode(label, childRig.Root);
                if (!string.Equals(binding.EffectClassName, label, StringComparison.OrdinalIgnoreCase))
                    RegisterDynamicAlias(binding.EffectClassName, childRig.Root, dynRef);

                var childState = new SetpieceRigState(
                    dynRef, label, binding.EffectClassName, meshHint, childRig.Root, childRig, childRig.Player,
                    Basis.Identity, 0f, isChildAttachment: true, isAmbientLoop: false)
                {
                    StartingPoseAnimation = attachedRigPose
                };
                RegisterSetpieceState(childState, label, binding.SpawnedLabel, binding.EffectClassName);
                AliveSpawnCount++;

                AttachAliveSpawnsRecursive(childState, bindingsBySource, depth + 1);
                continue;
            }

            ArrayMesh? nativeSkeletalFallback = binding.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var skFallback)
                ? skFallback
                : null;
            // Skeletal actors inherit Actor's default Cube256Diameter StaticMesh; prefer SkeletalMeshRef whenever present.
            ArrayMesh? fallbackMesh = !isCollisionOnly
                ? (nativeSkeletalFallback
                    ?? (binding.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(binding.StaticMeshRef, out var sm) ? sm : null))
                : null;
            ConcavePolygonShape3D? colShape = nativeSkeletalFallback is null && binding.StaticMeshRef > 0 && _sharedStaticShapes.TryGetValue(binding.StaticMeshRef, out var cs)
                ? cs
                : null;
            if (fallbackMesh is null && colShape is null && !bindingsBySource.ContainsKey(binding.EffectClassName))
                continue;

            bool isInteractive = IsInteractiveSpawnBinding(binding, label);
            var holder = new Node3D { Name = $"AliveProp_{label}" };
            NativeSetpieceAnimation? childAnimation = null;
            MeshInstance3D? spawnedStaticMeshInstance = null;
            if (!isCollisionOnly && attachedRigPose is { } parkedClip &&
                binding.SkeletalMeshReference is { } source && _level.SkeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var levelMesh))
            {
                childAnimation = NativeSetpieceAnimation.TryCreate(source, parkedClip, _level, _matFactory, levelMesh);
            }
            if (childAnimation is not null)
            {
                holder.AddChild(childAnimation.Root);
            }
            else if (fallbackMesh is not null)
            {
                spawnedStaticMeshInstance = new MeshInstance3D { Name = "Mesh", Mesh = fallbackMesh };
                ApplyDefaultSkinMaterialRefs(spawnedStaticMeshInstance, binding.DefaultSkinMaterialRefs);
                holder.AddChild(spawnedStaticMeshInstance);
            }

            AttachAliveChildNode(parent, binding, holder, $"Alive_{label}", label);
            if (childAnimation is not null && attachedRigPose is not null)
                ParkSetpiecePose(childAnimation.Player, attachedRigPose);
            int propRef = RegisterDynamicNode(label, holder);
            if (!string.Equals(binding.EffectClassName, label, StringComparison.OrdinalIgnoreCase))
                RegisterDynamicAlias(binding.EffectClassName, holder, propRef);

            CollisionShape3D? createdCollider = null;
            Shape3D? resolvedColliderShape = colShape;
            Vector3 resolvedColliderOffset = Vector3.Zero;
            if (resolvedColliderShape is null && isInteractive && fallbackMesh is not null)
            {
                var aabb = fallbackMesh.GetAabb();
                Vector3 sz = aabb.Size;
                resolvedColliderShape = new BoxShape3D
                {
                    Size = new Vector3(MathF.Max(0.16f, sz.X), MathF.Max(0.16f, sz.Y), MathF.Max(0.16f, sz.Z))
                };
                resolvedColliderOffset = aabb.GetCenter();
            }
            if (resolvedColliderShape is not null)
            {
                var body = new StaticBody3D { Name = "CollisionBody" };
                createdCollider = new CollisionShape3D
                {
                    Name = "CollisionShape",
                    Shape = resolvedColliderShape,
                    Position = resolvedColliderOffset
                };
                body.AddChild(createdCollider);
                holder.AddChild(body);
                parent.Colliders.Add(createdCollider);
                int spawnMatRef = binding.DefaultSkinMaterialRefs is { Count: > 0 } skins ? skins[0] : 0;
                _dynamicColliderMetadata.TryAdd(body.GetInstanceId(),
                    new(label, binding.EffectClassName, propRef, meshHint, spawnMatRef, binding.StaticMeshRef));
            }

            if (isInteractive && !_interactables.Any(p => p.Data.Label.Equals(label, StringComparison.OrdinalIgnoreCase)))
            {
                var interactableData = new LevelInteractable(
                    propRef, label, binding.EffectClassName, label, InteractableKind.Switch,
                    System.Numerics.Vector3.Zero, 0f)
                {
                    FriendlyName = Localization.ResolveDisplayName(label),
                    UseVerbText = "Activate"
                };
                _interactables.Add(new PickupState(interactableData, holder, hasOriginalMesh: true, isShockable: false)
                {
                    IsOneShotSwitch = true,
                    Aim = PickupAim.ForStaticMesh(InteractableKind.Switch, spawnedStaticMeshInstance)
                });
            }

            RootMotionLibrary.TryGetSkeleton(meshHint, out var childNativeSkeleton);
            if (childNativeSkeleton is null)
                RootMotionLibrary.TryGetSkeleton(binding.EffectClassName, out childNativeSkeleton);
            var fallbackChildState = new SetpieceRigState(
                propRef, label, binding.EffectClassName, meshHint, holder, null, childAnimation?.Player,
                Basis.Identity, 0f, isChildAttachment: true, isAmbientLoop: false,
                nativeSkeleton: childNativeSkeleton)
            {
                NativeAnimation = childAnimation,
                UseExactClipNames = childAnimation is not null,
                StartingPoseAnimation = childAnimation is not null ? attachedRigPose : null,
                NativeClipSource = childAnimation is not null ? binding.SkeletalMeshReference : null
            };
            if (createdCollider is not null)
                fallbackChildState.Colliders.Add(createdCollider);
            RegisterSetpieceState(fallbackChildState, label, binding.SpawnedLabel, binding.EffectClassName);
            AliveSpawnCount++;

            AttachAliveSpawnsRecursive(fallbackChildState, bindingsBySource, depth + 1);
            parent.NativeRig?.SyncBoneAttachments();
        }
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
                ShadowEnabled = scaling.EnableShadows,
                OmniShadowMode = OmniLight3D.ShadowMode.Cube,
                ShadowBias = 0.03f,
                ShadowNormalBias = 0.85f,
                ShadowBlur = 1.4f,
                Visible = enabled
            };

        AttachAliveChildNode(parent, binding, lightNode, $"AliveLight_{label}", label);
        parent.NativeRig?.SyncBoneAttachments();

        int lightRef = RegisterDynamicNode(label, lightNode);
        if (!string.Equals(binding.EffectClassName, label, StringComparison.OrdinalIgnoreCase))
            RegisterDynamicAlias(binding.EffectClassName, lightNode, lightRef);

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
        var lightState = new RuntimeLightState(
            levelLight, isSpot, isTriggerLight: false, baseEnergy, lightColor,
            (float)(lightNode.GetInstanceId() % 997) * 0.13f,
            TryExtractLightPalette(binding.SpawnedLightPaletteRef),
            scaling.EnergyScale);
        lightState.Nodes.Add(lightNode);
        ApplyAnimatedLightFrame(lightRef, lightState, 0f);
        _lightStatesByRef[lightRef] = lightState;

        RegisterDynamicLightKey(label, lightRef);
        RegisterDynamicLightKey(binding.SpawnedLabel, lightRef);
        RegisterDynamicLightKey(binding.EffectClassName, lightRef);
        int dot = binding.EffectClassName.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < binding.EffectClassName.Length)
            RegisterDynamicLightKey(binding.EffectClassName[(dot + 1)..], lightRef);

        AliveSpawnCount++;
    }

    private Color[]? TryExtractLightPalette(int textureRef, PackageObjectReference? externalRef = null)
    {
        if (textureRef > 0 && _level.Textures.TryGetValue(textureRef, out var tex))
            return DecodeLightPaletteSamples(tex);

        if (externalRef is { Index: > 0 } ext)
        {
            var key = (ext.Package, ext.Index);
            if (_externalLightPaletteCache.TryGetValue(key, out var cached))
                return cached;

            DecodedTexture? extTex = ext.Package == _level.Package && _level.Textures.TryGetValue(ext.Index, out var localTex)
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

        foreach (var (texRef, tex) in _level.Textures)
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

    private void ApplyAnimatedLightFrame(int lightRef, RuntimeLightState st, float dt)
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
                mult = (1f - depth) + depth * MathF.Sin(_bobTime * freq + phase);
                break;
            }
            case 3: // LT_Blink (steady docking/fixture beacon with soft shimmer rather than blacking out)
            {
                float freq = st.Period > 0 ? 48f / st.Period : 2.5f;
                float phase = st.Phase * (MathF.Tau / 256f);
                mult = 0.88f + 0.14f * MathF.Sin(_bobTime * freq + phase + st.Seed);
                break;
            }
            case 4: // LT_Flicker
            {
                float wave = 0.5f + 0.5f * MathF.Sin(_bobTime * (14f + st.Period * 0.12f) + st.Seed) *
                             MathF.Cos(_bobTime * 27.3f + st.Seed * 1.7f);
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
                    mult = 0.55f + 0.45f * MathF.Sin(_bobTime * freq + phase);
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
        _builtLevel?.SetBoundMaterialLightState(lightRef, enabled: mult > 0.001f, st.Brightness * mult, effectiveColor);
    }

    private void RegisterDynamicLightKey(string? key, int lightRef)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Equals("None", StringComparison.OrdinalIgnoreCase))
            return;
        string trimmed = key.Trim();
        if (!_lightRefsByKey.TryGetValue(trimmed, out var refs))
            _lightRefsByKey[trimmed] = refs = new List<int>(2);
        if (!refs.Contains(lightRef))
            refs.Add(lightRef);
    }

    private static bool IsInteractiveSpawnBinding(AliveVisualSpawnBinding binding, string label) =>
        binding.EffectClassName.Contains("Switch", StringComparison.OrdinalIgnoreCase) ||
        binding.EffectClassName.Contains("Lever", StringComparison.OrdinalIgnoreCase) ||
        binding.EffectClassName.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
        binding.EffectClassName.Contains("Keypad", StringComparison.OrdinalIgnoreCase) ||
        binding.EffectClassName.Contains("Valve", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("Switch", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("Lever", StringComparison.OrdinalIgnoreCase);

    private void ApplyDefaultSkinMaterialRefs(MeshInstance3D mi, IReadOnlyList<int>? skinMaterialRefs)
    {
        if (mi.Mesh is null || skinMaterialRefs is not { Count: > 0 })
            return;
        int surfaceCount = mi.Mesh.GetSurfaceCount();
        for (int i = 0; i < surfaceCount && i < skinMaterialRefs.Count; i++)
        {
            int matRef = skinMaterialRefs[i];
            if (matRef > 0)
                mi.SetSurfaceOverrideMaterial(i, _matFactory.GetOrCreate(matRef, _level));
        }
    }

    private static void AttachAliveChildNode(SetpieceRigState parent, AliveVisualSpawnBinding binding, Node3D childNode,
        string holderName, string? attachmentLabel = null)
    {
        if (binding.AttachToSource && parent.NativeRig is { } parentNative && !string.IsNullOrWhiteSpace(binding.AttachmentBone))
        {
            if (parentNative.AttachChildNodeToBone(
                    binding.AttachmentBone, childNode, binding.LocationOffsetMeters, binding.RotationOffset,
                    holderName, attachmentLabel) is not null)
                return;
        }
        if (binding.AttachToSource && parent.NativeAnimation is { } native && binding.AttachmentBone is { } bone &&
            native.TryAttachToBone(bone, childNode, ComposeNativeBoneTransform(null, null, binding.LocationOffsetMeters, binding.RotationOffset)))
            return;
        if (binding.AttachToSource && parent.Rig is not null && !string.IsNullOrWhiteSpace(binding.AttachmentBone))
        {
            if (GltfRigLoader.AttachNodeToSocket(
                    parent.Rig, binding.AttachmentBone, childNode,
                    binding.LocationOffsetMeters, binding.RotationOffset, holderName) is not null)
            {
                return;
            }
        }

        childNode.Transform = ComposeNativeBoneTransform(
            binding.AttachToSource ? parent.NativeSkeleton : null,
            binding.AttachmentBone,
            binding.LocationOffsetMeters,
            binding.RotationOffset);
        parent.Root.AddChild(childNode);
    }

    private static Transform3D ComposeNativeBoneTransform(
        HavokSkeleton? skeleton,
        string? boneName,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset)
    {
        var (_, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            System.Numerics.Vector3.Zero, rotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
        var rotBasis = new Basis(ToGodot(bx), ToGodot(by), ToGodot(bz));
        if (MathF.Abs(rotBasis.Determinant()) < 1e-6f) rotBasis = Basis.Identity;
        var localXform = new Transform3D(rotBasis, ToGodot(locationOffsetMeters));

        if (skeleton is not null && !string.IsNullOrWhiteSpace(boneName) && skeleton.TryGetBone(boneName, out var bone))
        {
            var q = bone.ModelRotation;
            var boneBasis = new Basis(new Godot.Quaternion(q.X, q.Y, q.Z, q.W));
            var boneXform = new Transform3D(boneBasis, ToGodot(bone.ModelPositionMeters));
            return boneXform * localXform;
        }

        return localXform;
    }

    private void RegisterSetpieceState(SetpieceRigState state, params string?[] keys)
    {
        _setpieces.Add(state);
        if (state.ActorExportRef != 0)
            _setpiecesByRef[state.ActorExportRef] = state;
        foreach (string? key in keys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!_setpiecesByLabel.TryGetValue(key, out var list))
                _setpiecesByLabel[key] = list = new List<SetpieceRigState>(2);
            if (!list.Contains(state)) list.Add(state);
        }
    }

    private void OnCutsceneSequenceStarted(ActiveSequenceActor seq)
    {
        _startedSequenceIdsThisAction.Add(seq.SequenceId);
        if (!seq.IsFirstPersonHands)
        {
            DoorState? door = seq.ActorRef != 0
                ? _doorsByRef.GetValueOrDefault(seq.ActorRef)
                : _doorsByLabel.GetValueOrDefault(seq.ActorLabel);
            if (door?.ScriptedPlayback?.TryStart(seq) == true)
            {
                if (door.ScriptedPlayback.DestinationOpen is bool open)
                    door.Open = open;
                return;
            }

            var targets = new List<SetpieceRigState>();
            if (seq.ActorRef != 0 && _setpiecesByRef.TryGetValue(seq.ActorRef, out var byRef))
                targets.Add(byRef);
            if (targets.Count == 0 && !string.IsNullOrWhiteSpace(seq.ActorLabel) &&
                _setpiecesByLabel.TryGetValue(seq.ActorLabel, out var byLabel))
                targets.AddRange(byLabel);

            // If an explicit world setpiece/door clip targets a dynamically-spawned rig not yet instantiated, spawn it cleanly.
            if (targets.Count == 0 && !string.IsNullOrWhiteSpace(seq.ClipName) && !string.IsNullOrWhiteSpace(seq.ActorLabel) &&
                _rigLoader.Catalog.TryResolveNamedClip(seq.ClipName) is { } namedClip &&
                (namedClip.GlbRelativePath.StartsWith("Doors/", StringComparison.OrdinalIgnoreCase) ||
                 namedClip.GlbRelativePath.StartsWith("Setpieces/", StringComparison.OrdinalIgnoreCase)))
            {
                if (TrySpawnDynamicSetpieceRig(seq.ActorLabel, namedClip.GlbRelativePath, seq.ActorLabel) is { } spawned)
                    targets.Add(spawned);
            }

            foreach (var sp in targets)
            {
                if (sp.NativeRig is { } spNative)
                {
                    if (string.IsNullOrWhiteSpace(seq.ClipName) && sp.ScriptedSteps.Count > 0)
                    {
                        // Do not restart an in-progress non-looping scripted root-motion track from mid-flight;
                        // re-anchoring to the moved position would stack root-motion displacement.
                        if (sp.ActiveSequence is not null &&
                            sp.ScriptedStepIndex >= 0 && sp.ScriptedStepIndex < sp.ScriptedSteps.Count &&
                            sp.ActiveRootMotion is { Loop: false, IsFinished: false })
                        {
                            CutsceneDirector.CompleteSequence(seq);
                            continue;
                        }
                        sp.Root.Visible = true;
                        sp.ActiveSequence = seq;
                        sp.ActiveRootMotion = null;
                        sp.ScriptedStepIndex = 0;
                        sp.ScriptedWaitRemaining = 0f;
                        StartSetpieceScriptedStep(sp);
                        continue;
                    }

                    string? resolvedNative = !string.IsNullOrWhiteSpace(seq.ClipName)
                        ? spNative.ResolveClipName(seq.ClipName, allowPartial: !sp.UseExactClipNames)
                        : null;
                    if (resolvedNative is null) continue;

                    if (!seq.Loop && sp.ActiveRootMotion is { Loop: false, IsFinished: false } activeRm &&
                        (activeRm.Track.ClipName.Equals(seq.ClipName, StringComparison.OrdinalIgnoreCase) ||
                         activeRm.Track.ClipName.Equals(resolvedNative, StringComparison.OrdinalIgnoreCase)))
                    {
                        CutsceneDirector.CompleteSequence(seq);
                        continue;
                    }

                    sp.Root.Visible = true;
                    sp.ScriptedStepIndex = -1;
                    if (!spNative.Play(resolvedNative, loop: seq.Loop,
                            blendSeconds: seq.TweenSeconds ?? 0.1f, forceRestart: true,
                            speedScale: seq.AnimationRate, allowPartial: false))
                        continue;
                    sp.ActiveSequence = seq;
                    sp.HeldPose = null;

                    if (sp.Colliders.Count > 0 && IsOpeningClip(resolvedNative))
                    {
                        foreach (var col in sp.Colliders)
                            if (GodotObject.IsInstanceValid(col))
                                col.Disabled = true;
                    }

                    if (!sp.IsChildAttachment &&
                        (TryGetRootMotionTrack(seq.ClipName) ?? TryGetRootMotionTrack(resolvedNative)) is { } nativeTrack)
                    {
                        var origin = ResolveRootMotionOrigin(sp, nativeTrack);
                        sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, nativeTrack,
                            seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
                    }
                    else
                    {
                        sp.ActiveRootMotion = null;
                        if (sp.NativeClipSource is not null || sp.IsChildAttachment && sp.StartingPoseAnimation is not null)
                            sp.HeldPose = new SetpiecePoseSnapshot(sp.ActorExportRef, resolvedNative, 0);
                    }
                    continue;
                }

                if (sp.NativeClipSource is not null && !string.IsNullOrWhiteSpace(seq.ClipName) &&
                    (sp.Player is null || GltfRigLoader.ResolveAnimName(sp.Player, seq.ClipName, allowPartial: false) is null))
                    TryEnableNativeSetpieceClip(sp, seq.ClipName);

                if (sp.Player is null)
                {
                    if (string.IsNullOrWhiteSpace(seq.ClipName) && sp.ScriptedSteps.Count > 0)
                    {
                        sp.Root.Visible = true;
                        sp.ActiveSequence = seq;
                        sp.ActiveRootMotion = null;
                        sp.ScriptedStepIndex = 0;
                        sp.ScriptedWaitRemaining = 0f;
                        StartSetpieceScriptedStep(sp);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(seq.ClipName)) continue;

                    sp.Root.Visible = true;
                    sp.ScriptedStepIndex = -1;
                    sp.ActiveSequence = seq;

                    if (IsOpeningClip(seq.ClipName))
                    {
                        foreach (var col in sp.Colliders)
                            if (GodotObject.IsInstanceValid(col))
                                col.Disabled = true;
                        // Native fallback child doors have no animation player; clear visual door once opened.
                        if (sp.IsChildAttachment)
                            sp.Root.Visible = false;
                    }

                    if (!sp.IsChildAttachment && TryGetRootMotionTrack(seq.ClipName) is { } nativeRmTrack)
                    {
                        var origin = new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                        sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, nativeRmTrack,
                            seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
                    }
                    else
                    {
                        sp.ActiveRootMotion = null;
                    }
                    continue;
                }

                // ActionControlScriptedSequence with no explicit clip plays the actor's authored ScriptedSequence steps in order!
                if (string.IsNullOrWhiteSpace(seq.ClipName) && sp.ScriptedSteps.Count > 0)
                {
                    sp.Root.Visible = true;
                    sp.ActiveSequence = seq;
                    sp.ActiveRootMotion = null;
                    sp.ScriptedStepIndex = 0;
                    sp.ScriptedWaitRemaining = 0f;
                    StartSetpieceScriptedStep(sp);
                    continue;
                }

                string? clipCandidate = sp.UseExactClipNames ? seq.ClipName :
                    _rigLoader.Catalog.TryResolveActorClip(sp.MeshHint, seq.ClipName)?.Name ?? seq.ClipName;
                // Strictly verify compatibility with the target rig before playing
                string? resolved = !string.IsNullOrWhiteSpace(clipCandidate)
                    ? GltfRigLoader.ResolveAnimName(sp.Player, clipCandidate, allowPartial: !sp.UseExactClipNames)
                    : null;
                if (resolved is null) continue;

                sp.Root.Visible = true;
                sp.Player.Active = true;
                sp.ScriptedStepIndex = -1;
                GltfRigLoader.PlayClip(sp.Player, resolved, loop: seq.Loop,
                    blendSeconds: seq.TweenSeconds ?? 0.1f, forceRestart: true, speedScale: seq.AnimationRate);
                if (sp.NativeAnimation is not null)
                    sp.Player.Seek(0, update: true);
                sp.ActiveSequence = seq;
                sp.HeldPose = null;

                // Release attached door collision (e.g. Wel_BathDoorCollision on Wel_BatDoor) once an opening clip plays.
                if (sp.Colliders.Count > 0 && IsOpeningClip(resolved))
                {
                    foreach (var col in sp.Colliders)
                        if (GodotObject.IsInstanceValid(col))
                            col.Disabled = true;
                }

                // Apply the current clip's root motion to the placed rig.
                if (!sp.IsChildAttachment &&
                    (TryGetRootMotionTrack(seq.ClipName) ?? TryGetRootMotionTrack(resolved)) is { } rmTrack)
                {
                    var origin = new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                    sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, rmTrack,
                        seq.AnimationRate, seq.Loop, seq.HoldFinalPose);
                }
                else
                {
                    sp.ActiveRootMotion = null;
                    if (sp.NativeClipSource is not null || sp.IsChildAttachment && sp.StartingPoseAnimation is not null)
                        sp.HeldPose = new SetpiecePoseSnapshot(sp.ActorExportRef, resolved, 0);
                }
            }
        }
        SequenceStarted?.Invoke(seq);
    }

    private static void ParkSetpiecePose(AnimationPlayer player, string clip, double position = 0)
    {
        var animation = player.GetAnimation(clip);
        if (animation is not null) animation.LoopMode = Animation.LoopModeEnum.None;
        player.Active = true;
        player.Play(clip, customBlend: 0f);
        player.Seek(Math.Clamp(position, 0.0, animation?.Length ?? 0), update: true);
        player.Pause();
        player.Active = false;
    }

    private static bool IsOpeningClip(string name) =>
        name.Contains("Door", StringComparison.OrdinalIgnoreCase) || name.Contains("Open", StringComparison.OrdinalIgnoreCase);

    private void TryEnableNativeSetpieceClip(SetpieceRigState setpiece, string requestedClip)
    {
        if (setpiece.NativeAnimation is { } existing)
        {
            existing.TryAddClip(requestedClip);
            return;
        }

        if (setpiece.NativeClipSource is not { } source ||
            NativeSetpieceAnimation.TryCreate(source, requestedClip, _level, _matFactory) is not { } native)
            return;

        setpiece.Player?.Pause();
        if (setpiece.Rig is { } cachedRig)
            cachedRig.ModelRoot.Visible = false;
        else if (setpiece.Root.GetNodeOrNull<MeshInstance3D>("NativeMesh") is { } staticMesh)
            staticMesh.Visible = false;
        native.Root.Position = setpiece.NativeVisualOffset;
        setpiece.Root.AddChild(native.Root);
        setpiece.NativeAnimation = native;
        setpiece.Player = native.Player;
    }

    private void StartSetpieceScriptedStep(SetpieceRigState sp)
    {
        if (sp.ScriptedStepIndex < 0 || sp.ScriptedStepIndex >= sp.ScriptedSteps.Count)
        {
            sp.ScriptedStepIndex = -1;
            if (sp.ActiveSequence is { } doneSeq)
            {
                sp.ActiveSequence = null;
                CutsceneDirector.CompleteSequence(doneSeq);
            }
            return;
        }

        var step = sp.ScriptedSteps[sp.ScriptedStepIndex];
        if (!string.IsNullOrWhiteSpace(step.TriggerEvent))
            ScriptRuntime.PublishMessage("MessageTrigger", step.TriggerEvent, sp.ActorExportRef);

        if (sp.NativeRig is { } stepNative && !string.IsNullOrWhiteSpace(step.AnimationName) &&
            stepNative.ResolveClipName(step.AnimationName) is { } resolvedNativeStep)
        {
            sp.ScriptedWaitRemaining = step.WaitSeconds;
            stepNative.Play(resolvedNativeStep, loop: step.Loop, blendSeconds: 0.08f, forceRestart: true,
                speedScale: step.Rate, allowPartial: false);
            if (!sp.IsChildAttachment &&
                (TryGetRootMotionTrack(step.AnimationName) ?? TryGetRootMotionTrack(resolvedNativeStep)) is { } stepTrack)
            {
                var origin = sp.ScriptedStepIndex == 0
                    ? sp.SpawnPosition
                    : new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, stepTrack,
                    step.Rate > 0.001f ? step.Rate : 1f, step.Loop, holdFinalPose: !step.Loop);
            }
            else
            {
                sp.ActiveRootMotion = null;
            }
        }
        else if (sp.Player is not null && !string.IsNullOrWhiteSpace(step.AnimationName) &&
            GltfRigLoader.ResolveAnimName(sp.Player, step.AnimationName) is { } resolved)
        {
            sp.Player.Active = true;
            sp.ScriptedWaitRemaining = step.WaitSeconds;
            GltfRigLoader.PlayClip(sp.Player, resolved, loop: step.Loop,
                blendSeconds: 0.08f, forceRestart: true, speedScale: step.Rate);
            if (!sp.IsChildAttachment &&
                (TryGetRootMotionTrack(step.AnimationName) ?? TryGetRootMotionTrack(resolved)) is { } stepTrack)
            {
                var origin = sp.ScriptedStepIndex == 0
                    ? sp.SpawnPosition
                    : new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
                sp.ActiveRootMotion = new RootMotionInstance(origin, sp.BaseYawRadians, stepTrack,
                    step.Rate > 0.001f ? step.Rate : 1f, step.Loop, holdFinalPose: !step.Loop);
            }
            else
            {
                sp.ActiveRootMotion = null;
            }
        }
        else if (step.WaitSeconds > 0f)
        {
            sp.ActiveRootMotion = null;
            sp.ScriptedWaitRemaining = step.WaitSeconds;
        }
        else
        {
            sp.ActiveRootMotion = null;
            sp.ScriptedStepIndex++;
            StartSetpieceScriptedStep(sp);
        }
    }

    private void OnCutsceneSequenceStopped(ActiveSequenceActor seq)
    {
        DoorState? door = seq.ActorRef != 0
            ? _doorsByRef.GetValueOrDefault(seq.ActorRef)
            : _doorsByLabel.GetValueOrDefault(seq.ActorLabel);
        door?.ScriptedPlayback?.Stop(seq);
        foreach (var sp in _setpieces)
        {
            if (sp.ActiveSequence?.SequenceId == seq.SequenceId)
            {
                if (sp.HeldPose is { } pose)
                {
                    if (sp.NativeRig is { IsPlaying: true } nr)
                        sp.HeldPose = pose with { PositionSeconds = nr.CurrentTimeSeconds };
                    else if (sp.Player is { } player && player.IsPlaying())
                        sp.HeldPose = pose with { PositionSeconds = player.CurrentAnimationPosition };
                }
                sp.ActiveSequence = null;
                sp.ActiveRootMotion = null;
                sp.ScriptedStepIndex = -1;
                if (!seq.HoldFinalPose)
                {
                    sp.NativeRig?.Pause();
                    sp.Player?.Pause();
                }
            }
        }
        SequenceStopped?.Invoke(seq);
    }

    private void OnReactiveActorSpawnRequested(ReactiveActorSpawnRequest req)
    {
        string label = !string.IsNullOrWhiteSpace(req.ActorLabel) ? req.ActorLabel : req.ActorClassName;
        var (pos, yaw) = ResolveMarkerTransform(req.TargetActorLabel);

        string classLeaf = req.ActorClassName[(req.ActorClassName.LastIndexOf('.') + 1)..];
        if (TrySpawnDynamicNativeSetpieceRig(label, req.ActorClassName, classLeaf, pos, yaw) is not null)
            return;

        string? glbRel = _rigLoader.Catalog.TryResolveGlbPathForMesh(req.ActorClassName)
                      ?? _rigLoader.Catalog.TryResolveGlbPathForMesh(classLeaf)
                      ?? _rigLoader.Catalog.TryResolveGlbPathForMesh(classLeaf.Replace("_", ""));
        if (!string.IsNullOrWhiteSpace(glbRel))
        {
            TrySpawnDynamicSetpieceRig(label, glbRel, req.TargetActorLabel, classLeaf);
            return;
        }

        var anchor = new Node3D
        {
            Name = $"Reactive_{label}",
            Position = pos,
            Rotation = new Vector3(0f, yaw, 0f)
        };
        _runtimeRoot.AddChild(anchor);
        RegisterDynamicNode(label, anchor);
        _liveMarkerPositions[label] = pos;
        _liveMarkerYaws[label] = yaw;

        // Only spawn authored package EffectEmitterTemplates for non-mesh reactive FX actors
        // (never synthesize generic white-dot particle clouds when a class is a static/mesh effect).
        var reactiveFx = new ActiveVisualEffect(
            --_nextDynamicActorRef, label, 0, label, VisualEffectKind.Generic,
            AttachmentBone: null, AttachToSource: true, ElapsedSeconds: 0f)
        {
            SpecName = classLeaf,
            EffectClassName = req.ActorClassName
        };
        EffectsRenderer.OnEffectStarted(reactiveFx, pos, anchor);
    }

    private SetpieceRigState? TrySpawnDynamicNativeSetpieceRig(
        string label, string actorClassName, string classLeaf, Vector3 pos, float yaw)
    {
        string normalized = classLeaf.Replace("_", "");
        foreach (var export in _level.Package.Exports)
        {
            if (!_level.Package.GetClassName(export).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                continue;
            string outerName = export.Outer != 0 ? _level.Package.GetFullName(export.Outer) : "";
            string meshName = export.Name;
            if (!meshName.Equals(classLeaf, StringComparison.OrdinalIgnoreCase) &&
                !outerName.Equals(classLeaf, StringComparison.OrdinalIgnoreCase) &&
                !meshName.Replace("_", "").Equals(normalized, StringComparison.OrdinalIgnoreCase) &&
                !outerName.Replace("_", "").Equals(normalized, StringComparison.OrdinalIgnoreCase))
                continue;

            var source = new PackageObjectReference(_level.Package, export.Index);
            var levelMesh = _level.SkeletalMeshes.GetValueOrDefault(export.Index);
            if (NativeRigPlayer.TryCreate(source, _level, _matFactory, levelMesh,
                    allowMeshless: false, castShadows: true, resolveRagdollPair: true, name: $"DynamicNative_{label}") is not { } nativeRig)
                continue;

            nativeRig.Root.Position = pos;
            nativeRig.Root.Rotation = new Vector3(0f, yaw, 0f);
            _runtimeRoot.AddChild(nativeRig.Root);
            if (NativeAnimationResolver.ResolveInitialSetpieceClip(nativeRig.Rig.Clips, null, null, isAmbient: false) is { } initClip)
                nativeRig.Park(initClip.Name, 0.0, allowPartial: false);

            int dynRef = RegisterDynamicNode(label, nativeRig.Root);
            var state = new SetpieceRigState(
                dynRef, label, classLeaf, _level.Package.GetFullName(export.Index), nativeRig.Root, null, null,
                nativeRig.Root.Basis, yaw, isChildAttachment: false, isAmbientLoop: false)
            {
                NativeRig = nativeRig,
                NativeClipSource = source
            };
            RegisterSetpieceState(state, label, classLeaf, actorClassName);
            if (_aliveBindingsBySource is not null)
                AttachAliveSpawnsRecursive(state, _aliveBindingsBySource, depth: 0);
            return state;
        }
        return null;
    }

    private SetpieceRigState? TrySpawnDynamicSetpieceRig(string label, string glbRel, string targetMarkerLabel, string? alias = null)
    {
        string fullPath = Path.Combine(_rigLoader.CacheRoot, glbRel.Replace('/', Path.DirectorySeparatorChar));
        var rig = _rigLoader.InstantiateGlb(fullPath, _level, _matFactory, normalizeMeters: true, applySdkFlip: true);
        if (rig is null) return null;

        var (pos, yaw) = ResolveMarkerTransform(targetMarkerLabel);
        rig.Root.Name = $"DynamicSetpiece_{label}";
        rig.Root.Position = pos;
        rig.Root.Rotation = new Vector3(0f, yaw, 0f);
        _runtimeRoot.AddChild(rig.Root);

        int dynRef = RegisterDynamicNode(label, rig.Root);
        var state = new SetpieceRigState(
            dynRef, label, alias ?? label, glbRel, rig.Root, rig, rig.Player,
            rig.Root.Basis, yaw, isChildAttachment: false, isAmbientLoop: false);
        RegisterSetpieceState(state, label, alias);
        return state;
    }

    private void OnPickupSpawnRequested(PickupSpawnRequest req)
    {
        var (pos, yaw) = ResolveMarkerTransform(req.TargetActorLabel);
        string label = !string.IsNullOrWhiteSpace(req.ActorLabel) ? req.ActorLabel : req.PickupClassName;
        int dynRef = --_nextDynamicActorRef;
        var item = new LevelInteractable(
            dynRef, label, req.PickupClassName, label, InteractableKind.AmmoOrCash,
            new System.Numerics.Vector3(pos.X, pos.Y, pos.Z), yaw);
        var root = new Node3D { Name = $"DynPickup_{label}", Position = pos, Rotation = new Vector3(0f, yaw, 0f) };
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.22f, 0.16f, 0.18f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.88f, 0.72f, 0.34f),
                EmissionEnabled = true,
                Emission = new Color(0.88f, 0.72f, 0.34f),
                EmissionEnergyMultiplier = 1.1f
            }
        });
        _runtimeRoot.AddChild(root);
        _interactables.Add(new PickupState(item, root, hasOriginalMesh: false, isShockable: false));
        RegisterDynamicNode(label, root, dynRef);
    }

    private int RegisterDynamicNode(string label, Node3D node, int? explicitRef = null)
    {
        int actorRef = explicitRef ?? --_nextDynamicActorRef;
        _actorNodes[actorRef] = new List<Node3D> { node };
        RegisterDynamicAlias(label, node, actorRef);
        return actorRef;
    }

    private void RegisterDynamicAlias(string? label, Node3D node, int actorRef)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        if (!_dynamicNodesByLabel.TryGetValue(label, out var nList))
            _dynamicNodesByLabel[label] = nList = new List<Node3D>(2);
        if (!nList.Contains(node)) nList.Add(node);
        if (!_dynamicRefsByLabel.TryGetValue(label, out var rList))
            _dynamicRefsByLabel[label] = rList = new List<int>(2);
        if (!rList.Contains(actorRef)) rList.Add(actorRef);
    }

    public (Vector3 Position, float YawRadians) ResolveMarkerTransform(string? label, string? boneName = null)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            if (!string.IsNullOrWhiteSpace(boneName) && !boneName.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                ResolveNativeRigByLabel(label) is { } boneRig &&
                boneRig.TryGetBoneWorldTransform(boneName, out var boneXform))
            {
                float socketYaw = ExtractSocketForwardYaw(boneXform,
                    GodotObject.IsInstanceValid(boneRig.Root) ? boneRig.Root.GlobalRotation.Y : 0f);
                return (boneXform.Origin, socketYaw);
            }
            if (_liveMarkerPositions.TryGetValue(label, out var mpos))
                return (mpos, _liveMarkerYaws.GetValueOrDefault(label, 0f));
            if (_dynamicNodesByLabel.TryGetValue(label, out var dnodes))
            {
                var n = dnodes.FirstOrDefault(GodotObject.IsInstanceValid);
                if (n is not null) return (n.GlobalPosition, n.GlobalRotation.Y);
            }
            if (_doorsByLabel.TryGetValue(label, out var door))
                return (GetDoorWorldCenter(door), door.Root.GlobalRotation.Y);
            if (_level.ActorsByLabel.TryGetValue(label, out var refs))
            {
                foreach (int r in refs)
                    if (_actorNodes.TryGetValue(r, out var nodes) && nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } n)
                        return (n.GlobalPosition, n.GlobalRotation.Y);
            }
        }
        return (_lastPlayerPos, 0f);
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
            _lightStatesByRef.Remove(spawned.LightRef);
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

        int lightRef = RegisterDynamicNode(label, lightNode);
        var levelLight = new LevelLight(
            lightRef, label, isSpot ? LevelLightKind.Spot : LevelLightKind.Omni,
            System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ,
            spec.Color, brightness, range, spec.ConeDegrees, CastShadows: false)
        {
            LightType = spec.LightType,
            LightPeriod = spec.LightPeriod,
            LightPhase = 0,
            PaletteTextureRef = spec.PaletteTextureRef
        };
        var state = new RuntimeLightState(
            levelLight, isSpot, isTriggerLight: false, baseEnergy, lightColor,
            (float)(lightNode.GetInstanceId() % 997) * 0.13f,
            TryExtractLightPalette(spec.PaletteTextureRef, spec.PaletteTextureReference),
            scaling.EnergyScale);
        state.Nodes.Add(lightNode);
        ApplyAnimatedLightFrame(lightRef, state, 0f);
        _lightStatesByRef[lightRef] = state;
        _effectLights[effect.InstanceId] = (lightNode, lightRef);
        RegisterDynamicLightKey(label, lightRef);
        RegisterDynamicLightKey(effect.Tag, lightRef);
    }

    private Task OnSoundEffectRequested(SoundEffectRequest req, EffectPlaybackStart? start)
    {
        Vector3? LocateSource() => ResolveEffectLocation(req.ActorRef, req.ActorLabel,
            _audio.GetViewport().GetCamera3D(), resolveMarkerByRef: true).Position;
        var radio = _activeRadioLogDuration is null ? _dispatchingRadioLog : null;
        void CompleteSound()
        {
            EffectsDirector.CompleteSoundEffect(req.RequestId);
            if (radio is not null && ReferenceEquals(StoryDirector.ActiveRadioLog, radio) &&
                _activeRadioLogDuration is not null && _activeRadioLogRemaining <= 0)
                _activeRadioLogRemaining = 5.5;
        }
        bool started = _audio.TryPlayWorldSound(req, LocateSource, start, CompleteSound, out var playback,
            radio is null ? null : duration =>
            {
                if (!ReferenceEquals(StoryDirector.ActiveRadioLog, radio) || !double.IsFinite(duration) || duration <= 0)
                    return;
                _activeRadioLogDuration = duration;
                _activeRadioLogRemaining = 0;
            },
            radio is null ? null : duration =>
            {
                if (!ReferenceEquals(StoryDirector.ActiveRadioLog, radio))
                    return;
                _activeRadioLogRemaining = double.IsFinite(duration) && duration > 0 ? duration : 5.5;
                if (double.IsFinite(duration) && duration > 0 && !string.IsNullOrWhiteSpace(_activeRadioLogSubtitle))
                    CutsceneDirector.ShowTimedSubtitle(_activeRadioLogSubtitle, (float)duration);
            });
        if (!started)
            EffectsDirector.CompleteSoundEffect(req.RequestId);
        return playback;
    }

    private (Vector3? Position, Node3D? Parent) ResolveEffectLocation(int actorRef, string actorLabel,
        Node3D? playerHead = null, bool resolveMarkerByRef = false)
    {
        if (actorLabel.Equals("Player", StringComparison.OrdinalIgnoreCase) ||
            actorLabel.Equals("PlayerHead", StringComparison.OrdinalIgnoreCase))
            return (playerHead?.GlobalPosition ?? _lastPlayerPos + new Vector3(0f, 1.3f, 0f), playerHead);

        if (actorRef != 0)
        {
            if (_doorsByRef.TryGetValue(actorRef, out var door))
                return (GetDoorWorldCenter(door), door.Root);
            if (_setpiecesByRef.TryGetValue(actorRef, out var sp) && GodotObject.IsInstanceValid(sp.Root))
                return (sp.Root.GlobalPosition, sp.Root);
            if (_actorNodes.TryGetValue(actorRef, out var nodes))
            {
                var n = nodes.FirstOrDefault(GodotObject.IsInstanceValid);
                if (n is not null) return (n.GlobalPosition, n);
            }
            if (resolveMarkerByRef && _markerKeysByRef.TryGetValue(actorRef, out string? key))
                return (_liveMarkerPositions[key], null);
        }
        if (!string.IsNullOrWhiteSpace(actorLabel))
        {
            if (_setpiecesByLabel.TryGetValue(actorLabel, out var sps) &&
                sps.FirstOrDefault(sp => GodotObject.IsInstanceValid(sp.Root)) is { } spByLabel)
                return (spByLabel.Root.GlobalPosition, spByLabel.Root);
            if (_dynamicNodesByLabel.TryGetValue(actorLabel, out var dnodes) &&
                dnodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } dn)
                return (dn.GlobalPosition, dn);
            if (_doorsByLabel.TryGetValue(actorLabel, out var door))
                return (GetDoorWorldCenter(door), door.Root);
            if (_level.ActorsByLabel.TryGetValue(actorLabel, out var refs))
            {
                foreach (int r in refs)
                {
                    if (_setpiecesByRef.TryGetValue(r, out var spByRef) && GodotObject.IsInstanceValid(spByRef.Root))
                        return (spByRef.Root.GlobalPosition, spByRef.Root);
                    if (_actorNodes.TryGetValue(r, out var nodes) && nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } n)
                        return (n.GlobalPosition, n);
                }
            }
            if (_liveMarkerPositions.TryGetValue(actorLabel, out var mpos))
                return (mpos, null);
            foreach (var sk in _level.PlacedSkeletalInstances)
            {
                if ((string.Equals(sk.Tag, actorLabel, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(sk.AttachTag, actorLabel, StringComparison.OrdinalIgnoreCase)) &&
                    _setpiecesByRef.TryGetValue(sk.ActorExportRef, out var spByTag) &&
                    GodotObject.IsInstanceValid(spByTag.Root))
                {
                    return (spByTag.Root.GlobalPosition, spByTag.Root);
                }
            }
            foreach (var inst in _level.Instances)
            {
                if ((string.Equals(inst.Tag, actorLabel, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(inst.AttachTag, actorLabel, StringComparison.OrdinalIgnoreCase)) &&
                    _actorNodes.TryGetValue(inst.ActorExportRef, out var nodes) &&
                    nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } n)
                {
                    return (n.GlobalPosition, n);
                }
            }
        }
        return (null, null);
    }

    public void TriggerLevelIntro(bool silentToast = false)
    {
        ScriptRuntime.PublishMessage("MessageLevelStarted", _level.MapName, 0);
        ScriptRuntime.Advance(0);
        if (!silentToast)
            ShowToast($"Triggered MessageLevelStarted on {_level.MapName} ({FiredScriptActions} actions)");
    }

    private void BuildMovers(IReadOnlyList<LevelMover> movers)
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
            if (MoverController.TryGetState(m.ActorExportRef, out var initState))
                _lastMoverStates[m.ActorExportRef] = initState;

            if (!string.IsNullOrWhiteSpace(m.Tag)) moversByTag.TryAdd(m.Tag, mv);
            if (!string.IsNullOrWhiteSpace(m.Label)) moversByTag.TryAdd(m.Label, mv);
            if (!string.IsNullOrWhiteSpace(m.ActorName)) moversByTag.TryAdd(m.ActorName, mv);
        }

        // Reparent followers to the moving actor identified by their AttachTag.
        void AttachFollowerNode(MoverVisual mv, Node3D node)
        {
            if (mv.Nodes.Any(entry => ReferenceEquals(entry.Node, node))) return;
            if (!mv.AttachedFollowers.Contains(node))
                mv.AttachedFollowers.Add(node);
        }

        foreach (var sk in _level.PlacedSkeletalInstances)
        {
            if (string.IsNullOrWhiteSpace(sk.AttachTag) || !moversByTag.TryGetValue(sk.AttachTag, out var mv)) continue;
            if (_setpiecesByRef.TryGetValue(sk.ActorExportRef, out var sp))
                AttachFollowerNode(mv, sp.Root);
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

    private void ObserveMoverCommands()
    {
        foreach (var (actorRef, previous) in _lastMoverStates.ToArray())
        {
            if (!MoverController.TryGetState(actorRef, out var pose) || !pose.IsMoving ||
                pose.TargetKeyIndex == previous.TargetKeyIndex)
                continue;
            _lastMoverStates[actorRef] = pose;
            if (pose.TargetKeyIndex < previous.TargetKeyIndex)
                ScriptRuntime.PublishMessage("MessageMoverClosing", pose.Label, actorRef,
                    new Dictionary<string, object?> { ["KeyIndex"] = pose.TargetKeyIndex });
        }
    }

    private void OnMoverReachedKey(int actorRef, string label, int keyIndex)
    {
        if (MoverController.TryGetState(actorRef, out var pose))
            _lastMoverStates[actorRef] = pose;
        string msg = keyIndex == 0 ? "MessageMoverClosed" : "MessageMoverOpened";
        ScriptRuntime.PublishMessage(msg, label, actorRef, new Dictionary<string, object?> { ["KeyIndex"] = keyIndex });
        ScriptRuntime.PublishMessage("MessageMoverReachedKey", label, actorRef, new Dictionary<string, object?> { ["KeyIndex"] = keyIndex });
    }

    public bool TryBumpMover(Rid bodyRid)
    {
        if (_moverRefByBodyRid.TryGetValue(bodyRid, out int actorRef))
        {
            bool bumped = MoverController.Bump(actorRef);
            if (bumped) ObserveMoverCommands();
            return bumped;
        }
        return false;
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
                MoverTagMoved?.Invoke(mv.Definition.Tag, deltaG);
        }
    }

    private void BuildDoors()
    {
        var frameMat = new StandardMaterial3D { AlbedoColor = new Color(0.24f, 0.22f, 0.19f), Metallic = 0.65f, Roughness = 0.42f };
        var panelMat = new StandardMaterial3D { AlbedoColor = new Color(0.18f, 0.26f, 0.25f), Metallic = 0.58f, Roughness = 0.36f };

        foreach (var d in _level.Doors)
        {
            var root = new Node3D { Name = $"Door_{d.Label}" };
            if (d.BasisX is { } bx && d.BasisY is { } by && d.BasisZ is { } bz)
            {
                var basis = new Basis(ToGodot(bx), ToGodot(by), ToGodot(bz));
                root.Transform = MathF.Abs(basis.Determinant()) > 1e-6f
                    ? new Transform3D(basis, ToGodot(d.Position))
                    : new Transform3D(Basis.FromEuler(new Vector3(0f, d.YawRadians, 0f)), ToGodot(d.Position));
            }
            else
            {
                root.Position = ToGodot(d.Position);
                root.Rotation = new Vector3(0f, d.YawRadians, 0f);
            }

            var panel = new Node3D { Name = "DoorPanel" };
            bool isLoadRoomDoor = d.ClassName.Equals("LoadRoomDoor", StringComparison.OrdinalIgnoreCase);

            string? doorMeshHint = null;
            if (d.SkeletalMeshRef > 0 && _level.SkeletalMeshes.TryGetValue(d.SkeletalMeshRef, out var skMeta))
                doorMeshHint = skMeta.Name;
            else if (d.StaticMeshRef > 0 && _level.StaticMeshes.TryGetValue(d.StaticMeshRef, out var stMeta))
                doorMeshHint = stMeta.Name;
            else
                doorMeshHint = d.ClassName;

            ArrayMesh? authenticMesh = null;
            if (d.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(d.SkeletalMeshRef, out var skm))
                authenticMesh = skm;
            else if (d.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(d.StaticMeshRef, out var stm))
                authenticMesh = stm;

            Vector3 boxCenter;
            Vector3 boxSize;
            Vector3 slideOffset;
            AnimationPlayer? doorAnimPlayer = null;
            NativeRigPlayer? nativeDoorRig = null;
            GltfRigLoader.RigInstance? doorRig = null;
            AnimationClip? openClip = null;
            AnimationClip? closeClip = null;
            string? openClipName = null;
            string? closeClipName = null;
            var splitLeaves = new List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)>();

            SkeletalMeshData? doorLevelMesh = d.SkeletalMeshRef > 0 ? _level.SkeletalMeshes.GetValueOrDefault(d.SkeletalMeshRef) : null;
            var createdNativeDoor = d.MeshReference is { } doorMeshSource
                ? NativeRigPlayer.TryCreate(doorMeshSource, _level, _matFactory, doorLevelMesh, d.MaterialOverrideRefs,
                    allowMeshless: !isLoadRoomDoor && d.Attachments.Count > 0, castShadows: true, resolveRagdollPair: true,
                    name: $"NativeDoor_{d.Label}")
                : null;
            if (createdNativeDoor is null && !isLoadRoomDoor)
            {
                openClip = _rigLoader.Catalog.TryResolveDoorClip(d.OpenAnimationName, doorMeshHint);
                closeClip = _rigLoader.Catalog.TryResolveDoorClip(d.CloseAnimationName, doorMeshHint);
                string? fallbackGlbPath = openClip is null ? FindDoorGlbPath(doorMeshHint, d.ClassName) : null;
                if (openClip is not null)
                    doorRig = _rigLoader.InstantiateForClip(openClip, _level, _matFactory, normalizeMeters: true, applySdkFlip: true);
                else if (fallbackGlbPath is not null)
                    doorRig = _rigLoader.InstantiateGlb(fallbackGlbPath, _level, _matFactory, normalizeMeters: true, applySdkFlip: true);
            }

            if (createdNativeDoor is { } createdDoor)
            {
                AuthenticMeshDoorCount++;
                nativeDoorRig = createdDoor;

                int attachedCount = 0;
                Aabb combinedLeafAabb = new();
                bool hasLeafAabb = false;
                var mountedLeafNodes = new List<(string Socket, Node3D Holder)>();

                // Load-room attachments are collision proxies for the skinned door and lever.
                foreach (var att in isLoadRoomDoor ? Array.Empty<ActorAttachment>() : d.Attachments)
                {
                    ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                        ? sm
                        : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var sk) ? sk : null);
                    if (attMesh is null) continue;

                    var holder = createdDoor.AttachMeshToSocket(
                        att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset,
                        $"DoorLeaf_{att.SocketName}", attachmentLabel: att.Label,
                        shouldCollide: att.ShouldCollide);
                    if (holder is not null)
                    {
                        attachedCount++;
                        DoorAttachmentCount++;
                        mountedLeafNodes.Add((att.SocketName, holder));
                        var la = attMesh.GetAabb();
                        combinedLeafAabb = hasLeafAabb ? combinedLeafAabb.Merge(la) : la;
                        hasLeafAabb = true;
                    }
                }

                // Hide skeleton-only dummy bars (e.g. Med_DoorAnim 2cm rod) when real door leaves are mounted
                if (attachedCount > 0 && createdDoor.Mesh?.Mesh is { } doorRigMesh)
                {
                    var sz = doorRigMesh.GetAabb().Size;
                    int tinyAxes = (sz.X < 0.14f ? 1 : 0) + (sz.Y < 0.14f ? 1 : 0) + (sz.Z < 0.14f ? 1 : 0);
                    if (tinyAxes >= 2) createdDoor.Mesh.Visible = false;
                }

                panel.AddChild(createdDoor.Root);

                var (nativeOpen, nativeClose) = NativeAnimationResolver.ResolveDoorClips(
                    createdDoor.Rig.Clips, d.OpenAnimationName, d.CloseAnimationName);
                if (nativeOpen is not null)
                {
                    AnimatedDoorCount++;
                    openClipName = nativeOpen.Name;
                    closeClipName = nativeClose?.Name;
                    createdDoor.Park(openClipName, 0.0, allowPartial: false);
                }
                else if (mountedLeafNodes.Count >= 2)
                {
                    foreach (var (socket, holder) in mountedLeafNodes)
                    {
                        float sign = socket.Contains("Right", StringComparison.OrdinalIgnoreCase) ? -1f : 1f;
                        splitLeaves.Add((holder, holder.Position, new Vector3(0f, 0f, sign * 0.95f)));
                    }
                }

                float bxW = d.BoundsSizeMeters is { } b ? Math.Clamp(b.X, 0.24f, 6.5f) : 0.28f;
                float bxH = d.BoundsSizeMeters is { } b2 ? Math.Clamp(b2.Y, 1.8f, 5.0f) : d.HeightMeters;
                float bxZ = d.BoundsSizeMeters is { } b3 ? Math.Clamp(b3.Z, 0.24f, 6.5f) : d.WidthMeters;
                if (hasLeafAabb)
                {
                    bxH = MathF.Max(bxH, Math.Clamp(combinedLeafAabb.Size.Y, 1.8f, 5.0f));
                    bxZ = MathF.Max(bxZ, Math.Clamp(combinedLeafAabb.Size.Z * (mountedLeafNodes.Count >= 2 ? 1.85f : 1f), 1.4f, 6.0f));
                }
                boxSize = new Vector3(bxW, bxH, bxZ);
                boxCenter = new Vector3(0f, (createdDoor.MinY + createdDoor.MaxY) * 0.5f, 0f);
                if (MathF.Abs(boxCenter.Y) < 0.05f && hasLeafAabb)
                    boxCenter = new Vector3(0f, combinedLeafAabb.GetCenter().Y, 0f);

                bool verticalGate = d.ClassName.Contains("Bulkhead", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Gate", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Elevator", StringComparison.OrdinalIgnoreCase);
                slideOffset = verticalGate
                    ? new Vector3(0f, Math.Clamp(boxSize.Y * 0.92f, 2.0f, 3.8f), 0f)
                    : new Vector3(0f, 0f, Math.Clamp(MathF.Max(boxSize.X, boxSize.Z) * 0.90f, 1.4f, 4.0f));
            }
            else if (doorRig is not null)
            {
                AuthenticMeshDoorCount++;
                var preExistingMeshes = new List<MeshInstance3D>();
                CollectMeshes(doorRig.Root, preExistingMeshes);

                int attachedCount = 0;
                Aabb combinedLeafAabb = new();
                bool hasLeafAabb = false;
                var mountedLeafNodes = new List<(string Socket, Node3D Holder)>();

                foreach (var att in d.Attachments)
                {
                    ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                        ? sm
                        : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var sk) ? sk : null);
                    if (attMesh is null) continue;

                    var holder = GltfRigLoader.AttachMeshToSocket(
                        doorRig, att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset, $"DoorLeaf_{att.SocketName}");
                    if (holder is not null)
                    {
                        attachedCount++;
                        DoorAttachmentCount++;
                        mountedLeafNodes.Add((att.SocketName, holder));
                        var la = attMesh.GetAabb();
                        combinedLeafAabb = hasLeafAabb ? combinedLeafAabb.Merge(la) : la;
                        hasLeafAabb = true;
                    }
                }

                // Hide skeleton-only dummy bars (e.g. Med_DoorAnim 2cm rod) when real door leaves are mounted
                if (attachedCount > 0)
                {
                    foreach (var mi in preExistingMeshes)
                    {
                        if (mi.Mesh is null) continue;
                        var sz = mi.Mesh.GetAabb().Size * doorRig.AppliedScale;
                        int tinyAxes = (sz.X < 0.14f ? 1 : 0) + (sz.Y < 0.14f ? 1 : 0) + (sz.Z < 0.14f ? 1 : 0);
                        if (tinyAxes >= 2) mi.Visible = false;
                    }
                }

                panel.AddChild(doorRig.Root);

                if (doorRig.Player is not null && openClip is not null &&
                    GltfRigLoader.ResolveAnimName(doorRig.Player, openClip.Name) is { } resolvedOpen)
                {
                    AnimatedDoorCount++;
                    doorAnimPlayer = doorRig.Player;
                    openClipName = resolvedOpen;
                    if (closeClip is not null && GltfRigLoader.ResolveAnimName(doorRig.Player, closeClip.Name) is { } resolvedClose)
                        closeClipName = resolvedClose;

                    // Park the door cleanly in frame 0 (closed) of its authentic open animation
                    var anim = doorAnimPlayer.GetAnimation(resolvedOpen);
                    if (anim is not null) anim.LoopMode = Animation.LoopModeEnum.None;
                    doorAnimPlayer.Play(resolvedOpen, customBlend: 0f);
                    doorAnimPlayer.Seek(0.0, update: true);
                    doorAnimPlayer.Pause();
                }
                else if (mountedLeafNodes.Count >= 2)
                {
                    // Multi-leaf socket-only door (e.g. SlidingStoreDoors): slide left & right leaves apart smoothly!
                    float invScale = doorRig.AppliedScale > 1e-4f ? 1f / doorRig.AppliedScale : 1f;
                    foreach (var (socket, holder) in mountedLeafNodes)
                    {
                        float sign = socket.Contains("Right", StringComparison.OrdinalIgnoreCase) ? -1f : 1f;
                        splitLeaves.Add((holder, holder.Position, new Vector3(0f, 0f, sign * 0.95f * invScale)));
                    }
                }

                float bxW = d.BoundsSizeMeters is { } b ? Math.Clamp(b.X, 0.24f, 6.5f) : 0.28f;
                float bxH = d.BoundsSizeMeters is { } b2 ? Math.Clamp(b2.Y, 1.8f, 5.0f) : d.HeightMeters;
                float bxZ = d.BoundsSizeMeters is { } b3 ? Math.Clamp(b3.Z, 0.24f, 6.5f) : d.WidthMeters;
                if (hasLeafAabb)
                {
                    bxH = MathF.Max(bxH, Math.Clamp(combinedLeafAabb.Size.Y, 1.8f, 5.0f));
                    bxZ = MathF.Max(bxZ, Math.Clamp(combinedLeafAabb.Size.Z * (mountedLeafNodes.Count >= 2 ? 1.85f : 1f), 1.4f, 6.0f));
                }
                boxSize = new Vector3(bxW, bxH, bxZ);
                boxCenter = new Vector3(0f, (doorRig.MinY + doorRig.MaxY) * 0.5f, 0f);
                if (MathF.Abs(boxCenter.Y) < 0.05f && hasLeafAabb)
                    boxCenter = new Vector3(0f, combinedLeafAabb.GetCenter().Y, 0f);

                bool verticalGate = d.ClassName.Contains("Bulkhead", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Gate", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Elevator", StringComparison.OrdinalIgnoreCase);
                slideOffset = verticalGate
                    ? new Vector3(0f, Math.Clamp(boxSize.Y * 0.92f, 2.0f, 3.8f), 0f)
                    : new Vector3(0f, 0f, Math.Clamp(MathF.Max(boxSize.X, boxSize.Z) * 0.90f, 1.4f, 4.0f));
            }
            else if (authenticMesh is not null && !isLoadRoomDoor)
            {
                AuthenticMeshDoorCount++;
                var doorMi = new MeshInstance3D { Name = "DoorMesh", Mesh = authenticMesh };
                panel.AddChild(doorMi);
                var combinedAabb = authenticMesh.GetAabb();

                foreach (var att in d.Attachments)
                {
                    ArrayMesh? attMesh = att.StaticMeshRef > 0 && _sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                        ? sm
                        : (att.SkeletalMeshRef > 0 && _sharedSkeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var sk) ? sk : null);
                    if (attMesh is null) continue;
                    var (_, abx, aby, abz) = UnrealCoords.ComputeActorTransform(
                        System.Numerics.Vector3.Zero, att.RotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
                    var ab = new Basis(ToGodot(abx), ToGodot(aby), ToGodot(abz));
                    if (MathF.Abs(ab.Determinant()) < 1e-6f) ab = Basis.Identity;
                    panel.AddChild(new MeshInstance3D
                    {
                        Name = $"DoorLeaf_{att.SocketName}",
                        Mesh = attMesh,
                        Transform = new Transform3D(ab, ToGodot(att.LocationOffsetMeters))
                    });
                    combinedAabb = combinedAabb.Merge(attMesh.GetAabb());
                    DoorAttachmentCount++;
                }

                boxSize = new Vector3(
                    Math.Clamp(combinedAabb.Size.X, 0.22f, 6.5f),
                    Math.Clamp(combinedAabb.Size.Y, 1.5f, 5.5f),
                    Math.Clamp(combinedAabb.Size.Z, 0.22f, 6.5f));
                boxCenter = combinedAabb.GetCenter();

                bool verticalGate = d.ClassName.Contains("Bulkhead", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Gate", StringComparison.OrdinalIgnoreCase) ||
                                    d.ClassName.Contains("Elevator", StringComparison.OrdinalIgnoreCase);
                slideOffset = verticalGate
                    ? new Vector3(0f, Math.Clamp(boxSize.Y * 0.92f, 2.0f, 3.8f), 0f)
                    : (boxSize.X >= boxSize.Z
                        ? new Vector3(boxSize.X * 0.90f, 0f, 0f)
                        : new Vector3(0f, 0f, boxSize.Z * 0.90f));
            }
            else
            {
                float w = d.BoundsSizeMeters is { } b ? Math.Clamp(MathF.Max(b.X, b.Z), 1.4f, 4.2f) : d.WidthMeters;
                float h = d.BoundsSizeMeters is { } b2 ? Math.Clamp(b2.Y, 2.0f, 4.2f) : d.HeightMeters;
                boxSize = new Vector3(w * 0.92f, h * 0.96f, 0.16f);
                boxCenter = new Vector3(0f, h * 0.48f, 0f);
                slideOffset = new Vector3(w * 0.92f, 0f, 0f);

                panel.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = boxSize },
                    MaterialOverride = panelMat,
                    Position = boxCenter
                });
                panel.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(w * 0.94f, 0.14f, 0.20f) },
                    MaterialOverride = frameMat,
                    Position = boxCenter
                });
            }

            // Status indicator lamp only on synthetic fallback doors (authentic doors use real BioShock frames + crosshair prompt)
            Color initColor = d.InitiallyLocked
                ? (d.IsShockable ? new Color(0.25f, 0.80f, 1.0f) : new Color(1f, 0.22f, 0.16f))
                : new Color(0.22f, 0.95f, 0.52f);
            var statusMat = new StandardMaterial3D
            {
                AlbedoColor = initColor,
                EmissionEnabled = true,
                Emission = initColor,
                EmissionEnergyMultiplier = 2.4f
            };
            if (nativeDoorRig is null && doorRig is null && (authenticMesh is null || isLoadRoomDoor))
            {
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(0.26f, 0.06f, 0.18f) },
                    MaterialOverride = statusMat,
                    Position = boxCenter + new Vector3(0f, boxSize.Y * 0.42f, 0f)
                });
            }

            var body = new StaticBody3D();
            var col = new CollisionShape3D
            {
                Shape = new BoxShape3D { Size = boxSize },
                Position = boxCenter
            };
            if (!d.BlocksPlayers)
            {
                col.Disabled = !d.CanBeUsed;
                if (!d.CanBeUsed)
                    body.CollisionLayer = 0u;
            }
            body.AddChild(col);
            panel.AddChild(body);

            root.AddChild(panel);
            _runtimeRoot.AddChild(root);

            bool usesScriptedDoorPlayback = (isLoadRoomDoor || d.ScriptedSequenceSteps.Count > 0) && nativeDoorRig is not null;
            var st = new DoorState(d, root, panel, col, statusMat, boxCenter, slideOffset,
                doorAnimPlayer, openClipName, closeClipName, splitLeaves, nativeDoorRig,
                usesScriptedDoorPlayback ? new ScriptedDoorPlayback(nativeDoorRig!, d.ScriptedSequenceSteps, closeClipName) : null);
            if (!isLoadRoomDoor && d.ScriptedSequenceSteps.Count > 0 && !d.BlocksPlayers && !d.CanBeUsed &&
                openClipName is not null && openClipName.EndsWith("Open", StringComparison.OrdinalIgnoreCase))
            {
                st.Open = true;
                st.OpenFraction = 1f;
            }
            _doors.Add(st);
            _level.SkeletalMeshes.TryGetValue(d.SkeletalMeshRef, out var diagnosticMesh);
            int doorMaterialRef = diagnosticMesh?.Sections.FirstOrDefault()?.MaterialRef ?? 0;
            _dynamicColliderMetadata.Add(body.GetInstanceId(),
                new(d.Label, d.ClassName, d.ActorExportRef, diagnosticMesh?.Name, doorMaterialRef, d.StaticMeshRef));
            _doorsByRef[d.ActorExportRef] = st;
            _doorsByLabel[d.Label] = st;
            _doorsByLabel[d.ActorName] = st;
        }
    }

    private string? FindDoorGlbPath(string? meshHint, string className)
    {
        string doorsDir = Path.Combine(_rigLoader.CacheRoot, "Doors");
        if (!Directory.Exists(doorsDir)) return null;

        static string Norm(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        string hintNorm = Norm(meshHint ?? "");
        string clsNorm = Norm(className);

        foreach (string file in Directory.EnumerateFiles(doorsDir, "*.glb"))
        {
            string stem = Norm(Path.GetFileNameWithoutExtension(file));
            if (stem.Length < 4) continue;
            if ((!string.IsNullOrEmpty(hintNorm) && (hintNorm.Contains(stem) || stem.Contains(hintNorm))) ||
                (!string.IsNullOrEmpty(clsNorm) && (clsNorm.Contains(stem) || stem.Contains(clsNorm.Replace("doors", "door")))))
                return file;
        }
        return null;
    }

    private static void CollectMeshes(Node node, List<MeshInstance3D> output)
    {
        if (node is MeshInstance3D mi) output.Add(mi);
        foreach (Node child in node.GetChildren())
            CollectMeshes(child, output);
    }

    private void BuildInteractables()
    {
        var placementByRef = _level.PlacementMetadata.ToDictionary(m => m.Actor.Index);

        foreach (var item in _level.Interactables)
        {
            var origNodes = _actorNodes.GetValueOrDefault(item.ActorExportRef);
            var originalMesh = origNodes?.OfType<MeshInstance3D>().FirstOrDefault(node =>
                node.Mesh is { } mesh && mesh.GetAabb().Size.LengthSquared() > 1e-6f);
            bool hasOriginalMesh = origNodes is not null;
            bool hasMeta = placementByRef.TryGetValue(item.ActorExportRef, out var meta);
            bool isShockable = hasMeta && meta!.IsShockable;
            bool initiallyHidden = hasMeta && !meta!.Visible;

            Vector3 anchorPos = ToGodot(item.Position) + (hasOriginalMesh ? Vector3.Zero : new Vector3(0f, 0.15f, 0f));
            if (origNodes is not null)
            {
                foreach (var body in origNodes.OfType<StaticBody3D>())
                    _dynamicColliderMetadata.TryAdd(body.GetInstanceId(),
                        new(item.Label, item.ClassName, item.ActorExportRef, null, 0));

                if (originalMesh is not null)
                    anchorPos = originalMesh.GlobalTransform * originalMesh.Mesh.GetAabb().GetCenter();
            }

            var root = new Node3D
            {
                Name = $"Inter_{item.Label}",
                Position = anchorPos,
                Rotation = new Vector3(0f, item.YawRadians, 0f),
                Visible = !initiallyHidden
            };

            if (hasOriginalMesh)
            {
                // Original BioShock 3D mesh (e.g. Gen_Decor.switchbox, LightSwitch, MedHypo) is already rendered!
                // Add only a subtle electric spark / warm beacon light so shockable controls, diaries, weapons & plasmids stand out cleanly.
                if (isShockable || item.Kind is InteractableKind.AudioDiary or InteractableKind.Weapon or InteractableKind.Plasmid)
                {
                    Color glowCol = isShockable || item.Kind == InteractableKind.Plasmid
                        ? new Color(0.32f, 0.86f, 1.0f)
                        : new Color(1.0f, 0.80f, 0.28f);
                    root.AddChild(new OmniLight3D
                    {
                        Position = new Vector3(0f, 0.18f, 0f),
                        LightColor = glowCol,
                        LightEnergy = isShockable || item.Kind == InteractableKind.Plasmid ? 1.4f : 0.85f,
                        OmniRange = 2.6f
                    });
                }
            }
            else
            {
                (Color col, Vector3 size) = item.Kind switch
                {
                    InteractableKind.AudioDiary => (new Color(1.0f, 0.78f, 0.22f), new Vector3(0.28f, 0.16f, 0.22f)),
                    InteractableKind.MedKit => (new Color(0.95f, 0.22f, 0.22f), new Vector3(0.24f, 0.14f, 0.16f)),
                    InteractableKind.EveHypo => (new Color(0.22f, 0.72f, 1.0f), new Vector3(0.12f, 0.24f, 0.12f)),
                    InteractableKind.Adam => (new Color(1.0f, 0.15f, 0.42f), new Vector3(0.14f, 0.24f, 0.14f)),
                    InteractableKind.Weapon => (new Color(0.95f, 0.72f, 0.26f), new Vector3(0.32f, 0.14f, 0.16f)),
                    InteractableKind.Plasmid => (new Color(0.26f, 0.85f, 1.0f), new Vector3(0.18f, 0.28f, 0.18f)),
                    InteractableKind.KeyOrQuestItem => (new Color(1.0f, 0.86f, 0.36f), new Vector3(0.22f, 0.14f, 0.16f)),
                    InteractableKind.Switch => (isShockable ? new Color(0.32f, 0.86f, 1.0f) : new Color(0.88f, 0.72f, 0.28f), new Vector3(0.22f, 0.30f, 0.12f)),
                    InteractableKind.VendingOrStation => (new Color(0.25f, 0.92f, 0.62f), new Vector3(0.65f, 1.35f, 0.45f)),
                    _ => (new Color(0.82f, 0.66f, 0.36f), new Vector3(0.18f, 0.16f, 0.18f))
                };

                var mat = new StandardMaterial3D
                {
                    AlbedoColor = col,
                    Metallic = 0.35f,
                    Roughness = 0.32f,
                    EmissionEnabled = true,
                    Emission = col,
                    EmissionEnergyMultiplier = item.Kind == InteractableKind.AudioDiary || isShockable ? 1.85f : 0.85f
                };
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = size },
                    MaterialOverride = mat
                });
            }

            _runtimeRoot.AddChild(root);
            var hiddenPickupMesh = initiallyHidden && meta?.StaticMesh is not null && PickupAim.IsCollectible(item.Kind)
                ? originalMesh : null;
            _interactables.Add(new PickupState(item, root, hasOriginalMesh, isShockable)
            {
                Activated = item.Kind == InteractableKind.Switch && !item.InitiallyUsable,
                IsOneShotSwitch = item.Kind == InteractableKind.Switch &&
                                  item.ClassName.Contains("BathysphereSwitch", StringComparison.OrdinalIgnoreCase),
                InitiallyHiddenPickupMesh = hiddenPickupMesh,
                Aim = PickupAim.ForStaticMesh(item.Kind, hiddenPickupMesh)
            });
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
        Action<Vector3, float, float, bool>? carryVehicleSocket = null)
    {
        _lastPlayerPos = playerPos;
        _playerOnFloor = playerOnFloor;
        _bobTime += dt;
        if (_pendingStoryRestore is { } storySnapshot)
        {
            _pendingStoryRestore = null;
            StoryDirector.RestoreSnapshot(storySnapshot);
        }
        ScriptRuntime.Advance(dt);
        CutsceneDirector.Update(dt);
        MaterialDirector.Update(dt);
        UpdateProjector35mmVisuals();
        AtmosphereDirector.Update(dt, ToCore(camPos));
        LatestCameraFeedback = EffectsDirector.Update(dt, _isWaitingForAction);

        // The log clock starts with the selected stream, or with its metadata in a silent run.
        if (_activeRadioLogRemaining > 0f)
        {
            _activeRadioLogRemaining -= dt;
            if (_activeRadioLogRemaining <= 0f)
            {
                ActiveRadioLogSummary = null;
                _activeRadioLogDuration = null;
                StoryDirector.CompleteActiveRadioLog();
            }
        }

        // Evaluate placed InPlayerViewTriggers against the live camera frustum.
        StoryDirector.UpdateViewTriggers(
            dt,
            new System.Numerics.Vector3(camPos.X, camPos.Y, camPos.Z),
            new System.Numerics.Vector3(camForward.X, camForward.Y, camForward.Z));

        // Update animated flicker/pulse/palette lights controlled by authored defaults or ActionSetLightProperties.
        foreach (var (lightRef, st) in _lightStatesByRef)
            ApplyAnimatedLightFrame(lightRef, st, dt);

        foreach (var (lt, st) in _animatedLights)
        {
            if (!GodotObject.IsInstanceValid(lt)) continue;
            if (st.LightType is 3 or 4) // LT_Blink / LT_Flicker
            {
                float wave = 0.5f + 0.5f * MathF.Sin(_bobTime * (14f + st.Period * 0.12f) + st.Seed) *
                             MathF.Cos(_bobTime * 27.3f + st.Seed * 1.7f);
                lt.LightEnergy = st.BaseEnergy * (wave > 0.28f ? 1.0f : 0.12f);
            }
            else if (st.LightType is 2 or 7 or 9) // LT_Pulse / LT_SubtlePulse / LT_TextureLoop fallback
            {
                float freq = st.Period > 0 ? 64f / st.Period : 2.2f;
                float phase = st.Phase * (MathF.Tau / 256f);
                float depth = st.LightType == 7 ? 0.20f : 0.45f;
                float pulse = (1f - depth) + depth * MathF.Sin(_bobTime * freq + phase);
                lt.LightEnergy = st.BaseEnergy * pulse;
            }
        }

        // Distance-cull ambient setpieces and advance scripted sequence steps, Havok Root Motion, & one-shot animations.
        foreach (var sp in _setpieces)
        {
            if (sp.ActiveRootMotion is { } rm)
            {
                var (worldPos, worldYaw, _, completed) = rm.Advance(dt);
                sp.Root.Position = ToGodot(worldPos);
                float deltaYaw = worldYaw - rm.OriginYawRadians;
                sp.Root.Basis = new Basis(Vector3.Up, deltaYaw) * sp.BaseBasis;
                if (completed && !rm.IsPoseActive)
                    sp.ActiveRootMotion = null;
            }

            if (sp.ActiveSequence is { } activeSeq)
            {
                if (sp.NativeRig is { } seqNative)
                {
                    seqNative.Active = true;
                    AdvanceSetpieceNativeRig(sp, seqNative, dt);
                }

                if (sp.ScriptedStepIndex >= 0 && sp.ScriptedStepIndex < sp.ScriptedSteps.Count)
                {
                    var step = sp.ScriptedSteps[sp.ScriptedStepIndex];
                    if (sp.ScriptedWaitRemaining > 0f)
                        sp.ScriptedWaitRemaining = MathF.Max(0f, sp.ScriptedWaitRemaining - dt);
                    bool animFinished = (!sp.HasPlayer || string.IsNullOrWhiteSpace(step.AnimationName) || step.Loop || !sp.IsAnimPlaying) &&
                                        (sp.ActiveRootMotion is null || step.Loop || sp.ActiveRootMotion.IsFinished);
                    if (animFinished && sp.ScriptedWaitRemaining <= 0f && !step.Loop)
                    {
                        sp.ScriptedStepIndex++;
                        StartSetpieceScriptedStep(sp);
                    }
                }
                else if (!activeSeq.Loop &&
                         (!sp.HasPlayer || !sp.IsAnimPlaying) &&
                         (sp.ActiveRootMotion is null || sp.ActiveRootMotion.IsFinished))
                {
                    if (sp.HeldPose is { } pose)
                    {
                        if (sp.NativeRig is { } nr && nr.Rig.TryReadClip(pose.ClipName, out var nativeClip))
                            sp.HeldPose = pose with { PositionSeconds = activeSeq.AnimationRate < 0f ? 0 : nativeClip.DurationSeconds };
                        else if (sp.Player?.GetAnimation(pose.ClipName) is { } animation)
                            sp.HeldPose = pose with { PositionSeconds = activeSeq.AnimationRate < 0f ? 0 : animation.Length };
                    }
                    sp.ActiveSequence = null;
                    if (!activeSeq.HoldFinalPose)
                    {
                        if (sp.NativeRig is not null) sp.NativeRig.Active = false;
                        if (sp.Player is not null) sp.Player.Active = false;
                        sp.ActiveRootMotion = null;
                    }
                    CutsceneDirector.CompleteSequence(activeSeq);
                }
            }
            else if (sp.NativeRig is { } ambientNative && sp.IsAmbientLoop)
            {
                float ambientRange = sp.IsWildlife ? 220f : 45f;
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < ambientRange;
                ambientNative.Active = shouldRun;
                if (shouldRun)
                {
                    if (!ambientNative.IsPlaying && ambientNative.CurrentClipName is { } ambClip)
                        ambientNative.Play(ambClip, loop: true, blendSeconds: 0f, allowPartial: false);
                    AdvanceSetpieceNativeRig(sp, ambientNative, dt);
                }
            }
            else if (sp.Player is not null && sp.IsAmbientLoop)
            {
                float ambientRange = sp.IsWildlife ? 220f : 45f;
                bool shouldRun = sp.Root.Visible && sp.Root.GlobalPosition.DistanceTo(playerPos) < ambientRange;
                if (sp.Player.Active != shouldRun) sp.Player.Active = shouldRun;
            }
            else if (sp.NativeRig is { IsPlaying: true } playingNative)
            {
                AdvanceSetpieceNativeRig(sp, playingNative, dt);
            }
        }

        // Update particle/visual effects after setpiece root motion & bone sockets advance
        // so socket-followed world emitters track moving vehicles with zero frame lag.
        EffectsRenderer.Update(dt, camPos);

        var movedMovers = MoverController.Advance(dt);
        foreach (var ms in movedMovers)
        {
            if (!_moversByRef.TryGetValue(ms.ActorExportRef, out var mv)) continue;
            ApplyMoverPose(mv, ms);

            if (!VehicleDirector.IsAttachedToVehicle && carryPlayer is not null &&
                ms.FrameDeltaMeters != System.Numerics.Vector3.Zero)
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

        if (VehicleDirector.IsAttachedToVehicle &&
            ResolveNativeRigByLabel(VehicleDirector.TargetActorLabel) is { } vehicleRig &&
            vehicleRig.TryGetBoneWorldTransform(VehicleDirector.MarkerBoneName ?? "PlayerSocket", out var socketXform))
        {
            var socketPos = socketXform.Origin;
            float socketYaw = ExtractSocketForwardYaw(socketXform,
                GodotObject.IsInstanceValid(vehicleRig.Root) ? vehicleRig.Root.GlobalRotation.Y : 0f);
            bool snap = VehicleDirector.HasPendingTeleportSnap;
            if (VehicleDirector.ComputeStepCarry(ToCore(playerPos), ToCore(socketPos), socketYaw, out _, out _, out float yawDelta))
                carryVehicleSocket?.Invoke(socketPos, socketYaw, yawDelta, snap);
        }

        foreach (var d in _doors)
        {
            d.NativeRig?.Advance(dt);
            if (d.ScriptedPlayback is { } playback)
            {
                bool canPass = playback.CanPass(d.Open);
                d.Collider.Disabled = !d.Data.BlocksPlayers ? !d.Data.CanBeUsed : canPass;
                d.OpenFraction = canPass ? 1f : 0f;
                if (playback.CompletedSequence is { } sequence)
                    CutsceneDirector.CompleteSequence(sequence);
                continue;
            }

            float target = d.Open ? 1f : 0f;
            if (MathF.Abs(d.OpenFraction - target) > 0.001f)
            {
                d.OpenFraction = Mathf.MoveToward(d.OpenFraction, target, dt * 1.15f);
                if (d.UsesSplitLeaves)
                {
                    foreach (var (node, closedPos, slideDelta) in d.SplitLeaves)
                        node.Position = closedPos + slideDelta * d.OpenFraction;
                }
                else if (!d.UsesSkeletalAnim)
                {
                    d.Panel.Position = d.SlideOffset * d.OpenFraction;
                }
            }
            d.Collider.Disabled = !d.Data.BlocksPlayers ? !d.Data.CanBeUsed : d.OpenFraction > 0.55f;
        }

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

        UpdateTriggerZones(playerPos, playerCollisionCenter);
        UpdateSoundZones(playerPos);
        UpdateCrosshairPrompt(camPos, camForward);
    }

    private void UpdateTriggerZones(Vector3 playerPos, Vector3? playerCollisionCenter)
    {
        foreach (var tz in _level.TriggerZones)
        {
            if (VolumeDirector.IsTriggerDisabled(tz.ActorExportRef)) continue;
            if (tz.TriggerOnlyOnce && _triggeredOnce.Contains(tz.Label)) continue;
            if (tz.MaxEnterCount > 0 && _triggerEnterCounts.GetValueOrDefault(tz.ActorExportRef) >= tz.MaxEnterCount) continue;

            bool wasInside = _insideTriggers.Contains(tz.ActorExportRef);
            bool inside = IsPlayerInsideTrigger(tz, playerPos, playerCollisionCenter, exitMarginMeters: wasInside ? 0.35f : 0f);
            if (inside && _insideTriggers.Add(tz.ActorExportRef))
            {
                _triggerEnterCounts[tz.ActorExportRef] = _triggerEnterCounts.GetValueOrDefault(tz.ActorExportRef) + 1;
                if (tz.TriggerOnlyOnce) _triggeredOnce.Add(tz.Label);
                ScriptRuntime.PublishMessage("MessageTriggerVolumeEnter", tz.Label, tz.ActorExportRef);
                ScriptRuntime.PublishMessage("MessageTriggerRadiusEnter", tz.Label, tz.ActorExportRef);
                ScriptRuntime.PublishMessage("MessageTriggerEnter", tz.Label, tz.ActorExportRef);
            }
            else if (!inside && _insideTriggers.Remove(tz.ActorExportRef))
            {
                ScriptRuntime.PublishMessage("MessageTriggerVolumeExit", tz.Label, tz.ActorExportRef);
            }
        }
    }

    private static bool IsPlayerInsideTrigger(
        LevelTriggerZone trigger, Vector3 feet, Vector3? collisionCenter, float exitMarginMeters = 0f) =>
        IsInsideTrigger(trigger, feet, exitMarginMeters) ||
        (trigger.SphereRadius <= 0f && collisionCenter is { } center && IsInsideTrigger(trigger, center, exitMarginMeters));

    private static bool IsInsideTrigger(LevelTriggerZone trigger, Vector3 position, float marginMeters = 0f)
    {
        var center = ToGodot(trigger.Center);
        if (trigger.SphereRadius > 0f)
        {
            float r = trigger.SphereRadius + MathF.Max(0f, marginMeters);
            return position.DistanceSquaredTo(center) <= r * r;
        }

        var half = ToGodot(trigger.HalfExtents);
        float m = MathF.Max(0f, marginMeters);
        return MathF.Abs(position.X - center.X) <= half.X + m &&
               MathF.Abs(position.Y - center.Y) <= half.Y + m &&
               MathF.Abs(position.Z - center.Z) <= half.Z + m;
    }

    public bool TryQueryWaterAt(Vector3 playerPos, out float surfaceY) =>
        VolumeDirector.TryQueryWaterAt(ToCore(playerPos), out surfaceY);

    public float QueryDamagePerSecondAt(Vector3 playerPos) =>
        VolumeDirector.QueryDamagePerSecondAt(ToCore(playerPos));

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

        int activeZone = AtmosphereDirector.ActiveZoneNumber;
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

    public IReadOnlyList<string> GetInsideTriggerLabels(Vector3 playerPos, Vector3? playerCollisionCenter)
    {
        return _level.TriggerZones.Where(trigger => IsPlayerInsideTrigger(trigger, playerPos, playerCollisionCenter))
            .Select(trigger => trigger.Label).ToArray();
    }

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
        var destructibles = _destructibles.Select(prop => new NearbyInteractableInfo(prop.Data.Label,
            prop.Data.ClassName, prop.Data.ActorExportRef, "Destructible", origin.DistanceTo(ResolveDestructiblePosition(prop)),
            false, prop.Destroyed, shockableRefs.Contains(prop.Data.ActorExportRef)));
        return pickups.Concat(destructibles).Where(item => item.DistanceMeters <= radiusMeters)
            .OrderBy(item => item.DistanceMeters).Take(maxCount).ToArray();
    }

    public RaycastColliderMetadata? TryResolveDynamicCollider(ulong colliderId) =>
        _dynamicColliderMetadata.GetValueOrDefault(colliderId);

    private void UpdateSoundZones(Vector3 playerPos)
    {
        LevelSoundZone? best = null;
        float bestDistSq = float.PositiveInfinity;
        foreach (var sz in _level.SoundZones)
        {
            var p = ToGodot(sz.Position);
            float d2 = playerPos.DistanceSquaredTo(p);
            if (d2 <= sz.RadiusMeters * sz.RadiusMeters && d2 < bestDistSq)
            {
                bestDistSq = d2;
                best = sz;
            }
        }
        if (best is not null && !string.Equals(_activeSoundZone, best.Label, StringComparison.OrdinalIgnoreCase))
        {
            _activeSoundZone = best.Label;
            _audio.EnterSoundZone(best.Schema1, best.Schema2);
        }
    }

    private Vector3 GetDoorWorldCenter(DoorState d) => d.Root.ToGlobal(d.LocalCenter);

    private (DoorState? Door, PickupState? Pickup) FindLookTarget(Vector3 camPos, Vector3 camForward)
    {
        DoorState? bestDoor = null;
        PickupState? bestPickup = null;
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
            if (score < bestScore) { bestScore = score; bestDoor = d; bestPickup = null; }
        }

        foreach (var p in _interactables)
        {
            if (p.Collected || !p.Root.Visible || !p.Root.IsVisibleInTree()) continue;
            if (p.Data.Kind == InteractableKind.Switch &&
                (p.Activated || ScriptRuntime.IsSenderScriptActive(p.Data.Label))) continue;
            if (!PickupAim.TryGetScore(p.Aim, p.Root.GlobalPosition, camPos, camForward, out float score)) continue;
            if (score < bestScore) { bestScore = score; bestPickup = p; bestDoor = null; }
        }

        return (bestDoor, bestPickup);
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
            string niceName = !string.IsNullOrWhiteSpace(pickup.Data.FriendlyName) &&
                              !pickup.Data.FriendlyName.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
                              !pickup.Data.FriendlyName.Equals("Unknown Item", StringComparison.OrdinalIgnoreCase)
                ? pickup.Data.FriendlyName
                : Localization.ResolveDisplayName(pickup.Data.Label);
            string verb = !string.IsNullOrWhiteSpace(pickup.Data.UseVerbText) ? pickup.Data.UseVerbText : "Take";
            CurrentPrompt = pickup.Data.Kind switch
            {
                InteractableKind.AudioDiary => GameplayHud.FormatTwoLinePrompt(niceName, "Play Audio Diary"),
                InteractableKind.Switch => pickup.IsShockable
                    ? GameplayHud.FormatTwoLinePrompt(niceName, "Zap with Electro Bolt (or [E])", "SHOCKABLE")
                    : GameplayHud.FormatTwoLinePrompt(niceName, verb == "Take" ? "Activate" : verb),
                InteractableKind.VendingOrStation or InteractableKind.Weapon or
                InteractableKind.Plasmid or InteractableKind.KeyOrQuestItem =>
                    GameplayHud.FormatTwoLinePrompt(niceName, verb),
                _ => GameplayHud.FormatTwoLinePrompt(
                    !string.IsNullOrWhiteSpace(pickup.Data.FriendlyName)
                        ? niceName
                        : Localization.ResolveDisplayName(pickup.Data.ClassName.Replace("Pickup", "")),
                    verb)
            };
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

        if (pickup is not null)
        {
            if (pickup.Data.Kind == InteractableKind.Switch)
            {
                ActivateSwitch(pickup, viaShock: false);
            }
            else if (pickup.Data.Kind == InteractableKind.VendingOrStation)
            {
                string stationName = !string.IsNullOrWhiteSpace(pickup.Data.FriendlyName)
                    ? pickup.Data.FriendlyName
                    : Localization.ResolveDisplayName(pickup.Data.ClassName);
                if (pickup.Data.IsHealingStation)
                {
                    _audio.PlaySfx("pickup");
                    _playerState.CollectPickup("MedHypoPickup");
                    ShowToast($"Restored at {stationName}");
                }
                else
                {
                    _audio.PlaySfx("switch");
                    ShowToast($"Used {stationName}");
                }
                PublishObjectUsed(pickup.Data.Label, pickup.Data.ClassName, pickup.Data.ActorExportRef, "Used");
                ScriptRuntime.Advance(0);
            }
            else
            {
                ClearLookHighlight();
                pickup.Collected = true;
                pickup.Root.Visible = false;
                if (_actorNodes.TryGetValue(pickup.Data.ActorExportRef, out var nodes))
                    foreach (var n in nodes) n.Visible = false;

                int? itemRef = pickup.Data.ItemClassRef != 0 ? pickup.Data.ItemClassRef : null;
                string msg = InventoryDirector.CollectPickup(
                    pickup.Data.ItemClassName, pickup.Data.ClassName, pickup.Data.StackSize, itemRef);
                if (pickup.Data.Kind == InteractableKind.AudioDiary)
                {
                    msg = _audio.PlayNextAudioDiary();
                    string? itemLeaf = pickup.Data.ItemClassName is { } ic ? ic[(ic.LastIndexOf('.') + 1)..] : null;
                    string? diaryText = (itemLeaf is not null ? Localization.TryGetDiaryText(itemLeaf) : null)
                        ?? Localization.TryGetDiaryText(pickup.Data.Label);
                    if (diaryText is not null)
                        CutsceneDirector.HandleWorldAction(new WorldActionRequest(ScriptRuntime.TimeSeconds, 0, 0, "ActionAISpeech",
                            new Dictionary<string, object?> { ["Subtitle"] = diaryText, ["Duration"] = 8f }, Array.Empty<int>()));
                }
                else
                {
                    _audio.PlaySfx("pickup");
                }
                if (!string.IsNullOrWhiteSpace(msg)) ShowToast(msg);
                PublishObjectUsed(pickup.Data.Label, pickup.Data.ClassName, pickup.Data.ActorExportRef, "PickedUp");
                ScriptRuntime.Advance(0);
            }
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

    private void PublishObjectUsed(string label, string className, int actorRef, string reason)
    {
        var fields = new Dictionary<string, object?> { ["Reason"] = reason, ["Instigator"] = "Player" };
        ScriptRuntime.PublishMessage("MessageRAReacted", label, actorRef, fields);
        ScriptRuntime.PublishMessage("MessagePlayerUsedObject", label, actorRef, fields);
        if (!string.IsNullOrWhiteSpace(className) && !className.Equals(label, StringComparison.OrdinalIgnoreCase))
            ScriptRuntime.PublishMessage("MessagePlayerUsedObject", className, actorRef, fields);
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
            foreach (var p in _interactables)
            {
                if (p.Data.Kind == InteractableKind.Switch && !p.Activated && p.Root.GlobalPosition.DistanceTo(hitPos) < 3.8f)
                {
                    ActivateSwitch(p, viaShock: true);
                    return;
                }
            }
            // Priority 2: Direct Electro Bolt on a locked/shockable door
            foreach (var d in _doors)
            {
                var center = GetDoorWorldCenter(d);
                if (d.Locked && center.DistanceTo(hitPos) < 3.8f)
                {
                    SetDoorLocked(d, false);
                    SetDoorOpen(d, true);
                    ShowToast($"Short-circuited & unlocked {d.Data.Label}!");
                    ScriptRuntime.PublishMessage("MessageRAReacted", d.Data.Label, d.Data.ActorExportRef,
                        new Dictionary<string, object?> { ["Reason"] = "Shocked" });
                    return;
                }
            }
        }

        foreach (var p in _interactables)
        {
            if (p.Data.Kind == InteractableKind.Switch && !p.Activated && p.Root.GlobalPosition.DistanceTo(hitPos) < 2.5f)
            {
                ActivateSwitch(p, viaShock: false);
                return;
            }
        }
    }

    private bool TryDamageDestructible(Vector3 hitPos, bool isShock, bool isMelee)
    {
        float maxDist = isMelee ? 2.8f : (isShock ? 2.2f : 1.8f);
        DestructibleState? best = null;
        float bestDist = maxDist;
        foreach (var d in _destructibles)
        {
            if (d.Destroyed) continue;
            var pos = ResolveDestructiblePosition(d);
            float dist = pos.DistanceTo(hitPos);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = d;
            }
        }
        if (best is null) return false;

        if (best.Data.DestroysOnDamage)
        {
            best.Destroyed = true;
            if (_actorNodes.TryGetValue(best.Data.ActorExportRef, out var nodes))
            {
                foreach (var n in nodes)
                {
                    if (!GodotObject.IsInstanceValid(n)) continue;
                    n.Visible = false;
                    SetCollisionShapesDisabledRecursive(n, true);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(best.Data.EffectTag))
        {
            EffectsDirector.HandleWorldAction(new WorldActionRequest(
                ScriptRuntime.TimeSeconds, 0, 0, "ActionPlayEffect",
                new Dictionary<string, object?> { ["EffectTag"] = best.Data.EffectTag, ["ActorLabel"] = best.Data.Label },
                new[] { best.Data.ActorExportRef }));
        }

        if (best.Data.NotifiesScriptingOnDamage && !best.Notified)
        {
            best.Notified = true;
            string reason = !string.IsNullOrWhiteSpace(best.Data.NotifyReason)
                ? best.Data.NotifyReason
                : (isShock ? "Shocked" : "Damaged");
            var fields = new Dictionary<string, object?>
            {
                ["RA"] = best.Data.Label,
                ["Reason"] = reason,
                ["Instigator"] = "Player"
            };
            ScriptRuntime.PublishMessage("MessageRAReacted", best.Data.Label, best.Data.ActorExportRef, fields);
            ScriptRuntime.Advance(0);
        }

        ShowToast(best.Data.DestroysOnDamage ? $"Smashed {best.Data.Label}!" : $"Damaged {best.Data.Label}");
        return true;
    }

    private Vector3 ResolveDestructiblePosition(DestructibleState d)
    {
        if (_actorNodes.TryGetValue(d.Data.ActorExportRef, out var nodes) &&
            nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } n)
            return n.GlobalPosition;
        return ToGodot(d.Data.Position);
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
        if (sw.Activated ||
            ScriptRuntime.IsSenderScriptActive(sw.Data.Label) ||
            (ScriptRuntime.TimeSeconds - sw.LastActivatedTime < 0.6))
            return;
        sw.LastActivatedTime = ScriptRuntime.TimeSeconds;
        if (sw.IsOneShotSwitch)
            sw.Activated = true;
        ClearLookHighlight();
        _audio.PlaySfx(viaShock ? "electro_bolt" : "switch");
        PublishObjectUsed(sw.Data.Label, sw.Data.ClassName, sw.Data.ActorExportRef, viaShock ? "Shocked" : "Used");
        if (viaShock)
            ScriptRuntime.PublishMessage("MessageReactiveActorAcquiredState", sw.Data.Label, sw.Data.ActorExportRef,
                new Dictionary<string, object?> { ["State"] = "STIMULUS_Shocked" });

        // First unlock any door explicitly linked to this switch via ClassDefaults / ScriptGraph metadata!
        var linkedDoors = _doors.Where(d =>
            !string.IsNullOrEmpty(d.Data.LinkedSwitchLabel) &&
            (d.Data.LinkedSwitchLabel.Equals(sw.Data.Label, StringComparison.OrdinalIgnoreCase) ||
             d.Data.LinkedSwitchLabel.Equals(sw.Data.ActorName, StringComparison.OrdinalIgnoreCase))).ToList();

        if (linkedDoors.Count > 0)
        {
            foreach (var ld in linkedDoors)
            {
                SetDoorLocked(ld, false);
                SetDoorOpen(ld, true);
            }
            string verb = viaShock ? "Short-circuited" : "Activated";
            ShowToast($"{verb} {sw.Data.Label} -> Opened {string.Join(", ", linkedDoors.Select(x => x.Data.Label))}");
            return;
        }

        var nearestLocked = _doors
            .Where(d => d.Locked)
            .OrderBy(d => GetDoorWorldCenter(d).DistanceTo(sw.Root.GlobalPosition))
            .FirstOrDefault();
        if (nearestLocked is not null && GetDoorWorldCenter(nearestLocked).DistanceTo(sw.Root.GlobalPosition) < 18f)
        {
            SetDoorLocked(nearestLocked, false);
            SetDoorOpen(nearestLocked, true);
            ShowToast($"Activated {sw.Data.Label} -> Unlocked {nearestLocked.Data.Label}");
        }
        else
        {
            ShowToast($"Activated {sw.Data.Label}");
        }
        ScriptRuntime.Advance(0);
    }

    private void SetDoorLocked(DoorState d, bool locked)
    {
        d.Locked = locked;
        var c = locked
            ? (d.Data.IsShockable ? new Color(0.25f, 0.80f, 1.0f) : new Color(1f, 0.20f, 0.14f))
            : new Color(0.20f, 0.95f, 0.50f);
        d.StatusMat.AlbedoColor = c;
        d.StatusMat.Emission = c;
    }

    private void SetDoorOpen(DoorState d, bool open)
    {
        if (d.Open == open) return;
        if (d.ScriptedPlayback?.Active is { } sequence)
        {
            if (!sequence.Loop) return;
            CutsceneDirector.CompleteSequence(sequence);
        }
        d.Open = open;
        if (d.UsesSkeletalAnim && d.NativeRig is { } nativeDoor)
        {
            if (open)
                nativeDoor.Play(d.OpenClipName, loop: false, blendSeconds: 0.08f, forceRestart: true, allowPartial: false);
            else if (!string.IsNullOrEmpty(d.CloseClipName))
                nativeDoor.Play(d.CloseClipName, loop: false, blendSeconds: 0.08f, forceRestart: true, allowPartial: false);
            else if (!string.IsNullOrEmpty(d.OpenClipName))
                nativeDoor.PlayBackwards(d.OpenClipName, blendSeconds: 0.08f, allowPartial: false);
        }
        else if (d.UsesSkeletalAnim && d.AnimPlayer is not null)
        {
            if (open)
            {
                GltfRigLoader.PlayClip(d.AnimPlayer, d.OpenClipName, loop: false, blendSeconds: 0.08f, forceRestart: true);
            }
            else if (!string.IsNullOrEmpty(d.CloseClipName))
            {
                GltfRigLoader.PlayClip(d.AnimPlayer, d.CloseClipName, loop: false, blendSeconds: 0.08f, forceRestart: true);
            }
            else if (!string.IsNullOrEmpty(d.OpenClipName))
            {
                d.AnimPlayer.PlayBackwards(d.OpenClipName);
            }
        }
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

    public void AdvanceActiveAnimations(float dt)
    {
        foreach (var sp in _setpieces)
            if (sp.Player is not null && sp.Player.Active && sp.Player.IsPlaying())
                sp.Player.Advance(dt);
    }

    public void NotifyMovementGoalReached(string enemyLabel, string? goalName)
    {
        if (!string.IsNullOrWhiteSpace(goalName))
            _completedGoals.Add(goalName);
        if (!string.IsNullOrWhiteSpace(enemyLabel))
        {
            _completedGoals.Add(enemyLabel);
            ScriptRuntime.PublishMessage("MessageGoalComplete", enemyLabel, null,
                new Dictionary<string, object?> { ["GoalName"] = goalName ?? "", ["AILabel"] = enemyLabel });
        }
    }

    public IReadOnlyList<int> ResolveActorsByLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return Array.Empty<int>();
        bool hasStatic = _level.ActorsByLabel.TryGetValue(label, out var list);
        bool hasDyn = _dynamicRefsByLabel.TryGetValue(label, out var dlist);
        if (!hasStatic && !hasDyn) return Array.Empty<int>();
        if (hasStatic && !hasDyn) return list!;
        if (!hasStatic && hasDyn) return dlist!;
        return list!.Concat(dlist!).Distinct().ToArray();
    }

    public void OnWorldAction(WorldActionRequest req)
    {
        FiredScriptActions++;
        DiagnosticsBuffer.RecordScriptAction(req.TimeSeconds, req.ScriptRef,
            _scriptLabelsByRef.GetValueOrDefault(req.ScriptRef, ""), req.ActionRef, req.ActionClass,
            DiagnosticEventRingBuffer.FormatActionSummary(req));
        if (req.ActionRef > 0) _dispatchedWorldActions.Add(req.ActionRef);
        WorldActionDispatched?.Invoke(req);

        // Route cutscene, choreography, world effects, and movers cleanly!
        _startedSequenceIdsThisAction.Clear();
        bool cutsceneHandled = CutsceneDirector.HandleWorldAction(req);
        if (_startedSequenceIdsThisAction.Count > 0 &&
            ((req.ActionClass == "ActionPlayAnimation" &&
                req.Args.TryGetValue("bWaitForCompletion", out var wc) && bool.TryParse(wc?.ToString(), out bool wcb) && wcb) ||
             (req.ActionClass == "ActionPlayScriptedHandAnimation" &&
                req.Args.TryGetValue("WaitForAnimationToFinish", out var wh) && bool.TryParse(wh?.ToString(), out bool whb) && whb)))
        {
            _sequenceWaits[(req.ScriptRef, req.ActionRef)] = (req, _startedSequenceIdsThisAction.ToArray());
        }

        bool choreographyHandled = ChoreographyDirector.HandleWorldAction(req);
        if (req.ActionClass == "ActionForcePlayerMove" && choreographyHandled)
            _completedForceMoveRefs.Add(req.ActionRef);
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

        bool moverHandled = MoverController.HandleWorldAction(req);
        if (moverHandled)
            ObserveMoverCommands();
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
                        if (req.ActionClass == "ActionUnlockDoor") SetDoorLocked(target, false);
                        else if (req.ActionClass == "ActionLockDoor") SetDoorLocked(target, true);
                        else if (req.ActionClass == "ActionOpenDoor") { SetDoorLocked(target, false); SetDoorOpen(target, true); }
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
                    HandleLightSetProperty(req);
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
                    ToggleMatchingTriggerLights(req);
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

    private IEnumerable<Node3D> ResolveTargetNodes(ActorStateTarget target)
    {
        var seen = new HashSet<Node3D>();
        if (target.ActorRef is int actorRef && _actorNodes.TryGetValue(actorRef, out var directNodes))
        {
            foreach (var n in directNodes)
                if (GodotObject.IsInstanceValid(n) && seen.Add(n))
                    yield return n;
        }
        if (!string.IsNullOrWhiteSpace(target.Label))
        {
            if (_dynamicNodesByLabel.TryGetValue(target.Label, out var dnodes))
                foreach (var n in dnodes)
                    if (GodotObject.IsInstanceValid(n) && seen.Add(n))
                        yield return n;
            if (_setpiecesByLabel.TryGetValue(target.Label, out var sps))
                foreach (var sp in sps)
                    if (GodotObject.IsInstanceValid(sp.Root) && seen.Add(sp.Root))
                        yield return sp.Root;
            if (_level.ActorsByLabel.TryGetValue(target.Label, out var refs))
                foreach (int r in refs)
                    if (_actorNodes.TryGetValue(r, out var nodes))
                        foreach (var n in nodes)
                            if (GodotObject.IsInstanceValid(n) && seen.Add(n))
                                yield return n;
        }
    }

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
            if (ch.IsDestroyed)
            {
                foreach (var d in _destructibles)
                    if (d.Data.Label.Equals(lbl, StringComparison.OrdinalIgnoreCase) ||
                        d.Data.ActorName.Equals(lbl, StringComparison.OrdinalIgnoreCase))
                        d.Destroyed = true;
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
            if (ch.IsDestroyed)
            {
                foreach (var d in _destructibles)
                    if (d.Data.ActorExportRef == aref)
                        d.Destroyed = true;
            }
        }

        IReadOnlyList<int> refList = ch.Target.ActorRef is int r ? new[] { r } : Array.Empty<int>();
        ActorVisibilityChanged?.Invoke(refList, ch.Target.Label, visible);
    }

    private void ToggleMatchingTriggerLights(WorldActionRequest req)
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

            st.BaseEnergy = (st.IsDirectional
                ? GodotLevelBuilder.DirectionalEnergy(st.Brightness)
                : (st.IsSpot ? GodotLevelBuilder.SpotEnergy(st.Brightness) : GodotLevelBuilder.OmniEnergy(st.Brightness))) * st.EnergyScale;

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                lt.Visible = turnOn;
                lt.LightEnergy = turnOn ? st.BaseEnergy : 0f;
            }
            _builtLevel?.SetBoundMaterialLightState(lightRef, turnOn, st.Brightness, st.LightColor);
        }
    }

    private void OnActorStateLightChanged(ActorLightChange ch)
    {
        var matchedLightRefs = new HashSet<int>();
        if (ch.Target.ActorRef is int directRef && _lightStatesByRef.ContainsKey(directRef))
            matchedLightRefs.Add(directRef);

        if (!string.IsNullOrWhiteSpace(ch.Target.Label))
        {
            string lbl = ch.Target.Label.Trim();
            if (_lightRefsByKey.TryGetValue(lbl, out var byKey))
                matchedLightRefs.UnionWith(byKey);
            if (_level.ActorsByLabel.TryGetValue(lbl, out var byActors))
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
            if (ch.Properties.LightColor is { } col)
                st.LightColor = new Color(col.R / 255f, col.G / 255f, col.B / 255f);
            if (ch.Properties.LightBrightness is float br)
            {
                st.Brightness = Math.Max(0f, br);
                if (st.Brightness > 0.01f)
                    st.OnBrightness = st.Brightness;
            }
            if (ch.Properties.LightPeriod is byte per)
                st.Period = per;
            if (ch.Properties.LightPhase is byte ph)
            {
                st.Phase = ph;
                st.Elapsed = 0f;
            }
            if (ch.Properties.LightType is byte ltType)
            {
                if (st.LightType != ltType || ltType is 8 or 9)
                    st.Elapsed = 0f;
                st.LightType = ltType;
                if (ltType != 0)
                {
                    st.OnLightType = ltType;
                    if (ch.Properties.LightBrightness is null && st.Brightness <= 0.01f)
                        st.Brightness = st.OnBrightness > 0.01f ? st.OnBrightness : 1f;
                }
            }

            st.BaseEnergy = (st.IsDirectional
                ? GodotLevelBuilder.DirectionalEnergy(st.Brightness)
                : (st.IsSpot ? GodotLevelBuilder.SpotEnergy(st.Brightness) : GodotLevelBuilder.OmniEnergy(st.Brightness))) * st.EnergyScale;

            foreach (var lt in st.Nodes)
            {
                if (!GodotObject.IsInstanceValid(lt)) continue;
                handledNodes.Add(lt);
                lt.LightColor = st.LightColor;
                if (ch.Properties.CastsShadowMapShadows is bool cast)
                    lt.ShadowEnabled = cast;
                lt.Visible = st.LightType != 0;
                lt.LightEnergy = st.LightType == 0 ? 0f : st.BaseEnergy * st.DimMultiplier;
            }

            if (st.LightType is 2 or 3 or 4 or 7 or 8 or 9)
                ApplyAnimatedLightFrame(lightRef, st, 0f);
            else
                _builtLevel?.SetBoundMaterialLightState(lightRef, st.LightType != 0, st.Brightness, st.LightColor);
        }

        foreach (var n in ResolveTargetNodes(ch.Target))
        {
            if (n is not Light3D lt || handledNodes.Contains(lt)) continue;
            if (!_animatedLights.TryGetValue(lt, out var st))
            {
                st = new AnimatedLightState
                {
                    BaseEnergy = lt.LightEnergy,
                    LightType = 1,
                    Period = 32,
                    Phase = 0,
                    Seed = (float)(lt.GetInstanceId() % 997) * 0.13f
                };
                _animatedLights[lt] = st;
            }
            if (ch.Properties.LightColor is { } col)
                lt.LightColor = new Color(col.R / 255f, col.G / 255f, col.B / 255f);
            if (ch.Properties.CastsShadowMapShadows is bool cast)
                lt.ShadowEnabled = cast;
            if (ch.Properties.LightBrightness is float br)
                st.BaseEnergy = lt is SpotLight3D ? GodotLevelBuilder.SpotEnergy(br) : GodotLevelBuilder.OmniEnergy(br);
            if (ch.Properties.LightPeriod is byte per)
                st.Period = per;
            if (ch.Properties.LightPhase is byte ph)
                st.Phase = ph;
            if (ch.Properties.LightType is byte ltType)
                st.LightType = ltType;

            lt.Visible = st.LightType != 0;
            if (st.LightType == 0)
                lt.LightEnergy = 0f;
            else if (st.LightType == 1)
                lt.LightEnergy = st.BaseEnergy;
        }
    }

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

    private void OnRadioLogStarted(RadioLogPlaybackRequest req)
    {
        _activeRadioLogDuration = null;
        _activeRadioLogRemaining = 5.5;
        _dispatchingRadioLog = req;
        try
        {
            EffectsDirector.HandleWorldAction(new WorldActionRequest(
                ScriptRuntime.TimeSeconds, 0, 0, "ActionPlayEffect",
                new Dictionary<string, object?> { ["EffectTag"] = req.EffectTag, ["ActorLabel"] = "Player" },
                Array.Empty<int>()));
        }
        finally
        {
            _dispatchingRadioLog = null;
        }

        string? body = Localization.TryGetDiaryText(req.ClassName);
        string title = !string.IsNullOrWhiteSpace(req.FriendlyTitle) ? req.FriendlyTitle : Localization.ResolveDisplayName(req.ClassName);
        string speaker = !string.IsNullOrWhiteSpace(req.SpeakerName) ? req.SpeakerName : "Radio";
        ActiveRadioLogSummary = $"{speaker}: {title}";
        string subtitle = !string.IsNullOrWhiteSpace(body) ? $"{speaker}: \"{body}\"" : $"{speaker}: {title}";
        _activeRadioLogSubtitle = subtitle;
        CutsceneDirector.ShowTimedSubtitle(subtitle,
            _activeRadioLogDuration is double rd && double.IsFinite(rd) && rd > 0 ? (float)rd : 0f);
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
            DestructibleState? anyDestructible = null;
            foreach (var d in _destructibles)
            {
                if (!d.Data.Label.Equals(label, StringComparison.OrdinalIgnoreCase) &&
                    !d.Data.ActorName.Equals(label, StringComparison.OrdinalIgnoreCase))
                    continue;
                anyDestructible ??= d;
                if (!d.Destroyed)
                {
                    position = ResolveDestructiblePosition(d);
                    isActive = true;
                    return true;
                }
            }
            if (anyDestructible is not null)
            {
                position = ResolveDestructiblePosition(anyDestructible);
                isActive = false;
                return true;
            }
            if (_doorsByLabel.TryGetValue(label, out var door))
            {
                position = GetDoorWorldCenter(door);
                isActive = true;
                return true;
            }
            if (_liveMarkerPositions.TryGetValue(label, out var mpos))
            {
                position = mpos;
                isActive = true;
                return true;
            }
            if (_dynamicNodesByLabel.TryGetValue(label, out var dnodes) &&
                dnodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } dn)
            {
                position = dn.GlobalPosition;
                isActive = dn.Visible;
                return true;
            }
            if (_level.ActorsByLabel.TryGetValue(label, out var refs))
            {
                foreach (int r in refs)
                    if (_actorNodes.TryGetValue(r, out var nodes) && nodes.FirstOrDefault(GodotObject.IsInstanceValid) is { } n)
                    {
                        position = n.GlobalPosition;
                        isActive = n.Visible;
                        return true;
                    }
            }
        }
        position = Vector3.Zero;
        isActive = false;
        return false;
    }

    public double? GetExpectedWorldActionDuration(WorldActionRequest request)
    {
        if (request.ActionClass is "ActionPlayMovie" or "ActionPlayBinkMovie" &&
            CutsceneDirector.GetExpectedMovieDuration(request) is double movieDuration)
        {
            return movieDuration;
        }

        if (request.ActionClass == "ActionWaitForQuestLogToFinish" && !StoryDirector.IsWorldActionComplete(request))
            return _activeRadioLogDuration;

        if (request.ActionClass == "ActionPlayAnimation" &&
            _sequenceWaits.TryGetValue((request.ScriptRef, request.ActionRef), out var wait) &&
            ReferenceEquals(wait.Request, request))
        {
            var duration = _doors.Select(door => door.ScriptedPlayback)
                .Where(playback => playback?.Active is { } sequence && wait.SequenceIds.Contains(sequence.SequenceId))
                .Select(playback => playback!.ExpectedDuration)
                .DefaultIfEmpty(0)
                .Max();
            if (duration > 0) return duration;
        }

        return CutsceneDirector.GetExpectedHandActionDuration(request);
    }

    public bool IsWorldActionComplete(WorldActionRequest request)
    {
        if (StoryDirector.IsWorldActionComplete(request))
            return true;

        if (CutsceneDirector.IsWorldActionComplete(request))
            return true;

        if (request.ActionClass.Equals("ActionForcePlayerMove", StringComparison.OrdinalIgnoreCase))
            return _completedForceMoveRefs.Contains(request.ActionRef);

        if (request.ActionClass.Equals("ActionWaitUntilActorHasLanded", StringComparison.OrdinalIgnoreCase))
            return _playerOnFloor;

        if (request.ActionClass.Equals("ActionPlayEffectAndWaitForStart", StringComparison.OrdinalIgnoreCase))
            return EffectsDirector.HasEffectStarted(request);

        if (request.ActionClass.Equals("ActionStopScriptedHandAnimationSequence", StringComparison.OrdinalIgnoreCase))
            return !CutsceneDirector.ActiveSequenceActors.Any(a => a.IsFirstPersonHands);

        if (request.ActionClass.Equals("ActionWaitForGoal", StringComparison.OrdinalIgnoreCase))
        {
            string? goal = request.Args.TryGetValue("GoalName", out var gn) ? gn?.ToString() : null;
            string? target = request.Args.TryGetValue("Target", out var tg) ? tg?.ToString()
                           : (request.Args.TryGetValue("AILabel", out var ai) ? ai?.ToString() : null);
            return (!string.IsNullOrWhiteSpace(goal) && _completedGoals.Contains(goal)) ||
                   (!string.IsNullOrWhiteSpace(target) && _completedGoals.Contains(target));
        }

        if (request.ActionClass is "ActionPlayAnimation" or "ActionPlayScriptedHandAnimation")
        {
            return !_sequenceWaits.TryGetValue((request.ScriptRef, request.ActionRef), out var wait) ||
                   !ReferenceEquals(wait.Request, request) ||
                   !CutsceneDirector.ActiveSequenceActors.Any(a => wait.SequenceIds.Contains(a.SequenceId));
        }

        return false;
    }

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
        _triggeredOnce.ToList(),
        defeatedEnemies,
        ScriptRuntime.CaptureSnapshot(),
        MoverController.CaptureSnapshot(),
        EffectsDirector.CaptureSnapshot(),
        ChoreographyDirector.CaptureSnapshot(),
        ActorStateDirector.CaptureSnapshot(),
        StoryDirector.CaptureSnapshot(),
        InventoryDirector.CaptureSnapshot(),
        CutsceneDirector.CaptureHandSnapshot(),
        _propDynamics.CaptureSnapshot(),
        CaptureSetpiecePoses())
    {
        VolumeSnapshot = VolumeDirector.CaptureSnapshot(),
        ActivatedSwitches = _interactables
            .Where(i => i.Data.Kind == InteractableKind.Switch && i.Activated)
            .Select(i => i.Data.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
        TriggerEnterCounts = _triggerEnterCounts.Count > 0
            ? new Dictionary<int, int>(_triggerEnterCounts)
            : null
    };

    private List<SetpiecePoseSnapshot> CaptureSetpiecePoses()
    {
        var poses = new List<SetpiecePoseSnapshot>();
        foreach (var setpiece in _setpieces)
        {
            if (setpiece.HeldPose is not { } pose) continue;
            if (setpiece.NativeRig is { IsPlaying: true } nr)
                pose = pose with { PositionSeconds = nr.CurrentTimeSeconds };
            else if (setpiece.Player is { } player && player.IsPlaying())
                pose = pose with { PositionSeconds = player.CurrentAnimationPosition };
            poses.Add(pose);
        }
        return poses;
    }

    private void RestoreSetpiecePoses(IReadOnlyList<SetpiecePoseSnapshot>? poses)
    {
        foreach (var setpiece in _setpieces)
        {
            if ((setpiece.NativeClipSource is null && !setpiece.IsChildAttachment) ||
                setpiece.StartingPoseAnimation is not { } startingPose) continue;

            var pose = poses?.FirstOrDefault(candidate => candidate.ActorRef == setpiece.ActorExportRef &&
                !string.IsNullOrWhiteSpace(candidate.ClipName) && double.IsFinite(candidate.PositionSeconds));
            string requested = pose?.ClipName ?? startingPose;
            if (setpiece.NativeRig is { } nr)
            {
                setpiece.HeldPose = null;
                setpiece.ActiveSequence = null;
                setpiece.ActiveRootMotion = null;
                if (nr.ResolveClipName(requested, allowPartial: false) is not { } nativeClip)
                    continue;
                nr.Park(nativeClip, pose?.PositionSeconds ?? 0, allowPartial: false);
                setpiece.HeldPose = pose;
                if (setpiece.IsChildAttachment)
                    foreach (var collider in setpiece.Colliders)
                        if (GodotObject.IsInstanceValid(collider))
                            collider.Disabled = pose is not null && IsOpeningClip(nativeClip);
                continue;
            }
            if (setpiece.Player is null || GltfRigLoader.ResolveAnimName(setpiece.Player, requested, allowPartial: false) is null)
                TryEnableNativeSetpieceClip(setpiece, requested);

            setpiece.HeldPose = null;
            setpiece.ActiveSequence = null;
            setpiece.ActiveRootMotion = null;
            if (setpiece.Player is not { } player ||
                GltfRigLoader.ResolveAnimName(player, requested, allowPartial: false) is not { } clip)
                continue;

            ParkSetpiecePose(player, clip, pose?.PositionSeconds ?? 0);
            setpiece.HeldPose = pose;
            if (setpiece.IsChildAttachment)
                foreach (var collider in setpiece.Colliders)
                    if (GodotObject.IsInstanceValid(collider))
                        collider.Disabled = pose is not null && IsOpeningClip(clip);
        }
    }

    public void RestoreSave(PlayerSaveState save)
    {
        DiagnosticsBuffer.Clear();
        ClearLookHighlight();
        VehicleDirector.ResetOnMapLoad();
        MaterialDirector.ResetOnMapLoad();
        RegisterMaterialSequencesInDirector();
        UpdateProjector35mmVisuals();
        _activeRadioLogSubtitle = null;
        SecurityCameras.Reset();
        CutsceneDirector.ResetPlayerRestrictions();
        RestoreSetpiecePoses(save.SetpiecePoses);
        _playerState.RestoreFromSave(save);
        if (save.InventorySnapshot is not null)
            InventoryDirector.RestoreSnapshot(save.InventorySnapshot);
        if (save.ScriptedHandSnapshot is not null)
            CutsceneDirector.RestoreHandSnapshot(save.ScriptedHandSnapshot);
        var unlocked = new HashSet<string>(save.UnlockedDoors, StringComparer.OrdinalIgnoreCase);
        var opened = new HashSet<string>(save.OpenedDoors, StringComparer.OrdinalIgnoreCase);
        foreach (var d in _doors)
        {
            SetDoorLocked(d, !unlocked.Contains(d.Data.Label));
            d.ScriptedPlayback?.Reset();
            d.Open = opened.Contains(d.Data.Label);
            d.OpenFraction = d.Open ? 1f : 0f;
            if (d.UsesSkeletalAnim && d.NativeRig is { } nativeDoor && !string.IsNullOrEmpty(d.OpenClipName))
            {
                double targetTime = d.Open && nativeDoor.Rig.TryReadClip(d.OpenClipName, out var clip) ? clip.DurationSeconds : 0.0;
                nativeDoor.Park(d.OpenClipName, targetTime, allowPartial: false);
            }
            else if (d.UsesSkeletalAnim && d.AnimPlayer is not null && !string.IsNullOrEmpty(d.OpenClipName))
            {
                var anim = d.AnimPlayer.GetAnimation(d.OpenClipName);
                d.AnimPlayer.Play(d.OpenClipName, customBlend: 0f);
                d.AnimPlayer.Seek(d.Open && anim is not null ? anim.Length : 0.0, update: true);
                d.AnimPlayer.Pause();
            }
            else if (d.UsesSplitLeaves)
            {
                foreach (var (node, closedPos, slideDelta) in d.SplitLeaves)
                    node.Position = closedPos + slideDelta * d.OpenFraction;
            }
            else
            {
                d.Panel.Position = d.SlideOffset * d.OpenFraction;
            }
            d.Collider.Disabled = !d.Data.BlocksPlayers ? !d.Data.CanBeUsed : d.Open;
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
        _insideTriggers.Clear();
        _triggerEnterCounts.Clear();
        _triggeredOnce.Clear();
        foreach (var t in save.TriggeredOnceZones) _triggeredOnce.Add(t);
        if (save.TriggerEnterCounts is not null)
        {
            foreach (var (triggerRef, count) in save.TriggerEnterCounts)
                if (count > 0)
                    _triggerEnterCounts[triggerRef] = count;
        }
        foreach (var tz in _level.TriggerZones)
        {
            if (tz.TriggerOnlyOnce && _triggeredOnce.Contains(tz.Label) &&
                !_triggerEnterCounts.ContainsKey(tz.ActorExportRef))
                _triggerEnterCounts[tz.ActorExportRef] = Math.Max(1, tz.MaxEnterCount);
        }
        if (save.ScriptSnapshot is not null)
            ScriptRuntime.RestoreSnapshot(save.ScriptSnapshot);
        if (save.MoverSnapshot is not null)
        {
            MoverController.RestoreSnapshot(save.MoverSnapshot);
            foreach (var (actorRef, mv) in _moversByRef)
                if (MoverController.TryGetState(actorRef, out var ms))
                    ApplyMoverPose(mv, ms);
        }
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
            VolumeDirector.RestoreSnapshot(save.VolumeSnapshot);
        else if (save.DisabledTriggers is not null || save.DisabledVolumes is not null || save.EnabledVolumes is not null)
            VolumeDirector.RestoreDeltaLabels(save.DisabledTriggers, save.DisabledVolumes, save.EnabledVolumes);
        if (save.StorySnapshot is not null)
        {
            ActiveRadioLogSummary = null;
            // The app binds the map's sound sources after restoring the other world state.
            _pendingStoryRestore = save.StorySnapshot;
        }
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
        if (_dynamicNodesByLabel.TryGetValue(targetLabel, out var dynNodes))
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
        out float yawBiasRadians,
        out float pitchBiasRadians)
    {
        rollRadians = 0f;
        yawBiasRadians = 0f;
        pitchBiasRadians = 0f;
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

            // Compute exact horizontal & vertical alignment toward the projected 4:3 surface
            // center (SurfaceSlot vertices) when the player faces the screen, fading smoothly to
            // zero if the player looks away with mouse look.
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
                    float rawPitch = MathF.Atan2(toSlide.Y, horizLen);
                    yawBiasRadians = Math.Clamp(rawYaw, -0.35f, 0.35f) * facingWeight;
                    pitchBiasRadians = Math.Clamp(rawPitch, -0.22f, 0.22f) * facingWeight;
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
        UpdateProjectorCabinDimming(lampIsOn);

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

    private void UpdateProjectorCabinDimming(bool lampIsOn)
    {
        if (lampIsOn == _projectorCabinDimmed)
            return;

        if (lampIsOn)
        {
            _projectorDimmedLightRefs.Clear();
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
                var args = new Dictionary<string, object?>
                {
                    ["EffectTag"] = notify.EventName,
                    ["ActorLabel"] = sp.Label
                };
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
                        args["FallbackDurationSeconds"] = Math.Clamp(clipDur * 0.55f, 0.30f, 1.20f);
                    }
                }
                EffectsDirector.HandleWorldAction(new WorldActionRequest(
                    ScriptRuntime.TimeSeconds, 0, 0,
                    notify.Untrigger ? "ActionStopEffect" : "ActionPlayEffect",
                    args,
                    sp.ActorExportRef != 0 ? [sp.ActorExportRef] : Array.Empty<int>()));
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
        string normalized = NormalizeMaterialLookupName(materialKey);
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

        if (_dynamicNodesByLabel.TryGetValue(ch.TargetLabel, out var dnodes))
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
        string normalized = NormalizeMaterialLookupName(materialOrTextureRef);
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

    private static string NormalizeMaterialLookupName(string raw)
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

    private void HandleLightSetProperty(WorldActionRequest req)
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
                if (_level.ActorsByLabel.TryGetValue(label, out var byActors))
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
                    ApplyAnimatedLightFrame(lightRef, st, 0f);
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

        OnActorStateLightChanged(new ActorLightChange(new ActorStateTarget(label, directRef), lightChange));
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

    private static System.Numerics.Vector3 ResolveRootMotionOrigin(SetpieceRigState sp, RootMotionTrack track)
    {
        if (sp.ActiveRootMotion is { } active &&
            active.Track.ClipName.Equals(track.ClipName, StringComparison.OrdinalIgnoreCase))
            return active.OriginPosition;
        return new System.Numerics.Vector3(sp.Root.Position.X, sp.Root.Position.Y, sp.Root.Position.Z);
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

    private static System.Numerics.Vector3 ToCore(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
