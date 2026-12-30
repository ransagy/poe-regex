using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Per-scope global representation selection: choose the shortest valid
/// combination of name/range candidates, never changing min/max or family
/// picks, and keep the combined paste groups correct for name+range.
/// </summary>
public class QueryOptimizerTests
{
    private static readonly EngineService Engine = new();

    private static ModFamily Family(string classId, string familyKey) =>
        ModFamilies.Group(Engine.ModsForClass(classId))
            .First(f => f.Key == familyKey);

    private static WantedMod PolishedOnGloves() =>
        Engine.BestTierPick(
            Family("Gloves", "PhysicalDamage"),
            Family("Gloves", "PhysicalDamage").Tiers.Single(t => t.Name == "Polished"),
            up: false, "Gloves")!;

    [Fact]
    public void OptimizedScope_IsNoLongerThanTheStandardQuery()
    {
        var picks = new[] { PolishedOnGloves(), new WantedMod("AddedFireDamage1") };
        var standard = Engine.CompilePicks(picks, [], matchAll: false, itemClass: "Gloves");
        var optimized = Engine.CompilePicksOptimized(picks, [], matchAll: false, itemClass: "Gloves");

        optimized.Result.Query.Length.Should().BeLessThanOrEqualTo(standard.Query.Length);
        optimized.Result.Query.Should().Contain("Polished");
    }

    [Fact]
    public void OptimizedScope_CollapsesAUniqueNameRangeMinimumToItsNumericRange()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.BestTierPick(family, virile, up: false, "Body Armour")!
            with { MinValue = 125 };

        var standard = Engine.CompilePicks([withMin], [], matchAll: false, itemClass: "Body Armour");
        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: "Body Armour");

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        optimized.Result.Query.Should().NotContain("Virile");
        var high = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+130 to maximum Life",
        };
        var low = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+120(120-139) to maximum Life",
        };
        ItemMatcher.Match(optimized.Result.Query, high, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query, low, Engine.Syntax).Match.Should().BeFalse();
    }

    [Fact]
    public void OptimizedScope_DropsAFilterThatCoversTheWholeTier()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var namePick = Engine.BestTierPick(family, virile, up: false, "Body Armour")!;
        var withNaturalMin = namePick with { MinValue = 120 };

        var standard = Engine.CompilePicks(
            [withNaturalMin], [], matchAll: false, itemClass: "Body Armour");
        var optimized = Engine.CompilePicksOptimized(
            [withNaturalMin], [], matchAll: false, itemClass: "Body Armour");

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        optimized.Result.Query.Should().Be(Engine.CompilePicks(
            [namePick], [], matchAll: false, itemClass: "Body Armour").Query);
    }

    [Fact]
    public void OptimizedScope_AllGearUpPick_UsesCompactBoundedGlobalRange()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Sprinter's"));
        var sprinter = family.Tiers.Single(t => t.Name == "Sprinter's");
        var range = Engine.TierRangePick(family, sprinter, up: true)!;
        var legacyNames = new WantedMod(
            sprinter.Anchor.Id, family.NamesFrom(sprinter), RangeModIds: range.RangeModIds);

        var standard = Engine.CompilePicks([legacyNames], [], matchAll: false, itemClass: null);
        var optimized = Engine.CompilePicksOptimized(
            [legacyNames], [], matchAll: false, itemClass: null);

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        optimized.Result.Query.Should().Be("\"^(15|[23][05]).*v.+eed$\"");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Boots", "15% increased Movement Speed"], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Boots", "35% increased Movement Speed"], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Boots", "10% increased Movement Speed"], Engine.Syntax)
            .Match.Should().BeFalse("Runner's is worse than Sprinter's");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "15% increased Cast Speed"], Engine.Syntax)
            .Match.Should().BeFalse("the global range keeps the Movement Speed tail");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Boots", "115% increased Movement Speed"], Engine.Syntax)
            .Match.Should().BeFalse("the compact global range keeps the start anchor");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Boots", "Bonus 15% increased Movement Speed"], Engine.Syntax)
            .Match.Should().BeFalse("the range value must start the line");
    }

    [Fact]
    public void OptimizedScope_AllGearExactRange_PrefersTheShorterAffixName()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Sprinter's"));
        var sprinter = family.Tiers.Single(t => t.Name == "Sprinter's");
        var range = Engine.TierRangePick(family, sprinter, up: false)!;

        var standard = Engine.CompilePicks([range], [], matchAll: false, itemClass: null);
        var optimized = Engine.CompilePicksOptimized(
            [range], [], matchAll: false, itemClass: null);

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        optimized.Result.Query.Should().Be("\"Sprinter's\"");
    }

    [Fact]
    public void OptimizedScope_AllGearMinimum_CollapsesToTheNumericRange()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.DisplayText.Contains("maximum Life") &&
                        f.Tiers.Any(t => t.Name == "Virile"));
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.TierNamePick(family, virile) with { MinValue = 125 };

        var standard = Engine.CompilePicks([withMin], [], matchAll: false, itemClass: null);
        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: null);

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        optimized.Result.Query.Should().NotContain("Virile");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Body Armours", "+130 to maximum Life"], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Body Armours", "+120(120-139) to maximum Life"], Engine.Syntax)
            .Match.Should().BeFalse();
    }

    [Fact]
    public void OptimizedScope_AllGearOverlappingUpTier_KeepsTheExactNameSet()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.DisplayText.Contains("Physical Damage to Attacks") &&
                        f.Tiers.Any(t => t.Name == "Polished"));
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var pick = Engine.BestTierPick(family, polished, up: true, cls: null);

        pick.Should().NotBeNull();
        pick!.IsNamePick.Should().BeTrue("Burnished overlaps the Polished-or-better roll span");
        var query = Engine.CompilePicksOptimized(
            [pick], [], matchAll: false, itemClass: null).Result.Query;
        ItemMatcher.Match(query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Physical, Attack }",
            "Adds 4 to 8 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3 to 6 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeFalse();
    }

    [Fact]
    public void OptimizedScope_FlatPhysicalFamilyMinimum_UsesCompactTail()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var withMin = family.Pick() with { MinValue = 10 };

        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: "Gloves");

        optimized.Result.Query.Length.Should().BeLessThan(30);
        optimized.Result.Query.Should().Be("\": Gl\" \"Adds 1\\d.*p\"");
        optimized.Result.Query.Should().NotContain("Physical Damage",
            "the bounded range should reuse the proven family tail instead of the full mod text");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 14 to 22 Physical Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 4 to 8 Physical Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeFalse("the minimum excludes one-digit rolls");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 14 to 22 Cold Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeFalse("the compact tail still selects Physical Damage on Gloves");
    }

    [Fact]
    public void OptimizedScope_LocalPhysicalFamilyMinimum_UsesCompactTail()
    {
        var family = Family("One Hand Sword", "LocalPhysicalDamage");
        var withMin = family.Pick() with { MinValue = 20 };

        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: "One Hand Sword");

        optimized.Result.Query.Should().Contain("Adds");
        optimized.Result.Query.Should().NotContain("Physical Damage",
            "the bounded range should reuse the proven class family tail");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: One Hand Swords", "Adds 25 to 40 Physical Damage"], Engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: One Hand Swords", "Adds 9 to 16 Physical Damage"], Engine.Syntax)
            .Match.Should().BeFalse("the minimum excludes lower rolls");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: One Hand Swords", "Adds 25 to 40 Fire Damage"], Engine.Syntax)
            .Match.Should().BeFalse("the compact tail keeps the Physical Damage class");
    }

    [Fact]
    public void OptimizedScope_AllGearFlatPhysicalMinimum_UsesCompactTail()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.DisplayText.Contains("Physical Damage to Attacks") &&
                        f.Tiers.Any(t => t.Name == "Polished"));
        var withMin = family.Pick() with { MinValue = 10 };

        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: null);

        optimized.Result.Query.Should().Contain("Adds");
        optimized.Result.Query.Should().NotContain("Physical Damage",
            "the All-gear bounded range should reuse the proven global family tail");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 14 to 22 Physical Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 4 to 8 Physical Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeFalse("the minimum excludes one-digit rolls");
        ItemMatcher.Match(optimized.Result.Query,
            ["Item Class: Gloves", "Adds 14 to 22 Cold Damage to Attacks"], Engine.Syntax)
            .Match.Should().BeFalse("the compact tail keeps the Physical Damage family");
    }

    [Fact]
    public void OptimizedScope_FlatPhysicalTierMinimum_KeepsTheNameAndCompactRange()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var withMin = Engine.BestTierPick(family, polished, up: false, "Gloves")!
            with { MinValue = 6 };
        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: "Gloves");

        optimized.Result.Query.Should().Contain("\"Polished\"");
        optimized.Result.Query.Should().Contain("Adds [6-8].*p");
        ItemMatcher.Match(optimized.Result.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Physical, Attack }",
            "Adds 7 to 8 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 7 to 8 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeFalse("the exact tier name still disambiguates");
    }

    [Fact]
    public void OptimizedScope_AllTiersOfAnOverlappingFamily_UnionsToTheFamilyRepresentation()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var picks = family.Tiers
            .Select(tier => Engine.BestTierPick(family, tier, up: false, "Gloves")!)
            .ToList();
        picks.Should().OnlyContain(pick => pick.IsNamePick);

        var standard = Engine.CompilePicks(picks, [], matchAll: false, itemClass: "Gloves");
        var optimized = Engine.CompilePicksOptimized(
            picks, [], matchAll: false, itemClass: "Gloves");

        optimized.Result.Query.Length.Should().BeLessThan(standard.Query.Length);
        ItemMatcher.Match(optimized.Result.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3 to 6 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(optimized.Result.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Honed\" (Tier: 4) — Physical, Attack }",
            "Adds 6 to 11 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeTrue();
    }

    [Fact]
    public void OptimizedScope_AllGearMovementSpeedLowerTiers_DoNotBroadenToFamily()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Sprinter's"));
        foreach (var name in new[] { "Runner's", "Sprinter's", "Stallion's" })
        {
            var tier = family.Tiers.Single(t => t.Name == name);
            var exact = Engine.BestTierPick(family, tier, up: false, cls: null)!;
            exact.IsNamePick.Should().BeTrue($"{name} exact keeps its affix name");
            Engine.CompilePicksOptimized([exact], [], matchAll: false, itemClass: null)
                .Result.Query.Should().Be($"\"{name}\"");
        }

        var firstThree = new WantedMod(
            "MovementVelocity1",
            MinValue: 10,
            MaxValue: 20,
            RangeModIds: ["MovementVelocity1", "MovementVelocity2", "MovementVelocity3"]);
        var optimized = Engine.CompilePicksOptimized(
            [firstThree], [], matchAll: false, itemClass: null);
        optimized.Result.Query.Should().Be("\"^(1\\d|20).*v.+eed$\"");
        foreach (var value in new[] { 10, 15, 20 })
        {
            ItemMatcher.Match(optimized.Result.Query,
                ["Item Class: Boots", $"{value}% increased Movement Speed"], Engine.Syntax)
                .Match.Should().BeTrue($"{value}% is one of the selected lower tiers");
        }
        foreach (var value in new[] { 25, 30, 35 })
        {
            ItemMatcher.Match(optimized.Result.Query,
                ["Item Class: Boots", $"{value}% increased Movement Speed"], Engine.Syntax)
                .Match.Should().BeFalse($"{value}% is worse than Stallion's");
        }
    }

    [Fact]
    public void OptimizedScope_AllGearMixedDexterityUpPicks_EmitOneRepresentation()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "of the Falcon"));
        var foxTier = family.Tiers.Single(t => t.Name == "of the Fox");
        var falconTier = family.Tiers.Single(t => t.Name == "of the Falcon");
        var foxUp = Engine.BestTierPick(family, foxTier, up: true, cls: null)!;
        var falconUp = Engine.BestTierPick(family, falconTier, up: true, cls: null)!;
        foxUp.IsNamePick.Should().BeTrue("Fox-or-better chooses the exact name set");
        falconUp.IsTierRange.Should().BeTrue("Falcon-or-better chooses the numeric range");

        const string expected = "\"of the (Falcon|Fox|Jaguar|Leopard|Panther|Phantom|Wind)\"";
        var raw = Engine.CompilePicks([foxUp, falconUp], [], matchAll: false, itemClass: null);
        raw.Query.Should().Be(expected);
        raw.Query.Should().NotContain("\\+",
            "mixed name/range family picks collapse to one representation");
        var optimized = Engine.CompilePicksOptimized(
            [foxUp, falconUp], [], matchAll: false, itemClass: null);
        optimized.Result.Query.Should().Be(expected);
        optimized.Picks.Should().ContainSingle(
            "the union of Fox-or-better and Falcon-or-better is Fox-or-better");

        ItemMatcher.Match(expected,
            [
                "Item Class: Gloves",
                "{ Suffix Modifier \"of the Fox\" (Tier: 3) — Dexterity }",
                "+16(13-16) to Dexterity",
            ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(expected,
            [
                "Item Class: Gloves",
                "{ Suffix Modifier \"of the Falcon\" (Tier: 4) — Dexterity }",
                "+20(17-20) to Dexterity",
            ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(expected,
            [
                "Item Class: Gloves",
                "{ Suffix Modifier \"of the Lynx\" (Tier: 2) — Dexterity }",
                "+12(9-12) to Dexterity",
            ], Engine.Syntax).Match.Should().BeFalse("Lynx is worse than Fox");
    }

    [Fact]
    public void CombinedPaste_CollapsesAUniqueNameRangeMinimum()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.BestTierPick(family, virile, up: false, "Body Armour")!
            with { MinValue = 125 };

        var paste = Engine.Combine(
            [("body", "Body Armour", new[] { withMin }, false)],
            [], allowOverflow: true, optimize: true);

        paste.Query.Should().NotContain("Virile");
        var high = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+130 to maximum Life",
        };
        var low = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+120(120-139) to maximum Life",
        };
        ItemMatcher.Match(paste.Query, high, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(paste.Query, low, Engine.Syntax).Match.Should().BeFalse();
    }
    [Fact]
    public void CombinedPaste_KeepsOverlappingNameAndRangeGroups()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var withMin = Engine.BestTierPick(family, polished, up: false, "Gloves")!
            with { MinValue = 3 };

        var standard = Engine.CompilePicks(
            [withMin], [], matchAll: false, itemClass: "Gloves");
        var paste = Engine.Combine(
            [("gloves", "Gloves", new[] { withMin }, false)],
            [], allowOverflow: true, optimize: true);

        paste.Query.Should().Contain("\"Polished\"");
        paste.Length.Should().BeLessThanOrEqualTo(standard.Query.Length);
        ItemMatcher.Match(paste.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Physical, Attack }",
            "Adds 4 to 8 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(paste.Query,
        [
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3 to 6 Physical Damage to Attacks",
        ], Engine.Syntax).Match.Should().BeFalse();
    }

    [Fact]
    public void FullCombined_DoesNotExceedTheStandardPaste()
    {
        var polished = PolishedOnGloves();
        var bootsFamily = Family("Boots", "MovementVelocity");
        var sprinter = Engine.BestTierPick(
            bootsFamily, bootsFamily.Tiers.Single(t => t.Name == "Sprinter's"),
            up: false, "Boots")!;
        var slots = new (string Label, string ClassId, IEnumerable<WantedMod> Includes, bool MatchAll)[]
        {
            ("gloves", "Gloves", new[] { polished, new WantedMod("AddedFireDamage1") }, false),
            ("boots", "Boots", new[] { sprinter }, false),
            ("helmet", "Helmet", new[] { new WantedMod("ItemFoundRarityIncrease1") }, false),
        };

        var standard = Engine.Combine(slots, [], allowOverflow: true, optimize: false);
        var optimized = Engine.Combine(slots, [], allowOverflow: true, optimize: true);

        optimized.Query.Should().NotBeNullOrWhiteSpace();
        optimized.Length.Should().BeLessThanOrEqualTo(standard.Length);
    }

}
