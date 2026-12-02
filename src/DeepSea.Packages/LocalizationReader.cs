using System.Text.RegularExpressions;

namespace DeepSea.Packages;

/// <summary>Case-insensitive lookups over an optional locale archive and ordered map overlays.</summary>
public sealed class LocalizationReader
{
    private enum TextKind { DisplayName, Subtitle, Diary, Quest, Training }

    private readonly Dictionary<TextKind, Dictionary<string, (string Value, int Source, int Priority)>> _lookup = new();
    private readonly ConfigIniArchive? _config;
    private static readonly Regex WordBoundaries = new(
        @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|[_-]+",
        RegexOptions.CultureInvariant);
    private int _source;

    public int ArchiveEntryCount { get; private set; }
    public int MapEntryCount { get; private set; }
    public int IndexedArchiveEntryCount { get; private set; }
    public int IndexedMapEntryCount { get; private set; }

    public LocalizationReader(string? archivePath = null, IEnumerable<string>? localizedMapPaths = null,
        ConfigIniArchive? config = null)
    {
        _config = config;
        if (archivePath is not null)
            ReadArchive(archivePath);

        if (localizedMapPaths is not null)
            foreach (string path in localizedMapPaths)
                ReadMap(path);
    }

    public string ResolveDisplayName(string keyOrClass) =>
        Find(TextKind.DisplayName, keyOrClass) ?? MakeReadable(keyOrClass);

    public string? TryGetSubtitle(string speechOrSchemaKey)
    {
        string? exact = Find(TextKind.Subtitle, speechOrSchemaKey);
        if (exact is not null || !_lookup.TryGetValue(TextKind.Subtitle, out var subtitles)) return exact;

        string key = speechOrSchemaKey.Trim();
        string leaf = Leaf(key);
        string stem = leaf.StartsWith("vo_S_", StringComparison.OrdinalIgnoreCase) ? leaf[5..] :
            leaf.StartsWith("vo_", StringComparison.OrdinalIgnoreCase) ? leaf[3..] : leaf;
        if (stem.Length == 0) return null;

        string? qualified = key.Length > leaf.Length ? FindVariant(key[..^leaf.Length]) : null;
        return qualified ?? FindVariant("");

        string? FindVariant(string scope)
        {
            return subtitles.TryGetValue(scope + stem, out var text) ||
                subtitles.TryGetValue(scope + "vo_S_" + stem, out text) ||
                subtitles.TryGetValue(scope + "vo_" + stem, out text)
                ? text.Value : null;
        }
    }
    public string? TryGetDiaryText(string diaryKey) => Find(TextKind.Diary, diaryKey);
    public string? TryGetQuestText(string questKey)
    {
        if (Find(TextKind.Quest, questKey) is { } localized) return localized;
        var title = _config?.GetString("Quests.ini", questKey, "FriendlyName");
        if (title is { Length: >= 2 } && title[0] == '"' && title[^1] == '"')
            title = title[1..^1];
        return string.IsNullOrWhiteSpace(title) ? null : title;
    }
    public string? TryGetTrainingText(string messageKey) => Find(TextKind.Training, messageKey);

    public static string MakeReadable(string key) =>
        WordBoundaries.Replace(Leaf(key.Trim()), " ").Trim();

    private static string Leaf(string key) => key[(key.LastIndexOf('.') + 1)..];

    private string? Find(TextKind kind, string key)
    {
        if (!_lookup.TryGetValue(kind, out var values)) return null;
        key = key.Trim();
        return values.TryGetValue(key, out var text) || values.TryGetValue(Leaf(key), out text)
            ? text.Value : null;
    }

    private void ReadArchive(string path)
    {
        ConfigIniArchive archive;
        try { archive = new ConfigIniArchive(path); }
        catch (Exception error) when (IsPackageReadError(error)) { return; }

        foreach (string file in archive.FileNames)
        {
            _source++;
            using var reader = new StringReader(archive.GetRawText(file) ?? "");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string scope = Path.GetFileNameWithoutExtension(file);
            string? section = null;
            while (reader.ReadLine() is { } line)
            {
                string trimmed = line.Trim().TrimStart('\uFEFF');
                if (trimmed.Length == 0 || trimmed[0] is ';' or '#') continue;
                if (trimmed[0] == '[' && trimmed[^1] == ']')
                {
                    section = trimmed[1..^1].Trim();
                    continue;
                }

                int separator = trimmed.IndexOf('=');
                if (string.IsNullOrEmpty(section) || separator <= 0) continue;
                string property = trimmed[..separator].Trim();
                string text = trimmed[(separator + 1)..].Trim();
                if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
                    text = text[1..^1];
                if (string.IsNullOrWhiteSpace(text) || !seen.Add(section + "." + property)) continue;

                ArchiveEntryCount++;
                var classified = Classify(scope + "." + section, property);
                if (classified is null && IsSubtitleKeyTable(section))
                    classified = TextKind.Subtitle;
                if (classified is not { } kind) continue;

                IndexedArchiveEntryCount++;
                text = text.Replace("\\n", "\n", StringComparison.Ordinal);
                Add(kind, scope, section, property, property, text);
                if (AliasPriority(property) == 1 && (Classify("", property) is null || IsKeyTable(section)))
                    Put(kind, property, text, 1);
            }
        }
    }

    private void ReadMap(string path)
    {
        UnrealPackage package;
        try { package = new UnrealPackage(path); }
        catch (Exception error) when (IsPackageReadError(error)) { return; }

        _source++;
        foreach (var export in package.Exports)
        {
            if (export.SerialSize <= 0) continue;
            try
            {
                string className = package.GetClassName(export);
                var properties = PropertyReader.ReadObjectProperties(package, export, out _, isActor: true);
                string owner = package.GetFullName(export.Index);
                foreach (var property in properties.All)
                {
                    if (property.Kind != PropertyKind.Str || property.Value is not string text ||
                        string.IsNullOrWhiteSpace(text)) continue;

                    MapEntryCount++;
                    if (Classify(className + "." + owner, property.Name) is not { } kind) continue;

                    IndexedMapEntryCount++;
                    string key = property.ArrayIndex == 0
                        ? property.Name : $"{property.Name}[{property.ArrayIndex}]";
                    Add(kind, package.PackageName, owner, key, property.Name, text);
                }
            }
            catch (Exception error) when (IsPackageReadError(error)) { }
        }
    }

    private static bool IsPackageReadError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or IndexOutOfRangeException;

    private static TextKind? Classify(string owner, string property)
    {
        string context = owner.ToUpperInvariant();
        string field = property.ToUpperInvariant();
        if (field.Contains("SUBTITLE")) return TextKind.Subtitle;
        if (field.Contains("DIARY") || field.Contains("AUDIOLOG")) return TextKind.Diary;
        if (field.Contains("QUEST") || field.Contains("OBJECTIVE")) return TextKind.Quest;
        if (field.Contains("TRAINING")) return TextKind.Training;
        if (field is "FRIENDLYNAME" or "DISPLAYNAME" or "CLASSCAPTION" or "TITLE" or "PICKUPMESSAGE")
            return TextKind.DisplayName;
        if (context.Contains("SUBTITLE") || context.Contains("SPEECH") ||
            (IsMainText(field) && (context.Contains("RADIO") || context.Contains("SCHEMA"))))
            return TextKind.Subtitle;
        if (context.Contains("DIARY") || context.Contains("AUDIOLOG")) return TextKind.Diary;
        if (context.Contains("QUEST") || context.Contains("OBJECTIVE")) return TextKind.Quest;
        if (context.Contains("TRAINING")) return TextKind.Training;
        if (context.Contains("DISPLAYNAME")) return TextKind.DisplayName;
        return null;
    }

    private static bool IsSubtitleKeyTable(string section) =>
        Leaf(section).ToUpperInvariant() is "SUBTITLES" or "SPEECH" or "RADIO" or "SCHEMAS";

    private static bool IsKeyTable(string section) =>
        IsSubtitleKeyTable(section) || Leaf(section).ToUpperInvariant() is
            "DIARIES" or "AUDIODIARY" or "AUDIODIARIES" or "AUDIOLOGS"
            or "QUESTS" or "OBJECTIVES" or "TRAINING" or "TRAININGMESSAGES" or "DISPLAYNAMES";

    private static bool IsMainText(string field) =>
        field is "TEXT" or "BODY" or "DESCRIPTION" or "MESSAGE" or "VALUE" or "STRING";

    private static int AliasPriority(string property)
    {
        string field = property.ToUpperInvariant();
        if (field is "FRIENDLYNAME" or "DISPLAYNAME" || IsMainText(field)) return 3;
        if (field is "CLASSCAPTION" or "TITLE") return 2;
        return 1;
    }

    private void Add(TextKind kind, string scope, string owner, string key, string property, string value)
    {
        string leaf = Leaf(owner);
        Put(kind, leaf + "." + key, value);
        Put(kind, owner + "." + key, value);
        Put(kind, scope + "." + owner + "." + key, value);
        if (key.Contains('[')) return;

        int priority = AliasPriority(property);
        Put(kind, leaf, value, priority);
        Put(kind, owner, value, priority);
        Put(kind, scope + "." + owner, value, priority);
    }

    private void Put(TextKind kind, string key, string value, int priority = int.MaxValue)
    {
        if (!_lookup.TryGetValue(kind, out var values))
            _lookup[kind] = values = new(StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue(key, out var existing) || existing.Source < _source ||
            (existing.Source == _source && existing.Priority <= priority))
            values[key] = (value, _source, priority);
    }
}
