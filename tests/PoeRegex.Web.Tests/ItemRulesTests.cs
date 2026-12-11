using PoeRegex.Core;
using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Enforcement: the five real fixtures pass with zero errors; synthetic
/// violations (over-cap, group clash, wrong rarity) error; unknowns warn.
/// </summary>
public class ItemRulesTests
{
    private static readonly EngineService Engine = new();

    private static IReadOnlyList<RuleViolation> ValidateFixture(string text)
    {
        var item = ItemTextParser.Parse(text);
        var classId = Engine.ResolveClassId(item.ItemClass);
        var lines = new List<RuleLine>();
        foreach (var block in item.Mods)
        {
            // One entry per block: multi-line mods count once.
            string? sel = null;
            foreach (var line in block.Lines)
            {
                if (sel is not null || block.Kind == "implicit") break;
                var map = Engine.MapLineToMods(classId, line.CanonicalText, line.Rolls);
                sel = map.ModIds.FirstOrDefault(id => Engine.FindMod(id)?.Name == block.Name);
                sel.Should().NotBeNull($"'{line.Text}' should resolve to '{block.Name}'");
            }
            lines.Add(new RuleLine(block.Kind, sel));
        }
        return ItemRules.Validate(Engine, lines, item.Rarity);
    }

    [Theory]
    [InlineData("Belt")]
    [InlineData("Talisman")]
    [InlineData("Crossbow")]
    [InlineData("Staff")]
    [InlineData("Mace")]
    [InlineData("DesecratedRing")]
    public void RealFixtures_PassWithZeroErrors(string fixture)
    {
        var text = typeof(FixtureTexts).GetField(
            fixture,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null) as string;
        var violations = ValidateFixture(text!);
        violations.Where(v => v.Level == "error").Should().BeEmpty();
    }

    private static (string A, string B) SameGroupPrefixPair(string classId)
    {
        var byGroup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mod in Engine.ModsForClass(classId))
        {
            if (mod.GenerationType != "prefix") continue;
            foreach (var g in Engine.FindMod(mod.Id)?.Groups ?? [])
            {
                if (byGroup.TryGetValue(g, out var other) && other != mod.Id)
                    return (other, mod.Id);
                byGroup[g] = mod.Id;
            }
        }
        throw new InvalidOperationException($"no same-group prefix pair on {classId}");
    }

    [Fact]
    public void Implicit_DoesNotConsumeAffixCapsOrConflictWithExplicit()
    {
        var implicitMod = Engine.FindMod("MaceImplicitLocalArmourBreakOnHit1")!;
        var prefix = Engine.ModsForClass("One Hand Mace")
            .First(m => m.GenerationType == "prefix");
        var suffix = Engine.ModsForClass("One Hand Mace")
            .First(m => m.GenerationType == "suffix");

        ItemRules.CanAdd(Engine, implicitMod, [], "Magic").Should().BeTrue();
        ItemRules.CanAdd(Engine, prefix, [implicitMod.Id], "Magic").Should().BeTrue();
        ItemRules.CanAdd(Engine, suffix, [implicitMod.Id], "Magic").Should().BeTrue();
        ItemRules.CanAdd(Engine, implicitMod, [prefix.Id, suffix.Id], "Magic").Should().BeTrue();
    }

    [Fact]
    public void Corrupted_DoesNotConsumeAffixCaps_AndCapsAtTwo()
    {
        var corrupted = new List<ModEntry>();
        foreach (var mod in Engine.PlayableMods().Where(m => m.Source == "corrupted"))
        {
            if (corrupted.Any(p =>
                    p.Family == mod.Family ||
                    p.Groups.Intersect(mod.Groups, StringComparer.Ordinal).Any()))
                continue;
            corrupted.Add(mod);
            if (corrupted.Count == 3) break;
        }
        corrupted.Should().HaveCount(3);
        var prefix = Engine.ModsForClass("Ring").First(m => m.GenerationType == "prefix");

        ItemRules.CanAdd(Engine, corrupted[0], [], "Normal").Should().BeTrue();
        ItemRules.CanAdd(Engine, corrupted[1], [corrupted[0].Id], "Magic").Should().BeTrue();
        ItemRules.CanAdd(Engine, corrupted[2],
            [corrupted[0].Id, corrupted[1].Id], "Rare").Should().BeFalse(
            "normal equipment can carry at most two corruption enchantments");
        ItemRules.CanAdd(Engine, prefix, [corrupted[0].Id], "Magic").Should().BeTrue(
            "corrupted mods do not consume prefix slots");
        ItemRules.CanAdd(Engine, corrupted[0], [prefix.Id], "Magic").Should().BeTrue(
            "corrupted mods do not clash with normal families");

        var two = new[]
        {
            new RuleLine("corrupted", corrupted[0].Id),
            new RuleLine("corrupted", corrupted[1].Id),
        };
        ItemRules.Validate(Engine, two, "Rare")
            .Should().NotContain(v => v.Level == "error");
        ItemRules.Validate(Engine, [.. two, new RuleLine("corrupted", corrupted[2].Id)], "Rare")
            .Should().Contain(v => v.Level == "error");
    }

    [Fact]
    public void Rare_FourPrefixes_Error()
    {
        var mods = Engine.ModsForClass("Ring")
            .Where(m => m.GenerationType == "prefix").Take(4).Select(m => m.Id).ToList();
        mods.Should().HaveCount(4);
        var violations = ItemRules.Validate(Engine,
            mods.Select(id => new RuleLine("prefix", id)), "Rare");
        violations.Should().Contain(v => v.Level == "error" && v.Message.Contains("prefix"));
    }

    [Fact]
    public void SameGroupPair_ClashError()
    {
        var (a, b) = SameGroupPrefixPair("Ring");
        var violations = ItemRules.Validate(Engine,
            [new RuleLine("prefix", a), new RuleLine("prefix", b)], "Rare");
        violations.Should().Contain(v => v.Level == "error" && v.Message.Contains("clash"));
    }

    [Fact]
    public void TwoTiersOfSameMod_ClashError_SameTierTwice_DuplicateError()
    {
        ItemRules.Validate(Engine,
            [new RuleLine("suffix", "Strength1"), new RuleLine("suffix", "Strength5")], "Rare")
            .Should().Contain(v => v.Level == "error" && v.Message.Contains("clash"));
        ItemRules.Validate(Engine,
            [new RuleLine("suffix", "Strength1"), new RuleLine("suffix", "Strength1")], "Rare")
            .Should().Contain(v => v.Level == "error" && v.Message.Contains("duplicate"));
        ItemRules.Validate(Engine,
            [new RuleLine("prefix", "GlobalMeleeSkillGemLevel1"),
             new RuleLine("prefix", "GlobalMeleeSkillGemLevel2")], "Rare")
            .Should().Contain(v => v.Level == "error" && v.Message.Contains("clash"));
    }

    [Fact]
    public void Magic_TwoPrefixes_Error_NormalAnyAffix_Error()
    {
        var mods = Engine.ModsForClass("Ring")
            .Where(m => m.GenerationType == "prefix").Take(2).Select(m => m.Id).ToList();
        ItemRules.Validate(Engine, mods.Select(id => new RuleLine("prefix", id)), "Magic")
            .Should().Contain(v => v.Level == "error");
        ItemRules.Validate(Engine, [new RuleLine("suffix", mods[0])], "Normal")
            .Should().Contain(v => v.Level == "error");
    }

    [Fact]
    public void UnknownRarity_Warns_UnknownKind_Warns()
    {
        ItemRules.Validate(Engine, [new RuleLine("prefix", null)], "Unique")
            .Should().Contain(v => v.Level == "warning");
        ItemRules.Validate(Engine, [new RuleLine("enchant", null)], "Rare")
            .Should().Contain(v => v.Level == "warning");
    }

    [Fact]
    public void CapsFor_MapsRarities()
    {
        ItemRules.CapsFor("Normal").Should().Be((0, 0));
        ItemRules.CapsFor("Magic").Should().Be((1, 1));
        ItemRules.CapsFor("Rare").Should().Be((3, 3));
        ItemRules.CapsFor(null).Should().Be((-1, -1));
    }

    [Fact]
    public void CanAdd_NormalDisablesEverything()
    {
        ItemRules.CanAdd(Engine, Engine.FindMod("IncreasedLife2")!, [], "Normal")
            .Should().BeFalse("normal items carry no modifiers");
    }

    [Fact]
    public void CanAdd_MagicCapsEachGenerationIndependently()
    {
        var life = Engine.FindMod("IncreasedLife2")!;      // prefix
        var mana = Engine.FindMod("IncreasedMana2")!;      // different prefix family
        var strength = Engine.FindMod("Strength4")!;       // suffix

        ItemRules.CanAdd(Engine, mana, ["IncreasedLife2"], "Magic")
            .Should().BeFalse("the magic prefix cap is reached");
        ItemRules.CanAdd(Engine, strength, ["IncreasedLife2"], "Magic")
            .Should().BeTrue("the suffix slot is still free");
        ItemRules.CanAdd(Engine, strength, ["IncreasedLife2", "Strength4", "IncreasedMana2"], "Rare")
            .Should().BeFalse("the suffix cap is reached for Rare");
    }

    [Fact]
    public void CanAdd_SameFamilySecondTier_Blocked()
    {
        var life = Engine.FindMod("IncreasedLife2")!;
        var nextTier = Engine.FindMod("IncreasedLife8")!;
        ItemRules.CanAdd(Engine, life, [life.Id], "Rare").Should().BeFalse("already chosen");
        ItemRules.CanAdd(Engine, nextTier, [life.Id], "Rare")
            .Should().BeFalse("only one tier of a stat");
    }

    [Fact]
    public void CanAdd_GroupClashAcrossFamilies_Blocked()
    {
        var life = Engine.FindMod("BeltFlaskLifeRecoveryRate1")!;
        var mana = Engine.FindMod("BeltFlaskManaRecoveryRate1_")!;
        life.Family.Should().NotBe(mana.Family);
        ItemRules.CanAdd(Engine, mana, [life.Id], "Rare").Should().BeFalse();
        ItemRules.CanAdd(Engine, life, [mana.Id], "Rare").Should().BeFalse();
        ItemRules.CanAdd(Engine, mana, [], "Rare").Should().BeTrue();
    }
}
