# PoE2 1.0 data prep

_Last checked: 2026-12-11._

ExileData now publishes the full `1.0.0.2` PoE2 export; RePoE is still on
`0.5.5.10`. The catalog is built from ExileData 1.0.0.2 and can move back to
RePoE when that export catches up.

## Current build

The 1.0.0.2 catalog has 27 playable classes and 2,393 mods. The exact table
has 823 global patterns, 27 classes, 3,315 class fragments, and 0 unresolved
scopes; the matrix proof covers 4,708 scopes. The four graduated classes have
the expected mod coverage; Claw, Flail, One Hand Axe, and Two Hand Axe have
zero in-game mods. The vendor corpus has 34 classes and 139,207 lines. The
four shield classes and Buckler share the shield augment family as described
below.

1.0.0.2 is a corrective export. Freeze Buildup, Flammability Magnitude, and
chance to Shock no longer carry the bogus `default` spawn tag: those nine
normal mods now apply only to Wands and Staves. The Talisman Flammability
implicit and the Soul Core of Tzamoto Freeze augment become visible on the
classes that previously relied on the over-broad normal families, adding two
catalog mods.

## Sources

- Patch notes: <https://pathofexile2.com/community/post/683>
- Full Release Item Filter Information:
  <https://pathofexile2.com/news/1420>
- ExileData PoE2 export: <https://data.exiledata.dev/poe2/1.0.0.2/>
- Passive tree export 1.0.0:
  <https://github.com/grindinggear/poe2-skilltree-export/releases/tag/1.0.0>
- RePoE PoE2 export: <https://repoe-fork.github.io/poe2/>

The passive tree export is not consumed by this app; it is recorded here for
future build-planner work only. The item filter post is the class/base
cross-check for the catalog refresh.

## Confirmed item-class changes

- **Shield** splits into **Tower Shields**, **Crest Shields**, and **Targes**.
  Raw catalog ids are `TowerShield`, `CrestShield`, and `Targe`. Bucklers stay
  separate. All four are still shields for gameplay and offhand purposes.
- Four gated classes are now in game: **Dagger**, **One Hand Sword**,
  **Two Hand Sword**, and **TrapTool** (displayed as Traps).
- **Claw**, **Flail**, **One Hand Axe**, and **Two Hand Axe** remain gated.
  ExileData marks their raw bases `released`, but the maintainer confirms they
  are still not player-available in 1.0. The maintainer list wins.
- New non-gear classes include **Coin** and **Pinnacle Keys**.
- The filter post also lists new bases, renamed items, removed items, and new
  skill/support gems. The next catalog refresh owns those.

## Confirmed footprints

| Class id | Cells |
|---|---|
| `TowerShield` | 2x4 |
| `CrestShield` | 2x3 |
| `Targe` | 2x3 |
| `Dagger` | 1x3 |
| `One Hand Sword` | 2x3 |
| `Two Hand Sword` | 2x4 |
| `TrapTool` | 2x2 |
| `Warstaff` | 2x4 |

The legacy `Shield`, spaced/plural shield aliases, and the old unreleased
classes keep their existing fallbacks. Do not add confirmed footprints for
Claw, Flail, or axes while they remain gated.

## Augment targets

The 1.0 export uses these targets:

- `Shields` and `Other Shields` mean the armoured shield classes
  (`TowerShield`, `CrestShield`, `Targe`).
- `Parrying Shields` means `Buckler`.
- `Shields and Bucklers` means all four.
- `Sword` means both sword classes.

`AugmentCatalogBuilder.BuildTargetMap` derives these from released base tags
and `GameItemClasses.IsInGame`, so gated axes/claws/flails cannot leak into
`Weapon`, `Martial Weapon`, or `Armour`.

## Already prepared

- Raw shield ids, corrected footprints, and picker grouping.
- Data-driven augment shield/sword targets.
- Legacy `Shield` migration: a restored Shield variant expands into the three
  split variants with the same picks, and Shield entries in class scopes expand
  the same way. The paste composer merges identical-pick variants back into one
  class group. If the catalog still has `Shield`, nothing migrates.
- PoE2 ExileData fetch and manifest audit:
  `fetch --source exiledata` and `data-audit --source exiledata`.
- The web-perf tools select a class before measuring classless weapon/offhand.

## Known 1.0 gaps

- The synthetic six-slot life builds in the StringBudget tests now compile to
  293/318/365 characters because 1.0 uses three-digit life tiers. The UI's
  over-budget warning is the intended behavior; the old 250-character guarantee
  does not hold for those contrived states.
- Query import fails closed for a few 1.0 range forms that are not in the plain
  unfactored reverse table yet, including the Thorns range family. The importer
  reports a diagnostic instead of broadening the query.
- The `MinCapable` precompute was regenerated with an in-tier probe, so normal
  tiers keep their min-value control; verify it in the final table.

## Refresh checklist

1. Fetch and audit the 1.0 export:

   ```sh
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- fetch \
     --source exiledata --version 1.0.0.2 --refresh
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- data-audit \
     --source exiledata --check --out /tmp/opencode/exiledata-audit.md
   ```

2. Remove only `Dagger`, `One Hand Sword`, `Two Hand Sword`, and `TrapTool`
   from `GameItemClasses.NotInGame`. Keep Claw, Flail, One Hand Axe, and
   Two Hand Axe gated.
3. Confirm the catalog item-class list contains the shield split and the four
   new classes with released bases. The `data-audit` report surfaces gated
   classes with released raw bases for maintainer review.
4. Update the exact class-list expectations in `WebDataServiceTests`,
   `FootprintTests`, `SlotClasses` tests, `AugmentTests`, and the class-scope
   UI tests. Update the real-catalog anchor tests from `Shield` to the new
   classes.
5. Rebuild the catalog, corpus, and exact table, then run the proof:

   ```sh
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- build
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- corpus
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-solve \
     --prefer /tmp/opencode/poe2.fragments.main.json --timeout 120
   dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-status --check --check-shortest
   ```

   The `--prefer` stability pass reuses a still-valid old fragment and skips
   the exact search for it. This matters for the 1.0 Sceptre "Allies in your
   Presence Regenerate # Life per second" family, which is expensive from
   scratch. Omit `--jobs` to use the machine's processor count. `matrix-table`
   computes the min-capability precompute from the exact table being written
   in the same pass; still rebuild with `--no-incremental` before standalone
   proof/tests so embedded resources match the regenerated data.

6. Run the compatibility checks. Old snapshots and share links carrying
   `Shield` must restore as the three split variants; old raw query strings may
   fail closed with diagnostics, never silently broaden.
7. Refresh coverage/acceptance notes and the provenance/source docs. Then run
   the normal release gates: full suite, `build.sh`, PWA checks, perf, tier
   matrix, preview, and deploy with approval.
