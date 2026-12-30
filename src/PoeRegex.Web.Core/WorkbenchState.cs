using PoeRegex.Core;

namespace PoeRegex.Web.Core;

/// <summary>One enrolled class variant of a gear slot.</summary>
public sealed record SlotVariantSelection(string SlotId, int Index, SlotCriteria Criteria);

/// <summary>
/// The ten editable gear slots (weapon + offhand + armour + accessories).
/// </summary>
public sealed record GearSlot(string Id, string Label, int Cols, int Rows)
{
    public static readonly IReadOnlyList<GearSlot> All =
    [
        new("weapon", "Weapon", 2, 4),
        new("offhand", "Offhand", 2, 4),
        new("helmet", "Helmet", 2, 2),
        new("body", "Body Armour", 2, 3),
        new("gloves", "Gloves", 2, 2),
        new("boots", "Boots", 2, 2),
        new("belt", "Belt", 2, 1),
        new("amulet", "Amulet", 1, 1),
        new("ring1", "Ring", 1, 1),
        new("ring2", "Ring", 1, 1),
    ];

    public static GearSlot? ById(string id) =>
        All.FirstOrDefault(s => s.Id == id);
}

/// <summary>
/// One wanted (+) modifier pick. A plain pick (empty <see cref="Names"/>)
/// compiles the catalog mod's stat-text fragment and matches every tier. A
/// name pick compiles the affix name literal(s) instead, because the affix
/// name is the only text that distinguishes tiers in-game: one name selects
/// that tier, several select "this tier or better" (never game tier numbers —
/// they are not derivable from data).
/// </summary>
public sealed record WantedMod(
    string ModId,
    IReadOnlyList<string>? Names = null,
    IReadOnlyList<string>? VariantModIds = null,
    double? MinValue = null,
    double? MaxValue = null,
    IReadOnlyList<string>? RangeModIds = null)
{
    /// <summary>Computed; kept out of snapshots (plain picks would carry
    /// `IsNamePick:false` noise on every entry).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNamePick => Names is { Count: > 0 };

    /// <summary>An imported raw regex term (for example a class filter) that participates in the pick group.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRawText => RawText.IsRaw(ModId);

    /// <summary>One combined family+range fragment covering <see cref="RangeModIds"/>.
    /// Exact/up name picks may also carry range ids as filter metadata, so they
    /// are name picks, not tier-range representations.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsTierRange => !IsNamePick && RangeModIds is { Count: > 0 };

    /// <summary>Exact-pick identity: same anchor, names, family variants, and range tiers in order (the numeric filter is a setting, not identity).</summary>
    public bool SamePick(WantedMod other) =>
        ModId == other.ModId &&
        (Names ?? []).SequenceEqual(other.Names ?? [], StringComparer.Ordinal) &&
        (VariantModIds ?? []).SequenceEqual(other.VariantModIds ?? [], StringComparer.Ordinal) &&
        (RangeModIds ?? []).SequenceEqual(other.RangeModIds ?? [], StringComparer.Ordinal);

    /// <summary>The engine builds digit ranges from an int, and a floor of zero or less filters nothing.</summary>
    public static bool IsValidMinValue(double value) => value is > 0 and <= int.MaxValue;

    /// <summary>Upper bounds share the same positive-int shape as floors.</summary>
    public static bool IsValidMaxValue(double value) => value is > 0 and <= int.MaxValue;

    public bool Equals(WantedMod? other) =>
        other is not null && SamePick(other) &&
        MinValue == other.MinValue && MaxValue == other.MaxValue;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ModId, StringComparer.Ordinal);
        foreach (var name in Names ?? []) hash.Add(name, StringComparer.Ordinal);
        foreach (var id in VariantModIds ?? []) hash.Add(id, StringComparer.Ordinal);
        foreach (var id in RangeModIds ?? []) hash.Add(id, StringComparer.Ordinal);
        hash.Add(MinValue);
        hash.Add(MaxValue);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Compile-time requirements: one free-text name per name pick; for a
    /// plain family pick, every tier variant's mod id (the engine ORs the
    /// fragments, so a singular/plural or numbered variant is not missed);
    /// otherwise the catalog mod id.
    /// </summary>
    public IEnumerable<PoeRegex.Core.ModifierRequirement> Requirements()
    {
        if (IsRawText)
            return [new PoeRegex.Core.ModifierRequirement(RawText.Decode(ModId), IsRegex: true)];
        if (IsNamePick) return Names!.Select(n => new PoeRegex.Core.ModifierRequirement(n));
        if (IsTierRange)
            return
            [
                new PoeRegex.Core.ModifierRequirement(
                    ModId, MinValue, MaxValue: MaxValue, RangeModIds: RangeModIds)
            ];
        if (VariantModIds is { Count: > 0 })
            return VariantModIds.Select(id =>
                new PoeRegex.Core.ModifierRequirement(id, MinValue, MaxValue: MaxValue));
        return [new PoeRegex.Core.ModifierRequirement(ModId, MinValue, MaxValue: MaxValue)];
    }

    /// <summary>
    /// The numeric range that must be ANDed with a name pick's names when the
    /// user sets a min/max. A query cannot express one name alternative with
    /// an internal AND in every any-of context; callers must place this in a
    /// separate required group (single pick or all-of).
    /// </summary>
    public PoeRegex.Core.ModifierRequirement? NameRangeRequirement() =>
        IsNamePick &&
        RangeModIds is { Count: > 0 } &&
        (MinValue is not null || MaxValue is not null)
            ? new PoeRegex.Core.ModifierRequirement(
                ModId, MinValue, MaxValue: MaxValue, RangeModIds: RangeModIds)
            : null;
}

/// <summary>Search criteria for one slot (or the global scope): base class + wanted/unwanted mods.</summary>
public sealed class SlotCriteria
{
    public string ClassId { get; set; } = "";
    public List<WantedMod> Included { get; set; } = [];
    public List<string> Excluded { get; set; } = [];

    /// <summary>
    /// All-gear item-class scope. Only the global criteria uses it; per-slot
    /// criteria keep it empty because their ClassId is already the scope.
    /// </summary>
    public ClassScope ClassScope { get; set; } = new();

    /// <summary>True: an item needs every included pick; false: any one of them.</summary>
    public bool MatchAll { get; set; }

    /// <summary>
    /// Adds the Quality property as an OR alternative to this scope:
    /// global criteria in All gear (any Quality item), or this slot's own
    /// criteria in Per slot (Quality items of the slot's class/classes).
    /// Negative exclusions still apply.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AlsoMatchQuality { get; set; }

    /// <summary>Below two picks all-of matches like any-of and its switch is hidden, so it must not linger for the next pick.</summary>
    internal void NormalizeMatchAll()
    {
        if (Included.Count < 2) MatchAll = false;
    }
}

/// <summary>
/// UI workbench state. Simple mode has one global criteria set. Advanced mode
/// has no manual roster: a class variant joins the compile exactly when it has
/// any wanted/unwanted chips, and clicking a slot only moves the editing
/// focus. Weapon/offhand may hold several class variants, each with its own
/// criteria; other slots stay 1:1. There is also a separate global criteria set.
/// </summary>
public sealed class WorkbenchState
{
    private static readonly Dictionary<string, string> DefaultClasses = new(StringComparer.Ordinal)
    {
        ["weapon"] = "Crossbow",
        ["offhand"] = "Shield",
        ["helmet"] = "Helmet",
        ["body"] = "Body Armour",
        ["gloves"] = "Gloves",
        ["boots"] = "Boots",
        ["belt"] = "Belt",
        ["amulet"] = "Amulet",
        ["ring1"] = "Ring",
        ["ring2"] = "Ring",
    };

    /// <summary>Simple is the default: one mod set for every item.</summary>
    public string Mode { get; private set; } = "simple";

    /// <summary>Advanced: the slot whose editor is showing (membership is derived from picks).</summary>
    public string? FocusedSlot { get; private set; } = null;

    /// <summary>Per-slot criteria (the active variant for each slot).</summary>
    public Dictionary<string, SlotCriteria> Slots { get; } = new(StringComparer.Ordinal);

    /// <summary>All class variants per slot. <see cref="Slots"/> points at the active one.</summary>
    public Dictionary<string, List<SlotCriteria>> SlotVariants { get; } = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> _activeVariant = new(StringComparer.Ordinal);

    /// <summary>Classless global criteria.</summary>
    public SlotCriteria Global { get; } = new();

    /// <summary>
    /// Raw regex blocks that AND with the compiled query but cannot be built
    /// from the mod picker (class/rarity/base filters, imported guide terms).
    /// They are global because the game's search blocks are not scoped.
    /// </summary>
    public List<string> ExternalIncludes { get; } = [];

    /// <summary>Backpack lab test items (imported or freeform).</summary>
    public List<TestItem> TestItems { get; } = [];

    public event Action? Changed;

    /// <summary>
    /// Backstop for bulk mutations: notifications are dropped while nested
    /// scopes are active and fire once when the outermost scope ends.
    /// </summary>
    private int _suppressNotify;

    public WorkbenchState()
    {
        foreach (var (slot, cls) in DefaultClasses)
        {
            if (CanHoldVariants(slot)) ClearSlotVariants(slot);
            else SetDefaultVariant(slot, cls);
        }
    }

    private void SetDefaultVariant(string slot, string classId)
    {
        var crit = new SlotCriteria { ClassId = classId };
        SlotVariants[slot] = [crit];
        _activeVariant[slot] = 0;
        Slots[slot] = crit;
    }

    private void ClearSlotVariants(string slot)
    {
        SlotVariants[slot] = [];
        _activeVariant[slot] = -1;
        Slots.Remove(slot);
    }

    /// <summary>
    /// Applies a batch of mutations (snapshot restore) without firing
    /// <see cref="Changed"/> per step; one notification fires at the end.
    /// Observers therefore never see — and the persistence listener never
    /// saves — a half-applied state (restoring the mode used to trigger a
    /// save while the backpack was still empty, silently dropping items on
    /// the next load).
    /// </summary>
    public void WithSuppressedNotifications(Action mutate)
    {
        _suppressNotify++;
        try { mutate(); }
        finally
        {
            _suppressNotify--;
            if (_suppressNotify == 0) Notify();
        }
    }

    /// <summary>Suppresses notifications unless the mutation reports a change.</summary>
    public void WithSuppressedNotifications(Func<bool> mutate)
    {
        var changed = false;
        _suppressNotify++;
        try { changed = mutate(); }
        finally
        {
            _suppressNotify--;
            if (_suppressNotify == 0 && changed) Notify();
        }
    }

    /// <summary>Criteria for a slot, or the global set when slot is null. A variant index selects one class variant.</summary>
    public SlotCriteria CriteriaFor(string? slot, int? variant = null)
    {
        if (slot is null) return Global;
        if (variant is null)
        {
            if (Slots.TryGetValue(slot, out var active)) return active;
            throw new InvalidOperationException($"No class is selected for slot '{slot}'.");
        }
        var variants = VariantsFor(slot);
        if (variant >= 0 && variant < variants.Count) return variants[variant.Value];
        if (Slots.TryGetValue(slot, out var fallback)) return fallback;
        throw new InvalidOperationException($"No class variant {variant} is selected for slot '{slot}'.");
    }

    public void SetMode(string mode)
    {
        if (mode is not ("simple" or "advanced"))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "expected simple|advanced");
        Mode = mode;
        Notify();
    }

    /// <summary>Sets Quality on the global criteria (slot null) or one slot variant.</summary>
    public void SetAlsoMatchQuality(string? slot, bool value, int? variant = null)
    {
        var criteria = CriteriaFor(slot, variant);
        if (criteria.AlsoMatchQuality == value) return;
        criteria.AlsoMatchQuality = value;
        Notify();
    }

    public void SelectSlot(string slotId)
    {
        if (GearSlot.ById(slotId) is null)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "unknown gear slot");
        if (Mode == "simple")
            return;
        FocusedSlot = slotId;
        Notify();
    }

    /// <summary>Set the advanced editing focus directly (snapshot restore).</summary>
    public void FocusSlot(string slotId)
    {
        if (GearSlot.ById(slotId) is null)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "unknown gear slot");
        FocusedSlot = slotId;
        Notify();
    }

    public IReadOnlyList<SlotCriteria> VariantsFor(string slotId) =>
        SlotVariants.TryGetValue(slotId, out var list) ? list : [];

    public int ActiveVariantIndex(string slotId) =>
        _activeVariant.TryGetValue(slotId, out var index) ? index : -1;

    /// <summary>Pick + exclusion + Quality criterion count across every variant of one slot.</summary>
    public int SlotPickCount(string slotId) =>
        VariantsFor(slotId).Sum(c =>
            c.Included.Count + c.Excluded.Count + (c.AlsoMatchQuality ? 1 : 0));

    public int TotalPickCount() =>
        SlotVariants.Values.Sum(variants => variants.Sum(c =>
            c.Included.Count + c.Excluded.Count + (c.AlsoMatchQuality ? 1 : 0)));

    /// <summary>True when the workbench has anything worth saving/sharing.</summary>
    public bool HasAnyPicks() =>
        Global.AlsoMatchQuality ||
        Global.Included.Count + Global.Excluded.Count +
        Global.ClassScope.Included.Count + Global.ClassScope.Excluded.Count +
        ExternalIncludes.Count > 0 || TotalPickCount() > 0;

    public IEnumerable<SlotCriteria> AllVariants() => SlotVariants.Values.SelectMany(v => v);

    /// <summary>True when a slot has any wanted/unwanted/quality criterion in any variant (advanced enrollment).</summary>
    public bool Enrolled(string slotId) =>
        VariantsFor(slotId).Any(c =>
            c.Included.Count > 0 || c.Excluded.Count > 0 || c.AlsoMatchQuality);

    /// <summary>Slots the query engine should compile for (simple: none).</summary>
    public IReadOnlyList<string> ActiveSlots() => Mode == "simple"
        ? []
        : GearSlot.All.Where(s => Enrolled(s.Id)).Select(s => s.Id).ToList();

    /// <summary>Enrolled class variants in slot order; this is what the compiler consumes.</summary>
    public IReadOnlyList<SlotVariantSelection> ActiveVariants() => Mode == "simple"
        ? []
        : GearSlot.All
            .SelectMany(s => VariantsFor(s.Id)
                .Select((criteria, index) => new SlotVariantSelection(s.Id, index, criteria)))
            .Where(v =>
                v.Criteria.Included.Count > 0 || v.Criteria.Excluded.Count > 0 ||
                v.Criteria.AlsoMatchQuality)
            .ToList();

    /// <summary>Weapon/offhand are the only slots that can hold several class variants.</summary>
    public static bool CanHoldVariants(string slotId) => slotId is "weapon" or "offhand";

    public void SetActiveVariant(string slotId, int index)
    {
        if (GearSlot.ById(slotId) is null)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "unknown gear slot");
        var variants = VariantsFor(slotId);
        if (index < 0 || index >= variants.Count) return;
        _activeVariant[slotId] = index;
        Slots[slotId] = variants[index];
        Notify();
    }

    /// <summary>Moves the advanced focus and active variant in one notification.</summary>
    public void FocusVariant(string slotId, int index)
    {
        if (GearSlot.ById(slotId) is null)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "unknown gear slot");
        var variants = VariantsFor(slotId);
        if (index < 0 || index >= variants.Count) return;
        FocusedSlot = slotId;
        _activeVariant[slotId] = index;
        Slots[slotId] = variants[index];
        Notify();
    }

    /// <summary>Adds a class variant to weapon/offhand, or switches to it when it already exists.</summary>
    public void AddSlotVariant(string slotId, string classId)
    {
        if (!CanHoldVariants(slotId))
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "slot does not hold class variants");
        var variants = SlotVariants[slotId];
        var existing = variants.FindIndex(c => string.Equals(c.ClassId, classId, StringComparison.Ordinal));
        if (existing >= 0)
        {
            SetActiveVariant(slotId, existing);
            return;
        }
        var crit = new SlotCriteria { ClassId = classId };
        variants.Add(crit);
        _activeVariant[slotId] = variants.Count - 1;
        Slots[slotId] = crit;
        Notify();
    }

    /// <summary>Finds or adds a variant for a reconstruction/restore path.</summary>
    public void EnsureSlotVariant(string slotId, string classId)
    {
        if (GearSlot.ById(slotId) is null) return;
        if (!CanHoldVariants(slotId))
        {
            SetSlotClass(slotId, classId);
            return;
        }
        var variants = SlotVariants[slotId];
        var existing = variants.FindIndex(c => string.Equals(c.ClassId, classId, StringComparison.Ordinal));
        if (existing >= 0)
        {
            _activeVariant[slotId] = existing;
            Slots[slotId] = variants[existing];
            return;
        }
        var crit = new SlotCriteria { ClassId = classId };
        variants.Add(crit);
        _activeVariant[slotId] = variants.Count - 1;
        Slots[slotId] = crit;
    }

    /// <summary>Removes a variant; removing the last one leaves the slot with no class.</summary>
    public void RemoveSlotVariant(string slotId, int index)
    {
        if (!CanHoldVariants(slotId)) return;
        var variants = SlotVariants[slotId];
        if (index < 0 || index >= variants.Count) return;
        if (variants.Count == 1)
        {
            ClearSlotVariants(slotId);
            Notify();
            return;
        }
        var active = Math.Max(0, _activeVariant[slotId]);
        variants.RemoveAt(index);
        if (active > index) active--;
        _activeVariant[slotId] = Math.Clamp(active, 0, variants.Count - 1);
        Slots[slotId] = variants[_activeVariant[slotId]];
        Notify();
    }

    /// <summary>Drops extra variants; weapon/offhand become empty, other slots keep one class.</summary>
    public void ResetVariantSlots()
    {
        foreach (var slot in GearSlot.All)
        {
            if (CanHoldVariants(slot.Id))
            {
                ClearSlotVariants(slot.Id);
                continue;
            }
            var classId = SlotClassOrDefault(slot.Id);
            SetDefaultVariant(slot.Id, classId.Length > 0 ? classId : DefaultClasses[slot.Id]);
        }
    }

    /// <summary>Restore path: replaces a slot's variants and active index.</summary>
    public void SetVariants(string slotId, IReadOnlyList<SlotCriteria> variants, int activeIndex)
    {
        if (GearSlot.ById(slotId) is null) return;
        if (variants.Count == 0)
        {
            ClearSlotVariants(slotId);
            return;
        }
        SlotVariants[slotId] = variants.ToList();
        _activeVariant[slotId] = Math.Clamp(activeIndex, 0, variants.Count - 1);
        Slots[slotId] = SlotVariants[slotId][_activeVariant[slotId]];
    }

    public void SetSlotClass(string slotId, string classId)
    {
        if (GearSlot.ById(slotId) is null)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "unknown gear slot");
        if (CanHoldVariants(slotId))
        {
            AddSlotVariant(slotId, classId);
            return;
        }
        CriteriaFor(slotId).ClassId = classId;
        Notify();
    }

    /// <summary>Cycles one class through the All gear item-class scope.</summary>
    public void ToggleGlobalClassScope(string classId)
    {
        Global.ClassScope.Cycle(classId);
        Notify();
    }

    /// <summary>Clears the All gear item-class scope (back to every class).</summary>
    public void ClearGlobalClassScope()
    {
        if (Global.ClassScope.IsEmpty) return;
        Global.ClassScope.Clear();
        Notify();
    }

    public string SlotClassOrDefault(string slotId) =>
        Slots.TryGetValue(slotId, out var c) && c.ClassId.Length > 0 ? c.ClassId : "";

    public void AddInclude(string? slot, string modId, int? variant = null) =>
        AddInclude(slot, new WantedMod(modId), variant);

    /// <summary>Adds a pick; an identical pick (anchor + names) is ignored.</summary>
    public void AddInclude(string? slot, WantedMod pick, int? variant = null)
    {
        var list = CriteriaFor(slot, variant).Included;
        if (!list.Any(m => m.SamePick(pick)))
            list.Add(pick);
        Notify();
    }

    /// <summary>
    /// Adds several picks as one notification (bulk actions like "add all
    /// matching"): one recompile/save instead of one per chip. Identical
    /// picks are ignored; returns how many were actually added.
    /// </summary>
    public int AddIncludes(string? slot, IEnumerable<WantedMod> picks, int? variant = null)
    {
        var list = CriteriaFor(slot, variant).Included;
        var added = 0;
        foreach (var pick in picks)
        {
            if (list.Any(m => m.SamePick(pick))) continue;
            list.Add(pick);
            added++;
        }
        if (added > 0) Notify();
        return added;
    }

    public bool RemoveInclude(string? slot, string modId, int? variant = null) =>
        RemoveInclude(slot, new WantedMod(modId), variant);

    /// <summary>Removes the exact pick (anchor + names); a name pick and a
    /// plain pick on the same anchor are distinct entries.</summary>
    public bool RemoveInclude(string? slot, WantedMod pick, int? variant = null)
    {
        var crit = CriteriaFor(slot, variant);
        var i = crit.Included.FindIndex(m => m.SamePick(pick));
        if (i < 0) return false;
        crit.Included.RemoveAt(i);
        crit.NormalizeMatchAll();
        Notify();
        return true;
    }

    public void SetMatchAll(string? slot, bool matchAll, int? variant = null)
    {
        var crit = CriteriaFor(slot, variant);
        var before = crit.MatchAll;
        crit.MatchAll = matchAll;
        crit.NormalizeMatchAll();
        if (crit.MatchAll != before) Notify();
    }

    /// <summary>Sets or clears a plain or name+range pick's minimum value in place, so the pick keeps its position.</summary>
    public bool SetMinValue(string? slot, WantedMod pick, double? minValue, int? variant = null)
    {
        var list = CriteriaFor(slot, variant).Included;
        var i = list.FindIndex(m => m.SamePick(pick));
        return SetRange(slot, pick, minValue, i >= 0 ? list[i].MaxValue : pick.MaxValue, variant);
    }

    /// <summary>Sets or clears a plain/range/name+range pick's numeric filter in place.</summary>
    public bool SetRange(string? slot, WantedMod pick, double? minValue, double? maxValue, int? variant = null)
    {
        if (minValue is { } min && !WantedMod.IsValidMinValue(min)) minValue = null;
        if (maxValue is { } max && !WantedMod.IsValidMaxValue(max)) maxValue = null;
        // An inverted span matches nothing; clear both rather than silently
        // swapping what the user typed.
        if (minValue is { } lo && maxValue is { } hi && lo > hi)
            minValue = maxValue = null;
        var crit = CriteriaFor(slot, variant);
        var list = crit.Included;
        var i = list.FindIndex(m => m.SamePick(pick));
        var nameRangeUnsupported = i >= 0 && list[i].IsNamePick &&
            (list[i].RangeModIds is not { Count: > 0 } ||
             (!crit.MatchAll && list.Count > 1));
        if (i < 0 || nameRangeUnsupported ||
            (list[i].MinValue == minValue && list[i].MaxValue == maxValue))
            return false;
        list[i] = list[i] with { MinValue = minValue, MaxValue = maxValue };
        Notify();
        return true;
    }

    /// <summary>
    /// Replaces one pick in place, for example an exact affix-name pick with
    /// the equivalent range pick when a min/max is entered.
    /// </summary>
    public bool ReplaceInclude(string? slot, WantedMod oldPick, WantedMod newPick, int? variant = null)
    {
        var list = CriteriaFor(slot, variant).Included;
        var i = list.FindIndex(m => m.SamePick(oldPick));
        if (i < 0) return false;
        var duplicate = list.FindIndex(m => m.SamePick(newPick));
        if (duplicate >= 0 && duplicate != i)
        {
            list[duplicate] = newPick;
            list.RemoveAt(i);
        }
        else
        {
            list[i] = newPick;
        }
        Notify();
        return true;
    }

    public void AddExclude(string? slot, string modId, int? variant = null)
    {
        var list = CriteriaFor(slot, variant).Excluded;
        if (!list.Contains(modId, StringComparer.Ordinal))
            list.Add(modId);
        Notify();
    }

    public bool RemoveExclude(string? slot, string modId, int? variant = null)
    {
        var removed = CriteriaFor(slot, variant).Excluded.Remove(modId);
        if (removed) Notify();
        return removed;
    }

    public void AddExternalInclude(string pattern)
    {
        if (pattern.Length == 0 || ExternalIncludes.Contains(pattern, StringComparer.Ordinal)) return;
        ExternalIncludes.Add(pattern);
        Notify();
    }

    public void SetExternalIncludes(IEnumerable<string> patterns)
    {
        ExternalIncludes.Clear();
        ExternalIncludes.AddRange(
            patterns.Where(p => p.Length > 0).Distinct(StringComparer.Ordinal));
        Notify();
    }

    public bool RemoveExternalInclude(string pattern)
    {
        var removed = ExternalIncludes.Remove(pattern);
        if (removed) Notify();
        return removed;
    }

    /// <summary>Clear wanted/unwanted mods for one scope (slot or global).</summary>
    public void ClearChips(string? slot, int? variant = null)
    {
        var c = CriteriaFor(slot, variant);
        c.Included.Clear();
        c.Excluded.Clear();
        c.MatchAll = false;
        c.AlsoMatchQuality = false;
        if (slot is null)
            ExternalIncludes.Clear();
        Notify();
    }

    /// <summary>
    /// Add a backpack item, auto-placing it when there is room. When the grid
    /// is full the item is rejected (returns false) — callers surface the
    /// error; nothing is ever dropped or implicitly replaced.
    /// </summary>
    public bool AddTestItem(TestItem item)
    {
        var fp = ItemFootprints.For(item.ClassId);
        item.Cols = item.Cols > 0 ? item.Cols : fp.Cols;
        item.Rows = item.Rows > 0 ? item.Rows : fp.Rows;
        var (row, col) = FirstFreeSpot(TestItems, item.Cols, item.Rows);
        if (row < 0) return false;
        item.Row = row;
        item.Col = col;
        TestItems.Add(item);
        Notify();
        return true;
    }

    /// <summary>First free top-left cell for a w x h item, or (-1,-1) when the grid is full.</summary>
    public static (int Row, int Col) FirstFreeSpot(IReadOnlyList<TestItem> items, int w, int h)
    {
        var taken = new HashSet<(int, int)>();
        foreach (var t in items)
        {
            if (t.Row < 0 || t.Col < 0) continue; // unplaced items occupy nothing
            for (var dr = 0; dr < Math.Max(1, t.Rows); dr++)
                for (var dc = 0; dc < Math.Max(1, t.Cols); dc++)
                    taken.Add((t.Row + dr, t.Col + dc));
        }
        for (var r = 0; r + h <= GridPlacement.Rows; r++)
            for (var c = 0; c + w <= GridPlacement.Cols; c++)
            {
                var free = true;
                for (var dr = 0; dr < h && free; dr++)
                    for (var dc = 0; dc < w && free; dc++)
                        if (taken.Contains((r + dr, c + dc)))
                            free = false;
                if (free)
                    return (r, c);
            }
        return (-1, -1);
    }

    public bool RemoveTestItem(string id)
    {
        var i = TestItems.FindIndex(t => t.Id == id);
        if (i < 0) return false;
        TestItems.RemoveAt(i);
        if (SelectedItemId == id)
            SelectedItemId = null;
        ReplaceUnplaced();
        Notify();
        return true;
    }

    /// <summary>
    /// Place items that arrived unplaced (legacy over-capacity snapshots) —
    /// called whenever space frees up. Item order decides who gets the spot.
    /// </summary>
    private void ReplaceUnplaced()
    {
        foreach (var t in TestItems)
        {
            if (t.Row >= 0 && t.Col >= 0) continue;
            var (row, col) = FirstFreeSpot(TestItems, Math.Max(1, t.Cols), Math.Max(1, t.Rows));
            if (row < 0) break;
            t.Row = row;
            t.Col = col;
        }
    }

    /// <summary>Backpack item whose detail box is open (view-only; not persisted).</summary>
    public string? SelectedItemId { get; private set; }

    public void SelectTestItem(string? id)
    {
        SelectedItemId = id;
        Notify();
    }

    /// <summary>Restore factory defaults (mode, slots, classes, criteria, items).</summary>
    public void Reset() => Reset("poe2");

    public void Reset(string game)
    {
        var defaults = game == "poe1"
            ? new Dictionary<string, string>(DefaultClasses, StringComparer.Ordinal)
            {
                ["weapon"] = "One Hand Sword",
                ["offhand"] = "Shield",
            }
            : DefaultClasses;
        Mode = "simple";
        FocusedSlot = null;
        Slots.Clear();
        SlotVariants.Clear();
        _activeVariant.Clear();
        foreach (var (slot, cls) in defaults)
        {
            if (CanHoldVariants(slot)) ClearSlotVariants(slot);
            else SetDefaultVariant(slot, cls);
        }
        Global.ClassId = "";
        Global.Included.Clear();
        Global.Excluded.Clear();
        Global.ClassScope.Clear();
        Global.MatchAll = false;
        Global.AlsoMatchQuality = false;
        ExternalIncludes.Clear();
        TestItems.Clear();
        SelectedItemId = null;
        Notify();
    }

    private void Notify()
    {
        if (_suppressNotify > 0) return;
        Changed?.Invoke();
    }
}
