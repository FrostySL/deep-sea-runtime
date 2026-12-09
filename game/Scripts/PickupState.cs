using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class PickupState
{
    public LevelInteractable Data { get; }
    public Node3D Root { get; }
    public bool HasOriginalMesh { get; }
    public bool IsShockable { get; }
    public bool Collected { get; set; }
    public bool Activated { get; set; }
    public bool IsOneShotSwitch { get; init; }
    public double LastActivatedTime { get; set; } = double.NegativeInfinity;
    public MeshInstance3D? InitiallyHiddenPickupMesh { get; init; }
    public PickupAim? Aim { get; init; }
    public PickupState(LevelInteractable data, Node3D root, bool hasOriginalMesh, bool isShockable)
    {
        Data = data; Root = root; HasOriginalMesh = hasOriginalMesh; IsShockable = isShockable;
    }

    public void SetScriptVisibility(bool visible, bool destroyed)
    {
        if (destroyed) Collected = true;
        if (InitiallyHiddenPickupMesh is { } mesh)
        {
            visible &= !Collected;
            mesh.Visible = visible;
        }
        Root.Visible = visible;
    }
}
