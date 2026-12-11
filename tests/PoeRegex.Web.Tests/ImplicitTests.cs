using PoeRegex.Core;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Base implicits are a separate kind from normal prefixes/suffixes. The
/// catalog adds only implicit-only patterns; import stays quiet and implicit
/// lines never consume affix slots.
/// </summary>
public class ImplicitTests
{
    private static readonly EngineService Engine = new();

    [Fact]
    public void Catalog_HasImplicitOnlyPatterns()
    {
        var implicitMods = Engine.PlayableMods()
            .Where(m => m.Source == "implicit")
            .ToList();
        implicitMods.Should().HaveCount(177);
        implicitMods.Should().OnlyContain(m =>
            m.GenerationType == "implicit" && m.Classes.Count > 0);
        implicitMods
            .SelectMany(m => m.StatLines)
            .Select(sl => sl.Pattern)
            .Distinct(StringComparer.Ordinal)
            .Should().HaveCount(157);

        var ordinary = Engine.PlayableMods()
            .Where(m => m.Source is not ("implicit" or "augment"))
            .ToList();
        foreach (var mod in implicitMods)
        foreach (var cls in mod.Classes)
        {
            var entirelyCovered = mod.StatLines.All(line =>
                ordinary.Any(m =>
                    m.Classes.Contains(cls) &&
                    m.StatLines.Any(sl => sl.Pattern == line.Pattern)));
            entirelyCovered.Should().BeFalse(
                $"{mod.Id} must add at least one non-normal line on {cls}");
        }

        var armourBreak = Engine.FindMod("MaceImplicitLocalArmourBreakOnHit1")!;
        armourBreak.Classes.Should().Equal(["One Hand Mace"]);
        armourBreak.StatLines.Should().ContainSingle()
            .Which.Line.Should().Be("Breaks 25 Armour on Hit");
    }

    [Fact]
    public void ImplicitFamily_IsItsOwnKindAndSource()
    {
        var family = ModFamilies.Group(Engine.ModsForClass("One Hand Mace"))
            .Single(f => f.IsImplicit &&
                         f.Members.Any(m => m.Id == "MaceImplicitLocalArmourBreakOnHit1"));

        family.Kind.Should().Be("implicit");
        family.IsImplicit.Should().BeTrue();
        family.IsDesecrated.Should().BeFalse();
        family.SourceTag.Should().Be("Implicit");
        family.SourceCssClass.Should().Be("source-implicit");
        family.Tiers.Should().ContainSingle();
        ModFamilies.IsCommon(family).Should().BeFalse();
    }

    [Fact]
    public void ImplicitPick_CompilesOnItsClass()
    {
        var mod = Engine.FindMod("MaceImplicitLocalArmourBreakOnHit1")!;
        var compiled = Engine.CompilePicks(
            [new WantedMod(mod.Id)], [], matchAll: false, itemClass: "One Hand Mace");

        compiled.Query.Should().NotBeNullOrWhiteSpace();
        compiled.Exceeded.Should().BeFalse();
        var line = AdvancedStatLine.For(mod.StatLines[0]);
        ItemMatcher.Match(compiled.Query, ["Item Class: One Hand Maces", line]).Match
            .Should().BeTrue($"{compiled.Query} should match '{line}'");
    }

    [Fact]
    public void ImplicitLines_StayQuietOnImport()
    {
        var parsed = ItemTextParser.Parse(FixtureTexts.Belt);
        var mapped = ItemImport.Map(Engine, parsed);
        var implicitBlocks = parsed.Mods
            .Select((block, index) => (block, index))
            .Where(x => x.block.Kind == "implicit")
            .ToList();

        implicitBlocks.Should().NotBeEmpty();
        foreach (var (block, bi) in implicitBlocks)
        foreach (var li in Enumerable.Range(0, block.Lines.Count))
        {
            mapped.Lines[(bi, li)].ModIds.Should().BeEmpty(
                "implicit lines stay quiet even when the catalog has an implicit family");
        }
        ItemImport.UnmappedAffixCount(parsed, mapped).Should().Be(0);
    }
}
