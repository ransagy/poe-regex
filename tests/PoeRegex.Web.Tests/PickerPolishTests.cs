using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using PoeRegex.Web.Core;
using web.Components;
using web.Services;

namespace PoeRegex.Web.Tests;

/// <summary>UX polish: ruler segmentation, min-input capability, and family tier counts.</summary>
public class PickerPolishTests
{
    private static BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(new EngineService());
        ctx.Services.AddSingleton(new PersistenceService(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        return ctx;
    }

    private static (EngineService Engine, WorkbenchState State, SearchModel Model) Picked(
        params WantedMod[] picks)
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddIncludes(null, picks);
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], state.Global.MatchAll, null), null);
        return (engine, state, model);
    }

    [Fact]
    public void SearchModel_SimpleAnyOf_SplitsRulerIntoOneSegmentPerPick()
    {
        var (_, state, model) = Picked(
            new WantedMod("IncreasedLife6"), new WantedMod("Strength1"));

        model.RulerSegments.Should().HaveCountGreaterThanOrEqualTo(2);
        model.RulerSegments.Sum(s => s.Cost).Should().Be(model.Length,
            "the ruler segments cover the whole string");
        var first = model.RulerSegments.Single(s => s.Picks.Contains(state.Global.Included[0]));
        var second = model.RulerSegments.Single(s => s.Picks.Contains(state.Global.Included[1]));
        first.Index.Should().NotBe(second.Index);

        model.HotPick(state.Global.Included[0]);
        model.IsSegmentHot(first.Index).Should().BeTrue();
        model.IsPickHot(state.Global.Included[0]).Should().BeTrue();
        model.IsSegmentHot(second.Index).Should().BeFalse();

        model.Cool();
        model.IsSegmentHot(first.Index).Should().BeFalse();

        model.HotSegment(second.Index);
        model.IsPickHot(state.Global.Included[1]).Should().BeTrue();
        model.IsPickHot(state.Global.Included[0]).Should().BeFalse();
        model.IsHot(second.BlockIndex).Should().BeTrue("the quoted group stays lit too");
    }

    [Fact]
    public void SearchModel_SimpleAllOf_KeepsOneSegmentPerQuotedBlock()
    {
        var (engine, state, model) = Picked(
            new WantedMod("IncreasedLife6"), new WantedMod("Strength1"));
        state.SetMatchAll(null, true);
        model.Update(engine.CompilePicks(state.Global.Included, [], true, null), null);

        model.RulerSegments.Should().HaveCount(model.Blocks.Count);
        model.RulerSegments.Should().OnlyContain(s => s.Picks.Count == 0);
        model.RulerSegments.Sum(s => s.Cost).Should().Be(model.Length);
    }

    [Fact]
    public void SearchBar_KeepsRulerAndPinnedBlockWhenQueryIsEmpty()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var model = new SearchModel(engine, state);
        model.Update(null, null);

        var cut = ctx.Render<SearchBar>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".hero-pinned").Should().NotBeNull("the compact layout pins this block");
        cut.Find(".hero-tools").Should().NotBeNull("the tools stay below the pinned block");
        cut.Find(".ruler").Should().NotBeNull("the track reserves its height while empty");
        cut.Find(".ruler.empty").Should().NotBeNull();
        cut.FindAll(".ruler-seg").Should().BeEmpty();
        cut.Find("#slot-copy-simple").HasAttribute("disabled").Should().BeTrue();

        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);
        cut.Render();

        cut.Find(".ruler").Should().NotBeNull();
        cut.FindAll(".ruler-seg").Should().NotBeEmpty();
        cut.FindAll(".ruler.empty").Should().BeEmpty();
        cut.Find("#slot-copy-simple").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void PickBreakdown_ShowsMinMaxForPicksWithMultipleValues()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var boots = ModFamilies.Group(engine.ModsForClass("Boots"))
            .First(f => f.Key == "MovementVelocity");
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6")); // ranged family
        state.AddInclude(null, boots.Pick()); // fixed-tier family (10–35)
        state.AddInclude(null, new WantedMod("MovementVelocity1")); // single fixed value
        state.AddInclude(null, new WantedMod("MovementVelocity1", ["Runner's"])); // name pick
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.FindAll(".bd-row.inc").Should().HaveCount(4);
        cut.FindAll(".bd-min").Should().HaveCount(4, "min+max for the life and movement-speed families");
        cut.Find("#min-global-IncreasedLife6").Should().NotBeNull();
        cut.Find("#max-global-IncreasedLife6").Should().NotBeNull();
        cut.Find("#min-global-MovementVelocity1-v").Should().NotBeNull();
        cut.Find("#max-global-MovementVelocity1-v").Should().NotBeNull();
        cut.FindAll(".bd-min.ignored").Should().BeEmpty();
        cut.FindAll(".bd-min.noop").Should().BeEmpty();
    }

    [Fact]
    public void PickBreakdown_ShowsWarningWhenFilterCannotBeAppliedSafely()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("AllResistances1", MinValue: 4));
        var query = engine.CompilePicks(state.Global.Included, [], false, null);
        query.Query.Should().BeEmpty("an unplannable filter must not silently broaden to the family");
        var model = new SearchModel(engine, state);
        model.Update(query, null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.FindAll(".bd-min").Should().HaveCount(2);
        cut.Find(".bd-warn").TextContent.Should().Contain("can't be applied safely");
    }

    [Fact]
    public void PickBreakdown_TierRange_ShowsRangeLabelAndMinMax()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Body Armour"))
            .First(f => f.Key == "IncreasedLife");
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var pick = engine.TierRangePick(family, tier, up: true)!;
        var state = new WorkbenchState();
        state.AddInclude(null, pick);
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var label = cut.Find(".bd-row.inc .bd-text").TextContent;
        label.Should().Contain("120–250");
        label.Should().NotContain("or better");
        cut.FindAll(".bd-min").Should().HaveCount(2);
        cut.Find("#min-global-" + pick.ModId + "-r").Should().NotBeNull();
        cut.Find("#max-global-" + pick.ModId + "-r").Should().NotBeNull();
        cut.FindAll(".bd-warn").Should().BeEmpty(
            "the tier's own min/max are natural bounds, not an ignored filter");
    }

    [Fact]
    public void PickBreakdown_FamilyAndFirstTierUp_ShowSameNaturalBounds()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Boots"))
            .First(f => f.Key == "MovementVelocity");
        var first = family.Tiers.OrderBy(t => t.RequiredLevel).First();
        var picks = new[]
        {
            family.Pick(),
            engine.BestTierPick(family, first, up: true, "Boots")!,
        };

        var labels = new List<string>();
        var fragments = new List<string>();
        foreach (var pick in picks)
        {
            var state = new WorkbenchState();
            state.SetMode("advanced");
            state.SelectSlot("boots");
            state.AddInclude("boots", pick);
            var paste = engine.Combine(
                [("boots (Boots)", "Boots",
                    (IEnumerable<WantedMod>)state.CriteriaFor("boots").Included, false)],
                [], allowOverflow: true);
            var model = new SearchModel(engine, state);
            model.Update(null, paste);
            var cut = ctx.Render<PickBreakdown>(p => p
                .Add(x => x.Model, model)
                .Add(x => x.State, state));

            labels.Add(cut.Find(".bd-row.inc .bd-text").TextContent);
            fragments.Add(cut.Find(".bd-frag").TextContent);
            var rangeInputs = cut.FindAll(".bd-min");
            rangeInputs.Should().HaveCount(2);
            rangeInputs.Should().OnlyContain(input =>
                string.IsNullOrEmpty(input.GetAttribute("value")),
                "natural bounds are not a filter");
        }

        labels[0].Should().Be(labels[1]);
        fragments[0].Should().Be(fragments[1]);
    }

    [Fact]
    public void PickBreakdown_RangeWithTierExclusion_ShowsExclusionNote()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Boots"))
            .First(f => f.Key == "MovementVelocity");
        var tier3 = family.Tiers.Single(t => t.Anchor.Id == "MovementVelocity3");
        var range = new WantedMod(
            "MovementVelocity3",
            MinValue: 20,
            MaxValue: 25,
            RangeModIds: ["MovementVelocity3", "MovementVelocity4"]);
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("boots");
        state.AddInclude("boots", range);
        state.AddExclude("boots", tier3.Name);
        var paste = engine.Combine(
            [("boots (Boots)", "Boots",
                (IEnumerable<WantedMod>)state.CriteriaFor("boots").Included, false)],
            state.CriteriaFor("boots").Excluded, allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var row = cut.Find(".bd-row.inc").TextContent;
        row.Should().Contain("excludes");
        row.Should().Contain(tier3.DisplayLabel);
    }

    [Fact]
    public void PickBreakdown_NonConsecutiveTierRange_HidesMinMaxAndListsValues()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var pick = new WantedMod(
            "MovementVelocity2",
            MinValue: 15,
            MaxValue: 25,
            RangeModIds: ["MovementVelocity2", "MovementVelocity4"]);
        var state = new WorkbenchState();
        state.AddInclude(null, pick);
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".bd-row.inc .bd-text").TextContent
            .Should().Contain("15 or 25% increased Movement Speed");
        cut.FindAll(".bd-min").Should().BeEmpty(
            "a min filter would fill the gap between non-consecutive tiers");
        cut.FindAll(".bd-max").Should().BeEmpty();
    }

    [Fact]
    public void PickBreakdown_FirstTierOrBetter_UsesTheFamilyLabel()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var boots = ModFamilies.Group(engine.ModsForClass("Boots"))
            .First(f => f.Key == "MovementVelocity");
        var first = boots.Tiers.OrderBy(t => t.RequiredLevel).First();
        var pick = engine.BestTierPick(boots, first, up: true, "Boots")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("boots");
        state.AddInclude("boots", pick);
        var paste = engine.Combine(
            [("boots (Boots)", "Boots",
                (IEnumerable<WantedMod>)state.CriteriaFor("boots").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var label = cut.Find(".bd-row.inc .bd-text").TextContent;
        label.Should().NotContain("10–35");
        label.Should().Contain("Movement Speed");
    }

    [Fact]
    public async Task PickBreakdown_MovementSpeedFamily_MinFiltersFixedTiers()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var boots = ModFamilies.Group(engine.ModsForClass("Boots"))
            .First(f => f.Key == "MovementVelocity");
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("boots");
        state.AddInclude("boots", boots.Pick());
        var paste = engine.Combine(
            [("boots (Boots)", "Boots",
                (IEnumerable<WantedMod>)state.CriteriaFor("boots").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.FindAll(".bd-min").Should().HaveCount(2);
        await cut.Find("#min-boots-MovementVelocity1-v").ChangeAsync("20");

        var pick = state.CriteriaFor("boots").Included.Should().ContainSingle().Subject;
        pick.MinValue.Should().Be(20);
        pick.IsTierRange.Should().BeFalse(
            "a family pick with min/max keeps its family identity");
        pick.VariantModIds.Should().NotBeNullOrEmpty();
        pick.RangeModIds.Should().BeNull();
        var query = engine.Combine(
            [("boots (Boots)", "Boots",
                (IEnumerable<WantedMod>)state.CriteriaFor("boots").Included, false)],
            [], allowOverflow: true).Query;
        foreach (var value in new[] { 20, 25, 30, 35 })
        {
            ItemMatcher.Match(query,
                ["Item Class: Boots", $"{value}% increased Movement Speed"]).Match
                .Should().BeTrue($"{value}% is inside the 20+ filter");
        }
        foreach (var value in new[] { 10, 15 })
        {
            ItemMatcher.Match(query,
                ["Item Class: Boots", $"{value}% increased Movement Speed"]).Match
                .Should().BeFalse($"{value}% is below the 20+ filter");
        }

        var picker = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Scope, "boots")
            .Add(x => x.Mods, engine.ModsForClass("Boots")));
        var toggle = picker.Find("#fam-toggle-MovementVelocity1");
        if (toggle.GetAttribute("aria-expanded") != "true") toggle.Click();
        picker.FindAll(".fam-row.picked .picked-count").Should().BeEmpty(
            "the family stays one family pick, not 13 individually picked tiers");
        picker.FindAll(".tier-row.family-covered").Should().HaveCount(4,
            "only tiers whose roll spans meet the min filter are covered");
    }

    [Fact]
    public async Task PickBreakdown_ExactRangedName_KeepsNameAndRangeOnMin_AndClearsBackToName()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Body Armour"))
            .First(f => f.Key == "IncreasedLife");
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("body");
        state.AddInclude("body", new WantedMod(tier.Anchor.Id, [tier.Name]));
        var paste = engine.Combine(
            [("body (Body Armour)", "Body Armour",
                (IEnumerable<WantedMod>)state.CriteriaFor("body").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.FindAll(".bd-min").Should().HaveCount(2,
            "an exact ranged tier has a min/max even when its short name is chosen");
        await cut.Find($"#min-body-{tier.Anchor.Id}-n-Virile").ChangeAsync("125");

        var pick = state.CriteriaFor("body").Included.Should().ContainSingle().Subject;
        pick.IsNamePick.Should().BeTrue("the exact name intent is kept");
        pick.IsTierRange.Should().BeFalse("a name filter is not a tier-range representation");
        pick.RangeModIds.Should().NotBeNullOrEmpty("range ids are attached for the min filter");
        pick.MinValue.Should().Be(125);
        pick.MaxValue.Should().BeNull();
        cut.Find(".bd-row.inc .bd-frag").TextContent.Should().Contain("12[5-9]")
            .And.NotContain("Virile");

        var query = engine.Combine(
            [("body (Body Armour)", "Body Armour",
                (IEnumerable<WantedMod>)state.CriteriaFor("body").Included, false)],
            [], allowOverflow: true).Query;
        var high = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+125(120-139) to maximum Life",
        };
        var low = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+120(120-139) to maximum Life",
        };
        ItemMatcher.Match(query, high).Match.Should().BeTrue();
        ItemMatcher.Match(query, low).Match.Should().BeFalse();

        await cut.Find($"#min-body-{tier.Anchor.Id}-n-Virile").ChangeAsync("");
        var cleared = state.CriteriaFor("body").Included.Should().ContainSingle().Subject;
        cleared.MinValue.Should().BeNull();
        cleared.IsNamePick.Should().BeTrue("clearing min restores the exact name representation");
        cleared.RangeModIds.Should().NotBeNullOrEmpty();
        cut.Find(".bd-row.inc .bd-frag").TextContent.Should().Contain("Virile");

        var clearedQuery = engine.Combine(
            [("body (Body Armour)", "Body Armour",
                (IEnumerable<WantedMod>)state.CriteriaFor("body").Included, false)],
            [], allowOverflow: true).Query;
        ItemMatcher.Match(clearedQuery, high).Match.Should().BeTrue();
        var highRoll = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+130(120-139) to maximum Life",
        };
        ItemMatcher.Match(clearedQuery, highRoll).Match.Should().BeTrue();
    }

    [Fact]
    public void AllGearUnionTierNamePick_CarriesRangeMetadataAndRoundTripsMin()
    {
        var engine = new EngineService();
        var family = ModFamilies.Group(engine.PlayableMods(), union: true)
            .First(f => f.DisplayText == "+ to maximum Life");
        family.IsUnion.Should().BeTrue();
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var pick = engine.TierNamePick(family, tier);

        pick.IsNamePick.Should().BeTrue();
        pick.Names.Should().Equal(["Virile"]);
        pick.RangeModIds.Should().NotBeNullOrEmpty();

        var state = new WorkbenchState();
        state.AddInclude(null, pick);
        state.SetRange(null, pick, 125, null).Should().BeTrue();
        var withMin = state.CriteriaFor(null).Included.Should().ContainSingle().Subject;
        var query = engine.CompilePicks([withMin], [], matchAll: false, itemClass: null).Query;
        var high = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+125(120-139) to maximum Life",
        };
        var low = new[]
        {
            "Item Class: Body Armours",
            "{ Prefix Modifier \"Virile\" (Tier: 8) — Life }",
            "+120(120-139) to maximum Life",
        };
        ItemMatcher.Match(query, high).Match.Should().BeTrue();
        ItemMatcher.Match(query, low).Match.Should().BeFalse();

        state.SetRange(null, withMin, null, null).Should().BeTrue();
        var cleared = state.CriteriaFor(null).Included.Should().ContainSingle().Subject;
        cleared.IsNamePick.Should().BeTrue("clearing min keeps the exact name intent");
        cleared.MinValue.Should().BeNull();
        var clearedQuery = engine.CompilePicks([cleared], [], matchAll: false, itemClass: null).Query;
        ItemMatcher.Match(clearedQuery, low).Match.Should().BeTrue();
    }

    [Fact]
    public void PickBreakdown_NameUp_ShowsCompactEquivalentRange()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Body Armour"))
            .First(f => f.Key == "IncreasedLife");
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod(tier.Anchor.Id, family.NamesFrom(tier)));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".bd-row.inc .bd-text").TextContent.Should().Contain("\"Virile\" or better");
        cut.Find(".bd-row.inc .bd-detail").TextContent
            .Should().Contain("= +120–250 to maximum Life");
    }

    [Fact]
    public void PickBreakdown_DesecratedTagFollowsTheModLabel()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var mod = engine.FindMod("AbyssModHelmUlamanSuffixMarkedEnemyTakeIncreasedDamage")!;
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod(mod.Id));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var label = cut.Find(".bd-row.inc .bd-label");
        label.TextContent.Should().EndWith("Ulaman");
        label.LastElementChild!.TextContent.Should().Be("Ulaman");
    }

    [Fact]
    public void PickBreakdown_AllGearAugmentTagOmitsTargets()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("augment:SoulCoreMaxLife:body-armours"));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".bd-row.inc .mod-source").TextContent.Trim()
            .Should().Be("Soul Core of Jiquani");
    }

    [Fact]
    public void PickBreakdown_GlobalNamePickShowsMergedRollAlternatives()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null,
            new WantedMod("GlobalProjectileSkillGemLevelWeapon2", ["of the Fletcher"]));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".bd-row.inc .bd-label").TextContent.Should().Contain("of the Fletcher");
        cut.Find(".bd-row.inc .bd-detail").TextContent.Trim()
            .Should().Contain("+1 / +2 to Level of all Projectile Skills");
    }

    [Fact]
    public void PickBreakdown_ShowsAnyOfCustomTextInsideThePickGroup()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.AddInclude(null, new WantedMod(RawText.Encode("Item Class: (am|ri|be|Cross)")));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.FindAll(".bd-row.inc").Should().ContainSingle();
        var custom = cut.FindAll(".bd-sec")
            .Single(s => s.TextContent.Contains("Custom text"));
        custom.TextContent.Should().Contain("Any of");
        custom.QuerySelectorAll(".bd-row.imported").Length.Should().Be(1);
        custom.TextContent.Should().Contain("Item Class: (am|ri|be|Cross)");
        model.Blocks.Count(b => b.Role == "inc").Should().Be(1);
        model.Blocks.Should().NotContain(b => b.Role == "external");

        // Hovering a normal mod lights the shared block, but must not light the
        // custom row that happens to live in the same any-of group.
        cut.Find(".bd-row.inc").TriggerEvent("onmouseenter", new MouseEventArgs());
        cut.Find(".bd-row.imported").ClassList.Should().NotContain("hot");
        cut.Find(".bd-row.imported").TriggerEvent("onmouseenter", new MouseEventArgs());
        cut.Find(".bd-row.imported").ClassList.Should().Contain("hot");
        cut.Find(".bd-row.imported").TriggerEvent("onmouseleave", new MouseEventArgs());
        cut.Find(".bd-row.imported").ClassList.Should().NotContain("hot");
    }

    [Fact]
    public void PickBreakdown_SeparatesCustomTextFromNormalExcludes()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.AddExclude(null, "ManaRegeneration1");
        state.AddExclude(null, RawExclusion.Encode("parry|bow"));
        state.SetExternalIncludes(["Item Class: (am|ri|be|Cross)"]);
        var model = new SearchModel(engine, state);
        model.Update(
            engine.CompilePicks(
                state.Global.Included, state.Global.Excluded, false, null,
                state.ExternalIncludes),
            null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var custom = cut.FindAll(".bd-sec")
            .Single(s => s.TextContent.Contains("Custom text"));
        custom.QuerySelectorAll(".bd-row.imported").Length.Should().Be(2);
        custom.QuerySelectorAll(".bd-row.exc").Length.Should().Be(1);
        custom.TextContent.Should().Contain("Must match");
        custom.TextContent.Should().Contain("None of");
        // The custom row shows the text once (as the label), not again as a fragment.
        custom.QuerySelectorAll(".bd-row.imported")
            .Count(r => r.TextContent.Contains("Item Class: (am|ri|be|Cross)"))
            .Should().Be(1);
        cut.FindAll(".bd-row.exc:not(.imported)").Count.Should().Be(1);
        cut.FindAll(".bd-tag").Should().BeEmpty();
    }

    [Fact]
    public void Engine_CanApplyMin_OnlyForPicksWhoseFragmentChanges()
    {
        var engine = new EngineService();
        var families = ModFamilies.Group(engine.PlayableMods());
        var minPick = new WantedMod(
            "AbyssModBeltAmanamuPrefixChanceToNotConsumeCharmCharges");
        engine.CanApplyMin(minPick, null).Should().BeTrue();
        engine.CanApplyMin(new WantedMod("IncreasedLife1", ["Hale"]), null)
            .Should().BeFalse("a name pick never carries a minimum");

        engine.CanApplyMin(minPick, null)
            .Should().BeTrue("the precomputed desecrated range carries a thresholdable value");
        engine.CanApplyMin(families.First(f => f.Key == "MovementVelocity").Pick(), null)
            .Should().BeTrue("a minimum narrows the multi-value movement-speed family");
    }

    [Fact]
    public void PickBreakdown_AdvancedScope_UsesClassScopedMinCapability()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("ring1");
        state.AddInclude("ring1", new WantedMod("IncreasedLife6"));
        var paste = engine.Combine(
            [("ring1 (Ring)", "Ring", (IEnumerable<WantedMod>)state.CriteriaFor("ring1").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find("#min-ring1-IncreasedLife6").Should().NotBeNull();
        cut.Find("#max-ring1-IncreasedLife6").Should().NotBeNull();
        cut.FindAll(".bd-min").Should().HaveCount(2);
    }

    [Fact]
    public void ValuePrewarmTargets_SimpleScopeOnlyWhenMinCapable()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));

        var targets = ValuePrewarmTargets.For(state, engine);

        targets.Should().ContainSingle();
        targets[0].ItemClass.Should().BeNull();
        targets[0].Key.Should().Be("simple|global");
    }

    [Fact]
    public void ValuePrewarmTargets_WarmsEveryActiveAdvancedClass()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.AddInclude("ring1", new WantedMod("IncreasedLife6"));
        state.AddInclude("helmet", new WantedMod("IncreasedLife6"));
        state.AddInclude("boots", new WantedMod("MovementVelocity1", ["Runner's"]));

        var targets = ValuePrewarmTargets.For(state, engine);

        targets.Select(t => t.ItemClass).Should().BeEquivalentTo(["Ring", "Helmet"]);
        targets.Select(t => t.Key).Should().BeEquivalentTo(["advanced|Ring", "advanced|Helmet"]);
    }

    [Fact]
    public void ValuePrewarmTargets_DeduplicatesSameClassSlots()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.AddInclude("ring1", new WantedMod("IncreasedLife6"));
        state.AddInclude("ring2", new WantedMod("IncreasedLife6"));

        var targets = ValuePrewarmTargets.For(state, engine);

        targets.Should().ContainSingle();
        targets[0].ItemClass.Should().Be("Ring");
    }

    [Fact]
    public async Task Engine_ValuePathReady_GatesTheExactMinProbe()
    {
        var engine = new EngineService();
        var minPick = new WantedMod(
            "AbyssModBeltAmanamuPrefixChanceToNotConsumeCharmCharges");
        engine.ValuePathReady.Should().BeFalse("drawing a chip must not load the value corpus");
        engine.MayAcceptMin(minPick).Should().BeTrue();
        engine.PrecomputedMinCapability(minPick, null)
            .Should().BeTrue("the shipped table answers without the corpus");

        await engine.PrewarmValuePathAsync(null);

        engine.ValuePathReady.Should().BeTrue();
        engine.IsValueScopeReady(null).Should().BeTrue();
        engine.IsValueScopeReady("Ring").Should().BeFalse("only the warmed scope may probe");
        engine.CanApplyMin(minPick, null).Should().BeTrue();
    }

    [Fact]
    public void ModPicker_FamilyRowShowsPickedTierCountInsteadOfBorder()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var family = ModFamilies.Group(engine.PlayableMods()).First(f => f.Key == "IncreasedLife");
        var tier = family.Tiers[0];
        state.AddInclude(null, new WantedMod(tier.Anchor.Id, [tier.Name]));

        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Mods, engine.PlayableMods()));

        var toggle = cut.Find($"#fam-toggle-{tier.Anchor.Id}");
        var row = toggle.ParentElement!;
        row.ClassList.Should().NotContain("has-tier");
        row.TextContent.Should().Contain("1 picked");

        var status = row.QuerySelector(".fam-status")!;
        status.QuerySelector(".picked-count").Should().NotBeNull();
        toggle.QuerySelector(".picked-count").Should().BeNull(
            "status notes stay outside the expand toggle");
        toggle.QuerySelector(".tier-count").Should().NotBeNull(
            "the tier count stays with the mod text");
        status.NextElementSibling!.Id.Should().Be($"pick-inc-{family.Anchor.Id}",
            "the status group sits immediately before the actions");
    }
    [Fact]
    public void PickBreakdown_OptimizedRowFragment_MatchesTheFinalQuery()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.PlayableMods(), union: true)
            .First(f => f.IsUnion && f.Tiers.Any(t => t.Name == "Sprinter's"));
        var tier = family.Tiers.Single(t => t.Name == "Sprinter's");
        var storedRange = engine.TierRangePick(family, tier, up: false)!;
        storedRange.IsTierRange.Should().BeTrue("the stored legacy pick is a numeric range");
        var state = new WorkbenchState();
        state.AddInclude(null, storedRange);
        var optimized = engine.CompilePicksOptimized(
            state.Global.Included, [], false, itemClass: null);
        optimized.Result.Query.Should().Be("\"Sprinter's\"");
        var model = new SearchModel(engine, state);
        model.Update(optimized.Result, null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var displayed = cut.Find(".bd-row.inc .bd-frag").TextContent;
        displayed.Should().Contain("Sprinter's");
        displayed.Should().NotContain("15");
    }

}
