import { getFirebaseApp, firebaseSdkBase } from "./firebase-config.js";
import { getAuthContext, requireSignedInUser } from "./firebase-auth.js";

let contextPromise;
let callablePromise;
let foregroundListener;

function supported() {
  return (
    isSecureContext && "serviceWorker" in navigator && "Notification" in window
  );
}

async function getContext() {
  if (!contextPromise) {
    const pending = Promise.all([
      getFirebaseApp(),
      import(`${firebaseSdkBase}/firebase-messaging.js`),
    ]).then(async ([app, sdk]) => {
      if (!(await sdk.isSupported()))
        throw new Error("Push notifications are unavailable in this browser.");
      const vapidKey = app.options.webPushVapidKey;
      if (!vapidKey || !app.options.messagingSenderId) {
        throw new Error("Web Push is not configured for this app yet.");
      }
      return { app, sdk, messaging: sdk.getMessaging(app), vapidKey };
    });
    contextPromise = pending;
    void pending.catch(() => {
      if (contextPromise === pending) contextPromise = null;
    });
  }
  return contextPromise;
}

async function updateRegistration(uid, action, token) {
  await requireSignedInUser(uid);
  if (!callablePromise) {
    const pending = Promise.all([
      getFirebaseApp(),
      import(`${firebaseSdkBase}/firebase-functions.js`),
    ]).then(([app, sdk]) =>
      sdk.httpsCallable(sdk.getFunctions(app, "asia-southeast1"), "pushRegistration"),
    );
    callablePromise = pending;
    void pending.catch(() => {
      if (callablePromise === pending) callablePromise = null;
    });
  }
  const callable = await callablePromise;
  await requireSignedInUser(uid);
  await callable({ action, token });
}

const pushWorkerScopeUrl = new URL("../firebase-cloud-messaging-push-scope/", import.meta.url);
const appScopeUrl = new URL("../", import.meta.url);

async function workerRegistration(app) {
  const { apiKey, appId, authDomain, messagingSenderId, projectId } =
    app.options;
  const config = { apiKey, appId, authDomain, messagingSenderId, projectId };
  const url = new URL("../firebase-messaging-sw.js", import.meta.url);
  url.searchParams.set("config", JSON.stringify(config));
  url.searchParams.set("sdkBase", firebaseSdkBase);
  return navigator.serviceWorker.register(url.href, {
    scope: pushWorkerScopeUrl.pathname,
  });
}

function detachForegroundListener() {
  if (foregroundListener) {
    foregroundListener();
    foregroundListener = null;
  }
}

async function listenInForeground(registration) {
  detachForegroundListener();
  const { sdk, messaging } = await getContext();
  const unsubscribe = sdk.onMessage(messaging, (payload) => {
    const data = payload.data || payload.notification;
    if (!data?.title || !localStorage.getItem("push-token")) return;
    const scope = appScopeUrl.href;
    const requested = new URL(data.url || scope, scope);
    const url =
      requested.origin === location.origin && requested.href.startsWith(scope)
        ? requested.href
        : scope;
    void registration.showNotification(data.title, {
      body: data.body || "",
      icon: new URL("myTransport.svg", scope).href,
      data: { url },
    });
  });
  foregroundListener = typeof unsubscribe === "function" ? unsubscribe : () => {};
}

export async function status(uid) {
    if (!supported()) return "unsupported";
    if (Notification.permission === "denied") return "denied";
    const registration = await navigator.serviceWorker.getRegistration(
      pushWorkerScopeUrl.href,
    );
    if (!registration || !(await registration.pushManager.getSubscription()))
      return "disabled";
    if (uid) {
      try {
        const { app, sdk, messaging, vapidKey } = await getContext();
        const current = await workerRegistration(app);
        const token = await sdk.getToken(messaging, {
          vapidKey,
          serviceWorkerRegistration: current,
        });
        if (token) {
          const old = localStorage.getItem("push-token");
          const oldUid = localStorage.getItem("push-uid");
          if (old !== token || oldUid !== uid) {
            try {
              await updateRegistration(uid, "add", token);
            } catch (error) {
              console.warn("Could not refresh push registration:", error.message);
              return "disabled";
            }
            if (old && old !== token)
              await updateRegistration(uid, "remove", old);
            localStorage.setItem("push-token", token);
            localStorage.setItem("push-uid", uid);
          }
          await listenInForeground(current);
        } else if (localStorage.getItem("push-uid") !== uid) {
          return "disabled";
        }
      } catch (error) {
        console.warn("Could not refresh push registration:", error.message);
        if (!localStorage.getItem("push-token") || localStorage.getItem("push-uid") !== uid)
          return "disabled";
      }
    }
    return "enabled";
}

export async function enable(uid) {
    if (!supported())
      throw new Error(
        "Push notifications require HTTPS and a supported browser.",
      );
    // Start the permission prompt while the user click still has browser activation.
    const permissionPromise = Notification.requestPermission();
    const { auth } = await getAuthContext();
    if (auth.currentUser?.uid !== uid)
      throw new Error("Sign in to enable notifications.");
    const permission = await permissionPromise;
    if (permission !== "granted")
      throw new Error(
        "Allow notifications in your browser settings, then try again.",
      );
    const { app, sdk, messaging, vapidKey } = await getContext();
    const registration = await workerRegistration(app);
    const token = await sdk.getToken(messaging, {
      vapidKey,
      serviceWorkerRegistration: registration,
    });
    if (!token)
      throw new Error("This device could not subscribe to push notifications.");
    try {
      await updateRegistration(uid, "add", token);
    } catch (error) {
      await rollbackSubscription(sdk, messaging, registration);
      throw error;
    }
    localStorage.setItem("push-token", token);
    localStorage.setItem("push-uid", uid);
    await listenInForeground(registration);
    return true;
}

async function rollbackSubscription(sdk, messaging, registration) {
  try {
    if (await sdk.deleteToken(messaging)) return;
  } catch {
    // Fall through to PushSubscription.unsubscribe()
  }
  try {
    const subscription = await registration?.pushManager?.getSubscription();
    if (subscription) await subscription.unsubscribe();
  } catch {
    // Best-effort cleanup; preserve original enable() error
  }
}

export async function disable(uid) {
    detachForegroundListener();
    const token = localStorage.getItem("push-token");
    const registration = supported()
      ? await navigator.serviceWorker.getRegistration(pushWorkerScopeUrl.href)
      : null;
    const subscription = registration
      ? await registration.pushManager.getSubscription()
      : null;
    if (!token && !subscription) {
      localStorage.removeItem("push-uid");
      return true;
    }
    let unsubscribed = false;
    let removed = false;
    let failure;
    if (supported()) {
      try {
        const { sdk, messaging } = await getContext();
        unsubscribed = await sdk.deleteToken(messaging);
      } catch (error) {
        failure = error;
      }
    }
    if (!unsubscribed && subscription) {
      try {
        unsubscribed = await subscription.unsubscribe();
      } catch (error) {
        failure = error;
      }
    }
    if (token && uid) {
      try {
        await updateRegistration(uid, "remove", token);
        removed = true;
      } catch (error) {
        failure = error;
      }
    }
    if (!unsubscribed && !removed)
      throw failure || new Error("Could not turn off notifications.");
    localStorage.removeItem("push-token");
    localStorage.removeItem("push-uid");
    return true;
}

export async function ensureForegroundListener() {
  if (
    !supported() ||
    Notification.permission !== "granted" ||
    !localStorage.getItem("push-token")
  ) {
    return;
  }
  try {
    const registration = await navigator.serviceWorker.getRegistration(
      pushWorkerScopeUrl.href,
    );
    if (registration) await listenInForeground(registration);
  } catch (error) {
    console.warn("Foreground notifications are unavailable:", error.message);
  }
}
