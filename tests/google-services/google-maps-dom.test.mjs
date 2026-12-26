import assert from "node:assert/strict";
import test from "node:test";

import {
  createEndpointFlagElement,
  applyEndpointWeatherBadge,
  createUserMarkerElement,
  updateUserMarkerElement,
} from "../../MyTransportAppWASM/wwwroot/js/google-maps-dom.js";

function installMiniDom() {
  const previousDocument = globalThis.document;

  class FakeElement {
    constructor(tagName) {
      this.tagName = tagName;
      this.className = "";
      this.attributes = new Map();
      this.children = [];
      this.parentNode = null;
      this.textContent = "";
      this.title = "";
    }

    setAttribute(name, value) {
      this.attributes.set(name, String(value));
    }

    getAttribute(name) {
      return this.attributes.get(name) ?? null;
    }

    appendChild(child) {
      child.parentNode = this;
      this.children.push(child);
      return child;
    }

    insertBefore(newNode, referenceNode) {
      const idx = this.children.indexOf(referenceNode);
      newNode.parentNode = this;
      if (idx === -1) {
        this.children.push(newNode);
      } else {
        this.children.splice(idx, 0, newNode);
      }
      return newNode;
    }

    removeChild(child) {
      const idx = this.children.indexOf(child);
      if (idx !== -1) {
        this.children.splice(idx, 1);
        child.parentNode = null;
      }
      return child;
    }

    querySelector(selector) {
      const className = selector.startsWith(".") ? selector.slice(1) : selector;
      for (const child of this.children) {
        if (child.className.split(/\s+/).includes(className)) {
          return child;
        }
        const nested = child.querySelector(selector);
        if (nested) return nested;
      }
      return null;
    }
  }

  globalThis.document = {
    createElement: (tag) => new FakeElement(tag),
    createElementNS: (_ns, tag) => new FakeElement(tag),
  };

  return () => {
    globalThis.document = previousDocument;
  };
}

test("applyEndpointWeatherBadge inserts, replaces, and clears badge safely via textContent", () => {
  const restore = installMiniDom();
  try {
    const flag = createEndpointFlagElement("start");

    applyEndpointWeatherBadge(flag, {
      iconText: "⛈️",
      tempText: "28°",
      rainText: "80%",
      ariaLabel: "Depart weather: <script>alert(1)</script>",
    });

    const chip = flag.querySelector(".route-endpoint-flag__weather");
    assert.ok(chip);
    assert.equal(chip.getAttribute("aria-label"), "Depart weather: <script>alert(1)</script>");
    assert.equal(flag.children[1], chip);
    assert.equal(chip.querySelector(".route-endpoint-flag__weather-temp").textContent, "28°");
    assert.equal(chip.querySelector(".route-endpoint-flag__weather-rain").textContent, "80%");

    // Updating replaces the existing badge rather than stacking duplicates.
    applyEndpointWeatherBadge(flag, {
      iconText: "☀️",
      tempText: "32°",
      rainText: null,
      ariaLabel: "Depart weather: Clear sky",
    });
    const chipsAfterUpdate = flag.children.filter((c) => c.className === "route-endpoint-flag__weather");
    assert.equal(chipsAfterUpdate.length, 1);
    assert.equal(chipsAfterUpdate[0].querySelector(".route-endpoint-flag__weather-temp").textContent, "32°");
    assert.equal(chipsAfterUpdate[0].querySelector(".route-endpoint-flag__weather-rain"), null);

    // Passing null removes the badge cleanly.
    applyEndpointWeatherBadge(flag, null);
    assert.equal(flag.querySelector(".route-endpoint-flag__weather"), null);
  } finally {
    restore();
  }
});

test("createUserMarkerElement and updateUserMarkerElement build medallion pin and toggle gps/pinned/pulse states", () => {
  const restore = installMiniDom();
  try {
    const markerEl = createUserMarkerElement({
      label: "YOU",
      pinned: false,
      pulse: true,
      ariaLabel: "My Location",
    });

    assert.equal(markerEl.getAttribute("data-user-marker-state"), "gps");
    assert.equal(markerEl.getAttribute("aria-label"), "My Location");
    assert.match(markerEl.className, /\buser-location-marker--gps\b/);
    assert.match(markerEl.className, /\buser-location-marker--pulse\b/);
    assert.equal(markerEl.querySelector(".user-location-marker__label").textContent, "YOU");
    assert.equal(markerEl.querySelector(".user-location-marker__icon").textContent, "🚶");
    assert.equal(markerEl.querySelector(".user-location-marker__medallion"), null);
    assert.ok(markerEl.querySelector(".user-location-marker__halo"));

    updateUserMarkerElement(markerEl, {
      label: "PINNED",
      pinned: true,
      pulse: false,
      ariaLabel: "Pinned location",
    });

    assert.equal(markerEl.getAttribute("data-user-marker-state"), "pinned");
    assert.equal(markerEl.getAttribute("aria-label"), "Pinned location");
    assert.match(markerEl.className, /\buser-location-marker--pinned\b/);
    assert.doesNotMatch(markerEl.className, /\buser-location-marker--pulse\b/);
    assert.equal(markerEl.querySelector(".user-location-marker__label").textContent, "PINNED");

    updateUserMarkerElement(markerEl, {
      label: "ANDA",
      pinned: false,
      pulse: true,
      ariaLabel: "Lokasi Saya",
    });

    assert.equal(markerEl.getAttribute("data-user-marker-state"), "gps");
    assert.match(markerEl.className, /\buser-location-marker--gps\b/);
    assert.match(markerEl.className, /\buser-location-marker--pulse\b/);
    assert.equal(markerEl.querySelector(".user-location-marker__label").textContent, "ANDA");
  } finally {
    restore();
  }
});
