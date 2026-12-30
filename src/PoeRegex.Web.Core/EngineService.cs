using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Explain;
using PoeRegex.Core.Search;

namespace PoeRegex.Web.Core;

/// <summary>
/// In-process data + compile service for the web workbench (PoE2 and PoE1). Built once
/// (singleton) and shared: loads the embedded poe2 catalog, builds the
/// suffix-index corpus, and exposes classes, mod search, compile, explain,
/// and validate. No I/O, no network — WASM-safe.
/// </summary>
public sealed class EngineService
{
    private EngineCorpus _corpus = null!;
    private PoeRegexCompiler _compiler = null!;
    private CompactionEngine _compaction = null!;
    private Explainer _explainer = null!;
    private Lazy<HashSet<string>> _playableClassIds = null!;
    private readonly ConcurrentDictionary<(string Query, string? ItemClass), ExplainResult> _explainCache = new();
    private readonly ConcurrentDictionary<(string PickKey, string? ItemClass), bool> _minCapable = new();
    private readonly ConcurrentDictionary<(WantedMod Pick, string? Class), Lazy<IReadOnlyList<string>>> _pickTerms = new();
    private readonly ConcurrentDictionary<(WantedMod Pick, string? Class), Lazy<IReadOnlyList<WantedMod>>> _pickCandidates = new();
    private readonly ConcurrentDictionary<(WantedMod Pick, string? Class), Lazy<WantedMod?>> _collapsedNameRanges = new();
    private readonly ConcurrentDictionary<(WantedMod Pick, string? Class), Lazy<(double? Min, double? Max)>> _normalizedFilters = new();
    private readonly ConcurrentDictionary<(string FamilyKey, string Tiers, string? Class, double? Min, double? Max), Lazy<bool>> _tierExclusive = new();
    private ConcurrentDictionary<string, Lazy<bool>> _allOfFeasible = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<WantedMod>>> _optimizedPicks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<WantedMod>> _normalizedAnyOfPicks =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<IReadOnlyList<WantedMod>>>> _candidateSetCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<CrossSlotOracle>> _crossSlotOracles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<string?>> _excludeFragments = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Exclusion, string? Class), Lazy<string?>> _excludeClaims = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<ModEntry>> _modsByClass = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<ModEntry>> _modsByClassSet = new(StringComparer.Ordinal);
    private ConcurrentDictionary<string, Lazy<CompileResult>> _compileCache = new(StringComparer.Ordinal);
    private ConcurrentDictionary<string, Lazy<MultiPasteResult>> _combineCache = new(StringComparer.Ordinal);
    private ConcurrentDictionary<(WantedMod Pick, string? Class), Lazy<IReadOnlyList<ValueInterval>>> _pickIntervals = new();
    private readonly ConcurrentDictionary<(string Family, string Tier, string? Class, bool Up), bool> _tierRangeExact = new();
    private readonly ConcurrentDictionary<(string Family, string Tier, string? Class, bool Up), Lazy<WantedMod?>> _bestTierPicks = new();
    private readonly ConcurrentDictionary<(WantedMod Pick, string? Class), bool> _canonicalTierPicks = new();
    private ConcurrentDictionary<(string ModId, string? Class), Lazy<ModFamily?>> _familyByMod = new();
    private PasteComposer _pasteComposer = null!;
    private volatile IReadOnlyList<ItemClassEntry>? _playableClasses;
    private volatile IReadOnlyList<ItemClassEntry>? _inGameClasses;
    private volatile IReadOnlyList<ModEntry>? _playableMods;
    private volatile IReadOnlyList<ModFamily>? _allGearFamilies;
    private volatile IReadOnlyDictionary<string, ModFamily>? _allGearFamilyIndex;

    public EngineService() : this(new GameData(new EmbeddedCatalogSource().Load()))
    {
    }

    public EngineService(GameData data)
    {
        LoadGame(data);
    }

    public string GameId => _corpus.Catalog.Game;

    /// <summary>The loaded game's query dialect.</summary>
    public QuerySyntax Syntax => _corpus.Syntax;

    /// <summary>Replace the loaded game in place; the web shell holds one service.</summary>
    public void LoadGame(GameData data)
    {
        _corpus = new EngineCorpus(data.Catalog, data.Fragments, data.Vendor, data.Safety);
        _compaction = new CompactionEngine(_corpus);
        _compiler = new PoeRegexCompiler(_corpus, _compaction);
        _explainer = new Explainer(_corpus);
        _pasteComposer = new PasteComposer(_corpus, _compaction, validateRecall: false);
        _compileCache = new(StringComparer.Ordinal);
        _combineCache = new(StringComparer.Ordinal);
        _pickIntervals = new();
        _familyByMod = new();
        _playableClassIds = new Lazy<HashSet<string>>(() =>
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mod in _corpus.Mods)
                foreach (var cls in mod.Classes)
                    ids.Add(cls);
            return ids;
        });
        _explainCache.Clear();
        _minCapable.Clear();
        _pickTerms.Clear();
        _pickCandidates.Clear();
        _collapsedNameRanges.Clear();
        _normalizedFilters.Clear();
        _tierExclusive.Clear();
        _allOfFeasible = new(StringComparer.Ordinal);
        _optimizedPicks.Clear();
        _candidateSetCache.Clear();
        _crossSlotOracles.Clear();
        _tierRangeExact.Clear();
        _bestTierPicks.Clear();
        _canonicalTierPicks.Clear();
        _excludeFragments.Clear();
        _excludeClaims.Clear();
        _modsByClass.Clear();
        _modsByClassSet.Clear();
        _playableClasses = null;
        _inGameClasses = null;
        _playableMods = null;
        _allGearFamilies = null;
        _allGearFamilyIndex = null;
        _warmedValueScopes.Clear();
        _valuePathReady = false;
        _vendorLoadTask = null;
    }

    public string DataVersion => _corpus.Catalog.DataVersion;

    public bool DataReady => _corpus.HasPrecomputedFragments;

    public string? FragmentDataVersion => _corpus.PrecomputedDataVersion;

    public string TargetModel => _corpus.PrecomputedTargetModel ?? FragmentTable.AdvancedRanges;

    /// <summary>Documented global unresolved reason for a catalog pattern.</summary>
    public string? GlobalUnresolvedReason(string pattern) =>
        _corpus.PrecomputedUnresolvedReason(pattern, null);

    public IReadOnlyList<ItemClassEntry> Classes => _corpus.Catalog.ItemClasses;

    public bool HasClass(string? classId) => _corpus.FindItemClass(classId) is not null;

    public IReadOnlyList<ModEntry> ModsForPattern(string pattern) =>
        _corpus.ModsWithPattern(pattern);

    public string ClassNamePrefix(string classId) => _corpus.ClassNamePrefix(classId);

    /// <summary>Regex fragment for a single-class query anchor (may use wildcards).</summary>
    public string ClassNameAnchor(string classId) => _corpus.ClassNameAnchor(classId);

    public IEnumerable<(string Pattern, string Fragment, string? Class)> PrecomputedFragments() =>
        _corpus.PrecomputedFragments();

    /// <summary>Classes referenced by at least one mod (hides flasks, currency, gems...).</summary>
    public IReadOnlyList<ItemClassEntry> PlayableClasses() =>
        _playableClasses ??= Classes
            .Where(c => _playableClassIds.Value.Contains(c.Id))
            .ToList();

    /// <summary>
    /// Base types with no in-game presence yet (maintainer-confirmed), plus
    /// datamined leftovers — excluded from pickers, but the catalog still
    /// carries them. Not listed: `Warstaff`, whose poe2 export entry carries
    /// the Quarterstaves class (38 released quarterstaff bases).
    /// </summary>
    public static IReadOnlySet<string> NotInGameClassIds => GameItemClasses.NotInGame;

    /// <summary>Playable classes actually in the game (picker scope).</summary>
    public IReadOnlyList<ItemClassEntry> InGameClasses() =>
        _inGameClasses ??= PlayableClasses()
            .Where(c => _corpus.IsInGameClass(c.Id))
            .ToList();

    /// <summary>Mods for one class, or the union across several (deduped by id, first wins).</summary>
    public IReadOnlyList<ModEntry> ModsForClasses(IEnumerable<string> classIds)
    {
        var ids = classIds.Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0) return [];
        if (ids.Count == 1) return ModsForClass(ids[0]);
        return _modsByClassSet.GetOrAdd(
            string.Join('\u0001', ids),
            _ => ModSearch.MergeMods(ids.Select(ModsForClass).ToList()));
    }

    public IReadOnlyList<ModEntry> ModsForClass(string classId) =>
        _modsByClass.GetOrAdd(
            classId,
            id => _corpus.Mods
                .Where(m => m.Classes.Contains(id, StringComparer.Ordinal))
                .ToList());

    /// <summary>Union of mods across every in-game class (global scope).</summary>
    public IReadOnlyList<ModEntry> PlayableMods() =>
        _playableMods ??= ModSearch.MergeMods(
            InGameClasses().Select(c => ModsForClass(c.Id)));

    /// <summary>All-gear families: the union view the global picker is built from.</summary>
    private IReadOnlyList<ModFamily> AllGearFamilies() =>
        _allGearFamilies ??= ModFamilies.CachedGroup(PlayableMods(), union: true);

    private IReadOnlyDictionary<string, ModFamily> AllGearFamilyIndex() =>
        _allGearFamilyIndex ??= ModFamilies.IndexOf(AllGearFamilies());

    /// <summary>
    /// Workbench exclusions are either catalog mod ids or normal-tier affix
    /// names; both survive a save/load, while a retired id does not.
    /// </summary>
    public bool IsKnownExclusion(string value)
    {
        if (FindMod(value) is not null) return true;
        _exclusionNames ??= PlayableMods()
            .Select(mod => mod.Name)
            .OfType<string>()
            .Where(name => name.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        return _exclusionNames.Contains(value);
    }

    private HashSet<string>? _exclusionNames;

    /// <summary>
    /// Resolve a pasted `Item Class:` value to a catalog class id, matching
    /// the plural display name first (e.g. `Crossbows`), then the id.
    /// </summary>
    public string? ResolveClassId(string? itemClassText)
    {
        if (string.IsNullOrWhiteSpace(itemClassText)) return null;
        var t = itemClassText.Trim();
        return _corpus.Catalog.ItemClasses.FirstOrDefault(c =>
                c.Name.Equals(t, StringComparison.OrdinalIgnoreCase))?.Id
            ?? _corpus.Catalog.ItemClasses.FirstOrDefault(c =>
                c.Id.Equals(t, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    /// <summary>A catalog mapping outcome: mod ids plus whether the match is approximate.</summary>
    public sealed record ModMapping(IReadOnlyList<string> ModIds, bool Approximate);

    /// <summary>
    /// Map a canonical pasted mod line to catalog mod ids: digit-normalize
    /// and look up the pattern, scope to the item class when known, then keep
    /// candidates whose value span covers every displayed roll and whose
    /// catalog range line repeats the paste's bracketed `(lo-hi)` pairs.
    /// Exact match first; when empty, a tight spaceless fallback covers
    /// internal/external spacing differences between game text and catalog
    /// lines (e.g. `Light Radius` vs `LightRadius`), flagged approximate.
    /// When still empty, a word-stem fallback covers wording differences from
    /// the same renderer behavior (e.g. `Leeches 5.1% ... as Mana` vs
    /// `ManaLeech 6% ...`), also flagged approximate.
    /// Lines from mod generations absent from the catalog (implicits) map nowhere.
    /// </summary>
    public ModMapping MapLineToMods(
        string? classId, string canonicalLine, IReadOnlyList<double> rolls,
        IReadOnlyList<(double Lo, double Hi)>? ranges = null)
    {
        var rs = ranges ?? [];
        var pattern = CatalogLineNormalizer.Normalize(canonicalLine);
        var exact = FilterMappingCandidates(classId, pattern, rolls, rs);
        if (exact.Count > 0) return new ModMapping(exact, Approximate: false);
        // Decimal stats use two placeholders in catalog patterns (0.17 ->
        // \x01.\x01), while the legacy normalizer collapses them to one.
        // Try the renderer's digit-run shape before falling back to fuzzy
        // matching so decimal lines stay exact.
        var digitPattern = CatalogLineNormalizer.NormalizeDigitRuns(canonicalLine);
        if (!string.Equals(digitPattern, pattern, StringComparison.Ordinal))
        {
            var exactDigits = FilterMappingCandidates(classId, digitPattern, rolls, rs);
            if (exactDigits.Count > 0) return new ModMapping(exactDigits, Approximate: false);
        }
        var compact = Compact(pattern);
        var spaceless = FilterCandidates(_corpus.Mods
            .Where(m => m.Source is not ("augment" or "bonded"))
            .Where(m => m.StatLines.Any(s => Compact(s.Pattern) == compact))
            .Where(m => classId is null || m.Classes.Contains(classId, StringComparer.Ordinal))
            .Select(m => m.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal),
            rolls, rs, id => _corpus.FindMod(id)?.StatLines
                .FirstOrDefault(s => Compact(s.Pattern) == compact));
        if (spaceless.Count > 0) return new ModMapping(spaceless, Approximate: true);
        var stems = WordStemGroups(canonicalLine);
        var wordy = FilterCandidates(_corpus.Mods
            .Where(m => m.Source is not ("augment" or "bonded"))
            .Where(m => classId is null || m.Classes.Contains(classId, StringComparer.Ordinal))
            .Where(m => m.StatLines.Any(s => StemsMatch(stems, Compact(s.Pattern))))
            .Select(m => m.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal),
            rolls, rs, id => _corpus.FindMod(id)?.StatLines
                .FirstOrDefault(s => StemsMatch(stems, Compact(s.Pattern))));
        return new ModMapping(wordy, Approximate: true);
    }

    private static string Compact(string pattern) =>
        pattern.Replace(" ", "").ToLowerInvariant();

    /// <summary>Lowercase letter-words of length ≥ 4, each with plural/verb-s alternatives.</summary>
    private static IReadOnlyList<string[]> WordStemGroups(string line)
    {
        var words = Regex.Matches(line.ToLowerInvariant(), @"[a-z]{4,}")
            .Select(m => m.Value).Distinct().ToList();
        var out_ = new List<string[]>();
        foreach (var w in words)
        {
            var alts = new List<string> { w };
            if (w.Length > 5 && w.EndsWith('s')) alts.Add(w[..^1]);
            if (w.Length > 6 && w.EndsWith("es")) alts.Add(w[..^2]);
            out_.Add(alts.ToArray());
        }
        return out_;
    }

    private static bool StemsMatch(IReadOnlyList<string[]> groups, string compactPattern) =>
        groups.Count > 0 && groups.All(g =>
            g.Any(a => compactPattern.Contains(a, StringComparison.Ordinal)));

    private IReadOnlyList<string> FilterMappingCandidates(
        string? classId, string pattern, IReadOnlyList<double> rolls,
        IReadOnlyList<(double Lo, double Hi)> ranges)
    {
        var candidates = _corpus.ModsWithPattern(pattern)
            .Where(m => m.Source is not ("augment" or "bonded"))
            .ToList();
        if (classId is not null)
            candidates = candidates
                .Where(m => m.Classes.Contains(classId, StringComparer.Ordinal)).ToList();
        var ids = candidates.Select(m => m.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal);
        return FilterCandidates(ids, rolls, ranges, id => _corpus.FindMod(id)?.StatLines
            .FirstOrDefault(s => s.Pattern == pattern));
    }

    /// <summary>
    /// Keep candidates whose range pairs match the advanced display first,
    /// then use the displayed rolls only to narrow further. Ranges are the
    /// authoritative advanced-text evidence: they survive reversed rolls
    /// (`10(15-10)`) and renderer min/max quirks. The displayed roll is
    /// rounded, so when ranges are present allow half a display unit of
    /// tolerance (`8` against a `7.9` catalog max). When no candidate
    /// survives a pass, keep the previous list: text matched across renderer
    /// quirks beats a hard rejection.
    /// </summary>
    private IReadOnlyList<string> FilterCandidates(
        IEnumerable<string> ids, IReadOnlyList<double> rolls,
        IReadOnlyList<(double Lo, double Hi)> ranges,
        Func<string, StatLineEntry?> matchingLine)
    {
        var list = ids.ToList();
        if (list.Count == 0) return list;

        if (ranges.Count > 0)
        {
            var kept = new List<string>();
            foreach (var id in list)
            {
                var stat = matchingLine(id);
                if (stat is null) { kept.Add(id); continue; }
                var pairs = ParseRangePairs(stat.RangeLine);
                if (pairs.Count != ranges.Count) { kept.Add(id); continue; }
                if (PairsEqual(pairs, ranges)) kept.Add(id);
            }
            if (kept.Count > 0) list = kept;
        }

        if (rolls.Count > 0)
        {
            var tolerance = ranges.Count > 0 ? 0.5 : 0;
            var rolled = list.Where(id =>
            {
                var mod = _corpus.FindMod(id);
                if (mod is null) return false;
                var lo = mod.StatLines.Min(s => s.MinValue);
                var hi = mod.StatLines.Max(s => s.MaxValue);
                return rolls.All(r => r >= lo - tolerance && r <= hi + tolerance);
            }).ToList();
            if (rolled.Count > 0) list = rolled;
        }
        return list;
    }

    /// <summary>`lo–hi` pairs of a catalog range line, in order.</summary>
    private static IReadOnlyList<(double Lo, double Hi)> ParseRangePairs(string rangeLine)
    {
        var pairs = new List<(double Lo, double Hi)>();
        foreach (Match m in Regex.Matches(rangeLine,
                     @"(\d+(?:\.\d+)?)\s*[-\u2013\u2014]\s*(\d+(?:\.\d+)?)"))
        {
            if (double.TryParse(m.Groups[1].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var lo) &&
                double.TryParse(m.Groups[2].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var hi))
                pairs.Add((lo, hi));
        }
        return pairs;
    }

    private static bool PairsEqual(
        IReadOnlyList<(double Lo, double Hi)> a, IReadOnlyList<(double Lo, double Hi)> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Lo == p.Second.Lo && p.First.Hi == p.Second.Hi);

    public ModEntry? FindMod(string id) => _corpus.FindMod(id);

    public CompileResult Compile(
        IEnumerable<ModifierRequirement> includes,
        IEnumerable<ModifierRequirement> excludes,
        string? itemClass = null,
        IEnumerable<string>? keywords = null,
        bool allowOverflow = false,
        IEnumerable<IEnumerable<ModifierRequirement>>? requiredGroups = null,
        ClassScope? classScope = null,
        bool alsoMatchQuality = false)
    {
        var included = includes.ToList();
        var excluded = excludes.ToList();
        var keywordList = keywords?.ToList() ?? [];
        var groups = requiredGroups?
            .Select(g => (IReadOnlyList<ModifierRequirement>)g.ToList()).ToList() ?? [];
        var key = CompileKey(
            included, excluded, keywordList, groups, itemClass, allowOverflow, classScope,
            alsoMatchQuality);
        return _compileCache.GetOrAdd(
            key,
            _ => new Lazy<CompileResult>(() => _compiler.Compile(new QuerySpecification
            {
                ItemClass = itemClass,
                ClassScope = classScope,
                IncludedModifiers = included,
                RequiredGroups = groups,
                ExcludedModifiers = excluded,
                Keywords = keywordList,
                AlsoMatchQuality = alsoMatchQuality,
                AllowOverflow = allowOverflow,
            }))).Value;
    }

    private static string CompileKey(
        IReadOnlyList<ModifierRequirement> includes,
        IReadOnlyList<ModifierRequirement> excludes,
        IReadOnlyList<string> keywords,
        IReadOnlyList<IReadOnlyList<ModifierRequirement>> requiredGroups,
        string? itemClass,
        bool allowOverflow,
        ClassScope? classScope,
        bool alsoMatchQuality) =>
        (itemClass is null ? "\0" : "\u0001" + itemClass) + "\u0001" +
        (allowOverflow ? "1" : "0") + "\u0001" +
        (alsoMatchQuality ? "1" : "0") + "\u0001" +
        string.Join("\u0003", includes.Select(RequirementKey)) + "\u0004" +
        string.Join("\u0003", excludes.Select(RequirementKey)) + "\u0004" +
        string.Join("\u0003", keywords) + "\u0004" +
        string.Join("\u0005", requiredGroups.Select(
            group => string.Join("\u0003", group.Select(RequirementKey)))) + "\u0006" +
        string.Join("\u0003", classScope?.Included ?? []) + "\u0007" +
        string.Join("\u0003", classScope?.Excluded ?? []);

    private static string RequirementKey(ModifierRequirement requirement)
    {
        var min = requirement.MinValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var max = requirement.MaxValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var ids = requirement.RangeModIds is { Count: > 0 } rangeIds
            ? string.Join(",", rangeIds)
            : "";
        return (requirement.IsRegex ? "r" : "m") + (requirement.FullFamily ? "f" : "") +
               "\u0002" + requirement.Value + "\u0002" + min + "\u0002" + max + "\u0002" + ids;
    }

    private static string PickKey(WantedMod pick)
    {
        var min = pick.MinValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var max = pick.MaxValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        return pick.ModId + "\u0002" +
               string.Join(",", pick.Names ?? []) + "\u0002" +
               string.Join(",", pick.VariantModIds ?? []) + "\u0002" +
               min + "\u0002" + max + "\u0002" +
               string.Join(",", pick.RangeModIds ?? []);
    }

    private static CompileResult InvalidSelectionResult(string code, string message) =>
        new()
        {
            Query = "",
            Length = 0,
            Limit = PoeRegex.Core.Compilation.QuerySyntax.MaxCharacterLimit,
            Diagnostics =
            [
                new CompilerDiagnostic(DiagnosticLevel.Error, code, message),
            ],
        };

    /// <summary>Compiles picks the way a slot asks for them: one any-of block, or one block per pick when every pick is required.</summary>
    public CompileResult CompilePicks(
        IReadOnlyList<WantedMod> picks, IEnumerable<string> excludes, bool matchAll, string? itemClass,
        IEnumerable<string>? externalIncludes = null, ClassScope? classScope = null,
        bool alsoMatchQuality = false)
    {
        if (matchAll && picks.Count > 1 && !IsAllOfFeasible(picks, itemClass))
        {
            return InvalidSelectionResult(
                "unsatisfiable-all-of",
                "All of these picks cannot occur together on one item.");
        }
        if (!matchAll)
            picks = NormalizeSameFamilyAnyOfPicks(picks, itemClass);
        var included = new List<ModifierRequirement>();
        var requiredGroups = new List<IReadOnlyList<ModifierRequirement>>();
        if (matchAll)
        {
            foreach (var pick in picks)
            {
                if (pick.NameRangeRequirement() is { } nameRange)
                {
                    requiredGroups.Add(pick.Requirements().ToList());
                    requiredGroups.Add([nameRange]);
                }
                else
                {
                    requiredGroups.Add(pick.Requirements().ToList());
                }
            }
        }
        else if (picks.Count == 1 && picks[0].NameRangeRequirement() is { } singleNameRange)
        {
            // A single pick has no competing any-of alternative, so the name
            // and its numeric filter can be two required blocks.
            requiredGroups.Add(picks[0].Requirements().ToList());
            requiredGroups.Add([singleNameRange]);
        }
        else
        {
            foreach (var pick in picks)
            {
                if (pick.NameRangeRequirement() is not null)
                {
                    if (picks.Count > 1)
                    {
                        if (CollapseUniqueNameRange(pick, itemClass) is { } collapsed)
                        {
                            included.AddRange(collapsed.Requirements());
                            continue;
                        }
                        return InvalidSelectionResult(
                            "unexpressible-any-of-range",
                            "A name pick with a min/max cannot be combined with Any of picks unless its range is unique.");
                    }
                }
                included.AddRange(pick.Requirements());
            }
            // A name+range in a multi-pick any-of can only be expressed when
            // its clamped range collapses to one term or its stored pick was
            // already canonicalized to that range.
        }

        var result = Compile(
            included,
            excludes.Select(ExclusionRequirement),
            itemClass: itemClass,
            keywords: externalIncludes,
            allowOverflow: true,
            requiredGroups: requiredGroups.Count > 0 ? requiredGroups : null,
            classScope: classScope,
            alsoMatchQuality: alsoMatchQuality);
        if (result.Diagnostics.Any(d => d.Level == DiagnosticLevel.Error))
        {
            var error = result.Diagnostics.First(d => d.Level == DiagnosticLevel.Error);
            return InvalidSelectionResult(error.Code, error.Message);
        }
        return result;
    }

    /// <summary>The chosen picks and their compiled query after per-scope representation selection.</summary>
    public sealed record OptimizedCompileResult(
        CompileResult Result, IReadOnlyList<WantedMod> Picks);

    /// <summary>
    /// Per-scope shortest valid query. Only tier name/range representations
    /// are alternated; the candidates are already proven equivalent by the
    /// exact-tier rules. Min/max, family, plain, raw, and gated-source picks
    /// are fixed.
    /// </summary>
    public OptimizedCompileResult CompilePicksOptimized(
        IReadOnlyList<WantedMod> picks, IEnumerable<string> excludes, bool matchAll, string? itemClass,
        IEnumerable<string>? externalIncludes = null, ClassScope? classScope = null,
        bool alsoMatchQuality = false)
    {
        var excludesList = excludes.ToList();
        var externalList = externalIncludes?.ToList() ?? [];
        if (!matchAll)
            picks = NormalizeSameFamilyAnyOfPicks(picks, itemClass);
        // The picker's canonical tier pick is already the shortest proven
        // representation; skip the optimizer lookup and compile it directly.
        if (picks.Count == 1 && IsCanonicalBestTierPick(picks[0], itemClass))
        {
            var direct = CompilePicks(
                picks, excludesList, matchAll, itemClass, externalList, classScope,
                alsoMatchQuality);
            return new OptimizedCompileResult(direct, picks.ToList());
        }
        // Exclusions/keywords are additive blocks for every candidate in a
        // scope, so the shortest representation depends only on the picks.
        var selectionKey = string.Join("\u0001",
            matchAll ? "all" : "any",
            alsoMatchQuality ? "q" : "n",
            SelectionScopeKey(itemClass, classScope),
            string.Join("\u0003", picks.Select(PickSignature)));
        var bestPicks = _optimizedPicks.GetOrAdd(
            selectionKey,
            _ => new Lazy<IReadOnlyList<WantedMod>>(() =>
            {
                if (picks.All(p => PickCandidates(p, itemClass).Count <= 1) &&
                    (picks.Count <= 1 ||
                     picks.All(p => !p.IsNamePick && !p.IsTierRange)))
                    return picks.ToList();
                return OptimizePicks(
                    picks, [], matchAll, itemClass, [], classScope, alsoMatchQuality).Picks;
            })).Value;
        var result = CompilePicks(
            bestPicks, excludesList, matchAll, itemClass, externalList, classScope,
            alsoMatchQuality);
        return new OptimizedCompileResult(result, bestPicks);
    }

    private bool IsCanonicalBestTierPick(WantedMod pick, string? itemClass) =>
        _canonicalTierPicks.ContainsKey((pick, itemClass));

    private OptimizedCompileResult OptimizePicks(
        IReadOnlyList<WantedMod> picks, IReadOnlyList<string> excludes, bool matchAll,
        string? itemClass, IReadOnlyList<string> externalIncludes, ClassScope? classScope,
        bool alsoMatchQuality = false, bool allowUnion = true)
    {
        if (!matchAll)
            picks = NormalizeSameFamilyAnyOfPicks(picks, itemClass);
        var current = picks.ToList();
        var bestResult = CompilePicks(
            current, excludes, matchAll, itemClass, externalIncludes, classScope,
            alsoMatchQuality);
        IReadOnlyList<WantedMod> bestPicks = current;
        if (bestResult.Query.Length == 0 &&
            bestResult.Diagnostics.Any(d => d.Level == DiagnosticLevel.Error))
            return new(bestResult, bestPicks);
        var candidates = picks.Select(p => PickCandidates(p, itemClass)).ToList();
        if (!matchAll && picks.Count > 1)
        {
            // A multi-pick any-of cannot express name AND range unless the
            // clamped range proves unique and collapses to a single range;
            // keep the stored pick fixed here while CompilePicks handles it.
            for (var i = 0; i < picks.Count; i++)
            {
                if (picks[i].NameRangeRequirement() is null) continue;
                if (CollapseUniqueNameRange(picks[i], itemClass) is { } collapsed)
                    candidates[i] = [collapsed];
                else
                    candidates[i] = [picks[i]];
            }
        }
        if (candidates.Any(c => c.Count > 1))
        {
            var product = 1L;
            foreach (var list in candidates)
                product = Math.Min(512, product * list.Count);

            if (product <= 512)
            {
                var combo = new List<WantedMod>(candidates.Count);
                void Visit(int index)
                {
                    if (index == candidates.Count)
                    {
                        if (SamePickList(combo, current)) return;
                        var result = CompilePicks(
                            combo, excludes, matchAll, itemClass, externalIncludes, classScope,
                            alsoMatchQuality);
                        if (result.Query.Length > 0 &&
                            result.Query.Length < bestResult.Query.Length)
                        {
                            bestResult = result;
                            bestPicks = combo.ToList();
                        }
                        return;
                    }
                    foreach (var candidate in candidates[index])
                    {
                        combo.Add(candidate);
                        Visit(index + 1);
                        combo.RemoveAt(combo.Count - 1);
                    }
                }
                Visit(0);
            }
            else
            {
                // Large scopes: coordinate descent instead of an exponential walk.
                var changed = true;
                while (changed)
                {
                    changed = false;
                    for (var i = 0; i < bestPicks.Count; i++)
                    {
                        foreach (var candidate in candidates[i])
                        {
                            if (candidate.Equals(bestPicks[i])) continue;
                            var combo = bestPicks.ToList();
                            combo[i] = candidate;
                            var result = CompilePicks(
                                combo, excludes, matchAll, itemClass, externalIncludes, classScope,
                                alsoMatchQuality);
                            if (result.Query.Length > 0 &&
                                result.Query.Length < bestResult.Query.Length)
                            {
                                bestResult = result;
                                bestPicks = combo;
                                changed = true;
                                break;
                            }
                        }
                        if (changed) break;
                    }
                }
            }
        }

        if (allowUnion && !matchAll)
        {
            foreach (var alternative in UnionRangeAlternatives(picks, itemClass))
            {
                var alt = OptimizePicks(
                    alternative, excludes, matchAll, itemClass, externalIncludes, classScope,
                    alsoMatchQuality, allowUnion: false);
                if (alt.Result.Query.Length > 0 &&
                    alt.Result.Query.Length < bestResult.Query.Length)
                {
                    bestResult = alt.Result;
                    bestPicks = alt.Picks;
                }
            }
        }

        return new(bestResult, bestPicks);
    }

    /// <summary>
    /// Top per-scope candidate pick sets, used by the combined-paste beam.
    /// The current set is always a candidate; results are distinct by query
    /// and sorted by query length.
    /// </summary>
    public IReadOnlyList<OptimizedCompileResult> CompilePicksCandidateSets(
        IReadOnlyList<WantedMod> picks, IEnumerable<string> excludes, bool matchAll, string? itemClass,
        IEnumerable<string>? externalIncludes = null, ClassScope? classScope = null, int take = 4,
        bool alsoMatchQuality = false)
    {
        var excludesList = excludes.ToList();
        var externalList = externalIncludes?.ToList() ?? [];
        if (!matchAll)
            picks = NormalizeSameFamilyAnyOfPicks(picks, itemClass);
        return SelectCandidatePickSets(
                picks, matchAll, itemClass, classScope, take, alsoMatchQuality)
            .Select(set => new OptimizedCompileResult(
                CompilePicks(
                    set, excludesList, matchAll, itemClass, externalList, classScope,
                    alsoMatchQuality), set))
            .OrderBy(result => result.Result.Query.Length)
            .ThenBy(result => result.Result.Query, StringComparer.Ordinal)
            .Take(Math.Max(1, take))
            .ToList();
    }

    private IReadOnlyList<IReadOnlyList<WantedMod>> SelectCandidatePickSets(
        IReadOnlyList<WantedMod> picks, bool matchAll, string? itemClass,
        ClassScope? classScope, int take, bool alsoMatchQuality = false)
    {
        var key = string.Join("\u0001",
            matchAll ? "all" : "any",
            alsoMatchQuality ? "q" : "n",
            SelectionScopeKey(itemClass, classScope),
            take.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Join("\u0003", picks.Select(PickSignature)));
        return _candidateSetCache.GetOrAdd(
            key,
            _ => new Lazy<IReadOnlyList<IReadOnlyList<WantedMod>>>(() =>
            {
                if (picks.Count == 0) return [];
                if (picks.All(p => !p.IsNamePick && !p.IsTierRange &&
                                   PickCandidates(p, itemClass).Count <= 1))
                    return [picks.ToList()];
                return CompilePicksCandidateSetsCore(
                        picks, [], [], matchAll, itemClass, classScope, take,
                        alsoMatchQuality, allowUnion: true)
                    .Select(result => (IReadOnlyList<WantedMod>)result.Picks.ToList())
                    .ToList();
            })).Value;
    }

    private IReadOnlyList<OptimizedCompileResult> CompilePicksCandidateSetsCore(
        IReadOnlyList<WantedMod> picks, IReadOnlyList<string> excludesList,
        IReadOnlyList<string> externalList, bool matchAll, string? itemClass,
        ClassScope? classScope, int take, bool alsoMatchQuality, bool allowUnion)
    {
        var standard = CompilePicks(
            picks, excludesList, matchAll, itemClass, externalList, classScope,
            alsoMatchQuality);
        if (standard.Query.Length == 0 &&
            standard.Diagnostics.Any(d => d.Level == DiagnosticLevel.Error))
            return [];
        var candidates = picks.Select(p => PickCandidates(p, itemClass)).ToList();
        if (!matchAll && picks.Count > 1)
        {
            for (var i = 0; i < picks.Count; i++)
                if (picks[i].NameRangeRequirement() is not null)
                    candidates[i] = CollapseUniqueNameRange(picks[i], itemClass) is { } collapsed
                        ? [collapsed]
                        : [picks[i]];
        }
        var results = new List<OptimizedCompileResult>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(IReadOnlyList<WantedMod> combo)
        {
            var result = CompilePicks(
                combo, excludesList, matchAll, itemClass, externalList, classScope,
                alsoMatchQuality);
            if (result.Query.Length > 0 && seen.Add(result.Query))
                results.Add(new OptimizedCompileResult(result, combo.ToList()));
        }

        var product = 1L;
        foreach (var list in candidates)
            product = Math.Min(512, product * list.Count);

        if (product <= 512)
        {
            var combo = new List<WantedMod>(candidates.Count);
            void Visit(int index)
            {
                if (index == candidates.Count)
                {
                    Add(combo);
                    return;
                }
                foreach (var candidate in candidates[index])
                {
                    combo.Add(candidate);
                    Visit(index + 1);
                    combo.RemoveAt(combo.Count - 1);
                }
            }
            Visit(0);
        }
        else
        {
            var best = OptimizePicks(
                picks, excludesList, matchAll, itemClass, externalList, classScope,
                alsoMatchQuality);
            Add(best.Picks);
            for (var i = 0; i < best.Picks.Count; i++)
            {
                foreach (var candidate in candidates[i])
                {
                    if (candidate.Equals(best.Picks[i])) continue;
                    var combo = best.Picks.ToList();
                    combo[i] = candidate;
                    Add(combo);
                }
            }
        }

        if (allowUnion && !matchAll && picks.Count >= 2)
        {
            foreach (var alternative in UnionRangeAlternatives(picks, itemClass))
            {
                foreach (var alt in CompilePicksCandidateSetsCore(
                             alternative, excludesList, externalList, matchAll, itemClass,
                             classScope, Math.Max(take, 4), alsoMatchQuality,
                             allowUnion: false))
                {
                    if (seen.Add(alt.Result.Query)) results.Add(alt);
                }
            }
        }

        return results
            .OrderBy(result => result.Result.Query.Length)
            .ThenBy(result => result.Result.Query, StringComparer.Ordinal)
            .Take(Math.Max(1, take))
            .ToList();
    }

    private IReadOnlyList<WantedMod> PickCandidates(WantedMod pick, string? cls) =>
        _pickCandidates.GetOrAdd(
            (pick, cls),
            key => new Lazy<IReadOnlyList<WantedMod>>(
                () => ComputePickCandidates(key.Pick, key.Class))).Value;

    private IReadOnlyList<WantedMod> ComputePickCandidates(WantedMod pick, string? cls)
    {
        var fallback = new[] { pick };
        if (pick.IsRawText || pick.VariantModIds is { Count: > 0 }) return fallback;
        var info = ResolvePickTiers(pick, cls);
        if (info is null) return fallback;
        var family = info.Family;
        var tier = info.AnchorTier;
        var up = info.IsUp;
        var result = new List<WantedMod> { pick };

        var range = TierRangePick(family, tier, up);
        var names = up
            ? family.NamesFrom(tier)
            : tier.Name.Length > 0 ? [tier.Name] : [];
        var unfilteredOrNatural = (pick.MinValue is null && pick.MaxValue is null) ||
            (pick.IsTierRange &&
             FilterCoversSelectedTiers(info, pick.MinValue, pick.MaxValue));
        if (unfilteredOrNatural && names.Count > 0)
        {
            var namePick = new WantedMod(
                tier.Anchor.Id, names, RangeModIds: range?.RangeModIds);
            if (PickTerms(namePick, cls).Count > 0) result.Add(namePick);
        }

        if (pick.IsTierRange && !pick.IsNamePick && range is not null)
        {
            // The picker's range pick already equals the clamped range; no
            // need to re-prove exclusivity just to add a duplicate candidate.
            var clampedSame = range with
            {
                MinValue = pick.MinValue ?? range.MinValue,
                MaxValue = pick.MaxValue ?? range.MaxValue,
            };
            if (!pick.Equals(clampedSame) &&
                ClampedTierRangeCandidate(info, pick, cls) is { } clamped)
                result.Add(clamped);
        }
        else if (ClampedTierRangeCandidate(info, pick, cls) is { } clamped)
            result.Add(clamped);

        // A filter that still covers every roll of the selected tiers adds
        // no constraint; dropping it restores the shorter name form.
        if (pick.IsNamePick &&
            (pick.MinValue is not null || pick.MaxValue is not null) &&
            FilterCoversSelectedTiers(info, pick.MinValue, pick.MaxValue))
        {
            var unfiltered = pick with { MinValue = null, MaxValue = null };
            if (PickTerms(unfiltered, cls).Count > 0) result.Add(unfiltered);
        }
        return result.Distinct().ToList();
    }

    private static bool FilterCoversSelectedTiers(
        PickTierInfo info, double? min, double? max)
    {
        if (min is null && max is null) return false;
        var sawLine = false;
        foreach (var tier in info.CoveredTiers)
        foreach (var member in tier.Members)
        foreach (var line in member.StatLines)
        {
            if (line.MaxValue < line.MinValue) return false;
            if (line.MinValue == 0 && line.MaxValue == 0) return false;
            sawLine = true;
            if (min is { } low && line.MinValue < low - 1e-9) return false;
            if (max is { } high && line.MaxValue > high + 1e-9) return false;
        }
        return sawLine;
    }

    /// <summary>
    /// Replaces any-of picks of the same family with one safe union range
    /// when the selected tiers' roll spans cannot match an unselected mod.
    /// </summary>
    private IReadOnlyList<IReadOnlyList<WantedMod>> UnionRangeAlternatives(
        IReadOnlyList<WantedMod> picks, string? cls)
    {
        if (picks.Count < 2) return [];
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < picks.Count; i++)
        {
            var pick = picks[i];
            if (pick.IsRawText || pick.VariantModIds is { Count: > 0 })
                continue;
            if (!pick.IsNamePick && !pick.IsTierRange) continue;
            var info = ResolvePickTiers(pick, cls);
            if (info is null) continue;
            if ((pick.MinValue is not null || pick.MaxValue is not null) &&
                !FilterCoversSelectedTiers(info, pick.MinValue, pick.MaxValue))
                continue;
            var key = info.Family.Key + "\u0001" + info.Family.Kind;
            if (!groups.TryGetValue(key, out var indices))
                groups[key] = indices = [];
            indices.Add(i);
        }

        var replacements = new List<(int FirstIndex, WantedMod Pick)>();
        foreach (var indices in groups.Values)
        {
            if (indices.Count < 2) continue;
            if (BuildUnionRangeReplacement(picks, indices, cls) is { } replacement)
                replacements.Add((indices.Min(), replacement));
        }
        if (replacements.Count == 0) return [];

        var result = new List<IReadOnlyList<WantedMod>>();
        foreach (var replacement in replacements)
        {
            var groupIndices = groups.Values
                .First(indices => indices.Min() == replacement.FirstIndex)
                .ToHashSet();
            result.Add(ReplaceIndices(picks, groupIndices, replacement));
        }
        if (replacements.Count > 1)
        {
            var allIndices = replacements
                .Select(r => groups.Values.First(indices => indices.Min() == r.FirstIndex))
                .SelectMany(indices => indices)
                .ToHashSet();
            result.Add(ReplaceIndices(picks, allIndices,
                replacements.Select(r => (r.FirstIndex, r.Pick)).ToList()));
        }
        return result;
    }

    private static IReadOnlyList<WantedMod> ReplaceIndices(
        IReadOnlyList<WantedMod> picks, HashSet<int> remove,
        (int FirstIndex, WantedMod Pick) replacement) =>
        ReplaceIndices(picks, remove, [replacement]);

    private static IReadOnlyList<WantedMod> ReplaceIndices(
        IReadOnlyList<WantedMod> picks, HashSet<int> remove,
        IReadOnlyList<(int FirstIndex, WantedMod Pick)> replacements)
    {
        var byIndex = replacements.ToDictionary(x => x.FirstIndex, x => x.Pick);
        var result = new List<WantedMod>(picks.Count);
        for (var i = 0; i < picks.Count; i++)
        {
            if (byIndex.TryGetValue(i, out var added)) result.Add(added);
            if (!remove.Contains(i)) result.Add(picks[i]);
        }
        return result;
    }

    private WantedMod? BuildUnionRangeReplacement(
        IReadOnlyList<WantedMod> picks, IReadOnlyList<int> indices, string? cls)
    {
        PickTierInfo? first = null;
        var coveredIndices = new HashSet<int>();
        foreach (var index in indices)
        {
            var info = ResolvePickTiers(picks[index], cls);
            if (info is null) return null;
            if (first is null) first = info;
            else if (!string.Equals(first.Family.Key, info.Family.Key, StringComparison.Ordinal) ||
                     first.Family.IsUnion != info.Family.IsUnion)
                return null;
            var familyTiers = first.Family.Tiers;
            foreach (var tier in info.CoveredTiers)
            {
                var tierIndex = -1;
                for (var i = 0; i < familyTiers.Count; i++)
                {
                    if (ReferenceEquals(familyTiers[i], tier) ||
                        (string.Equals(familyTiers[i].MergeKey, tier.MergeKey, StringComparison.Ordinal) &&
                         string.Equals(familyTiers[i].Anchor.Id, tier.Anchor.Id, StringComparison.Ordinal)))
                    {
                        tierIndex = i;
                        break;
                    }
                }
                if (tierIndex < 0) return null;
                coveredIndices.Add(tierIndex);
            }
        }
        if (first is null || coveredIndices.Count == 0) return null;
        var covered = coveredIndices.OrderBy(i => i).Select(i => first.Family.Tiers[i]).ToList();
        if (!TierRangeValuesExclusive(covered, cls, null, null)) return null;
        var ids = covered
            .SelectMany(tier => tier.Members)
            .Select(member => member.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        var lines = covered
            .SelectMany(tier => tier.Members)
            .SelectMany(member => member.StatLines)
            .ToList();
        if (lines.Count == 0 || lines.Any(line => line.MaxValue < line.MinValue)) return null;
        var range = new WantedMod(
            covered[0].Anchor.Id,
            MinValue: lines.Min(line => line.MinValue),
            MaxValue: lines.Max(line => line.MaxValue),
            RangeModIds: ids);
        return PickTerms(range, cls).Count > 0 ? range : null;
    }

    private static string SelectionScopeKey(string? itemClass, ClassScope? classScope) =>
        (itemClass is null ? "\0" : "\u0001" + itemClass) + "\u0002" +
        (classScope is null || classScope.IsEmpty
            ? "\0"
            : "\u0001" + string.Join("\u0003", classScope.Included) + "\u0004" +
              string.Join("\u0003", classScope.Excluded));

    private static string ClassKey(string? cls) => cls is null ? "\0" : "\u0001" + cls;

    private static string PickSignature(WantedMod pick) =>
        string.Join("\u0004",
            pick.ModId,
            string.Join("\u0002", pick.Names ?? []),
            string.Join("\u0002", pick.VariantModIds ?? []),
            string.Join("\u0002", pick.RangeModIds ?? []),
            pick.MinValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            pick.MaxValue?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "");

    /// <summary>
    /// Any-of picks that resolve to the same stat family are a union of tier
    /// sets. Collapse mixed name/range forms into one shortest canonical form
    /// so the raw compiler and the optimizer never emit both representations
    /// side by side (for example a Fox-or-better name set plus a Falcon range).
    /// All-of is never collapsed; its picks are required together.
    /// </summary>
    private IReadOnlyList<WantedMod> NormalizeSameFamilyAnyOfPicks(
        IReadOnlyList<WantedMod> picks, string? itemClass)
    {
        if (picks.Count <= 1) return picks;
        var key = ClassKey(itemClass) + "\u0001" +
                  string.Join("\u0003", picks.Select(PickSignature));
        return _normalizedAnyOfPicks.GetOrAdd(key, _ =>
            ComputeNormalizedAnyOfPicks(picks, itemClass));
    }

    private IReadOnlyList<WantedMod> ComputeNormalizedAnyOfPicks(
        IReadOnlyList<WantedMod> picks, string? itemClass)
    {
        var groups = new Dictionary<string, List<(int Index, PickTierInfo Info)>>(StringComparer.Ordinal);
        var untouched = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < picks.Count; i++)
        {
            var pick = picks[i];
            if (pick.IsRawText) continue;
            var family = FamilyFor(pick, itemClass);
            if (family is null) continue;
            var groupKey = family.Key + "\u0001" + (family.IsUnion ? "1" : "0") +
                           "\u0001" + family.Source;
            var resolvable = pick.NameRangeRequirement() is null &&
                             pick.VariantModIds is not { Count: > 0 };
            var info = resolvable ? ResolvePickTiers(pick, itemClass) : null;
            if (info is null)
            {
                untouched.Add(groupKey);
                continue;
            }
            if (pick.IsNamePick)
            {
                if (pick.MinValue is not null || pick.MaxValue is not null)
                {
                    untouched.Add(groupKey);
                    continue;
                }
            }
            else
            {
                // Tier range picks always carry their natural min/max span.
                // A different bound is a user filter and must not be dropped.
                var natural = TierRangePick(info.Family, info.AnchorTier, info.IsUp);
                var sameBounds = natural is not null &&
                    pick.MinValue is not null && pick.MaxValue is not null &&
                    natural.MinValue is not null && natural.MaxValue is not null &&
                    Math.Abs(pick.MinValue.Value - natural.MinValue.Value) < 1e-9 &&
                    Math.Abs(pick.MaxValue.Value - natural.MaxValue.Value) < 1e-9;
                if (!sameBounds)
                {
                    untouched.Add(groupKey);
                    continue;
                }
            }
            if (!groups.TryGetValue(groupKey, out var list))
                groups[groupKey] = list = [];
            list.Add((i, info));
        }

        var replaceAt = new Dictionary<int, WantedMod>();
        var remove = new HashSet<int>();
        foreach (var (groupKey, members) in groups)
        {
            if (members.Count < 2 || untouched.Contains(groupKey)) continue;
            // Only mixed name/range representations need canonicalizing. A
            // group already expressed as one form stays exactly as stored so
            // string round-trips keep the user's chosen representation.
            if (!members.Any(member => picks[member.Index].IsNamePick) ||
                !members.Any(member => picks[member.Index].IsTierRange))
                continue;
            var family = members[0].Info.Family;
            if (members.Any(member =>
                    !ReferenceEquals(member.Info.Family, family)))
                continue;
            var covered = new HashSet<int>();
            foreach (var member in members)
            foreach (var tier in member.Info.CoveredTiers)
            {
                var index = family.Tiers.ToList().FindIndex(t => SameTier(t, tier));
                if (index >= 0) covered.Add(index);
            }
            if (covered.Count == 0) continue;

            WantedMod? replacement = null;
            if (covered.Count == 1)
            {
                var index = covered.First();
                replacement = BestTierPick(family, family.Tiers[index], up: false, itemClass);
            }
            else
            {
                var lowest = covered.Min();
                var suffix = Enumerable.Range(lowest, family.Tiers.Count - lowest)
                    .ToHashSet();
                if (covered.SetEquals(suffix))
                    replacement = BestTierPick(family, family.Tiers[lowest], up: true, itemClass);
            }
            if (replacement is null) continue;
            var firstIndex = members.Min(member => member.Index);
            replaceAt[firstIndex] = replacement;
            foreach (var member in members)
                if (member.Index != firstIndex) remove.Add(member.Index);
        }
        if (replaceAt.Count == 0) return picks;
        var result = new List<WantedMod>(picks.Count);
        for (var i = 0; i < picks.Count; i++)
        {
            if (replaceAt.TryGetValue(i, out var replacement))
                result.Add(replacement);
            else if (!remove.Contains(i))
                result.Add(picks[i]);
        }
        return result;
    }

    /// <summary>
    /// Workbench exclusions are usually catalog mod ids, but a guide import can
    /// carry a raw regex group (for example `parry|bow|scept`). The marker
    /// keeps the value round-trippable through state and lets the compiler emit
    /// the pattern verbatim instead of escaping it as a literal.
    /// </summary>
    private static ModifierRequirement ExclusionRequirement(string exclusion) =>
        RawExclusion.IsRaw(exclusion)
            ? new ModifierRequirement(RawExclusion.Decode(exclusion), IsRegex: true)
            : new ModifierRequirement(exclusion);

    /// <summary>
    /// The compiled fragment for each requirement of a pick, in compile order.
    /// The picker ruler uses this to split one any-of block into per-pick
    /// segments without re-running the whole compile pipeline.
    /// </summary>
    public IReadOnlyList<string> RequirementFragments(WantedMod pick, string? itemClass)
    {
        var fragments = new List<string>();
        foreach (var req in pick.Requirements())
        {
            if (req.IsRegex)
            {
                fragments.Add(req.Value);
                continue;
            }
            var mod = _corpus.FindMod(req.Value);
            string? fragment;
            if (mod is not null)
                fragment = _compaction.SelectFragment(req, itemClass);
            else
                fragment = Syntax.ValidateFragment(req.Value) is null
                    ? Syntax.EscapeLiteral(req.Value)
                    : null;
            if (fragment is not null) fragments.Add(fragment);
        }
        return fragments;
    }

    /// <summary>
    /// True when setting a minimum on this pick changes its compiled fragment.
    /// Name picks never carry a minimum, and a pick must have a digit in a
    /// single stat line for a threshold to be meaningful. The result is probed
    /// once per pick shape + class and cached: the picker hides the min input
    /// when it would be silently ignored (for example a resistance family whose
    /// precomputed fragment already covers every roll).
    /// </summary>
    public bool CanApplyMin(WantedMod pick, string? itemClass)
    {
        if (!MayAcceptMin(pick)) return false;
        if (pick.IsNamePick)
        {
            var nameKey = "name\u0001" + pick.ModId + "\u0001" +
                          string.Join("\u0001", pick.Names ?? []) + "\u0001" +
                          string.Join("\u0001", pick.RangeModIds ?? []);
            return _minCapable.GetOrAdd(
                (nameKey, itemClass),
                _ => MinCapability.Probe(_compiler, FindMod, pick, itemClass));
        }
        var key = FragmentTable.MinCapableKey(pick.ModId, pick.VariantModIds);
        if (_corpus.IsPrecomputedMinCapable(itemClass, key)) return true;
        return _minCapable.GetOrAdd(
            (key, itemClass),
            _ => MinCapability.Probe(_compiler, FindMod, pick, itemClass));
    }

    /// <summary>
    /// Exact capability from the shipped table, or null when the key is not
    /// present (stale/older table) so the caller can fall back to the probe.
    /// Name-plus-range picks always fall back to the live probe.
    /// </summary>
    public bool? PrecomputedMinCapability(WantedMod pick, string? itemClass)
    {
        if (!MayAcceptMin(pick)) return false;
        if (pick.IsNamePick) return null;
        var key = FragmentTable.MinCapableKey(pick.ModId, pick.VariantModIds);
        return _corpus.IsPrecomputedMinCapable(itemClass, key) ? true : null;
    }

    /// <summary>
    /// Cheap catalog-only gate: plain pick, one stat line, a value to
    /// threshold, and every family variant sharing that shape. The cached
    /// fragment probe in <see cref="CanApplyMin"/> then decides whether the
    /// minimum actually changes the compiled text.
    /// </summary>
    public bool MayAcceptMin(WantedMod pick) =>
        MinCapability.MayAcceptMin(pick, FindMod);

    /// <summary>
    /// Warm the lazy real-line corpus used by value thresholds, so the first
    /// min entry does not pay for it. Called once after the first render (and
    /// when the editing scope changes), never at startup.
    /// </summary>
    public void PrewarmValuePath(string? itemClass)
    {
        if (itemClass is null) _corpus.RealLinesGlobal();
        else _corpus.RealLinesForClass(itemClass);
        _warmedValueScopes[itemClass ?? "global"] = 1;
        _valuePathReady = true;
    }

    private volatile bool _valuePathReady;
    private readonly ConcurrentDictionary<string, byte> _warmedValueScopes = new(StringComparer.Ordinal);
    private Task<VendorCorpusFile?>? _vendorLoadTask;

    /// <summary>True once the value corpus is loaded.</summary>
    public bool ValuePathReady => _valuePathReady;

    /// <summary>True when this exact scope's real lines are already built.</summary>
    public bool IsValueScopeReady(string? itemClass) =>
        _valuePathReady && _warmedValueScopes.ContainsKey(itemClass ?? "global");

    /// <summary>
    /// Browser warm-up: load the vendor corpus through the yielding stream,
    /// then build the requested scope's real lines. Safe to call repeatedly;
    /// the corpus load is shared and the line build is a cheap cached lookup.
    /// </summary>
    public async Task PrewarmValuePathAsync(string? itemClass)
    {
        // The embedded streaming vendor corpus is PoE2's. PoE1 already owns
        // its explicit corpus on the engine instance.
        if (GameId == "poe2")
        {
            _vendorLoadTask ??= VendorCorpus.ForCurrentGameAsync();
            await _vendorLoadTask.ConfigureAwait(false);
        }
        if (itemClass is null)
            await _corpus.PrewarmGlobalLinesAsync().ConfigureAwait(false);
        else
        {
            await _corpus.PrewarmVendorByClassAsync().ConfigureAwait(false);
            _corpus.RealLinesForClass(itemClass);
        }
        _warmedValueScopes[itemClass ?? "global"] = 1;
        _valuePathReady = true;
    }

    /// <summary>Fragment one pick compiles to on its own, cached across models.</summary>
    public string? PickFragment(WantedMod pick, string? cls) =>
        PickTerms(pick, cls).FirstOrDefault();

    /// <summary>Every positive quoted fragment a pick contributes (e.g. name + range).</summary>
    public IReadOnlyList<string> PickFragments(WantedMod pick, string? cls) =>
        PickTerms(pick, cls);

    private IReadOnlyList<string> PickTerms(WantedMod pick, string? cls) =>
        _pickTerms.GetOrAdd(
            (pick, cls),
            key => new Lazy<IReadOnlyList<string>>(() => ComputePickTerms(key.Pick, key.Class))).Value;

    private IReadOnlyList<string> ComputePickTerms(WantedMod pick, string? cls)
    {
        var result = CompilePicks([pick], [], matchAll: false, itemClass: cls);
        var terms = Explainer.Tokenize(result.Query, Syntax)
            .Where(token => !token.Excluded)
            .Select(token => token.Phrase)
            .ToList();
        if (cls is not null && terms.Count > 0) terms.RemoveAt(0);
        return terms;
    }

    public string? ExcludeFragment(string exc) =>
        RawExclusion.IsRaw(exc)
            ? RawExclusion.Decode(exc)
            : _excludeFragments.GetOrAdd(
                exc,
                key => new Lazy<string?>(() => ComputeExcludeFragment(key))).Value;

    /// <summary>
    /// Canonical claim identity for an included pick in a scope: every
    /// positive quoted phrase, without the class anchor. Two mods/tiers with
    /// the same claim key compile to the same search and must share one
    /// interactive claim.
    /// </summary>
    public string? PickClaimKey(WantedMod pick, string? cls)
    {
        var terms = PickTerms(pick, cls);
        return terms.Count == 0 ? null : string.Join("\u0001", terms);
    }

    /// <summary>
    /// The discrete value spans a pick actually allows. This is the canonical
    /// interval view the picker and labels use; unlike Min/Max it keeps gaps
    /// between non-consecutive tiers.
    /// </summary>
    public IReadOnlyList<ValueInterval> PickIntervals(WantedMod pick, string? cls)
    {
        var cached = _pickIntervals.GetOrAdd(
            (pick, cls),
            key => new Lazy<IReadOnlyList<ValueInterval>>(() =>
            {
                if (key.Pick.IsRawText) return [];
                if (key.Pick.IsNamePick && key.Pick.RangeModIds is not { Count: > 0 })
                    return [];
                var requirements = key.Pick.IsNamePick
                    ? new[]
                    {
                        new ModifierRequirement(
                            key.Pick.ModId, key.Pick.MinValue, MaxValue: key.Pick.MaxValue,
                            RangeModIds: key.Pick.RangeModIds),
                    }
                    : key.Pick.Requirements().ToArray();
                var constraints = ConstraintCanonicalizer.Canonicalize(
                    requirements, key.Class, _corpus);
                return ConstraintCanonicalizer.MergeIntervals(
                    constraints.SelectMany(constraint => constraint.Intervals));
            }));
        return cached.Value;
    }

    /// <summary>The family containing this pick's anchor in the scope, if any.</summary>
    public ModFamily? FamilyFor(WantedMod pick, string? cls) =>
        _familyByMod.GetOrAdd((pick.ModId, cls), key =>
            new Lazy<ModFamily?>(() =>
            {
                if (key.Class is null)
                    return AllGearFamilyIndex().TryGetValue(key.ModId, out var allGear)
                        ? allGear
                        : null;
                var mod = FindMod(key.ModId);
                if (mod is null) return null;
                return ModFamilies.CachedGroup(ModsForClass(key.Class!))
                    .FirstOrDefault(family => family.MemberIds.Contains(mod.Id));
            })).Value;

    private sealed record PickTierInfo(
        ModFamily Family,
        ModTier AnchorTier,
        IReadOnlyList<ModTier> CoveredTiers,
        bool IsExact,
        bool IsUp);

    private static IReadOnlyList<ModTier> UpTiers(ModFamily family, ModTier tier) =>
        family.Tiers.Where(t => t.RequiredLevel >= tier.RequiredLevel).ToList();

    /// <summary>
    /// Normalizes a requested min/max to the pick's natural numeric span:
    /// bounds that add no constraint are cleared, out-of-span bounds clear
    /// the filter instead of storing an impossible or misleading value.
    /// </summary>
    public (double? Min, double? Max) NormalizeFilter(
        WantedMod pick, string? cls, double? minValue, double? maxValue)
    {
        if (minValue is null && maxValue is null) return (null, null);
        var keyPick = pick with { MinValue = minValue, MaxValue = maxValue };
        return _normalizedFilters.GetOrAdd(
            (keyPick, cls),
            key => new Lazy<(double? Min, double? Max)>(
                () => ComputeNormalizedFilter(key.Pick, key.Class))).Value;
    }

    public (double? Min, double? Max) NormalizeFilter(WantedMod pick, string? cls) =>
        NormalizeFilter(pick, cls, pick.MinValue, pick.MaxValue);

    private (double? Min, double? Max) ComputeNormalizedFilter(WantedMod pick, string? cls)
    {
        var minValue = pick.MinValue;
        var maxValue = pick.MaxValue;
        if (minValue is { } invalidMin && !WantedMod.IsValidMinValue(invalidMin))
            minValue = null;
        if (maxValue is { } invalidMax && !WantedMod.IsValidMaxValue(invalidMax))
            maxValue = null;
        if (minValue is null && maxValue is null) return (null, null);
        const double eps = 1e-9;
        if (minValue is { } min && maxValue is { } max && min > max + eps)
            return (null, null);

        var span = NumericRange(pick with { MinValue = null, MaxValue = null }, cls);
        if (span is null) return (minValue, maxValue);
        var lo = minValue;
        var hi = maxValue;
        if (lo is { } low && low <= span.Min + eps) lo = null;
        if (hi is { } high && high >= span.Max - eps) hi = null;
        if (lo is { } outsideLow && outsideLow > span.Max + eps) return (null, null);
        if (hi is { } outsideHigh && outsideHigh < span.Min - eps) return (null, null);
        if (lo is not null || hi is not null)
        {
            if (pick.IsNamePick)
            {
                if (pick.RangeModIds is not { Count: > 0 } rangeIds) return (null, null);
                var requirement = new ModifierRequirement(
                    pick.ModId, lo, MaxValue: hi, RangeModIds: rangeIds);
                var constraints = ConstraintCanonicalizer.Canonicalize(
                    [requirement], cls, _corpus);
                if (!constraints.SelectMany(constraint => constraint.Intervals).Any())
                    return (null, null);
            }
            else
            {
                var probe = pick with { MinValue = lo, MaxValue = hi };
                if (PickIntervals(probe, cls).Count == 0) return (null, null);
            }
        }
        return (lo, hi);
    }

    /// <summary>
    /// Returns the single clamped range pick equivalent to a name pick with
    /// min/max when that clamped span cannot match another same-pattern mod;
    /// null when the name is still required to disambiguate the tiers.
    /// </summary>
    public WantedMod? CollapseUniqueNameRange(WantedMod pick, string? cls) =>
        _collapsedNameRanges.GetOrAdd(
            (pick, cls),
            key => new Lazy<WantedMod?>(
                () => ComputeCollapsedNameRange(key.Pick, key.Class))).Value;

    private WantedMod? ComputeCollapsedNameRange(WantedMod pick, string? cls)
    {
        if (!pick.IsNamePick || pick.RangeModIds is not { Count: > 0 }) return null;
        if (pick.MinValue is null && pick.MaxValue is null) return null;
        var info = ResolvePickTiers(pick, cls);
        return info is null ? null : ClampedTierRangeCandidate(info, pick, cls);
    }

    private WantedMod? ClampedTierRangeCandidate(
        PickTierInfo info, WantedMod pick, string? cls)
    {
        var range = TierRangePick(info.Family, info.AnchorTier, info.IsUp);
        if (range is null) return null;
        var filtered = pick.MinValue is not null || pick.MaxValue is not null;
        var clamped = filtered
            ? range with
            {
                MinValue = pick.MinValue ?? range.MinValue,
                MaxValue = pick.MaxValue ?? range.MaxValue,
            }
            : range;
        if (!TierRangeValuesExclusive(
                info.CoveredTiers, cls, pick.MinValue, pick.MaxValue))
            return null;
        return PickTerms(clamped, cls).Count > 0 ? clamped : null;
    }

    private sealed record PickFamilyCoverage(
        ModFamily Family, Dictionary<int, IReadOnlyList<ValueInterval>?> Tiers);

    private static bool SameTier(ModTier left, ModTier right) =>
        ReferenceEquals(left, right) ||
        (string.Equals(left.MergeKey, right.MergeKey, StringComparison.Ordinal) &&
         string.Equals(left.Anchor.Id, right.Anchor.Id, StringComparison.Ordinal));

    /// <summary>
    /// True when every family's required tier and value spans have a
    /// non-empty simultaneous intersection, so an All-of selection can be
    /// satisfied by one in-game item. Raw text is left to the oracle/compiler.
    /// </summary>
    public bool IsAllOfFeasible(IReadOnlyList<WantedMod> picks, string? cls)
    {
        if (picks.Count <= 1) return true;
        var key = ClassKey(cls) + "\u0001" + string.Join("\u0003", picks.Select(PickSignature));
        return _allOfFeasible.GetOrAdd(
            key,
            _ => new Lazy<bool>(() => ComputeAllOfFeasible(picks, cls))).Value;
    }

    private bool ComputeAllOfFeasible(IReadOnlyList<WantedMod> picks, string? cls)
    {
        var groups = new Dictionary<string, List<PickFamilyCoverage>>(StringComparer.Ordinal);
        foreach (var pick in picks)
        {
            if (pick.IsRawText) continue;
            var coverage = PickCoverage(pick, cls);
            if (coverage is null) continue;
            if (coverage.Tiers.Count == 0) return false;
            var key = coverage.Family.Key + "\u0001" +
                      (coverage.Family.IsUnion ? "1" : "0") + "\u0001" +
                      coverage.Family.Source;
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = [];
            list.Add(coverage);
        }

        foreach (var list in groups.Values)
        {
            if (list.Count <= 1) continue;
            var current = list[0].Tiers;
            for (var i = 1; i < list.Count; i++)
            {
                var next = new Dictionary<int, IReadOnlyList<ValueInterval>?>();
                foreach (var (tierIndex, leftIntervals) in current)
                {
                    if (!list[i].Tiers.TryGetValue(tierIndex, out var rightIntervals))
                        continue;
                    if (!IntersectIntervals(leftIntervals, rightIntervals, out var merged))
                        continue;
                    next[tierIndex] = merged;
                }
                if (next.Count == 0) return false;
                current = next;
            }
        }
        return true;
    }

    private PickFamilyCoverage? PickCoverage(WantedMod pick, string? cls)
    {
        var family = FamilyFor(pick, cls);
        if (family is null) return null;
        var tierIndices = new List<int>();
        if (pick.VariantModIds is { Count: > 0 } variants)
        {
            for (var i = 0; i < family.Tiers.Count; i++)
                if (family.Tiers[i].MemberIds.Any(variants.Contains)) tierIndices.Add(i);
        }
        else if (ResolvePickTiers(pick, cls) is { } info)
        {
            for (var i = 0; i < family.Tiers.Count; i++)
                if (info.CoveredTiers.Any(tier => SameTier(family.Tiers[i], tier)))
                    tierIndices.Add(i);
        }
        else if (pick.IsTierRange && pick.RangeModIds is { Count: > 0 } rangeIds)
        {
            for (var i = 0; i < family.Tiers.Count; i++)
                if (family.Tiers[i].MemberIds.Any(rangeIds.Contains)) tierIndices.Add(i);
        }
        else if (pick.IsNamePick)
        {
            for (var i = 0; i < family.Tiers.Count; i++)
                if (family.Tiers[i].Name.Length > 0 &&
                    pick.Names!.Contains(family.Tiers[i].Name, StringComparer.Ordinal))
                    tierIndices.Add(i);
        }
        else if (pick.MinValue is not null || pick.MaxValue is not null)
        {
            for (var i = 0; i < family.Tiers.Count; i++) tierIndices.Add(i);
        }
        else
        {
            for (var i = 0; i < family.Tiers.Count; i++)
            {
                if (!family.Tiers[i].MemberIds.Contains(pick.ModId)) continue;
                tierIndices.Add(i);
                break;
            }
        }

        var tiers = new Dictionary<int, IReadOnlyList<ValueInterval>?>();
        foreach (var index in tierIndices)
        {
            var tier = family.Tiers[index];
            var sawNumeric = false;
            var intervals = new List<ValueInterval>();
            foreach (var member in tier.Members)
            foreach (var line in member.StatLines)
            {
                if (line.MaxValue < line.MinValue) continue;
                if (line.MinValue == 0 && line.MaxValue == 0) continue;
                sawNumeric = true;
                var lo = pick.MinValue is { } min
                    ? Math.Max(line.MinValue, min)
                    : line.MinValue;
                var hi = pick.MaxValue is { } max
                    ? Math.Min(line.MaxValue, max)
                    : line.MaxValue;
                if (hi < lo - 1e-9) continue;
                intervals.Add(new ValueInterval(lo, hi));
            }
            if (!sawNumeric)
                tiers[index] = null;
            else if (intervals.Count > 0)
                tiers[index] = ConstraintCanonicalizer.MergeIntervals(intervals);
        }
        return new PickFamilyCoverage(family, tiers);
    }

    private static bool IntersectIntervals(
        IReadOnlyList<ValueInterval>? left, IReadOnlyList<ValueInterval>? right,
        out IReadOnlyList<ValueInterval>? result)
    {
        if (left is null)
        {
            result = right;
            return true;
        }
        if (right is null)
        {
            result = left;
            return true;
        }
        var overlaps = new List<ValueInterval>();
        foreach (var a in left)
        foreach (var b in right)
        {
            var lo = Math.Max(a.Lo, b.Lo);
            var hi = Math.Min(a.Hi, b.Hi);
            if (hi >= lo - 1e-9) overlaps.Add(new ValueInterval(lo, hi));
        }
        var merged = ConstraintCanonicalizer.MergeIntervals(overlaps);
        result = merged.Count > 0 ? merged : null;
        return merged.Count > 0;
    }

    private static bool SameNameSet(IReadOnlyList<string>? left, IReadOnlyList<string> right)
    {
        if (left is null || left.Count != right.Count) return false;
        return left.OrderBy(name => name, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(name => name, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>
    /// Maps a stored pick back to its family tier selection in either a class
    /// scope or the All-gear union scope. Only exact and tier-or-better
    /// selections are resolved; arbitrary custom ranges stay fixed.
    /// </summary>
    private PickTierInfo? ResolvePickTiers(WantedMod pick, string? cls)
    {
        if (pick.IsRawText || pick.VariantModIds is { Count: > 0 }) return null;
        if (!pick.IsNamePick && !pick.IsTierRange) return null;
        var family = FamilyFor(pick, cls);
        if (family is null || family.Source is
            "desecrated" or "implicit" or "corrupted" or "augment" or "bonded")
            return null;

        if (pick.IsNamePick)
        {
            var names = pick.Names!;
            var anchor = family.Tiers.FirstOrDefault(t =>
                t.Anchor.Id == pick.ModId || t.MemberIds.Contains(pick.ModId));
            if (anchor is not null)
            {
                if (names.Count == 1 && anchor.Name.Length > 0 &&
                    string.Equals(names[0], anchor.Name, StringComparison.Ordinal))
                    return new PickTierInfo(family, anchor, [anchor], true, false);
                if (SameNameSet(names, family.NamesFrom(anchor)))
                    return new PickTierInfo(family, anchor, UpTiers(family, anchor), false, true);
            }
            var byName = family.Tiers.FirstOrDefault(t =>
                t.Name.Length > 0 && names.Count == 1 &&
                string.Equals(names[0], t.Name, StringComparison.Ordinal));
            if (byName is not null)
                return new PickTierInfo(family, byName, [byName], true, false);
            foreach (var tier in family.Tiers)
            {
                if (tier.Name.Length == 0) continue;
                if (SameNameSet(names, family.NamesFrom(tier)))
                    return new PickTierInfo(family, tier, UpTiers(family, tier), false, true);
            }
            return null;
        }

        var ids = pick.RangeModIds!.ToHashSet(StringComparer.Ordinal);
        var covered = family.Tiers
            .Where(tier => tier.MemberIds.Any(ids.Contains))
            .ToList();
        if (covered.Count == 0) return null;
        var unionIds = covered
            .SelectMany(tier => tier.Members)
            .Select(member => member.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (!ids.SetEquals(unionIds)) return null;
        if (covered.Count == 1 && ids.SetEquals(covered[0].MemberIds))
            return new PickTierInfo(family, covered[0], covered, true, false);
        var anchorTier = family.Tiers.FirstOrDefault(t => t.Anchor.Id == pick.ModId)
                         ?? covered[0];
        var up = UpTiers(family, anchorTier);
        if (ids.SetEquals(up.SelectMany(tier => tier.Members).Select(member => member.Id)))
            return new PickTierInfo(family, anchorTier, up, false, true);
        return null;
    }

    /// <summary>
    /// True when the clamped roll spans of the selected tiers cannot also
    /// belong to any other catalog mod with the same stat pattern in the
    /// scope. This is the extra condition a numeric range needs before it can
    /// stand alone in place of an affix-name pick.
    /// </summary>
    private bool TierRangeValuesExclusive(
        IReadOnlyList<ModTier> covered, string? cls, double? minValue, double? maxValue)
    {
        if (covered.Count == 0) return false;
        var firstPattern = covered
            .SelectMany(tier => tier.Members)
            .Select(member => member.StatLines.FirstOrDefault())
            .FirstOrDefault(line => line is not null)?.Pattern ?? "";
        var tierKey = string.Join(",", covered
            .Select(tier => tier.Anchor.Id)
            .OrderBy(id => id, StringComparer.Ordinal));
        return _tierExclusive.GetOrAdd(
            (firstPattern, tierKey, cls, minValue, maxValue),
            key => new Lazy<bool>(() => ComputeTierRangeValuesExclusive(
                covered, key.Class, key.Min, key.Max))).Value;
    }

    private bool ComputeTierRangeValuesExclusive(
        IReadOnlyList<ModTier> covered, string? cls, double? minValue, double? maxValue)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        string? pattern = null;
        var intervals = new List<(double Lo, double Hi)>();
        foreach (var tier in covered)
        {
            if (tier.Members.Count == 0) return false;
            foreach (var member in tier.Members)
            {
                selected.Add(member.Id);
                if (member.StatLines.Count != 1) return false;
                var line = member.StatLines[0];
                if (line.MaxValue < line.MinValue) return false;
                if (pattern is null) pattern = line.Pattern;
                else if (!string.Equals(pattern, line.Pattern, StringComparison.Ordinal))
                    return false;
                var lo = minValue is { } min ? Math.Max(line.MinValue, min) : line.MinValue;
                var hi = maxValue is { } max ? Math.Min(line.MaxValue, max) : line.MaxValue;
                if (hi < lo - 1e-9) return false;
                if (lo == 0 && hi == 0) return false;
                intervals.Add((lo, hi));
            }
        }
        if (pattern is null || intervals.Count == 0) return false;

        foreach (var mod in _corpus.ModsWithPattern(pattern))
        {
            if (cls is not null && !mod.Classes.Contains(cls, StringComparer.Ordinal))
                continue;
            if (selected.Contains(mod.Id)) continue;
            foreach (var line in mod.StatLines)
            {
                if (!string.Equals(line.Pattern, pattern, StringComparison.Ordinal))
                    continue;
                if (line.MaxValue < line.MinValue) continue;
                if (line.MinValue == 0 && line.MaxValue == 0) continue;
                foreach (var (lo, hi) in intervals)
                {
                    if (line.MinValue <= hi + 1e-9 && lo <= line.MaxValue + 1e-9)
                        return false;
                }
            }
        }
        return true;
    }

    /// <summary>Numeric span of a plain/family/tier-range pick, or null when it has no real range.</summary>
    public sealed record NumericSpan(double Min, double Max, int Precision)
    {
        public bool IsRanged => Max > Min;
    }

    /// <summary>
    /// The catalog roll span a pick can filter. A pick with a single value or
    /// no number returns null, so the workbench shows neither min nor max;
    /// a fixed-tier family that covers several values still gets a span.
    /// </summary>
    public NumericSpan? NumericRange(WantedMod pick, string? itemClass)
    {
        if (pick.IsRawText) return null;
        if (pick.IsNamePick && pick.RangeModIds is not { Count: > 0 }) return null;
        var ids = pick.RangeModIds is { Count: > 0 } rangeIds
            ? rangeIds
            : pick.VariantModIds is { Count: > 0 } variantIds
                ? variantIds
                : [pick.ModId];
        var mods = ids.Select(FindMod).Where(m => m is not null).ToList();
        if (mods.Count == 0) return null;
        var lines = mods.SelectMany(m => m!.StatLines).ToList();
        if (lines.Count == 0) return null;

        // The gate is the pick's value span, not whether each tier can roll
        // inside itself. A fixed-tier family such as movement speed still
        // covers 10/15/…/35, so it takes a min/max; a single fixed value
        // (+1 skills, one exact tier) has nothing to narrow.
        var values = lines
            .Where(line => line.MaxValue >= line.MinValue &&
                           (line.MinValue != 0 || line.MaxValue != 0))
            .SelectMany(line => new[] { line.MinValue, line.MaxValue })
            .Distinct()
            .ToList();
        if (values.Count <= 1) return null;
        var min = values.Min();
        var max = values.Max();
        if (max <= min) return null;
        var precision = lines.Max(line => Math.Max(
            PrecisionOf(line.MinValue), PrecisionOf(line.MaxValue)));
        return new NumericSpan(min, max, precision);
    }

    private static int PrecisionOf(double value)
    {
        var text = value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.');
        return dot < 0 ? 0 : text.Length - dot - 1;
    }

    /// <summary>
    /// Pre-range affix-name fallback for picker scopes that skip BestTierPick
    /// (union/desecrated/implicit/corrupted/augment tiers). Exact name picks
    /// still carry the tier's range ids so an optional min/max can AND with
    /// the name while clearing it returns to the exact name.
    /// </summary>
    public WantedMod TierNamePick(ModFamily fam, ModTier tier)
    {
        if (fam.IsDesecrated || fam.IsImplicit || fam.IsCorrupted ||
            fam.IsAugmentLike || tier.Name.Length == 0)
            return new WantedMod(tier.Anchor.Id);
        var pick = new WantedMod(tier.Anchor.Id, [tier.Name]);
        return TierRangePick(fam, tier, up: false)?.RangeModIds is { Count: > 0 } ids
            ? pick with { RangeModIds = ids }
            : pick;
    }

    /// <summary>
    /// Tier-up uses the range form. An exact tier uses the shorter of a safe
    /// range and its affix name; when the roll span overlaps another tier the
    /// name is the only exact representation. Returns null when the caller
    /// should use its fallback (desecrated/implicit/union tiers).
    /// </summary>
    public WantedMod? BestTierPick(ModFamily fam, ModTier tier, bool up, string? cls)
    {
        if (fam.Source is "desecrated" or "implicit" or "corrupted" or "augment" or "bonded")
            return null;
        if ((fam.IsUnion && cls is not null) || tier.Name.Length == 0) return null;
        return _bestTierPicks.GetOrAdd(
            (fam.Key, tier.MergeKey, cls, up),
            _ => new Lazy<WantedMod?>(() =>
            {
                var best = ComputeBestTierPick(fam, tier, up, cls);
                if (best is not null) _canonicalTierPicks[(best, cls)] = true;
                return best;
            })).Value;
    }

    private WantedMod? ComputeBestTierPick(ModFamily fam, ModTier tier, bool up, string? cls)
    {
        if (fam.Source is "desecrated" or "implicit" or "corrupted" or "augment" or "bonded")
            return null;
        if ((fam.IsUnion && cls is not null) || tier.Name.Length == 0) return null;
        var rangePick = TierRangePick(fam, tier, up);
        if (rangePick is null) return null;
        var rangeTerms = PickTerms(rangePick, cls);
        if (rangeTerms.Count == 0) return null;

        bool ExactForScope() => fam.IsUnion || cls is null
            ? TierRangeValuesExclusive(
                up ? UpTiers(fam, tier) : [tier], cls, null, null)
            : TierRangeIsExact(fam, tier, cls, up);

        // A tier-or-better range is only safe when it cannot also match a
        // worse tier. If a worse tier's roll span overlaps the covered range,
        // the name set is the exact representation.
        if (up)
        {
            var names = fam.NamesFrom(tier);
            var upNamePick = new WantedMod(
                tier.Anchor.Id, names, RangeModIds: rangePick.RangeModIds);
            var upNameCost = LiteralNameTermsCost(names);
            if (upNameCost < 0)
            {
                var upNameTerms = PickTerms(upNamePick, cls);
                if (upNameTerms.Count == 0) return rangePick;
                upNameCost = string.Join("|", upNameTerms).Length;
            }
            else if (upNameCost == 0)
            {
                return rangePick;
            }
            if (!ExactForScope()) return upNamePick;
            var upRangeCost = string.Join("|", rangeTerms).Length;
            return upRangeCost <= upNameCost ? rangePick : upNamePick;
        }

        var namePick = new WantedMod(
            tier.Anchor.Id, [tier.Name], RangeModIds: rangePick.RangeModIds);
        var nameCost = LiteralNameTermsCost([tier.Name]);
        if (nameCost < 0)
        {
            var nameTerms = PickTerms(namePick, cls);
            if (nameTerms.Count == 0) return rangePick;
            nameCost = string.Join("|", nameTerms).Length;
        }
        else if (nameCost == 0)
        {
            return rangePick;
        }

        // A numeric range that covers a roll span shared with another tier
        // cannot distinguish the two affixes: the tier names are the only
        // exact discriminator. Use the name for that exact tier.
        if (!ExactForScope()) return namePick;

        var rangeCost = string.Join("|", rangeTerms).Length;
        return rangeCost <= nameCost ? rangePick : namePick;
    }

    /// <summary>
    /// Length of the compiled term set for a pick whose requirements are all
    /// literal affix names, or -1 when a name collides with a catalog id and
    /// must go through the full compiler. Mirrors the compiler's literal
    /// escaping and common-prefix factoring without a cold full compile.
    /// </summary>
    private int LiteralNameTermsCost(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return 0;
        var fragments = new List<string>(names.Count);
        foreach (var name in names)
        {
            if (_corpus.FindMod(name) is not null) return -1;
            fragments.Add(Syntax.EscapeLiteral(name));
        }
        return string.Join("|", CompactionEngine.FactorCommonPrefixes(fragments)).Length;
    }

    /// <summary>
    /// True only when an exact tier's roll span does not overlap any other
    /// tier in the family. If a tier has no safe numeric span, the name form
    /// is safer than a range that may match a neighbouring affix.
    /// </summary>
    private bool TierRangeIsExact(ModFamily fam, ModTier tier, string? cls, bool up)
    {
        var key = (fam.Key, tier.MergeKey, cls, up);
        return _tierRangeExact.GetOrAdd(key, _ =>
        {
            if (up)
            {
                var range = TierRangePick(fam, tier, up: true);
                if (range?.MinValue is not { } upMin ||
                    range.MaxValue is not { } upMax)
                    return false;
                foreach (var other in fam.Tiers)
                {
                    if (other.RequiredLevel >= tier.RequiredLevel) continue;
                    if (other.ValueRange is not { } worseSpan) return false;
                    if (upMin <= worseSpan.Max + 1e-9 &&
                        worseSpan.Min <= upMax + 1e-9)
                        return false;
                }
                return true;
            }

            if (tier.ValueRange is not { } span) return false;
            foreach (var other in fam.Tiers)
            {
                if (ReferenceEquals(other, tier) ||
                    (string.Equals(other.Anchor.Id, tier.Anchor.Id, StringComparison.Ordinal) &&
                     string.Equals(other.Name, tier.Name, StringComparison.Ordinal)))
                    continue;
                if (other.ValueRange is not { } otherSpan) return false;
                if (span.Min <= otherSpan.Max + 1e-9 &&
                    otherSpan.Min <= span.Max + 1e-9)
                    return false;
            }
            return true;
        });
    }

    /// <summary>The one combined range pick for a tier action.</summary>
    public WantedMod? TierRangePick(ModFamily fam, ModTier tier, bool up)
    {
        var covered = up
            ? fam.Tiers.Where(t => t.RequiredLevel >= tier.RequiredLevel).ToList()
            : [tier];
        var ids = covered
            .SelectMany(t => t.Members)
            .Select(m => m.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0) return null;
        // A hybrid tier has more than one stat line; a single combined
        // family+range fragment cannot represent it, so keep the affix-name
        // form instead of claiming the whole family's search.
        if (covered.Any(t => t.Members.Any(m => m.StatLines.Count != 1)))
            return null;
        var lines = covered
            .SelectMany(t => t.Members)
            .SelectMany(m => m.StatLines)
            .ToList();
        if (lines.Count == 0 || lines.Any(line => line.MaxValue < line.MinValue)) return null;
        var min = lines.Min(line => line.MinValue);
        var max = lines.Max(line => line.MaxValue);
        return new WantedMod(
            tier.Anchor.Id,
            MinValue: min,
            MaxValue: max,
            RangeModIds: ids);
    }

    /// <summary>True when a tier action has a safe combined range fragment.</summary>
    public bool TierRangeAvailable(ModFamily fam, ModTier tier, bool up, string? cls)
    {
        var pick = TierRangePick(fam, tier, up);
        return pick is not null && PickFragment(pick, cls) is not null;
    }

    /// <summary>Explicit pick-row text for a tier range, e.g. "20–35% increased Movement Speed".</summary>
    public string? TierRangeLabel(
        WantedMod pick, ModTier tier, string? cls, ModFamily? family = null)
    {
        if (!pick.IsTierRange) return null;
        // Name picks carry the range ids only to enforce an optional min/max;
        // their tier label stays the affix name.
        if (pick.IsNamePick) return null;
        var span = NumericRange(pick, cls);
        var intervals = PickIntervals(pick, cls);
        var min = intervals.Count > 0
            ? intervals.Min(interval => interval.Lo)
            : pick.MinValue ?? span?.Min ?? tier.ValueRange?.Min;
        var max = intervals.Count > 0
            ? intervals.Max(interval => interval.Hi)
            : pick.MaxValue ?? span?.Max ?? tier.ValueRange?.Max;
        if (min is null || max is null) return null;
        var precision = span?.Precision ?? tier.Precision;
        var line = tier.DisplayLines.FirstOrDefault() ?? "";

        // A dash is only honest when the selected tiers are consecutive in
        // the family. A 15+25 pick keeps its gap and lists the values.
        family ??= FamilyFor(pick, cls);
        if (family is not null && pick.RangeModIds is { Count: > 0 } ids)
        {
            var indices = family.Tiers
                .Select((familyTier, index) => (familyTier, index))
                .Where(x => ids.Any(id => x.familyTier.MemberIds.Contains(id)))
                .Select(x => x.index)
                .OrderBy(index => index)
                .ToList();
            if (indices.Count > 1 &&
                indices[^1] - indices[0] + 1 == indices.Count)
                return ModFamilies.RangeLabel(line, min.Value, max.Value, precision);
        }

        if (intervals.Count > 1)
            return ModFamilies.IntervalLabel(line, intervals, precision);
        return ModFamilies.RangeLabel(line, min.Value, max.Value, precision);
    }

    /// <summary>
    /// The range covered by a tier-or-better name set, used as a compact
    /// equivalence hint in the pick row. Computed from tier metadata, so it
    /// never compiles a fragment.
    /// </summary>
    public string? TierCoveredRangeLabel(ModFamily fam, ModTier tier)
    {
        if (tier.Name.Length == 0) return null;
        if (tier.DisplayLines.Count != 1) return null;
        var line = tier.DisplayLines[0];
        // Only a single numeric span can be replaced unambiguously; a hybrid
        // "Adds X to Y" line would produce a misleading equivalence.
        if (System.Text.RegularExpressions.Regex.Matches(
                line, @"\d+(?:\.\d+)?(?:\s*[–-]\s*\d+(?:\.\d+)?)?").Count != 1)
            return null;
        var covered = fam.Tiers
            .Where(t => t.RequiredLevel >= tier.RequiredLevel)
            .ToList();
        if (covered.Count <= 1) return null;
        // Only hint when every covered tier has the same stat shape; a
        // singular/plural or hybrid variant would make one line misleading.
        var shape = tier.ShapeLines.FirstOrDefault();
        if (shape is null || covered.Any(t =>
                t.ShapeLines.Count != 1 ||
                !string.Equals(t.ShapeLines[0], shape, StringComparison.Ordinal)))
            return null;
        if (covered.Any(t => t.ValueRange is null)) return null;
        var min = covered.Min(t => t.ValueRange!.Value.Min);
        var max = covered.Max(t => t.ValueRange!.Value.Max);
        if (max <= min) return null;
        var precision = covered.Max(t => t.Precision);
        var indices = fam.Tiers
            .Select((familyTier, index) => (familyTier, index))
            .Where(x => covered.Contains(x.familyTier))
            .Select(x => x.index)
            .OrderBy(index => index)
            .ToList();
        if (indices.Count > 1 &&
            indices[^1] - indices[0] + 1 != indices.Count)
        {
            var intervals = covered
                .Where(t => t.ValueRange is not null)
                .Select(t => new ValueInterval(
                    t.ValueRange!.Value.Min, t.ValueRange.Value.Max))
                .ToList();
            return ModFamilies.IntervalLabel(line, intervals, precision);
        }
        return ModFamilies.RangeLabel(line, min, max, precision);
    }

    /// <summary>Canonical claim identity for an exclusion in a scope.</summary>
    public string? ExcludeClaimKey(string exc, string? cls) =>
        _excludeClaims.GetOrAdd(
            (exc, cls),
            key => new Lazy<string?>(() => ComputeExcludeClaimKey(key.Exclusion, key.Class))).Value;

    private string? ComputeExcludeClaimKey(string exc, string? cls)
    {
        var result = Compile(
            [], [ExclusionRequirement(exc)], itemClass: cls, allowOverflow: true);
        var terms = Explainer.Tokenize(result.Query, Syntax)
            .Where(token => token.Excluded)
            .Select(token => token.Phrase)
            .ToList();
        return terms.Count == 0 ? null : string.Join("\u0001", terms);
    }

    private string? ComputeExcludeFragment(string exc)
    {
        var result = Compile([], [new ModifierRequirement(exc)], allowOverflow: true);
        return Explainer.Tokenize(result.Query, Syntax)
            .Where(t => t.Excluded)
            .Select(t => t.Phrase)
            .FirstOrDefault();
    }

    /// <summary>
    /// Combine per-slot criteria into one stash paste (anchor + exclusion
    /// groups). Exclusions union globally; same-class slots merge.
    /// </summary>
    public MultiPasteResult Combine(
        IEnumerable<(string Label, string ClassId, IEnumerable<WantedMod> Includes)> slots,
        IEnumerable<string> excludes,
        bool allowOverflow = false,
        IEnumerable<string>? externalIncludes = null,
        bool optimize = false,
        bool alsoMatchQuality = false) =>
        Combine(
            slots.Select(s => (s.Label, s.ClassId, s.Includes, false, alsoMatchQuality)),
            excludes, allowOverflow, externalIncludes, optimize);

    /// <summary>As above; a MatchAll slot requires every pick, each as its own group.</summary>
    public MultiPasteResult Combine(
        IEnumerable<(string Label, string ClassId, IEnumerable<WantedMod> Includes, bool MatchAll)> slots,
        IEnumerable<string> excludes,
        bool allowOverflow = false,
        IEnumerable<string>? externalIncludes = null,
        bool optimize = false,
        bool alsoMatchQuality = false) =>
        Combine(
            slots.Select(s => (s.Label, s.ClassId, s.Includes, s.MatchAll, alsoMatchQuality)),
            excludes, allowOverflow, externalIncludes, optimize);

    /// <summary>Per-slot Quality flags, one per slot criterion.</summary>
    public MultiPasteResult Combine(
        IEnumerable<(string Label, string ClassId, IEnumerable<WantedMod> Includes, bool MatchAll, bool AlsoMatchQuality)> slots,
        IEnumerable<string> excludes,
        bool allowOverflow = false,
        IEnumerable<string>? externalIncludes = null,
        bool optimize = false)
    {
        var excluded = excludes.ToList();
        var keywords = externalIncludes?.ToList() ?? [];
        var slotList = slots.Select(s => (
            s.Label, s.ClassId, Includes: s.Includes.ToList(), s.MatchAll,
            s.AlsoMatchQuality)).ToList();
        foreach (var slot in slotList)
        {
            if (slot.MatchAll && slot.Includes.Count > 1 &&
                !IsAllOfFeasible(slot.Includes, slot.ClassId))
                return InvalidPasteResult(
                    "unsatisfiable-all-of",
                    "All of these picks cannot occur together on one item.");
            if (!slot.MatchAll && slot.Includes.Count > 1 &&
                slot.Includes.Any(pick =>
                    pick.NameRangeRequirement() is not null &&
                    CollapseUniqueNameRange(pick, slot.ClassId) is null))
                return InvalidPasteResult(
                    "unexpressible-any-of-range",
                    "A name pick with a min/max cannot be combined with Any of picks unless its range is unique.");
        }
        var key = CombineKey(slotList, excluded, keywords, allowOverflow, optimize);
        return _combineCache.GetOrAdd(
            key,
            _ => new Lazy<MultiPasteResult>(() => ComposeCombined(
                slotList, excluded, keywords, allowOverflow, optimize))).Value;
    }

    private static bool SamePickList(
        IReadOnlyList<WantedMod> left, IReadOnlyList<WantedMod> right) =>
        left.Count == right.Count &&
        left.Zip(right).All(pair => pair.First.Equals(pair.Second));

    private CrossSlotOracle OracleFor(
        IReadOnlyList<(string Label, string ClassId, List<WantedMod> Includes, bool MatchAll, bool AlsoMatchQuality)> slotList)
    {
        var key = string.Join("\u0004", slotList.Select(slot =>
            slot.Label + "\u0002" + slot.ClassId + "\u0002" +
            (slot.AlsoMatchQuality ? "1" : "0") + "\u0002" +
            string.Join("\u0003", slot.Includes.Select(PickSignature))));
        return _crossSlotOracles.GetOrAdd(
            key,
            _ => new Lazy<CrossSlotOracle>(() => CrossSlotOracle.Build(
                this, slotList.Select(slot => (
                    slot.Label, slot.ClassId,
                    (IReadOnlyList<WantedMod>)slot.Includes, slot.MatchAll,
                    slot.AlsoMatchQuality))))).Value;
    }

    private static MultiPasteResult InvalidPasteResult(string code, string message) =>
        new()
        {
            Query = "",
            Length = 0,
            Limit = PoeRegex.Core.Compilation.QuerySyntax.MaxCharacterLimit,
            Anchor = "",
            Groups = [],
            Diagnostics =
            [
                new CompilerDiagnostic(DiagnosticLevel.Error, code, message),
            ],
        };

    private MultiPasteResult ComposeCombined(
        IReadOnlyList<(string Label, string ClassId, List<WantedMod> Includes, bool MatchAll, bool AlsoMatchQuality)> slotList,
        IReadOnlyList<string> excluded,
        IReadOnlyList<string> keywords,
        bool allowOverflow,
        bool optimize)
    {
        MultiPasteResult Compose(IReadOnlyList<PasteSlotCriterion> criteria) =>
            _pasteComposer.Compose(
                criteria, excluded.Select(ExclusionRequirement), allowOverflow, keywords);

        var currentCriteria = slotList
            .Select(s => PasteCriterionFor(
                s.Label, s.ClassId, s.Includes, s.MatchAll, s.AlsoMatchQuality))
            .ToList();
        var current = Compose(currentCriteria);
        if (current.Diagnostics.Any(d => d.Level == DiagnosticLevel.Error))
            return current with { Query = "", Length = 0, Groups = [] };
        if (!optimize || slotList.Count == 0) return current;
        if (slotList.Count == 1)
        {
            var slot = slotList[0];
            if (slot.Includes.Count == 0) return current;
            var optimized = CompilePicksOptimized(
                slot.Includes, excluded, slot.MatchAll, slot.ClassId, keywords,
                alsoMatchQuality: slot.AlsoMatchQuality);
            if (SamePickList(optimized.Picks, slot.Includes)) return current;
            var criterion = PasteCriterionFor(
                slot.Label, slot.ClassId, optimized.Picks, slot.MatchAll,
                slot.AlsoMatchQuality);
            var result = Compose([criterion]);
            return result.Query.Length > 0 && result.Length < current.Length
                ? result
                : current;
        }

        var hasAlternative = false;
        var choices = slotList.Select(s =>
        {
            if (s.Includes.Count == 0)
                return new List<(PasteSlotCriterion Criterion, bool Original)>
                {
                    (PasteCriterionFor(
                        s.Label, s.ClassId, s.Includes, s.MatchAll, s.AlsoMatchQuality), true),
                };
            var sets = SelectCandidatePickSets(
                s.Includes, s.MatchAll, s.ClassId, null, take: 4,
                alsoMatchQuality: s.AlsoMatchQuality);
            if (sets.Count != 1 || !SamePickList(sets[0], s.Includes))
                hasAlternative = true;
            return sets
                .Select(set => (
                    Criterion: PasteCriterionFor(
                        s.Label, s.ClassId, set, s.MatchAll, s.AlsoMatchQuality),
                    Original: SamePickList(set, s.Includes)))
                .ToList();
        }).ToList();
        if (!hasAlternative) return current;

        var product = 1L;
        foreach (var list in choices)
            product = Math.Min(512, product * list.Count);

        var oracle = new Lazy<CrossSlotOracle>(() => OracleFor(slotList));

        // Shortest first, but only accept a candidate the final-query oracle
        // can prove equivalent to the standard composed query on every probe.
        // The standard query is always the fallback.
        MultiPasteResult SelectBest(IEnumerable<MultiPasteResult> candidates)
        {
            var ranked = candidates
                .Where(candidate => candidate.Query.Length > 0 &&
                                    candidate.Length < current.Length)
                .GroupBy(candidate => candidate.Query, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(candidate => candidate.Length)
                .ThenBy(candidate => candidate.Query, StringComparer.Ordinal);
            foreach (var candidate in ranked)
            {
                if (oracle.Value.Equivalent(current.Query, candidate.Query))
                    return candidate;
            }
            return current;
        }

        if (product <= 256)
        {
            var results = new Dictionary<string, MultiPasteResult>(StringComparer.Ordinal);
            var combo = new List<PasteSlotCriterion>(choices.Count);
            void Visit(int index, bool allOriginal)
            {
                if (index == choices.Count)
                {
                    // The original combination is the already-composed current
                    // standard result; no need to compose it twice.
                    if (allOriginal) return;
                    var result = Compose(combo);
                    if (result.Query.Length > 0 && result.Length < current.Length)
                        results.TryAdd(result.Query, result);
                    return;
                }
                foreach (var candidate in choices[index])
                {
                    combo.Add(candidate.Criterion);
                    Visit(index + 1, allOriginal && candidate.Original);
                    combo.RemoveAt(combo.Count - 1);
                }
            }
            Visit(0, true);
            return SelectBest(results.Values);
        }

        // Large paste: keep the best eight partial compositions at each slot.
        var beam = new List<(List<PasteSlotCriterion> Criteria, MultiPasteResult Result)>
        {
            (new List<PasteSlotCriterion>(), current),
        };
        foreach (var slotChoices in choices)
        {
            var next = new Dictionary<string, (List<PasteSlotCriterion>, MultiPasteResult)>(StringComparer.Ordinal);
            foreach (var (prefix, _) in beam)
            {
                foreach (var candidate in slotChoices)
                {
                    var criteria = new List<PasteSlotCriterion>(prefix) { candidate.Criterion };
                    var result = Compose(criteria);
                    if (!next.TryGetValue(result.Query, out var existing) ||
                        result.Length < existing.Item2.Length)
                        next[result.Query] = (criteria, result);
                }
            }
            beam = next.Values
                .OrderBy(x => x.Item2.Length)
                .ThenBy(x => x.Item2.Query, StringComparer.Ordinal)
                .Take(8)
                .ToList();
        }
        return SelectBest(beam.Select(x => x.Item2));
    }


    private PasteSlotCriterion PasteCriterionFor(
        string label, string classId, IReadOnlyList<WantedMod> includes, bool matchAll,
        bool alsoMatchQuality = false)
    {
        if (matchAll && includes.Count > 0)
        {
            var groups = new List<IReadOnlyList<ModifierRequirement>>();
            foreach (var pick in includes)
            {
                groups.Add(pick.Requirements().ToList());
                if (pick.NameRangeRequirement() is { } nameRange)
                    groups.Add([nameRange]);
            }
            return new PasteSlotCriterion(
                classId, [], label, groups, alsoMatchQuality);
        }
        if (includes.Count == 1 &&
            includes[0].NameRangeRequirement() is { } singleNameRange)
        {
            return new PasteSlotCriterion(
                classId, [], label,
                [includes[0].Requirements().ToList(), [singleNameRange]],
                alsoMatchQuality);
        }
        var requirements = new List<ModifierRequirement>();
        foreach (var pick in includes)
        {
            if (includes.Count > 1 && pick.NameRangeRequirement() is not null)
            {
                var collapsed = CollapseUniqueNameRange(pick, classId);
                if (collapsed is not null)
                {
                    requirements.AddRange(collapsed.Requirements());
                    continue;
                }
            }
            requirements.AddRange(pick.Requirements());
        }
        return new PasteSlotCriterion(
            classId, requirements, label, AlsoMatchQuality: alsoMatchQuality);
    }

    private static string CombineKey(
        IReadOnlyList<(string Label, string ClassId, List<WantedMod> Includes, bool MatchAll, bool AlsoMatchQuality)> slots,
        IReadOnlyList<string> excludes,
        IReadOnlyList<string> keywords,
        bool allowOverflow,
        bool optimize) =>
        (allowOverflow ? "1" : "0") + (optimize ? "1" : "0") + "\u0001" +
        string.Join("\u0004", slots.Select(slot =>
            slot.Label + "\u0002" + slot.ClassId + "\u0002" + (slot.MatchAll ? "1" : "0") +
            "\u0002" + (slot.AlsoMatchQuality ? "1" : "0") +
            "\u0002" + string.Join("\u0003", slot.Includes.Select(PickKey)))) +
        "\u0005" + string.Join("\u0003", excludes) +
        "\u0005" + string.Join("\u0003", keywords);

    /// <summary>
    /// Explain is the one intentionally expensive action. Results are cached
    /// by query + class so reopening a panel is instant, and <see cref="ExplainAsync"/>
    /// yields once so the loading state can paint before the corpus scan.
    /// </summary>
    public ExplainResult Explain(string query, string? itemClass = null) =>
        _explainCache.GetOrAdd((query, itemClass), key =>
            _explainer.Explain(key.Query, key.ItemClass));

    public async Task<ExplainResult> ExplainAsync(string query, string? itemClass = null)
    {
        await Task.Yield();
        return Explain(query, itemClass);
    }

    /// <summary>
    /// Warm the lazy per-class corpus indexes without producing an explanation.
    /// Intended for an explicit panel-open/idle path, not for app startup.
    /// </summary>
    public void PrewarmExplain(string? itemClass = null)
    {
        _corpus.ExplainLines(itemClass);
    }

    /// <summary>Null when the query is grammatically valid for the loaded game.</summary>
    public CompilerDiagnostic? Validate(string query) => Syntax.ValidateFragment(query);
}
