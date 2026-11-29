using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

static class Wave3SetpieceRigsTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        using var directory = new TempManifest();
        TestCatalog(directory, check);
    }

    private static void TestCatalog(TempManifest manifest, Action<string, bool, string?> check)
    {
        const string shutter = "Setpieces/FixtureShutter_MESH.glb";
        const string elevator = "Setpieces/FixtureLift_Mesh.glb";
        const string door = "Doors/FixtureDoor_Mesh.glb";
        const string noClips = "Doors/NoClipDoor.glb";
        const string civilian = "Civilian/Worker.glb";
        const string splicer = "Splicer/VariantA.glb";
        const string alternateSplicer = "Splicer/VariantB_Mesh.glb";

        var catalog = manifest.Load(new([
            new("Setpieces", "FixtureShutter_OpeningLong", elevator, 2, false),
            new("Setpieces", "FixtureShutter_Opening", shutter, 1, false),
            new("Setpieces", "FixtureShutter_Closed", shutter, 1, false, "Default"),
            new("Setpieces", "FixtureShutter_Opening", "Setpieces/Alternate/FixtureShutter_MESH.glb", 3, false),
            new("Doors", "FixtureDoorAnim_Open", door, 1, false),
            new("Doors", "FixtureDoorAnim_Close", door, 1, false),
            new("Civilian", "Worker_Gesture", civilian, 1, false),
            new("Civilian", "Worker_Idle", civilian, 1, false, "Idle"),
            new("Splicer", "Step_Doorway", splicer, 1, false),
            new("Splicer", "Variant_Idle", splicer, 1, false, "Idle"),
            new("Splicer", "Step", alternateSplicer, 1, false),
            new("Splicer", "Variant_Idle", alternateSplicer, 1, false, "Idle")
        ])
        {
            Rigs =
            [
                new("Setpieces/Alternate/FixtureShutter_MESH.glb", "AlternateShutters"),
                new(shutter, "PrimaryShutters"), new(elevator, "FixtureLift"),
                new(door, "DoorFixture"), new(noClips, "NoClipDoor"),
                new(civilian, "Worker"), new(splicer, "Variants"), new(alternateSplicer, "Variants")
            ]
        });

        check("wave3_catalog_finds_qualified_mesh_and_normalizes_suffixes",
            catalog.TryResolveGlbPathForMesh(" FixtureLift.FixtureLift_SkeletalMesh ") == elevator &&
            catalog.TryResolveGlbPathForMesh("DoorFixture.FixtureDoor_Mesh") == door &&
            catalog.TryResolveGlbPathForMesh(@"Doors\FixtureDoor_Mesh.glb") == door &&
            catalog.TryResolveGlbPathForMesh("Worker.Worker") == civilian, null);
        check("wave3_catalog_prefers_qualified_package_for_duplicate_mesh_names",
            catalog.TryResolveGlbPathForMesh("PrimaryShutters.Model.FixtureShutter_MESH") == shutter &&
            catalog.TryResolveGlbPathForMesh("primaryshutters") == shutter &&
            catalog.TryResolveActorClip("PrimaryShutters", "FixtureShutter_Opening") is { DurationSeconds: 1 }, null);
        check("wave3_actor_clip_prefers_local_prefix_over_global_exact",
            catalog.TryResolveActorClip("FixtureLift.FixtureLift_Mesh", "FixtureShutter_Opening") is
                { Name: "FixtureShutter_OpeningLong", GlbRelativePath: elevator }, null);
        check("wave3_actor_clip_prefers_local_exact_over_local_prefix",
            catalog.TryResolveActorClip("PrimaryShutters", "FixtureShutter_Opening") is { GlbRelativePath: shutter } &&
            catalog.TryResolveActorClip("Variants", "Step") is { GlbRelativePath: alternateSplicer }, null);
        check("wave3_actor_clip_uses_global_exact_then_prefix",
            catalog.TryResolveActorClip("FixtureLift", " fixtureshutter_Opening ") is { GlbRelativePath: elevator } &&
            catalog.TryResolveActorClip("MissingMesh", " fixtureshutter_Opening ") is { GlbRelativePath: shutter } &&
            catalog.TryResolveActorClip("FixtureLift", "worker_gest") is { GlbRelativePath: civilian }, null);
        check("wave3_actor_clip_defaults_to_default_idle_or_first_on_matching_rig",
            catalog.TryResolveActorClip("PrimaryShutters", null)?.Name == "FixtureShutter_Closed" &&
            catalog.TryResolveActorClip("Worker", " ")?.Name == "Worker_Idle" &&
            catalog.TryResolveActorClip("FixtureLift", null)?.Name == "FixtureShutter_OpeningLong", null);
        check("wave3_catalog_lists_only_clips_for_the_selected_rig",
            catalog.GetClipsForMesh("PrimaryShutters.FixtureShutter_MESH").Select(c => c.Name)
                .SequenceEqual(["FixtureShutter_Opening", "FixtureShutter_Closed"]), null);
        check("wave3_catalog_keeps_zero_clip_rigs_resolvable",
            catalog.TryResolveGlbPathForMesh("NoClipDoor") == noClips &&
            catalog.GetClipsForMesh("NoClipDoor").Count == 0 &&
            catalog.TryResolveActorClip("NoClipDoor", null) is null && catalog.Count == 12, null);
        check("wave3_catalog_rejects_missing_hints_and_clips",
            catalog.TryResolveActorClip(null, " ") is null &&
            catalog.TryResolveActorClip("", "MissingClip") is null &&
            catalog.TryResolveActorClip("PrimaryShutters", "MissingClip") is null &&
            catalog.GetClipsForMesh("!!!").Count == 0 &&
            catalog.TryResolveGlbPathForMesh(null) is null &&
            catalog.TryResolveGlbPathForMesh("MissingMesh") is null, null);
        check("wave3_catalog_preserves_door_and_enemy_resolution",
            catalog.TryResolveDoorClip("Open", "FixtureDoor_Mesh")?.Name == "FixtureDoorAnim_Open" &&
            catalog.TryResolveDoorClip("Close", "FixtureDoor_Mesh")?.Name == "FixtureDoorAnim_Close" &&
            catalog.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, EnemyAnimIntent.Idle, 0)?.GlbRelativePath == splicer &&
            catalog.TryResolveEnemyVariantClip(EnemyArchetype.Splicer, EnemyAnimIntent.Idle, 1)?.GlbRelativePath == alternateSplicer,
            null);

        var legacy = manifest.LoadJson("""
            {"Clips":[{"Role":"Doors","Name":"Lift_Idle","GlbRelativePath":"Doors\\FixtureLift_Mesh.glb",
                       "DurationSeconds":1,"HasRootMotion":false}]}
            """);
        check("wave3_catalog_derives_rigs_and_idle_defaults_from_legacy_manifests",
            legacy.TryResolveGlbPathForMesh("FixtureLift") == "Doors/FixtureLift_Mesh.glb" &&
            legacy.TryResolveActorClip("FixtureLift", null)?.Name == "Lift_Idle", null);
    }

    public static void RunGameData(TestGameData data, Action<string, bool, string?> check)
    {
        string maps = Path.Combine(data.OriginalRoot, "Content", "Maps");
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(data.OriginalRoot);
        (string Map, string? Override)[] inputs =
            [("1-Welcome", data.WelcomeAnimationManifest), ("1-Medical", data.MedicalAnimationManifest)];
        foreach (var (map, manifestOverride) in inputs)
        {
            string manifest = manifestOverride ?? Path.Combine(GamePaths.CacheRoot, "animations", "manifest.json");
            if (manifestOverride is null)
            {
                if (!File.Exists(manifest))
                {
                    Console.WriteLine($"  Optional {map} cooked-animation comparison has no configured or cached manifest.");
                    continue;
                }
                Console.WriteLine($"  Using the shared cached animation manifest for {map}.");
            }
            var catalog = AnimationCatalog.Load(manifest);
            string mapPath = Path.Combine(maps, map + ".bsm");
            if (!File.Exists(mapPath))
            {
                check($"wave3_real_actor_clips_{map}", false, $"Map missing: {map}.bsm");
                continue;
            }

            var package = new UnrealPackage(mapPath);
            var placements = BsmLevelLoader.ReadPlacementMetadata(package, defaults);
            var byLabel = placements.Where(actor => actor.SkeletalMesh is not null)
                .SelectMany(actor => new[] { (Label: actor.Label, Actor: actor), (Label: (string?)actor.Actor.Name, Actor: actor) })
                .Where(pair => pair.Label is not null)
                .ToLookup(pair => pair.Label!, pair => pair.Actor, StringComparer.OrdinalIgnoreCase);
            var placedMeshes = placements.Select(actor => actor.SkeletalMesh).OfType<PackageObjectReference>()
                .Select(mesh => mesh.Package.GetFullName(mesh.Index)).ToArray();

            var actions = LevelScriptRuntime.ReadGraph(package).Nodes
                .Where(node => node.ClassName.Equals("ActionPlayAnimation", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var requests = actions.Select(node =>
            {
                var props = node.Properties;
                string? name = Text(props, "ClipName", "Animation", "AnimationName", "AnimName", "SequenceName",
                    "Sequence", "ScriptedSequence_Name", "ScriptedSequence");
                string? label = Text(props, "ActorLabel", "TargetLabel", "Target", "Actor", "Object", "Label");
                var mesh = label is null ? null : byLabel[label].FirstOrDefault()?.SkeletalMesh;
                string? hint = mesh is { } reference ? reference.Package.GetFullName(reference.Index) : null;
                return (Name: name, Hint: hint, Clip: name is null ? null : catalog.TryResolveActorClip(hint, name));
            }).Where(request => request.Name is not null).ToArray();

            var missed = requests.Where(request => request.Clip is null).Select(request => request.Name!)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            int resolved = requests.Count(request => request.Clip is not null);
            int distinctNames = requests.Select(request => request.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int meshMatches = placedMeshes.Count(mesh => catalog.TryResolveGlbPathForMesh(mesh) is not null);
            int localMatches = requests.Count(request => request.Clip is { } clip &&
                catalog.GetClipsForMesh(request.Hint).Contains(clip));
            string roles = string.Join(", ", requests.Where(request => request.Clip is not null)
                .GroupBy(request => request.Clip!.Role).OrderBy(role => role.Key)
                .Select(role => $"{role.Key}={role.Count()}"));
            Console.WriteLine($"  WAVE3_REAL {map}: actions={actions.Length}, named={requests.Length}, matched={resolved}, " +
                $"distinct names={distinctNames - missed.Length}/{distinctNames}, on target rig={localMatches}, " +
                $"placed meshes={meshMatches}/{placedMeshes.Length}; {roles}");
            Console.WriteLine($"  WAVE3_REAL {map} unresolved: {string.Join(", ", missed)}");
            check($"wave3_real_actor_clips_{map}", resolved > 0 && localMatches > 0 && meshMatches > 0 &&
                requests.Where(request => request.Clip is not null).All(request =>
                    request.Clip!.Name.StartsWith(request.Name!, StringComparison.OrdinalIgnoreCase)), $"resolved={resolved}, on target rig={localMatches}, placed meshes={meshMatches}");
        }
    }

    private static string? Text(IReadOnlyDictionary<string, object?> properties, params string[] keys) =>
        keys.Select(key => properties.GetValueOrDefault(key) as string).FirstOrDefault(value =>
            !string.IsNullOrWhiteSpace(value) && !value.Equals("None", StringComparison.OrdinalIgnoreCase));

    private sealed class TempManifest : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("deepsea-rig-tests-");

        public AnimationCatalog Load(AnimationManifest manifest) => LoadJson(JsonSerializer.Serialize(manifest));

        public AnimationCatalog LoadJson(string json)
        {
            string path = Path.Combine(directory.FullName, "manifest.json");
            File.WriteAllText(path, json);
            return AnimationCatalog.Load(path);
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
