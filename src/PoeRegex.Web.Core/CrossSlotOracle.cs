using System.Text.RegularExpressions;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Explain;

namespace PoeRegex.Web.Core;

/// <summary>One synthetic item probe used to compare two combined queries.</summary>
public sealed record CrossSlotProbe(string Label, IReadOnlyList<string> Lines);

/// <summary>First synthetic item where a candidate query disagrees with the standard query.</summary>
public sealed record CrossSlotMismatch(
    CrossSlotProbe Probe, bool Expected, bool Actual);

/// <summary>
/// Final-query correctness oracle for the combined optimizer. It builds a
/// small set of realistic items from every slot's catalog family (all tiers,
/// including overlapping and worse tiers) and requires a candidate query to
/// agree with the standard composed query on every probe. A shorter
/// representation that changes a match verdict is rejected.
/// </summary>
public sealed class CrossSlotOracle
{
    private readonly IReadOnlyList<CrossSlotProbe> _probes;
    private readonly QuerySyntax _syntax;

    private CrossSlotOracle(IReadOnlyList<CrossSlotProbe> probes, QuerySyntax syntax)
    {
        _probes = probes;
        _syntax = syntax;
    }

    public int ProbeCount => _probes.Count;

    public IReadOnlyList<CrossSlotProbe> Probes => _probes;

    public static CrossSlotOracle Build(
        EngineService engine,
        IEnumerable<(string Label, string ClassId, IReadOnlyList<WantedMod> Includes, bool MatchAll)> slots) =>
        Build(engine, slots.Select(s => (s.Label, s.ClassId, s.Includes, s.MatchAll, false)));

    public static CrossSlotOracle Build(
        EngineService engine,
        IEnumerable<(string Label, string ClassId, IReadOnlyList<WantedMod> Includes, bool MatchAll, bool AlsoMatchQuality)> slots)
    {
        var probes = new List<CrossSlotProbe>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var classNames = engine.Classes.ToDictionary(
            c => c.Id, c => c.Name, StringComparer.Ordinal);

        void Add(string label, params string[] lines)
        {
            var key = string.Join("\u0001", lines);
            if (seen.Add(key)) probes.Add(new CrossSlotProbe(label, lines));
        }

        var slotList = slots.ToList();
        // Low-roll probes catch a representation that silently drops a
        // min/max filter or clamps a range; skip them for unfiltered scopes
        // to keep the first combined compile fast.
        var lowProbes = slotList.Any(slot => slot.Includes.Any(p => HasFilter(engine, p, slot.ClassId)));
        foreach (var slot in slotList)
        {
            if (!classNames.TryGetValue(slot.ClassId, out var className)) continue;
            var classLine = $"Item Class: {className}";
            Add($"{slot.Label}: plain", classLine);

            var pickLines = new List<string>();
            var pickLowLines = new List<string>();
            foreach (var pick in slot.Includes)
            {
                var family = engine.FamilyFor(pick, slot.ClassId);
                if (family is not null)
                {
                    // Every tier of the pick's family: positives, overlapping
                    // siblings, and worse/better tiers all have to keep the
                    // same verdict after representation selection. Low rolls
                    // are separate probes so a dropped minimum is visible.
                    foreach (var tier in family.Tiers)
                    {
                        var mod = tier.Anchor;
                        AddModProbes(classLine, $"{slot.Label}: {tier.Name}", mod, lowProbes);
                    }
                }

                var representative = RepresentativeMod(engine, pick, slot.ClassId);
                if (representative is null) continue;
                var repLines = LinesForMod(representative, low: false);
                if (repLines.Count == 0) continue;
                AddModProbes(classLine, $"{slot.Label}: pick {pick.ModId}", representative, lowProbes);
                pickLines.AddRange(repLines);
                if (lowProbes)
                    pickLowLines.AddRange(LinesForMod(representative, low: true));
            }

            if (pickLines.Count > 0)
            {
                Add($"{slot.Label}: all picks", [classLine, .. pickLines]);
                if (lowProbes)
                    Add($"{slot.Label}: all picks low", [classLine, .. pickLowLines]);
            }

            // A quality-enabled slot also matches an otherwise plain item with
            // a Quality line; probe it so a candidate that drops the property
            // alternative fails the oracle.
            if (slot.AlsoMatchQuality)
            {
                Add($"{slot.Label}: quality", classLine, "Quality: +20%");
                if (pickLines.Count > 0)
                    Add($"{slot.Label}: quality picks",
                        [classLine, "Quality: +20%", .. pickLines]);
            }
        }

        return new CrossSlotOracle(probes, engine.Syntax);

        void AddModProbes(string classLine, string label, ModEntry mod, bool includeLow)
        {
            var high = LinesForMod(mod, low: false);
            if (high.Count > 0) Add(label, [classLine, .. high]);
            if (!includeLow) return;
            var low = LinesForMod(mod, low: true);
            if (low.Count > 0 && !low.SequenceEqual(high, StringComparer.Ordinal))
                Add($"{label} (low)", [classLine, .. low]);
        }
    }

    private static bool HasFilter(EngineService engine, WantedMod pick, string classId)
    {
        if (pick.MinValue is null && pick.MaxValue is null) return false;
        var span = engine.NumericRange(
            pick with { MinValue = null, MaxValue = null }, classId);
        if (span is null) return true;
        const double eps = 1e-9;
        return (pick.MinValue is { } min && min > span.Min + eps) ||
               (pick.MaxValue is { } max && max < span.Max - eps);
    }

    public bool Equivalent(string expected, string candidate) =>
        FirstMismatch(expected, candidate) is null;

    public CrossSlotMismatch? FirstMismatch(string expected, string candidate)
    {
        if (string.Equals(expected, candidate, StringComparison.Ordinal)) return null;
        var expectedMatcher = PreparedQuery.Create(expected, _syntax);
        var actualMatcher = PreparedQuery.Create(candidate, _syntax);
        foreach (var probe in _probes)
        {
            var expectedMatch = expectedMatcher.Matches(probe.Lines);
            var actualMatch = actualMatcher.Matches(probe.Lines);
            if (expectedMatch != actualMatch)
                return new CrossSlotMismatch(probe, expectedMatch, actualMatch);
        }
        return null;
    }

    /// <summary>Same token semantics as <see cref="ItemMatcher"/>, prepared once per query.</summary>
    private sealed class PreparedQuery
    {
        private readonly bool _empty;
        private readonly IReadOnlyList<(Regex? Regex, bool Excluded)> _tokens;

        private PreparedQuery(bool empty, IReadOnlyList<(Regex?, bool)> tokens)
        {
            _empty = empty;
            _tokens = tokens;
        }

        public static PreparedQuery Create(string query, QuerySyntax syntax)
        {
            if (string.IsNullOrWhiteSpace(query)) return new PreparedQuery(true, []);
            var tokens = new List<(Regex?, bool)>();
            foreach (var (phrase, excluded) in Explainer.Tokenize(query, syntax))
            {
                Regex? regex = null;
                try
                {
                    regex = new Regex(phrase, RegexOptions.IgnoreCase);
                }
                catch (ArgumentException)
                {
                    // A non-regex-safe phrase never matches, matching ItemMatcher.
                }
                tokens.Add((regex, excluded));
            }
            return new PreparedQuery(false, tokens);
        }

        public bool Matches(IReadOnlyList<string> lines)
        {
            if (_empty) return false;
            foreach (var (regex, excluded) in _tokens)
            {
                var hit = regex is not null && lines.Any(line => regex.IsMatch(line));
                if (excluded == hit) return false;
            }
            return true;
        }
    }

    private static readonly Regex FirstRoll = new(
        @"[-+]?\d+(?:\.\d+)?", RegexOptions.CultureInvariant);

    private static IReadOnlyList<string> LinesForMod(ModEntry mod, bool low)
    {
        if (mod.StatLines.Count == 0) return [];
        var lines = new List<string>(mod.StatLines.Count + 1)
        {
            ItemTextParser.CatalogModHeader(mod),
        };
        foreach (var stat in mod.StatLines)
        {
            var advanced = AdvancedStatLine.For(stat);
            lines.Add(low && stat.MinValue < stat.MaxValue
                ? LowRollLine(stat, advanced) ?? advanced
                : advanced);
        }
        return lines;
    }

    private static string? LowRollLine(StatLineEntry stat, string advanced)
    {
        var match = FirstRoll.Match(advanced);
        if (!match.Success) return null;
        var text = stat.MinValue.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);
        if (match.Value.StartsWith('+') && !text.StartsWith('+')) text = "+" + text;
        return advanced[..match.Index] + text + advanced[(match.Index + match.Length)..];
    }

    private static ModEntry? RepresentativeMod(
        EngineService engine, WantedMod pick, string classId)
    {
        if (pick.IsRawText) return null;
        if (engine.FindMod(pick.ModId) is { } anchor) return anchor;
        if (pick.RangeModIds is { Count: > 0 } rangeIds)
        {
            foreach (var id in rangeIds)
                if (engine.FindMod(id) is { } ranged) return ranged;
        }
        if (pick.VariantModIds is { Count: > 0 } variantIds)
        {
            foreach (var id in variantIds)
                if (engine.FindMod(id) is { } variant) return variant;
        }
        if (pick.IsNamePick)
        {
            var family = engine.FamilyFor(pick, classId);
            if (family is not null)
            {
                var names = pick.Names ?? [];
                var tier = family.Tiers.FirstOrDefault(t =>
                    names.Contains(t.Name, StringComparer.Ordinal));
                if (tier is not null) return tier.Anchor;
            }
        }
        return null;
    }
}
