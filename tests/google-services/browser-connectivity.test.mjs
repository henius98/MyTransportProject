import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { test } from "node:test";
import { createContext, SourceTextModule } from "node:vm";

const source = await readFile(
  new URL(
    "../../MyTransportAppWASM/wwwroot/js/browser-connectivity.js",
    import.meta.url,
  ),
  "utf8",
);

async function loadConnectivityModule(fakeWindow) {
  const context = createContext({
    window: fakeWindow,
  });
  const module = new SourceTextModule(source, { context });
  await module.link(() => {
    throw new Error("browser-connectivity.js must not import other modules");
  });
  await module.evaluate();
  return module.namespace;
}

function createFakeWindow() {
  const listeners = new Map();
  return {
    listeners,
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, new Set());
      listeners.get(type).add(fn);
    },
    removeEventListener(type, fn) {
      listeners.get(type)?.delete(fn);
    },
    dispatch(type) {
      for (const fn of [...(listeners.get(type) ?? [])]) {
        fn();
      }
    },
  };
}

test("onOnline registers a single window online listener, invokes OnBrowserOnline, and disposes cleanly", async () => {
  const fakeWindow = createFakeWindow();
  const connectivity = await loadConnectivityModule(fakeWindow);

  const firstCalls = [];
  connectivity.onOnline({
    invokeMethodAsync(name) {
      firstCalls.push(name);
      return Promise.resolve();
    },
  });

  assert.equal(fakeWindow.listeners.get("online")?.size, 1);
  fakeWindow.dispatch("online");
  assert.deepEqual(firstCalls, ["OnBrowserOnline"]);

  // Re-attaching replaces the prior listener without leaking duplicates and swallows rejections.
  const secondCalls = [];
  connectivity.onOnline({
    invokeMethodAsync(name) {
      secondCalls.push(name);
      return Promise.reject(new Error("disposed"));
    },
  });

  assert.equal(fakeWindow.listeners.get("online")?.size, 1);
  fakeWindow.dispatch("online");
  assert.deepEqual(firstCalls, ["OnBrowserOnline"]);
  assert.deepEqual(secondCalls, ["OnBrowserOnline"]);

  connectivity.disposeOnlineListener();
  assert.equal(fakeWindow.listeners.get("online")?.size, 0);
  fakeWindow.dispatch("online");
  assert.deepEqual(secondCalls, ["OnBrowserOnline"]);
});
