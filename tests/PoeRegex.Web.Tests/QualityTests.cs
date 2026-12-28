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

        var comboOff = engine.Combine(
            [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick])], []);
        var comboOn = engine.Combine(
            [("helmet", "Helmet", (IEnumerable<WantedMod>)[pick])], [],
            alsoMatchQuality: true);
        comboOn.Query.Should().Contain("|lity:");
        comboOn.Anchor.Should().Contain("|lity:");
        comboOn.Groups.Should().OnlyContain(g => g.Token.Contains("|lity:"));
        comboOn.Query.Length.Should().BeGreaterThan(comboOff.Query.Length);
        QueryShape.Validate(comboOn.Query).Should().BeEmpty();
    }

    [Fact]
    public void QualityOnly_EmitsStandaloneBlockInBothModes()
    {
        var engine = new EngineService();
        var query = engine.CompilePicks([], [], false, null, alsoMatchQuality: true).Query;
        query.Should().Be("\"lity:\"");
        query.Length.Should().Be(7);

        var paste = engine.Combine(
            Array.Empty<(string, string, IEnumerable<WantedMod>)>(), [],
            allowOverflow: true, alsoMatchQuality: true);
        paste.Query.Should().Be("\"lity:\"");
        paste.Anchor.Should().BeEmpty();
        paste.Groups.Should().BeEmpty();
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
    }

    [Fact]
    public void SearchModel_CountsQualityBlocksAndCostInSimpleAndPasteModes()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.ToggleGlobalClassScope("Bow");
        state.SetAlsoMatchQuality(true);
        var result = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
            state.ExternalIncludes, state.Global.ClassScope, true);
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
        state.SetAlsoMatchQuality(true);
        var result = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
            alsoMatchQuality: true);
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
    public void SearchModel_AdvancedTwoSlots_ReportsThreeQualityBlocksAndQualityOnly()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.SetSlotClass("offhand", "TowerShield");
        state.AddInclude("weapon", new WantedMod("IncreasedLife6"));
        state.AddInclude("offhand", new WantedMod("Strength1"));
        state.SetAlsoMatchQuality(true);
        var paste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll)),
            [], allowOverflow: true, alsoMatchQuality: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        paste.Groups.Should().HaveCount(2);
        model.QualityBlocks.Should().Be(3);
        model.QualityCost.Should().Be(18);
        model.QualitySummary.Should().Be("+6 chars × 3 blocks = +18");

        var only = new WorkbenchState();
        only.SetMode("advanced");
        only.SetAlsoMatchQuality(true);
        var onlyPaste = engine.Combine(
            Array.Empty<(string, string, IEnumerable<WantedMod>)>(), [],
            allowOverflow: true, alsoMatchQuality: true);
        var onlyModel = new SearchModel(engine, only);
        onlyModel.Update(null, onlyPaste);
        onlyModel.QualityOnly.Should().BeTrue();
        onlyModel.QualityBlocks.Should().Be(1);
        onlyModel.QualityCost.Should().Be(7);
        onlyModel.QualitySummary.Should().Be("7 chars (quality only)");
        onlyModel.Blocks.Should().ContainSingle().Which.Role.Should().Be("quality");
        onlyModel.Anchor.Should().BeNull();
    }

    [Fact]
    public void ModPicker_OffersGlobalQualityToggle()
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
        state.AlsoMatchQuality.Should().BeTrue();
        cut.Find("#also-match-quality").HasAttribute("checked").Should().BeTrue();

        cut.Find("#also-match-quality").Change(false);
        state.AlsoMatchQuality.Should().BeFalse();
    }

    [Fact]
    public void PickBreakdown_ShowsQualityCostNoteWarningAndRemove()
    {
        using var ctx = Context();
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.SetSlotClass("offhand", "TowerShield");
        state.AddInclude("weapon", new WantedMod("IncreasedLife6"));
        state.AddInclude("offhand", new WantedMod("Strength1"));
        state.SetAlsoMatchQuality(true);
        var paste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                    (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll)),
            [], allowOverflow: true, alsoMatchQuality: true);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var row = cut.Find("#quality-row");
        row.TextContent.Should().Contain("Quality (any)");
        row.TextContent.Should().Contain("Quality (any) · +6 chars × 3 blocks = +18");
        row.TextContent.Should().Contain("+6 chars × 3 blocks = +18");
        cut.Find(".bd-quality .bd-note").TextContent.Trim()
            .Should().Be("Exclusions still apply to quality items.");

        cut.Find("#quality-remove").Click();
        state.AlsoMatchQuality.Should().BeFalse();
    }

    [Fact]
    public void PickBreakdown_ShowsConciseSizeWarningNearAndOverLimit()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.SetAlsoMatchQuality(true);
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
    public void Home_QualityToggleUpdatesQueryAndShowsQualityRow()
    {
        using var ctx = HomeContext(out var engine, out var state);
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mod-search");

        cut.Find("#also-match-quality").Change(true);
        cut.WaitForAssertion(() =>
        {
            state.AlsoMatchQuality.Should().BeTrue();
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
        state.AlsoMatchQuality.Should().BeTrue();
        engine.CompilePicks(
                state.Global.Included, state.Global.Excluded,
                state.Global.MatchAll, null, state.ExternalIncludes,
                alsoMatchQuality: state.AlsoMatchQuality)
            .Query.Should().Be("\"lity:\"");
    }

    [Fact]
    public void Home_AdvancedUnfocused_StillShowsQualityToggle()
    {
        using var ctx = HomeContext(out _, out var state);
        state.SetMode("advanced");
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#also-match-quality");
        cut.Find("#item-properties").TextContent.Should().Contain("Also match Quality");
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
        simpleState.AlsoMatchQuality.Should().BeTrue();
        engine.CompilePicks(
                simpleState.Global.Included, simpleState.Global.Excluded,
                simpleState.Global.MatchAll, null, simpleState.ExternalIncludes,
                alsoMatchQuality: simpleState.AlsoMatchQuality)
            .Query.Should().Be(simple.Query);

        var advanced = engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], ["Strength1"], false, "Ring",
            alsoMatchQuality: true);
        var advancedResult = rc.ReconstructWorkbench(advanced.Query);
        advancedResult.Ok.Should().BeTrue(string.Join("; ", advancedResult.Diagnostics));
        advancedResult.AlsoMatchQuality.Should().BeTrue();
        advancedResult.Recompile(engine).Should().Be(advanced.Query);

        var paste = engine.Combine(
        [
            ("weapon", "Crossbow", new[] { new WantedMod("IncreasedLife6") }),
            ("offhand", "TowerShield", new[] { new WantedMod("Strength1") }),
        ], ["Dexterity1"], allowOverflow: true, alsoMatchQuality: true);
        var pasteResult = rc.ReconstructWorkbench(paste.Query);
        pasteResult.Ok.Should().BeTrue(string.Join("; ", pasteResult.Diagnostics));
        pasteResult.AlsoMatchQuality.Should().BeTrue();
        pasteResult.Recompile(engine).Should().Be(paste.Query);
        var pasteState = new WorkbenchState();
        pasteResult.ApplyTo(pasteState);
        pasteState.AlsoMatchQuality.Should().BeTrue();
        pasteState.ActiveSlots().Should().HaveCount(2);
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
        state.AlsoMatchQuality.Should().BeTrue();
        state.Global.ClassScope.Included.Should().BeEquivalentTo(["Bow", "Crossbow"]);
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
            .Which.Includes.Should().BeEmpty();
        direct.CompiledQuery.Should().Be("\"lity:\"");

        var mixed = guide.Import("maximum Life|lity:");
        mixed.Ok.Should().BeTrue(string.Join("; ", mixed.Warnings));
        mixed.Properties.Should().Be(1);
        mixed.Workbench!.AlsoMatchQuality.Should().BeTrue();
        mixed.Workbench.Slots[0].Includes.Should().NotBeEmpty();
        mixed.CompiledQuery.Should().Contain("lity:");
        var state = new WorkbenchState();
        mixed.Workbench.ApplyTo(state);
        state.AlsoMatchQuality.Should().BeTrue();
        state.Global.Included.Should().NotBeEmpty();
    }
}
