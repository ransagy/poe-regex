using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;
using web.Components;
using web.Pages;
using web.Services;

namespace PoeRegex.Web.Tests;

public class QualityTests
{
    private static readonly EngineService Engine = new();

    private static EngineService Poe1Engine()
    {
        var root = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var dir = Path.Combine(root, "data", "catalogs");
        var catalog = new FileCatalogSource(
            Path.Combine(dir, "poe1.catalog.json")).Load();
        var table = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(dir, "poe1.fragments.json")),
            CatalogJsonContext.Default.FragmentTable)!;
        var vendor = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(dir, "poe1.vendor-corpus.json")),
            CatalogJsonContext.Default.VendorCorpusFile)!;
        return new EngineService(new GameData(catalog, table, vendor));
    }

    private static BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(Engine);
        return ctx;
    }

    private static BunitContext HomeContext(out EngineService engine, out WorkbenchState state)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        engine = new EngineService();
        state = new WorkbenchState();
        var persistence = new PersistenceService(ctx.JSInterop.JSRuntime);
        ctx.Services.AddSingleton(engine);
        ctx.Services.AddSingleton(state);
        ctx.Services.AddSingleton(persistence);
        ctx.Services.AddSingleton(new GameSession(engine, state, persistence,
            new GameDataLoader(new HttpClient())));
        ctx.Services.AddSingleton(new IntroState(persistence));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new UpdateState(ctx.JSInterop.JSRuntime));
        return ctx;
    }

    [Fact]
    public void CompileAndCombine_QualityFlagChangesTheQueryAndCacheKey()
    {
        var engine = new EngineService();
        var pick = new WantedMod("IncreasedLife6");

        var off = engine.CompilePicks([pick], [], false, null);
        var on = engine.CompilePicks([pick], [], false, null, alsoMatchQuality: true);

        on.Query.Should().Be(off.Query[..^1] + "|lity:\"");
        on.Length.Should().Be(off.Length + 6);
        QueryShape.Validate(on.Query).Should().BeEmpty();
        engine.CompilePicks([pick], [], false, null, alsoMatchQuality: true).Query
            .Should().Be(on.Query);
        engine.CompilePicks([pick], [], false, null).Query.Should().Be(off.Query);

        var slotOff = engine.CompilePicks([pick], [], false, "Helmet");
        var slotOn = engine.CompilePicks([pick], [], false, "Helmet", alsoMatchQuality: true);
        slotOn.Query.Should().Be(slotOff.Query[..^1] + "|lity:\"");
        slotOn.Query.Should().StartWith("\": Hel\" ");
        slotOn.Length.Should().Be(slotOff.Length + 6);

        var comboOff = engine.Combine(
            [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick])], []);
        var comboOn = engine.Combine(
            [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick], false, true)], []);
        comboOn.Query.Should().Contain("|lity:");
        comboOn.Anchor.Should().NotContain("|lity:");
        comboOn.Groups.Should().OnlyContain(g => g.Token.Contains("|lity:"));
        comboOn.Query.Length.Should().Be(comboOff.Query.Length + 6);
        QueryShape.Validate(comboOn.Query).Should().BeEmpty();
        engine.Combine(
                [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick], false, true)], [])
            .Query.Should().Be(comboOn.Query);
        engine.Combine(
                [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick], false, false)], [])
            .Query.Should().Be(comboOff.Query);
    }

    [Fact]
    public void QualityOnly_IsGlobalForAllGearAndClassScopedPerSlot()
    {
        var engine = new EngineService();
        var simple = engine.CompilePicks([], [], false, null, alsoMatchQuality: true);
        simple.Query.Should().Be("\"lity:\"");
        simple.Length.Should().Be(7);

        var slot = engine.CompilePicks([], [], false, "Ring", alsoMatchQuality: true);
        slot.Query.Should().StartWith("\": Ri\" ");
        slot.Query.Should().EndWith("\"lity:\"");
        var paste = engine.Combine(
            [("ring1", "Ring", (IEnumerable<WantedMod>)[], false, true)], [],
            allowOverflow: true);
        paste.Query.Should().Be("\": Ri\" \"lity:\"");
        paste.Anchor.Should().Be(": Ri");
        paste.Groups.Should().ContainSingle().Which.Token.Should().Be("lity:");
    }

    [Fact]
    public void QualityMatchesQualityItemsInTheLabButNotSimilarProperties()
    {
        var engine = new EngineService();
        var query = engine.CompilePicks([], [], false, null, alsoMatchQuality: true).Query;
        ItemMatcher.Match(query, ["Item Class: Body Armours", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(query, ["Quality: +10%"], engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(query, ["Item Class: Body Armours", "Rarity: Rare"], engine.Syntax)
            .Match.Should().BeFalse();
        ItemMatcher.Match(query, ["+20% to Maximum Quality"], engine.Syntax).Match.Should().BeFalse();
        ItemMatcher.Match(query, ["Quantity: +10%"], engine.Syntax).Match.Should().BeFalse();

        const string text = """
            Item Class: Body Armours
            Rarity: Rare
            Ghost Garb
            --------
            Quality: +20%
            --------
            Item Level: 80
            """;
        var parsed = ItemTextParser.Parse(text);
        parsed.BaseLines.Should().Contain("Quality: +20%");
        var item = new TestItem { Name = "quality armour", ClassId = "Body Armour", Parsed = parsed };

        var withQuality = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null, alsoMatchQuality: true);
        var withoutQuality = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null);
        ItemMatcher.Match(withQuality.Query, item.MatchLines(), engine.Syntax)
            .Match.Should().BeTrue("Quality is ORed into the pick block");
        ItemMatcher.Match(withoutQuality.Query, item.MatchLines(), engine.Syntax)
            .Match.Should().BeFalse();

        var slotWithQuality = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, "Body Armour",
            alsoMatchQuality: true);
        ItemMatcher.Match(slotWithQuality.Query, item.MatchLines(), engine.Syntax)
            .Match.Should().BeTrue("Quality is ORed into the slot's criterion");
        ItemMatcher.Match(slotWithQuality.Query,
                ["Item Class: Helmets", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeFalse("per-slot Quality stays inside its class anchor");
    }

    [Fact]
    public void Exclusions_StillApplyToQualityItems()
    {
        var engine = new EngineService();
        var query = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], ["Strength1"], false, null,
            alsoMatchQuality: true).Query;

        ItemMatcher.Match(query, ["Item Class: Body Armours", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(query,
                ["Item Class: Body Armours", "Quality: +20%", "+8 to Strength"], engine.Syntax)
            .Match.Should().BeFalse();

        var slotQuery = engine.CompilePicks(
            [], ["Strength1"], false, "Ring", alsoMatchQuality: true).Query;
        ItemMatcher.Match(slotQuery, ["Item Class: Rings", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(slotQuery,
                ["Item Class: Rings", "Quality: +20%", "+8 to Strength"], engine.Syntax)
            .Match.Should().BeFalse();
        ItemMatcher.Match(slotQuery, ["Item Class: Helmets", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeFalse();
    }

    [Fact]
    public void SearchModel_CountsQualityBlocksAndCostInSimpleAndPasteModes()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.ToggleGlobalClassScope("Bow");
        state.SetAlsoMatchQuality(null, true);
        var result = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
            state.ExternalIncludes, state.Global.ClassScope,
            state.Global.AlsoMatchQuality);
        var model = new SearchModel(engine, state);
        model.Update(result, null);

        model.QualityBlocks.Should().Be(2);
        model.QualityCost.Should().Be(12);
        model.QualitySummary.Should().Be("+6 chars × 2 blocks = +12");
        model.Blocks.Where(b => b.Role is "anchor" or "inc")
            .Should().OnlyContain(b => b.Text.Contains("|lity:"));
        model.Anchor.Should().NotBeNull();
    }

    [Fact]
    public void SearchModel_SimpleAnyOf_SplitsRulerAndShowsQualitySegment()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.AddInclude(null, new WantedMod("Strength1"));
        state.SetAlsoMatchQuality(null, true);
        var result = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
            alsoMatchQuality: state.Global.AlsoMatchQuality);
        var model = new SearchModel(engine, state);
        model.Update(result, null);

        model.QualityBlocks.Should().Be(1);
        model.QualityCost.Should().Be(6);
        model.RulerSegments.Should().Contain(s =>
            s.Role == "quality" && s.Label == "Quality (any)" && s.Cost == 6);
        model.RulerSegments.Where(s => s.Role == "inc").Should().HaveCount(2);
        model.RulerSegments.Sum(s => s.Cost).Should().Be(result.Length);
    }

    [Fact]
    public void SearchModel_AdvancedTwoSlots_ReportsPerSlotQualityCostAndQualityOnly()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.SetSlotClass("offhand", "TowerShield");
        state.AddInclude("weapon", new WantedMod("IncreasedLife6"));
        state.AddInclude("offhand", new WantedMod("Strength1"));
        state.SetAlsoMatchQuality("weapon", true);
        var paste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll,
                    v.Criteria.AlsoMatchQuality)),
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        paste.Groups.Should().HaveCount(2);
        paste.Anchor.Should().NotContain("lity:");
        var weapon = model.QualityFor("weapon", 0);
        weapon.Blocks.Should().Be(1);
        weapon.Cost.Should().Be(6);
        weapon.Summary.Should().Be("+6 chars × 1 block = +6");
        model.QualityFor("offhand", 0).Blocks.Should().Be(0);
        model.QualityBlocks.Should().Be(1);
        model.QualityCost.Should().Be(6);

        state.SetAlsoMatchQuality("offhand", true);
        var bothPaste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll,
                    v.Criteria.AlsoMatchQuality)),
            [], allowOverflow: true);
        model.Update(null, bothPaste);
        model.QualityBlocks.Should().Be(2);
        model.QualityCost.Should().Be(12);
        model.QualityFor("weapon", 0).Summary.Should().Be("+6 chars × 1 block = +6");
        model.QualityFor("offhand", 0).Summary.Should().Be("+6 chars × 1 block = +6");

        var only = new WorkbenchState();
        only.SetMode("advanced");
        only.SetSlotClass("ring1", "Ring");
        only.SetAlsoMatchQuality("ring1", true);
        var onlyPaste = engine.Combine(
            only.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll,
                    v.Criteria.AlsoMatchQuality)),
            [], allowOverflow: true);
        onlyPaste.Query.Should().Be("\": Ri\" \"lity:\"");
        var onlyModel = new SearchModel(engine, only);
        onlyModel.Update(null, onlyPaste);
        var onlyInfo = onlyModel.QualityFor("ring1", 0);
        onlyInfo.Only.Should().BeTrue();
        onlyInfo.Summary.Should().Be("7 chars (quality only)");
        onlyModel.QualityOnly.Should().BeTrue();
        onlyModel.QualityCost.Should().Be(7);
        onlyModel.Anchor!.Role.Should().Be("anchor");
        onlyModel.Blocks.Should().Contain(b => b.Role == "inc" && b.Text == "\"lity:\"");
    }

    [Fact]
    public void ModPicker_OffersGlobalAndPerSlotQualityToggle()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Mods, Engine.PlayableMods()));

        var group = cut.Find("#item-properties");
        group.TextContent.Should().Contain("Item properties");
        group.TextContent.Should().Contain("Also match Quality");
        var toggle = cut.Find("#also-match-quality");
        toggle.HasAttribute("checked").Should().BeFalse();

        toggle.Change(true);
        state.Global.AlsoMatchQuality.Should().BeTrue();
        cut.Find("#also-match-quality").HasAttribute("checked").Should().BeTrue();

        cut.Find("#also-match-quality").Change(false);
        state.Global.AlsoMatchQuality.Should().BeFalse();

        state.SetMode("advanced");
        state.SetSlotClass("helmet", "Helmet");
        var slotCut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Scope, "helmet")
            .Add(x => x.Mods, Engine.ModsForClass("Helmet")));
        slotCut.Find("#also-match-quality").Change(true);
        state.CriteriaFor("helmet").AlsoMatchQuality.Should().BeTrue();
        state.Global.AlsoMatchQuality.Should().BeFalse();
        state.ActiveVariants().Should().Contain(v => v.SlotId == "helmet");
        slotCut.Find("#also-match-quality").HasAttribute("checked").Should().BeTrue();

        slotCut.Find("#also-match-quality").Change(false);
        state.CriteriaFor("helmet").AlsoMatchQuality.Should().BeFalse();
        state.ActiveVariants().Should().NotContain(v => v.SlotId == "helmet");
    }

    [Fact]
    public void PickBreakdown_ShowsGlobalSimpleQualityCostNoteWarningAndRemove()
    {
        using var ctx = Context();
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.SetAlsoMatchQuality(null, true);
        var result = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
            alsoMatchQuality: state.Global.AlsoMatchQuality);
        var model = new SearchModel(engine, state);
        model.Update(result, null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var row = cut.Find("#quality-row");
        row.TextContent.Should().Contain("Quality (any)");
        row.TextContent.Should().Contain("Quality (any) · +6 chars × 1 block = +6");
        cut.Find(".bd-quality .bd-note").TextContent.Trim()
            .Should().Be("Exclusions still apply to quality items.");

        cut.Find("#quality-remove").Click();
        state.Global.AlsoMatchQuality.Should().BeFalse();
    }

    [Fact]
    public void PickBreakdown_ShowsPerSlotQualityRowInsideThatSlotSection()
    {
        using var ctx = Context();
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.SetSlotClass("offhand", "TowerShield");
        state.AddInclude("weapon", new WantedMod("IncreasedLife6"));
        state.AddInclude("offhand", new WantedMod("Strength1"));
        state.SetAlsoMatchQuality("weapon", true);
        var paste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll,
                    v.Criteria.AlsoMatchQuality)),
            [], allowOverflow: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var row = cut.Find("#quality-row-weapon");
        row.TextContent.Should().Contain("Quality (any) · +6 chars × 1 block = +6");
        row.QuerySelector(".bd-note")!.TextContent.Trim()
            .Should().Be("Exclusions still apply to quality items.");
        row.ClassList.Should().NotContain("bd-sec");
        row.ParentElement!.TagName.Should().Be("UL");
        var slotSection = cut.FindAll(".bd-sec")
            .Single(s => s.QuerySelector("#quality-row-weapon") is not null);
        slotSection.TextContent.Should().Contain("Weapon · Crossbows");
        slotSection.ClassList.Should().NotContain("bd-quality");
        cut.FindAll("#quality-row-offhand").Should().BeEmpty();

        cut.Find("#quality-remove-weapon").Click();
        state.CriteriaFor("weapon").AlsoMatchQuality.Should().BeFalse();
        state.CriteriaFor("offhand").AlsoMatchQuality.Should().BeFalse();
    }

    [Fact]
    public void PickBreakdown_ShowsConciseSizeWarningNearAndOverLimit()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.SetAlsoMatchQuality(null, true);
        var model = new SearchModel(Engine, state);
        model.Update(new CompileResult
        {
            Query = "\"lity:\"",
            Length = 255,
            Limit = 250,
        }, null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        cut.Find("#quality-size-warning").TextContent.Trim()
            .Should().Contain("Over the 250-character limit by 5.");
        model.QualityWarning.Should().NotBeNull();

        var near = new SearchModel(Engine, state);
        near.Update(new CompileResult
        {
            Query = "\"lity:\"",
            Length = 240,
            Limit = 250,
        }, null);
        near.QualityWarning.Should().Contain("close to the limit");
    }

    [Fact]
    public void Home_SimpleQualityToggleUpdatesQueryAndShowsQualityRow()
    {
        using var ctx = HomeContext(out var engine, out var state);
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mod-search");

        cut.Find("#also-match-quality").Change(true);
        cut.WaitForAssertion(() =>
        {
            state.Global.AlsoMatchQuality.Should().BeTrue();
            cut.Find("#slot-query-simple").TextContent.Should().Contain("lity:");
            cut.Find("#quality-row").TextContent.Should().Contain("Quality (any)");
            cut.Find(".bd-quality .bd-note").TextContent.Trim()
                .Should().Be("Exclusions still apply to quality items.");
        });
    }

    [Fact]
    public async Task QueryImportPanel_PreviewsAndAppliesQualityOnly()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var closed = false;
        var cut = ctx.Render<QueryImportPanel>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Open, true)
            .Add(x => x.OnClose, () => closed = true));

        cut.Find("#query-import-text").Input("\"lity:\"");
        await cut.Find("#query-import-parse").ClickAsync(new MouseEventArgs());
        cut.WaitForElement("#query-import-preview #quality-row");
        cut.Find("#query-import-preview").TextContent
            .Should().Contain("Exclusions still apply to quality items.");
        cut.Find("#query-import-preview #quality-row").TextContent
            .Should().Contain("Quality (any) · 7 chars (quality only)");

        await cut.Find("#query-import-apply").ClickAsync(new MouseEventArgs());
        closed.Should().BeTrue();
        state.Global.AlsoMatchQuality.Should().BeTrue();
        engine.CompilePicks(
                state.Global.Included, state.Global.Excluded,
                state.Global.MatchAll, null, state.ExternalIncludes,
                alsoMatchQuality: state.Global.AlsoMatchQuality)
            .Query.Should().Be("\"lity:\"");
    }

    [Fact]
    public void Home_AdvancedHidesQualityToggleUntilSlotChosenAndEnrollsTheSlot()
    {
        using var ctx = HomeContext(out _, out var state);
        state.SetMode("advanced");
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#slot-helmet");
        cut.FindAll("#also-match-quality").Should().BeEmpty();

        cut.Find("#slot-helmet").Click();
        cut.WaitForElement("#also-match-quality");
        cut.Find("#also-match-quality").Change(true);
        cut.WaitForAssertion(() =>
        {
            state.CriteriaFor("helmet").AlsoMatchQuality.Should().BeTrue();
            state.ActiveVariants().Should().Contain(v => v.SlotId == "helmet");
            cut.Find("#slot-query-advanced").TextContent.Should().Contain("lity:");
            cut.Find("#quality-row-helmet").TextContent.Should().Contain("Quality (any)");
        });
    }

    [Fact]
    public void Reconstruction_RoundTripsQualityInSimpleAdvancedAndPasteModes()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);

        var simple = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], ["Strength1"], false, null,
            alsoMatchQuality: true);
        var simpleResult = rc.ReconstructWorkbench(simple.Query);
        simpleResult.Ok.Should().BeTrue(string.Join("; ", simpleResult.Diagnostics));
        simpleResult.AlsoMatchQuality.Should().BeTrue();
        simpleResult.Recompile(engine).Should().Be(simple.Query);
        var simpleState = new WorkbenchState();
        simpleResult.ApplyTo(simpleState);
        simpleState.Global.AlsoMatchQuality.Should().BeTrue();
        engine.CompilePicks(
                simpleState.Global.Included, simpleState.Global.Excluded,
                simpleState.Global.MatchAll, null, simpleState.ExternalIncludes,
                alsoMatchQuality: simpleState.Global.AlsoMatchQuality)
            .Query.Should().Be(simple.Query);

        var advanced = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], ["Strength1"], false, "Ring",
            alsoMatchQuality: true);
        var advancedResult = rc.ReconstructWorkbench(advanced.Query);
        advancedResult.Ok.Should().BeTrue(string.Join("; ", advancedResult.Diagnostics));
        advancedResult.Slots.Should().ContainSingle()
            .Which.AlsoMatchQuality.Should().BeTrue();
        advancedResult.Recompile(engine).Should().Be(advanced.Query);
        var advancedState = new WorkbenchState();
        advancedResult.ApplyTo(advancedState);
        advancedState.Mode.Should().Be("advanced");
        advancedState.CriteriaFor("ring1").AlsoMatchQuality.Should().BeTrue();
        advancedState.Global.AlsoMatchQuality.Should().BeFalse();

        var paste = engine.Combine(
        [
            ("weapon", "Crossbow", (IEnumerable<WantedMod>)new[] { new WantedMod("IncreasedLife6") }, false, true),
            ("offhand", "TowerShield", (IEnumerable<WantedMod>)new[] { new WantedMod("Strength1") }, false, false),
        ], ["Dexterity1"], allowOverflow: true);
        var pasteResult = rc.ReconstructWorkbench(paste.Query);
        pasteResult.Ok.Should().BeTrue(string.Join("; ", pasteResult.Diagnostics));
        pasteResult.Slots.Single(s => s.SlotId == "weapon").AlsoMatchQuality.Should().BeTrue();
        pasteResult.Slots.Single(s => s.SlotId == "offhand").AlsoMatchQuality.Should().BeFalse();
        pasteResult.Recompile(engine).Should().Be(paste.Query);
        var pasteState = new WorkbenchState();
        pasteResult.ApplyTo(pasteState);
        pasteState.Global.AlsoMatchQuality.Should().BeFalse();
        pasteState.CriteriaFor("weapon").AlsoMatchQuality.Should().BeTrue();
        pasteState.CriteriaFor("offhand").AlsoMatchQuality.Should().BeFalse();
        pasteState.ActiveSlots().Should().HaveCount(2);
    }

    [Fact]
    public void Reconstruction_RoundTripsQualityOnlySlots()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);
        var slotQuery = engine.CompilePicks([], [], false, "Ring", alsoMatchQuality: true);
        var slotResult = rc.ReconstructWorkbench(slotQuery.Query);
        slotResult.Ok.Should().BeTrue(string.Join("; ", slotResult.Diagnostics));
        slotResult.Mode.Should().Be("advanced");
        slotResult.Slots.Should().ContainSingle().Which.AlsoMatchQuality.Should().BeTrue();
        slotResult.Recompile(engine).Should().Be(slotQuery.Query);
        var state = new WorkbenchState();
        slotResult.ApplyTo(state);
        state.CriteriaFor("ring1").AlsoMatchQuality.Should().BeTrue();
        state.ActiveVariants().Should().Contain(v => v.SlotId == "ring1");

        var paste = engine.Combine(
        [
            ("weapon", "Crossbow", (IEnumerable<WantedMod>)Array.Empty<WantedMod>(), false, true),
            ("offhand", "TowerShield", (IEnumerable<WantedMod>)Array.Empty<WantedMod>(), false, true),
        ], [], allowOverflow: true);
        var pasteResult = rc.ReconstructWorkbench(paste.Query);
        pasteResult.Ok.Should().BeTrue(string.Join("; ", pasteResult.Diagnostics));
        pasteResult.Slots.Should().OnlyContain(s => s.AlsoMatchQuality);
        pasteResult.Recompile(engine).Should().Be(paste.Query);

        var mixed = engine.Combine(
        [
            ("weapon", "Crossbow", (IEnumerable<WantedMod>)new[] { new WantedMod("IncreasedLife6") }, false, false),
            ("offhand", "TowerShield", (IEnumerable<WantedMod>)Array.Empty<WantedMod>(), false, true),
        ], [], allowOverflow: true);
        var mixedResult = rc.ReconstructWorkbench(mixed.Query);
        mixedResult.Ok.Should().BeTrue(string.Join("; ", mixedResult.Diagnostics));
        mixedResult.Slots.Single(s => s.SlotId == "weapon").AlsoMatchQuality.Should().BeFalse();
        mixedResult.Slots.Single(s => s.SlotId == "offhand").AlsoMatchQuality.Should().BeTrue();
        mixedResult.Recompile(engine).Should().Be(mixed.Query);
    }

    [Fact]
    public void Reconstruction_AcceptsQualityAliasAndRejectsPartialQuality()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);

        var alias = rc.ReconstructWorkbench("\"Quality:\"");
        alias.Ok.Should().BeTrue(string.Join("; ", alias.Diagnostics));
        alias.AlsoMatchQuality.Should().BeTrue();
        alias.Recompile(engine).Should().Be("\"lity:\"");

        var all = engine.CompilePicks(
            [new WantedMod("IncreasedLife6"), new WantedMod("Strength1")], [], true, null);
        var blocks = all.Query.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        blocks.Should().HaveCount(2);
        var partial = blocks[0].TrimEnd('"') + "|lity:\" " + blocks[1];
        var recovered = rc.ReconstructWorkbench(partial);
        recovered.Ok.Should().BeFalse("Quality must be applied to every positive block");

        var slotAll = engine.CompilePicks(
            [new WantedMod("IncreasedLife6"), new WantedMod("Strength1")], [], true, "Ring");
        var slotBlocks = slotAll.Query.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        slotBlocks.Should().HaveCount(3);
        var slotPartial = slotBlocks[0] + " " + slotBlocks[1].TrimEnd('"') + "|lity:\" " + slotBlocks[2];
        rc.ReconstructWorkbench(slotPartial).Ok.Should().BeFalse();

        var paste = engine.Combine(
        [
            ("weapon", "Crossbow", (IEnumerable<WantedMod>)new[]
            {
                new WantedMod("IncreasedLife6"), new WantedMod("Strength1"),
            }, true, true),
        ], [], allowOverflow: true);
        paste.Query.Should().Contain("|lity:");
        var first = paste.Query.IndexOf("|lity:", StringComparison.Ordinal);
        var partialPaste = paste.Query.Remove(first, "|lity:".Length);
        rc.ReconstructWorkbench(partialPaste).Ok.Should().BeFalse();
    }

    [Fact]
    public void Reconstruction_RoundTripsIncludedClassScopeWithQuality()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);
        var query = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null,
            classScope: new ClassScope { Included = ["Bow", "Crossbow"] },
            alsoMatchQuality: true);

        var recovered = rc.ReconstructWorkbench(query.Query);
        recovered.Ok.Should().BeTrue(string.Join("; ", recovered.Diagnostics));
        recovered.Mode.Should().Be("simple");
        recovered.AlsoMatchQuality.Should().BeTrue();
        recovered.ClassScope!.Included.Should().BeEquivalentTo(["Bow", "Crossbow"]);
        recovered.Recompile(engine).Should().Be(query.Query);

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        state.Global.AlsoMatchQuality.Should().BeTrue();
        state.Global.ClassScope.Included.Should().BeEquivalentTo(["Bow", "Crossbow"]);

        var singleClass = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null,
            classScope: new ClassScope { Included = ["Bow"] },
            alsoMatchQuality: true);
        var singleRecovered = rc.ReconstructWorkbench(singleClass.Query);
        singleRecovered.Ok.Should().BeTrue(string.Join("; ", singleRecovered.Diagnostics));
        singleRecovered.Mode.Should().Be("simple");
        singleRecovered.ClassScope!.Included.Should().Equal("Bow");
        singleRecovered.Recompile(engine).Should().Be(singleClass.Query);
    }

    [Fact]
    public void Reconstruction_RoundTripsExcludedOnlyClassScopeWithQuality()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);
        var query = engine.CompilePicks(
            [], [], false, null, classScope: new ClassScope { Excluded = ["Bow"] },
            alsoMatchQuality: true);

        var recovered = rc.ReconstructWorkbench(query.Query);
        recovered.Ok.Should().BeTrue(string.Join("; ", recovered.Diagnostics));
        recovered.AlsoMatchQuality.Should().BeTrue();
        recovered.ClassScope.Should().NotBeNull();
        recovered.ClassScope!.Included.Should().NotContain("Bow");
        recovered.Recompile(engine).Should().Be(query.Query);
    }

    [Fact]
    public void Poe1_QualityWorksInAllGearPerSlotAndReconstruction()
    {
        var engine = Poe1Engine();
        engine.GameId.Should().Be("poe1");

        var simple = engine.CompilePicks([], [], false, null, alsoMatchQuality: true);
        simple.Query.Should().Be("\"lity:\"");
        ItemMatcher.Match(simple.Query, ["Item Class: Body Armours", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(simple.Query, ["Item Class: Body Armours", "Rarity: Rare"], engine.Syntax)
            .Match.Should().BeFalse();

        var slot = engine.CompilePicks([], [], false, "Body Armour", alsoMatchQuality: true);
        slot.Query.Should().Contain("\"lity:\"");
        ItemMatcher.Match(slot.Query, ["Item Class: Body Armours", "Quality: +17%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(slot.Query, ["Item Class: Helmets", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeFalse();

        var mod = engine.PlayableMods().First(m =>
            m.Classes.Contains("Body Armour") && m.Source.Length == 0);
        var withPick = engine.CompilePicks(
            [new WantedMod(mod.Id)], [], false, "Body Armour", alsoMatchQuality: true);
        ItemMatcher.Match(withPick.Query, ["Item Class: Body Armours", "Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();

        var rc = new QueryReconstructionService(engine);
        var simpleRecovered = rc.ReconstructWorkbench(simple.Query);
        simpleRecovered.Ok.Should().BeTrue(string.Join("; ", simpleRecovered.Diagnostics));
        simpleRecovered.AlsoMatchQuality.Should().BeTrue();
        simpleRecovered.Recompile(engine).Should().Be(simple.Query);

        var slotRecovered = rc.ReconstructWorkbench(slot.Query);
        slotRecovered.Ok.Should().BeTrue(string.Join("; ", slotRecovered.Diagnostics));
        slotRecovered.Mode.Should().Be("advanced");
        slotRecovered.Slots.Should().ContainSingle()
            .Which.AlsoMatchQuality.Should().BeTrue();
        slotRecovered.Recompile(engine).Should().Be(slot.Query);
    }

    [Fact]
    public void QueryImportService_RecognizesQualityAsProperty()
    {
        var engine = new EngineService();
        var imported = new QueryImportService(engine).Import("\"lity:\"");
        imported.AlsoMatchQuality.Should().BeTrue();
        imported.Keywords.Should().BeEmpty();
        imported.Tokens.Should().ContainSingle().Which.Kind.Should().Be("property");

        var pick = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null, alsoMatchQuality: true);
        var withPick = new QueryImportService(engine).Import(pick.Query);
        withPick.AlsoMatchQuality.Should().BeTrue();
        withPick.Includes.Should().ContainSingle();
        withPick.Keywords.Should().BeEmpty();
    }

    [Fact]
    public void GuideImport_RecognizesQualityAsProperty()
    {
        var engine = new EngineService();
        var rc = new QueryReconstructionService(engine);
        var guide = new GuideImportService(engine, rc);

        var direct = guide.Import("Quality:");
        direct.Ok.Should().BeTrue(string.Join("; ", direct.Warnings));
        direct.Properties.Should().Be(1);
        direct.Branches.Should().ContainSingle()
            .Which.Kind.Should().Be(GuideBranchKind.Property);
        direct.Workbench!.AlsoMatchQuality.Should().BeTrue();
        direct.Workbench.Slots.Should().ContainSingle()
            .Which.AlsoMatchQuality.Should().BeTrue();
        direct.Workbench.Slots[0].Includes.Should().BeEmpty();
        direct.CompiledQuery.Should().Be("\"lity:\"");

        var mixed = guide.Import("maximum Life|lity:");
        mixed.Ok.Should().BeTrue(string.Join("; ", mixed.Warnings));
        mixed.Properties.Should().Be(1);
        mixed.Workbench!.AlsoMatchQuality.Should().BeTrue();
        mixed.Workbench.Slots[0].AlsoMatchQuality.Should().BeTrue();
        mixed.Workbench.Slots[0].Includes.Should().NotBeEmpty();
        mixed.CompiledQuery.Should().Contain("lity:");
        var state = new WorkbenchState();
        mixed.Workbench.ApplyTo(state);
        state.Global.AlsoMatchQuality.Should().BeTrue();
        state.Global.Included.Should().NotBeEmpty();
    }

    [Fact]
    public void OptimizedCompile_AndCombinedPaste_PreserveQuality()
    {
        var engine = new EngineService();
        var life = new WantedMod("IncreasedLife6");
        var strength = new WantedMod("Strength1");

        var slotOff = engine.CompilePicks([life], [], false, "Crossbow");
        var slotOn = engine.CompilePicksOptimized(
            [life], [], false, "Crossbow", alsoMatchQuality: true);
        slotOn.Result.Query.Should().StartWith("\": Cro\" ");
        slotOn.Result.Query.Should().Contain("|lity:");
        ItemMatcher.Match(slotOn.Result.Query,
            ["Item Class: Crossbows", "Quality: +20%"], engine.Syntax).Match.Should().BeTrue();
        ItemMatcher.Match(slotOn.Result.Query,
            ["Item Class: Crossbows", "Rarity: Rare"], engine.Syntax).Match.Should().BeFalse();

        // The optimizer cache key includes the Quality flag; toggling back
        // must not reuse the qualified query.
        var slotAgainOff = engine.CompilePicksOptimized([life], [], false, "Crossbow");
        slotAgainOff.Result.Query.Should().Be(slotOff.Query);
        slotAgainOff.Result.Query.Should().NotContain("lity:");

        var simple = engine.CompilePicksOptimized(
            [life], [], false, null, alsoMatchQuality: true);
        simple.Result.Query.Should().Contain("|lity:");
        ItemMatcher.Match(simple.Result.Query, ["Quality: +20%"], engine.Syntax)
            .Match.Should().BeTrue();
        ItemMatcher.Match(simple.Result.Query, ["Rarity: Rare"], engine.Syntax)
            .Match.Should().BeFalse();

        var slots = new (string Label, string ClassId, IReadOnlyList<WantedMod> Includes,
            bool MatchAll, bool AlsoMatchQuality)[]
        {
            ("weapon", "Crossbow", [life], false, true),
            ("offhand", "TowerShield", [strength], false, false),
        };
        var combineSlots = slots
            .Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes,
                s.MatchAll, s.AlsoMatchQuality))
            .ToList();
        var standard = engine.Combine(combineSlots, [], allowOverflow: true, optimize: false);
        var optimized = engine.Combine(combineSlots, [], allowOverflow: true, optimize: true);
        optimized.Query.Should().Contain("|lity:");
        optimized.Anchor.Should().NotContain("lity:");
        optimized.Length.Should().BeLessThanOrEqualTo(standard.Length);
        QueryShape.Validate(optimized.Query).Should().BeEmpty();
        optimized.Groups.Should().Contain(g => g.Token.Contains("|lity:"));
        optimized.Groups.Should().Contain(g => !g.Token.Contains("|lity:"));

        var modelState = new WorkbenchState();
        modelState.SetMode("advanced");
        modelState.SetSlotClass("weapon", "Crossbow");
        modelState.SetSlotClass("offhand", "TowerShield");
        modelState.AddInclude("weapon", life);
        modelState.AddInclude("offhand", strength);
        modelState.SetAlsoMatchQuality("weapon", true);
        var model = new SearchModel(engine, modelState);
        model.Update(null, optimized);
        model.QualityFor("weapon", 0).Blocks.Should().Be(1);
        model.QualityFor("offhand", 0).Blocks.Should().Be(0);
        model.QualityBlocks.Should().Be(1);
        model.QualityCost.Should().Be(6);

        var oracle = CrossSlotOracle.Build(engine, slots);
        oracle.Probes.Should().Contain(p =>
            p.Lines.Any(line => line.StartsWith("Quality:", StringComparison.Ordinal)));
        oracle.FirstMismatch(standard.Query, optimized.Query).Should().BeNull();

        var noQuality = engine.Combine(
            combineSlots.Select(s => (s.Item1, s.Item2, s.Item3, s.Item4, false)), [],
            allowOverflow: true, optimize: false);
        oracle.FirstMismatch(standard.Query, noQuality.Query).Should().NotBeNull(
            "a query that drops Quality must disagree on a quality probe");

        var recovered = new QueryReconstructionService(engine)
            .ReconstructWorkbench(optimized.Query);
        recovered.Ok.Should().BeTrue(string.Join("; ", recovered.Diagnostics));
        recovered.Slots.Any(s => s.AlsoMatchQuality).Should().BeTrue();
    }
}
