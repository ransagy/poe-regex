using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// The combined optimizer only accepts a shorter query when its final match
/// verdicts agree with the standard composed query on realistic per-slot
/// catalog items (all family tiers, including overlapping/worse tiers).
/// </summary>
public class CrossSlotOracleTests
{
    private static readonly EngineService Engine = new();

    private static ModFamily Family(string classId, string familyKey) =>
        ModFamilies.Group(Engine.ModsForClass(classId))
            .First(f => f.Key == familyKey);

    private static WantedMod TierPick(string classId, string familyKey, string name) =>
        Engine.BestTierPick(
            Family(classId, familyKey),
            Family(classId, familyKey).Tiers.Single(t => t.Name == name),
            up: false, classId)!;

    private static (string Label, string ClassId, IReadOnlyList<WantedMod> Includes, bool MatchAll)[]
        StandardSlots()
    {
        var polished = TierPick("Gloves", "PhysicalDamage", "Polished");
        // Legacy affix-name form of a non-overlapping boots tier: the
        // optimizer may switch it to the shorter exact range.
        var bootsFamily = Family("Boots", "MovementVelocity");
        var sprinterTier = bootsFamily.Tiers.Single(t => t.Name == "Sprinter's");
        var sprinterRange = Engine.TierRangePick(bootsFamily, sprinterTier, up: false)!;
        var sprinter = new WantedMod(
            sprinterTier.Anchor.Id, ["Sprinter's"], RangeModIds: sprinterRange.RangeModIds);
        return
        [
            ("gloves", "Gloves", [polished, new WantedMod("AddedFireDamage1")], false),
            ("boots", "Boots", [sprinter], false),
        ];
    }

    [Fact]
    public void Oracle_AcceptsTheOptimizedCombinedQuery()
    {
        var slots = StandardSlots();
        var standard = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: false);
        var optimized = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: true);
        var oracle = CrossSlotOracle.Build(Engine, slots);

        oracle.ProbeCount.Should().BeGreaterThan(10);
        oracle.Probes.Should().Contain(p =>
            p.Lines.Any(line => line.Contains("Burnished", StringComparison.Ordinal)),
            "overlapping Gloves physical tiers are probed");
        oracle.FirstMismatch(standard.Query, optimized.Query).Should().BeNull();
        optimized.Length.Should().BeLessThan(standard.Length);
    }

    [Fact]
    public void Oracle_RejectsAWrongTierRepresentation()
    {
        var slots = StandardSlots();
        var standard = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: false);
        var wrongPaste = Engine.Combine(
        [
            ("gloves", "Gloves", new[]
            {
                TierPick("Gloves", "PhysicalDamage", "Burnished"),
                new WantedMod("AddedFireDamage1"),
            }),
            ("boots", "Boots", slots[1].Includes),
        ], [], allowOverflow: true, optimize: false);
        var oracle = CrossSlotOracle.Build(Engine, slots);

        var mismatch = oracle.FirstMismatch(standard.Query, wrongPaste.Query);
        mismatch.Should().NotBeNull(
            "Burnished is a different Gloves tier than the picked Polished");
        mismatch!.Expected.Should().NotBe(mismatch.Actual);
    }

    [Fact]
    public void Oracle_KeepsMixedClassTierVerdicts()
    {
        var helmetFamily = Family("Helmet", "IncreasedLife");
        var helmetTier = helmetFamily.Tiers.Single(t => t.Name == "Athlete's");
        var helmetRange = Engine.TierRangePick(helmetFamily, helmetTier, up: false)!;
        var helmetName = new WantedMod(
            helmetTier.Anchor.Id, ["Athlete's"], RangeModIds: helmetRange.RangeModIds);
        var bodyFamily = Family("Body Armour", "IncreasedLife");
        var bodyTier = bodyFamily.Tiers.Single(t => t.Name == "Fecund");
        var bodyRange = Engine.TierRangePick(bodyFamily, bodyTier, up: false)!;
        var bodyName = new WantedMod(
            bodyTier.Anchor.Id, ["Fecund"], RangeModIds: bodyRange.RangeModIds);
        var slots = new (string Label, string ClassId, IReadOnlyList<WantedMod> Includes, bool MatchAll)[]
        {
            ("helmet", "Helmet", [helmetName], false),
            ("body", "Body Armour", [bodyName], false),
        };

        var standard = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: false);
        var optimized = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: true);
        var oracle = CrossSlotOracle.Build(Engine, slots);

        oracle.FirstMismatch(standard.Query, optimized.Query).Should().BeNull();
        optimized.Length.Should().BeLessThanOrEqualTo(standard.Length);
        foreach (var probe in oracle.Probes)
        {
            ItemMatcher.Match(optimized.Query, probe.Lines, Engine.Syntax).Match
                .Should().Be(ItemMatcher.Match(standard.Query, probe.Lines, Engine.Syntax).Match,
                    $"probe {probe.Label}");
        }
    }

    [Fact]
    public void Oracle_ProbesLowRollsAndRejectsDroppingAMinimum()
    {
        var family = Family("Body Armour", "IncreasedLife");
        var tier = family.Tiers.Single(t => t.Name == "Virile");
        var withMin = Engine.BestTierPick(family, tier, false, "Body Armour")!
            with { MinValue = 125 };
        var slots = new (string Label, string ClassId, IReadOnlyList<WantedMod> Includes, bool MatchAll)[]
        {
            ("body", "Body Armour", [withMin], false),
        };
        var oracle = CrossSlotOracle.Build(Engine, slots);
        oracle.Probes.Should().Contain(p =>
            p.Lines.Any(line => line.Contains("+120(120-139)", StringComparison.Ordinal)),
            "low rolls are probed so a dropped minimum is visible");

        var standard = Engine.CompilePicks([withMin], [], false, "Body Armour").Query;
        var unfiltered = Engine.CompilePicks(
            [withMin with { MinValue = null }], [], false, "Body Armour").Query;
        oracle.FirstMismatch(standard, unfiltered).Should().NotBeNull(
            $"standard={standard} unfiltered={unfiltered}");
    }

    [Fact]
    public void Oracle_RejectsAQueryMissingAnotherSlot()
    {
        var slots = StandardSlots();
        var standard = Engine.Combine(
            slots.Select(s => (s.Label, s.ClassId, (IEnumerable<WantedMod>)s.Includes, s.MatchAll)),
            [], allowOverflow: true, optimize: false);
        var glovesPicks = slots[0].Includes;
        var glovesOnly = Engine.Combine(
            [("gloves", "Gloves", (IEnumerable<WantedMod>)glovesPicks, false)],
            [], allowOverflow: true, optimize: false);
        var oracle = CrossSlotOracle.Build(Engine, slots);

        var mismatch = oracle.FirstMismatch(standard.Query, glovesOnly.Query);
        mismatch.Should().NotBeNull("the boots slot is part of the combined query");
        mismatch!.Probe.Lines.Should().Contain(line => line.StartsWith("Item Class: Boots"));
    }
}
