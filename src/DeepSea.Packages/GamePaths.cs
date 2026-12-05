using Microsoft.Win32;

namespace DeepSea.Packages;

/// <summary>Resolves installation roots for reading game data and a separate per-user cache.</summary>
public static class GamePaths
{
    private static readonly Lazy<string?> SteamOriginal = new(() => FindSteamInstall("7670"));
    private static readonly Lazy<string?> SteamRemastered = new(() => FindSteamInstall("409710"));

    public static string? OriginalRoot => FindOriginalRoot();
    public static string? RemasteredRoot => FindRemasteredRoot();
    public static string CacheRoot => ConfiguredRoot(null, "DEEPSEA_CACHE_ROOT")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "DeepSeaRuntime", "cache");

    public static string? FindOriginalRoot(string? explicitRoot = null) =>
        ConfiguredRoot(explicitRoot, "DEEPSEA_ORIGINAL_ROOT") ?? SteamOriginal.Value;

    public static string? FindRemasteredRoot(string? explicitRoot = null, bool originalTexturesOnly = false) =>
        originalTexturesOnly ? null : ConfiguredRoot(explicitRoot, "DEEPSEA_REMASTERED_ROOT") ?? SteamRemastered.Value;

    // An explicit but missing root must be reported by the caller rather than silently replaced.
    private static string? ConfiguredRoot(string? explicitRoot, string variable)
    {
        string? root = string.IsNullOrWhiteSpace(explicitRoot) ? Environment.GetEnvironmentVariable(variable) : explicitRoot;
        return string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
    }

    private static string? FindSteamInstall(string appId)
    {
        var searched = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var client in SteamClients())
        {
            string libraries = Path.Combine(client, "steamapps", "libraryfolders.vdf");
            var roots = ReadSteamFields(libraries)
                .Where(field => field.Key == "path" || int.TryParse(field.Key, out _))
                .Select(field => field.Value)
                .Prepend(client);
            foreach (var root in roots)
            {
                if (!Path.IsPathFullyQualified(root) || !searched.Add(root)) continue;
                string steamApps = Path.Combine(root, "steamapps");
                string manifest = Path.Combine(steamApps, $"appmanifest_{appId}.acf");
                foreach (var (key, directory) in ReadSteamFields(manifest))
                {
                    if (key != "installdir" || directory.Length == 0 || directory is "." or ".." ||
                        directory.IndexOfAny(['/', '\\', ':']) >= 0) continue;
                    string installed = Path.Combine(steamApps, "common", directory);
                    if (Directory.Exists(installed)) return installed;
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> SteamClients()
    {
        if (OperatingSystem.IsWindows())
        {
            string? registered = null;
            try { registered = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            if (!string.IsNullOrWhiteSpace(registered)) yield return registered;
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        }
        else
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Steam");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".steam", "steam");
            // Flatpak Steam (com.valvesoftware.Steam) keeps its client data inside the sandbox home.
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
        }
    }

    // Steam stores library paths and app installation directory names as quoted VDF key/value pairs.
    private static IEnumerable<(string Key, string Value)> ReadSteamFields(string path)
    {
        if (!File.Exists(path)) yield break;
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (string line in lines)
        {
            string[] parts = line.Split('"');
            if (parts.Length == 5)
                yield return (parts[1], parts[3].Replace(@"\\", @"\"));
        }
    }
}
