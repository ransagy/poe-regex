# Workplan

_Last updated: 2026-12-30._

Current planned and parked work. Behavior is documented in
[`DESIGN.md`](DESIGN.md), [`EXACT-TABLE.md`](EXACT-TABLE.md), and
[`../web/README.md`](../web/README.md); acceptance is in
[`ACCEPTANCE.md`](ACCEPTANCE.md).

## Current

- Production: <https://renlys.tools>. The live commit is in
  `/build-info.json`. The Pages project is the internal `renlys-recipes`
  project.
- PoE2 1.0 data refresh: the catalog ships from ExileData `1.0.0.5.3`; RePoE
  publishes `1.0.0.5.2` and a source switch would be separate. The 1.0 catalog
  has 27 playable classes and 2,392 mods; the vendor corpus has 139,211 lines.
  The exact table has 822 global patterns, 27 classes, and 3,313 class
  fragments with 0 unresolved; the proof covers 4,705/4,705 scopes with 0
  failures and `shortestProven: true`. 1.0.0.5.3 is a metadata-only export:
  all nine builder inputs match 1.0.0.5.2 byte-for-byte, so the catalog,
  corpus, table, plans, and counts are unchanged apart from `dataVersion` and
  generation metadata. 1.0.0.5.2 changes six builder inputs
  (`base_items`, `mods`, `mods_by_base`, `stat_descriptions`,
  `stat_value_handlers`, `stats_by_file`), drops one augment target now covered
  by the desecrated family, and changes two desecrated sword Ready Stance mods
  from increased to reduced Movement Speed Penalty while Readied. Four classes
  graduate (Dagger, One Hand Sword, Two Hand Sword, TrapTool); axes, flails,
  and claws stay gated. The class changes, source commands, and refresh
  checklist are in [`POE2-1.0-DATA-PREP.md`](POE2-1.0-DATA-PREP.md).
- App: Blazor WebAssembly workbench with saved picks, import, and test items.
  PoE2 remains the default; the PoE1 normal-equipment MVP is shipping with the
  current release and is scoped in [`POE1-SCOPE.md`](POE1-SCOPE.md).
- Engine: exact PoE2 table/proof status is tracked in
  [`CANDIDATE-STATUS-poe2.json`](CANDIDATE-STATUS-poe2.json); PoE1 in
  [`CANDIDATE-STATUS-poe1.json`](CANDIDATE-STATUS-poe1.json).
- Catalog: explicit prefixes/suffixes, Abyss desecrated item affixes, base
  implicits, and corrupted enchantments. Implicits render in a dedicated
  **Implicits** section above the normal Prefixes/Suffixes columns with a
  muted-blue `<Implicit>` tag; only implicit-only patterns are included, so a
  line already covered by a normal prefix/suffix is not duplicated. Implicit
  scope is class-level. Corrupted enchantments render in a dedicated
  **Corrupted** section below Implicits with a muted-red `<Corrupted>` tag;
  only class scopes not already covered by a normal/desecrated/implicit family
  are included. The builder allows at most two. The PoE2 export also carries
  legacy PoE1 `crafted` prefix/suffix records (Navali/Helena master crafts);
  they are excluded because they have no positive PoE2 base mapping. PoE2's
  actual crafted mods are jewel-only (`CraftedJewel*`, domain `misc`) and
  remain parked with jewel support. All runes (including
  special/transformative and Legacy), Soul Cores, Idols, Abyssal Eyes, and
  bonded effects use the same unique-only policy as implicits/corrupted: a
  family is kept only where at least one effect pattern is new, leaving 613
  target rows across 497 families after all target mapping. They render in a
  dedicated **Augments** section with Rune / Soul Core / Idol / Abyssal Eye
  source tags; the export's target filters eligible classes but is not shown
  in the tag in either view. Bonded effects carry a separate
  Bonded tag. The export's target category controls which item classes can carry each
  effect. In the All-gear union, a family is omitted when one non-augment
  family covers every one of its effect patterns; per-slot views keep it where
  it is the only source. Congealed Mist, jewels, and a socket/import/builder
  model remain parked.
- Picker: selection is claim-covered by the compiled positive query. A mod/tier
  row with the same query as the active selection stays visible as `covered`;
  its `⇄` button switches the selection instead of adding a second chip. An
  always-visible color-coded glyph legend under the scope line (`+` Add,
  `✓` Selected, `⇄` Switch, `−` Exclude, `⊘` Excluded, `≥` Better, `covered`
  by an existing pick) keeps the key fixed while typing; the always-present
  scope line shows `Common picks`, `All N mods`, or `N matches`, and the `(?)`
  there explains multi-effect searches, covered rows, duplicate merging, and
  exclusions. Includes and exclusions are mutually exclusive per search;
  duplicate exclusion fragments collapse in the compiler.
- Tier representation and optimizer: a canonical `StatConstraint`/planner
  normalizes exact tiers, “or better”, family picks, and min/max into one
  lossless interval set. An exact tier uses its affix name when its roll span
  overlaps another tier; otherwise it keeps the shorter exact range or name.
  An “or better” pick uses the exact set of its own and better affix names
  when a range would also match a worse tier; otherwise it keeps the shorter
  range/name form. The same rule covers All-gear union picks, with compact
  bounded global ranges derived from the proven global family fragment
  (for example `^(15|[23][05]).*v.+eed$`), keeping the leading anchor so the
  value must start the line. A single-value family (`+1 Skills`)
  keeps the shorter
  affix-name form. Multi-placeholder bounds such as `Adds # to # Physical
  Damage` use proven class/global tails (`Adds \d\d.*p` on Gloves,
  `Adds [2-6]\d.*p.*e$` on One Hand Sword, `Adds \d\d.*si.*ks` All gear)
  instead of the full mod text; proof rejects any tail that broadens the
  scope. Four exact tiers, Stallion’s or better, and the same tier
  set compile equivalently and independent of pick order; first-tier “or
  better” equals the family pick. A range pick row shows the explicit range
  (for example `20–35% increased Movement Speed`); a legacy name-up row shows
  the compact equivalent range (`= 20–35% increased Movement Speed`). The
  range is proven against the catalog: every matched line must be an allowed
  pattern and its first roll must sit inside the requested intervals. Min/max
  boxes appear when the pick covers more than one numeric value; a single
  fixed value (one fixed tier or `+1 Skills`) hides both. Requested bounds
  normalize to the pick's natural span: no-op/natural bounds render empty and
  out-of-span bounds clear from state/input/label. Adding a filter to an exact
  name pick keeps the name and attaches its range ids (including All gear);
  clearing the filter returns to the name. A family pick keeps its family
  identity and attaches the filter; picker tier marks/counts are filter-aware.
  All-of is legal only when same-family picks have a non-empty tier/value
  intersection (for example Gloves `Polished` + `Burnished` is illegal); the
  picker and All-of switch block incompatible adds/switches and value edits,
  compound tier/family/up edits roll back atomically instead of dropping
  picks, restore/import preserves conflicts with a visible warning and backup
  path, and the compiler/paste fail closed with no query. A name pick with a min/max compiles as name plus range for a
  single pick or All-of; the optimizer collapses a uniquely clamped span to
  numeric-only range. A multi-pick Any-of cannot express name AND range: a
  unique clamped range canonicalizes the stored pick to the range term, while
  a non-unique compound pick hides the controls, shows the inline warning,
  and is rejected (preserved with a restore warning instead of dropped). A
  legacy exact ranged name pick without range
  metadata gains those ids on the first filter; imported exact/up name picks
  also carry range metadata while staying name picks, and a blocked/no-op
  value resets the input to the effective state. Integer stats use whole numbers,
  decimal stats keep the game's
  displayed precision (including extra digits such as 2.03 in a 1.5–2.5
  stat), and a range stays in the same quoted fragment as the family text.
  `CompilePicksOptimized` selects the shortest proven representation for
  every picker shape (including min collapse, safe any-of union ranges,
  All-gear/global compact bounded ranges, and restored picks). Compiler
  representation caches resolve shortest picks independently of
  exclusions/keywords, and paste candidate sets and oracle probes are cached
  per pick shape;
  `Combine(... optimize: true)` searches the top per-scope
  candidates across slots and accepts only a final query the
  `CrossSlotOracle` proves equivalent to the standard query on per-slot
  catalog probes. Saved default exact/up tier ranges migrate to the current
  form on restore; user min/max and custom ranges are preserved. Cross-slot
  tier ranges group by covered intervals and min/max, including exact+up
  unions when the extra span does not exist for the narrower class; otherwise
  the groups stay separate. Factoring never splits character classes/groups.
  PoE2 exclusions use `"!term"` like PoE1.
- Common picks: the pre-typing shortlist is data-driven from
  `data/common-picks.json`. `classes` is a runtime scope, so Helmet minion
  levels and Gloves attack-only added damage stay out of All gear while the
  normal weapon-local physical/fire/cold/lightning variants remain global.
  `common-picks --check` validates the entries and the generated contributor
  table, and runs in CI.
- Tier-table and review hardening: precomputed range tables are regenerated
  with correct first-roll spans for multi-roll lines and complete proven union
  values (`RangeFragments` 5,350 PoE1 / 6,179 PoE2; `TierRangePlans` 783 / 914;
  large-family non-suffix unions fall back to the proven runtime planner),
  and the `MinCapable` precompute is regenerated for the new representation
  rules (including Quality corpus lines), so browser and live probes agree.
  Precomputed fragments are used without paying a first-click runtime
  compaction proof. Mixed same-family Any-of name/range picks collapse to one
  canonical representation in raw and optimized compiles; All-gear lower
  Movement Speed tiers keep their bounded query; family toggles expand or
  collapse in one click; impossible All-of stays visibly refused; and restore /
  import conflicts are preserved with warnings and a backup path.
- Tests: the full Release suite and CI are the release gate (170 core +
  666 web + 62 data-build).
- Deployment: Cloudflare Pages with branded previews, a Pages-host guard, and
  daily deployment cleanup. Production deploys are manual via
  `deploy-production`; previews remain automatic.
- PWA: installable offline shell with a build-versioned service-worker
  registration. A new worker waits instead of taking over; a non-blocking
  toast offers Update now/Later, Options has a single Check/Update button and
  an Ask/Automatic setting, the row says **An update is ready** when a worker
  is pending, automatic mode waits for 60s idle and a 5s countdown, and a
  shared link finishes applying before an update may reload. Installability,
  offline reload, cache replacement, manual update, automatic update, and
  shared-link update pass locally.
- Import: advanced item lines are range-first; rounded display rolls,
  reversed ranges, and decimal patterns map exactly. Fuzzy fallback remains
  only for unmatched wording, and genuine ambiguity keeps a deterministic
  candidate rank. Multi-line stat descriptions still map line by line.
- Accessibility: light-theme source tags and dark secondary text meet 4.5:1;
  game rarity colors are unchanged and the unique name keeps its exact hex
  with a dark edge. Compact layout reviewed at 390×844 and 768×1024;
  color-vision simulation passed with text/icon labels preserved.
- Data sync: `data/repoe.manifest.json` maps the public RePoE and PoB exports;
  `data-audit --check` fails on new/unmapped files. `fetch` is manifest-driven
  and writes `data/repoe.snapshot.json`; the manual **data-audit** workflow
  checks the published inventory weekly.
- Perf: a manual `web-perf` workflow builds the app, runs the 1920×1080
  harness, publishes the JSON/log artifact, and writes a step summary. It is
  observational; the local release-prep run remains the blocking gate.

## Open work index

This is the canonical list. Design details live in the linked docs; this table
is the status source of truth.

| ID | Item | Status | Notes |
|---|---|---|---|
| STR-1 | Any-of union for over-budget pastes | Done | Merge compatible slot groups with a per-class proof; 253→183 and 325→186 on the PoE2 fixtures, 261→211 on the real PoE1 state |
| STR-2 | Shared-safe fragment selection | Parked | Current multi-class criteria use the global fragment; revisit shorter class-intersection forms |
| STR-3 | Share payload compaction | Deferred | Token is 828 chars for a typical 10-slot state; not a current constraint |
| STR-4 | Safe cross-term regex factoring | Done | Token-aware prefix and value-suffix factoring; 31–45 Cold/Fire/Lightning resistance 85→45; representative four-family added-damage exact query 96→83. Name fragments stay unfactored for round-trip |
| STR-5 | Category threshold picks | Parked | Broad hand forms such as `[3-9]\d.*resi` or `.*att` intentionally match more than exact picks; needs an explicit category/threshold pick |
| STR-6 | Tier representation and combined query optimizer | Done | Exact name/name-set picks for overlapping tiers; per-scope shortest query; cross-slot beam; final-query oracle; saved-pick migration |
| DATA-1 | PoE2 jewels and socket/import/builder model | Parked | Normal/desecrated/crafted jewels; separate item slot/class |
| DATA-2 | PoE2 Congealed Mist | Parked | After jewel/item-class work |
| DATA-3 | PoE1 gems | MVP+1 | Copied gem text needs its own corpus/target-model review |
| DATA-4 | PoE1 flasks/jewels/influenced/crafts/veils | Later phases | See `POE1-SCOPE.md` |
| PERF-1 | Runtime proof for arbitrary min/max and cross-slot intervals | Parked | Only if observed; release smoke currently clean |
| UX-1 | Reset workbench scope | Parked | Decide whether UI-local filters/panels reset too |
| UX-2 | Smoother PWA update flow | Done | Waiting worker, update toast/Options check, Ask/Automatic idle, shared-link pause; covered by `tools/pwa-update-check/run.mjs` |
| DIST-1 | Browser AOT / smaller publish | Parked | Current interpreter publish is ~25 MB |
| DIST-2 | Compact/server share links | Parked | Current `#r=` snapshots work |
| DIST-3 | Accounts / OIDC | Parked | Requires a backend |
| OPS-1 | Pages middleware vs Cloudflare Access | Parked | Access login/audit versus current simple middleware |
| OPS-2 | Retire legacy storage keys | Deferred | Keep until a deliberate deprecation window |
| OPS-3 | Build-version non-fingerprinted shell assets | Done | Cloudflare can override `_headers` for CSS/JS; `?v=<commit>` on CSS/JS in index and precache fixes stale-cache transitions |
| COMPAT-1 | Older clients and range-aware links | Documented | v7 snapshots reject safely; v6 range links can broaden until re-shared |

## Next

### String budget

- **STR-1 (done).** Over-budget multi-slot pastes may union compatible
  any-of slot groups. A merged group is accepted only when every target
  class's valid catalog span set is unchanged. Under-budget queries keep their
  existing exact, round-trippable form. PoE2 fixtures cover the given 253-char
  Boots/Gloves state and the 325-char variant with the same four damage
  families on the ring. The real PoE1 10-slot state now compiles in 211/250
  (was 261), and its Boots MatchAll movement + life variant in 234/250.
  Full-family picks become one family requirement, so classes with different
  legal tier counts (PoE1 Gloves cold 1–6, Ring cold 1–9) share one family
  fragment without enumerating every tier. A narrowed Ring cold tier stays
  exact while the other groups shorten: 240/250.
- **STR-2 (parked).** Once the grouping pass settles, revisit shorter
  shared-safe fragment selection for criteria that span classes. Current
  behavior uses the global fragment by design.
- **STR-4 (done).** Prefix and value-suffix forms factor at safe token
  boundaries, including group/range prefixes. The 31–45 Cold/Fire/Lightning
  resistance state compiles in 45/250 (was 85) with the same range and
  families. A representative four-family added-damage exact selection drops
  96→83; the suffix pass cannot beat the prefix form because the enclosing
  parentheses cost more than the repeated `ks` saves. Leading anchors are
  preserved, so already-factored `^\d.+...` pairs do not regress. Tier range
  plans cover every tier span and store compact proven union values, so common
  “or better” picks compose without a runtime proof; the first scoped 31–45%
  resistance pick is ~58 ms instead of ~1.5 s. Runtime range branches
  reconstruct from matched catalog lines, so both factored and pre-factoring
  range strings import to the same range picks. The remaining
  difference to the hand-written `.*att` snippet is a broader category
  filter. Suffix factoring is limited to fragments containing digits so
  affix-name lists stay round-trippable.
- **STR-5 (parked).** The broad `[3-9]\d.*resi` and `.*att` forms trade exact
  pick semantics for length. If users want them, add an explicit category
  threshold pick with its own match-set proof instead of silently widening
  normal picks.

### Tier representation and combined optimization

- **STR-6 (done).** Overlapping exact tiers use their affix name and
  overlapping “or better” tiers use the exact name set; non-overlapping tiers
  keep the shorter range/name. Bounds normalize to the pick's natural span
  (including on restore), family picks keep family identity with an attached
  filter and filter-aware tier marks, exact/up name picks stay exact while
  carrying range metadata, and All-of rejects same-family picks with no
  tier/value intersection fail-closed; compound picker edits roll back rather
  than drop picks or clear All-of mode. Name+min works for a single pick or
  All-of; in a multi-pick Any-of a unique clamped range canonicalizes to the
  range term, while a non-unique compound pick is hidden/rejected.
  `CompilePicksOptimized` selects the shortest valid per-scope query and
  caches representation selection independently of exclusions/keywords.
  `Combine(... optimize: true)`
  searches the top per-scope candidates across slots (exact enumeration for
  small pastes, an eight-prefix beam for large ones). `CrossSlotOracle`
  compares the final candidate against the standard composed query on
  synthetic per-slot catalog items (every tier, plain and all-pick probes)
  and rejects a mismatch before falling back. Saved default exact/up tier
  ranges migrate to the current form on restore, preserving user min/max and
  custom ranges. Evidence is in [`ACCEPTANCE.md`](ACCEPTANCE.md).

### Remaining mod-type scope

P2 coverage is complete and live in production: all target strings are mapped,
and all runes (including special/transformative and Legacy), Soul Cores, Idols,
Abyssal Eyes, and bonded effects are in the catalog. Remaining: jewels
(data/simple mode, then advanced UX), Congealed Mist, and the
socket/import/builder model. The coverage table below is the reference.

### PoE1 introduction

Scoped in [`POE1-SCOPE.md`](POE1-SCOPE.md) and shipping with the current
release. PoE1 is a separate game profile, not a retrofit of the PoE2 catalog.

- Catalog: 23 equipment classes, 1,611 mods (1,200 normal, 178 implicit,
  233 corrupted).
- Exact table: 1,584 scopes, 0 unresolved; every entry verified strict over
  the generated PoE1 foreign-line corpus.
- Data: `data/repoe.manifest.json` classifies all 90 root-export entries;
  `data/poe1.snapshot.json` pins the seven used inputs. The current 3.30.0.6
  snapshot uses the root RePoE export; see
  [`POE1-DATA-SOURCES.md`](POE1-DATA-SOURCES.md).
  `poe1-build`, `poe1-matrix`, and `poe1-status` regenerate catalog, table,
  proof, and status.
- Web: game switch, lazy PoE1 data load/warm, per-game workbench and saved
  picks, share-link game id, and legacy PoE2 storage fallback.
- Import: normal/magic/rare equipment, fractured headers, corruption
  implicits, annotations, and `— Unscalable Value`; influenced, eldritch,
  crafted, and veiled sources are rejected with clear messages.
- Syntax: exclusions are `"!term"`; the per-game `QuerySyntax` profile
  is used by compile, paste, explain, import/reconstruction, and matching.
- Gems are MVP+1: copied gem text includes explanatory lines that can skew
  fragment selection. Flasks, jewels, influenced mods, crafts, and league
  mechanics remain phased afterward.
- PoE2 remains the default; PoE1 data loads lazily so the current app and PWA
  stay within size budgets.

## Recently completed

- Quality OR filter: **Item properties → Also match Quality** is per
  criteria. All gear keeps the global OR (`|lity:` on every positive block,
  quality-only `"lity:"`, excluded-only class-scope complement); Per slot is
  class-scoped, attaches to the focused slot variant, enrolls it immediately,
  and never softens the class anchor or other slots. Flags do not carry
  between modes, persist per `SlotCriteria` in snapshot v9, and round-trip
  through query/guide import with partial-quality rejection. **Your picks**
  shows each scope's removable cost row, exclusion note, and near/over-limit
  warning. Quality lines are modeled in the exact-table corpus/proof for both
  games (PoE2 4,705/4,705 proven after table/proof/status regeneration; PoE1
  proof re-verified 1,917/1,917 with its table avoiding Quality hits).
- Browser support gate: .NET 11 needs final WebAssembly exception handling
  (`exnref` / `try_table`) and fixed-width SIMD, raising the floor to
  Chrome 137+, Edge 137+, Firefox 131+, Safari 18.4+. `js/boot.js` probes
  those features before loading Blazor and shows a supported-browser/update
  panel instead of a stuck loader; script load failures, runtime startup
  errors, and a 60s boot timeout use the same fallback. The shell precaches
  the gate, skips update registration after boot failure, and `sw.js` migrates
  pre-gate cached shells with one immediate activating worker. Covered by
  `tools/browser-support-check/run.mjs` and the offline unsupported-browser
  case in `tools/pwa-check/run.mjs`; `BrowserSupportTests` in the existing web
  suite guards runtime probe/API precondition drift and keeps
  `web/browser-support.json`, the boot gate, fallback panel, and docs in sync.
- Cross-term prefix/suffix factoring (STR-4): structured regex prefixes and
  value-bearing suffixes now factor at token boundaries. The 31–45 resistance
  state drops from 85 to 45 characters without changing its range or
  families; the representative added-damage exact query drops from 96 to 83.
  The suffix form does not beat the prefix form there because the enclosing
  parentheses cost more than the repeated `ks`. The broad category forms are
  parked as STR-5.
- Shell asset versioning (OPS-3): Cloudflare serves CSS/JS with a four-hour
  cache despite `_headers`; an old worker could pair new HTML with old CSS and
  leave the update toast unstyled. Non-fingerprinted CSS/JS now carry
  `?v=<commit>` in `index.html` and the precache manifest, and the update
  harness asserts the versioned URLs and the styled toast after switching
  builds.
- PWA update flow (UX-2): the new service worker waits instead of claiming or
  reloading open tabs. A non-blocking toast and a single Options Check/Update
  button offer Update now/Later or Check; the row says **An update is ready**
  once a worker is pending, and **Up to date**/**Retry** hold for 5 seconds.
  Automatic waits for 60s idle with a cancelable countdown. Share links suspend
  auto-update until the handoff is persisted and the hash is cleared. `sw.js`
  keeps cache-first navigation for the active shell, and
  `tools/pwa-update-check/run.mjs` covers manual, automatic, and shared-link
  updates plus the label/button state.
- Release docs gate (#96): the pre-merge checklist now requires WORKPLAN,
  ACCEPTANCE, and DESIGN/scope docs to move in the same PR as the change.
- PoE1 budget parity (#95): full-family pick markers and the full-family union
  path bring the real PoE1 10-slot state to 211/250, the MatchAll Boots variant
  to 234/250, and the narrowed Ring case to 240/250 without widening the Ring.
- STR-1 (#94): over-budget any-of groups merge with a per-class proof; PoE2
  253→183 and 325→186.
- PoE1 3.30.0.6 refresh: RePoE's `mods.min.json` changed upstream, but the
  normal-equipment catalog is unchanged (1,611 mods, 0 added/removed/changed),
  so the 1,584-scope table and its 1,917-scope proof are unchanged. The
  snapshot, catalog/table `dataVersion`, and the regenerated proof/status
  metadata are the only shipped data changes.
- Both-game data refresh: PoE1 moved back to the root RePoE export at
  3.30.0.4; PoE2 refreshed to the 2026-11-25 snapshot. Catalogs, corpora,
  exact tables, proofs, status, and the lazy PoE1 web payload were regenerated
  together. The release adds PoE1 tier-range plans, drops retired saved-pick
  ids with a notice, versions the range-aware snapshot schema to v7, and adds
  a compatibility gate to [`RELEASE-PREP.md`](RELEASE-PREP.md).
- P2 deployment: all augment target strings mapped; all runes, Soul Cores,
  Idols, Abyssal Eyes, and bonded effects added with cross-source dedup; the
  exact table regenerated with a stability pass. Production serves the merged
  P2 build.
- UI follow-ups: the Options popover sits above the compact result block,
  narrow family rows get a readable two-line layout, and augment targets are
  hidden from source tags while remaining in the data for filtering.
- RePoE audit refresh: the upstream PoB PoE2 tree gained PoE1-only files and
  dropped minified duplicates; the manifest now classifies the new entries and
  the audit passes again.
- Earlier UI follow-up PR: picked/excluded rows stay visible under search, common-only,
  and scope filters; the compact layout pins the search header/query/ruler while
  the tools scroll; Reset workbench is a visible danger button; and
  `common-picks --table` generates the contributor table with a CI drift gate.
- PR #76: RePoE manifest/audit/snapshot,
  basic rune augments, fail-closed exact solver timeout, claim-covered picker,
  data-driven common picks, and common-picks CI validation.
- Picker row metadata, touch hover/focus cleanup, and the common-picks
  contributor flow documented.

## Parked

### UI follow-ups

- **Reset workbench scope.** `#workbench-reset` clears persisted work and
  `State` (mode, slots, picks, test items) but not UI-local state such as the
  ModPicker search filter, show-all/expanded families, or open panels. Decide
  whether Reset should clear those too or be renamed/scoped.

### Distribution and platform

- Browser AOT / smaller publish size (currently the unoptimized interpreter
  build, about 25 MB).
- Short-link / URL-share store. Current `#r=` snapshot links work; a compact
  or server-backed share layer is deferred.
- Accounts / OIDC. Design-only; would add a backend and the largest operational
  surface.

### Catalog coverage

Coverage order is driven by how much of the normal-equipment model each type
needs. The shared work for any catalog addition is the same: provenance check,
class mapping, source/kind handling, import behavior,
catalog/matrix/table/proof rebuild, stability pass, fragment report, and tests.

| Type | Raw surface | New patterns vs catalog | Effort | Impact | Status |
|---|---:|---:|---|---|---|
| PoE1 crafted leftovers | 9 | 0 for PoE2 | — | — | Excluded |
| Base implicits | 168 ids / 348 base entries | 85 (94 mods) | Medium | High | Done |
| Corrupted mods | 108 records / 103 mapped | 43 (44 mods) | Medium | Medium | Done |
| Jewels | 320 normal + 44 desecrated + 13 crafted | ~196 + 34 | High | High for jewel users | Parked |
| Augments / Idols | 313 released bases | 613 target rows / 497 families | Medium | High for socketed items | All runes, Soul Cores, Idols, Abyssal Eyes, bonded done; jewels/sockets parked |

- **PoE1 crafted leftovers** are not PoE2 coverage. The nine `crafted`
  prefix/suffix records in the PoE2 export are verbatim PoE1 Navali/Helena
  master crafts (`Prefixes Cannot Be Changed`, `of Blurring`, etc.); they have
  no positive PoE2 base mapping and are excluded. A new category must have a
  positive PoE2 reference (current base mapping, positive spawn tags, or an
  implicit/base link), not just a domain label. PoE2's actual crafted mods are
  the jewel-only `CraftedJewel*` records in domain `misc`, which belong to the
  parked jewel work.
- **Base implicits** are now modeled at class level: 94 catalog mods across 85
  implicit-only patterns and 13 classes. All 168 implicit ids are PoE2-specific
  by exact-id check. Coverage is per class: a line already covered by a normal
  prefix/suffix on one class can still ship on another class where it is
  missing. Import keeps implicit lines quiet. The limitation remains that a
  class family does not prove a specific base type; full base-type fidelity
  needs a base selector and is parked with that work.
- **Corrupted mods** are modeled as a separate non-affix kind: 44 catalog mods
  across 43 patterns and 17 classes. All 108 raw ids are PoE2-specific by
  exact-id check; 103 map through `mods_by_base` and 5 have no positive
  base/spawn reference and are excluded. The builder allows at most two.
  Game copy presents corruption enchantments as implicit modifiers, so import
  keeps those lines quiet; an explicit `{ Corrupted Modifier }` header maps.
  Full base-type import mapping is parked with the base selector.
- **Jewels** need a separate item class/slot and `misc` domain mapping. Normal
  jewel mods, desecrated jewel mods, and the actual PoE2 crafted jewel mods
  are all outside the current normal-equipment scope. Parked until the
  item-class/slot work is justified.
- **Augments / Soul Cores** are sourced from RePoE `augments.json`, which maps
  each base to its target category and rendered effect lines. This pass covers
  all runes (including special/transformative and Legacy), 52 Soul Cores, 35
  Idols, and 4 Abyssal Eyes. All 29 target strings are mapped, including
  `All Equipment`, `Weapon`, shields/foci, specific slots, and compound
  targets. After target mapping and duplicate removal, 613 target rows across
  497 families remain. Bonded effects are a separate `bonded` source and are
  searchable when the copied item contains `Bonded: … (rune)`; they are
  Shaman-only in game. Source tags distinguish Rune, Soul Core, Idol, Abyssal
  Eye, and Bonded. Jewels, Congealed Mist, and the socket-count model remain
  parked. The RePoE inventory and PoB export classification are documented in
  [`REPOE-DATA.md`](REPOE-DATA.md).
- **Unique-item mods** are out of normal-rarity scope. **Essence/veiled**
  records are placeholders with no usable rendered text in the current export.

### Query compiler

- **Combined-slot fragment middle ground (STR-2).** A shared criterion across
  multiple classes now uses the global fragment, which is proven safe across
  the class union, rather than one class's shortest fragment. That is
  intentionally conservative and can be slightly longer than a class-specific
  minimal form. Revisit shorter shared-safe forms (for example, intersecting
  the class-safe forms or factoring per-class alternatives) after STR-1.
  Single-class queries already use the minimal class fragment.

### Ops decisions

- Keep the current Pages middleware or move the Pages-host block to Cloudflare
  Access. Access adds identity policies and audit logs but needs Access API
  permissions, a Worker service token, and a custom-domain bypass app. The
  middleware also provides the `pages.dev` → apex redirect, which Access does
  not.
- Retire the legacy PoE2 storage keys (`workbench.v1`, `saved-picks.v1`, and
  the pre-rename `recipes.v1`). They are still read as a compatibility
  fallback; removing them would drop work for anyone who has not opened the
  app since the per-game keys shipped. Keep them until a deliberate
  deprecation window is announced.

## Acceptance gates

- Release prep checklist: [`RELEASE-PREP.md`](RELEASE-PREP.md).
- Web acceptance: [`ACCEPTANCE.md`](ACCEPTANCE.md).
- Engine exact table/proof: [`EXACT-TABLE.md`](EXACT-TABLE.md) and
  [`CANDIDATE-STATUS-poe2.json`](CANDIDATE-STATUS-poe2.json).
- Import behavior and limitations: [`IMPORT.md`](IMPORT.md).
