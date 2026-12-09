using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

public sealed class SecurityCameraRig
{
    private sealed record Camera(ActorPlacementMetadata Spawner, SpotLight3D Light, MeshInstance3D Cone,
        Vector3 RestDirection, bool Hacked, SecurityCameraSight Sight, Color SearchColor, float SearchEnergy,
        Color AlertColor, float AlertEnergy, bool InitialVision)
    {
        public bool VisionOn { get; set; }
        public Node3D? Target { get; set; }
    }

    private readonly Dictionary<string, Camera> _cameras = new(StringComparer.OrdinalIgnoreCase);
    private bool _retryIdentified;
    public Func<IEnumerable<Node3D>>? Targets { get; set; }
    public event Action<ActorPlacementMetadata, Node3D>? TargetAcquired;

    public SecurityCameraRig(BsmLevelData level, ClassDefaultsReader defaults, RootMotionLibrary skeletons,
        Node3D parent, Dictionary<int, List<Node3D>> actorNodes, GodotMaterialFactory materials)
    {
        foreach (var actor in level.PlacementMetadata)
        {
            var meta = actor.EffectiveProperties;
            var props = meta.Properties;
            if (ScriptedSequenceReader.ReadCleanName(props, "SpawnedCameraLabel") is not { } label ||
                props.GetObjectRef("Spotlight") is not > 0 ||
                level.PlacementMetadata.FirstOrDefault(p => p.Actor.Index == props.GetObjectRef("Spotlight")) is not { } emitter ||
                meta.GetPropertyOwner("CameraType") is not { } owner ||
                defaults.ResolveExport(new(owner, props.GetObjectRef("CameraType")), level.Package) is not { } type)
                continue;

            var pawn = defaults.ResolveClass(type.Package, type.Index).Properties;
            bool hacked = props.GetBool("StartHackedByPlayer");
            string prefix = hacked ? "HackedSearchingSpotlight" : "NotHackedSearchingSpotlight";
            var lamp = emitter.EffectiveProperties.Properties;
            var lampColor = lamp.GetColor("LightColor") ?? new UnrealColor(255, 255, 255, 255);
            var rgb = pawn.GetColor(prefix + "Color") ?? lampColor;
            float lampEnergy = lamp.GetFloat("LightBrightness", 1f);
            float searchEnergy = pawn.GetFloat(prefix + "Brightness", -1);
            var light = new SpotLight3D
            {
                Name = $"CameraSpotlight_{label}", Visible = false, ShadowEnabled = true,
                LightColor = new(rgb.Rf, rgb.Gf, rgb.Bf),
                LightEnergy = GodotLevelBuilder.SpotEnergy(searchEnergy >= 0 ? searchEnergy : lampEnergy),
                SpotAttenuation = 0f, SpotAngle = GodotLevelBuilder.SpotAngle(lamp.GetInt("LightCone", 128) * 90f / 255f),
                SpotRange = Math.Max(0.1f, lamp.GetFloat("LightRadius") * UnrealCoords.UnitToMeters)
            };
            parent.AddChild(light);
            if (level.Lights.FirstOrDefault(l => l.ActorExportRef == emitter.Actor.Index) is { ProjectionTextureRef: > 0 } projector)
                light.LightProjector = materials.GetTexture(projector.ProjectionTextureRef, level);
            var basis = new Basis(ToGodot(actor.BasisX), ToGodot(actor.BasisY), ToGodot(actor.BasisZ));
            light.Position = ToGodot(emitter.Position);
            if (actor.SkeletalMesh is { } mesh && skeletons.TryGetSkeleton(mesh.Package.GetFullName(mesh.Index), out var skeleton) &&
                pawn.GetString("LensDamageMultiplierBone") is { } lens && skeleton.TryGetBone(lens, out var bone))
                light.Position += basis * ToGodot(bone.ModelPositionMeters);

            // The spawner is hidden. Its setpiece carries the spawned camera's mesh.
            if (actorNodes.TryGetValue(actor.Actor.Index, out var mounts) && mounts.Count > 0)
                mounts[^1].Visible = true;
            if (actorNodes.TryGetValue(emitter.Actor.Index, out var lights))
                foreach (var placed in lights.OfType<Light3D>()) placed.Visible = false;

            float pitch = Mathf.DegToRad(props.GetFloat("DefaultPitchDegrees"));
            var forward = (basis.Column0.Normalized() * MathF.Cos(pitch) + basis.Column1.Normalized() * MathF.Sin(pitch)).Normalized();
            var sight = new SecurityCameraSight(props.GetFloat("SightDistance") * UnrealCoords.UnitToMeters,
                props.GetFloat("FOV"), pawn.GetFloat("AIBaseInspectionTimerAmount"));
            _cameras[label] = new(actor, light, MakeCone(light), forward, hacked, sight, light.LightColor, light.LightEnergy,
                new(lampColor.Rf, lampColor.Gf, lampColor.Bf), GodotLevelBuilder.SpotEnergy(lampEnergy), pawn.GetBool("bVisionEnabled"));
        }
        Reset();
    }

    public void Reset()
    {
        _retryIdentified = false;
        foreach (var camera in _cameras.Values)
        {
            camera.Target = null;
            camera.Sight.Inspect(0, 0);
            camera.VisionOn = camera.InitialVision;
            camera.Light.Visible = false;
        }
    }

    public void RetryIdentifiedTargets() => _retryIdentified = true;

    private static MeshInstance3D MakeCone(SpotLight3D light)
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/LightBeam.gdshader") };
        material.SetShaderParameter("beam_color", light.LightColor);
        var cone = new MeshInstance3D
        {
            Name = "Cone", Mesh = new CylinderMesh { TopRadius = 0, BottomRadius = MathF.Tan(Mathf.DegToRad(light.SpotAngle)),
                Height = 1, CapBottom = false, Rings = 0 },
            MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Rotation = new(Mathf.Pi / 2, 0, 0)
        };
        light.AddChild(cone);
        return cone;
    }

    public void SetVision(ActorStateTarget actor, bool enabled)
    {
        if (actor.Label is { } label && _cameras.TryGetValue(label, out var camera)) camera.VisionOn = enabled;
    }

    public bool SetSpotlight(ActorCameraSpotlightChange change)
    {
        if (change.Target.Label is not { } label || !_cameras.TryGetValue(label, out var camera)) return false;
        camera.Light.Visible = change.SpotlightOn;
        return true;
    }

    public void Update(float delta, PhysicsDirectSpaceState3D space)
    {
        bool retry = _retryIdentified;
        _retryIdentified = false;
        foreach (var camera in _cameras.Values)
        {
            var light = camera.Light;
            Node3D? target = null;
            float nearest = float.PositiveInfinity;
            if (camera.VisionOn && camera.Hacked && Targets is not null)
            {
                foreach (var candidate in Targets())
                {
                    var offset = candidate.GlobalPosition - light.GlobalPosition;
                    float distance = offset.LengthSquared();
                    if (candidate != camera.Target && distance >= nearest ||
                        !camera.Sight.InView(new(offset.X, offset.Y, offset.Z),
                            new(camera.RestDirection.X, camera.RestDirection.Y, camera.RestDirection.Z))) continue;
                    using var ray = PhysicsRayQueryParameters3D.Create(light.GlobalPosition, candidate.GlobalPosition,
                        ScriptedPropSurfaces.GameTraceMask);
                    using var hit = space.IntersectRay(ray);
                    if (hit.Count != 0 && hit["collider"].AsGodotObject() != candidate.GetParent()) continue;
                    target = candidate;
                    nearest = distance;
                    if (candidate == camera.Target) break;
                }
            }
            camera.Target = target;
            if (camera.Sight.Inspect(target?.GetInstanceId() ?? 0, delta, retry) && target is not null)
                TargetAcquired?.Invoke(camera.Spawner, target);
            if (!light.Visible) continue;
            Color color = camera.Sight.Identified ? camera.AlertColor : camera.SearchColor;
            light.LightEnergy = camera.Sight.Identified ? camera.AlertEnergy : camera.SearchEnergy;
            if (light.LightColor != color)
            {
                light.LightColor = color;
                ((ShaderMaterial)camera.Cone.MaterialOverride).SetShaderParameter("beam_color", color);
            }
            var direction = target is null ? camera.RestDirection : (target.GlobalPosition - light.GlobalPosition).Normalized();
            light.LookAt(light.GlobalPosition + direction, MathF.Abs(direction.Y) < 0.99f ? Vector3.Up : Vector3.Right);
            float length = target is null ? light.SpotRange : Math.Min(light.SpotRange, MathF.Sqrt(nearest));
            camera.Cone.Scale = Vector3.One * length;
            camera.Cone.Position = Vector3.Forward * length * 0.5f;
        }
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
