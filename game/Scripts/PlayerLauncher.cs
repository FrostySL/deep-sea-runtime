using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Collects the read-only installation roots before starting the interactive player.</summary>
public partial class PlayerLauncher : CenterContainer
{
    private const string SettingsPath = "user://launcher.cfg";
    private static readonly Color Brass = new("ceb785");
    private static readonly Color ReadyColor = new("9ad4b2");
    private static readonly Color AttentionColor = new("ffc39e");

    private readonly Label _originalFolder = new() { Name = "OriginalFolder" };
    private readonly Label _overlayFolder = new() { Name = "OverlayFolder" };
    private readonly Label _originalStatus = new() { Name = "OriginalStatus" };
    private readonly Label _overlayStatus = new() { Name = "OverlayStatus" };
    private readonly Label _saveError = new()
    {
        Text = "Could not save your selection. You may need to choose the folders again next time.",
        Visible = false, Modulate = AttentionColor, AutowrapMode = TextServer.AutowrapMode.WordSmart,
    };
    private readonly CheckButton _useOverlay = new() { Name = "UseOverlay", Text = "Use Remastered textures" };
    private readonly CheckButton _useScenery = new() { Name = "UseScenery", Text = "Add Remastered decorative scenery" };
    private readonly Button _play = new() { Name = "Play", Text = "Play Welcome" };
    private readonly FileDialog _picker = new()
    {
        Name = "FolderPicker", Access = FileDialog.AccessEnum.Filesystem,
        FileMode = FileDialog.FileModeEnum.OpenDir, ModeOverridesTitle = false, Exclusive = true,
        FolderCreationEnabled = false,
    };
    private string _original = "";
    private string _overlay = "";
    private bool _preferOverlay;
    private bool _preferScenery;
    private bool _pickingOverlay;
    private Action<string, string?, bool> _start = null!;

    public static void Open(Node game, Action<string, string?, bool> start)
    {
        var previousMode = game.ProcessMode;
        game.ProcessMode = ProcessModeEnum.Disabled;
        var launcher = new PlayerLauncher { Name = "PlayerLauncher", ProcessMode = ProcessModeEnum.Always };
        launcher._start = (original, overlay, scenery) =>
        {
            game.ProcessMode = previousMode;
            try
            {
                start(original, overlay, scenery);
                launcher.QueueFree();
            }
            catch (Exception ex)
            {
                game.ProcessMode = ProcessModeEnum.Disabled;
                Input.MouseMode = Input.MouseModeEnum.Visible;
                GD.PushError($"Could not start the campaign: {ex}");
                var dialog = new AcceptDialog
                {
                    Name = "LoadError", Title = "Could not load Welcome",
                    DialogText = "Check your BioShock (2007) files, then choose the installation again.",
                    OkButtonText = "Return to launcher", Exclusive = true,
                };
                launcher.AddChild(dialog);
                dialog.Confirmed += () => game.GetTree().ReloadCurrentScene();
                dialog.Canceled += () => game.GetTree().ReloadCurrentScene();
                dialog.PopupCentered();
            }
        };
        game.AddChild(launcher);
    }

    public override void _Ready()
    {
        using var settings = new ConfigFile();
        if (Godot.FileAccess.FileExists(SettingsPath)) settings.Load(SettingsPath);
        _original = ResolveFolder(settings, "original", () => GamePaths.FindOriginalRoot());
        _overlay = ResolveFolder(settings, "overlay", () => GamePaths.FindRemasteredRoot());
        _preferOverlay = settings.GetValue("textures", "use_overlay", true).AsBool();
        _preferScenery = settings.GetValue("scenery", "use_overlay", false).AsBool();

        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(740, 0) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("12282d"), BorderColor = Brass, BorderWidthTop = 2,
            ContentMarginLeft = 32, ContentMarginRight = 32, ContentMarginTop = 24, ContentMarginBottom = 24,
        });
        AddChild(panel);
        var column = new VBoxContainer { CustomMaximumSize = new Vector2(676, -1), PropagateMaximumSize = true };
        column.AddThemeConstantOverride("separation", 10);
        panel.AddChild(column);
        AddHeading(column, "Deep Sea Runtime", 32);
        var browseOriginal = AddFolder(column, "BioShock (2007) PC installation", false, _originalFolder, _originalStatus);
        column.AddChild(new HSeparator());
        AddFolder(column, "BioShock Remastered  ·  Optional visuals", true, _overlayFolder, _overlayStatus);
        column.AddChild(_useOverlay);
        _useOverlay.Toggled += enabled =>
        {
            _preferOverlay = enabled;
            Refresh();
            SaveSelection();
        };
        column.AddChild(_useScenery);
        _useScenery.Toggled += enabled =>
        {
            _preferScenery = enabled;
            SaveSelection();
        };
        column.AddChild(new HSeparator());
        var help = new Label
        {
            Text = "Press F10 in game to report a problem. Skeletal animations decode directly from " +
                "your BioShock (2007) installation without an external cache.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        column.AddChild(help);
        column.AddChild(_saveError);
        column.AddChild(_play);
        _play.Pressed += Play;

        _picker.SetCustomizationFlagEnabled(FileDialog.Customization.Delete, false);
        AddChild(_picker);
        _picker.DirSelected += folder =>
        {
            if (_pickingOverlay) _overlay = folder;
            else _original = folder;
            Refresh();
            SaveSelection();
        };
        Refresh();
        if (_play.Disabled) browseOriginal.GrabFocus();
        else _play.GrabFocus();
    }

    private static string ResolveFolder(ConfigFile settings, string key, Func<string?> detect)
    {
        string saved = settings.GetValue("folders", key, "").AsString();
        if (!string.IsNullOrWhiteSpace(saved)) return saved;
        try { return detect() is string root ? Path.GetFullPath(root) : ""; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
            or NotSupportedException) { return ""; }
    }

    private static void AddHeading(VBoxContainer parent, string text, int size)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", Brass);
        parent.AddChild(label);
    }

    private Button AddFolder(VBoxContainer column, string title, bool overlay, Label path, Label status)
    {
        AddHeading(column, title, 20);
        var row = new HBoxContainer();
        column.AddChild(row);
        path.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        path.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(path);
        var browse = new Button { Name = overlay ? "BrowseOverlay" : "BrowseOriginal", Text = "Choose folder…" };
        row.AddChild(browse);
        browse.Pressed += () =>
        {
            _pickingOverlay = overlay;
            _picker.Title = overlay ? "Choose BioShock Remastered" : "Choose the original BioShock (2007) folder";
            string current = overlay ? _overlay : _original;
            if (Directory.Exists(current)) _picker.CurrentDir = current;
            _picker.PopupCenteredClamped(new Vector2I(860, 560));
        };
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(status);
        return browse;
    }

    private void Refresh()
    {
        _originalFolder.Text = _original.Length > 0 ? _original : "No folder selected";
        _originalFolder.TooltipText = _original;
        string? problem = InstallPreflight.CheckOriginal(_original);
        _originalStatus.Text = problem ?? "Ready to play the original campaign.";
        _originalStatus.Modulate = problem is null ? ReadyColor : AttentionColor;
        _play.Disabled = problem is not null;

        _overlayFolder.Text = _overlay.Length > 0 ? _overlay : "No folder selected";
        _overlayFolder.TooltipText = _overlay;
        string? overlayProblem = InstallPreflight.CheckRemastered(_overlay);
        _useOverlay.Disabled = overlayProblem is not null;
        _useOverlay.SetPressedNoSignal(_preferOverlay && !_useOverlay.Disabled);
        _useScenery.Disabled = !_useOverlay.ButtonPressed || problem is not null ||
            !InstallPreflight.HasRemasteredMaps(_overlay, _original);
        _useScenery.SetPressedNoSignal(_preferScenery && !_useScenery.Disabled);
        _overlayStatus.Text = _useOverlay.ButtonPressed
            ? "Remastered textures are on where available. Gameplay and audio use the 2007 files."
            : "Original 2007 textures will be used.";
        if (_overlay.Length > 0 && overlayProblem is not null) _overlayStatus.Text += " " + overlayProblem;
        if (_useOverlay.ButtonPressed && problem is null && _useScenery.Disabled)
            _overlayStatus.Text += " No matching Remastered maps available for scenery.";
    }

    private void SaveSelection()
    {
        using var settings = new ConfigFile();
        settings.SetValue("folders", "original", _original);
        settings.SetValue("folders", "overlay", _overlay);
        settings.SetValue("textures", "use_overlay", _preferOverlay);
        settings.SetValue("scenery", "use_overlay", _preferScenery);
        _saveError.Visible = settings.Save(SettingsPath) != Error.Ok;
    }

    private void Play()
    {
        if (IsQueuedForDeletion()) return;
        Refresh();
        if (_play.Disabled) return;
        SaveSelection();
        Hide();
        _start(_original, _useOverlay.ButtonPressed ? _overlay : null, _useScenery.ButtonPressed);
    }
}
