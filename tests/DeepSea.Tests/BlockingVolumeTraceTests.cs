using System.Numerics;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class BlockingVolumeTraceTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        static LevelVolume Volume(bool sweeps, bool lines) => new(1, "BlockingVolume0", null, "BlockingVolume",
            LevelVolumeKind.Blocking, Vector3.Zero, Vector3.One, [], false, true, true, true, 0f, 0, false,
            BlockNonZeroExtentTraces: sweeps, BlockZeroExtentTraces: lines);

        var defaults = new LevelVolume(1, "BlockingVolume0", null, "BlockingVolume", LevelVolumeKind.Blocking,
            Vector3.Zero, Vector3.One, [], false, true, true, true, 0f, 0, false);
        check("blocking_volume_defaults_stop_sweeps_but_not_lines",
            BlockingVolumeTraceRules.BlocksSweeps(defaults) && !BlockingVolumeTraceRules.BlocksLines(defaults), null);
        check("blocking_volume_without_non_zero_extent_traces_lets_the_player_through",
            !BlockingVolumeTraceRules.BlocksSweeps(Volume(sweeps: false, lines: false)), null);
        check("blocking_volume_with_zero_extent_traces_stops_lines",
            BlockingVolumeTraceRules.BlocksLines(Volume(sweeps: true, lines: true)) &&
            BlockingVolumeTraceRules.BlocksLines(Volume(sweeps: false, lines: true)) &&
            !BlockingVolumeTraceRules.BlocksSweeps(Volume(sweeps: false, lines: true)), null);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        var counts = new List<string>();
        int linesOnly = 0, lines = 0, sweepsAll = 0, total = 0;
        foreach (string map in new[] { "0-Lighthouse", "1-Welcome", "1-Medical", "4-Recreation" })
        {
            var level = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", map + ".bsm"),
                decodeTextures: false);
            var blocking = level.Volumes.Where(v => v.Kind == LevelVolumeKind.Blocking).ToList();
            int mapLines = blocking.Count(BlockingVolumeTraceRules.BlocksLines);
            int mapLinesOnly = blocking.Count(v => BlockingVolumeTraceRules.BlocksLines(v) &&
                !BlockingVolumeTraceRules.BlocksSweeps(v));
            int mapNoSweep = blocking.Count(v => v.CollideActors && v.BlockPlayers && !BlockingVolumeTraceRules.BlocksSweeps(v));
            if (map != "4-Recreation")
            {
                total += blocking.Count(v => v.CollideActors && v.BlockPlayers);
                sweepsAll += blocking.Count(v => v.CollideActors && v.BlockPlayers && BlockingVolumeTraceRules.BlocksSweeps(v));
            }
            lines += mapLines;
            linesOnly += mapLinesOnly;
            counts.Add($"{map}: blocking={blocking.Count} lines={mapLines} linesOnly={mapLinesOnly} playerNoSweep={mapNoSweep}");
        }
        // The three reference maps author every player-blocking volume to stop swept shapes and none to stop lines;
        // Recreation has volumes that stop weapon traces, one of them without stopping the player.
        check("blocking_volume_trace_switches_read_from_campaign_maps",
            total > 0 && sweepsAll == total && lines > 0 && linesOnly > 0, string.Join("; ", counts));
    }
}
