using System.Text.RegularExpressions;
using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Explain;

namespace PoeRegex.Web.Core;

/// <summary>
/// One query reconstructed into canonical workbench criteria. Phase 1 covers
/// the simple scope and one advanced slot, with unfactored fragments and
/// affix-name picks; anything else fails closed with a diagnostic.
/// </summary>
public sealed record ReconstructedQuery(
    bool Ok,
    string Query,
    string Mode,
    string? ItemClass,
    IReadOnlyList<WantedMod> Includes,
    IReadOnlyList<string> Excludes,
    bool MatchAll,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> ExternalIncludes,
    bool AlsoMatchQuality = false,
    ClassScope? ClassScope = null)
{
    public static ReconstructedQuery Failed(string query, string reason) =>
        new(false, query, "simple", null, [], [], false, [reason], []);

    public CompileResult? Recompile(EngineService engine) =>
        Ok
            ? engine.CompilePicks(
                Includes, Excludes, MatchAll, ItemClass, ExternalIncludes,
                ClassScope, AlsoMatchQuality)
            : null;
}

/// <summary>One reconstructed slot/scope with canonical picks.</summary>
public sealed record ReconstructedSlot(
    string SlotId,
    string ClassId,
    IReadOnlyList<WantedMod> Includes,
    bool MatchAll,
    bool AlsoMatchQuality = false);

/// <summary>Everything needed to apply a parsed query back to the workbench.</summary>
public sealed record ReconstructedWorkbench(
    bool Ok,
    string Mode,
    IReadOnlyList<ReconstructedSlot> Slots,
    IReadOnlyList<string> Excludes,
    IReadOnlyList<string> ExternalIncludes,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> Warnings,
    ClassScope? ClassScope = null)
{
    public static ReconstructedWorkbench Failed(string reason) =>
        new(false, "simple", [], [], [], [reason], []);

    public bool AlsoMatchQuality => Slots.Any(s => s.AlsoMatchQuality);

    /// <summary>Replaces the workbench criteria with the recovered picks.</summary>
    public void ApplyTo(WorkbenchState state)
    {
        if (!Ok || Slots.Count == 0) return;
        state.WithSuppressedNotifications(() =>
        {
            state.ResetVariantSlots();
            state.ClearChips(null);
            state.ClearGlobalClassScope();
            state.SetMode(Mode);

            if (Mode == "simple")
            {
                if (ClassScope is not null)
                    state.Global.ClassScope.CopyFrom(ClassScope);
                state.SetAlsoMatchQuality(null, Slots[0].AlsoMatchQuality);
                state.AddIncludes(null, Slots[0].Includes);
                state.SetMatchAll(null, Slots[0].MatchAll);
                state.SetExternalIncludes(ExternalIncludes);
                foreach (var id in Excludes) state.AddExclude(null, id);
                return;
            }

            state.SetExternalIncludes(ExternalIncludes);
            foreach (var slot in Slots)
            {
                state.EnsureSlotVariant(slot.SlotId, slot.ClassId);
                state.SetAlsoMatchQuality(slot.SlotId, slot.AlsoMatchQuality);
                state.AddIncludes(slot.SlotId, slot.Includes);
                state.SetMatchAll(slot.SlotId, slot.MatchAll);
                // Exclusions are global in the string, but a slot with only
                // exclusions still needs one to enroll (or it would vanish).
                foreach (var id in Excludes)
                    state.AddExclude(slot.SlotId, id);
            }
            state.FocusSlot(Slots[0].SlotId);
        });
    }

    /// <summary>Recompiles the recovered workbench and returns the query string.</summary>
    public string? Recompile(EngineService engine)
    {
        if (!Ok || Slots.Count == 0) return null;
        if (Mode == "simple")
            return engine.CompilePicks(
                Slots[0].Includes, Excludes, Slots[0].MatchAll, null, ExternalIncludes,
                ClassScope, Slots[0].AlsoMatchQuality).Query;
        if (Slots.Count == 1)
            return engine.CompilePicks(
                Slots[0].Includes, Excludes, Slots[0].MatchAll, Slots[0].ClassId,
                ExternalIncludes, alsoMatchQuality: Slots[0].AlsoMatchQuality).Query;
        return engine.Combine(
            Slots.Select(s => (s.SlotId, s.ClassId,
                (IEnumerable<WantedMod>)s.Includes, s.MatchAll, s.AlsoMatchQuality)),
            Excludes, allowOverflow: true, externalIncludes: ExternalIncludes).Query;
    }
}

/// <summary>
/// Reverse mapping for our own strings. It uses the shipped fragment table and
/// catalog affix names only; it does not run the shortest-form search.
/// </summary>
public sealed class QueryReconstructionService
{
    private readonly EngineService _engine;
    private readonly QueryImportService _anchors;
    private readonly Dictionary<string, List<ModEntry>> _byName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModFamily> _familyByKey =
        new(StringComparer.Ordinal);
    private IReadOnlyList<string>? _knownLines;

    public QueryReconstructionService(EngineService engine)
    {
        _engine = engine;
        _anchors = new QueryImportService(engine);

        // Reuse the picker's caches: PlayableMods and its family grouping are
        // already warm by the time a dialog opens, and rebuilding them here
        // used to freeze the first Preview for seconds.
        var playableMods = engine.PlayableMods();
        foreach (var mod in playableMods)
        {
            if (string.IsNullOrWhiteSpace(mod.Name)) continue;
            if (!_byName.TryGetValue(mod.Name, out var list))
            {
                list = [];
                _byName[mod.Name] = list;
            }
            list.Add(mod);
        }
        foreach (var family in ModFamilies.CachedGroup(playableMods))
            _familyByKey[family.Key] = family;
    }

    /// <summary>
    /// Full workbench reconstruction: simple, one advanced slot, or a multi-class
    /// paste. The caller compares <see cref="ReconstructedWorkbench.Recompile"/>
    /// with the source string before applying.
    /// </summary>
    /// <summary>
    /// Resolves only the class-anchor term(s), never the whole query. Running
    /// QueryImportService on a large mixed group can scan the corpus through
    /// explain and freeze the UI.
    /// </summary>
    private IReadOnlyList<string> AnchorClasses(string query)
    {
        var classes = new List<string>();
        foreach (var (rawPhrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            if (excluded) continue;
            var phrase = ItemPropertyTerms.TryRemoveQualityAlternative(rawPhrase, out var without)
                ? without
                : rawPhrase;
            if (!phrase.StartsWith(": ", StringComparison.Ordinal)) continue;
            if (IsPasteGroupPhrase(phrase)) continue; // a paste group, not the anchor
            classes.AddRange(_anchors.Import(_engine.Syntax.Quote(phrase)).Classes);
            break;
        }
        return classes.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Resolve one unquoted guide branch through the same name/fragment
    /// indexes used by the string importer. Family-keyword reconciliation is
    /// handled separately by <see cref="GuideImportService"/>.
    /// </summary>
    public bool TryResolveGuideTerm(
        string term, out List<WantedMod> picks, out string failure)
    {
        var used = new List<WantedMod>();
        return TryResolveTerm(term, null, used, out picks, out failure);
    }

    /// <summary>Global families for guide-keyword reconciliation.</summary>
    public IReadOnlyList<ModFamily> Families =>
        _familyByKey.Values.OrderBy(f => f.Key, StringComparer.Ordinal).ToList();

    /// <summary>
    /// True when a raw regex matches a known non-mod item line (class,
    /// rarity, requirement, item level) that the app can preserve as an
    /// imported external term. This is deliberately conservative: a typo such
    /// as `zzzz` should stay dropped instead of silently becoming a no-op.
    /// </summary>
    public bool MatchesKnownItemText(string pattern)
    {
        _knownLines ??= BuildKnownLines();
        return MatchesAnyLine(pattern, _knownLines);
    }

    private static bool MatchesAnyLine(string pattern, IReadOnlyList<string> lines)
    {
        if (pattern.Length == 0) return false;
        Regex regex;
        try
        {
            regex = new Regex(
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            return false;
        }

        foreach (var line in lines)
        {
            try
            {
                if (regex.IsMatch(line)) return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
        return false;
    }

    private IReadOnlyList<string> BuildKnownLines()
    {
        var lines = new List<string>();
        foreach (var itemClass in _engine.Classes)
            lines.Add($"Item Class: {itemClass.Name}");
        lines.AddRange(EngineCorpus.UniversalLines);
        return lines;
    }

    /// <summary>Normalize a guide class filter prefix (`s:`/`S:`) to the literal item-class line.</summary>
    public string? NormalizeClassFilter(string term)
    {
        if (!term.StartsWith("s:", StringComparison.OrdinalIgnoreCase)) return null;
        var content = term[2..].Trim();
        if (content.Length == 0) return null;
        var candidate = "Item Class: " + content;
        return MatchesKnownItemText(candidate) ? candidate : null;
    }

    public ReconstructedWorkbench ReconstructWorkbench(string query)
    {
        if (!_engine.DataReady)
            return ReconstructedWorkbench.Failed("fragment table is not loaded");
        if (!string.Equals(_engine.TargetModel, FragmentTable.AdvancedRanges, StringComparison.Ordinal))
            return ReconstructedWorkbench.Failed($"target model '{_engine.TargetModel}' is not supported");

        var shape = QueryShape.Validate(query);
        if (shape.Count > 0)
            return ReconstructedWorkbench.Failed("invalid query shape: " + shape[0]);

        var anchored = AnchorClasses(query);
        if (anchored.Count > 1)
        {
            var paste = ReconstructPaste(query, anchored);
            if (paste.Ok && EquivalentQuery(paste.Recompile(_engine), query))
                return paste;
            var simpleScope = ReconstructSimpleClassScope(query, anchored);
            if (simpleScope.Ok) return simpleScope;
            return paste;
        }
        if (anchored.Count == 1 && AnchorHasQuality(query))
        {
            var simpleScope = ReconstructSimpleClassScope(query, anchored);
            if (simpleScope.Ok) return simpleScope;
        }

        var single = Reconstruct(query);
        if (!single.Ok)
            return ReconstructedWorkbench.Failed(single.Diagnostics.FirstOrDefault() ?? "reconstruction failed");
        if (single.ItemClass is not null && single.Includes.Count == 0 &&
            single.Excludes.Count == 0 && single.ExternalIncludes.Count == 0 &&
            !single.AlsoMatchQuality)
            return ReconstructedWorkbench.Failed(
                "a class-only advanced string cannot be represented by a slot without picks or exclusions");

        var slotId = single.ItemClass is null
            ? "global"
            : SlotForClass(single.ItemClass, new HashSet<string>(StringComparer.Ordinal)) ?? "weapon";
        var slot = new ReconstructedSlot(
            slotId, single.ItemClass ?? "", single.Includes, single.MatchAll,
            single.AlsoMatchQuality);
        return new ReconstructedWorkbench(
            true, single.ItemClass is null ? "simple" : "advanced",
            [slot], single.Excludes, single.ExternalIncludes, [], []);
    }

    private bool AnchorHasQuality(string query)
    {
        foreach (var (phrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            if (excluded) continue;
            if (!phrase.StartsWith(": ", StringComparison.Ordinal)) continue;
            if (IsPasteGroupPhrase(phrase)) continue;
            return ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out _);
        }
        return false;
    }

    private ReconstructedWorkbench ReconstructPaste(string query, IReadOnlyList<string> scope)
    {
        // The string does not carry the chosen family when a hybrid and a
        // single-line family share one class fragment. Try the primary
        // resolution first, then a single-line-preferred pass that resolves
        // those ambiguous groups to the narrower family.
        var primary = ReconstructPaste(query, scope, preferSingleLine: false);
        if (primary.Ok) return primary;
        var fallback = ReconstructPaste(query, scope, preferSingleLine: true);
        return fallback.Ok ? fallback : primary;
    }

    private ReconstructedWorkbench ReconstructPaste(
        string query, IReadOnlyList<string> scope, bool preferSingleLine)
    {
        var classes = scope.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var builds = classes.ToDictionary(c => c, c => new SlotBuild(c), StringComparer.Ordinal);
        var excludes = new List<string>();
        var externalIncludes = new List<string>();
        var warnings = new List<string>();
        var usedByClass = classes.ToDictionary(
            c => c, _ => new List<WantedMod>(), StringComparer.Ordinal);
        var usedExcludes = new List<WantedMod>();

        foreach (var (rawPhrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            if (excluded)
            {
                if (!TryResolveSinglePick(rawPhrase, null, usedExcludes, out var excludedPick, out _,
                        new HashSet<string>(excludes, StringComparer.Ordinal), preferSingleLine))
                {
                    excludes.Add(RawExclusion.Encode(rawPhrase));
                    continue;
                }
                excludes.Add(excludedPick!.ModId);
                AddUnique(usedExcludes, excludedPick);
                foreach (var used in usedByClass.Values) AddUnique(used, excludedPick);
                continue;
            }

            var rawIsPasteGroup = rawPhrase.StartsWith(": ", StringComparison.Ordinal) &&
                                  IsPasteGroupPhrase(rawPhrase);
            var phrase = rawPhrase;
            var hasQuality = false;
            if (ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out var without))
            {
                hasQuality = true;
                phrase = without;
            }

            if (phrase.StartsWith(": ", StringComparison.Ordinal))
            {
                if (!rawIsPasteGroup)
                    continue; // anchor (global or per-slot) or class-only constraint
                string classPart;
                string fragPart;
                if (IsPasteGroupPhrase(phrase))
                {
                    var separator = TopLevelSeparator(phrase);
                    classPart = phrase[..separator];
                    fragPart = phrase[(separator + 1)..];
                }
                else
                {
                    // Quality was the only alternative after the class prefix.
                    classPart = phrase;
                    fragPart = "";
                }
                var others = _anchors.Import(_engine.Syntax.Quote(classPart)).Classes;
                if (others.Count == 0)
                    return ReconstructedWorkbench.Failed($"group '{classPart}' does not resolve to a class");
                var targets = classes.Where(c => !others.Contains(c, StringComparer.Ordinal)).ToList();
                if (targets.Count == 0)
                    return ReconstructedWorkbench.Failed($"group '{classPart}' targets no selected class");

                if (hasQuality)
                    foreach (var target in targets)
                        builds[target].AlsoMatchQuality = true;
                if (fragPart.Length == 0)
                {
                    if (!hasQuality)
                        return ReconstructedWorkbench.Failed(
                            $"group '{classPart}' has no recoverable pick");
                    continue;
                }
                if (!TryResolvePasteGroup(fragPart, targets, usedByClass[targets[0]], out var picks, out var why, preferSingleLine))
                    return ReconstructedWorkbench.Failed(why);
                foreach (var target in targets)
                {
                    var scoped = picks.Select(p => ScopePickForClass(p, target)).ToList();
                    builds[target].Add(scoped);
                    foreach (var pick in scoped) AddUnique(usedByClass[target], pick);
                }
                continue;
            }

            if (phrase.Length == 0)
            {
                if (hasQuality)
                {
                    foreach (var build in builds.Values)
                        build.AlsoMatchQuality = true;
                    continue;
                }
                return ReconstructedWorkbench.Failed("empty query term");
            }

            if (!TryResolvePasteGroup(phrase, classes, usedByClass[classes[0]], out var shared, out var sharedWhy, preferSingleLine))
            {
                if (IsExternalLiteral(phrase) || MatchesKnownItemText(phrase))
                {
                    externalIncludes.Add(phrase);
                    continue;
                }
                return ReconstructedWorkbench.Failed(sharedWhy);
            }
            if (hasQuality)
                foreach (var build in builds.Values)
                    build.AlsoMatchQuality = true;
            foreach (var target in classes)
            {
                var scoped = shared.Select(p => ScopePickForClass(p, target)).ToList();
                builds[target].Add(scoped);
                foreach (var pick in scoped) AddUnique(usedByClass[target], pick);
            }
        }

        var multiPickGroup = builds.Values.FirstOrDefault(b => b.Tokens > 1 && b.HasMultiPick);
        if (multiPickGroup is not null)
            return ReconstructedWorkbench.Failed(
                $"class '{multiPickGroup.ClassId}' has an all-of group that is not a single pick");

        var empty = builds.Values.FirstOrDefault(b => b.Picks.Count == 0 && !b.AlsoMatchQuality);
        if (empty is not null && excludes.Count == 0)
            return ReconstructedWorkbench.Failed(
                $"class '{empty.ClassId}' has no recoverable picks; a class-only anchor cannot be applied");

        var slots = new List<ReconstructedSlot>();
        var usedSlots = new HashSet<string>(StringComparer.Ordinal);
        var rings = builds.Values.Where(b => b.ClassId == "Ring").ToList();
        if (rings.Count > 0)
        {
            var ringPicks = rings.SelectMany(b => b.Picks).ToList();
            slots.Add(new ReconstructedSlot("ring1", "Ring", ringPicks,
                rings.Any(b => b.Tokens > 1),
                rings.Any(b => b.AlsoMatchQuality)));
            usedSlots.Add("ring1");
            if (rings.Sum(b => b.Picks.Count) > 0)
                warnings.Add("ring1/ring2 merge into one Ring scope (accepted)");
        }

        foreach (var build in builds.Values.Where(b => b.ClassId != "Ring")
                     .OrderBy(b => b.ClassId, StringComparer.Ordinal))
        {
            var slotId = SlotForClass(build.ClassId, usedSlots);
            if (slotId is null)
                return ReconstructedWorkbench.Failed($"class '{build.ClassId}' has no free gear slot");
            usedSlots.Add(slotId);
            slots.Add(new ReconstructedSlot(
                slotId, build.ClassId, build.Picks, build.Tokens > 1,
                build.AlsoMatchQuality));
        }

        var recompiled = new ReconstructedWorkbench(
            true, "advanced", slots, excludes, externalIncludes, [], warnings).Recompile(_engine);
        if (EquivalentQuery(recompiled, query) || SameModsAndQuality(recompiled, query))
            return new ReconstructedWorkbench(
                true, "advanced", slots, excludes, externalIncludes, [], warnings);

        // Same-class all-of falls back to any-of in the shipped composer; try
        // the any-of form before failing.
        var anyOf = slots.Select(s => s with { MatchAll = false }).ToList();
        var fallback = new ReconstructedWorkbench(
            true, "advanced", anyOf, excludes, externalIncludes, [], warnings).Recompile(_engine);
        if (EquivalentQuery(fallback, query) || SameModsAndQuality(fallback, query))
        {
            warnings.Add("same-class all-of falls back to any-of (accepted)");
            return new ReconstructedWorkbench(
                true, "advanced", anyOf, excludes, externalIncludes, [], warnings);
        }

        return ReconstructedWorkbench.Failed(
            $"recompiled paste differs (got '{recompiled}'; any-of '{fallback}')");
    }

    /// <summary>Compares queries after canonicalizing the Quality property alias.</summary>
    private bool EquivalentQuery(string? left, string? right) =>
        left is not null && right is not null &&
        (string.Equals(left, right, StringComparison.Ordinal) ||
         string.Equals(
             CanonicalizeQualityAliases(left),
             CanonicalizeQualityAliases(right),
             StringComparison.Ordinal));

    private string CanonicalizeQualityAliases(string query)
    {
        var parts = new List<string>();
        foreach (var (phrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            var normalized = excluded ? phrase : ItemPropertyTerms.NormalizeQualityAlias(phrase);
            parts.Add(excluded
                ? _engine.Syntax.FormatExclusion(normalized)
                : _engine.Syntax.Quote(normalized));
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// A canonical planner may choose a different but equivalent fragment
    /// shape (family text vs a proven range). Compare the catalog mods the
    /// queries recall, not only the bytes.
    /// </summary>
    private bool SameModsAndQuality(string? left, string? right)
    {
        if (left is null || right is null) return false;
        if (QualitySignature(left) != QualitySignature(right)) return false;
        var a = _engine.Explain(left).Mods
            .Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        var b = _engine.Explain(right).Mods
            .Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        return a.Count > 0 && a.SequenceEqual(b);
    }

    private string QualitySignature(string query)
    {
        var parts = new List<string>();
        foreach (var (phrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            if (excluded) continue;
            var hasQuality = ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out _);
            parts.Add(hasQuality ? "q" : "n");
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join("", parts);
    }

    private bool TryResolveGroup(
        string term, string? itemClass, IReadOnlyList<WantedMod> used,
        out List<WantedMod> picks, out string failure, bool preferSingleLine = false)
    {
        if (TryResolveSinglePick(term, itemClass, used, out var single, out _, preferSingleLine: preferSingleLine))
        {
            picks = [single!];
            failure = "";
            return true;
        }
        return TryResolveTerm(term, itemClass, used, out picks, out failure, preferSingleLine);
    }

    /// <summary>
    /// Resolves a paste group that may target several classes. New composer
    /// output uses a global fragment for a bucket spanning classes, while
    /// older output used the first target's class fragment; try both scopes.
    /// </summary>
    private bool TryResolvePasteGroup(
        string term, IReadOnlyList<string> targets, IReadOnlyList<WantedMod> used,
        out List<WantedMod> picks, out string failure, bool preferSingleLine = false)
    {
        failure = "";
        if (targets.Count == 1)
            return TryResolveGroup(term, targets[0], used, out picks, out failure, preferSingleLine);

        foreach (var target in targets)
        {
            if (TryResolveGroup(term, target, used, out picks, out var scopedFailure, preferSingleLine))
                return true;
            failure = scopedFailure;
        }

        // The multi-class bucket is emitted with the global fragment.
        if (TryResolveGroup(term, null, used, out picks, out _, preferSingleLine))
        {
            failure = "";
            return true;
        }
        return false;
    }

    /// <summary>
    /// Re-anchors a globally resolved family pick to one target class so the
    /// slot's chip names a mod that exists on that class.
    /// </summary>
    private WantedMod ScopePickForClass(WantedMod pick, string itemClass)
    {
        var mod = _engine.FindMod(pick.ModId);
        if (mod is null ||
            mod.Classes.Count == 0 ||
            mod.Classes.Contains(itemClass, StringComparer.Ordinal))
            return pick;
        if (mod.Family.Length == 0 || !_familyByKey.TryGetValue(mod.Family, out var family))
            return pick;

        var scoped = FamilyPickFor(family, itemClass);
        return pick.IsNamePick ? scoped with { Names = pick.Names } : scoped;
    }

    private sealed class SlotBuild(string classId)
    {
        public string ClassId { get; } = classId;
        public List<WantedMod> Picks { get; } = [];
        public int Tokens { get; private set; }
        public bool HasMultiPick { get; private set; }
        public bool AlsoMatchQuality { get; set; }

        public void Add(IReadOnlyList<WantedMod> picks)
        {
            Tokens++;
            if (picks.Count > 1) HasMultiPick = true;
            foreach (var pick in picks)
                if (!Picks.Any(p => p.SamePick(pick)))
                    Picks.Add(pick);
        }
    }

    private static readonly Dictionary<string, string> FixedSlots = new(StringComparer.Ordinal)
    {
        ["Helmet"] = "helmet",
        ["Body Armour"] = "body",
        ["Gloves"] = "gloves",
        ["Boots"] = "boots",
        ["Belt"] = "belt",
        ["Amulet"] = "amulet",
    };

    private static readonly HashSet<string> NonWeaponClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Helmet", "Body Armour", "Gloves", "Boots", "Belt", "Amulet", "Ring",
    };

    private static string? SlotForClass(string classId, HashSet<string> used)
    {
        if (FixedSlots.TryGetValue(classId, out var fixedSlot))
            return used.Contains(fixedSlot) ? null : fixedSlot;
        if (classId == "Ring") return used.Contains("ring1") ? null : "ring1";
        if (NonWeaponClasses.Contains(classId)) return null;
        if (!used.Contains("weapon")) return "weapon";
        if (!used.Contains("offhand")) return "offhand";
        return null;
    }

    /// <summary>
    /// Paste groups use a parenthesized class-prefix group followed by a
    /// top-level `|`: `: (OtherClass)|fragment`. A class-scope anchor may
    /// itself contain top-level alternation (`: Bow|Crossbow`), so a bare
    /// `|` is not enough to identify a paste group.
    /// </summary>
    private static bool IsPasteGroupPhrase(string phrase)
    {
        if (!phrase.StartsWith(": (", StringComparison.Ordinal)) return false;
        var separator = TopLevelSeparator(phrase);
        return separator > 0 && phrase[..separator].EndsWith(')');
    }

    /// <summary>Index of a top-level | in a class-prefixed group, or -1 for an anchor.</summary>
    private static int TopLevelSeparator(string phrase)
    {
        var depth = 0;
        var inClass = false;
        for (var i = 0; i < phrase.Length; i++)
        {
            var ch = phrase[i];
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
                case '|' when depth == 0: return i;
            }
        }
        return -1;
    }

    public ReconstructedQuery Reconstruct(string query) =>
        ReconstructCore(query, null, null, detectAnchor: true);

    /// <summary>
    /// Reconstructs an All gear query whose anchor spans several classes but
    /// has no per-class groups. The class anchor becomes a global class scope,
    /// which is how simple mode produced the query.
    /// </summary>
    private ReconstructedWorkbench ReconstructSimpleClassScope(
        string query, IReadOnlyList<string> classes)
    {
        foreach (var (rawPhrase, excluded) in Explainer.Tokenize(query, _engine.Syntax))
        {
            if (excluded) continue;
            var phrase = ItemPropertyTerms.TryRemoveQualityAlternative(rawPhrase, out var without)
                ? without
                : rawPhrase;
            if (!phrase.StartsWith(": ", StringComparison.Ordinal)) continue;
            if (IsPasteGroupPhrase(phrase))
                return ReconstructedWorkbench.Failed(
                    "this multi-class paste has per-class groups and cannot be represented as an All gear class scope");
        }

        var scope = new ClassScope { Included = classes.ToList() };
        scope.Normalize();
        var single = ReconstructCore(query, null, scope, detectAnchor: false);
        if (!single.Ok)
            return ReconstructedWorkbench.Failed(
                single.Diagnostics.FirstOrDefault() ?? "reconstruction failed");
        var slot = new ReconstructedSlot(
            "global", "", single.Includes, single.MatchAll, single.AlsoMatchQuality);
        var result = new ReconstructedWorkbench(
            true, "simple", [slot], single.Excludes, single.ExternalIncludes, [], [],
            ClassScope: scope);
        var recompiled = result.Recompile(_engine);
        if (recompiled is null || !EquivalentQuery(recompiled, query))
            return ReconstructedWorkbench.Failed(
                $"recompiled query differs (got '{recompiled}')");
        return result;
    }

    private ReconstructedQuery ReconstructCore(
        string query, string? fixedItemClass, ClassScope? fixedClassScope, bool detectAnchor)
    {
        if (!_engine.DataReady)
            return ReconstructedQuery.Failed(query, "fragment table is not loaded");
        if (!string.Equals(_engine.TargetModel, FragmentTable.AdvancedRanges, StringComparison.Ordinal))
            return ReconstructedQuery.Failed(query, $"target model '{_engine.TargetModel}' is not supported");

        var shape = QueryShape.Validate(query);
        if (shape.Count > 0)
            return ReconstructedQuery.Failed(query, "invalid query shape: " + shape[0]);

        var anchored = detectAnchor ? AnchorClasses(query) : [];
        if (detectAnchor && anchored.Count > 1)
            return ReconstructedQuery.Failed(query, "multi-class paste reconstruction is not in Phase 1");
        var itemClass = detectAnchor
            ? (anchored.Count == 1 ? anchored[0] : null)
            : fixedItemClass;
        var classScope = fixedClassScope;

        var includes = new List<WantedMod>();
        var excludes = new List<string>();
        var externalIncludes = new List<string>();
        // Occurrence-aware: a duplicate fragment must resolve to a distinct
        // pick, or applying it would collapse the duplicate.
        var used = new List<WantedMod>();
        var tokens = Explainer.Tokenize(query, _engine.Syntax).ToList();
        var sawQuality = false;
        var includeTerms = new List<string>();
        foreach (var (rawPhrase, excluded) in tokens)
        {
            if (excluded) continue;
            var phrase = rawPhrase;
            if (ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out var without))
            {
                sawQuality = true;
                phrase = without;
                if (phrase.Length == 0) continue;
            }
            if (!phrase.StartsWith(": ", StringComparison.Ordinal))
                includeTerms.Add(phrase);
        }

        // Imported class/rarity/base filters are not mod picks. Recognize them
        // before deciding whether the remaining include groups are any-of or
        // all-of; otherwise one external class filter would turn a multi-pick
        // any-of group into an all-of group that cannot be represented.
        var pickTerms = new List<string>();
        foreach (var phrase in includeTerms)
        {
            if (IsExternalLiteral(phrase))
            {
                externalIncludes.Add(phrase);
                continue;
            }
            if (TryResolveTerm(phrase, itemClass, [], out _, out var externalWhy))
            {
                pickTerms.Add(phrase);
                continue;
            }
            if (MatchesKnownItemText(phrase))
            {
                externalIncludes.Add(phrase);
                continue;
            }
            return ReconstructedQuery.Failed(query, externalWhy);
        }

        // One group is any-of; one group per pick is all-of. Each all-of term
        // must resolve to one pick (a family's variants are ORed inside it).
        var allOf = pickTerms.Count > 1;

        foreach (var (rawPhrase, excluded) in tokens)
        {
            if (excluded)
            {
                if (!TryResolveSinglePick(rawPhrase, itemClass, used, out var excludedPick,
                        out _, new HashSet<string>(excludes, StringComparer.Ordinal)))
                {
                    // Guide-applied exclusions are raw regex groups, not
                    // catalog picks. Preserve them verbatim so reapplying the
                    // string keeps the same exclusion.
                    excludes.Add(RawExclusion.Encode(rawPhrase));
                    continue;
                }
                excludes.Add(excludedPick!.ModId);
                used.Add(excludedPick);
                continue;
            }

            var phrase = rawPhrase;
            if (ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out var without))
            {
                sawQuality = true;
                phrase = without;
                if (phrase.Length == 0) continue;
            }
            if (phrase.StartsWith(": ", StringComparison.Ordinal))
                continue; // the class anchor is already resolved
            if (externalIncludes.Contains(phrase, StringComparer.Ordinal))
                continue;

            if (allOf)
            {
                if (!TryResolveSinglePick(phrase, itemClass, used, out var single, out var singleWhy))
                    return ReconstructedQuery.Failed(query, singleWhy);
                includes.Add(single!);
                used.Add(single!);
            }
            else
            {
                if (!TryResolveTerm(phrase, itemClass, used, out var resolved, out var why))
                    return ReconstructedQuery.Failed(query, why);
                includes.AddRange(resolved);
                used.AddRange(resolved);
            }
        }

        var any = _engine.CompilePicks(
            includes, excludes, false, itemClass, externalIncludes, classScope,
            alsoMatchQuality: sawQuality);
        var all = _engine.CompilePicks(
            includes, excludes, true, itemClass, externalIncludes, classScope,
            alsoMatchQuality: sawQuality);
        var anyMatch = EquivalentQuery(any.Query, query) ||
                       QueryEquivalence.Equivalent(any.Query, query, _engine.Syntax) ||
                       QueryEquivalence.Equivalent(
                           CanonicalizeQualityAliases(any.Query),
                           CanonicalizeQualityAliases(query),
                           _engine.Syntax);
        var allMatch = includes.Count > 1 &&
                       (EquivalentQuery(all.Query, query) ||
                        QueryEquivalence.Equivalent(all.Query, query, _engine.Syntax) ||
                        QueryEquivalence.Equivalent(
                            CanonicalizeQualityAliases(all.Query),
                            CanonicalizeQualityAliases(query),
                            _engine.Syntax));
        if (!anyMatch && !allMatch)
            return ReconstructedQuery.Failed(query,
                $"recompiled query differs (any: '{any.Query}'; all: '{all.Query}')");

        return new ReconstructedQuery(
            true, query, itemClass is null ? "simple" : "advanced",
            itemClass, includes, excludes, !anyMatch && allMatch, [], externalIncludes,
            AlsoMatchQuality: sawQuality, ClassScope: classScope);
    }

    /// <summary>Literal item metadata prefixes are imported terms, never mod picks.</summary>
    private static bool IsExternalLiteral(string phrase) =>
        phrase.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("BaseType:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("Base Type:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("Item Level:", StringComparison.OrdinalIgnoreCase) ||
        phrase.StartsWith("Requires:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolves an any-of term: every top-level branch may be a name or a fragment.</summary>
    private bool TryResolveTerm(
        string term, string? itemClass, IReadOnlyList<WantedMod> used,
        out List<WantedMod> picks, out string failure, bool preferSingleLine = false)
    {
        picks = [];
        failure = "";
        if (TryNamePick(term, itemClass, out var namePick, out var nameFailure))
        {
            picks.Add(namePick!);
            return true;
        }
        if (nameFailure is not null)
        {
            failure = nameFailure;
            return false;
        }

        // A group can mix names and fragments. Resolve the names as a set so
        // an app-built tier-or-better set becomes one pick, not one per name.
        var names = new List<string>();
        var fragments = new List<string>();
        var raws = new List<string>();
        foreach (var branch in SplitAlternatives(term))
        {
            // Custom metadata terms must not be factored/expanded as if they
            // were mod fragments: `Item Class: (am|ri|be|Cross)` is one term.
            if (IsExternalLiteral(branch.Trim()))
            {
                raws.Add(branch.Trim());
                continue;
            }
            foreach (var candidate in ExpandFactored(branch))
            {
                if (TryNamePick(candidate, itemClass, out var branchName, out var branchNameFailure))
                {
                    if (branchNameFailure is not null)
                    {
                        failure = branchNameFailure;
                        return false;
                    }
                    names.AddRange(branchName!.Names ?? []);
                }
                else
                {
                    fragments.Add(candidate);
                }
            }
        }

        if (names.Count > 0)
            foreach (var pick in ResolveNameAlternatives(names, itemClass))
                AddUnique(picks, pick);

        foreach (var fragment in fragments)
        {
            if (!TryFragmentPicks(fragment, itemClass, used, out var resolved, out var fragmentFailure, preferSingleLine))
            {
                // A mixed app-built group can contain custom text alongside
                // mod fragments (for example an imported slot filter).
                if (MatchesKnownItemText(fragment))
                {
                    raws.Add(fragment);
                    continue;
                }
                failure = fragmentFailure;
                return false;
            }
            foreach (var pick in resolved) AddUnique(picks, pick);
        }
        foreach (var raw in raws)
            AddUnique(picks, new WantedMod(RawText.Encode(raw)));

        if (picks.Count == 0)
        {
            failure = $"term '{term}' has no recoverable picks";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Turns the name alternatives of a mixed group into the same picks the
    /// picker creates: one canonical tier-or-better pick per family suffix,
    /// and individual picks for names outside a suffix.
    /// </summary>
    private List<WantedMod> ResolveNameAlternatives(IReadOnlyList<string> names, string? itemClass)
    {
        var picks = new List<WantedMod>();
        var remaining = names.Distinct(StringComparer.Ordinal).ToList();
        while (remaining.Count > 1 && TryTakeLargestNameSuffix(remaining, itemClass, out var suffixPick))
            AddUnique(picks, suffixPick!);
        foreach (var name in remaining)
            if (TryBuildNamePick([name], itemClass, out var pick, out _))
                AddUnique(picks, pick!);
        return picks;
    }

    private bool TryTakeLargestNameSuffix(
        List<string> remaining, string? itemClass, out WantedMod? pick)
    {
        pick = null;
        var wanted = remaining.ToHashSet(StringComparer.Ordinal);
        ModFamily? bestFamily = null;
        ModTier? bestTier = null;
        var bestCount = 1;
        foreach (var family in _familyByKey.Values.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            foreach (var tier in family.Tiers)
            {
                if (tier.Name.Length == 0) continue;
                var suffix = family.NamesFrom(tier);
                if (suffix.Count <= bestCount || !suffix.All(wanted.Contains)) continue;
                if (itemClass is not null &&
                    !tier.Members.Any(m => m.Classes.Contains(itemClass, StringComparer.Ordinal)))
                    continue;
                bestFamily = family;
                bestTier = tier;
                bestCount = suffix.Count;
            }
        }

        if (bestFamily is null || bestTier is null) return false;
        pick = NamePickFor(bestFamily, bestTier, itemClass);
        foreach (var name in bestFamily.NamesFrom(bestTier)) remaining.Remove(name);
        return true;
    }

    /// <summary>
    /// A family pick whose anchor is legal in the slot scope. The family is
    /// global, but its lowest tier may exist only on another class (the melee
    /// skill-level family has Gloves and weapon tiers); Your picks labels the
    /// anchor from the slot's own mods.
    /// </summary>
    private static WantedMod FamilyPickFor(ModFamily family, string? itemClass)
    {
        var pick = family.Pick();
        if (itemClass is null) return pick;
        var anchor = family.Tiers
            .SelectMany(t => t.Members)
            .FirstOrDefault(m => m.Classes.Contains(itemClass, StringComparer.Ordinal));
        if (anchor is null) return pick;
        // Keep the variant OR scoped to this class. A global family can span
        // Gloves and a weapon class; carrying the other class's variants makes
        // the paste composer look for fragments that do not exist here and can
        // drop the whole group.
        var legal = family.Members
            .Where(m => m.Classes.Contains(itemClass, StringComparer.Ordinal))
            .Select(m => m.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        return legal.Count == 0
            ? pick with { ModId = anchor.Id }
            : pick with { ModId = anchor.Id, VariantModIds = legal };
    }

    /// <summary>One multi-name pick in the picker's canonical tier-or-better order.</summary>
    private WantedMod NamePickFor(ModFamily family, ModTier tier, string? itemClass)
    {
        var anchor = itemClass is null
            ? tier.Anchor
            : tier.Members.FirstOrDefault(m => m.Classes.Contains(itemClass, StringComparer.Ordinal))
              ?? tier.Anchor;
        return AttachRangeMetadata(
            new WantedMod(anchor.Id, Names: family.NamesFrom(tier)), itemClass);
    }

    /// <summary>
    /// Name picks carry the tier's range ids as metadata so an optional
    /// min/max can AND with the name. This does not change the stored
    /// representation (it stays a name pick).
    /// </summary>
    internal WantedMod AttachRangeMetadata(
        WantedMod pick, string? itemClass, ModFamily? family = null, ModTier? tier = null)
    {
        if (!pick.IsNamePick || pick.RangeModIds is { Count: > 0 } ||
            pick.Names is not { Count: > 0 } names)
            return pick;
        family ??= _engine.FamilyFor(pick, itemClass);
        if (family is null || family.Source is
            "desecrated" or "implicit" or "corrupted" or "augment" or "bonded")
            return pick;
        var up = names.Count > 1;
        tier ??= !up
            ? family.Tiers.FirstOrDefault(t =>
                  t.Name.Length > 0 &&
                  string.Equals(t.Name, names[0], StringComparison.Ordinal) &&
                  t.MemberIds.Contains(pick.ModId))
              ?? family.Tiers.FirstOrDefault(t =>
                  t.Name.Length > 0 &&
                  string.Equals(t.Name, names[0], StringComparison.Ordinal))
            : family.Tiers.FirstOrDefault(t =>
                t.Name.Length > 0 &&
                SameNameSet(family.NamesFrom(t), names));
        if (tier is null) return pick;
        var rangeIds = _engine.TierRangePick(family, tier, up)?.RangeModIds;
        return rangeIds is { Count: > 0 } ? pick with { RangeModIds = rangeIds } : pick;
    }

    private static bool SameNameSet(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count &&
        left.OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal);

    private bool TryCanonicalNameSet(
        IReadOnlyList<string> names, string? itemClass, out WantedMod? pick)
    {
        pick = null;
        if (names.Count == 0) return false;
        var wanted = names.ToHashSet(StringComparer.Ordinal);
        if (wanted.Count != names.Count) return false;
        foreach (var family in _familyByKey.Values.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            foreach (var tier in family.Tiers)
            {
                if (tier.Name.Length == 0) continue;
                var suffix = family.NamesFrom(tier);
                if (suffix.Count != wanted.Count || !suffix.All(wanted.Contains)) continue;
                if (itemClass is not null &&
                    !tier.Members.Any(m => m.Classes.Contains(itemClass, StringComparer.Ordinal)))
                    continue;
                pick = NamePickFor(family, tier, itemClass);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Resolves an all-of term to exactly one pick. A family pick is one pick
    /// even though its variants compile to several ORed fragments; splitting it
    /// into separate picks would turn the family OR into AND.
    /// </summary>
    private bool TryResolveSinglePick(
        string term, string? itemClass, IReadOnlyList<WantedMod> used,
        out WantedMod? pick, out string failure, ISet<string>? forbiddenIds = null,
        bool preferSingleLine = false)
    {
        pick = null;
        failure = "";
        if (TryNamePick(term, itemClass, out var namePick, out var nameFailure))
        {
            pick = namePick;
            return true;
        }
        if (nameFailure is not null)
        {
            failure = nameFailure;
            return false;
        }

        if (TryFragmentPick(term, itemClass, used, out var direct, forbiddenIds, preferSingleLine))
        {
            pick = direct;
            return true;
        }

        var candidates = new List<WantedMod>();
        foreach (var branch in SplitAlternatives(term))
        {
            foreach (var candidate in ExpandFactored(branch))
            {
                if (!TryFragmentPick(candidate, itemClass, used, out var branchPick, forbiddenIds, preferSingleLine))
                {
                    failure = $"fragment '{candidate}' is not an unfactored table fragment for this scope";
                    return false;
                }
                AddUnique(candidates, branchPick!);
            }
        }

        if (candidates.Count == 0)
        {
            failure = $"term '{term}' has no recoverable pick";
            return false;
        }
        if (candidates.Count == 1 || candidates.All(p => p.SamePick(candidates[0])))
        {
            pick = candidates[0];
            return true;
        }

        // All alternatives from one family are one tierless pick.
        var families = candidates
            .Select(p => _engine.FindMod(p.ModId)?.Family)
            .Where(f => !string.IsNullOrEmpty(f))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (families.Count == 1 && _familyByKey.TryGetValue(families[0]!, out var family))
        {
            var candidate = FamilyPickFor(family, itemClass);
            if (forbiddenIds?.Contains(candidate.ModId) != true &&
                !Conflicts(candidate, used) && CompilesToTerm(candidate, term, itemClass))
            {
                pick = candidate;
                return true;
            }
        }

        failure = "all-of term is not a single pick (mixed families/names)";
        return false;
    }

    /// <summary>
    /// True when adding the candidate would collapse into an existing pick:
    /// same identity, or an identical requirement list (which the paste
    /// composer merges across slots).
    /// </summary>
    private static bool Conflicts(WantedMod candidate, IReadOnlyList<WantedMod> used) =>
        used.Any(u => u.SamePick(candidate) ||
                      u.Requirements().SequenceEqual(candidate.Requirements()));

    private static void AddUnique(List<WantedMod> picks, WantedMod pick)
    {
        if (!picks.Any(p => p.SamePick(pick))) picks.Add(pick);
    }

    private bool TryNamePick(string phrase, string? itemClass, out WantedMod? pick, out string? failure)
    {
        pick = null;
        failure = null;

        // Collect names branch by branch so a term can mix plain names and
        // factored name groups: Mal(evolent|ignant)|Twisted|Vile.
        var names = new List<string>();
        foreach (var branch in SplitAlternatives(phrase))
        {
            foreach (var part in ExpandFactored(branch))
            {
                var name = UnescapeLiteral(part.Trim());
                if (name.Length == 0 || IsRegexLike(name)) return false;
                names.Add(name);
            }
        }

        if (names.Count == 0) return false;
        return TryBuildNamePick(names, itemClass, out pick, out failure);
    }

    private bool TryBuildNamePick(
        IReadOnlyList<string> parts, string? itemClass, out WantedMod? pick, out string? failure)
    {
        pick = null;
        failure = null;
        var names = new List<string>();
        foreach (var part in parts)
        {
            var name = UnescapeLiteral(part.Trim());
            if (name.Length == 0 || IsRegexLike(name)) return false;
            names.Add(name);
        }

        // Prefer the picker's canonical "tier or better" set when the input is
        // exactly that suffix; this is what the applied Your-picks row shows.
        if (TryCanonicalNameSet(names, itemClass, out pick))
        {
            failure = null;
            return true;
        }

        var found = names.Select(name => (Name: name, Mods: LookupName(name, itemClass))).ToList();
        if (found.All(x => x.Mods.Count == 0)) return false; // not a name set; try fragments

        if (found.Any(x => x.Mods.Count == 0))
        {
            // Mixed name/fragment groups are resolved branch by branch; a
            // missing name alone is not enough to reject the term as a name set.
            return false;
        }

        var matches = found.SelectMany(x => x.Mods).ToList();
        // The names are the query term; the family only supplies identity. If
        // the same names exist in several families, choose one deterministically.
        var representative = matches
            .OrderBy(m => m.Family, StringComparer.Ordinal)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .First();
        pick = AttachRangeMetadata(
            new WantedMod(representative.Id, Names: names), itemClass);
        return true;
    }

    private List<ModEntry> LookupName(string name, string? itemClass)
    {
        if (!_byName.TryGetValue(name, out var mods)) return [];
        if (itemClass is null) return mods;
        var scoped = mods.Where(m => m.Classes.Contains(itemClass, StringComparer.Ordinal)).ToList();
        // Name literals are class-independent; a shared paste group may name a
        // class whose first target does not own the affix.
        return scoped.Count > 0 ? scoped : mods;
    }

    private bool TryFragmentPicks(
        string term, string? itemClass, IReadOnlyList<WantedMod> used,
        out List<WantedMod> picks, out string failure, bool preferSingleLine = false)
    {
        picks = [];
        failure = "";
        if (TryFragmentPick(term, itemClass, used, out var direct, preferSingleLine: preferSingleLine))
        {
            picks.Add(direct!);
            return true;
        }

        var branches = SplitAlternatives(term);
        if (branches.Count == 0)
        {
            failure = $"empty term '{term}'";
            return false;
        }

        foreach (var branch in branches)
        {
            var expanded = ExpandFactored(branch);
            foreach (var candidate in expanded)
            {
                if (!TryFragmentPick(candidate, itemClass, used, out var pick, preferSingleLine: preferSingleLine))
                {
                    failure = $"fragment '{candidate}' is not an unfactored table fragment for this scope";
                    return false;
                }
                picks.Add(pick!);
            }
        }
        return true;
    }

    private static List<string> ExpandFactored(string term)
    {
        var result = new List<string>();
        ExpandFactored(term, result, 0);
        return result;
    }

    private static void ExpandFactored(string term, List<string> output, int depth)
    {
        if (depth >= 4 || output.Count >= 128 || !term.EndsWith(')'))
        {
            output.Add(term);
            return;
        }

        var open = MatchingOpen(term);
        if (open <= 0)
        {
            output.Add(term);
            return;
        }

        var alternatives = SplitAlternatives(term[(open + 1)..^1]);
        if (alternatives.Count < 2)
        {
            output.Add(term);
            return;
        }

        var prefix = term[..open];
        if (prefix.Length == 0)
        {
            output.Add(term);
            return;
        }

        foreach (var alternative in alternatives)
            ExpandFactored(prefix + alternative, output, depth + 1);
    }

    private static int MatchingOpen(string term)
    {
        var depth = 0;
        var inClass = false;
        for (var i = term.Length - 1; i >= 0; i--)
        {
            var ch = term[i];
            if (inClass)
            {
                if (ch == '[') inClass = false;
                continue;
            }
            if (ch == ']') { inClass = true; continue; }
            if (ch == ')') depth++;
            else if (ch == '(')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private bool TryFragmentPick(
        string branch, string? itemClass, IReadOnlyList<WantedMod> used, out WantedMod? pick,
        ISet<string>? forbiddenIds = null, bool preferSingleLine = false)
    {
        pick = null;
        var matches = _anchors.FragmentsFor(branch);
        if (matches.Count == 0)
            return TryRangePick(branch, itemClass, used, out pick, forbiddenIds) ||
                   TryRawFragmentPick(branch, itemClass, used, out pick);

        var scoped = itemClass is null
            ? matches
            : matches.Where(m => m.Class is null || string.Equals(m.Class, itemClass, StringComparison.Ordinal)).ToList();
        if (scoped.Count == 0)
            return TryRangePick(branch, itemClass, used, out pick, forbiddenIds) ||
                   TryRawFragmentPick(branch, itemClass, used, out pick);

        // A fragment is class-specific in the table (`o Ev` vs `^\+.*on` for
        // the same line), so try the class-scoped pattern(s) before global.
        var mods = scoped
            .OrderBy(m => m.Class is null ? 1 : 0)
            .SelectMany(m => _engine.ModsForPattern(m.Pattern))
            .Where(m => itemClass is null || m.Classes.Contains(itemClass, StringComparer.Ordinal))
            .DistinctBy(m => m.Id, StringComparer.Ordinal)
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
        if (mods.Count == 0)
            return TryRangePick(branch, itemClass, used, out pick, forbiddenIds) ||
                   TryRawFragmentPick(branch, itemClass, used, out pick);

        // Prefer the tierless family form: the query has no tier information.
        var familyKeys = mods
            .Select(ModFamilies.KeyOf)
            .Distinct(StringComparer.Ordinal)
            .Select(key => (
                Key: key,
                Family: _familyByKey.TryGetValue(key, out var family) ? family : null))
            .Where(x => x.Family is not null)
            .ToList();
        familyKeys.Sort((a, b) =>
        {
            // A single-line family is less ambiguous than a hybrid whose
            // shortest fragment comes from one of several lines. Only the
            // fallback pass uses this; the primary pass keeps the stable order.
            if (preferSingleLine)
            {
                var cmp = a.Family!.Members.Min(m => m.StatLines.Count)
                    .CompareTo(b.Family!.Members.Min(m => m.StatLines.Count));
                if (cmp != 0) return cmp;
            }
            return string.CompareOrdinal(a.Key, b.Key);
        });
        foreach (var (_, family) in familyKeys)
        {
            var candidate = FamilyPickFor(family!, itemClass);
            if (forbiddenIds?.Contains(candidate.ModId) == true) continue;
            if (Conflicts(candidate, used)) continue;
            if (CompilesToTerm(candidate, branch, itemClass))
            {
                pick = candidate;
                return true;
            }
        }

        // Fallback: a family pick that would broaden the query is not used.
        foreach (var mod in mods)
        {
            if (forbiddenIds?.Contains(mod.Id) == true) continue;
            if (Conflicts(new WantedMod(mod.Id), used)) continue;
            var candidate = new WantedMod(mod.Id);
            if (!CompilesToTerm(candidate, branch, itemClass)) continue;
            pick = candidate;
            return true;
        }

        return TryRangePick(branch, itemClass, used, out pick, forbiddenIds) ||
               TryRawFragmentPick(branch, itemClass, used, out pick);
    }

    /// <summary>
    /// Runtime tier ranges are compiled from proven value plans, not stored in
    /// the plain fragment table. Rebuild them as range picks before falling
    /// back to raw text, so import/apply can recompile the same factored query.
    /// </summary>
    private bool TryRangePick(
        string branch, string? itemClass, IReadOnlyList<WantedMod> used,
        out WantedMod? pick, ISet<string>? forbiddenIds = null)
    {
        // Explain already knows which real lines match the branch. Build the
        // range pick from those exact mods; this is the common path and avoids
        // enumerating every tier subset.
        if (TryRangeFromExplain(branch, itemClass, used, out pick, forbiddenIds))
            return true;

        pick = null;
        return false;
    }

    private bool TryRangeFromExplain(
        string branch, string? itemClass, IReadOnlyList<WantedMod> used,
        out WantedMod? pick, ISet<string>? forbiddenIds)
    {
        pick = null;
        ExplainResult explanation;
        Regex regex;
        try
        {
            explanation = _engine.Explain(_engine.Syntax.Quote(branch), itemClass);
            regex = new Regex(branch,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return false;
        }

        foreach (var match in explanation.Tokens.SelectMany(token => token.Matches))
        {
            var matching = match.ModIds
                .Select(id => _engine.FindMod(id))
                .Where(mod => mod is not null &&
                              mod.StatLines.Count == 1 &&
                              string.Equals(mod.StatLines[0].Pattern, match.Pattern,
                                  StringComparison.Ordinal) &&
                              regex.IsMatch(mod.StatLines[0].Line) &&
                              (mod.StatLines[0].RangeLine.Length == 0 ||
                               regex.IsMatch(mod.StatLines[0].RangeLine)))
                .Select(mod => mod!)
                .GroupBy(ModFamilies.KeyOf)
                .ToList();
            foreach (var group in matching)
            {
                var ids = group.Select(mod => mod.Id)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToList();
                if (ids.Count == 0) continue;
                var candidate = new WantedMod(
                    ids[0],
                    MinValue: group.Min(mod => mod.StatLines[0].MinValue),
                    MaxValue: group.Max(mod => mod.StatLines[0].MaxValue),
                    RangeModIds: ids);
                if (forbiddenIds?.Contains(candidate.ModId) == true) continue;
                if (Conflicts(candidate, used)) continue;
                if (!CompilesToTerm(candidate, branch, itemClass)) continue;
                pick = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Runtime range/threshold fragments are not in the table reverse index.
    /// Preserve them as imported regex text so the query round-trips; the
    /// planner emits the same term.
    /// </summary>
    private bool TryRawFragmentPick(
        string branch, string? itemClass, IReadOnlyList<WantedMod> used, out WantedMod? pick)
    {
        pick = null;
        if (!IsRegexLike(branch) || _engine.Syntax.ValidateFragment(branch) is not null)
            return false;
        if (_engine.Explain(_engine.Syntax.Quote(branch), itemClass).Mods.Count == 0)
            return false;
        var raw = new WantedMod(RawText.Encode(branch));
        if (Conflicts(raw, used) || !CompilesToTerm(raw, branch, itemClass))
            return false;
        pick = raw;
        return true;
    }

    private bool CompilesToTerm(WantedMod pick, string term, string? itemClass)
    {
        var compiled = _engine.CompilePicks([pick], [], false, itemClass);
        var terms = new List<string>();
        foreach (var (phrase, excluded) in Explainer.Tokenize(compiled.Query, _engine.Syntax))
        {
            if (!excluded && phrase.StartsWith(": ", StringComparison.Ordinal)) continue;
            terms.Add(phrase);
        }
        return terms.Count == 1 && terms[0] == term;
    }

    private static bool IsRegexLike(string value) =>
        value.Any(ch => @"\.+*?()[]{}^$|".Contains(ch));

    private static string UnescapeLiteral(string value)
    {
        try
        {
            return Regex.Unescape(value);
        }
        catch (ArgumentException)
        {
            return value;
        }
    }

    /// <summary>Splits a quoted term on top-level | only (not inside groups or classes).</summary>
    private static List<string> SplitAlternatives(string phrase)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        var inClass = false;
        for (var i = 0; i < phrase.Length; i++)
        {
            var ch = phrase[i];
            if (ch == '\\')
            {
                i++;
                continue;
            }
            if (inClass)
            {
                if (ch == ']') inClass = false;
                continue;
            }
            switch (ch)
            {
                case '[':
                    inClass = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    if (depth > 0) depth--;
                    break;
                case '|' when depth == 0:
                    result.Add(phrase[start..i]);
                    start = i + 1;
                    break;
            }
        }
        result.Add(phrase[start..]);
        return result.Where(x => x.Length > 0).ToList();
    }
}
