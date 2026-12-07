using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Builds the Godot rigs and scene nodes for setpieces.</summary>
internal sealed class SetpieceSceneBuilder(
    BsmLevelData level,
    GltfRigLoader rigLoader,
    GodotMaterialFactory materialFactory,
    Node3D runtimeRoot,
    IReadOnlyDictionary<int, ArrayMesh> staticMeshes,
    IReadOnlyDictionary<int, ArrayMesh> skeletalMeshes,
    RootMotionLibrary motionLibrary)
{
    internal sealed record FallbackBuild(
        Node3D Root, GltfRigLoader.RigInstance? Rig, AnimationPlayer? Player,
        NativeSetpieceAnimation? NativeAnimation, HavokSkeleton? NativeSkeleton, int AttachmentCount);

    public FallbackBuild? BuildFallback(
        PlacedSkeletalInstance sk, string meshHint, Transform3D transform, bool isHumanoidRig,
        bool isAliveSource, bool isAmbient, string? firstStepClip, string? startingPose, Vector3 nativeVisualOffset)
    {
        var basis = transform.Basis;
        var spawnPos = transform.Origin;
        Node3D setpieceRoot;
        GltfRigLoader.RigInstance? rig = null;
        AnimationPlayer? animPlayer = null;
        NativeSetpieceAnimation? nativeAnimation = null;
        HavokSkeleton? nativeSkeleton = null;
        int attachmentCount = 0;

        string? glbRel = rigLoader.Catalog.TryResolveGlbPathForMesh(meshHint);
        if (!string.IsNullOrWhiteSpace(glbRel))
        {
            string fullPath = Path.Combine(rigLoader.CacheRoot, glbRel.Replace('/', Path.DirectorySeparatorChar));
            rig = rigLoader.InstantiateGlb(fullPath, level, materialFactory, normalizeMeters: true, applySdkFlip: true);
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
            runtimeRoot.AddChild(rig.Root);

            foreach (var att in sk.Attachments)
            {
                ArrayMesh? attMesh = att.StaticMeshRef > 0 && staticMeshes.TryGetValue(att.StaticMeshRef, out var sm)
                    ? sm
                    : (att.SkeletalMeshRef > 0 && skeletalMeshes.TryGetValue(att.SkeletalMeshRef, out var skm) ? skm : null);
                if (attMesh is null) continue;
                if (GltfRigLoader.AttachMeshToSocket(
                        rig, att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset, $"SetpieceAtt_{att.SocketName}") is not null)
                {
                    attachmentCount++;
                }
            }

            var cachedStartingPose = rig.Player is { } cachedPlayer && startingPose is not null
                ? GltfRigLoader.ResolveAnimName(cachedPlayer, startingPose, allowPartial: false)
                : null;
            if (cachedStartingPose is null && legacyNativeClipSource is { } source && startingPose is { } parkedClip &&
                NativeSetpieceAnimation.TryCreate(source, parkedClip, level, materialFactory) is { } animated)
            {
                nativeAnimation = animated;
                animPlayer = animated.Player;
                rig.ModelRoot.Visible = false;
                animated.Root.Position = nativeVisualOffset;
                rig.Root.AddChild(animated.Root);
                SetpieceRigState.ParkPose(animated.Player, parkedClip);
            }
            else if (rig.Player is { } player)
            {
                animPlayer = player;
                string? resolved = cachedStartingPose ?? rigLoader.ResolveInitialAnimation(rig, meshHint, firstStepClip);
                if (resolved is not null && isAmbient && sk.Visible && cachedStartingPose is null)
                    GltfRigLoader.PlayClip(player, resolved, loop: true, blendSeconds: 0f);
                else if (resolved is not null)
                    SetpieceRigState.ParkPose(player, resolved);
            }

            setpieceRoot = rig.Root;
        }
        else
        {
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

            if (legacyNativeClipSource is { } source && startingPose is { } parkedClip &&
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

            setpieceRoot = nativeRoot;
            nativeSkeleton = resolvedSkeleton;
        }

        return new FallbackBuild(setpieceRoot, rig, animPlayer, nativeAnimation, nativeSkeleton, attachmentCount);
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
