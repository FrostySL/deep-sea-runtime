using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Loads animated GLB rigs from the animation cache and binds the map's PBR materials
/// or DDS textures stored alongside the rig.
/// </summary>
public sealed class GltfRigLoader
{
    public sealed record RigInstance(
        Node3D Root,
        Node3D ModelRoot,
        AnimationPlayer? Player,
        Skeleton3D? Skeleton,
        IReadOnlyList<string> ClipNames,
        float MinY,
        float MaxY,
        float AppliedScale,
        bool AppliedSdkFlip = true);

    public static string DefaultCacheRoot => Path.Combine(GamePaths.CacheRoot, "animations");

    private readonly string _cacheRoot;
    private readonly Dictionary<string, PackedScene?> _sceneCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Material?> _ddsMaterialCache = new(StringComparer.OrdinalIgnoreCase);

    public AnimationCatalog Catalog { get; }
    public string CacheRoot => _cacheRoot;

    public void ClearCaches()
    {
        foreach (var p in _sceneCache.Values) p?.Dispose();
        _sceneCache.Clear();
        foreach (var m in _ddsMaterialCache.Values) m?.Dispose();
        _ddsMaterialCache.Clear();
    }

    public GltfRigLoader(string? cacheRoot = null)
    {
        _cacheRoot = cacheRoot ?? DefaultCacheRoot;
        string manifestPath = Path.Combine(_cacheRoot, "manifest.json");
        Catalog = AnimationCatalog.Load(manifestPath);
    }

    public RigInstance? InstantiateForClip(
        AnimationClip clip,
        BsmLevelData? level = null,
        GodotMaterialFactory? matFactory = null,
        bool normalizeMeters = true,
        bool applySdkFlip = true)
    {
        string fullPath = Path.Combine(_cacheRoot, clip.GlbRelativePath.Replace('/', Path.DirectorySeparatorChar));
        return InstantiateGlb(fullPath, level, matFactory, normalizeMeters, applySdkFlip);
    }

    public RigInstance? InstantiateGlb(
        string fullPath,
        BsmLevelData? level = null,
        GodotMaterialFactory? matFactory = null,
        bool normalizeMeters = true,
        bool applySdkFlip = true)
    {
        if (!File.Exists(fullPath)) return null;

        if (!_sceneCache.TryGetValue(fullPath, out var packed))
        {
            packed = LoadGlbAsPackedScene(fullPath);
            _sceneCache[fullPath] = packed;
        }
        if (packed is null) return null;

        if (packed.Instantiate() is not Node3D sceneRoot)
            return null;

        var wrapper = new Node3D { Name = Path.GetFileNameWithoutExtension(fullPath) };
        var rawAabb = ComputeBounds(sceneRoot);
        float rawMaxDim = MathF.Max(rawAabb.Size.X, MathF.Max(rawAabb.Size.Y, rawAabb.Size.Z));
        float scale = 1.0f;
        if (normalizeMeters && rawMaxDim > 10.0f)
            scale = 0.01f;

        if (applySdkFlip)
            sceneRoot.Basis = new Basis(new Vector3(-scale, 0, 0), new Vector3(0, scale, 0), new Vector3(0, 0, -scale));
        else
            sceneRoot.Scale = new Vector3(scale, scale, scale);

        BindMaterialsRecursive(sceneRoot, Path.GetDirectoryName(fullPath) ?? "", level, matFactory);
        wrapper.AddChild(sceneRoot);

        var player = FindFirst<AnimationPlayer>(sceneRoot);
        var skeleton = FindFirst<Skeleton3D>(sceneRoot);
        var clips = new List<string>();
        if (player is not null)
        {
            foreach (string animName in player.GetAnimationList())
                if (!animName.Equals("RESET", StringComparison.OrdinalIgnoreCase))
                    clips.Add(animName);
        }

        float minY = float.IsFinite(rawAabb.Position.Y) ? rawAabb.Position.Y * scale : 0f;
        float maxY = float.IsFinite(rawAabb.End.Y) ? rawAabb.End.Y * scale : 1.8f;
        if (maxY - minY < 0.05f) { minY = 0f; maxY = 1.8f; }

        return new RigInstance(wrapper, sceneRoot, player, skeleton, clips, minY, maxY, scale, applySdkFlip);
    }

    public static Node3D? AttachMeshToSocket(
        RigInstance rig,
        string socketName,
        ArrayMesh mesh,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset,
        string? nodeName = null)
    {
        var mi = new MeshInstance3D { Name = "Mesh", Mesh = mesh };
        var holder = AttachNodeToSocket(rig, socketName, mi, locationOffsetMeters, rotationOffset, nodeName ?? $"SocketMesh_{socketName}");
        if (holder is null) mi.QueueFree();
        return holder;
    }

    public static Node3D? AttachNodeToSocket(
        RigInstance rig,
        string socketName,
        Node3D childNode,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset,
        string? nodeName = null) =>
        AttachNodeToSocket(rig, socketName, childNode, locationOffsetMeters, rotationOffset, out _, nodeName);

    internal static Node3D? AttachNodeToSocket(
        RigInstance rig,
        string socketName,
        Node3D childNode,
        System.Numerics.Vector3 locationOffsetMeters,
        UnrealRotator rotationOffset,
        out Node3D? attachmentRoot,
        string? nodeName = null)
    {
        attachmentRoot = null;
        if (rig.Skeleton is null || string.IsNullOrWhiteSpace(socketName)) return null;

        float invScale = rig.AppliedScale > 1e-4f ? 1f / rig.AppliedScale : 1f;
        var holder = new Node3D { Name = nodeName ?? $"SocketNode_{socketName}" };

        var (_, bx, by, bz) = UnrealCoords.ComputeActorTransform(
            System.Numerics.Vector3.Zero, rotationOffset, 1f, System.Numerics.Vector3.One, System.Numerics.Vector3.Zero);
        var rotBasis = new Basis(
            new Vector3(bx.X, bx.Y, bx.Z),
            new Vector3(by.X, by.Y, by.Z),
            new Vector3(bz.X, bz.Y, bz.Z));
        if (MathF.Abs(rotBasis.Determinant()) < 1e-6f) rotBasis = Basis.Identity;

        var offset = new Vector3(locationOffsetMeters.X, locationOffsetMeters.Y, locationOffsetMeters.Z);
        var scaleBasis = Basis.FromScale(new Vector3(invScale, invScale, invScale));
        var sdkSocketBasis = new Basis(
            new Vector3(-invScale, 0f, 0f),
            new Vector3(0f, invScale, 0f),
            new Vector3(0f, 0f, -invScale));

        holder.AddChild(childNode);

        string trimmed = socketName.Trim();
        string[] candidates = trimmed.StartsWith("SOCKET_", StringComparison.OrdinalIgnoreCase)
            ? new[] { trimmed, trimmed["SOCKET_".Length..] }
            : new[] { $"SOCKET_{trimmed}", trimmed };

        // 1) Prefer exact Node3D socket child imported by GltfDocument (handles non-skin SOCKET_* nodes like SOCKET_hat, SOCKET_Lhook, SOCKET_DrillCage!).
        // SOCKET_* transforms in these rigs use (-X, +Z, -Y). Undo the rig's Y rotation to align attachments.
        var socketNode = FindNode3DExact(rig.Root, candidates[0]);
        if (socketNode is not null)
        {
            holder.Transform = new Transform3D(sdkSocketBasis, Vector3.Zero) * new Transform3D(rotBasis, offset);
            socketNode.AddChild(holder);
            attachmentRoot = holder;
            return holder;
        }

        // 2) Fallback: attach via BoneAttachment3D on Skeleton3D.
        // Because Skeleton3D lives under sceneRoot (which has a 180° Y SDK flip when AppliedSdkFlip is true),
        // cancel that 180° Y flip so meter-space BioShock attachments align with the world actor!
        var boneBasis = rig.AppliedSdkFlip ? sdkSocketBasis : scaleBasis;
        holder.Transform = new Transform3D(boneBasis, Vector3.Zero) * new Transform3D(rotBasis, offset);
        attachmentRoot = CreateBoneAttachment(rig.Skeleton, candidates, holder);
        if (attachmentRoot is null)
        {
            holder.RemoveChild(childNode);
            holder.QueueFree();
            return null;
        }
        return holder;
    }

    public static Node3D? FindNode3DExact(Node root, string name)
    {
        if (root is Node3D n3 && n3.Name.ToString().Equals(name, StringComparison.OrdinalIgnoreCase))
            return n3;
        foreach (Node child in root.GetChildren())
        {
            var found = FindNode3DExact(child, name);
            if (found is not null) return found;
        }
        return null;
    }

    public static bool AttachToBone(Skeleton3D? skeleton, string[] preferredBones, Node3D child) =>
        CreateBoneAttachment(skeleton, preferredBones, child) is not null;

    private static BoneAttachment3D? CreateBoneAttachment(Skeleton3D? skeleton, string[] preferredBones, Node3D child)
    {
        if (skeleton is null) return null;
        int boneIdx = -1;
        foreach (string wanted in preferredBones)
        {
            boneIdx = skeleton.FindBone(wanted);
            if (boneIdx >= 0) break;
            for (int i = 0; i < skeleton.GetBoneCount(); i++)
            {
                if (skeleton.GetBoneName(i).Equals(wanted, StringComparison.OrdinalIgnoreCase))
                {
                    boneIdx = i;
                    break;
                }
            }
            if (boneIdx >= 0) break;
        }
        if (boneIdx < 0)
        {
            foreach (string wanted in preferredBones)
            {
                for (int i = 0; i < skeleton.GetBoneCount(); i++)
                {
                    if (skeleton.GetBoneName(i).Contains(wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        boneIdx = i;
                        break;
                    }
                }
                if (boneIdx >= 0) break;
            }
        }
        if (boneIdx < 0) return null;

        var attach = new BoneAttachment3D
        {
            Name = $"Attach_{skeleton.GetBoneName(boneIdx)}",
            BoneName = skeleton.GetBoneName(boneIdx)
        };
        attach.AddChild(child);
        skeleton.AddChild(attach);
        return attach;
    }

    public string? ResolveInitialAnimation(RigInstance rig, string meshHint, string? firstScriptedClip)
    {
        if (rig.Player is not { } player) return null;

        // A placed actor can inherit a sequence for a different rig.
        if (!string.IsNullOrWhiteSpace(firstScriptedClip) && ResolveAnimName(player, firstScriptedClip) is { } scripted)
            return scripted;
        if (Catalog.TryResolveActorClip(meshHint, null) is { } clip && ResolveAnimName(player, clip.Name) is { } initial)
            return initial;
        return rig.ClipNames.FirstOrDefault();
    }

    public static bool PlayClip(
        AnimationPlayer? player,
        string? clipName,
        bool loop,
        float blendSeconds = 0.14f,
        bool forceRestart = false,
        float speedScale = 1f)
    {
        if (player is null || string.IsNullOrWhiteSpace(clipName)) return false;
        string? resolved = ResolveAnimName(player, clipName);
        if (resolved is null) return false;

        var anim = player.GetAnimation(resolved);
        if (anim is not null)
            anim.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;

        player.SpeedScale = float.IsFinite(speedScale) && speedScale > 0.01f ? speedScale : 1f;

        if (!forceRestart && player.CurrentAnimation == resolved && player.IsPlaying())
            return true;

        if (forceRestart)
            player.Stop();
        player.Play(resolved, customBlend: blendSeconds);
        return true;
    }

    public static string? ResolveAnimName(AnimationPlayer player, string wanted, bool allowPartial = true)
    {
        if (player.HasAnimation(wanted)) return wanted;
        foreach (string name in player.GetAnimationList())
        {
            if (name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return name;
            int slash = name.LastIndexOf('/');
            string leaf = slash >= 0 ? name[(slash + 1)..] : name;
            if (leaf.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return name;
        }
        if (!allowPartial) return null;

        foreach (string name in player.GetAnimationList())
        {
            int slash = name.LastIndexOf('/');
            string leaf = slash >= 0 ? name[(slash + 1)..] : name;
            if (leaf.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ||
                leaf.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    private void BindMaterialsRecursive(Node node, string glbDir, BsmLevelData? level, GodotMaterialFactory? matFactory)
    {
        if (node is MeshInstance3D mi && mi.Mesh is not null)
        {
            int surfCount = mi.Mesh.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                var existing = mi.GetActiveMaterial(s) ?? mi.Mesh.SurfaceGetMaterial(s);
                string matName = existing?.ResourceName ?? "";
                Material? replacement = null;

                // 1) Prefer authentic Remastered HiRes PBR material from the active level if present
                if (level is not null && matFactory is not null && !string.IsNullOrWhiteSpace(matName))
                {
                    foreach (var (mref, rm) in level.Materials)
                    {
                        int dot = rm.FullName.LastIndexOf('.');
                        string leaf = dot >= 0 ? rm.FullName[(dot + 1)..] : rm.FullName;
                        if (leaf.Equals(matName, StringComparison.OrdinalIgnoreCase) ||
                            rm.FullName.Equals(matName, StringComparison.OrdinalIgnoreCase))
                        {
                            replacement = matFactory.GetOrCreate(mref, level);
                            break;
                        }
                    }
                }

                // 2) Fallback: bind SDK-exported DDS textures sitting right next to the GLB (e.g. Hand_DIFF.dds / Hand_NORM.dds!)
                replacement ??= TryBuildSidecarDdsMaterial(glbDir, matName);

                if (replacement is not null)
                    mi.SetSurfaceOverrideMaterial(s, replacement);
            }
        }
        foreach (Node child in node.GetChildren())
            BindMaterialsRecursive(child, glbDir, level, matFactory);
    }

    private Material? TryBuildSidecarDdsMaterial(string glbDir, string matName)
    {
        if (string.IsNullOrWhiteSpace(glbDir) || !Directory.Exists(glbDir)) return null;
        string cacheKey = $"{glbDir}|{matName}";
        if (_ddsMaterialCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var ddsFiles = Directory.EnumerateFiles(glbDir, "*.dds").ToArray();
        if (ddsFiles.Length == 0)
            return _ddsMaterialCache[cacheKey] = null;

        // Match DDS files that share a stem token with matName first (e.g. LadySmithRimShader -> LS_Body_DIFF.dds)
        string stemHint = matName
            .Replace("RimShader", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Shader", "", StringComparison.OrdinalIgnoreCase)
            .Replace("NEWplayer", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Mesh", "", StringComparison.OrdinalIgnoreCase)
            .Trim('_', ' ');

        string mappedStem = stemHint.ToLowerInvariant() switch
        {
            "ladysmith" => "LS_Body",
            "hands" => "Hand",
            _ => stemHint
        };

        var matching = !string.IsNullOrWhiteSpace(mappedStem)
            ? ddsFiles.Where(f => Path.GetFileName(f).Contains(mappedStem, StringComparison.OrdinalIgnoreCase)).ToArray()
            : Array.Empty<string>();
        var pool = matching.Length > 0 ? matching : ddsFiles;

        string? diffPath = pool.FirstOrDefault(f => Path.GetFileName(f).Equals($"{mappedStem}_DIFF.dds", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => Path.GetFileName(f).EndsWith("_DIFF.dds", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => Path.GetFileName(f).Contains("DIFF", StringComparison.OrdinalIgnoreCase)
                                                 && !Path.GetFileName(f).Contains("RIM", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => Path.GetFileName(f).Contains("DIF", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => !Path.GetFileName(f).Contains("NORM", StringComparison.OrdinalIgnoreCase)
                                                 && !Path.GetFileName(f).Contains("SPEC", StringComparison.OrdinalIgnoreCase)
                                                 && !Path.GetFileName(f).Contains("MASK", StringComparison.OrdinalIgnoreCase)
                                                 && !Path.GetFileName(f).Contains("RIM", StringComparison.OrdinalIgnoreCase)
                                                 && !Path.GetFileName(f).Contains("GLOSS", StringComparison.OrdinalIgnoreCase));
        string? normPath = pool.FirstOrDefault(f => Path.GetFileName(f).Equals($"{mappedStem}_NORM.dds", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => Path.GetFileName(f).Equals($"{mappedStem}_NORMALS.dds", StringComparison.OrdinalIgnoreCase))
                        ?? pool.FirstOrDefault(f => Path.GetFileName(f).Contains("NORM", StringComparison.OrdinalIgnoreCase));

        bool isMetal = matName.Contains("metal", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("brass", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("bouncer", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("wrench", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("pistol", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("gun", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("door", StringComparison.OrdinalIgnoreCase) ||
                       matName.Contains("shutter", StringComparison.OrdinalIgnoreCase);

        var mat = new StandardMaterial3D
        {
            Roughness = isMetal ? 0.42f : 0.84f,
            Metallic = isMetal ? 0.62f : 0.0f,
            MetallicSpecular = isMetal ? 0.55f : 0.24f
        };
        bool bound = false;
        if (diffPath is not null && TryLoadDdsTexture(diffPath) is { } diffTex)
        {
            mat.AlbedoTexture = diffTex;
            bound = true;
        }
        if (normPath is not null && TryLoadDdsTexture(normPath) is { } normTex)
        {
            mat.NormalEnabled = true;
            mat.NormalTexture = normTex;
            bound = true;
        }
        return _ddsMaterialCache[cacheKey] = bound ? mat : null;
    }

    private static ImageTexture? TryLoadDdsTexture(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 128 || BitConverter.ToUInt32(bytes, 0) != 0x20534444) // "DDS "
                return null;

            int height = BitConverter.ToInt32(bytes, 12);
            int width = BitConverter.ToInt32(bytes, 16);
            uint pfFlags = BitConverter.ToUInt32(bytes, 80);
            uint fourCc = BitConverter.ToUInt32(bytes, 84);
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
                return null;

            Image.Format fmt;
            int mip0Bytes;
            if ((pfFlags & 0x4u) != 0) // DDPF_FOURCC
            {
                int blockBytes;
                if (fourCc == 0x31545844) { fmt = Image.Format.Dxt1; blockBytes = 8; }      // "DXT1"
                else if (fourCc == 0x33545844) { fmt = Image.Format.Dxt3; blockBytes = 16; } // "DXT3"
                else if (fourCc == 0x35545844) { fmt = Image.Format.Dxt5; blockBytes = 16; } // "DXT5"
                else return null;
                mip0Bytes = Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * blockBytes;
            }
            else
            {
                int bpp = BitConverter.ToInt32(bytes, 88);
                if (bpp != 32) return null;
                fmt = Image.Format.Rgba8;
                mip0Bytes = width * height * 4;
            }

            if (128 + mip0Bytes > bytes.Length) return null;
            var pixelData = new byte[mip0Bytes];
            Buffer.BlockCopy(bytes, 128, pixelData, 0, mip0Bytes);

            if (fmt == Image.Format.Rgba8)
            {
                // DDS uncompressed is BGRA8 -> swap B <-> R
                for (int i = 0; i + 3 < pixelData.Length; i += 4)
                    (pixelData[i], pixelData[i + 2]) = (pixelData[i + 2], pixelData[i]);
            }

            var img = Image.CreateFromData(width, height, useMipmaps: false, fmt, pixelData);
            if (img is null || img.IsEmpty()) return null;
            return ImageTexture.CreateFromImage(img);
        }
        catch
        {
            return null;
        }
    }

    private static PackedScene? LoadGlbAsPackedScene(string fullPath)
    {
        try
        {
            using var doc = new GltfDocument();
            using var state = new GltfState();
            var err = doc.AppendFromFile(fullPath, state);
            if (err != Error.Ok)
            {
                GD.PrintErr($"[GltfRigLoader] Failed to parse {fullPath}: {err}");
                return null;
            }
            var generated = doc.GenerateScene(state);
            if (generated is null) return null;
            SetOwnersRecursive(generated, generated);
            var packed = new PackedScene();
            if (packed.Pack(generated) != Error.Ok)
            {
                generated.Free();
                packed.Dispose();
                return null;
            }
            generated.Free();
            return packed;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[GltfRigLoader] Exception loading {fullPath}: {ex.Message}");
            return null;
        }
    }

    private static void SetOwnersRecursive(Node node, Node owner)
    {
        foreach (Node child in node.GetChildren())
        {
            child.Owner = owner;
            SetOwnersRecursive(child, owner);
        }
    }

    private static T? FindFirst<T>(Node root) where T : Node
    {
        if (root is T match) return match;
        foreach (Node child in root.GetChildren())
        {
            var found = FindFirst<T>(child);
            if (found is not null) return found;
        }
        return null;
    }

    private static Aabb ComputeBounds(Node root)
    {
        bool any = false;
        Aabb total = new();
        void Visit(Node n)
        {
            if (n is MeshInstance3D mi && mi.Mesh is not null)
            {
                var box = mi.Mesh.GetAabb();
                total = any ? total.Merge(box) : box;
                any = true;
            }
            foreach (Node c in n.GetChildren()) Visit(c);
        }
        Visit(root);
        return total;
    }
}
