using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class RemasteredSceneryMapTests
{
    public static void RunGameData(TestGameData data, Action<string, bool, string?> check)
    {
        var catalog = data.RemasteredRoot is null ? null : new BulkTextureCatalog(
            Path.Combine(data.RemasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc"));
        foreach (string map in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            var level = BsmLevelLoader.LoadMap(Path.Combine(data.OriginalRoot, "Content", "Maps", map), decodeTextures: false);
            var baseline = BaseCounts(level);
            var disabled = RemasteredSceneryOverlayReader.Read(level, data.RemasteredRoot, enabled: false);
            check($"remastered_scenery_{map}_disabled_preserves_original", disabled is null && BaseCounts(level) == baseline, null);
            if (data.RemasteredRoot is null) continue;

            var overlay = RemasteredSceneryOverlayReader.Read(level, data.RemasteredRoot, true, catalog);
            check($"remastered_scenery_{map}_loads_additional_geometry",
                overlay is { StaticInstances.Count: > 0, SkeletalInstances.Count: > 0 } &&
                overlay.StaticInstances.All(p => overlay.StaticMeshes[p.MeshRef].Sections.Length > 0) &&
                overlay.SkeletalInstances.All(p => overlay.SkeletalMeshes[p.MeshRef].Sections.Length > 0), null);
            if (overlay is null) continue;
            int collidable = overlay.StaticInstances.Concat(overlay.SkeletalInstances).Count(p => p.Collidable);
            check($"remastered_scenery_{map}_isolated_from_original_actors_and_collision",
                collidable == 0 && overlay.StaticMeshes.Values.All(m => m.NeverCollide && m.Sections.All(s => !s.EnableCollision)) &&
                BaseCounts(level) == baseline, null);
            int nativeTextures = overlay.Textures.Values.Count(t => t.Origin == TextureDataOrigin.RemasteredBulk);
            check($"remastered_scenery_{map}_resolves_native_materials", overlay.Materials.Count > 0 && nativeTextures > 0, null);
            Console.WriteLine($"  DATA  {map}: original actors={baseline.Actors}, collidable static={baseline.Collidable}, " +
                $"BSP collision triangles={baseline.BspTriangles}; added static={overlay.StaticInstances.Count}, " +
                $"skeletal={overlay.SkeletalInstances.Count}, collidable={collidable}, native textures={nativeTextures}");
        }
    }

    private static (int Actors, int Static, int Skeletal, int Collidable, int BspTriangles) BaseCounts(BsmLevelData level) =>
        (level.PlacementMetadata.Count, level.Instances.Count, level.PlacedSkeletalInstances.Count,
            level.Instances.Count(p => p.Collidable), level.BspCollisionTriangles.Length / 3);
}
