using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Builds the Godot rigs and scene nodes for setpieces.</summary>
internal sealed class SetpieceSceneBuilder(
    BsmLevelData level,
    GodotMaterialFactory materialFactory,
    Node3D runtimeRoot,
    IReadOnlyDictionary<int, ArrayMesh> staticMeshes,
    IReadOnlyDictionary<int, ArrayMesh> skeletalMeshes,
    RootMotionLibrary motionLibrary)
{
    private sealed record FallbackBuild(
        Node3D Root, AnimationPlayer? Player,
        NativeSetpieceAnimation? NativeAnimation, HavokSkeleton? NativeSkeleton, int AttachmentCount);

    public int BuildPlaced(Action<PlacedSkeletalInstance, SetpieceRigState> register)
    {
        int attachmentCount = 0;
        var aliveSourceClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in level.AliveVisualSpawnBindings)
        {
            if (!string.IsNullOrWhiteSpace(b.SourceClassName))
                aliveSourceClasses.Add(b.SourceClassName);
        }
        foreach (var b in level.SpawnedVisualSpawnBindings)
        {
            if (!string.IsNullOrWhiteSpace(b.SourceClassName))
                aliveSourceClasses.Add(b.SourceClassName);
        }

        foreach (var sk in level.PlacedSkeletalInstances)
        {
            if (sk.ClassName.Contains("DeadBody", StringComparison.OrdinalIgnoreCase))
                continue;

            string meshHint = sk.MeshReference is { } mr
                ? mr.Package.GetFullName(mr.Index)
                : level.Package.GetFullName(sk.SkeletalMeshRef);

            var basis = new Basis(ToGodot(sk.BasisX), ToGodot(sk.BasisY), ToGodot(sk.BasisZ));
            if (MathF.Abs(basis.Determinant()) < 1e-6f) basis = Basis.Identity;
            var spawnPos = ToGodot(sk.Position);

            Node3D setpieceRoot;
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

            SkeletalMeshData? levelSkelMesh = sk.SkeletalMeshRef > 0 ? level.SkeletalMeshes.GetValueOrDefault(sk.SkeletalMeshRef) : null;
            bool allowMeshless = sk.Attachments.Count > 0 || aliveSourceClasses.Contains(sk.ClassName);
            if (sk.MeshReference is { } nativeSource &&
                NativeRigPlayer.TryCreate(nativeSource, level, materialFactory, levelSkelMesh, sk.MaterialOverrideRefs,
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
                runtimeRoot.AddChild(wrapperRoot);

                int mountedAtt = 0;
                foreach (var att in sk.Attachments)
                {
                    ArrayMesh? attMesh = att.StaticMeshRef > 0 && staticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                        ? sm
                        : (att.SkeletalMeshRef > 0 && skeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
                    if (attMesh is null) continue;
                    if (createdNative.AttachMeshToSocket(
                            att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset,
                            $"SetpieceAtt_{att.SocketName}", attachmentLabel: att.Label,
                            shouldCollide: att.ShouldCollide) is not null)
                    {
                        mountedAtt++;
                        attachmentCount++;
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
                if (!motionLibrary.TryGetInitialConstantPose(meshHint, firstStepClip, out nativeSkeleton))
                    motionLibrary.TryGetSkeleton(meshHint, out nativeSkeleton);
            }
            else
            {
                var fallback = BuildFallback(sk, meshHint, new Transform3D(basis, spawnPos),
                    aliveSourceClasses.Contains(sk.ClassName), firstStepClip, startingPose, nativeVisualOffset);
                if (fallback is null) continue;
                setpieceRoot = fallback.Root;
                animPlayer = fallback.Player;
                nativeAnimation = fallback.NativeAnimation;
                nativeSkeleton = fallback.NativeSkeleton;
                attachmentCount += fallback.AttachmentCount;
            }

            if (sk.SpecialLitChannel != 0)
            {
                GodotLevelBuilder.ApplyVisualLayersRecursive(
                    setpieceRoot,
                    Ue2PbrMaterialRules.ComputeSpecialLitActorLayers(sk.SpecialLitChannel));
            }

            string label = sk.Label ?? sk.ActorName;
            float baseYaw = MathF.Atan2(-basis.Column0.X, -basis.Column0.Z);
            var state = new SetpieceRigState(
                sk.ActorExportRef, label, sk.ClassName, meshHint, setpieceRoot, animPlayer,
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
            register(sk, state);
        }

        return attachmentCount;
    }

    private FallbackBuild? BuildFallback(
        PlacedSkeletalInstance sk, string meshHint, Transform3D transform,
        bool isAliveSource, string? firstStepClip, string? startingPose, Vector3 nativeVisualOffset)
    {
        var basis = transform.Basis;
        var spawnPos = transform.Origin;
        AnimationPlayer? animPlayer = null;
        NativeSetpieceAnimation? nativeAnimation = null;
        int attachmentCount = 0;

        ArrayMesh? nativeSkelMesh = sk.SkeletalMeshRef > 0 && skeletalMeshes.TryGetValue(sk.SkeletalMeshRef, out var nsm)
            ? nsm
            : null;
        bool needsNativeSetpiece = nativeSkelMesh is not null ||
                                   sk.Attachments.Count > 0 ||
                                   isAliveSource ||
                                   !string.IsNullOrWhiteSpace(sk.AttachTag) ||
                                   sk.ScriptedSequenceSteps.Count > 0;
        if (!needsNativeSetpiece) return null;

        var nativeRoot = new Node3D
        {
            Name = $"Setpiece_{sk.Label ?? sk.ActorName}",
            Transform = new Transform3D(basis, spawnPos),
            Visible = sk.Visible
        };
        runtimeRoot.AddChild(nativeRoot);
        if (!motionLibrary.TryGetInitialConstantPose(meshHint, firstStepClip, out var resolvedSkeleton))
            motionLibrary.TryGetSkeleton(meshHint, out resolvedSkeleton);

        int mountedNativeAtt = 0;
        var visualOffset = nativeVisualOffset;
        foreach (var att in sk.Attachments)
        {
            ArrayMesh? attMesh = att.StaticMeshRef > 0 && staticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                ? sm
                : (att.SkeletalMeshRef > 0 && skeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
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
            attachmentCount++;
        }

        var nativeClipSource = startingPose is not null && sk.Attachments.Count == 0 ? sk.MeshReference : null;
        if (nativeClipSource is { } source && startingPose is { } parkedClip &&
            NativeSetpieceAnimation.TryCreate(source, parkedClip, level, materialFactory) is { } animated)
        {
            nativeAnimation = animated;
            animPlayer = animated.Player;
            animated.Root.Position = visualOffset;
            nativeRoot.AddChild(animated.Root);
            SetpieceRigState.ParkPose(animated.Player, parkedClip);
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

        return new FallbackBuild(nativeRoot, animPlayer, nativeAnimation, resolvedSkeleton, attachmentCount);
    }

    public SetpieceRigState? TrySpawnNative(
        string label, string actorClassName, string classLeaf, Vector3 pos, float yaw,
        Func<string, Node3D, int> registerNode, Action<SetpieceRigState, string?[]> registerSetpiece)
    {
        string normalized = classLeaf.Replace("_", "");
        foreach (var export in level.Package.Exports)
        {
            if (!level.Package.GetClassName(export).Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                continue;
            string outerName = export.Outer != 0 ? level.Package.GetFullName(export.Outer) : "";
            string meshName = export.Name;
            if (!meshName.Equals(classLeaf, StringComparison.OrdinalIgnoreCase) &&
                !outerName.Equals(classLeaf, StringComparison.OrdinalIgnoreCase) &&
                !meshName.Replace("_", "").Equals(normalized, StringComparison.OrdinalIgnoreCase) &&
                !outerName.Replace("_", "").Equals(normalized, StringComparison.OrdinalIgnoreCase))
                continue;

            var source = new PackageObjectReference(level.Package, export.Index);
            var levelMesh = level.SkeletalMeshes.GetValueOrDefault(export.Index);
            if (NativeRigPlayer.TryCreate(source, level, materialFactory, levelMesh,
                    allowMeshless: false, castShadows: true, resolveRagdollPair: true, name: $"DynamicNative_{label}") is not { } nativeRig)
                continue;

            nativeRig.Root.Position = pos;
            nativeRig.Root.Rotation = new Vector3(0f, yaw, 0f);
            runtimeRoot.AddChild(nativeRig.Root);
            if (NativeAnimationResolver.ResolveInitialSetpieceClip(nativeRig.Rig.Clips, null, null, isAmbient: false) is { } initClip)
                nativeRig.Park(initClip.Name, 0.0, allowPartial: false);

            int dynRef = registerNode(label, nativeRig.Root);
            var state = new SetpieceRigState(
                dynRef, label, classLeaf, level.Package.GetFullName(export.Index), nativeRig.Root, null,
                nativeRig.Root.Basis, yaw, isChildAttachment: false, isAmbientLoop: false)
            {
                NativeRig = nativeRig,
                NativeClipSource = source
            };
            registerSetpiece(state, [label, classLeaf, actorClassName]);
            return state;
        }
        return null;
    }

    public void TryEnableNativeClip(SetpieceRigState setpiece, string requestedClip)
    {
        if (setpiece.NativeAnimation is { } existing)
        {
            existing.TryAddClip(requestedClip);
            return;
        }

        if (setpiece.NativeClipSource is not { } source ||
            NativeSetpieceAnimation.TryCreate(source, requestedClip, level, materialFactory) is not { } native)
            return;

        setpiece.Player?.Pause();
        if (setpiece.Root.GetNodeOrNull<MeshInstance3D>("NativeMesh") is { } staticMesh)
            staticMesh.Visible = false;
        native.Root.Position = setpiece.NativeVisualOffset;
        setpiece.Root.AddChild(native.Root);
        setpiece.NativeAnimation = native;
        setpiece.Player = native.Player;
    }

    internal static Transform3D ComposeNativeBoneTransform(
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

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
