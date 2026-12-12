using System.Numerics;
using DeepSea.Packages;

namespace DeepSea.Inspector;

internal static class Program
{
    private static int Main(string[] args)
    {
        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        if (cmd is "help" or "-h" or "--help")
        {
            PrintHelp();
            return 0;
        }

        string? originalRoot = GamePaths.FindOriginalRoot(GetArg(args, "--original-root"));
        if (originalRoot is null || !Directory.Exists(Path.Combine(originalRoot, "Content", "Maps")))
        {
            Console.Error.WriteLine("Original campaign maps were not found. Set DEEPSEA_ORIGINAL_ROOT or pass --original-root.");
            return 1;
        }
        bool originalTexturesOnly = args.Contains("--no-remastered-textures")
            || string.Equals(GetArg(args, "--texture-mode"), "original", StringComparison.OrdinalIgnoreCase);
        string? remasteredRoot = GamePaths.FindRemasteredRoot(GetArg(args, "--remastered-root"), originalTexturesOnly);

        switch (cmd)
        {
            case "list-maps":
                foreach (var m in BsmLevelLoader.DiscoverCampaignMaps(originalRoot))
                    Console.WriteLine(m);
                return 0;

            case "load-stats":
                {
                    if (args.Length < 2 || !BsmLevelLoader.DiscoverCampaignMaps(originalRoot)
                            .Contains(args[1], StringComparer.Ordinal))
                    {
                        Console.Error.WriteLine("Specify one installed campaign map from list-maps.");
                        return 2;
                    }

                    string path = Path.Combine(originalRoot, "Content", "Maps", args[1]);
                    var level = BsmLevelLoader.LoadMap(path, decodeTextures: false);
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        level.Stats.MapName,
                        level.Stats.LoadMilliseconds,
                        process.PeakWorkingSet64
                    }));
                    GC.KeepAlive(level);
                    return 0;
                }

            case "audit-geometry":
                return AuditGeometry(originalRoot, GetTestMaps(args, originalRoot), args.Contains("--details"), phase2: false);

            case "inspect":
                {
                    string mapName = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : "1-Welcome.bsm";
                    string mapPath = Path.IsPathRooted(mapName) ? mapName : Path.Combine(originalRoot, "Content", "Maps", mapName);
                    var origBulk = TryLoadCatalog(Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc"));
                    var remBulk = remasteredRoot is not null
                        ? TryLoadCatalog(Path.Combine(remasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc"))
                        : null;
                    var level = BsmLevelLoader.LoadMap(mapPath, origBulk, remBulk, decodeTextures: true);
                    PrintStats(level.Stats);
                    Console.WriteLine($"  PlayerStarts: {level.PlayerStarts.Count}");
                    foreach (var ps in level.PlayerStarts.Take(3))
                        Console.WriteLine($"    {ps.ActorName} @ ({ps.Position.X:F2}, {ps.Position.Y:F2}, {ps.Position.Z:F2}) yaw={ps.YawRadians:F2}");
                    return 0;
                }

            case "test-maps":
                {
                    var maps = GetTestMaps(args, originalRoot);
                    var origBulk = TryLoadCatalog(Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc"));
                    var remBulk = remasteredRoot is not null
                        ? TryLoadCatalog(Path.Combine(remasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc"))
                        : null;
                    Console.WriteLine($"Bulk catalogs: Original={origBulk?.EntryCount ?? 0} entries, Remastered={remBulk?.EntryCount ?? 0} entries");
                    if (args.Contains("--metadata-only"))
                        return AuditGeometry(originalRoot, maps, args.Contains("--details"), phase2: false);
                    foreach (var map in maps)
                    {
                        string path = Path.Combine(originalRoot, "Content", "Maps", map);
                        if (!File.Exists(path)) { Console.WriteLine($"SKIP {map} (missing)"); continue; }
                        var level = BsmLevelLoader.LoadMap(path, origBulk, remBulk, decodeTextures: true);
                        PrintStats(level.Stats);
                    }
                    return 0;
                }

            case "scan-actions":
                {
                    var summary = BsmLevelLoader.ScanCampaignActions(originalRoot);
                    Console.WriteLine($"=== BioShock 1 Campaign Action Scan ({summary.MapsScanned} maps) ===");
                    Console.WriteLine($"Total Scripts: {summary.TotalScripts:N0} | Total Actions: {summary.TotalActions:N0} | Unique Action classes: {summary.ActionClassCounts.Count}");
                    Console.WriteLine();
                    Console.WriteLine("Rank | Action Class                             |  Count |  Cum %");
                    Console.WriteLine("-----+------------------------------------------+--------+-------");
                    int cumulative = 0, rank = 0;
                    foreach (var (cls, cnt) in summary.ActionClassCounts.OrderByDescending(kv => kv.Value).Take(55))
                    {
                        rank++;
                        cumulative += cnt;
                        double pct = summary.TotalActions > 0 ? 100.0 * cumulative / summary.TotalActions : 0;
                        Console.WriteLine($"{rank,4} | {cls,-40} | {cnt,6} | {pct,5:F1}%");
                    }
                    Console.WriteLine();
                    Console.WriteLine($"Top 15 Reaction classes (of {summary.ReactionClassCounts.Count}):");
                    foreach (var (cls, cnt) in summary.ReactionClassCounts.OrderByDescending(kv => kv.Value).Take(15))
                        Console.WriteLine($"  {cls,-40} {cnt,6}");
                    Console.WriteLine();
                    Console.WriteLine($"Top 15 Message classes (of {summary.MessageClassCounts.Count}):");
                    foreach (var (cls, cnt) in summary.MessageClassCounts.OrderByDescending(kv => kv.Value).Take(15))
                        Console.WriteLine($"  {cls,-40} {cnt,6}");
                    return 0;
                }

            case "audit":
                {
                    var maps = new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" };
                    foreach (var map in maps)
                    {
                        string path = Path.Combine(originalRoot, "Content", "Maps", map);
                        var lvl = BsmLevelLoader.LoadMap(path, null, null, decodeTextures: false);
                        Console.WriteLine($"=== AUDIT {map} ===");
                        Console.WriteLine("  Top mesh actor classes:");
                        foreach (var g in lvl.Instances.GroupBy(i => i.ClassName).OrderByDescending(g => g.Count()).Take(18))
                            Console.WriteLine($"    {g.Key,-38} {g.Count(),5}");
                        Console.WriteLine("  PlayerStarts:");
                        foreach (var ps in lvl.PlayerStarts)
                            Console.WriteLine($"    {ps.ActorName,-25} ({ps.Position.X:F1}, {ps.Position.Y:F1}, {ps.Position.Z:F1})");
                        Console.WriteLine("  Editor/Utility/Proxy materials:");
                        foreach (var mat in lvl.Materials.Values.Where(m =>
                            m.FullName.Contains("Editor", StringComparison.OrdinalIgnoreCase) ||
                            m.FullName.Contains("Utility", StringComparison.OrdinalIgnoreCase) ||
                            m.FullName.Contains("Engine_res", StringComparison.OrdinalIgnoreCase) ||
                            m.FullName.Contains("Proxy", StringComparison.OrdinalIgnoreCase) ||
                            m.FullName.Contains("Collision", StringComparison.OrdinalIgnoreCase)).Take(12))
                            Console.WriteLine($"    {mat.FullName} ({mat.ClassName})");
                        Console.WriteLine("  High-emissive no-texture materials:");
                        foreach (var mat in lvl.Materials.Values.Where(m => m.EmissionTextureRef == 0 && m.EmissiveBrightness > 0.1f).Take(10))
                            Console.WriteLine($"    {mat.FullName} ({mat.ClassName}) br={mat.EmissiveBrightness:F2} col=({mat.EmissiveColor.R},{mat.EmissiveColor.G},{mat.EmissiveColor.B})");
                    }
                    return 0;
                }

            case "diagnose":
                {
                    string mapName = args.Length > 1 ? args[1] : "1-Welcome.bsm";
                    string mapPath = Path.IsPathRooted(mapName) ? mapName : Path.Combine(originalRoot, "Content", "Maps", mapName);
                    var pkg = new UnrealPackage(mapPath);
                    var lvl = BsmLevelLoader.LoadMap(mapPath, null, null, decodeTextures: false);

                    Console.WriteLine($"=== DIAGNOSE {mapName} ===");
                    Console.WriteLine($"Total parsed lights: {lvl.Lights.Count}");
                    Console.WriteLine("Sample raw Light actor properties (first 8 Light exports):");
                    int shownLights = 0;
                    foreach (var exp in pkg.Exports)
                    {
                        string cls = pkg.GetClassName(exp);
                        if (!(cls.Equals("Light", StringComparison.OrdinalIgnoreCase) || cls.EndsWith("Light", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if ((exp.ObjectFlags & 0x02000000) == 0) continue;
                        try
                        {
                            var p = PropertyReader.ReadObjectProperties(pkg, exp, out _, isActor: true);
                            var lightKeys = p.All.Where(kv =>
                                kv.Name.Contains("Light", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Shadow", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Color", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Radius", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Bright", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Falloff", StringComparison.OrdinalIgnoreCase) ||
                                kv.Name.Contains("Intensity", StringComparison.OrdinalIgnoreCase));
                            Console.WriteLine($"  {exp.Name} ({cls}): " + string.Join(", ", lightKeys.Select(kv => $"{kv.Name}[{kv.Kind}]={kv.Value}")));
                            if (++shownLights >= 12) break;
                        }
                        catch { }
                    }

                    Console.WriteLine("Parsed light range/brightness stats:");
                    if (lvl.Lights.Count > 0)
                    {
                        Console.WriteLine($"  Brightness: min={lvl.Lights.Min(l => l.Brightness):F2}, med={lvl.Lights.OrderBy(l => l.Brightness).ElementAt(lvl.Lights.Count / 2).Brightness:F2}, max={lvl.Lights.Max(l => l.Brightness):F2}");
                        Console.WriteLine($"  RangeM:     min={lvl.Lights.Min(l => l.RangeMeters):F2}, med={lvl.Lights.OrderBy(l => l.RangeMeters).ElementAt(lvl.Lights.Count / 2).RangeMeters:F2}, max={lvl.Lights.Max(l => l.RangeMeters):F2}");
                        Console.WriteLine($"  Kinds:      Omni={lvl.Lights.Count(l => l.Kind == LevelLightKind.Omni)}, Spot={lvl.Lights.Count(l => l.Kind == LevelLightKind.Spot)}, Dir={lvl.Lights.Count(l => l.Kind == LevelLightKind.Directional)}");
                    }

                    var spawn = lvl.PlayerStarts.Count > 1 ? lvl.PlayerStarts[1].Position : (lvl.PlayerStarts.FirstOrDefault()?.Position ?? System.Numerics.Vector3.Zero);
                    Console.WriteLine($"Materials on instances within 14m of spawn ({spawn.X:F1}, {spawn.Y:F1}, {spawn.Z:F1}):");
                    var nearMats = new HashSet<int>();
                    foreach (var inst in lvl.Instances.Where(i => i.Visible && System.Numerics.Vector3.Distance(i.Position, spawn) < 14f))
                    {
                        if (!lvl.StaticMeshes.TryGetValue(inst.StaticMeshRef, out var sm)) continue;
                        foreach (var sec in sm.Sections)
                            if (nearMats.Add(sec.MaterialRef) && lvl.Materials.TryGetValue(sec.MaterialRef, out var m))
                                Console.WriteLine($"  [{m.ShaderKind}/{m.BlendMode}] {m.FullName} ({m.ClassName}) alb={m.AlbedoTextureRef} em={m.EmissionTextureRef} emBr={m.EmissiveBrightness:F2} diff=({m.DiffuseColor.R},{m.DiffuseColor.G},{m.DiffuseColor.B})");
                    }

                    Console.WriteLine("Lights within 20m of spawn:");
                    foreach (var l in lvl.Lights.Where(l => System.Numerics.Vector3.Distance(l.Position, spawn) < 20f).Take(12))
                        Console.WriteLine($"  {l.ActorName} [{l.Kind}] dist={System.Numerics.Vector3.Distance(l.Position, spawn):F1}m br={l.Brightness:F2} range={l.RangeMeters:F1}m col=({l.Color.R},{l.Color.G},{l.Color.B})");

                    Console.WriteLine("All Additive/LightBeam/Emissive materials across map (top 15):");
                    foreach (var m in lvl.Materials.Values.Where(m => m.BlendMode == MaterialBlendMode.Additive || m.ShaderKind == MaterialShaderKind.LightBeam || m.EmissionTextureRef > 0).Take(15))
                        Console.WriteLine($"  [{m.ShaderKind}/{m.BlendMode}] {m.FullName} ({m.ClassName}) alb={m.AlbedoTextureRef} em={m.EmissionTextureRef} emBr={m.EmissiveBrightness:F2}");

                    return 0;
                }

            case "dump-shaders":
                {
                    string mapName = args.Length > 1 ? args[1] : "1-Welcome.bsm";
                    string mapPath = Path.IsPathRooted(mapName) ? mapName : Path.Combine(originalRoot, "Content", "Maps", mapName);
                    var pkg = new UnrealPackage(mapPath);
                    var targets = args.Length > 2
                        ? args.Skip(2).ToArray()
                        : new[] { "Pillar_01", "light_floor_diffuse_shader", "doorframe_light_diff_shader", "TunnelGlassDist_Shader", "Elevator_Frame_Diffuse_shader", "Bat_Vehicle_Interior", "VolumeLight", "Light_wall_shader" };
                    foreach (var e in pkg.Exports)
                    {
                        if (!targets.Any(t => e.Name.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                        string cls = pkg.GetClassName(e);
                        if (!MaterialReader.IsMaterialClass(cls)) continue;
                        var payload = pkg.GetPayload(e);
                        var r = new UnrealReader(payload);
                        _ = r.ReadInt32(); _ = r.ReadInt32();
                        var bag = PropertyReader.ReadTaggedProperties(pkg, ref r, isMaterialObject: true);
                        Console.WriteLine($"=== {pkg.GetFullName(e.Index)} ({cls}) ===");
                        foreach (var p in bag.All)
                        {
                            string val = p.Kind == PropertyKind.Object && p.Value is int obj && obj != 0
                                ? $"{obj} -> {pkg.GetFullName(obj)}"
                                : p.Value is MaskMaterialValue mm
                                    ? $"Mask(ref={mm.MaterialRef} -> {pkg.GetFullName(mm.MaterialRef)}, ch={mm.Channel})"
                                    : $"{p.Value}";
                            Console.WriteLine($"  {p.Name} [{p.Kind}/{p.StructName}] = {val}");
                        }
                    }
                    return 0;
                }

            case "inspect-phase2":
                {
                    string mapName = args.Length > 1 ? args[1] : "1-Welcome.bsm";
                    string mapPath = Path.IsPathRooted(mapName) ? mapName : Path.Combine(originalRoot, "Content", "Maps", mapName);
                    var pkg = new UnrealPackage(mapPath);
                    Console.WriteLine($"=== PHASE 2 INSPECT {mapName} ===");

                    // 1) Interactive actor class counts (Door, Button, Switch, Trigger, Diary, Vendor, Pickup, Pawn, Sound)
                    var interesting = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var sampleActors = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in pkg.Exports)
                    {
                        if ((e.ObjectFlags & 0x02000000) == 0) continue;
                        string cls = pkg.GetClassName(e);
                        if (cls.Contains("Door", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Switch", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Trigger", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Diary", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Audio", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Sound", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Pickup", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Vending", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Health", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Elevator", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Script", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Splicer", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Turret", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("Camera", StringComparison.OrdinalIgnoreCase))
                        {
                            interesting[cls] = interesting.GetValueOrDefault(cls) + 1;
                            sampleActors.TryAdd(cls, e);
                        }
                    }
                    Console.WriteLine("Interactive / Script / Sound placed classes (top 30):");
                    foreach (var (cls, cnt) in interesting.OrderByDescending(kv => kv.Value).Take(30))
                        Console.WriteLine($"  {cls,-42} {cnt,5}");

                    // 2) Dump properties of first 2 Script, 2 Door, 2 TriggerVolume, 2 AmbientSound/Sound actors
                    void DumpSample(string label, Func<ExportEntry, string, bool> match, int max = 2, bool isActor = true)
                    {
                        Console.WriteLine($"\n--- Sample {label} ---");
                        int shown = 0;
                        foreach (var e in pkg.Exports)
                        {
                            string cls = pkg.GetClassName(e);
                            if (!match(e, cls)) continue;
                            try
                            {
                                var bag = PropertyReader.ReadObjectProperties(pkg, e, out int nativePos, isActor: isActor);
                                Console.WriteLine($"  [{e.Index}] {pkg.GetFullName(e.Index)} ({cls}) nativeStart={nativePos}/{e.SerialSize}");
                                foreach (var p in bag.All.Take(22))
                                {
                                    string v = p.Kind == PropertyKind.Object && p.Value is int o && o != 0
                                        ? $"{o}->{pkg.GetFullName(o)}({(o > 0 ? pkg.GetClassName(pkg.GetExport(o)!) : "imp")})"
                                        : p.Value is IReadOnlyList<int> arr
                                            ? "[" + string.Join(", ", arr.Take(6).Select(x => x > 0 ? $"{x}:{pkg.GetClassName(pkg.GetExport(x)!)}" : $"{x}")) + (arr.Count > 6 ? ",..." : "") + "]"
                                            : $"{p.Value}";
                                    Console.WriteLine($"    {p.Name}[{p.Kind}/{p.StructName}] = {v}");
                                }
                                if (++shown >= max) break;
                            }
                            catch (Exception ex) { Console.WriteLine($"  ERR {e.Name}: {ex.Message}"); }
                        }
                    }

                    DumpSample("Door", (e, c) => (e.ObjectFlags & 0x02000000) != 0 && c.Contains("Door", StringComparison.OrdinalIgnoreCase), 3, true);
                    DumpSample("TriggerVolume", (e, c) => (e.ObjectFlags & 0x02000000) != 0 && c.Contains("Trigger", StringComparison.OrdinalIgnoreCase), 2, true);
                    DumpSample("Script", (e, c) => c.Equals("Script", StringComparison.OrdinalIgnoreCase), 3, false);
                    DumpSample("ActionOpenDoor/ActionPlaySound/ActionWait", (e, c) => c is "ActionOpenDoor" or "ActionPlaySound" or "ActionWait" or "ActionIf" or "ActionChangeCollision", 5, false);
                    DumpSample("AmbientSound/Sound", (e, c) => (e.ObjectFlags & 0x02000000) != 0 && c.Contains("Sound", StringComparison.OrdinalIgnoreCase), 2, true);
                    return 0;
                }

            case "test-phase2":
                {
                    var maps = GetTestMaps(args, originalRoot);
                    var fsb = new FsbAudioCatalog(Path.Combine(originalRoot, "Content", "Sounds_Windows"));
                    var ini = new ConfigIniArchive(Path.Combine(originalRoot, "Content", "ConfigINI.IBF"));
                    var (wrench, pistol, bolt) = ini.ReadCoreCombatConfigs();
                    Console.WriteLine($"FSB Audio: {fsb.BankCount} banks, {fsb.Samples.Count} tracks | ConfigINI: {ini.FileNames.Count} files");
                    Console.WriteLine($"  Wrench: range={wrench.TraceDistanceMeters:F2}m shockMult={wrench.ShockedBonusMultiplier:F1}x | Pistol: mag={pistol.MagazineSize} maxRes={pistol.MaxAmmoReserve} | Bolt: '{bolt.FriendlyName}'");
                    if (args.Contains("--metadata-only"))
                        return AuditGeometry(originalRoot, maps, args.Contains("--details"), phase2: true, ini);
                    foreach (var map in maps)
                    {
                        string path = Path.Combine(originalRoot, "Content", "Maps", map);
                        if (!File.Exists(path)) continue;
                        var lvl = BsmLevelLoader.LoadMap(path, null, null, decodeTextures: false);
                        int matchedSounds = lvl.SoundZones.Count(sz =>
                            fsb.FindMatch(sz.Schema1 ?? "") is not null || fsb.FindMatch(sz.Schema2 ?? "") is not null);
                        Console.WriteLine($"{lvl.MapName,-14} | {lvl.Stats.LoadMilliseconds,5:F0}ms | Doors={lvl.Doors.Count,3} | Inter={lvl.Interactables.Count,3} | Enemies={lvl.EnemySpawns.Count,3} (Skel={lvl.SkeletalMeshes.Count,2}) | Triggers={lvl.TriggerZones.Count,3} | Scripts={lvl.ScriptGraph.Scripts.Count,3}");
                    }
                    return 0;
                }

            default:
                PrintHelp();
                return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: DeepSea.Inspector <command> [map.bsm] [options]");
        Console.WriteLine("Commands: list-maps, load-stats, inspect, audit-geometry, test-maps, scan-actions, audit, diagnose, dump-shaders, inspect-phase2, test-phase2");
        Console.WriteLine("Options: --original-root <path>, --remastered-root <path>, --texture-mode original, --no-remastered-textures, --all, --details, --metadata-only");
    }

    private static IReadOnlyList<string> GetTestMaps(string[] args, string originalRoot) =>
        args.Contains("--all")
            ? BsmLevelLoader.DiscoverCampaignMaps(originalRoot)
            : ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm", "4-Recreation.bsm"];

    private static int AuditGeometry(string originalRoot, IReadOnlyList<string> maps, bool details, bool phase2,
        ConfigIniArchive? config = null)
    {
        var reader = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        if (config is null)
        {
            string iniPath = Path.Combine(originalRoot, "Content", "ConfigINI.IBF");
            if (File.Exists(iniPath)) config = new ConfigIniArchive(iniPath);
        }

        foreach (string map in maps)
        {
            int parsedBefore = reader.ParsedClassCount;
            var package = new UnrealPackage(Path.Combine(originalRoot, "Content", "Maps", map));
            var actors = BsmLevelLoader.ReadPlacementMetadata(package, reader, config);
            var link = BspModelReader.ReadLevelLink(package);
            var model = BspModelReader.ReadBspModel(package, link.ModelExportRef);
            var polygons = model.Nodes.Where(node => node.VertexCount >= 3).ToArray();
            var doors = actors.Where(actor => actor.IsDoor).ToArray();
            var switches = actors.Where(actor => actor.IsSwitch).ToArray();
            var materials = new Dictionary<int, ResolvedMaterial>();
            var textureSizes = new Dictionary<int, (int W, int H)>();
            int collinear = 0, invisibleSolid = 0, nonSolid = 0, hidden = 0, twoSided = 0;
            int windingChanges = 0, upwardSolidWindingChanges = 0;
            foreach (var node in polygons)
            {
                if ((uint)node.SurfaceIndex >= (uint)model.Surfaces.Length ||
                    node.FirstVertex < 0 || node.FirstVertex > model.VertPointIndices.Length - node.VertexCount)
                    continue;
                var surface = model.Surfaces[node.SurfaceIndex];
                uint flags = surface.PolyFlags;
                if ((flags & 0x100u) != 0) twoSided++;
                if ((flags & (0x04u | 0x80u | 0x04000000u)) != 0)
                {
                    hidden++;
                    continue;
                }
                if ((flags & 8u) != 0) nonSolid++;
                if ((flags & 1u) != 0)
                {
                    if ((flags & 8u) == 0) invisibleSolid++;
                    continue;
                }

                _ = MaterialReader.Resolve(package, surface.MaterialRef, materials, textureSizes);
                var p0 = GetPoint(node.FirstVertex);
                var p1 = GetPoint(node.FirstVertex + 1);
                var p2 = GetPoint(node.FirstVertex + 2);
                var firstTriangle = Vector3.Cross(p2 - p0, p1 - p0);
                if (firstTriangle.LengthSquared() == 0) collinear++;

                var summed = firstTriangle;
                for (int i = 2; i < node.VertexCount - 1; i++)
                    summed += Vector3.Cross(GetPoint(node.FirstVertex + i + 1) - p0, GetPoint(node.FirstVertex + i) - p0);
                var plane = UnrealCoords.ToGodotDirection(new Vector3(node.Plane.X, node.Plane.Y, node.Plane.Z));
                if ((Vector3.Dot(firstTriangle, plane) < 0) != (Vector3.Dot(summed, plane) < 0))
                {
                    windingChanges++;
                    if ((flags & 8u) == 0 && plane.Y > 0.5f * plane.Length()) upwardSolidWindingChanges++;
                }
            }

            var blockingMeshes = actors.Where(actor => actor.Collidable)
                .Select(actor => actor.StaticMesh).OfType<PackageObjectReference>().Distinct().ToArray();
            int collisionDisabled = 0, withoutCollisionSlots = 0, unknownCollisionSlots = 0;
            foreach (var mesh in blockingMeshes)
            {
                var export = mesh.Package.GetExport(mesh.Index)!;
                try
                {
                    var properties = PropertyReader.ReadObjectProperties(mesh.Package, export, out _);
                    if (properties.GetBool("NeverCollide")) collisionDisabled++;
                    else if (properties.GetStructArray("Materials") is not { Count: > 0 } slots) unknownCollisionSlots++;
                    else if (!slots.Any(slot => slot.GetBool("EnableCollision"))) withoutCollisionSlots++;
                }
                catch (InvalidDataException)
                {
                    unknownCollisionSlots++;
                }
            }

            Console.WriteLine($"{map}: defaults added={reader.ParsedClassCount - parsedBefore}; " +
                $"doors with mesh={doors.Count(HasMesh)}/{doors.Length}, bounds={doors.Count(actor => actor.BoundsSizeMeters is not null)}, " +
                $"linked={doors.Count(actor => actor.LinkedSwitchLabel is not null)}, shock={doors.Count(actor => actor.IsShockable)}; " +
                $"switches with mesh={switches.Count(HasMesh)}/{switches.Length}, declared={switches.Count(HasMeshReference)}; " +
                $"static references={actors.Count(actor => actor.StaticMesh is not null)}, skeletal references={actors.Count(actor => actor.SkeletalMesh is not null)}, " +
                $"skeletal placements with material refs={actors.Count(actor => actor.SkeletalMaterialReferences.Any(material => material.Index != 0))}");
            Console.WriteLine($"  BSP polygons={polygons.Length}, two-sided={twoSided}, visible collinear starts={collinear}, " +
                $"winding changes={windingChanges}, upward solid winding changes={upwardSolidWindingChanges}, " +
                $"non-solid={nonSolid}, invisible solid={invisibleSolid}, portal/backdrop/zone={hidden}; " +
                $"BSP cutouts={materials.Values.Count(material => material.BlendMode == MaterialBlendMode.Cutout)}, " +
                $"without mask={materials.Values.Count(material => material.BlendMode == MaterialBlendMode.Cutout && material.OpacityTextureRef == 0)}");
            Console.WriteLine($"  Static mesh collision metadata: blocking meshes={blockingMeshes.Length}, never collide={collisionDisabled}, " +
                $"no enabled material slot={withoutCollisionSlots}, slots unavailable={unknownCollisionSlots}; " +
                $"fluid actors={actors.Count(actor => actor.ClassName.Equals("FluidSurfaceInfo", StringComparison.OrdinalIgnoreCase))}");
            if (phase2)
            {
                var scripts = ScriptGraphReader.Extract(package);
                Console.WriteLine($"  Scripts={scripts.Scripts.Count}, action nodes={scripts.Nodes.Count}; " +
                    $"triggers={actors.Count(actor => actor.ClassName is "TriggerVolume" or "TriggerRadius")}");
            }

            if (details)
                foreach (var actor in doors.Concat(switches))
                {
                    var mesh = actor.StaticMesh ?? actor.SkeletalMesh;
                    var declared = actor.EffectiveProperties.StaticMesh.Index != 0
                        ? actor.EffectiveProperties.StaticMesh : actor.EffectiveProperties.SkeletalMesh;
                    string meshStatus = mesh is { } resolved ? resolved.Package.GetFullName(resolved.Index) :
                        declared.Index != 0 ? $"unresolved {declared.Package.GetFullName(declared.Index)}" : "none";
                    Console.WriteLine($"  {actor.Label ?? actor.Actor.Name} ({actor.ClassName}): mesh={meshStatus}; " +
                        $"bounds={actor.BoundsSizeMeters is not null}; switch={actor.LinkedSwitchLabel ?? "-"}; shock={actor.IsShockable}");
                }

            Vector3 GetPoint(int vertex)
            {
                int index = model.VertPointIndices[vertex];
                return (uint)index < (uint)model.Points.Length ? UnrealCoords.ToGodotPoint(model.Points[index]) :
                    new Vector3(float.NaN);
            }
        }
        return maps.Count == 0 ? 1 : 0;

        static bool HasMesh(ActorPlacementMetadata actor) => actor.StaticMesh is not null || actor.SkeletalMesh is not null;
        static bool HasMeshReference(ActorPlacementMetadata actor) =>
            actor.EffectiveProperties.StaticMesh.Index != 0 || actor.EffectiveProperties.SkeletalMesh.Index != 0;


    }

    private static BulkTextureCatalog? TryLoadCatalog(string path) => File.Exists(path) ? new BulkTextureCatalog(path) : null;

    private static void PrintStats(LevelLoadStats s)
    {
        double remPct = s.TextureCount > 0 ? 100.0 * s.RemasteredTextureCount / s.TextureCount : 0;
        Console.WriteLine(
            $"{s.MapName,-14} | {s.LoadMilliseconds,6:F0} ms | Actors={s.TotalActors,5} | Meshes={s.StaticMeshCount,4} Inst={s.PlacedInstanceCount,4} | " +
            $"BSP={s.BspSurfaceCount,3} surf ({s.SolidCollisionTriangles,6} col tris) | Lights={s.LightCount,3} | " +
            $"Tex={s.TextureCount,4} (RemHiRes={s.RemasteredTextureCount,4} [{remPct,4:F0}%], OrigBlk={s.OriginalBulkTextureCount,3}, Inline={s.InlineTextureCount,3})");
    }

    private static string? GetArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
