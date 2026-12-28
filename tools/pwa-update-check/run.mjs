#!/usr/bin/env node
// Browser acceptance check for the waiting-worker update flow.
//
// Usage:
//   ./build.sh
//   node tools/pwa-update-check/run.mjs --root out/web/wwwroot
//
// The published root must include build-info.json (build.sh writes it). The
// harness serves the current build as A, then simulates B by changing
// build-info.json, sw.js, and index.html. Three scenarios run in fresh
// browser profiles: manual update, automatic idle, and a share link opened
// while an update is waiting.

import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';
import { spawn } from 'node:child_process';

const args = Object.fromEntries(process.argv.slice(2).map((a, i, all) =>
  a.startsWith('--') ? [a.slice(2), all[i + 1]?.startsWith('--') ? '1' : all[i + 1] ?? '1'] : null
).filter(Boolean));
const root = path.resolve(args.root ?? 'out/web/wwwroot');
const port = Number(args.port ?? 8124);
const baseDebugPort = Number(args.debugPort ?? 9254);
const host = args.host ?? 'pwa.test';
const baseUrl = `http://${host}:${port}/`;
const chromeBin = args.chrome ?? process.env.CHROME_BIN ?? 'chromium';

if (!fs.existsSync(path.join(root, 'index.html'))) {
  console.error(`published site not found: ${root}/index.html`);
  process.exit(2);
}
if (!fs.existsSync(path.join(root, 'build-info.json'))) {
  console.error('build-info.json is missing; run ./build.sh before this check');
  process.exit(2);
}

const buildInfo = JSON.parse(fs.readFileSync(path.join(root, 'build-info.json'), 'utf8'));
const aCommit = String(buildInfo.commit ?? '');
if (!aCommit || aCommit === '__BUILD_COMMIT__') {
  console.error('build-info.json has no commit; run ./build.sh before this check');
  process.exit(2);
}
const aIndex = fs.readFileSync(path.join(root, 'index.html'), 'utf8');
if (!aIndex.includes(aCommit)) {
  console.error('index.html does not carry the build-info commit; run ./build.sh before this check');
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
};

let override = null;
let indexRedirect = false;
let legacyGate = false;
const server = http.createServer((req, res) => {
  const pathname = decodeURIComponent((req.url ?? '/').split('?')[0]);
  if (indexRedirect && pathname === '/index.html') {
    res.writeHead(308, { Location: '/' });
    res.end();
    return;
  }
  if (pathname === '/build-info.json') {
    res.writeHead(200, { 'Content-Type': mime['.json'], 'Cache-Control': 'no-store' });
    res.end(JSON.stringify({
      commit: override ?? aCommit,
      branch: buildInfo.branch ?? 'main',
    }));
    return;
  }
  let file = path.join(root, pathname === '/' ? 'index.html' : pathname);
  if (!file.startsWith(root)) { res.writeHead(403).end(); return; }
  if (!fs.existsSync(file) && !path.extname(file)) file = path.join(root, 'index.html');
  if (!fs.existsSync(file) || fs.statSync(file).isDirectory()) { res.writeHead(404).end(); return; }

  let body = fs.readFileSync(file);
  if (legacyGate && (pathname === '/' || pathname === '/index.html')) {
    body = Buffer.from(body.toString('utf8').replace(
      /<script id="poe-boot"[^>]*><\/script>/,
      '<script src="_framework/blazor.webassembly.js"></script>'));
  }
  if (override && pathname === '/sw.js') {
    body = Buffer.concat([body, Buffer.from(`\n// build: ${override}\n`)]);
  }
  if (override && (pathname === '/' || pathname === '/index.html')) {
    body = Buffer.from(body.toString('utf8').split(aCommit).join(override));
  }
  if (override && pathname === '/precache-manifest.json') {
    body = Buffer.from(body.toString('utf8').split(aCommit).join(override));
  }
  res.writeHead(200, {
    'Content-Type': mime[path.extname(file)] ?? 'application/octet-stream',
    'Cache-Control': 'no-store',
  });
  res.end(body);
});

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
let debugPort = baseDebugPort;

function assert(condition, message) {
  if (!condition) throw new Error(message);
}

function commitFor(seed) {
  return seed.repeat(40).slice(0, 40);
}

function shareToken() {
  const slots = {
    weapon: ['Crossbow', []],
    offhand: ['TowerShield', []],
    helmet: ['Helmet', [{
      ModId: 'IncreasedLife8',
      Names: null,
      VariantModIds: ['IncreasedLife8', 'IncreasedLife9'],
      MinValue: null,
      MaxValue: null,
      RangeModIds: null,
    }]],
    body: ['Body Armour', []],
    gloves: ['Gloves', []],
    boots: ['Boots', []],
    belt: ['Belt', []],
    amulet: ['Amulet', []],
    ring1: ['Ring', []],
    ring2: ['Ring', []],
  };
  const snapshot = {
    Version: 7,
    Mode: 'advanced',
    SelectedSlot: null,
    MultiFocus: 'helmet',
    Slots: Object.fromEntries(Object.entries(slots).map(([key, [classId, included]]) =>
      [key, { ClassId: classId, Included: included, Excluded: [], MatchAll: false }])),
    Global: { ClassId: '', Included: [], Excluded: [], MatchAll: false },
    TestItems: [],
    ExternalIncludes: [],
    Game: 'poe2',
  };
  return zlib.deflateRawSync(Buffer.from(JSON.stringify(snapshot))).toString('base64url');
}

async function withPage(name, options, body) {
  override = null;
  legacyGate = false;
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), `pwa-update-${name}-`));
  const dport = debugPort++;
  const chrome = spawn(chromeBin, [
    '--headless=new', '--no-sandbox', '--disable-gpu',
    '--window-size=1280,900',
    `--host-resolver-rules=MAP ${host} 127.0.0.1`,
    `--unsafely-treat-insecure-origin-as-secure=${baseUrl}`,
    `--remote-debugging-port=${dport}`,
    `--user-data-dir=${profile}`,
    'about:blank',
  ], { stdio: 'ignore' });

  let ws;
  try {
    for (let i = 0; i < 300; i++) {
      try {
        const list = await (await fetch(`http://127.0.0.1:${dport}/json/list`)).json();
        const page = list.find((x) => x.type === 'page');
        if (page) { ws = new WebSocket(page.webSocketDebuggerUrl); break; }
      } catch { /* browser not ready */ }
      await sleep(100);
    }
    if (!ws) throw new Error(`${name}: browser did not start`);
    await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });

    let id = 0;
    const pending = new Map();
    ws.onmessage = (event) => {
      const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
      if (!message.id || !pending.has(message.id)) return;
      const entry = pending.get(message.id);
      pending.delete(message.id);
      message.error ? entry.reject(new Error(JSON.stringify(message.error))) : entry.resolve(message.result);
    };
    const send = (method, params = {}) => new Promise((resolve, reject) => {
      const messageId = ++id;
      pending.set(messageId, { resolve, reject });
      ws.send(JSON.stringify({ id: messageId, method, params }));
    });
    await send('Page.enable');
    await send('Runtime.enable');
    if (options) {
      await send('Page.addScriptToEvaluateOnNewDocument', {
        source: `window.__poeUpdateTest = ${JSON.stringify(options)};`,
      });
    }
    const ev = async (expression) => {
      const result = await send('Runtime.evaluate', {
        expression, returnByValue: true, awaitPromise: true, userGesture: true,
      });
      if (result.exceptionDetails) {
        throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
      }
      return result.result?.value;
    };
    const wait = async (expression, timeoutMs = 20000) => {
      const started = Date.now();
      while (Date.now() - started < timeoutMs) {
        try { if (await ev(expression)) return true; } catch { /* navigation */ }
        await sleep(150);
      }
      return false;
    };
    const attach = async (wsUrl) => {
      const socket = new WebSocket(wsUrl);
      await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
      let sid = 0;
      const sp = new Map();
      socket.onmessage = (event) => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (!message.id || !sp.has(message.id)) return;
        const entry = sp.get(message.id);
        sp.delete(message.id);
        message.error ? entry.reject(new Error(JSON.stringify(message.error))) : entry.resolve(message.result);
      };
      const ssend = (method, params = {}) => new Promise((resolve, reject) => {
        const messageId = ++sid;
        sp.set(messageId, { resolve, reject });
        socket.send(JSON.stringify({ id: messageId, method, params }));
      });
      await ssend('Page.enable');
      await ssend('Runtime.enable');
      const sev = async (expression) => {
        const result = await ssend('Runtime.evaluate', {
          expression, returnByValue: true, awaitPromise: true, userGesture: true,
        });
        if (result.exceptionDetails) {
          throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
        }
        return result.result?.value;
      };
      const swait = async (expression, timeoutMs = 20000) => {
        const started = Date.now();
        while (Date.now() - started < timeoutMs) {
          try { if (await sev(expression)) return true; } catch { /* navigation */ }
          await sleep(150);
        }
        return false;
      };
      return { send: ssend, ev: sev, wait: swait, socket };
    };
    const openSecond = async () => {
      const target = await (await fetch(
        `http://127.0.0.1:${dport}/json/new?${encodeURIComponent(baseUrl)}`,
        { method: 'PUT' })).json();
      const second = await attach(target.webSocketDebuggerUrl);
      assert(await second.wait("!!document.querySelector('#mod-search')", 30000),
        `${name}: second tab did not load`);
      await second.ev("document.querySelector('#intro-dismiss-top, #intro-dismiss-side')?.click()");
      await sleep(500);
      return second;
    };
    const page = { send, ev, wait, openSecond };
    const checkText = () => ev("document.querySelector('#update-check')?.textContent?.trim() ?? ''");
    const checkLabel = () => ev("document.querySelector('#update-check-status')?.textContent?.trim() ?? ''");
    const waitCheck = (text, timeoutMs = 10000) =>
      wait(`document.querySelector('#update-check')?.textContent?.trim() === ${JSON.stringify(text)}`, timeoutMs);
    const open = async (url = baseUrl) => {
      await send('Page.navigate', { url });
      assert(await wait("!!document.querySelector('#mod-search')", 30000), `${name}: app did not load`);
      if (!(await wait("!!navigator.serviceWorker.controller", 5000))) {
        await send('Page.reload');
        assert(await wait("!!document.querySelector('#mod-search')", 30000), `${name}: app did not reload`);
        assert(await wait("!!navigator.serviceWorker.controller", 20000), `${name}: page not controlled`);
      }
      await sleep(400);
    };
    const chooseIdle = async () => {
      await ev("document.querySelector('#options-open').click()");
      assert(await wait("!!document.querySelector('#update-mode-idle')", 5000), `${name}: options did not open`);
      await ev("document.querySelector('#update-mode-idle').click()");
      await sleep(250);
      await ev("document.querySelector('.options-backdrop')?.click()");
      await sleep(250);
      assert(await ev("localStorage.getItem('poe-regex.update-mode') === 'idle'"), `${name}: idle mode not saved`);
    };
    const buildCommit = () => ev("document.querySelector('meta[name=build-commit]')?.content ?? ''");
    const waitBuild = (commit, timeoutMs = 20000) =>
      wait(`document.querySelector('meta[name=build-commit]')?.content === '${commit}'`, timeoutMs);
    await body({ ...page, open, chooseIdle, buildCommit, waitBuild, checkText, checkLabel, waitCheck });
    console.log(`${name}: ok`);
  } finally {
    try { ws?.close(); } catch { /* already closed */ }
    try { chrome.kill('SIGTERM'); } catch { /* already exited */ }
    setTimeout(() => {
      try { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 3 }); } catch { /* temp cleanup */ }
    }, 500);
  }
}

try {
  await new Promise((resolve) => server.listen(port, '127.0.0.1', resolve));

  await withPage('manual', null, async (page) => {
    await page.open();
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.wait("!!document.querySelector('#update-check')", 5000), 'manual: Options did not open');
    assert(await page.checkLabel() === 'Check for updates', 'manual: initial label is not check-for-updates');
    assert(await page.checkText() === 'Check', 'manual: initial button is not Check');
    const aLinks = await page.ev(`(() => ({
      css: document.querySelector('link[href*="app.css"]')?.getAttribute('href') ?? '',
      updates: document.querySelector('script[src*="updates.js"]')?.getAttribute('src') ?? '',
    }))()`);
    assert(aLinks.css.includes(`?v=${aCommit}`), 'manual: A stylesheet is not build-versioned');
    assert(aLinks.updates.includes(`?v=${aCommit}`), 'manual: A updates script is not build-versioned');
    const aManifest = await page.ev("fetch('/precache-manifest.json', { cache: 'no-store' }).then(r => r.json())");
    assert(aManifest.includes(`/css/app.css?v=${aCommit}`), 'manual: precache manifest is not build-versioned');

    // A no-update check keeps the label stable and holds "Up to date" for 5s.
    await page.ev("document.querySelector('#update-check').click()");
    assert(await page.waitCheck('Up to date', 15000), 'manual: no-update check did not show Up to date');
    assert(await page.checkLabel() === 'Check for updates', 'manual: no-update check changed the label');
    await sleep(2000);
    assert(await page.checkText() === 'Up to date', 'manual: Up to date did not hold for at least 2s');
    assert(await page.waitCheck('Check', 6000), 'manual: Up to date did not revert to Check after 5s');
    await page.ev("document.querySelector('.options-backdrop')?.click()");
    await sleep(200);

    const b = commitFor('b');
    override = b;
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.wait("!!document.querySelector('#update-check')", 5000), 'manual: Options did not reopen');
    await page.ev("document.querySelector('#update-check').click()");
    assert(await page.wait("window.__poeUpdate?.waiting === true", 30000), 'manual: worker did not wait');
    assert(await page.waitCheck('Update', 5000), 'manual: button did not become Update');
    assert(await page.checkLabel() === 'An update is ready', 'manual: label did not become update-ready');
    assert(await page.ev("!!document.querySelector('#update-now') && !document.querySelector('#update-now').disabled"),
      'manual: toast update button missing or disabled');
    const headerLayout = await page.ev(`(() => {
      const text = document.querySelector('#options-open .shell-link-text');
      const dot = document.querySelector('#options-open .options-dot');
      const github = document.querySelector('.shell-github');
      if (!text || !dot || !github) return { ok: false };
      const t = text.getBoundingClientRect();
      const d = dot.getBoundingClientRect();
      const g = github.getBoundingClientRect();
      return { ok: d.left >= t.right - 3 && d.right <= g.left, text: t.right, dot: d.left, github: g.left };
    })()`);
    assert(headerLayout.ok, 'manual: update dot is not between Options and GitHub');
    await page.send('Emulation.setDeviceMetricsOverride', { width: 390, height: 900, deviceScaleFactor: 1, mobile: true });
    await sleep(300);
    const compactLayout = await page.ev(`(() => {
      const icon = document.querySelector('#options-open .shell-options-icon');
      const dot = document.querySelector('#options-open .options-dot');
      if (!icon || !dot) return { ok: false };
      const i = icon.getBoundingClientRect();
      const d = dot.getBoundingClientRect();
      return {
        ok: d.width <= i.width * 0.6 && d.height <= i.height * 0.6 &&
            d.left < i.right && d.right > i.left && d.top < i.bottom && d.bottom > i.top,
      };
    })()`);
    assert(compactLayout.ok, 'manual: compact update dot is too large or misses the icon');
    await page.send('Emulation.clearDeviceMetricsOverride');
    await sleep(300);
    assert(await page.buildCommit() === aCommit, 'manual: update applied before the user asked');
    await sleep(700);
    assert(await page.buildCommit() === aCommit, 'manual: update reloaded without user action');
    await page.ev("document.querySelector('.options-backdrop')?.click()");
    await page.ev("document.querySelector('#update-later').click()");
    assert(await page.wait("!document.querySelector('#update-toast')", 5000), 'manual: Later did not hide the toast');
    assert(await page.ev("!!document.querySelector('.options-dot')"), 'manual: Options did not keep the update dot');
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.waitCheck('Update', 5000), 'manual: Options lost the pending Update action');
    assert(await page.checkLabel() === 'An update is ready', 'manual: Later changed the update-ready label');
    await page.ev("document.querySelector('#update-check').click()");
    assert(await page.waitBuild(b, 30000), 'manual: update did not reload to the new build');
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000), 'manual: app did not reload after the update');
    const bLinks = await page.ev(`(() => ({
      css: document.querySelector('link[href*="app.css"]')?.getAttribute('href') ?? '',
      updates: document.querySelector('script[src*="updates.js"]')?.getAttribute('src') ?? '',
    }))()`);
    assert(bLinks.css.includes(`?v=${b}`), 'manual: B stylesheet is not build-versioned');
    assert(bLinks.updates.includes(`?v=${b}`), 'manual: B updates script is not build-versioned');
    const toastPosition = await page.ev(`(() => {
      const probe = document.createElement('div');
      probe.className = 'update-toast';
      probe.id = 'css-probe';
      document.body.appendChild(probe);
      const position = getComputedStyle(probe).position;
      probe.remove();
      return position;
    })()`);
    assert(toastPosition === 'fixed', 'manual: update toast CSS is missing after the update');
  });

  await withPage('auto', { idleMs: 1200, countdownSeconds: 1 }, async (page) => {
    await page.open();
    await page.chooseIdle();
    const b = commitFor('c');
    override = b;
    await page.ev('poeRegexUpdates.check(true)');
    assert(await page.wait("window.__poeUpdate?.waiting === true", 30000), 'auto: worker did not wait');
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.waitCheck('Update', 5000), 'auto: button did not become Update');
    assert(await page.checkLabel() === 'An update is ready', 'auto: label did not become update-ready');
    await page.ev("document.querySelector('.options-backdrop')?.click()");
    await sleep(500);
    assert(await page.buildCommit() === aCommit, 'auto: update applied before the idle window');
    assert(await page.waitBuild(b, 15000), 'auto: idle update did not reload');
  });

  await withPage('share', { idleMs: 2500, countdownSeconds: 1 }, async (page) => {
    await page.open();
    await page.chooseIdle();
    const b = commitFor('d');
    override = b;
    await page.ev('poeRegexUpdates.check(true)');
    assert(await page.wait("window.__poeUpdate?.waiting === true", 30000), 'share: worker did not wait');
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.waitCheck('Update', 5000), 'share: button did not become Update');
    assert(await page.checkLabel() === 'An update is ready', 'share: label did not become update-ready');
    await page.ev("document.querySelector('.options-backdrop')?.click()");

    const token = shareToken();
    await page.send('Page.navigate', { url: `${baseUrl}?shared=1#r=${token}` });
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000), 'share: app did not load the link');
    assert(await page.wait(
      "(() => { try { return JSON.parse(localStorage.getItem('poe-regex.workbench.v2.poe2')).Slots.helmet.Included.length > 0; } catch { return false; } })()",
      20000), 'share: picks were not restored');
    const atApply = await page.ev("({ build: document.querySelector('meta[name=build-commit]')?.content, hash: location.hash, notice: document.querySelector('.bench-notice')?.innerText ?? '' })");
    assert(atApply.build === aCommit, 'share: update reloaded before the handoff finished');
    assert(atApply.hash === '', 'share: share hash was not cleared after the handoff');
    assert(atApply.notice.includes('Opened shared picks'), 'share: handoff notice missing');
    assert(await page.waitBuild(b, 20000), 'share: update did not reload after the handoff');
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000), 'share: app did not reload after the update');
    const after = await page.ev("(() => { try { return JSON.parse(localStorage.getItem('poe-regex.workbench.v2.poe2')).Slots.helmet.Included.length; } catch { return 0; } })()");
    assert(after > 0, 'share: shared picks were lost across the update reload');
    await page.ev("document.querySelector('#options-open').click()");
    assert(await page.checkLabel() === 'Check for updates', 'share: label did not reset after the update');
    assert(await page.checkText() === 'Check', 'share: button did not reset after the update');
    await page.ev("document.querySelector('.options-backdrop')?.click()");

    const savedBefore = await page.ev("localStorage.getItem('poe-regex.saved-picks.v2.poe2') ?? ''");
    await page.send('Page.navigate', { url: `${baseUrl}?shared=2#r=${token}` });
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000), 'share: retry did not load');
    assert(await page.wait("location.hash === ''", 10000), 'share: repeated link did not clear the hash');
    const savedAfter = await page.ev("localStorage.getItem('poe-regex.saved-picks.v2.poe2') ?? ''");
    assert(savedAfter === savedBefore, 'share: repeated link created a duplicate saved pick');
  });

  await withPage('focus', { checkCooldownMs: 0 }, async (page) => {
    await page.open();
    await sleep(3500);
    await page.ev("poeRegexUpdates.state().checkedAt = 0");
    await page.ev("window.dispatchEvent(new Event('focus'))");
    assert(await page.wait("poeRegexUpdates.state().checkedAt > 0", 15000),
      'focus: focus did not trigger an update check');
    await page.ev("poeRegexUpdates.state().checkedAt = 0");
    await page.ev("window.dispatchEvent(new Event('pageshow'))");
    assert(await page.wait("poeRegexUpdates.state().checkedAt > 0", 15000),
      'focus: pageshow did not trigger an update check');
  });

  await withPage('broadcast', { checkCooldownMs: 0 }, async (page) => {
    await page.open();
    const b = commitFor('f');
    override = b;
    await page.ev(`new BroadcastChannel('poe-regex-updates').postMessage({
      type: 'available', tab: 'test', latest: ${JSON.stringify(b)}, waiting: true,
    })`);
    assert(await page.wait(`window.__poeUpdate?.latest === ${JSON.stringify(b)}`, 20000),
      'broadcast: another tab update was not picked up');
    assert(await page.wait("window.__poeUpdate?.waiting === true", 20000),
      'broadcast: waiting worker was not reconciled');
  });

  await withPage('tabs', { checkCooldownMs: 0 }, async (page) => {
    await page.open();
    const second = await page.openSecond();
    const b = commitFor('g');
    override = b;
    await page.ev('poeRegexUpdates.check(true)');
    assert(await page.wait("window.__poeUpdate?.waiting === true", 30000),
      'tabs: first tab did not find the waiting worker');
    assert(await second.wait(`window.__poeUpdate?.latest === ${JSON.stringify(b)}`, 20000),
      'tabs: second tab did not receive the update state');
    assert(await second.wait("!!document.querySelector('#update-toast')", 5000),
      'tabs: second tab did not show the update toast');

    // Apply from the visible second tab. The first tab must keep its old
    // build and show a reload prompt instead of being reloaded underneath
    // whatever the user was doing.
    await second.send('Page.bringToFront');
    await sleep(700);
    await second.ev('poeRegexUpdates.apply()');
    const secondLoaded = await second.wait(
      `document.querySelector('meta[name=build-commit]')?.content === ${JSON.stringify(b)}`, 30000);
    if (!secondLoaded) console.log('tabs second after', await second.ev(`(async () => ({
      vis: document.visibilityState,
      build: document.querySelector('meta[name=build-commit]')?.content,
      state: window.__poeUpdate,
      controller: navigator.serviceWorker.controller?.scriptURL,
      reg: await navigator.serviceWorker.getRegistration().then(r => ({ waiting: !!r.waiting, active: r.active?.scriptURL })),
      href: location.href,
    }))()`));
    assert(secondLoaded, 'tabs: applying tab did not reload');
    assert(await page.wait("window.__poeUpdate?.reloadOnly === true || window.__poeUpdate?.waiting === true", 20000),
      'tabs: other tab lost the reload prompt');
    assert(await page.ev("document.querySelector('meta[name=build-commit]')?.content") === aCommit,
      'tabs: other tab was force-reloaded');
    second.socket.close();
  });

  indexRedirect = true;
  await withPage('redirect', null, async (page) => {
    await page.open();
    const cached = await page.ev("caches.match('/index.html').then(r => r ? ({ redirected: r.redirected, status: r.status }) : null)");
    assert(cached && cached.redirected === false,
      'redirect: cached index.html is still redirected');
    const b = commitFor('e');
    override = b;
    await page.ev('poeRegexUpdates.check(true)');
    assert(await page.wait("window.__poeUpdate?.waiting === true || window.__poeUpdate?.reloadOnly === true", 30000),
      'redirect: update did not become ready');
    await page.ev("document.querySelector('#update-now')?.click(); poeRegexUpdates.apply()");
    const redirectLoaded = await page.waitBuild(b, 30000);
    if (!redirectLoaded) {
      console.log('redirect debug', await page.ev(`(() => ({
        href: location.href,
        build: document.querySelector('meta[name=build-commit]')?.content,
        state: window.__poeUpdate,
        body: document.body?.innerText?.slice(0, 400),
        keys: Object.keys(window).filter(k => k.toLowerCase().includes('error')).slice(0, 5),
        controller: navigator.serviceWorker.controller?.scriptURL,
      }))()`));
    }
    assert(redirectLoaded, 'redirect: update did not reload to the new build');
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000),
      'redirect: app did not load after the update');
    const cachedB = await page.ev("caches.match('/index.html').then(r => r ? ({ redirected: r.redirected, status: r.status }) : null)");
    assert(cachedB && cachedB.redirected === false,
      'redirect: update cached a redirected index.html');
  });
  indexRedirect = false;

  await withPage('legacy-gate', null, async (page) => {
    legacyGate = true;
    await page.open();
    const legacyCached = await page.ev("caches.match('/index.html').then(r => r ? r.text() : '')");
    assert(legacyCached && !legacyCached.includes('js/boot.js'),
      'legacy-gate: setup did not cache a pre-gate shell');
    legacyGate = false;
    const b = commitFor('h');
    override = b;
    await page.ev('void poeRegexUpdates.check(true)');
    assert(await page.wait(`navigator.serviceWorker.controller?.scriptURL.includes(${JSON.stringify(b)})`, 30000),
      'legacy-gate: recovery worker did not activate and claim');
    await page.send('Page.reload');
    assert(await page.wait(`document.querySelector('meta[name=build-commit]')?.content === ${JSON.stringify(b)}`, 30000),
      'legacy-gate: reload did not move to the new shell');
    assert(await page.wait("!!document.querySelector('#mod-search')", 30000),
      'legacy-gate: app did not boot after recovery');
    assert(await page.ev(`!!document.querySelector('script[src*="js/boot.js"]')`),
      'legacy-gate: recovered shell does not load the boot gate');
    assert(await page.ev(`!!document.querySelector('script[src*="_framework/blazor.webassembly"]')`),
      'legacy-gate: boot gate did not load Blazor');
  });

  console.log('pwa-update-check: all scenarios passed');
} catch (error) {
  console.error(`pwa-update-check: ${error.message}`);
  process.exitCode = 1;
} finally {
  server.close();
}
