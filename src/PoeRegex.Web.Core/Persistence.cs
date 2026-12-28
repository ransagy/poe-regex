using System.Text.Json.Serialization;
using PoeRegex.Core;
using PoeRegex.Core.Data;

namespace PoeRegex.Web.Core;

/// <summary>
/// Persisted workbench shape (localStorage now; URL-share later). Versioned
/// for forward-compatible loads. Domain objects are records/init-only and
/// round-trip through the source-generated <see cref="WebJsonContext"/>.
/// </summary>
public sealed record WorkbenchSnapshot(
    int Version,
    string Mode,
    string? SelectedSlot,
    string? MultiFocus,
    Dictionary<string, SlotCriteria> Slots,
    SlotCriteria Global,
    List<TestItem> TestItems,
    List<string>? ExternalIncludes = null,
    string Game = "poe2",
    Dictionary<string, List<SlotCriteria>>? SlotVariants = null,
    Dictionary<string, int>? ActiveVariants = null)
{
    // v9 adds per-criteria Quality OR flags. Older clients reject v9 rather
    // than silently dropping them; v8 and older load here with Quality off.
    public const int CurrentVersion = 9;

    public static WorkbenchSnapshot Capture(WorkbenchState state, string game = "poe2")
    {
        var rank = SlotRank();
        return new(
            CurrentVersion,
            state.Mode,
            null, // single mode retired; kept for loading v2 snapshots
            state.FocusedSlot,
            state.Slots.Where(kv => state.VariantsFor(kv.Key).Count > 0)
                .OrderBy(kv => RankOf(rank, kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            state.Global,
            state.TestItems.ToList(),
            state.ExternalIncludes.ToList(),
            game,
            state.SlotVariants.Where(kv => kv.Value.Count > 0)
                .OrderBy(kv => RankOf(rank, kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
            state.SlotVariants.Where(kv => kv.Value.Count > 0)
                .OrderBy(kv => RankOf(rank, kv.Key))
                .ToDictionary(kv => kv.Key, kv => state.ActiveVariantIndex(kv.Key), StringComparer.Ordinal));
    }

    private static Dictionary<string, int> SlotRank() =>
        GearSlot.All.Select((slot, index) => (slot.Id, index))
            .ToDictionary(x => x.Id, x => x.index, StringComparer.Ordinal);

    private static int RankOf(IReadOnlyDictionary<string, int> rank, string slot) =>
        rank.TryGetValue(slot, out var index) ? index : int.MaxValue;

    /// <summary>
    /// Restore with light validation (unknown modes/slots/classes are dropped).
    /// When a catalog lookup is supplied, picks and exclusions whose mod ids
    /// no longer exist are dropped and returned so the caller can explain.
    /// </summary>
    public static IReadOnlyList<string> Restore(
        WorkbenchState state,
        WorkbenchSnapshot snap,
        Func<string, bool>? knownMod = null,
        Func<string, bool>? knownExclusion = null,
        Func<string, bool>? knownClass = null)
    {
        var removed = new List<string>();
        // One batch: a single Changed fires when the state is whole again, so
        // the persistence listener saves the rebuilt snapshot — never a
        // half-applied one with the backpack still empty.
        state.WithSuppressedNotifications(() =>
            RestoreCore(state, snap, removed, knownMod, knownExclusion, knownClass));
        return Removed(removed);
    }

    /// <summary>Restores modes, classes and picks only; the backpack stays as it is.</summary>
    public static IReadOnlyList<string> RestoreCriteria(
        WorkbenchState state,
        WorkbenchSnapshot snap,
        Func<string, bool>? knownMod = null,
        Func<string, bool>? knownExclusion = null,
        Func<string, bool>? knownClass = null)
    {
        var removed = new List<string>();
        state.WithSuppressedNotifications(() =>
            RestoreCore(state, snap, removed, knownMod, knownExclusion, knownClass, items: false));
        return Removed(removed);
    }

    private static IReadOnlyList<string> Removed(List<string> removed) =>
        removed.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>Maps retired mode names onto the two-mode model.</summary>
    private static (string Mode, string? Focus) ModeOf(WorkbenchSnapshot snap) => snap.Mode switch
    {
        "advanced" => ("advanced", snap.MultiFocus),
        "multi" => ("advanced", snap.MultiFocus),
        // v2 single mode: its slot becomes the advanced editing focus.
        "single" => ("advanced", snap.SelectedSlot ?? snap.MultiFocus),
        _ => ("simple", null),
    };

    private static bool IsLegacyShield(string classId) =>
        string.Equals(classId, "Shield", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Only migrate when the current catalog no longer has the pre-1.0 Shield
    /// class but carries all three split classes.
    /// </summary>
    private static bool CanExpandLegacyShield(Func<string, bool>? knownClass) =>
        knownClass is not null &&
        !knownClass("Shield") &&
        GameItemClasses.SplitShieldIds.All(knownClass);

    private static List<SlotCriteria> ExpandLegacyShieldVariants(
        IReadOnlyList<SlotCriteria> variants, int active, bool expand, out int expandedActive)
    {
        expandedActive = Math.Clamp(active, 0, Math.Max(0, variants.Count - 1));
        if (!expand) return variants.ToList();
        var result = new List<SlotCriteria>();
        for (var i = 0; i < variants.Count; i++)
        {
            var crit = variants[i];
            if (!IsLegacyShield(crit.ClassId))
            {
                result.Add(crit);
                continue;
            }
            if (i < expandedActive)
                expandedActive += GameItemClasses.SplitShieldIds.Count - 1;
            else if (i == expandedActive)
                expandedActive = result.Count;
            foreach (var id in GameItemClasses.SplitShieldIds)
                result.Add(CloneWithClass(crit, id));
        }
        if (result.Count == 0) return result;
        expandedActive = Math.Clamp(expandedActive, 0, result.Count - 1);
        return result;
    }

    private static SlotCriteria CloneWithClass(SlotCriteria source, string classId)
    {
        var clone = new SlotCriteria { ClassId = classId };
        clone.Included.AddRange(source.Included);
        clone.Excluded.AddRange(source.Excluded);
        clone.ClassScope.CopyFrom(source.ClassScope);
        clone.MatchAll = source.MatchAll;
        clone.AlsoMatchQuality = source.AlsoMatchQuality;
        clone.NormalizeMatchAll();
        return clone;
    }

    private static void ExpandLegacyShieldScope(ClassScope scope, bool expand)
    {
        if (!expand) return;
        if (scope.Included.RemoveAll(IsLegacyShield) > 0)
            scope.Included.AddRange(GameItemClasses.SplitShieldIds);
        if (scope.Excluded.RemoveAll(IsLegacyShield) > 0)
            scope.Excluded.AddRange(GameItemClasses.SplitShieldIds);
        scope.Normalize();
    }

    private static void RestoreCore(
        WorkbenchState state,
        WorkbenchSnapshot snap,
        List<string>? removed = null,
        Func<string, bool>? knownMod = null,
        Func<string, bool>? knownExclusion = null,
        Func<string, bool>? knownClass = null,
        bool items = true)
    {
        var expandShield = CanExpandLegacyShield(knownClass);
        var (mode, focus) = ModeOf(snap);
        try { state.SetMode(mode); } catch (ArgumentOutOfRangeException) { /* keep default */ }
        if (mode == "advanced" && focus is not null && GearSlot.ById(focus) is not null)
        {
            try { state.FocusSlot(focus); }
            catch (ArgumentOutOfRangeException) { /* keep default */ }
        }
        // Rebuild every slot from the snapshot rather than layering variants
        // over whatever was already in memory (shared-link and stale-tab restores).
        state.ResetVariantSlots();
        var variantSlots = snap.SlotVariants is { Count: > 0 } ? snap.SlotVariants : null;
        if (variantSlots is not null)
        {
            foreach (var (slot, variants) in variantSlots)
            {
                if (GearSlot.ById(slot) is null || variants is null || variants.Count == 0) continue;
                var restored = variants
                    .Where(v => v is not null)
                    .Select(v =>
                    {
                        var mine = new SlotCriteria
                        {
                            ClassId = v.ClassId.Length > 0 ? v.ClassId : state.SlotClassOrDefault(slot),
                        };
                        mine.Included.AddRange(Picks(snap, v.Included, knownMod, removed));
                        mine.Excluded.AddRange(
                            KnownExclusions(v.Excluded, knownExclusion ?? knownMod, removed));
                        mine.ClassScope.CopyFrom(v.ClassScope);
                        ExpandLegacyShieldScope(mine.ClassScope, expandShield);
                        mine.MatchAll = v.MatchAll;
                        mine.AlsoMatchQuality = v.AlsoMatchQuality;
                        mine.NormalizeMatchAll();
                        return mine;
                    })
                    .Where(v => v.ClassId.Length > 0)
                    .ToList();
                if (restored.Count == 0) continue;
                var active = snap.ActiveVariants is not null &&
                             snap.ActiveVariants.TryGetValue(slot, out var index)
                    ? index
                    : 0;
                var expanded = ExpandLegacyShieldVariants(
                    restored, active, expandShield, out var expandedActive);
                state.SetVariants(slot, expanded, expandedActive);
            }
        }
        foreach (var (slot, crit) in snap.Slots)
        {
            if (GearSlot.ById(slot) is null) continue;
            if (variantSlots is not null && variantSlots.ContainsKey(slot)) continue;
            var mine = new SlotCriteria
            {
                ClassId = crit.ClassId.Length > 0 ? crit.ClassId : state.SlotClassOrDefault(slot),
            };
            if (mine.ClassId.Length == 0) continue;
            mine.Included.AddRange(Picks(snap, crit.Included, knownMod, removed));
            mine.Excluded.AddRange(
                KnownExclusions(crit.Excluded, knownExclusion ?? knownMod, removed));
            mine.ClassScope.CopyFrom(crit.ClassScope);
            ExpandLegacyShieldScope(mine.ClassScope, expandShield);
            mine.MatchAll = crit.MatchAll;
            mine.AlsoMatchQuality = crit.AlsoMatchQuality;
            mine.NormalizeMatchAll();
            var expanded = ExpandLegacyShieldVariants(
                [mine], 0, expandShield, out var expandedActive);
            state.SetVariants(slot, expanded, expandedActive);
        }
        state.Global.Included.Clear();
        state.Global.Included.AddRange(Picks(snap, snap.Global.Included, knownMod, removed));
        state.Global.Excluded.Clear();
        state.Global.Excluded.AddRange(
            KnownExclusions(snap.Global.Excluded, knownExclusion ?? knownMod, removed));
        state.Global.ClassScope.CopyFrom(snap.Global.ClassScope);
        ExpandLegacyShieldScope(state.Global.ClassScope, expandShield);
        state.Global.MatchAll = snap.Global.MatchAll;
        state.Global.AlsoMatchQuality = snap.Global.AlsoMatchQuality;
        state.Global.NormalizeMatchAll();
        state.ExternalIncludes.Clear();
        state.ExternalIncludes.AddRange(
            (snap.ExternalIncludes ?? []).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal));
        if (!items) return;
        state.TestItems.Clear();
        if (snap.TestItems is null) return;
        var placed = new List<TestItem>(snap.TestItems.Count);
        foreach (var item in snap.TestItems)
        {
            if (item is null || item.Parsed is null) continue;
            item.Mapped ??= [];
            // Heal stale pre-footprint items: derive the class footprint.
            if (item.Cols <= 0 || item.Rows <= 0)
            {
                var fp = ItemFootprints.For(item.ClassId);
                item.Cols = fp.Cols;
                item.Rows = fp.Rows;
            }
            // Keep valid placements stable; re-place anything out of bounds or
            // overlapping (legacy grid-full adds stacked at 0,0). When even the
            // re-placement fails the item stays in the data as unplaced
            // (row/col -1) and renders again once space frees up.
            var fits = item.Row >= 0 && item.Col >= 0
                && item.Row + item.Rows <= GridPlacement.Rows
                && item.Col + item.Cols <= GridPlacement.Cols
                && !Overlaps(placed, item);
            if (!fits)
            {
                var (row, col) = WorkbenchState.FirstFreeSpot(placed, item.Cols, item.Rows);
                item.Row = row;
                item.Col = col;
            }
            placed.Add(item);
        }
        state.TestItems.AddRange(placed);
    }

    /// <summary>
    /// Snapshots before v4 carry floors from the retired min-roll box that
    /// nobody set on purpose; drop them, and any floor/ceiling out of range.
    /// Picks with ids that no longer exist are dropped instead of being
    /// compiled as raw literals.
    /// </summary>
    private static IEnumerable<WantedMod> Picks(
        WorkbenchSnapshot snap,
        IEnumerable<WantedMod> picks,
        Func<string, bool>? knownMod,
        List<string>? removed) =>
        picks.Where(m => m.ModId.Length > 0)
            .Where(m =>
            {
                if (knownMod is null) return true;
                if (m.IsRawText) return true;
                var known =
                    knownMod(m.ModId) &&
                    (m.VariantModIds is not { Count: > 0 } variants ||
                     variants.All(knownMod)) &&
                    (m.RangeModIds is not { Count: > 0 } rangeIds ||
                     rangeIds.All(knownMod));
                if (!known) removed?.Add(m.ModId);
                return known;
            })
            .Select(m =>
            {
                var min = m.MinValue;
                var max = m.MaxValue;
                if (min is { } lo && (snap.Version < 4 || !WantedMod.IsValidMinValue(lo))) min = null;
                if (max is { } hi && !WantedMod.IsValidMaxValue(hi)) max = null;
                if (min is { } a && max is { } b && a > b)
                    min = max = null;
                return m with { MinValue = min, MaxValue = max };
            });

    private static IEnumerable<string> KnownExclusions(
        IEnumerable<string> exclusions,
        Func<string, bool>? knownMod,
        List<string>? removed)
    {
        foreach (var exclusion in exclusions)
        {
            if (exclusion.Length == 0) continue;
            if (knownMod is not null && !RawExclusion.IsRaw(exclusion) && !knownMod(exclusion))
            {
                removed?.Add(exclusion);
                continue;
            }
            yield return exclusion;
        }
    }

    /// <summary>True when any already-placed item shares a cell with this one.</summary>
    private static bool Overlaps(IReadOnlyList<TestItem> placed, TestItem item)
    {
        foreach (var p in placed)
        {
            if (p.Row < 0 || p.Col < 0) continue;
            if (item.Col < p.Col + Math.Max(1, p.Cols) && p.Col < item.Col + Math.Max(1, item.Cols) &&
                item.Row < p.Row + Math.Max(1, p.Rows) && p.Row < item.Row + Math.Max(1, item.Rows))
                return true;
        }
        return false;
    }
}

/// <summary>Source-generated JSON (AOT-safe) for workbench persistence.</summary>
[JsonSerializable(typeof(WorkbenchSnapshot))]
[JsonSerializable(typeof(SlotCriteria))]
[JsonSerializable(typeof(ClassScope))]
[JsonSerializable(typeof(Dictionary<string, List<SlotCriteria>>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(WantedMod))]
[JsonSerializable(typeof(TestItem))]
[JsonSerializable(typeof(MappedLine))]
[JsonSerializable(typeof(ParsedItem))]
[JsonSerializable(typeof(ParsedModBlock))]
[JsonSerializable(typeof(ParsedValueLine))]
[JsonSerializable(typeof(List<SavedPick>))]
public sealed partial class WebJsonContext : JsonSerializerContext;
