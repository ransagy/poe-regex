# Poe Regex Compiler Engine — Design Specification

**Target stack:** .NET 11, pure-BCL core (WASM-safe), CLI-first.
**License:** MIT (project); third-party components are all MIT or Apache-2.0
(see `NOTICE`). Catalog data is a derived subset of GGG-owned game data
extracted by RePoE — see `PROVENANCE.md`.
**Scope:** English client, PoE2 and PoE1 normal equipment. PoE2 is the original
full profile; PoE1 adds a separate catalog, target model, corpus, exact table,
and query dialect while sharing the engine. The web reference implementation
("Renly's Tools") lives in `web/`, documented in `web/README.md` and
`DEPLOYING-WEB.md`; the CLI remains PoE2-only.

---

## 1. Data & Licensing Policy

- **Upstream:** `repoe-fork/repoe` PoE2 exports under `/poe2` and the PoE1 root
  export (index `poe1.html`). The exports carry no version field; each catalog
  records its snapshot date as `DataVersion`. Re-fetching is a repeatable build
  step, designed so league patches re-source cleanly. Full lineage and refresh
  procedure: `PROVENANCE.md`.
- **Distribution:** only **derived catalogs** ship (human-readable mod-text
  lines + precomputed fingerprints). Raw RePoE JSON is dev-only and
  gitignored. RePoE's license states that generated data files are owned by
  GGG and must be used per GGG's terms; the repo ships attribution and
  trademark/affiliation disclaimers in `NOTICE` and records the exact subset
  in `PROVENANCE.md`.
- **Grammar/validation sources:** the search grammar is treated as a
  functional fact of the game and described in our own words. No prose,
  example query strings, or snippets are reproduced from community wikis,
  forums, subreddits, or guide sites.
- **Why self-authored fixtures are sufficient:** the shortest unique fragment
  for a line is dictated by the catalog data, not creative authorship, so any
  correct implementation converges on the same functional output.

## 2. Repository Layout

```text
poe-regex/
  PoeRegex.slnx
  src/
    PoeRegex.Core/                 # engine, exact table lookup, assembly
    PoeRegex.Cli/                  # interactive + batch
    PoeRegex.Web.Core/             # browser-facing services
  tools/
    PoeRegex.Data.Build/           # ingestion + exact solver + artifacts
  tests/
    PoeRegex.Core.Tests/
    PoeRegex.Data.Build.Tests/
    PoeRegex.Web.Tests/
  data/
    raw/                           # gitignored RePoE downloads
    catalogs/                      # checked-in catalogs, vendor corpora,
                                   # safety fixtures, exact fragment table
  web/                             # "Renly's Tools" Blazor WASM
  docs/
```

## 3. Data Pipeline (`tools/PoeRegex.Data.Build`, dev-time)

1. **Fetch** the PoE2 and PoE1 `.min.json` exports: `mods`, `base_items`,
   `item_classes`, `mods_by_base`, `stat_value_handlers`, and the
   `stat_translations/*` descriptions.
2. **Render mod text:** resolve each stat translation, apply index handlers
   and numeric formatting, and emit one copy-text line per stat. Multi-stat
   mods render multiple lines.
3. **Corpus construction:** map mods to item classes, build the catalog, and
   build the vendor/stash line corpus (regular, corrupted, essence, implicit,
   desecrated, base properties, captions, requirements, sockets, usage).
4. **Exact solve:** for every pattern/scope, search the G1 grammar over the
   target and foreign lines and return the shortest legal quoted term.
5. **Emit artifacts:** catalog, vendor corpus, exact fragment table, review
   matrix, exact proof, and status.
6. **Ship only derived data:** no raw RePoE JSON is committed.

The exact solver is a product-state NFA search with a counterexample-guided
outer loop. It runs at data-build time, never in the browser.

## 4. Core Domain (`src/PoeRegex.Core`)

- `Catalog`, `ModEntry`, `StatLineEntry`, `ItemClassEntry`.
- `EngineCorpus` loads the embedded catalog and exact `FragmentTable`.
  It exposes table lookup, class anchors, explain/matching lines, and
  threshold validation. It does not search for fragments.
- `QuerySyntax` owns the per-game dialect: quoted terms, the exclusion shape
  (`"!term"` for both games), the 250-character limit, custom
  keywords, escaping, tokenization, and `\b` validation. `Poe2Syntax` is the
  PoE2-named facade; `EngineCorpus.Syntax` selects the loaded game.
- `QuerySpecification { ItemClass?, IncludedModifiers, RequiredGroups, ExcludedModifiers,
  Keywords, AllowOverflow }`; each modifier is a catalog mod id or free text,
  optionally with `MinValue`/`MaxValue`, or `RangeModIds` for one combined
  tier-range fragment.
- `StatConstraint` + `ConstraintCanonicalizer` normalize exact tiers,
  “or better”, family picks, and min/max into one lossless interval set.
  Discrete tiers and gaps stay separate; only overlapping spans merge.
- `CompactionEngine.PlanMany`/`PlanConstraint` is the single representation
  planner: full-family table fragment, proven range, or single-value form.
  Exact/up/family selections of the same tier coverage compile to equivalent
  queries independent of selection order; overlapping exact/up tiers may use
  affix names or name sets instead of a range.
- Tier representation: an exact tier compiles as its affix name when its
  roll span overlaps another tier in the same family/scope; otherwise it
  keeps the shorter exact range or affix-name form. An “or better” tier uses
  the exact set of its own and better affix names when a numeric range would
  also match a worse tier; otherwise it keeps the shorter range/name form.
  `SavedPickMigration` converts legacy default exact/up tier ranges to this
  current form on every restore path, in class and All-gear union scopes;
  user min/max filters and custom ranges are left untouched, and the
  migration is idempotent.
- `EngineService.CompilePicksOptimized` selects the shortest valid
  representation per scope for every picker shape: single exact/up tiers,
  disjoint tiers, family picks, min/max filters, Any/All, combined slots,
  All-gear/global and per-slot scopes, and restored picks. Candidates must
  be proven safe and strictly shorter:
  - exact/up picks resolve name, name-set and exact range alternatives in
    both class and All-gear union scopes; overlapping spans keep names. Name
    picks carry their tier range ids as filter metadata without becoming tier
    range representations, so labels, chips, and picker rows stay exact;
  - an exact name plus min/max normalizes the requested bounds against the
    pick's natural span (natural/no-op bounds render empty, out-of-span bounds
    clear from state/input/label); it collapses to a numeric-only range only
    when the clamped spans cannot belong to another same-pattern catalog mod,
    and a filter covering every roll of the selected tiers is dropped;
  - any-of picks of one family may collapse to one safe union range when no
    unselected tier overlaps the selected spans;
  - multi-placeholder ranges (`Adds # to # ...`) reuse a proven suffix of the
    stat shape or class/global family fragment (`Adds \d\d.*p`,
    `Adds [2-6]\d.*p.*e$`); every form is validated against the full
    catalog/vendor proof and accepted only when strictly shorter;
  - global ranges gain compact bounded forms derived from the proven global
    family fragment (for example `^(15|[23][05]).*v.+eed$`), preserving any
    leading anchor so the value must start the line; every form is validated
    against the full catalog/vendor proof;
  - All-of is legal only when same-family picks have a non-empty tier/value
    intersection. The picker blocks incompatible additions or value edits,
    the All-of switch blocks mode switches, compound picker edits roll back
    atomically if they would leave an impossible selection; restore/import
    preserves conflicts with a visible warning and backup path, and the
    compiler and paste fail closed with diagnostics instead of emitting an
    impossible query;
  - a multi-pick Any-of cannot express name AND range; a uniquely clamped
    range canonicalizes the stored pick to the range term, while a non-unique
    compound pick is rejected with a diagnostic rather than dropping its
    filter; restore/import keeps the conflicting pick with a review warning
    and the compiler/paste fails closed;
  - mixed same-family Any-of picks whose representations differ (for example
    Fox-or-better names plus Falcon-or-better range) collapse to one canonical
    tier union before compiling, so raw and optimized compiles never alternate
    both forms; restore/import preserves conflicting picks with visible
    review issues, keeps the original snapshot as a backup, and fails closed
    until the user resolves them.
  Picker chips and saved picks keep the stored intent; the final query may
  use an equivalent shorter representation only when it wins by length.
- `EngineService.Combine(... optimize: true)` optimizes the final combined
  query across slots. It takes each slot’s top per-scope candidate sets and
  keeps the shortest final composition (exact enumeration for small pastes,
  an eight-prefix beam for large ones). The paste composer remains the
  authority for class scoping, grouping, exclusions, and required name+range
  groups.
- `CrossSlotOracle` gates the combined optimizer. It builds synthetic items
  from every slot’s catalog family (all tiers at high rolls, low rolls too
  when a pick has a min/max filter, plain items, all-pick items, and Quality
  lines for Quality-marked slots) and requires the candidate query to give the
  same match verdict as the standard composed query on every probe, using the
  loaded game’s syntax. A failing
  candidate is skipped in favor of the next shorter one, then the standard
  query. This is a targeted runtime oracle, not an exhaustive proof over
  arbitrary game items.
- `EngineService.PickIntervals` exposes the canonical discrete intervals
  for a UI pick. Labels and tier marks use it, so a non-consecutive set
  keeps its gaps instead of collapsing to min–max. Exact tier picks merge
  only within consecutive family runs. Exact toggles one tier: on a covered
  tier it splits/trims the range/up/family around it; on an excluded tier it
  clears the exclusion; on an unselected tier it adds exact. Exclude is the
  only tier action that creates exclusions. The up button is anchor-only:
  the anchor removes its up pick, a covered up tier replaces that up pick
  with this tier as the new anchor (the old lower part drops unless it is
  separately picked), a partial suffix is replaced by one up pick, and a
  family/range-covered suffix is disabled with a hint. A single min/max
  filter on the old up pick is copied to the replacement. Exact/up never
  create suffix exclusions. Every selected tier shows `✓` — explicit exact,
  range-covered, and up-covered alike; `+` is only for an unselected tier,
  and `⇄` only for a genuine covered claim where clicking switches to that
  tier. `−` belongs to exclude only. Range tiers keep the plain `range` note,
  up-covered tiers keep `≥ covered`, and the range `≥` button is a normal add
  action with a range title. Hover/focus tints the affected row and family
  status and shows a plain inline action hint (`+ add`, `− remove`,
  `⊘ exclude`, `⇄ switch`/`replace`) on the row with the action. Add is mod,
  remove/change is ember, exclude is no. No badges, rings, or underlines.
  All-tier selections stay as the player built them; the
  family row is the explicit conversion to the family pick. Natural bounds
  render as empty; entering a min/max on a family pick keeps the family pick
  and attaches the filter (one family selection, not N tier picks), and
  picker tier marks/counts are filter-aware. Exact/up name picks keep their
  affix label and row state even when they carry range metadata; their
  optional filter is reflected in the row’s equivalent-range detail. All-of
  is available only when picks have a legal common intersection; incompatible
  adds, value edits, and mode switches are disabled or rolled back with a
  reason, and the breakdown warns instead of rendering an impossible query.
- `EngineService` caches whole `Compile` and `Combine` results by semantic
  key and shares one `CompactionEngine` across the compiler, service, and
  paste composer, so a re-render or a paste does not re-plan or re-prove
  unchanged constraints. Range proofs use unsorted per-scope proof
  lines, a clean literal tail narrows the proof scan to lines containing
  that tail, and matched proof lines and safe roll hits are cached across
  interval unions. Global display shapes come from catalog forms instead of
  grouping the whole vendor corpus, and the pattern index is hand-built.
  Exact tier range fragments are precomputed into the shipped table
  (`RangeFragments`), and per-tier value/template plans (`TierRangePlans`)
  compose common selected tier unions, so the browser skips the first-use
  range proof for tier picks; large-family non-suffix unions and
  missing/arbitrary intervals fall back to the runtime planner. Precomputed
  compact range fragments are used directly; the runtime compaction pass is
  reserved for fragments that were not shipped. Multi-roll lines derive
  first-roll spans from `RangeLine` so exact value classes and union values
  cover every legal first roll.
  The picker's action refresh suppresses the parent-driven duplicate render,
  and single-class anchor validation uses a literal fast path. Compiler
  representation caches (pick candidates, collapsed ranges, normalized
  filters, tier exclusivity, All-of feasibility) resolve shortest picks
  independently of exclusions/keywords, and paste candidate sets and
  cross-slot oracle probes are cached per pick shape. These are
  representation-neutral performance changes, not alternate matching paths.
- `PoeRegexCompiler(corpus)` composes a query from table lookups and
  threshold/range patterns. `PasteComposer(corpus)` composes multi-slot pastes.
- `CompileResult { Query, Length, Limit, Diagnostics, Exceeded }`.
  `RegexLengthOverflowException` is thrown unless `AllowOverflow = true`.
- `ICatalogSource` abstracts the catalog source; `EmbeddedCatalogSource` is
  the shipped path, `FileCatalogSource` is for tools/tests.
- Missing or stale table entries produce `unresolved-modifier` diagnostics;
  there is no live heuristic fallback.

## 5. Grammar & Assembly

- **G1 fragment grammar (exact table):** literal pieces at any position, zero
  to three wildcards (`.`, `.*`, `.+`), optional `^`/`$`, and optional leading
  `\d`/`\d+`. No lookahead, character classes, alternation, or backreferences.
  Runtime range fragments are a separate, catalog-proven form: they may use
  character classes/ranges and alternation, and the value-aware proof rejects
  any candidate that matches a disallowed pattern or an out-of-span roll.
- **Semantics:** one quoted term is line-local; matching is case-insensitive.
  A family+range constraint stays in one quoted term: separate terms are
  ANDed across the whole item, so a bare range term would match another line.
- **Target text:** the in-game search matches the advanced item text.
  Ranged stats show `roll(min-max)`, fixed stats show the plain value; normal
  display is presentation only. The table declares
  `targetModel: advanced-ranges-v1`, and the engine rejects a mismatched table.
- **Assembly:** class anchor first (when present), one quoted block with `|`
  alternation over included fragments, separate `"!term"` exclusion blocks,
  and quoted keyword blocks, joined by spaces. Spaces inside a quote are
  literal; unquoted whitespace separates ANDed blocks. A tier range is one
  combined fragment (family text plus value class), never a separate term.
  Also match Quality is per criteria scope. In All gear it is a global OR:
  every positive quoted block gets `|lity:` appended (including the class
  scope anchor, each pick/all-of group, and positive external terms), so
  normal matches OR any item with a Quality line; an excluded-only class
  scope switches to its positive complement plus `|lity:`, and a quality-only
  query is `"lity:"`. In Per slot it is class-scoped: the class anchor stays
  plain, and only that slot's pick/all-of blocks get `|lity:` (or a
  quality-only slot emits its own `lity:` group alongside the anchor).
  Combined pastes qualify only the marked slots and leave external terms ANDed;
  exclusions remain negative blocks in both modes.
- **Exactness:** the table is the only source of stat fragments. Each entry
  was proven shortest for its scope under G1 against the modeled corpus and
  safety fixtures.

## 6. Compaction Engine

- Table lookup per stat line; choose the shortest table form across a hybrid
  mod's lines and between class/global scopes.
- `MinValue` builds a bounded range from the floor to the pattern's catalog
  maximum and proves it with the value-aware range oracle. `MaxValue` (with
  or without a floor) builds a bounded range; a floor alone keeps the
  shipped "this or higher" behavior without matching a longer line such as
  "25% increased Movement Speed while Sprinting". A name pick with a
  min/max compiles as the affix name plus a separate range requirement (two
  required groups). Single-pick and All-of scopes can express that AND; in a
  multi-pick Any-of a uniquely clamped range canonicalizes to the range pick,
  while a non-unique compound pick hides the numeric controls, shows an inline
  warning, and is rejected by the validator/compiler. Requested bounds are
  normalized to the pick's natural span so no-op/natural bounds render empty
  and out-of-span bounds clear from state/input/label.
- Tier ranges use one combined fragment: the first roll placeholder in the
  advanced display shape is replaced with the shortest safe value class, and
  the candidate is proven against the catalog by pattern and by every
  displayed roll in an allowed span, not only the representative high roll.
  The family text tail is anchored so a range endpoint inside
  `roll(low-high)` cannot stand in for the roll. Tier picks use one combined
  family+range fragment when the exact/up span cannot match another tier;
  overlapping exact tiers use the affix name and overlapping “or better”
  tiers use the exact name set. A single-value family keeps the shorter
  affix-name form. Full-family coverage uses the table fragment,
  so the first tier’s “or better” and the family pick are the same query.
  Inside one catalog span the plain pattern is also tried, so a narrow exact
  range can use literal separators (`Adds 1 to ...`) instead of a wildcard
  that would swallow 12. A multi-roll line only contributes its first roll to
  the exact value set; multi-tier thresholds keep the full span walk.
- Factoring is token-aware. Prefix and value-suffix passes back off to the
  longest common run ending on a complete regex token boundary, so range
  groups and character classes can be factored without ever cutting inside
  one; top-level alternations, trailing anchors, and repetition braces are
  left alone, while a leading `^` stays in the factored prefix.
  The shortest of prefix-first and suffix-first wins. Three 31–45 resistance
  picks therefore collapse from `\+(3[1-9]|4[0-5]).*o Cold R|...` to
  `\+(3[1-9]|4[0-5]).*o (Cold R|Fire R|l.+ce$)`. Suffix factoring is limited
  to fragments containing digits so affix-name lists stay round-trippable;
  a shared `.*att` category form can still match a broader set than exact
  picks, so it is parked for a future category/threshold pick. Value classes
  compress consecutive digits into ranges and only add a group when the value
  alternates, so `1[234567]\d` becomes `1[2-7]\d` and a pure concatenation is
  not wrapped. Tier range plans fill every tier span and carry proven compact
  values for contiguous unions, so an “or better” pick can compose its range
  without a runtime proof. Display shapes come from the pattern’s own catalog
  forms instead of building a whole class index. Reconstruction expands plain
  alternation groups for comparison, and resolves runtime range branches from
  matched catalog lines, so pre-factoring and factored forms import to the same
  range picks.
- Multi-slot paste criteria group by semantic key. Each slot is
  canonicalized first, so multiple exact tiers of one family become one range
  requirement. A full-family pick becomes one marker requirement carrying its
  class tiers, so slots whose class-specific tier counts differ (PoE1 Gloves
  cold 1–6, Ring cold 1–9) still group by pattern and use the shared family
  fragment without enumerating every tier. A tier range keys by stat pattern,
  clamped covered intervals, and min/max; cross-slot union merges the same
  anchor range only when the extra span does not exist for the narrower class.
  Different or gapped ranges stay exact; the union still shortens the groups
  it can prove.
- Over-budget any-of pastes try a second plan: compatible slot groups may be
  unioned when, for every target class, the union adds no valid catalog span
  the class did not already allow. Terms that cannot roll on a class are
  harmless; terms that can must be covered by that class's original
  constraints. The shortest valid plan wins, and under-budget queries keep
  their existing form.
- A finite integer roll set is synthesized through a digit trie (identical
  subtrees merged, consecutive digits compressed). For a fixed-tier family
  this turns 15–35 into `15|[23][05]`; the catalog proof still rejects any
  candidate that matches a roll outside the requested intervals.
- Candidate generation tries exact values, digit classes, fixed-width ranges,
  alternations, and decimal forms; the shortest proven candidate wins.
- Common-prefix factorization via a trie reduces multi-mod alternations.
- Output is deterministic; range candidates and catalog proofs are cached per
  pattern/span/scope.
- The proof boundary: exact table forms are line-local and strict; unmodeled
  unique/socketable/base text remains outside the safety corpus.

## 7. CLI (`src/PoeRegex.Cli`)

- The CLI is PoE2-only. Bare run → interactive flow: class → mods →
  thresholds → exclusions → query + `n/250` meter. The web workbench supports
  PoE2 and PoE1.
- Batch:
  `generate --class Helmet --include "to maximum life" --min "increased rarity:30" --exclude reflect --ilvl 60 [--clipboard] [--json]`
- Support: `list-classes`, `list-mods --class X`, `validate --query "..."`,
  `explain --class X --query "..."`.
- All commands accept `--json`: one JSON document on stdout, diagnostics on
  stderr. JSON is source-generated and AOT-safe.
- Clipboard via TextCopy. Exit codes 0/1/2.

## 8. Test Suite

- Grammar/query-shape validation.
- Length enforcement and overflow behavior.
- Exact table coverage, recall, zero foreign matches, and safety fixtures.
- Exact solver known-form and differential tests.
- Compiler/paste determinism, thresholds, exclusions, and explain
  reversibility.
- Web service and item-import/matching tests.
- CI also re-runs the exact matrix proof.

## 9. Future Profiles

PoE1 is a separate game profile with its own catalog, target model, corpus,
table, proof, status, and query dialect. The normal-equipment MVP is shipping
with the current release; see [`POE1-SCOPE.md`](POE1-SCOPE.md). The
fragment solver stays game-agnostic; `GameData`, `EngineCorpus.Syntax`,
`GameDataLoader`, and `GameSession` provide the profile seam. PoE1 does not
reuse the old heuristic selector.
