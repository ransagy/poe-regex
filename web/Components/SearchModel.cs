using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;
using PoeRegex.Core.Explain;
using PoeRegex.Web.Core;

namespace web.Components;

/// <summary>The compiled string split into its quoted blocks, which picks own which block, and the shared hover highlight.</summary>
public sealed class SearchModel(EngineService engine, WorkbenchState state)
{
    public sealed record Block(int Index, string Role, string Text, int Cost, string Label);

    /// <summary>
    /// One segment of the ruler. Normally a segment is one quoted block; in
    /// simple any-of mode the single group is split into one segment per pick
    /// (or one shared segment when prefix factoring merged them).
    /// </summary>
    public sealed record RulerSegment(
        int Index, int BlockIndex, string Role, int Cost, string Label, IReadOnlyList<WantedMod> Picks);

    public string Query { get; private set; } = "";
    public int Length { get; private set; }
    public int Limit { get; private set; } = 250;
    public bool Over => Length > Limit;
    public bool NearLimit => Limit > 0 && Length >= Limit - 20;
    public MultiPasteResult? Paste { get; private set; }
    public IReadOnlyList<Block> Blocks => _blocks;
    public IReadOnlyList<RulerSegment> RulerSegments => _ruler;
    public Block? Anchor { get; private set; }

    /// <summary>Aggregate Quality info across the current query (All gear uses this row).</summary>
    public sealed record QualityInfo(int Blocks, int Cost, bool Only, string Summary);

    public int QualityBlocks { get; private set; }
    public int QualityCost { get; private set; }
    public bool QualityOnly { get; private set; }
    public bool HasQuality => QualityBlocks > 0;
    public string QualitySummary => QualityOnly
        ? $"{QualityCost} chars (quality only)"
        : $"+6 chars × {QualityBlocks} {(QualityBlocks == 1 ? "block" : "blocks")} = +{QualityCost}";
    public string? QualityWarning => Over
        ? $"Over the {Limit}-character limit by {Length - Limit}."
        : NearLimit
            ? $"{Length} of {Limit} characters — close to the limit."
            : null;

    /// <summary>Raised when the hover highlight moves, so every view showing blocks can repaint.</summary>
    public event Action? HotChanged;

    private List<Block> _blocks = [];
    private List<RulerSegment> _ruler = [];
    private List<PasteGroup> _groups = [];
    private List<string> _excludeOrder = [];
    private List<string> _externalOrder = [];
    private readonly List<Block> _externalBlocks = [];
    private readonly List<int> _qualityBlocks = [];
    private readonly Dictionary<int, int> _blockQualityCost = [];
    private readonly Dictionary<int, bool> _blockQualityOnly = [];
    private readonly Dictionary<string, List<int>> _scopeBlocks = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Scope, WantedMod Pick), int> _pickBlock = [];
    private readonly Dictionary<int, List<int>> _segmentsByBlock = [];
    private readonly Dictionary<WantedMod, List<int>> _segmentsByPick = [];
    private readonly HashSet<int> _hot = [];
    private readonly HashSet<int> _hotSegments = [];
    private readonly HashSet<WantedMod> _hotPicks = [];

    public void Update(CompileResult? simple, MultiPasteResult? paste)
    {
        Paste = state.Mode == "advanced" ? paste : null;
        if (Paste is not null)
        {
            (Query, Length, Limit) = (Paste.Query, Paste.Length, Paste.Limit);
            _groups = Paste.Groups.ToList();
        }
        else if (state.Mode == "simple" && simple is not null)
        {
            (Query, Length, Limit) = (simple.Query, simple.Length, simple.Limit);
            _groups = [];
        }
        else
        {
            (Query, Length, Limit) = ("", 0, 250);
            _groups = [];
        }
        _excludeOrder = state.Mode == "advanced"
            ? state.ActiveVariants().SelectMany(v => v.Criteria.Excluded)
                .Concat(state.Global.Excluded).Distinct(StringComparer.Ordinal).ToList()
            : state.Global.Excluded.ToList();
        _externalOrder = state.ExternalIncludes.ToList();
        _hot.Clear();
        _hotSegments.Clear();
        _hotPicks.Clear();
        BuildBlocks();
        MapBlocks();
        BuildRulerSegments();
    }

    /// <summary>Leaves the string unsegmented when re-joining its blocks would not reproduce it exactly.</summary>
    private void BuildBlocks()
    {
        _blocks = [];
        _externalBlocks.Clear();
        _qualityBlocks.Clear();
        _blockQualityCost.Clear();
        _blockQualityOnly.Clear();
        Anchor = null;
        QualityBlocks = 0;
        QualityCost = 0;
        QualityOnly = false;
        if (Query.Length == 0) return;
        var tokens = Explainer.Tokenize(Query, engine.Syntax).ToList();
        var texts = tokens.Select(t => t.Excluded ? engine.Syntax.FormatExclusion(t.Phrase) : engine.Syntax.Quote(t.Phrase)).ToList();
        if (!string.Equals(string.Join(" ", texts), Query, StringComparison.Ordinal)) return;

        var advanced = state.Mode == "advanced";
        var excIndex = 0;
        var externalStart = Math.Max(0, tokens.Count - _externalOrder.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var cost = texts[i].Length + (i > 0 ? 1 : 0);
            var phrase = tokens[i].Phrase;
            var hasQuality = false;
            var qualityOnly = false;
            var withoutQuality = phrase;
            if (!tokens[i].Excluded &&
                ItemPropertyTerms.TryRemoveQualityAlternative(phrase, out withoutQuality))
            {
                hasQuality = true;
                qualityOnly = withoutQuality.Length == 0;
            }
            var advancedGroup = advanced && i >= 1 && i - 1 < _groups.Count;
            if (hasQuality)
            {
                var contribution = qualityOnly
                    ? texts[i].Length
                    : phrase.Length - withoutQuality.Length;
                _qualityBlocks.Add(i);
                _blockQualityCost[i] = contribution;
                _blockQualityOnly[i] = qualityOnly;
                QualityBlocks++;
                if (qualityOnly)
                {
                    QualityOnly = true;
                    QualityCost += contribution;
                }
                else
                {
                    QualityCost += contribution;
                }
            }

            string role, label;
            var classScopeBlock = !advanced && !state.Global.ClassScope.IsEmpty &&
                i == 0 && phrase.StartsWith(": ", StringComparison.Ordinal);
            if (qualityOnly && !advancedGroup)
            {
                role = "quality";
                label = "Quality (any)";
            }
            else if (classScopeBlock)
            {
                role = "anchor";
                label = tokens[i].Excluded ? "Excluded item classes" : "Item classes";
            }
            else if (tokens[i].Excluded)
            {
                role = "exc";
                var exc = excIndex < _excludeOrder.Count ? _excludeOrder[excIndex] : tokens[i].Phrase;
                excIndex++;
                label = $"None of: {ExcludeLabel(exc, engine.PlayableMods(), union: true)}";
            }
            else if (!advanced && i >= externalStart)
            {
                role = "external";
                label = "Imported term";
                _externalBlocks.Add(new Block(i, role, texts[i], cost, label));
            }
            else if (advanced && i >= externalStart)
            {
                role = "external";
                label = "Imported term";
                _externalBlocks.Add(new Block(i, role, texts[i], cost, label));
            }
            else if (advanced && i == 0 &&
                     phrase.StartsWith(": ", StringComparison.Ordinal))
            {
                role = "anchor";
                label = "Item classes";
            }
            else if (advancedGroup)
            {
                role = "inc";
                label = string.Join(" + ", state.ActiveVariants()
                    .Where(v => _groups[i - 1].TargetClasses.Contains(v.Criteria.ClassId, StringComparer.Ordinal))
                    .Select(v => state.VariantsFor(v.SlotId).Count > 1
                        ? $"{SlotLabel(v.SlotId)} ({v.Criteria.ClassId})"
                        : SlotLabel(v.SlotId))
                    .Distinct());
            }
            else
            {
                role = "inc";
                label = state.Global.MatchAll ? "One of your picks" : "Any of your picks";
            }
            _blocks.Add(new Block(i, role, texts[i], cost, label));
        }
        Anchor = _blocks.FirstOrDefault(b => b.Role == "anchor");
    }

    private void MapBlocks()
    {
        _scopeBlocks.Clear();
        _pickBlock.Clear();
        if (_blocks.Count == 0) return;
        if (state.Mode == "advanced")
        {
            foreach (var variant in state.ActiveVariants())
            {
                var cls = variant.Criteria.ClassId;
                var indices = _groups
                    .Select((g, i) => (g, i))
                    .Where(x => x.g.TargetClasses.Contains(cls, StringComparer.Ordinal))
                    .Select(x => x.i + 1)
                    .Where(i => i < _blocks.Count && _blocks[i].Role == "inc")
                    .ToList();
                _scopeBlocks[ScopeKey(variant.SlotId, variant.Index)] = indices;
                MapPicks(variant.SlotId, variant.Index, variant.Criteria, cls, indices);
            }
        }
        else
        {
            var indices = _blocks.Where(b => b.Role == "inc").Select(b => b.Index).ToList();
            _scopeBlocks["global"] = indices;
            MapPicks(null, null, state.Global, null, indices);
        }
    }

    private void MapPicks(
        string? slot, int? variant, SlotCriteria crit, string? cls, List<int> indices)
    {
        if (!crit.MatchAll) return;
        var resolved = crit.Included.Where(p => PickFragment(p, cls) is not null).ToList();
        if (resolved.Count != indices.Count) return;
        for (var i = 0; i < resolved.Count; i++)
            _pickBlock[(ScopeKey(slot, variant), resolved[i])] = indices[i];
    }

    /// <summary>
    /// Builds the ruler segments. Advanced and all-of keep one segment per
    /// quoted block; simple any-of splits its single block into per-pick
    /// segments aligned to the compiled alternatives. Prefix factoring can
    /// merge alternatives from several picks, so those picks share a segment.
    /// </summary>
    private void BuildRulerSegments()
    {
        _ruler = [];
        _segmentsByBlock.Clear();
        _segmentsByPick.Clear();
        if (_blocks.Count == 0) return;

        var split = state.Mode == "simple" && !state.Global.MatchAll
            ? BuildAnyOfSplit()
            : null;

        foreach (var block in _blocks)
        {
            if (split is not null && block.Index == split.BlockIndex)
            {
                var total = split.Weights.Sum();
                var baseCost = block.Cost - split.QualityCost;
                var remaining = baseCost;
                for (var i = 0; i < split.Weights.Count; i++)
                {
                    var left = split.Weights.Count - i - 1;
                    var cost = i == split.Weights.Count - 1
                        ? remaining
                        : Math.Max(1, (int)Math.Round(
                            (double)baseCost * split.Weights[i] / total,
                            MidpointRounding.AwayFromZero));
                    cost = Math.Min(cost, Math.Max(1, remaining - left));
                    remaining -= cost;
                    AddSegment(new RulerSegment(
                        _ruler.Count, block.Index, block.Role, cost,
                        split.Labels[i], split.Picks[i]));
                }
                if (split.QualityCost > 0)
                    AddSegment(new RulerSegment(
                        _ruler.Count, block.Index, "quality", split.QualityCost,
                        "Quality (any)", []));
                continue;
            }
            AddSegment(new RulerSegment(
                _ruler.Count, block.Index, block.Role, block.Cost, block.Label, []));
        }
    }

    private void AddSegment(RulerSegment segment)
    {
        _ruler.Add(segment);
        if (!_segmentsByBlock.TryGetValue(segment.BlockIndex, out var blockSegs))
            _segmentsByBlock[segment.BlockIndex] = blockSegs = [];
        blockSegs.Add(segment.Index);
        foreach (var pick in segment.Picks)
        {
            if (!_segmentsByPick.TryGetValue(pick, out var pickSegs))
                _segmentsByPick[pick] = pickSegs = [];
            pickSegs.Add(segment.Index);
        }
    }

    private sealed record AnyOfSplit(
        int BlockIndex,
        IReadOnlyList<int> Weights,
        IReadOnlyList<string> Labels,
        IReadOnlyList<IReadOnlyList<WantedMod>> Picks,
        int QualityCost);

    /// <summary>
    /// Splits the single simple any-of block using the same fragments and
    /// factoring the compiler used. Returns null when the block cannot be
    /// reproduced exactly (the caller then keeps the one-segment ruler).
    /// </summary>
    private AnyOfSplit? BuildAnyOfSplit()
    {
        var inc = _blocks.Where(b => b.Role == "inc").ToList();
        if (inc.Count != 1) return null;
        var block = inc[0];
        if (state.Global.Included.Any(p => p.IsRawText)) return null;
        var picks = state.Global.Included.Where(p => PickFragment(p, null) is not null).ToList();
        if (picks.Count < 2) return null;

        var inputs = new List<string>();
        var inputPick = new List<int>();
        for (var i = 0; i < picks.Count; i++)
            foreach (var fragment in engine.RequirementFragments(picks[i], null))
            {
                inputs.Add(fragment);
                inputPick.Add(i);
            }
        var factored = CompactionEngine.FactorWithSources(inputs);
        if (factored.Count < 2) return null;
        var inner = string.Join("|", factored.Select(f => f.Text));
        var blockInner = block.Text.Length >= 2 ? block.Text[1..^1] : block.Text;
        var qualityCost = 0;
        if (ItemPropertyTerms.TryRemoveQualityAlternative(blockInner, out var withoutQuality))
        {
            qualityCost = blockInner.Length - withoutQuality.Length;
            blockInner = withoutQuality;
        }
        if (!string.Equals(inner, blockInner, StringComparison.Ordinal)) return null;

        // Union picks that share a factored alternative (or an identical
        // fragment), then weight each group by its emitted text.
        var parent = Enumerable.Range(0, picks.Count).ToArray();
        int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        void Union(int a, int b) => parent[Find(a)] = Find(b);
        foreach (var alt in factored)
        {
            var first = inputPick[alt.SourceIndices[0]];
            foreach (var source in alt.SourceIndices.Skip(1))
                Union(first, inputPick[source]);
        }

        var weights = new Dictionary<int, int>();
        var order = new List<int>();
        foreach (var alt in factored)
        {
            var root = Find(inputPick[alt.SourceIndices[0]]);
            if (!weights.ContainsKey(root)) order.Add(root);
            weights[root] = weights.GetValueOrDefault(root) + alt.Text.Length + 1;
        }
        if (order.Count < 2 || block.Cost - qualityCost < order.Count) return null;

        var groups = order.Select(root => (root, picks: picks
                .Where((_, i) => Find(i) == root)
                .ToList()))
            .ToList();
        return new AnyOfSplit(
            block.Index,
            groups.Select(g => weights[g.root]).ToList(),
            groups.Select(g => string.Join(" + ", g.picks.Select(PickLabel))).ToList(),
            groups.Select(g => (IReadOnlyList<WantedMod>)g.picks).ToList(),
            qualityCost);
    }

    private string PickLabel(WantedMod pick)
    {
        if (pick.IsRawText) return RawText.Decode(pick.ModId);
        if (pick.IsNamePick) return $"\"{pick.Names![0]}\"";
        var mods = engine.PlayableMods();
        return FamilyText(ModFamilies.CachedGroup(mods, union: true), mods, pick.ModId);
    }

    /// <summary>Stable key for one global/slot/class-variant scope.</summary>
    public static string ScopeKey(string? slot, int? variant = null) =>
        slot is null ? "global" : variant is > 0 ? $"{slot}-{variant}" : slot;

    public List<int> ScopeBlocks(string? slot) =>
        ScopeBlocks(slot, slot is null ? null : state.ActiveVariantIndex(slot));

    public List<int> ScopeBlocks(string? slot, int? variant) =>
        _scopeBlocks.TryGetValue(ScopeKey(slot, variant), out var list) ? list : [];

    /// <summary>The block a pick owns when every pick is required; -1 when the pick shares one block.</summary>
    public int PickBlock(string? slot, WantedMod pick) =>
        PickBlock(slot, slot is null ? null : state.ActiveVariantIndex(slot), pick);

    public int PickBlock(string? slot, int? variant, WantedMod pick) =>
        _pickBlock.TryGetValue((ScopeKey(slot, variant), pick), out var i) ? i : -1;

    public int Cost(IEnumerable<int> indices) =>
        indices.Sum(i => i < _blocks.Count ? _blocks[i].Cost : 0);

    public Block? ExcludeBlock(string exc)
    {
        var i = _excludeOrder.IndexOf(exc);
        if (i < 0) return null;
        var excBlocks = _blocks.Where(b => b.Role == "exc").ToList();
        return i < excBlocks.Count ? excBlocks[i] : null;
    }

    public Block? ExternalBlock(string term)
    {
        var i = _externalOrder.IndexOf(term);
        return i >= 0 && i < _externalBlocks.Count ? _externalBlocks[i] : null;
    }


    public bool MergedToAny(string cls) =>
        Paste?.MergedToAnyClasses.Contains(cls, StringComparer.Ordinal) == true;

    /// <summary>The fragment one pick compiles to on its own (cached).</summary>
    public string? PickFragment(WantedMod pick, string? cls) => engine.PickFragment(pick, cls);

    /// <summary>Every positive fragment a pick contributes, including required range groups.</summary>
    public IReadOnlyList<string> PickFragments(WantedMod pick, string? cls) =>
        engine.PickFragments(pick, cls);

    /// <summary>The picks selected by the same optimizer pass that produces the query.</summary>
    public IReadOnlyList<WantedMod> OptimizedPicks(SlotCriteria crit, string? cls, bool classless)
    {
        if (crit.Included.Count == 0) return [];
        var classScope = classless ? crit.ClassScope : null;
        return engine.CompilePicksOptimized(
            crit.Included, crit.Excluded, crit.MatchAll, cls,
            state.ExternalIncludes, classScope, crit.AlsoMatchQuality).Picks;
    }

    /// <summary>
    /// Fragments shown on a stored pick row, mapped to the representation the
    /// optimizer chose for the final query so the row and result string agree.
    /// </summary>
    public IReadOnlyList<string> DisplayFragments(
        WantedMod pick, IReadOnlyList<WantedMod> stored, IReadOnlyList<WantedMod> optimized,
        string? cls)
    {
        var index = -1;
        for (var i = 0; i < stored.Count; i++)
        {
            if (ReferenceEquals(stored[i], pick) || stored[i].Equals(pick))
            {
                index = i;
                break;
            }
        }
        WantedMod? chosen = null;
        if (optimized.Count == stored.Count && index >= 0)
            chosen = optimized[index];
        else
        {
            chosen = optimized.FirstOrDefault(o => o.Equals(pick) || o.SamePick(pick));
            if (chosen is null && index >= 0)
            {
                chosen = optimized.FirstOrDefault(o =>
                    o.ModId == pick.ModId ||
                    (o.RangeModIds is { Count: > 0 } rangeIds &&
                     pick.RangeModIds is { Count: > 0 } pickIds &&
                     pickIds.Any(rangeIds.Contains)) ||
                    (o.IsNamePick && pick.IsNamePick &&
                     o.Names!.Any(pick.Names!.Contains)));
            }
        }
        return engine.PickFragments(chosen ?? pick, cls);
    }

    public string? ExcludeFragment(string exc) => engine.ExcludeFragment(exc);

    public bool IsHot(int index) => _hot.Contains(index);

    public bool IsSegmentHot(int index) => _hotSegments.Contains(index);

    /// <summary>True when this pick owns a hot ruler segment (simple any-of).</summary>
    public bool IsPickHot(WantedMod pick) => _hotPicks.Contains(pick);

    public QualityInfo QualityFor(string? slot, int? variant = null)
    {
        if (slot is null && state.Mode != "advanced")
        {
            var blocks = _qualityBlocks.Count;
            var cost = _qualityBlocks.Sum(i => _blockQualityCost.GetValueOrDefault(i));
            var only = blocks > 0 &&
                       _qualityBlocks.All(i => _blockQualityOnly.GetValueOrDefault(i));
            return new QualityInfo(
                blocks, cost, only,
                only
                    ? $"{cost} chars (quality only)"
                    : $"+6 chars × {blocks} {(blocks == 1 ? "block" : "blocks")} = +{cost}");
        }

        var resolvedVariant = variant ??
            (slot is null ? (int?)null : state.ActiveVariantIndex(slot));
        var indices = QualityBlockIndices(slot, resolvedVariant);
        var count = indices.Count;
        var criteria = slot is null ? state.Global : state.CriteriaFor(slot, resolvedVariant);
        if (slot is not null && criteria.Included.Count == 0 && count > 0)
        {
            var fullCost = indices.Sum(i => _blocks[i].Text.Length);
            return new QualityInfo(count, fullCost, true, $"{fullCost} chars (quality only)");
        }
        var total = indices.Sum(i => _blockQualityCost.GetValueOrDefault(i));
        var standalone = count > 0 &&
                         indices.All(i => _blockQualityOnly.GetValueOrDefault(i));
        return new QualityInfo(
            count, total, standalone,
            standalone
                ? $"{total} chars (quality only)"
                : $"+6 chars × {count} {(count == 1 ? "block" : "blocks")} = +{total}");
    }

    public IReadOnlyList<int> QualityBlockIndices(string? slot, int? variant = null)
    {
        if (slot is null && state.Mode != "advanced") return _qualityBlocks;
        var resolvedVariant = variant ??
            (slot is null ? (int?)null : state.ActiveVariantIndex(slot));
        var key = ScopeKey(slot, resolvedVariant);
        if (!_scopeBlocks.TryGetValue(key, out var scope)) return [];
        return scope.Where(_blockQualityCost.ContainsKey).ToList();
    }

    public bool IsQualityHotFor(string? slot, int? variant = null) =>
        QualityBlockIndices(slot, variant).Any(_hot.Contains);

    public void HotQualityFor(string? slot, int? variant = null) =>
        Hot(QualityBlockIndices(slot, variant));

    public bool IsQualityHot => IsQualityHotFor(null);

    public void HotQuality() => HotQualityFor(null);

    public void Hot(int index) => Hot([index]);

    public void Hot(IEnumerable<int> indices)
    {
        var blocks = indices.ToHashSet();
        var segments = blocks
            .SelectMany(b => _segmentsByBlock.GetValueOrDefault(b) ?? [])
            .ToHashSet();
        var picks = segments
            .Where(s => s < _ruler.Count)
            .SelectMany(s => _ruler[s].Picks)
            .ToHashSet();
        ApplyHot(blocks, segments, picks);
    }

    /// <summary>Hover one ruler segment: its block, segment and picks light up.</summary>
    public void HotSegment(int index)
    {
        if (index < 0 || index >= _ruler.Count) return;
        var segment = _ruler[index];
        ApplyHot([segment.BlockIndex], [index], segment.Picks.ToHashSet());
    }

    /// <summary>Hover a Your-picks row: light every segment that pick owns.</summary>
    public bool HotPick(WantedMod pick)
    {
        if (!_segmentsByPick.TryGetValue(pick, out var segments) || segments.Count == 0) return false;
        var blocks = segments.Where(s => s < _ruler.Count)
            .Select(s => _ruler[s].BlockIndex).ToHashSet();
        ApplyHot(blocks, segments.ToHashSet(), [pick]);
        return true;
    }

    private void ApplyHot(HashSet<int> blocks, HashSet<int> segments, HashSet<WantedMod> picks)
    {
        if (blocks.SetEquals(_hot) && segments.SetEquals(_hotSegments) && picks.SetEquals(_hotPicks))
            return;
        _hot.Clear();
        _hot.UnionWith(blocks);
        _hotSegments.Clear();
        _hotSegments.UnionWith(segments);
        _hotPicks.Clear();
        _hotPicks.UnionWith(picks);
        HotChanged?.Invoke();
    }

    public void Cool() => ApplyHot([], [], []);

    public static string SlotLabel(string slot) => GearSlot.ById(slot)?.Label ?? slot;

    public static string FamilyText(
        IReadOnlyList<ModFamily> families, IReadOnlyList<ModEntry> mods, string modId,
        EngineService? engine = null)
    {
        var mod = mods.FirstOrDefault(m => m.Id == modId);
        if (mod is null && engine?.FindMod(modId) is { } globalMod)
        {
            // A family anchor may live on another class (the melee skill-level
            // family has Gloves and weapon tiers); still show the family text.
            var globalFamilies = ModFamilies.CachedGroup(engine!.PlayableMods(), union: true);
            var globalFamily = ModFamilies.IndexOf(globalFamilies).GetValueOrDefault(globalMod.Id);
            if (globalFamily is not null) return globalFamily.DisplayText;
            return globalMod.StatLines.Count > 0
                ? ModSearch.DisplayLine(globalMod.StatLines[0])
                : globalMod.Name is { Length: > 0 } ? globalMod.Name : modId;
        }
        if (mod is null) return modId;
        var fam = ModFamilies.IndexOf(families).GetValueOrDefault(mod.Id);
        return fam?.DisplayText
               ?? (mod.StatLines.Count > 0 ? ModSearch.DisplayLine(mod.StatLines[0]) : mod.Id);
    }

    /// <summary>A family exclude names its stat text; a tier exclude is the quoted affix name.</summary>
    public static string ExcludeLabel(
        string exc, IReadOnlyList<ModEntry> mods, bool union = false)
    {
        if (RawExclusion.IsRaw(exc)) return RawExclusion.Decode(exc);
        if (!mods.Any(m => m.Id == exc)) return $"\"{exc}\"";
        return FamilyText(ModFamilies.CachedGroup(mods, union), mods, exc);
    }

    /// <summary>
    /// The strip compilation for a workbench state, shared by the page and the
    /// import preview so both render the same blocks.
    /// </summary>
    public static (CompileResult? Simple, MultiPasteResult? Paste) CompileForStrip(
        EngineService engine, WorkbenchState state)
    {
        if (state.Mode != "advanced")
            return (engine.CompilePicksOptimized(
                state.Global.Included, state.Global.Excluded, state.Global.MatchAll, null,
                state.ExternalIncludes, state.Global.ClassScope,
                state.Global.AlsoMatchQuality).Result, null);

        var active = state.ActiveVariants();
        if (active.Count == 0) return (null, null);
        var paste = engine.Combine(
            active.Select(v =>
            {
                var crit = v.Criteria;
                return ($"{v.SlotId} ({crit.ClassId})", crit.ClassId,
                    (IEnumerable<WantedMod>)crit.Included, crit.MatchAll,
                    crit.AlsoMatchQuality);
            }),
            active.SelectMany(v => v.Criteria.Excluded)
                .Concat(state.Global.Excluded).Distinct(StringComparer.Ordinal),
            allowOverflow: true,
            externalIncludes: state.ExternalIncludes,
            optimize: true);
        return (null, paste);
    }
}
