namespace DeepSea.Packages;

/// <summary>Checks the data needed by the player preview before loading a level.</summary>
public static class InstallPreflight
{
    private const string OriginalBulk = "Content/BulkContent";
    private const string RemasteredBulk = "ContentBaked/pc/BulkContent";
    private static readonly string[] PreviewMaps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

    public static string? CheckOriginal(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return "Choose the folder where BioShock (2007) is installed.";
        if (!Directory.Exists(Path.Combine(root, "Content", "Maps")) &&
            Directory.Exists(Path.Combine(root, "ContentBaked", "pc")))
            return "This is BioShock Remastered. Choose the 2007 installation for the campaign. Remastered can supply optional textures.";

        foreach (string map in PreviewMaps)
        {
            string? error = CheckFile(root, $"Content/Maps/{map}", path => HasMapHeader(path, remasteredOnly: false));
            if (error is not null) return error;
        }
        return CheckBulk(root, OriginalBulk, out _)
            ?? CheckFile(root, "Content/ConfigINI.IBF", path =>
            {
                var config = new ConfigIniArchive(path);
                return !string.IsNullOrEmpty(config.GetRawText("Weapons.ini")) &&
                       !string.IsNullOrEmpty(config.GetRawText("Plasmids.ini"));
            })
            ?? CheckFile(root, "Content/Sounds_Windows/streams_1_audio.fsb", HasAudioHeader);
    }

    public static string? CheckRemastered(string? root) => CheckRemastered(root, out _);

    public static string? CheckRemastered(string? root, out BulkTextureCatalog? catalog)
    {
        catalog = null;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return "Choose a BioShock Remastered installation to enable its textures.";
        return CheckBulk(root, RemasteredBulk, out catalog);
    }

    public static bool HasRemasteredMaps(string root, string originalRoot)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(originalRoot)) return false;
        try
        {
            // Language packages also use .bsm. The overlay reader looks up a campaign map by its original filename.
            string maps = Path.Combine(root, "ContentBaked", "pc", "Maps");
            return BsmLevelLoader.DiscoverCampaignMaps(originalRoot).Any(map =>
                CheckFile(maps, map, path => HasMapHeader(path, remasteredOnly: true)) is null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? CheckBulk(string root, string directory, out BulkTextureCatalog? catalog)
    {
        catalog = null;
        BulkTextureCatalog? candidate = null;
        string? error = CheckFile(root, $"{directory}/Catalog.bdc", path =>
        {
            candidate = new BulkTextureCatalog(path);
            return candidate.EntryCount > 0;
        });
        if (error is not null) return error;

        string bulkPath = Path.GetFullPath(Path.Combine(root, directory));
        foreach (var (archive, requiredLength) in candidate!.RequiredArchiveLengths)
        {
            if (Path.GetDirectoryName(archive) != bulkPath)
                return $"Invalid texture archive path in {directory}/Catalog.bdc.";
            error = CheckFile(root, $"{directory}/{Path.GetFileName(archive)}",
                path => new FileInfo(path).Length >= Math.Max(1L, requiredLength));
            if (error is not null) return error;
        }
        catalog = candidate;
        return null;
    }

    private static bool HasMapHeader(string path, bool remasteredOnly)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        var stream = reader.BaseStream;
        if (stream.Length < 64 || reader.ReadUInt32() != UnrealPackage.Magic) return false;
        ushort version = reader.ReadUInt16();
        if (version is not (141 or 142) || (remasteredOnly && version != 142) || reader.ReadUInt16() != 56)
            return false;
        uint flags = reader.ReadUInt32();
        int names = reader.ReadInt32(), nameOffset = reader.ReadInt32();
        int exports = reader.ReadInt32(), exportOffset = reader.ReadInt32();
        int imports = reader.ReadInt32(), importOffset = reader.ReadInt32();
        stream.Position = 52; // Skip GUID.
        int generations = reader.ReadInt32();
        long headerEnd = 56L + 8L * generations;
        if (generations < 0 || headerEnd > stream.Length) return false;
        long virtualLimit = stream.Length;
        if ((flags & UnrealPackage.FlagCompressed) != 0)
        {
            stream.Position = headerEnd;
            int chunks = reader.ReadInt32();
            long tableEnd = headerEnd + 4 + 4L * chunks;
            if (chunks <= 0 || tableEnd > stream.Length) return false;
            stream.Position = tableEnd - 4;
            int lastChunk = reader.ReadInt32();
            if (lastChunk < tableEnd || lastChunk + 4L > stream.Length) return false;
            stream.Position = lastChunk;
            int size = reader.ReadInt32();
            if (size <= 0 || stream.Position + size > stream.Length) return false;
            virtualLimit = headerEnd + (long)chunks * UnrealPackage.ChunkSize;
        }
        // Minimum encoded lengths of one name, import and export in the package tables.
        return names > 0 && imports > 0 && exports > 0 && nameOffset >= headerEnd &&
            nameOffset + 11L * names <= importOffset && importOffset + 19L * imports <= exportOffset &&
            exportOffset + 28L * exports <= virtualLimit;
    }

    private static bool HasAudioHeader(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length < 24 || !reader.ReadBytes(4).AsSpan().SequenceEqual("FSB3"u8))
            return false;
        int samples = reader.ReadInt32();
        int headers = reader.ReadInt32();
        int data = reader.ReadInt32();
        return samples > 0 && headers >= 64L * samples && data > 0 && 24L + headers + data <= reader.BaseStream.Length;
    }

    private static string? CheckFile(string root, string relativePath, Func<string, bool> validate)
    {
        string path = Path.Combine(root, relativePath);
        if (!File.Exists(path)) return $"Missing {relativePath}. Check the installation folder.";
        try
        {
            return validate(path) ? null : $"Invalid or incomplete {relativePath}. Verify the game files.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return $"Unable to read {relativePath}. Check file access and verify the game files.";
        }
    }
}
