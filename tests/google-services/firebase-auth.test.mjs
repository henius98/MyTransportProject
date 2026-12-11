import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { test } from "node:test";
import { createContext, SourceTextModule, SyntheticModule } from "node:vm";

const authSource = await readFile(new URL("../../MyTransportAppWASM/wwwroot/js/firebase-auth.js", import.meta.url), "utf8");
const storeSource = await readFile(new URL("../../MyTransportAppWASM/wwwroot/js/google-token-store.js", import.meta.url), "utf8");

async function setup({ restoredUid = null, restoration = Promise.resolve(), scriptFailure = false, deferScript = false, credentialFailure = false } = {}) {
    const storage = new Map();
    const callbacks = [];
    const state = { scripts: [], prompts: 0, cancellations: 0, autoSelectDisabled: 0, credentials: [], popups: 0, warnings: [], pushDisabled: [] };
    const auth = { currentUser: null, authStateReady: async () => {
        await restoration;
        state.notifyUser(restoredUid);
    } };
    const window = {};
    const googleIdentity = {
        initialize: options => { state.oneTapOptions = options; },
        prompt: () => { state.prompts++; },
        cancel: () => { state.cancellations++; },
        disableAutoSelect: () => { state.autoSelectDisabled++; }
    };
    const oauth2 = {
        initTokenClient: options => {
            state.tokenClientOptions = options;
            return {
                requestAccessToken: reqOptions => {
                    state.tokenRequests = (state.tokenRequests || 0) + 1;
                    state.tokenRequestOptions = reqOptions;
                    if (state.tokenResponse) {
                        options.callback(state.tokenResponse);
                    } else if (state.tokenError) {
                        options.error_callback(state.tokenError);
                    }
                }
            };
        }
    };
    state.loadScript = () => {
        window.google = { accounts: { id: googleIdentity, oauth2 } };
        state.scripts[0].onload();
    };
    const context = createContext({
        window, console: { ...console, warn: (...args) => state.warnings.push(args) },
        document: {
            createElement: tag => { assert.equal(tag, "script"); return {}; },
            head: { appendChild: script => {
                state.scripts.push(script);
                if (scriptFailure) script.onerror();
                else if (!deferScript) state.loadScript();
            } }
        },
        localStorage: {
            getItem: key => storage.get(key) ?? null,
            setItem: (key, value) => storage.set(key, value),
            removeItem: key => storage.delete(key)
        },
        sessionStorage: {
            getItem: key => storage.get(key) ?? null,
            setItem: (key, value) => storage.set(key, value),
            removeItem: key => storage.delete(key)
        }
    });
    const sdk = new SyntheticModule(["getAuth", "GoogleAuthProvider", "onAuthStateChanged", "signOut", "signInWithCredential", "signInWithPopup"], function () {
        this.setExport("getAuth", () => auth);
        this.setExport("GoogleAuthProvider", class {
            setCustomParameters() {}
            static credential(idToken, accessToken) { return { idToken, accessToken }; }
        });
        this.setExport("onAuthStateChanged", (_auth, callback) => { callbacks.push(callback); return () => {}; });
        // Keep the notification deferred so explicit sign-out must clear tokens before returning.
        this.setExport("signOut", async () => { auth.currentUser = null; });
        this.setExport("signInWithCredential", async (target, credential) => {
            assert.equal(target, auth);
            state.credentials.push(credential.idToken || credential.accessToken);
            if (credentialFailure) throw Object.assign(new Error("Rejected"), { code: "auth/invalid-credential" });
            state.notifyUser(credential.accessToken ? "gis-user" : "one-tap-user");
            return { user: auth.currentUser };
        });
        this.setExport("signInWithPopup", async () => {
            state.popups++;
            state.notifyUser("popup-user");
            return { user: auth.currentUser };
        });
    }, { context });
    await sdk.link(() => assert.fail("Unexpected SDK dependency"));
    await sdk.evaluate();
    const config = new SyntheticModule(["getFirebaseApp", "firebaseSdkBase"], function () {
        this.setExport("getFirebaseApp", async () => ({ options: state.appOptions || {} }));
        this.setExport("firebaseSdkBase", "https://firebase.test");
    }, { context });
    const pushModule = new SyntheticModule(["disable"], function () {
        this.setExport("disable", async uid => {
            state.pushDisabled.push(uid);
            return true;
        });
    }, { context });
    await pushModule.link(() => assert.fail("Unexpected push dependency"));
    await pushModule.evaluate();
    const store = new SourceTextModule(storeSource, { context });
    const module = new SourceTextModule(authSource, {
        context,
        importModuleDynamically(specifier) {
            if (specifier === "./push-notifications.js") return pushModule;
            assert.equal(specifier, "https://firebase.test/firebase-auth.js");
            return sdk;
        }
    });
    await module.link(specifier => {
        if (specifier === "./google-token-store.js") return store;
        assert.equal(specifier, "./firebase-config.js");
        return config;
    });
    await module.evaluate();
    for (const service of ["calendar", "tasks"]) {
        store.namespace.setConnection(service, { uid: "user-a", accessToken: `saved-${service}`, expiresAt: 9999999 });
    }
    return Object.assign(state, {
        api: module.namespace, window, storage, callbacks,
        notifyUser(uid) {
            auth.currentUser = uid ? { uid } : null;
            callbacks.forEach(callback => callback(auth.currentUser));
        }
    });
}

test("Firebase restoration preserves saved access while waiting for the first signed-in account", async () => {
    const state = await setup();
    await state.api.getAuthContext();
    assert.equal(state.storage.size, 1);
    state.notifyUser("user-a");
    assert.equal(state.storage.size, 1);
    await state.api.getAuthContext();
    assert.equal(state.callbacks.length, 1);
});

test("an initially signed-out Firebase session clears saved access without loading Google services", async () => {
    const state = await setup();
    await state.api.getAuthContext();
    state.notifyUser(null);
    assert.equal(state.storage.size, 0);
});

test("signing out from any page clears saved access before returning", async () => {
    const state = await setup();
    await state.api.getAuthContext();
    state.notifyUser("user-a");
    assert.equal(state.window.firebaseAuthInterop, undefined);
    assert.equal(await state.api.signOut(), true);
    assert.equal(state.storage.size, 0);
    assert.deepEqual(state.pushDisabled, []);
});

test("signing out unregisters push notifications via module import when a push token exists", async () => {
    const state = await setup();
    await state.api.getAuthContext();
    state.notifyUser("user-a");
    state.storage.set("push-token", "fcm-123");
    assert.equal(await state.api.signOut(), true);
    assert.deepEqual(state.pushDisabled, ["user-a"]);
});

test("account changes and sign-out notifications clear saved access without loading Google services", async () => {
    for (const uid of [null, "user-b"]) {
        const state = await setup();
        await state.api.getAuthContext();
        state.notifyUser("user-a");
        state.notifyUser(uid);
        state.notifyUser("user-a");
        assert.equal(state.storage.size, 0);
    }
});

const clientId = "test-client.apps.googleusercontent.com";
const nextTurn = () => new Promise(resolve => setImmediate(resolve));

test("One Tap waits for session restoration and prompts only once for a signed-out visitor", async () => {
    let restore;
    const state = await setup({ restoration: new Promise(resolve => { restore = resolve; }) });
    const starting = state.api.initializeOneTap(clientId);
    await nextTurn();
    assert.equal(state.scripts.length, 0);
    restore();
    await starting;
    await state.api.initializeOneTap(clientId);
    assert.equal(state.scripts.length, 1);
    assert.equal(state.scripts[0].src, "https://accounts.google.com/gsi/client");
    assert.equal(state.prompts, 1);
    assert.equal(state.oneTapOptions.client_id, clientId);
    assert.equal(state.oneTapOptions.auto_select, false);
});

test("One Tap skips unconfigured apps and restored signed-in sessions", async () => {
    for (const id of [null, "", "   "]) {
        const state = await setup();
        await state.api.initializeOneTap(id);
        assert.equal(state.scripts.length, 0);
    }
    const state = await setup({ restoredUid: "user-a" });
    await state.api.initializeOneTap(clientId);
    assert.equal(state.scripts.length, 0);
    assert.equal(state.prompts, 0);
    assert.equal(state.storage.size, 1);
});

test("One Tap exchanges the Google credential through Firebase and notifies Blazor", async () => {
    const state = await setup();
    const profiles = [];
    await state.api.onAuthStateChanged({ invokeMethodAsync: async (method, profile) => {
        assert.equal(method, "OnAuthStateChanged");
        profiles.push(profile);
    } });
    await state.api.initializeOneTap(clientId);
    await state.oneTapOptions.callback({ credential: "google-id-token" });
    assert.deepEqual(state.credentials, ["google-id-token"]);
    assert.equal(profiles.at(-1).uid, "one-tap-user");
    assert.equal(state.cancellations, 1);
    await state.oneTapOptions.callback({ credential: "duplicate" });
    assert.deepEqual(state.credentials, ["google-id-token"]);
});

test("manual login cancels One Tap and ignores a delayed credential", async () => {
    const state = await setup();
    await state.api.initializeOneTap(clientId);
    state.api.cancelOneTap();
    await state.oneTapOptions.callback({ credential: "stale-token" });
    const user = await state.api.signInWithGoogle();
    assert.equal(user.uid, "popup-user");
    assert.deepEqual(state.credentials, []);
    assert.equal(state.popups, 1);
});

test("sign-out disables automatic selection and prevents One Tap reopening", async () => {
    const state = await setup();
    await state.api.initializeOneTap(clientId);
    await state.api.signOut();
    await state.oneTapOptions.callback({ credential: "stale-token" });
    await state.api.initializeOneTap(clientId);
    assert.equal(state.autoSelectDisabled, 1);
    assert.equal(state.prompts, 1);
    assert.deepEqual(state.credentials, []);
});

test("cancellation or signing in while Google's script loads prevents a late prompt", async () => {
    for (const cancel of [state => state.api.cancelOneTap(), state => state.notifyUser("user-a")]) {
        const state = await setup({ deferScript: true });
        const starting = state.api.initializeOneTap(clientId);
        await nextTurn();
        assert.equal(state.scripts.length, 1);
        cancel(state);
        state.loadScript();
        await starting;
        assert.equal(state.prompts, 0);
    }
});

test("a blocked One Tap script does not break manual sign-in", async () => {
    const state = await setup({ scriptFailure: true });
    await state.api.initializeOneTap(clientId);
    assert.equal(state.warnings.length, 1);
    assert.equal(state.prompts, 0);
    assert.equal((await state.api.signInWithGoogle()).uid, "popup-user");
});

test("One Tap and Google authorization share one pending identity script", async () => {
    const state = await setup({ deferScript: true });
    const loading = state.api.loadGoogleIdentity();
    const oneTap = state.api.initializeOneTap(clientId);
    await nextTurn();
    assert.equal(state.scripts.length, 1);
    state.loadScript();
    await Promise.all([loading, oneTap]);
    assert.equal(state.prompts, 1);
    await state.api.loadGoogleIdentity();
    assert.equal(state.scripts.length, 1);
});

test("a rejected One Tap credential leaves manual sign-in available", async () => {
    const state = await setup({ credentialFailure: true });
    await state.api.initializeOneTap(clientId);
    await state.oneTapOptions.callback({ credential: "rejected-token" });
    assert.equal(state.warnings.length, 1);
    assert.equal(state.warnings[0][1], "auth/invalid-credential");
    assert.equal((await state.api.signInWithGoogle()).uid, "popup-user");
});

test("manual sign-in reuses resolved auth context synchronously and opens popup", async () => {
    const state = await setup();
    await state.api.getAuthContext();
    const user = await state.api.signInWithGoogle();
    assert.equal(user.uid, "popup-user");
    assert.equal(state.popups, 1);
});

test("GIS token client authenticates with signInWithCredential when client ID is provided", async () => {
    const state = await setup();
    state.tokenResponse = { access_token: "gis-access-token" };
    const user = await state.api.signInWithGoogle(clientId);
    assert.equal(user.uid, "gis-user");
    assert.deepEqual(state.credentials, ["gis-access-token"]);
    assert.equal(state.popups, 0);
    assert.equal(state.tokenClientOptions.client_id, clientId);
    assert.equal(state.tokenClientOptions.scope, "email profile openid");
    assert.equal(state.tokenRequestOptions.prompt, "select_account");
});

test("GIS token client authenticates using app.options.googleClientId", async () => {
    const state = await setup();
    state.appOptions = { googleClientId: clientId };
    state.tokenResponse = { access_token: "app-access-token" };
    const user = await state.api.signInWithGoogle();
    assert.equal(user.uid, "gis-user");
    assert.deepEqual(state.credentials, ["app-access-token"]);
    assert.equal(state.popups, 0);
});

test("GIS cancellation maps popup_closed to auth/popup-closed-by-user and suppresses error logging", async () => {
    const state = await setup();
    state.tokenError = { type: "popup_closed" };
    await assert.rejects(
        async () => state.api.signInWithGoogle(clientId),
        err => err.code === "auth/popup-closed-by-user"
    );
});

test("GIS popup blocking maps popup_failed_to_open to auth/popup-blocked", async () => {
    const state = await setup();
    state.tokenError = { type: "popup_failed_to_open" };
    await assert.rejects(
        async () => state.api.signInWithGoogle(clientId),
        err => err.code === "auth/popup-blocked"
    );
});
