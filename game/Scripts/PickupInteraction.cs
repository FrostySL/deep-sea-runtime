using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Handles aiming at and using placed or spawned pickups, switches, and stations.</summary>
internal sealed class PickupInteraction(
    IReadOnlyList<PickupState> pickups,
    IReadOnlyDictionary<int, List<Node3D>> actorNodes,
    AudioManager audio,
    AudioDiaryPlayback diaries,
    PlayerState playerState,
    PlayerInventoryDirector inventory,
    LocalizationReader localization,
    LevelScriptRuntime scripts,
    Action<string> showToast)
{
    public PickupState? FindLookTarget(Vector3 camPos, Vector3 camForward, float bestScore)
    {
        PickupState? bestPickup = null;
        foreach (var pickup in pickups)
        {
            if (pickup.Collected || !pickup.Root.Visible || !pickup.Root.IsVisibleInTree()) continue;
            if (pickup.Data.Kind == InteractableKind.Switch &&
                (pickup.Activated || scripts.IsSenderScriptActive(pickup.Data.Label))) continue;
            if (!PickupAim.TryGetScore(pickup.Aim, pickup.Root.GlobalPosition, camPos, camForward, out float score))
                continue;
            if (score < bestScore)
            {
                bestScore = score;
                bestPickup = pickup;
            }
        }
        return bestPickup;
    }

    public PickupState? FindNearbySwitch(Vector3 position, float radius) =>
        pickups.FirstOrDefault(pickup => pickup.Data.Kind == InteractableKind.Switch &&
            !pickup.Activated &&
            pickup.Root.GlobalPosition.DistanceTo(position) < radius);

    public string GetPrompt(PickupState pickup)
    {
        var item = pickup.Data;
        string niceName = !string.IsNullOrWhiteSpace(item.FriendlyName) &&
                          !item.FriendlyName.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
                          !item.FriendlyName.Equals("Unknown Item", StringComparison.OrdinalIgnoreCase)
            ? item.FriendlyName
            : localization.ResolveDisplayName(item.Label);
        string verb = !string.IsNullOrWhiteSpace(item.UseVerbText) ? item.UseVerbText : "Take";
        return item.Kind switch
        {
            InteractableKind.AudioDiary => GameplayHud.FormatTwoLinePrompt(niceName, "Play Audio Diary"),
            InteractableKind.Switch => pickup.IsShockable
                ? GameplayHud.FormatTwoLinePrompt(niceName, "Zap with Electro Bolt (or [E])", "SHOCKABLE")
                : GameplayHud.FormatTwoLinePrompt(niceName, verb == "Take" ? "Activate" : verb),
            InteractableKind.VendingOrStation or InteractableKind.Weapon or InteractableKind.Plasmid
                or InteractableKind.KeyOrQuestItem => GameplayHud.FormatTwoLinePrompt(niceName, verb),
            _ => GameplayHud.FormatTwoLinePrompt(
                !string.IsNullOrWhiteSpace(item.FriendlyName)
                    ? niceName
                    : localization.ResolveDisplayName(item.ClassName.Replace("Pickup", "")),
                verb)
        };
    }

    public void Use(PickupState pickup)
    {
        var item = pickup.Data;
        if (item.Kind == InteractableKind.VendingOrStation)
        {
            string stationName = !string.IsNullOrWhiteSpace(item.FriendlyName)
                ? item.FriendlyName
                : localization.ResolveDisplayName(item.ClassName);
            if (item.IsHealingStation)
            {
                audio.PlaySfx("pickup");
                playerState.CollectPickup("MedHypoPickup");
                showToast($"Restored at {stationName}");
            }
            else
            {
                audio.PlaySfx("switch");
                showToast($"Used {stationName}");
            }
            PublishObjectUsed(item, "Used");
            scripts.Advance(0);
            return;
        }

        pickup.Collected = true;
        pickup.Root.Visible = false;
        if (actorNodes.TryGetValue(item.ActorExportRef, out var nodes))
            foreach (var node in nodes)
                node.Visible = false;

        int? itemRef = item.ItemClassRef != 0 ? item.ItemClassRef : null;
        string message = inventory.CollectPickup(item.ItemClassName, item.ClassName, item.StackSize, itemRef);
        if (item.Kind == InteractableKind.AudioDiary)
            message = diaries.Play(item);
        else
            audio.PlaySfx("pickup");

        if (!string.IsNullOrWhiteSpace(message)) showToast(message);
        PublishObjectUsed(item, "PickedUp");
        scripts.Advance(0);
    }

    public bool ActivateSwitch(PickupState pickup, bool viaShock)
    {
        if (pickup.Activated ||
            scripts.IsSenderScriptActive(pickup.Data.Label) ||
            (scripts.TimeSeconds - pickup.LastActivatedTime < 0.6))
            return false;
        pickup.LastActivatedTime = scripts.TimeSeconds;
        if (pickup.IsOneShotSwitch)
            pickup.Activated = true;
        audio.PlaySfx(viaShock ? "electro_bolt" : "switch");
        PublishObjectUsed(pickup.Data, viaShock ? "Shocked" : "Used");
        if (viaShock)
            scripts.PublishMessage("MessageReactiveActorAcquiredState", pickup.Data.Label, pickup.Data.ActorExportRef,
                new Dictionary<string, object?> { ["State"] = "STIMULUS_Shocked" });
        return true;
    }

    private void PublishObjectUsed(LevelInteractable item, string reason)
    {
        var fields = new Dictionary<string, object?> { ["Reason"] = reason, ["Instigator"] = "Player" };
        scripts.PublishMessage("MessageRAReacted", item.Label, item.ActorExportRef, fields);
        scripts.PublishMessage("MessagePlayerUsedObject", item.Label, item.ActorExportRef, fields);
        if (!string.IsNullOrWhiteSpace(item.ClassName) && !item.ClassName.Equals(item.Label, StringComparison.OrdinalIgnoreCase))
            scripts.PublishMessage("MessagePlayerUsedObject", item.ClassName, item.ActorExportRef, fields);
    }
}
