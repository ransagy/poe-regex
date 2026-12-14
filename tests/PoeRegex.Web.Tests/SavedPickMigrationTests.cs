using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

public class SavedPickMigrationTests
{
    private static readonly EngineService Engine = new();

    private static ModFamily Family(string classId, string familyKey) =>
        ModFamilies.Group(Engine.ModsForClass(classId))
            .First(f => f.Key == familyKey);

    [Fact]
    public void OldExactPolishedRange_MigratesToTheExactName()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var tier = family.Tiers.Single(t => t.Name == "Polished");
        var old = Engine.TierRangePick(family, tier, up: false)!;
        var state = new WorkbenchState();
        state.AddInclude("gloves", old);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var pick = state.CriteriaFor("gloves").Included.Single();
        pick.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Polished"]);

        var query = Engine.CompilePicksOptimized(
            [pick], [], matchAll: false, itemClass: "Gloves").Result.Query;
        var burnished = new[]
        {
            "Item Class: Gloves",
            "{ Prefix Modifier \"Burnished\" (Tier: 2) — Physical, Attack }",
            "Adds 3(2-3) to 6(4-6) Physical Damage to Attacks",
        };
        ItemMatcher.Match(query, burnished, Engine.Syntax).Match.Should().BeFalse();

        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void OldExactPolishedRangeWithAUserMinimum_IsLeftAlone()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var tier = family.Tiers.Single(t => t.Name == "Polished");
        var old = Engine.TierRangePick(family, tier, up: false)! with { MinValue = 5 };
        var state = new WorkbenchState();
        state.AddInclude("gloves", old);

        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
        var pick = state.CriteriaFor("gloves").Included.Single();
        pick.IsTierRange.Should().BeTrue();
        pick.MinValue.Should().Be(5);
    }

    [Fact]
    public void OldUpPolishedRange_MigratesToTheExactNameSet()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var tier = family.Tiers.Single(t => t.Name == "Polished");
        var old = Engine.TierRangePick(family, tier, up: true)!;
        var state = new WorkbenchState();
        state.AddInclude("gloves", old);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var pick = state.CriteriaFor("gloves").Included.Single();
        pick.IsNamePick.Should().BeTrue();
        pick.Names.Should().Contain("Polished");
        pick.Names.Should().NotContain("Burnished");
    }

    [Fact]
    public void OldAllGearExactRange_MigratesToTheExactName()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Sprinter's"));
        var tier = family.Tiers.Single(t => t.Name == "Sprinter's");
        var old = Engine.TierRangePick(family, tier, up: false)!;
        var state = new WorkbenchState();
        state.AddInclude(null, old);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var pick = state.Global.Included.Single();
        pick.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Sprinter's"]);
        pick.RangeModIds.Should().NotBeNullOrEmpty();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void OldAllGearNameWithoutRangeIds_GetsRangeMetadata()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Virile"));
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var old = new WantedMod(tier.Anchor.Id, ["Virile"]);
        var state = new WorkbenchState();
        state.AddInclude(null, old);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var pick = state.Global.Included.Single();
        pick.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Virile"]);
        pick.RangeModIds.Should().NotBeNullOrEmpty();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }
}
