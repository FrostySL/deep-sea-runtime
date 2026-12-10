namespace DeepSea.Core;

public sealed record InventoryReceivedNotification(string ItemClassName, int? ItemClassRef, int Amount);

public sealed class PlayerInventoryDirector
{
    private readonly PlayerState _player;
    private readonly HandControlProfile? _hands;

    public event Action<InventoryReceivedNotification>? InventoryReceived;

    public PlayerInventoryDirector(PlayerState player, HandControlProfile? hands = null)
    {
        _player = player;
        _hands = hands;
        _hands?.SetLoadout(_player);
        _hands?.SetAvailability(() => _player.HasAnyWeapon, () => _player.HasAnyPlasmid);
        EquipAvailableHand(_player.InventoryActiveHand);
    }

    public string CollectPickup(string? itemClassName, string pickupClassName, int stackSize = 1, int? itemClassRef = null)
    {
        string? itemClass = PlayerState.IsItemClass(itemClassName) ? itemClassName : pickupClassName;
        if (stackSize <= 0 || !PlayerState.IsItemClass(itemClass)) return "";

        itemClass = itemClass.Trim();
        bool hadEquippedHand = _player.HasAnyWeapon || _player.HasAnyPlasmid;
        string status = _player.GrantItem(itemClass, stackSize);
        if (!hadEquippedHand && (_player.HasAnyWeapon || _player.HasAnyPlasmid))
            EquipAvailableHand(_player.HasAnyWeapon ? ActiveHandMode.Weapon : ActiveHandMode.Plasmid);

        InventoryReceived?.Invoke(new InventoryReceivedNotification(itemClass, itemClassRef, stackSize));
        return status;
    }

    public bool HandleWorldAction(WorldActionRequest request)
    {
        var args = request.Args;
        switch (request.ActionClass)
        {
            case "ActionGiveItemsToPlayer":
                string? item = ReadItemClass(args, "ItemClass_Name", "ItemClass", "InventoryClass_Name", "InventoryClass", "Item");
                int? classRef = ReadClassRef(args.GetValueOrDefault("ItemClassRef")) ??
                    ReadClassRef(args.GetValueOrDefault("ItemClass"));
                return CollectPickup(item, "", ReadStackSize(args), classRef).Length > 0;

            case "ActionRemoveItemsFromPlayer":
                string? removedItem = ReadItemClass(args, "ItemClass_Name", "ItemClass");
                int removeAmount = ReadStackSize(args);
                if (!PlayerState.IsItemClass(removedItem) || removeAmount <= 0) return false;

                _player.RemoveItem(removedItem, removeAmount);
                ActiveHandMode currentHand = _hands?.ActiveHand ?? _player.InventoryActiveHand;
                if (!CanUse(currentHand)) EquipAvailableHand(currentHand);
                return true;

            case "ActionRunConsoleCommand":
                string? command = ScriptActionArgs.Text(args, "Command", "ConsoleCommand");
                if (!_player.HasAnyPlasmid || !string.Equals(command?.Trim(), "switchtoplasmids", StringComparison.OrdinalIgnoreCase))
                    return false;

                EquipAvailableHand(ActiveHandMode.Plasmid);
                return true;

            default:
                return false;
        }
    }

    public int GetPlayerInventoryCount(string itemClass) => _player.GetItemCount(itemClass);

    public PlayerInventorySnapshot CaptureSnapshot()
    {
        if (_hands is { CanUseActiveHand: true }) _player.InventoryActiveHand = _hands.ActiveHand;
        return _player.CaptureInventorySnapshot();
    }

    public void RestoreSnapshot(PlayerInventorySnapshot snapshot)
    {
        _player.RestoreInventorySnapshot(snapshot);
        EquipAvailableHand(_player.InventoryActiveHand);
    }

    private void EquipAvailableHand(ActiveHandMode preferred)
    {
        var other = preferred == ActiveHandMode.Weapon ? ActiveHandMode.Plasmid : ActiveHandMode.Weapon;
        var selected = !CanUse(preferred) && CanUse(other) ? other : preferred;
        _player.InventoryActiveHand = selected;
        _hands?.RestoreActiveHand(selected);
    }

    private bool CanUse(ActiveHandMode hand) => hand == ActiveHandMode.Weapon
        ? _player.HasAnyWeapon : _player.HasAnyPlasmid;

    private static string? ReadItemClass(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (string key in keys)
            if (args.GetValueOrDefault(key) is string name && PlayerState.IsItemClass(name)) return name;
        return null;
    }

    private static int ReadStackSize(IReadOnlyDictionary<string, object?> args) =>
        (int)Math.Clamp(ScriptActionArgs.Number(args, 1, "StackSize"), 0, int.MaxValue);

    private static int? ReadClassRef(object? value) => ScriptActionArgs.TryNumber(value, out double reference) &&
        reference is >= int.MinValue and <= int.MaxValue && reference != 0 && reference == Math.Truncate(reference)
        ? (int)reference : null;
}
