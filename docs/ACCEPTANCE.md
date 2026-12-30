# Acceptance

_Last measured: 2026-12-22; PoE2 from ExileData 1.0.0.5.3, PoE1 from RePoE 3.30.0.6._

Acceptance criteria and current evidence for the web workbench. Engine proof is
covered separately in [`EXACT-TABLE.md`](EXACT-TABLE.md). The end-to-end gate
sequence is in [`RELEASE-PREP.md`](RELEASE-PREP.md).

## PoE1 MVP evidence

Measured on the PoE1 MVP branch (2026-11-13), shipping with the PoE1 3.30
update; the current catalog is sourced from RePoE 3.30.0.6 (2026-12-11).
The 3.30.0.6 upstream `mods.min.json` changed, but the normal-equipment
catalog diff is empty (0 mods added, removed, or changed), so the shipped
counts and exact table are unchanged from 3.30.0.4:

- Catalog: 23 equipment classes, 1,611 mods (1,200 normal, 178 implicit, 233
  corrupted).
- Exact table: 1,584 scopes (367 global, 1,217 class), 0 unresolved. The
  matrix proof checks 1,917 expanded scopes with 0 failures; `poe1-status
  --check` reports a non-stale table and a proven shortest form.
- Independent audit: `Poe1ArtifactTests` re-checks every shipped fragment
  against the generated foreign corpus plus the captured safety item.
- Regression: the captured boots item has `Sockets: G` and no movement speed;
  the multi-slot paste with a Boots movement-speed block must not match it.
  Class anchors are at least two characters, and `Gloves` uses `Gl`.
- Import audit: every PoE1 catalog mod/class/display form maps back to its
  source mod (18,666 forms, 0 failures).
- Tests: 170 core + 666 web + 62 data-build pass.
- Compatibility: previous-release PoE1/PoE2 saved picks, share tokens, and
  query-string fixtures load; retired PoE1 ids are dropped with a notice and
  are never compiled as internal-id literals.
- Browser smoke: the top-bar switch shows full game names on desktop and compact labels on phones; the title stays visible (wrapped on small screens); a
  dimmed loading overlay appears while PoE1 data loads; switching shows 23
  PoE1 classes; both games compile exclusions as `"!term"`;
  picks round-trip per game; a reload with PoE1 as the last game restores the
  overlay, engine, state, and query. PoE1 data is fetched lazily on first
  switch and is not in the install-time precache.
- PWA: service worker activates, manifest/installability checks pass, and the
  shell boots offline (69 precached entries; PoE1 data is cached on first
  switch).
- Perf at 1920×1080 (5 runs): boot p50 1985 ms / p95 2193 ms (budget 2500
  ms); long tasks 76 over 50 ms, 0 over 200 ms, max 117 ms. The same-host
  `main` baseline measured boot p50 1953 ms / p95 2048 ms, so the boot
  difference is within host noise (one earlier run measured p50 2247 ms and
  is recorded as an outlier). The tier matrix ran 1,649 actions with 0 errors
  and a worst action of 213 ms (limit 500 ms); exact p95 28.2 ms, “≥” p95
  45.5 ms.

## PoE2 tier ranges (prototype)

- A canonical `StatConstraint` layer normalizes exact tiers, “or better”,
  family picks, and min/max into one lossless interval set. Four exact
  movement-speed tiers, Stallion’s or better, and the same tier set compile
  identically and independent of pick order. First-tier “or better” equals
  the family pick.
- Tier picks use one combined family+range fragment when the exact/up span
  cannot match another tier. Overlapping exact tiers use the affix name and
  overlapping up tiers use the exact name set; a single-value family
  (`+1 Skills`) keeps the shorter affix-name form. A range pick row shows the
  explicit range, a full-family range uses the family label, a legacy name-up
  row shows the compact equivalent range
  (`= 20–35% increased Movement Speed`), and the breakdown shows the compiled
  term.
- Min/max boxes appear when the pick covers more than one numeric value.
  A single fixed value (one fixed tier or `+1 Skills`) hides both; an exact
  name pick keeps the name and range ids on the first filter (including All
  gear), and clearing the filter returns to the name. A legacy exact name
  pick without range metadata gains those ids. Imported exact/up name picks
  gain the same metadata. Requested bounds are normalized against the pick's
  natural span: no-op/natural bounds render empty and out-of-span bounds are
  cleared from state/input/label (including on restore), so input, label,
  state, and query agree. The optimizer collapses a uniquely clamped min/max
  to numeric-only range; in a multi-pick Any-of that collapse canonicalizes
  the stored pick to the range term, while a non-unique compound pick is
  preserved with a review warning (restore/import warns and saves a backup)
  and rejected by the compiler. A blocked or no-op input is reset to the effective
  value. Integer stats use whole numbers and decimal stats keep the displayed
  precision.
- The range fragment is proven against the catalog: every matched line must
  be an allowed pattern and its first roll must sit inside the requested
  intervals. A range endpoint in `roll(low-high)` cannot satisfy the roll.
- Cross-slot tier ranges group by canonical covered intervals and min/max.
  Same-anchor ranges union only when the extra span does not exist for the
  narrower class; otherwise they stay separate and do not cross-match.
  Multiple exact tiers in one slot coalesce to one valid range before grouping.
- Token-aware factoring never cuts inside character classes/groups; a
  malformed split such as `1[(234]...` cannot be emitted.
- Value classes compress runs of consecutive digits (`[234567]` becomes
  `[2-7]`) and omit parentheses when there is no alternation, so a combined
  life range is `\+1[2-7]\d.*fe` rather than `\+(1[234567]\d).*fe$`.
- Adjacent tiers stay exact: Athlete's+Fecund (120–174) does not match
  Vigorous rolls 175–179. The proof checks every displayed roll in an
  allowed catalog span, not only the representative high-roll line.
- Non-consecutive exact tiers stay discrete: 15+25 is two picks, not a
  15–25 range, and the gap tier stays unselected. Consecutive runs still
  coalesce, and a bounded range marks every tier it covers.
- The highest tier is exact, not an “or better” anchor: its exact button
  toggles off normally. A full-family range shows ⇄ on the family row and
  converts to the family pick when clicked; first-tier “or better” stays an
  up range until the family row is used. Family and first-tier “or better”
  show the same natural bounds (empty, not a filter).
- Entering a min/max on a family pick keeps the family pick and attaches the
  filter; the family row stays one family selection rather than converting
  into N picked tiers. Only tiers whose roll spans can satisfy the filter are
  marked. Natural bounds render empty; no-op bounds clear.
- Exact/up name picks stay exact in the picker: their tier row is `picked`
  with no `range` note, the up button is not in range state, and the chip
  label remains the affix name (with a filtered equivalent-range detail for
  up sets). Range metadata on a name pick is only for optional filters.
- All-of is legal only when one item can satisfy every pick. Picks from the
  same family must have a non-empty tier/value intersection; two different
  exact tiers (for example Gloves `Polished` + `Burnished`) cannot coexist.
  The picker blocks the incompatible add, range edits that would empty the
  intersection are rejected with a warning and the input resets, compound
  tier/family/up edits roll back atomically instead of dropping picks or
  clearing All-of mode, the All-of switch is disabled with a reason,
  restored/imported selections are repaired, and the compiler refuses invalid
  input with a diagnostic and no query.
- Exact and exclude are never locked by the representation. Exact toggles
  one tier’s inclusion: on a range/up/family-covered tier it splits/trims
  that pick around the tier; on an exact tier it removes it; on an excluded
  tier it clears the exclusion; on an unselected tier it adds an exact tier.
  Exclude is the only tier action that adds an exclusion. The up button is
  active only on its actual anchor and undoes that up pick. A covered up
  tier replaces that up pick with this tier as the anchor, dropping the old
  lower part unless it is separately picked; a partial suffix is replaced
  by one up pick; a suffix already covered by a family/range shows a disabled
  hint instead of being rewritten. Exact/up never create exclusions.
  Existing min/max filters are copied across splits/trims and to a replaced
  up pick. Every selected tier shows `✓` — explicit exact, range-covered,
  and up-covered alike; `+` is only for an unselected tier, and `⇄` only for
  a genuine covered claim where clicking switches to that tier. `−` belongs
  to exclude only. Range tiers keep the plain `range` note, up-covered tiers
  keep `≥ covered`, and the range `≥` button is a normal add action with a
  range title. Hover or keyboard focus tints the whole affected row plus the
  family status ("x picked", "covered", "excluded") and shows a plain inline
  action hint (`+ add`, `− remove`, `⊘ exclude`, `⇄ switch`/`replace`) on the
  row with the action. No badges, rings, or underlines.
- All tiers picked individually stay a range; only the family row converts
  them to the family pick. A family pick with tier exclusions is partial and
  the family row selects all (clears the exclusions). Every tier in a range
  shows `✓` and the `range` note; the up button is a plain add with a range
  title. After unpicking a middle tier from an up pick, both resulting runs
  show their selected tiers with `✓` (the lower range and the higher up/range
  anchor).
- Range labels use the discrete value set when tiers have a gap
  (`15 or 25% increased Movement Speed`); a dash is used only for a
  consecutive tier run. Min/max controls are hidden for a gapped tier set,
  since a min filter would fill the gap and drop the lower tier.
- Fixed-value ranges compile from the exact catalog roll set: 15–35 becomes
  `15|[23][05]`, not `(15|20|25|30|35)`. The loose `[1-3][05]` is rejected
  because it would include 10.
- A range narrowed inside one tier still compiles: 120–130 in Athlete's
  120–149 matches 120–130 and rejects 131–149. The proof checks synthesized
  in-range rolls, not only the representative high-roll line.
- Tests cover boots movement speed (fixed tiers), body/helmet maximum life
  (integer ranges), body armour life regeneration (decimal advanced range),
  cross-width ranges, the Athlete’s/Fecund slot matrix, and both exclusion
  shapes.
- Current Release suite: 170 core + 666 web + 62 data-build; the published
  PWA shell boots and reloads offline with the new picker.
- Perf smoke (published Release, two runs): boot ~1.35 s (p95 ~1.42 s);
  picker expand ~25 ms; advanced family pick ~71 ms; first cross-class range
  pick ~125 ms (subsequent picks 33–96 ms); first ring pick ~80 ms after the
  full-family union path; 10-slot paste update ~80 ms; class change ~82 ms;
  longest task ~105 ms with no task above 200 ms. Range
  proofs cache matched catalog lines and safe roll hits, so adding another
  slot to a cross-slot union re-checks the proof instead of rescanning it.

## String budget

- Over-budget multi-slot pastes may union compatible any-of groups. A merge
  is accepted only when every target class's valid catalog line set is
  unchanged; under-budget queries keep their existing exact,
  round-trippable form.
- The given Boots/Gloves fixture compiles in **183/250** characters (was 253).
- The same fixture with the four damage families also on the ring compiles in
  **186/250** characters (was 325).
- A MatchAll Boots slot does not block the other normal any-of groups; the
  mixed example compiles in **246/250** with four groups.
- A narrowed Body Armour life range stays narrow: the union cannot import the
  Gloves/Ring 120–149 span.
- The mixed example’s first subsequent pick measured **~62 ms** locally
  (production baseline **~38 ms**) after reusing the base plan and caching
  canonical/merge/safety work.
- Structured prefix/suffix factoring collapses the 31–45 Cold/Fire/Lightning
  resistance state from **85/250** to **45/250**:
  `\+(3[1-9]|4[0-5]).*o (Cold R|Fire R|l.+ce$)`. The 31–45 span and the three
  families are unchanged; 30, 46, and all-elemental lines do not match.
- A representative four-family added-damage exact selection drops from
  **96** to **83** characters after factoring the shared `Adds ` prefix. The
  suffix pass does not beat that form because the enclosing parentheses cost
  more than the repeated `ks` saves. The user’s `.*att` form is shorter
  because it is a broader category filter; that is parked as STR-5.
- Leading anchors are preserved during factoring, so `^\d.+...` fragments
  still merge instead of regressing to separate alternatives. A before/after
  inventory of the fixture corpus and common-pick groups found no existing
  fixture query changed; all changed multi-pick states got shorter, with no
  longer outputs.
- Tier range plans now cover every tier span and store proven compact values
  for contiguous unions. The Gloves 31–45% Fire Resistance “or better” pick
  composes `\+(3[1-9]|4[0-5]).*o f.+ce$` from the plan without a runtime
  proof; the first scoped proof drops from ~1.5 s to ~58 ms.
- Runtime tier ranges and factored range queries reconstruct from the
  matched catalog lines and range plans: both the 45-char resistance form and
  its 85-char pre-factoring form apply as the same three range picks and
  recompile to the 45-char form; the four-family added-damage form likewise
  recompiles to 83.
  Saved picks and share links store the picks, not the string, and recompile
  against the current factoring. A family-agnostic sweep covers every normal
  family’s tier ranges, random cross-family groups, and snapshot/share
  round-trip. Oversized share links remain fail-closed; saved picks still work.
- The real PoE1 10-slot state (Two Hand Axe physical, Helmet/Body/Belt life,
  Boots movement, Gloves/Ring four damage families) compiles in **211/250**
  characters (was 261).
- The same PoE1 state with Boots MatchAll movement + max-life keeps the other
  groups unioned and compiles in **234/250**; a Boots item needs both lines and
  one line alone does not match.
- A narrowed PoE1 Ring cold tier stays exact while the other groups still
  shorten: **240/250**. The Ring never picks up the shared cold union's wider
  tiers, and the all-gear Movement Speed range uses a safe two-digit bound so
  single-digit corrupted rolls do not broaden into the group.
- PoE1 10-slot combine in the Release test host: first **~161 ms**, next
  changed state **~39 ms**, cached combine **<1 ms**.
- Tests: `AnyOfUnionTests`, `Poe1UnionTests`, `ResistanceFactoringTests`,
  `AddedDamageFactoringTests`, `RangeQueryRoundTripTests`, `FactoringTests`,
  `QueryEquivalenceTests`.

## Tier representation and query optimizer

Measured on the consolidated tier-name/optimizer branch (2026-12-18);
PoE2 data is ExileData 1.0.0.5.3 and PoE1 remains RePoE 3.30.0.6.

- Exact tier overlap: Gloves and One Hand Mace `Polished` (its roll span
  overlaps `Burnished`) compile as the exact affix name and reject a
  `Burnished` item; a non-overlapping tier such as Boots `Sprinter’s` keeps
  the shorter exact range (`15.*eed$`).
- `≥` overlap: an up tier whose range would also match a worse tier compiles
  as the exact name set of that tier and every better tier (Gloves `Polished`
  includes `Polished` and `Honed`, excludes `Burnished`); non-overlapping
  tiers keep the shorter range.
- Exact name + min/max: `Virile` with min 125 stores the name plus a
  separate range requirement, matches a high `Virile` roll, and rejects the
  low roll. Bounds are normalized to the natural span (a min below 120 clears
  from state/input/label; a filter covering every roll of the selected tiers
  is dropped). The optimizer collapses a uniquely clamped span to the shorter
  numeric-only range (`\+(12[5-9]|13\d).*fe`); overlapping tiers such as
  Gloves `Polished` keep the name and range groups. The two-group AND works
  for a single pick and All-of; in multi-pick Any-of a unique clamped range
  canonicalizes to the range term, while a non-unique compound pick is
  rejected/preserved with a review warning instead of dropping its filter.
- All-of feasibility: same-family picks intersect tier sets and numeric
  intervals; empty intersection is illegal (for example `Polished` +
  `Burnished`). The picker, `PickBreakdown` All-of switch and range edits,
  restore/import migration, combined paste, and compiler all refuse or
  preserve it with a visible review warning; compound picker edits are
  transactional and no impossible query is emitted.
- All gear / union scope: `BestTierPick` resolves union tiers with the same
  non-overlap rule (overlapping Physical Damage keeps the exact name set;
  non-overlapping Movement Speed keeps the range). The optimizer picks the
  shorter exact name versus bounded global range and derives compact bounded
  global forms from the proven global family fragment, such as
  `^(15|[23][05]).*v.+eed$` for `Sprinter’s ≥` (matches 15–35%, excludes
  Runner’s 10%, foreign Speed lines, and prefixed or 3-digit values such as
  `115%` or `Bonus 15%`). All-gear `Virile` min 125 collapses to its
  numeric-only range.
- Multi-placeholder bounded ranges: `Adds # to # Physical Damage` family
  picks with min/max reuse a proven class/global tail (`Adds \d\d.*p` on
  Gloves, `Adds [2-6]\d.*p.*e$` on One Hand Sword, `Adds \d\d.*si.*ks`
  All gear) instead of spelling the full stat line. Exact overlapping tiers
  still keep the name plus compact range; every tail is catalog-proofed and
  used only when strictly shorter.
- Per-scope optimizer: `CompilePicksOptimized` chooses the shortest proven
  representation for single, disjoint, family, `≥`, `≥`+disjoint, min/max,
  Any/All, All-gear and restored picks, including unique min collapse,
  natural-filter removal, safe any-of union ranges, and compact
  two-placeholder bounds. The combined paste preserves name+range groups when
  they remain necessary. Compiler caches resolve representation selection
  independently of exclusions/keywords, and paste candidate sets/oracle probes
  are cached per pick shape.
- Combined optimizer: small pastes enumerate per-slot candidate combinations;
  large pastes keep the eight best prefixes. The result is never longer than
  the standard composed paste and is accepted only after the final-query
  oracle agrees with the standard query on every synthetic slot probe.
- Final-query oracle: `CrossSlotOracleTests` covers acceptance of the
  optimized query, rejection of a wrong tier representation, rejection of a
  dropped minimum, rejection of a missing cross-slot group, and mixed-class
  verdict parity. Probes cover every tier of each slot family at high rolls
  (and low rolls too for filtered scopes, including overlapping/worse tiers),
  plain items, and all-pick items; the loaded game’s syntax is used for both
  PoE2 and PoE1.
- Saved-pick migration: old default exact/up tier ranges restore to the
  current exact name/name-set/range form and are idempotent; old exact
  `Polished` rejects Burnished after migration, old up `Polished` becomes the
  exact better-name set, user custom ranges are preserved, and no-op/out-of-
  span bounds clear (natural name/family bounds leave state empty). The
  migration also covers All-gear/global picks (legacy exact range to exact
  name with range ids, legacy names gain range ids). It runs after
  workbench/snapshot loads, saved-pick loads and undo, shared-link restores,
  and import previews.
- Mixed same-family Any-of name/range picks collapse to one canonical
  representation in both raw `CompilePicks` and the optimizer (for example
  Fox-or-better names union Falcon-or-better range emits only the Fox name
  set). All-gear Movement Speed lower-tier picks stay bounded to their chosen
  tiers (`^(1\d|20).*v.+eed$` for the first three tiers). Impossible All-of
  choices remain disabled with a visible explanation; family rows expand and
  collapse in one click.
- Non-destructive restore/import: conflicting tier picks and impossible
  filters are preserved and reported instead of dropped or repaired silently.
  A restore banner explains the issue, keeps state for review, auto-saves the
  original snapshot, and offers an explicit backup action; the picker and
  saved-pick/import previews surface the same review warning. The compiler and
  paste composer fail closed instead of emitting a misleading query.
- Tier-range tables were regenerated with correct first-roll spans for
  multi-roll lines and compact union values (all contiguous unions for small
  families, suffix unions for large ones): 5,350 `RangeFragments` / 783
  `TierRangePlans` (PoE1) and 6,179 / 914 (PoE2). Precomputed compact range
  fragments are returned without a first-click runtime compaction proof, so
  first tier selection of flat added damage stays fast.
- Tests: 170 core + 666 web + 62 data-build; `build.sh`, PWA manifest/offline
  and update scenarios pass; `AnyOfUnionTests` lengths are 284/309/373 after
  keeping the leading global-range anchor; web-perf and tier matrix refreshed
  below.

## Performance

Harness: [`../tools/web-perf/run.mjs`](../tools/web-perf/run.mjs). Published
Release wwwroot, headless Chromium, cache disabled.

### 1920×1080

Three 5-run passes on the .NET 11 main build comparison (the production
`main` baseline is commit `7977a8f`); the table shows branch mean p50/p95
and the same-host `main` mean p50/p95.

| Action | p50 | p95 | main p50 | Budget |
|---|---:|---:|---:|---:|
| boot to interactive | 1613 ms | 1649 ms | 1605 ms | < 2500 ms |
| bulk add `++` | 44.8 ms | 48.0 ms | 40.6 ms | < 50 ms |
| mode: advanced | 89.7 ms | 93.0 ms | 89.5 ms | < 50 ms |
| builder open | 50.5 ms | 55.4 ms | 49.8 ms | < 50 ms |
| 10-slot paste update | 80.7 ms | 84.8 ms | 73.3 ms | < 50 ms |
| explain cold | 90.4 ms | 94.9 ms | 89.1 ms | < 500 ms |
| import parse 5 items | 44.0 ms | 53.6 ms | 40.8 ms | < 100 ms |
| advanced: gloves resistance up | 52.4 ms | 57.0 ms | 45.6 ms | — |
| advanced: pick helmet | 100.5 ms | 105.8 ms | 86.9 ms | — |
| advanced: pick gloves | 52.1 ms | 54.5 ms | 41.2 ms | — |

Advanced per-slot picks measured **40–101 ms** p50 (main baseline
**40–87 ms**); slot focus measured **~63 ms** both. Boot, mode advanced,
builder open, family pick, exclusion pick, slot focus, explain, and picker
expand/collapse matched the main baseline within run noise. The combined-paste
optimizer and its final-query `CrossSlotOracle` gate add **~7–14 ms** on
advanced picks and the 10-slot paste update (`pick helmet` 100.5 vs 86.9 ms,
10-slot paste update 80.7 vs 73.3 ms); bulk add and import parse add
3–4 ms. The shorter query and correctness proof are the tradeoff; all
actions stayed far below the 500 ms gate and no action added a >200 ms long
task. Long tasks across the three passes: **41–45 over 50 ms, 0 over 200 ms,
max 90 ms** (main baseline 39–43 over 50 ms, 0 over 200 ms, max 86 ms).
Timings vary with host load; compare actions within a run and verify no long
task passes the 200 ms gate.

The shipped `RangeFragments`/`TierRangePlans` tables were regenerated with
correct first-roll spans, complete union values for common families, and
compact minified JSON. The same table pass rebuilt the `MinCapable` precompute
for the new representation rules and merged Quality corpus (PoE2 1,634 global
and 25,645 class marks; PoE1 1,429 global and 12,443 class marks), replacing
the older subset whose stale marks could disagree with the live probe.
Precomputed compact range fragments are used directly without a first-click
runtime compaction proof;
non-suffix large-family unions fall back to the proven runtime planner.
The first ring pick reuses the full-family union table fragment, and the
8-slot advanced query shortens from 344 to 296 characters.

Tier matrix on the final branch build: **1,649** first/middle/last tier
actions with **0 errors**: exact p50 **17.0 ms** / p95 22.3 ms / max 174.5 ms;
`≥` p50 **20.1 ms** / p95 28.6 ms / max 115.4 ms. The matrix gate is 500 ms;
no action added a >200 ms long task.

Compile and combine results are cached by semantic key, one
`CompactionEngine` and `PasteComposer` are reused per session, global display
shapes come from catalog forms, the range proof uses unsorted proof lines, a
clean literal tail narrows the proof scan, and matched proof lines and safe
roll hits are cached across interval unions. The picker action refresh
suppresses the parent-driven duplicate render, and single-class anchor
validation uses a literal fast path.

### Narrow and low-end

```text
900×1200: boot 1625 ms · bulk add 41 ms · advanced picks 41–99 ms
          first ring pick 77 ms · explain 88 ms · import 41 ms
          max long task 92 ms

4× CPU:   boot 7.6 s · bulk add 222 ms · advanced picks 147–353 ms
          first ring pick 195 ms · explain 770 ms · import 177 ms
          max long task 782 ms
```

The 4× CPU sample is three runs on the current host and is informational;
rerun it on a quiet host before treating it as a regression signal.

## Accessibility

- Lighthouse accessibility on the initial page after the color pass: **100**.
- axe-core WCAG 2.1 A/AA: **0 violations** on the initial page and on the
  import string, saved picks, options, test items, import item, builder, and
  "what it matches" states.
- Focus enters the first control, Tab wraps inside the import-string,
  import-item, and builder dialogs, and Escape closes and restores the opener
  for those dialogs plus saved picks, options, and help.
- Include/exclude states use icon/text (`✓` / `⊘`, `picked` / `excluded`) in
  addition to color.
- Light-theme source tags meet 4.5:1 on raised/surface; dark secondary text
  meets 4.5:1. The unique rarity hex is unchanged and carries a dark edge
  shadow; the subline also spells out the rarity.
- Color-vision simulation (protanopia/deuteranopia/tritanopia) completed;
  source tags and state cues remain text/icon labeled.
- Compact layout reviewed at 390×844 and 768×1024: search/clear/Add all,
  dialogs, paper doll, and picks remain reachable without horizontal overflow.

## PoE2 class scope and per-class variants

- The 1.0 catalog is built from ExileData `1.0.0.5.3`: 27 playable classes and
  2,392 mods. Claw, Flail, One Hand Axe, and Two Hand Axe remain gated even
  though the raw export marks their bases released; Dagger, One Hand Sword,
  Two Hand Sword, and TrapTool are in game. 1.0.0.5.3 is a metadata-only
  export with all nine builder inputs byte-identical to 1.0.0.5.2, so the
  catalog, corpus, table, plans, and counts are unchanged apart from
  `dataVersion` and generation metadata. 1.0.0.5.2 (the 1.0.0c Hotfix 2
  export) changes six builder inputs, drops one covered augment target, and
  changes two desecrated sword Ready Stance mods from increased to reduced
  Movement Speed Penalty while Readied. The vendor corpus has 139,211 lines.
- Exact table: 822 global patterns, 27 classes, 3,313 class fragments, 0
  unresolved; 6,179 range fragments and 914 tier plans. The matrix proof covers
  4,705 scopes with 0 failures and `shortestProven: true`.
- **All gear** has a `Classes:` chip inside the mod search row, before the
  text field. Empty means every item class; `✓` includes and `⊘` excludes,
  using the same glyphs as the mod picker. Clicking a class cycles neutral →
  included → excluded → neutral; clearing the last mark removes the class
  block entirely.
- The chip summaries use picker language: `All`, `N picked`, `N excluded`,
  or `N picked, M excluded` when both lists have entries. The `Classes:`
  caption stays visible at mobile widths. Desktop/tablet widths show the
  full summary without ellipsis; only the narrow mobile container truncates.
  When an include set exists it is the scope; excluded marks outside it are
  shown inactive and do not spend query characters.
- The compiled class block is first: `": (…)"` for includes and `"!: (…)"`
  for an exclusion-only scope. The shortest exact class alternation is reused
  from the per-slot anchor optimizer.
- The class scope survives localStorage, saved picks, share links, and the
  snapshot validator. Old snapshots load with an empty scope.
- **Per slot** weapon/offhand start with no class on a fresh workbench and
  after Reset. The header button reads `Select class`; adding the first class
  makes it active immediately. Armour/accessory slots keep their fixed
  default class. A slot can hold several class variants, each with its own
  wanted/unwanted mods, match mode, and query group. The paper doll shows
  total picks and `N classes` text when more than one class is selected; it
  does not show the active class or an amber class badge.
- **Your picks** renders one section per selected class variant, labelled
  `Weapon · Crossbows`, `Weapon · Bows`, etc. Header click makes that variant
  the active picker scope; remove/min/clear actions edit that variant only.
- A single **Classes** menu button in the picker header shows the active class
  and the total class count. Its popover lists the chosen classes with pick
  counts and remove actions, plus the available classes to add. Selecting a
  chosen class switches to it and closes the popover; adding or removing a
  class keeps it open, and only `Done`, the backdrop, or selecting closes it.
  Removing the last class returns the slot to the empty `Select class` state.
  There is no chip strip, separate add select, or copy-picks action.
- The combined paste groups by class, so two weapon classes with different
  mod lists compile to one string with the appropriate class groups. The
  per-slot query cards and the “what it matches” drawer remain available.
- Variants round-trip through localStorage, saved picks, share links, and
  query-string reconstruction. Snapshot v8 stores the variant list and active
  index; v7 and older snapshots restore one variant per slot.
- Tests: 170 core + 666 web + 62 data-build. New coverage includes the
  class-scope compiler block, tri-state UI, inline placement, empty
  weapon/offhand start and round-trip, snapshot and validator round-trip,
  variant add/remove, per-variant Your-picks editing, multi-class paste
  reconstruction, the Home class menu, 1.0 shield/sword class metadata,
  legacy Shield snapshot/class-scope migration, the ExileData target-map
  audit, browser-support requirement drift, and Quality OR-filter coverage
  listed below.
- 1.0 known gaps: synthetic six-slot life builds now exceed 250 characters
  (the UI warns), and query import fails closed for a few new range forms that
  are not yet in the plain unfactored reverse table, including Thorns.

## Quality OR filter

- **Item properties → Also match Quality** is scoped to criteria: All gear
  edits the global criteria from the picker scope area; Per slot edits the
  focused slot variant and appears only after a slot/class is chosen. Flagging
  a slot enrolls it immediately even with no mods, and the two modes’ flags
  are independent. Flags persist per `SlotCriteria` in snapshot v9; older
  snapshots restore with Quality off, and older clients reject v9 rather than
  dropping the flags.
- **All gear** remains a global OR: every positive block (class-scope anchor,
  pick/all-of groups, positive external includes) gets `|lity:`; an
  excluded-only class scope uses its positive complement plus `|lity:`, and a
  quality-only query is `"lity:"` (7 characters).
- **Per slot** is class-scoped: the class anchor stays plain and `|lity:` is
  added only to that slot’s pick/all-of blocks; a quality-only slot emits its
  own `lity:` block (`: (others)|lity:` in a combined paste). Combined pastes
  qualify only marked slots and keep external terms ANDed. Exclusions stay
  `"!term"` blocks and still exclude quality items in both modes.
- The lab matcher treats `lity:` as matching `Quality:` lines only, not rarity,
  quantity, or mod text that mentions Quality. Quality lines parse into the
  item’s base lines and match through `TestItem.MatchLines`.
- `lity:` (5 characters, adding 6 per marked block) is verified against the
  modeled corpus as the shortest property-specific fragment; shorter forms
  such as `y:`, `ty:`, and `ity:` match `Quantity:`/`Rarity:`. Quality lines
  are in `UniversalLines`: PoE2 table/proof/status and tier plans were
  regenerated with strict foreign checks for multi-line patterns (4,705/4,705
  scopes proven, 0 failures, `shortestProven: true`; the regeneration also
  shortened the Focus `% more Spell Damage` fragment and replaced six
  multi-line fragments). PoE1 proof was re-verified against the current corpus
  and solver (1,917/1,917 scopes, 0 failures, `shortestProven: true` after
  status check), and its shipped table also avoids all Quality fragments.
- **Your picks** shows a removable `Quality (any)` row inside each marked
  scope with exact cost (for example `+6 chars × 1 block = +6`, or
  `7 chars (quality only)`), the visible note `Exclusions still apply to
  quality items.`, and a concise warning near/over 250 characters. The ruler
  includes a quality segment in simple any-of mode.
- Import/reconstruction recognizes `lity:` and the `Quality:` alias as a
  property toggle (not an unknown term or mod family), round-trips All gear
  global, per-slot single, and multi-class paste queries with independent slot
  flags, handles quality-only slots and excluded-only class scopes, and fails
  closed if Quality appears on only some of a scope’s blocks. Guide import
  reports a property branch and applies the All gear toggle. PoE1 runtime,
  lab matching, and reconstruction are covered by a dedicated test.
- Per-scope optimization and combined-paste optimization accept the Quality
  flag in their cache keys and candidates, and the `CrossSlotOracle` probes
  Quality lines for marked slots so a shorter candidate cannot drop an
  `|lity:` alternative. Optimized per-slot and combined queries round-trip
  through reconstruction with their slot flags intact.
- Tests: `QualityTests` in Core, Web, and Data.Build (counts below).

## PWA

- Manifest parses with no errors; Chrome reports no installability errors.
- Browser capability gate: the .NET 11 Blazor WebAssembly runtime requires
  final WebAssembly exception handling (`exnref` / `try_table`) and
  fixed-width SIMD — Chrome 137+, Edge 137+, Firefox 131+, Safari 18.4+
  (including iOS/iPadOS Safari 18.4+, since all iOS browsers use WebKit).
  `js/boot.js` probes baseline WebAssembly, SIMD, and final exception handling
  with the runtime's own minimal modules before loading
  `_framework/blazor.webassembly.js`. Unsupported browsers get a styled panel
  with the supported versions, update guidance, and a Reload button, and
  never request Blazor. Blazor script load failure, `Blazor.start()`
  rejection, `#blazor-error-ui`, and a 60s boot timeout show the same panel
  with startup troubleshooting. Other shell features (ES modules/import maps,
  `:has()`, container queries, `dvh`, service workers, `navigator.userActivation`,
  Clipboard API with fallback) are covered by that browser floor and need no
  extra capability gate. The runtime's only other non-Wasm precondition is a
  secure context for `crypto.subtle`, which HTTPS production and localhost
  provide. Disabling SIMD or .NET exception handling does not restore older
  browsers; a separate runtime build would be required.
- `BrowserSupportTests` in the existing `PoeRegex.Web.Tests` suite reads the
  shipped `dotnet.js` / `dotnet.runtime.js` and `web/browser-support.json`; it
  fails when a runtime upgrade changes WebAssembly options or browser API
  preconditions, when boot probes drift from the runtime probes, or when the
  fallback panel/docs stop matching the configured minimums.
- Service worker activates and controls the page after a reload.
- The cache is keyed by the build commit and contains the app shell,
  `_framework` assets, and the versioned `js/boot.js` gate.
- After one online load, a reload with the network offline boots the app and
  restores the workbench. A simulated unsupported engine (missing final EH)
  also gets the capability panel offline without requesting Blazor.
  `updates.js` skips update registration after a boot failure.
- A recovery worker activates and claims immediately when it finds a cached
  redirected `index.html` or a pre-gate shell whose `index.html` lacks
  `js/boot.js` (older shells requested Blazor unconditionally and could
  strand unsupported browsers). Normal updates keep the waiting-worker flow.
- A new build installs a waiting worker; it does not claim or reload open
  tabs. A non-blocking toast offers Update now/Later, and Options adds Check
  and an Ask/Automatic update setting. Update now skips waiting, reloads once,
  and the new worker deletes the previous cache on activation.
- Shell responses are cached without a redirect flag. Cloudflare returns a
  308 for `/index.html`; the worker rebuilds that response before caching or
  returning it, so navigation never fails with “a redirected response was
  used for a request whose redirect mode is not follow”. A recovery worker
  that finds an old redirected index cache activates and claims existing
  clients so broken tabs recover on the next navigation.
- Current-build tabs check on focus, pageshow, visibility, online, a 30s
  cooldown, and a 5-minute visible timer. A BroadcastChannel shares update
  state across tabs: one tab’s check shows the toast in the others. Applying
  in one tab reloads only that tab; other tabs keep their old build and show
  a reload prompt. Dismiss/idle/share-suspension remain per tab.
- The Options update row keeps the label **Check for updates** until a worker
  is confirmed pending, then shows **An update is ready**. One fixed-width
  button shows **Check**, **Checking…**, **Up to date**, **Retry**, or
  **Update**; **Up to date** and **Retry** hold for at least 5 seconds. A
  background check never shows **Checking…**, and a background update changes
  the button to **Update** immediately. The orange Options dot sits after the
  label in the full header and is capped to a small overlap on the icon-only
  header.
- Automatic mode waits for 60s idle, refuses to reload while a dialog or text
  field is active, and shows a 5s cancelable countdown. Manual mode never
  reloads without user action.
- A shared link pauses auto-update. The `#r=` hash stays until the shared
  state is restored and persisted; an update reload retries the link, and a
  retry of the same snapshot is a no-op. After the handoff, automatic mode may
  update; the shared picks survive the reload.
- Navigation serves the active shell from cache until the waiting worker is
  accepted. Non-fingerprinted CSS/JS (including `app.css`, `web.styles.css`,
  and `js/*`) are build-versioned in `index.html` and the precache manifest,
  so an old worker/cache cannot pair new HTML with old styles. The browser
  registers with `updateViaCache: "none"` and a build-versioned `/sw.js`.
  Registration is skipped on `localhost`/`127.0.0.1`.
- `build.sh` generates `precache-manifest.json` with those versioned URLs,
  substitutes the commit into the registration, and leaves `_framework/*`
  fingerprinted/immutable. `_headers` remains best-effort: Cloudflare can
  override `no-cache` for CSS/JS, which is why the build-versioned URLs are
  the rollout mechanism.
- Icon fallbacks: `favicon.ico`, SVG favicon, 180×180 Apple touch icon, and
  manifest 192/512/maskable icons. Firefox desktop has no PWA install UI; it
  uses the normal site icon. Firefox Android uses the manifest icons for
  “Add to home screen.”

Check the capability gate and startup fallback with
[`tools/browser-support-check/run.mjs`](../tools/browser-support-check/run.mjs).
It covers supported boot plus missing final EH, missing SIMD, unavailable
WebAssembly, script load failure, runtime startup failure, and boot timeout in
fresh profiles:

```sh
node tools/browser-support-check/run.mjs --root out/web/wwwroot
```

Check the offline shell with [`tools/pwa-check/run.mjs`](../tools/pwa-check/run.mjs):

```sh
node tools/pwa-check/run.mjs --root /tmp/webpwa/wwwroot
```

It also asserts the cache contains `/js/boot.js` and the offline unsupported
browser fallback renders without requesting Blazor.

Check the update lifecycle with
[`tools/pwa-update-check/run.mjs`](../tools/pwa-update-check/run.mjs). It
serves the published build as A, simulates B by changing `build-info.json`,
`sw.js`, `precache-manifest.json`, and `index.html`, and runs manual,
automatic-idle, shared-link, focus/pageshow, BroadcastChannel, two-tab,
redirected-`/index.html`, and pre-gate shell recovery scenarios in fresh
browser profiles. It also checks
the label and button text, the 5-second **Up to date** hold, the
build-versioned CSS/JS URLs, the post-update reset, clean (non-redirected)
shell cache entries, and that the update toast still has its fixed-position
CSS after switching builds:

```sh
node tools/pwa-update-check/run.mjs --root out/web/wwwroot
```

## Out of scope

The exact-table proof is complete for the modeled corpus plus the captured
safety fixtures. Desecrated item affixes, implicit-only base families,
corrupted enchantments, all runes (including special/transformative and
Legacy), Soul Cores, Idols, Abyssal Eyes, and bonded effects are modeled; PoE1
`crafted` leftovers are excluded, and PoE2's actual crafted jewel mods are not
modeled. Unmodeled unique/rare names, unique-only text, flavour, jewel text,
and some socketable/base text can still make an item highlight. This is accepted and
out of scope; therefore there are **no manual in-game acceptance checks**.

## Accepted limitations

- Hybrid affixes that share a stat line can match either affix. Range pinning
  is implemented for single-line numeric tiers and family picks through one
  combined family+range fragment; multi-line hybrid range pinning remains
  parked.
- Two slots of the same class fall back from all-of to any-of with a visible
  warning.
- Implicit-only base families are class-level and their import lines stay
  quiet; approximate shorthand matches stay flagged.
- Corrupted enchantments are picker/builder-only on import: game copy uses
  implicit headers, so those lines stay quiet. The builder allows at most two;
  five raw records without a positive reference are excluded.
- Normal-gear crafted mods are not modeled: the export's `crafted` prefix/
  suffix records are PoE1 legacy, and actual PoE2 crafted mods are jewel-only.
- Ambiguous import lines surface as candidates rather than a guaranteed
  resolution.
- Minimum values compile as near-whole-line text and remain expensive.
- Publish is the unoptimized interpreter build (about 25 MB).

## Reproduce

```sh
dotnet publish web/web.csproj -c Release -o /tmp/webperf \
  -p:BlazorEnableCompression=false

node tools/web-perf/run.mjs --root /tmp/webperf/wwwroot --runs 3 \
  --width 1920 --height 1080 --out /tmp/perf-1920.json

node tools/web-perf/run.mjs --root /tmp/webperf/wwwroot --runs 3 \
  --width 900 --height 1200 --out /tmp/perf-900.json

node tools/web-perf/run.mjs --root /tmp/webperf/wwwroot --runs 1 \
  --width 1920 --height 1080 --throttle 4 --out /tmp/perf-4x.json
```
