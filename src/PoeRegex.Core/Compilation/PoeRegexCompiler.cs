using PoeRegex.Core.Data;

namespace PoeRegex.Core.Compilation;

/// <summary>
/// Facade over corpus + strategy + compaction that produces the final query.
/// Deterministic output; enforces the game's character limit.
/// </summary>
public sealed class PoeRegexCompiler
{
    private readonly EngineCorpus _corpus;
    private readonly CompactionEngine _compaction;

    public PoeRegexCompiler(EngineCorpus corpus)
        : this(corpus, new CompactionEngine(corpus))
    {
    }

    public PoeRegexCompiler(EngineCorpus corpus, CompactionEngine compaction)
    {
        _corpus = corpus;
        _compaction = compaction;
    }

    public CompileResult Compile(QuerySpecification spec)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var blocks = new List<string>();
        var alsoQuality = spec.AlsoMatchQuality;
        // All gear Quality is global: it is ORed into the class scope,
        // criterion and external blocks so any quality item matches. A
        // per-slot query keeps its plain class anchor and only makes the
        // slot's own criteria accept Quality inside that class.
        var globalQuality = alsoQuality && spec.ItemClass is null;
        var qualityApplied = false;

        // Class scope first for the classless All gear view. The same
        // ClassAlternation optimizer used by per-slot anchors builds the
        // shortest exact set; an exclusion block is the complement form when
        // only excluded classes are selected. With Quality OR enabled, a
        // positive class anchor carries the Quality alternative so quality
        // items outside the selected classes still match.
        if (spec.ItemClass is null)
        {
            if (AddClassScopeBlock(spec.ClassScope, blocks, diagnostics, alsoQuality) &&
                globalQuality)
                qualityApplied = true;
        }
        else if (spec.ClassScope is { IsEmpty: false })
        {
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticLevel.Warning, "class-scope-ignored",
                "An item-class scope is ignored when a single item class anchor is present."));
        }

        // Class anchor first: single-slot Advanced queries read with the
        // class constraint up front. The anchor is an oracle-clean
        // `Item Class:` name prefix, kept as its own quoted block.
        // PasteComposer already emits its anchor first; this keeps the two
        // composition paths visually consistent. Per-slot Quality stays
        // inside the criterion blocks, so the anchor is never softened.
        if (spec.ItemClass is not null)
        {
            if (_corpus.FindItemClass(spec.ItemClass) is null)
            {
                diagnostics.Add(new CompilerDiagnostic(DiagnosticLevel.Warning, "unresolved-class",
                    $"No fingerprint available for item class '{spec.ItemClass}'."));
            }
            else
            {
                blocks.Add(_corpus.Syntax.Quote(": " + _corpus.ClassNameAnchor(spec.ItemClass)));
            }
        }

        // Included modifiers → one quoted block with | alternation.
        var (included, includedRaw) = PlanRequirements(
            spec.IncludedModifiers, spec.ItemClass, diagnostics);
        if (included.Count > 0 || includedRaw.Count > 0)
        {
            // Factor/dedupe catalog fragments, but keep imported custom text
            // verbatim instead of factoring it with mod fragments.
            var terms = CompactionEngine.FactorCommonPrefixes(included).ToList();
            terms.AddRange(includedRaw);
            var inner = string.Join("|", terms);
            blocks.Add(_corpus.Syntax.Quote(
                alsoQuality ? ItemPropertyTerms.AddQualityAlternative(inner) : inner));
            if (alsoQuality) qualityApplied = true;
        }

        foreach (var group in spec.RequiredGroups)
        {
            var (fragments, rawFragments) = PlanRequirements(
                group, spec.ItemClass, diagnostics);
            if (fragments.Count > 0 || rawFragments.Count > 0)
            {
                var terms = CompactionEngine.FactorCommonPrefixes(fragments).ToList();
                terms.AddRange(rawFragments);
                var inner = string.Join("|", terms);
                blocks.Add(_corpus.Syntax.Quote(
                    alsoQuality ? ItemPropertyTerms.AddQualityAlternative(inner) : inner));
                if (alsoQuality) qualityApplied = true;
            }
        }

        // Exclusions → separate quoted blocks. Identical fragments are one
        // exclusion; different mod ids can resolve to the same search term.
        var excludedTerms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var req in spec.ExcludedModifiers)
        {
            // A raw exclusion is already a regex fragment (guide imports);
            // catalog exclusions still resolve to their shortest fragment.
            var mod = req.IsRegex ? null : _corpus.FindMod(req.Value);
            var term = req.IsRegex
                ? req.Value
                : mod is not null
                    ? SelectFragment(req, spec.ItemClass, diagnostics) ?? req.Value
                    : _corpus.Syntax.EscapeLiteral(req.Value);
            if (!excludedTerms.Add(term)) continue;
            if (included.Contains(term))
            {
                diagnostics.Add(new CompilerDiagnostic(
                    DiagnosticLevel.Warning, "contradictory-filter",
                    $"Included and excluded fragments are identical: \"{term}\"."));
            }
            blocks.Add(_corpus.Syntax.FormatExclusion(term));
        }

        // Custom keywords. Global All gear Quality also ORs into positive
        // imported terms; a per-slot Quality flag leaves global AND terms
        // untouched and emits its own property block when no pick block took
        // the alternative.
        foreach (var kw in spec.Keywords)
        {
            var diag = _corpus.Syntax.ValidateFragment(kw);
            if (diag is not null) diagnostics.Add(diag);
            blocks.Add(_corpus.Syntax.Quote(
                globalQuality ? ItemPropertyTerms.AddQualityAlternative(kw) : kw));
            if (globalQuality) qualityApplied = true;
        }

        if (alsoQuality && !qualityApplied)
            blocks.Add(_corpus.Syntax.Quote(ItemPropertyTerms.Quality));

        var query = string.Join(" ", blocks);
        foreach (var shapeError in QueryShape.Validate(query))
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticLevel.Warning, "query-shape", shapeError));
        var limit = QuerySyntax.MaxCharacterLimit;
        if (query.Length > limit && !spec.AllowOverflow)
        {
            throw new RegexLengthOverflowException(query.Length, limit);
        }
        return new CompileResult
        {
            Query = query,
            Length = query.Length,
            Limit = limit,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>
    /// Emits the All gear class scope as one quoted block. Includes are the
    /// active scope when present; otherwise the excluded set is emitted as a
    /// class-line exclusion. Unknown classes are diagnosed and skipped.
    /// </summary>
    private bool AddClassScopeBlock(
        ClassScope? scope, List<string> blocks, List<CompilerDiagnostic> diagnostics,
        bool alsoQuality)
    {
        if (scope is null || scope.IsEmpty) return false;
        var included = scope.HasIncluded;
        var requested = included ? scope.Included : scope.Excluded;
        var known = new List<string>();
        foreach (var classId in requested.Distinct(StringComparer.Ordinal))
        {
            if (_corpus.FindItemClass(classId) is null)
            {
                diagnostics.Add(new CompilerDiagnostic(
                    DiagnosticLevel.Warning, "unresolved-class",
                    $"No fingerprint available for item class '{classId}'."));
                continue;
            }
            known.Add(classId);
        }
        if (known.Count == 0) return false;

        if (!included && alsoQuality)
        {
            // An excluded-only scope is normally a negative block, which cannot
            // be ORed with Quality. Emit its positive complement instead so
            // non-quality items keep the class restriction while quality items
            // from any class still match.
            var excluded = known.ToHashSet(StringComparer.Ordinal);
            var allowed = _corpus.InGameClasses
                .Select(c => c.Id)
                .Where(id => !excluded.Contains(id))
                .ToList();
            if (allowed.Count == 0) return false;
            var allowedTerm = ClassAlternation.Build(_corpus, allowed);
            if (allowedTerm.Length == 0) return false;
            blocks.Add(_corpus.Syntax.Quote(
                ItemPropertyTerms.AddQualityAlternative(
                    ": " + GroupTopLevelAlternation(allowedTerm))));
            return true;
        }

        var term = ClassAlternation.Build(_corpus, known);
        if (term.Length == 0) return false;
        var body = ": " + GroupTopLevelAlternation(term);
        if (included)
        {
            blocks.Add(_corpus.Syntax.Quote(
                alsoQuality ? ItemPropertyTerms.AddQualityAlternative(body) : body));
            return true;
        }
        blocks.Add(_corpus.Syntax.FormatExclusion(body));
        return false;
    }

    private static string GroupTopLevelAlternation(string term)
    {
        var depth = 0;
        var inClass = false;
        for (var i = 0; i < term.Length; i++)
        {
            var ch = term[i];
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
                case '|' when depth == 0: return "(" + term + ")";
            }
        }
        return term;
    }

    /// <summary>
    /// Split catalog requirements from raw/free text, diagnose unresolved
    /// mods, then plan all catalog requirements as canonical constraints.
    /// </summary>
    private (List<string> Fragments, List<string> Raw) PlanRequirements(
        IReadOnlyList<ModifierRequirement> requirements,
        string? itemClass,
        List<CompilerDiagnostic> diagnostics)
    {
        var catalog = new List<ModifierRequirement>();
        var literals = new List<string>();
        var raw = new List<string>();
        foreach (var req in requirements)
        {
            if (req.IsRegex)
            {
                raw.Add(req.Value);
                continue;
            }
            if (_corpus.FindMod(req.Value) is null)
            {
                var diag = _corpus.Syntax.ValidateFragment(req.Value);
                if (diag is not null) diagnostics.Add(diag);
                // Free-text affix names are literal fragments and may be
                // factored with other literals; imported regex stays raw.
                literals.Add(_corpus.Syntax.EscapeLiteral(req.Value));
                continue;
            }
            if (_corpus.FindMod(req.Value) is { StatLines.Count: 0 })
            {
                diagnostics.Add(new CompilerDiagnostic(DiagnosticLevel.Warning, "unresolved-modifier",
                    $"Modifier '{req.Value}' could not be resolved; skipped."));
                continue;
            }
            catalog.Add(req);
        }
        var plan = _compaction.PlanManyChecked(catalog, itemClass);
        var planned = plan.Fragments;
        if (plan.Failed)
        {
            diagnostics.Add(new CompilerDiagnostic(DiagnosticLevel.Error, "unplannable-pick",
                "A modifier filter cannot be represented safely within the item's stat range."));
        }
        if (planned.Count == 0 && catalog.Count > 0 && !plan.Failed)
        {
            diagnostics.Add(new CompilerDiagnostic(DiagnosticLevel.Warning, "unresolved-modifier",
                $"Modifier '{catalog[0].Value}' could not be resolved; skipped."));
        }
        var fragments = planned.ToList();
        fragments.AddRange(literals);
        return (fragments, raw);
    }

    private string? SelectFragment(ModifierRequirement req, string? itemClass, List<CompilerDiagnostic> diagnostics)
    {
        // Imported custom text is already a regex fragment; emit it verbatim.
        if (req.IsRegex) return req.Value;
        var mod = _corpus.FindMod(req.Value);
        if (mod is not null)
        {
            var fp = _compaction.SelectFragment(req, itemClass);
            return fp;
        }

        // Free text: validate then escape for literal matching.
        var diag = _corpus.Syntax.ValidateFragment(req.Value);
        if (diag is not null) diagnostics.Add(diag);
        return _corpus.Syntax.EscapeLiteral(req.Value);
    }
}
