#!/usr/bin/env node
// Browser acceptance check for the pre-boot WebAssembly capability gate and
// startup fallback.
//
// Usage:
//   dotnet publish web/web.csproj -c Release -o /tmp/websupport \
//     -p:BlazorEnableCompression=false
//   node tools/browser-support-check/run.mjs --root /tmp/websupport/wwwroot
//
// Scenarios run in fresh headless Chromium profiles:
// - normal supported boot
// - simulated missing final Wasm exception handling (exnref/try_table)
// - simulated missing SIMD support
// - WebAssembly unavailable/blocked
// - Blazor script load failure
// - runtime startup rejection
// - boot watchdog timeout

import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';

const args = Object.fromEntries(process.argv.slice(2).map((a, i, all) =>
  a.startsWith('--') ? [a.slice(2), all[i + 1]?.startsWith('--') ? '1' : all[i + 1] ?? '1'] : null
).filter(Boolean));

const root = path.resolve(args.root ?? '/tmp/websupport/wwwroot');
const port = Number(args.port ?? 8133);
const baseDebugPort = Number(args.debugPort ?? 9263);
const host = args.host ?? 'browser-check.test';
const chromeBin = args.chrome ?? process.env.CHROME_BIN ?? 'chromium';
const url = `http://${host}:${port}/`;
const support = JSON.parse(fs.readFileSync(
  new URL('../../web/browser-support.json', import.meta.url), 'utf8'));
const requiredBrowserLabels = support.browsers.map(
  (browser) => `${browser.name} ${browser.version}`);

if (!fs.existsSync(path.join(root, 'index.html'))) {
  console.error(`published site not found: ${root}/index.html`);
  process.exit(2);
}

const mime = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.webmanifest': 'application/manifest+json; charset=utf-8',
  '.wasm': 'application/wasm',
  '.png': 'image/png',
  '.svg': 'image/svg+xml',
  '.woff': 'font/woff',
  '.woff2': 'font/woff2',
  '.txt': 'text/plain; charset=utf-8',
  '.md': 'text/plain; charset=utf-8',
  '.dat': 'application/octet-stream',
};

const server = http.createServer((req, res) => {
  const pathname = decodeURIComponent((req.url ?? '/').split('?')[0]);
  let file = path.join(root, pathname === '/' ? 'index.html' : pathname);
  if (!file.startsWith(root)) { res.writeHead(403).end(); return; }
  if (!fs.existsSync(file) && !path.extname(file)) file = path.join(root, 'index.html');
  if (!fs.existsSync(file) || fs.statSync(file).isDirectory()) { res.writeHead(404).end(); return; }
  res.writeHead(200, {
    'Content-Type': mime[path.extname(file)] ?? 'application/octet-stream',
    'Cache-Control': 'no-store',
  });
  fs.createReadStream(file).pipe(res);
});

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function assert(condition, message) {
  if (!condition) throw new Error(message);
}

async function waitForHttp(target, timeoutMs = 15000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    try {
      const response = await fetch(target, { signal: AbortSignal.timeout(1000) });
      if (response.ok) return;
    } catch { /* not ready */ }
    await sleep(100);
  }
  throw new Error(`timeout waiting for ${target}`);
}

let debugPort = baseDebugPort;

async function withPage(name, options, body) {
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), `browser-support-${name}-`));
  const dport = debugPort++;
  const chrome = spawn(chromeBin, [
    '--headless=new', '--no-sandbox', '--disable-gpu', '--no-first-run',
    '--window-size=1280,900',
    `--remote-debugging-port=${dport}`,
    `--user-data-dir=${profile}`,
    `--host-resolver-rules=MAP ${host} 127.0.0.1`,
    `--unsafely-treat-insecure-origin-as-secure=${url}`,
    'about:blank',
  ], { stdio: 'ignore' });

  let ws;
  try {
    await waitForHttp(`http://127.0.0.1:${dport}/json/version`);
    const pages = await (await fetch(`http://127.0.0.1:${dport}/json/list`)).json();
    const page = pages.find((entry) => entry.type === 'page');
    ws = new WebSocket(page.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });

    let messageId = 0;
    const pending = new Map();
    ws.onmessage = (event) => {
      const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
      if (!message.id || !pending.has(message.id)) return;
      const entry = pending.get(message.id);
      pending.delete(message.id);
      message.error ? entry.reject(new Error(message.error.message)) : entry.resolve(message.result);
    };
    const send = (method, params = {}) => new Promise((resolve, reject) => {
      const id = ++messageId;
      pending.set(id, { resolve, reject });
      ws.send(JSON.stringify({ id, method, params }));
    });
    const evaluate = async (expression) => {
      const result = await send('Runtime.evaluate', {
        expression, awaitPromise: true, returnByValue: true, userGesture: true,
      });
      if (result.exceptionDetails) {
        throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
      }
      return result.result?.value;
    };
    const waitFor = async (expression, timeoutMs = 30000) => {
      const started = Date.now();
      while (Date.now() - started < timeoutMs) {
        try { if (await evaluate(expression)) return true; } catch { /* navigation */ }
        await sleep(100);
      }
      return false;
    };

    await send('Runtime.enable');
    await send('Page.enable');
    await send('Network.enable');
    if (options.beforeNavigate) await options.beforeNavigate({ send });
    if (options.script) {
      await send('Page.addScriptToEvaluateOnNewDocument', { source: options.script });
    }
    await send('Page.navigate', { url });
    await body({ name, send, evaluate, waitFor });
    console.log(`${name}: ok`);
  } finally {
    try { ws?.close(); } catch { /* already closed */ }
    try { chrome.kill('SIGTERM'); } catch { /* already exited */ }
    setTimeout(() => {
      try { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 3 }); } catch { /* temp cleanup */ }
    }, 500);
  }
}

function fallbackStateExpression() {
  return `(() => {
    const overlay = document.querySelector('.boot-overlay');
    const failure = document.getElementById('boot-failure');
    const detail = document.getElementById('boot-failure-detail');
    const resources = performance.getEntriesByType('resource').map((entry) => entry.name);
    return {
      state: overlay?.dataset.state ?? null,
      reason: overlay?.dataset.reason ?? null,
      failed: !!failure && !failure.hidden,
      loaderHidden: !!document.querySelector('.forge-loader')?.hidden,
      title: document.getElementById('boot-failure-title')?.textContent?.trim() ?? '',
      message: document.getElementById('boot-failure-message')?.textContent?.trim() ?? '',
      detail: detail && !detail.hidden ? detail.textContent.trim() : '',
      browsers: failure?.querySelector('ul')?.textContent ?? '',
      reload: !!document.getElementById('boot-failure-reload'),
      blocked: window.__poeBootBlocked === true,
      blazor: typeof window.Blazor,
      app: !!document.querySelector('#mod-search'),
      blazorRequests: resources.filter((entry) => entry.includes('_framework/blazor.webassembly')),
      bootRequests: resources.filter((entry) => entry.includes('/js/boot.js')),
    };
  })()`;
}

async function waitForFailure(page, reason, options = {}) {
  const ready = await page.waitFor(
    `document.querySelector('.boot-overlay')?.dataset.state === 'failed'`,
    10000);
  assert(ready, `${page.name}: fallback panel did not appear`);
  const state = await page.evaluate(fallbackStateExpression());
  assert(state.reason === reason, `${page.name}: reason was ${state.reason}, expected ${reason}`);
  assert(state.failed, `${page.name}: failure panel is hidden`);
  assert(state.loaderHidden, `${page.name}: forge loader is still visible`);
  assert(state.blocked, `${page.name}: updates were not marked blocked`);
  assert(state.reload, `${page.name}: reload button is missing`);
  if (!options.allowBlazor) {
    assert(state.blazorRequests.length === 0, `${page.name}: Blazor script was requested anyway`);
    assert(state.blazor === 'undefined', `${page.name}: Blazor global was defined`);
  }
  assert(!state.app, `${page.name}: app rendered despite the fallback`);
  for (const label of requiredBrowserLabels) {
    assert(state.browsers.includes(label), `${page.name}: supported browser list is missing ${label}`);
  }
  return state;
}

try {
  await new Promise((resolve) => server.listen(port, '127.0.0.1', resolve));

  await withPage('supported', {}, async (page) => {
    assert(await page.waitFor(`document.readyState === 'complete' && !!document.querySelector('#mod-search')`, 45000),
      'supported: app did not boot');
    const state = await page.evaluate(`(() => ({
      overlay: !!document.querySelector('.boot-overlay'),
      fallbackVisible: !!document.querySelector('#boot-failure:not([hidden])'),
      bootRequests: performance.getEntriesByType('resource').map((e) => e.name).filter((n) => n.includes('/js/boot.js')),
      blazorRequests: performance.getEntriesByType('resource').map((e) => e.name).filter((n) => n.includes('_framework/blazor.webassembly')),
      blocked: window.__poeBootBlocked === true,
      blazor: typeof window.Blazor,
    }))()`);
    assert(!state.overlay, 'supported: boot overlay is still present');
    assert(!state.fallbackVisible, 'supported: fallback panel is visible');
    assert(state.bootRequests.length === 1, 'supported: boot gate script did not load');
    assert(state.blazorRequests.length === 1, 'supported: Blazor script did not load');
    assert(!state.blocked, 'supported: boot was marked blocked');
    assert(state.blazor === 'object', 'supported: Blazor global missing');
  });

  await withPage('final-eh-unsupported', {
    script: `(() => {
      const RealModule = WebAssembly.Module;
      function FakeModule(bytes, ...rest) {
        if (bytes && bytes.length === 36) {
          throw new WebAssembly.CompileError("invalid value type 'exn'");
        }
        return new RealModule(bytes, ...rest);
      }
      FakeModule.prototype = RealModule.prototype;
      Object.setPrototypeOf(FakeModule, RealModule);
      WebAssembly.Module = FakeModule;
    })();`,
  }, async (page) => {
    const state = await waitForFailure(page, 'features');
    assert(state.title === "Renly's Tools needs a newer browser", 'final-eh: wrong title');
    assert(state.message.includes('missing WebAssembly features'), 'final-eh: message does not explain the missing features');
    assert(state.detail.includes('final exception handling'), 'final-eh: detail does not name exception handling');
    assert(!state.detail.includes('fixed-width SIMD'), 'final-eh: SIMD was reported missing too');
  });

  await withPage('simd-unsupported', {
    script: `(() => {
      WebAssembly.validate = function () { return false; };
    })();`,
  }, async (page) => {
    const state = await waitForFailure(page, 'features');
    assert(state.detail.includes('fixed-width SIMD'), 'simd: detail does not name SIMD');
    assert(!state.detail.includes('exception handling'), 'simd: exception handling was reported missing too');
  });

  await withPage('wasm-unavailable', {
    script: `Object.defineProperty(window, 'WebAssembly', { value: undefined, configurable: true });`,
  }, async (page) => {
    const state = await waitForFailure(page, 'wasm');
    assert(state.title === "This browser can't run Renly's Tools", 'wasm: wrong title');
    assert(state.message.includes('WebAssembly is unavailable or blocked'), 'wasm: message does not mention unavailable WebAssembly');
    assert(state.detail.includes('WebAssembly is unavailable or blocked'), 'wasm: detail does not mention unavailable WebAssembly');
  });

  await withPage('script-load-failure', {
    beforeNavigate: async ({ send }) => {
      await send('Network.setBlockedURLs', { urls: ['*_framework/blazor.webassembly*'] });
    },
  }, async (page) => {
    const state = await waitForFailure(page, 'error', { allowBlazor: true });
    assert(state.title === "Renly's Tools couldn't start", 'script-failure: wrong title');
    assert(state.message.includes("didn't finish loading"), 'script-failure: message does not explain startup failure');
    assert(state.detail.includes('script failed to load'), 'script-failure: detail does not mention script load failure');
  });

  await withPage('startup-failure', {
    script: `(() => {
      WebAssembly.compileStreaming = function () {
        return Promise.reject(new Error('WASM blocked by policy'));
      };
      WebAssembly.compile = function () {
        return Promise.reject(new Error('WASM blocked by policy'));
      };
    })();`,
  }, async (page) => {
    const state = await waitForFailure(page, 'error', { allowBlazor: true });
    assert(state.title === "Renly's Tools couldn't start", 'startup-failure: wrong title');
    assert(/startup error/i.test(state.detail), 'startup-failure: detail does not include the startup error');
  });

  await withPage('timeout', {
    script: `(() => {
      window.__poeBootTest = { timeoutMs: 400 };
      let value;
      Object.defineProperty(window, 'Blazor', {
        configurable: true,
        enumerable: true,
        get() {
          if (!value) return value;
          return new Proxy(value, {
            get(target, prop, receiver) {
              if (prop === 'start') return function () { return new Promise(function () {}); };
              return Reflect.get(target, prop, receiver);
            }
          });
        },
        set(v) { value = v; }
      });
    })();`,
  }, async (page) => {
    const state = await waitForFailure(page, 'timeout', { allowBlazor: true });
    assert(state.title === "Renly's Tools couldn't start", 'timeout: wrong title');
    assert(state.detail.includes('took longer than expected'), 'timeout: detail does not explain the timeout');
  });

  console.log('browser-support-check: all scenarios passed');
} catch (error) {
  console.error(`browser-support-check: ${error.message}`);
  process.exitCode = 1;
} finally {
  server.close();
}
