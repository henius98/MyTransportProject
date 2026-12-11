// Firebase configuration is passed from the same appsettings used by the page.
// Register this worker only after the user enables notifications.
const DEFAULT_SDK_BASE = "https://www.gstatic.com/firebasejs/11.4.0";
const ALLOWED_SDK_BASE_PATTERN = /^https:\/\/www\.gstatic\.com\/firebasejs\/\d+\.\d+\.\d+$/;

function getAppScope() {
  return new URL("./", self.location.href).href;
}

function resolveTargetUrl(rawUrl) {
  const scope = getAppScope();
  const requested = new URL(rawUrl || scope, scope);
  return requested.origin === self.location.origin && requested.href.startsWith(scope)
    ? requested.href : scope;
}

function resolveSdkBase(rawSdkBase) {
  return typeof rawSdkBase === "string" && ALLOWED_SDK_BASE_PATTERN.test(rawSdkBase)
    ? rawSdkBase
    : DEFAULT_SDK_BASE;
}

function parseConfig(rawConfig) {
  if (!rawConfig) return null;
  try {
    const parsed = JSON.parse(rawConfig);
    return parsed && typeof parsed === "object" && !Array.isArray(parsed) ? parsed : null;
  } catch {
    return null;
  }
}

self.addEventListener("notificationclick", event => {
  event.notification.close();
  const target = resolveTargetUrl(event.notification.data?.url);

  event.waitUntil((async () => {
    const windows = await clients.matchAll({ type: "window", includeUncontrolled: true });
    const existing = windows.find(client => client.url === target);
    if (existing) return existing.focus();
    return clients.openWindow(target);
  })());
});

const params = new URL(self.location.href).searchParams;
const config = parseConfig(params.get("config"));
if (config) {
  const sdkBase = resolveSdkBase(params.get("sdkBase"));
  importScripts(`${sdkBase}/firebase-app-compat.js`);
  importScripts(`${sdkBase}/firebase-messaging-compat.js`);
  firebase.initializeApp(config);

  firebase.messaging().onBackgroundMessage(payload => {
    // FCM displays notification payloads itself. Data-only messages need this display.
    if (payload.notification || !payload.data?.title) return;
    const url = resolveTargetUrl(payload.data.url);
    return self.registration.showNotification(payload.data.title, {
      body: payload.data.body || "",
      icon: new URL("myTransport.svg", getAppScope()).href,
      data: { url }
    });
  });
}
