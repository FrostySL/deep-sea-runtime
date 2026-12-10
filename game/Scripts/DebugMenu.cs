using Godot;

namespace DeepSea.Game;

/// <summary>
/// Developer menu: diagnostic HUD, lighting presets, teleports and the campaign map picker. The commands share
/// one key so F1-F6 stay free for the original plasmid slots. The game keeps running while it is open.
/// </summary>
public partial class DebugMenu : PanelContainer
{
    private readonly VBoxContainer _maps = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly Button _diagnosticHud;
    private readonly Button _lighting;

    public event Action? DiagnosticHudToggled;
    public event Action? LightingCycled;
    public event Action? SpawnRequested;
    public event Action? NextLandmarkRequested;
    public event Action<string>? MapSelected;

    public DebugMenu()
    {
        Visible = false;
        Position = new Vector2(14, 150);
        CustomMinimumSize = new Vector2(300, 560);

        var content = new VBoxContainer();
        AddChild(content);
        AddHeading(content, "Debug Menu (F7 to close)");
        _diagnosticHud = AddCommand(content, "DiagnosticHud", "", () => DiagnosticHudToggled?.Invoke());
        _lighting = AddCommand(content, "Lighting", "", () => LightingCycled?.Invoke());
        AddCommand(content, "ReturnToSpawn", "Return to Map Spawn", () => SpawnRequested?.Invoke());
        AddCommand(content, "NextLandmark", "Next Landmark", () => NextLandmarkRequested?.Invoke());

        AddHeading(content, "Campaign Maps");
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true };
        scroll.AddChild(_maps);
        content.AddChild(scroll);
    }

    public void SetMaps(IEnumerable<string> maps)
    {
        foreach (string map in maps)
            AddCommand(_maps, map, map, () => MapSelected?.Invoke(map));
    }

    /// <summary>Shows the current state on the buttons that toggle or cycle something.</summary>
    public void Refresh(bool diagnosticHudVisible, string lightingLabel)
    {
        _diagnosticHud.Text = $"Diagnostic HUD: {(diagnosticHudVisible ? "On" : "Off")}";
        _lighting.Text = $"Lighting: {lightingLabel}";
    }

    /// <summary>Lets the arrow keys and Enter drive the menu without a mouse click first.</summary>
    public void FocusFirstCommand() => _diagnosticHud.GrabFocus();

    private static void AddHeading(Container parent, string text)
    {
        var heading = new Label { Text = text };
        heading.AddThemeFontSizeOverride("font_size", 16);
        parent.AddChild(heading);
    }

    private static Button AddCommand(Container parent, string name, string text, Action pressed)
    {
        var button = new Button { Name = name, Text = text, Alignment = HorizontalAlignment.Left };
        button.Pressed += pressed;
        parent.AddChild(button);
        return button;
    }
}
