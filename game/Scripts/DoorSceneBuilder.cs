using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Builds a placed door's Godot scene from its authored mesh and animation data.</summary>
internal sealed class DoorSceneBuilder(
    BsmLevelData level,
    GltfRigLoader rigLoader,
    GodotMaterialFactory materialFactory,
    IReadOnlyDictionary<int, ArrayMesh> staticMeshes,
    IReadOnlyDictionary<int, ArrayMesh> skeletalMeshes)
{
    internal sealed record RigBuild(
        Vector3 BoxCenter, Vector3 BoxSize, Vector3 SlideOffset,
        List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)> SplitLeaves,
        NativeRigPlayer? NativeRig, AnimationPlayer? AnimationPlayer,
        string? OpenClipName, string? CloseClipName, int AttachmentCount);

    public RigBuild? TryBuildRig(LevelDoor d, Node3D panel, bool isLoadRoomDoor)
    {
        SkeletalMeshData? doorLevelMesh = d.SkeletalMeshRef > 0 ? level.SkeletalMeshes.GetValueOrDefault(d.SkeletalMeshRef) : null;
        var nativeRig = d.MeshReference is { } doorMeshSource
            ? NativeRigPlayer.TryCreate(doorMeshSource, level, materialFactory, doorLevelMesh, d.MaterialOverrideRefs,
                allowMeshless: !isLoadRoomDoor && d.Attachments.Count > 0, castShadows: true, resolveRagdollPair: true,
                name: $"NativeDoor_{d.Label}")
            : null;
        if (nativeRig is not null)
            return BuildNativeRig(d, panel, nativeRig, isLoadRoomDoor);
        if (isLoadRoomDoor) return null;

        string? meshHint = doorLevelMesh is not null ? doorLevelMesh.Name :
            (d.StaticMeshRef > 0 && level.StaticMeshes.TryGetValue(d.StaticMeshRef, out var mesh) ? mesh.Name : d.ClassName);
        var openClip = rigLoader.Catalog.TryResolveDoorClip(d.OpenAnimationName, meshHint);
        var closeClip = rigLoader.Catalog.TryResolveDoorClip(d.CloseAnimationName, meshHint);
        var fallbackGlbPath = openClip is null ? FindDoorGlbPath(meshHint, d.ClassName) : null;
        var gltfRig = openClip is not null
            ? rigLoader.InstantiateForClip(openClip, level, materialFactory, normalizeMeters: true, applySdkFlip: true)
            : fallbackGlbPath is not null
                ? rigLoader.InstantiateGlb(fallbackGlbPath, level, materialFactory, normalizeMeters: true, applySdkFlip: true)
                : null;
        return gltfRig is null ? null : BuildGltfRig(d, panel, gltfRig, openClip, closeClip);
    }

    private RigBuild BuildNativeRig(LevelDoor d, Node3D panel, NativeRigPlayer createdDoor, bool isLoadRoomDoor)
    {
        var splitLeaves = new List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)>();
        Aabb? leafBounds = null;
        var mountedLeafNodes = new List<(string Socket, Node3D Holder)>();

        // Load-room attachments are collision proxies for the skinned door and lever.
        foreach (var att in isLoadRoomDoor ? Array.Empty<ActorAttachment>() : d.Attachments)
        {
            if (FindAttachmentMesh(att) is not { } attMesh) continue;

            var holder = createdDoor.AttachMeshToSocket(
                att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset, $"DoorLeaf_{att.SocketName}");
            if (holder is not null)
            {
                mountedLeafNodes.Add((att.SocketName, holder));
                var bounds = attMesh.GetAabb();
                leafBounds = leafBounds?.Merge(bounds) ?? bounds;
            }
        }

        // Hide skeleton-only dummy bars (e.g. Med_DoorAnim 2cm rod) when real door leaves are mounted
        if (mountedLeafNodes.Count > 0 && createdDoor.Mesh?.Mesh is { } doorRigMesh)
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
            createdDoor.Park(nativeOpen.Name, 0.0, allowPartial: false);
        }
        else if (mountedLeafNodes.Count >= 2)
        {
            foreach (var (socket, holder) in mountedLeafNodes)
            {
                float sign = socket.Contains("Right", StringComparison.OrdinalIgnoreCase) ? -1f : 1f;
                splitLeaves.Add((holder, holder.Position, new Vector3(0f, 0f, sign * 0.95f)));
            }
        }

        var (center, size, offset) = GetRigGeometry(d, createdDoor.MinY, createdDoor.MaxY, leafBounds, mountedLeafNodes.Count);
        return new RigBuild(center, size, offset, splitLeaves, createdDoor, null,
            nativeOpen?.Name, nativeOpen is not null ? nativeClose?.Name : null, mountedLeafNodes.Count);
    }

    private RigBuild BuildGltfRig(
        LevelDoor d, Node3D panel, GltfRigLoader.RigInstance doorRig, AnimationClip? openClip, AnimationClip? closeClip)
    {
        AnimationPlayer? doorAnimPlayer = null;
        string? openClipName = null;
        string? closeClipName = null;
        var splitLeaves = new List<(Node3D Node, Vector3 ClosedPos, Vector3 SlideDelta)>();
        var preExistingMeshes = new List<MeshInstance3D>();
        CollectMeshes(doorRig.Root, preExistingMeshes);

        Aabb? leafBounds = null;
        var mountedLeafNodes = new List<(string Socket, Node3D Holder)>();

        foreach (var att in d.Attachments)
        {
            if (FindAttachmentMesh(att) is not { } attMesh) continue;

            var holder = GltfRigLoader.AttachMeshToSocket(
                doorRig, att.SocketName, attMesh, att.LocationOffsetMeters, att.RotationOffset, $"DoorLeaf_{att.SocketName}");
            if (holder is not null)
            {
                mountedLeafNodes.Add((att.SocketName, holder));
                var bounds = attMesh.GetAabb();
                leafBounds = leafBounds?.Merge(bounds) ?? bounds;
            }
        }

        // Hide skeleton-only dummy bars (e.g. Med_DoorAnim 2cm rod) when real door leaves are mounted
        if (mountedLeafNodes.Count > 0)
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


        var (center, size, offset) = GetRigGeometry(d, doorRig.MinY, doorRig.MaxY, leafBounds, mountedLeafNodes.Count);
        return new RigBuild(center, size, offset, splitLeaves, null, doorAnimPlayer,
            openClipName, closeClipName, mountedLeafNodes.Count);
    }

    private static (Vector3 Center, Vector3 Size, Vector3 SlideOffset) GetRigGeometry(
        LevelDoor door, float minY, float maxY, Aabb? leafBounds, int attachmentCount)
    {
        float width = door.BoundsSizeMeters is { } b ? Math.Clamp(b.X, 0.24f, 6.5f) : 0.28f;
        float height = door.BoundsSizeMeters is { } b2 ? Math.Clamp(b2.Y, 1.8f, 5.0f) : door.HeightMeters;
        float depth = door.BoundsSizeMeters is { } b3 ? Math.Clamp(b3.Z, 0.24f, 6.5f) : door.WidthMeters;
        float centerY = (minY + maxY) * 0.5f;
        if (leafBounds is { } bounds)
        {
            height = MathF.Max(height, Math.Clamp(bounds.Size.Y, 1.8f, 5.0f));
            depth = MathF.Max(depth, Math.Clamp(bounds.Size.Z * (attachmentCount >= 2 ? 1.85f : 1f), 1.4f, 6.0f));
            if (MathF.Abs(centerY) < 0.05f)
                centerY = bounds.GetCenter().Y;
        }
        var boxSize = new Vector3(width, height, depth);
        var slideOffset = IsVerticalGate(door.ClassName)
            ? new Vector3(0f, Math.Clamp(boxSize.Y * 0.92f, 2.0f, 3.8f), 0f)
            : new Vector3(0f, 0f, Math.Clamp(MathF.Max(boxSize.X, boxSize.Z) * 0.90f, 1.4f, 4.0f));
        return (new Vector3(0f, centerY, 0f), boxSize, slideOffset);
    }

    private static bool IsVerticalGate(string className) =>
        className.Contains("Bulkhead", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Gate", StringComparison.OrdinalIgnoreCase) ||
        className.Contains("Elevator", StringComparison.OrdinalIgnoreCase);

    private ArrayMesh? FindAttachmentMesh(ActorAttachment attachment) =>
        attachment.StaticMeshRef > 0 && staticMeshes.TryGetValue(attachment.StaticMeshRef, out var staticMesh)
            ? staticMesh
            : (attachment.SkeletalMeshRef > 0 ? skeletalMeshes.GetValueOrDefault(attachment.SkeletalMeshRef) : null);

    private string? FindDoorGlbPath(string? meshHint, string className)
    {
        string doorsDir = Path.Combine(rigLoader.CacheRoot, "Doors");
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
}
