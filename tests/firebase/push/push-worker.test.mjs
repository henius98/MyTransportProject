import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { test } from "node:test";
import { createContext, runInContext } from "node:vm";

const source = await readFile(new URL("../../../MyTransportAppWASM/wwwroot/firebase-messaging-sw.js", import.meta.url), "utf8");

function worker() {
    const config = { apiKey: "public-key", projectId: "test" };
    const url = new URL("https://example.com/MyTransportProject/firebase-messaging-sw.js");
    url.searchParams.set("config", JSON.stringify(config));
    const handlers = {};
    const shown = [];
    const opened = [];
    let backgroundMessage;
    let initialized;
    const self = {
        location: url,
        registration: {
            scope: "https://example.com/MyTransportProject/",
            showNotification: async (title, options) => { shown.push({ title, options }); }
        },
        addEventListener: (name, handler) => { handlers[name] = handler; }
    };
    const firebase = {
        initializeApp: value => { initialized = value; },
        messaging: () => ({ onBackgroundMessage: handler => { backgroundMessage = handler; } })
    };
    const clients = {
        matchAll: async () => [],
        openWindow: async target => { opened.push(target); }
    };
    const imported = [];
    runInContext(source, createContext({ URL, self, firebase, clients, importScripts: script => { imported.push(script); } }));
    return { config, initialized, handlers, shown, opened, imported, onBackgroundMessage: payload => backgroundMessage(payload) };
}

test("the worker displays a data-only push and opens its app path when tapped", async () => {
    const instance = worker();
    assert.deepEqual(JSON.parse(JSON.stringify(instance.initialized)), instance.config);
    await instance.onBackgroundMessage({ data: { title: "Bus update", body: "Arriving", url: "map" } });
    assert.equal(instance.shown.length, 1);
    assert.equal(instance.shown[0].title, "Bus update");
    assert.equal(instance.shown[0].options.data.url, "https://example.com/MyTransportProject/map");
    let completion;
    instance.handlers.notificationclick({
        notification: { data: instance.shown[0].options.data, close() {} },
        waitUntil: promise => { completion = promise; }
    });
    await completion;
    assert.deepEqual(instance.opened, ["https://example.com/MyTransportProject/map"]);
});

test("the worker avoids duplicate notification payloads and confines links to the app", async () => {
    const instance = worker();
    await instance.onBackgroundMessage({ notification: { title: "FCM displays this" } });
    assert.equal(instance.shown.length, 0);
    await instance.onBackgroundMessage({ data: { title: "Alert", url: "https://outside.example/" } });
    assert.equal(instance.shown[0].options.data.url, "https://example.com/MyTransportProject/");
});

test("the worker loads SDK scripts from allowlisted gstatic sdkBase and rejects untrusted origins", () => {
    const config = { apiKey: "public-key", projectId: "test" };
    const url = new URL("https://example.com/MyTransportProject/firebase-messaging-sw.js");
    url.searchParams.set("config", JSON.stringify(config));
    url.searchParams.set("sdkBase", "https://www.gstatic.com/firebasejs/10.14.1");
    const imported = [];
    const self = {
        location: url,
        registration: { scope: "https://example.com/MyTransportProject/firebase-cloud-messaging-push-scope/" },
        addEventListener: () => {}
    };
    const firebase = {
        initializeApp: () => {},
        messaging: () => ({ onBackgroundMessage: () => {} })
    };
    runInContext(source, createContext({ URL, self, firebase, clients: {}, importScripts: s => imported.push(s) }));
    assert.deepEqual(imported, [
        "https://www.gstatic.com/firebasejs/10.14.1/firebase-app-compat.js",
        "https://www.gstatic.com/firebasejs/10.14.1/firebase-messaging-compat.js"
    ]);

    // Untrusted sdkBase falls back to pinned default
    const untrustedUrl = new URL("https://example.com/MyTransportProject/firebase-messaging-sw.js");
    untrustedUrl.searchParams.set("config", JSON.stringify(config));
    untrustedUrl.searchParams.set("sdkBase", "https://evil.example/firebase/10.14.1");
    const fallbackImported = [];
    runInContext(source, createContext({
        URL,
        self: { ...self, location: untrustedUrl },
        firebase,
        clients: {},
        importScripts: s => fallbackImported.push(s)
    }));
    assert.deepEqual(fallbackImported, [
        "https://www.gstatic.com/firebasejs/11.4.0/firebase-app-compat.js",
        "https://www.gstatic.com/firebasejs/11.4.0/firebase-messaging-compat.js"
    ]);
});

test("the worker ignores missing or invalid config without throwing", () => {
    const url = new URL("https://example.com/MyTransportProject/firebase-messaging-sw.js");
    url.searchParams.set("config", "{not-json");
    const imported = [];
    const self = {
        location: url,
        registration: { scope: "https://example.com/MyTransportProject/firebase-cloud-messaging-push-scope/" },
        addEventListener: () => {}
    };
    runInContext(source, createContext({ URL, self, firebase: {}, clients: {}, importScripts: s => imported.push(s) }));
    assert.equal(imported.length, 0);
});
