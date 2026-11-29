using DeepSea.Packages;

namespace DeepSea.Tests;

internal sealed record TestGameData(string OriginalRoot, string? RemasteredRoot,
    string? WelcomeAnimationManifest, string? MedicalAnimationManifest)
{
    internal static TestGameData? ParseArguments(string[] args)
    {
        bool? withGameData = null;
        var roots = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if ((option is "--unit-only" or "--with-game-data") && withGameData is null)
                withGameData = option == "--with-game-data";
            else if ((option is "--original-root" or "--remastered-root") && i + 1 < args.Length &&
                !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith("--") &&
                roots.TryAdd(option, args[i + 1]))
                i++;
            else
                throw new ArgumentException("Unknown, repeated, or incomplete test option.");
        }

        if (withGameData != true)
        {
            if (roots.Count > 0) throw new ArgumentException("Installation options require --with-game-data.");
            return null;
        }

        string? original = roots.GetValueOrDefault("--original-root") ??
            Environment.GetEnvironmentVariable("DEEPSEA_ORIGINAL_ROOT");
        string? remastered = roots.GetValueOrDefault("--remastered-root") ??
            Environment.GetEnvironmentVariable("DEEPSEA_REMASTERED_ROOT");
        if (string.IsNullOrWhiteSpace(original))
            throw new ArgumentException("Set DEEPSEA_ORIGINAL_ROOT or pass --original-root for the full campaign suite.");

        original = Path.GetFullPath(original);
        RequireFile(original, "Content/Localizedint.lbf");
        RequireFile(original, "Content/ConfigINI.IBF");
        RequireFile(original, "Content/BulkContent/Catalog.bdc");
        RequireFile(original, "Content/Sounds_Windows/streams_1_audio.fsb");
        RequireFiles(original, "Content/BulkContent", "*.blk");
        if (!BsmLevelLoader.EnumerateReleasePackages(original).Any())
            throw new ArgumentException("DEEPSEA_ORIGINAL_ROOT is missing Builds/Release/*.u.");
        RequireFiles(original, "Content/BinkMovies", "*.bik");
        foreach (string map in new[] { "0-Lighthouse", "1-Welcome", "1-Medical", "4-Recreation" })
        {
            RequireFile(original, $"Content/Maps/{map}.bsm");
            RequireFile(original, $"Content/Maps/{map}_int.bsm");
        }
        if (BsmLevelLoader.DiscoverCampaignMaps(original).Count != 15)
            throw new ArgumentException("DEEPSEA_ORIGINAL_ROOT must contain all 15 Original campaign maps.");

        if (string.IsNullOrWhiteSpace(remastered))
            remastered = null;
        else
        {
            remastered = Path.GetFullPath(remastered);
            const string bulk = "ContentBaked/pc/BulkContent";
            if (!File.Exists(Path.Combine(remastered, bulk, "Catalog.bdc")) ||
                !Directory.EnumerateFiles(Path.Combine(remastered, bulk), "*.blk").Any())
                throw new ArgumentException("DEEPSEA_REMASTERED_ROOT needs a Remastered texture catalog and bulk files.");
        }
        return new(original, remastered,
            ReadManifestOverride("DEEPSEA_WELCOME_ANIMATION_MANIFEST"),
            ReadManifestOverride("DEEPSEA_MEDICAL_ANIMATION_MANIFEST"));
    }

    private static string? ReadManifestOverride(string variable)
    {
        string? manifest = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(manifest)) return null;
        if (!File.Exists(manifest))
            throw new ArgumentException($"{variable} must point to an existing animation manifest.");
        return manifest;
    }

    private static void RequireFile(string root, string relative)
    {
        if (!File.Exists(Path.Combine(root, relative)))
            throw new ArgumentException($"DEEPSEA_ORIGINAL_ROOT is missing {relative}.");
    }

    private static void RequireFiles(string root, string relative, string pattern)
    {
        string directory = Path.Combine(root, relative);
        if (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory, pattern).Any())
            throw new ArgumentException($"DEEPSEA_ORIGINAL_ROOT is missing {relative}/{pattern}.");
    }
}
