using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>How scripted collision changes affect an invisible blocking volume.</summary>
public static class BlockingVolumeRules
{
    public static BlockingVolumeFlags Apply(BlockingVolumeFlags flags, ActorCollisionProperties change) => flags with
    {
        CollideActors = Select(flags.CollideActors, change.CollideActors),
        BlockPlayers = Select(flags.BlockPlayers, change.BlockPlayers),
        BlockNonZeroExtentTraces = Select(flags.BlockNonZeroExtentTraces, change.BlockNonZeroExtentTraces)
    };

    // Player movement is a swept shape, so it needs the non-zero-extent switch as well.
    public static bool BlocksPlayer(BlockingVolumeFlags flags) =>
        flags is { CollideActors: true, BlockPlayers: true, BlockNonZeroExtentTraces: true };

    public static bool BlocksRays(BlockingVolumeFlags flags) =>
        flags is { CollideActors: true, BlockZeroExtentTraces: true };

    private static bool Select(bool current, CollisionChange change) =>
        change == CollisionChange.DoNotChange ? current : change == CollisionChange.SetToTrue;
}
