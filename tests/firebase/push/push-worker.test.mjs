import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { test } from "node:test";
import { createContext, runInContext } from "node:vm";

const source = await readFile(
  new URL("../../../MyTransportAppWASM/wwwroot/js/push-worker-handler.js", import.meta.url),
  "utf8"
);

function worker(scope = "https://example.com/MyTransportProject/") {
  const handlers = {};
  const shown = [];
  const opened = [];
  const self = {
    location: new URL("https://example.com/MyTransportProject/service-worker.js"),
    registration: {
      scope,
      showNotification: async (title, options) => {
        shown.push({ title, options });
      }
    },
    clients: {
      matchAll: async () => [],
      openWindow: async (target) => {
        opened.push(target);
      }
    },
    addEventListener: (name, handler) => {
      handlers[name] = handler;
    }
  };
  const ctx = createContext({ URL, self });
  runInContext(source, ctx);
  self.pushWorkerHandler.registerListeners();
  return { self, handlers, shown, opened };
}

test("unified push handler displays a push payload and opens its app path when tapped", async () => {
  const instance = worker();
  let pushDone;
  instance.handlers.push({
    data: { json: () => ({ data: { title: "Bus update", body: "Arriving", url: "map" } }) },
    waitUntil: (promise) => { pushDone = promise; }
  });
  await pushDone;

  assert.equal(instance.shown.length, 1);
  assert.equal(instance.shown[0].title, "Bus update");
  assert.equal(instance.shown[0].options.data.url, "https://example.com/MyTransportProject/map");
  assert.equal(instance.shown[0].options.icon, "https://example.com/MyTransportProject/myTransport.svg");

  let clickDone;
  instance.handlers.notificationclick({
    notification: { data: instance.shown[0].options.data, close() {} },
    waitUntil: (promise) => { clickDone = promise; }
  });
  await clickDone;
  assert.deepEqual(instance.opened, ["https://example.com/MyTransportProject/map"]);
});

test("unified push handler confines external and malformed URLs to the app scope", async () => {
  const instance = worker();
  let pushDone;
  instance.handlers.push({
    data: { json: () => ({ data: { title: "Alert", url: "https://outside.example/" } }) },
    waitUntil: (promise) => { pushDone = promise; }
  });
  await pushDone;
  assert.equal(instance.shown[0].options.data.url, "https://example.com/MyTransportProject/");

  let badUrlDone;
  instance.handlers.push({
    data: { json: () => ({ data: { title: "Bad URL", url: "http://[::1" } }) },
    waitUntil: (promise) => { badUrlDone = promise; }
  });
  await badUrlDone;
  assert.equal(instance.shown[1].options.data.url, "https://example.com/MyTransportProject/");
});

test("unified push handler ignores empty push payloads without throwing", async () => {
  const instance = worker();
  let pushDone;
  instance.handlers.push({
    data: null,
    waitUntil: (promise) => { pushDone = promise; }
  });
  await pushDone;
  assert.equal(instance.shown.length, 0);
});
