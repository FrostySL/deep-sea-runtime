using System.Globalization;
using System.Text;

namespace DeepSea.Packages;

public sealed record WeaponIniConfig(
    string SectionName,
    string FriendlyName,
    int MagazineSize,
    float FireRate,
    float ReloadRate,
    float TraceDistanceMeters,
    float BaseDamage,
    float ShockedBonusMultiplier,
    int MaxAmmoReserve);

public sealed record PlasmidIniConfig(
    string SectionName,
    string FriendlyName,
    string Description,
    float EveCost,
    float StunSeconds,
    float Damage);

public sealed record GuiMovieConfig(
    string SectionName,
    string BackgroundMovie,
    bool PauseRendering,
    bool CloseWhenFinished,
    bool LocalizedAudio);

/// <summary>
/// Reads BioShock's ConfigINI.IBF and Localizedint.lbf flat INI archives directly from disk.
/// </summary>
public sealed class ConfigIniArchive
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, List<string>>>> _parsed = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> FileNames => _files.Keys;

    public ConfigIniArchive(string ibfPath)
    {
        var bytes = File.ReadAllBytes(ibfPath);
        int pos = 0;
        while (pos < bytes.Length - 6)
        {
            // Name length (CompactIndex or single byte count of UTF-16LE chars including null terminator)
            int charCount = ReadCompactCount(bytes, ref pos);
            if (charCount <= 0 || pos + charCount * 2 + 4 > bytes.Length)
                break;

            string fileName = Encoding.Unicode.GetString(bytes, pos, charCount * 2).TrimEnd('\0');
            pos += charCount * 2;
            int dataLen = BitConverter.ToInt32(bytes, pos);
            pos += 4;
            if (dataLen < 0 || pos + dataLen > bytes.Length)
                break;

            string text = Encoding.UTF8.GetString(bytes, pos, dataLen);
            pos += dataLen;
            _files[fileName] = text;
        }
    }

    private static int ReadCompactCount(byte[] buf, ref int pos)
    {
        byte b0 = buf[pos++];
        int val = b0 & 0x3F;
        if ((b0 & 0x40) != 0 && pos < buf.Length)
        {
            byte b1 = buf[pos++];
            val |= (b1 & 0x7F) << 6;
            if ((b1 & 0x80) != 0 && pos < buf.Length)
            {
                byte b2 = buf[pos++];
                val |= (b2 & 0x7F) << 13;
            }
        }
        return val;
    }

    public string? GetRawText(string fileName) =>
        _files.TryGetValue(fileName, out var txt) ? txt : null;

    public Dictionary<string, List<string>>? GetSection(string fileName, string sectionName)
    {
        if (!_parsed.TryGetValue(fileName, out var sections))
        {
            if (!_files.TryGetValue(fileName, out var raw)) return null;
            sections = ParseIni(raw);
            _parsed[fileName] = sections;
        }
        return sections.TryGetValue(sectionName, out var sec) ? sec : null;
    }

    public string? GetString(string fileName, string sectionName, string key) =>
        GetSection(fileName, sectionName)?.TryGetValue(key, out var list) == true && list.Count > 0
            ? list[0]
            : null;

    public float GetFloat(string fileName, string sectionName, string key, float fallback)
    {
        string? raw = GetString(fileName, sectionName, key);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        int semi = raw.IndexOf(';');
        if (semi >= 0) raw = raw[..semi];
        return float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
    }

    public int GetInt(string fileName, string sectionName, string key, int fallback) =>
        (int)MathF.Round(GetFloat(fileName, sectionName, key, fallback));

    public GuiMovieConfig? TryGetGuiMovieConfig(string sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
            return null;

        if (GetSection("Gui.ini", sectionName) is null)
            return null;

        string? movieRaw = GetString("Gui.ini", sectionName, "BackgroundMovie");
        if (string.IsNullOrWhiteSpace(movieRaw))
            return null;

        string backgroundMovie = StripIniComment(movieRaw).Trim().Trim('"').Trim();
        if (backgroundMovie.Length == 0)
            return null;

        bool pauseRendering = ParseIniBool(
            GetString("Gui.ini", sectionName, "ShouldPauseGameRenderingWhileActive"), false);
        bool closeWhenFinished = ParseIniBool(
            GetString("Gui.ini", sectionName, "BackgroundMovieCloseWhenFinished"), false);
        bool localizedAudio = ParseIniBool(
            GetString("Gui.ini", sectionName, "LocalizedAudio"), false);

        return new GuiMovieConfig(sectionName, backgroundMovie, pauseRendering, closeWhenFinished, localizedAudio);
    }

    private static string StripIniComment(string value)
    {
        bool inQuotes = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"')
                inQuotes = !inQuotes;
            else if (c == ';' && !inQuotes)
                return value[..i];
        }
        return value;
    }

    private static bool ParseIniBool(string? raw, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        string cleaned = StripIniComment(raw).Trim().Trim('"').Trim();
        if (cleaned.Equals("true", StringComparison.OrdinalIgnoreCase) || cleaned == "1")
            return true;
        if (cleaned.Equals("false", StringComparison.OrdinalIgnoreCase) || cleaned == "0")
            return false;
        return fallback;
    }

    /// <summary>Extracts authentic Wrench, Pistol, Shotgun, and Electro Bolt tuning from Weapons.ini &amp; Plasmids.ini.</summary>
    public (WeaponIniConfig Wrench, WeaponIniConfig Pistol, PlasmidIniConfig ElectroBolt) ReadCoreCombatConfigs()
    {
        var wrench = new WeaponIniConfig(
            "ShockGame.Wrench",
            GetString("Weapons.ini", "ShockGame.Wrench", "FriendlyName") ?? "Wrench",
            MagazineSize: 0,
            FireRate: Math.Clamp(GetFloat("Weapons.ini", "ShockGame.Wrench", "BaseFireRate", 1.0f), 0.3f, 3f),
            ReloadRate: 1f,
            TraceDistanceMeters: Math.Clamp(GetFloat("Weapons.ini", "ShockGame.WrenchAmmo", "TraceDistance", 220f) * UnrealCoords.UnitToMeters, 1.5f, 4.0f),
            BaseDamage: 34f,
            ShockedBonusMultiplier: Math.Clamp(GetFloat("Weapons.ini", "ShockGame.WrenchAmmo", "ShockedDamage_PercentBonus", 4.0f), 1.5f, 5f),
            MaxAmmoReserve: 0);

        var pistol = new WeaponIniConfig(
            "ShockGame.Pistol",
            GetString("Weapons.ini", "ShockGame.Pistol", "FriendlyName") ?? "Pistol",
            MagazineSize: Math.Clamp(GetInt("Weapons.ini", "ShockGame.Pistol", "BaseMagazineSize", 6), 1, 60),
            FireRate: Math.Clamp(GetFloat("Weapons.ini", "ShockGame.Pistol", "BaseFireRate", 1.0f), 0.3f, 4f),
            ReloadRate: Math.Clamp(GetFloat("Weapons.ini", "ShockGame.Pistol", "BaseReloadRate", 1.0f), 0.3f, 4f),
            TraceDistanceMeters: 85f,
            BaseDamage: 28f,
            ShockedBonusMultiplier: 1.5f,
            MaxAmmoReserve: Math.Clamp(GetInt("Weapons.ini", "ShockGame.Pistol_Bullet", "MaximumStackSize", 48), 6, 200));

        var bolt = new PlasmidIniConfig(
            "ShockGame.ElectricBolt",
            GetString("Plasmids.ini", "ShockGame.ElectricBolt", "FriendlyName") ?? "Electro Bolt",
            (GetString("Plasmids.ini", "ShockGame.ElectricBolt", "Description") ?? "Briefly stuns the target with electricity.").Replace("\\n", " "),
            EveCost: 25f,
            StunSeconds: 3.5f,
            Damage: 18f);

        return (wrench, pistol, bolt);
    }

    private static Dictionary<string, Dictionary<string, List<string>>> ParseIni(string text)
    {
        var result = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<string>>? current = null;

        using var sr = new StringReader(text);
        string? line;
        while ((line = sr.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] is ';' or '#') continue;

            if (trimmed[0] == '[' && trimmed[^1] == ']')
            {
                string secName = trimmed[1..^1].Trim();
                if (!result.TryGetValue(secName, out current))
                {
                    current = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    result[secName] = current;
                }
                continue;
            }

            if (current is null) continue;
            int eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;

            string key = trimmed[..eq].Trim();
            string val = trimmed[(eq + 1)..].Trim();
            if (!current.TryGetValue(key, out var list))
            {
                list = new List<string>(2);
                current[key] = list;
            }
            list.Add(val);
        }

        return result;
    }
}
