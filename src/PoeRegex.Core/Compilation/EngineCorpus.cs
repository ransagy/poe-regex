using System.Collections.Concurrent;
using PoeRegex.Core.Data;
using PoeRegex.Core.Search;

namespace PoeRegex.Core.Compilation;

/// <summary>
/// In-memory view of a catalog with per-class suffix indexes, used for
/// fingerprint lookup and the false-positive oracle.
/// </summary>
public sealed class EngineCorpus
{
    /// <summary>Prefix marking safety-item-only patterns (names/flavor/base).</summary>
    public const char SafetyPatternMarker = '\u0003';
    private readonly Catalog _catalog;
    private readonly IReadOnlyList<ItemClassEntry> _inGameCatalogClasses;
    private readonly IReadOnlyList<ItemClassEntry> _inGameClasses;
    private readonly HashSet<string> _inGameClassIds;
    private readonly HashSet<string> _catalogClassIds;
    private readonly IReadOnlyList<ModEntry> _inGameMods;
    private readonly ConcurrentDictionary<string, Lazy<ClassIndex?>> _classIndexes =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModEntry> _modsById;
    private readonly Lazy<IReadOnlyList<SafetyItem>> _safetyItems;
    private readonly Lazy<IReadOnlyList<VendorLine>> _vendorLines;
    private readonly Lazy<HashSet<string>> _vendorNormalized;
    private readonly Lazy<HashSet<string>> _vendorPatterns;
    private readonly FragmentTable? _fragments;
    private HashSet<string>? _knownPatterns;
    private readonly object _knownLock = new();
    private readonly Lazy<UnionIndex> _union;
    private readonly Lazy<UnionIndex> _fullUnion;
    private readonly Lazy<Dictionary<string, List<ModEntry>>> _modsByPattern;
    private readonly Lazy<Dictionary<string, List<(string Pattern, string Real)>>> _globalByPattern;
    private readonly ConcurrentDictionary<string, IReadOnlyList<(string Pattern, string Real)>> _globalByLiteral =
        new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<(string Pattern, string Real)>? _globalLines;
    private readonly Lazy<IReadOnlyList<(string Pattern, string Real)>> _proofGlobal;
    private readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<(string Pattern, string Real)>>> _proofByClass =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string? Class, string Literal), IReadOnlyList<(string Pattern, string Real)>> _proofByLiteral =
        new();
    private Dictionary<string, List<VendorLine>>? _vendorByClass;
    private readonly ConcurrentDictionary<string, bool> _classTermQuiet = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _classTermExact = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _computedAnchors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _computedPrefixes = new(StringComparer.Ordinal);

    private sealed class ClassIndex
    {
        private readonly Lazy<SuffixIndex> _index;
        private readonly Lazy<SuffixIndex> _foldIndex;
        private readonly Dictionary<string, List<(string Pattern, string Real)>> _byPattern;
        private readonly ConcurrentDictionary<string, IReadOnlyList<(string Pattern, string Real)>> _byLiteral =
            new(StringComparer.OrdinalIgnoreCase);

        public ClassIndex(
            IReadOnlyList<string> corpus,
            int classLineIndex,
            Dictionary<string, int> patternToIndex,
            HashSet<string> safetyOnlyPatterns,
            List<(string Pattern, string Real)> allRealLines)
        {
            Corpus = corpus;
            ClassLineIndex = classLineIndex;
            PatternToIndex = patternToIndex;
            SafetyOnlyPatterns = safetyOnlyPatterns;
            AllRealLines = allRealLines;
            _byPattern = GroupByPattern(allRealLines);
            _index = new(() => SuffixIndex.Build(corpus), LazyThreadSafetyMode.ExecutionAndPublication);
            _foldIndex = new(() => SuffixIndex.Build(corpus, caseInsensitive: true),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>Real lines carrying one normalized pattern.</summary>
        public IReadOnlyList<(string Pattern, string Real)> LinesWithPattern(string pattern) =>
            _byPattern.GetValueOrDefault(pattern) ?? [];

        /// <summary>
        /// Real lines containing a literal run, cached per run. The value
        /// threshold oracle uses this to avoid scanning the whole class corpus
        /// (and running a regex on every line) for each minimum change.
        /// </summary>
        public IReadOnlyList<(string Pattern, string Real)> LinesWithLiteral(string literal) =>
            _byLiteral.GetOrAdd(literal, key => AllRealLines
                .Where(x => x.Real.Contains(key, StringComparison.OrdinalIgnoreCase))
                .ToList());

        /// <summary>Sorted normalized patterns for this class.</summary>
        public IReadOnlyList<string> Corpus { get; }

        /// <summary>
        /// Suffix index, built on first fingerprint/oracle use. Most picks use
        /// the precomputed table and never need it; building every class's
        /// suffix arrays up front made the first value-threshold compile wait
        /// for the whole catalog (about 1.2 s in the browser).
        /// </summary>
        public SuffixIndex Index => _index.Value;

        /// <summary>Case-insensitive index: fingerprints are unique under case-folded matching.</summary>
        public SuffixIndex FoldIndex => _foldIndex.Value;

        /// <summary>Corpus line index of the "Item Class: X" line.</summary>
        public int ClassLineIndex { get; }

        /// <summary>pattern -> corpus line index.</summary>
        public Dictionary<string, int> PatternToIndex { get; }

        /// <summary>Patterns present only because of the captured-item safety lines.</summary>
        public HashSet<string> SafetyOnlyPatterns { get; }

        /// <summary>
        /// All real (un-normalized) copy-text lines on this class, each tagged
        /// with its normalized pattern. Used by the regex-based oracle so value
        /// thresholds validate against every actual roll.
        /// </summary>
        public List<(string Pattern, string Real)> AllRealLines { get; }
    }

    /// <summary>Union corpus over every class's mod lines, for global (no-class) fingerprints.</summary>
    private sealed class UnionIndex
    {
        private SuffixIndex? _index;
        private SuffixIndex? _foldIndex;

        public required IReadOnlyList<string> Patterns { get; init; }
        public required Dictionary<string, int> PatternToIndex { get; init; }
        public required List<(string Pattern, string Real)> RealLines { get; init; }

        public SuffixIndex Index => _index ??= SuffixIndex.Build(Patterns);
        public SuffixIndex FoldIndex =>
            _foldIndex ??= SuffixIndex.Build(Patterns, caseInsensitive: true);
    }

    /// <summary>
    /// Non-mod lines present on real items: rarity lines (Normal/Magic/Rare
    /// seen on game copies, Unique by identical shape), the requires shapes
    /// (level-only, level + one/two attributes, inline (unmet)/(augmented)
    /// markers), item level, corrupted, sockets, and base item stats
    /// (defensive lines on armour pieces, damage lines on weapons, granted
    /// skills) from maintainer captures. Fingerprints and class prefixes must
    /// avoid these exactly like mod lines (the false-positive rule covers
    /// unrelated lines; same-text cross-class matches stay legal).
    /// </summary>
    public static readonly IReadOnlyList<string> UniversalLines =
    [
        "Rarity: Normal",
        "Rarity: Magic",
        "Rarity: Rare",
        "Rarity: Unique",
        "Requires: Level 55",
        "Requires: Level 36, 46 Int",
        "Requires: Level 77, 163 (unmet) Str",
        "Requires: Level 70, 98 (unmet) Str, 72 Int",
        "Requires: Level 59, 44 Str, 44 Dex",
        "Requires: Level 62, 38 (augmented) Str, 38 (augmented) Int",
        "Item Level: 80",
        "Quality: +20%",
        "Quality: +10%",
        "Quality: +17%",
        "Corrupted",
        "Sockets: S S",
        "Sockets: S",
        "Armour: 115",
        "Armour: 138 (augmented)",
        "Evasion Rating: 117",
        "Evasion Rating: 117 (augmented)",
        "Energy Shield: 49",
        "Energy Shield: 86 (augmented)",
        "Block chance: 32%",
        "Block chance: 32% (augmented)",
        "Physical Damage: 35-59",
        "Physical Damage: 93-159 (augmented)",
        "Elemental Damage: 35-59 (fire), 4-64 (lightning)",
        "Lightning Damage: 2-43 (lightning)",
        "Critical Hit Chance: 5.00%",
        "Attacks per Second: 1.45",
        "Reload Time: 1.10",
        "Grants Skill: Raise Shield",
        "Grants Skill: Level 18 Sigil of Power",
    ];

    /// <summary>Normalized patterns of <see cref="UniversalLines"/>.</summary>
    public static readonly HashSet<string> UniversalPatterns = UniversalLines
        .Select(CatalogLineNormalizer.Normalize).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Shortest literal class-name prefix unique across all catalog class
    /// names (case-insensitive), extended until its `: prefix` form matches
    /// only that class's `Item Class:` line and no mod or universal line in
    /// the corpus. Used by query import for older literal anchors and as the
    /// baseline for <see cref="ComputeClassNameAnchor"/>; emitted single-class
    /// selectors come from <see cref="ClassNameAnchor"/>.
    /// </summary>
    public string ClassNamePrefix(string itemClass)
    {
        if (_fragments?.ClassPrefixes is not null &&
            _fragments.ClassPrefixes.TryGetValue(itemClass, out var precomputedPrefix) &&
            precomputedPrefix.Length > 0)
            return precomputedPrefix;
        return ComputeClassNamePrefix(itemClass);
    }

    /// <summary>
    /// Recomputes the literal merge prefix from the corpus without trusting the
    /// shipped table. Data builds use this to regenerate the table.
    /// </summary>
    public string ComputeClassNamePrefix(string itemClass) =>
        _computedPrefixes.GetOrAdd(itemClass, id =>
        {
            var entry = FindItemClass(id);
            var name = entry?.Name ?? id;
            var allNames = _catalog.ItemClasses.Select(c => c.Name).ToList();
            var len = 1;
            for (; len < name.Length; len++)
            {
                var p = name[..len];
                if (allNames.Count(n => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) == 1)
                    break;
            }
            len = Math.Min(len, name.Length);
            while (len < name.Length && !PrefixClean(name[..len], name))
                len++;
            return name[..len];
        });

    /// <summary>
    /// Shortest class-line selector emitted by the compiler and reverse-mapped
    /// by query import. The shipped table may use wildcards (for example
    /// <c>On.+M</c>); a corpus without a table entry falls back to the escaped
    /// literal prefix. The value is a regex fragment, not a literal.
    /// </summary>
    public string ClassNameAnchor(string itemClass)
    {
        if (_fragments?.ClassAnchors is not null &&
            _fragments.ClassAnchors.TryGetValue(itemClass, out var precomputedAnchor) &&
            precomputedAnchor.Length > 0)
            return precomputedAnchor;
        // No shipped anchor: recompute with the same safety rules instead of
        // falling back to a one-character literal prefix.
        return ComputeClassNameAnchor(itemClass);
    }

    /// <summary>
    /// Recomputes the shortest anchor from the corpus without trusting the
    /// shipped table. Data builds and anchor audits use this; the browser
    /// runtime stays lookup-only.
    /// </summary>
    public string ComputeClassNameAnchor(string itemClass) =>
        _computedAnchors.GetOrAdd(itemClass,
            id => ClassAnchorOptimizer.Shortest(this, id));

    private bool PrefixClean(string prefix, string className)
    {
        var test = ": " + System.Text.RegularExpressions.Regex.Escape(prefix);
        foreach (var cls in _catalog.ItemClasses)
        {
            var line = $"Item Class: {cls.Name}";
            var hit = System.Text.RegularExpressions.Regex.IsMatch(line, test, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (cls.Name.Equals(className, StringComparison.OrdinalIgnoreCase))
            {
                if (!hit) return false;
            }
            else if (hit)
            {
                return false;
            }
        }
        // Class lines are covered by the loop above; here only mod and
        // universal lines may disqualify the prefix.
        return ClassTermQuiet(System.Text.RegularExpressions.Regex.Escape(prefix));
    }

    /// <summary>
    /// True when `: innerTerm` matches no universal or mod line (class lines
    /// are excluded — the class-set check is <see cref="ClassTermExact"/>).
    /// The acceptance test for merged alternation terms like `.*Hand M`.
    /// </summary>
    public bool ClassTermQuiet(string innerTerm) =>
        _classTermQuiet.GetOrAdd(innerTerm, term =>
        {
            var test = ": " + term;
            // Anchor generation stays conservative across every catalog class,
            // including classes with no released bases, so pruning the in-game
            // scope cannot silently shorten an anchor that was verified in game.
            foreach (var (_, real) in _fullUnion.Value.RealLines)
            {
                if (real.StartsWith("Item Class:", StringComparison.Ordinal)) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(real, test, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
            }
            return true;
        });

    /// <summary>
    /// True when `: innerTerm` matches the `Item Class:` line of every class
    /// in <paramref name="classIds"/> (by id) and of no other catalog class.
    /// </summary>
    public bool ClassTermExact(string innerTerm, IReadOnlyCollection<string> classIds)
    {
        var key = innerTerm + "\u0001" + string.Join("\u0001", classIds.OrderBy(x => x, StringComparer.Ordinal));
        return _classTermExact.GetOrAdd(key, _ =>
        {
            var test = ": " + innerTerm;
            var wanted = new HashSet<string>(classIds, StringComparer.Ordinal);
            foreach (var cls in _catalog.ItemClasses)
            {
                var hit = System.Text.RegularExpressions.Regex.IsMatch(
                    $"Item Class: {cls.Name}", test, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (wanted.Contains(cls.Id) != hit) return false;
            }
            return true;
        });
    }

    public EngineCorpus(Catalog catalog)
        : this(catalog, null)
    {
    }

    /// <summary>
    /// Builds a corpus with an explicit fragment table. The parameter exists
    /// so tests and custom catalog sources can provide their own validated
    /// table; the embedded table is used when it is null.
    /// </summary>
    public EngineCorpus(
        Catalog catalog, FragmentTable? fragments,
        VendorCorpusFile? vendor = null, IReadOnlyList<SafetyItem>? safety = null)
    {
        _catalog = catalog;
        Syntax = QuerySyntax.ForGame(catalog.Game);
        _inGameCatalogClasses = GameItemClasses.InGame(catalog);
        _inGameClassIds = _inGameCatalogClasses.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        _catalogClassIds = catalog.ItemClasses.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        _inGameClasses = _inGameCatalogClasses
            .Where(c => catalog.Mods.Any(m => m.Classes.Contains(c.Id)))
            .ToList();
        _inGameMods = catalog.Mods
            .Where(m => m.Classes.Count == 0 ||
                        m.Classes.Any(c => _inGameClassIds.Contains(c)))
            .ToList();
        _modsById = catalog.Mods.ToDictionary(m => m.Id);
        // Startup must not parse the large vendor corpus or build the
        // per-class suffix indexes. The normal browser compile path uses the
        // precomputed table; the oracle is materialized only when a fallback,
        // import, or audit actually asks for it.
        // Embedded vendor artifacts belong to PoE2. Safety fixtures are
        // per-game; PoE1 supplies its own captured items.
        var embedded = string.Equals(catalog.Game, "poe2", StringComparison.OrdinalIgnoreCase);
        _safetyItems = new(() => safety ?? SafetyItemCorpus.ForGame(catalog.Game));
        _vendorLines = new(() => vendor?.Lines ??
            (embedded ? VendorCorpus.ForCurrentGame?.Lines : null) ?? []);
        _vendorNormalized = new(() => InGameVendorLines()
            .Select(l => CatalogLineNormalizer.Normalize(l.Line))
            .ToHashSet(StringComparer.Ordinal));
        _vendorPatterns = new(() => InGameVendorLines()
            .Select(l => l.Pattern ?? CatalogLineNormalizer.Normalize(l.Line))
            .ToHashSet(StringComparer.Ordinal));
        _union = new(() => BuildUnionIndex(includeNotInGame: false), LazyThreadSafetyMode.ExecutionAndPublication);
        _fullUnion = new(() => BuildUnionIndex(includeNotInGame: true), LazyThreadSafetyMode.ExecutionAndPublication);
        _modsByPattern = new(BuildModsByPattern, LazyThreadSafetyMode.ExecutionAndPublication);
        _globalByPattern = new(() => GroupByPattern(RealLinesGlobal()),
            LazyThreadSafetyMode.ExecutionAndPublication);
        _proofGlobal = new(() => BuildProofLines(null), LazyThreadSafetyMode.ExecutionAndPublication);
        var table = fragments ??
            (string.Equals(catalog.Game, "poe2", StringComparison.OrdinalIgnoreCase)
                ? FragmentTables.ForCurrentGame
                : null);
        if (table is not null)
        {
            // Never apply another game's table to this catalog.
            if (table.Game is "poe1" or "poe2" &&
                !string.Equals(table.Game, catalog.Game, StringComparison.OrdinalIgnoreCase))
                table = null;
            // A table without a target model is the legacy table generated
            // before the basis was recorded; it was advanced-ranges only.
            else if (!string.IsNullOrEmpty(table.TargetModel) &&
                     !string.Equals(
                         table.TargetModel,
                         FragmentTable.AdvancedRanges,
                         StringComparison.Ordinal))
                table = null;
            else if (fragments is null &&
                     !string.Equals(
                         table.DataVersion,
                         catalog.DataVersion,
                         StringComparison.Ordinal))
                table = null;
        }
        _fragments = table;
    }

    public Catalog Catalog => _catalog;

    /// <summary>This catalog's query dialect (exclusion shape, tokenization).</summary>
    public QuerySyntax Syntax { get; }

    /// <summary>Classes with released bases and at least one catalog mod.</summary>
    public IReadOnlyList<ItemClassEntry> InGameClasses => _inGameClasses;

    public bool IsInGameClass(string? classId) =>
        classId is not null && _inGameClassIds.Contains(classId);

    /// <summary>Mods that can appear on at least one in-game class.</summary>
    public IReadOnlyList<ModEntry> InGameMods => _inGameMods;

    private IEnumerable<VendorLine> InGameVendorLines() =>
        _vendorLines.Value.Where(l => l.ClassId is null || _inGameClassIds.Contains(l.ClassId));

    /// <summary>Captured regression items (not all are in the modeled oracle).</summary>
    public IReadOnlyList<SafetyItem> SafetyItems => _safetyItems.Value;

    /// <summary>
    /// Captured raw lines with the catalog pattern they map to. The selector
    /// adds every line whose pattern differs from the target as foreign text,
    /// so a fragment short enough to pass the vendor corpus cannot leak into
    /// a captured unique-only or flavor line.
    /// </summary>
    public IEnumerable<(string Pattern, string Raw)> SafetyLines(string? classId)
    {
        foreach (var item in _safetyItems.Value)
        {
            if (classId is not null)
            {
                var cls = _catalog.ItemClasses.FirstOrDefault(c =>
                    c.Name.Equals(item.ClassName, StringComparison.OrdinalIgnoreCase) ||
                    c.Id.Equals(item.ClassName, StringComparison.OrdinalIgnoreCase));
                if (!string.Equals(cls?.Id, classId, StringComparison.Ordinal)) continue;
            }

            for (var i = 0; i < item.Lines.Count; i++)
            {
                var raw = i < item.RawLines.Count ? item.RawLines[i] : item.Lines[i];
                yield return (PatternForSafetyLine(item.Lines[i]), raw);
            }
        }
    }

    /// <summary>Derived vendor/stash searchable lines used by the oracle.</summary>
    public IReadOnlyList<VendorLine> VendorLines => _vendorLines.Value;

    /// <summary>
    /// True when a real line belongs to the modeled vendor corpus for a scope.
    /// Class-aware: a unique line whose text happens to match a regular mod on
    /// another class is not modeled for this item's class.
    /// </summary>
    public bool IsModeledLine(string line, string? classId = null)
    {
        var normalized = CatalogLineNormalizer.Normalize(line);
        if (classId is null)
            return _vendorNormalized.Value.Contains(normalized) ||
                   _vendorPatterns.Value.Contains(normalized) ||
                   KnownPatterns().Contains(normalized);
        if (!TryGetClassIndex(classId, out var ci)) return false;
        return ci.AllRealLines.Any(x =>
            string.Equals(CatalogLineNormalizer.Normalize(x.Real), normalized, StringComparison.Ordinal) ||
            string.Equals(x.Pattern, normalized, StringComparison.Ordinal));
    }

    public ItemClassEntry? FindItemClass(string? id) =>
        id is null ? null : _catalog.ItemClasses.FirstOrDefault(c => c.Id == id);

    public ModEntry? FindMod(string? id) => id is null ? null : _modsById.GetValueOrDefault(id);

    /// <summary>True when a version-matched precomputed fragment table is loaded.</summary>
    public bool HasPrecomputedFragments => _fragments is not null;

    /// <summary>Data version of the loaded fragment table (for audit/diagnostics).</summary>
    public string? PrecomputedDataVersion => _fragments?.DataVersion;

    /// <summary>Display basis of the loaded fragment table.</summary>
    public string? PrecomputedTargetModel => _fragments?.TargetModel;

    /// <summary>Global precomputed map (empty when the table is absent/stale).</summary>
    public IReadOnlyDictionary<string, string> PrecomputedGlobal =>
        _fragments?.Global ?? new Dictionary<string, string>();

    /// <summary>Multi-class paste groups (empty when the table is absent/stale).</summary>
    public IReadOnlyList<ClassGroupEntry> PrecomputedClassGroups =>
        _fragments?.ClassGroups ?? [];

    /// <summary>Per-class precomputed map (empty when absent).</summary>
    public IReadOnlyDictionary<string, string> PrecomputedForClass(string itemClass) =>
        _fragments is not null && _fragments.ByClass.TryGetValue(itemClass, out var map)
            ? map
            : new Dictionary<string, string>();

    /// <summary>
    /// Looks up a precomputed minimal fragment for a scope/pattern. Returns
    /// false when the table is absent, stale, or does not contain the entry;
    /// the selector then computes as usual.
    /// </summary>
    public bool TryPrecomputedFragment(string pattern, string? itemClass, out string? fragment)
    {
        if (_fragments is null)
        {
            fragment = null;
            return false;
        }
        return _fragments.TryGet(itemClass, pattern, out fragment);
    }

    /// <summary>
    /// Composes a tier-range fragment from the shipped per-tier value plans.
    /// The intervals must match the plan's tier spans exactly; otherwise the
    /// caller falls back to the runtime proof.
    /// </summary>
    public bool TryComposeTierRange(
        string pattern,
        IReadOnlyList<(double Lo, double Hi)> intervals,
        string? itemClass,
        out string? fragment)
    {
        fragment = null;
        if (_fragments?.TierRangePlans is null) return false;
        if (!_fragments.TierRangePlans.TryGetValue(
                TierRangePlan.Key(pattern, itemClass), out var plan))
            return false;
        // A precomputed plan stores compact values only for some unions on
        // large tier families. If a multi-tier non-point union has no stored
        // value, let the runtime planner prove and compact it instead of
        // returning a longer joined form.
        if (intervals.Count > 1 &&
            intervals.Any(interval => Math.Abs(interval.Lo - interval.Hi) > 1e-9) &&
            (plan.UnionValues is null ||
             !plan.UnionValues.ContainsKey(TierRangePlan.UnionKey(intervals))))
            return false;
        fragment = TierRangePlan.Compose(plan, intervals);
        return fragment is not null;
    }

    /// <summary>
    /// Looks up a shipped exact tier-range fragment by
    /// <see cref="CompactionEngine.RangePlanKey"/>. Missing keys fall back to
    /// the runtime planner.
    /// </summary>
    public bool TryPrecomputedRangeFragment(string key, out string? fragment)
    {
        if (_fragments?.RangeFragments is null)
        {
            fragment = null;
            return false;
        }
        return _fragments.RangeFragments.TryGetValue(key, out fragment);
    }

    /// <summary>True when the shipped table marks this pick/scope as min-capable.</summary>
    public bool IsPrecomputedMinCapable(string? itemClass, string key) =>
        _fragments?.MinCapable.TryGet(itemClass, key, out var capable) == true && capable;

    /// <summary>
    /// Enumerates the shipped precomputed fragments. Query import uses this as
    /// a reverse index; it never triggers selection or a corpus scan.
    /// </summary>
    public IEnumerable<(string Pattern, string Fragment, string? Class)> PrecomputedFragments()
    {
        if (_fragments is null) yield break;
        foreach (var (pattern, fragment) in _fragments.Global)
            yield return (pattern, fragment, null);
        foreach (var (cls, map) in _fragments.ByClass)
        foreach (var (pattern, fragment) in map)
            yield return (pattern, fragment, cls);
    }

    /// <summary>
    /// Reason a precomputed scope deliberately has no fragment, or null when
    /// the pattern is present (or the table is absent/stale).
    /// </summary>
    public string? PrecomputedUnresolvedReason(string pattern, string? itemClass) =>
        _fragments?.UnresolvedReason(itemClass, pattern);

    public IReadOnlyList<ModEntry> Mods => _catalog.Mods;

    /// <summary>All item classes that can carry the given mod.</summary>
    public IReadOnlyList<string> ClassesForMod(string modId) =>
        _modsById.TryGetValue(modId, out var mod) ? mod.Classes : [];

    /// <summary>
    /// Real (un-normalized) copy-text lines on a class, with their patterns,
    /// including universal non-mod lines (used by the regex oracle).
    /// </summary>
    public IReadOnlyList<(string Pattern, string Real)> RealLinesForClass(string itemClass) =>
        TryGetClassIndex(itemClass, out var ci) ? ci.AllRealLines : [];

    /// <summary>
    /// Normalized display shapes for a pattern in a scope. Ranged stats add
    /// the tier span as "(min-max)", so a threshold query must use this shape
    /// to see the actual roll on an advanced item.
    /// </summary>
    public IReadOnlyList<string> DisplayPatternsFor(string pattern, string? itemClass)
    {
        // Read the pattern's own catalog forms instead of building a whole
        // class index. The class index also carries vendor/safety lines and
        // made the first scoped range proof a multi-second task in the browser.
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in ModsWithPattern(pattern))
        {
            if (itemClass is not null &&
                !mod.Classes.Contains(itemClass, StringComparer.Ordinal))
                continue;
            foreach (var line in mod.StatLines)
            {
                if (!string.Equals(line.Pattern, pattern, StringComparison.Ordinal))
                    continue;
                foreach (var real in RealForms(line))
                {
                    var normalized = CatalogLineNormalizer.Normalize(real);
                    if (!string.Equals(normalized, pattern, StringComparison.Ordinal))
                        shapes.Add(normalized);
                }
            }
        }
        return shapes.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Matchable copy-text lines on a class: real lines minus universal
    /// non-mod lines (used by explain/matching; the oracle still sees all).
    /// </summary>
    public IReadOnlyList<(string Pattern, string Real)> MatchableLinesForClass(string itemClass) =>
        TryGetClassIndex(itemClass, out var ci)
            ? ci.AllRealLines.Where(x => !UniversalPatterns.Contains(x.Pattern)).ToList()
            : [];

    /// <summary>Vendor lines bucketed by class, built once and shared by every class index.</summary>
    private Dictionary<string, List<VendorLine>> VendorByClass =>
        _vendorByClass ??= BuildVendorByClass();

    private Dictionary<string, List<VendorLine>> BuildVendorByClass()
    {
        var map = new Dictionary<string, List<VendorLine>>(StringComparer.Ordinal);
        foreach (var line in _vendorLines.Value)
        {
            if (line.ClassId is null) continue;
            if (!map.TryGetValue(line.ClassId, out var list))
            {
                list = [];
                map[line.ClassId] = list;
            }
            list.Add(line);
        }
        return map;
    }

    /// <summary>
    /// Browser warm-up for the per-class index: bucket the vendor lines once
    /// over yields instead of rescanning all 110k lines for every class.
    /// </summary>
    public async Task PrewarmVendorByClassAsync()
    {
        if (_vendorByClass is not null) return;
        var map = new Dictionary<string, List<VendorLine>>(StringComparer.Ordinal);
        var lines = _vendorLines.Value;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.ClassId is not null)
            {
                if (!map.TryGetValue(line.ClassId, out var list))
                {
                    list = [];
                    map[line.ClassId] = list;
                }
                list.Add(line);
            }
            if ((i & 0x7FF) == 0) await Task.Delay(1).ConfigureAwait(false);
        }
        _vendorByClass = map;
    }

    /// <summary>
    /// Union corpus over released classes only (global scope).
    /// </summary>
    public IReadOnlyList<(string Pattern, string Real)> RealLinesGlobal() =>
        _globalLines ??= BuildGlobalLines();

    /// <summary>
    /// Browser warm-up for the global scope: the same lines as
    /// <see cref="BuildGlobalLines"/>, built over yields so a 100k-line vendor
    /// pass never becomes one long task on the WASM thread.
    /// </summary>
    public async Task PrewarmGlobalLinesAsync()
    {
        if (_globalLines is not null) return;
        var vendor = _vendorLines.Value;
        var inGame = new List<VendorLine>(vendor.Count);
        for (var i = 0; i < vendor.Count; i++)
        {
            var line = vendor[i];
            if (line.ClassId is not null && !_inGameClassIds.Contains(line.ClassId)) continue;
            inGame.Add(line);
            if ((i & 0x7FF) == 0) await Task.Delay(1).ConfigureAwait(false);
        }

        var seen = new HashSet<(string Pattern, string Real)>();
        var result = new List<(string Pattern, string Real)>(inGame.Count + _inGameMods.Count);
        void Add(string pattern, string real)
        {
            if (seen.Add((pattern, real))) result.Add((pattern, real));
        }

        // Keep this in lockstep with BuildGlobalLines: vendor/range lines can
        // omit the plain form, and a fragment that only matches the ranged
        // form would fail on ordinary pastes and in the test lab.
        foreach (var mod in _inGameMods)
            foreach (var sl in mod.StatLines)
                foreach (var real in RealForms(sl)) Add(sl.Pattern, real);
        foreach (var line in UniversalLines)
            Add(CatalogLineNormalizer.Normalize(line), line);
        foreach (var cls in _inGameCatalogClasses)
        {
            var line = $"Item Class: {cls.Name}";
            Add(CatalogLineNormalizer.Normalize(line), line);
        }
        for (var i = 0; i < inGame.Count; i++)
        {
            var line = inGame[i];
            Add(line.Pattern ?? SafetyPattern(line.Line), line.Line);
            if ((i & 0x7FF) == 0) await Task.Delay(1).ConfigureAwait(false);
        }
        _globalLines = result;
    }

    /// <summary>Global explain lines, excluding universal non-mod text.</summary>
    public IReadOnlyList<(string Pattern, string Real)> MatchableLinesGlobal() =>
        RealLinesGlobal()
            .Where(x => !UniversalPatterns.Contains(x.Pattern))
            .ToList();

    /// <summary>
    /// Catalog-backed explain corpus. Explain only needs the lines that can
    /// map to a catalog mod; the full vendor/stash corpus is much larger and
    /// belongs to the safety oracle, not the reverse lookup.
    /// </summary>
    /// <summary>
    /// Catalog lines for regex safety proofs. Same lines as
    /// <see cref="ExplainLines"/> but unsorted: the proof only iterates, and
    /// sorting tens of thousands of tuples was the first-use long task in the
    /// browser. Cached per scope.
    /// </summary>
    public IReadOnlyList<(string Pattern, string Real)> ProofLines(string? itemClass) =>
        itemClass is null
            ? _proofGlobal.Value
            : _proofByClass.GetOrAdd(
                itemClass,
                id => new Lazy<IReadOnlyList<(string Pattern, string Real)>>(
                    () => BuildProofLines(id), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>
    /// Proof lines containing a mandatory literal. A range form with a clean
    /// literal tail can only match lines containing that tail, so the proof
    /// scan can skip the rest of the corpus.
    /// </summary>
    public IReadOnlyList<(string Pattern, string Real)> ProofLinesWithLiteral(
        string? itemClass, string literal)
    {
        if (literal.Length < 3) return ProofLines(itemClass);
        return _proofByLiteral.GetOrAdd((itemClass, literal), key =>
            ProofLines(key.Class)
                .Where(line => line.Real.Contains(key.Literal, StringComparison.OrdinalIgnoreCase))
                .ToList());
    }

    private IReadOnlyList<(string Pattern, string Real)> BuildProofLines(string? itemClass)
    {
        var seen = new HashSet<(string Pattern, string Real)>();
        var lines = new List<(string Pattern, string Real)>();
        void Add(string pattern, string real)
        {
            if (seen.Add((pattern, real))) lines.Add((pattern, real));
        }

        foreach (var mod in _inGameMods)
        {
            if (itemClass is not null &&
                !mod.Classes.Contains(itemClass, StringComparer.Ordinal))
                continue;
            foreach (var sl in mod.StatLines)
                foreach (var real in RealForms(sl)) Add(sl.Pattern, real);
        }
        foreach (var line in UniversalLines)
            Add(CatalogLineNormalizer.Normalize(line), line);
        if (itemClass is null)
        {
            foreach (var cls in _inGameCatalogClasses)
            {
                var line = $"Item Class: {cls.Name}";
                Add(CatalogLineNormalizer.Normalize(line), line);
            }
        }
        else if (FindItemClass(itemClass) is { } cls)
        {
            var line = $"Item Class: {cls.Name}";
            Add(CatalogLineNormalizer.Normalize(line), line);
        }
        return lines;
    }

    public IReadOnlyList<(string Pattern, string Real)> ExplainLines(string? itemClass)
    {
        var mods = itemClass is null
            ? _inGameMods
            : _inGameMods.Where(m => m.Classes.Contains(itemClass, StringComparer.Ordinal)).ToList();
        var lines = new List<(string Pattern, string Real)>();
        foreach (var mod in mods)
            foreach (var sl in mod.StatLines)
            {
                lines.Add((sl.Pattern, sl.Line));
                var advanced = AdvancedStatLine.For(sl);
                if (!string.Equals(advanced, sl.Line, StringComparison.Ordinal))
                    lines.Add((sl.Pattern, advanced));
            }
        lines.AddRange(UniversalLines.Select(l => (CatalogLineNormalizer.Normalize(l), l)));
        if (itemClass is null)
            lines.AddRange(_inGameCatalogClasses.Select(c =>
                (CatalogLineNormalizer.Normalize($"Item Class: {c.Name}"), $"Item Class: {c.Name}")));
        else
        {
            var cls = FindItemClass(itemClass);
            if (cls is not null)
                lines.Add((CatalogLineNormalizer.Normalize($"Item Class: {cls.Name}"), $"Item Class: {cls.Name}"));
        }
        return lines
            .Distinct()
            .OrderBy(x => x.Pattern, StringComparer.Ordinal)
            .ThenBy(x => x.Real, StringComparer.Ordinal)
            .ToList();
    }

    private IReadOnlyList<(string Pattern, string Real)> BuildGlobalLines()
    {
        var vendor = InGameVendorLines().ToList();
        var seen = new HashSet<(string Pattern, string Real)>();
        var result = new List<(string Pattern, string Real)>(vendor.Count + _inGameMods.Count);
        void Add(string pattern, string real)
        {
            if (seen.Add((pattern, real))) result.Add((pattern, real));
        }

        // Always include both the plain and advanced forms of every catalog
        // line. Vendor/range lines alone can be missing the plain form, and a
        // fragment that matches only the ranged form would fail on ordinary
        // pastes and in the test lab.
        foreach (var mod in _inGameMods)
            foreach (var sl in mod.StatLines)
                foreach (var real in RealForms(sl)) Add(sl.Pattern, real);
        foreach (var line in UniversalLines)
            Add(CatalogLineNormalizer.Normalize(line), line);
        foreach (var cls in _inGameCatalogClasses)
        {
            var line = $"Item Class: {cls.Name}";
            Add(CatalogLineNormalizer.Normalize(line), line);
        }
        foreach (var line in vendor)
            Add(line.Pattern ?? SafetyPattern(line.Line), line.Line);
        return result;
    }

    /// <summary>
    /// All distinct mods that have a stat line with the given (normalized) pattern.
    /// Used by the explainer to reverse a matched copy-text line into its mods.
    /// </summary>
    public IReadOnlyList<ModEntry> ModsWithPattern(string pattern)
    {
        return _modsByPattern.Value.TryGetValue(pattern, out var mods) ? mods : [];
    }

    private Dictionary<string, List<ModEntry>> BuildModsByPattern()
    {
        // Hand-built on purpose: this index is the first thing a paste with
        // tier ranges touches, and LINQ GroupBy/Distinct made that first use
        // a multi-second task in the browser. Mods are visited once, so a
        // repeated pattern within one mod is always the previous entry.
        var result = new Dictionary<string, List<ModEntry>>(StringComparer.Ordinal);
        foreach (var mod in _inGameMods)
        {
            foreach (var line in mod.StatLines)
            {
                if (!result.TryGetValue(line.Pattern, out var list))
                    result[line.Pattern] = list = [];
                if (list.Count == 0 || !string.Equals(list[^1].Id, mod.Id, StringComparison.Ordinal))
                    list.Add(mod);
            }
        }
        return result;
    }

    /// <summary>
    /// Shortest fingerprint for a mod line on a given item class. Uses the
    /// catalog's precomputed fingerprint, falling back to the live index when
    /// absent. When <paramref name="avoidPlaceholder"/> is true, candidates that
    /// contain the digit placeholder are skipped (a longer plain-literal fragment
    /// may be returned). When <paramref name="caseInsensitive"/> is true, the
    /// precomputed (case-sensitive) fingerprint is bypassed and the live
    /// case-insensitive index is used, so the result is unique under the game's
    /// case-insensitive matching. Returns null when the line is not present on
    /// the class.
    /// </summary>
    public string? Fingerprint(string modId, string linePattern, string? itemClass, bool avoidPlaceholder = false, bool caseInsensitive = false)
    {
        if (itemClass is null) return null;
        if (!_modsById.TryGetValue(modId, out var mod)) return null;
        if (!caseInsensitive)
        {
            foreach (var sl in mod.StatLines)
            {
                if (sl.Pattern != linePattern) continue;
                if (sl.Fingerprints.TryGetValue(itemClass, out var fp) && !string.IsNullOrEmpty(fp))
                {
                    if (!avoidPlaceholder || fp.IndexOf(SuffixIndex.DigitPlaceholder) < 0) return fp;
                }
            }
        }
        if (!TryGetClassIndex(itemClass, out var ci)) return null;
        if (!ci.PatternToIndex.TryGetValue(linePattern, out var idx)) return null;
        var index = caseInsensitive ? ci.FoldIndex : ci.Index;
        return index.ShortestUniqueSubstring(idx, avoidPlaceholder);
    }

    /// <summary>
    /// The class base fingerprint ("Item Class: X" line). Uses the class
    /// entry's precomputed fingerprint, or falls back to the shortest unique
    /// substring when unavailable. When <paramref name="caseInsensitive"/> is
    /// true, the precomputed fingerprint is bypassed and the case-insensitive
    /// index is used so the anchor stays unique under case-folded matching.
    /// </summary>
    public string? ClassFingerprint(string itemClass, bool caseInsensitive = false)
    {
        var entry = _catalog.ItemClasses.FirstOrDefault(c => c.Id == itemClass);
        if (!caseInsensitive && entry is not null && !string.IsNullOrEmpty(entry.BaseFingerprint)) return entry.BaseFingerprint;
        if (!TryGetClassIndex(itemClass, out var ci)) return null;
        var index = caseInsensitive ? ci.FoldIndex : ci.Index;
        return index.ShortestUniqueSubstring(ci.ClassLineIndex);
    }

    /// <summary>
    /// True when the fragment occurs in every corpus line whose pattern is in
    /// <paramref name="allowedPatterns"/> and in no other line of the class
    /// corpus (false-positive oracle).
    /// </summary>
    public bool FragmentSafeOnClass(
        string itemClass, string fragment, IReadOnlyCollection<string> allowedPatterns,
        bool includeSafety = true, bool includeUniversal = true)
    {
        if (!TryGetClassIndex(itemClass, out var ci)) return false;
        var matched = ci.Index.LinesMatching(fragment);
        var any = false;
        foreach (var lineIndex in matched)
        {
            var pattern = ci.Corpus[lineIndex];
            if (!includeSafety && ((pattern.Length > 0 && pattern[0] == SafetyPatternMarker) || ci.SafetyOnlyPatterns.Contains(pattern))) continue;
            if (!includeUniversal && UniversalPatterns.Contains(pattern)) continue;
            any = true;
            if (!allowedPatterns.Contains(pattern)) return false;
        }
        return any;
    }

    /// <summary>
    /// True when a regex fragment matches at least one real class-corpus line
    /// whose pattern is allowed, and no real line whose pattern is not allowed.
    /// Matching is case-insensitive to mirror the game. Used to validate
    /// value-threshold patterns against actual copy text.
    /// </summary>
    public bool RegexSafeOnClass(string itemClass, string regexFragment, IReadOnlyCollection<string> allowedPatterns,
        string? literal = null)
    {
        if (!TryGetClassIndex(itemClass, out var ci)) return false;
        var matchedAny = false;
        var lines = literal is null ? ci.AllRealLines : ci.LinesWithLiteral(literal);
        foreach (var (pattern, real) in lines)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(real, regexFragment, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
            matchedAny = true;
            if (!allowedPatterns.Contains(pattern)) return false;
        }
        return matchedAny;
    }

    /// <summary>
    /// Shortest fingerprint for a mod line over the union of all class corpora
    /// (global / no-class mode). Uses the same placeholder-avoidance semantics as
    /// <see cref="Fingerprint"/>. When <paramref name="caseInsensitive"/> is true
    /// the case-insensitive union index is used. Returns null when the line has no
    /// unique substring in the union corpus.
    /// </summary>
    public string? GlobalFingerprint(string modId, string linePattern, bool avoidPlaceholder, bool caseInsensitive = false)
    {
        if (!_modsById.TryGetValue(modId, out _)) return null;
        return ShortestUniqueSubstringForPattern(linePattern, null, avoidPlaceholder, caseInsensitive);
    }

    /// <summary>
    /// Shortest substring of a normalized pattern that is unique in the scope
    /// (one class, or the union when <paramref name="itemClass"/> is null).
    /// </summary>
    public string? ShortestUniqueSubstringForPattern(
        string linePattern, string? itemClass, bool avoidPlaceholder, bool caseInsensitive = true)
    {
        if (itemClass is not null)
        {
            if (!TryGetClassIndex(itemClass, out var ci)) return null;
            if (!ci.PatternToIndex.TryGetValue(linePattern, out var idx)) return null;
            var index = caseInsensitive ? ci.FoldIndex : ci.Index;
            return index.ShortestUniqueSubstring(idx, avoidPlaceholder);
        }
        var union = _union.Value;
        if (!union.PatternToIndex.TryGetValue(linePattern, out var unionIdx)) return null;
        var unionIndex = caseInsensitive ? union.FoldIndex : union.Index;
        return unionIndex.ShortestUniqueSubstring(unionIdx, avoidPlaceholder);
    }

    /// <summary>
    /// Global analogue of <see cref="RegexSafeOnClass"/> over the union corpus:
    /// the fragment must match at least one real line whose pattern is allowed and
    /// no real line whose pattern is not allowed. Matching is case-insensitive.
    /// </summary>
    public bool GlobalRegexSafe(string regexFragment, IReadOnlyCollection<string> allowedPatterns,
        string? literal = null)
    {
        var matchedAny = false;
        var lines = literal is null
            ? RealLinesGlobal()
            : _globalByLiteral.GetOrAdd(literal, key => RealLinesGlobal()
                .Where(x => x.Real.Contains(key, StringComparison.OrdinalIgnoreCase))
                .ToList());
        foreach (var (pattern, real) in lines)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(real, regexFragment, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
            matchedAny = true;
            if (!allowedPatterns.Contains(pattern)) return false;
        }
        return matchedAny;
    }

    /// <summary>Plain and advanced copy-text forms of one catalog stat line.
    /// The advanced form is what the game's Highlight search targets, so the
    /// oracle must see both; fixed lines yield one form.</summary>
    private static IEnumerable<string> RealForms(StatLineEntry sl)
    {
        yield return sl.Line;
        var advanced = AdvancedStatLine.For(sl);
        if (!string.Equals(advanced, sl.Line, StringComparison.Ordinal))
            yield return advanced;
    }

    /// <summary>Groups real lines by their normalized pattern once.</summary>
    private static Dictionary<string, List<(string Pattern, string Real)>> GroupByPattern(
        IReadOnlyList<(string Pattern, string Real)> lines)
    {
        var map = new Dictionary<string, List<(string Pattern, string Real)>>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (!map.TryGetValue(line.Pattern, out var list))
                map[line.Pattern] = list = [];
            list.Add(line);
        }
        return map;
    }

    /// <summary>
    /// A literal run from a catalog pattern that every matching copy-text
    /// line must contain (letters/spaces/percent, at least three chars). Used
    /// to skip unrelated lines before running a regex, which keeps the
    /// value-threshold oracle cheap even in the browser.
    /// </summary>
    public static string? LiteralProbe(string pattern)
    {        var best = string.Empty;
        var run = new System.Text.StringBuilder();
        void Consider()
        {
            var text = run.ToString().Trim();
            if (text.Length > best.Length) best = text;
            run.Clear();
        }
        foreach (var ch in pattern)
        {
            if (ch == SuffixIndex.DigitPlaceholder || !(char.IsLetter(ch) || ch is ' ' or '%' or '\''))
            {
                Consider();
                continue;
            }
            run.Append(ch);
        }
        Consider();
        return best.Length >= 3 ? best : null;
    }

    /// <summary>
    /// Patterns in the scope whose text contains <paramref name="literal"/>
    /// (case-insensitive). A regex fragment that contains this literal can
    /// only match those patterns, so the selector's oracle can skip the rest
    /// of the corpus. The literal must not contain the digit placeholder.
    /// </summary>
    public IReadOnlyList<string> PatternsMatchingLiteral(string literal, string? itemClass)
    {
        if (literal.Length == 0) return [];
        if (itemClass is not null)
        {
            if (!TryGetClassIndex(itemClass, out var ci)) return [];
            return ci.FoldIndex.LinesMatching(literal).Select(i => ci.Corpus[i]).ToList();
        }
        var union = _union.Value;
        return union.FoldIndex.LinesMatching(literal).Select(i => union.Index.ClassCorpus[i]).ToList();
    }

    private UnionIndex BuildUnionIndex(bool includeNotInGame)
    {
        var mods = includeNotInGame ? _catalog.Mods : _inGameMods;
        var classes = includeNotInGame ? _catalog.ItemClasses : _inGameCatalogClasses;
        var vendor = includeNotInGame ? _vendorLines.Value : InGameVendorLines().ToList();
        var patterns = mods.SelectMany(m => m.StatLines).Select(sl => sl.Pattern)
            .Concat(UniversalLines.Select(CatalogLineNormalizer.Normalize))
            .Concat(classes.Select(c => CatalogLineNormalizer.Normalize($"Item Class: {c.Name}")))
            .Concat(vendor.Select(l => l.Pattern ?? SafetyPattern(l.Line)))
            .Distinct().ToList();
        patterns.Sort(StringComparer.Ordinal);
        var patternToIndex = new Dictionary<string, int>();
        for (var i = 0; i < patterns.Count; i++) patternToIndex[patterns[i]] = i;

        var vendorPatterns = vendor
            .Where(l => !string.IsNullOrWhiteSpace(l.Pattern))
            .Select(l => l.Pattern!)
            .ToHashSet(StringComparer.Ordinal);
        var realLines = mods
            .SelectMany(m => m.StatLines)
            .Where(sl => !vendorPatterns.Contains(sl.Pattern))
            .SelectMany(sl => RealForms(sl).Select(real => (sl.Pattern, real)))
            .Concat(UniversalLines.Select(l => (CatalogLineNormalizer.Normalize(l), l)))
            .Concat(classes.Select(c => (CatalogLineNormalizer.Normalize($"Item Class: {c.Name}"), $"Item Class: {c.Name}")))
            .Concat(vendor.Select(l => (l.Pattern ?? SafetyPattern(l.Line), l.Line)))
            .Distinct()
            .ToList();

        return new UnionIndex
        {
            Patterns = patterns,
            PatternToIndex = patternToIndex,
            RealLines = realLines,
        };
    }

    /// <summary>Normalized pattern used for a real item line by the oracle.</summary>
    public string PatternForSafetyLine(string line) => VendorPattern(line, KnownPatterns());

    private HashSet<string> KnownPatterns()
    {
        lock (_knownLock)
            return _knownPatterns ??=
                _inGameMods.SelectMany(m => m.StatLines)
                    .Select(sl => sl.Pattern)
                    .Concat(UniversalPatterns)
                    .Concat(_inGameCatalogClasses.Select(c => CatalogLineNormalizer.Normalize($"Item Class: {c.Name}")))
                    .ToHashSet(StringComparer.Ordinal);
    }

    private string VendorPattern(string line, HashSet<string> known)
    {
        var normalized = CatalogLineNormalizer.Normalize(line);
        // PoE1 catalog patterns omit a leading '+' so tiers copied with and
        // without it share one target. Apply the same canonical form to
        // captured safety lines before deciding whether they are a target.
        if (Syntax.Game == "poe1" && normalized.StartsWith('+'))
            normalized = normalized[1..];
        return known.Contains(normalized) ? normalized : SafetyPatternMarker + normalized;
    }

    /// <summary>
    /// Foreign vendor text (base properties, captions, names, requirements)
    /// always gets a safety pattern, even when its normalized text happens to
    /// equal a catalog stat pattern. Otherwise a boot's "20% increased Movement
    /// Speed" base property would be treated as another copy of the explicit
    /// Movement Speed affix and would poison recall/target grouping.
    /// </summary>
    private static string SafetyPattern(string line) =>
        SafetyPatternMarker + CatalogLineNormalizer.Normalize(line);

    private bool TryGetClassIndex(string classId, out ClassIndex ci)
    {
        if (!_catalogClassIds.Contains(classId))
        {
            ci = null!;
            return false;
        }
        var lazy = _classIndexes.GetOrAdd(
            classId,
            id => new Lazy<ClassIndex?>(
                () => BuildClassIndex(id), LazyThreadSafetyMode.ExecutionAndPublication));
        var built = lazy.Value;
        ci = built!;
        return built is not null;
    }

    /// <summary>
    /// Builds one class index on demand. The old eager build scanned every
    /// vendor line once per class and made the first value-threshold compile
    /// wait for all classes; a single class is enough for every caller.
    /// </summary>
    private ClassIndex? BuildClassIndex(string classId)
    {
        var cls = _catalog.ItemClasses.FirstOrDefault(c => c.Id == classId);
        if (cls is null) return null;

        var patterns = new HashSet<string>(StringComparer.Ordinal);
        var reals = new HashSet<(string Pattern, string Real)>();
        void Add(string pattern, string real)
        {
            patterns.Add(pattern);
            reals.Add((pattern, real));
        }

        foreach (var u in UniversalLines)
            Add(CatalogLineNormalizer.Normalize(u), u);
        var classLine = $"Item Class: {cls.Name}";
        Add(CatalogLineNormalizer.Normalize(classLine), classLine);
        if (VendorByClass.TryGetValue(classId, out var classVendor))
        {
            foreach (var line in classVendor)
                Add(line.Pattern ?? SafetyPattern(line.Line), line.Line);
        }
        var catalogPatterns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in _catalog.Mods)
        {
            if (!mod.Classes.Contains(classId, StringComparer.Ordinal)) continue;
            foreach (var sl in mod.StatLines)
            {
                catalogPatterns.Add(sl.Pattern);
                foreach (var real in RealForms(sl)) Add(sl.Pattern, real);
            }
        }

        var corpus = patterns.ToList();
        corpus.Sort(StringComparer.Ordinal);
        var classLinePattern = CatalogLineNormalizer.Normalize(classLine);
        var classLineIndex = corpus.IndexOf(classLinePattern);
        var patternToIndex = new Dictionary<string, int>(corpus.Count, StringComparer.Ordinal);
        for (var i = 0; i < corpus.Count; i++) patternToIndex[corpus[i]] = i;

        var catalogSafety = new HashSet<string>(catalogPatterns, StringComparer.Ordinal);
        catalogSafety.UnionWith(UniversalPatterns);
        catalogSafety.Add(classLinePattern);
        var safetyOnly = patterns.Where(p => !catalogSafety.Contains(p))
            .ToHashSet(StringComparer.Ordinal);
        var sortedReal = reals
            .OrderBy(x => x.Pattern, StringComparer.Ordinal)
            .ThenBy(x => x.Real, StringComparer.Ordinal)
            .ToList();
        return new ClassIndex(corpus, classLineIndex, patternToIndex, safetyOnly, sortedReal);
    }
}

/// <summary>Normalizes a copy-text line into a value-agnostic pattern.</summary>
public static class CatalogLineNormalizer
{
    public const char DigitPlaceholder = SuffixIndex.DigitPlaceholder;

    public static string Normalize(string line)
    {
        var sb = new System.Text.StringBuilder(line.Length);
        var inDigit = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (char.IsAsciiDigit(c))
            {
                if (!inDigit)
                {
                    sb.Append(DigitPlaceholder);
                    inDigit = true;
                }
            }
            else if (c == '.' && inDigit && i + 1 < line.Length && char.IsAsciiDigit(line[i + 1]))
            {
                // Decimal values are one roll placeholder: 4.4% and 4% both
                // normalize to \x01%. Keep inDigit so the fractional digits do
                // not emit a second placeholder.
            }
            else
            {
                if (inDigit) inDigit = false;
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Digit-run normalization: every run of ASCII digits becomes one
    /// placeholder, so `0.17` becomes `\x01.\x01`. This matches the catalog
    /// renderer's pattern shape exactly, including decimal stats.
    /// </summary>
    public static string NormalizeDigitRuns(string line)
    {
        var sb = new System.Text.StringBuilder(line.Length);
        var inDigit = false;
        foreach (var c in line)
        {
            if (char.IsAsciiDigit(c))
            {
                if (!inDigit)
                {
                    sb.Append(DigitPlaceholder);
                    inDigit = true;
                }
            }
            else
            {
                inDigit = false;
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
