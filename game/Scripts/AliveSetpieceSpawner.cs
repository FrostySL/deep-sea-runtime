using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Builds and attaches the visual actors spawned by a setpiece's Alive and Spawned effects.</summary>
internal sealed class AliveSetpieceSpawner(
    BsmLevelData level,
    GltfRigLoader rigLoader,
    GodotMaterialFactory materialFactory,
    RootMotionLibrary motionLibrary,
    LocalizationReader localization,
    PackageEmitterPlayer packageEmitters,
    IReadOnlyDictionary<int, ArrayMesh> staticMeshes,
    IReadOnlyDictionary<int, ArrayMesh> skeletalMeshes,
    IReadOnlyDictionary<int, ConcavePolygonShape3D> staticShapes,
    Dictionary<ulong, RaycastColliderMetadata> dynamicColliderMetadata,
    List<PickupState> interactables,
    Func<int> allocateDynamicRef,
    Func<string, string, Node3D, int> registerNode,
    Action<SetpieceRigState, string?[]> registerSetpiece,
    Action<SetpieceRigState, AliveVisualSpawnBinding, string> attachSpawnedLight,
    Action<Node, bool> setCollisionShapesDisabled)
{
    private Dictionary<string, List<AliveVisualSpawnBinding>>? _bindingsBySource;
    private int _spawnCount;

    public int SpawnCount => _spawnCount;

    public int Build(IReadOnlyList<SetpieceRigState> placedSetpieces)
    {
        if (level.AliveVisualSpawnBindings.Count == 0 && level.SpawnedVisualSpawnBindings.Count == 0)
            return 0;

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
        AddBindingGroup(level.AliveVisualSpawnBindings);
        AddBindingGroup(level.SpawnedVisualSpawnBindings);
        _bindingsBySource = bindingsBySource;

        // Snapshot initially placed setpieces so recursive Alive/Spawned bindings resolve cleanly.
        var initialSetpieces = placedSetpieces.ToArray();
        foreach (var sp in initialSetpieces)
        {
            AttachAliveSpawnsRecursive(sp, bindingsBySource, depth: 0);
            if (!sp.Root.Visible)
                setCollisionShapesDisabled(sp.Root, true);
        }
        return _spawnCount;
    }

    public void AttachForDynamic(SetpieceRigState state)
    {
        if (_bindingsBySource is not null)
            AttachAliveSpawnsRecursive(state, _bindingsBySource, depth: 0);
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
                : (binding.SkeletalMeshRef > 0 && level.SkeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var skm)
                    ? skm.Name
                    : binding.EffectClassName);

            if (binding.IsSpawnedLight)
            {
                attachSpawnedLight(parent, binding, label);
                _spawnCount++;
                if (binding.SkeletalMeshRef == 0 && binding.StaticMeshRef == 0)
                    continue;
            }

            if (binding.SkeletalMeshRef == 0 && binding.StaticMeshRef == 0 && parent.Root.Visible)
            {
                string fxClassLeaf = binding.EffectClassName[(binding.EffectClassName.LastIndexOf('.') + 1)..];
                if ((level.EffectEmitters.TryGetValue(binding.EffectClassName, out var emTemplate) ||
                     level.EffectEmitters.TryGetValue(fxClassLeaf, out emTemplate)) &&
                    emTemplate.SubEmitters.Count > 0)
                {
                    var fxAnchor = new Node3D { Name = $"AliveFx_{label}" };
                    AttachAliveChildNode(parent, binding, fxAnchor, $"AliveFx_{label}", label);
                    Vector3 worldPos = fxAnchor.IsInsideTree() ? fxAnchor.GlobalPosition : parent.Root.GlobalPosition;
                    packageEmitters.SpawnEffectEmitter(
                        binding.EffectClassName, emTemplate, worldPos, fxAnchor, binding.AttachToSource, allocateDynamicRef());
                    _spawnCount++;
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
                (binding.SkeletalMeshRef > 0 && level.SkeletalMeshes.ContainsKey(binding.SkeletalMeshRef)
                    ? new PackageObjectReference(level.Package, binding.SkeletalMeshRef)
                    : null);
            if (!isCollisionOnly && skeletalSource is { } aliveSource &&
                NativeRigPlayer.TryCreate(aliveSource, level, materialFactory,
                    binding.SkeletalMeshRef > 0 ? level.SkeletalMeshes.GetValueOrDefault(binding.SkeletalMeshRef) : null,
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

                int dynRef = registerNode(label, binding.EffectClassName, childNative.Root);

                motionLibrary.TryGetSkeleton(meshHint, out var aliveNativeSkeleton);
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
                registerSetpiece(childState, [label, binding.SpawnedLabel, binding.EffectClassName]);
                _spawnCount++;

                AttachAliveSpawnsRecursive(childState, bindingsBySource, depth + 1);
                childNative.SyncBoneAttachments();
                parent.NativeRig?.SyncBoneAttachments();
                continue;
            }

            string? glbRel = rigLoader.Catalog.TryResolveGlbPathForMesh(meshHint)
                          ?? rigLoader.Catalog.TryResolveGlbPathForMesh(binding.EffectClassName);

            if (!string.IsNullOrWhiteSpace(glbRel))
            {
                string fullPath = Path.Combine(rigLoader.CacheRoot, glbRel.Replace('/', Path.DirectorySeparatorChar));
                var childRig = rigLoader.InstantiateGlb(fullPath, level, materialFactory, normalizeMeters: true, applySdkFlip: true);
                if (childRig is null) continue;

                childRig.Root.Name = $"AliveRig_{label}";
                string? defaultClip = attachedRigPose ?? rigLoader.Catalog.TryResolveActorClip(meshHint, null)?.Name
                                   ?? (childRig.ClipNames.Count > 0 ? childRig.ClipNames[0] : null);
                if (childRig.Player is not null && !string.IsNullOrEmpty(defaultClip) &&
                    GltfRigLoader.ResolveAnimName(childRig.Player, defaultClip,
                        allowPartial: attachedRigPose is null) is { } resolved)
                {
                    SetpieceRigState.ParkPose(childRig.Player, resolved);
                }

                AttachAliveChildNode(parent, binding, childRig.Root, $"Alive_{label}", label);

                int dynRef = registerNode(label, binding.EffectClassName, childRig.Root);

                var childState = new SetpieceRigState(
                    dynRef, label, binding.EffectClassName, meshHint, childRig.Root, childRig, childRig.Player,
                    Basis.Identity, 0f, isChildAttachment: true, isAmbientLoop: false)
                {
                    StartingPoseAnimation = attachedRigPose
                };
                registerSetpiece(childState, [label, binding.SpawnedLabel, binding.EffectClassName]);
                _spawnCount++;

                AttachAliveSpawnsRecursive(childState, bindingsBySource, depth + 1);
                continue;
            }

            ArrayMesh? nativeSkeletalFallback = binding.SkeletalMeshRef > 0 && skeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var skFallback)
                ? skFallback
                : null;
            // Skeletal actors inherit Actor's default Cube256Diameter StaticMesh; prefer SkeletalMeshRef whenever present.
            ArrayMesh? fallbackMesh = !isCollisionOnly
                ? (nativeSkeletalFallback
                    ?? (binding.StaticMeshRef > 0 && staticMeshes.TryGetValue(binding.StaticMeshRef, out var sm) ? sm : null))
                : null;
            ConcavePolygonShape3D? colShape = nativeSkeletalFallback is null && binding.StaticMeshRef > 0 && staticShapes.TryGetValue(binding.StaticMeshRef, out var cs)
                ? cs
                : null;
            if (fallbackMesh is null && colShape is null && !bindingsBySource.ContainsKey(binding.EffectClassName))
                continue;

            bool isInteractive = IsInteractiveSpawnBinding(binding, label);
            var holder = new Node3D { Name = $"AliveProp_{label}" };
            NativeSetpieceAnimation? childAnimation = null;
            MeshInstance3D? spawnedStaticMeshInstance = null;
            if (!isCollisionOnly && attachedRigPose is { } parkedClip &&
                binding.SkeletalMeshReference is { } source && level.SkeletalMeshes.TryGetValue(binding.SkeletalMeshRef, out var levelMesh))
            {
                childAnimation = NativeSetpieceAnimation.TryCreate(source, parkedClip, level, materialFactory, levelMesh);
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
                SetpieceRigState.ParkPose(childAnimation.Player, attachedRigPose);
            int propRef = registerNode(label, binding.EffectClassName, holder);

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
                dynamicColliderMetadata.TryAdd(body.GetInstanceId(),
                    new(label, binding.EffectClassName, propRef, meshHint, spawnMatRef, binding.StaticMeshRef));
            }

            if (isInteractive && !interactables.Any(p => p.Data.Label.Equals(label, StringComparison.OrdinalIgnoreCase)))
            {
                var interactableData = new LevelInteractable(
                    propRef, label, binding.EffectClassName, label, InteractableKind.Switch,
                    System.Numerics.Vector3.Zero, 0f)
                {
                    FriendlyName = localization.ResolveDisplayName(label),
                    UseVerbText = "Activate"
                };
                interactables.Add(new PickupState(interactableData, holder, hasOriginalMesh: true, isShockable: false)
                {
                    IsOneShotSwitch = true,
                    Aim = PickupAim.ForStaticMesh(InteractableKind.Switch, spawnedStaticMeshInstance)
                });
            }

            motionLibrary.TryGetSkeleton(meshHint, out var childNativeSkeleton);
            if (childNativeSkeleton is null)
                motionLibrary.TryGetSkeleton(binding.EffectClassName, out childNativeSkeleton);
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
            registerSetpiece(fallbackChildState, [label, binding.SpawnedLabel, binding.EffectClassName]);
            _spawnCount++;

            AttachAliveSpawnsRecursive(fallbackChildState, bindingsBySource, depth + 1);
            parent.NativeRig?.SyncBoneAttachments();
        }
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
                mi.SetSurfaceOverrideMaterial(i, materialFactory.GetOrCreate(matRef, level));
        }
    }

    internal static void AttachAliveChildNode(SetpieceRigState parent, AliveVisualSpawnBinding binding, Node3D childNode,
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
            native.TryAttachToBone(bone, childNode, SetpieceSceneBuilder.ComposeNativeBoneTransform(null, null, binding.LocationOffsetMeters, binding.RotationOffset)))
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

        childNode.Transform = SetpieceSceneBuilder.ComposeNativeBoneTransform(
            binding.AttachToSource ? parent.NativeSkeleton : null,
            binding.AttachmentBone,
            binding.LocationOffsetMeters,
            binding.RotationOffset);
        parent.Root.AddChild(childNode);
    }
}
