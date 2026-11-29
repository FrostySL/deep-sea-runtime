using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class GamePathsTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        string? savedOriginal = Environment.GetEnvironmentVariable("DEEPSEA_ORIGINAL_ROOT");
        string? savedRemastered = Environment.GetEnvironmentVariable("DEEPSEA_REMASTERED_ROOT");
        string? savedCache = Environment.GetEnvironmentVariable("DEEPSEA_CACHE_ROOT");
        string fixture = Directory.CreateTempSubdirectory("deepsea-paths-").FullName;
        try
        {
            string original = Path.Combine(fixture, "Original");
            string remastered = Path.Combine(fixture, "Texture library");
            string cache = Path.Combine(fixture, "Cache");
            Environment.SetEnvironmentVariable("DEEPSEA_ORIGINAL_ROOT", original);
            Environment.SetEnvironmentVariable("DEEPSEA_REMASTERED_ROOT", remastered);
            Environment.SetEnvironmentVariable("DEEPSEA_CACHE_ROOT", cache);

            check("configured_roots_override_discovery_even_when_missing",
                GamePaths.OriginalRoot == original && GamePaths.RemasteredRoot == remastered, null);
            string overrideRoot = Path.Combine(fixture, "Selected installation");
            check("explicit_roots_override_environment",
                GamePaths.FindOriginalRoot(overrideRoot) == overrideRoot && GamePaths.FindRemasteredRoot(overrideRoot) == overrideRoot, null);
            check("original_textures_disable_configured_and_explicit_overlays",
                GamePaths.FindRemasteredRoot(originalTexturesOnly: true) is null &&
                GamePaths.FindRemasteredRoot(overrideRoot, originalTexturesOnly: true) is null, null);
            check("cache_root_is_separate", GamePaths.CacheRoot == cache, null);

            string release = Directory.CreateDirectory(Path.Combine(original, "Builds", "Release")).FullName;
            foreach (string name in new[] { "Upper.U", "Lower.u", "Unrelated.utx" })
                File.WriteAllBytes(Path.Combine(release, name), []);
            var packages = BsmLevelLoader.EnumerateReleasePackages(original)
                .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            check("release_packages_match_both_extension_cases", packages.SetEquals(["Upper.U", "Lower.u"]),
                string.Join(", ", packages));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DEEPSEA_ORIGINAL_ROOT", savedOriginal);
            Environment.SetEnvironmentVariable("DEEPSEA_REMASTERED_ROOT", savedRemastered);
            Environment.SetEnvironmentVariable("DEEPSEA_CACHE_ROOT", savedCache);
            Directory.Delete(fixture, recursive: true);
        }
    }
}
