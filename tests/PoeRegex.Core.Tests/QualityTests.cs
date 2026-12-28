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
    public void Compiler_AddsQualityToEveryPositiveBlockAndKeepsExclusionsNegative()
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
            ExcludedModifiers = [new ModifierRequirement("IncreasedLife1")],
            Keywords = ["ilvl:60"],
            AlsoMatchQuality = true,
        });

        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        var positive = tokens.Where(t => !t.Excluded).ToList();
        positive.Should().HaveCountGreaterThanOrEqualTo(5);
        positive.Should().OnlyContain(t =>
            ItemPropertyTerms.HasQualityAlternative(t.Phrase));
        tokens.Where(t => t.Excluded).Should().OnlyContain(t =>
            !ItemPropertyTerms.HasQualityAlternative(t.Phrase) &&
            !t.Phrase.Contains(ItemPropertyTerms.Quality, StringComparison.Ordinal));

        result.Diagnostics.Should().NotContain(d => d.Code == "query-shape");
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void Compiler_QualityOnly_EmitsTheStandalonePropertyBlock()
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
    public void Compiler_ExclusionsOnlyWithQuality_KeepsExclusionsAndAddsQuality()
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
    public void PasteComposer_AddsQualityToAnchorGroupsKeywordsAndExclusions()
    {
        var corpus = Corpus();
        var result = new PasteComposer(corpus).Compose(
        [
            new PasteSlotCriterion("Ring", [new ModifierRequirement("IncreasedLife6")], "ring"),
            new PasteSlotCriterion("Amulet", [new ModifierRequirement("Strength1")], "amulet"),
        ],
            [new ModifierRequirement("Dexterity1")],
            keywords: ["Item Class: Rings"],
            alsoMatchQuality: true);

        result.Anchor.Should().Contain(ItemPropertyTerms.Quality);
        result.Groups.Should().HaveCount(2);
        result.Groups.Should().OnlyContain(g =>
            ItemPropertyTerms.HasQualityAlternative(g.Token));
        var tokens = Explainer.Tokenize(result.Query, corpus.Syntax).ToList();
        tokens.Where(t => !t.Excluded).Should().OnlyContain(t =>
            ItemPropertyTerms.HasQualityAlternative(t.Phrase));
        tokens.Where(t => t.Excluded).Should().ContainSingle()
            .Which.Phrase.Should().NotContain(ItemPropertyTerms.Quality);
        QueryShape.Validate(result.Query).Should().BeEmpty();
    }

    [Fact]
    public void PasteComposer_NoSlotsWithQuality_EmitsQualityOnly()
    {
        var corpus = Corpus();
        var result = new PasteComposer(corpus).Compose([], [], alsoMatchQuality: true);

        result.Query.Should().Be("\"lity:\"");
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
