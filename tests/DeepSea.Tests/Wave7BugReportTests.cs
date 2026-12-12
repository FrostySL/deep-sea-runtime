using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepSea.Core;

namespace DeepSea.Tests;

internal static class Wave7BugReportTests
{
    private const string WinProfileSegment = "Users";
    private const string UnixHomeSegment = "home";
    private static readonly string PrivateProfileRoot = string.Join('\\', "Z:", WinProfileSegment, "SyntheticReporter");
    private static readonly string PrivatePath = string.Join('\\', PrivateProfileRoot, "fixture.txt");
    private const string MaterialName = "FX_tex.SurfaceTension_Shader";
    private const string RepositoryUrl = BugReportMarkdownBuilder.DefaultRepositoryUrl;
    private static readonly DateTimeOffset CaptureTime = new(2026, 2, 1, 11, 23, 45, TimeSpan.Zero);

    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckMetadata(check);
        CheckEventHistory(check);
        CheckPathSanitizer(check);
        CheckFormatting(check);
        CheckReportArtifacts(check);
        CheckGitHubIssueUrl(check);
    }

    private static void CheckMetadata(Action<string, bool, string?> check)
    {
        check("wave7_bug_report_category_names", BugReportMetadata.Categories.SequenceEqual(Enum.GetValues<BugReportCategory>()) &&
            BugReportMetadata.Categories.Select(BugReportMetadata.GetDisplayName).SequenceEqual(
                ["Visual / Lighting / Material", "Gameplay / Script / Cutscene", "Physics / Collision / Stuck",
                 "Combat / AI", "Controls / HUD", "Audio", "Other"]), null);
        check("wave7_bug_report_severity_names", BugReportMetadata.Severities.SequenceEqual(Enum.GetValues<BugReportSeverity>()) &&
            BugReportMetadata.Severities.Select(BugReportMetadata.GetDisplayName).SequenceEqual(
                ["Blocker / Softlock", "Major", "Minor / Polish"]), null);
    }

    private static void CheckEventHistory(Action<string, bool, string?> check)
    {
        var buffer = new DiagnosticEventRingBuffer();
        for (int i = 0; i < 32; i++)
        {
            buffer.RecordScriptAction(i, 1, "Fixture script", i, "ActionTest", "Script summary");
            buffer.RecordWorldMessage(i, "Toast", "MessageTest", "Fixture sender", "World summary");
        }

        var bounded = buffer.CaptureSnapshot();
        check("wave7_bug_report_event_history_evicts_oldest",
            bounded.RecentScriptActions.Select(action => action.ActionRef).SequenceEqual(Enumerable.Range(2, 30)) &&
            bounded.RecentWorldMessages.Select(message => message.TimeSeconds).SequenceEqual(Enumerable.Range(12, 20).Select(i => (double)i)),
            null);

        var small = new DiagnosticEventRingBuffer(scriptActionCapacity: 1, worldMessageCapacity: 2);
        for (int i = 0; i < 3; i++)
        {
            small.RecordScriptAction(i, 1, "Fixture script", i, "ActionTest", "Script summary");
            small.RecordWorldMessage(i, "Toast", "MessageTest", "Fixture sender", "World summary");
        }

        var custom = small.CaptureSnapshot();
        check("wave7_bug_report_event_history_respects_custom_capacity", custom.RecentScriptActions is [{ ActionRef: 2 }] &&
            custom.RecentWorldMessages is [{ TimeSeconds: 1 }, { TimeSeconds: 2 }], null);

        buffer.RecordUnimplementedAction(32, 123, 456, "ActionFixture");
        buffer.RecordUnimplementedAction(33, 321, 654, "actionfixture");
        var deduplicated = buffer.CaptureSnapshot();
        check("wave7_bug_report_event_history_deduplicates_case_insensitively", deduplicated.UnimplementedActions is
            [{ Count: 2, FirstTimeSeconds: 32, LastTimeSeconds: 33, SampleScriptRef: 123, SampleActionRef: 456 }], null);
        for (int i = 0; i < 260; i++)
            buffer.RecordUnimplementedAction(34 + i, 1, i, $"ActionOther{i}");

        buffer.RecordUnimplementedAction(300, 321, 654, "ACTIONFIXTURE");
        var saturated = buffer.CaptureSnapshot();
        check("wave7_bug_report_event_history_bounds_distinct_unimplemented_actions",
            saturated.UnimplementedActions.Count == 256 &&
            saturated.UnimplementedActions.Any(action => action.ActionClass == "ActionFixture" && action.Count == 3 &&
                action.LastTimeSeconds == 300), null);
        buffer.Clear();
        check("wave7_bug_report_event_history_clears_and_keeps_captured_snapshots",
            buffer.CaptureSnapshot() is { RecentScriptActions.Count: 0, RecentWorldMessages.Count: 0, UnimplementedActions.Count: 0 } &&
            bounded.RecentScriptActions.Count == 30 && deduplicated.UnimplementedActions is [{ Count: 2 }], null);

        var args = new Dictionary<string, object?>
        {
            ["Duration"] = 1.25f,
            ["Tag"] = "First line\r\n" + new string('x', 240),
            ["parentScript"] = 4037,
            ["parentScript_Name"] = "Script126",
            ["Data"] = new[] { "BUFFER_SENTINEL" }
        };
        string summary = DiagnosticEventRingBuffer.FormatActionSummary(new WorldActionRequest(0, 1, 2, "ActionTest", args, [3, 4]));
        check("wave7_bug_report_action_summary_is_compact",
            summary.Length is > 0 and <= 140 && !summary.Contains('\r') && !summary.Contains('\n') &&
            !summary.Contains("BUFFER_SENTINEL", StringComparison.Ordinal) &&
            !summary.Contains("parentScript", StringComparison.OrdinalIgnoreCase), summary);
    }

    private static void CheckPathSanitizer(Action<string, bool, string?> check)
    {
        var options = new BugReportSanitizerOptions(@"Z:\fixture\install", @"z:\fixture\install\Overlay Library",
            "/fixture/user", ["/fixture/extra"]);
        const string explicitPaths = """
            z:/Fixture/INSTALL/1-Welcome.bsm Z:/Fixture/Install/overlay library/fx.utx
            /fixture/user/snapshot.json /Fixture/Extra/extra.txt
            """;
        string explicitResult = BugReportPathSanitizer.SanitizeText(explicitPaths, options);
        check("wave7_bug_report_sanitizer_replaces_longest_explicit_root_first",
            explicitResult.Contains("<original-root>/1-Welcome.bsm", StringComparison.Ordinal) &&
            explicitResult.Contains("<remastered-root>/fx.utx", StringComparison.Ordinal) &&
            explicitResult.Contains("<user-data>/snapshot.json", StringComparison.Ordinal) &&
            explicitResult.Contains("<redacted-path>/extra.txt", StringComparison.Ordinal), explicitResult);

        string[] variables = ["DEEPSEA_ORIGINAL_ROOT", "DEEPSEA_REMASTERED_ROOT"];
        string?[] saved = variables.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            string[] roots = ["/fixture/env-original", "/fixture/env-remastered"];
            for (int i = 0; i < variables.Length; i++)
                Environment.SetEnvironmentVariable(variables[i], roots[i]);

            string envResult = BugReportPathSanitizer.SanitizeText(string.Join(' ', roots.Select(root => root + "/sample.bin")), options);
            check("wave7_bug_report_sanitizer_reads_environment_roots",
                envResult == "<original-root>/sample.bin <remastered-root>/sample.bin", envResult);
        }
        finally
        {
            for (int i = 0; i < variables.Length; i++)
                Environment.SetEnvironmentVariable(variables[i], saved[i]);
        }

        string[] privatePaths =
        [
            PrivatePath,
            string.Join('/', "Z:", WinProfileSegment, "ExampleWindows", "cache.log"),
            "/" + string.Join('/', UnixHomeSegment, "examplelinux", "runtime.log"),
            "/" + string.Join('/', WinProfileSegment, "examplemac", "replay.json"),
            @"\\fictional-server\test-share\capture.log",
            @"Y:\FixtureGame\textures.tfc"
        ];
        string genericResult = BugReportPathSanitizer.SanitizeText(string.Join(' ', privatePaths));
        check("wave7_bug_report_sanitizer_redacts_absolute_paths",
            genericResult.Split(' ').SequenceEqual(Enumerable.Repeat("<redacted-path>", privatePaths.Length)), genericResult);
        string quotedWinPath = string.Join('\\', "Z:", WinProfileSegment, "Synthetic Reporter", "private report.txt");
        string quotedUnixPath = "/" + string.Join('/', UnixHomeSegment, "synthetic reporter", "private report.txt");
        string quotedPaths = $"\"{quotedWinPath}\" '{quotedUnixPath}'";
        string quotedResult = BugReportPathSanitizer.SanitizeText(quotedPaths);
        check("wave7_bug_report_sanitizer_redacts_quoted_paths_with_spaces",
            quotedResult == "\"<redacted-path>\" '<redacted-path>'", quotedResult);

        string preserved = $"{MaterialName} 1-Welcome.bsm res://{string.Join('/', "Scenes", WinProfileSegment, "fixture", "World.tscn")} " +
            $"user://{string.Join('/', "Reports", UnixHomeSegment, "fixture", "report.md")} " +
            $"{RepositoryUrl}/{string.Join('/', "blob", "main", WinProfileSegment, "fixture", "repro.md")}";
        check("wave7_bug_report_sanitizer_preserves_game_identifiers_and_uris",
            BugReportPathSanitizer.SanitizeText(preserved) == preserved, null);

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            string privateUnderProfile = Path.Combine(userProfile, "PrivateSubdir", "secret-notes.txt");
            string userDataUnderProfile = Path.Combine(userProfile, "DeepSeaSyntheticUserData");
            string userDataFile = Path.Combine(userDataUnderProfile, "report.json");
            var profileOptions = new BugReportSanitizerOptions(UserDataRoot: userDataUnderProfile);
            string profileSanitized = BugReportPathSanitizer.SanitizeText(
                $"Leaked {privateUnderProfile} vs user {userDataFile}", profileOptions);
            check("wave7_bug_report_sanitizer_redacts_current_user_profile_subpaths",
                profileSanitized.Contains("Leaked <redacted-path> vs user <user-data>", StringComparison.Ordinal) &&
                !profileSanitized.Contains("PrivateSubdir", StringComparison.OrdinalIgnoreCase) &&
                !profileSanitized.Contains("secret-notes.txt", StringComparison.OrdinalIgnoreCase), profileSanitized);
        }
    }

    private static void CheckFormatting(Action<string, bool, string?> check)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string command = BugReportFormatter.BuildCliReproCommand(
                @"Z:\FixtureGame\Maps\1-Welcome.bsm", 1.25f, -2.5f, 3.75f, 4.5f, -5.26f, true);
            check("wave7_bug_report_cli_uses_invariant_numbers_and_map_basename",
                command == "--map 1-Welcome.bsm --camera-pos 1.25,-2.50,3.75 --camera-yaw 4.5 --camera-pitch -5.3 --texture-mode remastered-overlay",
                command);
            string original = BugReportFormatter.BuildCliReproCommand("/fixture/0-Lighthouse.bsm", -0f, 0, 0, -0f, -0.01f, false);
            check("wave7_bug_report_cli_selects_original_texture_mode",
                original.StartsWith("--map 0-Lighthouse.bsm --camera-pos 0.00,0.00,0.00 --camera-yaw 0.0 --camera-pitch 0.0 ", StringComparison.Ordinal) &&
                original.EndsWith(" --texture-mode original", StringComparison.Ordinal), original);

            string folder = BugReportFormatter.BuildReportFolderName(CaptureTime, @"Z:\FixtureGame\1-Medical.bsm",
                "../ " + new string('A', 50) + " Bad: Fixture");
            string fallback = BugReportFormatter.BuildReportFolderName(CaptureTime, "1-Medical.bsm", " ");
            check("wave7_bug_report_folder_slugs_are_safe_and_bounded",
                folder.StartsWith("2026-02-01_11-23-45_1-Medical_", StringComparison.OrdinalIgnoreCase) &&
                folder.EndsWith("_" + new string('a', 36), StringComparison.Ordinal) && IsSingleFolderSegment(folder) &&
                fallback.EndsWith("_report", StringComparison.Ordinal), folder);

            string privateTitleFolder = BugReportFormatter.BuildReportFolderName(CaptureTime, "1-Medical.bsm",
                "Fixture path " + PrivatePath);
            check("wave7_bug_report_folder_slug_redacts_paths_in_raw_title",
                IsSingleFolderSegment(privateTitleFolder) &&
                !privateTitleFolder.Contains("SyntheticReporter", StringComparison.OrdinalIgnoreCase), privateTitleFolder);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static void CheckReportArtifacts(Action<string, bool, string?> check)
    {
        var snapshot = BuildSnapshot(PrivatePath);
        snapshot = snapshot with { UserInput = snapshot.UserInput with { Comment = snapshot.UserInput.Comment + "\r\nNext line\rLast line" } };
        var sanitized = BugReportPathSanitizer.SanitizeSnapshot(snapshot);
        check("wave7_bug_report_sanitizer_walks_nested_fields",
            IsSingleFolderSegment(sanitized.ReportFolderName) && sanitized.Repro.MapName == "1-Welcome.bsm" &&
            sanitized.Raycast.MaterialFullName == MaterialName &&
            !JsonSerializer.Serialize(sanitized).Contains("SyntheticReporter", StringComparison.Ordinal), null);
        var profileFolder = BugReportPathSanitizer.SanitizeSnapshot(snapshot with { ReportFolderName = PrivateProfileRoot });
        check("wave7_bug_report_sanitizer_omits_profile_name_from_report_folder",
            IsSingleFolderSegment(profileFolder.ReportFolderName) &&
            !profileFolder.ReportFolderName.Contains("SyntheticReporter", StringComparison.OrdinalIgnoreCase), null);

        string markdown = BugReportMarkdownBuilder.BuildMarkdown(snapshot);
        check("wave7_bug_report_markdown_has_screenshot_cli_and_report_sections",
            markdown.Contains("![Screenshot](screenshot.png)", StringComparison.Ordinal) &&
            markdown.Contains("```", StringComparison.Ordinal) && markdown.Contains("--map 1-Welcome.bsm", StringComparison.Ordinal) &&
            markdown.Contains("Crosshair Raycast Inspector", StringComparison.Ordinal) &&
            markdown.Contains("<details>", StringComparison.Ordinal) && markdown.Contains("</details>", StringComparison.Ordinal) &&
            markdown.Contains("Nearby World Objects", StringComparison.Ordinal) &&
            markdown.Contains("Recent Script Actions", StringComparison.Ordinal) &&
            markdown.Contains("Unimplemented Actions", StringComparison.Ordinal) &&
            markdown.Contains(MaterialName, StringComparison.Ordinal) &&
            !markdown.Contains("SyntheticReporter", StringComparison.Ordinal) && !markdown.Contains('\r'), null);

        string json = BugReportMarkdownBuilder.SerializeDiagnosticsJson(snapshot);
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        jsonOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        var restored = JsonSerializer.Deserialize<BugReportSnapshot>(json, jsonOptions);
        check("wave7_bug_report_json_is_indented_redacted_and_uses_string_enums",
            restored is { UserInput.Category: BugReportCategory.VisualLightingMaterial, UserInput.Severity: BugReportSeverity.Major,
                Repro.MapName: "1-Welcome.bsm", Nearby.Doors.Count: 1, Events.RecentWorldMessages.Count: 1 } &&
            json.Contains("\n  \"", StringComparison.Ordinal) && !json.Contains('\r') &&
            !json.Contains("SyntheticReporter", StringComparison.Ordinal), null);

        check("wave7_bug_report_legacy_without_camera",
            restored is { Repro.ActiveCamera: null } &&
            !json.Contains("\"ActiveCamera\"", StringComparison.Ordinal) &&
            !markdown.Contains("## Active viewport camera", StringComparison.Ordinal), null);

        foreach (bool sameNode in new[] { true, false })
        {
            var camera = new BugReportCameraPose(9.25f, -8.5f, 7.75f, 80, -12, 15, 64, sameNode);
            var sample = snapshot with { Repro = snapshot.Repro with { ActiveCamera = camera } };
            string output = BugReportMarkdownBuilder.BuildMarkdown(sample);
            string data = BugReportMarkdownBuilder.SerializeDiagnosticsJson(sample);
            var roundTrip = JsonSerializer.Deserialize<BugReportSnapshot>(data, jsonOptions);
            check($"wave7_bug_report_active_camera_{sameNode}",
                roundTrip is not null && roundTrip.Repro.ActiveCamera == camera &&
                (roundTrip.Repro with { ActiveCamera = null }) == sanitized.Repro &&
                roundTrip.Raycast == sanitized.Raycast &&
                output.Contains("9.25, -8.50, 7.75", StringComparison.Ordinal) &&
                output.Contains("80.00 / -12.00 / 15.00", StringComparison.Ordinal) &&
                output.Contains("FOV (degrees)** `64`", StringComparison.Ordinal) &&
                output.Contains($"Using player camera** {(sameNode ? "Yes" : "No")}", StringComparison.Ordinal) &&
                !data.Contains("SyntheticReporter", StringComparison.Ordinal), null);
        }
    }

    private static void CheckGitHubIssueUrl(Action<string, bool, string?> check)
    {
        var snapshot = BuildSnapshot(PrivatePath);
        string url = BugReportMarkdownBuilder.BuildGitHubIssueUrl(snapshot);
        var fields = ReadIssueFields(url);
        string original = BugReportMarkdownBuilder.BuildGitHubIssueUrl(snapshot with
        {
            System = snapshot.System with { RemasteredOverlayEnabled = false }
        });
        check("wave7_bug_report_issue_url_matches_template_and_dropdown_values",
            url.StartsWith(RepositoryUrl + "/issues/new?", StringComparison.Ordinal) &&
            fields.GetValueOrDefault("template") == "bug_report.yml" &&
            fields.GetValueOrDefault("title")?.Contains("<redacted-path>", StringComparison.Ordinal) == true &&
            fields.GetValueOrDefault("revision")?.Contains("abc123", StringComparison.Ordinal) == true &&
            fields.GetValueOrDefault("environment")?.Contains("Fixture GPU", StringComparison.Ordinal) == true &&
            fields.GetValueOrDefault("maps") == "1-Welcome.bsm" &&
            fields.GetValueOrDefault("game_data") == "Original (2007) with the Remastered texture overlay" &&
            ReadIssueFields(original).GetValueOrDefault("game_data") == "Original (2007) with original textures" &&
            fields.GetValueOrDefault("steps")?.Contains("--map 1-Welcome.bsm", StringComparison.Ordinal) == true &&
            !string.IsNullOrEmpty(fields.GetValueOrDefault("actual")) && !string.IsNullOrEmpty(fields.GetValueOrDefault("logs")) &&
            !fields.Values.Any(value => value.Contains("SyntheticReporter", StringComparison.Ordinal)), null);
        string alternateUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(snapshot, repositoryBaseUrl: "https://example.test/owner/project/");
        check("wave7_bug_report_issue_url_accepts_a_repository_override",
            alternateUrl.StartsWith("https://example.test/owner/project/issues/new?", StringComparison.Ordinal), null);

        string actual = fields.GetValueOrDefault("actual") ?? "";
        check("wave7_bug_report_issue_url_includes_raycast_and_screenshot_note",
            actual.Contains("Crosshair:", StringComparison.Ordinal) &&
            actual.Contains(MaterialName, StringComparison.Ordinal) &&
            actual.Contains("screenshot.png", StringComparison.Ordinal), actual);

        var blankTitleFields = ReadIssueFields(BugReportMarkdownBuilder.BuildGitHubIssueUrl(snapshot with
        {
            UserInput = snapshot.UserInput with { Title = "   " }
        }));
        check("wave7_bug_report_issue_url_generates_fallback_title_when_blank",
            blankTitleFields.GetValueOrDefault("title") == "[Bug] 1-Welcome.bsm: Visual / Lighting / Material",
            blankTitleFields.GetValueOrDefault("title"));

        var orderedLogReport = snapshot with
        {
            Events = new DiagnosticEventHistory(
                [
                    new(0.0, 1, "InitScript", 1, "ActionOldInit", "Target=InitOnlyTarget"),
                    new(9.5, 2, "LiveScript", 2, "ActionRecentTrigger", "Target=LiveDoor"),
                ],
                [
                    new(0.0, "Message", "MessageLevelStarted", "1-Welcome", "Old"),
                    new(10.0, "Toast", "", "", "Door unlocked"),
                ],
                [])
        };
        string orderedLogs = ReadIssueFields(BugReportMarkdownBuilder.BuildGitHubIssueUrl(orderedLogReport)).GetValueOrDefault("logs") ?? "";
        check("wave7_bug_report_issue_url_orders_newest_events_first_and_formats_toasts_cleanly",
            orderedLogs.Contains("[10.00s] Toast: Door unlocked", StringComparison.Ordinal) &&
            orderedLogs.IndexOf("ActionRecentTrigger", StringComparison.Ordinal) < orderedLogs.IndexOf("ActionOldInit", StringComparison.Ordinal),
            orderedLogs);

        var multiLineLogReport = snapshot with
        {
            Events = new DiagnosticEventHistory(
                Enumerable.Range(0, 12).Select(i => new DiagnosticScriptActionEntry(i, 1, "FixtureScript", i, $"ActionStep{i}", $"Target=CompleteWord{i}")).ToArray(),
                [], [])
        };
        string fullMultiUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(multiLineLogReport, maxUrlLength: 10000);
        string trimmedMultiUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(multiLineLogReport, maxUrlLength: fullMultiUrl.Length - 80);
        string trimmedMultiLogs = ReadIssueFields(trimmedMultiUrl).GetValueOrDefault("logs") ?? "";
        check("wave7_bug_report_issue_url_truncates_logs_at_line_boundaries",
            trimmedMultiUrl.Length <= fullMultiUrl.Length - 80 &&
            trimmedMultiLogs.Contains("Target=CompleteWord11", StringComparison.Ordinal) &&
            trimmedMultiLogs.Split('\n').Where(line => line.StartsWith('[')).All(line => line.Contains("CompleteWord", StringComparison.Ordinal)) &&
            trimmedMultiLogs.EndsWith("See local report.md.", StringComparison.Ordinal), trimmedMultiLogs);

        check("wave7_bug_report_issue_readiness_requires_title_and_comment",
            !BugReportMarkdownBuilder.IsReadyForGitHubIssue("", "valid comment") &&
            !BugReportMarkdownBuilder.IsReadyForGitHubIssue("ab", "valid comment") &&
            !BugReportMarkdownBuilder.IsReadyForGitHubIssue("Valid title", "   ") &&
            !BugReportMarkdownBuilder.IsReadyForGitHubIssue("Valid title", "1234") &&
            BugReportMarkdownBuilder.IsReadyForGitHubIssue("Door", "Door stays locked after shock") &&
            BugReportMarkdownBuilder.GetGitHubGameDataOption(true) == "Original (2007) with the Remastered texture overlay" &&
            BugReportMarkdownBuilder.GetGitHubGameDataOption(false) == "Original (2007) with original textures", null);

        var longReport = snapshot with
        {
            UserInput = snapshot.UserInput with { Comment = new string('\u00E9', 600) },
            Repro = snapshot.Repro with { CliReproCommand = snapshot.Repro.CliReproCommand + " " + new string('s', 800) },
            Events = new DiagnosticEventHistory(
                [new(1.0, 1, "Fixture script", 2, "ActionTest", new string('l', 800))],
                [new(2.0, "Toast", "MessageTest", "Fixture sender", new string('m', 800))], [])
        };
        string fullUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(longReport, maxUrlLength: 10000);
        var fullFields = ReadIssueFields(fullUrl);
        string defaultBoundedUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(longReport);
        check("wave7_bug_report_issue_url_respects_default_limit",
            fullUrl.Length > BugReportMarkdownBuilder.DefaultMaxIssueUrlLength &&
            defaultBoundedUrl.Length <= BugReportMarkdownBuilder.DefaultMaxIssueUrlLength, null);
        string[] trimOrder = ["logs", "actual", "steps"];
        int trimmedFieldLength = 0;
        foreach (string field in trimOrder)
        {
            int budget = fullUrl.Length - trimmedFieldLength - 64;
            string boundedUrl = BugReportMarkdownBuilder.BuildGitHubIssueUrl(longReport, maxUrlLength: budget);
            var boundedFields = ReadIssueFields(boundedUrl);
            check($"wave7_bug_report_issue_url_truncates_{field}_within_limit",
                boundedUrl.Length <= budget && boundedFields.GetValueOrDefault(field) != fullFields.GetValueOrDefault(field) &&
                boundedFields.Values.Any(value => value.Contains("report.md", StringComparison.Ordinal)) &&
                boundedFields.Values.All(value => !value.Contains('\uFFFD')) &&
                trimOrder.SkipWhile(name => name != field).Skip(1).All(name =>
                    boundedFields.GetValueOrDefault(name) == fullFields.GetValueOrDefault(name)), $"limit={budget}, length={boundedUrl.Length}");
            trimmedFieldLength += Uri.EscapeDataString(fullFields.GetValueOrDefault(field) ?? "").Length;
        }
    }

    private static bool IsSingleFolderSegment(string name) =>
        name.Length > 0 && !name.Contains("..", StringComparison.Ordinal) && name.IndexOfAny(['/', '\\', ':', '<', '>', '|', '"', '?', '*']) < 0;

    private static Dictionary<string, string> ReadIssueFields(string url) => new Uri(url).Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(field => field.Split('=', 2))
        .ToDictionary(field => Uri.UnescapeDataString(field[0]), field => Uri.UnescapeDataString(field[1]), StringComparer.Ordinal);

    private static BugReportSnapshot BuildSnapshot(string marker) => new(
        CaptureTime,
        @"..\bad:folder",
        new($"Fixture title {marker}", BugReportCategory.VisualLightingMaterial, BugReportSeverity.Major, $"Fixture observed {marker}", true),
        new($"abc123 {marker}", marker, marker, marker, marker, $"Fixture GPU {marker}", 1920, 1080, 59, 60,
            marker, true, 10, 4, marker, marker, true),
        new(string.Join('\\', PrivateProfileRoot, "1-Welcome.bsm"), 1.25f, -2.5f, 3.75f, 4.5f, -5.25f, true, false, false,
            0, 0, 0, marker, $"--map 1-Welcome.bsm --texture-mode remastered-overlay {marker}"),
        new(true, 3, 0, 0, 3, 0, 1, 0, marker, marker, marker, 10, marker, MaterialName, marker, marker, marker),
        new(60, 100, 50, 100, 2, 1, 10, 0, 1, marker, marker, true, true, true, marker, 4, 12, [marker]),
        new(false, false, false, false, 0, marker, false, marker, marker, marker, [marker], marker, [marker], 8, 1.25),
        new(12, [new(marker, marker, 20, 1, false, true, 1)], [new(marker, marker, 30, marker, 2, false, false, true)],
            [new(marker, marker, 40, marker, marker, 60, 100, 3, false, false, true)]),
        new([new(1, 1, marker, 2, marker, marker)], [new(2, marker, marker, marker, marker)], [new(marker, 2, 1, 2, 1, 2)]));
}
