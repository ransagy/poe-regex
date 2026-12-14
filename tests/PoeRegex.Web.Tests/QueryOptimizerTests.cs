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
    public void OptimizedScope_DoesNotChangeANameRangeMinimum()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.BestTierPick(family, virile, up: false, "Body Armour")!
            with { MinValue = 125 };

        var standard = Engine.CompilePicks([withMin], [], matchAll: false, itemClass: "Body Armour");
        var optimized = Engine.CompilePicksOptimized(
            [withMin], [], matchAll: false, itemClass: "Body Armour");

        optimized.Result.Query.Should().Be(standard.Query);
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
    public void CombinedPaste_KeepsNameAndRangeGroups()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.BestTierPick(family, virile, up: false, "Body Armour")!
            with { MinValue = 125 };

        var paste = Engine.Combine(
            [("body", "Body Armour", new[] { withMin }, false)],
            [], allowOverflow: true, optimize: true);

        paste.Query.Should().Contain("Virile", $"q={paste.Query} groups={paste.Groups.Count} diag={string.Join(" | ", paste.Diagnostics.Select(d => d.Code + ":" + d.Message))}");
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
