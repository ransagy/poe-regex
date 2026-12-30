# Release prep checklist

Use this for every catalog, corpus, solver, or web release. The goal is one
reviewable path from a branch to production, with the proof and performance
evidence regenerated from the branch being merged.

This is an internal maintainer/CI gate, not a PR artifact. PRs contain only
the code/docs change and its tests; local reports, proof/status outputs, perf
logs, and PWA output are never committed, attached, linked, or pasted into a
PR.

Do not merge until every applicable gate is green. Do not run
`deploy-production` without explicit approval for that deployment; merging to
`main` runs CI and previews only.

## Release vocabulary

Use these phrases consistently:

- **“merge it”** — merge the approved release candidate; do not deploy.
- **“deploy current main”** — deploy production from the current `main`
  commit without merging anything else.
- **“release it”** — merge the approved release candidate, run the full
  post-merge checklist, deploy that `main` commit to production, verify
  `build-info.json` and the live app, and record the deployed commit. It does
  **not** include tagging or publishing a CLI/GitHub release, merging
  unrelated PRs, or skipping a failed gate. Stop and report if any gate
  fails.

## 1. Provenance and scope

- [ ] Confirm every new PoE2 mod family is PoE2 data.
  - Check exact ids against PoE1 RePoE when an id looks like a legacy/master
    craft.
  - A mod needs a positive PoE2 reference: `mods_by_base`, positive spawn
    tags, a base `implicits` link, or another explicit PoE2-only source.
  - Do not infer a normal-equipment category from a bare domain label
    (`crafted` is PoE1 legacy in the current export).
- [ ] Run the RePoE inventory audit and classify any new export file before
  using it:

  ```sh
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- data-audit --check \
    --out /tmp/opencode/repoe-audit.md
  ```

- [ ] Record the raw `dataVersion` and the affected item classes.
- [ ] Update the coverage backlog and any changed limitations in
  [`WORKPLAN.md`](WORKPLAN.md), [`IMPORT.md`](IMPORT.md), and
  [`EXACT-TABLE.md`](EXACT-TABLE.md).
- [ ] If the change is not PoE2 data, stop and remove it rather than adding a
  manual mapping.
- [ ] For PoE1 changes, confirm the `poe1` manifest export, the pinned
  `data/poe1.snapshot.json`, and the `poe1` safety/corpus artifacts are
  classified and current.

## 2. Data rebuild

Run only when the catalog, vendor/safety corpus, or solver changed.

- [ ] Save the target branch's table for the diff:

  ```sh
  git show origin/main:data/catalogs/poe2.fragments.json \
    > /tmp/opencode/poe2.fragments.main.json
  ```

- [ ] Rebuild the catalog/corpus if their inputs changed:

  ```sh
  ./tools/data-build.sh build
  ./tools/data-build.sh corpus
  ```

  `tools/data-build.sh` runs the tool with `--configuration Release` (or set
  `DOTNET` to the desired SDK path); the heavy matrix commands reject Debug
  builds. For a full RePoE refresh, first run
  `dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- fetch --refresh` and
  regenerate all raw inputs together; do not mix a new file with the previous
  snapshot. The manual **data-audit** workflow is the remote check; the local
  command above remains the release gate.

- [ ] Regenerate the exact table with a stability pass against the shipped
  table. Omit `--jobs` to use the machine's processor count (or pass an
  explicit value when memory is constrained):

  ```sh
  ./tools/data-build.sh matrix-solve \
    --prefer /tmp/opencode/poe2.fragments.main.json \
    --timeout 60
  ```

  `matrix-table` now also regenerates the precomputed exact tier ranges
  (`RangeFragments`), composable tier plans (`TierRangePlans`, including
  compact proven contiguous-union values), and the min-capability precompute
  from the exact table being written in the same pass. To update an existing
  table without re-solving, run:

  ```sh
  ./tools/data-build.sh tier-ranges
  ```

  Use `--from-scratch` only when the solver, grammar, or corpus changes, not
  for an ordinary catalog refresh; multi-line patterns can otherwise produce
  a line-crossing fragment that the query shape validator rejects.

- [ ] Re-embed the regenerated table and prove it from a fresh build:

  ```sh
  dotnet build tools/PoeRegex.Data.Build --configuration Release --no-incremental
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-proof \
    --check --out docs/CANDIDATE-PROOF-poe2.json
  ```

  The proof oracle reads the table embedded in the build, so a proof run
  before this rebuild can miss shorter candidates. Force the rebuild with
  `--no-incremental` after regenerating data files; incremental builds can
  reuse a stale embedded table. CI rebuilds automatically; the local check
  must do the same.

- [ ] Verify the PoE2 proof/status:

  ```sh
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-status \
    --check --check-shortest
  ```

  Required: `stale: false`, `shortestProven: true`, `proof.failed: 0`.

- [ ] For PoE1 data changes, refresh the upstream export, rebuild, and verify:

  ```sh
  # Use --source exiledata only while RePoE lags the live patch.
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-fetch \
    --source repoe --refresh
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-build
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-matrix --from-scratch
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- poe1-status --check --check-shortest
  ```

  When switching between RePoE and ExileData, run `poe1-compare` against the
  previous catalog and review the diff before committing.

  Required: 1,584 scopes, 0 unresolved, `stale: false`, `shortestProven: true`,
  `proof.failed: 0`. Sync the checked-in web copy and verify it:

  ```sh
  sh tools/sync-poe1-data.sh
  dotnet test tests/PoeRegex.Data.Build.Tests/PoeRegex.Data.Build.Tests.csproj \
    -c Release --filter FullyQualifiedName~Poe1WebCopyTests
  ```

  `build.sh` also syncs the published copy, so a stale `web/wwwroot/data/poe1`
  file cannot ship; the test keeps the committed copy honest for local runs.

## 3. Fragment diff report

Keep the report outside the repository; the shipped table and proof remain the
source of truth.

- [ ] Generate the report with fragment lengths and deltas:

  ```sh
  python3 tools/fragment-diff/run.py \
    --old /tmp/opencode/poe2.fragments.main.json \
    --new data/catalogs/poe2.fragments.json \
    --reason "advanced oracle forms; catalog lines added" \
    --out-md /tmp/opencode/fragment-diff.md \
    --out-json /tmp/opencode/fragment-diff.json
  ```

- [ ] Review every changed scope. The report separates changed, new, and
  removed patterns for global and class scopes. Changed rows list the old/new
  fragment, both lengths, and the delta; new and removed rows list only the
  side that exists.
- [ ] Explain every changed or removed scope locally. No unexplained forced
  changes.
- [ ] Keep the full report outside the repository and outside the PR. Do not
  commit, attach, link, or paste it; it is a local/CI release gate only.

## 4. Compatibility, saved picks, and round-trip

Run on **every** release, even when the catalog, pick schema, share codec, or
query import did not change.

- [ ] Keep the previous shipped release fixtures under
  `tests/PoeRegex.Web.Tests/Fixtures/Compatibility/`: workbench and saved-pick
  JSON, share tokens, and sample query strings. Never regenerate them from the
  branch under test.
- [ ] Run the compatibility and round-trip tests:

  ```sh
  dotnet test tests/PoeRegex.Web.Tests/PoeRegex.Web.Tests.csproj -c Release \
    --filter "FullyQualifiedName~CompatibilityTests|FullyQualifiedName~RangeQueryRoundTripTests|FullyQualifiedName~QueryRoundTripTests"
  ```

- [ ] Confirm old snapshots restore and recompile; retired mod ids are dropped
  and reported, never compiled as internal ids.
- [ ] Confirm legacy default exact/up tier range picks migrate to the current
  exact name/name-set/range form on restore, while user min/max filters and
  custom ranges are preserved.
- [ ] Save the current picks, clear them, and reload; confirm the same query
  and match semantics. Do the same through an old share token from
  `Fixtures/Compatibility/`.
- [ ] Import a current factored range query and its pre-factoring form; both
  must apply to the same picks and recompile to the current shortest query.
  Confirm an oversized share link fails closed while saved picks still load.
- [ ] Confirm old query strings either reconstruct or fail closed with
  diagnostics; a retired fragment must not be reinterpreted as a different
  mod silently.
- [ ] If the snapshot schema changed, test an older cached client: it must
  reject or visibly degrade instead of silently broadening a tier range. Open
  one old and one new share link in the preview after a hard reload.

## 5. Tests and proof

- [ ] Run the full suite in Release:

  ```sh
  dotnet test PoeRegex.slnx -c Release
  ```

- [ ] Confirm the counts in [`WORKPLAN.md`](WORKPLAN.md) match the run.
- [ ] Confirm `BrowserSupportTests` matches the shipped .NET runtime: required
  Wasm probes, runtime browser API preconditions, fallback panel, and the
  documented browser minimums in `web/browser-support.json`. Any runtime drift
  must update the boot gate, panel, docs, and browser checks together; verify
  any new frontend CSS/JS/HTML API against that floor or bump the floor.
- [ ] Update the docs that describe the change in the **same PR**: status and
  evidence in [`WORKPLAN.md`](WORKPLAN.md), acceptance notes in
  [`ACCEPTANCE.md`](ACCEPTANCE.md), and behavior notes in
  [`DESIGN.md`](DESIGN.md) or the relevant scope doc. Do not merge code with
  stale status/counts and defer the sync to a doc-only follow-up PR.
- [ ] For common-shortlist changes, run `common-picks --check` and confirm
  the `ci` workflow's **Verify common picks** step is green.
- [ ] Confirm new regression tests fail on the base branch and pass on the
  change branch.
- [ ] Confirm CI `test` and the Cloudflare Pages preview are green.
- [ ] For exact-table changes, confirm the matrix/proof/status artifacts were
  regenerated together. For PoE1, run `poe1-fetch --source <repoe|exiledata>
  --refresh` (if the upstream export changed), `poe1-build`,
  `poe1-matrix --from-scratch`, and `poe1-status --check --check-shortest`.
  If the source changed, run `poe1-compare` against the previous catalog.

## 6. Web build and PWA

Run when the web app, shell, service worker, or data/table changed.

- [ ] Build the deployed shape:

  ```sh
  ./build.sh
  ```

- [ ] Smoke the new scope/variant flows: All gear class include/exclude and
  clear; Per slot start empty, add a weapon/offhand class, add a second class,
  switch between them, remove down to empty, and confirm the combined paste
  and reload/share round-trip.

- [ ] Run the browser-support and PWA checks:

  ```sh
  node tools/browser-support-check/run.mjs --root out/web/wwwroot
  node tools/pwa-check/run.mjs --root out/web/wwwroot
  node tools/pwa-update-check/run.mjs --root out/web/wwwroot
  ```

  Required: supported boot works; missing final Wasm exception handling,
  missing SIMD, unavailable WebAssembly, Blazor script load failure, runtime
  startup failure, and timeout all show the supported-browser fallback without
  rendering the app (and capability failures never request Blazor). Manifest
  and installability have no errors, the worker controls the page after a
  reload, the cache has the shell, framework, and `/js/boot.js`, the offline
  reload boots, and an offline unsupported browser gets the capability panel
  without requesting Blazor. The update check covers the waiting worker,
  manual Update now/Later, automatic idle, a shared link opened while an
  update is waiting, focus/pageshow checks, BroadcastChannel and two-tab
  state, a **308 `/index.html` → `/`** shell redirect with a clean cache
  entry, a pre-gate shell recovering through an immediately activated worker,
  build-versioned CSS/JS in the HTML and precache manifest, and the update
  toast CSS after the switch.

## 7. Performance

Run on **every** release, and always after data/table size or web code changes.

- [ ] Run the release build with the same host and viewport as the baseline:

  ```sh
  node tools/web-perf/run.mjs --root out/web/wwwroot --runs 5 \
    --width 1920 --height 1080 --out /tmp/opencode/perf-current.json
  ```

- [ ] Compare p50/p95 and long tasks with a baseline build from `origin/main`.
  A material p50 regression blocks the merge; a single host/GC outlier is
  recorded, not hidden.
- [ ] Check advanced picks, bulk add, import parse, explain, builder open, and
  the 10-slot paste update against [`ACCEPTANCE.md`](ACCEPTANCE.md).
- [ ] Run the tier matrix (first/middle/last tier per class/family, exact and
  `≥`):

  ```sh
  node tools/web-perf/tier-matrix.mjs --root out/web/wwwroot \
    --out /tmp/opencode/tier-matrix.json --max-ms 500
  ```

  Required: `errors: 0` and worst action under 500 ms. Review the slowest
  entries; a repeatable regression above 500 ms blocks the merge.
- [ ] Run the targeted first-pick matrix: first family/exact/“or better”,
  post-first exact, post-first disjoint families, and a fresh advanced
  class-scoped resistance `≥` pick; repeat at 4× CPU throttling. No
  consistent p50 regression or >200 ms long task is allowed.
- [ ] Optional: run the manual **web-perf** workflow for a CI-host sample.
  It uploads the JSON/log and writes a step summary, but it is observational;
  the local run above remains the blocking gate.

## 8. Merge

- [ ] All PRs are open, non-draft, and `CLEAN` / `MERGEABLE`.
- [ ] Link the stack when there is more than one PR:

  ```sh
  gh stack link <bottom-pr> <middle-pr> <top-pr>
  ```

- [ ] Get explicit approval for the merge(s).
- [ ] Merge the stack atomically:

  ```sh
  gh stack merge <stack-number> --merge --yes
  ```

  Or merge sequentially and retarget each stacked PR to `main` after its base
  lands.
- [ ] Verify the merge commit and run the main-branch checks:

  ```sh
  git fetch origin && git switch main && git pull --ff-only
  dotnet test PoeRegex.slnx -c Release
  dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-status \
    --check --check-shortest
  ```

- [ ] Confirm branch protection and CI passed on `main`.

## 9. Production

- [ ] Get explicit approval for the production deployment.
- [ ] Run **Actions → deploy-production → Run workflow** from `main`.
- [ ] Confirm the workflow verifies `https://renlys.tools/build-info.json`
  against the deployed commit.
- [ ] Record the deployed commit in the release notes.

Nothing in this checklist authorizes a production deployment by itself. The
approval in step 7 is for merge; step 8 is a separate decision.
