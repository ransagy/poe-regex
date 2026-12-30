# Renly's Tools — the poe-regex web workbench

Blazor WebAssembly app that runs `PoeRegex.Core` **in the browser**: a
game-inventory-style workbench for **PoE2 and PoE1** with editable gear slots,
live-compiled regex queries, a backpack test-items lab, and English
advanced-description import.
No backend and no app-level network calls; no game assets (all panels are
hand-drawn CSS/SVG). The deployed static build is at
<https://renlys.tools> (link-only; preview hosts are noindex) and includes
Cloudflare Web Analytics — cookieless page-view counts injected by the host,
not part of the app source ([Cloudflare's description](https://developers.cloudflare.com/web-analytics/)).
The app is installable and works offline after one online load: `build.sh`
generates a precache manifest, and the service worker caches the shell per
build commit. PoE1 data is deliberately not in the install-time precache; it
is cached on first switch, so PoE1 works offline after it has been opened
once. Registration uses a commit-versioned URL, so a normal reload
adopts a new build without a hard refresh; registration is skipped on
localhost.

Current work: [`docs/WORKPLAN.md`](../docs/WORKPLAN.md).
Acceptance and performance: [`docs/ACCEPTANCE.md`](../docs/ACCEPTANCE.md).
Deployment: [`docs/DEPLOYING-WEB.md`](../docs/DEPLOYING-WEB.md).
Import behavior: [`docs/IMPORT.md`](../docs/IMPORT.md).
Data/asset provenance: [`docs/PROVENANCE.md`](../docs/PROVENANCE.md).

## Prerequisites

- .NET 11 SDK (same as the repo root).
- A headless Chromium/Firefox only for the scripted browser checks below.

## Run

```sh
dotnet run --project web/web.csproj
# open the printed http://localhost:PORT/ URL
```

The app loads the embedded PoE2 catalog and exact fragment table on boot. The
PoE1 catalog, table, and foreign corpus live under `wwwroot/data/poe1/` and
are fetched only when PoE1 is first opened (or when it was the last game).
The current PoE1 snapshot is RePoE 3.30.0.6; ExileData remains the compatible
fallback when RePoE lags a patch. See
[`POE1-DATA-SOURCES.md`](../docs/POE1-DATA-SOURCES.md).
Compilation is local table lookup; suffix indexes for explain are built lazily
on first use (~5 ms warm, ~165 ms cold in the interpreter build).

## Build for deployment

```sh
./build.sh
# static site in out/web/wwwroot
```

`build.sh` installs the .NET 11 SDK into `out/` (gitignored) for the
Cloudflare Pages image, publishes the app, and stamps the commit into
`build-info.json`. See [`docs/DEPLOYING-WEB.md`](../docs/DEPLOYING-WEB.md).

The Pages project has Cloudflare Web Analytics enabled, so Pages injects its
cookieless beacon into the served HTML. It is not part of the app source; if
you host your own copy, disable it in the project settings or leave it out.
The build also ships `license.txt`, `notice.txt` and `provenance.md`, linked
from the page footer.

## Browser support and startup fallback

The app runs on the .NET 11 Blazor WebAssembly runtime, which requires final
WebAssembly exception handling (`exnref` / `try_table`) and fixed-width SIMD.
Supported browser minimums: **Chrome 137+, Edge 137+, Firefox 131+, Safari 18.4+**
on desktop and mobile. Every browser on iPhone and iPad uses Safari's engine,
so the OS must be 18.4 or newer; other Chromium-based browsers need an engine
at least as new as Chrome 137. All HTML/CSS/JS features the shell uses (ES
modules and import maps, `:has()`, container queries, `dvh`, service workers,
`navigator.userActivation`, the Clipboard API with fallback) are already
covered by that floor, so there is no separate CSS/JS gate. The one non-Wasm
runtime precondition is a secure context (`crypto.subtle`); HTTPS production
and localhost satisfy it. Disabling SIMD or .NET exception handling does not
restore older engines; that would require a separate runtime build (for
example .NET 10).

`wwwroot/js/boot.js` runs before Blazor and checks baseline WebAssembly plus
the same minimal SIMD and final-EH modules used by .NET 11's `dotnet.js`. On
failure it never loads `_framework/blazor.webassembly.js` and replaces the
forge loader with a styled panel listing the supported browser versions, update
guidance, and a Reload button. If the probe passes but the Blazor script fails
to load, `Blazor.start()` rejects, `#blazor-error-ui` appears, or the boot
overlay is still present after 60 seconds, the same panel shows startup
troubleshooting. `updates.js` skips update registration after a boot failure,
and `sw.js` includes `js/boot.js` in the offline shell and performs a one-time
immediate activation for caches from shells that predate the gate.

`web/browser-support.json` is the source of truth for the required feature
probes, runtime API preconditions, browser minimums, and the docs that must
list them. `BrowserSupportTests` in the existing web test suite reads the
shipped `dotnet.js` / `dotnet.runtime.js` and fails if the runtime adds or
changes a Wasm assertion or browser API precondition, if the boot probes drift
from the runtime's own probe bytes, or if the fallback panel or docs stop
matching the configured minimums. Frontend APIs are not feature-detected
individually because they sit below that floor; when adding a CSS/JS/HTML API,
verify it at the listed minimums or bump the floor here, in `boot.js`, the
fallback panel, docs, and the browser-support check.

The capability panel and offline shell are covered by
[`tools/browser-support-check/run.mjs`](../tools/browser-support-check/run.mjs)
and [`tools/pwa-check/run.mjs`](../tools/pwa-check/run.mjs).

## Load the five real sample items

`docs/samples/real-items.txt` holds the maintainer-provided real item
descriptions (the same five locked fixtures the parser tests use: belt,
talisman, crossbow, socketed staff, corrupted mace). Open **import item** and
paste the whole file — the dialog detects five items and shows them as a card
carousel (`‹ 2 / 5 ›`, one card at a time, so any paste size costs one card of
space). Each card carries the same mapping annotations as the single-item
flow, with per-item candidate pickers; edits are remembered per item and
**add all** imports every unblocked item using its picks (class gate, rule
check and backpack-full are reported per card). Implicit lines stay quiet on
import: the catalog's implicit families are picker targets, and implicits
never count in the rules.

## Import a search string or guide filter

**Import string** has two modes:

- **App string** — paste a query this app produced. The preview reconstructs
  the picks and renders the real Your-picks view; Apply replaces the workbench.
  This is the byte-identical round-trip path.
- **Guide filter** — paste a build-guide filter line. Top-level `|` branches
  become picks through exact names, exact fragments, or case-insensitive regex
  matching against family/tier text. Multi-family branches use a picker
  dropdown (common families selected by default); negative groups are applied
  as raw regex exclusions. Class/rarity/base filters such as `s: (...)`,
  `Item Class:`, and `Rarity:` are kept as **custom text** under one section
  with Any of / Must match / None of roles. A custom term in the same quoted
  group as mods is ORed with them; a standalone quoted group is an AND filter.
  Unknown text is dropped with a verify-in-game warning. Guide apply is
  simple/global only.

Current guide limits: class/rarity/base filters are preserved as custom text
but not mapped to slots yet. App-string import covers multi-class pastes,
exclusions, custom text, all-of, and the Also match Quality property. Both
`lity:` and the `Quality:` alias are recognized as that property (not an
unknown keyword or mod family), so the toggle round-trips to the canonical
`lity:` form. All gear round-trips the global flag; per-slot and multi-class
queries round-trip each slot's own flag; a query with Quality applied to only
some of a scope's blocks fails closed. In guide mode a `Quality:`/`lity:`
branch becomes the global property toggle and is reported as a property
branch.

## Also match Quality

The picker scope area has an **Item properties → Also match Quality** toggle
for the active scope. In **All gear** it edits the global criteria (available
whenever the picker is shown). In **Per slot** it appears only once a slot
and class are selected, edits that slot variant's criteria, and immediately
enrolls the slot in **Your picks** even with no mods (removing it un-enrolls a
quality-only slot). The two modes do not share the flag, matching how picks
already work. Criteria flags persist in snapshot schema v9 (old snapshots
default to off; older clients reject v9 rather than silently dropping them).

- **All gear** is a global OR: every positive block (class-scope anchor,
  pick/all-of groups, positive external terms) gets `|lity:`, an excluded-only
  class scope uses its positive complement plus `|lity:`, and a quality-only
  query is `"lity:"`.
- **Per slot** is class-scoped: the class anchor stays plain, and `|lity:` is
  added only to that slot's own pick/all-of blocks (a quality-only slot emits
  its own `lity:` block, or `: (others)|lity:` in a combined paste). Selected
  classes still bound the query, so a Quality toggle on the weapon does not
  light up quality helmets. Combined pastes qualify only the marked slots;
  external terms stay AND conditions. Exclusions remain `"!term"` blocks and
  still filter quality items in both modes.

Each **Your picks** scope shows its own removable `Quality (any)` row with the
character cost (for example `Quality (any) · +6 chars × 1 block = +6` or a
quality-only `7 chars (quality only)`), the visible note `Exclusions still
apply to quality items.`, and a concise warning near or over the 250-character
limit. `lity:` is the shortest property-specific fragment that matches Quality
lines and no other modeled item text. The exact tables and proofs for **both
PoE2 and PoE1** were verified with Quality lines in the modeled corpus (PoE2
4,705/4,705 scopes and PoE1 1,917/1,917 scopes, 0 failures; see
[`docs/EXACT-TABLE.md`](../docs/EXACT-TABLE.md)).

## Test

```sh
dotnet test tests/PoeRegex.Web.Tests/PoeRegex.Web.Tests.csproj  # 666 unit tests
dotnet test PoeRegex.slnx                                       # whole repo
```

Scripted browser verification (publish + serve + headless Chromium driven
over CDP; `publish` output goes to a temp dir, never into the repo):

```sh
dotnet publish web/web.csproj -c Release -o /tmp/webpub
cd /tmp/webpub/wwwroot && python3 -m http.server 8080
# in another shell: chromium --headless=new --remote-debugging-port=9222 http://127.0.0.1:8080/
```

## Layout (`web/`)

- `Pages/Home.razor` — workbench wiring (modes, tasks, highlight, persistence,
  share links). Top to bottom: the search string bar (the product, shaped
  like the in-game Highlight box, with Copy beside it); the two check panels
  it opens (test items, what it matches); the mode switch (`All gear` =
  simple, `Per slot` = advanced); three columns: doll (advanced only) | mod
  picker | your picks; a one-line footer with the engine and data stamp,
  build, legal links, and a danger-styled `Reset workbench` button. In
  compact/mobile layouts the search header, query, and ruler stick to the top
  of the page while the tools and workbench scroll underneath. Advanced starts unfocused
  ("Choose a gear slot to see the mods it can roll"); the focused slot's name
  heads the picker, and weapon/offhand put their base-class select there.
- `Components/` — `PaperDoll` (advanced only: 10 gear slots; click a slot to
  edit it, slots with picks enroll, fill, and show a pick count; clearing stays
  in Your picks so every slot follows the same rule; weapon/offhand name their
  base class under the slot label),
  `SearchBar` and `PickBreakdown` (the string and what it is made of — see
  below; they share a `SearchModel` for blocks and hover), `SavedPicksMenu`
  (saved picks and share links — see below),
  `BackpackGrid` (12×5 test area; integer-snapped square
  cells in a bounded-width grid; the bar toggle reports `k lit`;
  matching items highlight and non-matching ones dim; clicking
  an item pins its tooltip),
  `ItemTooltip` (pins the shared item card at the click point; dismissed via
  x, same tile, empty pack space, or removal; clamped to the viewport by
  `poeRegexPlaceTooltip`), `ItemPreview` (the one game-style card — rarity
  name, class · rarity line, base stats, requires / item level / sockets /
  granted skill, rebuilt mod headers with tier and tags, blue mod lines, a
  corrupted footer, and an optional per-line annotation slot; the card is
  the tooltip's scroll region so its border stays put), `ModeSwitch` (a
  two-option segmented control with the active mode's meaning beside it),
  `HelpTip` (the test-items `(?)` card — click to open, backdrop or Escape to
  close), `ModPicker` (searchable mods
  grouped into stat families: one row per family with the stat text with its
  numbers dropped
  (`+ to maximum Life`, `% increased Physical Damage`; multi-line families
  stack their lines) — the row is a plain-text toggle (`▸`/`▾`
  caret) with a dim tier count, a quiet `+` for the plain stat (any tier,
  compiled across every tier variant) and
  a dim `−` for the whole family; expanding shows the tiers, each with its
  real range first and the affix name after it, where `+` compiles the exact
  tier (its affix name when the roll span overlaps another tier, otherwise
  the shorter range or name), `↑` compiles that tier or better (the exact
  name set when a range would match a worse tier, otherwise the shorter range
  or name; `… or better`, by required level), `−` excludes by name; chips join a
  multi-line family with `/`; rows sit under sticky `Prefixes` / `Suffixes`
  headers (two columns when the editor is wide, stacked when narrow; no
  per-row tags) and the family tooltip names the content (`Show 6 tiers of
  % increased Movement Speed`); a picked family tints and its `+` becomes `✓`,
  and a family with a tier picked keeps its picked count and tint; active
  includes and exclusions stay pinned in the list when the search text,
  common-only view, or scope class would otherwise hide them (unpicking
  restores normal filtering); with a filter typed, an
  `Add all N` button beside the search box adds every matching family in one
  batch (disabled, with the prospective k/N in its tooltip, when that would
  exceed the game's 250-character limit; the preview handles up to 64 matches
  and larger sets stay visible but disabled with the budget message; one
  match keeps the row's own `+`); a dedicated **Augments** section lists all
  runes (including special/transformative and Legacy), Soul Cores, Idols, and
  Abyssal Eyes with a source tag (Rune / Soul Core / Idol / Abyssal Eye);
  the export's target controls which classes can offer each row but is not
  shown in the tag, in either per-slot or All-gear views; bonded effects
  carry a separate Bonded tag and
  are marked as Shaman-only; tier rows show the
  augment name and value for reference, and the family `+` selects the effect
  across tiers; duplicate augment effects already covered by a normal,
  desecrated, implicit or corrupted family are removed at data build, so
  Augments shows unique effects only; the All-gear union merges the same
  augment effect across targets and omits the target label from that row's
  source tag, while per-slot views keep the single target; it additionally omits an
  augment family when one non-augment family covers all of its patterns; augments are
  not in the default common shortlist and appear when searched or after
  `Show all mods`; mods and tiers
  that compile to the same
  positive query share one selection: selecting one leaves the others visible
  as `covered` rows, and their `⇄` button switches to that mod instead of
  adding a second chip; an always-visible color-coded glyph legend under the
  scope line explains `+ Add`, `✓ Selected`, `⇄ Switch`, `− Exclude`,
  `⊘ Excluded`, `≥ Better`, and `covered by an existing pick`; the `(?)`
  there explains multi-effect searches, covered rows, and duplicate merging;
  before typing, the curated common
  shortlist shows under a `Common picks · N shown`
  line; it is data-driven from `data/common-picks.json` (see
  `docs/COMMON-PICKS.md`), and class-scoped picks stay out of All gear
  (the filter placeholder is `Search mods…`;
  typing searches every family; classes with no curated picks list
  everything); a one-letter filter keeps matching families
  collapsed, two-plus letters auto-expand at most 8 families, and the bulk
  preview is capped at 64 matches so a broad first letter never compiles the
  whole catalog; the list stretches/scrolls to fill the editor's height;
  typing filters tiers, so `reliable` narrows to the family(ies) carrying
  that affix), `QueryCard`
  (per-slot string with its length, copy, and the mods it matches), `ImportPanel`
  (paste one advanced description, or several at once — a multi-item paste
  previews as `‹ card ›` with the `k / N` counter centered above the card
  and the per-item status centered under it; arrow keys step too; the paste's
  bracketed `(lo-hi)` ranges and the block header names resolve each line, so
  there is no candidate picker: annotations are read-only dimmed affix names
  with `id · kind · range` in the tooltip, `+N` when a line stays ambiguous
  and `~approx` on fallback matches, and a header name contradicting the
  resolved affix warns; `add all (N)` imports each unblocked item; class
  gate, rule check and backpack-full are reported per card; every
  preview — single or batch — is the shared card with mapping status per
  line), `ItemBuilder` (assemble from
  catalog mods: the same family/tier grouping as the picker on the left
  (expanding is the only family-level action — tiers carry the `+`), a name
  input, live card and removal chips right; the dialog's mod list is a plain
  single-column vertical scroll — deliberately no `columns` declaration,
  because a height-constrained multicol spills phantom columns sideways
  instead of scrolling down; Save adds exactly the card shown; both modals
  reject when the backpack is full). Test items open from `Test on items` in
  the search string bar (the toggle shows the item count and `k lit`) as a
  panel joined to the bar: the `(?)` help, import, assemble, remove (acts on
  the pinned item), and the backpack. `What it matches` opens the other
  panel: how the combined string is built, and each slot's own string with
  the catalog lines every block matches. One panel is open at a time;
  closing test items dismisses a pinned tooltip.
- The page uses a persisted display scale (100 / 115 / 130%, default 115%
  on desktop and 100% on phone-width screens) applied as body zoom. Below
  1100 × 640 CSS px after zoom the page scrolls and the columns stack (the
  search string drops under doll | picker); phone-width screens stack every
  column. The main columns never shrink below 26rem (the grid uses size
  containment so the long mod list never sets the page height): opening a
  check panel on a short window scrolls the page and pushes the footer down
  instead (1280x800 at 115% fits with both panels closed). In the stacked
  layouts a bar pinned to the bottom keeps the length and a copy button in
  reach. Display scale, theme, and `Copy on every change` live in the header's
  **Options** popover between `What is this?` and the GitHub link. On narrow
  screens those three actions collapse to distinct glyphs (circled help,
  sliders, GitHub mark) with the text returning at 601px.
- The Options popover carries a persisted appearance picker. **Forge Black**
  is the dark default; **Bench Amber** is the light theme (tan workbench page, dark
  bronze header/footer, gold CTA with dark ink, game-dark item cards);
  **Match system** follows `prefers-color-scheme` (dark → Forge Black, light →
  Bench Amber) and switches live when the OS/browser mode changes. The choice
  sets `data-theme` on `<html>`, is stored as `forge`, `bench-amber`, or
  `system` under `poe-regex.theme`, is resolved before the stylesheet on boot
  (no flash of the default), and other open tabs follow it. Forge Black primary
  actions use Bronze (`#c78a3c`) while accent text and focus rings keep
  `#f0a541`. Item cards (tooltip, import preview, assemble dialog) stay the
  game-dark card in every theme, tinted to the page, so rarity and modifier
  colors keep their exact game values. The forge loading screen keeps its
  game-like palette with a theme-aware label.
- There is no separate base-class row: simple is classless, and in advanced
  only weapon/offhand have a class choice, made in the picker header while
  that slot is focused (every other slot is 1:1 with its class).
- **PoE1 is a separate game profile.** The top-bar switch stores
  the last game and keeps one workbench and saved-picks set per game; a
  dimmed overlay covers the page while game data loads. The PoE1 catalog has
  23 equipment classes and 1,611 mods (1,200 normal, 178 base implicit, 233
  corrupted). Its exact table has 1,584 scopes (367 global, 1,217 class
  entries), 0 unresolved, and every entry is strict over the generated PoE1
  foreign corpus (`data/catalogs/poe1.vendor-corpus.json`) plus the captured
  `data/catalogs/poe1.safety-items.txt` item. Class anchors are at least two
  characters and are quiet over socket lines, so `Gl` cannot be satisfied by
  `Sockets: G`. Exclusions use `"!term"` (the bang is inside the quotes) for
  both games; compile, paste, explain, import, item matching, and the block
  ruler all use the loaded game's `QuerySyntax`.
  The shared common-picks shortlist resolves by family key where a PoE2 pick
  has a close PoE1 equivalent (life, resistances, attributes, defence,
  movement speed, regeneration, cast speed, spell damage), so the picker still
  opens with a useful shortlist. Gems are MVP+1 because their copied text
  includes explanatory lines. Other
  PoE1 sources (influenced, crafted, veiled, eldritch, flasks, jewels, maps,
  currency, uniques) are outside the normal-equipment MVP.
- Fragments come from the **exact PoE2 table** (`data/catalogs/poe2.fragments.json`):
  every entry was proven shortest for its scope under G1 by the data-build
  solver. The target text is the advanced item-search text (ranged stats show
  `roll(min-max)`); normal display is presentation only. The runtime performs
  table lookup only; there is no live fragment search and no heuristic
  fallback. The oracle is line-scoped over the derived
  vendor/stash corpus, and the table is strict: zero foreign modeled or
  captured-safety lines. The oracle corpus includes both plain copy text and
  advanced `roll(min-max)` forms. Desecrated item affixes, implicit-only base
  families, all runes (including special/transformative and Legacy), Soul
  Cores, Idols, Abyssal Eyes, and bonded effects are modeled; unique-only text,
  flavour, rare names, jewels, Congealed Mist, and the socket model remain
  unmodeled and are reported separately. The exact table comes from the
  ExileData 1.0.0.5.3 catalog and has 4705 expanded scopes (822 global
  patterns, 27 classes, 3313 class fragments, 0 unresolved).
  Regenerate with `matrix-solve`; a version mismatch fails the audit. Examples:
  `#% increased maximum Life` → `^\d.+d m.*fe$` (13), `#% increased Critical
  Damage Bonus` → `^\d.*al d.+u.$` (14), `Gain #% of Damage as Extra Fire
  Damage` → `^g.*-.*ir.+e$` (13), `#% of Damage taken Recouped as Life` →
  `f d.*n r.*e$` (12), and `#% increased Armour, Evasion and Energy Shield` →
  `-.*d a.+,` (9). The catalog/table audits check all scope entries with .NET
  Regex, captured-item modeled lines, simple/slot compiles, family flows, and
  class-pair pastes.
- `SearchBar` and `PickBreakdown` render the string and its parts. The bar
  shows the string with each quoted block underlined by role (class
  anchor grey, included mods blue, exclusions red), Copy with an optional
  `Copy on every change` in the header Options popover (stored in
  `poe-regex.auto-copy`; it only writes the clipboard after a user gesture, so
  loading the page never copies), and a
  budget bar where each block is a segment of its exact character cost
  (spaces included, so the segments sum to the `k / 250` count). Your picks
  lists them per slot in advanced (or `All gear` in simple), each with the
  fragment it compiles to on its own and its character count. With two or
  more picks an `Any of / All of` switch sets how they combine: any of is one
  `|` alternation (an item needs one); all of gives every pick its own block
  (an item needs each; per slot, each block is `": (other classes)|frag"`).
  Two slots of the same class still share one block, so all of falls back to
  any of there and the section says so. "None of" lists exclusions (each its
  own `"!…"` block; in advanced they apply to every slot, and `All gear`
  exclusions carry over). Identical exclusion fragments collapse to one
  block; a search cannot be both included and excluded. In All gear, **Also
  match Quality** adds `|lity:` to every positive block and a quality ruler
  segment; in Per slot it adds `|lity:` only to that slot's group blocks. Each
  Your-picks Quality row reports its character cost and stays removable. Mods/tiers that
  compile to the same query share one selection: the active one carries the
  chip, the others stay visible as `covered` with a `⇄` switch button. Picks
  that cover more than one numeric value take `min` and `max` values;
  requested bounds normalize to the pick's natural span (natural/no-op bounds
  render empty; out-of-span bounds clear from state/input/label, including on
  restore; a blocked or no-op input resets to the effective value). A
  family pick keeps its family identity and attaches the filter, with
  filter-aware tier marks and counts. Exact/up name picks stay exact in the
  picker and keep their affix label while carrying range metadata; an exact
  name pick adds a
  separate range requirement for a
  single pick or All-of (including All gear, where range metadata is
  preserved so clearing the filter returns to the name), and a legacy exact
  name pick without range metadata gains those ids on the first filter (as do
  reconstructed/imported exact and up name picks). The
  optimizer may collapse a uniquely clamped name+min span to the shorter
  numeric-only range; in a multi-pick Any-of that canonicalizes the pick to
  the range term. A non-unique
  Any-of compound pick hides the numeric controls and
  shows `exact name + min needs All of or one pick` instead of silently
  dropping the filter; restore/import keeps the pick, shows a visible review
  warning, preserves the original snapshot as a backup, and compilation fails
  closed. Mixed same-family Any-of picks with different representations (for
  example Fox-or-better names plus Falcon-or-better range) canonicalize to one
  tier union in raw and optimized compiles. All-of is
  legal only when one item can satisfy every pick: same-family picks must
  intersect in tiers/values (for example Gloves `Polished` + `Burnished` is
  illegal), so the picker blocks incompatible adds and value edits, compound
  tier/family/up edits roll back atomically instead of dropping picks or
  clearing All-of mode, the All-of switch is disabled with a reason and the
  breakdown shows the refusal inline, restore/import keeps conflicting picks
  with a visible warning and backup instead of dropping them, and the
  compiler emits no query. An up
  name set's equivalent-range detail reflects its active filter. A single
  fixed value (`+1 Skills`, one fixed tier)
  hides both. Integer stats accept whole numbers, and decimal stats keep the
  game's displayed precision. For a range pick the range is compiled into
  the same quoted fragment as the family text, so it targets the first roll
  and cannot be satisfied by a range endpoint in `roll(low-high)`. Hovering a
  block, segment, pick, or section highlights the matching parts. Tier picks
  use one combined range fragment when the exact/up span cannot match another
  tier; overlapping exact tiers use the affix name and overlapping up tiers
  use the exact name set. A single-value family keeps the shorter affix-name
  form. Same-family exact tiers coalesce
  into one range chip, and a full-family range uses the family label, so
  four exact tiers, “Stallion’s or better”, and the family pick are the same
  search. Exact toggles one tier: on a covered tier it splits/trims the
  range/up/family around it, on an excluded tier it clears the exclusion,
  and on an unselected tier it adds exact. Exclude is the only tier action
  that creates exclusions. The up button is anchor-only: the anchor undoes
  its up pick, a covered up tier makes that tier the new anchor and drops
  the old lower part unless it is separately picked, a partial suffix is
  replaced by one up pick, and a family/range-covered suffix shows a hint
  instead of being rewritten. Every selected tier shows `✓` — explicit exact,
  range-covered, and up-covered alike; `+` is only for an unselected tier,
  and `⇄` only for a genuine covered claim where clicking switches to that
  tier. `−` belongs to exclude only. Range tiers keep the plain `range` note,
  up-covered tiers keep `≥ covered`, and the range `≥` button is a normal add
  action with a range title. Hovering or focusing an action tints the affected
  row and the family status ("x picked", "covered", "excluded") and shows a
  plain inline hint (`+ add`, `− remove`, `⊘ exclude`, `⇄ switch`/`replace`)
  on the row with the action. No badges, rings, or underlines. All tiers picked
  individually stay a range until the family row converts them to the
  family pick. The pick row shows the explicit range (for example
  `20–35% increased Movement Speed`); a legacy name-up row shows the compact
  equivalent range (`= 20–35% increased Movement Speed`). Family rows expand
  and collapse in one click even when a search auto-expanded them. All-gear
  Movement Speed lower-tier picks stay bounded to their chosen tiers rather
  than widening to the full family. A range pick marks
  its first tier as the anchor (`✓`, picked) and its other tiers as `⇄`
  range-covered; the up button shows a range state instead of looking like a
  plain add. Cross-slot ranges
  union only when the extra span does not exist for the narrower class.
  Clicking a slot name focuses it. Over budget, the full string stays, the
  count turns red, the bar marks the 250 limit, and copy stays enabled.
- `SavedPicksMenu`: `Saved picks` saves the current picks under a name
  (modes, classes, picks, match mode and minimums; never test items) in the
  current game's `poe-regex.saved-picks.v2.<game>` key, loads one back, or
  deletes one, each with a one-step undo. Workbench state uses
  `poe-regex.workbench.v2.<game>`. Legacy PoE2 keys (`workbench.v1`,
  `saved-picks.v1`, and the pre-rename `recipes.v1`) are still read as a
  one-release fallback and are not deleted. Share links carry the game id.
  Reset clears only the current game. `Copy share link` copies
  `/#r=<token>`, the picks as deflated, base64url JSON (`SnapshotCodec`; a
  few hundred characters).
  Opening a link replaces the picks, keeps the backpack, saves any earlier
  picks as a "Before shared link" entry first, clears the fragment, and says
  so in a dismissible notice. A same-tab `#r=` fragment applies without a
  reload. Any external workbench write freezes the other tabs; a shared link
  gets a specific handoff dialog, ordinary edits get a generic one. The frozen
  tab saves its own picks, blocks further workbench writes, and
  offers a hard reload so it cannot overwrite the newer state. Automatic
  backups are skipped when an identical saved pick already exists. Links and
  saved picks are untrusted:
  A restore with conflicting or impossible picks is non-destructive: the
  original snapshot is auto-backed up under Saved picks, a banner explains
  each issue and keeps every pick for review, and the banner offers an
  explicit backup action. Import previews show the same review warning before
  apply. `SnapshotValidator` rejects missing or blank strings, null list entries,
  out-of-range minimums, unknown slots, unknown versions and implausible
  counts, and decoding also rejects tokens past the length cap or more than
  64 KB of JSON. Saved picks that fail the check are skipped on load. The
  saved-picks dialog traps focus and restores it to the opener; share URLs
  longer than 8,000 characters are refused with a “save your picks instead”
  message.
- Per-scope and combined optimization: the stored chip and saved pick describe
  the user's intent; the final query may use an equivalent shorter
  representation. `CompilePicksOptimized` picks the shortest proven form for
  every selection shape (single, disjoint, family, `≥`, min/max, Any/All,
  All-gear/global, per-slot and restored picks): overlapping exact/up tiers
  keep names, uniquely clamped name+min collapses to a numeric-only range, a
  filter covering the whole tier is dropped, safe any-of tiers union to one
  range, All-gear ranges may use compact bounded global forms derived
  from the proven global family fragment (for example
  `^(15|[23][05]).*v.+eed$`), and two-placeholder `Adds # to #` ranges reuse
  a proven shape/family tail (`Adds \d\d.*p`, `Adds \d\d.*si.*ks`) instead
  of the full mod text. Precomputed `RangeFragments` are already compacted
  and used directly, avoiding first-click runtime compaction proofs for tier
  picks; `TierRangePlans` fill complete template unions so composed ranges
  stay shortest. Every alternative is proved against the
  catalog/vendor corpus and accepted only when strictly shorter. Representation
  caches resolve shortest picks independently of exclusions/keywords, and
  paste candidate sets and oracle probes are cached per pick shape. The
  Quality flag is part of the optimizer cache keys, and Quality-marked slots
  get Quality-line oracle probes. The combined
  paste optimizer searches the top per-scope candidates across slots (exact
  enumeration for small pastes, an eight-prefix beam for large ones) and
  accepts a shorter result only when the final-query oracle agrees with the
  standard composed query on synthetic per-slot catalog items (every tier at
  high rolls, low rolls too when a filter is present, plain, all-pick, and
  Quality probes); otherwise it falls back to
  the standard query. Restoring saved workbench state, saved picks, share
  links, undo, and the
  import preview migrates old default exact/up tier ranges to the current
  exact form in class and All-gear scopes; user custom ranges are preserved
  and no-op/out-of-span bounds clear.
- The assemble dialog disables what can't be built instead of only warning
  after the fact (`ItemRules.CanAdd`, same rules as `Validate`): Normal
  disables the whole mod list and the search (the list dims; Save still
  works — a modless Normal item is assemblable), Magic caps each
  generation at 1, Rare at 3, and a chosen family or catalog group (e.g.
  belt flask life vs mana recovery) locks its siblings; chosen mods stay
  listed with their `+` grayed so the list never shifts while assembling.
- Item cards (tooltip, import preview, assemble preview) show mods in the
  game's order: implicits, then prefixes, then suffixes — stable within a
  kind (`ItemDisplay`).
- Mod picking compiles what it says: a plain family pick keeps the stat-text
  fragment (matches every tier); an exact tier pick uses its quoted affix
  name when the roll span overlaps another tier, otherwise the shorter proven
  exact range or name; `↑` uses the exact name set when a range would also
  match a worse tier, otherwise the shorter range or name set (All-gear
  union picks use the same non-overlap rule and compact bounded global
  ranges). The stored pick stays the intent; an equivalent shorter query may
  be emitted by the optimizer. Tier order is RePoE `required_level` — the UI
  never shows
  game tier numbers (the game's own numbering is not derivable from data).
  One limitation is inherent to text matching: when two affixes share a
  stat line's text (e.g. the hybrid phys%+accuracy prefix and the pure
  accuracy prefix share the accuracy line), any fragment of that line
  recalls both — a single quoted term cannot require two different item
  lines, so hybrid picks match either affix. Leaving it as is was a
  maintainer call (the alternatives — quoted AND terms or multi-line range
  pinning — were reviewed and parked; single-line numeric range pinning ships
  as one combined family+range fragment).
- Item matching for highlight/dim and tooltip verdicts runs on the item's
  full copied advanced description: the `Item Class:` line, parsed/mapped
  lines, and the `{ … Modifier "Name" (Tier: n) — tags }` captions — the
  captions are where the game matches affix-name queries, so the lab agrees
  with an in-game `snowy` search; builder-assembled items get reconstructed
  captions too (without tier/tags, which the catalog does not carry). It
  engages only once the active scope has mods picked.
- `Services/PersistenceService.cs` — localStorage for the workbench and saved
  picks, behind an `IShareStore`-style seam. Workbench loads and saved picks
  are checked by `SnapshotValidator`; share links are `SnapshotCodec`
  fragments; short links and accounts are future work (see the workplan).
- `functions/_middleware.js` — Pages host guard: the bare project host
  redirects to `renlys.tools`, and branch/hash hosts require the preview
  router's secret header. `wwwroot/_routes.json` makes the guard run on every
  path.
- `wwwroot/js/clipboard.js` — `navigator.clipboard` with textarea fallback.
- `wwwroot/js/focus.js` — keeps Tab inside the Saved picks dialog.
- `wwwroot/js/tab-sync.js` — cross-tab workbench freeze and share-link handoff.
- `wwwroot/js/tooltip.js` — flips/clamps the pinned item tooltip inside the
  viewport after each render.

Engine-facing logic lives in `src/PoeRegex.Web.Core` (`EngineService`,
`ModSearch`, `ModFamilies` (family/tier grouping + union display),
`WorkbenchState`, `ItemTextParser`, `ItemMatcher`, `TestItem`,
`Persistence`) so it is unit-testable without a browser.

## Known limitations

Acceptance criteria and current measurements:
[`docs/ACCEPTANCE.md`](../docs/ACCEPTANCE.md).

- Backpack dimensions are 12×5. Footprints are the maintainer-confirmed table
  in `ItemFootprints` (belts 2×1, buckler 2×2, armour shields 2×4, 1H mace
  2×3, wands 1×3, staves/spears 1×4, standard armour/accessories); unlisted
  classes use a flagged 1×3 Unknown fallback.
- Multi mode ends in ONE combined stash paste (anchor + per-slot exclusion
  groups, whole-text OR-in-group / AND-across-groups); per-slot queries stay
  in Advanced. Same-class slots merge (union); exclusions apply globally.
  Membership is derived: a slot joins the group as soon as it has any
  wanted/unwanted chips; clicking a slot only moves the editing focus.
- The derived catalog ships explicit prefix/suffix affixes, Abyss desecrated
  prefixes/suffixes, implicit-only base families, and corrupted enchantments,
  and renders some internal shorthand forms; the importer maps advanced range
  forms exactly, with fuzzy fallbacks only for unmatched wording. Desecrated families
  stay in the normal Prefixes/Suffixes columns with a green `<faction>` tag
  (for example `Amanamu`) after the family row label; implicit families sit in
  a dedicated **Implicits** section above the columns with a muted-blue
  `<Implicit>` tag; corrupted families sit below them in a **Corrupted**
  section with a muted-red `<Corrupted>` tag. None of these sources is in the
  default common shortlist; they appear when searching or after **Show all**.
  Implicit and corrupted families are scope-only: lines already covered by a
  normal/desecrated/implicit family on the same class are not duplicated.
  The builder allows at most two corrupted enchantments; game implicit lines
  stay quiet on import. All gear merges families that share the same
  normalized stat pattern and shows the merged tier's roll alternatives;
  per-slot rows keep the class's concrete roll. Desecrated tiers that share a
  pattern collapse into one row while range-specific strings are deferred.
  Runes (including special/transformative and Legacy), Soul Cores, Idols,
  Abyssal Eyes, and bonded effects are modeled as a separate Augments source;
  jewel affixes, Congealed Mist, and the socket model remain unmodeled. The export's `crafted`
  prefix/suffix records are PoE1 leftovers and are excluded; actual PoE2
  crafted mods are jewel-only in domain `misc`. Imports resolve by bracket
  ranges and header names, so a line with neither (and no plain-text match)
  shows as ambiguous (`+N`)
  rather than asking — the grouped family/tier pickers cover that surface for
  the builder and picker.
- Text before an item's `Item Class:` line is paste noise (the game's copy
  can open with a stray blurb such as a lowercase `sockets`): the parser
  drops it instead of showing it as a base-stat line. Text with no
  `Item Class:` is parsed as one item; all lines are base lines.
- Each pick that covers more than one numeric value has min and max boxes.
  The range compiles into the same combined fragment as the family text, so
  it targets the first roll; the boxes sit next to the pick's cost. A single
  fixed value (one fixed tier or `+1 Skills`) shows neither box; adding a
  filter to an exact name pick keeps the name with range ids attached (and
  clearing it returns to the name), while a legacy pick without range ids
  gains them on the first entry. The optimizer collapses a uniquely clamped
  span to numeric-only range. A tier-up range can be narrowed without adding
  a separate block.
- Publish is the unoptimized interpreter build (25 MB `wwwroot`); browser AOT
  needs the `wasm-tools` workload (requires sudo to install).
