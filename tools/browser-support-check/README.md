# Browser support gate check

Exercises the pre-boot WebAssembly capability check and the startup fallback
against a published app shell in headless Chromium.

## Usage

```sh
./build.sh
node tools/browser-support-check/run.mjs --root out/web/wwwroot
```

A plain publish also works for code-level checks:

```sh
dotnet publish web/web.csproj -c Release -o /tmp/websupport \
  -p:BlazorEnableCompression=false
node tools/browser-support-check/run.mjs --root /tmp/websupport/wwwroot
```

Options:

```text
--root <dir>       published wwwroot (required)
--port <n>         static server port, default 8133
--debugPort <n>    Chromium CDP base port, default 9263
--host <name>      test hostname, default browser-check.test
--chrome <path>    Chromium/Chrome binary
```

Each scenario uses a fresh browser profile. The check verifies:

- normal supported boot;
- missing final Wasm exception handling (`exnref`/`try_table`);
- missing fixed-width SIMD;
- WebAssembly unavailable/blocked;
- Blazor script load failure;
- runtime startup failure;
- boot watchdog timeout.

Every failure path must show the supported-browser panel (Chrome/Edge 137+,
Firefox 131+, Safari 18.4+), hide the forge loader, expose the Reload button,
and leave the app unrendered. Capability failures must not request
`_framework/blazor.webassembly*`.
