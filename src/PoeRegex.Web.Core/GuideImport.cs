using System.Text;
using System.Text.RegularExpressions;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;

namespace PoeRegex.Web.Core;

public enum GuideBranchKind
{
    Fragment,
    AffixName,
    Family,
    MultiFamily,
    External,
    AnyOf,
    Exclusion,
    Property,
    Dropped,
}

public sealed record GuideCandidate(string Key, string Label);

/// <summary>One top-level guide-filter branch and how it was mapped.</summary>
public sealed record GuideBranch(
    int Index,
    string Text,
    GuideBranchKind Kind,
    IReadOnlyList<GuideCandidate> Candidates,
    IReadOnlyList<string> Selected,
    IReadOnlyList<WantedMod> Picks,
    string? Note,
    string? ExternalTerm = null);

public sealed record GuideImportResult(
    ReconstructedWorkbench? Workbench,
    IReadOnlyList<GuideBranch> Branches,
    IReadOnlyList<string> Warnings,
    string? CompiledQuery)
{
    public bool Ok => Workbench?.Ok == true;
    public int Mapped => Branches.Count(b => b.Picks.Count > 0);
    public int External => Branches.Count(b =>
        b.Kind is GuideBranchKind.External or GuideBranchKind.AnyOf or GuideBranchKind.Exclusion);
    public int Dropped => Branches.Count(b => b.Kind == GuideBranchKind.Dropped);
    public int Properties => Branches.Count(b => b.Kind == GuideBranchKind.Property);
}

/// <summary>
/// Best-effort build-guide filter extraction. Branches are regex fragments
/// (the game's search semantics), not only exact table fragments. Exact names
/// and table fragments keep their pick identity; anything else is matched
/// against family display text and tier text, with multi-select reconciliation.
/// Class/rarity/base filters that cannot be built as catalog picks are kept as
/// imported external terms instead of being silently dropped.
/// </summary>
public sealed class GuideImportService(
    EngineService engine,
    QueryReconstructionService reconstruction)
{
    public GuideImportResult Import(
        string input,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? overrides = null)
    {
        var warnings = new List<string>();
        var (line, lineWarning) = ExtractFilter(input);
        if (lineWarning is not null) warnings.Add(lineWarning);

        if (line.Length == 0)
            return Empty(warnings, "No guide filter found.");

        if (line.StartsWith(": ", StringComparison.Ordinal))
        {
            // Explicit class anchors are a later slice; do not silently attach
            // the picks to the wrong scope.
            warnings.Add("Class anchors are not applied in guide import yet; importing globally.");
            var separator = line.IndexOf('|');
            line = separator >= 0 ? line[(separator + 1)..] : "";
            if (line.Length == 0)
                return Empty(warnings, "The guide filter only contained a class anchor.");
        }

        var groups = ParseGroups(line);
        var positiveGroups = groups.Count(g => !g.Excluded);
        if (positiveGroups > 1)
            warnings.Add("Multiple positive groups are combined as any-of in this slice.");

        var branches = new List<GuideBranch>();
        var index = 0;
        foreach (var group in groups)
        {
            if (group.Excluded)
            {
                var pattern = NormalizeGuideTerm(group.Text.TrimStart('!', '-').Trim());
                branches.Add(new GuideBranch(index++, group.Text,
                    GuideBranchKind.Exclusion, [], [], [], "excluded from results", pattern));
                continue;
            }
            var anyOfGroup = group.Branches.Count > 1;
            foreach (var raw in group.Branches)
            {
                var text = raw.Trim();
                if (text.Length == 0) continue;
                branches.Add(ResolveBranch(index++, text, overrides, anyOfGroup));
            }
        }

        var picks = new List<WantedMod>();
        var anyOfPicks = new List<WantedMod>();
        var excludes = new List<string>();
        var externalIncludes = new List<string>();
        var alsoMatchQuality = false;
        foreach (var branch in branches)
        {
            if (branch.Kind == GuideBranchKind.Property)
            {
                if (ItemPropertyTerms.IsQualityFragment(branch.ExternalTerm ?? branch.Text))
                    alsoMatchQuality = true;
                continue;
            }
            if (branch.Kind == GuideBranchKind.Exclusion)
            {
                var pattern = branch.ExternalTerm ?? NormalizeGuideTerm(branch.Text.TrimStart('!', '-').Trim());
                if (pattern.Length > 0)
                {
                    var encoded = RawExclusion.Encode(pattern);
                    if (!excludes.Contains(encoded, StringComparer.Ordinal))
                        excludes.Add(encoded);
                }
                continue;
            }
            if (branch.Kind == GuideBranchKind.External && branch.ExternalTerm is { Length: > 0 } term)
            {
                if (!externalIncludes.Contains(term, StringComparer.Ordinal))
                    externalIncludes.Add(term);
                continue;
            }
            if (branch.Kind == GuideBranchKind.AnyOf && branch.ExternalTerm is { Length: > 0 } anyTerm)
            {
                var raw = new WantedMod(RawText.Encode(anyTerm));
                if (!anyOfPicks.Any(p => p.SamePick(raw)))
                    anyOfPicks.Add(raw);
                continue;
            }
            foreach (var pick in branch.Picks)
                if (!picks.Any(p => p.SamePick(pick)))
                    picks.Add(pick);
        }
        // Custom text alternatives compile after the mod alternatives. OR order
        // is immaterial in-game and this keeps app-string reconstruction stable.
        foreach (var pick in anyOfPicks)
            if (!picks.Any(p => p.SamePick(pick)))
                picks.Add(pick);

        if (picks.Count == 0 && excludes.Count == 0 && externalIncludes.Count == 0 &&
            !alsoMatchQuality)
        {
            warnings.Add("No guide branches mapped to a mod family or imported item filter.");
            return new GuideImportResult(null, branches, warnings, null);
        }

        var slot = new ReconstructedSlot("global", "", picks, false, alsoMatchQuality);
        var workbench = new ReconstructedWorkbench(
            true, "simple", [slot], excludes, externalIncludes, [], warnings);
        return new GuideImportResult(
            workbench, branches, warnings, workbench.Recompile(engine));
    }

    private static GuideImportResult Empty(List<string> warnings, string reason)
    {
        warnings.Add(reason);
        return new GuideImportResult(null, [], warnings, null);
    }

    private GuideBranch ResolveBranch(
        int index, string text, IReadOnlyDictionary<int, IReadOnlyList<string>>? overrides,
        bool anyOfGroup)
    {
        var display = text;
        var externalKind = anyOfGroup ? GuideBranchKind.AnyOf : GuideBranchKind.External;
        if (ItemPropertyTerms.IsQualityFragment(text))
        {
            return new GuideBranch(index, display, GuideBranchKind.Property,
                [], [], [], "matches any item with Quality", ItemPropertyTerms.Quality);
        }
        if (text.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
        {
            var classFilter = reconstruction.NormalizeClassFilter(text);
            if (classFilter is not null)
            {
                return new GuideBranch(index, display, externalKind,
                    [], [], [], "class filter imported as a raw term", classFilter);
            }
            text = text[2..].Trim();
        }

        if (IsExternalLiteral(text) || IsStandaloneRarityTerm(text))
        {
            return new GuideBranch(index, display, externalKind,
                [], [], [], "imported as a raw item filter", text);
        }

        if (text.StartsWith('!') || text.StartsWith('-'))
        {
            var pattern = NormalizeGuideTerm(text.TrimStart('!', '-').Trim());
            return new GuideBranch(index, display, GuideBranchKind.Exclusion,
                [], [], [], "excluded from results", pattern);
        }

        var exactNames = reconstruction.Families
            .Where(f => !f.IsDesecrated)
            .SelectMany(f => f.Tiers.Select(t => (Family: f, Tier: t)))
            .Where(x => string.Equals(x.Tier.Name, text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (exactNames.Count > 0)
        {
            var chosen = exactNames
                .OrderBy(x => ModFamilies.IsCommon(x.Family) ? 0 : 1)
                .ThenBy(x => x.Family.Key, StringComparer.Ordinal)
                .First();
            var pick = reconstruction.AttachRangeMetadata(
                new WantedMod(chosen.Tier.Anchor.Id, Names: [chosen.Tier.Name]),
                null, chosen.Family, chosen.Tier);
            return new GuideBranch(index, text, GuideBranchKind.AffixName,
                [], [chosen.Family.Key], [pick], null);
        }

        var scored = MatchFamilies(reconstruction.Families, text);
        if (scored.Count > 0)
        {
            var top = scored[0].Score;
            var candidates = new List<GuideCandidate>();
            // Two families can share a display label (the global and weapon
            // minion-skill families both read "+ to Level of all Minion
            // Skills"). Keep one candidate per label so the picker never shows
            // the same choice twice.
            var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var scoredFamily in scored.Where(x => x.Score >= top - 15))
            {
                var label = NormalizeLabel(scoredFamily.Family.DisplayText);
                if (label.Length == 0 || !labels.Add(label)) continue;
                candidates.Add(new GuideCandidate(
                    scoredFamily.Family.Key, scoredFamily.Family.DisplayText));
                if (candidates.Count >= 12) break;
            }

            var selected = ResolveSelection(index, candidates, scored, overrides);
            if (selected.Count == 0)
            {
                return new GuideBranch(index, text, GuideBranchKind.MultiFamily,
                    candidates, [], [], "no family selected");
            }

            var picks = selected
                .Select(key => reconstruction.Families.First(f => f.Key == key).Pick())
                .ToList();
            var kind = candidates.Count > 1
                ? GuideBranchKind.MultiFamily
                : GuideBranchKind.Family;
            var note = candidates.Count > 1
                ? $"regex matched {candidates.Count} families; select one or more"
                : null;
            return new GuideBranch(index, text, kind, candidates, selected, picks, note);
        }

        // A branch that does not match the display corpus can still be an
        // exact precomputed table fragment or name.
        if (reconstruction.TryResolveGuideTerm(text, out var fallbackPicks, out _) &&
            fallbackPicks.Count > 0)
        {
            if (fallbackPicks.All(p => p.IsRawText))
            {
                var term = RawText.Decode(fallbackPicks[0].ModId);
                return new GuideBranch(index, display, externalKind,
                    [], [], [], "imported as a raw term", term);
            }
            var kind = fallbackPicks.All(p => p.IsNamePick)
                ? GuideBranchKind.AffixName
                : GuideBranchKind.Fragment;
            return new GuideBranch(index, text, kind, [], [], fallbackPicks, null);
        }

        if (reconstruction.MatchesKnownItemText(text))
        {
            return new GuideBranch(index, display, externalKind,
                [], [], [], "imported as a raw term", text);
        }

        return new GuideBranch(index, display, GuideBranchKind.Dropped,
            [], [], [],
            "not a known item line (base/vendor names are not mapped yet); verify the regex in game");
    }

    private string NormalizeGuideTerm(string term)
    {
        var classFilter = reconstruction.NormalizeClassFilter(term);
        if (classFilter is not null) return classFilter;
        return term.StartsWith("s:", StringComparison.OrdinalIgnoreCase)
            ? term[2..].Trim()
            : term;
    }

    private static readonly HashSet<string> StandaloneRarityTerms =
        new(StringComparer.OrdinalIgnoreCase) { "normal", "magic", "rare", "unique" };

    private static bool IsStandaloneRarityTerm(string term) =>
        StandaloneRarityTerms.Contains(term.Trim());

    private static bool IsExternalLiteral(string term) =>
        term.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("BaseType:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("Base Type:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("Item Level:", StringComparison.OrdinalIgnoreCase) ||
        term.StartsWith("Requires:", StringComparison.OrdinalIgnoreCase);

    private static List<string> ResolveSelection(
        int index,
        IReadOnlyList<GuideCandidate> candidates,
        IReadOnlyList<(ModFamily Family, int Score)> scored,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? overrides)
    {
        if (overrides is not null && overrides.TryGetValue(index, out var requested))
        {
            var valid = requested
                .Where(key => candidates.Any(c => string.Equals(c.Key, key, StringComparison.Ordinal)))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return valid;
        }

        // Default to the common families near the top score. This makes a
        // branch like `i.+res` select the resistance families together, while
        // a clear winner like `i.+mov` selects one family. Only families that
        // survived label de-duplication can be selected.
        var candidateKeys = candidates
            .Select(c => c.Key)
            .ToHashSet(StringComparer.Ordinal);
        var ordered = scored
            .Where(x => candidateKeys.Contains(x.Family.Key))
            .ToList();
        if (ordered.Count == 0) return [];
        var top = ordered[0].Score;
        var common = ordered
            .Where(x => x.Score >= top - 15 && ModFamilies.IsCommon(x.Family))
            .Select(x => x.Family.Key)
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToList();
        return common.Count > 0 ? common : [ordered[0].Family.Key];
    }

    private static string NormalizeLabel(string label) =>
        Regex.Replace(label.Trim(), @"\s+", " ");

    private static List<(ModFamily Family, int Score)> MatchFamilies(
        IReadOnlyList<ModFamily> families, string query)
    {
        var matcher = new GuideMatcher(query);
        var scored = new List<(ModFamily Family, int Score)>();
        foreach (var family in families)
        {
            var score = 0;
            if (matcher.Matches(family.DisplayText)) score = Math.Max(score, 70);
            foreach (var tier in family.Tiers)
            {
                if (tier.Name.Length > 0)
                {
                    if (string.Equals(tier.Name, query, StringComparison.OrdinalIgnoreCase))
                        score = Math.Max(score, 90);
                    else if (matcher.Matches(tier.Name))
                        // A partial name hit (e.g. "mov" inside "Unmoving") is
                        // weaker than a stat-text hit; otherwise "mov" would
                        // prefer an armour suffix over Movement Speed.
                        score = Math.Max(score, 35);
                }
                foreach (var line in tier.DisplayLines)
                    if (line.Length > 0 && matcher.Matches(line))
                        score = Math.Max(score, 60);
                foreach (var line in tier.SearchText.Split('\n'))
                    if (line.Length > 0 && matcher.Matches(line))
                        score = Math.Max(score, 45);
            }
            if (score == 0) continue;
            if (ModFamilies.IsCommon(family)) score += 5;
            scored.Add((family, score));
        }
        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => ModFamilies.IsCommon(x.Family) ? 0 : 1)
            .ThenBy(x => x.Family.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Regex matcher for guide semantics; falls back to a literal.</summary>
    private sealed class GuideMatcher
    {
        private readonly Regex? _regex;
        private readonly string _literal;

        public GuideMatcher(string query)
        {
            _literal = query;
            try
            {
                _regex = new Regex(
                    query,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException)
            {
                _regex = null;
            }
        }

        public bool Matches(string text)
        {
            if (_regex is null)
                return text.Contains(_literal, StringComparison.OrdinalIgnoreCase);
            try
            {
                return _regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }

    private static (string Line, string? Warning) ExtractFilter(string input)
    {
        var lines = input.Replace("\r", "").Split('\n')
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();
        if (lines.Count == 0) return ("", null);
        var line = lines.Count == 1
            ? lines[0]
            : lines.OrderByDescending(x => x.Count(c => c == '|'))
                .ThenByDescending(x => x.Length)
                .First();
        var warning = lines.Count > 1
            ? $"Used one filter line from {lines.Count} lines: {line}"
            : null;

        line = line.Trim();
        foreach (var prefix in new[]
                 {
                     "filter:", "search:", "regex:", "query:", "guide:",
                 })
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                line = line[prefix.Length..].Trim();
                break;
            }
        }
        foreach (var bullet in new[] { "- ", "* ", "• " })
        {
            if (line.StartsWith(bullet, StringComparison.Ordinal))
            {
                line = line[bullet.Length..].Trim();
                break;
            }
        }
        return (line, warning);
    }

    private sealed record GuideGroup(
        bool Excluded, string Text, IReadOnlyList<string> Branches);

    /// <summary>
    /// Parse quoted/negative groups. A line without quotes or a leading ! is
    /// one positive group (the unquoted guide convention); otherwise groups
    /// are separated by whitespace and their internals are never split by the
    /// outer | scanner.
    /// </summary>
    private static List<GuideGroup> ParseGroups(string line)
    {
        if (!line.Contains('"') && !line.Contains('`') && !line.TrimStart().StartsWith('!'))
        {
            var branches = SplitBranches(line);
            return [new GuideGroup(false, line, branches)];
        }

        var groups = new List<GuideGroup>();
        var i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;

            var excluded = false;
            if (line[i] == '!')
            {
                excluded = true;
                i++;
                if (i >= line.Length) break;
            }

            if (line[i] is '"' or '`')
            {
                var quote = line[i++];
                var sb = new StringBuilder();
                while (i < line.Length && line[i] != quote)
                {
                    if (line[i] == '\\' && i + 1 < line.Length)
                    {
                        sb.Append(line[i++]);
                        sb.Append(line[i++]);
                        continue;
                    }
                    sb.Append(line[i++]);
                }
                if (i < line.Length) i++;
                var content = sb.ToString();
                if (content.StartsWith('!'))
                {
                    excluded = true;
                    content = content[1..];
                }
                groups.Add(new GuideGroup(
                    excluded,
                    excluded ? "!" + content : content,
                    excluded ? [] : SplitBranches(content)));
                continue;
            }

            if (line[i] == '(')
            {
                var start = i;
                var depth = 0;
                var inClass = false;
                while (i < line.Length)
                {
                    var ch = line[i++];
                    if (ch == '\\') { i++; continue; }
                    if (inClass)
                    {
                        if (ch == ']') inClass = false;
                        continue;
                    }
                    if (ch == '[') inClass = true;
                    else if (ch == '(') depth++;
                    else if (ch == ')')
                    {
                        depth--;
                        if (depth == 0) break;
                    }
                }
                var content = line[start..i];
                groups.Add(new GuideGroup(
                    excluded,
                    excluded ? "!" + content : content,
                    excluded ? [] : SplitBranches(content)));
                continue;
            }

            var tokenStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            var token = line[tokenStart..i];
            groups.Add(new GuideGroup(
                excluded,
                excluded ? "!" + token : token,
                excluded ? [] : SplitBranches(token)));
        }
        return groups;
    }

    /// <summary>Split on top-level | only; leave groups/classes/escapes intact.</summary>
    private static List<string> SplitBranches(string text)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        var inClass = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\') { i++; continue; }
            if (inClass)
            {
                if (ch == ']') inClass = false;
                continue;
            }
            switch (ch)
            {
                case '[': inClass = true; break;
                case '(': depth++; break;
                case ')': if (depth > 0) depth--; break;
                case '|' when depth == 0:
                    result.Add(text[start..i]);
                    start = i + 1;
                    break;
            }
        }
        result.Add(text[start..]);
        return result.Where(x => x.Length > 0).ToList();
    }
}
