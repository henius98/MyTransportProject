(function () {
  function startBlazor() {
    Blazor.start({
      loadBootResource: function (type, name, defaultUri, integrity) {
        if (
          (type !== "dotnetwasm" && type !== "assembly") ||
          typeof DecompressionStream !== "function" ||
          !window.wasmGzip ||
          !window.wasmGzip.canVerifyIntegrity(integrity) ||
          (navigator.serviceWorker && navigator.serviceWorker.controller)
        ) {
          return undefined;
        }
        var fallbackFetch = function () {
          return fetch(
            defaultUri,
            integrity ? { integrity: integrity } : undefined,
          );
        };
        var gzUri = new URL(defaultUri, document.baseURI);
        gzUri.pathname += ".gz";
        return window.wasmGzip
          .fetchDecompressedWasm(gzUri.href, integrity)
          .then(function (decompressed) {
            return decompressed || fallbackFetch();
          });
      },
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", startBlazor, { once: true });
  } else {
    startBlazor();
  }
})();

(function () {
  var pendingStaticDataResetHour = null;
  function postStaticDataResetHour(worker, resetHour) {
    var messageType =
      window.staticDataCache && window.staticDataCache.CONFIG_MESSAGE_TYPE;
    if (
      worker &&
      typeof worker.postMessage === "function" &&
      typeof resetHour === "number" &&
      messageType
    ) {
      worker.postMessage({ type: messageType, resetHour: resetHour });
    }
  }

  window.syncStaticDataResetHour = function (resetHour) {
    pendingStaticDataResetHour = resetHour;
    if (!("serviceWorker" in navigator)) {
      return;
    }
    postStaticDataResetHour(navigator.serviceWorker.controller, resetHour);
    if (
      navigator.serviceWorker.ready &&
      typeof navigator.serviceWorker.ready.then === "function"
    ) {
      navigator.serviceWorker.ready
        .then(function (registration) {
          if (
            registration &&
            registration.active &&
            pendingStaticDataResetHour !== null
          ) {
            postStaticDataResetHour(
              registration.active,
              pendingStaticDataResetHour,
            );
          }
        })
        .catch(function () {});
    }
  };

  if ("serviceWorker" in navigator) {
    navigator.serviceWorker.addEventListener("controllerchange", function () {
      if (pendingStaticDataResetHour !== null) {
        postStaticDataResetHour(
          navigator.serviceWorker.controller,
          pendingStaticDataResetHour,
        );
      }
    });
    window.addEventListener(
      "load",
      function () {
        var register = function () {
          navigator.serviceWorker.register("service-worker.js", {
            updateViaCache: "none",
          });
        };
        if ("requestIdleCallback" in window) {
          requestIdleCallback(register, { timeout: 2500 });
        } else {
          setTimeout(register, 1000);
        }
      },
      { once: true },
    );
  }
})();

window.dialogHelper = {
  showModal: function (id) {
    var el = document.getElementById(id);
    if (el && typeof el.showModal === "function" && !el.open) el.showModal();
  },
  close: function (id) {
    var el = document.getElementById(id);
    if (el && typeof el.close === "function" && el.open) el.close();
  },
  showModalElement: function (el) {
    if (el && typeof el.showModal === "function" && !el.open) el.showModal();
  },
  closeElement: function (el) {
    if (el && typeof el.close === "function" && el.open) el.close();
  },
};

window.inputHelper = {
  attachArrowKeyGuard: function (input) {
    if (!input || input.dataset.arrowGuardAttached) return;
    input.dataset.arrowGuardAttached = "1";
    input.addEventListener("keydown", function (event) {
      if (event.key === "ArrowUp" || event.key === "ArrowDown") {
        event.preventDefault();
      }
    });
  },
};

window.navigationHelper = {
  collapseMobileMenu: function () {
    var toggler = document.querySelector(".navbar-toggler");
    if (toggler && toggler.checked) toggler.click();
  },
};

if (
  typeof HTMLDialogElement !== "undefined" &&
  !("closedBy" in HTMLDialogElement.prototype)
) {
  document.addEventListener("click", function (event) {
    var dialog = event.target && event.target.closest && event.target.closest("dialog");
    if (dialog && dialog.getAttribute("closedby") === "any") {
      if (event.target !== dialog) return;
      var rect = dialog.getBoundingClientRect();
      var isDialogContent =
        rect.top <= event.clientY &&
        event.clientY <= rect.top + rect.height &&
        rect.left <= event.clientX &&
        event.clientX <= rect.left + rect.width;
      if (!isDialogContent) dialog.close();
    }
  });
}
