// Offline shell for Renly's Tools.
//
// The build publishes a precache-manifest.json listing the static assets for
// the current commit. The worker fetches that list and build-info.json at
// install time, caches the app shell plus _framework assets, and removes the
// previous build's cache on activation.
const CACHE_PREFIX = "renlys-tools-";
const VERSION_URL = "/build-info.json";
const PRECACHE_URL = "/precache-manifest.json";
const FALLBACK_SHELL = [
  "/",
  "/index.html",
  "/css/app.css",
  "/js/boot.js",
  "/manifest.webmanifest",
  "/favicon.svg",
  "/web.styles.css",
];

let cacheName = `${CACHE_PREFIX}dev`;

// A followed redirect has `redirected: true`; returning that response to a
// navigation request fails with "a redirected response was used for a request
// whose redirect mode is not follow". Cloudflare Pages redirects
// /index.html -> /, so rebuild redirected shell responses before caching them.
async function cacheClean(response) {
  if (!response || !response.redirected) return response;
  const body = await response.arrayBuffer();
  const headers = new Headers(response.headers);
  headers.delete("content-encoding");
  headers.delete("content-length");
  headers.delete("transfer-encoding");
  return new Response(body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}

let emergencyClaim = false;

async function hasRedirectedShellCache() {
  try {
    const keys = await caches.keys();
    for (const key of keys) {
      if (key === cacheName || !key.startsWith(CACHE_PREFIX)) continue;
      const cache = await caches.open(key);
      const response = await cache.match("/index.html");
      if (response && response.redirected) return true;
    }
  } catch {
    // If the old cache cannot be inspected, leave the normal waiting flow.
  }
  return false;
}

async function hasLegacyShellCache() {
  try {
    const keys = await caches.keys();
    for (const key of keys) {
      if (key === cacheName || !key.startsWith(CACHE_PREFIX)) continue;
      const cache = await caches.open(key);
      const response = await cache.match("/index.html");
      if (response && !(await response.clone().text()).includes("js/boot.js")) return true;
    }
  } catch {
    // If the old cache cannot be inspected, leave the normal waiting flow.
  }
  return false;
}

self.addEventListener("install", (event) => {
  event.waitUntil((async () => {
    let version = "dev";
    try {
      const response = await fetch(VERSION_URL, { cache: "no-store" });
      if (response.ok) {
        const info = await response.json();
        if (typeof info.commit === "string" && info.commit.length >= 7) {
          version = info.commit.slice(0, 12);
        }
      }
    } catch {
      // Deployments always publish build-info.json; fall back to a dev cache.
    }

    cacheName = `${CACHE_PREFIX}${version}`;
    const cache = await caches.open(cacheName);
    let urls = FALLBACK_SHELL;
    try {
      const response = await fetch(PRECACHE_URL, { cache: "no-store" });
      if (response.ok) {
        const listed = await response.json();
        if (Array.isArray(listed) && listed.length > 0) urls = listed;
      }
    } catch {
      // The fallback shell still gives a usable offline page.
    }

    await Promise.all(urls.map(async (url) => {
      try {
        // Bypass the browser's HTTP cache for non-fingerprinted shell files
        // so a new worker never precaches the previous deployment's CSS/JS.
        // _framework names carry content hashes, so normal caching is safe.
        const response = url.startsWith("/_framework/")
          ? await fetch(url)
          : await fetch(url, { cache: "reload" });
        if (response.ok) await cache.put(url, await cacheClean(response));
      } catch {
        // Keep installing even if one optional shell file is unavailable.
      }
    }));
    // Emergency hotfix: a previous worker cached a redirected index response
    // and can leave affected tabs on an ERR_FAILED page. One-time migration:
    // older shells also loaded Blazor unconditionally on browsers that cannot
    // run the .NET 11 runtime. Only those repairs activate immediately;
    // normal future updates keep the waiting prompt.
    if (await hasRedirectedShellCache() || await hasLegacyShellCache()) {
      emergencyClaim = true;
      await self.skipWaiting();
    }
    // Wait here. The page shows an update prompt; it only sends SKIP_WAITING
    // after the user accepts (or the automatic idle path fires). Existing
    // tabs keep their old worker and cache until they reload on purpose.
  })());
});

self.addEventListener("message", (event) => {
  if (event.data && event.data.type === "SKIP_WAITING") {
    event.waitUntil(self.skipWaiting());
  }
});

self.addEventListener("activate", (event) => {
  event.waitUntil((async () => {
    const keys = await caches.keys();
    await Promise.all(
      keys
        .filter((key) => key.startsWith(CACHE_PREFIX) && key !== cacheName)
        .map((key) => caches.delete(key)),
    );
    // Emergency hotfix: claim existing clients so a tab stuck on the broken
    // redirected shell can recover on its next navigation. Normal releases
    // return to the waiting-worker flow after this recovery build.
    if (emergencyClaim) await self.clients.claim();
  })());
});

self.addEventListener("fetch", (event) => {
  const request = event.request;
  if (request.method !== "GET") return;

  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;

  // Never serve these from the shell cache; they describe the live deployment.
  if (
    url.pathname === "/build-info.json" ||
    url.pathname === "/precache-manifest.json" ||
    url.pathname === "/sw.js"
  ) {
    return;
  }

  if (request.mode === "navigate") {
    event.respondWith((async () => {
      // Serve the active build's shell. Fetching the network first would let
      // the new deployment's index.html run against this worker's old cached
      // assets. The update prompt controls when a tab moves to the new build.
      const cached = (await caches.match("/")) ||
        (await caches.match("/index.html"));
      if (cached) return await cacheClean(cached);
      try {
        const response = await fetch(request);
        if (response.ok) return await cacheClean(response);
      } catch {
        // Fall through to the offline response.
      }
      return new Response("Offline", { status: 503 });
    })());
    return;
  }

  event.respondWith((async () => {
    // Shell assets carry ?v=<build> in index.html. The precached copy may be
    // unversioned (fallback) or versioned; either way, the build cache is the
    // source of truth for this worker.
    const cached = await caches.match(request, { ignoreSearch: true });
    if (cached) return await cacheClean(cached);
    try {
      const response = await fetch(request);
      const cleaned = await cacheClean(response);
      if (response.ok && response.type === "basic") {
        const cache = await caches.open(cacheName);
        await cache.put(request, cleaned.clone());
      }
      return cleaned;
    } catch {
      return new Response("Offline", { status: 503 });
    }
  })());
});
