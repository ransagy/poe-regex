using System.Text.Json;
using System.Text.RegularExpressions;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;

namespace PoeRegex.Data.Build.Tests;

public class QualityCorpusTests
{
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(
                    directory.FullName, "data", "catalogs", "poe2.catalog.json")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("repository root not found");
    }

    [Fact]
    public void UniversalLines_ModelQualityText()
    {
        EngineCorpus.UniversalLines.Should().Contain(
            ["Quality: +20%", "Quality: +10%", "Quality: +17%"]);
        var qualityLines = EngineCorpus.UniversalLines
            .Where(line => line.StartsWith("Quality:", StringComparison.Ordinal))
            .ToList();
        qualityLines.Should().HaveCountGreaterThanOrEqualTo(3);
        foreach (var line in qualityLines)
            Regex.IsMatch(line, ItemPropertyTerms.Quality, RegexOptions.IgnoreCase)
                .Should().BeTrue($"'{ItemPropertyTerms.Quality}' must match modeled line '{line}'");
    }

    [Theory]
    [InlineData("poe2")]
    [InlineData("poe1")]
    public void ShippedFragments_AvoidQualityLines(string game)
    {
        var root = RepoRoot();
        var table = JsonSerializer.Deserialize<FragmentTable>(
            File.ReadAllText(Path.Combine(
                root, "data", "catalogs", $"{game}.fragments.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var qualityLines = EngineCorpus.UniversalLines
            .Where(line => line.StartsWith("Quality:", StringComparison.Ordinal))
            .ToList();
        var failures = new List<string>();
        void CheckScope(string scope, IReadOnlyDictionary<string, string> map)
        {
            foreach (var (pattern, fragment) in map)
            {
                foreach (var line in qualityLines)
                {
                    if (!Regex.IsMatch(line, fragment,
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                        continue;
                    failures.Add(
                        $"{scope}/{pattern.Replace('\u0001', '#')}: '{fragment}' hits '{line}'");
                    break;
                }
            }
        }

        CheckScope("global", table.Global);
        foreach (var (cls, map) in table.ByClass)
            CheckScope(cls, map);

        failures.Take(20).Should().BeEmpty(
            $"{failures.Count} fragment(s) match a Quality property line");
    }
}
