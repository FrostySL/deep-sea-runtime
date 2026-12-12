using System.Text;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

public sealed record RaycastColliderMetadata(
    string? ActorLabel, string? ClassName, int? ExportRef, string? MeshName,
    int PrimaryMaterialRef, int StaticMeshRef = 0, bool IsBspWorld = false);

public sealed record BugReportWorldSnapshotData(
    string ActiveSoundZone, string? ActiveRadioLog, IReadOnlyList<string> InsideTriggers,
    int FiredScriptActions, double ScriptTimeSeconds, BugReportNearbyWorld Nearby,
    DiagnosticEventHistory Events, CutsceneHudSnapshot CutsceneHud,
    IReadOnlyList<string> ActiveCutsceneSequences, string? ActiveHandAttachment);

public sealed record BugReportCaptureContext(
    BsmLevelData LevelData, GodotLevelBuilder.BuiltLevel BuiltLevel, PlayerController Player,
    PlayerState PlayerState, HandControlProfile HandProfile, Viewport Viewport,
    PhysicsDirectSpaceState3D SpaceState, string MapName, string LightingPresetLabel,
    double SteadyFps, double EngineFps, bool RemasteredOverlayEnabled,
    bool SilentAudio, bool IsHudHidden, string OriginalRoot, string? RemasteredRoot,
    string? BugReportBaseDirOverride, IReadOnlyDictionary<ulong, RaycastColliderMetadata> StaticColliderMetadata,
    Func<ulong, RaycastColliderMetadata?> DynamicColliderResolver, BugReportWorldSnapshotData WorldData,
    Func<PlayerSaveState?> SaveStateProvider, bool NativeAnimationsActive = true);

public sealed record BugReportWriteResult(
    bool Success, string OutputDirectory, string DisplayTargetFolder, string MarkdownPath,
    string ScreenshotPath, string DiagnosticsJsonPath, string? SaveSnapshotPath, string? ErrorMessage);

public static class BugReportCollector
{
    private const float BspMatchRadiusMeters = 0.35f;
    private const float BspNormalAlignmentThreshold = 0.35f;
    private const string DefaultReportsDirectory = "user://bugreports";
    private const string ScreenshotFile = "screenshot.png";
    private const string MarkdownFile = "report.md";
    private const string DiagnosticsFile = "diagnostics.json";
    private const string SaveSnapshotFile = "save_snapshot.json";
    private static readonly UTF8Encoding ReportEncoding = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SaveJsonOptions = new() { WriteIndented = true };

    public static string ResolveBaseReportsDirectory(string? overrideDir) =>
        string.IsNullOrWhiteSpace(overrideDir)
            ? ProjectSettings.GlobalizePath(DefaultReportsDirectory)
            : Path.GetFullPath(overrideDir);

    public static string TryReadGitRevision()
    {
        string[] startPaths = [ProjectSettings.GlobalizePath("res://.."), AppContext.BaseDirectory];
        foreach (string startPath in startPaths)
        {
            try
            {
                for (DirectoryInfo? directory = new(Path.GetFullPath(startPath)); directory is not null;
                    directory = directory.Parent)
                {
                    string? revision = ReadGitRevision(Path.Combine(directory.FullName, ".git"));
                    if (revision is not null)
                        return revision;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Try the next search path if this checkout is unreadable.
            }
        }

        return "unknown";
    }

    public static BugReportRaycastHit PerformCrosshairRaycast(BugReportCaptureContext ctx, float maxDistanceMeters = 120f)
    {
        Camera3D camera = ctx.Player.Camera;
        Vector3 from = camera.GlobalPosition;
        Vector3 to = from - camera.GlobalBasis.Z.Normalized() * maxDistanceMeters;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, ScriptedPropSurfaces.GameRayMask);
        query.Exclude = new Godot.Collections.Array<Rid> { ctx.Player.GetRid() };
        query.CollideWithBodies = true;
        query.CollideWithAreas = false;
        var result = ctx.SpaceState.IntersectRay(query);
        if (!result.TryGetValue("position", out var position))
            return new(false, 0f, 0f, 0f, 0f, 0f, 0f, 0f, "", null, null, null, null, null, null, null, null);

        Vector3 point = position.AsVector3();
        Vector3 normal = result["normal"].AsVector3();
        var collider = result["collider"].AsGodotObject() as Node;
        ulong colliderId = result["collider_id"].AsUInt64();
        bool hasStaticMetadata = ctx.StaticColliderMetadata.TryGetValue(colliderId, out var metadata);
        if (!hasStaticMetadata)
            metadata = ctx.DynamicColliderResolver(colliderId);

        string? meshName = metadata?.MeshName;
        int materialRef = metadata?.PrimaryMaterialRef ?? 0;
        if (metadata is { IsBspWorld: true })
        {
            Transform3D transform = (collider as Node3D)?.GlobalTransform ?? ctx.BuiltLevel.Root.GlobalTransform;
            materialRef = FindBspMaterial(ctx.LevelData, transform, point, normal) ?? materialRef;
        }
        else if (!hasStaticMetadata && metadata is { StaticMeshRef: > 0 } &&
                 ctx.LevelData.StaticMeshes.TryGetValue(metadata.StaticMeshRef, out var mesh))
        {
            meshName = mesh.Name;
            materialRef = ResolveStaticMeshMaterial(ctx.LevelData, mesh, materialRef);
        }

        ctx.LevelData.Materials.TryGetValue(materialRef, out var material);
        return new BugReportRaycastHit(
            true, from.DistanceTo(point), point.X, point.Y, point.Z, normal.X, normal.Y, normal.Z,
            collider?.Name.ToString() ?? "", metadata?.ActorLabel ?? GetFallbackActorLabel(collider),
            metadata?.ClassName ?? collider?.GetClass().ToString(), metadata?.ExportRef, meshName,
            material?.FullName, material?.ShaderKind.ToString(), material?.BlendMode.ToString(),
            material is null ? null : DescribeTextureSource(ctx.LevelData, material.AlbedoTextureRef));
    }

    private static BugReportCameraPose? CaptureActiveCamera(BugReportCaptureContext ctx)
    {
        var camera = ctx.Viewport.GetCamera3D();
        if (camera is null || !GodotObject.IsInstanceValid(camera)) return null;

        // A cutscene can move the camera without moving the player used by the reproduction command.
        var transform = camera.GetCameraTransform();
        var position = transform.Origin;
        var angles = transform.Basis.GetEuler();
        if (!position.IsFinite() || !angles.IsFinite() || !float.IsFinite(camera.Fov)) return null;

        return new BugReportCameraPose(position.X, position.Y, position.Z,
            Mathf.RadToDeg(angles.Y), Mathf.RadToDeg(angles.X), Mathf.RadToDeg(angles.Z),
            camera.Fov, camera == ctx.Player.Camera);
    }

    public static BugReportSnapshot CollectSnapshot(
        BugReportCaptureContext ctx, BugReportUserInput userInput, DateTimeOffset? capturedAtUtc = null)
        => CollectSnapshot(ctx, userInput, (Vector2I)ctx.Viewport.GetVisibleRect().Size, capturedAtUtc);

    internal static BugReportSnapshot CollectSnapshot(
        BugReportCaptureContext ctx, BugReportUserInput userInput, Vector2I frameSize, DateTimeOffset? capturedAtUtc = null)
    {
        DateTimeOffset captured = (capturedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var version = Engine.GetVersionInfo();
        var system = new BugReportSystemInfo(
            TryReadGitRevision(), OS.GetName(), version.TryGetValue("string", out var versionString) ? versionString.AsString() : "unknown",
            RenderingServer.GetCurrentRenderingMethod(), RenderingServer.GetCurrentRenderingDriverName(),
            RenderingServer.GetVideoAdapterName(), frameSize.X, frameSize.Y,
            ctx.SteadyFps, ctx.EngineFps, ctx.RemasteredOverlayEnabled ? "Remastered HiRes Overlay" : "Original (2007)",
            ctx.RemasteredOverlayEnabled, ctx.LevelData.Stats.TextureCount, ctx.LevelData.Stats.RemasteredTextureCount,
            ctx.LightingPresetLabel,
            ctx.NativeAnimationsActive ? "Native Installed Packages" : "Procedural Fallback",
            ctx.SilentAudio);

        PlayerController player = ctx.Player;
        Vector3 position = player.GlobalPosition;
        Vector3 velocity = player.Velocity;
        float yawDegrees = Mathf.RadToDeg(player.Yaw);
        float pitchDegrees = Mathf.RadToDeg(player.Pitch);
        var world = ctx.WorldData;
        var repro = new BugReportReproContext(
            ctx.MapName, position.X, position.Y, position.Z, yawDegrees, pitchDegrees,
            player.IsOnFloor(), player.IsCrouching, player.Noclip, velocity.X, velocity.Y, velocity.Z,
            world.ActiveSoundZone, BugReportFormatter.BuildCliReproCommand(
                ctx.MapName, position.X, position.Y, position.Z, yawDegrees, pitchDegrees, ctx.RemasteredOverlayEnabled))
        {
            ActiveCamera = CaptureActiveCamera(ctx)
        };

        PlayerState state = ctx.PlayerState;
        var vitals = new BugReportPlayerVitals(
            state.Health, state.MaxHealth, state.Eve, state.MaxEve, state.MedKits, state.EveHypos,
            state.Dollars, state.Adam, state.AudioDiariesFound, ctx.HandProfile.ActiveHand.ToString(),
            state.ActiveWeapon.ToString(), state.HasWrench, state.HasPistol, state.HasElectroBolt,
            state.ActivePlasmid, state.PistolMag, state.PistolReserve, state.OwnedPlasmids.ToArray());

        var hud = world.CutsceneHud;
        var flags = new BugReportRuntimeFlags(
            player.MovementDisabled, player.InputLocked || hud.IsPlayerInputLocked, ctx.IsHudHidden,
            hud.IsLetterboxed, hud.FadeAlpha, hud.CurrentObjective?.Text, hud.CurrentObjective?.Completed ?? false,
            hud.ActiveSubtitle?.Text, hud.ActiveTrainingTip?.Text, world.ActiveRadioLog,
            world.ActiveCutsceneSequences, world.ActiveHandAttachment, world.InsideTriggers,
            world.FiredScriptActions, world.ScriptTimeSeconds);

        return new BugReportSnapshot(
            captured, BugReportFormatter.BuildReportFolderName(captured, ctx.MapName, userInput.Title), userInput,
            system, repro, PerformCrosshairRaycast(ctx), vitals, flags, world.Nearby, world.Events);
    }

    public static BugReportSanitizerOptions CreateSanitizerOptions(BugReportCaptureContext ctx) => new(
        ctx.OriginalRoot, ctx.RemasteredRoot, ProjectSettings.GlobalizePath("user://"),
        [ResolveBaseReportsDirectory(ctx.BugReportBaseDirOverride)]);

    public static BugReportWriteResult WriteReportBundle(
        BugReportSnapshot snapshot, Image cleanScreenshot, PlayerSaveState? saveState,
        BugReportSanitizerOptions sanitizerOptions, string? baseReportsDirOverride = null,
        string? explicitOutputDirectory = null)
    {
        string outputDirectory = "";
        string displayTarget = "";
        string? stagingDirectory = null;
        bool preserveBackups = false;
        bool includeSave = snapshot.UserInput.IncludeSaveSnapshot && saveState is not null;
        try
        {
            bool useExplicitDirectory = !string.IsNullOrWhiteSpace(explicitOutputDirectory);
            if (useExplicitDirectory)
            {
                outputDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(explicitOutputDirectory!));
            }
            else
            {
                string folder = snapshot.ReportFolderName;
                if (string.IsNullOrWhiteSpace(folder) || folder is "." or ".." ||
                    folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder.Contains('\\') || folder.Contains('/'))
                    throw new ArgumentException("The generated report folder name is invalid.");

                outputDirectory = Path.Combine(ResolveBaseReportsDirectory(baseReportsDirOverride), folder);
            }

            displayTarget = GetDisplayTarget(outputDirectory, useExplicitDirectory, baseReportsDirOverride);
            string stagingParent = Path.GetDirectoryName(outputDirectory) ?? outputDirectory;
            bool existingExplicitDirectory = useExplicitDirectory && Directory.Exists(outputDirectory);
            if (existingExplicitDirectory)
                stagingParent = outputDirectory;
            Directory.CreateDirectory(stagingParent);
            stagingDirectory = Path.Combine(stagingParent, $".bugreport-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDirectory);
            WriteBundleAttachments(stagingDirectory, cleanScreenshot, includeSave ? saveState : null);

            if (useExplicitDirectory)
            {
                WriteDiagnostics(stagingDirectory, snapshot, sanitizerOptions);
                if (existingExplicitDirectory)
                    ReplaceBundleFiles(stagingDirectory, outputDirectory, includeSave, ref preserveBackups);
                else
                    Directory.Move(stagingDirectory, outputDirectory);
            }
            else
            {
                outputDirectory = MoveToAvailableDirectory(stagingDirectory, outputDirectory, snapshot, sanitizerOptions);
            }

            displayTarget = GetDisplayTarget(outputDirectory, useExplicitDirectory, baseReportsDirOverride);
            return new(true, outputDirectory, displayTarget, Path.Combine(outputDirectory, MarkdownFile),
                Path.Combine(outputDirectory, ScreenshotFile), Path.Combine(outputDirectory, DiagnosticsFile),
                includeSave ? Path.Combine(outputDirectory, SaveSnapshotFile) : null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException)
        {
            return new(false, outputDirectory, displayTarget, "", "", "", null,
                BugReportPathSanitizer.SanitizeText(ex.Message, sanitizerOptions));
        }
        finally
        {
            if (!preserveBackups && stagingDirectory is not null && Directory.Exists(stagingDirectory))
            {
                try { Directory.Delete(stagingDirectory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep the write result if the temporary files cannot be removed.
                }
            }
        }
    }

    private static string? ReadGitRevision(string gitDirectory)
    {
        if (File.Exists(gitDirectory))
        {
            const string gitDirPrefix = "gitdir: ";
            string pointer = File.ReadAllText(gitDirectory).Trim();
            if (!pointer.StartsWith(gitDirPrefix, StringComparison.Ordinal))
                return null;
            gitDirectory = Path.GetFullPath(pointer[gitDirPrefix.Length..], Path.GetDirectoryName(gitDirectory)!);
        }

        string? head = ReadOptionalText(Path.Combine(gitDirectory, "HEAD"));
        if (head is null)
            return null;

        const string refPrefix = "ref: ";
        if (!head.StartsWith(refPrefix, StringComparison.Ordinal))
            return AbbreviateCommit(head);

        string reference = head[refPrefix.Length..];
        if (!reference.StartsWith("refs/", StringComparison.Ordinal) || reference.Contains("..", StringComparison.Ordinal) ||
            reference.Split('/').Any(segment => segment.Length == 0 || segment[0] == '.' ||
                segment.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || "\\:~^?*[".Contains(ch))))
            return null;

        string? commonPointer = ReadOptionalText(Path.Combine(gitDirectory, "commondir"));
        string commonDirectory = commonPointer is null ? gitDirectory : Path.GetFullPath(commonPointer, gitDirectory);
        string? commit = ReadOptionalText(Path.Combine(gitDirectory, reference))
            ?? ReadOptionalText(Path.Combine(commonDirectory, reference));
        if (commit is null)
        {
            string packedRefs = Path.Combine(commonDirectory, "packed-refs");
            if (File.Exists(packedRefs))
            {
                foreach (string line in File.ReadLines(packedRefs))
                {
                    int separator = line.IndexOf(' ');
                    if (separator > 0 && line.AsSpan(separator + 1).SequenceEqual(reference))
                    {
                        commit = line[..separator];
                        break;
                    }
                }
            }
        }

        string? abbreviated = AbbreviateCommit(commit);
        const string headsPrefix = "refs/heads/";
        string branch = reference.StartsWith(headsPrefix, StringComparison.Ordinal) ? reference[headsPrefix.Length..] : reference;
        return abbreviated is null ? null : $"{abbreviated} ({branch})";
    }

    private static string? ReadOptionalText(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;

    private static string? AbbreviateCommit(string? commit) =>
        commit is { Length: >= 7 } && commit.All(Uri.IsHexDigit) ? commit[..7] : null;

    private static string? GetFallbackActorLabel(Node? collider) => (collider?.GetParent() ?? collider)?.Name.ToString();

    private static int ResolveStaticMeshMaterial(BsmLevelData level, StaticMeshData mesh, int primaryMaterialRef)
    {
        int? firstMaterial = null;
        foreach (var section in mesh.Sections)
        {
            if (level.Materials.TryGetValue(section.MaterialRef, out var material) && GodotMaterialFactory.IsHiddenEditorMaterial(material))
                continue;
            if (section.MaterialRef == primaryMaterialRef && primaryMaterialRef != 0)
                return primaryMaterialRef;
            firstMaterial ??= section.MaterialRef;
        }

        return firstMaterial ?? 0;
    }

    private static int? FindBspMaterial(BsmLevelData level, Transform3D transform, Vector3 hit, Vector3 normal)
    {
        float radiusSquared = BspMatchRadiusMeters * BspMatchRadiusMeters;
        float bestDistance = float.PositiveInfinity;
        bool bestAligned = false;
        int? bestMaterial = null;

        foreach (var surface in level.BspSurfaces)
        {
            if (surface.Group == BspGroupKind.NonSolid)
                continue;

            for (int i = 0; i + 2 < surface.Indices.Length; i += 3)
            {
                Vector3 a = transform * ToGodot(surface.Vertices[surface.Indices[i]]);
                Vector3 b = transform * ToGodot(surface.Vertices[surface.Indices[i + 1]]);
                Vector3 c = transform * ToGodot(surface.Vertices[surface.Indices[i + 2]]);
                var triangleNormal = (c - a).Cross(b - a).Normalized();
                if (triangleNormal == Vector3.Zero)
                    continue;

                bool aligned = triangleNormal.Dot(normal) > BspNormalAlignmentThreshold;
                if (bestAligned && !aligned)
                    continue;

                float planeDistance = (hit - a).Dot(triangleNormal);
                if (Mathf.Abs(planeDistance) > BspMatchRadiusMeters)
                    continue;

                Vector3 projected = hit - triangleNormal * planeDistance;
                float distance = TriangleDistanceSquared(hit, projected, a, b, c, triangleNormal, planeDistance);
                if (distance > radiusSquared || (aligned == bestAligned && distance >= bestDistance))
                    continue;

                bestDistance = distance;
                bestAligned = aligned;
                bestMaterial = surface.MaterialRef;
            }
        }

        return bestMaterial;
    }

    private static float TriangleDistanceSquared(
        Vector3 point, Vector3 projected, Vector3 a, Vector3 b, Vector3 c, Vector3 normal, float planeDistance)
    {
        // BSP indices are wound clockwise in Godot coordinates.
        if ((projected - a).Cross(b - a).Dot(normal) >= 0 &&
            (projected - b).Cross(c - b).Dot(normal) >= 0 &&
            (projected - c).Cross(a - c).Dot(normal) >= 0)
            return planeDistance * planeDistance;

        float ab = point.DistanceSquaredTo(Geometry3D.GetClosestPointToSegment(point, a, b));
        float bc = point.DistanceSquaredTo(Geometry3D.GetClosestPointToSegment(point, b, c));
        float ca = point.DistanceSquaredTo(Geometry3D.GetClosestPointToSegment(point, c, a));
        return MathF.Min(ab, MathF.Min(bc, ca));
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 vector) => new(vector.X, vector.Y, vector.Z);

    private static string DescribeTextureSource(BsmLevelData level, int albedoRef)
    {
        if (albedoRef <= 0)
            return "Untextured / Shader-only";
        if (!level.Textures.TryGetValue(albedoRef, out var texture))
            return "Missing Albedo";

        return texture.Origin switch
        {
            TextureDataOrigin.RemasteredBulk => "Remastered",
            TextureDataOrigin.OriginalBulk => "Original",
            TextureDataOrigin.Inline => "Inline",
            _ => "Unknown",
        };
    }

    private static void WriteBundleAttachments(string directory, Image cleanScreenshot, PlayerSaveState? saveState)
    {
        Error screenshotError = cleanScreenshot.SavePng(Path.Combine(directory, ScreenshotFile));
        if (screenshotError != Error.Ok)
            throw new IOException($"Could not write {ScreenshotFile} ({screenshotError}).");

        if (saveState is not null)
        {
            string mapName = Path.GetFileName(saveState.MapName.Replace('\\', '/'));
            WriteReportText(directory, SaveSnapshotFile, JsonSerializer.Serialize(saveState with { MapName = mapName }, SaveJsonOptions));
        }
    }

    private static void WriteDiagnostics(string directory, BugReportSnapshot snapshot, BugReportSanitizerOptions sanitizerOptions)
    {
        WriteReportText(directory, MarkdownFile, BugReportMarkdownBuilder.BuildMarkdown(snapshot, sanitizerOptions));
        WriteReportText(directory, DiagnosticsFile, BugReportMarkdownBuilder.SerializeDiagnosticsJson(snapshot, sanitizerOptions));
    }

    private static void WriteReportText(string directory, string file, string content) =>
        File.WriteAllText(Path.Combine(directory, file), content.ReplaceLineEndings("\n"), ReportEncoding);

    private static string MoveToAvailableDirectory(string stagingDirectory, string preferredDirectory,
        BugReportSnapshot snapshot, BugReportSanitizerOptions sanitizerOptions)
    {
        for (int suffix = 1; ; suffix++)
        {
            string candidate = suffix == 1 ? preferredDirectory : $"{preferredDirectory}-{suffix}";
            if (Directory.Exists(candidate) || File.Exists(candidate))
                continue;

            WriteDiagnostics(stagingDirectory, snapshot with { ReportFolderName = Path.GetFileName(candidate) }, sanitizerOptions);
            try
            {
                Directory.Move(stagingDirectory, candidate);
                return candidate;
            }
            catch (IOException) when (Directory.Exists(candidate) || File.Exists(candidate))
            {
                // A concurrent capture reserved this folder while the diagnostics were written.
            }
        }
    }

    private static void ReplaceBundleFiles(string stagingDirectory, string outputDirectory, bool includeSave,
        ref bool preserveBackups)
    {
        string[] bundleFiles = [ScreenshotFile, MarkdownFile, DiagnosticsFile, SaveSnapshotFile];
        var backups = new List<(string Original, string Backup)>();
        var publishedFiles = new List<string>();
        try
        {
            foreach (string file in bundleFiles)
            {
                string target = Path.Combine(outputDirectory, file);
                if (File.Exists(target))
                {
                    string backup = Path.Combine(stagingDirectory, $"{file}.previous");
                    File.Move(target, backup);
                    backups.Add((target, backup));
                }

                if (file != SaveSnapshotFile || includeSave)
                {
                    File.Move(Path.Combine(stagingDirectory, file), target);
                    publishedFiles.Add(target);
                }
            }
        }
        catch
        {
            preserveBackups = true;
            try
            {
                foreach (string file in publishedFiles)
                    File.Delete(file);
                foreach (var (original, backup) in backups)
                    File.Move(backup, original);
                preserveBackups = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not restore the previous bundle. Recovery files are in {Path.GetFileName(stagingDirectory)}.", ex);
            }
            throw;
        }
    }

    private static string GetDisplayTarget(string outputDirectory, bool useExplicitDirectory, string? baseReportsDirOverride) =>
        useExplicitDirectory || !string.IsNullOrWhiteSpace(baseReportsDirOverride)
            ? Path.TrimEndingDirectorySeparator(outputDirectory).Replace('\\', '/').TrimEnd('/') + "/"
            : $"{DefaultReportsDirectory}/{Path.GetFileName(outputDirectory)}/";
}
