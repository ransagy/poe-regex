// Pre-boot capability gate for the .NET 11 Blazor WebAssembly runtime.
//
// The .NET 11 Mono runtime requires final WebAssembly exception handling
// (exnref / try_table) and fixed-width SIMD. Older engines fail while
// compiling the runtime, leaving the forge loader spinning. Probe the same
// features as the .NET 11 dotnet.js loader before loading Blazor, and turn
// startup failures into an actionable message instead of an endless loader.
(function () {
  "use strict";

  var script = document.currentScript || document.getElementById("poe-boot");
  var blazorSrc = script && script.getAttribute("data-blazor-src");
  var overlay = document.querySelector(".boot-overlay");
  var loader = overlay && overlay.querySelector(".forge-loader");
  var failure = document.getElementById("boot-failure");
  var failureTitle = document.getElementById("boot-failure-title");
  var failureMessage = document.getElementById("boot-failure-message");
  var failureDetail = document.getElementById("boot-failure-detail");
  var reload = document.getElementById("boot-failure-reload");
  var test = window.__poeBootTest || {};
  var timeoutMs = Number(test.timeoutMs) || 60000;
  var failed = false;
  var ready = false;
  var watchdog = null;
  var errorObserver = null;
  var appObserver = null;

  // Same feature probes used by .NET 11's dotnet.js:
  // - SIMD: v128.const + i8x16.splat
  // - final EH: exnref/try_table with catch_all_ref
  var SIMD_PROBE = new Uint8Array([
    0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123, 3, 2, 1, 0,
    10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11
  ]);
  var EH_PROBE = new Uint8Array([
    0, 97, 115, 109, 1, 0, 0, 0, 1, 4, 1, 96, 0, 0, 3, 2, 1, 0,
    10, 16, 1, 14, 0, 2, 105, 31, 64, 1, 3, 0, 0, 11, 0, 11, 26, 11
  ]);

  function capabilities() {
    if (typeof WebAssembly !== "object" || WebAssembly === null ||
        typeof WebAssembly.validate !== "function" ||
        typeof WebAssembly.Module !== "function") {
      return { wasm: false, missing: ["WebAssembly"] };
    }
    var simd = false;
    try { simd = WebAssembly.validate(SIMD_PROBE) === true; } catch (e) { simd = false; }
    var finalEh = false;
    try { new WebAssembly.Module(EH_PROBE); finalEh = true; } catch (e) { finalEh = false; }
    var missing = [];
    if (!simd) missing.push("fixed-width SIMD");
    if (!finalEh) missing.push("final exception handling (exnref/try_table)");
    return { wasm: true, simd: simd, finalEh: finalEh, missing: missing };
  }

  function copyFor(reason, detail) {
    if (reason === "wasm") {
      return {
        title: "This browser can't run Renly's Tools",
        message: "WebAssembly is unavailable or blocked in this browser. Renly's Tools needs JavaScript and WebAssembly; enable WebAssembly or update to one of the supported browsers below.",
        detail: detail || "WebAssembly is unavailable or blocked."
      };
    }
    if (reason === "features") {
      return {
        title: "Renly's Tools needs a newer browser",
        message: "This browser is missing WebAssembly features that Renly's Tools needs, or WebAssembly is blocked by a browser setting or extension. Update it, allow WebAssembly, or open the site in one of the supported browsers below.",
        detail: detail || "Required WebAssembly features are unavailable."
      };
    }
    return {
      title: "Renly's Tools couldn't start",
      message: "Your browser supports the required WebAssembly features, but the app didn't finish loading. Reload the page; if it still fails, check that an extension, privacy setting, or browser policy isn't blocking WebAssembly, or try a supported browser below.",
      detail: detail || "The app did not finish starting."
    };
  }

  function clearWatchdog() {
    if (watchdog) {
      clearTimeout(watchdog);
      watchdog = null;
    }
  }

  function showFailure(reason, detail) {
    if (failed) return;
    failed = true;
    window.__poeBootBlocked = true;
    clearWatchdog();
    if (!overlay || !failure) return;

    var copy = copyFor(reason, detail);
    overlay.dataset.state = "failed";
    overlay.dataset.reason = reason;
    if (loader) loader.hidden = true;
    failure.hidden = false;
    if (failureTitle) failureTitle.textContent = copy.title;
    if (failureMessage) failureMessage.textContent = copy.message;
    if (failureDetail) {
      failureDetail.textContent = copy.detail;
      failureDetail.hidden = false;
    }
    // Blazor's own error strip is redundant while the startup panel is shown.
    var errorUi = document.getElementById("blazor-error-ui");
    if (errorUi) errorUi.style.display = "none";
    if (typeof failure.focus === "function") failure.focus();
  }

  function observeBootCompletion() {
    var app = document.getElementById("app");
    if (!app || !window.MutationObserver) return;
    appObserver = new MutationObserver(function () {
      if (document.querySelector(".boot-overlay")) return;
      ready = true;
      clearWatchdog();
      if (errorObserver) {
        errorObserver.disconnect();
        errorObserver = null;
      }
      if (appObserver) {
        appObserver.disconnect();
        appObserver = null;
      }
    });
    appObserver.observe(app, { childList: true });
  }

  function startError(error) {
    var message = error && (error.message || String(error))
      ? (error.message || String(error))
      : "Unknown startup error";
    showFailure("error", "Startup error: " + message);
  }

  function boot() {
    if (reload) {
      reload.addEventListener("click", function () {
        window.location.reload();
      });
    }

    var caps = capabilities();
    if (!caps.wasm) {
      showFailure("wasm", "WebAssembly is unavailable or blocked in this browser.");
      return;
    }
    if (!caps.simd || !caps.finalEh) {
      showFailure("features", "WebAssembly checks failed: " + caps.missing.join("; ") + ".");
      return;
    }
    if (!blazorSrc) {
      showFailure("error", "The Blazor runtime script path is missing.");
      return;
    }

    if (overlay) overlay.dataset.state = "loading";
    observeBootCompletion();

    // Blazor sets #blazor-error-ui to display:block if startup fails after
    // Blazor.start() resolves (its entry point catches that error itself).
    var errorUi = document.getElementById("blazor-error-ui");
    if (errorUi && window.MutationObserver) {
      errorObserver = new MutationObserver(function () {
        if (errorUi.style.display === "block" && !ready) {
          showFailure("error", "The app reported an unhandled startup error.");
        }
      });
      errorObserver.observe(errorUi, { attributes: true, attributeFilter: ["style", "class"] });
    }

    watchdog = setTimeout(function () {
      if (!ready && document.querySelector(".boot-overlay")) {
        showFailure("timeout", "The app took longer than expected to start. A slow connection or stalled download can cause this.");
      }
    }, timeoutMs);

    var element = document.createElement("script");
    element.src = blazorSrc;
    element.async = true;
    element.setAttribute("autostart", "false");
    element.onload = function () {
      if (failed) return;
      if (!window.Blazor || typeof window.Blazor.start !== "function") {
        showFailure("error", "The Blazor runtime did not initialize.");
        return;
      }
      try {
        var started = window.Blazor.start();
        if (started && typeof started.catch === "function") started.catch(startError);
        else Promise.resolve(started).catch(startError);
      } catch (error) {
        startError(error);
      }
    };
    element.onerror = function () {
      showFailure("error", "The Blazor runtime script failed to load.");
    };
    document.body.appendChild(element);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", boot);
  } else {
    boot();
  }
})();
