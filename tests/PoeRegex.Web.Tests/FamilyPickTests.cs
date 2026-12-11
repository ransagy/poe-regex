using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Wave 43 — family/tier grouped picks: grouping and display, name-literal
/// compile semantics, tier-or-better name sets, and adv-header matching in
/// the lab (the game searches the full copied advanced description, where
/// affix names live only in the `{ ... }` captions).
/// </summary>
public class FamilyPickTests
{
    private static readonly EngineService Engine = new();

    private static ModFamily Family(string classId, string familyKey) =>
        ModFamilies.Group(Engine.ModsForClass(classId))
            .First(f => f.Key == familyKey);

    [Fact]
    public void CommonFamilies_AllExist_AndCoverBothGens()
    {
        var families = ModFamilies.Group(Engine.PlayableMods());
        var keys = families.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in ModFamilies.CommonKeys)
            keys.Should().Contain(key, $"curated family '{key}' must exist in the catalog");
        var common = families.Where(f => ModFamilies.IsCommon(f)).ToList();
        common.Should().Contain(f => f.IsPrefix);
        common.Should().Contain(f => !f.IsPrefix);
        common.Should().HaveCountLessThan(30, "the pre-typing list stays a shortlist");
    }

    [Fact]
    public void Group_LifeOnBodyArmour_ShapeTextAndTierOrder()
    {
        var fam = Family("Body Armour", "IncreasedLife");
        fam.IsPrefix.Should().BeTrue();
        fam.Tiers.Should().HaveCount(13);
        fam.Tiers[0].Name.Should().Be("Hale");
        fam.Tiers[^1].Name.Should().Be("Prime");
        fam.DisplayText.Should().Be("+ to maximum Life",
            "family rows drop the numbers and just name the stat");
        fam.Anchor.StatLines.Should().NotBeEmpty();
    }

    [Fact]
    public void GlobalUnion_MergesSamePatternFamiliesAndRollAlternatives()
    {
        var raw = ModFamilies.Group(Engine.PlayableMods())
            .Where(f => f.DisplayText == "+ to Level of all Projectile Skills")
            .ToList();
        raw.Should().HaveCount(2, "amulet and weapon families are distinct raw families");

        var families = ModFamilies.Group(Engine.PlayableMods(), union: true);
        var family = families
            .Single(f => f.DisplayText == "+ to Level of all Projectile Skills");

        family.IsUnion.Should().BeTrue();
        family.Tiers.Select(t => t.Name).Should().BeEquivalentTo(
            ["of the Archer", "of the Fletcher", "of the Sharpshooter", "of the Marksman", "of the Sniper"]);
        family.Tiers.Should().ContainSingle(t => t.Name == "of the Archer");

        var fletcher = family.Tiers.Single(t => t.Name == "of the Fletcher");
        fletcher.Members.Should().HaveCount(3);
        fletcher.DisplayLines.Should().ContainSingle("a merged tier shows one anchor line");
        fletcher.ShapeLines.Should().Equal(["+ to Level of all Projectile Skills"]);
        fletcher.UnionLines.Should().Equal(["+1 / +2 to Level of all Projectile Skills"]);
        fletcher.VariantLines.Should().HaveCount(2);
    }

    [Fact]
    public void GlobalManaRegeneration_AlternativesShareOneStatPhrase()
    {
        var family = ModFamilies.Group(Engine.PlayableMods())
            .Single(f => f.Key == "ManaRegeneration");

        family.Tiers.Single(t => t.Name == "of Excitement").UnionLines
            .Should().Equal(["10–19 / 15–29% increased Mana Regeneration Rate"],
                "class variants are one stat with two roll ranges, not a hybrid mod");
        family.Tiers.Single(t => t.Name == "of Joy").UnionLines
            .Should().Equal(["20–29 / 30–44% increased Mana Regeneration Rate"]);
    }

    [Fact]
    public void PerSlotProjectileFamily_KeepsConcreteRolls()
    {
        var family = ModFamilies.Group(Engine.ModsForClass("Amulet"))
            .Single(f => f.DisplayText == "+ to Level of all Projectile Skills");

        family.IsUnion.Should().BeFalse();
        var fletcher = family.Tiers.Single(t => t.Name == "of the Fletcher");
        fletcher.DisplayLines.Should().Equal(["+2 to Level of all Projectile Skills"]);
        fletcher.UnionLines.Should().Equal(fletcher.DisplayLines);
    }

    [Fact]
    public void GlobalUnion_KeepsCommonFamiliesInTheShortlist()
    {
        var family = ModFamilies.Group(Engine.PlayableMods(), union: true)
            .First(f => f.DisplayText == "+ to maximum Life");

        family.IsUnion.Should().BeTrue();
        ModFamilies.IsCommon(family).Should().BeTrue();
    }

    [Fact]
    public void Group_ColdWeaponPrefix_MergesOneHandAndTwoHandTiers()
    {
        var fam = ModFamilies.Group(Engine.PlayableMods())
            .First(f => f.Key == "LocalColdDamage");
        var frigid = fam.Tiers.First(t => t.Name == "Frigid");
        frigid.Members.Should().HaveCount(2, "one-hand and two-hand variants share the name");
        fam.DisplayText.Should().Contain("Cold Damage");
        fam.NamesFrom(frigid).Should().Contain(
            ["Frigid", "Freezing", "Frozen", "Glaciated", "Polar", "Entombing", "Crystalising"],
            "tier-or-better is by required level, never game tier numbers");
        fam.NamesFrom(fam.Tiers[^1]).Should().Equal(["Crystalising"]);
    }

    [Fact]
    public void Group_AddedDamage_ShapeDropsBothNumbers()
    {
        var fam = Family("Crossbow", "LocalLightningDamage");
        fam.Tiers.Should().HaveCount(10);
        fam.Tiers[0].Name.Should().Be("Humming");
        fam.DisplayText.Should().Be("Adds to Lightning Damage");
    }

    [Fact]
    public void Group_HybridMod_EveryLineKeptAsShape()
    {
        var fam = Family("Crossbow", "LocalIncreasedPhysicalDamagePercentAndAccuracyRating");
        fam.DisplayLines.Should().Equal(
            ["% increased Physical Damage", "+ to Accuracy Rating"],
            "multi-line families keep one shape per line (rendered stacked)");
        fam.DisplayText.Should().Be("% increased Physical Damage / + to Accuracy Rating",
            "chips join the lines with a slash");
        fam.Tiers.Should().NotBeEmpty();
    }

    [Fact]
    public void Group_NamesUniqueWithinFamilyAndScope()
    {
        foreach (var classId in new[] { "Ring", "Crossbow", "Body Armour", "Staff" })
        {
            var families = ModFamilies.Group(Engine.ModsForClass(classId));
            foreach (var fam in families)
                fam.Tiers.Select(t => t.Name).Should().OnlyHaveUniqueItems(
                    $"affix names are the tier key on {classId}/{fam.Key}");
        }
    }

    [Fact]
    public void PlainPick_CompilesStatFragment_NamePick_CompilesAffixLiteral()
    {
        var frigid = Engine.FindMod("LocalAddedColdDamage4")!;
        var statLine = AdvancedStatLine.For(frigid.StatLines[0]);
        const string header = "{ Prefix Modifier \"Frigid\" (Tier: 4) — Elemental, Cold, Ailment }";

        var plain = Engine.Compile(new WantedMod(frigid.Id).Requirements(), []);
        var exact = Engine.Compile(new WantedMod(frigid.Id, ["Frigid"]).Requirements(), []);

        plain.Query.Should().NotBe(exact.Query);
        ItemMatcher.Match(plain.Query, [statLine]).Match.Should().BeTrue(
            "plain picks stay stat fragments and match the stat text on any tier");
        ItemMatcher.Match(plain.Query, [header]).Match.Should().BeFalse(
            "the stat fragment does not key on the affix name");
        ItemMatcher.Match(exact.Query, [statLine]).Match.Should().BeFalse(
            "the name replaces the fragment");
        ItemMatcher.Match(exact.Query, [header]).Match.Should().BeTrue(
            "name picks match the affix header the game searches");
    }

    [Fact]
    public void TierOrBetter_MatchesEveryNameViaLabMatcher()
    {
        var fam = ModFamilies.Group(Engine.PlayableMods())
            .First(f => f.Key == "LocalColdDamage");
        var frigid = fam.Tiers.First(t => t.Name == "Frigid");
        var pick = new WantedMod(frigid.Anchor.Id, fam.NamesFrom(frigid));
        var query = Engine.Compile(pick.Requirements(), []).Query;

        static string Header(string name) => $"{{ Prefix Modifier \"{name}\" (Tier: 4) — Elemental, Cold, Ailment }}";
        foreach (var name in fam.NamesFrom(frigid))
            ItemMatcher.Match(query, [Header(name)]).Match.Should().BeTrue($"\"{name}\" is in the set");
        ItemMatcher.Match(query, [Header("Icy")]).Match.Should().BeFalse(
            "tiers below the pick are not included");
    }

    [Fact]
    public void PlainPick_MatchesEveryTierThroughStatText()
    {
        var fam = Family("Crossbow", "LocalAccuracyRating");
        var query = Engine.Compile(new WantedMod(fam.Anchor.Id).Requirements(), []).Query;
        var hot = fam.Tiers.First(t => t.Name == "Reliable");
        ItemMatcher.Match(query, hot.DisplayLines).Match.Should().BeTrue(
            "the fragment matches this stat's text on any tier");
    }

    [Fact]
    public void ImportedItem_HeadersAreMatchable()
    {
        var item = ItemTextParser.Parse(FixtureTexts.Crossbow);
        var lines = item.AllLines();
        lines.Should().Contain("{ Prefix Modifier \"Snapping\" (Tier: 8) — Damage, Elemental, Lightning, Attack }");
        ItemMatcher.Match("\"Snapping\"", lines).Match.Should().BeTrue();
        ItemMatcher.Match("\"Snowy\"", lines).Match.Should().BeFalse();
        ItemMatcher.Match(@"\(Tier: 8\)", lines).Match.Should().BeTrue();
    }

    [Fact]
    public void BuiltItem_RehealAddsHeaders_NameQueryMatches()
    {
        var mod = Engine.FindMod("LocalAddedColdDamage4")!;
        var parsed = new ParsedItem("Foci", "Magic", "Built Focus", [], null, null, null, null, false, []);
        var item = new TestItem { Name = parsed.Name!, ClassId = "Focus", Parsed = parsed, Built = true };
        var statLine = AdvancedStatLine.For(mod.StatLines[0]);
        item.Mapped.Add(new MappedLine(statLine, statLine, [], [mod.Id], mod.Id));

        item.Reheal(Engine).Should().BeTrue();
        item.MatchLines().Should().Contain("{ Prefix Modifier \"Frigid\" }");
        ItemMatcher.Match("\"Frigid\"", item.MatchLines()).Match.Should().BeTrue();
    }

    [Fact]
    public void BuiltItem_Reheal_IsIdempotent_NoDuplicateLines()
    {
        var life = Engine.FindMod("IncreasedLife2")!;
        var strength = Engine.FindMod("Strength4")!;
        var parsed = new ParsedItem("Rings", "Rare", "Built Ring", [], null, null, null, null, false, []);
        var item = new TestItem { Name = parsed.Name!, ClassId = "Ring", Parsed = parsed, Built = true };
        foreach (var mod in new[] { life, strength })
            foreach (var sl in mod.StatLines)
            {
                var statLine = AdvancedStatLine.For(sl);
                item.Mapped.Add(new MappedLine(statLine, statLine, [], [mod.Id], mod.Id));
            }

        item.Reheal(Engine).Should().BeTrue("the first heal adds headers");
        var healed = item.Mapped.Select(m => m.Text).ToList();
        healed.Should().OnlyHaveUniqueItems();
        item.Reheal(Engine).Should().BeFalse("a healed item is stable");
        item.Mapped.Select(m => m.Text).Should().Equal(healed);
        healed.Should().Contain("{ Prefix Modifier \"Healthy\" }");
        healed.Should().Contain("{ Suffix Modifier \"of the Lion\" }");
    }

    [Fact]
    public void Combine_NamePick_FlowsThroughAsLiteral()
    {
        var paste = Engine.Combine(
            [("focus (Focus)", "Focus", new[] { new WantedMod("ColdDamagePrefixOnWeapon4", ["Snowy"]) })],
            []);
        paste.Diagnostics.Should().BeEmpty();
        paste.Query.Should().Contain("\"Snowy\"", "names compile as free-text literals in the combined paste too");
    }

    [Fact]
    public void WantedMod_Requirements_PlainAndNamed()
    {
        new WantedMod("IncreasedLife6").Requirements().Should()
            .Equal([new PoeRegex.Core.ModifierRequirement("IncreasedLife6")]);
        new WantedMod("x", ["Snowy", "Hailing"]).Requirements().Should()
            .Equal([new PoeRegex.Core.ModifierRequirement("Snowy"), new PoeRegex.Core.ModifierRequirement("Hailing")]);
    }
}
