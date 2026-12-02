using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

public partial class BugReportPopup : CanvasLayer
{
    private static readonly Color TextColor = new("edf1f3");
    private static readonly Color SecondaryColor = new("b8c5cb");
    private static readonly Color Gold = new("e2bd81");
    private static readonly Color FieldBackground = new("101a23");
    private static readonly Color FieldBorder = new("48616b");
    private static readonly Color ErrorColor = new("ffaaa3");

    private BugReportSnapshot? _baseSnapshot;
    private Image? _screenshot;
    private PlayerSaveState? _saveState;
    private BugReportSanitizerOptions? _sanitizerOptions;
    private string _baseReportsDirectory = string.Empty;
    private string _displayBaseLabel = string.Empty;
    private (BugReportUserInput Input, BugReportWriteResult Result)? _savedReport;

    private Label _subtitle = null!;
    private Label _targetFolder = null!;
    private TextureRect _thumbnail = null!;
    private RichTextLabel _preview = null!;
    private LineEdit _title = null!;
    private OptionButton _category = null!;
    private OptionButton _severity = null!;
    private TextEdit _comment = null!;
    private CheckBox _includeSave = null!;
    private Label _status = null!;
    private Button _gitHubButton = null!;
    private ColorRect _gitHubConfirmBackdrop = null!;
    private RichTextLabel _gitHubConfirmGuide = null!;
    private Button _gitHubConfirmContinue = null!;

    public BugReportPopup()
    {
        Layer = 30;
        ProcessMode = ProcessModeEnum.Always;
        Visible = false;
    }

    public event Action? CloseRequested;

    public bool IsOpen => Visible;

    public override void _Ready()
    {
        var backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.04f, 0.83f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var theme = CreatePopupTheme();
        var panel = new PanelContainer
        {
            AnchorLeft = 0.05f,
            AnchorRight = 0.95f,
            AnchorTop = 0.05f,
            AnchorBottom = 0.95f,
            Theme = theme,
        };
        panel.AddThemeStyleboxOverride("panel", CreateStyle(new Color("1b2935"), new Color("827452"), 22));
        backdrop.AddChild(panel);

        var contents = new VBoxContainer();
        contents.AddThemeConstantOverride("separation", 14);
        panel.AddChild(contents);
        contents.AddChild(BuildHeader());
        contents.AddChild(BuildBody());
        contents.AddChild(BuildFooter());

        _gitHubConfirmBackdrop = BuildGitHubConfirmDialog(theme);
        backdrop.AddChild(_gitHubConfirmBackdrop);
    }

    public override void _Input(InputEvent @event) => HandleCloseInput(@event);

    public void Open(
        BugReportSnapshot baseSnapshot,
        Image cleanScreenshot,
        PlayerSaveState? saveState,
        BugReportSanitizerOptions sanitizerOptions,
        string baseReportsDirectory,
        string displayBaseLabel)
    {
        _baseSnapshot = baseSnapshot;
        _screenshot = cleanScreenshot;
        _saveState = saveState;
        _sanitizerOptions = sanitizerOptions;
        _baseReportsDirectory = baseReportsDirectory;
        _displayBaseLabel = displayBaseLabel;
        _savedReport = null;

        _title.Text = baseSnapshot.UserInput.Title;
        _comment.Text = baseSnapshot.UserInput.Comment;
        _category.Select(FindOption(BugReportMetadata.Categories, baseSnapshot.UserInput.Category));
        _severity.Select(FindOption(BugReportMetadata.Severities, baseSnapshot.UserInput.Severity));
        _includeSave.SetPressedNoSignal(true);
        _includeSave.TooltipText = saveState is null ? "A save snapshot is unavailable for this capture." : string.Empty;
        _thumbnail.Texture = ImageTexture.CreateFromImage(cleanScreenshot);

        var previewSnapshot = BugReportPathSanitizer.SanitizeSnapshot(baseSnapshot, sanitizerOptions);
        _subtitle.Text = $"{previewSnapshot.Repro.MapName}  |  Revision {previewSnapshot.System.GitRevision}";
        _preview.Text = BuildPreview(previewSnapshot);
        _gitHubConfirmBackdrop.Visible = false;
        ShowStatus(string.Empty);
        UpdateTargetFolder();
        Visible = true;
        _preview.ScrollToLine(0);
        _title.GrabFocus();
        _title.CaretColumn = _title.Text.Length;
    }

    public void Close()
    {
        if (_gitHubConfirmBackdrop is not null)
            _gitHubConfirmBackdrop.Visible = false;
        if (_baseSnapshot is not null)
        {
            _category.GetPopup().Hide();
            _severity.GetPopup().Hide();
            _thumbnail.Texture = null;
        }
        if (IsInsideTree() && GetViewport().GuiGetFocusOwner() is { } focused && IsAncestorOf(focused))
            focused.ReleaseFocus();

        Visible = false;
        _screenshot = null;
        _baseSnapshot = null;
        _saveState = null;
        _sanitizerOptions = null;
        _savedReport = null;
    }

    private void HandleCloseInput(InputEvent @event, Viewport? inputViewport = null)
    {
        if (Visible && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.F10 } key)
        {
            (inputViewport ?? GetViewport()).SetInputAsHandled();
            if (key.Keycode == Key.Escape && _gitHubConfirmBackdrop.Visible)
            {
                HideGitHubConfirm();
                return;
            }
            CloseRequested?.Invoke();
        }
    }

    private VBoxContainer BuildHeader()
    {
        var header = new VBoxContainer();
        header.AddThemeConstantOverride("separation", 4);
        var heading = new Label { Text = "In-Game Bug Report (F10)" };
        heading.AddThemeColorOverride("font_color", Gold);
        heading.AddThemeFontSizeOverride("font_size", 26);
        header.AddChild(heading);
        _subtitle = CreateWrappedLabel();
        _targetFolder = CreateWrappedLabel();
        header.AddChild(_subtitle);
        header.AddChild(_targetFolder);
        return header;
    }

    private HBoxContainer BuildBody()
    {
        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 20);
        var capture = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.44f,
        };
        capture.AddThemeConstantOverride("separation", 8);
        body.AddChild(capture);
        var thumbFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 232),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        thumbFrame.AddThemeStyleboxOverride("panel", CreateStyle(FieldBackground, FieldBorder, 4));
        _thumbnail = new TextureRect
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        thumbFrame.AddChild(_thumbnail);
        capture.AddChild(thumbFrame);
        capture.AddChild(CreateWrappedLabel("Captured frame (before popup)"));
        _preview = new RichTextLabel
        {
            CustomMinimumSize = new Vector2(0, 84),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            ScrollActive = true,
            SelectionEnabled = true,
        };
        _preview.AddThemeFontSizeOverride("normal_font_size", 14);
        _preview.AddThemeStyleboxOverride("normal", CreateStyle(FieldBackground, FieldBorder, 10));
        capture.AddChild(_preview);
        body.AddChild(BuildForm());
        return body;
    }

    private VBoxContainer BuildForm()
    {
        var form = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.56f,
        };
        form.AddThemeConstantOverride("separation", 8);
        _title = new LineEdit
        {
            PlaceholderText = "Short bug summary (e.g. Flickering door mesh or stuck trigger)",
        };
        _title.TextChanged += _ => UpdateTargetFolder();
        form.AddChild(new Label { Text = "Title (required for GitHub Issue)" });
        form.AddChild(_title);

        var choices = new HBoxContainer();
        choices.AddThemeConstantOverride("separation", 12);
        _category = CreateOptions(BugReportMetadata.Categories, BugReportMetadata.GetDisplayName);
        _severity = CreateOptions(BugReportMetadata.Severities, BugReportMetadata.GetDisplayName);
        choices.AddChild(BuildChoice("Category", _category));
        choices.AddChild(BuildChoice("Severity", _severity));
        form.AddChild(choices);

        _comment = new TextEdit
        {
            PlaceholderText = "Describe what happened and any steps that led to it...",
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 92),
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _comment.TextChanged += UpdateTargetFolder;
        form.AddChild(new Label { Text = "Comment (required for GitHub Issue)" });
        form.AddChild(_comment);

        _includeSave = new CheckBox
        {
            Text = "Include save_snapshot.json (current game state)",
            ButtonPressed = true,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
        };
        _includeSave.Toggled += _ => UpdateTargetFolder();
        _status = CreateWrappedLabel();
        _status.CustomMinimumSize = new Vector2(0, 38);
        form.AddChild(_includeSave);
        form.AddChild(_status);
        return form;
    }

    private HFlowContainer BuildFooter()
    {
        var footer = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.End };
        footer.AddThemeConstantOverride("h_separation", 8);
        footer.AddThemeConstantOverride("v_separation", 8);
        var save = new Button { Text = "Save Report" };
        save.AddThemeColorOverride("font_color", Gold);
        save.AddThemeStyleboxOverride("normal", CreateStyle(new Color("433820"), Gold, 8));
        save.Pressed += () => SaveReport();
        footer.AddChild(save);
        AddButton(footer, "Copy Markdown", CopyMarkdown);
        AddButton(footer, "Open Folder", OpenReportFolder);
        _gitHubButton = new Button { Text = "Open GitHub Issue" };
        _gitHubButton.Pressed += RequestGitHubIssueConfirm;
        footer.AddChild(_gitHubButton);
        AddButton(footer, "Close & Resume (Esc)", () => CloseRequested?.Invoke());
        return footer;
    }

    private ColorRect BuildGitHubConfirmDialog(Theme theme)
    {
        var overlay = new ColorRect
        {
            Visible = false,
            Color = new Color(0.01f, 0.02f, 0.03f, 0.78f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Theme = theme,
        };
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var modal = new PanelContainer
        {
            AnchorLeft = 0.16f,
            AnchorRight = 0.84f,
            AnchorTop = 0.15f,
            AnchorBottom = 0.85f,
        };
        modal.AddThemeStyleboxOverride("panel", CreateStyle(new Color("16222d"), Gold, 22));
        overlay.AddChild(modal);

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        modal.AddChild(box);

        var title = new Label { Text = "Before Opening GitHub Issue" };
        title.AddThemeColorOverride("font_color", Gold);
        title.AddThemeFontSizeOverride("font_size", 22);
        box.AddChild(title);

        _gitHubConfirmGuide = new RichTextLabel
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            ScrollActive = true,
            SelectionEnabled = true,
        };
        _gitHubConfirmGuide.AddThemeFontSizeOverride("normal_font_size", 15);
        _gitHubConfirmGuide.AddThemeStyleboxOverride("normal", CreateStyle(FieldBackground, FieldBorder, 14));
        box.AddChild(_gitHubConfirmGuide);

        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 10);
        AddButton(actions, "Cancel (Esc)", HideGitHubConfirm);
        _gitHubConfirmContinue = new Button { Text = "Save, Open Folder & Open GitHub" };
        _gitHubConfirmContinue.AddThemeColorOverride("font_color", Gold);
        _gitHubConfirmContinue.AddThemeStyleboxOverride("normal", CreateStyle(new Color("433820"), Gold, 8));
        _gitHubConfirmContinue.Pressed += ConfirmOpenGitHubIssue;
        actions.AddChild(_gitHubConfirmContinue);
        box.AddChild(actions);

        return overlay;
    }

    private OptionButton CreateOptions<T>(IReadOnlyList<T> values, Func<T, string> displayName)
    {
        var options = new OptionButton { FitToLongestItem = true };
        foreach (var value in values)
            options.AddItem(displayName(value));
        options.ItemSelected += _ => UpdateTargetFolder();
        var menu = options.GetPopup();
        menu.WindowInput += input => HandleCloseInput(input, menu);
        return options;
    }

    private static int FindOption<T>(IReadOnlyList<T> values, T selected)
    {
        for (var index = 0; index < values.Count; index++)
            if (EqualityComparer<T>.Default.Equals(values[index], selected))
                return index;
        return 0;
    }

    private static VBoxContainer BuildChoice(string label, OptionButton options)
    {
        var choice = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        choice.AddChild(new Label { Text = label });
        choice.AddChild(options);
        return choice;
    }

    private static Label CreateWrappedLabel(string text = "")
    {
        return new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            Modulate = SecondaryColor,
        };
    }

    private static void AddButton(Container footer, string label, Action action)
    {
        var button = new Button { Text = label };
        button.Pressed += action;
        footer.AddChild(button);
    }

    private static Theme CreatePopupTheme()
    {
        var theme = new Theme { DefaultFontSize = 16 };
        theme.SetColor("font_color", "Label", TextColor);
        theme.SetColor("default_color", "RichTextLabel", TextColor);
        var field = CreateStyle(FieldBackground, FieldBorder, 8);
        var focus = CreateStyle(Colors.Transparent, Gold, 8);
        theme.SetStylebox("normal", "LineEdit", field);
        theme.SetStylebox("focus", "LineEdit", focus);
        theme.SetStylebox("normal", "TextEdit", field);
        theme.SetStylebox("focus", "TextEdit", focus);

        var button = CreateStyle(new Color("263846"), FieldBorder, 8);
        var hover = CreateStyle(new Color("304653"), Gold, 8);
        var disabled = CreateStyle(new Color("162029"), new Color("31414a"), 8);
        foreach (var type in new[] { "Button", "OptionButton" })
        {
            theme.SetStylebox("normal", type, button);
            theme.SetStylebox("hover", type, hover);
            theme.SetStylebox("pressed", type, field);
            theme.SetStylebox("focus", type, focus);
            theme.SetStylebox("disabled", type, disabled);
            theme.SetColor("font_disabled_color", type, new Color("6e7e86"));
        }

        var checkboxEmpty = new StyleBoxEmpty
        {
            ContentMarginLeft = 2,
            ContentMarginTop = 4,
            ContentMarginRight = 6,
            ContentMarginBottom = 4,
        };
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed" })
            theme.SetStylebox(state, "CheckBox", checkboxEmpty);
        theme.SetStylebox("focus", "CheckBox", focus);
        theme.SetColor("font_color", "CheckBox", TextColor);
        theme.SetColor("font_hover_color", "CheckBox", Gold);
        theme.SetColor("font_pressed_color", "CheckBox", TextColor);
        theme.SetColor("font_hover_pressed_color", "CheckBox", Gold);
        return theme;
    }

    private static StyleBoxFlat CreateStyle(Color background, Color border, int padding)
    {
        var style = new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding,
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(7);
        return style;
    }

    private BugReportSnapshot? ReadSnapshot()
    {
        if (_baseSnapshot is null)
            return null;

        var input = new BugReportUserInput(
            _title.Text.Trim(),
            BugReportMetadata.Categories[_category.Selected],
            BugReportMetadata.Severities[_severity.Selected],
            _comment.Text,
            _includeSave.ButtonPressed);
        var folder = BugReportFormatter.BuildReportFolderName(_baseSnapshot.CapturedAtUtc, _baseSnapshot.Repro.MapName, input.Title);
        return _baseSnapshot with { UserInput = input, ReportFolderName = folder };
    }

    private void UpdateTargetFolder()
    {
        if (ReadSnapshot() is not { } snapshot)
            return;

        var folder = _savedReport is { } saved && saved.Input == snapshot.UserInput
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(saved.Result.OutputDirectory))
            : snapshot.ReportFolderName;
        var target = $"{_displayBaseLabel.TrimEnd('/', '\\')}/{folder}/";
        _targetFolder.Text = $"Save folder: {target}";
        _targetFolder.TooltipText = target;
        UpdateGitHubIssueButtonState();
    }

    private void UpdateGitHubIssueButtonState()
    {
        if (_gitHubButton is null)
            return;

        bool ready = BugReportMarkdownBuilder.IsReadyForGitHubIssue(_title.Text, _comment.Text);
        _gitHubButton.Disabled = !ready;
        _gitHubButton.TooltipText = ready
            ? "Review instructions, save screenshot.png, and open a pre-filled GitHub issue draft."
            : $"Enter a title ({BugReportMarkdownBuilder.MinGitHubTitleLength}+ chars) and comment ({BugReportMarkdownBuilder.MinGitHubCommentLength}+ chars) to open a GitHub issue.";
    }

    private BugReportWriteResult? SaveReport()
    {
        if (ReadSnapshot() is not { } snapshot || _screenshot is null || _sanitizerOptions is null)
            return null;

        if (_savedReport is { } saved && saved.Input == snapshot.UserInput && Directory.Exists(saved.Result.OutputDirectory))
        {
            ShowStatus("Report already saved.");
            return saved.Result;
        }

        var result = BugReportCollector.WriteReportBundle(snapshot, _screenshot, _saveState, _sanitizerOptions, _baseReportsDirectory);
        if (!result.Success)
        {
            ShowStatus(result.ErrorMessage ?? "The report could not be saved.", isError: true);
            return null;
        }

        _savedReport = (snapshot.UserInput, result);
        UpdateTargetFolder();
        ShowStatus(snapshot.UserInput.IncludeSaveSnapshot && result.SaveSnapshotPath is null
            ? "Report saved. A save snapshot was unavailable for this capture."
            : "Report saved.");
        return result;
    }

    private void CopyMarkdown()
    {
        if (ReadSnapshot() is not { } snapshot)
            return;

        DisplayServer.ClipboardSet(BugReportMarkdownBuilder.BuildMarkdown(snapshot, _sanitizerOptions));
        ShowStatus("Markdown copied to the clipboard.");
    }

    private void OpenReportFolder()
    {
        var result = _savedReport?.Result;
        if (result is null || !Directory.Exists(result.OutputDirectory))
            result = SaveReport();
        if (result is null)
            return;

        var error = OS.ShellOpen(result.OutputDirectory);
        ShowStatus(error == Error.Ok ? "Opened the report folder." : $"Could not open the report folder ({error}).", error != Error.Ok);
    }

    private void RequestGitHubIssueConfirm()
    {
        if (ReadSnapshot() is not { } snapshot)
            return;

        if (!BugReportMarkdownBuilder.IsReadyForGitHubIssue(snapshot.UserInput.Title, snapshot.UserInput.Comment))
        {
            ShowStatus(
                $"Please enter a title ({BugReportMarkdownBuilder.MinGitHubTitleLength}+ chars) and comment ({BugReportMarkdownBuilder.MinGitHubCommentLength}+ chars) before opening a GitHub issue.",
                isError: true);
            return;
        }

        _gitHubConfirmGuide.Text = """
            Deep Sea Runtime will save this report locally, open the report folder, and open a pre-filled GitHub issue draft in your browser. Nothing is submitted automatically.

            Your comment is pre-filled under Observed result. Review the draft before clicking Create.

            1. Expected result (optional)
               If you know what should have happened, describe it here. Otherwise, leave it blank.

            2. Screenshot (required)
               Drag and drop "screenshot.png" from the opened report folder into the Screenshot box (or type "N/A (headless)" if no visual applies).

            3. Submission checks
               Confirm English text and no private paths or game files, then click Create.

            Title, Revision, Environment, Map, Texture Mode, Crosshair raycast, CLI repro command, and recent runtime logs are already pre-filled. Please check existing issues first to avoid duplicates.
            """;
        _gitHubConfirmBackdrop.Visible = true;
        _gitHubConfirmGuide.ScrollToLine(0);
        _gitHubConfirmContinue.GrabFocus();
    }

    private void HideGitHubConfirm()
    {
        _gitHubConfirmBackdrop.Visible = false;
        _gitHubButton?.GrabFocus();
    }

    private void ConfirmOpenGitHubIssue()
    {
        _gitHubConfirmBackdrop.Visible = false;
        if (ReadSnapshot() is not { } snapshot)
            return;

        var saved = SaveReport();
        if (saved is null)
            return;

        var folderError = OS.ShellOpen(saved.OutputDirectory);
        var browserError = OS.ShellOpen(BugReportMarkdownBuilder.BuildGitHubIssueUrl(snapshot, _sanitizerOptions));
        if (browserError != Error.Ok)
        {
            ShowStatus($"Saved report, but could not open GitHub ({browserError}).", isError: true);
        }
        else if (folderError != Error.Ok)
        {
            ShowStatus($"Opened GitHub issue draft (could not open folder: {folderError}). Use Open Folder to drag screenshot.png.", isError: true);
        }
        else
        {
            ShowStatus("Saved report, opened folder for screenshot.png, and opened GitHub issue draft.");
        }
    }

    private void ShowStatus(string message, bool isError = false)
    {
        _status.Text = message;
        _status.Modulate = isError ? ErrorColor : SecondaryColor;
    }

    private static string BuildPreview(BugReportSnapshot snapshot)
    {
        var repro = snapshot.Repro;
        var system = snapshot.System;
        var raycast = snapshot.Raycast;
        var player = snapshot.Player;
        var runtime = snapshot.Runtime;
        var nearby = snapshot.Nearby;
        var events = snapshot.Events;
        var hit = raycast.HasHit
            ? FormattableString.Invariant($"""
                {raycast.ActorLabel ?? raycast.NodeName}  |  {raycast.ClassName ?? "Unknown class"}  |  {raycast.DistanceMeters:0.00} m
                Mesh: {raycast.MeshName ?? "None"}
                Material: {raycast.MaterialFullName ?? "Unknown"}
                Shader: {raycast.ShaderKind ?? "Unknown"}  |  {raycast.BlendMode ?? "Unknown blend"}
                Texture: {raycast.TextureSourceStatus ?? "Unknown"}
                """)
            : "No hit";
        var cutscenes = runtime.ActiveCutsceneSequences.Count == 0 ? "None" : string.Join(", ", runtime.ActiveCutsceneSequences);
        var objective = runtime.ActiveObjective ?? "None";
        float displayYaw = MathF.Abs(repro.YawDegrees) < 0.05f ? 0f : repro.YawDegrees;
        float displayPitch = MathF.Abs(repro.PitchDegrees) < 0.05f ? 0f : repro.PitchDegrees;
        return FormattableString.Invariant($"""
            Map: {repro.MapName}
            Position: ({repro.PosX:0.00}, {repro.PosY:0.00}, {repro.PosZ:0.00}) m
            Yaw: {displayYaw:0.0}°  |  Pitch: {displayPitch:0.0}°

            Renderer: {system.Renderer} ({system.GraphicsDriver})
            GPU: {system.GpuName}
            FPS: {system.SteadyFps:0.0} steady  |  {system.EngineFps:0.0} engine
            Textures: {system.TextureMode}
            Lighting: {system.LightingPreset}

            Crosshair raycast:
            {hit}

            HP: {player.Health:0.#}/{player.MaxHealth:0.#}  |  EVE: {player.Eve:0.#}/{player.MaxEve:0.#}
            Active hand: {player.ActiveHand}
            Movement: {(runtime.MovementLocked ? "locked" : "unlocked")}  |  Input: {(runtime.InputLocked ? "locked" : "unlocked")}
            Objective: {objective}{(runtime.ObjectiveCompleted ? " (completed)" : "")}
            Cutscenes: {cutscenes}

            Nearby ({nearby.RadiusMeters:0.#} m): {nearby.Doors.Count} doors  |  {nearby.Interactables.Count} interactables  |  {nearby.Enemies.Count} enemies
            History: {events.RecentScriptActions.Count} script actions  |  {events.RecentWorldMessages.Count} world messages  |  {events.UnimplementedActions.Count} unimplemented classes
            """);
    }
}
