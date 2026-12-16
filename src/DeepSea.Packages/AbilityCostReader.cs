namespace DeepSea.Packages;

/// <summary>Reads plasmid EVE costs (BioAmmoCost) from the ability class defaults in the ShockGame script package.</summary>
public static class AbilityCostReader
{
    public const string ElectroBoltClass = "ElectricBoltAbility";

    /// <summary>Returns the default BioAmmoCost of an ability class, or null when the class or property is missing.</summary>
    public static float? ReadBioAmmoCost(UnrealPackage shockGame, ClassDefaultsReader defaults, string abilityClass)
    {
        var matches = shockGame.Exports
            .Where(e => e.ClassIndex == 0 && e.Name.Equals(abilityClass, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1) return null;

        var properties = defaults.ResolveClass(shockGame, matches[0].Index).Properties;
        if (!properties.TryGet("BioAmmoCost", out _)) return null;
        float cost = properties.GetFloat("BioAmmoCost", -1f);
        return float.IsFinite(cost) && cost >= 0f ? cost : null;
    }
}
