using PoeRegex.Core.Compilation;

namespace PoeRegex.Core.Tests;

public class ClassScopeTests
{
    private static PoeRegexCompiler Compiler() => new(RealCatalog.Corpus());

    [Fact]
    public void IncludeScope_EmitsOneClassAnchorBlock()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            ClassScope = new ClassScope { Included = ["Bow", "Crossbow"] },
        });

        result.Query.Should().StartWith("\": .*Bow\"");
        result.Query.Should().NotContain("\"!:");
    }

    [Fact]
    public void ExcludeScope_EmitsClassExclusion()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            ClassScope = new ClassScope { Excluded = ["Bow", "Crossbow"] },
        });

        result.Query.Should().Be("\"!: .*Bow\"");
    }

    [Fact]
    public void IncludesWinWhenBothListsArePresent()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            ClassScope = new ClassScope
            {
                Included = ["Helmet"],
                Excluded = ["Bow", "Crossbow"],
            },
        });

        result.Query.Should().Be("\": Hel\"");
        result.Query.Should().NotContain("Bow");
    }

    [Fact]
    public void UnknownClass_IsDiagnosedAndSkipped()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            ClassScope = new ClassScope { Included = ["Not A Class"] },
        });

        result.Query.Should().BeEmpty();
        result.Diagnostics.Should().Contain(d => d.Code == "unresolved-class");
    }

    [Fact]
    public void EmptyScope_EmitsNoClassBlock()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            IncludedModifiers = [new ModifierRequirement("PhysicalDamage1")],
        });

        result.Query.Should().NotStartWith("\":");
    }

    [Fact]
    public void ClassScope_IsIgnoredBesideSingleClassAnchor()
    {
        var result = Compiler().Compile(new QuerySpecification
        {
            ItemClass = "Helmet",
            ClassScope = new ClassScope { Excluded = ["Bow"] },
        });

        result.Query.Should().Be("\": Hel\"");
        result.Diagnostics.Should().Contain(d => d.Code == "class-scope-ignored");
    }
}
