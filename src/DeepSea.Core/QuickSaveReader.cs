using System.Text.Json;

namespace DeepSea.Core;

public static class QuickSaveReader
{
    // Validate the collections consumed unconditionally by RestoreSave before switching maps or moving the player.
    public static PlayerSaveState Read(string json)
    {
        var save = JsonSerializer.Deserialize<PlayerSaveState>(json)
            ?? throw new JsonException("Quicksave contains no player state.");
        if (string.IsNullOrWhiteSpace(save.MapName))
            throw new JsonException("Quicksave has no map name.");
        if (save.UnlockedDoors is null || save.OpenedDoors is null ||
            save.CollectedPickups is null || save.TriggeredOnceZones is null)
            throw new JsonException("Quicksave is missing required world state.");

        // Legacy saves predate inventory snapshots. Only validate the snapshot when one is present.
        if (save.InventorySnapshot is { } inventory &&
            (inventory.OwnedPlasmids is null || inventory.ItemCounts is null))
            throw new JsonException("Quicksave has incomplete inventory data.");
        return save;
    }
}
