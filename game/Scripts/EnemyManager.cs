using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Connects enemy AI and campaign events to placed actors, using manifest-bound GLB rigs
/// when available and the map's skeletal meshes otherwise.
/// </summary>
public sealed class EnemyManager
{
    private sealed class EnemyVisual
    {
        public EnemyAiUnit Unit { get; }
        public int ActorExportRef { get; }
        public string ActorName { get; }
        public string Label { get; }
        public string PawnClassName { get; }
        public string? AttachTag { get; }
        public bool IsScriptedActor { get; }
        public Node3D Root { get; }
        public Node3D ModelPivot { get; }
        public AnimationPlayer? AnimPlayer { get; set; }
        public NativeRigPlayer? NativeRig { get; set; }
        public Skeleton3D? AnimationSkeleton { get; set; }
        public GltfRigLoader.RigInstance? Rig { get; init; }
        public MeshInstance3D? NativeMesh { get; init; }
        public int NativeMeshRef { get; init; }
        public bool HasSkeletalAnimations => NativeRig is not null || AnimPlayer is not null;
        public int VariantSeed { get; }
        public StaticBody3D HitBody { get; }
        public CollisionShape3D HitCollider { get; }
        public OmniLight3D ShockLight { get; }
        public OmniLight3D? VisorLight { get; }
        public Label3D HpLabel { get; }
        public float HitFlash { get; set; }
        public float AttackAnimTimer { get; set; }
        public float AnimPhase { get; set; }
        public string? CutsceneOverrideClip { get; set; }
        public ActiveSequenceActor? ActiveSequence { get; set; }
        public RootMotionInstance? ActiveRootMotion { get; set; }
        public bool HoldCutscenePose { get; set; }
        public bool HiddenByScript { get; set; }
        public PawnPhysicsChangeRequest? PawnPhysics { get; set; }
        public bool PhysicsDisabled => PawnPhysics?.PhysicsDisabled == true;
        public bool DeathClipPlayed { get; set; }
        public AiRagdollBinding? RagdollBinding { get; set; }
        public EnemyRagdoll? Corpse { get; set; }
        public Vector3 LivingVelocity { get; set; }
        public bool RagdollPending { get; set; }
        public Vector3 SearchPosition => Corpse?.SearchPosition ?? Root.GlobalPosition;
        public SecurityCameraBot? CameraBot { get; set; }
        public SecurityBotAttack? BotAttack { get; set; }
        public SecurityBotMuzzlePlayback? BotMuzzle { get; set; }
        public SecurityBotGunAudio? BotGunAudio { get; set; }
        public int? SecurityCameraRef { get; set; }
        public string? SecurityTargetId { get; set; }
        public long? DynamicSpawnId { get; set; }
        public bool LootSpawned { get; set; }
        public bool Grounded { get; set; }
        public float GroundTimer { get; set; }

        public EnemyVisual(
            EnemyAiUnit unit, int actorExportRef, string actorName, string label, string pawnClassName, string? attachTag, bool isScriptedActor,
            Node3D root, Node3D pivot, AnimationPlayer? animPlayer, int variantSeed,
            StaticBody3D hitBody, CollisionShape3D hitCollider, OmniLight3D shockLight, OmniLight3D? visorLight, Label3D hpLabel)
        {
            Unit = unit; ActorExportRef = actorExportRef; ActorName = actorName; Label = label;
            PawnClassName = pawnClassName; AttachTag = attachTag; IsScriptedActor = isScriptedActor;
            Root = root; ModelPivot = pivot;
            AnimPlayer = animPlayer; VariantSeed = variantSeed;
            HitBody = hitBody; HitCollider = hitCollider; ShockLight = shockLight; VisorLight = visorLight; HpLabel = hpLabel;
        }
    }

    private readonly BsmLevelData _level;
    private readonly Dictionary<int, ArrayMesh> _sharedStaticMeshes;
    private readonly Dictionary<int, ArrayMesh> _sharedSkelMeshes;
    private readonly GodotMaterialFactory _matFactory;
    private readonly PathNodeNavGraph _navGraph;
    private readonly GltfRigLoader _rigLoader;
    private readonly AudioManager _audio;
    private readonly PlayerState _playerState;
    private readonly Action<string> _toast;
    private readonly Action<float> _onPlayerDamaged;
    private readonly Func<string, RootMotionTrack?>? _tryGetRootMotionTrack;
    private readonly Node3D _enemiesRoot;
    private readonly List<EnemyVisual> _enemies = new();
    private readonly FacingEmissionEffectRenderer _facingEmission = new();
    private readonly Godot.Collections.Array<Rid> _allHitRids = new();
    private readonly Dictionary<Rid, EnemyVisual> _byHitRid = new();
    private readonly Dictionary<string, EnemyVisual> _byId = new(StringComparer.OrdinalIgnoreCase);
    private int _dynamicSpawnCounter;

    public int AliveCount => _enemies.Count(e => e.Root.Visible && !e.Unit.IsDead);
    public int TotalCount => _enemies.Count;
    public int AnimatedCount => _enemies.Count(e => e.HasSkeletalAnimations);
    public RootMotionLibrary? SecurityBotSkeletons { get; set; }
    public int MountedAttachmentCount { get; private set; }

    public event Action<ActiveSequenceActor>? SequenceCompleted;
    public event Action<string, string?>? MovementGoalReached;
    public event Action<string, int, string, string>? EnemyDied;

    public EnemyManager(
        BsmLevelData level,
        Node3D levelRoot,
        Dictionary<int, ArrayMesh> sharedStaticMeshes,
        Dictionary<int, ArrayMesh> sharedSkelMeshes,
        GodotMaterialFactory matFactory,
        GltfRigLoader rigLoader,
        AudioManager audio,
        PlayerState playerState,
        Action<string> toast,
        Action<float> onPlayerDamaged,
        Func<string, RootMotionTrack?>? tryGetRootMotionTrack = null)
    {
        _level = level;
        _sharedStaticMeshes = sharedStaticMeshes;
        _sharedSkelMeshes = sharedSkelMeshes;
        _matFactory = matFactory;
        _rigLoader = rigLoader;
        _audio = audio;
        _playerState = playerState;
        _toast = toast;
        _onPlayerDamaged = onPlayerDamaged;
        _tryGetRootMotionTrack = tryGetRootMotionTrack;
        _navGraph = new PathNodeNavGraph(level.WalkableNodes);

        _enemiesRoot = new Node3D { Name = "Enemies" };
        levelRoot.AddChild(_enemiesRoot);

        SpawnEnemies(level, sharedStaticMeshes, sharedSkelMeshes, matFactory);
    }

    private void SpawnEnemies(
        BsmLevelData level,
        Dictionary<int, ArrayMesh> sharedStaticMeshes,
        Dictionary<int, ArrayMesh> sharedSkelMeshes,
        GodotMaterialFactory matFactory)
    {
        const int MaxActiveEnemies = 48;
        int idx = 0;

        foreach (var sp in level.EnemySpawns)
        {
            if (_enemies.Count >= MaxActiveEnemies) break;
            var pos = ToGodot(sp.Position);
            if (!sp.IsScriptedActor && !sp.InitiallyHidden &&
                _enemies.Any(e => !e.IsScriptedActor && e.Root.Visible && e.Root.Position.DistanceTo(pos) < 2.2f))
                continue;

            var archetype = sp.Kind switch
            {
                EnemySpawnKind.Turret => EnemyArchetype.Turret,
                EnemySpawnKind.SecurityBot => EnemyArchetype.SecurityBot,
                EnemySpawnKind.BigDaddy => EnemyArchetype.BigDaddy,
                _ => EnemyArchetype.Splicer
            };

            string id = $"{sp.Label}_{sp.ActorExportRef}";
            int spawnSeed = idx++;
            CreateEnemyVisual(
                id, sp.ActorExportRef, sp.ActorName, sp.Label, sp.ClassName, sp.AttachTag,
                sp.IsScriptedActor, sp.InitiallyHidden, archetype,
                sp.Position, sp.YawRadians, sp.MeshPackageName, sp.SkeletalMeshRef, sp.MeshReference,
                sp.MaterialOverrideRefs, sp.Attachments,
                spawnSeed, level, sharedStaticMeshes, sharedSkelMeshes, matFactory,
                isPassiveScriptedAi: sp.IsPassiveScriptedAi, drawScale: sp.DrawScale);
        }
    }

    private EnemyVisual CreateEnemyVisual(
        string id,
        int actorExportRef,
        string actorName,
        string label,
        string pawnClassName,
        string? attachTag,
        bool isScriptedActor,
        bool initiallyHidden,
        EnemyArchetype archetype,
        System.Numerics.Vector3 startPosNum,
        float yawRadians,
        string? meshPackageName,
        int skeletalMeshRef,
        PackageObjectReference? meshReference,
        IReadOnlyList<int> materialOverrideRefs,
        IReadOnlyList<ActorAttachment> attachments,
        int spawnSeed,
        BsmLevelData level,
        Dictionary<int, ArrayMesh> sharedStaticMeshes,
        Dictionary<int, ArrayMesh> sharedSkelMeshes,
        GodotMaterialFactory matFactory,
        SecurityCameraBot? cameraBot = null,
        bool isPassiveScriptedAi = false,
        float drawScale = 1f)
    {
        float effectiveDrawScale = float.IsFinite(drawScale) && drawScale > 0.001f
            ? Math.Clamp(drawScale, 0.2f, 8.0f)
            : 1f;
        // UE2.5 Pawn spawners store Location at capsule center (~0.86m above feet for humanoids, ~1.05m for Big Daddy).
        // Start feet cleanly at floor height even when PhysicsDisabled or CutsceneOverrideClip skips dynamic floor raycasts.
        float halfHeightOffset = (archetype switch
        {
            EnemyArchetype.BigDaddy => 1.05f,
            EnemyArchetype.Splicer => 0.86f,
            EnemyArchetype.Turret => 0.65f,
            _ => 0f
        }) * effectiveDrawScale;
        var adjustedStartNum = new System.Numerics.Vector3(startPosNum.X, startPosNum.Y - halfHeightOffset, startPosNum.Z);
        var pos = ToGodot(adjustedStartNum);
        var unit = new EnemyAiUnit(id, archetype, adjustedStartNum, yawRadians, seed: 100 + spawnSeed)
        {
            ScriptedLock = isScriptedActor || initiallyHidden,
            IsPassiveScriptedAi = isPassiveScriptedAi
        };

        var root = new Node3D
        {
            Name = $"Enemy_{label}",
            Position = pos,
            Rotation = new Vector3(0f, yawRadians, 0f),
            Visible = !initiallyHidden
        };

        var pivot = new Node3D { Name = "ModelPivot" };
        root.AddChild(pivot);

        float height = archetype switch
        {
            EnemyArchetype.BigDaddy => 2.15f,
            EnemyArchetype.Turret => 1.45f,
            EnemyArchetype.SecurityBot => 0.95f,
            _ => 1.78f
        };

        int variantSeed = ResolveVariantSeed(archetype, meshPackageName, spawnSeed);
        AnimationPlayer? animPlayer = null;
        NativeRigPlayer? nativeRig = null;
        Skeleton3D? animationSkeleton = null;
        OmniLight3D? visorLight = null;
        SecurityBotMuzzlePlayback? botMuzzle = null;
        GltfRigLoader.RigInstance? visualRig = null;
        MeshInstance3D? nativeMesh = null;

        PackageObjectReference? resolvedMeshSource = meshReference;
        if (resolvedMeshSource is null && skeletalMeshRef > 0 && level.Package.GetExport(skeletalMeshRef) is not null)
            resolvedMeshSource = new PackageObjectReference(level.Package, skeletalMeshRef);
        SkeletalMeshData? levelSkelMesh = skeletalMeshRef > 0 ? level.SkeletalMeshes.GetValueOrDefault(skeletalMeshRef) : null;

        if (cameraBot is null && resolvedMeshSource is { } nativeSource &&
            NativeRigPlayer.TryCreate(nativeSource, level, matFactory, levelSkelMesh, materialOverrideRefs,
                allowMeshless: false, castShadows: true, resolveRagdollPair: true, name: $"NativeEnemy_{label}") is { } createdNative)
        {
            createdNative.Root.Position = new Vector3(0f, -createdNative.MinY, 0f);
            createdNative.Root.Rotation = new Vector3(0f, MathF.PI * 0.5f, 0f);
            pivot.AddChild(createdNative.Root);
            nativeRig = createdNative;
            animationSkeleton = createdNative.Skeleton;
            var nativeIdle = NativeAnimationResolver.ResolveEnemyClip(
                createdNative.Rig.Clips, archetype, EnemyAnimIntent.Idle, pawnClassName);
            createdNative.Play(nativeIdle?.Name, loop: true, blendSeconds: 0f);
            height = Math.Clamp(createdNative.MaxY - createdNative.MinY, 1.0f, 2.4f);

            foreach (var att in attachments)
            {
                ArrayMesh? attMesh = att.StaticMeshRef > 0 && sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                    ? sm
                    : (att.SkeletalMeshRef > 0 && sharedSkelMeshes.TryGetValue(att.SkeletalMeshRef, out var sk) ? sk : null);
                if (attMesh is null) continue;
                if (createdNative.AttachMeshToSocket(att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset) is not null)
                    MountedAttachmentCount++;
            }

            if (archetype == EnemyArchetype.BigDaddy)
            {
                visorLight = new OmniLight3D
                {
                    Name = "BouncerVisorGlow",
                    LightColor = new Color(1.0f, 0.72f, 0.20f),
                    LightEnergy = 1.8f,
                    OmniRange = 2.6f,
                    OmniAttenuation = 1.4f
                };
                if (createdNative.FindSocket("eyes") is { } eyesNode)
                    eyesNode.AddChild(visorLight);
                else
                {
                    visorLight.Position = new Vector3(0f, height * 0.78f, -0.35f);
                    pivot.AddChild(visorLight);
                }
            }
        }
        else if (cameraBot is null &&
            _rigLoader.Catalog.TryResolveEnemyVariantClip(archetype, EnemyAnimIntent.Idle, variantSeed) is { } idleClip &&
            _rigLoader.InstantiateForClip(idleClip, level, matFactory) is { } rig)
        {
            // Keep authentic 1:1 native BioShock meter scale (GltfRigLoader already normalizes cm -> m:
            // Splicers 1.68-1.73m, Big Daddy Bouncer 1.86m, Gatherer 1.01m) so enemies match setpieces & doors!
            rig.Root.Position = new Vector3(0f, -rig.MinY, 0f);
            // SDK-flipped BioShock GLBs face local +X, whereas EnemyVisual.Root faces Godot -Z (rotate +90° around +Y).
            rig.Root.Rotation = new Vector3(0f, MathF.PI * 0.5f, 0f);
            pivot.AddChild(rig.Root);
            visualRig = rig;
            animPlayer = rig.Player;
            animationSkeleton = rig.Skeleton;
            GltfRigLoader.PlayClip(animPlayer, idleClip.Name, loop: true, blendSeconds: 0f);
            height = Math.Clamp(rig.MaxY - rig.MinY, 1.0f, 2.4f);

            foreach (var att in attachments)
            {
                ArrayMesh? attMesh = att.StaticMeshRef > 0 && sharedStaticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                    ? sm
                    : (att.SkeletalMeshRef > 0 && sharedSkelMeshes.TryGetValue(att.SkeletalMeshRef, out var sk) ? sk : null);
                if (attMesh is null) continue;
                if (GltfRigLoader.AttachMeshToSocket(rig, att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset) is not null)
                    MountedAttachmentCount++;
            }

            if (archetype == EnemyArchetype.BigDaddy)
            {
                visorLight = new OmniLight3D
                {
                    Name = "BouncerVisorGlow",
                    LightColor = new Color(1.0f, 0.72f, 0.20f),
                    LightEnergy = 1.8f,
                    OmniRange = 2.6f,
                    OmniAttenuation = 1.4f
                };
                var eyesNode = GltfRigLoader.FindNode3DExact(rig.Root, "SOCKET_eyes");
                if (eyesNode is not null)
                    eyesNode.AddChild(visorLight);
                else
                {
                    visorLight.Position = new Vector3(0f, height * 0.78f, -0.35f);
                    pivot.AddChild(visorLight);
                }
            }
        }
        else if (skeletalMeshRef > 0 && sharedSkelMeshes.TryGetValue(skeletalMeshRef, out var skelArrayMesh) &&
            level.SkeletalMeshes.TryGetValue(skeletalMeshRef, out var skelData))
        {
            float yOffset = cameraBot is null ? -skelData.MinY : 0f;
            float scale = archetype == EnemyArchetype.BigDaddy && (skelData.MaxY - skelData.MinY) < 1.9f ? 1.28f : 1.0f;
            var mi = new MeshInstance3D
            {
                Mesh = skelArrayMesh,
                Position = new Vector3(0f, yOffset * scale, 0f),
                Rotation = new Vector3(0f, MathF.PI * 0.5f, 0f),
                Scale = new Vector3(scale, scale, scale)
            };
            pivot.AddChild(mi);
            nativeMesh = mi;
            if (cameraBot is not null && SecurityBotSkeletons?.TryGetSkeleton(cameraBot.MeshName, out var skeleton) == true)
            {
                AddSecurityBotLamps(mi, cameraBot, skeleton);
                if (cameraBot.Muzzle is { } muzzle && skeleton.TryGetBone(muzzle.WeaponMount.Bone, out var mount) &&
                    sharedSkelMeshes.TryGetValue(muzzle.WeaponMeshRef, out var weapon))
                    botMuzzle = new(mi, mount, muzzle, weapon, matFactory, level, variantSeed);
            }
            height = Math.Clamp((skelData.MaxY - skelData.MinY) * scale, 1.0f, 2.4f);
        }
        else
        {
            BuildFallbackSilhouette(pivot, archetype, height);
        }

        if (MathF.Abs(effectiveDrawScale - 1f) > 0.001f)
            pivot.Scale = new Vector3(effectiveDrawScale, effectiveDrawScale, effectiveDrawScale);
        float scaledHeight = height * effectiveDrawScale;

        var hitBody = new StaticBody3D { Name = "Hitbox", CollisionLayer = 1u | ScriptedPropSurfaces.PawnLayer };
        var hitCol = new CollisionShape3D
        {
            Shape = new CapsuleShape3D
            {
                Radius = cameraBot?.CollisionRadius ?? ((archetype == EnemyArchetype.BigDaddy ? 0.62f : 0.44f) * effectiveDrawScale),
                Height = cameraBot?.CollisionHeight ?? scaledHeight
            },
            Position = cameraBot is null ? new Vector3(0f, scaledHeight * 0.5f, 0f) : Vector3.Zero,
            Disabled = initiallyHidden
        };
        hitBody.AddChild(hitCol);
        root.AddChild(hitBody);

        var shockLight = new OmniLight3D
        {
            Position = new Vector3(0f, scaledHeight * 0.55f, 0f),
            LightColor = new Color(0.32f, 0.86f, 1.0f),
            LightEnergy = 0f,
            OmniRange = 4.2f
        };
        root.AddChild(shockLight);

        var hpLabel = new Label3D
        {
            Text = FormatEnemyLabel(unit),
            Position = new Vector3(0f, scaledHeight + 0.28f, 0f),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 28,
            PixelSize = 0.0045f,
            Modulate = archetype == EnemyArchetype.BigDaddy ? new Color(1.0f, 0.85f, 0.35f) : new Color(0.98f, 0.36f, 0.32f),
            OutlineSize = 6,
            Visible = !initiallyHidden && !isScriptedActor && !isPassiveScriptedAi
        };
        root.AddChild(hpLabel);

        _enemiesRoot.AddChild(root);
        var vis = new EnemyVisual(unit, actorExportRef, actorName, label, pawnClassName, attachTag, isScriptedActor,
            root, pivot, animPlayer, variantSeed, hitBody, hitCol, shockLight, visorLight, hpLabel)
        {
            Rig = visualRig,
            NativeRig = nativeRig,
            AnimationSkeleton = animationSkeleton,
            NativeMesh = nativeMesh,
            NativeMeshRef = skeletalMeshRef,
            BotMuzzle = botMuzzle
        };
        if (cameraBot?.Gun is { } gun) vis.BotAttack = new(gun, variantSeed);
        unit.MovementGoalReached += (_, goalName) => MovementGoalReached?.Invoke(vis.Label, goalName);
        _enemies.Add(vis);
        _allHitRids.Add(hitBody.GetRid());
        _byHitRid[hitBody.GetRid()] = vis;
        _byId[id] = vis;
        return vis;
    }

    public void SpawnDynamicEnemy(AiSpawnRequest req, Vector3 position, float yawRadians)
    {
        string label = !string.IsNullOrWhiteSpace(req.SpawnedAiLabel) ? req.SpawnedAiLabel : $"SpawnedAI_{req.SpawnId}";
        string id = $"{label}_dyn{req.SpawnId}";
        if (_byId.ContainsKey(id)) return;

        int dynamicSeed = 500 + (++_dynamicSpawnCounter);
        // Camera bots are reconstructed on quickload, with the original spawn identifier.
        int seed = req.SecurityCameraRef.HasValue ? unchecked((int)req.SpawnId) : dynamicSeed;
        var posNum = new System.Numerics.Vector3(position.X, position.Y, position.Z);
        var bot = req.SecurityCameraRef is int camera ? _level.SecurityCameraBots.GetValueOrDefault(camera) : null;
        if (bot is not null && req.SecurityBotPose is { } pose)
        {
            posNum = new(pose.X, pose.Y, pose.Z);
            yawRadians = pose.Yaw;
        }
        var visualBinding = bot is null ? _level.SpawnedAiVisuals.GetValueOrDefault(req.AiTypeName) : null;
        int meshRef = bot?.MeshRef ?? visualBinding?.SkeletalMeshRef ?? 0;
        PackageObjectReference? meshReference = bot is not null
            ? new PackageObjectReference(_level.Package, bot.MeshRef)
            : visualBinding?.MeshReference;
        string meshPackageName = visualBinding?.MeshPackageName ?? req.AiTypeName;
        var attachments = visualBinding?.Attachments ?? Array.Empty<ActorAttachment>();
        var materialOverrides = visualBinding?.MaterialOverrideRefs ?? Array.Empty<int>();
        bool isPassiveScriptedAi = visualBinding?.IsPassiveScriptedAi ?? false;
        float drawScale = visualBinding?.DrawScale ?? 1f;
        var enemy = CreateEnemyVisual(
            id, -(int)(1000 + req.SpawnId), label, label, req.AiTypeName, attachTag: null,
            isScriptedActor: req.SecurityCameraRef.HasValue, initiallyHidden: false, req.Archetype,
            posNum, yawRadians, meshPackageName, meshRef, meshReference, materialOverrides, attachments,
            seed, _level, _sharedStaticMeshes, _sharedSkelMeshes, _matFactory, bot,
            isPassiveScriptedAi, drawScale);
        enemy.CameraBot = bot;
        enemy.SecurityCameraRef = req.SecurityCameraRef;
        enemy.SecurityTargetId = req.SecurityTargetId;
        enemy.DynamicSpawnId = req.SpawnId;
        enemy.RagdollBinding = _level.SpawnedAiRagdolls.GetValueOrDefault(req.AiTypeName);
        if (req.SecurityBotPose?.Attack is { } attack) enemy.BotAttack?.Restore(attack);
    }

    public IEnumerable<Node3D> SecurityCameraTargets() => _enemies
        .Where(e => e.Root.IsVisibleInTree() && !e.Unit.IsDead && e.Unit.Archetype == EnemyArchetype.Splicer)
        .Select(e => e.HitCollider);

    public AiSpawnRequest CaptureCameraBotPose(AiSpawnRequest spawn)
    {
        if (!_byId.TryGetValue($"{spawn.SpawnedAiLabel}_dyn{spawn.SpawnId}", out var bot)) return spawn;
        var p = bot.Unit.Position;
        return spawn with { SecurityBotPose = new(p.X, p.Y, p.Z, bot.Unit.YawRadians) { Attack = bot.BotAttack?.Capture() } };
    }

    public void ClearCameraBots()
    {
        foreach (var bot in _enemies.Where(e => e.SecurityCameraRef.HasValue).ToArray())
        {
            _enemies.Remove(bot);
            _byId.Remove(bot.Unit.Id);
            _allHitRids.Remove(bot.HitBody.GetRid());
            _byHitRid.Remove(bot.HitBody.GetRid());
            _enemiesRoot.RemoveChild(bot.Root);
            bot.Root.QueueFree();
        }
    }

    private void AddSecurityBotLamps(Node3D body, SecurityCameraBot bot, HavokSkeleton skeleton)
    {
        foreach (var lamp in bot.Lamps)
        {
            if (!bot.Sockets.TryGetValue(lamp.SocketName, out var socket) || !skeleton.TryGetBone(socket.Bone, out var bone) ||
                !_level.Materials.TryGetValue(lamp.MaterialRef, out var source) ||
                _matFactory.GetTexture(source.AlbedoTextureRef, _level) is not { } texture) continue;
            var local = socket.Origin + socket.AxisX * lamp.Offset.X + socket.AxisY * lamp.Offset.Y + socket.AxisZ * lamp.Offset.Z;
            var origin = bone.ModelPositionMeters + System.Numerics.Vector3.Transform(local, bone.ModelRotation);
            var axis = ToGodot(System.Numerics.Vector3.Transform(socket.AxisX, bone.ModelRotation)).Normalized();
            var side = axis.Cross(MathF.Abs(axis.Y) < 0.99f ? Vector3.Up : Vector3.Right).Normalized();
            var material = new StandardMaterial3D
            {
                AlbedoTexture = texture, AlbedoColor = new(lamp.Color.Rf, lamp.Color.Gf, lamp.Color.Bf),
                BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled
            };
            body.AddChild(new MeshInstance3D
            {
                Name = lamp.SocketName, Position = ToGodot(origin), Basis = new(side, axis, side.Cross(axis)),
                Mesh = new QuadMesh { Size = new(lamp.Size.X, lamp.Size.Y) }, MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    public AiSpawnRequest? OnSecurityCameraAcquired(SceneChoreographyDirector choreography, ActorPlacementMetadata camera, Node3D target)
    {
        if (!_level.SecurityCameraBots.TryGetValue(camera.Actor.Index, out var bot) ||
            _enemies.Find(e => e.HitCollider == target) is not { } hostile) return null;
        var live = _enemies.Find(e => e.SecurityCameraRef == camera.Actor.Index && e.Root.Visible && !e.Unit.IsDead);
        if (live is not null) live.SecurityTargetId = hostile.Unit.Id;
        else if (choreography.NextSecurityBotSpawnLocation is not { } marker || !_level.MarkersByLabel.ContainsKey(marker))
            return null;
        return choreography.AcquireCameraBotTarget(camera.Actor.Index, bot.PawnClass, bot.Label, hostile.Unit.Id, live?.DynamicSpawnId);
    }

    private void UpdateCameraBot(EnemyVisual drone, SecurityCameraBot bot, float dt, PhysicsDirectSpaceState3D space)
    {
        if (drone.Unit.HasScriptedMoveGoal || drone.Unit.IsShocked)
        {
            var step = drone.Unit.Step(dt, default, false, null);
            drone.Root.Position = ToGodot(step.NewPosition);
            drone.Root.Rotation = new(0, step.NewYawRadians, 0);
            AdvanceCameraBotGun(drone, dt);
            return;
        }
        if (drone.SecurityTargetId is not { } id || !_byId.TryGetValue(id, out var target) ||
            !target.Root.Visible || target.Unit.IsDead)
        {
            AdvanceCameraBotGun(drone, dt);
            return;
        }
        var center = _enemiesRoot.ToLocal(target.HitCollider.GlobalPosition);
        var next = ToGodot(SecurityBotFlight.Follow(drone.Unit.Position, new(center.X, center.Y, center.Z),
            bot.AttackRange, bot.AttackHeight, bot.AirSpeed * dt));
        if (!next.IsEqualApprox(drone.Root.Position))
        {
            using var ray = PhysicsRayQueryParameters3D.Create(drone.Root.GlobalPosition, _enemiesRoot.ToGlobal(next),
                ScriptedPropSurfaces.GameRayMask);
            ray.Exclude = _allHitRids;
            if (space.IntersectRay(ray).Count == 0) drone.Root.Position = next;
        }
        var offset = center - drone.Root.Position;
        float yaw = MathF.Atan2(-offset.X, -offset.Z);
        drone.Root.Rotation = new(0, yaw, 0);
        var local = drone.Root.Position;
        drone.Unit.Teleport(new(local.X, local.Y, local.Z), yaw);
        if (drone.BotAttack is not { } attack) return;

        var targetPoint = target.HitCollider.GlobalPosition;
        var muzzle = drone.BotMuzzle?.MuzzlePosition ?? drone.Root.GlobalPosition;
        var aimOffset = drone.Root.GlobalBasis.Inverse() * (targetPoint - muzzle);
        bool clear = false;
        if (attack.CanAim(new(aimOffset.X, aimOffset.Y, aimOffset.Z)))
        {
            using var shot = PhysicsRayQueryParameters3D.Create(muzzle, targetPoint, ScriptedPropSurfaces.GameRayMask);
            shot.Exclude = _allHitRids;
            clear = space.IntersectRay(shot).Count == 0;
            if (clear) drone.BotMuzzle?.Aim(targetPoint);
        }
        float range = Math.Min(bot.Gun?.TraceDistanceMeters ?? 0f, targetPoint.DistanceTo(muzzle));
        AdvanceCameraBotGun(drone, dt, clear, range);
    }

    private void AdvanceCameraBotGun(EnemyVisual drone, float dt, bool hasShot = false, float traceDistance = 0f)
    {
        if (drone.BotAttack is not { } attack) return;
        if (attack.Step(dt, hasShot)) drone.BotMuzzle?.Fire(traceDistance);
        drone.BotMuzzle?.Advance(dt);
        if (attack.IsFiring && drone.BotGunAudio is null && drone.CameraBot?.Gun is { } gun)
            drone.BotGunAudio = new(drone.BotMuzzle?.Source ?? drone.Root, _audio, gun, new Random(drone.VariantSeed));
        drone.BotGunAudio?.Advance(attack.IsFiring, attack.BurstAgeSeconds);
    }

    private IEnumerable<EnemyVisual> MatchEnemies(IReadOnlyList<int> actorRefs, string? label)
    {
        var matched = new List<EnemyVisual>();
        if (actorRefs.Count > 0)
        {
            foreach (var e in _enemies)
                if (e.ActorExportRef != 0 && actorRefs.Contains(e.ActorExportRef))
                    matched.Add(e);
        }
        if (matched.Count == 0 && !string.IsNullOrWhiteSpace(label))
        {
            foreach (var e in _enemies)
                if (e.Label.Equals(label, StringComparison.OrdinalIgnoreCase) ||
                    e.ActorName.Equals(label, StringComparison.OrdinalIgnoreCase))
                    matched.Add(e);
        }
        return matched;
    }

    public void ApplyMovementGoal(MovementGoalRequest req, Vector3 destination)
    {
        var destNum = new System.Numerics.Vector3(destination.X, destination.Y, destination.Z);
        foreach (var e in MatchEnemies(req.TargetActorRefs, req.TargetLabel))
        {
            e.Root.Visible = true;
            e.HitCollider.Disabled = false;
            e.Unit.ScriptedLock = false;
            e.CutsceneOverrideClip = null;
            e.ActiveSequence = null;
            e.ActiveRootMotion = null;
            e.HoldCutscenePose = false;
            e.Unit.SetScriptedMoveGoal(destNum, req.ShouldRun, req.ShouldBeAggressive, req.GoalName);
        }
    }

    public void TeleportEnemy(PawnTeleportRequest req, Vector3 position, float yawRadians)
    {
        var posNum = new System.Numerics.Vector3(position.X, position.Y, position.Z);
        foreach (var e in MatchEnemies(req.TargetActorRefs, req.PawnLabel))
        {
            e.Unit.Teleport(posNum, yawRadians);
            e.Root.Position = position;
            e.Root.Rotation = new Vector3(0f, yawRadians, 0f);
            e.Grounded = false;
        }
    }

    public void ApplyPawnPhysics(PawnPhysicsChangeRequest req)
    {
        foreach (var e in MatchEnemies(req.TargetActorRefs, req.TargetLabel))
        {
            e.PawnPhysics = req;
            if (req.PhysicsDisabled)
            {
                e.Unit.ScriptedLock = true;
                if (!req.EnableRootMotionWhenPhysicsDisabled)
                    e.ActiveRootMotion = null;
            }
            else
            {
                e.HoldCutscenePose = false;
                if (!e.IsScriptedActor && e.CutsceneOverrideClip is null)
                    e.Unit.ScriptedLock = false;
            }
        }
    }

    public void OnActorVisibilityChanged(IReadOnlyList<int> actorRefs, string? label, bool visible)
    {
        foreach (var e in MatchEnemies(actorRefs, label))
        {
            e.HiddenByScript = !visible;
            e.Root.Visible = visible;
            e.HitCollider.Disabled = !visible;
            if (!visible)
            {
                e.Unit.ScriptedLock = true;
                e.HpLabel.Visible = false;
            }
        }
    }

    public void OnMoverTagMoved(string moverTag, Vector3 delta)
    {
        if (string.IsNullOrWhiteSpace(moverTag) || delta.LengthSquared() < 1e-10f) return;
        var deltaNum = new System.Numerics.Vector3(delta.X, delta.Y, delta.Z);
        foreach (var e in _enemies)
        {
            if (string.Equals(e.AttachTag, moverTag, StringComparison.OrdinalIgnoreCase))
            {
                e.Root.Position += delta;
                e.Unit.Teleport(e.Unit.Position + deltaNum);
            }
        }
    }

    public void AdvanceActiveAnimations(float dt)
    {
        foreach (var e in _enemies)
            if ((e.Root.Visible || e.ActiveSequence is not null) && e.AnimPlayer is not null && e.AnimPlayer.Active && e.AnimPlayer.IsPlaying())
                e.AnimPlayer.Advance(dt);
    }

    private int ResolveVariantSeed(EnemyArchetype archetype, string? meshPackageName, int fallbackSeed)
    {
        if (archetype != EnemyArchetype.Splicer || string.IsNullOrWhiteSpace(meshPackageName))
            return fallbackSeed;

        string hint = meshPackageName.Replace("Aggressor", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (string.IsNullOrEmpty(hint)) return fallbackSeed;

        string[] aliases = hint.Contains("Crawler", StringComparison.OrdinalIgnoreCase) ||
                           hint.Contains("Spider", StringComparison.OrdinalIgnoreCase) ||
                           hint.Contains("BabyJane", StringComparison.OrdinalIgnoreCase)
            ? new[] { hint, "Rosebud", "BabyJane", "Crawler" }
            : new[] { hint };

        foreach (string alias in aliases)
        {
            for (int candidate = 0; candidate < 8; candidate++)
            {
                var clip = _rigLoader.Catalog.TryResolveEnemyVariantClip(archetype, EnemyAnimIntent.Idle, candidate);
                if (clip is not null && clip.GlbRelativePath.Contains(alias, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
        }
        return fallbackSeed;
    }

    private void SwapEnemyRig(EnemyVisual target, AnimationClip clip)
    {
        var newRig = _rigLoader.InstantiateForClip(clip, _level, _matFactory);
        if (newRig is null) return;

        foreach (Node oldChild in target.ModelPivot.GetChildren())
            oldChild.QueueFree();

        newRig.Root.Position = new Vector3(0f, -newRig.MinY, 0f);
        newRig.Root.Rotation = new Vector3(0f, MathF.PI * 0.5f, 0f);
        target.ModelPivot.AddChild(newRig.Root);
        target.AnimPlayer = newRig.Player;
        target.AnimationSkeleton = newRig.Skeleton;
    }

    public void OnSequenceStarted(ActiveSequenceActor seq)
    {
        if (string.IsNullOrWhiteSpace(seq.ClipName)) return;
        var target = _enemies.FirstOrDefault(e =>
            (seq.ActorRef != 0 && e.ActorExportRef == seq.ActorRef) ||
            (!string.IsNullOrWhiteSpace(seq.ActorLabel) &&
                (e.Label.Equals(seq.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                 e.ActorName.Equals(seq.ActorLabel, StringComparison.OrdinalIgnoreCase))));
        if (target is null) return;

        if (target.NativeRig is { } nativeRig)
        {
            string? nativeClip = nativeRig.ResolveClipName(seq.ClipName, allowPartial: false)
                              ?? nativeRig.ResolveClipName(seq.ClipName, allowPartial: true);
            string nativeClipName = nativeClip ?? seq.ClipName;
            var nativeTrack = _tryGetRootMotionTrack?.Invoke(seq.ClipName) ?? _tryGetRootMotionTrack?.Invoke(nativeClipName);
            var nativeMotion = target.Unit.StartSequenceMotion(seq, nativeTrack, target.PawnPhysics);
            nativeRig.Active = true;
            bool playingNative = nativeClip is not null && nativeRig.Play(nativeClip, loop: seq.Loop,
                blendSeconds: seq.TweenSeconds ?? 0.12f, forceRestart: true, speedScale: seq.AnimationRate, allowPartial: false);
            if (!playingNative && nativeMotion is null) return;
            if (!playingNative) nativeRig.Stop();

            if (!target.HiddenByScript)
            {
                target.Root.Visible = true;
                target.HitCollider.Disabled = false;
            }
            target.Unit.ScriptedLock = true;
            target.HoldCutscenePose = false;
            target.CutsceneOverrideClip = nativeClipName;
            target.ActiveSequence = seq;
            target.ActiveRootMotion = nativeMotion;
            return;
        }

        var resolved = _rigLoader.Catalog.TryResolveNamedClip(seq.ClipName);
        string clipToPlay = resolved?.Name ?? seq.ClipName;

        // If the story clip belongs to a different cooked character rig (e.g. Crawler/Rosebud for CR_S_WelcomeAmbush), swap rig cleanly!
        if ((target.AnimPlayer is null || GltfRigLoader.ResolveAnimName(target.AnimPlayer, clipToPlay) is null) &&
            resolved is not null)
        {
            SwapEnemyRig(target, resolved);
        }

        var track = _tryGetRootMotionTrack?.Invoke(seq.ClipName) ?? _tryGetRootMotionTrack?.Invoke(clipToPlay);
        var motion = target.Unit.StartSequenceMotion(seq, track, target.PawnPhysics);
        if (target.AnimPlayer is { } player)
            player.Active = true;
        bool playingClip = GltfRigLoader.PlayClip(target.AnimPlayer, clipToPlay, loop: seq.Loop,
            blendSeconds: seq.TweenSeconds ?? 0.12f, forceRestart: true, speedScale: seq.AnimationRate);
        if (!playingClip && motion is null) return;
        if (!playingClip) target.AnimPlayer?.Stop();

        // Preserve explicit ActionHideOrShowActor hiding (e.g. HiddenThug2 starts CR_S_WelcomeAmbush 50ms before HideActor=False!).
        if (!target.HiddenByScript)
        {
            target.Root.Visible = true;
            target.HitCollider.Disabled = false;
        }
        target.Unit.ScriptedLock = true;
        target.HoldCutscenePose = false;
        target.CutsceneOverrideClip = clipToPlay;
        target.ActiveSequence = seq;
        target.ActiveRootMotion = motion;
    }

    public void OnSequenceStopped(ActiveSequenceActor seq)
    {
        foreach (var e in _enemies)
        {
            if (e.ActiveSequence?.SequenceId == seq.SequenceId ||
                (seq.ActorRef != 0 && e.ActorExportRef == seq.ActorRef) ||
                (!string.IsNullOrWhiteSpace(seq.ActorLabel) &&
                    (e.Label.Equals(seq.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                     e.ActorName.Equals(seq.ActorLabel, StringComparison.OrdinalIgnoreCase))))
            {
                e.CutsceneOverrideClip = null;
                e.ActiveSequence = null;
                e.ActiveRootMotion = null;
                e.HoldCutscenePose = seq.HoldFinalPose || e.PhysicsDisabled;
                if (!e.IsScriptedActor && !e.PhysicsDisabled)
                    e.Unit.ScriptedLock = false;
            }
        }
    }

    private static void BuildFallbackSilhouette(Node3D pivot, EnemyArchetype kind, float height)
    {
        Color col = kind switch
        {
            EnemyArchetype.BigDaddy => new Color(0.58f, 0.42f, 0.22f),
            EnemyArchetype.Turret => new Color(0.26f, 0.34f, 0.36f),
            EnemyArchetype.SecurityBot => new Color(0.32f, 0.42f, 0.48f),
            _ => new Color(0.42f, 0.28f, 0.26f)
        };
        var mat = new StandardMaterial3D { AlbedoColor = col, Metallic = kind == EnemyArchetype.Splicer ? 0.15f : 0.65f, Roughness = 0.48f };
        pivot.AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = kind == EnemyArchetype.BigDaddy ? 0.48f : 0.30f, Height = height },
            MaterialOverride = mat,
            Position = new Vector3(0f, height * 0.5f, 0f)
        });
    }

    public void OnFacingEmissionStarted(ActiveVisualEffect effect)
    {
        if (effect.FacingEmission is null) return;
        var target = _enemies.FirstOrDefault(e => effect.ActorRef != 0 && e.ActorExportRef == effect.ActorRef)
            ?? _enemies.FirstOrDefault(e => !string.IsNullOrWhiteSpace(effect.ActorLabel) &&
                (e.Label.Equals(effect.ActorLabel, StringComparison.OrdinalIgnoreCase) ||
                 e.ActorName.Equals(effect.ActorLabel, StringComparison.OrdinalIgnoreCase)));
        if (target is null) return;

        _facingEmission.Start(effect, target.ModelPivot,
            light => MountFacingLight(effect, target, light), target.VisorLight);
    }

    private Node3D? MountFacingLight(ActiveVisualEffect effect, EnemyVisual target, Node3D light)
    {
        if (effect.AttachmentBone is not { Length: > 0 } socketName) return null;
        if (target.NativeRig is { } nativeRig)
            return nativeRig.AttachNodeToSocket(socketName, light, System.Numerics.Vector3.Zero, default, "FacingLightMount");
        if (target.Rig is { } rig)
        {
            GltfRigLoader.AttachNodeToSocket(rig, socketName, light, System.Numerics.Vector3.Zero, default,
                out var attachmentRoot);
            return attachmentRoot;
        }
        if (target.NativeMesh is not { } nativeMesh || SecurityBotSkeletons is not { } skeletons) return null;

        var mesh = _level.PlacementMetadata.FirstOrDefault(actor => actor.Actor.Index == target.ActorExportRef)
            ?.SkeletalMesh ?? new PackageObjectReference(_level.Package, target.NativeMeshRef);
        if (mesh.Index < 0 && _level.Package.GetExport(target.NativeMeshRef) is not null)
            mesh = new(_level.Package, target.NativeMeshRef);
        if (!SkeletalMeshReader.TryGetRestSocketPosition(mesh, skeletons, socketName, out var position)) return null;

        light.Position = nativeMesh.Transform * ToGodot(position);
        target.ModelPivot.AddChild(light);
        return light;
    }

    public void OnFacingEmissionStopped(ActiveVisualEffect effect) => _facingEmission.Stop(effect);

    public void ClearFacingEffects() => _facingEmission.Clear();

    public void Update(float dt, Vector3 playerPos, bool playerNoclip, PhysicsDirectSpaceState3D spaceState, bool isHudHidden = false)
    {
        _facingEmission.Update(dt);
        var pNum = new System.Numerics.Vector3(playerPos.X, playerPos.Y, playerPos.Z);
        float time = (float)Time.GetTicksMsec() * 0.001f;

        foreach (var e in _enemies)
        {
            if (e.ActiveRootMotion is { } rm)
            {
                var (worldPos, worldYaw, _, completed) = rm.Advance(dt);
                e.Root.Position = ToGodot(worldPos);
                e.Root.Rotation = new Vector3(0f, worldYaw, 0f);
                e.Unit.Teleport(worldPos, worldYaw);
                if (completed && !rm.IsPoseActive)
                    e.ActiveRootMotion = null;
            }

            if (!e.Root.Visible)
            {
                AdvanceCameraBotGun(e, dt);
                if (e.ActiveSequence is { } hiddenSeq)
                {
                    if (e.NativeRig is { } hiddenNative)
                    {
                        hiddenNative.Active = true;
                        hiddenNative.Advance(dt);
                    }
                    bool hiddenPlaying = e.NativeRig?.IsPlaying == true || e.AnimPlayer?.IsPlaying() == true;
                    if (!hiddenSeq.Loop && !hiddenPlaying &&
                        (e.ActiveRootMotion is null || e.ActiveRootMotion.IsFinished))
                    {
                        e.ActiveSequence = null;
                        e.CutsceneOverrideClip = null;
                        if (!hiddenSeq.HoldFinalPose) e.ActiveRootMotion = null;
                        SequenceCompleted?.Invoke(hiddenSeq);
                    }
                }
                continue;
            }
            var u = e.Unit;
            if (u.IsDead)
            {
                AdvanceCameraBotGun(e, dt);
                if (e.RagdollPending)
                    TryStartCorpse(e);
                if (e.Corpse is { } corpse)
                {
                    corpse.ApplyPose();
                    e.HpLabel.GlobalPosition = corpse.SearchPosition + Vector3.Up * 0.22f;
                }
                else if (e.HasSkeletalAnimations)
                {
                    if (!e.DeathClipPlayed)
                    {
                        e.DeathClipPlayed = true;
                        bool playedDeath = false;
                        if (e.NativeRig is { } nr)
                        {
                            var death = NativeAnimationResolver.ResolveEnemyClip(nr.Rig.Clips, u.Archetype, EnemyAnimIntent.Death, e.PawnClassName);
                            playedDeath = nr.Play(death?.Name, loop: false, blendSeconds: 0.12f, forceRestart: true);
                        }
                        else
                        {
                            var deathClip = _rigLoader.Catalog.TryResolveEnemyVariantClip(u.Archetype, EnemyAnimIntent.Death, e.VariantSeed);
                            playedDeath = GltfRigLoader.PlayClip(e.AnimPlayer, deathClip?.Name, loop: false, blendSeconds: 0.12f, forceRestart: true);
                        }
                        if (!playedDeath)
                            e.ModelPivot.RotationDegrees = e.ModelPivot.RotationDegrees.MoveToward(new Vector3(88f, 0f, 0f), dt * 240f);
                    }
                    e.NativeRig?.Advance(dt);
                }
                else
                {
                    e.ModelPivot.RotationDegrees = e.ModelPivot.RotationDegrees.MoveToward(new Vector3(88f, 0f, 0f), dt * 240f);
                }
                e.ShockLight.LightEnergy = 0f;
                if (e.VisorLight is not null) e.VisorLight.LightEnergy = 0f;
                e.HpLabel.Visible = !isHudHidden && !u.IsPassiveScriptedAi && !u.LootCollected && playerPos.DistanceTo(e.SearchPosition) < 6f;
                if (e.HpLabel.Visible)
                {
                    e.HpLabel.Text = "[E] Search Body";
                    e.HpLabel.Modulate = new Color(1.0f, 0.90f, 0.55f);
                }
                continue;
            }

            if (e.CameraBot is { } bot)
            {
                UpdateCameraBot(e, bot, dt, spaceState);
                continue;
            }

            if (e.ActiveSequence is { } activeSeq)
            {
                if (e.NativeRig is { } seqNative)
                {
                    seqNative.Active = true;
                    seqNative.Advance(dt);
                }
                if (e.AnimPlayer is not null && !e.AnimPlayer.Active)
                    e.AnimPlayer.Active = true;
                bool activePlaying = e.NativeRig?.IsPlaying == true || e.AnimPlayer?.IsPlaying() == true;
                if (!activeSeq.Loop && !activePlaying &&
                    (e.ActiveRootMotion is null || e.ActiveRootMotion.IsFinished))
                {
                    bool holdPose = activeSeq.HoldFinalPose || e.PhysicsDisabled;
                    e.ActiveSequence = null;
                    e.CutsceneOverrideClip = null;
                    e.HoldCutscenePose = holdPose;
                    if (!holdPose) e.ActiveRootMotion = null;
                    SequenceCompleted?.Invoke(activeSeq);
                }
            }

            float dist = playerPos.DistanceTo(e.Root.Position);
            e.HpLabel.Visible = !isHudHidden && !u.IsPassiveScriptedAi && !u.ScriptedLock && e.CutsceneOverrideClip is null && !e.HoldCutscenePose && dist < 18f;
            bool shouldSkinAnimate = e.CutsceneOverrideClip is not null ||
                                     (!e.HoldCutscenePose && (dist < 28f || u.HasScriptedMoveGoal || (u.IsPassiveScriptedAi && dist < 85f)));
            if (e.NativeRig is not null)
                e.NativeRig.Active = shouldSkinAnimate;
            if (e.AnimPlayer is not null && e.AnimPlayer.Active != shouldSkinAnimate)
                e.AnimPlayer.Active = shouldSkinAnimate;
            if (e.CutsceneOverrideClip is null && !e.HoldCutscenePose && !u.HasScriptedMoveGoal && dist > 42f) continue;

            if (e.CutsceneOverrideClip is not null || e.HoldCutscenePose)
                continue;

            bool visible = !playerNoclip && dist < 20f;
            if (visible && dist > 3.5f)
            {
                var q = PhysicsRayQueryParameters3D.Create(
                    e.Root.GlobalPosition + new Vector3(0, 1.35f, 0),
                    playerPos + new Vector3(0, 1.25f, 0), ScriptedPropSurfaces.GameRayMask);
                q.Exclude = new Godot.Collections.Array<Rid> { e.HitBody.GetRid() };
                var hit = spaceState.IntersectRay(q);
                if (hit.Count > 0 && hit.TryGetValue("position", out var hp))
                {
                    if (hp.AsVector3().DistanceTo(playerPos + new Vector3(0, 1.25f, 0)) > 1.2f)
                        visible = false;
                }
            }

            var prevPos = e.Root.Position;
            bool followTerrain = u.Archetype == EnemyArchetype.Splicer && !u.HasScriptedMoveGoal;
            var step = u.Step(dt, pNum, visible, _navGraph);
            var nextPos = ToGodot(step.NewPosition);

            if (u.Archetype != EnemyArchetype.SecurityBot && !e.PhysicsDisabled)
            {
                e.GroundTimer -= dt;
                bool steering = followTerrain && !nextPos.IsEqualApprox(prevPos);
                if (steering || !e.Grounded || e.GroundTimer <= 0f)
                {
                    // Waypoint and player heights steer the AI. Use the last support height
                    // when looking for the tread under an ordinary locomotion step.
                    var probe = nextPos;
                    if (steering && e.Grounded) probe.Y = prevPos.Y;
                    var fq = PhysicsRayQueryParameters3D.Create(
                        probe + new Vector3(0f, 1.05f, 0f),
                        probe + new Vector3(0f, -3.6f, 0f), ScriptedPropSurfaces.GameRayMask);
                    fq.Exclude = _allHitRids;
                    var fhit = spaceState.IntersectRay(fq);
                    if (fhit.Count > 0 && fhit.TryGetValue("position", out var fpos))
                    {
                        float floorY = fpos.AsVector3().Y;
                        nextPos.Y = floorY;
                        u.SnapFloorY(floorY);
                        e.Grounded = true;
                    }
                    e.GroundTimer = 0.25f;
                }
            }

            e.Root.Position = nextPos;
            e.Root.Rotation = new Vector3(0f, step.NewYawRadians, 0f);
            if (e.RagdollBinding is not null && dt > 0f)
            {
                var displacement = nextPos - prevPos;
                e.LivingVelocity = new Vector3(displacement.X, 0f, displacement.Z) / dt;
            }
            bool moved = prevPos.DistanceSquaredTo(nextPos) > 0.0001f;

            if (e.AttackAnimTimer > 0f) e.AttackAnimTimer = MathF.Max(0f, e.AttackAnimTimer - dt);
            if (e.HitFlash > 0f) e.HitFlash = MathF.Max(0f, e.HitFlash - dt);

            if (step.PerformedAttack)
            {
                e.AttackAnimTimer = 0.72f;
                _audio.PlaySfx(u.Archetype is EnemyArchetype.Turret or EnemyArchetype.SecurityBot ? "pistol_shot" : "wrench_hit");
                _onPlayerDamaged(step.AttackDamage);
            }

            // Drive real BioShock skeletal animations (or procedural fallback for SecurityBot/uncooked rigs)
            if (e.HasSkeletalAnimations && e.CutsceneOverrideClip is null)
            {
                e.ShockLight.LightEnergy = u.IsShocked ? 3.2f + 2.5f * MathF.Sin(time * 42f) : 0f;
                EnemyAnimIntent intent = u.IsShocked ? EnemyAnimIntent.Shocked
                    : e.AttackAnimTimer > 0f ? EnemyAnimIntent.Attack
                    : e.HitFlash > 0f ? EnemyAnimIntent.Hit
                    : u.State == EnemyBehaviorState.Chase && moved ? EnemyAnimIntent.Chase
                    : moved ? EnemyAnimIntent.Walk
                    : EnemyAnimIntent.Idle;
                bool loop = intent is EnemyAnimIntent.Idle or EnemyAnimIntent.Walk or EnemyAnimIntent.Chase or EnemyAnimIntent.Shocked;
                if (e.NativeRig is { } nr)
                {
                    var clip = NativeAnimationResolver.ResolveEnemyClip(nr.Rig.Clips, u.Archetype, intent, e.PawnClassName)
                            ?? NativeAnimationResolver.ResolveEnemyClip(nr.Rig.Clips, u.Archetype, EnemyAnimIntent.Idle, e.PawnClassName);
                    nr.Play(clip?.Name, loop: loop, blendSeconds: 0.14f);
                    nr.Advance(dt);
                }
                else
                {
                    var clip = _rigLoader.Catalog.TryResolveEnemyVariantClip(u.Archetype, intent, e.VariantSeed)
                            ?? _rigLoader.Catalog.TryResolveEnemyVariantClip(u.Archetype, EnemyAnimIntent.Idle, e.VariantSeed);
                    GltfRigLoader.PlayClip(e.AnimPlayer, clip?.Name, loop: loop, blendSeconds: 0.14f);
                }
            }
            else if (!e.HasSkeletalAnimations)
            {
                e.AnimPhase += dt * (u.State == EnemyBehaviorState.Chase ? 8.5f : 3.5f);
                if (u.IsShocked)
                {
                    e.ShockLight.LightEnergy = 3.2f + 2.5f * MathF.Sin(time * 42f);
                    e.ModelPivot.RotationDegrees = new Vector3(
                        MathF.Sin(time * 55f) * 9f,
                        MathF.Cos(time * 48f) * 11f,
                        MathF.Sin(time * 63f) * 12f);
                }
                else
                {
                    e.ShockLight.LightEnergy = 0f;
                    float sway = u.Archetype == EnemyArchetype.Turret ? 0f : MathF.Sin(e.AnimPhase) * (u.State == EnemyBehaviorState.Chase ? 4.5f : 1.5f);
                    float hoverY = u.Archetype == EnemyArchetype.SecurityBot ? 1.15f + 0.16f * MathF.Sin(time * 3.2f) : 0f;
                    e.ModelPivot.Position = new Vector3(0f, hoverY, 0f);
                    e.ModelPivot.RotationDegrees = new Vector3(e.HitFlash > 0f ? -14f : 0f, 0f, sway);
                }
            }

            if (step.BecameAlert && u.Archetype == EnemyArchetype.Splicer)
                _audio.PlaySplicerVoice("alert");

            if (e.VisorLight is not null)
            {
                bool angry = u.State is EnemyBehaviorState.Chase or EnemyBehaviorState.Attack or EnemyBehaviorState.Alert;
                e.VisorLight.LightColor = angry ? new Color(1.0f, 0.14f, 0.10f) : new Color(1.0f, 0.72f, 0.20f);
                e.VisorLight.LightEnergy = angry ? 2.8f : 1.8f;
            }

            if (e.HpLabel.Visible)
                e.HpLabel.Text = FormatEnemyLabel(u);
        }
    }

    private void TryStartCorpse(EnemyVisual enemy)
    {
        enemy.RagdollPending = false;
        if (enemy.RagdollBinding is not { Rig: { } rig } binding) return;

        float easeOut = binding.DeadRagdollMotorsEaseOutTime.GetValueOrDefault();
        var oldModel = enemy.ModelPivot.GetChildren().OfType<Node3D>().ToArray();
        var nativeTransform = new Transform3D(new Basis(Vector3.Up, MathF.PI * 0.5f), Vector3.Zero);
        if (enemy.AnimationSkeleton is { } skeleton)
        {
            if (oldModel.FirstOrDefault() is { } model) nativeTransform.Origin = model.Position;
            enemy.Corpse = EnemyRagdoll.TryStart(enemy.Root, skeleton, rig, enemy.ModelPivot.GlobalTransform * nativeTransform,
                enemy.LivingVelocity, easeOut);
        }
        if (enemy.Corpse is null && binding.Mesh is { } mesh &&
            NativeRagdollSkin.TryCreate(rig.AnimationRig, mesh, _level, _matFactory) is { } skin)
        {
            nativeTransform.Origin = new Vector3(0f, -mesh.MinY, 0f);
            skin.Root.Transform = nativeTransform;
            enemy.ModelPivot.AddChild(skin.Root);
            enemy.Corpse = EnemyRagdoll.TryStart(enemy.Root, skin.Skeleton, rig, skin.Root.GlobalTransform,
                enemy.LivingVelocity, easeOut);
            if (enemy.Corpse is null) skin.Root.QueueFree();
            else foreach (var old in oldModel) old.Hide();
        }
        if (enemy.Corpse is null) return;

        enemy.DeathClipPlayed = true;
        enemy.ActiveRootMotion = null;
        if (enemy.NativeRig is { } nativeAnim) { nativeAnim.Pause(); nativeAnim.Active = false; }
        if (enemy.AnimPlayer is { } animation) animation.Active = false;
    }

    public bool TryHitEnemy(Rid hitRid, Vector3 hitPos, float baseDamage, bool isShock, bool isWrench)
    {
        EnemyVisual? target = _byHitRid.TryGetValue(hitRid, out var exact) ? exact : null;
        if (target is null)
        {
            float radius = isShock ? 1.6f : (isWrench ? 1.35f : 0.85f);
            target = _enemies
                .Where(e => !e.Unit.IsDead && (e.Root.GlobalPosition + new Vector3(0, 0.9f, 0)).DistanceTo(hitPos) <= radius)
                .OrderBy(e => e.Root.GlobalPosition.DistanceTo(hitPos))
                .FirstOrDefault();
        }
        if (target is null || target.Unit.IsDead) return false;

        var (applied, killed, bonus) = target.Unit.ApplyHit(
            baseDamage, isShock, isWrench,
            _playerState.WrenchShockMultiplier, _playerState.ElectroBoltStunSeconds);

        target.HitFlash = 0.30f;
        target.HpLabel.Text = FormatEnemyLabel(target.Unit);

        if (killed)
        {
            target.HitCollider.Disabled = true;
            target.RagdollPending = target.RagdollBinding is not null;
            if (target.Unit.Archetype == EnemyArchetype.Splicer)
                _audio.PlaySplicerVoice("death");
            else
                _audio.PlaySfx("electro_bolt");

            string bonusTag = bonus ? " — ONE-TWO PUNCH (4x)!" : "";
            _toast($"Defeated {target.Unit.Archetype} ({applied:F0} dmg{bonusTag}) — [E] to loot");
            EnemyDied?.Invoke(target.Label, target.ActorExportRef, target.PawnClassName, "Player");
        }
        else if (isShock)
        {
            if (target.Unit.Archetype == EnemyArchetype.Splicer)
                _audio.PlaySplicerVoice("shock");
            _toast($"SHOCKED {target.Unit.Archetype}! Hit with Wrench [1] for 4x damage!");
        }
        else
        {
            _toast($"Hit {target.Unit.Archetype} for {applied:F0} dmg ({target.Unit.Health:F0}/{target.Unit.MaxHealth:F0})");
        }
        return true;
    }

    public bool TryLootDeadBody(Vector3 camPos, Vector3 camForward)
    {
        var body = _enemies
            .Where(e => e.Unit.IsDead && !e.Unit.LootCollected &&
                        camPos.DistanceTo(e.SearchPosition) < 3.2f &&
                        camForward.Dot((e.SearchPosition - camPos).Normalized()) > 0.55f)
            .OrderBy(e => camPos.DistanceTo(e.SearchPosition))
            .FirstOrDefault();
        if (body is null) return false;

        body.Unit.LootCollected = true;
        body.HpLabel.Visible = false;
        string reward = body.Unit.Archetype == EnemyArchetype.BigDaddy
            ? _playerState.CollectPickup("AdamPickup") + " + " + _playerState.CollectPickup("AmmoPickup")
            : _playerState.CollectPickup("AmmoPickup") + " + " + _playerState.CollectPickup("DollarPickup");
        _audio.PlaySfx("pickup");
        _toast($"Looted {body.Unit.Archetype}: {reward}");
        return true;
    }

    public bool TryGetActiveEnemyPosition(string label, out Vector3 position)
    {
        foreach (var e in _enemies)
        {
            if (!e.Root.Visible || e.Unit.IsDead) continue;
            if (e.Label.Equals(label, StringComparison.OrdinalIgnoreCase) ||
                e.ActorName.Equals(label, StringComparison.OrdinalIgnoreCase))
            {
                position = e.Root.GlobalPosition + new Vector3(0f, 0.95f, 0f);
                return true;
            }
        }
        position = Vector3.Zero;
        return false;
    }

    public IReadOnlyList<NearbyEnemyInfo> CaptureNearbyEnemies(Vector3 origin, float radiusMeters = 12f, int maxCount = 5) =>
        _enemies.Select(enemy => new NearbyEnemyInfo(enemy.Label, enemy.PawnClassName, enemy.ActorExportRef,
                enemy.Unit.Archetype.ToString(), enemy.Unit.State.ToString(), enemy.Unit.Health, enemy.Unit.MaxHealth,
                origin.DistanceTo(enemy.Root.GlobalPosition), enemy.Unit.IsDead, enemy.Unit.IsShocked, enemy.Root.IsVisibleInTree()))
            .Where(enemy => enemy.DistanceMeters <= radiusMeters).OrderBy(enemy => enemy.DistanceMeters).Take(maxCount).ToArray();

    public RaycastColliderMetadata? TryResolveEnemyCollider(ulong colliderId)
    {
        var enemy = _enemies.Find(e => e.HitBody.GetInstanceId() == colliderId);
        return enemy is null ? null : new(enemy.Label, enemy.PawnClassName, enemy.ActorExportRef, null, 0);
    }

    public List<string> GetDefeatedIds() =>
        _enemies.Where(e => e.Unit.IsDead).Select(e => e.Unit.Id).ToList();

    public void RestoreDefeated(IEnumerable<string>? defeatedIds)
    {
        if (defeatedIds is null) return;
        foreach (string id in defeatedIds)
        {
            if (_byId.TryGetValue(id, out var vis))
            {
                vis.Unit.ForceDead();
                vis.HitCollider.Disabled = true;
                vis.DeathClipPlayed = true;
                vis.RagdollPending = vis.Corpse is null && vis.RagdollBinding?.Rig is not null;
                vis.LivingVelocity = Vector3.Zero;
                if (!vis.HasSkeletalAnimations && !vis.RagdollPending)
                    vis.ModelPivot.RotationDegrees = new Vector3(88f, 0f, 0f);
                vis.HpLabel.Visible = false;
            }
        }
    }

    private static string FormatEnemyLabel(EnemyAiUnit u)
    {
        if (u.IsDead) return "[E] Search Body";
        string tag = u.IsShocked ? $" [SHOCKED {u.ShockRemaining:F1}s]" : "";
        return $"{u.Archetype}  {u.Health:F0}/{u.MaxHealth:F0}{tag}";
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
