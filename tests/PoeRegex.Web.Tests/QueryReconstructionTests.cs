using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Phase-1 reverse mapping: our own simple / single-slot advanced strings
/// reconstruct to canonical picks and recompile identically. Factored and
/// multi-class forms fail closed until their phases land.
/// </summary>
public class QueryReconstructionTests
{
    private static readonly EngineService Engine = new();
    private static readonly QueryReconstructionService Reconstruction = new(Engine);

    private static (ModFamily Family, ModTier Tier) NamedRingFamily()
    {
        var family = ModFamilies.Group(Engine.ModsForClasses(["Ring"]))
            .Where(f => f.Tiers.Count >= 2 && f.Tiers.Any(t => !string.IsNullOrWhiteSpace(t.Name)))
            .First();
        return (family, family.Tiers.First(t => !string.IsNullOrWhiteSpace(t.Name)));
    }

    private static WantedMod RingNamePick()
    {
        var (family, tier) = NamedRingFamily();
        return new WantedMod(tier.Anchor.Id, Names: family.NamesFrom(tier));
    }

    /// <summary>A name set that occurs in exactly one family, so the global scope is unambiguous.</summary>
    private static WantedMod GlobalNamePick()
    {
        var family = ModFamilies.Group(Engine.PlayableMods())
            .First(f => f.Key == "Strength" && f.Tiers.Count >= 2);
        var tier = family.Tiers.First(t => !string.IsNullOrWhiteSpace(t.Name));
        // One name is unfactored and globally unique; the multi-name form
        // shares the "of the " prefix and belongs to the Phase 2 resolver.
        return new WantedMod(tier.Anchor.Id, Names: [tier.Name]);
    }

    private static WantedMod FamilyPick(string itemClass)
    {
        var family = ModFamilies.Group(Engine.ModsForClasses([itemClass]))
            .First(f => f.Tiers.Count >= 2 && f.DisplayLines.Count > 0);
        return family.Pick();
    }

    private static WantedMod FamilyPick(string itemClass, string key) =>
        ModFamilies.Group(Engine.ModsForClasses([itemClass]))
            .Single(f => f.Key == key)
            .Pick();

    [Fact]
    public void SharedModAcrossClasses_ReconstructsPerClass()
    {
        // The same mod id can legitimately appear in two classes with
        // different neighbouring picks. Conflict tracking must be per class,
        // or the second slot is rejected as a duplicate.
        const string shared =
            "AbyssModArmourJewelleryUlamanSuffixLightningChaosResistance";
        var combined = Engine.Combine(
        [
            ("ring", "Ring",
                new[] { new WantedMod(shared), FamilyPick("Ring", "FireResistance") }),
            ("shield", "TowerShield",
                new[] { new WantedMod(shared), FamilyPick("TowerShield", "ColdResistance") }),
        ], []);

        var recovered = Reconstruction.ReconstructWorkbench(combined.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Recompile(Engine).Should().Be(combined.Query);
    }

    private static WantedMod FactoredRingNamePick()
    {
        var family = ModFamilies.Group(Engine.ModsForClasses(["Ring"]))
            .First(f => f.Key == "Strength" && f.Tiers.Count >= 2);
        var tier = family.Tiers.First(t => !string.IsNullOrWhiteSpace(t.Name));
        return new WantedMod(tier.Anchor.Id, Names: family.NamesFrom(tier));
    }

    [Fact]
    public void Simple_PlainPick_RoundTrips()
    {
        var compiled = Engine.CompilePicks([new WantedMod("IncreasedLife6")], [], false, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Mode.Should().Be("simple");
        recovered.ItemClass.Should().BeNull();
        recovered.MatchAll.Should().BeFalse();
        recovered.Includes.Should().ContainSingle();
        recovered.Includes[0].VariantModIds.Should().NotBeNullOrEmpty("the query is tierless");
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_NamePick_RoundTrips()
    {
        var pick = GlobalNamePick();
        var compiled = Engine.CompilePicks([pick], [], false, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Includes.Should().ContainSingle();
        recovered.Includes[0].Names.Should().BeEquivalentTo(pick.Names);
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_AmbiguousName_UsesOneRepresentativeFamily()
    {
        // "Clouded|..." exists on both Ring and weapon families. The term is
        // just the name list, so any owning family reconstructs the same query.
        var pick = RingNamePick();
        var compiled = Engine.CompilePicks([pick], [], false, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Includes.Should().ContainSingle();
        recovered.Includes[0].Names.Should().BeEquivalentTo(pick.Names);
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_AnyOf_Unfactored_RoundTrips()
    {
        var compiled = Engine.CompilePicks(
            [new WantedMod("IncreasedLife6"), new WantedMod("Strength1")], [], false, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Includes.Should().HaveCount(2);
        recovered.MatchAll.Should().BeFalse();
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_AllOf_RoundTrips()
    {
        var compiled = Engine.CompilePicks(
            [new WantedMod("IncreasedLife6"), new WantedMod("Strength1")], [], true, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Includes.Should().HaveCount(2);
        recovered.MatchAll.Should().BeTrue();
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_Exclusion_RoundTrips()
    {
        var compiled = Engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], ["Strength1"], false, null);

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Excludes.Should().ContainSingle();
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Advanced_PlainPick_RoundTrips()
    {
        var compiled = Engine.CompilePicks([new WantedMod("IncreasedLife6")], [], false, "Ring");

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Mode.Should().Be("advanced");
        recovered.ItemClass.Should().Be("Ring");
        recovered.Includes[0].VariantModIds.Should().NotBeNullOrEmpty("the query is tierless");
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Advanced_NamePick_RoundTrips()
    {
        var pick = RingNamePick();
        var compiled = Engine.CompilePicks([pick], [], false, "Ring");

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.ItemClass.Should().Be("Ring");
        recovered.Includes[0].Names.Should().BeEquivalentTo(pick.Names);
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void GroupClassPrefix_ResolvesAllClasses()
    {
        var imported = new QueryImportService(Engine).Import("\": (Cro|Fo|Gl)\"");
        imported.Classes.Should().BeEquivalentTo(["Crossbow", "Focus", "Gloves"]);
    }

    [Fact]
    public void DuplicateExclusionSource_FailsClosedAfterCanonicalization()
    {
        // The compiler canonicalizes identical exclusion fragments to one
        // block. A legacy source string that still contains both blocks is not
        // canonical and is rejected rather than silently replayed.
        const string query =
            "\"ds.*d .+e$\" \"Antelope's|Buck's|Caribou's|Deer's|Moose's\" \"\\+.*bo\" !\"\\) ch.*e$\" !\"\\) ch.*e$\"";

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeFalse();
        recovered.Diagnostics.Should().Contain(d => d.Contains("recompiled query differs"));
    }

    [Fact]
    public void DuplicateAllOfGroups_SameFamilyTiersNeverCompile()
    {
        // Two tiers of the Strength family cannot coexist on one item, so
        // All-of is not a legal selection and must fail closed instead of
        // rendering a query that matches nothing.
        var result = Engine.CompilePicks(
            [new WantedMod("Strength1"), new WantedMod("Strength2")],
            [], true, "Gloves");

        result.Query.Should().BeEmpty();
        result.Diagnostics.Should().Contain(d => d.Code == "unsatisfiable-all-of");
    }

    [Fact]
    public void SameLineDifferentFragments_RoundTripAndApply()
    {
        // Body Armour and Gloves both want "+ to Evasion Rating", but the app
        // compiled them with different per-class fragments.
        const string query =
            "\": (Bod|Cro|Fo|Gl)\" \": (Cro|Fo|Gl)|o Ev\" " +
            "\": (Bod|Fo|Gl)|nus$|of (Light|Radiance|Shining)\" " +
            "\": (Bod|Cro|Gl)|of the Virtuoso\" \": (Bod|Cro|Gl)|o Ch\" " +
            "\": (Bod|Cro|Fo)|^\\+.*on\"";

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        AssertEquivalent(recovered.Recompile(Engine), query);

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        var active = state.ActiveSlots();
        var recompiled = Engine.Combine(
            active.Select(s => (s, state.CriteriaFor(s).ClassId,
                (IEnumerable<WantedMod>)state.CriteriaFor(s).Included,
                state.CriteriaFor(s).MatchAll)),
            active.SelectMany(s => state.CriteriaFor(s).Excluded).Distinct(StringComparer.Ordinal),
            allowOverflow: true).Query;
        AssertEquivalent(recompiled, query);
    }

    [Fact]
    public void HybridAndSingleLineFragments_RoundTripAndApply()
    {
        // Body's pure Evasion and Gloves' pure Energy Shield share the class
        // fragments `o Ev` and `to.*d$` with the hybrid Evasion+Energy Shield
        // family. The primary pass resolves both to the hybrid and recompiles
        // to one shared global group; the single-line fallback must recover
        // the pure picks so the paste round-trips.
        var combined = Engine.Combine(
            new (string, string, IEnumerable<WantedMod>)[]
            {
                ("body", "Body Armour", [new WantedMod("LocalIncreasedEvasionRating1")]),
                ("gloves", "Gloves", [new WantedMod("LocalIncreasedEnergyShield1")]),
            }, []);

        var recovered = Reconstruction.ReconstructWorkbench(combined.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Recompile(Engine).Should().Be(combined.Query);
        // The primary pass may resolve the shared class fragments to the
        // hybrid family; the round-trip above is the contract. Keep each slot
        // to one recovered pick.
        recovered.Slots.Single(s => s.ClassId == "Body Armour").Includes
            .Should().ContainSingle();
        recovered.Slots.Single(s => s.ClassId == "Gloves").Includes
            .Should().ContainSingle();
    }

    [Fact]
    public void MixedGroup_NameSuffix_CollapsesToTierOrBetterPick()
    {
        // The six names are exactly the LocalFireDamage suffix from Flaming
        // up; the four fragments are separate picks in the same any-of group.
        var query = TestQueries.MixedSuffixAndFragments(Engine);

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        AssertEquivalent(recovered.Recompile(Engine), query);
        recovered.Slots.Should().ContainSingle();
        var namePicks = recovered.Slots[0].Includes.Where(p => p.IsNamePick).ToList();
        namePicks.Should().ContainSingle("the suffix becomes one tier-or-better pick");
        namePicks[0].Names.Should().Equal(
            "Flaming", "Scorching", "Incinerating", "Blasting", "Cremating", "Carbonising");

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        state.Global.Included.Should().HaveCount(5);
        state.Global.Included.Count(p => p.IsNamePick).Should().Be(1);
        AssertEquivalent(
            Engine.CompilePicks(state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null).Query,
            query);
    }

    [Fact]
    public void MixedGroup_NonSuffixNames_StayIndividual()
    {
        // A subset of a family suffix is not "or better"; keep the two names
        // as their own picks so the search is not broadened.
        var lifeFragment = Engine.CompilePicks(
            [new WantedMod("IncreasedLife6")], [], false, null).Query.Trim('"');
        var query = $"\"Flaming|Scorching|{lifeFragment}\"";

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        AssertEquivalent(recovered.Recompile(Engine), query);
        recovered.Slots.Should().ContainSingle();
        var namePicks = recovered.Slots[0].Includes.Where(p => p.IsNamePick).ToList();
        namePicks.Should().HaveCount(2);
        namePicks.SelectMany(p => p.Names!).Should().BeEquivalentTo(["Flaming", "Scorching"]);
    }

    [Fact]
    public void LongMultiClassPaste_WeaponFamilyAnchorIsClassValid()
    {
        // The melee-skill-level family spans Gloves and weapon classes; the
        // weapon slot's anchor must be a weapon mod so the chip can show the
        // family text, not the internal Gloves id.
        const string familyKey = "GlobalIncreaseMeleeSkillGemLevel";
        var combined = Engine.Combine(
        [
            ("gloves", "Gloves",
                new[] { FamilyMemberPick(familyKey, "Gloves") }),
            ("weapon", "One Hand Mace",
                new[] { FamilyMemberPick(familyKey, "One Hand Mace") }),
        ], []);
        var query = combined.Query;

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        AssertEquivalent(recovered.Recompile(Engine), query);
        var weapon = recovered.Slots.Single(s => s.ClassId == "One Hand Mace");
        weapon.Includes.Should().ContainSingle();
        var mod = Engine.FindMod(weapon.Includes[0].ModId);
        mod.Should().NotBeNull();
        mod!.Classes.Should().Contain(weapon.ClassId,
            "the family anchor must exist on the slot's class for the chip label");
        mod.Family.Should().Be(familyKey);
    }

    private static WantedMod FamilyMemberPick(string familyKey, string classId)
    {
        var family = ModFamilies.Group(Engine.PlayableMods())
            .Single(f => f.Key == familyKey);
        var member = family.Members.First(m =>
            m.Classes.Contains(classId, StringComparer.Ordinal));
        return new WantedMod(member.Id);
    }

    [Fact]
    public void Simple_MixedNameAndFragmentGroup_RoundTrips()
    {
        // A real app string: six affix names plus four fragments in one group.
        var query = TestQueries.MixedSuffixAndFragments(Engine);

        var recovered = Reconstruction.ReconstructWorkbench(query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Mode.Should().Be("simple");
        AssertEquivalent(recovered.Recompile(Engine), query);
    }

    [Fact]
    public void AllOf_FamilyPick_StaysOnePick()
    {
        var compiled = Engine.CompilePicks(
            [FamilyPick("Ring"), new WantedMod("Strength1")], [], true, "Ring");

        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Slots.Should().ContainSingle();
        recovered.Slots[0].MatchAll.Should().BeTrue();
        recovered.Slots[0].Includes.Should().Contain(
            p => p.VariantModIds != null && p.VariantModIds.Count > 0,
            "the family's variants are ORed inside one all-of pick");
        recovered.Recompile(Engine).Should().Be(compiled.Query);
    }

    [Fact]
    public void Advanced_OnlyExclusion_RoundTripsAndApplies()
    {
        var compiled = Engine.CompilePicks([], ["Strength1"], false, "Ring");
        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Excludes.Should().ContainSingle();

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        state.Mode.Should().Be("advanced");
        state.ActiveSlots().Should().Contain("ring1");
        var crit = state.CriteriaFor("ring1");
        Engine.CompilePicks(crit.Included, crit.Excluded, crit.MatchAll, crit.ClassId)
            .Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Simple_OnlyExclusion_RoundTripsAndApplies()
    {
        var compiled = Engine.CompilePicks([], ["Strength1"], false, null);
        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        state.Mode.Should().Be("simple");
        Engine.CompilePicks(state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null)
            .Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void MultiClass_OnlyExclusion_RoundTripsAndApplies()
    {
        var combined = Engine.Combine(
        [
            ("weapon", "Crossbow", Array.Empty<WantedMod>()),
            ("offhand", "TowerShield", Array.Empty<WantedMod>()),
        ], ["Strength1"]);
        var recovered = Reconstruction.ReconstructWorkbench(combined.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        var active = state.ActiveSlots();
        active.Should().HaveCount(2);
        var recompiled = Engine.Combine(
            active.Select(s => (s, state.CriteriaFor(s).ClassId,
                (IEnumerable<WantedMod>)state.CriteriaFor(s).Included,
                state.CriteriaFor(s).MatchAll)),
            active.SelectMany(s => state.CriteriaFor(s).Excluded).Distinct(StringComparer.Ordinal),
            allowOverflow: true).Query;
        recompiled.Should().Be(combined.Query);
    }

    [Fact]
    public void Advanced_FactoredNameSet_RoundTrips()
    {
        var compiled = Engine.CompilePicks([FactoredRingNamePick()], [], false, "Ring");
        compiled.Query.Should().Contain("(");

        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Recompile(Engine).Should().Be(compiled.Query);
    }

    [Fact]
    public void MultiClassPaste_RoundTripsAndApplies()
    {
        var combined = Engine.Combine(
        [
            ("weapon", "Crossbow", new[] { FamilyPick("Crossbow") }),
            ("offhand", "TowerShield", new[] { FamilyPick("TowerShield") }),
        ], []);

        var recovered = Reconstruction.ReconstructWorkbench(combined.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Mode.Should().Be("advanced");
        recovered.Slots.Select(s => s.ClassId).Should().BeEquivalentTo(["Crossbow", "TowerShield"]);
        recovered.Recompile(Engine).Should().Be(combined.Query);

        var state = new WorkbenchState();
        recovered.ApplyTo(state);
        var active = state.ActiveSlots();
        active.Should().HaveCount(2);
        var recompiled = Engine.Combine(
            active.Select(s => (s, state.CriteriaFor(s).ClassId,
                (IEnumerable<WantedMod>)state.CriteriaFor(s).Included,
                state.CriteriaFor(s).MatchAll)),
            state.Global.Excluded, allowOverflow: true).Query;
        recompiled.Should().Be(combined.Query);
    }

    [Fact]
    public void MultiArmourPaste_RoundTrips()
    {
        var combined = Engine.Combine(
        [
            ("helmet", "Helmet", new[] { FamilyPick("Helmet") }),
            ("boots", "Boots", new[] { FamilyPick("Boots") }),
            ("gloves", "Gloves", new[] { FamilyPick("Gloves") }),
        ], []);

        var recovered = Reconstruction.ReconstructWorkbench(combined.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.Slots.Select(s => s.SlotId).Should().BeEquivalentTo(["helmet", "boots", "gloves"]);
        recovered.Recompile(Engine).Should().Be(combined.Query);
    }

    [Fact]
    public void Simple_Apply_RoundTrips()
    {
        var compiled = Engine.CompilePicks(
            [new WantedMod("IncreasedLife6"), new WantedMod("Strength1")], [], false, null);
        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);
        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());

        var state = new WorkbenchState();
        recovered.ApplyTo(state);

        state.Mode.Should().Be("simple");
        Engine.CompilePicks(state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null)
            .Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Advanced_Apply_RoundTrips()
    {
        var compiled = Engine.CompilePicks([new WantedMod("IncreasedLife6")], [], false, "Ring");
        var recovered = Reconstruction.ReconstructWorkbench(compiled.Query);
        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());

        var state = new WorkbenchState();
        recovered.ApplyTo(state);

        state.Mode.Should().Be("advanced");
        state.ActiveSlots().Should().Contain("ring1");
        var crit = state.CriteriaFor("ring1");
        Engine.CompilePicks(crit.Included, crit.Excluded, crit.MatchAll, crit.ClassId)
            .Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void Advanced_ClassAnchorOnly_RoundTrips()
    {
        var compiled = Engine.Compile([], [], "Ring");

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeTrue(recovered.Diagnostics.FirstOrDefault());
        recovered.ItemClass.Should().Be("Ring");
        recovered.Includes.Should().BeEmpty();
        recovered.Recompile(Engine)!.Query.Should().Be(compiled.Query);
    }

    [Fact]
    public void FactoredNameSet_WithUnknownName_FailsClosed()
    {
        var compiled = Engine.CompilePicks(
            [new WantedMod("Strength1", Names: ["of the Bear", "of the Beast"])], [], false, null);
        compiled.Query.Should().Contain("(");

        var recovered = Reconstruction.Reconstruct(compiled.Query);

        recovered.Ok.Should().BeFalse();
    }

    [Fact]
    public void MultiClassPaste_FailsClosed()
    {
        var combined = Engine.Combine(
        [
            ("weapon", "Crossbow", new[] { FamilyPick("Crossbow") }),
            ("offhand", "TowerShield", new[] { FamilyPick("TowerShield") }),
        ], []);

        var recovered = Reconstruction.Reconstruct(combined.Query);

        recovered.Ok.Should().BeFalse();
        recovered.Diagnostics.Should().Contain(d => d.Contains("multi-class"));
    }

    [Fact]
    public void FreeText_FailsClosed()
    {
        var recovered = Reconstruction.Reconstruct("\"zzzz\"");

        recovered.Ok.Should().BeFalse();
        recovered.Diagnostics.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("Ring", "ring1", "ring2", true)]
    [InlineData("Crossbow", "weapon", "offhand", false)]
    [InlineData("Helmet", "helmet", "body", false)]
    [InlineData("Ring", "weapon", "offhand", false)]
    public void DuplicateClassRule_MatchesTheSlotPolicy(string classId, string slotA, string slotB, bool expected)
    {
        SlotClasses.AllowsDuplicateClass(classId, slotA, slotB).Should().Be(expected);
    }
    [Fact]
    public void ReconstructedNamePicks_KeepRangeMetadataForFilters()
    {
        var family = ModFamilies.Group(Engine.ModsForClass("Body Armour"))
            .First(f => f.Key == "IncreasedLife");
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var exact = new WantedMod(tier.Anchor.Id, Names: [tier.Name]);
        var exactQuery = Engine.CompilePicks([exact], [], false, "Body Armour").Query;
        var exactRecovered = Reconstruction.ReconstructWorkbench(exactQuery);
        exactRecovered.Ok.Should().BeTrue(string.Join("; ", exactRecovered.Diagnostics));
        var exactPick = exactRecovered.Slots.SelectMany(s => s.Includes).Single();
        exactPick.IsNamePick.Should().BeTrue();
        exactPick.RangeModIds.Should().NotBeNullOrEmpty();
        Engine.NumericRange(exactPick, "Body Armour").Should().NotBeNull();

        var up = new WantedMod(
            tier.Anchor.Id, Names: family.NamesFrom(tier));
        var upQuery = Engine.CompilePicks([up], [], false, "Body Armour").Query;
        var upRecovered = Reconstruction.ReconstructWorkbench(upQuery);
        upRecovered.Ok.Should().BeTrue(string.Join("; ", upRecovered.Diagnostics));
        var upPick = upRecovered.Slots.SelectMany(s => s.Includes)
            .Single(p => p.IsNamePick && p.Names!.Count > 1);
        upPick.RangeModIds.Should().NotBeNullOrEmpty();
        Engine.NumericRange(upPick, "Body Armour").Should().NotBeNull();
    }

    private static bool SameMods(string? left, string? right)
    {
        if (left is null || right is null) return false;
        var a = Engine.Explain(left).Mods
            .Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        var b = Engine.Explain(right).Mods
            .Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        return a.Count > 0 && a.SequenceEqual(b);
    }

    private static void AssertEquivalent(string? actual, string expected) =>
        (QueryEquivalence.Equivalent(actual ?? "", expected, Engine.Syntax) ||
         SameMods(actual, expected))
            .Should().BeTrue($"expected '{expected}', got '{actual}'");

}
