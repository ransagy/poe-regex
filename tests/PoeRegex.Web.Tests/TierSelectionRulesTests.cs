using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;
using web.Components;
using web.Services;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Baseline selection rules: legal All-of selections, normalized min/max
/// bounds, family pick identity, and unique Any-of range collapse.
/// </summary>
public class TierSelectionRulesTests
{
    private static readonly EngineService Engine = new();

    private static BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(new EngineService());
        ctx.Services.AddSingleton(new PersistenceService(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        return ctx;
    }

    private static ModFamily Family(string classId, string key) =>
        ModFamilies.Group(Engine.ModsForClass(classId)).First(f => f.Key == key);

    private static (EngineService Engine, WorkbenchState State, SearchModel Model) Picked(
        string slot, string classId, params WantedMod[] picks)
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot(slot);
        state.SetSlotClass(slot, classId);
        foreach (var pick in picks) state.AddInclude(slot, pick);
        var paste = engine.Combine(
            [($"{slot} ({classId})", classId,
                (IEnumerable<WantedMod>)state.CriteriaFor(slot).Included, state.CriteriaFor(slot).MatchAll)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);
        return (engine, state, model);
    }

    [Fact]
    public void AllOf_IsFeasibleOnlyWhenPicksCanCoexist()
    {
        var gloves = Family("Gloves", "PhysicalDamage");
        var polished = Engine.BestTierPick(
            gloves, gloves.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnished = Engine.BestTierPick(
            gloves, gloves.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!;
        var strength = new WantedMod("Strength1");

        Engine.IsAllOfFeasible([polished, burnished], "Gloves").Should().BeFalse(
            "two tiers of the same affix family cannot exist on one item");
        Engine.IsAllOfFeasible([polished, strength], "Gloves").Should().BeTrue(
            "different families can coexist");
        var up = Engine.BestTierPick(
            gloves, gloves.Tiers.Single(t => t.Name == "Polished"), true, "Gloves")!;
        Engine.IsAllOfFeasible([polished, up], "Gloves").Should().BeTrue(
            "an exact tier can satisfy an overlapping or-better selection");

        var result = Engine.CompilePicks([polished, burnished], [], true, "Gloves");
        result.Query.Should().BeEmpty();
        result.Diagnostics.Should().Contain(d => d.Code == "unsatisfiable-all-of");
    }

    [Fact]
    public void PickBreakdown_AllOfButton_DisabledForContradictoryPicks()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", burnished);
        state.SetMatchAll("gloves", true);
        var paste = engine.Combine(
            [("gloves (Gloves)", "Gloves",
                (IEnumerable<WantedMod>)state.CriteriaFor("gloves").Included, true)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var allOf = cut.Find("#logic-all-gloves");
        allOf.HasAttribute("disabled").Should().BeTrue();
        allOf.GetAttribute("title").Should().Contain("All of isn't possible");
        cut.Find(".logic-note").TextContent.Should().Contain("cannot occur together");
        paste.Query.Should().BeEmpty("no query is displayed for an impossible selection");
    }

    [Fact]
    public void PickBreakdown_AllOfButton_AllowedForCompatiblePicks()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", new WantedMod("Strength1"));
        var paste = engine.Combine(
            [("gloves (Gloves)", "Gloves",
                (IEnumerable<WantedMod>)state.CriteriaFor("gloves").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var allOf = cut.Find("#logic-all-gloves");
        allOf.HasAttribute("disabled").Should().BeFalse();
        allOf.Click();
        state.CriteriaFor("gloves").MatchAll.Should().BeTrue();
    }

    [Fact]
    public void ModPicker_AllOfBlocks_IncompatibleSecondTierPick()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnished = family.Tiers.Single(t => t.Name == "Burnished");
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", new WantedMod("Strength1"));
        state.SetMatchAll("gloves", true);

        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Scope, "gloves")
            .Add(x => x.Mods, engine.ModsForClass("Gloves")));
        cut.Find("#mod-search").Input("physical");
        var toggle = cut.Find($"#fam-toggle-{family.Anchor.Id}");
        if (toggle.GetAttribute("aria-expanded") != "true") toggle.Click();
        cut.Find($"#pick-tier-{burnished.Anchor.Id}").Click();

        state.CriteriaFor("gloves").Included.Should().HaveCount(2);
        state.CriteriaFor("gloves").Included.Any(pick =>
            pick.ModId == burnished.Anchor.Id ||
            (pick.Names != null && pick.Names.Contains("Burnished"))).Should().BeFalse();
        cut.Find("#picker-action-note").TextContent.Should().Contain("All of can't combine");
    }

    [Fact]
    public async Task PickBreakdown_NoOpMin_IsClearedFromInputAndState()
    {
        using var ctx = Context();
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var up = Engine.BestTierPick(family, virile, true, "Body Armour")!;
        var (engine, state, model) = Picked("body", "Body Armour", up);
        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var minInput = cut.Find($"#min-body-{up.ModId}-r");
        await minInput.ChangeAsync("100");

        var pick = state.CriteriaFor("body").Included.Should().ContainSingle().Subject;
        pick.MinValue.Should().BeNull("a bound below the natural range is not stored");
        minInput = cut.Find($"#min-body-{up.ModId}-r");
        minInput.GetAttribute("value").Should().BeNullOrEmpty();
        cut.Find(".bd-row.inc .bd-text").TextContent.Should().Contain("120–250");
        var query = engine.CompilePicks(
            state.CriteriaFor("body").Included, [], false, "Body Armour").Query;
        ItemMatcher.Match(query, ["Item Class: Body Armours", "+120 to maximum Life"])
            .Match.Should().BeTrue();
        ItemMatcher.Match(query, ["Item Class: Body Armours", "+250 to maximum Life"])
            .Match.Should().BeTrue();

        await cut.Find($"#min-body-{up.ModId}-r").ChangeAsync("125");
        pick = state.CriteriaFor("body").Included.Should().ContainSingle().Subject;
        pick.MinValue.Should().Be(125);
        cut.Find($"#min-body-{up.ModId}-r").GetAttribute("value").Should().Be("125");
        cut.Find(".bd-row.inc .bd-text").TextContent.Should().Contain("125–250");
    }

    [Fact]
    public async Task PickBreakdown_UniqueAnyOfNameMin_CollapsesToRangeTerm()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Body Armour"))
            .First(f => f.Key == "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var namePick = engine.BestTierPick(family, virile, false, "Body Armour")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("body");
        state.SetSlotClass("body", "Body Armour");
        state.AddInclude("body", namePick);
        state.AddInclude("body", new WantedMod("Strength1"));
        var paste = engine.Combine(
            [("body (Body Armour)", "Body Armour",
                (IEnumerable<WantedMod>)state.CriteriaFor("body").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));
        await cut.Find($"#min-body-{namePick.ModId}-n-Virile").ChangeAsync("125");

        var included = state.CriteriaFor("body").Included;
        included.Should().HaveCount(2);
        var collapsed = included.Single(p => p.IsTierRange);
        collapsed.MinValue.Should().Be(125);
        collapsed.IsNamePick.Should().BeFalse();
        var query = engine.CompilePicks(included, [], false, "Body Armour").Query;
        ItemMatcher.Match(query, ["Item Class: Body Armours", "+130 to maximum Life"])
            .Match.Should().BeTrue();
        ItemMatcher.Match(query, ["Item Class: Body Armours", "+120 to maximum Life"])
            .Match.Should().BeFalse();
    }

    [Fact]
    public async Task PickBreakdown_NonUniqueAnyOfNameMin_IsRejectedWithWarning()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", new WantedMod("Strength1"));
        var paste = engine.Combine(
            [("gloves (Gloves)", "Gloves",
                (IEnumerable<WantedMod>)state.CriteriaFor("gloves").Included, false)],
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));
        await cut.Find($"#min-gloves-{polished.ModId}-n-Polished").ChangeAsync("6");

        var still = state.CriteriaFor("gloves").Included
            .Single(p => p.IsNamePick && p.Names!.Contains("Polished"));
        still.MinValue.Should().BeNull("an overlapping min cannot be expressed in Any of");
        cut.Find(".bd-warn").TextContent.Should().Contain("min needs a unique range or All of");
        var query = engine.CompilePicks(
            state.CriteriaFor("gloves").Included, [], false, "Gloves").Query;
        ItemMatcher.Match(query, ["Item Class: Gloves", "Polished"]).Match.Should().BeTrue();
    }

    [Fact]
    public void SnapshotValidator_AllowsNameMinInAnyOf()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var virile = family.Tiers.Single(t => t.Name == "Virile");
        var namePick = Engine.BestTierPick(family, virile, false, "Body Armour")!
            with { MinValue = 125 };
        var single = new WorkbenchState();
        single.AddInclude("body", namePick);
        single.SetMatchAll("body", false);
        SnapshotValidator.IsValid(WorkbenchSnapshot.Capture(single, "poe2"))
            .Should().BeTrue("a single pick has no competing Any-of alternative");

        var multi = new WorkbenchState();
        multi.AddInclude("body", namePick);
        multi.AddInclude("body", new WantedMod("Strength1"));
        multi.SetMatchAll("body", false);
        SnapshotValidator.IsValid(WorkbenchSnapshot.Capture(multi, "poe2"))
            .Should().BeTrue("conflicting restores are preserved and explained instead of dropped");
    }

    [Fact]
    public void ModPicker_ExactNamePick_StaysExactNotRange()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        polished.IsNamePick.Should().BeTrue();
        polished.IsTierRange.Should().BeFalse();
        polished.RangeModIds.Should().NotBeNullOrEmpty();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);

        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Scope, "gloves")
            .Add(x => x.Mods, engine.ModsForClass("Gloves")));
        cut.Find("#mod-search").Input("physical");
        var toggle = cut.Find($"#fam-toggle-{family.Anchor.Id}");
        if (toggle.GetAttribute("aria-expanded") != "true") toggle.Click();

        var row = cut.Find($"#pick-tier-{polished.ModId}").Closest(".tier-row")!;
        row.ClassList.Should().Contain("picked").And.NotContain("range-covered");
        row.QuerySelector(".covered-note").Should().BeNull(
            "an exact name pick is not a range pick");
        var up = cut.Find($"#pick-tier-up-{polished.ModId}");
        up.ClassList.Should().NotContain("range");
        up.GetAttribute("title").Should().NotContain("Included by a range");
    }

    [Fact]
    public async Task PickBreakdown_AllOfRangeEditBlocksIncompatibleBound()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnishedUp = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), true, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", burnishedUp);
        state.SetMatchAll("gloves", true);
        var paste = engine.Combine(
            [("gloves (Gloves)", "Gloves",
                (IEnumerable<WantedMod>)state.CriteriaFor("gloves").Included, true)],
            [], allowOverflow: true, optimize: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);
        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var minId = cut.FindAll("input").Select(x => x.Id ?? "")
            .First(id => id.StartsWith("min-gloves-", StringComparison.Ordinal) &&
                         id.Contains("-n-Polished", StringComparison.Ordinal));
        await cut.Find("#" + minId).ChangeAsync("7");
        state.CriteriaFor("gloves").Included
            .Single(p => p.ModId == polished.ModId).MinValue.Should().Be(7);

        var maxId = cut.FindAll("input").Select(x => x.Id ?? "")
            .First(id => id.StartsWith("max-gloves-", StringComparison.Ordinal) &&
                         id.Contains("-n-Burnished", StringComparison.Ordinal));
        await cut.Find("#" + maxId).ChangeAsync("3");

        var crit = state.CriteriaFor("gloves");
        crit.MatchAll.Should().BeTrue();
        var upPick = crit.Included.Single(p => p.IsNamePick && p.Names!.Contains("Burnished"));
        upPick.MaxValue.Should().BeNull("the blocked value must not be stored");
        Engine.IsAllOfFeasible(crit.Included, "Gloves").Should().BeTrue();
        cut.Find("#" + maxId).GetAttribute("value").Should().BeNullOrEmpty();
        cut.FindAll(".bd-warn").Select(e => e.TextContent)
            .Should().Contain(t => t.Contains("All of can't meet", StringComparison.Ordinal));
    }

    [Fact]
    public void ModPicker_AllOfCompoundEditsRollBackWhenIncompatible()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;

        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", family.Pick());
        state.AddInclude("gloves", polished);
        state.SetMatchAll("gloves", true);
        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Scope, "gloves")
            .Add(x => x.Mods, engine.ModsForClass("Gloves")));
        cut.Find("#mod-search").Input("physical");
        var toggle = cut.Find($"#fam-toggle-{family.Anchor.Id}");
        if (toggle.GetAttribute("aria-expanded") != "true") toggle.Click();
        cut.Find($"#pick-tier-{polished.ModId}").Click();

        var after = state.CriteriaFor("gloves");
        after.MatchAll.Should().BeTrue();
        after.Included.Should().HaveCount(2, "a blocked compound edit must not drop picks");
        after.Included.Should().Contain(p =>
            p.VariantModIds != null && p.VariantModIds.Count > 0);
        after.Included.Should().Contain(p => p.SamePick(polished));
        cut.Find("#picker-action-note").TextContent.Should().Contain("All of can't combine");

        var burnished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!;
        var glintingUp = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Glinting"), true, "Gloves")!;
        var state2 = new WorkbenchState();
        state2.SetMode("advanced");
        state2.SelectSlot("gloves");
        state2.SetSlotClass("gloves", "Gloves");
        state2.AddInclude("gloves", burnished);
        state2.AddInclude("gloves", glintingUp);
        state2.SetMatchAll("gloves", true);
        var cut2 = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state2)
            .Add(x => x.Scope, "gloves")
            .Add(x => x.Mods, engine.ModsForClass("Gloves")));
        cut2.Find("#mod-search").Input("physical");
        var toggle2 = cut2.Find($"#fam-toggle-{family.Anchor.Id}");
        if (toggle2.GetAttribute("aria-expanded") != "true") toggle2.Click();
        var polishedTier = family.Tiers.Single(t => t.Name == "Polished");
        cut2.Find($"#pick-tier-up-{polishedTier.Anchor.Id}").Click();

        var after2 = state2.CriteriaFor("gloves");
        after2.MatchAll.Should().BeTrue();
        after2.Included.Should().HaveCount(2);
        after2.Included.Should().Contain(p => p.SamePick(burnished));
        after2.Included.Should().Contain(p => p.SamePick(glintingUp));
        Engine.IsAllOfFeasible(after2.Included, "Gloves").Should().BeTrue();
        cut2.Find("#picker-action-note").TextContent.Should().Contain("All of can't combine");
    }

    [Fact]
    public async Task PickBreakdown_UpNameSetKeepsAffixLabelAndFilteredRange()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.PlayableMods(), union: true)
            .First(f => f.IsUnion &&
                        string.Equals(f.DisplayText, "% increased Armour", StringComparison.Ordinal) &&
                        f.Tiers.Any(t => t.Name == "Reinforced"));
        var tier = family.Tiers.First(t => t.Name == "Reinforced");
        var pick = engine.BestTierPick(family, tier, up: true, null)!;
        pick.IsNamePick.Should().BeTrue("an overlapping up tier keeps the exact name set");
        pick.IsTierRange.Should().BeFalse();
        pick.RangeModIds.Should().NotBeNullOrEmpty();

        var state = new WorkbenchState();
        state.AddInclude(null, pick);
        var paste = engine.Combine(
            [("global", "", (IEnumerable<WantedMod>)state.Global.Included, false)],
            [], allowOverflow: true, optimize: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);
        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find(".bd-row.inc .bd-text").TextContent.Should()
            .Be($"\"{tier.Name}\" or better");
        var natural = Engine.TierCoveredRangeLabel(family, tier)!;
        cut.Find(".bd-row.inc .bd-detail").TextContent.Should().Be("= " + natural);

        var span = engine.NumericRange(pick, null)!;
        var min = span.Min + 10;
        var minInput = cut.Find(".bd-row.inc input.bd-min");
        await minInput.ChangeAsync(min.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var updated = state.Global.Included.Single();
        updated.MinValue.Should().Be(min);
        var expected = Engine.TierRangeLabel(
            engine.TierRangePick(family, tier, up: true)! with { MinValue = min },
            tier, null, family);
        cut.Find(".bd-row.inc .bd-detail").TextContent.Should().Be("= " + expected);
    }
    [Fact]
    public void PickBreakdown_BurnishedAndPolishedAnyOf_ShowsAllOfRefusal()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        var polished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!;
        var burnished = engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!;
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        state.AddInclude("gloves", polished);
        state.AddInclude("gloves", burnished);
        state.CriteriaFor("gloves").MatchAll.Should().BeFalse();
        var paste = engine.Combine(
            [("gloves (Gloves)", "Gloves",
                (IEnumerable<WantedMod>)state.CriteriaFor("gloves").Included, false)],
            [], allowOverflow: true, optimize: true);
        paste.Query.Should().NotBeEmpty("Any of Burnished or Polished is a valid search");
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var allOf = cut.Find("#logic-all-gloves");
        allOf.HasAttribute("disabled").Should().BeTrue();
        allOf.GetAttribute("title").Should().Contain("All of isn't possible");
        cut.Find(".logic-note").TextContent.Should().Contain("cannot occur together");
        state.CriteriaFor("gloves").MatchAll.Should().BeFalse(
            "the impossible All of choice must not be silently applied");
    }

}
