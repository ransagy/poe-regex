using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Exact tier picks must not silently match a neighbouring tier whose roll
/// span overlaps the selected tier. A range cannot distinguish those tiers;
/// the affix name can. Non-overlapping tiers keep the compressed range form.
/// </summary>
public class TierRepresentationTests
{
    private static readonly EngineService Engine = new();

    private static ModFamily Family(string classId, string familyKey) =>
        ModFamilies.Group(Engine.ModsForClass(classId))
            .First(f => f.Key == familyKey);

    [Fact]
    public void ExactPhysicalTier_UsesNameWhenRollSpansOverlap()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var pick = Engine.BestTierPick(family, polished, up: false, "Gloves");

        pick.Should().NotBeNull();
        pick!.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Polished"]);

        var result = Engine.CompilePicks([pick], [], matchAll: false, itemClass: "Gloves");
        result.Query.Should().Contain("\"Polished\"");
        result.Query.Should().NotContain("Adds [2-8]");

        var polishedItem = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Physical, Attack }",
            "Adds 4(2-4) to 8(5-8) Physical Damage to Attacks",
        };
        var burnishedItem = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3(2-3) to 6(4-6) Physical Damage to Attacks",
        };

        ItemMatcher.Match(result.Query, polishedItem, Engine.Syntax).Match
            .Should().BeTrue("the selected Polished caption is present");
        ItemMatcher.Match(result.Query, burnishedItem, Engine.Syntax).Match
            .Should().BeFalse("Burnished's roll span overlaps Polished's, but its name is different");
    }

    [Fact]
    public void ExactMovementSpeedTier_KeepsTheCompressedRange()
    {
        var family = Family("Boots", "MovementVelocity");
        var sprinter = family.Tiers.Single(t => t.Name == "Sprinter's");
        var pick = Engine.BestTierPick(family, sprinter, up: false, "Boots");

        pick.Should().NotBeNull();
        pick!.IsTierRange.Should().BeTrue(
            "movement-speed tiers do not share a roll span, so the shorter range stays valid");
        Engine.CompilePicks([pick], [], matchAll: false, itemClass: "Boots")
            .Query.Should().Contain("15.*eed$");
    }

    [Fact]
    public void TierOrBetter_UsesTheShorterRangeWhenTheNameSetIsLonger()
    {
        var family = Family("Gloves", "FireResistance");
        var volcano = family.Tiers.Single(t => t.Name == "of the Volcano");
        var pick = Engine.BestTierPick(family, volcano, up: true, "Gloves");

        pick.Should().NotBeNull();
        pick!.IsTierRange.Should().BeTrue();
        var rangeLength = string.Join("|", Engine.PickFragments(pick, "Gloves")).Length;
        var namePick = new WantedMod(
            volcano.Anchor.Id, family.NamesFrom(volcano), RangeModIds: pick.RangeModIds);
        var nameLength = string.Join("|", Engine.PickFragments(namePick, "Gloves")).Length;
        rangeLength.Should().BeLessThan(nameLength);
        Engine.CompilePicks([pick], [], matchAll: false, itemClass: "Gloves")
            .Query.Should().Contain("(3[1-9]|4[0-5])");
    }

    [Fact]
    public void TierOrBetter_UsesNameSetWhenRangeWouldMatchAWorseTier()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var pick = Engine.BestTierPick(family, polished, up: true, "Gloves");

        pick.Should().NotBeNull();
        pick!.IsNamePick.Should().BeTrue();
        pick.Names.Should().Contain("Polished");
        pick.Names.Should().NotContain("Burnished");

        var query = Engine.CompilePicks([pick], [], matchAll: false, itemClass: "Gloves").Query;
        var burnishedItem = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3(2-3) to 6(4-6) Physical Damage to Attacks",
        };
        var polishedItem = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Physical, Attack }",
            "Adds 4(2-4) to 8(5-8) Physical Damage to Attacks",
        };
        var honedItem = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Honed\" (Tier: 4) — Physical, Attack }",
            "Adds 6(4-6) to 11(8-11) Physical Damage to Attacks",
        };

        ItemMatcher.Match(query, polishedItem, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(query, honedItem, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(query, burnishedItem, Engine.Syntax).Match
            .Should().BeFalse("Burnished is worse than Polished");
    }

    [Fact]
    public void ExactLocalPhysicalTier_UsesNameWhenRollSpansOverlap()
    {
        var family = Family("One Hand Mace", "LocalPhysicalDamage");
        var polished = family.Tiers.Single(t => t.Name == "Polished");
        var pick = Engine.BestTierPick(family, polished, up: false, "One Hand Mace");

        pick.Should().NotBeNull();
        pick!.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Polished"]);

        var result = Engine.CompilePicks([pick], [], matchAll: false, itemClass: "One Hand Mace");
        var polishedItem = new[]
        {
            "Item Class: One Hand Maces",
            "{ Prefix Modifier \"Polished\" (Tier: 3) — Damage, Physical, Attack }",
            "Adds 9(6-9) to 16(11-16) Physical Damage",
        };
        var burnishedItem = new[]
        {
            "Item Class: One Hand Maces",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Damage, Physical, Attack }",
            "Adds 6(4-6) to 11(8-11) Physical Damage",
        };

        ItemMatcher.Match(result.Query, polishedItem, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(result.Query, burnishedItem, Engine.Syntax).Match.Should().BeFalse();
    }

    [Fact]
    public void ExactNamePick_CanCarryAMinimum()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var pick = Engine.BestTierPick(family, virile, up: false, "Body Armour");

        pick.Should().NotBeNull();
        pick!.IsNamePick.Should().BeTrue();
        pick.RangeModIds.Should().NotBeNullOrEmpty();
        Engine.CanApplyMin(pick, "Body Armour").Should().BeTrue();
        Engine.TierRangeLabel(pick, virile, "Body Armour").Should().BeNull();

        var withMin = pick with { MinValue = 125 };
        var query = Engine.CompilePicks([withMin], [], matchAll: false, itemClass: "Body Armour").Query;
        query.Should().Contain("\"Virile\"");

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
        ItemMatcher.Match(query, high, Engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(query, low, Engine.Syntax).Match.Should().BeFalse();
    }

    [Fact]
    public void NameRange_Minimum_WorksForSinglePickAndAllOf_NotMultiAnyOf()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var pick = Engine.BestTierPick(family, virile, up: false, "Body Armour")!;

        var state = new WorkbenchState();
        state.AddInclude("body", pick);
        state.AddInclude("body", new WantedMod("Strength1"));

        state.SetRange("body", pick, 125, null)
            .Should().BeFalse("a multi-pick any-of cannot express name AND range");

        state.SetMatchAll("body", true);
        state.SetRange("body", pick, 125, null).Should().BeTrue();
        state.CriteriaFor("body").Included
            .Single(p => p.SamePick(pick)).MinValue.Should().Be(125);
    }
}
