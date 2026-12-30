using PoeRegex.Core.Data;

namespace PoeRegex.Web.Core;

/// <summary>A restore-time condition the user must resolve without losing picks.</summary>
public sealed record RestoreIssue(string Scope, string Code, string Message);

/// <summary>
/// Normalizes saved tier picks from the pre-name representation to the
/// shortest exact form used by the current picker. Old exact/up range picks
/// carry the tier's default roll span; equivalent name/range rewrites and
/// no-op natural bounds are normalized, while conflicting selections and
/// impossible filters are preserved for the user to review and repair.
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
        return migrated;
    }

    /// <summary>
    /// Clears provably no-op (natural span) bounds so state and inputs agree.
    /// Impossible/out-of-span bounds and lossy selection conflicts are left
    /// untouched for <see cref="Analyze"/> and explicit user repair.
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
            if (span is null) continue;
            const double eps = 1e-9;
            var lo = pick.MinValue;
            var hi = pick.MaxValue;
            var naturalLeft = lo is null || lo <= span.Min + eps;
            var naturalRight = hi is null || hi >= span.Max - eps;
            // Preserve tier-range bounds that already sit inside the natural
            // span; only normalize redundant outer bounds.
            if (pick.IsTierRange &&
                !((lo is { } rangeLo && rangeLo < span.Min - eps) ||
                  (hi is { } rangeHi && rangeHi > span.Max + eps)))
                continue;
            // Impossible filters are preserved for explicit review, never
            // cleared into a broader query.
            if ((lo is { } a && hi is { } b && a > b + eps) ||
                (lo is { } min && min > span.Max + eps) ||
                (hi is { } max && max < span.Min - eps))
                continue;
            var newLo = naturalLeft ? null : lo;
            var newHi = naturalRight ? null : hi;
            if (newLo == lo && newHi == hi) continue;
            if (newLo is not null || newHi is not null)
            {
                var normalized = engine.NormalizeFilter(pick, classId, newLo, newHi);
                if (normalized.Min is null && normalized.Max is null) continue;
            }
            var updated = pick with { MinValue = newLo, MaxValue = newHi };
            if (updated.Equals(pick)) continue;
            criteria.Included[i] = updated;
            migrated++;
        }
        return migrated;
    }

    /// <summary>
    /// Lists restore-time conflicts without mutating state. Conflicting picks
    /// and filters stay in place; compilation fails closed and the UI explains
    /// what the user can change.
    /// </summary>
    public static IReadOnlyList<RestoreIssue> Analyze(WorkbenchState state, EngineService engine)
    {
        var issues = new List<RestoreIssue>();
        foreach (var (slot, variants) in state.SlotVariants)
        {
            for (var i = 0; i < variants.Count; i++)
            {
                var crit = variants[i];
                var cls = string.IsNullOrEmpty(crit.ClassId) ? null : crit.ClassId;
                AnalyzeCriteria(issues, $"{slot}{(variants.Count > 1 ? $" #{i + 1}" : "")} ({cls ?? "?"})",
                    crit, cls, engine);
            }
        }
        AnalyzeCriteria(issues, "All gear", state.Global, null, engine);
        return issues;
    }

    private static void AnalyzeCriteria(
        List<RestoreIssue> issues, string scope, SlotCriteria crit, string? cls, EngineService engine)
    {
        if (crit.MatchAll && crit.Included.Count > 1 &&
            !engine.IsAllOfFeasible(crit.Included, cls))
        {
            issues.Add(new RestoreIssue(scope, "unsatisfiable-all-of",
                "All of cannot combine these picks on one item; switch to Any of or remove a pick."));
        }
        foreach (var pick in crit.Included)
        {
            if (!crit.MatchAll && crit.Included.Count > 1 &&
                pick.NameRangeRequirement() is not null &&
                engine.CollapseUniqueNameRange(pick, cls) is null)
            {
                issues.Add(new RestoreIssue(scope, "unexpressible-any-of-range",
                    $"The name filter on {Describe(pick)} cannot be combined with Any of picks; switch to All of or clear the filter."));
            }
            if (pick.MinValue is null && pick.MaxValue is null) continue;
            var span = engine.NumericRange(pick with { MinValue = null, MaxValue = null }, cls);
            if (span is null) continue;
            const double eps = 1e-9;
            var lo = pick.MinValue;
            var hi = pick.MaxValue;
            var inverted = lo is { } a && hi is { } b && a > b + eps;
            var outside = lo is { } min && min > span.Max + eps ||
                          hi is { } max && max < span.Min - eps;
            var natural = (lo is null || lo <= span.Min + eps) &&
                          (hi is null || hi >= span.Max - eps);
            var ineffective = !natural && !inverted && !outside &&
                engine.NormalizeFilter(pick, cls) is { Min: null, Max: null };
            if (inverted || outside || ineffective)
            {
                issues.Add(new RestoreIssue(scope, "impossible-filter",
                    $"The filter on {Describe(pick)} matches no legal roll of this item; clear or adjust the minimum/maximum."));
            }
        }
    }

    private static string Describe(WantedMod pick) =>
        pick.IsNamePick
            ? $"\"{string.Join("\" / \"", pick.Names ?? [])}\""
            : pick.ModId;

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
