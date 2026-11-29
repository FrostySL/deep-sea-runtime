using System.Text;
using System.Text.Json;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.AssetCooker;

internal static class Program
{
    // Each GLB lives under a role folder. Animation extras can supply role, slot, and plasmidName.
    internal static int Main(string[] args)
    {
        if (args is ["cook-animations" or "list-packages"])
            return RunScanOrCook(args[0], Path.Combine(GamePaths.CacheRoot, "animations"));
        if (args is ["cook-animations" or "list-packages", "--out", var directory] && !string.IsNullOrWhiteSpace(directory))
            return RunScanOrCook(args[0], directory);
        if (args is ["trim-glb", ..])
            return RunTrimGlb(args);

        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  DeepSea.AssetCooker <cook-animations|list-packages> [--out <directory of GLB role folders>]");
        Console.Error.WriteLine("  DeepSea.AssetCooker trim-glb --in <src.glb> --out <dst.glb> [--clips <a,b,c>]");
    }

    private static int RunTrimGlb(string[] args)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || args[i] is not ("--in" or "--out" or "--clips") ||
                !options.TryAdd(args[i], args[i + 1]))
            {
                PrintUsage();
                return 2;
            }
        }

        if (!options.TryGetValue("--in", out string? source) || string.IsNullOrWhiteSpace(source) ||
            !options.TryGetValue("--out", out string? destination) || string.IsNullOrWhiteSpace(destination))
        {
            PrintUsage();
            return 2;
        }

        try
        {
            string[]? keepClips = options.GetValueOrDefault("--clips")?
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var result = GlbTrimmer.Trim(source, destination, keepClips);
            Console.WriteLine($"GLB bytes: {result.SourceBytes} -> {result.OutputBytes}; clips: {result.SourceClipCount} -> {result.OutputClipCount}");
            Console.WriteLine($"Kept clips: {string.Join(", ", result.KeptClipNames)}");
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException
            or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int RunScanOrCook(string mode, string outDir)
    {
        try
        {
            var root = Path.GetFullPath(outDir);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            };
            List<AnimationClip> clips = [];
            List<AnimationRig> rigs = [];
            var previous = mode == "cook-animations" ? ReadManifest(root) : null;
            var previousRigs = (previous?.Rigs ?? []).Where(r => !string.IsNullOrWhiteSpace(r?.GlbRelativePath))
                .ToLookup(r => r.GlbRelativePath.Replace('\\', '/'), r => r.PackageName, StringComparer.OrdinalIgnoreCase);
            var previousClips = (previous?.Clips ?? []).Where(c => !string.IsNullOrWhiteSpace(c?.GlbRelativePath))
                .ToLookup(c => c.GlbRelativePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(root, "*.glb", options).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!relative.Contains('/'))
                {
                    Console.Error.WriteLine($"Skipping {relative}: place the GLB in a role folder under --out.");
                    continue;
                }
                try
                {
                    clips.AddRange(ReadClips(file, relative, previousClips[relative]));
                    rigs.Add(new(relative, previousRigs[relative].FirstOrDefault()));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException
                    or FormatException or IndexOutOfRangeException or KeyNotFoundException or ArgumentException)
                {
                    throw new InvalidDataException($"{relative}: {e.Message}", e);
                }
            }

            if (mode == "list-packages")
            {
                var clipsByPath = clips.ToLookup(c => c.GlbRelativePath);
                foreach (var rig in rigs)
                    Console.WriteLine($"{rig.GlbRelativePath}: {clipsByPath[rig.GlbRelativePath].Count()} named clips");
            }
            else
            {
                WriteManifest(root, clips, rigs);
                foreach (var role in clips.GroupBy(c => c.Role))
                    Console.WriteLine($"{role.Key}: {role.Count()} clips");
            }
            Console.WriteLine($"GLB packages: {rigs.Count}, named clips: {clips.Count}");
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static AnimationManifest? ReadManifest(string root)
    {
        string path = Path.Combine(root, "manifest.json");
        if (!File.Exists(path)) return null;

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<AnimationManifest>(stream,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            // A fresh scan can rebuild the manifest even if the previous JSON is malformed.
            return null;
        }
    }

    private static void WriteManifest(string root, List<AnimationClip> clips, List<AnimationRig> rigs)
    {
        var target = Path.Combine(root, "manifest.json");
        var content = JsonSerializer.SerializeToUtf8Bytes(new AnimationManifest([.. clips]) { Rigs = [.. rigs] },
            new JsonSerializerOptions { WriteIndented = true });
        if (File.Exists(target) && content.AsSpan().SequenceEqual(File.ReadAllBytes(target))) return;

        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, content);
            File.Move(temp, target, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static IEnumerable<AnimationClip> ReadClips(string file, string relative, IEnumerable<AnimationClip> previousClips)
    {
        using var stream = File.OpenRead(file);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        if (reader.ReadUInt32() != 0x46546C67 || reader.ReadUInt32() != 2 || reader.ReadUInt32() != stream.Length)
            throw new InvalidDataException("Invalid GLB header.");
        uint length = reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x4E4F534A || length > stream.Length - stream.Position || length > int.MaxValue)
            throw new InvalidDataException("Invalid GLB JSON chunk.");
        using var document = JsonDocument.Parse(reader.ReadBytes((int)length));
        var gltf = document.RootElement;
        if (!gltf.TryGetProperty("animations", out var animations)) yield break;
        int? motionNode = gltf.GetProperty("asset").TryGetProperty("extras", out var assetExtras) &&
            assetExtras.ValueKind == JsonValueKind.Object && assetExtras.TryGetProperty("rootMotionNode", out var node)
            ? node.GetInt32() : null;

        string folderRole = relative.Split('/')[0];
        var bindings = previousClips.ToLookup(c => c.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var animation in animations.EnumerateArray())
        {
            if (!animation.TryGetProperty("name", out var rawName) || string.IsNullOrWhiteSpace(rawName.GetString())) continue;
            var name = rawName.GetString()!;
            float duration = 0;
            foreach (var sampler in animation.GetProperty("samplers").EnumerateArray())
            {
                var input = gltf.GetProperty("accessors")[sampler.GetProperty("input").GetInt32()];
                float end = input.GetProperty("max")[0].GetSingle();
                if (!float.IsFinite(end) || end < 0) throw new InvalidDataException($"Invalid duration for clip {name}.");
                duration = Math.Max(duration, end);
            }
            bool hasMotion = motionNode.HasValue && animation.GetProperty("channels").EnumerateArray().Any(channel =>
            {
                var target = channel.GetProperty("target");
                return target.TryGetProperty("node", out var n) && n.GetInt32() == motionNode &&
                    target.GetProperty("path").GetString() is "translation" or "rotation";
            });
            animation.TryGetProperty("extras", out var extras);
            string? Extra(string key) => extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty(key, out var value)
                ? value.GetString() : null;

            // Keep caller-defined bindings on a rescan. Timing and root motion always come from the current GLB.
            var previous = bindings[name].FirstOrDefault();
            yield return new(Extra("role") ?? previous?.Role ?? folderRole, name, relative, duration, hasMotion,
                Extra("slot") ?? previous?.Slot ?? name, Extra("plasmidName") ?? previous?.PlasmidName);
        }
    }
}
