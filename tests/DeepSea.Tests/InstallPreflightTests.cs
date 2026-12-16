using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class InstallPreflightTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        string fixture = Directory.CreateTempSubdirectory("deepsea-install-").FullName;
        try
        {
            string original = Path.Combine(fixture, "Retail");
            string remastered = Path.Combine(fixture, "Overlay");
            check("launcher_missing_original_blocks_play", InstallPreflight.CheckOriginal(original) is not null, null);
            WriteBulk(remastered, "ContentBaked/pc/BulkContent");
            check("launcher_remastered_only_identified", InstallPreflight.CheckOriginal(remastered)?.Contains("BioShock Remastered") == true, null);
            check("launcher_remastered_texture_source_accepted",
                InstallPreflight.CheckRemastered(remastered, out var catalog) is null && catalog?.EntryCount == 1, null);
            CheckScenery(original, remastered, check);
            File.WriteAllBytes(Path.Combine(remastered, "ContentBaked/pc/BulkContent/test.blk"), [1]);
            check("launcher_incomplete_remastered_bulk_leaves_catalog_unavailable",
                InstallPreflight.CheckRemastered(remastered, out catalog) is not null && catalog is null, null);

            string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];
            string mapsDir = Directory.CreateDirectory(Path.Combine(original, "Content/Maps")).FullName;
            foreach (string map in maps) WriteMapHeader(Path.Combine(mapsDir, map));
            WriteBulk(original, "Content/BulkContent");
            const string config = "Content/ConfigINI.IBF";
            using (var writer = new BinaryWriter(File.Create(Path.Combine(original, config))))
            {
                foreach (string name in new[] { "Weapons.ini", "Plasmids.ini" })
                {
                    WriteName(writer, name);
                    writer.Write(1);
                    writer.Write((byte)'\n');
                }
            }
            const string audio = "Content/Sounds_Windows/streams_1_audio.fsb";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(original, audio))!);
            using (var writer = new BinaryWriter(File.Create(Path.Combine(original, audio))))
            {
                writer.Write("FSB3"u8);
                writer.Write(1);
                writer.Write(64);
                writer.Write(1);
                writer.Write(new byte[8 + 64 + 1]);
            }
            string? error = InstallPreflight.CheckOriginal(original);
            check("launcher_complete_original_accepted", error is null, error);
            check("launcher_original_cannot_supply_overlay", InstallPreflight.CheckRemastered(original) is not null, null);
            string[] required = [.. maps.Select(map => $"Content/Maps/{map}"), "Content/BulkContent/Catalog.bdc",
                "Content/BulkContent/test.blk", config, audio];
            foreach (string relative in required)
            {
                string path = Path.Combine(original, relative);
                File.Move(path, path + ".bak");
                error = InstallPreflight.CheckOriginal(original);
                check($"launcher_names_missing_{Path.GetFileName(relative)}", error?.Contains(relative) == true, error);
                File.WriteAllBytes(path, []);
                error = InstallPreflight.CheckOriginal(original);
                check($"launcher_rejects_empty_{Path.GetFileName(relative)}", error?.Contains(relative) == true, error);
                File.Move(path + ".bak", path, overwrite: true);
            }
            string bulkPath = Path.Combine(original, "Content/BulkContent/test.blk");
            File.WriteAllBytes(bulkPath, [1, 2]);
            error = InstallPreflight.CheckOriginal(original);
            check("launcher_rejects_nonempty_truncated_blk", error?.Contains("Content/BulkContent/test.blk") == true, error);
            string mapPath = Path.Combine(mapsDir, maps[0]);
            using (var stream = File.OpenWrite(mapPath)) stream.SetLength(64);
            error = InstallPreflight.CheckOriginal(original);
            check("launcher_rejects_map_truncated_after_header", error?.Contains(maps[0]) == true, error);
        }
        finally
        {
            Directory.Delete(fixture, recursive: true);
        }
    }

    private static void CheckScenery(string original, string remastered, Action<string, bool, string?> check)
    {
        string maps = Directory.CreateDirectory(Path.Combine(original, "Content/Maps")).FullName;
        string overlay = Directory.CreateDirectory(Path.Combine(remastered, "ContentBaked/pc/Maps")).FullName;
        WriteMapHeader(Path.Combine(maps, "Alpha.bsm"));
        WriteMapHeader(Path.Combine(maps, "Alpha_int.bsm"));
        WriteMapHeader(Path.Combine(maps, "Beta.bsm"));
        bool Available() => InstallPreflight.HasRemasteredMaps(remastered, original);

        check("launcher_empty_remastered_maps_disables_scenery", !Available(), null);
        WriteMapHeader(Path.Combine(overlay, "Alpha_int.bsm"), 142);
        WriteMapHeader(Path.Combine(overlay, "Alpha_deu.bsm"), 142);
        check("launcher_localization_only_disables_scenery", !Available(), null);
        WriteMapHeader(Path.Combine(overlay, "Unrelated.bsm"), 142);
        check("launcher_unmatched_map_disables_scenery", !Available(), null);
        string alpha = Path.Combine(overlay, "Alpha.bsm");
        WriteMapHeader(alpha, 141);
        check("launcher_original_package_disables_scenery", !Available(), null);
        WriteMapHeader(alpha, 142);
        using (var stream = File.OpenWrite(alpha)) stream.SetLength(64);
        check("launcher_truncated_overlay_keeps_textures_only",
            !Available() && InstallPreflight.CheckRemastered(remastered) is null, null);
        WriteMapHeader(Path.Combine(overlay, "Beta.bsm"), 142);
        check("launcher_remastered_maps_offers_scenery", Available(), null);
    }

    private static void WriteMapHeader(string path, ushort version = 141)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(UnrealPackage.Magic);
        writer.Write(version);
        writer.Write((ushort)56);
        writer.Write(0u); // Uncompressed.
        writer.Write(1); writer.Write(64); // Names.
        writer.Write(1); writer.Write(112); // Exports.
        writer.Write(1); writer.Write(88); // Imports.
        writer.Write(new byte[16]); // GUID.
        writer.Write(1); // Generation count.
        writer.Write(new byte[8]); // Generation table.
        writer.BaseStream.SetLength(160);
    }

    private static void WriteBulk(string root, string relative)
    {
        string directory = Directory.CreateDirectory(Path.Combine(root, relative)).FullName;
        File.WriteAllBytes(Path.Combine(directory, "test.blk"), [1, 2, 3]);
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, "Catalog.bdc")));
        writer.Write(new byte[13]);
        writer.Write((byte)1);
        writer.Write(0d);
        WriteName(writer, "test.blk");
        writer.Write((byte)1);
        WriteName(writer, "FixtureTexture");
        WriteName(writer, "FixturePackage");
        writer.Write(0u); // Flags.
        writer.Write(2u); // Offset.
        writer.Write(1u);
        writer.Write(new byte[8]);
    }

    private static void WriteName(BinaryWriter writer, string value)
    {
        writer.Write((byte)(value.Length + 1));
        writer.Write(Encoding.Unicode.GetBytes(value + "\0"));
    }
}
