# PoE2 1.0 data prep

_Last checked: 2026-12-11._

ExileData now publishes the full `1.0.0.1` PoE2 export; RePoE is still on
`0.5.5.10`. The catalog will be built from ExileData first and can move back
to RePoE when that export catches up.

## Sources

- Patch notes: <https://pathofexile2.com/community/post/683>
- Full Release Item Filter Information:
  <https://pathofexile2.com/news/1420>
- ExileData PoE2 export: <https://data.exiledata.dev/poe2/1.0.0.1/>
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

## Refresh checklist

1. Fetch and audit the 1.0 export:

   ```sh
   dotnet run --project tools/PoeRegex.Data.Build -- fetch \
     --source exiledata --version 1.0.0.1 --refresh
   dotnet run --project tools/PoeRegex.Data.Build -- data-audit \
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
   dotnet run --project tools/PoeRegex.Data.Build -- build
   dotnet run --project tools/PoeRegex.Data.Build -- corpus
   dotnet run --project tools/PoeRegex.Data.Build -- matrix-solve --jobs 2 --timeout 60
   dotnet run --project tools/PoeRegex.Data.Build -- matrix-status --check --check-shortest
   ```

6. Run the compatibility checks. Old snapshots and share links carrying
   `Shield` must restore as the three split variants; old raw query strings may
   fail closed with diagnostics, never silently broaden.
7. Refresh coverage/acceptance notes and the provenance/source docs. Then run
   the normal release gates: full suite, `build.sh`, PWA checks, perf, tier
   matrix, preview, and deploy with approval.
