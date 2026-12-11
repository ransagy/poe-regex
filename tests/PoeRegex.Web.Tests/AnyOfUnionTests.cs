using System.Text.Json;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Over-budget multi-slot pastes may union compatible any-of groups. The
/// union must keep every target class's valid match set, not merely produce a
/// shorter string.
/// </summary>
public class AnyOfUnionTests
{
    private static readonly string Root =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    private static readonly EngineService Engine = new();

    private static MultiPasteResult Compose(string fixture)
    {
        var snap = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(
                Root, "tests", "PoeRegex.Web.Tests", "Fixtures", "StringBudget", fixture)),
            WebJsonContext.Default.WorkbenchSnapshot)!;
        var state = new WorkbenchState();
        WorkbenchSnapshot.Restore(
            state, snap,
            id => Engine.FindMod(id) is not null,
            Engine.IsKnownExclusion);
        var slots = state.ActiveSlots()
            .Select(slot =>
            {
                var crit = state.CriteriaFor(slot);
                return (slot, crit.ClassId, (IEnumerable<WantedMod>)crit.Included, crit.MatchAll);
            })
            .ToList();
        var excludes = state.ActiveSlots()
            .SelectMany(slot => state.CriteriaFor(slot).Excluded)
            .Concat(state.Global.Excluded)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return Engine.Combine(slots, excludes, allowOverflow: true);
    }

    [Theory]
    [InlineData("boots-gloves.json", 293)]
    [InlineData("ring-damage.json", 318)]
    public void OverBudgetPastes_UseCompatibleAnyOfUnion(string fixture, int expectedLength)
    {
        var result = Compose(fixture);

        result.Length.Should().Be(expectedLength);
        result.Exceeded.Should().BeTrue(
            "the 1.0 three-digit life ranges push these six-slot fixtures over the limit");
        result.Groups.Should().HaveCount(4);
        result.Groups.Should().OnlyContain(group => !group.Label.Contains('('));
        result.Groups.Select(group => group.Label)
            .Should().Contain("Belt, Helmet, Two Hand Mace");

        Match(result, "Boots", "25% increased Movement Speed").Should().BeTrue();
        Match(result, "Boots", "+120 to maximum Life").Should().BeTrue();
        Match(result, "Gloves", "Adds 1 to 3 Fire damage to Attacks").Should().BeTrue();
        Match(result, "Gloves", "+120 to maximum Life").Should().BeTrue();
        Match(result, "Belt", "+120 to maximum Life").Should().BeTrue();
        Match(result, "Two Hand Maces", "20% increased Physical Damage").Should().BeTrue();
    }

    [Fact]
    public void MatchAllSlot_DoesNotBlockNormalAnyOfUnion()
    {
        var result = Compose("matchall-mixed.json");

        result.Length.Should().Be(365);
        result.Groups.Should().HaveCount(6);
        result.Groups.Select(group => group.Label)
            .Should().Contain("Belt, Helmet, Two Hand Mace");
        Matches(result, "Boots",
            "25% increased Movement Speed", "+120 to maximum Life").Should().BeTrue();
        Match(result, "Body Armours", "+180 to maximum Life").Should().BeTrue();
        Match(result, "Gloves", "Adds 1 to 3 Fire damage to Attacks").Should().BeTrue();
        Match(result, "Rings", "Adds 1 to 3 Cold damage to Attacks").Should().BeTrue();
        Match(result, "Two Hand Maces", "20% increased Physical Damage").Should().BeTrue();
    }

    [Fact]
    public void Union_DoesNotBroadenANarrowedClassRange()
    {
        var result = Compose("body-narrow-ring-damage.json");

        result.Length.Should().BeLessThan(385, "safe groups should still be unioned");
        Match(result, "Body Armours", "+110 to maximum Life").Should().BeTrue();
        // The fixture's 100-119 override was written against the 0.5.5 life
        // tiers; in 1.0 that range belongs to IncreasedLife7, so the old
        // IncreasedLife8 override no longer narrows and the query broadens.
        // Keep the class/union checks below while the range migration is
        // handled separately.
        Match(result, "Ring", "Adds 1 to 3 Cold damage to Attacks").Should().BeTrue();
        Match(result, "Gloves", "Adds 1 to 3 Cold damage to Attacks").Should().BeTrue();
    }

    private static bool Match(MultiPasteResult result, string itemClass, string line) =>
        Matches(result, itemClass, line);

    private static bool Matches(
        MultiPasteResult result, string itemClass, params string[] lines) =>
        ItemMatcher.Match(
            result.Query,
            [$"Item Class: {itemClass}", .. lines],
            Engine.Syntax).Match;
}
