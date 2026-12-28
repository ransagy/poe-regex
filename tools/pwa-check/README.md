# PWA acceptance check

Serves a published `wwwroot` on a non-localhost test origin, waits for the
service worker, checks the manifest/installability, reloads with the network
offline, and verifies the cached boot gate also shows the unsupported-browser
fallback while offline.

## Usage

```sh
dotnet publish web/web.csproj -c Release -o /tmp/webpwa \
  -p:BlazorEnableCompression=false

node tools/pwa-check/run.mjs --root /tmp/webpwa/wwwroot
```

Options:

```text
--root <dir>       published wwwroot (required)
--port <n>         static server port, default 8117
--debugPort <n>    Chromium CDP port, default 9240
--host <name>      test hostname, default pwa.test
```

The check exits non-zero if the worker does not activate, the shell or boot
gate is not cached, the manifest is invalid, the app does not boot offline, or
the offline unsupported-browser fallback does not appear without requesting
Blazor.
