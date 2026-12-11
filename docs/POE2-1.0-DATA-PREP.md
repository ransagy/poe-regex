# PoE2 1.0 data prep

_Last checked: 2026-12-11._

The 1.0.0 patch notes and the Full Release Item Filter Information are out, but
the RePoE and ExileData PoE2 datasets are still `0.5.5.10`. Treat 1.0 item
classes as pending until the catalog carries released bases for them.

## Sources

- Patch notes: <https://pathofexile2.com/community/post/683>
- Full Release Item Filter Information:
  <https://pathofexile2.com/news/1420>
- Passive tree export 1.0.0:
  <https://github.com/grindinggear/poe2-skilltree-export/releases/tag/1.0.0>
- RePoE PoE2 export: <https://repoe-fork.github.io/poe2/>
- ExileData PoE2 export: <https://data.exiledata.dev/poe2/>

The passive tree export is not consumed by this app; it is recorded here for
future build-planner work only.

## Confirmed item-class changes

- **Shield** splits into **Tower Shields**, **Crest Shields**, and **Targes**.
  Bucklers stay separate. All four are still shields for gameplay and offhand
  slot purposes.
- New released gear classes: **One Hand Swords**, **Two Hand Swords**,
  **Daggers**, and **Traps**. The raw export already carries singular ids such
  as `One Hand Sword`, `Two Hand Sword`, `Dagger`, and `TrapTool`; the catalog
  currently has no released bases for them, so they remain gated.
- New non-gear classes include **Coin** and **Pinnacle Keys**.
- The filter post also lists new bases, renamed items, removed items, and new
  skill/support gems. The next catalog refresh owns those.

## Already prepared

- `GameItemClasses.ShieldClasses` / `IsShield` recognize the legacy `Shield`
  id and singular/plural split ids.
- `ItemFootprints` gives every shield class the confirmed 2x4 footprint.
- `ItemClassGroups` places the split shields under Armour and `Traps` under
  Weapons.
- PoE1 slot filtering treats every shield alias as an offhand, never a weapon.
- The web-perf tools add a weapon/offhand class before measuring their pickers.
- The hourly watcher is unchanged: it still alerts only when GGG patch notes,
  RePoE, or ExileData change.

## Refresh checklist

1. Run `fetch --refresh` against the 1.0 export and inventory the new files:

   ```sh
   dotnet run --project tools/PoeRegex.Data.Build -- fetch --refresh
   dotnet run --project tools/PoeRegex.Data.Build -- data-audit --check \
     --out /tmp/opencode/repoe-audit.md
   ```

2. Confirm the catalog item-class list contains the shield split and the new
   weapon classes with released bases. Remove those ids from
   `GameItemClasses.NotInGame` only after the bases are present.
3. Check `TrapTool` versus `Traps` in the export and keep the alias that the
   picker and saved picks use.
4. Update the exact class-list expectations in `WebDataServiceTests`,
   `FootprintTests`, `SlotClasses` tests, and the class-scope UI tests.
5. Decide the legacy `Shield` compatibility path before shipping the data.
   Old workbenches, saved picks, and share links may still carry
   `ClassId = "Shield"`. Do not silently drop those picks. The per-slot variant
   model can expand one legacy Shield variant into Tower/Crest/Targe variants
   with the same picks, or the compiler can carry a grouped shield scope;
   either way the choice needs a round-trip test.
6. Rebuild the corpus and table, then run the normal release gates:

   ```sh
   dotnet run --project tools/PoeRegex.Data.Build -- corpus
   dotnet run --project tools/PoeRegex.Data.Build -- build
   dotnet run --project tools/PoeRegex.Data.Build -- matrix-solve --jobs 2 --timeout 60
   dotnet run --project tools/PoeRegex.Data.Build -- matrix-status --check --check-shortest
   dotnet test PoeRegex.slnx -c Release
   ./build.sh
   node tools/pwa-check/run.mjs --root out/web/wwwroot
   node tools/pwa-update-check/run.mjs --root out/web/wwwroot
   ```

7. Refresh the coverage and acceptance notes, including the new class counts
   and any dropped or renamed bases.
