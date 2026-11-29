using System.Text.Json;
using DeepSea.Packages;

namespace DeepSea.Core;

public enum EnemyAnimIntent { Idle, Walk, Chase, Attack, Shocked, Hit, Death }
public enum WeaponAnimIntent { Idle, Draw, Holster, Attack, Reload }
public enum PlasmidAnimIntent { Idle, Draw, Holster, Cast }

public sealed record AnimationClip(string Role, string Name, string GlbRelativePath,
    float DurationSeconds, bool HasRootMotion, string? Slot = null, string? PlasmidName = null);

public sealed record AnimationRig(string GlbRelativePath, string? PackageName = null);

public sealed record AnimationManifest(AnimationClip[] Clips)
{
    public AnimationRig[] Rigs { get; init; } = [];
}

public sealed class AnimationCatalog
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] DoorMeshSuffixes = ["SkeletalMesh", "AnimMesh", "Mesh", "Anim"];
    private readonly AnimationClip[] clips;
    private readonly AnimationClip[] doorClips;
    private readonly AnimationClip[][] splicerVariants;
    private readonly ActorRig[] actorRigs;

    private AnimationCatalog(AnimationClip[] clips, AnimationRig[]? rigs = null)
    {
        this.clips = clips;
        doorClips = clips.Where(c => c.Role.Equals("Doors", IgnoreCase))
            .Concat(clips.Where(c => c.Role.Equals("Cutscene", IgnoreCase))).ToArray();
        splicerVariants = clips.Where(c => c.Role.Equals(nameof(EnemyArchetype.Splicer), IgnoreCase))
            .GroupBy(c => c.GlbRelativePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.ToArray()).ToArray();

        var clipsByPath = clips.ToLookup(c => c.GlbRelativePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        var rigsByPath = (rigs ?? []).Where(rig => rig != null && IsRelativeAssetPath(rig.GlbRelativePath))
            .Concat(clipsByPath.Select(group => new AnimationRig(group.Key)))
            .DistinctBy(rig => rig.GlbRelativePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        actorRigs = rigsByPath.Select(rig =>
        {
            string path = rig.GlbRelativePath.Replace('\\', '/');
            return new ActorRig(path, AssetLeaf(AssetFileName(path)), DoorMeshStem(path),
                DoorMeshStem(rig.PackageName ?? ""), clipsByPath[path].ToArray());
        }).ToArray();
    }

    public int Count => clips.Length;

    public static AnimationCatalog Load(string? path = null)
    {
        path ??= Path.Combine(GamePaths.CacheRoot, "animations", "manifest.json");
        try
        {
            using var file = File.OpenRead(path);
            var manifest = JsonSerializer.Deserialize<AnimationManifest>(file,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            var valid = manifest?.Clips?.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name)
                && !string.IsNullOrWhiteSpace(c.Role) && IsRelativeAssetPath(c.GlbRelativePath)
                && float.IsFinite(c.DurationSeconds) && c.DurationSeconds >= 0).ToArray();
            return new(valid ?? [], manifest?.Rigs);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            return new([]);
        }
    }

    private static bool IsRelativeAssetPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && !path.StartsWith('\\')
        && !path.Contains(':') && !path.Split('/', '\\').Contains("..");

    private AnimationClip? Find(string role, string slot, string? plasmid = null) =>
        clips.FirstOrDefault(c => c.Role.Equals(role, IgnoreCase) && MatchesSlot(c, slot, plasmid));

    private static bool MatchesSlot(AnimationClip clip, string slot, string? plasmid = null) =>
        (clip.Slot ?? clip.Name).Equals(slot, IgnoreCase) && string.Equals(clip.PlasmidName, plasmid, IgnoreCase);

    private static string EnemySlot(EnemyAnimIntent intent) =>
        intent == EnemyAnimIntent.Chase ? "Run" : intent.ToString();

    public AnimationClip? TryResolveEnemyClip(EnemyArchetype archetype, EnemyAnimIntent intent) =>
        Find(archetype.ToString(), EnemySlot(intent));

    public AnimationClip? TryResolveEnemyVariantClip(EnemyArchetype archetype, EnemyAnimIntent intent, int variantSeed)
    {
        if (archetype == EnemyArchetype.Splicer && splicerVariants.Length > 1)
        {
            // Select a rig independently of the intent so the same seed keeps its appearance.
            int index = variantSeed % splicerVariants.Length;
            if (index < 0)
                index += splicerVariants.Length;
            string slot = EnemySlot(intent);
            var clip = splicerVariants[index].FirstOrDefault(c => MatchesSlot(c, slot));
            if (clip is not null)
                return clip;
        }
        return TryResolveEnemyClip(archetype, intent);
    }

    public AnimationClip? TryResolveWeaponClip(ActiveWeaponKind weapon, WeaponAnimIntent intent)
    {
        string role = $"FirstPerson{weapon}";
        return Find(role, intent.ToString()) ??
            (intent == WeaponAnimIntent.Attack ? Find(role, weapon == ActiveWeaponKind.Pistol ? "Fire" : "Swing") : null);
    }

    public AnimationClip? TryResolvePlasmidClip(string plasmidName, PlasmidAnimIntent intent) =>
        Find("FirstPersonPlasmid", intent.ToString(), plasmidName) ?? Find("FirstPersonPlasmid", intent.ToString());

    public AnimationClip? TryResolveNamedClip(string animationName) =>
        string.IsNullOrWhiteSpace(animationName) ? null : FindNamed(clips, animationName);

    public AnimationClip? TryResolveActorClip(string? meshOrPackageHint, string? clipName)
    {
        if (string.IsNullOrWhiteSpace(clipName))
        {
            var candidates = GetClipsForMesh(meshOrPackageHint);
            return candidates.FirstOrDefault(c => MatchesSlot(c, "Default")) ??
                candidates.FirstOrDefault(c => MatchesSlot(c, "Idle")) ??
                candidates.FirstOrDefault(c => c.Name.Split('_', '-', ' ').Contains("Idle", StringComparer.OrdinalIgnoreCase)) ??
                candidates.FirstOrDefault();
        }

        string name = clipName.Trim();
        foreach (var matches in FindActorRigs(meshOrPackageHint).GroupBy(match => match.Rank))
        {
            if (FindNamed(matches.SelectMany(match => match.Rig.Clips), name) is { } clip)
                return clip;
        }
        return FindNamed(clips, name);
    }

    public string? TryResolveGlbPathForMesh(string? meshOrPackageHint) =>
        FindActorRig(meshOrPackageHint)?.Path;

    public IReadOnlyList<AnimationClip> GetClipsForMesh(string? meshOrPackageHint) =>
        FindActorRig(meshOrPackageHint)?.Clips ?? [];

    private ActorRig? FindActorRig(string? hint) => FindActorRigs(hint).FirstOrDefault().Rig;

    private IEnumerable<(ActorRig Rig, int Rank)> FindActorRigs(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint))
            return [];

        string path = hint.Trim().Replace('\\', '/');
        string asset = AssetFileName(path);
        string meshName = AssetLeaf(asset);
        string meshStem = DoorMeshStem(path);
        if (meshStem.Length == 0)
            return [];

        int groupSeparator = asset.IndexOf('.');
        string packageStem = TrimDoorMeshSuffix(NormalizeDoorName(
            groupSeparator >= 0 ? asset[..groupSeparator] : asset));
        return actorRigs.Select(rig => (Rig: rig, Rank: MatchRank(rig)))
            .Where(match => match.Rank >= 0)
            .OrderBy(match => match.Rank);

        int MatchRank(ActorRig rig)
        {
            if (rig.Path.Equals(path, IgnoreCase))
                return 0;
            bool samePackage = rig.PackageStem.Length > 0 && rig.PackageStem.Equals(packageStem, IgnoreCase);
            if (rig.MeshName.Equals(meshName, IgnoreCase))
                return samePackage ? 1 : 2;
            if (rig.MeshStem.Equals(meshStem, IgnoreCase))
                return samePackage ? 3 : 4;
            return samePackage ? 5 : -1;
        }
    }

    public AnimationClip? TryResolveDoorClip(string? doorAnimName, string? doorMeshHint = null)
    {
        string? name = doorAnimName?.Trim();
        string meshStem = string.IsNullOrWhiteSpace(doorMeshHint) ? "" : DoorMeshStem(doorMeshHint.Trim());
        if (!string.IsNullOrEmpty(name))
        {
            IEnumerable<AnimationClip> candidates = doorClips;
            if (meshStem.Length > 0 && (name.Equals("Open", IgnoreCase) || name.Equals("Close", IgnoreCase)))
                candidates = candidates.Where(c => MatchesDoorMesh(c, meshStem));
            if (FindNamed(candidates, name) is { } named)
                return named;
        }

        if (meshStem.Length == 0)
            return null;

        if (name?.Contains("Close", IgnoreCase) == true)
            return FindDoorAction(meshStem, "Close");
        if (name?.Contains("Open", IgnoreCase) == true)
            return FindDoorAction(meshStem, "Open");
        return FindDoorAction(meshStem, "Open") ?? FindDoorAction(meshStem, "Close");
    }

    private static AnimationClip? FindNamed(IEnumerable<AnimationClip> candidates, string name) =>
        candidates.FirstOrDefault(c => c.Name.Equals(name, IgnoreCase)) ??
        candidates.FirstOrDefault(c => c.Name.StartsWith(name, IgnoreCase));

    private AnimationClip? FindDoorAction(string meshStem, string action)
    {
        AnimationClip? suffixed = null;
        foreach (var clip in doorClips)
        {
            string name = NormalizeDoorName(clip.Name);
            int actionIndex = name.LastIndexOf(action, IgnoreCase);
            if (actionIndex < 0 || (!MatchesDoorMesh(clip, meshStem) &&
                !TrimDoorMeshSuffix(name[..actionIndex]).Equals(meshStem, IgnoreCase)))
                continue;

            if (actionIndex + action.Length == name.Length)
                return clip;
            suffixed ??= clip;
        }
        return suffixed;
    }

    private static bool MatchesDoorMesh(AnimationClip clip, string meshStem) =>
        DoorMeshStem(clip.GlbRelativePath).Equals(meshStem, IgnoreCase);

    private static string DoorMeshStem(string asset) =>
        TrimDoorMeshSuffix(NormalizeDoorName(AssetLeaf(AssetFileName(asset))));

    private static string AssetFileName(string asset)
    {
        asset = asset.Replace('\\', '/');
        asset = asset[(asset.LastIndexOf('/') + 1)..];
        return asset.EndsWith(".glb", IgnoreCase) ? asset[..^4] : asset;
    }

    private static string AssetLeaf(string asset) => asset[(asset.LastIndexOf('.') + 1)..];

    private static string NormalizeDoorName(string value) => string.Concat(value.Where(char.IsLetterOrDigit));

    private static string TrimDoorMeshSuffix(string name)
    {
        foreach (string suffix in DoorMeshSuffixes)
            if (name.Length > suffix.Length && name.EndsWith(suffix, IgnoreCase))
                return name[..^suffix.Length];
        return name;
    }

    private sealed record ActorRig(string Path, string MeshName, string MeshStem, string PackageStem,
        IReadOnlyList<AnimationClip> Clips);
}
