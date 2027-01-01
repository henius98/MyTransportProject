let mapsApiPromise = null;
let storedApiKey = null;
let cachedGeocoder = null;

export function getStoredApiKey() {
  return storedApiKey;
}

function ensureGoogleMapsBootstrap(key) {
  if (window.google?.maps?.importLibrary) return;
  ((g) => {
    var h,
      a,
      k,
      p = "The Google Maps JavaScript API",
      c = "google",
      l = "importLibrary",
      q = "__ib__",
      m = document,
      b = window;
    b = b[c] || (b[c] = {});
    var d = b.maps || (b.maps = {}),
      r = new Set(),
      e = new URLSearchParams(),
      u = () =>
        h ||
        (h = new Promise(async (f, n) => {
          await (a = m.createElement("script"));
          e.set("libraries", [...r] + "");
          for (k in g)
            e.set(
              k.replace(/[A-Z]/g, (t) => "_" + t[0].toLowerCase()),
              g[k],
            );
          e.set("callback", c + ".maps." + q);
          a.src = `https://maps.${c}apis.com/maps/api/js?` + e;
          d[q] = f;
          a.onerror = () => (h = n(Error(p + " could not load.")));
          a.nonce = m.querySelector("script[nonce]")?.nonce || "";
          (m.head || m.body || m.documentElement).append(a);
        }));
    d[l]
      ? console.warn(p + " only loads once. Ignoring:", g)
      : (d[l] = (f, ...n) => r.add(f) && u().then(() => d[l](f, ...n)));
  })({
    key,
    v: "weekly",
    loading: "async",
  });
}

export async function loadGoogleMaps(apiKey) {
  if (mapsApiPromise) return mapsApiPromise;
  if (window.google?.maps?.Map) {
    if (!storedApiKey && apiKey) storedApiKey = apiKey;
    return Promise.resolve();
  }

  const key = apiKey || storedApiKey;
  if (!key) throw new Error("Google Maps API key not provided.");
  storedApiKey = key;

  ensureGoogleMapsBootstrap(key);
  mapsApiPromise = google.maps.importLibrary("maps").catch((err) => {
    mapsApiPromise = null;
    if (!window.google?.maps?.Map) {
      storedApiKey = null;
      try {
        delete window.google?.maps?.importLibrary;
        delete window.google?.maps?.__ib__;
      } catch (_) {}
    }
    throw err;
  });

  return mapsApiPromise;
}

export function formatDisplayName(displayName) {
  if (!displayName) return "";
  if (typeof displayName === "string") return displayName;
  if (typeof displayName.text === "string") return displayName.text;
  return String(displayName);
}

async function getGeocoder(apiKey) {
  if (cachedGeocoder) return cachedGeocoder;
  await loadGoogleMaps(apiKey);
  const { Geocoder } = await google.maps.importLibrary("geocoding");
  cachedGeocoder = new Geocoder();
  return cachedGeocoder;
}

async function callGeocoder(geocoder, request) {
  return new Promise((resolve, reject) => {
    try {
      const ret = geocoder.geocode(request, (results, status) => {
        if (status === "OK" && results && results.length > 0) {
          resolve(results);
        } else if (
          status === "ZERO_RESULTS" ||
          (status === "OK" && (!results || results.length === 0))
        ) {
          resolve([]);
        } else {
          reject(new Error("Geocode failed: " + status));
        }
      });
      if (ret && typeof ret.then === "function") {
        ret.then(
          (response) => resolve(response?.results ?? []),
          (err) => {
            const msg = String(err?.message || err);
            if (msg.includes("ZERO_RESULTS")) resolve([]);
            else reject(err);
          },
        );
      }
    } catch (err) {
      reject(err);
    }
  });
}

async function geocodeFirst(apiKey, request) {
  try {
    const geocoder = await getGeocoder(apiKey);
    const results = await callGeocoder(geocoder, request);
    return results && results.length > 0 ? results[0] : null;
  } catch (err) {
    const msg = String(err?.message || err);
    if (msg.includes("ZERO_RESULTS")) return null;
    throw err;
  }
}

export async function geocodePlaceName(name, apiKey) {
  if (!name || typeof name !== "string" || !name.trim()) return null;
  const match = await geocodeFirst(apiKey, {
    address: name.trim(),
    region: "my",
  });
  if (!match) return null;
  const loc = match.geometry?.location;
  const lat = typeof loc?.lat === "function" ? loc.lat() : loc?.lat;
  const lng = typeof loc?.lng === "function" ? loc.lng() : loc?.lng;
  return {
    lat,
    lng,
    formattedAddress: match.formatted_address || "",
  };
}

export async function reverseGeocode(lat, lng, apiKey) {
  const numLat = Number(lat);
  const numLng = Number(lng);
  if (
    !Number.isFinite(numLat) ||
    !Number.isFinite(numLng) ||
    numLat < -90 ||
    numLat > 90 ||
    numLng < -180 ||
    numLng > 180
  ) {
    return null;
  }
  const match = await geocodeFirst(apiKey, {
    location: { lat: numLat, lng: numLng },
  });
  return match?.formatted_address || null;
}
