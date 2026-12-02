using System.Numerics;
using System.Text.Json;
using DeepSea.Core;

namespace DeepSea.Tests;

internal static class ScriptedSecurityBotTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        var director = new SceneChoreographyDirector();
        var requests = new List<AiSpawnRequest>();
        director.AiSpawnRequested += requests.Add;
        director.HandleWorldAction(Assign("First"));
        director.HandleWorldAction(Assign("Second"));
        var pending = director.CaptureSnapshot();
        check("security_bot_assignment_defers_spawn_and_replaces_pending_marker",
            requests.Count == 0 && pending.NextSecurityBotSpawnLocation == "Second", null);

        director.RestoreSnapshot(pending);
        var spawn = director.AcquireCameraBotTarget(17, "CameraBotPawn", "Helper", "Hostile_1");
        check("security_bot_one_camera_consumes_marker_once_across_duplicate_and_other_acquisitions",
            spawn is { SpawnLocationLabel: "Second", SecurityCameraRef: 17, SecurityTargetId: "Hostile_1" } &&
            director.AcquireCameraBotTarget(17, "CameraBotPawn", "Helper", "Hostile_1", spawn.SpawnId) is null &&
            director.AcquireCameraBotTarget(18, "OtherPawn", "OtherHelper", "Hostile_2") is null && requests.Count == 1, null);

        director.HandleWorldAction(Assign("Third"));
        director.AcquireCameraBotTarget(17, "CameraBotPawn", "Helper", "Hostile_2", spawn?.SpawnId);
        check("security_bot_retargets_existing_drone_and_preserves_next_marker",
            requests.Count == 1 && director.NextSecurityBotSpawnLocation == "Third" &&
            director.SpawnedAiHistory.Single().SecurityTargetId == "Hostile_2", null);
        var pose = new SecurityBotPose(1, 2, 3, 0.75f);
        director.CaptureCameraBotPose = entry => entry with { SecurityBotPose = pose };
        var saved = JsonSerializer.Deserialize<ChoreographySnapshot>(JsonSerializer.Serialize(director.CaptureSnapshot()))!;
        var restored = new SceneChoreographyDirector();
        restored.RestoringCameraBots += requests.Clear;
        restored.AiSpawnRequested += requests.Add;
        restored.RestoreSnapshot(saved);
        restored.RestoreSnapshot(saved);
        var other = restored.AcquireCameraBotTarget(18, "OtherPawn", "OtherHelper", "Hostile_2");
        check("security_bot_restore_preserves_target_pending_marker_and_spawn_identity",
            requests.Count == 2 && requests[0].SpawnId == spawn?.SpawnId && requests[0].SecurityBotPose == pose &&
            requests[0].SecurityTargetId == "Hostile_2" &&
            other is { SpawnId: 2, SpawnLocationLabel: "Third", SecurityCameraRef: 18, SecurityTargetId: "Hostile_2" }, null);
        restored.RestoreSnapshot(pending);
        check("security_bot_rewind_before_spawn_clears_future_drones",
            requests.Count == 0 && restored.NextSecurityBotSpawnLocation == "Second", null);

        var late = new SceneChoreographyDirector();
        late.SecurityBotSpawnLocationChanged += () =>
        {
            if (late.NextSecurityBotSpawnLocation == "Valid")
                late.AcquireCameraBotTarget(12, "Pawn", "Scout", "AlreadyInView");
        };
        late.HandleWorldAction(Assign("Missing"));
        late.HandleWorldAction(Assign("Valid"));
        check("security_bot_valid_late_marker_retries_previously_detected_target",
            late.SpawnedAiHistory.Single() is { SpawnLocationLabel: "Valid", SecurityTargetId: "AlreadyInView" }, null);

        Vector3 start = new(0, 3, 10);
        var approach = SecurityBotFlight.Follow(start, Vector3.Zero, 2, 3, 4);
        var chase = SecurityBotFlight.Follow(approach, new(0, 1, -3), 2, 3, 30);
        check("security_bot_flight_follows_moving_target_with_authored_speed_height_and_standoff",
            approach == new Vector3(0, 3, 6) && chase == new Vector3(0, 4, -1), null);
    }

    private static WorldActionRequest Assign(string marker) => new(0, 1, 2,
        "ActionAssignNextSecurityBotSpawnLocation", new Dictionary<string, object?> { ["SpawnLocationLabel"] = marker }, []);
}
