using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Plays authored facing-color effects on the targeted actor's masked surfaces.</summary>
public sealed class FacingEmissionEffectRenderer
{
    private static readonly StringName EmissiveColor = new("emissive_color");
    private readonly Dictionary<Node3D, Playback> _actors = new();

    private sealed record Surface(MeshInstance3D Mesh, int Index, Material? PreviousOverride,
        ShaderMaterial Material, Color BaseColor);

    private sealed class Playback(List<Surface> surfaces)
    {
        public List<Surface> Surfaces { get; } = surfaces;
        public long InstanceId { get; set; }
        public FacingEmissionEffectBinding Binding { get; set; } = null!;
        public Node3D? LightAttachment { get; set; }
        public Light3D? ReplacedLight { get; set; }
        public bool ReplacedLightWasVisible { get; set; }
        public float Elapsed { get; set; }
        public float? StopIntroBlend { get; set; }

        public float IntroBlend => Binding.IntroSeconds > 0
            ? Math.Clamp(Elapsed / Binding.IntroSeconds, 0, 1) : 1;
    }

    /// <summary>The optional mount returns the socket holder, owned by this effect for cleanup.</summary>
    public void Start(ActiveVisualEffect effect, Node3D actor,
        Func<Node3D, Node3D?>? mount = null, Light3D? replacedLight = null)
    {
        if (effect.FacingEmission is not { } binding || !GodotObject.IsInstanceValid(actor)) return;
        if (!_actors.TryGetValue(actor, out var playback))
        {
            var surfaces = new List<Surface>();
            DuplicateMaskedSurfaces(actor, surfaces);
            if (surfaces.Count == 0) return;
            _actors.Add(actor, playback = new Playback(surfaces));
        }

        RemoveLight(playback);
        playback.InstanceId = effect.InstanceId;
        playback.Binding = binding;
        playback.Elapsed = effect.ElapsedSeconds;
        playback.StopIntroBlend = null;
        ApplyColor(playback);

        if (mount is not null && binding.Light is { } sourceLight)
        {
            var light = new OmniLight3D
            {
                LightColor = ToGodot(sourceLight.Color),
                LightEnergy = sourceLight.Brightness,
                OmniRange = sourceLight.RadiusMeters
            };
            playback.LightAttachment = mount(light);
            if (playback.LightAttachment is null)
                light.QueueFree();
            else if (GodotObject.IsInstanceValid(replacedLight))
            {
                playback.ReplacedLight = replacedLight;
                playback.ReplacedLightWasVisible = replacedLight!.Visible;
                replacedLight.Hide();
            }
        }
    }

    public void Stop(ActiveVisualEffect effect)
    {
        if (effect.FacingEmission is null) return;
        foreach (var (actor, playback) in _actors)
        {
            if (playback.InstanceId != effect.InstanceId) continue;
            RemoveLight(playback);

            if (playback.Binding.OutroSeconds <= 0)
                Restore(actor, playback);
            else
            {
                playback.StopIntroBlend = playback.IntroBlend;
                playback.Elapsed = 0;
            }
            return;
        }
    }

    public void Update(float delta)
    {
        foreach (var (actor, playback) in _actors.ToArray())
        {
            if (!GodotObject.IsInstanceValid(actor))
            {
                Restore(actor, playback);
                continue;
            }

            bool stopping = playback.StopIntroBlend is not null;
            if (!stopping && playback.IntroBlend >= 1) continue;
            playback.Elapsed += delta;
            if (stopping && playback.Elapsed >= playback.Binding.OutroSeconds)
                Restore(actor, playback);
            else
                ApplyColor(playback);
        }
    }

    public void Clear()
    {
        foreach (var (actor, playback) in _actors.ToArray())
            Restore(actor, playback);
    }

    private void Restore(Node3D actor, Playback playback)
    {
        RemoveLight(playback);
        foreach (var surface in playback.Surfaces)
        {
            if (GodotObject.IsInstanceValid(surface.Mesh) &&
                surface.Mesh.GetSurfaceOverrideMaterial(surface.Index) == surface.Material)
                surface.Mesh.SetSurfaceOverrideMaterial(surface.Index, surface.PreviousOverride);
        }
        _actors.Remove(actor);
    }

    private static void RemoveLight(Playback playback)
    {
        if (GodotObject.IsInstanceValid(playback.LightAttachment)) playback.LightAttachment!.QueueFree();
        if (GodotObject.IsInstanceValid(playback.ReplacedLight))
            playback.ReplacedLight!.Visible = playback.ReplacedLightWasVisible;
        playback.LightAttachment = null;
        playback.ReplacedLight = null;
    }

    private static void ApplyColor(Playback playback)
    {
        Color active = ToGodot(playback.Binding.ActiveColor);
        foreach (var surface in playback.Surfaces)
        {
            Color start = playback.Binding.StartColor is { } authoredStart ? ToGodot(authoredStart) : surface.BaseColor;
            Color end = playback.Binding.EndColor is { } authoredEnd ? ToGodot(authoredEnd) : surface.BaseColor;
            Color color = playback.StopIntroBlend is { } stopIntro
                ? start.Lerp(active, stopIntro).Lerp(end, playback.Elapsed / playback.Binding.OutroSeconds)
                : start.Lerp(active, playback.IntroBlend);
            surface.Material.SetShaderParameter(EmissiveColor, color);
        }
    }

    private static void DuplicateMaskedSurfaces(Node node, List<Surface> surfaces)
    {
        if (node is MeshInstance3D { Mesh: { } geometry } mesh)
        {
            for (int i = 0; i < geometry.GetSurfaceCount(); i++)
            {
                if (mesh.GetActiveMaterial(i) is not ShaderMaterial source ||
                    !source.HasMeta(GodotMaterialFactory.FacingColorEmissionMeta)) continue;
                var copy = (ShaderMaterial)source.Duplicate();
                surfaces.Add(new(mesh, i, mesh.GetSurfaceOverrideMaterial(i), copy,
                    source.GetShaderParameter(EmissiveColor).AsColor()));
                mesh.SetSurfaceOverrideMaterial(i, copy);
            }
        }
        foreach (Node child in node.GetChildren())
            DuplicateMaskedSurfaces(child, surfaces);
    }

    private static Color ToGodot(UnrealColor color) => new(color.Rf, color.Gf, color.Bf, 1);
}
