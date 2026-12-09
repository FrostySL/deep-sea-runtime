using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Builds the scene nodes and initial state for placed interactables and spawned pickups.</summary>
internal static class PickupSceneBuilder
{
    public static List<PickupState> BuildPlaced(
        BsmLevelData level,
        IReadOnlyDictionary<int, List<Node3D>> actorNodes,
        Dictionary<ulong, RaycastColliderMetadata> colliderMetadata,
        Node3D runtimeRoot)
    {
        var pickups = new List<PickupState>(level.Interactables.Count);
        var placementByRef = level.PlacementMetadata.ToDictionary(m => m.Actor.Index);

        foreach (var item in level.Interactables)
        {
            var origNodes = actorNodes.GetValueOrDefault(item.ActorExportRef);
            var originalMesh = origNodes?.OfType<MeshInstance3D>().FirstOrDefault(node =>
                node.Mesh is { } mesh && mesh.GetAabb().Size.LengthSquared() > 1e-6f);
            bool hasOriginalMesh = origNodes is not null;
            bool hasMeta = placementByRef.TryGetValue(item.ActorExportRef, out var meta);
            bool isShockable = hasMeta && meta!.IsShockable;
            bool initiallyHidden = hasMeta && !meta!.Visible;

            Vector3 anchorPos = ToGodot(item.Position) + (hasOriginalMesh ? Vector3.Zero : new Vector3(0f, 0.15f, 0f));
            if (origNodes is not null)
            {
                foreach (var body in origNodes.OfType<StaticBody3D>())
                    colliderMetadata.TryAdd(body.GetInstanceId(),
                        new(item.Label, item.ClassName, item.ActorExportRef, null, 0));

                if (originalMesh is not null)
                    anchorPos = originalMesh.GlobalTransform * originalMesh.Mesh.GetAabb().GetCenter();
            }

            var root = new Node3D
            {
                Name = $"Inter_{item.Label}",
                Position = anchorPos,
                Rotation = new Vector3(0f, item.YawRadians, 0f),
                Visible = !initiallyHidden
            };

            if (hasOriginalMesh)
            {
                // Original BioShock 3D mesh (e.g. Gen_Decor.switchbox, LightSwitch, MedHypo) is already rendered!
                // Add only a subtle electric spark / warm beacon light so shockable controls, diaries, weapons & plasmids stand out cleanly.
                if (isShockable || item.Kind is InteractableKind.AudioDiary or InteractableKind.Weapon or InteractableKind.Plasmid)
                {
                    Color glowCol = isShockable || item.Kind == InteractableKind.Plasmid
                        ? new Color(0.32f, 0.86f, 1.0f)
                        : new Color(1.0f, 0.80f, 0.28f);
                    root.AddChild(new OmniLight3D
                    {
                        Position = new Vector3(0f, 0.18f, 0f),
                        LightColor = glowCol,
                        LightEnergy = isShockable || item.Kind == InteractableKind.Plasmid ? 1.4f : 0.85f,
                        OmniRange = 2.6f
                    });
                }
            }
            else
            {
                (Color col, Vector3 size) = item.Kind switch
                {
                    InteractableKind.AudioDiary => (new Color(1.0f, 0.78f, 0.22f), new Vector3(0.28f, 0.16f, 0.22f)),
                    InteractableKind.MedKit => (new Color(0.95f, 0.22f, 0.22f), new Vector3(0.24f, 0.14f, 0.16f)),
                    InteractableKind.EveHypo => (new Color(0.22f, 0.72f, 1.0f), new Vector3(0.12f, 0.24f, 0.12f)),
                    InteractableKind.Adam => (new Color(1.0f, 0.15f, 0.42f), new Vector3(0.14f, 0.24f, 0.14f)),
                    InteractableKind.Weapon => (new Color(0.95f, 0.72f, 0.26f), new Vector3(0.32f, 0.14f, 0.16f)),
                    InteractableKind.Plasmid => (new Color(0.26f, 0.85f, 1.0f), new Vector3(0.18f, 0.28f, 0.18f)),
                    InteractableKind.KeyOrQuestItem => (new Color(1.0f, 0.86f, 0.36f), new Vector3(0.22f, 0.14f, 0.16f)),
                    InteractableKind.Switch => (isShockable ? new Color(0.32f, 0.86f, 1.0f) : new Color(0.88f, 0.72f, 0.28f), new Vector3(0.22f, 0.30f, 0.12f)),
                    InteractableKind.VendingOrStation => (new Color(0.25f, 0.92f, 0.62f), new Vector3(0.65f, 1.35f, 0.45f)),
                    _ => (new Color(0.82f, 0.66f, 0.36f), new Vector3(0.18f, 0.16f, 0.18f))
                };

                var mat = new StandardMaterial3D
                {
                    AlbedoColor = col,
                    Metallic = 0.35f,
                    Roughness = 0.32f,
                    EmissionEnabled = true,
                    Emission = col,
                    EmissionEnergyMultiplier = item.Kind == InteractableKind.AudioDiary || isShockable ? 1.85f : 0.85f
                };
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = size },
                    MaterialOverride = mat
                });
            }

            runtimeRoot.AddChild(root);
            var hiddenPickupMesh = initiallyHidden && meta?.StaticMesh is not null && PickupAim.IsCollectible(item.Kind)
                ? originalMesh : null;
            pickups.Add(new PickupState(item, root, hasOriginalMesh, isShockable)
            {
                Activated = item.Kind == InteractableKind.Switch && !item.InitiallyUsable,
                IsOneShotSwitch = item.Kind == InteractableKind.Switch &&
                                  item.ClassName.Contains("BathysphereSwitch", StringComparison.OrdinalIgnoreCase),
                InitiallyHiddenPickupMesh = hiddenPickupMesh,
                Aim = PickupAim.ForStaticMesh(item.Kind, hiddenPickupMesh)
            });
        }

        return pickups;
    }

    public static PickupState BuildSpawned(
        PickupSpawnRequest request, int actorRef, Vector3 position, float yaw, Node3D runtimeRoot)
    {
        string label = !string.IsNullOrWhiteSpace(request.ActorLabel) ? request.ActorLabel : request.PickupClassName;
        var item = new LevelInteractable(
            actorRef, label, request.PickupClassName, label, InteractableKind.AmmoOrCash,
            new System.Numerics.Vector3(position.X, position.Y, position.Z), yaw);
        var root = new Node3D { Name = $"DynPickup_{label}", Position = position, Rotation = new Vector3(0f, yaw, 0f) };
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.22f, 0.16f, 0.18f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.88f, 0.72f, 0.34f),
                EmissionEnabled = true,
                Emission = new Color(0.88f, 0.72f, 0.34f),
                EmissionEnergyMultiplier = 1.1f
            }
        });
        runtimeRoot.AddChild(root);
        return new PickupState(item, root, hasOriginalMesh: false, isShockable: false);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
