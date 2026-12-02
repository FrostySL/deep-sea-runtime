using System.Numerics;
using System.Text.Json;
using DeepSea.Core;

namespace DeepSea.Tests;

internal static class SecurityCameraSightTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        var sight = new SecurityCameraSight(10, 90, 0.5f);
        check("security_camera_view_uses_placed_axis_range_and_half_angle",
            sight.InView(Vector3.UnitX * 10, Vector3.UnitX) && sight.InView(new(3, -1, 0), Vector3.UnitX) &&
            !sight.InView(Vector3.UnitX * 11, Vector3.UnitX) && !sight.InView(Vector3.UnitZ, Vector3.UnitX) &&
            !sight.InView(-Vector3.UnitX, Vector3.UnitX), null);
        check("security_camera_inspects_one_visible_target_continuously",
            !sight.Inspect(3, 0.25f) && !sight.Inspect(4, 0.25f) && !sight.Inspect(0, 1) &&
            !sight.Inspect(4, 0.25f) && sight.Inspect(4, 0.25f) && !sight.Inspect(4, 1) && sight.Identified &&
            !sight.Inspect(0, 0) && !sight.Identified, null);
        check("security_camera_late_marker_rechecks_only_still_identified_target",
            sight.Inspect(5, 0.5f) && sight.Inspect(5, 0, retryIdentified: true) &&
            !sight.Inspect(6, 0, retryIdentified: true) && sight.Inspect(6, 0.5f) &&
            !sight.Inspect(0, 0, retryIdentified: true) && !sight.Inspect(6, 0, retryIdentified: true), null);

        var actors = new ActorStateDirector();
        var vision = new List<bool>();
        var light = new List<bool>();
        actors.VisionChanged += (_, on) => vision.Add(on);
        actors.CameraSpotlightChanged += change => light.Add(change.SpotlightOn);
        actors.HandleWorldAction(new(0, 1, 2, "ActionTweakAIVision",
            new Dictionary<string, object?> { ["AILabel"] = "Lens" }, []));
        actors.HandleWorldAction(new(1, 1, 3, "ActionToggleSecurityCameraSpotlight",
            new Dictionary<string, object?> { ["CameraLabel"] = "Lens", ["SpotlightOn"] = true }, []));
        var restored = new ActorStateDirector();
        restored.RestoreSnapshot(JsonSerializer.Deserialize<ActorStateSnapshot>(
            JsonSerializer.Serialize(actors.CaptureSnapshot()))!);
        check("security_camera_light_and_vision_restore_independently",
            vision.SequenceEqual([false]) && light.SequenceEqual([true]) &&
            restored.CaptureSnapshot().Actors.Single() is { SpotlightOn: true, VisionOn: false }, null);
    }
}
