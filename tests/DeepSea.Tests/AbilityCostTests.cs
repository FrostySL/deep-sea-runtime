using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class AbilityCostTests
{
    internal static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        string? path = BsmLevelLoader.EnumerateReleasePackages(originalRoot).FirstOrDefault(file =>
            Path.GetFileNameWithoutExtension(file).Equals("ShockGame", StringComparison.OrdinalIgnoreCase));
        if (path is null) { check("ability_cost_shockgame_package_present", false, "ShockGame.u missing"); return; }

        var package = new UnrealPackage(path);
        var defaults = BsmLevelLoader.CreateClassDefaultsReader(originalRoot);
        float? Cost(string name) => AbilityCostReader.ReadBioAmmoCost(package, defaults, name);
        check("ability_cost_electro_bolt_tiers_from_class_defaults",
            Cost("ElectricBoltAbility") == 15f && Cost("ElectricBoltTwoAbility") == 18f &&
            Cost("ElectricBoltThreeAbility") == 20f, $"{Cost("ElectricBoltAbility")}/{Cost("ElectricBoltTwoAbility")}/{Cost("ElectricBoltThreeAbility")}");
        check("ability_cost_electro_bolt_zero_tier_is_free", Cost("ElectricBoltZeroAbility") == 0f, $"{Cost("ElectricBoltZeroAbility")}");
        check("ability_cost_incineration_from_class_defaults", Cost("IncinerationAbility") == 8f, $"{Cost("IncinerationAbility")}");
        check("ability_cost_unknown_class_is_null", Cost("NoSuchAbility") is null, null);
    }
}
