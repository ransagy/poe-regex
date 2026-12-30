using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;
using web.Components;
using web.Layout;
using web.Pages;
using web.Services;

namespace PoeRegex.Web.Tests;

public class WebComponentTests
{
    private static void AddGames(BunitContext ctx, EngineService engine, WorkbenchState state,
        PersistenceService persistence)
    {
        ctx.Services.AddSingleton(new GameSession(engine, state, persistence,
            new GameDataLoader(new HttpClient())));
    }

    private static BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var engine = new EngineService();
        var state = new WorkbenchState();
        var persistence = new PersistenceService(ctx.JSInterop.JSRuntime);
        ctx.Services.AddSingleton(engine);
        ctx.Services.AddSingleton(state);
        ctx.Services.AddSingleton(persistence);
        AddGames(ctx, engine, state, persistence);
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new UpdateState(ctx.JSInterop.JSRuntime));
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
        AddGames(ctx, engine, state, persistence);
        ctx.Services.AddSingleton(new IntroState(persistence));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new UpdateState(ctx.JSInterop.JSRuntime));
        return ctx;
    }

    private static (EngineService Engine, WorkbenchState State, SearchModel Model) Picked()
    {
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        state.AddInclude(null, new WantedMod("Strength1"));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);
        return (engine, state, model);
    }

    [Fact]
    public void ClassScopePicker_CyclesTriStateAndSummary()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        var cut = ctx.Render<ClassScopePicker>(p => p.Add(x => x.State, state));

        cut.Find("#class-scope-toggle").Click();
        cut.Find("#class-scope-Bow").Click();
        state.Global.ClassScope.IsIncluded("Bow").Should().BeTrue();
        cut.Find(".class-scope-summary").TextContent.Trim().Should().Be("1 picked");

        cut.Find("#class-scope-Bow").Click();
        state.Global.ClassScope.IsExcluded("Bow").Should().BeTrue();
        cut.Find(".class-scope-summary").TextContent.Trim().Should().Be("1 excluded");

        cut.Find("#class-scope-Bow").Click();
        state.Global.ClassScope.IsEmpty.Should().BeTrue();
        cut.Find(".class-scope-summary").TextContent.Trim().Should().Be("All");
    }

    [Fact]
    public void SlotClassMenu_GroupsSplitShieldClassesUnderArmour()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        List<ItemClassEntry> options =
        [
            new() { Id = "TowerShield", Name = "Tower Shields", BaseFingerprint = "Tower Sh" },
            new() { Id = "CrestShield", Name = "Crest Shields", BaseFingerprint = "Crest Sh" },
            new() { Id = "Targe", Name = "Targes", BaseFingerprint = "Targe" },
            new() { Id = "Traps", Name = "Traps", BaseFingerprint = "Traps" },
        ];

        var cut = ctx.Render<SlotClassMenu>(p => p
            .Add(x => x.State, state)
            .Add(x => x.SlotId, "offhand")
            .Add(x => x.Options, options));
        cut.Find("#slot-class-menu-toggle").Click();

        cut.FindAll(".class-scope-group").Select(e => e.TextContent.Trim())
            .Should().Contain(["Armour", "Weapons"]);
        cut.FindAll(".class-menu-add").Any(e => e.TextContent.Contains("Tower Shields"))
            .Should().BeTrue();
        cut.FindAll(".class-menu-add").Any(e => e.TextContent.Contains("Traps"))
            .Should().BeTrue();
    }

    [Fact]
    public void ClassScopePicker_SummaryCountsIncludesAndExcludes()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.ToggleGlobalClassScope("Bow");
        state.ToggleGlobalClassScope("Crossbow");
        state.ToggleGlobalClassScope("Crossbow");

        var cut = ctx.Render<ClassScopePicker>(p => p.Add(x => x.State, state));
        cut.Find(".class-scope-summary").TextContent.Trim().Should().Be("1 picked, 1 excluded");
    }

    [Fact]
    public void SearchModel_MapsSimplePicks()
    {
        var (engine, state, model) = Picked();
        model.PickBlock(null, state.Global.Included[0]).Should().Be(-1, "any-of picks share one block");

        state.SetMatchAll(null, true);
        model.Update(engine.CompilePicks(state.Global.Included, [], true, null), null);
        model.Query.Should().NotBeEmpty();
        model.Blocks.Should().Contain(b => b.Role == "inc");
        model.PickBlock(null, state.Global.Included[0]).Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void Home_AdvancedPicker_ShowsPickedModFromAnotherClass()
    {
        using var ctx = HomeContext(out var engine, out var state);

        var helmetFamilies = ModFamilies.Group(engine.ModsForClass("Helmet"))
            .Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var foreign = engine.ModsForClass("Body Armour")
            .First(m => m.Source.Length == 0 &&
                        !helmetFamilies.Contains(ModFamilies.KeyOf(m)));
        state.SetMode("advanced");
        state.SelectSlot("helmet");
        state.SetSlotClass("helmet", "Helmet");
        state.AddInclude("helmet", new WantedMod(foreign.Id));

        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mod-search");
        cut.Find("#mod-search").Input("zzzz-no-match");

        var family = ModFamilies.Group([foreign]).Single();
        var row = cut.Find($"#pick-inc-{family.Anchor.Id}").ParentElement!;
        row.ClassList.Should().Contain("picked");
    }

    [Fact]
    public void Home_Advanced_AddsWeaponClassVariant()
    {
        using var ctx = HomeContext(out _, out var state);
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mode-advanced");
        cut.Find("#mode-advanced").Click();
        cut.WaitForElement("#slot-weapon");
        cut.Find("#slot-weapon").Click();
        cut.WaitForElement("#slot-class-menu-toggle");
        cut.Find(".class-menu-btn").TextContent.Should().Contain("Select class");
        cut.Find(".col-empty").TextContent.Should().Contain("Choose a class");
        cut.FindAll("#mod-search").Should().BeEmpty();

        cut.Find("#slot-class-menu-toggle").Click();
        cut.Find("#slot-class-add-Bow").Click();

        state.VariantsFor("weapon").Should().HaveCount(1);
        cut.FindAll(".slot-variant").Should().BeEmpty();
        cut.FindAll("select.add-variant").Should().BeEmpty();
        cut.Find(".class-menu-btn").TextContent.Should().Contain("Bows (0)");

        cut.Find("#slot-class-add-Crossbow").Click();
        state.VariantsFor("weapon").Should().HaveCount(2);
        cut.Find(".class-menu-btn").TextContent.Should().Contain("Crossbows (0)");

        cut.Find("#slot-class-pick-0").Click();
        state.ActiveVariantIndex("weapon").Should().Be(0);
        cut.FindAll(".class-menu-pop").Should().BeEmpty("selecting a class closes the menu");

        cut.Find("#slot-class-menu-toggle").Click();
        cut.Find("#slot-class-remove-1").Click();
        state.VariantsFor("weapon").Should().HaveCount(1);
        cut.FindAll(".class-menu-pop").Should().NotBeEmpty("removing a class keeps the menu open");

        cut.Find("#slot-class-remove-0").Click();
        state.VariantsFor("weapon").Should().BeEmpty();
        cut.Find(".class-menu-btn").TextContent.Should().Contain("Select class");
        cut.Find(".class-menu-lead").TextContent.Should().Contain("No class selected");
        cut.FindAll(".class-menu-pop").Should().NotBeEmpty("removing the last class keeps the menu open");
        cut.FindAll("#mod-search").Should().BeEmpty();
    }

    [Fact]
    public void Home_ResetWorkbench_IsAVisibleButton()
    {
        using var ctx = HomeContext(out var engine, out var state);
        state.AddInclude(null, new WantedMod(engine.PlayableMods().First(m => m.Source.Length == 0).Id));

        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mod-search");

        var reset = cut.Find("#workbench-reset");
        reset.ClassList.Should().Contain("btn");
        reset.ClassList.Should().Contain("btn-danger", "reset is a destructive action");
        reset.TextContent.Trim().Should().Be("Reset workbench");

        reset.Click();
        state.Global.Included.Should().BeEmpty();
    }

    [Fact]
    public void Home_SimpleQueryIncludesCustomText()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var persistence = new PersistenceService(ctx.JSInterop.JSRuntime);
        var state = new WorkbenchState();
        var engine = new EngineService();
        ctx.Services.AddSingleton(engine);
        ctx.Services.AddSingleton(state);
        ctx.Services.AddSingleton(persistence);
        AddGames(ctx, engine, state, persistence);
        ctx.Services.AddSingleton(new IntroState(persistence));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new UpdateState(ctx.JSInterop.JSRuntime));

        var cut = ctx.Render<Home>();
        cut.WaitForElement("#slot-query-simple");

        state.SetExternalIncludes(["Item Class: (am|ri|be|Cross)"]);

        cut.WaitForAssertion(() =>
            cut.Find("#slot-query-simple").TextContent.Should()
                .Contain("Item Class: (am|ri|be|Cross)"));

        state.SetExternalIncludes([]);
        state.AddInclude(null, new WantedMod(RawText.Encode("Item Class: (am|ri|be|Bow)")));
        cut.WaitForAssertion(() =>
            cut.Find("#slot-query-simple").TextContent.Should()
                .Contain("Item Class: (am|ri|be|Bow)"));
    }

    [Fact]
    public void PickBreakdown_UsesUniqueNamePickIdsAndTogglesAllOf()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("ColdDamagePrefixOnWeapon4", ["Snowy"]));
        state.AddInclude(null, new WantedMod("ColdDamagePrefixOnWeapon4", ["Hailing"]));
        var model = new SearchModel(engine, state);
        model.Update(engine.CompilePicks(state.Global.Included, [], false, null), null);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var ids = cut.FindAll(".bd-row.inc").Select(e => e.Id).ToList();
        ids.Should().HaveCount(2);
        ids.Should().OnlyHaveUniqueItems();
        cut.Find(".bd-row.inc .bd-n").TextContent.Should().Contain("chars");
        cut.Find("#logic-all-global").Click();
        state.Global.MatchAll.Should().BeTrue();
    }

    [Fact]
    public void SearchBar_RendersQueryAndCopyControl()
    {
        using var ctx = Context();
        var (_, state, model) = Picked();
        var cut = ctx.Render<SearchBar>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var lifeFragment = ctx.Services.GetRequiredService<EngineService>()
            .CompilePicks([new WantedMod("IncreasedLife6")], [], false, null)
            .Query.Trim('"');
        cut.Find("#slot-query-simple").TextContent.Should().Contain(lifeFragment);
        cut.Find("#slot-copy-simple").Should().NotBeNull();
        cut.FindAll("#auto-copy").Should().BeEmpty(); // moved into the header Options popover
    }

    [Fact]
    public async Task QueryImportPanel_ParsesAndAppliesASimpleString()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var compiled = engine.CompilePicks([new WantedMod("IncreasedLife6")], [], false, null);
        var closed = false;

        var cut = ctx.Render<QueryImportPanel>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Open, true)
            .Add(x => x.OnClose, () => closed = true));

        cut.Find("#query-import-text").Input(compiled.Query);
        await cut.Find("#query-import-parse").ClickAsync(new MouseEventArgs());
        cut.WaitForElement("#query-import-apply:not([disabled])");
        await cut.Find("#query-import-apply").ClickAsync(new MouseEventArgs());

        closed.Should().BeTrue();
        state.Mode.Should().Be("simple");
        state.Global.Included.Should().ContainSingle();
        engine.CompilePicks(state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null)
            .Query.Should().Be(compiled.Query);
    }

    [Fact]
    public async Task QueryImportPanel_AppliesAMultiClassPaste()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var combined = engine.Combine(
        [
            ("weapon", "Crossbow", new[] { ClassFamilyPick(engine, "Crossbow") }),
            ("offhand", "TowerShield", new[] { ClassFamilyPick(engine, "TowerShield") }),
        ], []);
        var closed = false;

        var cut = ctx.Render<QueryImportPanel>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Open, true)
            .Add(x => x.OnClose, () => closed = true));

        cut.Find("#query-import-text").Input(combined.Query);
        await cut.Find("#query-import-parse").ClickAsync(new MouseEventArgs());
        cut.WaitForElement("#query-import-apply:not([disabled])");
        await cut.Find("#query-import-apply").ClickAsync(new MouseEventArgs());

        closed.Should().BeTrue();
        state.Mode.Should().Be("advanced");
        state.ActiveSlots().Should().HaveCount(2);
        var recompiled = engine.Combine(
            state.ActiveSlots().Select(s => (s, state.CriteriaFor(s).ClassId,
                (IEnumerable<WantedMod>)state.CriteriaFor(s).Included,
                state.CriteriaFor(s).MatchAll)),
            state.Global.Excluded, allowOverflow: true).Query;
        recompiled.Should().Be(combined.Query);
    }

    [Fact]
    public async Task QueryImportPanel_PreviewsExactlyTheAppliedPicks()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var query = TestQueries.MixedSuffixAndFragments(engine);

        var cut = ctx.Render<QueryImportPanel>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Open, true)
            .Add(x => x.OnClose, () => { }));

        cut.Find("#query-import-text").Input(query);
        await cut.Find("#query-import-parse").ClickAsync(new MouseEventArgs());
        cut.WaitForElement("#query-import-preview");

        // The preview is read-only and uses the real Your-picks rows.
        state.Global.Included.Should().BeEmpty("nothing is applied until Apply");
        var preview = cut.Find("#query-import-preview");
        preview.TextContent.Should().Contain("\"Flaming\" or better");
        preview.TextContent.Should().Contain("Adds 20–24 to 32–37");
        preview.TextContent.Should().Contain("27–34 to 41–52 Fire Damage");
        preview.TextContent.Should().NotContain("name:");
        cut.FindAll("#query-import-preview .bd-row.inc").Count.Should().Be(5);
        cut.FindAll("#query-import-preview .bd-x").Should().BeEmpty();
        cut.FindAll("#query-import-preview .bd-min").Should().BeEmpty();
        cut.FindAll("#query-import-preview .bd-clear").Should().BeEmpty();

        await cut.Find("#query-import-apply").ClickAsync(new MouseEventArgs());

        state.Global.Included.Should().HaveCount(5);
        var applied = engine.CompilePicks(
            state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null).Query;
        QueryEquivalence.Equivalent(applied, query, engine.Syntax)
            .Should().BeTrue($"expected '{query}', got '{applied}'");
    }

    [Fact]
    public async Task QueryImportPanel_ShowsFamilyTextForCrossClassFamilyAnchor()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        const string familyKey = "GlobalIncreaseMeleeSkillGemLevel";
        var family = ModFamilies.Group(engine.PlayableMods())
            .Single(f => f.Key == familyKey);
        var combined = engine.Combine(
        [
            ("gloves", "Gloves", new[] { family.Pick() }),
            ("weapon", "One Hand Mace", new[] { family.Pick() }),
        ], []);

        var cut = ctx.Render<QueryImportPanel>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Open, true)
            .Add(x => x.OnClose, () => { }));

        cut.Find("#query-import-text").Input(combined.Query);
        await cut.Find("#query-import-parse").ClickAsync(new MouseEventArgs());
        cut.WaitForElement("#query-import-preview");

        var preview = cut.Find("#query-import-preview").TextContent;
        preview.Should().Contain("+ to Level of all Melee Skills");
        preview.Should().NotContain("GlobalMeleeSkillGemLevel1");
    }

    private static WantedMod ClassFamilyPick(EngineService engine, string classId)
    {
        var family = ModFamilies.Group(engine.ModsForClasses([classId]))
            .First(f => f.Tiers.Count >= 2 && f.DisplayLines.Count > 0);
        return family.Pick();
    }

    [Fact]
    public void IntroPanel_ExplainsExactAndShortStrings()
    {
        using var ctx = Context();
        var dismissed = false;
        var cut = ctx.Render<IntroPanel>(p => p
            .Add(x => x.OnDismiss, () => dismissed = true));

        cut.Find(".intro-title").TextContent.Should().Be("What is this?");
        cut.FindAll(".intro-goals li").Should().HaveCount(2);
        cut.Find("#intro-dismiss").Click();
        dismissed.Should().BeTrue();
    }

    [Fact]
    public void IntroPanel_IdSuffixKeepsRenderedCopiesUnique()
    {
        using var ctx = Context();
        var cut = ctx.Render<IntroPanel>(p => p.Add(x => x.IdSuffix, "-top"));

        cut.Find("#intro-card-top").Should().NotBeNull();
        cut.Find("#intro-dismiss-top").Should().NotBeNull();
        cut.FindAll("#intro-card").Should().BeEmpty();
        cut.FindAll("#intro-dismiss").Should().BeEmpty();
    }

    [Fact]
    public void MainLayout_OffersEveryThemeAndPersistsTheChoice()
    {
        using var ctx = Context();
        var prefs = new PreferencesState(ctx.JSInterop.JSRuntime);
        ctx.Services.AddSingleton(prefs);
        ctx.Services.AddSingleton(new IntroState(new PersistenceService(ctx.JSInterop.JSRuntime)));
        var cut = ctx.Render<MainLayout>(p => p
            .Add(x => x.Body, b => b.AddMarkupContent(0, "<p>body</p>")));

        cut.Find(".shell-sub").TextContent.Trim()
            .Should().Be("Highlight Items - Create your exact search");
        cut.Find(".shell-bar .shell-game #game-poe2").Should().NotBeNull();
        cut.FindAll(".game-rail").Should().BeEmpty("the game switch lives in the top bar");
        cut.Find("#game-poe2 .game-full").TextContent.Trim()
            .Should().Be("Path of Exile 2");
        cut.Find("#game-poe1 .game-full").TextContent.Trim()
            .Should().Be("Path of Exile");

        cut.Find("#options-open").Click();

        var options = cut.FindAll("#theme-select option");
        options.Select(o => o.GetAttribute("value"))
            .Should().ContainInOrder("forge", "bench-amber", "system");
        cut.Find("#scale-select").Should().NotBeNull();

        cut.Find("#theme-select").Change("system");

        var set = ctx.JSInterop.Invocations.Last(i => i.Identifier == "poeRegexTheme.set");
        set.Arguments.Should().ContainSingle().Which.Should().Be("system");

        cut.Find("#auto-copy-on").Click();
        prefs.AutoCopy.Should().BeTrue();

        cut.Find(".options-wrap").KeyDown("Escape");
        cut.WaitForAssertion(() => cut.FindAll("#options-pop").Should().BeEmpty());
    }

    [Fact]
    public void GameLoadingOverlay_ShowsTheLoadingGame()
    {
        using var ctx = Context();
        var cut = ctx.Render<GameLoadingOverlay>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.Game, "poe1"));

        cut.Find(".game-load-overlay").Should().NotBeNull();
        cut.Find(".game-load-title").TextContent.Should().Contain("Path of Exile");
        cut.Find(".game-load-note").TextContent.Should().Contain("catalog");
        cut.Find(".game-load-note").TextContent.Should().Contain("cached copy");
    }

    [Fact]
    public void Home_SimpleClassScopeLivesInTheSearchRow()
    {
        using var ctx = HomeContext(out _, out _);
        var cut = ctx.Render<Home>();
        cut.WaitForElement("#mod-search");

        cut.Find(".search-unit #class-scope-toggle").Should().NotBeNull();
        cut.Find(".class-scope").ParentElement!.ClassList.Should().Contain("search-unit");
    }

    [Fact]
    public void PaperDoll_ShowsClassCountInsteadOfActiveClassName()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", new WantedMod("IncreasedLife6"));
        state.AddSlotVariant("weapon", "Bow");
        state.AddInclude("weapon", new WantedMod("Strength1"));

        var cut = ctx.Render<PaperDoll>(p => p.Add(x => x.State, state));

        var slot = cut.Find("#slot-weapon").ParentElement!;
        slot.QuerySelector(".gear-count")!.TextContent.Trim().Should().Be("2");
        slot.QuerySelector(".gear-class-count")!.TextContent.Trim().Should().Be("2 classes");
        slot.QuerySelector(".gear-class").Should().BeNull();
        slot.QuerySelector(".gear-classes").Should().BeNull();
    }

    [Fact]
    public void PickBreakdown_ShowsEveryWeaponVariantAndEditsTheRightOne()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", new WantedMod("LocalIncreasedPhysicalDamagePercent1"));
        state.AddSlotVariant("weapon", "Bow");
        state.AddInclude("weapon", new WantedMod("LocalIncreasedAttackSpeed1"));
        state.SetActiveVariant("weapon", 0);

        var paste = engine.Combine(
            state.ActiveVariants().Select(v =>
                ($"{v.SlotId} ({v.Criteria.ClassId})", v.Criteria.ClassId,
                 (IEnumerable<WantedMod>)v.Criteria.Included, v.Criteria.MatchAll)),
            []);
        var model = new SearchModel(engine, state);
        model.Update(null, paste);

        var cut = ctx.Render<PickBreakdown>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.State, state));

        var names = cut.FindAll(".bd-name").Select(x => x.TextContent.Trim()).ToList();
        names.Should().Contain("Weapon · Crossbows");
        names.Should().Contain("Weapon · Bows");

        var bowsHeader = cut.FindAll("button.bd-slot")
            .First(b => b.TextContent.Contains("Bows", StringComparison.Ordinal));
        bowsHeader.Click();
        state.ActiveVariantIndex("weapon").Should().Be(1);
        state.SetActiveVariant("weapon", 0);

        var removeBow = cut.FindAll("button")
            .First(b => b.Id?.StartsWith("chip-remove-inc-weapon-1", StringComparison.Ordinal) == true);
        removeBow.Click();

        state.VariantsFor("weapon")[0].Included.Should().ContainSingle();
        state.VariantsFor("weapon")[1].Included.Should().BeEmpty();
    }

    [Fact]
    public void PaperDoll_HasNoPerSlotClearButtons()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.AddInclude("helmet", new WantedMod("IncreasedLife6"));
        var cut = ctx.Render<PaperDoll>(p => p.Add(x => x.State, state));

        cut.FindAll(".slot-clear").Should().BeEmpty("clearing lives in Your picks");
        cut.Find("#slot-helmet").Should().NotBeNull();
    }

    [Fact]
    public void ModPicker_HintsAtCommonPicksAndCanShowAll()
    {
        using var ctx = Context();
        var engine = ctx.Services.GetRequiredService<EngineService>();
        var state = new WorkbenchState();
        var cut = ctx.Render<ModPicker>(p => p
            .Add(x => x.State, state)
            .Add(x => x.Mods, engine.PlayableMods()));

        cut.Find("#mod-search").GetAttribute("placeholder").Should().Be("Search mods…");
        cut.Find("#mod-show-all").TextContent.Should().Contain("Show all");
        cut.Find("#mod-show-all").Click();
        cut.WaitForAssertion(() => cut.Find("#mod-show-all").TextContent.Should().Contain("Show common only"));
    }

    [Fact]
    public void SavedPicksMenu_OpensAccessibleDialogAndSaves()
    {
        using var ctx = Context();
        var state = new WorkbenchState();
        state.AddInclude(null, new WantedMod("IncreasedLife6"));
        var cut = ctx.Render<SavedPicksMenu>(p => p.Add(x => x.State, state));

        cut.Find("#saved-picks-open").Click();
        cut.WaitForAssertion(() => cut.Find(".saved-picks-pop"));
        var dialog = cut.Find(".saved-picks-pop");
        dialog.GetAttribute("role").Should().Be("dialog");
        dialog.GetAttribute("aria-modal").Should().Be("true");
        cut.Find("#saved-pick-name").GetAttribute("maxlength").Should().Be("100");
        cut.Find("#share-link").HasAttribute("disabled").Should().BeFalse();

        cut.Find("#saved-pick-name").Input("Round trip");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".saved-pick-name").Any(e => e.TextContent == "Round trip"));
    }
    [Fact]
    public void Home_RestoreConflict_KeepsPicksWarnsAndSavesBackup()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var engine = new EngineService();
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SelectSlot("gloves");
        state.SetSlotClass("gloves", "Gloves");
        var family = ModFamilies.Group(engine.ModsForClass("Gloves"))
            .First(f => f.Key == "PhysicalDamage");
        state.AddInclude("gloves", engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Polished"), false, "Gloves")!);
        state.AddInclude("gloves", engine.BestTierPick(
            family, family.Tiers.Single(t => t.Name == "Burnished"), false, "Gloves")!);
        state.SetMatchAll("gloves", true);
        var savedJson = System.Text.Json.JsonSerializer.Serialize(
            WorkbenchSnapshot.Capture(state, "poe2"),
            WebJsonContext.Default.WorkbenchSnapshot);
        ctx.JSInterop.Setup<string?>("localStorage.getItem", "poe-regex.workbench.v2.poe2")
            .SetResult(savedJson);
        ctx.JSInterop.Setup<string?>("localStorage.getItem", "poe-regex.game.v1")
            .SetResult("poe2");
        ctx.JSInterop.Setup<string?>("localStorage.getItem", "poe-regex.intro.v1")
            .SetResult("1");
        var persistence = new PersistenceService(ctx.JSInterop.JSRuntime);
        ctx.Services.AddSingleton(engine);
        ctx.Services.AddSingleton(state);
        ctx.Services.AddSingleton(persistence);
        AddGames(ctx, engine, state, persistence);
        ctx.Services.AddSingleton(new IntroState(persistence));
        ctx.Services.AddSingleton(new PreferencesState(ctx.JSInterop.JSRuntime));
        ctx.Services.AddSingleton(new UpdateState(ctx.JSInterop.JSRuntime));

        var cut = ctx.Render<Home>();
        cut.WaitForElement("#restore-issues");

        var warning = cut.Find("#restore-issues");
        warning.TextContent.Should().Contain("nothing was removed");
        warning.TextContent.Should().Contain("All of cannot combine");
        state.CriteriaFor("gloves").Included.Should().HaveCount(2,
            "conflicting picks are preserved for review");
        state.CriteriaFor("gloves").MatchAll.Should().BeTrue();

        ctx.JSInterop.Invocations.Should().Contain(invocation =>
            invocation.Identifier == "localStorage.setItem" &&
            invocation.Arguments.Count == 2 &&
            string.Equals(invocation.Arguments[0] as string,
                "poe-regex.saved-picks.v2.poe2", StringComparison.Ordinal),
            "the original snapshot is backed up before any repair");

        cut.Find("#restore-save-backup").Click();
        cut.WaitForAssertion(() =>
            cut.Find("#notice-dismiss").ParentElement!.TextContent.Should().Contain("backup"));
    }

}
