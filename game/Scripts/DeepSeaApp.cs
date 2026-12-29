using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Loads a campaign map, connects the player controls and runs the level simulation.</summary>
public partial class DeepSeaApp : Node3D
{
    private static string QuickSavePath => ProjectSettings.GlobalizePath("user://saves/quicksave.json");

    private string _originalRoot = "";
    private string? _remasteredRoot;
    private bool _remasteredScenery;
    private string _currentMap = "1-Welcome.bsm";
    private string? _screenshotPath;
    private string? _bugReportDirOverride;
    private string? _captureBugReportDir;
    private bool _bugReportCaptureStarted;
    private Input.MouseModeEnum _preBugReportMouseMode;
    private Image? _bugReportScreenshot;
    private const string CaptureProtocol = "primary-start-v1";
    private sealed record CaptureRequest(string TextureMode, string CameraFile, bool Replay);
    private sealed record CameraPose(string Protocol, string Map, float[] Transform, float Fov);
    private CaptureRequest? _capture;
    private bool _shuttingDown;
    private int _smokeFrames;
    private int _renderedFrames;
    private double _steadyDeltaSum;
    private int _steadyFrameCount;
    private double _lastBuildMs;
    private int _lightingMode; // 0 = Remastered+ (SSIL/SSR/Fog/Bloom), 1 = Ultra (+SDFGI), 2 = Neutral Debug
    private int _landmarkIndex;
    private int _requestedLandmark = -1;
    private string? _requestedLandmarkName;
    private bool _runIntroOnLoad;
    private float _simulateSeconds;
    private readonly List<(float TimeSeconds, string MessageClass, string SenderLabel)> _injectedEvents = new();
    private int _nextInjectedEventIndex;
    private Vector3? _overrideCameraPos;
    private float? _overrideCameraYawDeg;
    private float? _overrideCameraPitchDeg;
    private Vector3? _pendingFloorSnapCenter;
    private bool _gameplayHudVisible = true;
    private bool _starterLoadout;
    private string? _playtestScriptPath;
    private string? _playtestTelemetryPath;
    private bool _mapExplicitlySpecified;

    private ConfigIniArchive? _config;
    private BulkTextureCatalog? _origBulk;
    private BulkTextureCatalog? _remBulk;
    private IReadOnlyList<string> _availableMaps = Array.Empty<string>();
    private GodotLevelBuilder.BuiltLevel? _builtLevel;
    private BsmLevelData? _currentLevelData;
    private LevelLoadStats? _currentStats;
    private LevelAtmosphere? _currentAtmosphere;
    private PlayerController _player = null!;
    private AudioManager _audio = null!;
    private PlayerState _playerState = null!;
    private readonly HandControlProfile _handProfile = new();
    private WorldRuntimeController? _worldRuntime;
    private EnemyManager? _enemyManager;
    private PlaytestHostAdapter? _playtestAdapter;

    private CanvasLayer _uiLayer = null!;
    private ColorRect _damageFlash = null!;
    private ColorRect _blurOverlay = null!;
    private readonly DepthOfFieldPresentation _depthOfField = new();
    private ColorRect _cutsceneFade = null!;
    private ColorRect _letterboxTop = null!;
    private ColorRect _letterboxBottom = null!;
    private GameplayHud _gameplayHud = null!;
    private PanelContainer _telemetryPanel = null!;
    private Label _telemetryLabel = null!;
    private DebugMenu _debugMenu = null!;
    private PauseMenu _pauseMenu = null!;
    private BugReportPopup _bugReportPopup = null!;
    private ColorRect _crosshair = null!;
    private Label _promptLabel = null!;
    private Label _toastLabel = null!;
    private Label _trainingLabel = null!;
    private BinkVideoOverlay? _binkOverlay;
    private WaterPostFxOverlay? _waterPostFx;
    private string? _pendingLevelChange;
    private float _shockDamageAccum;
    private float _damageFlashTimer;
    private float _toastTimer;
    private float _projectorFovBlend;
    private Label _wheelLabel = null!;

    public override void _ExitTree()
    {
        GetTree().Root.CloseRequested -= OnWindowCloseRequested;
        _binkOverlay?.StopAndCleanup();
        _waterPostFx?.Reset();
        _worldRuntime?.EffectsRenderer.Clear();
        _playtestAdapter?.Detach();
        _playtestAdapter = null;
        _bugReportScreenshot?.Dispose();
        _bugReportScreenshot = null;
        _builtLevel = null;
        _currentLevelData = null;
        _worldRuntime = null;
        _enemyManager = null;
    }

    public override void _Ready()
    {
        GetTree().AutoAcceptQuit = false;
        GetTree().Root.CloseRequested += OnWindowCloseRequested;
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Length == 0)
        {
            PlayerLauncher.Open(this, InitializeGame);
            return;
        }
        if (!args.Any(a => a is "--capture-preset" or "--read-camera" or "--write-camera"))
        {
            InitializeGame();
            return;
        }

        try
        {
            _capture = ParseCaptureRequest(args);
            GD.Seed(1);
            InitializeGame();
        }
        catch (Exception ex)
        {
            GD.PushError($"Capture initialization failed: {ex.Message}");
            ProcessMode = ProcessModeEnum.Disabled;
            _ = QuitAsync(1);
        }
    }

    private void InitializeGame(string? selectedOriginal = null, string? selectedOverlay = null, bool scenery = false)
    {
        if (selectedOriginal is null) ParseArgs();
        else
        {
            _originalRoot = selectedOriginal;
            _remasteredRoot = selectedOverlay;
            _remasteredScenery = scenery;
        }
        if (_originalRoot.Length == 0 || !Directory.Exists(Path.Combine(_originalRoot, "Content", "Maps")))
        {
            if (selectedOriginal is not null) throw new DirectoryNotFoundException("The selected campaign maps folder is unavailable.");
            GD.PushError("Original campaign maps were not found. Set DEEPSEA_ORIGINAL_ROOT or pass --original-root.");
            ProcessMode = ProcessModeEnum.Disabled;
            _ = QuitAsync(1);
            return;
        }

        string origBdc = Path.Combine(_originalRoot, "Content", "BulkContent", "Catalog.bdc");
        if (File.Exists(origBdc)) _origBulk = new BulkTextureCatalog(origBdc);

        if (!string.IsNullOrEmpty(_remasteredRoot))
        {
            if (InstallPreflight.CheckRemastered(_remasteredRoot, out _remBulk) is string problem)
            {
                GD.PushWarning($"Remastered visuals unavailable. {problem}");
                _remasteredRoot = null;
                _remasteredScenery = false;
            }
        }

        // Load real BioShock weapon/plasmid configs from ConfigINI.IBF
        var initialLoadout = _starterLoadout ? PlayerLoadoutPreset.SandboxStarter : PlayerLoadoutPreset.CampaignEmpty;
        string iniPath = Path.Combine(_originalRoot, "Content", "ConfigINI.IBF");
        if (File.Exists(iniPath))
        {
            _config = new ConfigIniArchive(iniPath);
            var (w, p, b) = _config.ReadCoreCombatConfigs();
            float boltEveCost = ReadElectroBoltEveCost() ?? b.EveCost;
            _playerState = new PlayerState(
                p.MagazineSize, p.MaxAmmoReserve,
                w.BaseDamage, w.TraceDistanceMeters, w.ShockedBonusMultiplier,
                p.BaseDamage, p.FireRate, p.ReloadRate,
                boltEveCost, b.Damage, b.StunSeconds,
                initialLoadout);
        }
        else
        {
            _playerState = new PlayerState(initialLoadout: initialLoadout);
        }

        _availableMaps = BsmLevelLoader.DiscoverCampaignMaps(_originalRoot);

        _audio = new AudioManager { Name = "AudioManager" };
        AddChild(_audio);
        _audio.Initialize(_originalRoot);

        _player = new PlayerController { Name = "Player" };
        _player.FootstepTriggered += () =>
        {
            if (_worldRuntime is not null)
            {
                _worldRuntime.OnPlayerFootstep(
                    _player.LastFloorColliderId,
                    _player.GlobalPosition,
                    _player.IsInWater || _player.IsSwimming,
                    _player.WaterSurfaceY,
                    _player.CurrentWetness);
            }
            else
            {
                string? surface = _player.LastFloorColliderId is ulong id ? _builtLevel?.GetColliderSurfaceType(id) : null;
                _audio.PlaySurfaceFootstep(surface, _player.CurrentWetness > 0.12f || _player.IsInWater || _player.IsSwimming);
            }
        };
        _player.MoverBumped += rid => _worldRuntime?.TryBumpMover(rid);
        AddChild(_player);
        _player.ViewModel.HandSequenceCompleted += seq => _worldRuntime?.CutsceneDirector.CompleteSequence(seq);

        _handProfile.FireWeaponRequested += PerformPrimaryAttack;
        _handProfile.CastPlasmidRequested += RequestElectroBolt;
        _player.ViewModel.EquippedElectroBoltReleased += PerformElectroBolt;
        _handProfile.SwapStarted += () => _audio.PlaySfx("switch");
        _handProfile.SelectionChanged += OnHandSelectionChanged;
        _player.ViewModel.BindPlayerState(_playerState);
        _player.ViewModel.BindHandProfile(_handProfile);

        BuildUi();
        LoadMap(_currentMap);

        if (!IsTimedCapture && string.IsNullOrEmpty(_playtestScriptPath))
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowMoveToForeground();
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }

    private bool IsTimedCapture => _smokeFrames > 0 || !string.IsNullOrEmpty(_screenshotPath) ||
        !string.IsNullOrEmpty(_captureBugReportDir);

    /// <summary>Electro Bolt EVE cost from the ability class defaults in ShockGame.u; null when unreadable.</summary>
    private float? ReadElectroBoltEveCost()
    {
        try
        {
            string? path = BsmLevelLoader.EnumerateReleasePackages(_originalRoot).FirstOrDefault(file =>
                Path.GetFileNameWithoutExtension(file).Equals("ShockGame", StringComparison.OrdinalIgnoreCase));
            return path is null ? null : AbilityCostReader.ReadBioAmmoCost(
                new UnrealPackage(path), BsmLevelLoader.CreateClassDefaultsReader(_originalRoot), AbilityCostReader.ElectroBoltClass);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Electro Bolt EVE cost unreadable, using fallback: {ex.Message}");
            return null;
        }
    }

    private void ParseArgs()
    {
        var args = OS.GetCmdlineUserArgs();
        bool originalTexturesOnly = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--map" && i + 1 < args.Length) { _currentMap = args[++i]; _mapExplicitlySpecified = true; }
            else if (a == "--original-root" && i + 1 < args.Length) _originalRoot = args[++i];
            else if (a == "--remastered-root" && i + 1 < args.Length) _remasteredRoot = args[++i];
            else if (a == "--no-remastered-textures") originalTexturesOnly = true;
            else if (a == "--remastered-scenery") _remasteredScenery = true;
            else if (a == "--no-remastered-scenery") _remasteredScenery = false;
            else if (a == "--texture-mode" && i + 1 < args.Length)
                originalTexturesOnly |= args[++i].Equals("original", StringComparison.OrdinalIgnoreCase);
            else if (a == "--starter-loadout") _starterLoadout = true;
            else if (a == "--playtest-script" && i + 1 < args.Length) _playtestScriptPath = args[++i];
            else if (a == "--playtest-telemetry" && i + 1 < args.Length) _playtestTelemetryPath = args[++i];
            else if (a == "--screenshot" && i + 1 < args.Length) _screenshotPath = args[++i];
            else if (a == "--bugreport-dir" && i + 1 < args.Length) _bugReportDirOverride = args[++i];
            else if (a == "--capture-bugreport" && i + 1 < args.Length) _captureBugReportDir = args[++i];
            else if (a == "--smoke-frames" && i + 1 < args.Length && int.TryParse(args[++i], out int sf)) _smokeFrames = sf;
            else if (a == "--landmark" && i + 1 < args.Length)
            {
                string val = args[++i];
                if (int.TryParse(val, out int lm)) _requestedLandmark = lm;
                else _requestedLandmarkName = val;
            }
            else if (a == "--run-intro") _runIntroOnLoad = true;
            else if (a == "--simulate-seconds" && i + 1 < args.Length &&
                     float.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sim))
                _simulateSeconds = Math.Max(0f, sim);
            else if (a == "--inject-event" && i + 1 < args.Length)
            {
                string[] parts = args[++i].Split(':', 3);
                if (parts.Length == 3 &&
                    float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float evTime) &&
                    !string.IsNullOrWhiteSpace(parts[1]) && !string.IsNullOrWhiteSpace(parts[2]))
                {
                    _injectedEvents.Add((evTime, parts[1].Trim(), parts[2].Trim()));
                }
            }
            else if (a == "--camera-pos" && i + 1 < args.Length)
            {
                string[] parts = args[++i].Split(',');
                if (parts.Length == 3 &&
                    float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cx) &&
                    float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cy) &&
                    float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cz))
                {
                    _overrideCameraPos = new Vector3(cx, cy, cz);
                }
            }
            else if (a == "--camera-yaw" && i + 1 < args.Length &&
                     float.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cyaw))
                _overrideCameraYawDeg = cyaw;
            else if (a == "--camera-pitch" && i + 1 < args.Length &&
                     float.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cpitch))
                _overrideCameraPitchDeg = cpitch;
        }
        _injectedEvents.Sort((a, b) => a.TimeSeconds.CompareTo(b.TimeSeconds));
        if (!_mapExplicitlySpecified && !string.IsNullOrWhiteSpace(_playtestScriptPath) && File.Exists(_playtestScriptPath))
        {
            try
            {
                var def = PlaytestScriptRunner.LoadFromFile(_playtestScriptPath).Definition;
                if (!string.IsNullOrWhiteSpace(def.MapName))
                    _currentMap = def.MapName.EndsWith(".bsm", StringComparison.OrdinalIgnoreCase)
                        ? def.MapName
                        : def.MapName + ".bsm";
            }
            catch { }
        }
        _originalRoot = GamePaths.FindOriginalRoot(_originalRoot) ?? "";
        _remasteredRoot = GamePaths.FindRemasteredRoot(_remasteredRoot, originalTexturesOnly);
        _remasteredScenery &= _remasteredRoot is not null;
    }

    private void LoadMap(string mapFile, PlayerSaveState? pendingRestore = null)
    {
        _playtestAdapter?.Detach();
        _playtestAdapter = null;
        _pendingLevelChange = null;
        _shockDamageAccum = 0f;
        _binkOverlay?.StopAndCleanup();
        _waterPostFx?.Reset();
        _player.ResetCutscenePhysics();
        _player.ResetVehicleAnchor();
        if (_builtLevel is not null)
        {
            _worldRuntime?.EffectsRenderer.Clear();
            _builtLevel.Root.QueueFree();
            _builtLevel = null;
            _currentLevelData = null;
            _worldRuntime = null;
            _enemyManager = null;
        }

        string mapPath = Path.IsPathRooted(mapFile)
            ? mapFile
            : Path.Combine(_originalRoot, "Content", "Maps", mapFile);
        if (!File.Exists(mapPath) && !Path.IsPathRooted(mapFile))
        {
            string? matchedMap = _availableMaps.FirstOrDefault(m =>
                string.Equals(m, mapFile, StringComparison.OrdinalIgnoreCase));
            if (matchedMap is not null)
                mapPath = Path.Combine(_originalRoot, "Content", "Maps", matchedMap);
        }

        GD.Print($"[Deep Sea Runtime] Loading {Path.GetFileName(mapPath)}...");
        var data = BsmLevelLoader.LoadMap(mapPath, _origBulk, _remBulk, decodeTextures: true);
        _currentLevelData = data;
        _currentStats = data.Stats;
        _currentAtmosphere = data.Atmosphere;
        _currentMap = Path.GetFileName(mapPath);

        var buildSw = System.Diagnostics.Stopwatch.StartNew();
        var scenery = RemasteredSceneryOverlayReader.Read(data, _remasteredRoot, _remasteredScenery, _remBulk);
        _builtLevel = GodotLevelBuilder.Build(data, scenery);
        AddChild(_builtLevel.Root);

        _worldRuntime = new WorldRuntimeController(
            data, _builtLevel.Root, _builtLevel.ActorNodes,
            _builtLevel.SharedStaticMeshes, _builtLevel.SharedStaticShapes, _builtLevel.SharedSkeletalMeshes,
            _builtLevel.MaterialFactory,
            _audio, _playerState, _originalRoot, DisplayToast, _handProfile, _player, _config, _builtLevel);
        _worldRuntime.LevelChangeRequested += nextMap =>
        {
            if (_worldRuntime.CutsceneDirector.IsFadeActive)
                _pendingLevelChange = nextMap;
            else
                CallDeferred(nameof(DeferredLoadMap), nextMap);
        };
        _worldRuntime.CutsceneDirector.MovieRequested += path =>
        {
            bool loc = _worldRuntime.CutsceneDirector.PendingMovieConfig?.LocalizedAudio ?? false;
            if (_binkOverlay is null || !_binkOverlay.StartMovie(path, localizedAudio: loc))
                _worldRuntime.CutsceneDirector.CompleteMovie(path);
        };
        _worldRuntime.CutsceneDirector.MovieCancelled += _ => _binkOverlay?.StopAndCleanup();
        _worldRuntime.ScreenWaterEffectTriggered += _ => _waterPostFx?.TriggerWaveDip(0.75f);
        _worldRuntime.VolumeDirector.BlockingVolumeCollisionChanged += (actorRef, enabled) =>
            _builtLevel?.SetBlockingVolumeDisabled(actorRef, !enabled);
        _worldRuntime.VolumeDirector.BlockingVolumeSweepsChanged += (actorRef, blocks) =>
            _builtLevel?.SetBlockingVolumeSweeps(actorRef, blocks);
        foreach (int actorRef in _builtLevel.BlockingVolumeShapes.Keys)
            _builtLevel.SetBlockingVolumeDisabled(actorRef, !_worldRuntime.VolumeDirector.IsBlockingEnabled(actorRef));

        _enemyManager = new EnemyManager(
            data, _builtLevel.Root, _builtLevel.SharedStaticMeshes, _builtLevel.SharedSkeletalMeshes,
            _builtLevel.MaterialFactory, _audio, _playerState, ShowToast, OnPlayerDamaged,
            _worldRuntime.TryGetRootMotionTrack);
        _enemyManager.SequenceCompleted += seq => _worldRuntime?.CutsceneDirector.CompleteSequence(seq);
        _enemyManager.MovementGoalReached += (lbl, goal) => _worldRuntime?.NotifyMovementGoalReached(lbl, goal);
        _enemyManager.EnemyDied += (lbl, aref, cls, inst) => _worldRuntime?.NotifyEnemyDied(lbl, aref, cls, inst);
        _worldRuntime.ActorVisibilityChanged += _enemyManager.OnActorVisibilityChanged;
        _worldRuntime.MoverTagMoved += _enemyManager.OnMoverTagMoved;
        _worldRuntime.VehicleDirector.VehicleAttachmentChanged += (target, _) =>
        {
            if (target is null)
                _player.ResetVehicleAnchor();
        };
        _worldRuntime.ForcedPlayerMoveRequested += req =>
        {
            var (pos, yaw) = _worldRuntime.ResolveMarkerTransform(req.MarkerLabel, req.MarkerBoneName);
            bool hasBone = !string.IsNullOrWhiteSpace(req.MarkerBoneName) &&
                           !req.MarkerBoneName.Equals("None", StringComparison.OrdinalIgnoreCase);
            bool isFreeMarker = !hasBone &&
                data.MarkersByLabel.TryGetValue(req.MarkerLabel, out var marker) &&
                marker.ClassName.Equals("Marker", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(marker.AttachTag);
            if (hasBone || isFreeMarker)
            {
                // A UE2 pawn destination (free marker or vehicle player socket) is the capsule center;
                // the CharacterBody3D origin is at the feet.
                float height = hasBone
                    ? _player.Profile.StandingHeightMeters
                    : (_player.IsCrouching ? _player.Profile.CrouchHeightMeters : _player.Profile.StandingHeightMeters);
                pos.Y -= height * 0.5f;
            }
            _player.Teleport(pos, yaw);
        };
        _worldRuntime.InventoryDirector.InventoryReceived += _ =>
        {
            _player.ViewModel.SetWeapon(_playerState.ActiveWeapon);
            _player.ViewModel.RefreshVisibility();
            UpdateHud();
        };
        _worldRuntime.WorldActionDispatched += req =>
        {
            if (req.ActionClass is "ActionGiveItemsToPlayer" or "ActionRemoveItemsFromPlayer" or "ActionRunConsoleCommand")
            {
                _player.ViewModel.SetWeapon(_playerState.ActiveWeapon);
                _player.ViewModel.RefreshVisibility();
            }
        };
        _worldRuntime.CutsceneDirector.HandAttachmentApplied += att =>
        {
            _player.ViewModel.ApplyScriptedHandAttachment(att);
            SyncViewModelVisibility();
        };
        _worldRuntime.CutsceneDirector.HandAttachmentRemoved += _ =>
        {
            _player.ViewModel.RemoveScriptedHandAttachment();
            SyncViewModelVisibility();
        };

        var choreo = _worldRuntime.ChoreographyDirector;
        _enemyManager.SecurityBotSkeletons = _worldRuntime.RootMotionLibrary;
        choreo.CaptureCameraBotPose = _enemyManager.CaptureCameraBotPose;
        choreo.RestoringCameraBots += _enemyManager.ClearCameraBots;
        choreo.SecurityBotSpawnLocationChanged += _worldRuntime.SecurityCameras.RetryIdentifiedTargets;
        _worldRuntime.SecurityCameras.Targets = _enemyManager.SecurityCameraTargets;
        _worldRuntime.SecurityCameras.TargetAcquired += (camera, target) =>
        {
            if (_enemyManager.OnSecurityCameraAcquired(choreo, camera, target) is { } bot)
                _worldRuntime.ScriptRuntime.PublishMessage("MessageAISpawned", bot.SpawnedAiLabel, fields:
                    new Dictionary<string, object?>
                    {
                        ["AILabel"] = bot.SpawnedAiLabel,
                        ["AIClass"] = bot.AiTypeName[(bot.AiTypeName.LastIndexOf('.') + 1)..],
                        ["AIClass_Name"] = bot.AiTypeName
                    });
        };
        choreo.PlayerMovementLockChanged += locked => _player.MovementDisabled = locked;
        choreo.HudDisplayStateChanged += hidden => ApplyGameplayHudVisibility(!hidden);
        choreo.AiSpawnRequested += req =>
        {
            var (pos, yaw) = _worldRuntime.ResolveMarkerTransform(req.SpawnLocationLabel);
            _enemyManager.SpawnDynamicEnemy(req, pos, yaw);
        };
        choreo.MovementGoalPosted += req =>
        {
            var (pos, _) = _worldRuntime.ResolveMarkerTransform(req.DestinationLabel);
            _enemyManager.ApplyMovementGoal(req, pos);
        };
        choreo.PawnTeleportRequested += req =>
        {
            var (pos, yaw) = _worldRuntime.ResolveMarkerTransform(req.MarkerLabel);
            if (req.PawnLabel.Equals("Player", StringComparison.OrdinalIgnoreCase))
                _player.Teleport(pos, yaw);
            else
                _enemyManager.TeleportEnemy(req, pos, yaw);
        };
        choreo.PawnPhysicsChanged += req =>
        {
            if (req.TargetLabel.Equals("Player", StringComparison.OrdinalIgnoreCase))
                _player.SetCutscenePhysics(req);
            else
                _enemyManager.ApplyPawnPhysics(req);
        };
        var effects = _worldRuntime.EffectsDirector;
        var motion = _worldRuntime.RootMotionLibrary;
        effects.VisualEffectStarted += effect => _player.StartCameraEffect(effect, motion, effects);
        effects.VisualEffectStopped += _player.StopCameraEffect;
        effects.VisualEffectStarted += _enemyManager.OnFacingEmissionStarted;
        effects.VisualEffectStopped += _enemyManager.OnFacingEmissionStopped;

        _worldRuntime.SequenceStarted += seq =>
        {
            if (seq.IsFirstPersonHands)
            {
                if (seq.IsScriptedSequence)
                    _player.ViewModel.SetScriptedHandSequenceActive(true);
                if (!string.IsNullOrWhiteSpace(seq.ClipName))
                    _player.ViewModel.PlayCutsceneHandClip(seq.ClipName, seq.AnimationRate, seq.HoldFinalPose, seq.Loop, seq);
                SyncViewModelVisibility();
            }
            else
            {
                _enemyManager.OnSequenceStarted(seq);
            }
        };
        _worldRuntime.SequenceStopped += seq =>
        {
            if (seq.IsFirstPersonHands)
            {
                if (seq.IsScriptedSequence)
                    _player.ViewModel.SetScriptedHandSequenceActive(false);
                _player.ViewModel.StopCutsceneHandClip();
                SyncViewModelVisibility();
            }
            else
            {
                _enemyManager.OnSequenceStopped(seq);
            }
        };

        _player.ViewModel.SetScriptedHandMesh(new ScriptedHandMesh(data, _builtLevel));
        _player.ViewModel.InitializeNativeHands(data, _builtLevel.MaterialFactory, effects.HandleHandSoundNotify);
        _player.ViewModel.ApplyOriginalWeaponMeshes(_builtLevel.WrenchMesh, _builtLevel.PistolMesh);
        _player.ViewModel.RefreshVisibility();

        buildSw.Stop();
        _lastBuildMs = buildSw.Elapsed.TotalMilliseconds;
        _steadyDeltaSum = 0;
        _steadyFrameCount = 0;
        _projectorFovBlend = 0f;
        ApplyLightingPreset();

        _landmarkIndex = 0;
        if (_requestedLandmark >= 0 && _builtLevel.Landmarks.Count > 0)
        {
            _landmarkIndex = _requestedLandmark % _builtLevel.Landmarks.Count;
            _requestedLandmark = -1;
        }
        else if (!string.IsNullOrEmpty(_requestedLandmarkName) && _builtLevel.Landmarks.Count > 0)
        {
            for (int li = 0; li < _builtLevel.Landmarks.Count; li++)
            {
                if (_builtLevel.Landmarks[li].Label.Contains(_requestedLandmarkName, StringComparison.OrdinalIgnoreCase))
                {
                    _landmarkIndex = li;
                    break;
                }
            }
            _requestedLandmarkName = null;
        }

        _player.MovementDisabled = false;
        _player.InputLocked = _debugMenu.Visible;
        ApplyGameplayHudVisibility(true);

        if (pendingRestore is not null)
        {
            _player.Teleport(new Vector3(pendingRestore.PosX, pendingRestore.PosY, pendingRestore.PosZ),
                pendingRestore.Yaw, pendingRestore.Pitch);
            _worldRuntime.RestoreSave(pendingRestore);
            _enemyManager.RestoreDefeated(pendingRestore.DefeatedEnemies);
            SyncRestoredViewModel();
            ShowToast($"Loaded Quicksave ({pendingRestore.MapName})");
        }
        else
        {
            var spawnLm = _builtLevel.Landmarks.Count > 0 ? _builtLevel.Landmarks[_landmarkIndex] : null;
            var rawSpawn = spawnLm?.Position ?? _builtLevel.SpawnPosition;
            float rawYaw = spawnLm?.Yaw ?? _builtLevel.SpawnYawRadians;
            // UE2.5 PlayerStart.Location is the capsule center (+78 UU = 0.78m above feet), with eyes at +64 UU (+1.42m above feet).
            bool isPlayerStart = _landmarkIndex < data.PlayerStarts.Count;
            Vector3 feetPos = isPlayerStart ? rawSpawn - new Vector3(0f, _player.Profile.StandingHeightMeters * 0.5f, 0f) : rawSpawn;
            _pendingFloorSnapCenter = isPlayerStart ? rawSpawn : null;
            _player.Teleport(feetPos, rawYaw);
        }

        bool hasPlaytest = !string.IsNullOrWhiteSpace(_playtestScriptPath);
        _player.Noclip = !_runIntroOnLoad && !hasPlaytest && IsTimedCapture;
        string localizedMapPath = Path.Combine(_originalRoot, "Content", "Maps", Path.GetFileNameWithoutExtension(mapPath) + "_int.bsm");
        _audio.OnMapLoaded(data.MapName, data.Package, File.Exists(localizedMapPath) ? localizedMapPath : null,
            _worldRuntime.EffectsCatalog);
        _audio.PrewarmSoundMarkerStreams(data.SoundZones);

        _nextInjectedEventIndex = 0;
        if (pendingRestore is null && (!IsTimedCapture || _runIntroOnLoad || hasPlaytest))
        {
            _worldRuntime.TriggerLevelIntro(silentToast: true);
            FlushDueInjectedEvents();
            if (_simulateSeconds > 0f)
            {
                float rem = _simulateSeconds;
                const float step = 0.05f;
                var space = GetWorld3D().DirectSpaceState;
                while (rem > 1e-4f)
                {
                    float dtStep = MathF.Min(step, rem);
                    rem -= dtStep;
                    if (_binkOverlay is { IsPlaying: true })
                    {
                        _binkOverlay.Advance(dtStep, syncFastForward: true);
                        continue;
                    }
                    StepWorldRuntime(dtStep);
                    _builtLevel.AdvanceRotatingLights(dtStep);
                    _builtLevel.AdvanceRemasteredScenery(dtStep);
                    if (_lightingMode != 2)
                        _worldRuntime.ApplyCurrentAtmosphere();
                    bool simProjectorView = _worldRuntime.VehicleDirector.IsAttachedToVehicle &&
                                            _worldRuntime.MaterialDirector.IsProjectorLampOn;
                    _projectorFovBlend = Mathf.MoveToward(_projectorFovBlend, simProjectorView ? 1f : 0f, dtStep * 2.2f);
                    if (!_player.Noclip)
                    {
                        bool inWater = _worldRuntime.TryQueryWaterAt(_player.GlobalPosition, out float waterY);
                        _player.UpdateWaterImmersion(inWater, waterY, dtStep);
                        if (_player.ConsumeWaterBreachDip())
                        {
                            _waterPostFx?.TriggerWaveDip(0.75f);
                            _waterPostFx?.TriggerSplash(1f);
                        }
                        if (_player.CurrentWetness > 0f && _waterPostFx is not null)
                            _waterPostFx.SetWetness(MathF.Max(_waterPostFx.Wetness, _player.CurrentWetness));
                    }
                    bool simEyeSubmerged = !_player.Noclip &&
                        _worldRuntime.TryQueryWaterAt(_player.Camera.GlobalPosition, out float simEyeWaterY) &&
                        _player.Camera.GlobalPosition.Y < simEyeWaterY;
                    bool simCamUnderwater = _worldRuntime.IsCameraInDenseUnderwaterZone ||
                        (_worldRuntime.TryQueryWaterAt(_player.Camera.GlobalPosition, out float simCamWaterY) &&
                         _player.Camera.GlobalPosition.Y < simCamWaterY - 0.08f);
                    _waterPostFx?.SetUnderwaterImmersion(simCamUnderwater ? 1f : 0f, dtStep);
                    _worldRuntime.UpdateAcoustics(dtStep, space, _player.Camera.GlobalPosition, simEyeSubmerged || simCamUnderwater);
                    _waterPostFx?.Advance(dtStep);
                    _player.AdvanceCameraEffects(dtStep);
                    FlushDueInjectedEvents();
                    _worldRuntime.AdvanceActiveAnimations(dtStep);
                    _enemyManager.Update(dtStep, _player.GlobalPosition, _player.Noclip, space,
                        isHudHidden: _worldRuntime.ChoreographyDirector.IsHudHidden || !_gameplayHudVisible);
                    _worldRuntime.SecurityCameras.Update(dtStep, space);
                }
            }
        }

        if (hasPlaytest)
        {
            try
            {
                var runner = PlaytestScriptRunner.LoadFromFile(_playtestScriptPath!);
                _playtestAdapter = new PlaytestHostAdapter(
                    runner, _player, _playerState, _handProfile, _worldRuntime, _enemyManager,
                    PerformInteract, PerformPrimaryAttack, RequestElectroBolt,
                    TrySelectPlayerWeapon, SkipActiveCutsceneAndLocks);
                GD.Print($"[Deep Sea Runtime] Playtest script loaded: {Path.GetFileName(_playtestScriptPath)} ({runner.Definition.Steps.Count} steps)");
            }
            catch (Exception ex)
            {
                GD.PushError($"Playtest script load failed: {ex.Message}");
                _ = QuitAsync(1);
                return;
            }
        }

        if (_overrideCameraPos is Vector3 camOverride)
        {
            _player.Noclip = true;
            _pendingFloorSnapCenter = null;
            float yawRad = _overrideCameraYawDeg is float yd ? Mathf.DegToRad(yd) : _player.Yaw;
            float pitchRad = _overrideCameraPitchDeg is float pd ? Mathf.DegToRad(pd) : 0f;
            _player.Teleport(camOverride, yawRad, pitchRad);
            var camGp = _player.Camera.GlobalPosition;
            _worldRuntime.AtmosphereDirector.SnapToPosition(new System.Numerics.Vector3(camGp.X, camGp.Y, camGp.Z));
            if (_lightingMode != 2)
                _worldRuntime.ApplyCurrentAtmosphere();
            _waterPostFx?.Reset();
        }
        else if (_overrideCameraYawDeg is not null || _overrideCameraPitchDeg is not null)
        {
            float yawRad = _overrideCameraYawDeg is float yd ? Mathf.DegToRad(yd) : _player.Yaw;
            float pitchRad = _overrideCameraPitchDeg is float pd ? Mathf.DegToRad(pd) : _player.Pitch;
            _player.SetLookAngles(yawRad, pitchRad);
        }

        GD.Print($"[Deep Sea Runtime] Loaded {_currentStats.MapName} in {_currentStats.LoadMilliseconds:F0} ms (Scene/VRAM build {_lastBuildMs:F0} ms) | " +
                 $"Meshes={_builtLevel.RenderedMeshInstances} | Lights={_builtLevel.PlacedLights} (shadows={_builtLevel.ShadowedLights}) | " +
                 $"Doors={_worldRuntime.DoorCount} (Anim={_worldRuntime.AnimatedDoorCount}, Att={_worldRuntime.DoorAttachmentCount}) Setpieces={_worldRuntime.AnimatedSetpieceCount} (Att={_worldRuntime.SetpieceAttachmentCount}, Alive={_worldRuntime.AliveSpawnCount}) Movers={_worldRuntime.MoverCount} Inter={_worldRuntime.InteractableCount} " +
                 $"Enemies={_enemyManager.TotalCount} (Anim={_enemyManager.AnimatedCount}, Att={_enemyManager.MountedAttachmentCount}) RootMotion={_worldRuntime.RootMotionLibrary.Clips.Count} " +
                 $"FX={_worldRuntime.EffectsCatalog.SoundEffects.Count}/{_worldRuntime.EffectsCatalog.VisualEffects.Count}/{_worldRuntime.EffectsCatalog.ModEffects.Count} Scripts={data.ScriptGraph.Scripts.Count} (Fired={_worldRuntime.FiredScriptActions}) | " +
                 $"Textures={_currentStats.TextureCount} (Remastered HiRes={_currentStats.RemasteredTextureCount}) | " +
                 $"Remastered scenery: static={_builtLevel.RemasteredSceneryStaticCount}, skeletal={_builtLevel.RemasteredScenerySkeletalCount}");
        UpdateHud();
        if (_capture is not null)
            _ = CaptureViewportAsync(_capture, data.SelectPrimaryPlayerStart(), data.Stats);
    }

    private void DeferredLoadMap(string nextMap)
    {
        _binkOverlay?.StopAndCleanup();
        ShowToast($"Transitioning to {nextMap}...");
        LoadMap(nextMap);
    }

    private void FlushDueInjectedEvents()
    {
        if (_worldRuntime is null || _nextInjectedEventIndex >= _injectedEvents.Count) return;
        double now = _worldRuntime.ScriptRuntime.TimeSeconds;
        while (_nextInjectedEventIndex < _injectedEvents.Count &&
               _injectedEvents[_nextInjectedEventIndex].TimeSeconds <= now + 1e-4)
        {
            var ev = _injectedEvents[_nextInjectedEventIndex++];
            if (string.Equals(ev.MessageClass, "MessageRAReacted", StringComparison.OrdinalIgnoreCase))
                _worldRuntime.MarkOneShotSwitchTriggered(ev.SenderLabel);
            _worldRuntime.ScriptRuntime.PublishMessage(ev.MessageClass, ev.SenderLabel, null);
            _worldRuntime.ScriptRuntime.Advance(0);
            GD.Print($"[Deep Sea Runtime] Injected event @ {now:F2}s: {ev.MessageClass}({ev.SenderLabel})");
        }
    }

    private void OnPlayerDamaged(float damage)
    {
        if (_player.Noclip) return;
        _playerState.ApplyDamage(damage);
        _damageFlashTimer = 0.28f;
        if (_playerState.Health <= 0f && _builtLevel is not null)
        {
            _player.ViewModel.ClearElectroBoltPresentation();
            EquippedElectroBoltImpact.Clear(_builtLevel.Root);
            var invSnapshot = _worldRuntime?.InventoryDirector.CaptureSnapshot();
            _playerState.RestoreFromSave(new PlayerSaveState(
                _currentMap, 0, 0, 0, 0, 0, 75f, 60f,
                _playerState.MedKits, _playerState.EveHypos, _playerState.Dollars, _playerState.Adam,
                _playerState.PistolMagSize, _playerState.PistolReserve, _playerState.ActiveWeapon.ToString(),
                new(), new(), new(), new(), null, null,
                InventorySnapshot: invSnapshot));
            if (invSnapshot is not null)
                _worldRuntime?.InventoryDirector.RestoreSnapshot(invSnapshot);
            _player.ViewModel.RefreshVisibility();
            _player.Teleport(_builtLevel.SpawnPosition, _builtLevel.SpawnYawRadians);
            _audio.PlaySfx("save");
            ShowToast("Reconstructed at Vita-Chamber");
        }
    }

    private void BuildUi()
    {
        _uiLayer = new CanvasLayer { Layer = 10 };
        AddChild(_uiLayer);

        // 0) Fullscreen Cinematic Fade + Letterbox Bars + Red Damage Flash
        _cutsceneFade = new ColorRect
        {
            Color = new Color(0f, 0f, 0f, 0f),
            AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_cutsceneFade);

        _letterboxTop = new ColorRect
        {
            Visible = false,
            Color = new Color(0f, 0f, 0f, 1f),
            AnchorLeft = 0f, AnchorRight = 1f, AnchorTop = 0f, AnchorBottom = 0f,
            OffsetBottom = 72,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_letterboxTop);

        _letterboxBottom = new ColorRect
        {
            Visible = false,
            Color = new Color(0f, 0f, 0f, 1f),
            AnchorLeft = 0f, AnchorRight = 1f, AnchorTop = 1f, AnchorBottom = 1f,
            OffsetTop = -72,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_letterboxBottom);

        _damageFlash = new ColorRect
        {
            Color = new Color(0.75f, 0.05f, 0.05f, 0f),
            AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_damageFlash);

        _blurOverlay = new ColorRect
        {
            Color = new Color(0.10f, 0.28f, 0.34f, 0f),
            AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_blurOverlay);

        _gameplayHud = new GameplayHud { Name = "GameplayHud" };
        _uiLayer.AddChild(_gameplayHud);

        _telemetryPanel = new PanelContainer
        {
            Name = "Telemetry", Visible = false, Position = new Vector2(14, 14),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _telemetryLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _telemetryLabel.AddThemeFontSizeOverride("font_size", 13);
        _telemetryPanel.AddChild(_telemetryLabel);
        _uiLayer.AddChild(_telemetryPanel);

        // 4) Center Crosshair + [E] Context Interaction Prompt
        _crosshair = new ColorRect
        {
            Color = new Color(0.95f, 0.92f, 0.78f, 0.85f),
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.5f, AnchorBottom = 0.5f,
            OffsetLeft = -2, OffsetRight = 2, OffsetTop = -2, OffsetBottom = 2,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _uiLayer.AddChild(_crosshair);

        _promptLabel = new Label
        {
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.5f, AnchorBottom = 0.5f,
            OffsetLeft = -340, OffsetRight = 340, OffsetTop = 24, OffsetBottom = 84,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _promptLabel.AddThemeFontSizeOverride("font_size", 17);
        _promptLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.68f));
        _promptLabel.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.9f));
        _promptLabel.AddThemeConstantOverride("shadow_offset_x", 1);
        _promptLabel.AddThemeConstantOverride("shadow_offset_y", 1);
        _uiLayer.AddChild(_promptLabel);

        // 5) Top-center Toast & Training Tip Feeds
        _toastLabel = new Label
        {
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0f, AnchorBottom = 0f,
            OffsetLeft = -360, OffsetRight = 360, OffsetTop = 98, OffsetBottom = 132,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _wheelLabel = new Label
        {
            // Upper left, clear of the centred interaction prompt and the health/EVE bars at the bottom left.
            AnchorLeft = 0f, AnchorRight = 0f, AnchorTop = 0.2f, AnchorBottom = 0.2f,
            OffsetLeft = 40, OffsetRight = 340, OffsetTop = 0, OffsetBottom = 180,
            Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _wheelLabel.AddThemeFontSizeOverride("font_size", 18);
        _wheelLabel.AddThemeColorOverride("font_color", new Color(0.95f, 0.85f, 0.55f));
        _wheelLabel.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.9f));
        _uiLayer.AddChild(_wheelLabel);

        _toastLabel.AddThemeFontSizeOverride("font_size", 16);
        _toastLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.95f, 0.88f));
        _toastLabel.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.9f));
        _toastLabel.AddThemeConstantOverride("shadow_offset_x", 1);
        _toastLabel.AddThemeConstantOverride("shadow_offset_y", 1);
        _uiLayer.AddChild(_toastLabel);

        _trainingLabel = new Label
        {
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0f, AnchorBottom = 0f,
            OffsetLeft = -380, OffsetRight = 380, OffsetTop = 138, OffsetBottom = 178,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _trainingLabel.AddThemeFontSizeOverride("font_size", 15);
        _trainingLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.95f, 0.72f));
        _uiLayer.AddChild(_trainingLabel);

        // 6) Developer menu with the campaign map picker (F7)
        _debugMenu = new DebugMenu { Name = "DebugMenu" };
        _debugMenu.SetMaps(_availableMaps);
        _debugMenu.DiagnosticHudToggled += ToggleDiagnosticHud;
        _debugMenu.LightingCycled += CycleLightingPreset;
        _debugMenu.SpawnRequested += TeleportToSpawn;
        _debugMenu.NextLandmarkRequested += TeleportToNextLandmark;
        _debugMenu.MapSelected += map =>
        {
            ToggleDebugMenu(false);
            LoadMap(map);
        };
        _uiLayer.AddChild(_debugMenu);

        _pauseMenu = new PauseMenu { Name = "PauseMenu" };
        _pauseMenu.QuitRequested += OnWindowCloseRequested;
        AddChild(_pauseMenu);

        _bugReportPopup = new BugReportPopup { Name = "BugReportPopup" };
        _bugReportPopup.CloseRequested += CloseBugReportPopup;
        AddChild(_bugReportPopup);

        _waterPostFx = new WaterPostFxOverlay { Name = "WaterPostFxOverlay" };
        AddChild(_waterPostFx);
        _waterPostFx.SetProcess(false);

        _binkOverlay = new BinkVideoOverlay { Name = "BinkVideoOverlay" };
        _binkOverlay.MovieCompleted += path => _worldRuntime?.CutsceneDirector.CompleteMovie(path);
        AddChild(_binkOverlay);
    }

    private void ShowToast(string message)
    {
        _worldRuntime?.RecordToast(message);
        DisplayToast(message);
    }

    private void DisplayToast(string message)
    {
        _toastLabel.Text = message;
        _toastTimer = 3.5f;
        GD.Print($"[Deep Sea Runtime] {message}");
    }

    private void ApplyGameplayHudVisibility(bool visible)
    {
        _gameplayHudVisible = visible;
        _gameplayHud.SetGameplayVisible(visible);
        _crosshair.Visible = visible;
        UpdatePromptLabelVisibility();
        _trainingLabel.Visible = visible;
        SyncViewModelVisibility();
    }

    private void UpdatePromptLabelVisibility()
    {
        bool locked = _worldRuntime?.CutsceneDirector.IsPlayerInputLocked ?? false;
        _promptLabel.Visible = !locked && !string.IsNullOrEmpty(_worldRuntime?.CurrentPrompt);
    }

    private void SyncViewModelVisibility()
    {
        if (_player?.ViewModel is not null)
            _player.ViewModel.Visible = _gameplayHudVisible || _player.ViewModel.IsInScriptedHandCutscene;
    }

    private void SyncRestoredViewModel()
    {
        _player.ViewModel.SetWeapon(_playerState.ActiveWeapon);
        if (_worldRuntime is not null)
        {
            var cs = _worldRuntime.CutsceneDirector;
            _player.InputLocked = _debugMenu.Visible || cs.IsPlayerInputLocked;
            var feedback = _worldRuntime.LatestCameraFeedback;
            _player.ApplyCameraFeedback(new Vector3(feedback.ShakeOffsetMeters.X, feedback.ShakeOffsetMeters.Y,
                feedback.ShakeOffsetMeters.Z), feedback.ShakeRollRadians);
            _player.ViewModel.SetScriptedHandSequenceActive(cs.IsScriptedHandSequenceActive);
            if (cs.ActiveHandAttachment is { } att)
                _player.ViewModel.ApplyScriptedHandAttachment(att);
            else
                _player.ViewModel.RemoveScriptedHandAttachment();
        }
        _player.ViewModel.RefreshVisibility();
        SyncViewModelVisibility();
    }

    private void SkipActiveCutsceneAndLocks()
    {
        _binkOverlay?.StopAndCleanup();
        if (_worldRuntime is null) return;
        _worldRuntime.CutsceneDirector.SkipActiveCutscene();
        _worldRuntime.CancelForcedPlayerMove();
        _worldRuntime.ChoreographyDirector.ReleasePlayerLocks();
        _player.MovementDisabled = false;
        _player.ViewModel.SetScriptedHandSequenceActive(false);
        _player.ViewModel.RemoveScriptedHandAttachment();
        _player.ViewModel.StopCutsceneHandClip();
        _player.ViewModel.RefreshVisibility();
        ApplyGameplayHudVisibility(true);
        ShowToast("Skipped active cutscene / unlocked movement & HUD");
    }

    private bool IsBlockingMoviePlaying => _binkOverlay is { IsPlaying: true };

    /// <summary>
    /// Original BioShock selection keys: 1-8 weapon slots, F1-F6 plasmid slots, whatever modifier is held (Shift
    /// shows the selection list, Ctrl crouches). Returns true for every selection key, even when the slot is empty
    /// or <paramref name="canSelect"/> is false, so a selection key never reaches the developer shortcuts.
    /// </summary>
    private bool TryHandleSelectionKey(Key keycode, bool canSelect)
    {
        if (keycode >= Key.Key1 && keycode <= Key.Key8)
        {
            if (canSelect) _handProfile.EquipWeaponSlot((int)(keycode - Key.Key1) + 1);
            return true;
        }
        if (keycode >= Key.F1 && keycode <= Key.F6)
        {
            if (canSelect) _handProfile.EquipPlasmidSlot((int)(keycode - Key.F1) + 1);
            return true;
        }
        return false;
    }

    private void OnHandSelectionChanged(ActiveHandMode changedHand)
    {
        _player.ViewModel.SetWeapon(_playerState.ActiveWeapon);
        _player.ViewModel.RefreshVisibility();
        ShowToast(changedHand == ActiveHandMode.Plasmid
            ? $"Plasmid: {PlasmidDisplayName(_playerState.ActivePlasmid)}"
            : _playerState.ActiveWeapon == ActiveWeaponKind.Wrench
                ? "Equipped Pipe Wrench"
                : $"Equipped Pistol ({_playerState.PistolMag}/{_playerState.PistolReserve})");
    }

    private static string PlasmidDisplayName(string? className)
    {
        if (string.IsNullOrEmpty(className)) return "none";
        string leaf = className[(className.LastIndexOf('.') + 1)..];
        return leaf.Contains("ElectricBolt", StringComparison.OrdinalIgnoreCase) ? "Electro Bolt" : leaf;
    }

    /// <summary>Hold Shift (original LaunchPCWeaponSelection) to list weapon and plasmid slots with the active ones marked.</summary>
    private void UpdateSelectionWheel()
    {
        bool show = Input.IsKeyPressed(Key.Shift) && Input.MouseMode == Input.MouseModeEnum.Captured && !_debugMenu.Visible;
        if (show != _wheelLabel.Visible) _wheelLabel.Visible = show;
        if (!show) return;
        var sb = new System.Text.StringBuilder("WEAPONS\n");
        foreach (var w in _playerState.OwnedWeapons)
        {
            sb.Append(_playerState.ActiveWeapon == w ? "> " : "  ").Append(w == ActiveWeaponKind.Wrench ? "1  Pipe Wrench\n" : "2  Pistol\n");
        }
        sb.Append("\nPLASMIDS\n");
        int slot = 1;
        foreach (var p in _playerState.OwnedPlasmids)
            sb.Append(string.Equals(p, _playerState.ActivePlasmid, StringComparison.OrdinalIgnoreCase) ? "> " : "  ")
              .Append($"F{slot++}  {PlasmidDisplayName(p)}\n");
        _wheelLabel.Text = sb.ToString();
    }

    private void TrySelectPlayerWeapon(ActiveWeaponKind weapon)
    {
        if (!_playerState.TrySelectWeapon(weapon))
            return;
        _player.ViewModel.SetWeapon(weapon);
        if (_handProfile.ActiveHand == ActiveHandMode.Plasmid)
        {
            if (_playerState.HasAnyPlasmid)
                _handProfile.PressSecondary();
            else
                _handProfile.ForceActiveHand(ActiveHandMode.Weapon);
        }
        _player.ViewModel.RefreshVisibility();
        ShowToast(weapon == ActiveWeaponKind.Wrench
            ? "Equipped Pipe Wrench"
            : $"Equipped Pistol ({_playerState.PistolMag}/{_playerState.PistolReserve})");
    }

    private void PerformInteract()
    {
        if (_enemyManager?.TryLootDeadBody(_player.Camera.GlobalPosition, -_player.Camera.GlobalBasis.Z) != true)
            _worldRuntime?.TryInteract(_player.Camera.GlobalPosition, -_player.Camera.GlobalBasis.Z);
    }

    private void ToggleDebugMenu(bool open)
    {
        _debugMenu.Visible = open;
        _player.InputLocked = open || (_worldRuntime?.CutsceneDirector.IsPlayerInputLocked ?? false);
        Input.MouseMode = open ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
        if (!open) return;
        RefreshDebugMenu();
        _debugMenu.FocusFirstCommand();
    }

    private void RefreshDebugMenu() => _debugMenu.Refresh(_telemetryPanel.Visible, LightingModeLabel);

    private void ToggleDiagnosticHud()
    {
        _telemetryPanel.Visible = !_telemetryPanel.Visible;
        UpdateHud();
        RefreshDebugMenu();
    }

    private void CycleLightingPreset()
    {
        _lightingMode = (_lightingMode + 1) % 3;
        ApplyLightingPreset();
        ShowToast($"Lighting: {LightingModeLabel}");
        UpdateHud();
        RefreshDebugMenu();
    }

    private void TeleportToSpawn()
    {
        if (_builtLevel is not null)
            _player.Teleport(_builtLevel.SpawnPosition, _builtLevel.SpawnYawRadians);
    }

    private void TeleportToNextLandmark()
    {
        if (_builtLevel is null || _builtLevel.Landmarks.Count == 0) return;
        _landmarkIndex = (_landmarkIndex + 1) % _builtLevel.Landmarks.Count;
        var lm = _builtLevel.Landmarks[_landmarkIndex];
        _player.Teleport(lm.Position, lm.Yaw);
        ShowToast($"Room {_landmarkIndex + 1}/{_builtLevel.Landmarks.Count}: {lm.Label}");
    }

    private string LightingModeLabel => _lightingMode switch
    {
        0 => "Remastered+",
        1 => "Ultra (+SDFGI)",
        _ => "Bright Debug"
    };

    private void ApplyLightingPreset()
    {
        if (_builtLevel is null) return;
        _builtLevel.Environment.Environment = _lightingMode switch
        {
            0 => GodotLevelBuilder.CreateRemasteredEnvironment(enableSdfgi: false, _currentAtmosphere),
            1 => GodotLevelBuilder.CreateRemasteredEnvironment(enableSdfgi: true, _currentAtmosphere),
            _ => GodotLevelBuilder.CreateNeutralDebugEnvironment()
        };
        _builtLevel.FillLight.LightEnergy = _lightingMode == 2 ? 1.6f : 0.0f;
    }

    public override void _Input(InputEvent @event)
    {
        if (_bugReportPopup.IsOpen || _bugReportCaptureStarted) return;

        if (@event is InputEventMouseButton mb && mb.Pressed && !_debugMenu.Visible)
        {
            if (Input.MouseMode != Input.MouseModeEnum.Captured)
            {
                if (mb.ButtonIndex == MouseButton.Left)
                    Input.MouseMode = Input.MouseModeEnum.Captured;
                return;
            }

            if (_worldRuntime?.CutsceneDirector.IsPlayerInputLocked == true) return;

            if (mb.ButtonIndex == MouseButton.Left) _handProfile.PressPrimary();
            else if (mb.ButtonIndex == MouseButton.Right) _handProfile.PressSecondary();
            // Original defaults: wheel down = next, wheel up = previous item of the active hand.
            else if (mb.ButtonIndex == MouseButton.WheelDown && !IsBlockingMoviePlaying) _handProfile.Scroll(+1);
            else if (mb.ButtonIndex == MouseButton.WheelUp && !IsBlockingMoviePlaying) _handProfile.Scroll(-1);
        }

        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            bool canSelect = Input.MouseMode == Input.MouseModeEnum.Captured && !_debugMenu.Visible &&
                _worldRuntime?.CutsceneDirector.IsPlayerInputLocked != true && !IsBlockingMoviePlaying;
            if (TryHandleSelectionKey(key.Keycode, canSelect))
            {
                GetViewport().SetInputAsHandled();
                return;
            }

            switch (key.Keycode)
            {
                case Key.Tab:
                    // In the debug menu Tab moves the focus.
                    if (!_debugMenu.Visible) SkipActiveCutsceneAndLocks();
                    break;
                case Key.Escape:
                    if (_debugMenu.Visible) ToggleDebugMenu(false);
                    else _pauseMenu.Open();
                    GetViewport().SetInputAsHandled();
                    break;
                case Key.F7: ToggleDebugMenu(!_debugMenu.Visible); break;
                case Key.F8: SaveQuickSave(); break;
                case Key.F9: LoadQuickSave(); break;
                case Key.F10:
                    if (_builtLevel is not null && _worldRuntime is not null && _currentLevelData is not null &&
                        string.IsNullOrEmpty(_captureBugReportDir))
                    {
                        GetViewport().SetInputAsHandled();
                        OpenBugReportPopup();
                    }
                    break;
                case Key.F11: _worldRuntime?.TriggerLevelIntro(); break;
                case Key.N:
                    if (!_debugMenu.Visible) _player.Noclip = !_player.Noclip;
                    break;
                case Key.R:
                    if (!_player.InputLocked && _worldRuntime?.CutsceneDirector.IsPlayerInputLocked != true &&
                        _playerState.StartReload())
                    {
                        _audio.PlaySfx("reload");
                        _player.ViewModel.TriggerReload(_playerState.PistolReloadDuration);
                        ShowToast("Reloading Pistol...");
                    }
                    break;
                case Key.E:
                    if (!_player.InputLocked && _worldRuntime?.CutsceneDirector.IsPlayerInputLocked != true)
                        PerformInteract();
                    break;
                case Key.H:
                    if (!_player.InputLocked && _worldRuntime?.CutsceneDirector.IsPlayerInputLocked != true &&
                        _playerState.UseMedKit()) { _audio.PlaySfx("pickup"); ShowToast("Used First Aid Kit"); }
                    break;
                case Key.V:
                    if (!_player.InputLocked && _worldRuntime?.CutsceneDirector.IsPlayerInputLocked != true &&
                        _playerState.UseEveHypo()) { _audio.PlaySfx("pickup"); ShowToast("Injected EVE Hypo"); }
                    break;
                case Key.M:
                    _audio.ToggleMute();
                    ShowToast(_audio.IsMuted ? "Audio Muted" : "Audio Unmuted");
                    break;
                case Key.J:
                    ShowToast(_audio.SkipMusicTrack());
                    break;
            }
        }
    }

    private void PerformPrimaryAttack()
    {
        var res = _playerState.TryPrimaryAttack();
        if (!res.Fired)
        {
            if (res.NeedReload)
            {
                _audio.PlaySfx("reload");
                if (_playerState.IsReloading) _player.ViewModel.TriggerReload(_playerState.PistolReloadDuration);
                if (!string.IsNullOrEmpty(res.StatusText)) ShowToast(res.StatusText);
            }
            return;
        }

        bool isWrench = _playerState.ActiveWeapon == ActiveWeaponKind.Wrench;
        if (isWrench)
        {
            _player.ViewModel.TriggerWrenchSwing();
            _audio.PlaySfx("wrench_swing");
        }
        else
        {
            _player.ViewModel.TriggerPistolFire();
            _audio.PlaySfx("pistol_shot");
        }

        if (RaycastFromCamera(res.RangeMeters, out var hitPos, out var hitRid))
        {
            if (isWrench) _audio.PlaySfx("wrench_hit");
            _enemyManager?.TryHitEnemy(hitRid, hitPos, res.Damage, isShock: false, isWrench: isWrench);
            _worldRuntime?.OnCombatImpact(hitPos, isShock: false, isMelee: isWrench, res.Damage);
        }
    }

    private void RequestElectroBolt()
    {
        if (!_playerState.HasElectroBolt || _playerState.PlasmidCooldown > 0f || _player.ViewModel.IsEquippedElectroBoltCasting)
            return;
        if ((_playerState.Eve >= _playerState.ElectroBoltEveCost || _playerState.EveHypos > 0) &&
            _player.ViewModel.TryBeginEquippedElectroBolt()) return;
        PerformElectroBolt();
    }

    private void PerformElectroBolt()
    {
        if (_player.InputLocked || _worldRuntime?.CutsceneDirector.IsPlayerInputLocked == true) return;
        var res = _playerState.TryCastElectroBolt();
        if (!res.Fired)
        {
            if (!string.IsNullOrEmpty(res.StatusText)) ShowToast(res.StatusText);
            return;
        }

        _gameplayHud.UpdateVitals(_playerState);
        _audio.PlaySfx("electro_bolt");
        bool hit = RaycastFromCamera(res.RangeMeters, out var worldHit, out var hitRid, out var normal);
        if (!hit)
            worldHit = _player.Camera.GlobalPosition - _player.Camera.GlobalBasis.Z * res.RangeMeters;

        Vector3 localHit = _player.Camera.ToLocal(worldHit);
        _player.ViewModel.TriggerElectroBolt(localHit);
        bool surfaceFlash = hit && _builtLevel is { } built && _currentLevelData is { } level &&
            EquippedElectroBoltImpact.TryPlay(built.Root, level, built.MaterialFactory, worldHit, normal);
        _enemyManager?.TryHitEnemy(hitRid, worldHit, res.Damage, isShock: true, isWrench: false);
        _worldRuntime?.OnCombatImpact(worldHit, isShock: true, isMelee: false, res.Damage, showImpactSpark: !surfaceFlash);
    }

    private bool RaycastFromCamera(float maxRange, out Vector3 hitPoint, out Rid hitRid) =>
        RaycastFromCamera(maxRange, out hitPoint, out hitRid, out _);

    private bool RaycastFromCamera(float maxRange, out Vector3 hitPoint, out Rid hitRid, out Vector3 normal)
    {
        var from = _player.Camera.GlobalPosition;
        var to = from - _player.Camera.GlobalBasis.Z * maxRange;
        var query = PhysicsRayQueryParameters3D.Create(from, to, ScriptedPropSurfaces.GameTraceMask);
        query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        var result = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (result.Count > 0 && result.TryGetValue("position", out var posVar))
        {
            hitPoint = posVar.AsVector3();
            hitRid = result.TryGetValue("rid", out var rVar) ? rVar.AsRid() : default;
            normal = result.TryGetValue("normal", out var nVar) ? nVar.AsVector3() : Vector3.Zero;
            return true;
        }
        hitPoint = to;
        hitRid = default;
        normal = Vector3.Zero;
        return false;
    }

    private BugReportCaptureContext CreateBugReportCaptureContext()
    {
        var level = _currentLevelData ?? throw new InvalidOperationException("No map is loaded.");
        var builtLevel = _builtLevel ?? throw new InvalidOperationException("No scene is loaded.");
        var world = _worldRuntime ?? throw new InvalidOperationException("No world runtime is available.");
        var enemies = _enemyManager;
        var position = _player.GlobalPosition;
        var cutscene = world.CutsceneDirector;
        const float radius = 12f;
        var nearby = new BugReportNearbyWorld(radius, world.CaptureNearbyDoors(position, radius),
            world.CaptureNearbyInteractables(position, radius),
            enemies?.CaptureNearbyEnemies(position, radius) ?? Array.Empty<NearbyEnemyInfo>());
        var worldData = new BugReportWorldSnapshotData(world.ActiveSoundZone, world.ActiveRadioLogSummary,
            world.GetInsideTriggerLabels(position, _player.Noclip ? null : _player.CollisionCenter),
            world.FiredScriptActions, world.ScriptRuntime.TimeSeconds, nearby,
            world.DiagnosticsBuffer.CaptureSnapshot(), cutscene.CaptureHudSnapshot(),
            cutscene.ActiveSequenceActors.Select(sequence => $"{sequence.ActorLabel}: {sequence.ClipName}").ToArray(),
            cutscene.ActiveHandAttachment?.AttachmentClassName);
        double engineFps = Engine.GetFramesPerSecond();
        double steadyFps = _steadyFrameCount > 0 ? _steadyFrameCount / _steadyDeltaSum : engineFps;
        return new BugReportCaptureContext(level, builtLevel, _player, _playerState, _handProfile, GetViewport(),
            GetWorld3D().DirectSpaceState, _currentMap, LightingModeLabel, steadyFps, engineFps, _remBulk is not null,
            AudioServer.GetDriverName().Equals("Dummy", StringComparison.OrdinalIgnoreCase),
            !_gameplayHudVisible, _originalRoot, _remasteredRoot, _bugReportDirOverride, builtLevel.ColliderMetadata,
            id => world.TryResolveDynamicCollider(id) ?? enemies?.TryResolveEnemyCollider(id), worldData,
            () => world.CaptureSave(_currentMap, position, _player.Yaw, _player.Pitch, enemies?.GetDefeatedIds()),
            NativeAnimationsActive: _player.ViewModel.HasAnimatedHands || (enemies?.AnimatedCount ?? 0) > 0 || world.AnimatedDoorCount > 0);
    }

    private void OpenBugReportPopup()
    {
        Image? cleanScreenshot = null;
        try
        {
            cleanScreenshot = GetViewport().GetTexture().GetImage();
            if (cleanScreenshot.IsEmpty()) throw new InvalidOperationException("The viewport has no rendered frame yet.");
            var context = CreateBugReportCaptureContext();
            var userInput = new BugReportUserInput("", BugReportCategory.Other, BugReportSeverity.Major, "", true);
            var snapshot = BugReportCollector.CollectSnapshot(context, userInput, cleanScreenshot.GetSize());
            ShowBugReportPopup(snapshot, cleanScreenshot, context.SaveStateProvider(), BugReportCollector.CreateSanitizerOptions(context));
            _bugReportScreenshot = cleanScreenshot;
        }
        catch (Exception ex)
        {
            cleanScreenshot?.Dispose();
            ShowToast($"Bug report capture failed: {BugReportPathSanitizer.SanitizeText(ex.Message)}");
        }
    }

    private void ShowBugReportPopup(BugReportSnapshot snapshot, Image cleanScreenshot, PlayerSaveState? save,
        BugReportSanitizerOptions sanitizerOptions)
    {
        string baseDirectory = BugReportCollector.ResolveBaseReportsDirectory(_bugReportDirOverride);
        _debugMenu.Visible = false;
        _preBugReportMouseMode = Input.MouseMode;
        _player.InputLocked = true;
        GetTree().Paused = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        try
        {
            _bugReportPopup.Open(snapshot, cleanScreenshot, save, sanitizerOptions, baseDirectory,
                string.IsNullOrWhiteSpace(_bugReportDirOverride) ? "user://bugreports" : baseDirectory);
        }
        catch
        {
            CloseBugReportPopup();
            throw;
        }
    }

    private void CloseBugReportPopup()
    {
        _bugReportPopup.Close();
        _bugReportScreenshot?.Dispose();
        _bugReportScreenshot = null;
        GetTree().Paused = false;
        Input.MouseMode = _preBugReportMouseMode;
        _player.InputLocked = _debugMenu.Visible || (_worldRuntime?.CutsceneDirector.IsPlayerInputLocked ?? false);
    }

    private void SaveQuickSave()
    {
        if (_worldRuntime is null) return;
        if (_worldRuntime.CutsceneDirector.IsQuickSaveBlocked)
        {
            ShowToast("Saving is disabled during this sequence");
            return;
        }
        try
        {
            var save = _worldRuntime.CaptureSave(_currentMap, _player.GlobalPosition, _player.Yaw, _player.Pitch, _enemyManager?.GetDefeatedIds());
            string path = QuickSavePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string pending = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(save, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
            _audio.PlaySfx("save");
            ShowToast($"Quicksave written ({_currentMap})");
        }
        catch (Exception ex)
        {
            ShowToast($"Quicksave failed: {ex.Message}");
        }
    }

    private void LoadQuickSave()
    {
        if (!File.Exists(QuickSavePath))
        {
            ShowToast("No Quicksave found yet (press F8 to save)");
            return;
        }
        try
        {
            var save = QuickSaveReader.Read(File.ReadAllText(QuickSavePath));
            if (!string.Equals(save.MapName, _currentMap, StringComparison.OrdinalIgnoreCase))
            {
                string? map = _availableMaps.FirstOrDefault(name =>
                    string.Equals(name, save.MapName, StringComparison.OrdinalIgnoreCase));
                if (map is null)
                {
                    ShowToast("The saved map is missing from the Original installation.");
                    return;
                }
                LoadMap(map, pendingRestore: save);
            }
            else if (_worldRuntime is not null)
            {
                _player.ViewModel.ClearElectroBoltPresentation();
                if (_builtLevel is { } current) EquippedElectroBoltImpact.Clear(current.Root);
                _shockDamageAccum = 0f;
                _player.Teleport(new Vector3(save.PosX, save.PosY, save.PosZ), save.Yaw, save.Pitch);
                _enemyManager?.ClearFacingEffects();
                _worldRuntime.RestoreSave(save);
                _enemyManager?.RestoreDefeated(save.DefeatedEnemies);
                SyncRestoredViewModel();
                _audio.PlaySfx("save");
                ShowToast($"Quickloaded ({save.MapName})");
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Quickload failed: {ex.Message}");
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_pendingFloorSnapCenter is Vector3 center)
        {
            _pendingFloorSnapCenter = null;
            if (!_player.MovementDisabled && !_player.Noclip)
            {
                // The player stands on blocking volumes too, so the floor probe includes their layer.
                var q = PhysicsRayQueryParameters3D.Create(center + new Vector3(0f, 0.35f, 0f),
                    center - new Vector3(0f, 1.85f, 0f),
                    ScriptedPropSurfaces.GameRayMask | ScriptedPropSurfaces.BlockingVolumeLayer);
                q.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
                var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
                if (hit.Count > 0 && hit.TryGetValue("position", out var hp))
                    _player.GlobalPosition = new Vector3(_player.GlobalPosition.X, hp.AsVector3().Y + 0.04f, _player.GlobalPosition.Z);
            }
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _renderedFrames++;
        if (_renderedFrames > 15 && delta > 0.0001 && delta < 0.5)
        {
            _steadyDeltaSum += delta;
            _steadyFrameCount++;
        }

        bool blockingMovie = _binkOverlay is { IsPlaying: true };
        if (!blockingMovie)
        {
            _playerState.Step(dt);
            _handProfile.Advance(dt);
            UpdateSelectionWheel();
            StepWorldRuntime(dt);
            _player.AdvanceCameraEffects(dt);
            FlushDueInjectedEvents();
            _enemyManager?.Update(dt, _player.GlobalPosition, _player.Noclip, GetWorld3D().DirectSpaceState,
                isHudHidden: (_worldRuntime?.ChoreographyDirector.IsHudHidden ?? false) || !_gameplayHudVisible);
            _worldRuntime?.SecurityCameras.Update(dt, GetWorld3D().DirectSpaceState);
            SyncViewModelVisibility();

            if (_playtestAdapter is not null && !_playtestAdapter.IsFinished)
                _playtestAdapter.Step(dt);
        }

        // Apply CutsceneDirector visual state (fade, letterbox, subtitles, objective, training tips, input lock) + Camera Shake/Blur
        if (_worldRuntime is not null)
        {
            var fb = _worldRuntime.LatestCameraFeedback;
            _depthOfField.Apply(_player.Camera, fb.DepthOfField);
            bool projectorView = _worldRuntime.VehicleDirector.IsAttachedToVehicle &&
                                 _worldRuntime.MaterialDirector.IsProjectorLampOn;
            _projectorFovBlend = Mathf.MoveToward(_projectorFovBlend, projectorView ? 1f : 0f, dt * 2.2f);
            float shakeScale = 1f - _projectorFovBlend * 0.92f;
            float projectorRoll = 0f;
            float projectorYaw = 0f;
            if (_projectorFovBlend > 0.001f &&
                _worldRuntime.TryGetProjectorFraming(
                    _player.Camera.GlobalPosition, -_player.GlobalBasis.Z, _player.GlobalBasis.X,
                    out float screenRoll, out float screenYawBias))
            {
                projectorRoll = screenRoll * _projectorFovBlend;
                projectorYaw = screenYawBias * _projectorFovBlend;
            }
            var camFeedbackOffset = new Vector3(
                fb.ShakeOffsetMeters.X * shakeScale,
                fb.ShakeOffsetMeters.Y * shakeScale + _projectorFovBlend * 0.022f,
                fb.ShakeOffsetMeters.Z * shakeScale);
            _player.ApplyCameraFeedback(
                camFeedbackOffset,
                fb.ShakeRollRadians * shakeScale + projectorRoll,
                extraPitchRadians: _projectorFovBlend * 0.046f,
                extraYawRadians: projectorYaw);
            _blurOverlay.Color = new Color(0.10f, 0.28f, 0.34f, Math.Clamp(fb.ScreenBlurIntensity * 0.42f, 0f, 0.42f));
            float baseFov = Mathf.Lerp(62f, 51.0f, _projectorFovBlend);
            _player.Camera.Fov = baseFov + fb.ScreenBlurIntensity * 6.0f;

            var cs = _worldRuntime.CutsceneDirector.CaptureHudSnapshot();
            _player.InputLocked = _debugMenu.Visible || cs.IsPlayerInputLocked;
            _cutsceneFade.Color = new Color(cs.FadeColor.X, cs.FadeColor.Y, cs.FadeColor.Z, cs.FadeAlpha);
            _letterboxTop.Visible = cs.IsLetterboxed;
            _letterboxBottom.Visible = cs.IsLetterboxed;

            _gameplayHud.UpdateCues(cs);
            _promptLabel.Text = _worldRuntime.CurrentPrompt;
            UpdatePromptLabelVisibility();

            if (cs.ActiveTrainingTip is { } tip)
            {
                _trainingLabel.Text = tip.Text;
                _trainingLabel.Modulate = new Color(1f, 1f, 1f, tip.Opacity);
            }
            else _trainingLabel.Text = "";

            if (_builtLevel?.SkyZone is { } skyZone)
                skyZone.SyncToCamera(_player.Camera);
            _builtLevel?.AdvanceRotatingLights(dt);
            _builtLevel?.AdvanceRemasteredScenery(dt);

            if (_lightingMode != 2)
                _worldRuntime.ApplyCurrentAtmosphere();

            if (!_player.Noclip && !_player.MovementDisabled)
            {
                bool inWater = _worldRuntime.TryQueryWaterAt(_player.GlobalPosition, out float waterY);
                _player.UpdateWaterImmersion(inWater, waterY, dt);
                if (_player.ConsumeWaterBreachDip())
                {
                    _waterPostFx?.TriggerWaveDip(0.75f);
                    _waterPostFx?.TriggerSplash(1f);
                }
                if (_player.CurrentWetness > 0f && _waterPostFx is not null)
                    _waterPostFx.SetWetness(MathF.Max(_waterPostFx.Wetness, _player.CurrentWetness));

                float dps = _worldRuntime.QueryDamagePerSecondAt(_player.GlobalPosition);
                if (dps > 0f)
                {
                    _shockDamageAccum += dps * dt;
                    if (_shockDamageAccum >= 1f)
                    {
                        float dmg = MathF.Floor(_shockDamageAccum);
                        _shockDamageAccum -= dmg;
                        OnPlayerDamaged(dmg);
                    }
                }
                else
                {
                    _shockDamageAccum = 0f;
                }
            }
            else
            {
                _player.UpdateWaterImmersion(false, 0f, dt);
                _shockDamageAccum = 0f;
            }
            PhysicsDirectSpaceState3D? spaceState = !_shuttingDown && IsInsideTree() && _builtLevel is not null &&
                GodotObject.IsInstanceValid(_builtLevel.Root)
                ? GetWorld3D()?.DirectSpaceState
                : null;
            bool isEyeSubmerged = !_player.Noclip &&
                _worldRuntime.TryQueryWaterAt(_player.Camera.GlobalPosition, out float eyeWaterY) &&
                _player.Camera.GlobalPosition.Y < eyeWaterY;
            bool isCamUnderwater = _worldRuntime.IsCameraInDenseUnderwaterZone ||
                (_worldRuntime.TryQueryWaterAt(_player.Camera.GlobalPosition, out float camWaterY) &&
                 _player.Camera.GlobalPosition.Y < camWaterY - 0.08f);
            _waterPostFx?.SetUnderwaterImmersion(isCamUnderwater ? 1f : 0f, dt);
            _worldRuntime.UpdateAcoustics(dt, spaceState, _player.Camera.GlobalPosition, isEyeSubmerged || isCamUnderwater);
            _waterPostFx?.Advance(dt);

            if (_pendingLevelChange is { } pendingMap && !_worldRuntime.CutsceneDirector.IsFadeActive)
            {
                _pendingLevelChange = null;
                CallDeferred(nameof(DeferredLoadMap), pendingMap);
            }
        }

        if (_damageFlashTimer > 0f)
        {
            _damageFlashTimer = MathF.Max(0f, _damageFlashTimer - dt);
            _damageFlash.Color = new Color(0.75f, 0.05f, 0.05f, (_damageFlashTimer / 0.28f) * 0.38f);
        }

        if (_toastTimer > 0f)
        {
            _toastTimer -= dt;
            if (_toastTimer <= 0f) _toastLabel.Text = "";
        }

        if (_renderedFrames % 4 == 0) UpdateHud();

        if (_playtestAdapter is { IsFinished: true })
        {
            UpdateHud();
            _playtestAdapter.WriteTelemetry(_playtestTelemetryPath);
            var report = _playtestAdapter.Runner.BuildTelemetryReport();
            GD.Print($"[Deep Sea Runtime] Playtest finished: Succeeded={report.Succeeded} Steps={report.StepResults.Count} " +
                     $"Duration={report.TotalDurationSeconds:F2}s Stuck={_playtestAdapter.Runner.StuckSeconds:F2}s Failure={report.FailureReason ?? "none"}");
            int exitCode = _playtestAdapter.Succeeded ? 0 : 1;
            _playtestAdapter.Detach();
            _playtestAdapter = null;
            _ = QuitAsync(exitCode);
            return;
        }

        int targetFrames = _smokeFrames > 0 ? _smokeFrames : (IsTimedCapture ? 25 : 0);
        if (targetFrames > 0 && _renderedFrames >= targetFrames)
        {
            if (!string.IsNullOrEmpty(_captureBugReportDir))
            {
                if (!_bugReportCaptureStarted)
                {
                    _bugReportCaptureStarted = true;
                    _ = CaptureBugReportAutomatedAsync(_captureBugReportDir);
                }
                return;
            }

            UpdateHud();
            if (!string.IsNullOrEmpty(_screenshotPath))
            {
                string abs = Path.GetFullPath(_screenshotPath);
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                var img = GetViewport().GetTexture().GetImage();
                img.SavePng(abs);
                double steadyFps = _steadyFrameCount > 0 ? _steadyFrameCount / _steadyDeltaSum : Engine.GetFramesPerSecond();
                double drawCalls = Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
                GD.Print($"[Deep Sea Runtime] Saved screenshot: {Path.GetFileName(abs)} ({img.GetWidth()}x{img.GetHeight()}) | SteadyFPS={steadyFps:F1} (EngineFPS={Engine.GetFramesPerSecond():F0}) | DrawCalls={drawCalls:F0}");
            }
            _ = QuitAsync();
        }
    }

    private async Task CaptureBugReportAutomatedAsync(string outputDirectory)
    {
        int exitCode = 0;
        try
        {
            using var cleanScreenshot = GetViewport().GetTexture().GetImage();
            if (cleanScreenshot.IsEmpty()) throw new InvalidOperationException("The viewport has no rendered frame.");
            var context = CreateBugReportCaptureContext();
            var userInput = new BugReportUserInput($"Automated Verification ({_currentMap})",
                BugReportCategory.Other, BugReportSeverity.Major, "", true);
            var snapshot = BugReportCollector.CollectSnapshot(context, userInput, cleanScreenshot.GetSize());
            var save = context.SaveStateProvider();
            var sanitizerOptions = BugReportCollector.CreateSanitizerOptions(context);
            var result = BugReportCollector.WriteReportBundle(snapshot, cleanScreenshot, save, sanitizerOptions,
                baseReportsDirOverride: _bugReportDirOverride, explicitOutputDirectory: outputDirectory);
            if (!result.Success) throw new IOException(result.ErrorMessage ?? "The report bundle could not be written.");
            string?[] reportPaths = [result.MarkdownPath, result.ScreenshotPath, result.DiagnosticsJsonPath, result.SaveSnapshotPath];
            foreach (string? path in reportPaths)
                if (path is not null) GD.Print($"[Deep Sea Runtime] Bug report written: {path}");

            if (!string.IsNullOrEmpty(_screenshotPath))
            {
                string path = Path.GetFullPath(_screenshotPath);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (reportPaths.Any(reportPath => string.Equals(path, reportPath, comparison)))
                    throw new IOException("The popup screenshot path overlaps a report bundle file.");
                ShowBugReportPopup(snapshot, cleanScreenshot, save, sanitizerOptions);
                for (int i = 0; i < 2; i++)
                {
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    if (_shuttingDown) return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var popupScreenshot = GetViewport().GetTexture().GetImage();
                if (popupScreenshot.SavePng(path) != Error.Ok) throw new IOException("Could not save the popup screenshot.");
                GD.Print($"[Deep Sea Runtime] Bug report popup screenshot written: {path}");
            }
        }
        catch (Exception ex)
        {
            GD.PushError($"Bug report capture failed: {BugReportPathSanitizer.SanitizeText(ex.Message)}");
            exitCode = 1;
        }
        finally
        {
            if (_bugReportPopup.IsOpen) CloseBugReportPopup();
        }
        await QuitAsync(exitCode);
    }

    // A PR capture freezes the loaded scene and renders from a separate world-space camera.
    // The normal screenshot and interactive paths continue to use the player's live camera.
    private static CaptureRequest ParseCaptureRequest(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--map" or "--original-root" or "--remastered-root" or "--texture-mode" or
                "--capture-preset" or "--write-camera" or "--read-camera" or "--screenshot") ||
                i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Unknown, empty or duplicate capture option.");
        }

        string mode = options.GetValueOrDefault("--texture-mode", "");
        if (options.GetValueOrDefault("--capture-preset") != CaptureProtocol ||
            mode is not ("original" or "remastered-overlay") ||
            (mode == "remastered-overlay") != options.ContainsKey("--remastered-root") ||
            !options.ContainsKey("--map") || !options.ContainsKey("--original-root") || !options.ContainsKey("--screenshot"))
            throw new ArgumentException("Specify the capture preset, map, install root, texture mode and screenshot.");

        bool replay = options.ContainsKey("--read-camera");
        if (replay == options.ContainsKey("--write-camera"))
            throw new ArgumentException("Use exactly one of --write-camera and --read-camera.");
        return new(mode, options[replay ? "--read-camera" : "--write-camera"], replay);
    }

    private static float[] PackTransform(Transform3D transform)
    {
        var (x, y, z) = (transform.Basis.X, transform.Basis.Y, transform.Basis.Z);
        var p = transform.Origin;
        return [x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z, p.X, p.Y, p.Z];
    }

    private static readonly JsonSerializerOptions CaptureJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static void WriteCaptureJson<T>(string path, T data)
    {
        using var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, data, CaptureJson);
    }

    private async Task CaptureViewportAsync(CaptureRequest request, LevelPlayerStart? start, LevelLoadStats stats)
    {
        const int warmupFrames = 25;
        var tree = GetTree();
        int exitCode = 0;
        try
        {
            // --time-scale 0 freezes shader TIME from launch, even during the render warmup.
            ProcessMode = ProcessModeEnum.Disabled;
            tree.Paused = true;
            _uiLayer.Visible = false;
            _player.Visible = false;
            if (start is not { Enabled: true, IsBacktrack: false })
                throw new InvalidDataException("Map has no active forward PlayerStart.");
            if (Engine.TimeScale != 0 || Engine.PhysicsTicksPerSecond != 120)
                throw new InvalidDataException("Capture requires --time-scale 0 and 120 Hz physics.");

            string renderer = RenderingServer.GetCurrentRenderingMethod();
            string driver = RenderingServer.GetCurrentRenderingDriverName();
            if (renderer != "forward_plus" || driver != "vulkan")
                throw new InvalidDataException("Capture requires the Forward+ Vulkan renderer.");
            bool overlay = stats.RemasteredTextureCount > 0;
            if (overlay != (request.TextureMode == "remastered-overlay") || stats.TextureCount <= 0)
                throw new InvalidDataException("The requested texture source was not loaded.");

            var camera = new Camera3D { Fov = 62, Near = 0.06f, Far = 450, KeepAspect = Camera3D.KeepAspectEnum.Height };
            AddChild(camera);
            camera.GlobalTransform = _player.Camera.GlobalTransform;
            float[] spawn = PackTransform(camera.GlobalTransform);
            if (request.Replay)
            {
                var pose = JsonSerializer.Deserialize<CameraPose>(File.ReadAllText(request.CameraFile), CaptureJson);
                if (pose is not { Transform.Length: 12, Fov: 62 } || pose.Protocol != CaptureProtocol ||
                    pose.Map != _currentMap || !pose.Transform.All(float.IsFinite))
                    throw new InvalidDataException("Incompatible before-camera pose.");
                var t = pose.Transform;
                camera.GlobalTransform = new Transform3D(
                    new(t[0], t[1], t[2]), new(t[3], t[4], t[5]), new(t[6], t[7], t[8]), new(t[9], t[10], t[11]));
            }

            camera.MakeCurrent();
            var viewport = GetViewport();
            viewport.Scaling3DScale = 1;
            for (int i = 0; i < warmupFrames; i++)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (_shuttingDown) return;
            }
            if (viewport.GetCamera3D() != camera)
                throw new InvalidDataException("The capture camera is not active.");
            using var image = viewport.GetTexture().GetImage();
            string output = Path.GetFullPath(_screenshotPath!);
            if (image.GetSize() != new Vector2I(1440, 900) || File.Exists(output) || image.SavePng(output) != Error.Ok)
                throw new IOException("Could not save a fresh 1440x900 viewport PNG.");
            using var decoded = new Image();
            if (decoded.LoadPngFromBuffer(File.ReadAllBytes(output)) != Error.Ok || decoded.GetSize() != image.GetSize())
                throw new InvalidDataException("The saved viewport PNG failed to decode.");

            float[] transform = PackTransform(camera.GlobalTransform);
            if (!request.Replay)
                WriteCaptureJson(request.CameraFile, new CameraPose(CaptureProtocol, _currentMap, transform, camera.Fov));
            WriteCaptureJson(output + ".json", new
            {
                protocol = CaptureProtocol, map = _currentMap, transform, spawn, fov = camera.Fov,
                projection = camera.Projection.ToString(), near = camera.Near, far = camera.Far,
                textureMode = request.TextureMode, textures = stats.TextureCount, overlayTextures = stats.RemasteredTextureCount,
                renderer, driver, gpu = RenderingServer.GetVideoAdapterName(), api = RenderingServer.GetVideoAdapterApiVersion(),
                width = decoded.GetWidth(), height = decoded.GetHeight(), warmupFrames, seed = 1, simulationSeconds = 0,
                physicsHz = Engine.PhysicsTicksPerSecond, msaa = viewport.Msaa3D.ToString(), postAA = viewport.ScreenSpaceAA.ToString(),
                lightingPreset = _lightingMode, hud = "hidden", input = "disabled"
            });
        }
        catch (Exception ex)
        {
            GD.PushError($"Viewport capture failed: {ex.Message}");
            exitCode = 1;
        }
        tree.Paused = false;
        await QuitAsync(exitCode);
    }

    private void OnWindowCloseRequested() => _ = QuitAsync();

    private async Task QuitAsync(int exitCode = 0)
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        var tree = GetTree();
        ProcessMode = ProcessModeEnum.Disabled;
        if (_audio is not null) await _audio.StopPlaybackAsync();
        QueueFree();

        // Scene deletion releases the players. Let the audio driver retire their playbacks before quitting.
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        ulong stoppedAt = Time.GetTicksUsec();
        double elapsed;
        do
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            elapsed = (Time.GetTicksUsec() - stoppedAt) / 1_000_000.0;
        } while (AudioServer.GetTimeSinceLastMix() >= elapsed && elapsed < 0.25);
        tree.Quit(exitCode);
    }

    private void StepWorldRuntime(float dt)
    {
        if (_worldRuntime is null) return;
        float currentHeight = _player.IsCrouching
            ? _player.Profile.CrouchHeightMeters
            : _player.Profile.StandingHeightMeters;
        _worldRuntime.Update(dt, _player.GlobalPosition, _player.Camera.GlobalPosition, -_player.Camera.GlobalBasis.Z,
            _player.ApplyMoverCarry, _player.LastFloorRid, _player.IsOnFloor(),
            _player.Noclip ? null : _player.CollisionCenter,
            (socketPos, socketYaw, yawDelta, snap) =>
                _player.ApplyVehicleSocketCarry(socketPos, snap, socketYaw, yawDelta),
            _player.Yaw, _player.Pitch, _player.Profile.StandingHeightMeters, currentHeight,
            _player.ApplyForcedMoveStep);
    }

    private void UpdateHud()
    {
        if (_currentStats is null || _builtLevel is null) return;
        _gameplayHud.UpdateVitals(_playerState);
        _promptLabel.Text = _worldRuntime?.CurrentPrompt ?? "";
        UpdatePromptLabelVisibility();
        if (!_telemetryPanel.Visible) return;

        double displayFps = _steadyFrameCount >= 5 ? _steadyFrameCount / _steadyDeltaSum : Engine.GetFramesPerSecond();
        var p = _player.GlobalPosition;
        string driverName = RenderingServer.GetCurrentRenderingDriverName().ToUpperInvariant();
        string mouseHint = Input.MouseMode == Input.MouseModeEnum.Captured ? "[Esc] Pause" : "[Left-Click] Look  [Esc] Pause";
        string modeLabel = _player.Noclip ? "NOCLIP" : (_player.MovementDisabled ? "SCRIPTED ([Tab] Skip)" : _player.Profile.Name);
        string handLine;
        if (!_playerState.HasAnyWeapon && !_playerState.HasAnyPlasmid)
        {
            handLine = "ACTIVE: Hands Empty";
        }
        else if (_handProfile.ActiveHand == ActiveHandMode.Weapon && _playerState.HasAnyWeapon)
        {
            string weapStr = _playerState.ActiveWeapon == ActiveWeaponKind.Wrench
                ? "[1] Pipe Wrench"
                : _playerState.IsReloading
                    ? "[2] Pistol — Reloading..."
                    : $"[2] Pistol ({_playerState.PistolMag}/{_playerState.PistolReserve}) [R]";
            handLine = _playerState.HasAnyPlasmid
                ? $"ACTIVE: {weapStr}  |  [RMB] Switch to Plasmid"
                : $"ACTIVE: {weapStr}";
        }
        else
        {
            handLine = _playerState.HasAnyWeapon
                ? $"ACTIVE: Electro Bolt ({_playerState.ElectroBoltEveCost:g} EVE)  |  [RMB] Switch to Weapon"
                : $"ACTIVE: Electro Bolt ({_playerState.ElectroBoltEveCost:g} EVE)";
        }

        string audioLine = !string.IsNullOrEmpty(_audio.CurrentVoiceName)
            ? $"Diary: {_audio.CurrentVoiceName}"
            : $"Music: {_audio.CurrentMusicName}";
        _telemetryLabel.Text =
            $"Deep Sea Runtime (Forward+ {driverName}) | Map: {_currentStats.MapName} | FPS: {displayFps:F0} (Load {_currentStats.LoadMilliseconds:F0}ms + GPU {_lastBuildMs:F0}ms)\n" +
            $"Mode: {modeLabel} | Enemies: {_enemyManager?.AliveCount ?? 0}/{_enemyManager?.TotalCount ?? 0} (Anim {_enemyManager?.AnimatedCount ?? 0}) | Doors: {_worldRuntime?.DoorCount ?? 0} ({_worldRuntime?.AuthenticMeshDoorCount ?? 0} real) | Scripts: {_worldRuntime?.FiredScriptActions ?? 0}\n" +
            $"Meshes: {_builtLevel.RenderedMeshInstances} | Lights: {_builtLevel.PlacedLights} | Setpieces: {_worldRuntime?.AnimatedSetpieceCount ?? 0} | VFX: {_worldRuntime?.EffectsRenderer.ActiveVisualCount ?? 0}\n" +
            $"Pos: ({p.X:F1}, {p.Y:F1}, {p.Z:F1}) | Light: {LightingModeLabel} | {mouseHint}  [F7] Debug Menu  [F8/F9] Save  [F10] Bug  [F11] Intro  [N] Noclip\n" +
            $"HP {_playerState.Health:F0}  [H] MedKits: {_playerState.MedKits}  |  EVE {_playerState.Eve:F0}  [V] Hypos: {_playerState.EveHypos}  |  ${_playerState.Dollars}  ADAM {_playerState.Adam}\n" +
            $"{handLine}  |  {audioLine}  [M] Mute  [J] Next";
    }
}
