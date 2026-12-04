using Godot;

namespace DeepSea.Game;

/// <summary>Pauses the campaign while the player uses the desktop or menu.</summary>
public partial class PauseMenu : CanvasLayer
{
    private Input.MouseModeEnum _previousMouseMode;
    private Button _resume = null!;

    public event Action? QuitRequested;

    public override void _Ready()
    {
        Layer = 25;
        ProcessMode = ProcessModeEnum.WhenPaused;
        Visible = false;

        var backdrop = new ColorRect
        {
            Color = new Color("0d1925d9"),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        backdrop.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var actions = new VBoxContainer { CustomMinimumSize = new Vector2(260, 0) };
        actions.AddThemeConstantOverride("separation", 12);
        center.AddChild(actions);
        var title = new Label
        {
            Text = "Paused",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.AddThemeColorOverride("font_color", new Color("e2bd81"));
        title.AddThemeFontSizeOverride("font_size", 32);
        actions.AddChild(title);

        _resume = new Button { Name = "Resume", Text = "Resume" };
        actions.AddChild(_resume);
        _resume.Pressed += Resume;
        var quit = new Button { Name = "QuitToDesktop", Text = "Quit to Desktop" };
        actions.AddChild(quit);
        quit.Pressed += () => QuitRequested?.Invoke();
    }

    public void Open()
    {
        _previousMouseMode = Input.MouseMode;
        GetTree().Paused = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        Visible = true;
        _resume.GrabFocus();
    }

    public override void _Input(InputEvent input)
    {
        if (Visible && input is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
        {
            GetViewport().SetInputAsHandled();
            Resume();
        }
    }

    private void Resume()
    {
        Visible = false;
        GetTree().Paused = false;
        Input.MouseMode = _previousMouseMode;
    }
}
