using System.Numerics;
using System.Text.Json;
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

        CheckScriptedBarrier(check);
    }

    private static void CheckScriptedBarrier(Action<string, bool, string?> check)
    {
        const CollisionChange on = CollisionChange.SetToTrue, off = CollisionChange.SetToFalse;
        // Like the Medical gates: passable at first, with every player-blocking switch off.
        var gate = new LevelVolume(1, "BlockingVolume0", "GateBV", "BlockingVolume", LevelVolumeKind.Blocking,
            Vector3.Zero, Vector3.One, [], false, false, false, true, 0f, 0, false, BlockNonZeroExtentTraces: false);
        // Like Recreation's BasementGrateBlocker: only the sweep switch is off.
        var grate = gate with { ExportRef = 2, Name = "BlockingVolume1", Label = "GrateBV",
            BlockPlayers = true, BlockActors = true };

        var actors = new ActorStateDirector();
        var volumes = new VolumeStateDirector([gate, grate]);
        actors.CollisionChanged += volumes.ApplyActorCollisionChange;
        // Mirrors the Godot adapter, which only learns about changes through these events.
        bool gateLayer = volumes.BlocksSweeps(1), gateShape = volumes.IsBlockingEnabled(1);
        volumes.BlockingVolumeSweepsChanged += (actorRef, blocks) => { if (actorRef == 1) gateLayer = blocks; };
        volumes.BlockingVolumeCollisionChanged += (actorRef, enabled) => { if (actorRef == 1) gateShape = enabled; };

        bool passable = !StopsPlayer(volumes, 1) && !StopsPlayer(volumes, 2);
        Change(actors, "GateBV", ("CollideActors", on), ("BlockActors", on), ("BlockPlayers", on),
            ("BlockNonZeroExtentTraces", on));
        check("scripted_barrier_stops_the_player_after_the_script_runs",
            passable && StopsPlayer(volumes, 1) && gateLayer && gateShape && !StopsPlayer(volumes, 2), null);
        Change(actors, "GrateBV", ("BlockNonZeroExtentTraces", on));
        check("scripted_barrier_reacts_to_the_sweep_switch_alone", StopsPlayer(volumes, 2), null);

        var saved = JsonSerializer.Deserialize<VolumeStateSnapshot>(JsonSerializer.Serialize(volumes.CaptureSnapshot()))!;
        var savedActors = JsonSerializer.Deserialize<ActorStateSnapshot>(
            JsonSerializer.Serialize(actors.CaptureSnapshot()))!;
        var reloaded = new VolumeStateDirector([gate, grate]);
        reloaded.RestoreSnapshot(saved);
        check("scripted_barrier_still_stops_the_player_after_save_and_load",
            StopsPlayer(reloaded, 1) && StopsPlayer(reloaded, 2), null);

        var fromOldSave = new VolumeStateDirector([gate, grate]);
        fromOldSave.RestoreSnapshot(saved with { SweepOverrides = null }, savedActors);
        check("scripted_barrier_survives_a_save_without_sweep_state",
            StopsPlayer(fromOldSave, 1) && StopsPlayer(fromOldSave, 2), null);

        Change(actors, "GateBV", ("CollideActors", off), ("BlockActors", off), ("BlockPlayers", off),
            ("BlockNonZeroExtentTraces", off));
        bool reopened = !StopsPlayer(volumes, 1) && !gateLayer && !gateShape;
        volumes.RestoreSnapshot(saved);
        bool closedAgain = StopsPlayer(volumes, 1) && gateLayer && gateShape;
        volumes.RestoreSnapshot(new VolumeStateDirector([gate, grate]).CaptureSnapshot());
        check("scripted_barrier_follows_reopen_and_quickload", reopened && closedAgain &&
            !StopsPlayer(volumes, 1) && !StopsPlayer(volumes, 2) && !gateLayer && !gateShape, null);
    }

    // The player collides with a volume whose shape is enabled and whose body is on BlockingVolumeLayer.
    private static bool StopsPlayer(VolumeStateDirector volumes, int actorRef) =>
        volumes.IsBlockingEnabled(actorRef) && volumes.BlocksSweeps(actorRef);

    private static void Change(ActorStateDirector actors, string target, params (string Key, object? Value)[] flags) =>
        actors.HandleWorldAction(new(0, 0, 0, "ActionChangeCollision",
            flags.Append(("Target", target)).ToDictionary(pair => pair.Item1, pair => pair.Item2), []));

    /// <summary>Runs the authored collision actions of a label in order and reports player blocking around each.</summary>
    private static string RunAuthored(BsmLevelData level, string target, params string?[] scripts)
    {
        var graph = ScriptGraphReader.Extract(level.Package);
        var actors = new ActorStateDirector(level.Package);
        var volumes = new VolumeStateDirector(level);
        actors.CollisionChanged += volumes.ApplyActorCollisionChange;
        int[] refs = level.Volumes.Where(v => v.Kind == LevelVolumeKind.Blocking &&
            string.Equals(v.Label, target, StringComparison.OrdinalIgnoreCase)).Select(v => v.ExportRef).ToArray();
        string State() => refs.Length > 0 && refs.All(r => StopsPlayer(volumes, r)) ? "solid" :
            refs.Any(r => StopsPlayer(volumes, r)) ? "mixed" : "open";

        var states = new List<string> { State() };
        foreach (string? label in scripts)
        {
            // A null label means the action is nested in a branch, not in a script's root list.
            var roots = graph.Scripts.Where(s => label is null || s.Label == label)
                .SelectMany(s => s.RootActionRefs).ToHashSet();
            var node = graph.Nodes.FirstOrDefault(n => n.ClassName == "ActionChangeCollision" &&
                string.Equals(n.Properties.GetValueOrDefault("Target") as string, target, StringComparison.OrdinalIgnoreCase) &&
                roots.Contains(n.ExportRef) == label is not null);
            if (node is null) return $"{target}: no action in {label ?? "nested actions"}";
            actors.HandleWorldAction(new(0, 0, node.ExportRef, node.ClassName, node.Properties, []));
            states.Add(State());
        }
        var reloaded = new VolumeStateDirector(level);
        reloaded.RestoreSnapshot(volumes.CaptureSnapshot());
        volumes = reloaded;
        states.Add(State());
        return $"{target}: {string.Join(" ", states)}";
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
            // Expected states: at level start, after each action, then after restoring a snapshot into a new director.
            (string Expected, string Actual)[] barriers = map switch
            {
                "1-Welcome" => [
                    ("TheaterGateBV: open solid open open",
                        RunAuthored(level, "TheaterGateBV", "ThroughBrickWallScript", "TheaterLock")),
                    ("TheaterGate2BV: open solid solid",
                        RunAuthored(level, "TheaterGate2BV", "ThroughBrickWallScript"))],
                "1-Medical" => [
                    ("DentalGateBV: open solid open open", RunAuthored(level, "DentalGateBV",
                        "AI_ShotgunAmbush_LockPlayerIn", "AI_ShotgunAmbush_LetPlayerOut")),
                    ("AccordianGateBV: open solid solid",
                        RunAuthored(level, "AccordianGateBV", "CloseSteinmanGate"))],
                "4-Recreation" => [
                    ("BasementGrateBlocker: open solid solid", RunAuthored(level, "BasementGrateBlocker", [null]))],
                _ => []
            };
            if (barriers.Length > 0)
                check($"scripted_barriers_block_the_player_{map}", barriers.All(b => b.Expected == b.Actual),
                    string.Join("; ", barriers.Select(b => b.Actual)));
        }
        // The three reference maps author every player-blocking volume to stop swept shapes and none to stop lines;
        // Recreation has volumes that stop weapon traces, one of them without stopping the player.
        check("blocking_volume_trace_switches_read_from_campaign_maps",
            total > 0 && sweepsAll == total && lines > 0 && linesOnly > 0, string.Join("; ", counts));
    }
}
