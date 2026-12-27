(function (root) {
  function resolveTargetUrl(rawUrl, scope) {
    var baseScope = scope || (typeof self !== "undefined" && self.registration && self.registration.scope) || "/";
    try {
      var requested = new URL(rawUrl || baseScope, baseScope);
      var origin = (typeof self !== "undefined" && self.location && self.location.origin) || new URL(baseScope).origin;
      return requested.origin === origin && requested.href.startsWith(baseScope)
        ? requested.href
        : baseScope;
    } catch (_) {
      return baseScope;
    }
  }

  function parsePushPayload(event) {
    if (!event || !event.data) return null;
    try {
      return event.data.json();
    } catch (_) {
      try {
        var text = event.data.text();
        return text ? { data: { title: text } } : null;
      } catch (_) {
        return null;
      }
    }
  }

  function handlePush(event) {
    var payload = parsePushPayload(event);
    if (!payload) return Promise.resolve();

    var notification = payload.notification || {};
    var data = payload.data || {};
    var title = notification.title || data.title;
    if (!title) return Promise.resolve();

    var scope = (self.registration && self.registration.scope) || "/";
    var url = resolveTargetUrl(data.url || notification.click_action, scope);
    var icon;
    try {
      icon = new URL("myTransport.svg", scope).href;
    } catch (_) {
      icon = "myTransport.svg";
    }

    return self.registration.showNotification(title, {
      body: notification.body || data.body || "",
      icon: notification.icon || icon,
      data: { url: url }
    });
  }

  function handleNotificationClick(event) {
    event.notification.close();
    var scope = (self.registration && self.registration.scope) || "/";
    var target = resolveTargetUrl(event.notification.data && event.notification.data.url, scope);

    return self.clients.matchAll({ type: "window", includeUncontrolled: true }).then(function (windows) {
      var existing = windows.find(function (client) { return client.url === target; });
      if (existing) return existing.focus();
      return self.clients.openWindow(target);
    });
  }

  function registerListeners() {
    if (typeof self === "undefined" || typeof self.addEventListener !== "function") return;
    self.addEventListener("push", function (event) {
      event.waitUntil(handlePush(event));
    });
    self.addEventListener("notificationclick", function (event) {
      event.waitUntil(handleNotificationClick(event));
    });
  }

  var api = {
    resolveTargetUrl: resolveTargetUrl,
    handlePush: handlePush,
    handleNotificationClick: handleNotificationClick,
    registerListeners: registerListeners
  };

  root.pushWorkerHandler = api;
})(typeof self !== "undefined" ? self : globalThis);
