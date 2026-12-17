# RePoE data sources

This repository consumes a deliberately small, manifest-backed slice of the
public RePoE exports. The inventory below is enforced by
`dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- data-audit --check`; the
machine-readable source of truth is
[`data/repoe.manifest.json`](../data/repoe.manifest.json).

## Exports

| Export | URL | Use |
|---|---|---|
| PoE2 game data | <https://repoe-fork.github.io/poe2> | Catalog, corpus, exact table |
| PoE1 game data | <https://repoe-fork.github.io> (index: `poe1.html`) | Normal-equipment catalog, corpus, exact table |
| PoB data | <https://repoe-fork.github.io/pob-data/poe2> | Reference only; not read by the build |

The PoB export is **not shipped or read by the build**. Augment effects come
from RePoE `augments.json`. `ModRunes.json` is a non-minified duplicate of a
mapped export and is classified `known-unused` in the manifest.

## PoE1 files

### Used

| File | Read by `Poe1CatalogBuilder` | Purpose |
|---|---|---|
| `mods.min.json` | yes | Mod text, generation type, domain, spawn weights |
| `base_items.min.json` | yes | Base names, classes, implicits, properties |
| `item_classes.min.json` | yes | Item class ids and display names |
| `mods_by_base.min.json` | yes | Base/tag-set to mod mapping |
| `stat_translations.min.json` | no | Stat text reference for other pipelines |
| `stat_value_handlers.min.json` | no | Value handler metadata |
| `stats.min.json` | no | Stat ids referenced by mods |

The PoE1 root export publishes generated index pages (`poe1.html`) rather than
a browsable directory tree; `data-audit` reads that index. All 90 entries are
classified (`used`, `known-unused`, or `not-relevant`). The current PoE1
3.30.0.6 snapshot pins all seven `used` files; the builder reads four of them.

### Secondary source

When RePoE lags a patch, `poe1-fetch --source exiledata --version <patch>`
uses the compatible [ExileData](https://exiledata.dev) export
(<https://data.exiledata.dev/poe1/>). ExileData publishes the same game-client
files in the same shapes and supplies the four builder inputs. See
[`POE1-DATA-SOURCES.md`](POE1-DATA-SOURCES.md) for the source switch,
comparison, and move-back procedure.

Rebuild with:

```sh
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-fetch --source repoe --refresh
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-build
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-matrix --from-scratch
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-status --check --check-shortest
```

## PoE2 files

The current 1.0.0.5.2 catalog uses the ExileData secondary source; RePoE now
publishes 1.0.0.5. The 1.0.0.5.2 export changes `base_items.min.json`,
`mods.min.json`, `mods_by_base.min.json`,
`stat_translations/stat_descriptions.min.json`, `stat_value_handlers.min.json`,
and `stats_by_file.min.json`; the other three builder inputs are byte-identical.
The rebuilt catalog drops one covered augment effect, updates two desecrated
sword Ready Stance movement-penalty mods from increased to reduced penalty,
and regenerates the exact table and proof. The table below names the same nine
files in both exports. See
[`POE2-1.0-DATA-PREP.md`](POE2-1.0-DATA-PREP.md) for the class changes and
refresh checklist.

### Used

| File | Consumer | Purpose |
|---|---|---|
| `mods.min.json` | `CatalogBuilder` | Affix, implicit, corrupted and desecrated modifier records |
| `base_items.min.json` | `CatalogBuilder` | Base names, tags, implicits, requirements, properties |
| `item_classes.min.json` | `CatalogBuilder` | Item class ids, display names, categories |
| `mods_by_base.min.json` | `CatalogBuilder` | Authoritative base/tag to mod mapping |
| `stat_value_handlers.min.json` | `StatTextRenderer` | Stat value rendering |
| `stats_by_file.min.json` | `CatalogBuilder` | Stat text templates |
| `augments.min.json` | `AugmentCatalogBuilder` | Rune/Soul Core/Idol/Abyssal Eye effects by target |
| `stat_translations/stat_descriptions.min.json` | `CatalogBuilder` | Stat translations |
| `stat_translations/advanced_mod_stat_descriptions.min.json` | `CatalogBuilder` | Advanced mod translations |

### Secondary source

When RePoE lags a patch, `fetch --source exiledata --version <patch>`
uses the compatible [ExileData](https://exiledata.dev) export
(<https://data.exiledata.dev/poe2/>). ExileData publishes the same game-client
files in the same shapes and supplies the nine builder inputs listed above.
Verify the manifest and fetched snapshot with:

```sh
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- data-audit \
  --source exiledata --check --out /tmp/opencode/exiledata-audit.md
```

### Mapped but not used yet

`active_skill_types`, `ascendancies`, `audio`, `buff_visuals`, `buffs`,
`characters`, `cost_types`, `default_monster_stats`, `flavour`, `gem_tags`,
`keywords`, `skill_gems`, `skills`, `tags`, `tag_details`, `uniques`,
`world_areas`, plus the other `stat_translations/*` domains.

### Not relevant to this pipeline

`Art/`, `Metadata/`, and `passive_skill_trees/`; `base_items/` is the
per-base tree whose aggregate is already used.

`augments.min.json` is generated by RePoE's
`RePoE/parser/poe2/augments.py` from `SoulCores.dat64`,
`SoulCoreStats.dat64`, and stat descriptions. It is the authoritative source
for a rune's target category and rendered effect lines.

The catalog applies the same unique-only policy as base implicits and
corrupted enchantments: an augment family is kept only on classes where at
least one of its effect patterns is not already represented by a normal,
desecrated, implicit or corrupted family. All tiers of a kept family are kept
together. The filter is family-aware, not tier-row-by-tier-row, and also
deduplicates effects across augment families and types.

This pass covers all runes (including special/transformative and Legacy), 52
Soul Cores, 35 Idols, and 4 Abyssal Eyes. Target mapping covers every exported
target string, including `All Equipment`, `Weapon`, shields/bucklers/foci,
specific slots, and compound targets such as `One Hand Mace or Quarterstaff`.
After target mapping and duplicate removal, 613 target rows across 497 families
remain; the vendor/safety corpus still carries every raw augment line. DNT
placeholder runes and Congealed Mist are excluded.

Bonded effects are a separate `bonded` source with a Bonded tag. They are
Shaman-only in game, but the copied item text can contain `Bonded: … (rune)`,
so the picker can search them. The All-gear union merges the same effect
across target categories. Target labels stay in the data for class filtering
and dedup but are not shown in source tags in either view. The union applies
the same dedup rule across classes. Jewels and the socket model remain parked
for later passes.

## PoB files

`ModRunes.min.json`, `ModItem.min.json`, `ModJewel.min.json`,
`ModFlask.min.json`, `ModCharm.min.json`, `ModCorrupted.min.json`,
`ModIncursionLimb.min.json`, `ModItemExclusive.min.json`, `ModMap.min.json`,
`ModScalability.min.json`, `ModVeiled.min.json`, `QueryMods.min.json`,
`Bases/`, `Skills/`, `StatDescriptions/`, `Uniques/`, and
`TimelessJewelData/` are mapped in the manifest. No PoB file is used as a
build input or committed/embedded; duplicate and non-minified entries are
classified in the manifest rather than silently consumed.

## Sync procedure

```sh
# 1. Notice new/removed export files before fetching.
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- data-audit --check \
  --out /tmp/opencode/repoe-audit.md

# 2. Refresh all "used" files as one snapshot.
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- fetch --refresh

# 3. Rebuild the shipped artifacts.
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- build
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- corpus
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-solve --from-scratch \
  --prefer /tmp/opencode/poe2.fragments.previous.json \
  --timeout 60
```

`fetch` writes `data/repoe.snapshot.json` with the download date, byte sizes
and SHA-256 hashes. The snapshot is metadata; raw exports stay under
`data/raw/` and are gitignored.

The audit is available as a manual/weekly **data-audit** workflow. It is a
release-prep gate, not a PR-blocking network check.

The exact solver has a fail-closed per-pattern timeout and searches in
increasing length bands (48/96/160/250). A timeout fails the build with the
scope and pattern; it never falls back to an unresolved or current-only entry.
