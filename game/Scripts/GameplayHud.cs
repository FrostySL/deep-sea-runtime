using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

public partial class GameplayHud : Control
{
    private static readonly Color Ink = new("101d20ed");
    private static readonly Color Brass = new("b09565");
    private static readonly Color Ivory = new("fff3dc");

    private PanelContainer _vitals = null!;
    private (ProgressBar Bar, Label Value) _health;
    private (ProgressBar Bar, Label Value) _eve;
    private PanelContainer _objective = null!;
    private Label _objectiveHeading = null!;
    private Label _objectiveText = null!;
    private PanelContainer _subtitle = null!;
    private Label _subtitleText = null!;
    private double _manualSubtitleRemaining;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _vitals = MakePanel("Vitals", MakeFrame());
        AddChild(_vitals);
        _vitals.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        _vitals.GrowVertical = GrowDirection.Begin;
        _vitals.OffsetLeft = 24;
        _vitals.OffsetRight = 290;
        _vitals.OffsetTop = _vitals.OffsetBottom = -24;
        var meters = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        meters.AddThemeConstantOverride("separation", 2);
        _vitals.AddChild(meters);
        _health = AddMeter(meters, "HEALTH", new Color("dc6658"));
        _eve = AddMeter(meters, "EVE", new Color("52aeda"));

        _objective = MakePanel("Objective", MakeFrame());
        _objective.Visible = false;
        _objective.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        var topRight = new VBoxContainer
        {
            AnchorLeft = 0.6f, AnchorRight = 1, OffsetRight = -24, OffsetTop = 24,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(topRight);
        topRight.AddChild(_objective);
        var quest = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        quest.AddThemeConstantOverride("separation", 2);
        _objective.AddChild(quest);
        _objectiveHeading = MakeLabel("OBJECTIVE", 13, new Color("e2c289"));
        _objectiveText = MakeLabel("", 19, Ivory);
        _objectiveText.Name = "ObjectiveText";
        _objectiveText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _objectiveText.CustomMaximumSize = new Vector2(365, -1);
        quest.AddChild(_objectiveHeading);
        quest.AddChild(_objectiveText);

        var lowerCenter = new VBoxContainer
        {
            AnchorLeft = 0.15f, AnchorRight = 0.85f, AnchorTop = 0.5f, AnchorBottom = 1,
            OffsetBottom = -104, Alignment = BoxContainer.AlignmentMode.End, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(lowerCenter);
        _subtitle = MakePanel("Subtitle", new StyleBoxFlat
        {
            BgColor = new Color("0d1418de"),
            ContentMarginLeft = 16, ContentMarginRight = 16, ContentMarginTop = 7, ContentMarginBottom = 7
        });
        _subtitle.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        _subtitle.Visible = false;
        lowerCenter.AddChild(_subtitle);
        _subtitleText = MakeLabel("", 21, new Color("fffbef"));
        _subtitleText.Name = "SubtitleText";
        _subtitleText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _subtitleText.CustomMaximumSize = new Vector2(760, -1);
        _subtitleText.HorizontalAlignment = HorizontalAlignment.Center;
        _subtitle.AddChild(_subtitleText);
    }

    public static string FormatTwoLinePrompt(string objectTitle, string actionVerb, string keyHint = "E")
    {
        string title = string.IsNullOrWhiteSpace(objectTitle) ? "" : objectTitle.Trim();
        string verb = string.IsNullOrWhiteSpace(actionVerb) ? "" : actionVerb.Trim();
        string key = string.IsNullOrWhiteSpace(keyHint) ? "E" : keyHint.Trim();

        if (title.Length == 0 && verb.Length == 0)
            return "";
        if (title.Length == 0)
            return $"[{key}] {verb}";
        if (verb.Length == 0)
            return title;
        return $"{title}\n[{key}] {verb}";
    }

    public override void _Process(double delta)
    {
        if (_manualSubtitleRemaining <= 0.0)
            return;

        double dt = delta > 0.0 && double.IsFinite(delta) ? delta : 0.0;
        _manualSubtitleRemaining -= dt;
        if (_manualSubtitleRemaining <= 0.0)
        {
            _manualSubtitleRemaining = 0.0;
            _subtitleText.Text = "";
            _subtitle.Visible = false;
            _subtitle.Modulate = Colors.White;
            return;
        }

        float opacity = _manualSubtitleRemaining < 0.25
            ? Math.Clamp((float)(_manualSubtitleRemaining / 0.25), 0f, 1f)
            : 1f;
        _subtitle.Visible = true;
        _subtitle.Modulate = new Color(1f, 1f, 1f, opacity);
    }

    public void SetGameplayVisible(bool visible)
    {
        _vitals.Visible = visible;
        _objective.Visible = visible && _objectiveText.Text.Length > 0;
    }

    public void SetVitals(float health, float maxHealth, float eve, float maxEve)
    {
        SetMeter(_health, health, maxHealth);
        SetMeter(_eve, eve, maxEve);
    }

    public void UpdateVitals(PlayerState player) =>
        SetVitals(player.Health, player.MaxHealth, player.Eve, player.MaxEve);

    public void SetObjective(string? text, bool completed = false)
    {
        _objectiveHeading.Text = completed ? "OBJECTIVE COMPLETE" : "OBJECTIVE";
        _objectiveText.Text = text ?? "";
        _objective.Visible = _vitals.Visible && !string.IsNullOrEmpty(_objectiveText.Text);
    }

    public void SetSubtitle(string text, double durationSeconds = 4.5)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _manualSubtitleRemaining = 0.0;
            _subtitleText.Text = "";
            _subtitle.Visible = false;
            _subtitle.Modulate = Colors.White;
            return;
        }

        double clampedDuration = double.IsFinite(durationSeconds)
            ? Math.Clamp(durationSeconds, 2.5, 25.0)
            : 4.5;
        _manualSubtitleRemaining = clampedDuration;
        _subtitleText.Text = text.Trim();
        _subtitle.Modulate = Colors.White;
        _subtitle.Visible = true;
    }

    public void UpdateCues(CutsceneHudSnapshot snapshot)
    {
        var objective = snapshot.CurrentObjective;
        SetObjective(objective?.Text, objective?.Completed == true);

        var subtitle = snapshot.ActiveSubtitle;
        if (subtitle is not null && !string.IsNullOrEmpty(subtitle.Text))
        {
            _manualSubtitleRemaining = 0.0;
            _subtitleText.Text = subtitle.Text;
            _subtitle.Modulate = new Color(1, 1, 1, subtitle.Opacity);
            _subtitle.Visible = true;
        }
        else if (_manualSubtitleRemaining <= 0.0)
        {
            _subtitle.Visible = false;
        }
    }

    private static (ProgressBar, Label) AddMeter(VBoxContainer parent, string title, Color fill)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 9);
        parent.AddChild(row);
        var label = MakeLabel(title, 14, Ivory);
        label.CustomMinimumSize = new Vector2(55, 0);
        row.AddChild(label);

        var bar = new ProgressBar
        {
            Name = title + "Bar", ShowPercentage = false, MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(76, 11)
        };
        var track = new StyleBoxFlat { BgColor = new Color("334249"), CornerDetail = 1 };
        track.SetCornerRadiusAll(3);
        var face = (StyleBoxFlat)track.Duplicate();
        face.BgColor = fill;
        bar.AddThemeStyleboxOverride("background", track);
        bar.AddThemeStyleboxOverride("fill", face);
        row.AddChild(bar);
        var value = MakeLabel("", 16, Ivory);
        value.CustomMinimumSize = new Vector2(32, 0);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(value);
        return (bar, value);
    }

    private static void SetMeter((ProgressBar Bar, Label Value) meter, float value, float maximum)
    {
        meter.Bar.MaxValue = maximum;
        meter.Bar.Value = value;
        meter.Value.Text = $"{value:F0}";
    }

    private static Label MakeLabel(string text, int size, Color color)
    {
        var label = new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static PanelContainer MakePanel(string name, StyleBoxFlat style)
    {
        var panel = new PanelContainer { Name = name, MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", style);
        return panel;
    }

    private static StyleBoxFlat MakeFrame() => new()
    {
        BgColor = Ink, BorderColor = Brass,
        BorderWidthLeft = 3, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
        CornerRadiusTopLeft = 7, CornerRadiusBottomRight = 7, CornerDetail = 1,
        ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 8, ContentMarginBottom = 8
    };
}
