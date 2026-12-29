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
    private PanelContainer _reportPanel = null!;
    private Button _gitHubCancel = null!;
    private string? _pendingDraftUrl;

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
        _reportPanel = panel;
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
        _includeSave.SetPressedNoSignal(false);
        _includeSave.Disabled = saveState is null;
        _includeSave.TooltipText = saveState is null ? "A save snapshot is unavailable for this capture." : string.Empty;
        _thumbnail.Texture = ImageTexture.CreateFromImage(cleanScreenshot);

        var previewSnapshot = BugReportPathSanitizer.SanitizeSnapshot(baseSnapshot, sanitizerOptions);
        _subtitle.Text = $"{previewSnapshot.Repro.MapName}  |  Revision {previewSnapshot.System.GitRevision}";
        _preview.Text = BuildPreview(previewSnapshot);
        ResetGitHubConfirm();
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
            ResetGitHubConfirm();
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
        capture.AddChild(CreateWrappedLabel("Save Report and Open Folder save this image and full diagnostics locally."));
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
            Text = "Include save_snapshot.json in local report",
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
        AddButton(footer, "Copy Full Markdown", CopyMarkdown);
        AddButton(footer, "Open Folder", OpenReportFolder);
        _gitHubButton = new Button { Text = "Review GitHub Draft" };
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

        var title = new Label { Text = "Review GitHub Draft" };
        title.AddThemeColorOverride("font_color", Gold);
        title.AddThemeFontSizeOverride("font_size", 22);
        box.AddChild(title);

        // Keep the plain-text default so user input cannot format the review prompt.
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
        _gitHubCancel = AddButton(actions, "Cancel (Esc)", HideGitHubConfirm);
        var open = AddButton(actions, "Open GitHub Draft", ConfirmOpenGitHubIssue);
        open.AddThemeColorOverride("font_color", Gold);
        open.AddThemeStyleboxOverride("normal", CreateStyle(new Color("433820"), Gold, 8));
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

    private static Button AddButton(Container footer, string label, Action action)
    {
        var button = new Button { Text = label };
        button.Pressed += action;
        footer.AddChild(button);
        return button;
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
            ? "Review the title and comment before opening your browser."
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
        ShowStatus("Full report copied to the clipboard. Keep it private.");
    }

    private void OpenReportFolder()
    {
        var result = SaveReport();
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

        var draft = BugReportMarkdownBuilder.BuildGitHubIssueDraft(snapshot.UserInput, _sanitizerOptions);
        _pendingDraftUrl = draft.Url;
        _gitHubConfirmGuide.Text = $"""
            Opening the draft sends any prefilled fields shown below to GitHub in a URL that may stay in browser history. No files are sent. You decide whether to submit the issue on GitHub.

            Cancel to remove private details, credentials or game content. Path filtering can miss sensitive text. Keep saves and full reports private.

            {draft.Preview}
            """;
        _reportPanel.Visible = false;
        _gitHubConfirmBackdrop.Visible = true;
        _gitHubConfirmGuide.ScrollToLine(0);
        _gitHubCancel.GrabFocus();
    }

    private void ResetGitHubConfirm()
    {
        _pendingDraftUrl = null;
        _gitHubConfirmGuide.Text = string.Empty;
        _gitHubConfirmBackdrop.Visible = false;
        _reportPanel.Visible = true;
    }

    private void HideGitHubConfirm()
    {
        ResetGitHubConfirm();
        _gitHubButton.GrabFocus();
    }

    private void ConfirmOpenGitHubIssue()
    {
        if (!Visible || !_gitHubConfirmBackdrop.Visible || _pendingDraftUrl is not { } url)
            return;

        HideGitHubConfirm();
        var error = OS.ShellOpen(url);
        ShowStatus(error == Error.Ok ? "Opened GitHub draft." : $"Could not open GitHub ({error}).", error != Error.Ok);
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
