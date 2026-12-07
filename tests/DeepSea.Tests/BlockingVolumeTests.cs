using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class BlockingVolumeTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var model = new BspModel(1, [], [Vector3.Zero, new(100, 0, 0), new(100, 100, 0), new(0, 100, 0)],
            [new(Vector4.UnitZ, 0, 0, -1, -1, 0, 0, 4, 0, -1),
             new(Vector4.UnitZ, 2, 0, -1, -1, 0, 0, 4, 0, -1)], [], [0, 1, 2, 3]);
        var offset = new Vector3(0, 0, 50);
        var triangles = BlockingVolumeReader.Triangulate(model, offset);
        check("blocking_volume_fans_brush_polygons_and_skips_out_of_range_nodes",
            triangles.Length == 6 && triangles[0] == UnrealCoords.ToGodotPoint(offset) &&
            triangles[5] == UnrealCoords.ToGodotPoint(new Vector3(0, 100, 50)), null);

        var solid = new BlockingVolumeFlags();
        check("blocking_volume_defaults_stop_the_player_but_not_rays",
            BlockingVolumeRules.BlocksPlayer(solid) && !BlockingVolumeRules.BlocksRays(solid), null);

        var closed = solid with { CollideActors = false, BlockPlayers = false };
        var partly = BlockingVolumeRules.Apply(closed, new(CollideActors: CollisionChange.SetToTrue));
        var open = BlockingVolumeRules.Apply(partly, new(BlockPlayers: CollisionChange.SetToTrue));
        check("blocking_volume_needs_every_player_switch_after_script_changes",
            !BlockingVolumeRules.BlocksPlayer(closed) && !BlockingVolumeRules.BlocksPlayer(partly) &&
            BlockingVolumeRules.BlocksPlayer(open) &&
            !BlockingVolumeRules.BlocksPlayer(BlockingVolumeRules.Apply(open,
                new(BlockNonZeroExtentTraces: CollisionChange.SetToFalse))), null);
    }
}
