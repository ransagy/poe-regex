# Import behavior and coverage — PoE2 and PoE1 workbenches

Two import surfaces are covered:

1. **Item import** — advanced item description → parsed blocks → catalog mods.
2. **Search-string import** — a compiled quoted query → catalog mods/classes.

## Item import

### Catalog round-trip

`CatalogLines_AllMapBackToTheirSourceMod` walks every playable catalog mod,
every class it can roll on, and every display form:

- representative plain line
- `RangeLine`
- advanced `roll(min-max)` form

For each form, `MapLineToMods(class, line)` must return a candidate set that
contains the source mod. The audit currently checks more than 1,000 forms and
passes. A second pass builds realistic advanced forms (ranges and header names)
and checks catalog forms map exactly; all non-implicit advanced forms pass.

### Fixtures and policy

The five real item fixtures continue to pass their existing mapping tests:

- belt
- talisman
- crossbow
- staff
- corrupted mace

Expected exceptions remain explicit:

- implicits are quiet and do not participate in affix rules
- unknown text maps nowhere
- the fuzzy word-stem fallback remains only for unmatched renderer wording and
  stays flagged as `approximate`
- ambiguous text keeps a ranked candidate list; the header name/range is used
  to choose the default


## PoE1 normal-equipment import (MVP)

The PoE1 profile accepts normal, magic, and rare equipment copy text. It maps
the same plain and advanced roll forms as PoE2, plus PoE1's `(Tier: n)` and
`(Rank: n)` headers, full-line annotations, and the
`— Unscalable Value` suffix.

Supported:

- normal/magic/rare equipment with an `Item Class:` header
- fractured headers carrying normal prefix/suffix affixes
- corruption implicit headers
- plain values and `value(min-max)` advanced forms
- sockets, quality, requirements, and item level as searchable lines; the lab
  matcher includes `Sockets:` text so its verdict matches the in-game search

Rejected with a clear message:

- Shaper, Elder, Crusader, Redeemer, Hunter, or Warlord influence
- Searing Exarch / Eater of Worlds eldritch items or modifiers
- Crafted or Master Crafted modifiers
- Veiled modifiers
- synthesised items or implicit headers
- lab/bench enchantment headers
- unique-rarity items

Gems (skill and support) are MVP+1: their copied text includes explanatory
lines that can win fragment selection, so they need a separate corpus and
target-model review. Flasks, jewels, maps, currency, and unique-only text
remain outside the normal-equipment MVP.

Exclusions are emitted as `"!term"` (the bang is inside the quotes) for
both games. The per-game `QuerySyntax` profile is used by compile,
paste composition, explain, query import/reconstruction, item matching, and
the block ruler.

The PoE1 exact table is strict over the generated foreign corpus plus the
captured `poe1.safety-items.txt` item. Rare/unique names, unmodeled league
text, and other item text can still satisfy a short fragment; this is the same
inherent text-search limitation as PoE2. The common-picks shortlist is shared
with PoE2 and resolves near equivalents by family key/display text.

## Search-string import

`QueryImportService` handles:

- exact table fragments
- class anchors, including alternation anchors
- threshold/digit-range fragments
- alternation/compacted blocks, via an explain-based recovery fallback
- exclusions
- the Quality item property (`lity:` and the longer `Quality:` alias): a
  quality alternative is stripped from each positive block and reconstructed
  as the global All gear toggle or the owning slot's Per-slot toggle (never
  an unknown keyword or mod family); the canonical recompile uses `lity:` and
  rejects partial application, including a per-slot paste whose marked classes
  disagree with its blocks
- unknown/custom tokens preserved for review

The fallback is only used for synthetic/regex-shaped phrases, so plain unknown
text is still treated as a keyword rather than expanded into unrelated mods.
The coverage tool now defaults to the reconstruction report; `--legacy` keeps
the older `QueryImportService` spike for comparison.

Regression tests:

- `QueryImport_ReconstructsAdvancedModsAndClass`
- `QueryImport_ResolvesAClassAnchor`
- `QueryImport_PreservesUnknownTokens`
- `QueryImport_HandlesAlternationAndThreshold`
- `QueryImport_RecoversThresholdOnly`
- `QualityTests` (property recognition, alias, round-trip, and partial-quality rejection)

## Guide filter import

The Import string panel has an explicit **Guide filter** mode. It extracts one
filter line (or the most branch-like line from a paste), splits top-level `|`
branches, and maps each branch through the same name/fragment/family indexes
as search-string reconstruction:

- exact affix names become name picks;
- exact table fragments become fragment picks;
- every other branch is matched as a case-insensitive regex against family
  display text and tier text; multi-family branches get a picker dropdown
  with the common families selected by default;
- negative groups (`!parry|bow|...`) are applied as raw regex exclusions;
- class/rarity/base filters (`s: (...)`, `Item Class:`, `Rarity:`) and other
  known non-mod terms are preserved as custom text, grouped under one Custom
  text section with Any of / Must match / None of roles; custom text in the
  same quoted group as mods is ORed with them;
- a `Quality:`/`lity:` branch becomes the All gear Also match Quality
  property toggle instead of matching a mod family, and appears as a property
  branch in the guide summary;
- unknown text that matches no known item line is dropped with a
  verify-in-game diagnostic;
- the preview and apply path reuse the read-only Your-picks view.

Guide limitations: no base-type list yet, and explicit `:`/`s:`
anchors are not mapped to slots; `s:` class filters are preserved as raw
`Item Class:` terms.

## Limitations

- The catalog ships explicit prefix/suffix affixes, Abyss desecrated
  prefixes/suffixes, and implicit-only base families. Import keeps implicit
  lines quiet; a line that also exists as a normal affix still maps to that
  normal affix (the crossbow bolt implicit).
- `{ Desecrated Prefix/Suffix Modifier ... }` headers are parsed and mapped.
  A desecrated match is preferred, but a desecrated reveal can carry a normal
  explicit affix; when no desecrated match exists, the normal match is used.
- `{ Crafted Prefix/Suffix Modifier ... }` and `{ Master Crafted ... }`
  headers are parsed, but no crafted normal-equipment catalog source is
  shipped; those lines fall back to normal explicit matches when the text
  matches one.
- Desecrated tier labels show the roll range, but the exact table is
  pattern-based: ranges that share one stat pattern (for example `2–4%` and
  `4–7%`) compile to the same fragment, so the search string does not pin the
  chosen range. The picker collapses those tiers into one row while range
  strings remain pattern-based. Range-specific strings need range-aware proof
  scopes.
- Desecrated tier exclusions are family-wide for the same reason: excluding
  one range excludes every range that shares its fragment. The compiler
  canonicalizes identical exclusion fragments to one block; a source string
  that still contains duplicate blocks is rejected as non-canonical rather
  than replayed.
- All runes (including special/transformative and Legacy), Soul Cores, Idols,
  Abyssal Eyes, and bonded effects are modeled in the picker but import mapping
  is deferred; jewel affixes, Congealed Mist, and the socket model are not
  modeled yet. The PoE2
  export's `crafted` prefix/suffix records are PoE1 master-craft leftovers
  (no positive PoE2 base mapping) and are excluded; crafted stat lines can
  still map to a normal affix with the same text. Actual PoE2 crafted mods are
  jewel-only (`CraftedJewel*`, domain `misc`) and remain unmodeled with
  jewels.
- Corrupted enchantments are modeled as a separate non-affix kind. Game copy
  presents them as implicit modifiers, so import keeps those lines quiet; an
  explicit `{ Corrupted Modifier }` header (the app's built-item text) maps.
  The builder allows at most two. Five raw corrupted records without a
  positive base/spawn reference are excluded.
- Base implicits are modeled at class level: the catalog can say a line exists
  on some base in a class, but not which base type.
- Implicit-only and corrupted catalog entries are class-level picker/builder
  families; import never annotates plain game implicit lines, because the same
  header is used for base implicits and corruption enchantments.
- Advanced range forms are range-first: rounded displayed rolls get half a
  display unit of tolerance, reversed ranges (`10(15-10)`) are accepted, and
  decimal stats use the catalog's two-placeholder pattern shape (`0.17` ->
  `\x01.\x01`).
- Runtime tier ranges are reconstructed from the matched catalog lines.
  Factored range queries and their pre-factoring forms apply to the same
  range picks and recompile to the current shortest form. Saved picks and
  share links store the picks and are unaffected by the emitted string.
- Multi-line stat descriptions are mapped line by line; a wrapped first line
  can remain approximate (the Focus infusion line).
- Genuine ambiguity, such as two desecrated Cost Efficiency suffixes sharing
  one text, keeps a ranked candidate list with a deterministic default.
- A line with neither a bracketed range nor a header/name match can remain
  ambiguous (`+N`) in the preview.
- Multi-class search-string import is applied by the reconstruction path;
  guide-filter apply is simple/global only.
- Guide filters preserve class/rarity/base filters as imported raw terms but
  do not map them to slots yet. Exclusions are applied as raw regex groups.
- Unmodeled unique/socketable/base text is outside the safety corpus.
- Fragment choices can change after a catalog/corpus rebuild. An old raw
  search string that uses a retired fragment may fail reconstruction; re-copy
  it from the current build. The table build keeps existing fragments when
  they still pass and remain shortest, so only forced changes retire old
  strings. Saved picks and share links store picks and recompile against the
  current table.
- The PoE1 3.30.0.4 refresh retired the legacy quiver `Has 1 Socket` implicit
  and changed support-gem/convocation text. Saved picks and share links that
  reference a mod that left the catalog are dropped with a visible notice;
  they are not recompiled as internal-id literals. Old raw strings using a
  retired fragment may need to be re-copied.
- Workbench and share snapshots written from this release use version 7.
  Older cached clients reject them instead of ignoring `RangeModIds` and
  silently broadening a tier range. Version 6 links written by the first
  tier-range release can still broaden in an older client; update or re-share
  them before opening.
- Over-budget multi-slot pastes may union compatible any-of groups. Importing
  such a string can recompile to a shorter equivalent grouping rather than
  the exact original grouping; item matching is unchanged. Under-budget
  strings keep an equivalent round-trip form; the current build may re-emit a
  shorter factored form.

## Reproduce

```sh
dotnet test tests/PoeRegex.Web.Tests --filter "FullyQualifiedName~ItemMappingTests"
dotnet test tests/PoeRegex.Web.Tests --filter "FullyQualifiedName~CraftedLegacyTests"
dotnet test tests/PoeRegex.Web.Tests --filter "FullyQualifiedName~QueryImport"
```
