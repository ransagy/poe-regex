# Deploying the web app (Cloudflare Pages)

> Current status and planned work: [`WORKPLAN.md`](WORKPLAN.md).
> Release gates: [`RELEASE-PREP.md`](RELEASE-PREP.md).

The Blazor WebAssembly app in `web/` — "Renly's Tools", this project's web
reference implementation — is deployed as a static site on Cloudflare Pages.
Deployments are built by Cloudflare through the Cloudflare Workers & Pages
GitHub App — there are no deploy secrets in this repository.

## How deployments map to branches

| Event | Deployment | URL |
| --- | --- | --- |
| Run `deploy-production` from `main` | production | <https://renlys.tools> (`www` redirects to apex) |
| Push to any other branch (except `dependabot/*`) / any PR | preview | `https://preview-<branch>.renlys.tools` (the underlying Pages branch host is internal only) |

Every pull request from an in-repo branch gets a preview deployment, except
Dependabot branches. Merging to `main` runs CI and previews only.

### Production deployments

Automatic production deployments are disabled on the Pages project
(`production_deployments_enabled: false`). To publish, run
**Actions → deploy-production → Run workflow** from `main`. The workflow:

1. pins the current `main` commit;
2. creates a Pages deployment with `branch=main` and that commit;
3. waits for the Pages build to succeed;
4. verifies `https://renlys.tools/build-info.json` matches the commit.

This keeps production behind an explicit maintainer action while PR previews
remain automatic.

## When builds run

Preview builds use two filters on the Pages project (Settings → Build).
Production is built only by the manual workflow above.

- **Preview branches**: all branches except `dependabot/*` — dependency PRs
  change manifests, not the site, and stay out of the deployment history.
- **Build watch paths**: `web/*`, `src/*`, `functions/*`, `data/catalogs/*`,
  `build.sh`, `LICENSE`, `NOTICE`, and `docs/PROVENANCE.md` (directory entries
  need the trailing `*`; exact file paths do not). Docs-only or workflow-only
  pushes (including merges) skip the build, so the current deployment — and
  its `build-info.json` commit — stays until the next app-relevant change.

If a new file becomes part of the build, add it to the watch paths in the
Pages project settings.

## Pull request preview comments

Cloudflare Pages' automatic PR comments are disabled (`pr_comments_enabled:
false` on the project), because they post the internal Pages host.
`.github/workflows/preview-url.yml` posts and updates one branded comment
instead:

```text
Preview: https://preview-<branch>.renlys.tools
Commit: <short sha>
```

It runs on `pull_request_target` from the base branch, never checks out the
pull request, and only handles same-repository PRs. Dependabot branches are
skipped because the Pages project does not build them. When the PR closes, the
workflow deletes its comment so no dead preview link is left behind. Fork
previews are handled by the opt-in `preview-contrib` workflow below.

## Preview cleanup

`.github/workflows/cleanup-preview.yml` deletes a branch's preview deployments
when its pull request closes (merged or not), using the Cloudflare API;
production is never touched. It needs two repository settings:

- variable `CF_ACCOUNT_ID` — the Cloudflare account id;
- secret `CF_API_TOKEN` — an API token with **Account → Cloudflare Pages →
  Edit** for this account (create it in the Cloudflare dashboard).

The same workflow can be run manually (Actions → *cleanup-preview* → Run
workflow) with a branch name. It is also called by the contributor-preview
workflow below.

### Periodic cleanup

`.github/workflows/cleanup-deployments.yml` runs daily and is the safety net
for anything PR-close cleanup cannot see:

- old production deployments other than the canonical one;
- preview deployments for branches with no open PR, after a 7-day grace
  period;
- older duplicate previews for open PRs, keeping the newest and newest
  successful deployment;
- `dependabot/*` previews, which the Pages build filters exclude;
- orphaned `contrib-pr-<number>` branches whose PR is closed.

It uses the same `CF_ACCOUNT_ID` variable and `CF_API_TOKEN` secret. A manual
run defaults to a dry run; set `dry_run: false` to apply. `retention_days`
controls the orphan-preview grace period.

## Contributor (fork) previews

Fork PRs do not receive the automatic Pages preview because the Pages GitHub
App only builds branches in this repository. A maintainer can opt a fork PR in
by commenting:

```text
/preview
```

`.github/workflows/preview-contrib.yml` then:

1. verifies the commenter has write/maintain/admin access;
2. verifies the PR is open and from a fork;
3. refuses PRs that change `build.sh`, MSBuild/project files, `_headers`,
   `_redirects`, or workflow files;
4. pushes a temporary `contrib-pr-<number>` branch from
   `refs/pull/<number>/merge` (or the head ref when no merge ref exists) —
   without checking out or executing the fork code;
5. comments the preview URL:
   `https://preview-contrib-pr-<number>.renlys.tools`.

Cloudflare Pages builds that branch like any other preview. Once the preview
branch exists, new commits on the PR refresh it automatically; `/preview` still
creates or re-creates it. The workflow edits its existing preview comment with
the latest commit instead of posting a new one.

Cleanup happens automatically when the PR closes. A maintainer can also
comment:

```text
/preview-cleanup
```

or run **Actions → preview-contrib → Run workflow** with the PR number and
`cleanup`. Cleanup deletes the branch's Pages deployments and the temporary
Git branch. Privileged jobs only move refs or call the Cloudflare API; they
never check out contributor code. The Pages build environment has no
repository secrets, and the noindex/SPA headers come from the trusted
`_headers`/`_redirects` unless the PR is refused by the guard. The Pages build
still compiles the PR's source; review the diff before opting in.

### Security notes

- The token lives only as an Actions secret. It is used by `cleanup-preview`
  and by the reusable cleanup call in `preview-contrib`; it is masked in logs
  (verified: runs show `***`, never the value).
- Fork pull requests never receive secrets through `pull_request`. The
  `preview-contrib` workflow does use `issue_comment` and
  `pull_request_target`, which run from `main` with repository secrets, but
  those privileged jobs only move refs or call the Cloudflare API. They never
  check out or execute contributor code. No workflow uses `workflow_run`.
- Keep the Cloudflare token scoped to **Account → Cloudflare Pages → Edit**
  (the narrowest available — Pages permissions are account-wide), set an
  expiry, and rotate it on schedule.
- Anyone with **write access** to this repository can read repository secrets
  by editing a workflow, so the collaborator list is the trust boundary. If
  the token ever leaks, delete it in the Cloudflare dashboard and set a new
  secret; the workflow degrades gracefully without it.

## Pages project configuration

| Setting | Value |
| --- | --- |
| Build command | `./build.sh` |
| Build output directory | `out/web/wwwroot` |
| Production branch | `main` |

Production custom domain: `https://renlys.tools`. The Pages project keeps an
internal deployment host for the Worker; it is deliberately not published as a
link. The visible preview URL is always `https://preview-<branch>.renlys.tools`.

## Custom domain and branded previews

The production domain is registered at Porkbun and its DNS zone lives in
Cloudflare. `renlys.tools` is attached to the Pages project. The apex record
is a proxied CNAME to the project's internal Pages host.

Branded previews use a small Worker in `infra/preview-router/`:

```text
https://preview-<branch>.renlys.tools
  -> internal Pages branch host for <branch>

https://preview-contrib-pr-<number>.renlys.tools
  -> internal Pages branch host for contrib-pr-<number>
```

`<branch>` is the Cloudflare Pages branch alias: lowercased, with
non-alphanumeric characters replaced by hyphens (`feat/guide-import` becomes
`feat-guide-import`). The Worker adds `X-Robots-Tag: noindex` and
`Cache-Control: no-store`.

DNS:

```text
renlys.tools       CNAME  <internal Pages host>  proxied
www.renlys.tools   A      192.0.2.1             proxied
*.renlys.tools     A      192.0.2.1             proxied
```

Worker routes:

```text
*.renlys.tools/*
www.renlys.tools/*
```

Cloudflare route patterns only allow a wildcard at the start of the hostname
and the end of the path, so the Worker filters the wildcard host by its
`preview-` prefix. Non-preview subdomains return 404.

`www.renlys.tools` permanently redirects to `https://renlys.tools`. The
custom preview hostnames are not attached as Pages custom domains, so no
per-PR DNS or certificate work is required. Preview cleanup still deletes the
underlying Pages deployments; the Worker routes need no cleanup.

## Pages host protection

The generated Pages hosts are internal. `functions/_middleware.js` guards
them:

- `https://renlys-recipes.pages.dev/*` redirects permanently to
  `https://renlys.tools` with the same path and query.
- `https://<branch-or-hash>.renlys-recipes.pages.dev/*` returns `404` unless
  the request carries the preview router's secret header.

The router sends `X-Renlys-Preview-Key` on its upstream fetch. The value is
stored as a `secret_text` Pages environment variable named `PREVIEW_KEY` in
both the production and preview environments, and as the Worker secret
`PREVIEW_KEY`. `web/wwwroot/_routes.json` includes every path so the guard
also covers static assets.

The guard applies to every new deployment. Old deployments built before it
were deleted; the same cleanup removes previews when their PR closes.

## What build.sh does

The Pages build image does not include .NET, so `build.sh`:

1. downloads the .NET 11 SDK into `out/dotnet/` (gitignored),
2. runs `dotnet publish web/web.csproj -c Release -o out/web`,
3. deletes pre-compressed `*.br`/`*.gz` siblings — Pages compresses at
   the edge and does not serve those variants correctly,
4. creates an empty `web.styles.css` if the SDK did not emit one
   (`index.html` links it unconditionally; without this the request falls
   through the SPA fallback to `index.html` and the browser blocks it on
   the MIME type),
5. stamps `build-info.json`, substitutes the commit into the service-worker
   registration and the non-fingerprinted CSS/JS URLs in `index.html`,
   generates `precache-manifest.json` with the same versioned asset URLs, and
   appends the build commit to `sw.js`,
6. leaves the static site in `out/web/wwwroot`.

Reproduce the Cloudflare build locally with:

```sh
./build.sh
```

## Static-site behavior

- `web/wwwroot/_redirects` — `/* /index.html 200` gives SPA deep links
  (client-side routes survive a full page reload).
- `web/wwwroot/_routes.json` — `/*` invokes the host guard on every path, so
  direct Pages-host requests cannot bypass it by asking for a static file.
- `web/wwwroot/_headers` — `no-cache` on `index.html` so deployments
  roll out immediately; `no-cache` on `manifest.webmanifest`,
  `precache-manifest.json`, `build-info.json`, `css/*`, `js/*`, and
  `web.styles.css`; `immutable` caching for `_framework/*` (every file is
  content-fingerprinted in .NET 11, and fingerprints change per build);
  `X-Robots-Tag: noindex` on the generated Pages hosts so internal preview
  URLs stay out of search engines (the app is link-only). A custom domain is
  not matched and stays indexable. Cloudflare can override the
  `no-cache` rules for JS/CSS and serve them with a four-hour cache, so
  `build.sh` appends `?v=<build-commit>` to the non-fingerprinted CSS/JS in
  `index.html` and `precache-manifest.json`. A new build therefore uses new
  asset URLs; the old service worker/browser cache cannot pair new HTML with
  old CSS/JS. `index.html` also registers `/sw.js?v=<build-commit>` for the
  same reason.
- `build-info.json` is generated into the output on every build (commit and
  branch from Cloudflare's `CF_PAGES_*` build variables, with a local `git`
  fallback). The Advanced panel shows the short commit + branch, so the
  deployed commit can be traced without exposing an internal deployment URL.
- `index.html` loads the versioned `js/boot.js` before
  `_framework/blazor.webassembly.js`. The boot gate probes the .NET 11
  runtime's required WebAssembly features (fixed-width SIMD and final
  exception handling) and skips Blazor on unsupported engines, so browsers
  that cannot run `.NET 11` see the supported-browser panel instead of a
  stuck forge loader. The boot script is part of the precache manifest and
  the `_headers` `no-cache` rule applies to it with the other `js/*` files.

## Update lifecycle

- A new service worker installs and waits. It does not call `skipWaiting` or
  `clients.claim`, so open tabs keep the old worker and cached shell until
  the user accepts. Recovery exceptions activate and claim immediately for a
  cache with a redirected `index.html` or a pre-gate shell (an `index.html`
  without `js/boot.js`); those shells could strand tabs on an unsupported
  browser or an `ERR_FAILED` page. Later builds all contain the gate, so the
  normal waiting flow resumes.
- The page checks `/build-info.json` after boot, every 30 minutes, when the
  tab becomes visible, and from **Options → Check**. A non-blocking toast
  offers **Update now** or **Later**; the Options menu keeps an update action
  and dot after Later.
- The Options row label is **Check for updates**, becoming **An update is
  ready** once a waiting or reload-only worker is confirmed. One fixed-width
  button shows **Check**, **Checking…**, **Up to date**, **Retry**, or
  **Update**. **Up to date** and **Retry** hold for at least five seconds;
  **Update** persists. Background checks never show **Checking…**. The update
  dot follows the Options label in the full header and only overlaps the icon
  in the compact header.
- **Update now** saves scroll state, sends `SKIP_WAITING`, waits for the new
  worker to activate, and reloads once. The UI state is restored after boot.
- **Automatic** waits for 60 seconds without interaction, no dialog, and no
  focused input, then shows a five-second cancelable countdown before the
  same update flow. Ask is the default.
- A shared link (`#r=`) suspends automatic updates. The hash remains until
  the shared state is restored and persisted, so an update reload retries the
  handoff; a repeated snapshot is a no-op. The update can proceed after the
  handoff, and the shared picks survive the reload.
- Navigation serves the active shell from cache until the waiting worker is
  accepted. Non-fingerprinted shell assets are build-versioned in the HTML and
  precache manifest, so even an old worker with a stale cache misses the new
  URLs and fetches the new CSS/JS. The worker is registered with a
  build-versioned `/sw.js?v=<commit>` and `updateViaCache: "none"`.

## CI

`.github/workflows/ci.yml` runs the test suite on pull requests and on
pushes to `main`. It needs no Cloudflare credentials; deploys are owned
by the Cloudflare GitHub App integration. The CLI release pipeline
(`release.yml`) is unchanged.

## Analytics

The Pages project has Cloudflare Web Analytics enabled. Pages injects its
cookieless beacon (`static.cloudflareinsights.com`) into every served HTML
response; it is not part of the app source. Disable it in the project
settings if you redeploy this site without analytics. Details:
<https://developers.cloudflare.com/web-analytics/>.

## Deployment retention

Only the canonical production deployment is kept. The daily
`cleanup-deployments` workflow deletes old production deployments, stale
previews, and orphan contributor branches. Every deployment carries the host
guard; direct branch/hash hosts are rejected.
