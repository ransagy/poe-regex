using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Search;

namespace PoeRegex.Web.Core;

/// <summary>
/// Shared min-value capability rules. The data build uses the same probe to
/// precompute the table the browser reads.
/// </summary>
public static class MinCapability
{
    /// <summary>
    /// Cheap catalog-only gate: plain pick, one stat line, a value to
    /// threshold, and every family variant sharing that shape.
    /// </summary>
    public static bool MayAcceptMin(WantedMod pick, Func<string, ModEntry?> findMod)
    {
        var ids = pick.IsNamePick
            ? pick.RangeModIds
            : pick.VariantModIds is { Count: > 0 } ? pick.VariantModIds : [pick.ModId];
        if (ids is not { Count: > 0 }) return false;
        foreach (var id in ids)
        {
            var mod = findMod(id);
            if (mod is not { StatLines.Count: 1 }) return false;
            if (!mod.StatLines[0].Pattern.Contains(SuffixIndex.DigitPlaceholder)) return false;
        }
        return true;
    }

    /// <summary>
    /// The exact probe: a minimum changes the compiled fragment only when the
    /// base and min=1 queries differ.
    /// </summary>
    public static bool Probe(
        PoeRegexCompiler compiler, Func<string, ModEntry?> findMod,
        WantedMod pick, string? itemClass)
    {
        if (!MayAcceptMin(pick, findMod)) return false;
        var baseQuery = compiler.Compile(Spec(pick, itemClass, null)).Query;
        // A minimum below the tier's own floor cannot change the text. Probe
        // inside the tier so broad 1-2 and 120-139 fragments both answer
        // honestly instead of treating every tier as non-thresholdable.
        var anchor = findMod(pick.ModId);
        var min = 1.0;
        if (anchor?.StatLines.FirstOrDefault() is { } line)
            min = line.MinValue >= line.MaxValue
                ? line.MinValue
                : Math.Min(line.MaxValue, line.MinValue + 1);
        var minQuery = compiler.Compile(Spec(pick, itemClass, min)).Query;
        return !string.Equals(baseQuery, minQuery, StringComparison.Ordinal);
    }

    private static QuerySpecification Spec(
        WantedMod pick, string? itemClass, double? minValue)
    {
        if (pick.IsNamePick && pick.RangeModIds is { Count: > 0 })
        {
            var names = pick.Requirements().ToList();
            var groups = new List<IReadOnlyList<ModifierRequirement>> { names };
            var effectiveMin = minValue ?? pick.MinValue;
            var effectiveMax = pick.MaxValue;
            if (effectiveMin is not null || effectiveMax is not null)
            {
                groups.Add([new ModifierRequirement(
                    pick.ModId, effectiveMin, MaxValue: effectiveMax,
                    RangeModIds: pick.RangeModIds)]);
            }
            return new QuerySpecification
            {
                ItemClass = itemClass,
                RequiredGroups = groups,
                AllowOverflow = true,
            };
        }

        return new QuerySpecification
        {
            ItemClass = itemClass,
            IncludedModifiers = pick.Requirements()
                .Select(r => minValue is { } min ? r with { MinValue = min } : r)
                .ToList(),
            AllowOverflow = true,
        };
    }
}
