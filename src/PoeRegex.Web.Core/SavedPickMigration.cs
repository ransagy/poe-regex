using PoeRegex.Core.Data;

namespace PoeRegex.Web.Core;

/// <summary>
/// Normalizes saved tier picks from the pre-name representation to the
/// shortest exact form used by the current picker. Old exact/up range picks
/// carry the tier's default roll span; user min/max filters and custom ranges
/// are left untouched.
/// </summary>
public static class SavedPickMigration
{
    public static int Migrate(WorkbenchState state, EngineService engine)
    {
        var migrated = 0;
        state.WithSuppressedNotifications(() =>
        {
            foreach (var criteria in state.AllVariants().Append(state.Global))
                migrated += Migrate(criteria, engine);
        });
        return migrated;
    }

    private static int Migrate(SlotCriteria criteria, EngineService engine)
    {
        var classId = string.IsNullOrEmpty(criteria.ClassId) ? null : criteria.ClassId;
        var migrated = 0;
        for (var i = 0; i < criteria.Included.Count; i++)
        {
            var pick = criteria.Included[i];
            var next = MigratePick(pick, classId, engine);
            if (next is null || next.Equals(pick)) continue;
            criteria.Included[i] = next;
            migrated++;
        }
        migrated += NormalizeBounds(criteria, classId, engine);
        migrated += RepairSelections(criteria, classId, engine);
        return migrated;
    }

    /// <summary>
    /// Normalizes restored filters against the pick's natural span so stored
    /// state, labels, inputs, and the compiled query agree. Name/family picks
    /// also drop no-op natural bounds; range picks keep natural default bounds
    /// unless a bound lies outside the span.
    /// </summary>
    private static int NormalizeBounds(
        SlotCriteria criteria, string? classId, EngineService engine)
    {
        var migrated = 0;
        for (var i = 0; i < criteria.Included.Count; i++)
        {
            var pick = criteria.Included[i];
            if (pick.MinValue is null && pick.MaxValue is null) continue;
            var span = engine.NumericRange(pick with { MinValue = null, MaxValue = null }, classId);
            const double eps = 1e-9;
            var outside = span is not null &&
                ((pick.MinValue is { } min && min < span.Min - eps) ||
                 (pick.MaxValue is { } max && max > span.Max + eps) ||
                 (pick.MinValue is { } lo && pick.MaxValue is { } hi && lo > hi + eps));
            if (pick.MinValue is { } a && pick.MaxValue is { } b && a > b + eps)
                outside = true;
            var normalized = engine.NormalizeFilter(pick, classId, pick.MinValue, pick.MaxValue);
            var changed = normalized.Min != pick.MinValue || normalized.Max != pick.MaxValue;
            if (!changed) continue;
            if (!outside && pick.IsTierRange) continue;
            if (span is null && pick.IsTierRange) continue;
            var updated = pick with { MinValue = normalized.Min, MaxValue = normalized.Max };
            if (updated.Equals(pick)) continue;
            criteria.Included[i] = updated;
            migrated++;
        }
        return migrated;
    }

    /// <summary>
    /// Repairs restored selections that no game item can represent:
    /// Any-of name+min only survives when its clamped range is unique (then
    /// it canonicalizes to that range), and All-of incompatible picks are
    /// dropped deterministically.
    /// </summary>
    private static int RepairSelections(
        SlotCriteria criteria, string? classId, EngineService engine)
    {
        var migrated = 0;
        if (!criteria.MatchAll && criteria.Included.Count > 1)
        {
            for (var i = 0; i < criteria.Included.Count;)
            {
                var pick = criteria.Included[i];
                if (pick.NameRangeRequirement() is not null)
                {
                    var collapsed = engine.CollapseUniqueNameRange(pick, classId);
                    if (collapsed is not null)
                    {
                        var normalized = engine.NormalizeFilter(
                            collapsed, classId, collapsed.MinValue, collapsed.MaxValue);
                        criteria.Included[i] = collapsed with
                        {
                            MinValue = normalized.Min,
                            MaxValue = normalized.Max,
                        };
                        i++;
                    }
                    else
                    {
                        criteria.Included.RemoveAt(i);
                    }
                    migrated++;
                    continue;
                }
                i++;
            }
        }
        if (criteria.MatchAll && criteria.Included.Count > 1 &&
            !engine.IsAllOfFeasible(criteria.Included, classId))
        {
            var kept = new List<WantedMod>();
            foreach (var pick in criteria.Included)
            {
                var candidate = new List<WantedMod>(kept) { pick };
                if (candidate.Count > 1 && !engine.IsAllOfFeasible(candidate, classId))
                {
                    migrated++;
                    continue;
                }
                kept.Add(pick);
            }
            criteria.Included.Clear();
            criteria.Included.AddRange(kept);
            criteria.NormalizeMatchAll();
        }
        return migrated;
    }

    private static WantedMod? MigratePick(WantedMod pick, string? classId, EngineService engine)
    {
        if (pick.IsRawText || pick.VariantModIds is { Count: > 0 }) return null;
        if (!pick.IsNamePick && !pick.IsTierRange) return null;
        var family = engine.FamilyFor(pick, classId);
        if (family is null ||
            family.Source is "desecrated" or "implicit" or "corrupted" or "augment" or "bonded")
            return null;
        var tier = family.Tiers.FirstOrDefault(t =>
            t.MemberIds.Contains(pick.ModId) ||
            (pick.RangeModIds?.Any(t.MemberIds.Contains) ?? false));
        if (tier is null || tier.Name.Length == 0) return null;

        var up = pick.IsNamePick
            ? (pick.Names?.Count ?? 0) > 1
            : pick.RangeModIds is { Count: > 0 } ids && ids.Count > tier.MemberIds.Count;

        if (pick.IsNamePick)
        {
            if (pick.MinValue is not null || pick.MaxValue is not null) return null;
            var natural = up ? family.NamesFrom(tier) : [tier.Name];
            if (!SameSet(pick.Names!, natural)) return null;
        }
        else
        {
            var expected = engine.TierRangePick(family, tier, up);
            if (expected is null || expected.RangeModIds is null) return null;
            if (pick.RangeModIds is null ||
                !SameSet(pick.RangeModIds, expected.RangeModIds))
                return null;
            // A different min/max is the user's numeric filter; preserve it.
            if (!SameNumber(pick.MinValue, expected.MinValue) ||
                !SameNumber(pick.MaxValue, expected.MaxValue))
                return null;
        }

        return engine.BestTierPick(family, tier, up, classId);
    }

    private static bool SameSet(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count &&
        left.ToHashSet(StringComparer.Ordinal).SetEquals(right);

    private static bool SameNumber(double? left, double? right) =>
        left is null ? right is null : right is not null && Math.Abs(left.Value - right.Value) < 1e-9;
}
