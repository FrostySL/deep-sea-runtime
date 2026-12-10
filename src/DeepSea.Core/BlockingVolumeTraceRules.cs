using DeepSea.Packages;

namespace DeepSea.Core;

/// <summary>Which kinds of collision test an enabled blocking volume stops, from its authored trace switches.</summary>
public static class BlockingVolumeTraceRules
{
    // Swept-shape tests: the player's collider and anything else with an extent.
    public static bool BlocksSweeps(LevelVolume volume) => volume.BlockNonZeroExtentTraces;

    // Line tests: weapon fire, sight checks and other zero-extent traces.
    public static bool BlocksLines(LevelVolume volume) => volume.BlockZeroExtentTraces;
}
