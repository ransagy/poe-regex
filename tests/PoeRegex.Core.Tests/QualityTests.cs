using System.Text.RegularExpressions;
using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Explain;

namespace PoeRegex.Core.Tests;

public class QualityTests
{
    private static EngineCorpus Corpus() => RealCatalog.Corpus();

    private static bool Matches(string pattern, string line) =>
        Regex.IsMatch(line, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void QualityFragment_IsTheShortestSafePropertyLiteral()
    {
        ItemPropertyTerms.Quality.Should().Be("lity:");
        ItemPropertyTerms.Quality.Length.Should().Be(5);
        ItemPropertyTerms.QualityAlias.Should().Be("Quality:");

        foreach (var line in new[] { "Quality: +20%", "Quality: +10%", "Quality: +17%", "QUALITY: +5%" })
            Matches(ItemPropertyTerms.Quality, line).Should().BeTrue(line);

        foreach (var line in new[]
                 {
                     "Rarity: Rare", "Quantity: +10%", "Item Level: 80",
                     "+20% to Maximum Quality", "+5% to Quality of all Skills",
                 })
            Matches(ItemPropertyTerms.Quality, line).Should().BeFalse(line);

        // Shorter fragments are not property-specific: Quantity and Rarity
        // share their suffixes with Quality.
        Matches("y:", "Quantity: +10%").Should().BeTrue();
        Matches("ty:", "Quantity: +10%").Should().BeTrue();
        Matches("ity:", "Quantity: +10%").Should().BeTrue();
        Matches("y:", "Rarity: Rare").Should().BeTrue();
        Matches("lity:", "Quantity: +10%").Should().BeFalse();
        Matches("lity:", "Rarity: Rare").Should().BeFalse();
    }

    [Fact]
    public void QualityFragment_MatchesOnlyQualityLinesInTheModeledCorpus()
    {
        var corpus = Corpus();
        var matches = corpus.RealLinesGlobal()
            .Where(x => Matches(ItemPropertyTerms.Quality, x.Real))
            .Select(x => x.Real)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        matches.Should().NotBeEmpty();
        matches.Should().OnlyContain(line =>
            line.StartsWith("Quality:", StringComparison.OrdinalIgnoreCase),
            "the shortest fragment must not hit mod or other property text");
        EngineCorpus.UniversalLines.Should().Contain(
        [
            "Quality: +20%", "Quality: +10%", "Quality: +17%",
        ]);
    }

    [Fact]
    public void Compiler_GlobalQuality_AddsQualityToAllPositiveBlocksAndKeepsExclusionsNegative()
    {
        var corpus = Corpus();
        var compiler = new PoeRegexCompiler(corpus);
        var result = compiler.Compile(new QuerySpecification
        {
            IncludedModifiers = [new ModifierRequirement("IncreasedLife1")],
            RequiredGroups =
            [
                [new ModifierRequirement("Strength1")],
                [new ModifierRequirement("Dexterity1")],
            ],
            ExcludedModifiers = [new ModifierRequirement("Strength2")],
            Keywords = ["ilvl:60"],
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        var positive = tokens.Where(t => !t.Excluded).ToList();
        positive.Should().HaveCount(4);
        positive.Should().OnlyContain(t =>
            ItemPropertyTerms.HasQualityAlternative(t.Phrase));
        tokens.Where(t => t.Excluded).Should().ContainSingle()
            .Which.Phrase.Should().NotContain(ItemPropertyTerms.Quality);

        result.Diagnostics.Should().NotContain(d => d.Code == "query-shape");
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void Compiler_PerSlotQuality_KeepsAnchorAndExternalTermsPlain()
    {
        var corpus = Corpus();
        var compiler = new PoeRegexCompiler(corpus);
        var result = compiler.Compile(new QuerySpecification
        {
            ItemClass = "Ring",
            IncludedModifiers = [new ModifierRequirement("IncreasedLife1")],
            RequiredGroups =
            [
                [new ModifierRequirement("Strength1")],
                [new ModifierRequirement("Dexterity1")],
            ],
            ExcludedModifiers = [new ModifierRequirement("Strength2")],
            Keywords = ["ilvl:60"],
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        var anchor = tokens[0].Phrase;
        anchor.Should().StartWith(": ");
        ItemPropertyTerms.HasQualityAlternative(anchor).Should().BeFalse();
        var keyword = tokens.Single(t => t.Phrase.Contains("ilvl:60", StringComparison.Ordinal));
        ItemPropertyTerms.HasQualityAlternative(keyword.Phrase).Should().BeFalse();
        var qualityBlocks = tokens.Where(t =>
            !t.Excluded && ItemPropertyTerms.HasQualityAlternative(t.Phrase)).ToList();
        qualityBlocks.Should().HaveCount(3, "one included block plus two all-of groups");
        tokens.Where(t => t.Excluded).Should().ContainSingle()
            .Which.Phrase.Should().NotContain(ItemPropertyTerms.Quality);
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void Compiler_GlobalQualityOnly_EmitsTheStandalonePropertyBlock()
    {
        var corpus = Corpus();
        var result = new PoeRegexCompiler(corpus).Compile(new QuerySpecification
        {
            AlsoMatchQuality = true,
        });

        result.Query.Should().Be("\"lity:\"");
        result.Length.Should().Be(7);
        Explainer.Tokenize(result.Query, corpus.Syntax).Should().ContainSingle()
            .Which.Should().Be(("lity:", false));
    }

    [Fact]
    public void Compiler_PerSlotQualityOnly_KeepsClassAnchorAndAddsPropertyBlock()
    {
        var corpus = Corpus();
        var result = new PoeRegexCompiler(corpus).Compile(new QuerySpecification
        {
            ItemClass = "Ring",
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        tokens.Should().HaveCount(2);
        tokens[0].Phrase.Should().StartWith(": ");
        ItemPropertyTerms.HasQualityAlternative(tokens[0].Phrase).Should().BeFalse();
        tokens[1].Should().Be(("lity:", false));
        Matches(tokens[0].Phrase, "Item Class: Rings").Should().BeTrue();
        Matches(tokens[0].Phrase, "Item Class: Helmets").Should().BeFalse();
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void Compiler_ExclusionsOnlyWithGlobalQuality_KeepsExclusionsAndAddsQuality()
    {
        var corpus = Corpus();
        var result = new PoeRegexCompiler(corpus).Compile(new QuerySpecification
        {
            ExcludedModifiers = [new ModifierRequirement("Strength1")],
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        tokens.Should().HaveCount(2);
        tokens[0].Excluded.Should().BeTrue();
        tokens[1].Should().Be(("lity:", false));
    }

    [Fact]
    public void Compiler_ExclusionsOnlyWithPerSlotQuality_KeepsAnchorExclusionsAndQuality()
    {
        var corpus = Corpus();
        var result = new PoeRegexCompiler(corpus).Compile(new QuerySpecification
        {
            ItemClass = "Ring",
            ExcludedModifiers = [new ModifierRequirement("Strength1")],
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        tokens.Should().HaveCount(3);
        tokens[0].Phrase.Should().StartWith(": ");
        ItemPropertyTerms.HasQualityAlternative(tokens[0].Phrase).Should().BeFalse();
        tokens[1].Excluded.Should().BeTrue();
        tokens[2].Should().Be(("lity:", false));
    }

    [Fact]
    public void Compiler_ExcludedOnlyClassScope_UsesPositiveComplementWithQuality()
    {
        var corpus = Corpus();
        var compiler = new PoeRegexCompiler(corpus);
        var scope = new ClassScope { Excluded = ["Bow"] };
        var withQuality = compiler.Compile(new QuerySpecification
        {
            ClassScope = scope,
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(withQuality.Query, corpus.Syntax).ToList();
        tokens.Should().ContainSingle();
        tokens[0].Excluded.Should().BeFalse();
        ItemPropertyTerms.HasQualityAlternative(tokens[0].Phrase).Should().BeTrue();
        Matches(tokens[0].Phrase, "Item Class: Bows").Should().BeFalse();
        Matches(tokens[0].Phrase, "Item Class: Rings").Should().BeTrue();
        Matches(tokens[0].Phrase, "Quality: +20%").Should().BeTrue();
        QueryShape.Validate(withQuality.Query).Should().BeEmpty();

        var withoutQuality = compiler.Compile(new QuerySpecification { ClassScope = scope });
        var plain = Explainer.Tokenize(withoutQuality.Query, corpus.Syntax).Should().ContainSingle().Subject;
        plain.Excluded.Should().BeTrue();
        plain.Phrase.Should().NotContain(ItemPropertyTerms.Quality);
    }

    [Fact]
    public void Compiler_ClassScopeWithMultipleAlternatives_GroupsThemUnderOnePrefix()
    {
        var corpus = Corpus();
        var result = new PoeRegexCompiler(corpus).Compile(new QuerySpecification
        {
            ClassScope = new ClassScope { Excluded = ["Bow"] },
            AlsoMatchQuality = true,
        });
        var phrase = Explainer.Tokenize(result.Query, corpus.Syntax).Single().Phrase;
        phrase.Should().StartWith(": (");
        // A top-level | must not let later alternatives match outside the
        // class-line prefix: e.g. "Books" must not satisfy the class scope.
        Matches(phrase, "Item Class: Expedition Logbooks").Should().BeFalse();
    }

    [Fact]
    public void PasteComposer_QualityIsPerSlotAndNeverSoftensAnchorOrExternalTerms()
    {
        var corpus = Corpus();
        var result = new PasteComposer(corpus).Compose(
        [
            new PasteSlotCriterion(
                "Ring", [new ModifierRequirement("IncreasedLife6")], "ring",
                AlsoMatchQuality: true),
            new PasteSlotCriterion(
                "Amulet", [new ModifierRequirement("Strength1")], "amulet"),
        ],
            [new ModifierRequirement("Dexterity1")],
            keywords: ["Item Class: Rings"]);

        result.Anchor.Should().NotContain(ItemPropertyTerms.Quality);
        result.Groups.Should().HaveCount(2);
        var ring = result.Groups.Single(g => g.TargetClasses.Contains("Ring"));
        var amulet = result.Groups.Single(g => g.TargetClasses.Contains("Amulet"));
        ItemPropertyTerms.HasQualityAlternative(ring.Token).Should().BeTrue();
        ItemPropertyTerms.HasQualityAlternative(amulet.Token).Should().BeFalse();
        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        var keyword = tokens.Single(t => t.Phrase.Contains("Item Class: Rings", StringComparison.Ordinal));
        ItemPropertyTerms.HasQualityAlternative(keyword.Phrase).Should().BeFalse();
        tokens.Where(t => t.Excluded).Should().ContainSingle()
            .Which.Phrase.Should().NotContain(ItemPropertyTerms.Quality);
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void PasteComposer_QualityOnlySlot_IsClassScopedAndEnrolled()
    {
        var corpus = Corpus();
        var composer = new PasteComposer(corpus);

        var single = composer.Compose(
            [new PasteSlotCriterion("Ring", [], "ring", AlsoMatchQuality: true)], []);
        single.Anchor.Should().Be(": Ri");
        single.Groups.Should().ContainSingle()
            .Which.Token.Should().Be("lity:");
        single.Query.Should().Be("\": Ri\" \"lity:\"");

        var two = composer.Compose(
        [
            new PasteSlotCriterion("Ring", [], "ring", AlsoMatchQuality: true),
            new PasteSlotCriterion("Amulet", [], "amulet", AlsoMatchQuality: true),
        ], []);
        two.Anchor.Should().Be(": (Am|Ri)");
        two.Groups.Should().ContainSingle()
            .Which.Token.Should().Be("lity:");
        two.Query.Should().Be("\": (Am|Ri)\" \"lity:\"");

        var mixed = composer.Compose(
        [
            new PasteSlotCriterion("Ring", [], "ring", AlsoMatchQuality: true),
            new PasteSlotCriterion(
                "Amulet", [new ModifierRequirement("Strength1")], "amulet"),
        ], []);
        mixed.Anchor.Should().Be(": (Am|Ri)");
        var ringGroup = mixed.Groups.Single(g => g.TargetClasses.Contains("Ring"));
        ringGroup.Token.Should().Be(": (Am)|lity:");
        var amuletGroup = mixed.Groups.Single(g => g.TargetClasses.Contains("Amulet"));
        ItemPropertyTerms.HasQualityAlternative(amuletGroup.Token).Should().BeFalse();
    }

    [Fact]
    public void PasteComposer_NoSlotsHasNoQualityBlock()
    {
        var corpus = Corpus();
        var result = new PasteComposer(corpus).Compose([], []);

        result.Query.Should().BeEmpty();
        result.Anchor.Should().BeEmpty();
        result.Groups.Should().BeEmpty();
    }

    [Fact]
    public void ItemPropertyTerms_AddRemoveAndNormalizeAreIdempotent()
    {
        ItemPropertyTerms.AddQualityAlternative(": Bow")
            .Should().Be(": Bow|lity:");
        ItemPropertyTerms.AddQualityAlternative(": Bow|lity:")
            .Should().Be(": Bow|lity:");
        ItemPropertyTerms.HasQualityAlternative(": Bow|lity:").Should().BeTrue();
        ItemPropertyTerms.IsQualityOnly("lity:").Should().BeTrue();
        ItemPropertyTerms.IsQualityOnly("Quality:").Should().BeTrue();
        ItemPropertyTerms.IsQualityOnly(": Bow|lity:").Should().BeFalse();

        ItemPropertyTerms.TryRemoveQualityAlternative(": (Bow|Crossbow)|lity:", out var remaining)
            .Should().BeTrue();
        remaining.Should().Be(": (Bow|Crossbow)");
        ItemPropertyTerms.TryRemoveQualityAlternative(": Bow", out _).Should().BeFalse();

        ItemPropertyTerms.NormalizeQualityAlias("Quality:").Should().Be("lity:");
        ItemPropertyTerms.NormalizeQualityAlias("frag|Quality:").Should().Be("frag|lity:");
        ItemPropertyTerms.NormalizeQualityAlias("Quality: +20%").Should().Be("Quality: +20%");
    }
}
