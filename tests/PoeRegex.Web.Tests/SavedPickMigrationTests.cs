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

    [Fact]
    public void IllegalAllOf_SameFamilyTiers_RepairsToOnePick()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = Engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnished = Engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", burnished);
        state.SetMatchAll("gloves", true);
        Engine.CompilePicks(
            state.CriteriaFor("gloves").Included, [], true, "Gloves").Query.Should().BeEmpty();

        SavedPickMigration.Migrate(state, Engine).Should().BeGreaterThan(0);
        var crit = state.CriteriaFor("gloves");
        crit.Included.Should().ContainSingle();
        crit.MatchAll.Should().BeFalse("one pick no longer needs All of");
        Engine.CompilePicks(crit.Included, crit.Excluded, crit.MatchAll, "Gloves")
            .Query.Should().NotBeNullOrWhiteSpace();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void AnyOfUniqueNameMinimum_MigratesToRangePick()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var named = Engine.BestTierPick(family, virile, false, "Body Armour")!
            with { MinValue = 125 };
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("body");
        state.SetSlotClass("body", "Body Armour");
        state.AddInclude("body", named);
        state.AddInclude("body", new WantedMod("Strength1"));

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var crit = state.CriteriaFor("body");
        crit.Included.Should().HaveCount(2);
        var range = crit.Included.Single(p => p.IsTierRange);
        range.IsNamePick.Should().BeFalse();
        range.MinValue.Should().Be(125);
        Engine.CompilePicks(crit.Included, [], false, "Body Armour").Query
            .Should().NotBeNullOrWhiteSpace();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void AnyOfNonUniqueNameMinimum_DropsUnrepresentablePick()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = Engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!
            with { MinValue = 6 };
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", new WantedMod("Strength1"));

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var crit = state.CriteriaFor("gloves");
        crit.Included.Should().ContainSingle();
        crit.Included[0].ModId.Should().Be("Strength1");
        Engine.CompilePicks(crit.Included, [], false, "Gloves").Query
            .Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void AnyOfAdjacentNonUniqueNameMinimums_DropEveryUnrepresentablePick()
    {
        var family = Family("Gloves", "PhysicalDamage");
        var polished = Engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!
            with { MinValue = 6 };
        var burnished = Engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!
            with { MinValue = 6 };
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", new WantedMod("Strength1"));
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", burnished);

        SavedPickMigration.Migrate(state, Engine).Should().Be(2);
        var crit = state.CriteriaFor("gloves");
        crit.Included.Should().ContainSingle();
        crit.Included[0].ModId.Should().Be("Strength1");
        Engine.CompilePicks(crit.Included, [], false, "Gloves").Query
            .Should().NotBeNullOrWhiteSpace();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void OutOfRangeMinimum_IsClearedOnRestore()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var up = Engine.TierRangePick(family, virile, up: true)! with { MinValue = 100 };
        var state = new WorkbenchState();
        state.AddInclude(null, up);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var pick = state.Global.Included.Single();
        pick.MinValue.Should().BeNull();
        pick.IsTierRange.Should().BeTrue();
        Engine.CompilePicks(state.Global.Included, [], false, null).Query
            .Should().NotBeNullOrWhiteSpace();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }

    [Fact]
    public void NaturalNameMinimum_IsClearedOnRestore()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var pick = Engine.BestTierPick(family, virile, false, "Body Armour")!
            with { MinValue = 120 };
        Engine.NormalizeFilter(pick, "Body Armour").Should().Be((null, null));
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("body");
        state.SetSlotClass("body", "Body Armour");
        state.AddInclude("body", pick);

        SavedPickMigration.Migrate(state, Engine).Should().Be(1);
        var migrated = state.CriteriaFor("body").Included.Single();
        migrated.IsNamePick.Should().BeTrue();
        migrated.RangeModIds.Should().NotBeNullOrEmpty();
        migrated.MinValue.Should().BeNull();
        SavedPickMigration.Migrate(state, Engine).Should().Be(0);
    }
}
