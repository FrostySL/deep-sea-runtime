using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DeepSea.Core;

public enum BugReportCategory
{
    VisualLightingMaterial,
    GameplayScriptCutscene,
    PhysicsCollisionStuck,
    CombatAi,
    ControlsHud,
    Audio,
    Other,
}

public enum BugReportSeverity
{
    BlockerSoftlock,
    Major,
    MinorPolish,
}

public static class BugReportMetadata
{
    public static IReadOnlyList<BugReportCategory> Categories { get; } =
        Array.AsReadOnly(Enum.GetValues<BugReportCategory>());

    public static IReadOnlyList<BugReportSeverity> Severities { get; } =
        Array.AsReadOnly(Enum.GetValues<BugReportSeverity>());

    public static string GetDisplayName(BugReportCategory category) => category switch
    {
        BugReportCategory.VisualLightingMaterial => "Visual / Lighting / Material",
        BugReportCategory.GameplayScriptCutscene => "Gameplay / Script / Cutscene",
        BugReportCategory.PhysicsCollisionStuck => "Physics / Collision / Stuck",
        BugReportCategory.CombatAi => "Combat / AI",
        BugReportCategory.ControlsHud => "Controls / HUD",
        BugReportCategory.Audio => "Audio",
        BugReportCategory.Other => "Other",
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    public static string GetDisplayName(BugReportSeverity severity) => severity switch
    {
        BugReportSeverity.BlockerSoftlock => "Blocker / Softlock",
        BugReportSeverity.Major => "Major",
        BugReportSeverity.MinorPolish => "Minor / Polish",
        _ => throw new ArgumentOutOfRangeException(nameof(severity)),
    };
}

public sealed record DiagnosticScriptActionEntry(
    double TimeSeconds, int ScriptRef, string ScriptLabel, int ActionRef, string ActionClass, string Summary);

public sealed record DiagnosticWorldMessageEntry(
    double TimeSeconds, string Kind, string MessageClass, string SenderLabel, string Summary);

public sealed record UnimplementedActionEntry(
    string ActionClass, int Count, double FirstTimeSeconds, double LastTimeSeconds, int SampleScriptRef, int SampleActionRef);

public sealed record DiagnosticEventHistory(
    IReadOnlyList<DiagnosticScriptActionEntry> RecentScriptActions,
    IReadOnlyList<DiagnosticWorldMessageEntry> RecentWorldMessages,
    IReadOnlyList<UnimplementedActionEntry> UnimplementedActions);

public sealed class DiagnosticEventRingBuffer
{
    public const int DefaultScriptActionCapacity = 30;
    public const int DefaultWorldMessageCapacity = 20;

    private const int UnimplementedActionCapacity = 256;
    private const int MaxSummaryLength = 140;
    private static readonly Regex SummaryWhitespace = new(@"[\s\p{Cc}]+", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> PreferredArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        "ActorLabel", "AnimationName", "Count", "DisableMovement", "Duration", "EffectTag", "ItemClass",
        "KeyIndex", "LevelName", "MessageClass", "MoveTime", "NewValue", "Object", "Property",
        "SchemaName", "SequenceName", "SpeechEventLabel", "TargetLabel", "TriggerLabel",
    };
    private static readonly HashSet<string> IgnoredArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        "parentScript", "parentScript_Name",
    };

    private readonly int _scriptActionCapacity;
    private readonly int _worldMessageCapacity;
    private readonly Queue<DiagnosticScriptActionEntry> _scriptActions = new();
    private readonly Queue<DiagnosticWorldMessageEntry> _worldMessages = new();
    private readonly Dictionary<string, UnimplementedActionEntry> _unimplemented = new(StringComparer.OrdinalIgnoreCase);

    public DiagnosticEventRingBuffer(
        int scriptActionCapacity = DefaultScriptActionCapacity,
        int worldMessageCapacity = DefaultWorldMessageCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(scriptActionCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(worldMessageCapacity);
        _scriptActionCapacity = scriptActionCapacity;
        _worldMessageCapacity = worldMessageCapacity;
    }

    public void RecordScriptAction(
        double timeSeconds, int scriptRef, string scriptLabel, int actionRef, string actionClass, string summary)
    {
        if (_scriptActionCapacity == 0) return;
        if (_scriptActions.Count == _scriptActionCapacity) _scriptActions.Dequeue();
        _scriptActions.Enqueue(new DiagnosticScriptActionEntry(timeSeconds, scriptRef, scriptLabel, actionRef, actionClass, summary));
    }

    public void RecordWorldMessage(double timeSeconds, string kind, string messageClass, string senderLabel, string summary)
    {
        if (_worldMessageCapacity == 0) return;
        if (_worldMessages.Count == _worldMessageCapacity) _worldMessages.Dequeue();
        _worldMessages.Enqueue(new DiagnosticWorldMessageEntry(timeSeconds, kind, messageClass, senderLabel, summary));
    }

    public void RecordUnimplementedAction(double timeSeconds, int scriptRef, int actionRef, string actionClass)
    {
        if (_unimplemented.TryGetValue(actionClass, out var existing))
        {
            _unimplemented[actionClass] = existing with { Count = existing.Count + 1, LastTimeSeconds = timeSeconds };
        }
        else if (_unimplemented.Count < UnimplementedActionCapacity)
        {
            _unimplemented.Add(actionClass, new UnimplementedActionEntry(actionClass, 1, timeSeconds, timeSeconds, scriptRef, actionRef));
        }
    }

    public void Clear()
    {
        _scriptActions.Clear();
        _worldMessages.Clear();
        _unimplemented.Clear();
    }

    public DiagnosticEventHistory CaptureSnapshot() => new(
        _scriptActions.ToArray(),
        _worldMessages.ToArray(),
        _unimplemented.Values.OrderBy(entry => entry.FirstTimeSeconds).ToArray());

    public static string FormatActionSummary(WorldActionRequest request)
    {
        var summary = new StringBuilder(MaxSummaryLength);
        if (request.TargetActorRefs.Count > 0)
        {
            const int shownRefs = 3;
            summary.Append("targets=").AppendJoin(",", request.TargetActorRefs.Take(shownRefs)
                .Select(reference => reference.ToString(CultureInfo.InvariantCulture)));
            if (request.TargetActorRefs.Count > shownRefs)
                summary.Append(CultureInfo.InvariantCulture, $" (+{request.TargetActorRefs.Count - shownRefs})");
        }

        foreach (var (key, value) in request.Args
                     .Where(arg => !IgnoredArguments.Contains(arg.Key))
                     .OrderByDescending(arg => PreferredArguments.Contains(arg.Key)))
        {
            string? text = value switch
            {
                string label => SummaryWhitespace.Replace(label, " ").Trim(),
                bool flag => flag ? "true" : "false",
                sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
                    => Convert.ToString(value, CultureInfo.InvariantCulture),
                _ => null,
            };
            if (string.IsNullOrEmpty(text)) continue;

            if (summary.Length > 0) summary.Append(", ");
            summary.Append(Shorten(SummaryWhitespace.Replace(key, " ").Trim(), 24))
                .Append('=').Append(Shorten(text, 60));
            if (summary.Length >= MaxSummaryLength) break;
        }

        return Shorten(summary.ToString(), MaxSummaryLength);
    }

    private static string Shorten(string text, int limit)
    {
        if (text.Length <= limit) return text;
        int end = limit - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }
}

public sealed record BugReportUserInput(
    string Title,
    BugReportCategory Category,
    BugReportSeverity Severity,
    string Comment,
    bool IncludeSaveSnapshot);

public sealed record BugReportSystemInfo(
    string GitRevision,
    string OsFamily,
    string GodotVersion,
    string Renderer,
    string GraphicsDriver,
    string GpuName,
    int ViewportWidth,
    int ViewportHeight,
    double SteadyFps,
    double EngineFps,
    string TextureMode,
    bool RemasteredOverlayEnabled,
    int TextureCount,
    int RemasteredTextureCount,
    string LightingPreset,
    string AnimationSourceMode,
    bool SilentAudio);

public sealed record BugReportReproContext(
    string MapName,
    float PosX, float PosY, float PosZ,
    float YawDegrees, float PitchDegrees,
    bool OnFloor, bool Crouching, bool Noclip,
    float VelX, float VelY, float VelZ,
    string ActiveSoundZone,
    string CliReproCommand)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BugReportCameraPose? ActiveCamera { get; init; }
}

public sealed record BugReportCameraPose(
    float PosX, float PosY, float PosZ,
    float YawDegrees, float PitchDegrees, float RollDegrees,
    float FovDegrees, bool IsPlayerCamera);

public sealed record BugReportRaycastHit(
    bool HasHit,
    float DistanceMeters,
    float HitX, float HitY, float HitZ,
    float NormalX, float NormalY, float NormalZ,
    string NodeName,
    string? ActorLabel,
    string? ClassName,
    int? ExportRef,
    string? MeshName,
    string? MaterialFullName,
    string? ShaderKind,
    string? BlendMode,
    string? TextureSourceStatus);

public sealed record BugReportPlayerVitals(
    float Health, float MaxHealth,
    float Eve, float MaxEve,
    int MedKits, int EveHypos,
    int Dollars, int Adam,
    int AudioDiariesFound,
    string ActiveHand,
    string ActiveWeapon,
    bool HasWrench, bool HasPistol, bool HasElectroBolt,
    string? ActivePlasmid,
    int PistolMag, int PistolReserve,
    IReadOnlyList<string> OwnedPlasmids);

public sealed record BugReportRuntimeFlags(
    bool MovementLocked,
    bool InputLocked,
    bool IsHudHidden,
    bool IsLetterboxed,
    float FadeAlpha,
    string? ActiveObjective,
    bool ObjectiveCompleted,
    string? ActiveSubtitle,
    string? ActiveTrainingTip,
    string? ActiveRadioLog,
    IReadOnlyList<string> ActiveCutsceneSequences,
    string? ActiveHandAttachment,
    IReadOnlyList<string> InsideTriggers,
    int FiredScriptActions,
    double ScriptTimeSeconds);

public sealed record NearbyDoorInfo(
    string Label, string ClassName, int ExportRef, float DistanceMeters, bool Locked, bool Open, float OpenFraction);

public sealed record NearbyInteractableInfo(
    string Label, string ClassName, int ExportRef, string Kind, float DistanceMeters, bool Collected, bool Destroyed, bool IsShockable);

public sealed record NearbyEnemyInfo(
    string Label, string ClassName, int ExportRef, string Archetype, string State,
    float Health, float MaxHealth, float DistanceMeters, bool IsDead, bool IsShocked, bool Visible);

public sealed record BugReportNearbyWorld(
    float RadiusMeters,
    IReadOnlyList<NearbyDoorInfo> Doors,
    IReadOnlyList<NearbyInteractableInfo> Interactables,
    IReadOnlyList<NearbyEnemyInfo> Enemies);

public sealed record BugReportSnapshot(
    DateTimeOffset CapturedAtUtc,
    string ReportFolderName,
    BugReportUserInput UserInput,
    BugReportSystemInfo System,
    BugReportReproContext Repro,
    BugReportRaycastHit Raycast,
    BugReportPlayerVitals Player,
    BugReportRuntimeFlags Runtime,
    BugReportNearbyWorld Nearby,
    DiagnosticEventHistory Events);

public sealed record BugReportSanitizerOptions(
    string? OriginalRoot = null,
    string? RemasteredRoot = null,
    string? UserDataRoot = null,
    IReadOnlyList<string>? ExtraRoots = null);

public static class BugReportFormatter
{
    private static readonly Regex SlugSeparators = new("[^a-zA-Z0-9]+", RegexOptions.CultureInvariant);
    private static readonly Regex FolderSeparators = new("[^a-zA-Z0-9_-]+", RegexOptions.CultureInvariant);
    private static readonly Regex ReservedFolderName = new(
        @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static string BuildCliReproCommand(
        string mapName, float posX, float posY, float posZ, float yawDegrees, float pitchDegrees, bool remasteredOverlay)
    {
        string basename = GetMapBasename(mapName);
        string textureMode = remasteredOverlay ? "remastered-overlay" : "original";
        return string.Create(CultureInfo.InvariantCulture,
            $"--map {basename} --camera-pos {NormalizeZero(posX, 0.005f):F2},{NormalizeZero(posY, 0.005f):F2},{NormalizeZero(posZ, 0.005f):F2} --camera-yaw {NormalizeZero(yawDegrees, 0.05f):F1} --camera-pitch {NormalizeZero(pitchDegrees, 0.05f):F1} --texture-mode {textureMode}");
    }

    internal static float NormalizeZero(float value, float epsilon) => MathF.Abs(value) < epsilon ? 0f : value;

    public static string BuildReportFolderName(DateTimeOffset timestamp, string mapName, string? title)
    {
        string basename = GetMapBasename(mapName);
        int extension = basename.LastIndexOf('.');
        string mapStem = BuildSlug(extension > 0 ? basename[..extension] : basename, 64, fallback: "map");
        string slug = BuildSlug(BugReportPathSanitizer.SanitizeText(title), 36, fallback: "report").ToLowerInvariant();
        return string.Create(CultureInfo.InvariantCulture, $"{timestamp.UtcDateTime:yyyy-MM-dd_HH-mm-ss}_{mapStem}_{slug}");
    }

    internal static string GetMapBasename(string? mapName)
    {
        if (mapName is null) return "";
        int separator = Math.Max(mapName.LastIndexOf('/'), mapName.LastIndexOf('\\'));
        if (separator < 0 && mapName.Length >= 2 && char.IsAsciiLetter(mapName[0]) && mapName[1] == ':')
            separator = 1;
        return mapName[(separator + 1)..];
    }

    internal static string GetSafeFolderSegment(string? folderName)
    {
        string segment = FolderSeparators.Replace(GetMapBasename(folderName), "-").Trim('-', '_');
        segment = segment[..Math.Min(128, segment.Length)];
        return segment.Length == 0 || ReservedFolderName.IsMatch(segment) ? "report" : segment;
    }

    private static string BuildSlug(string value, int limit, string fallback)
    {
        string slug = SlugSeparators.Replace(value, "-").Trim('-');
        slug = slug[..Math.Min(limit, slug.Length)].TrimEnd('-');
        return slug.Length == 0 ? fallback : slug;
    }
}

public static class BugReportPathSanitizer
{
    private const string RedactedPath = "<redacted-path>";
    private const string ProtectedUri = @"(?<uri>(?<![A-Za-z0-9+.-])(?:https?|res|user)://[^\s""'<>]*)";
    private const string ProfilePathPrefix = @"(?:[A-Za-z]:[\\/]Users[\\/]|/(?:home|Users)/)";
    private const string SpacedProfilePathStart =
        ProfilePathPrefix + @"[^\\/\s""'<>|)\]:]+(?:[ \t]+[^\\/\s""'<>|)\]:]+)+[\\/]";
    private const string PathStart =
        @"(?:[A-Za-z]:[\\/]|(?:[\\/]{2}[^\\/\s""'<>|)\]]+[\\/]|/(?:home|Users)/)(?=[^\s""'<>|)\]]))";
    private const RegexOptions PathOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex BareProfileDirectory = new(@"\A" + ProfilePathPrefix + @"[^\\/\r\n]+[\\/]*\z", PathOptions);
    private static readonly Regex AbsolutePaths = new(
        ProtectedUri +
        @"|(?<="")" + PathStart + @"[^""\r\n<>|]*(?="")" +
        @"|(?<=')" + PathStart + @"[^'\r\n<>|]*(?=')" +
        @"|(?<![A-Za-z0-9_])(?:" + SpacedProfilePathStart + "|" + PathStart + @")[^\s""'<>|)\]]*",
        PathOptions);

    public static string SanitizeText(string? input, BugReportSanitizerOptions? options = null) =>
        string.IsNullOrEmpty(input) ? string.Empty : new TextSanitizer(options).Apply(input);

    public static BugReportSnapshot SanitizeSnapshot(BugReportSnapshot snapshot, BugReportSanitizerOptions? options = null)
    {
        var sanitizer = new TextSanitizer(options);
        string Text(string value) => sanitizer.Apply(value);
        string? Optional(string? value) => value is null ? null : Text(value);

        return snapshot with
        {
            ReportFolderName = BugReportFormatter.GetSafeFolderSegment(sanitizer.ApplyBasename(snapshot.ReportFolderName)),
            UserInput = snapshot.UserInput with
            {
                Title = Text(snapshot.UserInput.Title),
                Comment = Text(snapshot.UserInput.Comment),
            },
            System = snapshot.System with
            {
                GitRevision = Text(snapshot.System.GitRevision),
                OsFamily = Text(snapshot.System.OsFamily),
                GodotVersion = Text(snapshot.System.GodotVersion),
                Renderer = Text(snapshot.System.Renderer),
                GraphicsDriver = Text(snapshot.System.GraphicsDriver),
                GpuName = Text(snapshot.System.GpuName),
                TextureMode = Text(snapshot.System.TextureMode),
                LightingPreset = Text(snapshot.System.LightingPreset),
                AnimationSourceMode = Text(snapshot.System.AnimationSourceMode),
            },
            Repro = snapshot.Repro with
            {
                MapName = sanitizer.ApplyBasename(snapshot.Repro.MapName, keepMapFilename: true),
                ActiveSoundZone = Text(snapshot.Repro.ActiveSoundZone),
                CliReproCommand = Text(snapshot.Repro.CliReproCommand),
            },
            Raycast = snapshot.Raycast with
            {
                NodeName = Text(snapshot.Raycast.NodeName),
                ActorLabel = Optional(snapshot.Raycast.ActorLabel),
                ClassName = Optional(snapshot.Raycast.ClassName),
                MeshName = Optional(snapshot.Raycast.MeshName),
                MaterialFullName = Optional(snapshot.Raycast.MaterialFullName),
                ShaderKind = Optional(snapshot.Raycast.ShaderKind),
                BlendMode = Optional(snapshot.Raycast.BlendMode),
                TextureSourceStatus = Optional(snapshot.Raycast.TextureSourceStatus),
            },
            Player = snapshot.Player with
            {
                ActiveHand = Text(snapshot.Player.ActiveHand),
                ActiveWeapon = Text(snapshot.Player.ActiveWeapon),
                ActivePlasmid = Optional(snapshot.Player.ActivePlasmid),
                OwnedPlasmids = snapshot.Player.OwnedPlasmids.Select(Text).ToArray(),
            },
            Runtime = snapshot.Runtime with
            {
                ActiveObjective = Optional(snapshot.Runtime.ActiveObjective),
                ActiveSubtitle = Optional(snapshot.Runtime.ActiveSubtitle),
                ActiveTrainingTip = Optional(snapshot.Runtime.ActiveTrainingTip),
                ActiveRadioLog = Optional(snapshot.Runtime.ActiveRadioLog),
                ActiveCutsceneSequences = snapshot.Runtime.ActiveCutsceneSequences.Select(Text).ToArray(),
                ActiveHandAttachment = Optional(snapshot.Runtime.ActiveHandAttachment),
                InsideTriggers = snapshot.Runtime.InsideTriggers.Select(Text).ToArray(),
            },
            Nearby = snapshot.Nearby with
            {
                Doors = snapshot.Nearby.Doors.Select(door => door with
                {
                    Label = Text(door.Label),
                    ClassName = Text(door.ClassName),
                }).ToArray(),
                Interactables = snapshot.Nearby.Interactables.Select(interactable => interactable with
                {
                    Label = Text(interactable.Label),
                    ClassName = Text(interactable.ClassName),
                    Kind = Text(interactable.Kind),
                }).ToArray(),
                Enemies = snapshot.Nearby.Enemies.Select(enemy => enemy with
                {
                    Label = Text(enemy.Label),
                    ClassName = Text(enemy.ClassName),
                    Archetype = Text(enemy.Archetype),
                    State = Text(enemy.State),
                }).ToArray(),
            },
            Events = new DiagnosticEventHistory(
                snapshot.Events.RecentScriptActions.Select(action => action with
                {
                    ScriptLabel = Text(action.ScriptLabel),
                    ActionClass = Text(action.ActionClass),
                    Summary = Text(action.Summary),
                }).ToArray(),
                snapshot.Events.RecentWorldMessages.Select(message => message with
                {
                    Kind = Text(message.Kind),
                    MessageClass = Text(message.MessageClass),
                    SenderLabel = Text(message.SenderLabel),
                    Summary = Text(message.Summary),
                }).ToArray(),
                snapshot.Events.UnimplementedActions.Select(action => action with
                {
                    ActionClass = Text(action.ActionClass),
                }).ToArray()),
        };
    }

    private sealed class TextSanitizer
    {
        private readonly Dictionary<string, string> _rootPlaceholders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Regex? _configuredPaths;
        private readonly string _userProfileRoot;
        private readonly Regex? _userProfilePaths;

        public TextSanitizer(BugReportSanitizerOptions? options)
        {
            var explicitRoots = new List<(string? Path, string Placeholder)>
            {
                (options?.OriginalRoot, "<original-root>"),
                (options?.RemasteredRoot, "<remastered-root>"),
                (options?.UserDataRoot, "<user-data>"),
            };
            if (options?.ExtraRoots is { } extraRoots)
                explicitRoots.AddRange(extraRoots.Select(path => ((string?)path, RedactedPath)));

            var patterns = new List<string>();
            AddRootPatterns(explicitRoots, patterns);
            AddRootPatterns(
            [
                (Environment.GetEnvironmentVariable("DEEPSEA_ORIGINAL_ROOT"), "<original-root>"),
                (Environment.GetEnvironmentVariable("DEEPSEA_REMASTERED_ROOT"), "<remastered-root>"),
            ], patterns);

            if (patterns.Count > 0)
            {
                _configuredPaths = new Regex(
                    ProtectedUri + @"|(?<![A-Za-z0-9_./\\-])(?:" + string.Join('|', patterns) +
                    @")(?=[\\/]|$|[\s""'<>|)\],:;!?}]|\.(?=$|\s))",
                    PathOptions);
            }

            _userProfileRoot = NormalizeRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (_userProfileRoot.Length > 0)
            {
                string profilePattern = Regex.Escape(_userProfileRoot).Replace("/", @"[\\/]", StringComparison.Ordinal);
                _userProfilePaths = new Regex(
                    ProtectedUri +
                    @"|(?<="")" + profilePattern + @"(?:[\\/][^""\r\n<>|]*)?(?="")" +
                    @"|(?<=')" + profilePattern + @"(?:[\\/][^'\r\n<>|]*)?(?=')" +
                    @"|(?<![A-Za-z0-9_./\\-])" + profilePattern +
                    @"(?:[\\/][^\s""'<>|)\]]*)?(?=$|[\s""'<>|)\],:;!?}]|\.(?=$|\s))",
                    PathOptions);
            }
        }

        public string Apply(string input)
        {
            var sanitized = _configuredPaths?.Replace(input, match =>
                match.Groups["uri"].Success
                    ? match.Value
                    : _rootPlaceholders.GetValueOrDefault(NormalizeRoot(match.Value), RedactedPath)) ?? input;
            if (_userProfilePaths is not null)
            {
                sanitized = _userProfilePaths.Replace(sanitized, match =>
                    match.Groups["uri"].Success ? match.Value : RedactedPath);
            }
            return AbsolutePaths.Replace(sanitized, match =>
                match.Groups["uri"].Success ? match.Value : RedactedPath);
        }

        public string ApplyBasename(string path, bool keepMapFilename = false)
        {
            string basename = BugReportFormatter.GetMapBasename(path);
            string normalized = NormalizeRoot(path);
            if ((!keepMapFilename || !basename.EndsWith(".bsm", StringComparison.OrdinalIgnoreCase)) &&
                (BareProfileDirectory.IsMatch(path.Trim()) || _rootPlaceholders.ContainsKey(normalized) ||
                 (_userProfileRoot.Length > 0 && string.Equals(normalized, _userProfileRoot, StringComparison.OrdinalIgnoreCase))))
            {
                return string.Empty;
            }

            return Apply(basename);
        }

        private void AddRootPatterns(IEnumerable<(string? Path, string Placeholder)> roots, List<string> patterns)
        {
            foreach (var (path, placeholder) in roots
                         .Select(root => (Path: NormalizeRoot(root.Path), root.Placeholder))
                         .OrderByDescending(root => root.Path.Length))
            {
                if (path.Length > 0 && _rootPlaceholders.TryAdd(path, placeholder))
                    patterns.Add(Regex.Escape(path).Replace("/", @"[\\/]", StringComparison.Ordinal));
            }
        }

        private static string NormalizeRoot(string? path) =>
            path?.Trim().Replace('\\', '/').TrimEnd('/') ?? string.Empty;
    }
}

public static class BugReportMarkdownBuilder
{
    public const string DefaultRepositoryUrl = "https://github.com/FrostySL/deep-sea-runtime";
    public const int DefaultMaxIssueUrlLength = 4000;
    public const int MinGitHubTitleLength = 3;
    public const int MinGitHubCommentLength = 5;

    public static bool IsReadyForGitHubIssue(string? title, string? comment) =>
        (title?.Trim().Length ?? 0) >= MinGitHubTitleLength &&
        (comment?.Trim().Length ?? 0) >= MinGitHubCommentLength;

    public static string GetGitHubGameDataOption(bool remasteredOverlay) => GameData(remasteredOverlay);

    private static readonly JsonSerializerOptions DiagnosticsJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string BuildMarkdown(BugReportSnapshot snapshot, BugReportSanitizerOptions? sanitizerOptions = null)
    {
        snapshot = BugReportPathSanitizer.SanitizeSnapshot(snapshot, sanitizerOptions);
        var markdown = new StringBuilder("# Bug report\n\n## Summary / Observed Result\n\n");
        var input = snapshot.UserInput;
        var system = snapshot.System;
        var repro = snapshot.Repro;
        var hit = snapshot.Raycast;
        var player = snapshot.Player;
        var runtime = snapshot.Runtime;

        Field("Title", input.Title);
        Field("Category", BugReportMetadata.GetDisplayName(input.Category));
        Field("Severity", BugReportMetadata.GetDisplayName(input.Severity));
        Field("Captured at (UTC)", snapshot.CapturedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Field("Report folder", snapshot.ReportFolderName);
        Field("Save snapshot requested", input.IncludeSaveSnapshot);
        if (!string.IsNullOrWhiteSpace(input.Comment))
            AppendCodeBlock(markdown, input.Comment, "text");
        markdown.Append("\n![Screenshot](screenshot.png)\n\n## Environment & Build Context\n\n");

        Field("Runtime revision", system.GitRevision);
        Field("OS family", system.OsFamily);
        Field("Godot version", system.GodotVersion);
        Field("Renderer", system.Renderer);
        Field("Graphics driver", system.GraphicsDriver);
        Field("GPU", system.GpuName);
        Field("Viewport", FormattableString.Invariant($"{system.ViewportWidth} × {system.ViewportHeight}"));
        Field("Steady / engine FPS", FormattableString.Invariant($"{system.SteadyFps:F1} / {system.EngineFps:F1}"));
        Field("Game data and textures", GameData(system.RemasteredOverlayEnabled));
        Field("Texture mode", system.TextureMode);
        Field("Texture / Remastered texture count",
            FormattableString.Invariant($"{system.TextureCount} / {system.RemasteredTextureCount}"));
        Field("Lighting preset", system.LightingPreset);
        Field("Animation source mode", system.AnimationSourceMode);
        Field("Silent audio", system.SilentAudio);

        markdown.Append("\n## Reproduction Context\n\n");
        Field("Affected map", repro.MapName);
        Field("Position (m)", Vector(repro.PosX, repro.PosY, repro.PosZ));
        Field("Yaw / pitch (degrees)", FormattableString.Invariant(
            $"{BugReportFormatter.NormalizeZero(repro.YawDegrees, 0.05f):F1} / {BugReportFormatter.NormalizeZero(repro.PitchDegrees, 0.05f):F1}"));
        Field("On floor", repro.OnFloor);
        Field("Crouching", repro.Crouching);
        Field("Noclip", repro.Noclip);
        Field("Velocity (m/s)", Vector(repro.VelX, repro.VelY, repro.VelZ));
        Field("Active sound zone", repro.ActiveSoundZone);
        AppendCodeBlock(markdown, repro.CliReproCommand);

        if (repro.ActiveCamera is { } camera)
        {
            markdown.Append("\n## Active viewport camera\n\n");
            Field("World position (m)", Vector(camera.PosX, camera.PosY, camera.PosZ));
            Field("Yaw / pitch / roll (degrees, YXZ)", FormattableString.Invariant(
                $"{camera.YawDegrees:F2} / {camera.PitchDegrees:F2} / {camera.RollDegrees:F2}"));
            Field("FOV (degrees)", camera.FovDegrees);
            Field("Using player camera", camera.IsPlayerCamera);
            markdown.Append("\nThe command above places the player. Camera effects can change the view.\n");
        }

        markdown.Append("\n## Crosshair Raycast Inspector\n\n");
        Field("Hit", hit.HasHit);
        if (hit.HasHit)
        {
            Field("Distance (m)", hit.DistanceMeters);
            Field("Hit position (m)", Vector(hit.HitX, hit.HitY, hit.HitZ));
            Field("Hit normal", Vector(hit.NormalX, hit.NormalY, hit.NormalZ));
            Field("Node", hit.NodeName);
            Field("Actor", hit.ActorLabel);
            Field("Class", hit.ClassName);
            Field("Export reference", hit.ExportRef);
            Field("Mesh", hit.MeshName);
            Field("Material", hit.MaterialFullName);
            Field("Shader", hit.ShaderKind);
            Field("Blend mode", hit.BlendMode);
            Field("Texture source", hit.TextureSourceStatus);
        }

        BeginDetails("Gameplay / Inventory / Cutscene State");
        Field("Health", FormattableString.Invariant($"{player.Health} / {player.MaxHealth}"));
        Field("EVE", FormattableString.Invariant($"{player.Eve} / {player.MaxEve}"));
        Field("Medkits", player.MedKits);
        Field("EVE hypos", player.EveHypos);
        Field("Dollars", player.Dollars);
        Field("ADAM", player.Adam);
        Field("Audio diaries found", player.AudioDiariesFound);
        Field("Active hand", player.ActiveHand);
        Field("Active weapon", player.ActiveWeapon);
        Field("Has wrench", player.HasWrench);
        Field("Has pistol", player.HasPistol);
        Field("Has Electro Bolt", player.HasElectroBolt);
        Field("Active plasmid", player.ActivePlasmid);
        Field("Pistol magazine / reserve", FormattableString.Invariant($"{player.PistolMag} / {player.PistolReserve}"));
        Field("Owned plasmids", string.Join(", ", player.OwnedPlasmids));
        Field("Movement locked", runtime.MovementLocked);
        Field("Input locked", runtime.InputLocked);
        Field("HUD hidden", runtime.IsHudHidden);
        Field("Letterboxed", runtime.IsLetterboxed);
        Field("Fade alpha", runtime.FadeAlpha);
        Field("Active objective", runtime.ActiveObjective);
        Field("Objective completed", runtime.ObjectiveCompleted);
        Field("Active subtitle", runtime.ActiveSubtitle);
        Field("Active training tip", runtime.ActiveTrainingTip);
        Field("Active radio log", runtime.ActiveRadioLog);
        Field("Active cutscene sequences", string.Join(", ", runtime.ActiveCutsceneSequences));
        Field("Active hand attachment", runtime.ActiveHandAttachment);
        Field("Inside triggers", string.Join(", ", runtime.InsideTriggers));
        Field("Fired script actions", runtime.FiredScriptActions);
        Field("Script time (s)", runtime.ScriptTimeSeconds);
        EndDetails();

        BeginDetails("Nearby World Objects (≤ 12 m)");
        float radius = Math.Min(12, snapshot.Nearby.RadiusMeters);
        Field("Reported radius (m)", radius);
        markdown.Append("\n#### Doors\n\n");
        TableHeader("Label", "Class", "Export", "Distance (m)", "Locked", "Open", "Open fraction");
        foreach (var door in snapshot.Nearby.Doors.Where(door => door.DistanceMeters <= radius))
            TableRow(door.Label, door.ClassName, door.ExportRef, door.DistanceMeters, door.Locked, door.Open, door.OpenFraction);
        markdown.Append("\n#### Interactables\n\n");
        TableHeader("Label", "Class", "Export", "Kind", "Distance (m)", "Collected", "Destroyed", "Shockable");
        foreach (var item in snapshot.Nearby.Interactables.Where(item => item.DistanceMeters <= radius))
            TableRow(item.Label, item.ClassName, item.ExportRef, item.Kind, item.DistanceMeters, item.Collected,
                item.Destroyed, item.IsShockable);
        markdown.Append("\n#### Enemies\n\n");
        TableHeader("Label", "Class", "Export", "Archetype", "State", "Health", "Max health", "Distance (m)",
            "Dead", "Shocked", "Visible");
        foreach (var enemy in snapshot.Nearby.Enemies.Where(enemy => enemy.DistanceMeters <= radius))
            TableRow(enemy.Label, enemy.ClassName, enemy.ExportRef, enemy.Archetype, enemy.State, enemy.Health,
                enemy.MaxHealth, enemy.DistanceMeters, enemy.IsDead, enemy.IsShocked, enemy.Visible);
        EndDetails();

        BeginDetails("Recent Script Actions");
        TableHeader("Time (s)", "Script", "Script export", "Action export", "Action class", "Summary");
        foreach (var action in snapshot.Events.RecentScriptActions)
            TableRow(action.TimeSeconds, action.ScriptLabel, action.ScriptRef, action.ActionRef, action.ActionClass, action.Summary);
        EndDetails();

        BeginDetails("Recent World Messages & Toasts");
        TableHeader("Time (s)", "Kind", "Class", "Sender", "Summary");
        foreach (var message in snapshot.Events.RecentWorldMessages)
            TableRow(message.TimeSeconds, message.Kind, message.MessageClass, message.SenderLabel, message.Summary);
        EndDetails();

        BeginDetails("Unimplemented Actions");
        TableHeader("Action class", "Count", "First time (s)", "Last time (s)", "Sample script export", "Sample action export");
        foreach (var action in snapshot.Events.UnimplementedActions)
            TableRow(action.ActionClass, action.Count, action.FirstTimeSeconds, action.LastTimeSeconds,
                action.SampleScriptRef, action.SampleActionRef);
        EndDetails();

        return markdown.ToString();

        void Field(string label, object? value) =>
            markdown.Append("- **").Append(label).Append("** ").Append(FormatValue(value)).Append('\n');

        void BeginDetails(string summary) =>
            markdown.Append("\n<details><summary>").Append(summary).Append("</summary>\n\n");

        void EndDetails() => markdown.Append("\n</details>\n");

        void TableHeader(params string[] labels)
        {
            markdown.Append("| ").AppendJoin(" | ", labels).Append(" |\n");
            markdown.Append('|');
            foreach (string _ in labels)
                markdown.Append(" --- |");
            markdown.Append('\n');
        }

        void TableRow(params object?[] values) =>
            markdown.Append("| ").AppendJoin(" | ", values.Select(value =>
                FormatValue(value).Replace("|", "\\|", StringComparison.Ordinal))).Append(" |\n");
    }

    public static string SerializeDiagnosticsJson(BugReportSnapshot snapshot, BugReportSanitizerOptions? sanitizerOptions = null)
    {
        snapshot = BugReportPathSanitizer.SanitizeSnapshot(snapshot, sanitizerOptions);
        return JsonSerializer.Serialize(snapshot, DiagnosticsJsonOptions).ReplaceLineEndings("\n");
    }

    public static string BuildGitHubIssueUrl(
        BugReportSnapshot snapshot,
        BugReportSanitizerOptions? sanitizerOptions = null,
        string repositoryBaseUrl = DefaultRepositoryUrl,
        int maxUrlLength = DefaultMaxIssueUrlLength)
    {
        snapshot = BugReportPathSanitizer.SanitizeSnapshot(snapshot, sanitizerOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryBaseUrl);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUrlLength);

        var input = snapshot.UserInput;
        var system = snapshot.System;
        string gameData = GameData(system.RemasteredOverlayEnabled);
        string rawTitle = string.IsNullOrWhiteSpace(input.Title)
            ? $"{snapshot.Repro.MapName}: {BugReportMetadata.GetDisplayName(input.Category)}"
            : input.Title;
        string title = rawTitle.StartsWith("[Bug] ", StringComparison.Ordinal) ? rawTitle : $"[Bug] {rawTitle}";
        string observed = BuildIssueObservedResult(snapshot, gameData);
        string logs = BuildIssueLogs(snapshot.Events);
        string environment = $"{system.OsFamily}, Godot {system.GodotVersion}, {system.Renderer}, " +
            $"{system.GpuName}, driver {system.GraphicsDriver}";
        string endpoint = repositoryBaseUrl.TrimEnd('/') + "/issues/new?template=bug_report.yml";
        (string Key, string Value)[] fields =
        [
            ("title", title),
            ("revision", system.GitRevision),
            ("environment", environment),
            ("maps", snapshot.Repro.MapName),
            ("game_data", gameData),
            ("steps", snapshot.Repro.CliReproCommand),
            ("actual", observed),
            ("logs", logs),
        ];
        string[] encoded = fields.Select(field => Uri.EscapeDataString(field.Value)).ToArray();
        int fixedLength = endpoint.Length + fields.Sum(field => field.Key.Length + 2);
        long length = fixedLength + encoded.Sum(value => (long)value.Length);
        if (length > maxUrlLength)
        {
            const string note = "See local report.md.";
            string encodedNote = Uri.EscapeDataString(note);
            const int logsIndex = 7;
            const int gameDataIndex = 4;
            const string encodedSeparator = "%0A%0A";
            // These fixed parameters preserve the form mapping and the local report reference.
            if (fixedLength + (long)encoded[gameDataIndex].Length + encodedNote.Length > maxUrlLength)
                throw new ArgumentOutOfRangeException(nameof(maxUrlLength), maxUrlLength,
                    "The issue URL limit is smaller than the template URL with its required fields and local report note.");

            int logSuffixLength = encodedNote.Length;
            if (encoded[logsIndex].Length > 0)
                logSuffixLength += encodedSeparator.Length;
            long excess = length + logSuffixLength - maxUrlLength;
            foreach (int index in new[] { logsIndex, 6, 5, 2, 0, 1, 3 })
            {
                if (excess <= 0)
                    break;

                int previousLength = encoded[index].Length;
                int fieldBudget = (int)Math.Max(0, previousLength - excess);
                encoded[index] = EscapePrefix(fields[index].Value, fieldBudget);
                excess -= previousLength - encoded[index].Length;
                if (index == logsIndex && previousLength > 0 && encoded[index].Length == 0)
                    excess -= encodedSeparator.Length;
            }

            encoded[logsIndex] = encoded[logsIndex].Length == 0
                ? encodedNote
                : encoded[logsIndex] + encodedSeparator + encodedNote;
        }

        var url = new StringBuilder(endpoint);
        for (int i = 0; i < fields.Length; i++)
            url.Append('&').Append(fields[i].Key).Append('=').Append(encoded[i]);
        return url.ToString();
    }

    private static string GameData(bool remasteredOverlay) => remasteredOverlay
        ? "Original (2007) with the Remastered texture overlay"
        : "Original (2007) with original textures";

    private static string Vector(float x, float y, float z) => FormattableString.Invariant(
        $"{BugReportFormatter.NormalizeZero(x, 0.005f):F2}, {BugReportFormatter.NormalizeZero(y, 0.005f):F2}, {BugReportFormatter.NormalizeZero(z, 0.005f):F2}");

    private static string FormatValue(object? value)
    {
        if (value is bool flag)
            return flag ? "Yes" : "No";

        string? text = value switch
        {
            float single => BugReportFormatter.NormalizeZero(single, 0.005f).ToString("0.##", CultureInfo.InvariantCulture),
            double dbl => (Math.Abs(dbl) < 0.005 ? 0.0 : dbl).ToString("0.##", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
        if (string.IsNullOrWhiteSpace(text))
            return "—";

        string line = text.ReplaceLineEndings(" ");
        string fence = BacktickFence(line, 1);
        return fence.Length == 1 && line.AsSpan().Trim().Length == line.Length
            ? fence + line + fence
            : fence + " " + line + " " + fence;
    }

    private static void AppendCodeBlock(StringBuilder markdown, string value, string language = "")
    {
        string text = value.ReplaceLineEndings("\n");
        string fence = BacktickFence(text, 3);
        markdown.Append('\n').Append(fence).Append(language).Append('\n').Append(text);
        if (!text.EndsWith('\n'))
            markdown.Append('\n');
        markdown.Append(fence).Append('\n');
    }

    private static string BacktickFence(string text, int minimum)
    {
        int longestRun = 0;
        int run = 0;
        foreach (char character in text)
        {
            run = character == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }
        return new string('`', Math.Max(minimum, longestRun + 1));
    }

    private static string BuildIssueObservedResult(BugReportSnapshot snapshot, string gameData)
    {
        var input = snapshot.UserInput;
        var hit = snapshot.Raycast;
        var runtime = snapshot.Runtime;
        var repro = snapshot.Repro;
        var observed = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(input.Comment))
            observed.Append(input.Comment.TrimEnd()).Append("\n\n");

        observed.Append(CultureInfo.InvariantCulture,
            $"Category: {BugReportMetadata.GetDisplayName(input.Category)} | Severity: {BugReportMetadata.GetDisplayName(input.Severity)}\n");
        observed.Append(CultureInfo.InvariantCulture, $"Textures: {gameData}\n");

        if (hit.HasHit)
        {
            string actor = !string.IsNullOrWhiteSpace(hit.ActorLabel) ? hit.ActorLabel : hit.NodeName;
            string cls = !string.IsNullOrWhiteSpace(hit.ClassName) ? hit.ClassName : "Unknown";
            string dist = BugReportFormatter.NormalizeZero(hit.DistanceMeters, 0.005f).ToString("0.##", CultureInfo.InvariantCulture);
            observed.Append(CultureInfo.InvariantCulture, $"Crosshair: {actor} ({cls}, {dist} m)");
            if (!string.IsNullOrWhiteSpace(hit.MeshName))
                observed.Append(CultureInfo.InvariantCulture, $" | Mesh: {hit.MeshName}");
            if (!string.IsNullOrWhiteSpace(hit.MaterialFullName))
            {
                observed.Append(CultureInfo.InvariantCulture, $" | Material: {hit.MaterialFullName}");
                if (!string.IsNullOrWhiteSpace(hit.ShaderKind) || !string.IsNullOrWhiteSpace(hit.TextureSourceStatus))
                    observed.Append(CultureInfo.InvariantCulture,
                        $" ({hit.ShaderKind ?? "Unknown"}, {hit.BlendMode ?? "Unknown"}, {hit.TextureSourceStatus ?? "Unknown"})");
            }
            observed.Append('\n');
        }
        else
        {
            observed.Append("Crosshair: No hit\n");
        }

        string soundZone = string.IsNullOrWhiteSpace(repro.ActiveSoundZone) ? "none" : repro.ActiveSoundZone;
        observed.Append(CultureInfo.InvariantCulture,
            $"State: SoundZone={soundZone}, MovementLocked={(runtime.MovementLocked ? "Yes" : "No")}, InputLocked={(runtime.InputLocked ? "Yes" : "No")}, Noclip={(repro.Noclip ? "Yes" : "No")}\n\n");
        observed.Append("Attach screenshot.png from the local report folder in the Screenshot field below before submitting.");
        return observed.ToString();
    }

    private static string BuildIssueLogs(DiagnosticEventHistory events)
    {
        const int maxUnimplemented = 5;
        const int maxMessages = 8;
        const int maxActions = 12;

        var lines = new List<string>();
        foreach (var item in events.UnimplementedActions.Take(maxUnimplemented))
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Unimplemented {item.ActionClass} ({item.Count} occurrences)"));

        for (int i = events.RecentWorldMessages.Count - 1; i >= 0 && i >= events.RecentWorldMessages.Count - maxMessages; i--)
        {
            var item = events.RecentWorldMessages[i];
            string label = !string.IsNullOrWhiteSpace(item.MessageClass)
                ? (!string.IsNullOrWhiteSpace(item.SenderLabel) ? $"{item.MessageClass} ({item.SenderLabel})" : item.MessageClass)
                : item.Kind;
            string detail = string.IsNullOrWhiteSpace(item.Summary) ? string.Empty : $": {item.Summary}";
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"[{item.TimeSeconds:F2}s] {label}{detail}"));
        }

        for (int i = events.RecentScriptActions.Count - 1; i >= 0 && i >= events.RecentScriptActions.Count - maxActions; i--)
        {
            var item = events.RecentScriptActions[i];
            string script = string.IsNullOrWhiteSpace(item.ScriptLabel) ? string.Empty : $" ({item.ScriptLabel})";
            string detail = string.IsNullOrWhiteSpace(item.Summary) ? string.Empty : $": {item.Summary}";
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"[{item.TimeSeconds:F2}s] {item.ActionClass}{script}{detail}"));
        }

        return lines.Count > 0 ? string.Join('\n', lines) : "No recent runtime events were captured.";
    }

    private static string EscapePrefix(string value, int budget)
    {
        if (budget <= 0 || value.Length == 0)
            return string.Empty;

        if (value.Contains('\n', StringComparison.Ordinal))
        {
            string[] lines = value.Split('\n');
            var kept = new StringBuilder(budget);
            const string encodedNewline = "%0A";
            for (int i = 0; i < lines.Length; i++)
            {
                string encodedLine = Uri.EscapeDataString(lines[i]);
                int needed = encodedLine.Length + (kept.Length > 0 ? encodedNewline.Length : 0);
                if (needed > budget - kept.Length)
                    break;
                if (kept.Length > 0)
                    kept.Append(encodedNewline);
                kept.Append(encodedLine);
            }
            if (kept.Length > 0)
                return kept.ToString();
        }

        var prefix = new StringBuilder(budget);
        Span<char> buffer = stackalloc char[2];
        foreach (Rune rune in value.EnumerateRunes())
        {
            int length = rune.EncodeToUtf16(buffer);
            string encodedRune = Uri.EscapeDataString(buffer[..length].ToString());
            if (encodedRune.Length > budget - prefix.Length)
                break;
            prefix.Append(encodedRune);
        }
        return prefix.ToString();
    }
}
