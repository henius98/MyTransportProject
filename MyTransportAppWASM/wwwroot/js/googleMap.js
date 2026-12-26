import {
  loadGoogleMaps,
  formatDisplayName,
  geocodePlaceName,
  reverseGeocode,
  getStoredApiKey,
} from "./google-maps-core.js";
import {
  toLatLngLiteral,
  normalizeRoutesTravelMode,
  normalizeHexColor,
  toValidDate,
  formatDurationLabel,
  distanceMeters,
  headingDegrees,
  resolveVehicleHeading,
  getIconHeadingTransform,
  isPageHidden,
  isSameVehicleSnapshot,
} from "./google-maps-geo.js";
import {
  getEndpointFlagConfig,
  createEndpointFlagElement,
  createCalloutPillElement,
  createUserMarkerElement,
  updateUserMarkerElement,
} from "./google-maps-dom.js";
import { createMapWeatherController } from "./google-maps-weather.js";
import {
  getBusynessTier,
  indexBusynessPayload,
  normalizeBusynessLabels,
  buildBusynessSegmentRenderables,
  appendStopBusynessBlock,
  buildSegmentInfoContent,
} from "./google-maps-busyness.js";

export {
  loadGoogleMaps,
  formatDisplayName,
  geocodePlaceName,
  reverseGeocode,
  resolveVehicleHeading,
  getIconHeadingTransform,
  isPageHidden,
};

let map, userMarker, infoWindow;
let mapElementId = null;
let lastMapCenter = null;
let lastMapZoom = 13;
let currentInfoWindowAnchor = null;
let selectedVehicleKey = null;
let activeDotNetHelper = null;
let gmAuthFailure = null;
let mapInitSeq = 0;
let mapThemeSeq = 0;
const MAP_ID = "7b39cc20de6bf1d7bcbd1c11"; // Required for AdvancedMarkerElement
const activeMarkers = Object.create(null);
const autocompletes = Object.create(null);
const autocompleteConfigs = Object.create(null);
const autocompleteInitSeq = Object.create(null);
const pendingAutocompleteValues = Object.create(null);
const selectedPlaceLocations = Object.create(null);
const advancedMarkerEventHandlers = new WeakMap();
let displayTimeZone = null;
let pendingUserPosition = null;
const USER_MARKER_Z_INDEX = 1100;
const USER_START_COINCIDENT_METERS = 35;
const DEFAULT_USER_MARKER_LABELS = {
  gps: "YOU",
  pinned: "PINNED",
  title: "My Location",
  pinnedTitle: "Pinned location",
};
let userMarkerContent = null;
let userMarkerState = {
  pinned: false,
  labels: { ...DEFAULT_USER_MARKER_LABELS },
};
let routeEndpointMarkerEntries = [];

function notifyMapAuthError() {
  if (!activeDotNetHelper) return;
  activeDotNetHelper
    .invokeMethodAsync(
      "OnMapAuthError",
      "Google Maps authorization failed: please verify your API key and allowed referers.",
    )
    ?.catch?.(() => {});
}

function hasAuthFailureForKey(apiKey) {
  if (!gmAuthFailure) return false;
  const effectiveKey = apiKey || getStoredApiKey() || null;
  return gmAuthFailure.key === effectiveKey;
}

// Global auth failure handler for Google Maps JS API
window.gm_authFailure = function () {
  gmAuthFailure = { key: getStoredApiKey() || null };
  console.warn("Google Maps authentication failed (gm_authFailure triggered).");
  for (const [elementId, config] of Object.entries(autocompleteConfigs)) {
    if (config) {
      mountFallbackAutocompleteInput(
        elementId,
        config.dotNetHelper,
        config.methodName,
      );
    }
  }
  notifyMapAuthError();
};
const transportMarkerTypes = {
  bus: { icon: "🚌", className: "bus-marker", label: "Bus", sideFacing: true },
  lrt: { icon: "🚈", className: "lrt-marker", label: "LRT", sideFacing: true },
  mrt: { icon: "🚅", className: "mrt-marker", label: "MRT", sideFacing: true },
  ktmb: {
    icon: "🚄",
    className: "ktmb-marker",
    label: "KTMB",
    sideFacing: true,
  },
  rail: {
    icon: "🚄",
    className: "rail-marker",
    label: "Rail",
    sideFacing: true,
  },
};
const unknownTransportMarker = {
  icon: "🚉",
  className: "unknown-marker",
  label: "Vehicle",
  sideFacing: false,
};

// Route rendering state (replaces legacy DirectionsRenderer)
let routePolylines = [];
let routeMarkers = [];
let routeCalloutMarkers = [];
let routeOptionsMap = new Map();
let cachedTransitRoutes = new Map();
let renderedRoutesData = [];
let renderedSingleRoute = null;
let activeRouteDotNetRef = null;
let currentColorScheme = "DARK";
let currentActiveRouteId = -1;
let isRouteSelectionAnimated = false;
let staticRouteLayer = null;
let staticRoutePolylines = [];
let staticRouteEndpointMarkers = [];
let staticRouteSeq = 0;
let hasStaticRouteOverlay = false;
let activeStaticStopFeature = null;
let activeStaticSegmentGroup = null;
let activeStaticSegmentPosition = null;
let activeStaticRouteState = null;
let transitLayer = null;
let cachedImageMapTypeCtor = null;
const mapWeather = createMapWeatherController({
  getMap: () => map,
  getDotNetHelper: () => activeDotNetHelper,
  getImageMapTypeCtor: () => cachedImageMapTypeCtor,
  getEndpointEntries: () => routeEndpointMarkerEntries,
});
let routeArrowAnimationTimer = null;
let routeArrowAnimationFrameId = null;
let routeArrowLastFrameAt = 0;
let routeArrowOffsetPx = 0;
let routeArrowBreathPhase = 0;
let reducedMotionQuery = null;
let cachedReducedMotion = null;
let visibilityListenerAttached = false;
const animatedDirectionPolylines = new Map();

const DIRECTION_ARROW_PATH = "M -2.5,1.8 L 0,-2.2 L 2.5,1.8 L 0,0.4 Z";
const DIRECTION_BASE_OFFSET_PX = 24;
const DIRECTION_BASE_REPEAT_PX = 48;
const DIRECTION_ANIMATION_INTERVAL_MS = 45;
const DIRECTION_OFFSET_STEP_PX = 1.5;
const DIRECTION_BREATH_STEP_RAD = 0.1;
const ACTIVE_ROUTE_MIN_STROKE_WEIGHT = 8;
const ACTIVE_ROUTE_CASING_EXTRA_WEIGHT = 6;
const INACTIVE_ROUTE_STROKE_WEIGHT = 4;
const INACTIVE_ROUTE_STROKE_OPACITY = 0.65;
const INACTIVE_WALK_ICON_OPACITY = 0.5;

function isReducedMotionPreferred() {
  if (cachedReducedMotion !== null) return cachedReducedMotion;
  try {
    const query = globalThis.window?.matchMedia?.(
      "(prefers-reduced-motion: reduce)",
    );
    if (!query) return false;
    cachedReducedMotion = Boolean(query.matches);
    if (!reducedMotionQuery && typeof query.addEventListener === "function") {
      reducedMotionQuery = query;
      query.addEventListener("change", (event) => {
        cachedReducedMotion = Boolean(event.matches);
        syncRouteArrowAnimationTimer();
      });
    }
    return cachedReducedMotion;
  } catch (_) {
    return false;
  }
}

function ensureVisibilityListener() {
  if (visibilityListenerAttached) return;
  if (typeof globalThis.document?.addEventListener === "function") {
    visibilityListenerAttached = true;
    globalThis.document.addEventListener(
      "visibilitychange",
      syncRouteArrowAnimationTimer,
    );
  }
}

function buildRouteDirectionIconSequences(isActive = true, isAnimated = true) {
  if (!isActive || !isAnimated || isReducedMotionPreferred()) {
    return [
      {
        icon: {
          path: DIRECTION_ARROW_PATH,
          fillColor: "#ffffff",
          fillOpacity: isActive ? 1 : 0.85,
          strokeColor: "#0f172a",
          strokeOpacity: isActive ? 0.75 : 0.55,
          strokeWeight: isActive ? 1.2 : 0.9,
          scale: isActive ? 2.2 : 1.5,
        },
        offset: `${DIRECTION_BASE_OFFSET_PX}px`,
        repeat: `${DIRECTION_BASE_REPEAT_PX}px`,
      },
    ];
  }

  const breath = 0.5 + 0.5 * Math.sin(routeArrowBreathPhase);
  return [
    {
      icon: {
        path: DIRECTION_ARROW_PATH,
        fillColor: "#ffffff",
        fillOpacity: Number((0.8 + breath * 0.2).toFixed(3)),
        strokeColor: "#0f172a",
        strokeOpacity: Number((0.6 + breath * 0.25).toFixed(3)),
        strokeWeight: 1.2,
        scale: Number((1.95 + breath * 0.4).toFixed(3)),
      },
      offset: `${routeArrowOffsetPx.toFixed(1)}px`,
      repeat: `${DIRECTION_BASE_REPEAT_PX}px`,
    },
  ];
}

function applyPolylineIcons(polyline, icons, sharedOptions) {
  if (typeof polyline.set === "function") {
    polyline.set("icons", icons);
  } else {
    polyline.setOptions(sharedOptions || { icons });
  }
}

function advanceRouteArrowFrame(stepScale = 1) {
  if (
    animatedDirectionPolylines.size === 0 ||
    globalThis.document?.hidden ||
    isReducedMotionPreferred()
  ) {
    syncRouteArrowAnimationTimer();
    return;
  }

  routeArrowOffsetPx =
    (routeArrowOffsetPx + DIRECTION_OFFSET_STEP_PX * stepScale) %
    DIRECTION_BASE_REPEAT_PX;
  routeArrowBreathPhase =
    (routeArrowBreathPhase + DIRECTION_BREATH_STEP_RAD * stepScale) %
    (2 * Math.PI);

  // Compute the chevron icon sequence once per frame and share across all active polylines.
  const waveSequences = buildRouteDirectionIconSequences(true);
  const sharedWaveOptions = { icons: waveSequences };
  animatedDirectionPolylines.forEach((baseIcons, polyline) => {
    if (baseIcons.length > 0) {
      applyPolylineIcons(polyline, [...baseIcons, ...waveSequences], null);
    } else {
      applyPolylineIcons(polyline, waveSequences, sharedWaveOptions);
    }
  });
}

function onRouteArrowAnimationFrame(timestamp) {
  routeArrowAnimationFrameId = null;
  if (
    animatedDirectionPolylines.size === 0 ||
    globalThis.document?.hidden ||
    isReducedMotionPreferred()
  ) {
    syncRouteArrowAnimationTimer();
    return;
  }

  if (routeArrowLastFrameAt === 0) {
    routeArrowLastFrameAt = timestamp;
  } else {
    const elapsed = timestamp - routeArrowLastFrameAt;
    if (elapsed >= DIRECTION_ANIMATION_INTERVAL_MS) {
      routeArrowLastFrameAt = timestamp;
      const stepScale =
        Math.min(elapsed, 200) / DIRECTION_ANIMATION_INTERVAL_MS;
      advanceRouteArrowFrame(stepScale);
    }
  }

  if (
    animatedDirectionPolylines.size > 0 &&
    !globalThis.document?.hidden &&
    !isReducedMotionPreferred()
  ) {
    routeArrowAnimationFrameId = globalThis.requestAnimationFrame(
      onRouteArrowAnimationFrame,
    );
  }
}

function syncRouteArrowAnimationTimer() {
  ensureVisibilityListener();
  const shouldRun =
    animatedDirectionPolylines.size > 0 &&
    !globalThis.document?.hidden &&
    !isReducedMotionPreferred();

  const canUseRaf = typeof globalThis.requestAnimationFrame === "function";
  if (shouldRun) {
    if (canUseRaf) {
      if (routeArrowAnimationFrameId === null) {
        routeArrowLastFrameAt = 0;
        routeArrowAnimationFrameId = globalThis.requestAnimationFrame(
          onRouteArrowAnimationFrame,
        );
      }
    } else if (!routeArrowAnimationTimer && typeof setInterval === "function") {
      routeArrowAnimationTimer = setInterval(
        () => advanceRouteArrowFrame(1),
        DIRECTION_ANIMATION_INTERVAL_MS,
      );
      routeArrowAnimationTimer?.unref?.();
    }
  } else {
    if (
      routeArrowAnimationFrameId !== null &&
      typeof globalThis.cancelAnimationFrame === "function"
    ) {
      globalThis.cancelAnimationFrame(routeArrowAnimationFrameId);
    }
    routeArrowAnimationFrameId = null;
    routeArrowLastFrameAt = 0;
    if (routeArrowAnimationTimer && typeof clearInterval === "function") {
      clearInterval(routeArrowAnimationTimer);
    }
    routeArrowAnimationTimer = null;
  }

  if (animatedDirectionPolylines.size === 0) {
    routeArrowOffsetPx = 0;
    routeArrowBreathPhase = 0;
  }
}

function extractPolylinePath(polyline) {
  if (typeof polyline?.getPath !== "function") return null;
  const raw = polyline.getPath();
  const path = raw && typeof raw.getArray === "function" ? raw.getArray() : raw;
  if (!path) return null;
  if (Array.isArray(path)) return path.length >= 2 ? path : null;
  return path;
}

function buildActiveRouteCasingOptions(coreStrokeWeight) {
  const isDark = currentColorScheme !== "LIGHT";
  const effectiveWeight = Math.max(
    coreStrokeWeight || ACTIVE_ROUTE_MIN_STROKE_WEIGHT,
    ACTIVE_ROUTE_MIN_STROKE_WEIGHT,
  );
  return {
    strokeColor: isDark ? "#FAF7F2" : "#1E1E1C",
    strokeOpacity: isDark ? 0.92 : 0.88,
    strokeWeight: effectiveWeight + ACTIVE_ROUTE_CASING_EXTRA_WEIGHT,
    clickable: false,
    zIndex: 95,
  };
}

function createActiveRouteCasingPolyline(
  Polyline,
  path,
  isActive,
  coreStrokeWeight,
) {
  if (!path) return null;
  return new Polyline({
    path,
    map: isActive ? map : null,
    ...buildActiveRouteCasingOptions(coreStrokeWeight),
  });
}

function createDirectionArrowPolyline(
  Polyline,
  path,
  isActive,
  zIndex,
  isAnimated = true,
) {
  const shouldAnimate = isActive && isAnimated;
  const arrowPolyline = new Polyline({
    path,
    map,
    strokeOpacity: 0,
    strokeWeight: 6,
    clickable: false,
    zIndex,
    icons: buildRouteDirectionIconSequences(isActive, shouldAnimate),
  });
  if (shouldAnimate) {
    animatedDirectionPolylines.set(arrowPolyline, []);
  }
  return arrowPolyline;
}

function createRouteArrowOverlay(Polyline, path, isActive, isAnimated) {
  const activeArrowOpts = {
    zIndex: 120,
    icons: buildRouteDirectionIconSequences(true, isAnimated),
  };
  const inactiveArrowOpts = {
    zIndex: 15,
    icons: buildRouteDirectionIconSequences(false, false),
  };
  const arrowPolyline = createDirectionArrowPolyline(
    Polyline,
    path,
    isActive,
    isActive ? 120 : 15,
    isAnimated,
  );
  return { arrowPolyline, activeArrowOpts, inactiveArrowOpts };
}

function attachRouteDirectionArrows(
  Polyline,
  polyline,
  isActive,
  baseIcons,
  activeOpts = null,
  inactiveOpts = null,
  isAnimated = true,
) {
  const shouldAnimate = isActive && isAnimated;
  const segmentPath = extractPolylinePath(polyline);
  if (segmentPath) {
    const arrowInfo = createRouteArrowOverlay(
      Polyline,
      segmentPath,
      isActive,
      isAnimated,
    );
    routePolylines.push(arrowInfo.arrowPolyline);
    return arrowInfo;
  }

  if (activeOpts) {
    activeOpts.icons = [
      ...baseIcons,
      ...buildRouteDirectionIconSequences(true, isAnimated),
    ];
  }
  if (inactiveOpts) {
    inactiveOpts.icons = [
      ...(Array.isArray(inactiveOpts.icons) ? inactiveOpts.icons : []),
      ...buildRouteDirectionIconSequences(false, false),
    ];
  }
  if (activeOpts || inactiveOpts) {
    polyline.setOptions(isActive ? activeOpts : inactiveOpts);
  } else {
    polyline.setOptions({
      icons: [
        ...baseIcons,
        ...buildRouteDirectionIconSequences(isActive, shouldAnimate),
      ],
    });
  }
  if (shouldAnimate) {
    animatedDirectionPolylines.set(polyline, baseIcons);
  }
  return {
    arrowPolyline: null,
    activeArrowOpts: null,
    inactiveArrowOpts: null,
  };
}

function extractGeoJsonLinePaths(geometry) {
  if (!geometry || !Array.isArray(geometry.coordinates)) return [];
  const toPath = (coords) =>
    Array.isArray(coords)
      ? coords
          .map((c) =>
            Array.isArray(c) && c.length >= 2
              ? toLatLngLiteral({ lat: c[1], lng: c[0] })
              : null,
          )
          .filter(Boolean)
      : [];
  if (geometry.type === "LineString") {
    const path = toPath(geometry.coordinates);
    return path.length > 0 ? [path] : [];
  }
  if (geometry.type === "MultiLineString") {
    return geometry.coordinates.map(toPath).filter((path) => path.length > 0);
  }
  return [];
}

function clearStaticRoutePolylinesAndSegmentPopup() {
  if (activeStaticSegmentGroup) {
    if (currentInfoWindowAnchor === activeStaticSegmentGroup) {
      try {
        infoWindow?.close();
      } catch (_) {}
      currentInfoWindowAnchor = null;
    }
    activeStaticSegmentGroup = null;
    activeStaticSegmentPosition = null;
  }
  staticRoutePolylines.forEach((p) => {
    animatedDirectionPolylines.delete(p);
    try {
      window.google?.maps?.event?.clearInstanceListeners?.(p);
    } catch (_) {}
    p.setMap(null);
  });
  staticRoutePolylines = [];
}

export function clearStaticRoute(preserveVehicleSelection = false) {
  staticRouteSeq++;
  hasStaticRouteOverlay = false;
  activeStaticRouteState = null;
  if (activeStaticStopFeature) {
    if (currentInfoWindowAnchor === activeStaticStopFeature) {
      try {
        infoWindow?.close();
      } catch (_) {}
      currentInfoWindowAnchor = null;
    }
    activeStaticStopFeature = null;
  }
  clearStaticRoutePolylinesAndSegmentPopup();
  staticRouteEndpointMarkers.forEach(removeAdvancedMarker);
  staticRouteEndpointMarkers = [];
  syncRouteArrowAnimationTimer();
  if (staticRouteLayer) {
    const features = [];
    staticRouteLayer.forEach((feature) => features.push(feature));
    features.forEach((feature) => staticRouteLayer.remove(feature));
  }
  if (!preserveVehicleSelection) {
    clearSelectedVehicle();
  }
}

function getStaticStopPosition(feature, fallbackLatLng) {
  const geometry = feature?.getGeometry?.();
  const point = typeof geometry?.get === "function" ? geometry.get() : null;
  let position = toLatLngLiteral(point) || toLatLngLiteral(fallbackLatLng);
  if (!position && typeof geometry?.forEachLatLng === "function") {
    geometry.forEachLatLng((latLng) => {
      if (!position) position = toLatLngLiteral(latLng);
    });
  }
  return position;
}

function toggleStaticStopInfoWindow(feature, fallbackLatLng) {
  if (!feature) return;
  if (currentInfoWindowAnchor === feature) {
    infoWindow?.close();
    currentInfoWindowAnchor = null;
    activeStaticStopFeature = null;
    return;
  }

  const position = getStaticStopPosition(feature, fallbackLatLng);
  if (infoWindow && position) {
    if (
      currentInfoWindowAnchor &&
      currentInfoWindowAnchor !== activeStaticStopFeature
    ) {
      infoWindow.close();
    }
    activeStaticSegmentGroup = null;
    activeStaticSegmentPosition = null;
    infoWindow.setContent(buildStopInfoContent(feature));
    infoWindow.setPosition?.(position);
    infoWindow.open({ map });
    currentInfoWindowAnchor = feature;
    activeStaticStopFeature = feature;
  }
}

function toggleStaticSegmentInfoWindow(segmentGroup, clickLatLng) {
  if (!segmentGroup) return;
  if (currentInfoWindowAnchor === segmentGroup) {
    infoWindow?.close();
    currentInfoWindowAnchor = null;
    activeStaticSegmentGroup = null;
    activeStaticSegmentPosition = null;
    return;
  }

  const fallbackPos =
    Array.isArray(segmentGroup.path) && segmentGroup.path.length > 0
      ? segmentGroup.path[Math.floor(segmentGroup.path.length / 2)]
      : null;
  const position = toLatLngLiteral(clickLatLng) || fallbackPos;
  if (infoWindow && position) {
    if (
      currentInfoWindowAnchor &&
      currentInfoWindowAnchor !== activeStaticSegmentGroup
    ) {
      infoWindow.close();
    }
    activeStaticStopFeature = null;
    const busynessIndex = activeStaticRouteState?.busynessIndex;
    infoWindow.setContent(
      buildSegmentInfoContent(segmentGroup, busynessIndex, busynessIndex?.labels),
    );
    infoWindow.setPosition?.(position);
    infoWindow.open({ map });
    currentInfoWindowAnchor = segmentGroup;
    activeStaticSegmentGroup = segmentGroup;
    activeStaticSegmentPosition = position;
  }
}

const STATIC_STOP_SNAP_METERS = 150;
const STATIC_STOP_TAIL_SNAP_METERS = 5000;
const STATIC_STOP_TAIL_SNAP_RATIO = 0.15;
const STATIC_ENDPOINT_MERGE_METERS = 100;
const ROUTE_ENDPOINT_MERGE_METERS = 20;

function computePathSpanMeters(path) {
  if (!Array.isArray(path) || path.length < 2) return 0;
  const anchor = path[0];
  let maxDist = 0;
  for (let i = 1; i < path.length; i++) {
    const dist = distanceMeters(anchor, path[i]);
    if (dist > maxDist) maxDist = dist;
  }
  return maxDist;
}

function extractMultiLineTerminals(paths) {
  const vertices = new Map();
  const record = (pos) => {
    const key = `${pos.lat.toFixed(5)},${pos.lng.toFixed(5)}`;
    let entry = vertices.get(key);
    if (!entry) {
      entry = { position: pos, degree: 0 };
      vertices.set(key, entry);
    }
    entry.degree++;
  };

  for (const path of paths) {
    if (path.length < 2) continue;
    record(path[0]);
    record(path[path.length - 1]);
  }

  const allVertices = [...vertices.values()];
  if (allVertices.length === 0) return [];

  let terminals = allVertices.filter((v) => v.degree === 1);
  let routeSpanMeters = 0;
  if (terminals.length > 0) {
    const anchor = terminals[0];
    let farthest = null;
    for (const v of allVertices) {
      if (v === anchor) continue;
      const dist = distanceMeters(anchor.position, v.position);
      if (dist > routeSpanMeters) {
        routeSpanMeters = dist;
        farthest = v;
      }
    }
    // Express or skip-stop chords can raise one terminus above degree 1; recover it by max distance.
    if (
      terminals.length === 1 &&
      farthest &&
      routeSpanMeters > STATIC_ENDPOINT_MERGE_METERS
    ) {
      terminals.push(farthest);
    }
  } else {
    let bestPair = null;
    for (let i = 0; i < allVertices.length; i++) {
      for (let j = i + 1; j < allVertices.length; j++) {
        const dist = distanceMeters(
          allVertices[i].position,
          allVertices[j].position,
        );
        if (dist > routeSpanMeters) {
          routeSpanMeters = dist;
          bestPair = [allVertices[i], allVertices[j]];
        }
      }
    }
    terminals =
      bestPair && routeSpanMeters > STATIC_ENDPOINT_MERGE_METERS
        ? bestPair
        : [allVertices[0]];
  }

  // MultiLineString station-to-station graphs represent undirected bidirectional lines.
  return terminals.map((v) => ({
    position: v.position,
    routeSpanMeters,
    isStart: true,
    isEnd: true,
  }));
}

function findNearestStop(position, stopEntries, maxDistMeters) {
  let bestStop = null;
  let bestDist = maxDistMeters;
  for (const stop of stopEntries) {
    const dist = distanceMeters(position, stop.position);
    if (dist <= bestDist) {
      bestDist = dist;
      bestStop = stop;
    }
  }
  return bestStop ? { stop: bestStop, dist: bestDist } : null;
}

function resolveStaticRouteEndpoints(
  routeFeatureInfos,
  stopEntries,
  distinctRouteIdCount,
) {
  // Skip endpoint flags on multi-route overviews ("All routes") to avoid map clutter.
  if (distinctRouteIdCount > 1) return [];

  const candidates = [];
  for (const info of routeFeatureInfos) {
    if (info.geometryType === "MultiLineString") {
      candidates.push(...extractMultiLineTerminals(info.paths));
    } else {
      for (const path of info.paths) {
        if (path.length < 2) continue;
        const routeSpanMeters = computePathSpanMeters(path);
        candidates.push(
          {
            position: path[0],
            routeSpanMeters,
            isStart: true,
            isEnd: false,
          },
          {
            position: path[path.length - 1],
            routeSpanMeters,
            isStart: false,
            isEnd: true,
          },
        );
      }
    }
  }

  if (candidates.length === 0) return [];

  if (stopEntries.length > 0) {
    for (const candidate of candidates) {
      // Allow wider snapping up to 15% of route span (capped at 5 km) for rail depot tail tracks.
      const maxSnap =
        stopEntries.length >= 2
          ? Math.max(
              STATIC_STOP_SNAP_METERS,
              Math.min(
                STATIC_STOP_TAIL_SNAP_METERS,
                (candidate.routeSpanMeters || 0) * STATIC_STOP_TAIL_SNAP_RATIO,
              ),
            )
          : STATIC_STOP_SNAP_METERS;
      const match = findNearestStop(candidate.position, stopEntries, maxSnap);
      if (!match) continue;
      candidate.stop = match.stop;
      candidate.position = match.stop.position;
    }
  }

  const merged = [];
  for (const candidate of candidates) {
    const existing = merged.find(
      (entry) =>
        (entry.stop && candidate.stop && entry.stop === candidate.stop) ||
        distanceMeters(entry.position, candidate.position) <=
          STATIC_ENDPOINT_MERGE_METERS,
    );
    if (existing) {
      existing.isStart = existing.isStart || candidate.isStart;
      existing.isEnd = existing.isEnd || candidate.isEnd;
      if (!existing.stop && candidate.stop) {
        existing.stop = candidate.stop;
        existing.position = candidate.position;
      }
    } else {
      merged.push({
        position: candidate.position,
        isStart: candidate.isStart,
        isEnd: candidate.isEnd,
        stop: candidate.stop || null,
      });
    }
  }

  return merged.map((entry) => ({
    position: entry.position,
    kind: entry.isStart && entry.isEnd ? "both" : entry.isStart ? "start" : "end",
    stop: entry.stop,
  }));
}

function buildStaticLayerStyle(feature) {
  if (feature.getProperty("kind") === "stop") {
    const busynessIndex = activeStaticRouteState?.busynessIndex;
    const stopId = formatStopPropertyValue(feature.getProperty("stop_id"));
    const station =
      busynessIndex?.enabled && stopId
        ? busynessIndex.stationsByStopId.get(stopId.toUpperCase())
        : null;
    const tier = station ? getBusynessTier(station.busy_level) : null;
    return {
      clickable: true,
      cursor: "pointer",
      title:
        feature.getProperty("stop_name") ||
        feature.getProperty("stop_id") ||
        "",
      icon: {
        path: google.maps.SymbolPath.CIRCLE,
        scale: tier ? tier.radius : 6,
        fillColor: tier ? tier.color : "#ffffff",
        fillOpacity: 1,
        strokeColor: tier ? tier.strokeColor : "#1769aa",
        strokeWeight: 2,
      },
      zIndex: tier ? 12 : 10,
    };
  }
  const color = feature.getProperty("route_color");
  return {
    strokeColor: normalizeHexColor(color, "#1769aa"),
    strokeWeight: 4,
    zIndex: 1,
  };
}

function renderStaticRoutePolylines(Polyline, routeFeatureInfos, busynessIndex, bounds = null) {
  clearStaticRoutePolylinesAndSegmentPopup();

  const useBusynessSegments = Boolean(
    busynessIndex?.enabled &&
      Array.isArray(busynessIndex.segments) &&
      busynessIndex.segments.length > 0,
  );

  const coveredRouteIds = new Set();
  if (useBusynessSegments) {
    const renderables = buildBusynessSegmentRenderables(
      routeFeatureInfos,
      busynessIndex.segments,
      busynessIndex.directionId,
    );
    for (const renderable of renderables) {
      const normalizedRouteId = String(renderable.routeId || "").trim().toUpperCase();
      if (normalizedRouteId) {
        coveredRouteIds.add(normalizedRouteId);
      }
      const tier = getBusynessTier(renderable.busyLevel);
      if (bounds) {
        renderable.path.forEach((latLng) => bounds.extend(latLng));
      }
      const polyline = new Polyline({
        path: renderable.path,
        map,
        strokeColor: tier.color,
        strokeWeight: 7,
        strokeOpacity: 0.95,
        clickable: true,
        zIndex: 2,
      });
      if (typeof polyline.addListener === "function") {
        polyline.addListener("click", (event) => {
          toggleStaticSegmentInfoWindow(renderable, event?.latLng);
        });
      }
      staticRoutePolylines.push(polyline);

      if (renderable.isDirectional) {
        const arrowPolyline = createDirectionArrowPolyline(
          Polyline,
          renderable.path,
          true,
          5,
        );
        staticRoutePolylines.push(arrowPolyline);
      }
    }
  }

  for (const info of routeFeatureInfos) {
    const normalizedRouteId = String(info?.routeId || "").trim().toUpperCase();
    if (normalizedRouteId && coveredRouteIds.has(normalizedRouteId)) {
      continue;
    }
    for (const path of info.paths) {
      if (bounds) {
        path.forEach((latLng) => bounds.extend(latLng));
      }
      if (path.length >= 2) {
        const polyline = new Polyline({
          path,
          map,
          strokeColor: info.strokeColor,
          strokeWeight: 6,
          strokeOpacity: 1,
          zIndex: 1,
        });
        const arrowPolyline = createDirectionArrowPolyline(
          Polyline,
          path,
          true,
          5,
        );
        staticRoutePolylines.push(polyline, arrowPolyline);
      }
    }
  }

  syncRouteArrowAnimationTimer();
}

export function setStaticBusynessView(viewOptions) {
  if (!map || !activeStaticRouteState?.busynessIndex || !activeStaticRouteState?.Polyline) {
    return;
  }

  const index = activeStaticRouteState.busynessIndex;
  if (typeof viewOptions?.enabled === "boolean") {
    index.enabled = viewOptions.enabled;
  }
  if (viewOptions && Object.hasOwn(viewOptions, "directionId")) {
    index.directionId =
      viewOptions.directionId === 0 || viewOptions.directionId === 1
        ? viewOptions.directionId
        : null;
  }
  if (viewOptions?.labels) {
    index.labels = normalizeBusynessLabels(viewOptions.labels);
  }

  renderStaticRoutePolylines(
    activeStaticRouteState.Polyline,
    activeStaticRouteState.routeFeatureInfos,
    index,
    null,
  );
  staticRouteLayer?.setStyle?.(buildStaticLayerStyle);

  if (infoWindow && activeStaticStopFeature && currentInfoWindowAnchor === activeStaticStopFeature) {
    infoWindow.setContent(buildStopInfoContent(activeStaticStopFeature));
  }
}

export async function showStaticRoute(geoJson, busynessOverlay = null) {
  if (!map) return;
  const seq = ++staticRouteSeq;
  const collection = JSON.parse(geoJson);
  const [{ Polyline }, { LatLngBounds }, markerLib] = await Promise.all([
    google.maps.importLibrary("maps"),
    google.maps.importLibrary("core"),
    google.maps.importLibrary("marker").catch(() => ({})),
  ]);
  const AdvancedMarkerElement = markerLib?.AdvancedMarkerElement;
  if (!map || seq !== staticRouteSeq) return;

  if (!staticRouteLayer && google.maps?.Data) {
    staticRouteLayer = new google.maps.Data({ map });
    staticRouteLayer.setStyle(buildStaticLayerStyle);
    staticRouteLayer.addListener("click", (event) => {
      const feature = event?.feature;
      if (feature?.getProperty("kind") !== "stop") return;
      toggleStaticStopInfoWindow(feature, event?.latLng);
    });
  }

  clearStaticRoute(true);

  const busynessIndex = indexBusynessPayload(busynessOverlay);
  const rawFeatures = Array.isArray(collection?.features)
    ? collection.features
    : collection?.type === "Feature"
      ? [collection]
      : [];
  const remainingFeatures = [];
  const routeFeatureInfos = [];
  const distinctRouteIds = new Set();
  const bounds = new LatLngBounds();

  for (const feature of rawFeatures) {
    const rawRouteId = feature?.properties?.route_id;
    const normalizedRouteId =
      typeof rawRouteId === "string" && rawRouteId.trim()
        ? rawRouteId.trim()
        : typeof rawRouteId === "number"
          ? String(rawRouteId)
          : "";
    if (normalizedRouteId) {
      distinctRouteIds.add(normalizedRouteId);
    }

    const isStop = feature?.properties?.kind === "stop";
    const linePaths = isStop ? [] : extractGeoJsonLinePaths(feature?.geometry);
    if (linePaths.length > 0) {
      const strokeColor = normalizeHexColor(
        feature.properties?.route_color,
        "#1769aa",
      );
      routeFeatureInfos.push({
        routeId: normalizedRouteId,
        shapeId:
          typeof feature?.properties?.shape_id === "string"
            ? feature.properties.shape_id.trim()
            : "",
        strokeColor,
        geometryType: feature?.geometry?.type || "LineString",
        paths: linePaths,
      });
      for (const path of linePaths) {
        path.forEach((latLng) => bounds.extend(latLng));
      }
    } else {
      remainingFeatures.push(feature);
    }
  }

  activeStaticRouteState = {
    Polyline,
    routeFeatureInfos,
    busynessIndex,
  };

  renderStaticRoutePolylines(Polyline, routeFeatureInfos, busynessIndex, bounds);
  staticRouteLayer?.setStyle?.(buildStaticLayerStyle);

  const stopEntries = [];
  if (remainingFeatures.length > 0 && staticRouteLayer) {
    const features = staticRouteLayer.addGeoJson({
      type: "FeatureCollection",
      features: remainingFeatures,
    });
    for (const feature of features) {
      feature
        .getGeometry()
        ?.forEachLatLng((position) => bounds.extend(position));
      if (feature.getProperty?.("kind") === "stop") {
        const position = getStaticStopPosition(feature, null);
        if (position) {
          stopEntries.push({
            feature,
            position,
            stopName:
              formatStopPropertyValue(feature.getProperty("stop_name")) ||
              formatStopPropertyValue(feature.getProperty("stop_id")),
          });
        }
      }
    }
  }

  const endpoints = resolveStaticRouteEndpoints(
    routeFeatureInfos,
    stopEntries,
    distinctRouteIds.size,
  );
  for (const endpoint of endpoints) {
    const cfg = getEndpointFlagConfig(endpoint.kind);
    const stopName = endpoint.stop?.stopName || "";
    const title = stopName ? `${cfg.titlePrefix}: ${stopName}` : cfg.titlePrefix;
    const clickable = Boolean(endpoint.stop?.feature);
    const marker = createEndpointFlagMarker(AdvancedMarkerElement, {
      position: endpoint.position,
      kind: endpoint.kind,
      title,
      clickable,
      onClick: clickable
        ? () => toggleStaticStopInfoWindow(endpoint.stop.feature, endpoint.position)
        : null,
    });
    if (marker) {
      staticRouteEndpointMarkers.push(marker);
    }
  }

  hasStaticRouteOverlay =
    staticRoutePolylines.length > 0 || remainingFeatures.length > 0;

  if (!bounds.isEmpty()) map.fitBounds(bounds);
}

function addAdvancedMarkerEventListener(marker, eventName, handler) {
  marker.addEventListener(eventName, handler);

  const handlers = advancedMarkerEventHandlers.get(marker) || [];
  handlers.push({ eventName, handler });
  advancedMarkerEventHandlers.set(marker, handlers);
}

function removeAdvancedMarker(marker) {
  if (!marker) return;
  const handlers = advancedMarkerEventHandlers.get(marker) || [];
  for (const { eventName, handler } of handlers) {
    try {
      marker.removeEventListener(eventName, handler);
    } catch (_) {}
  }
  advancedMarkerEventHandlers.delete(marker);
  if (currentInfoWindowAnchor === marker) {
    try {
      infoWindow?.close();
    } catch (_) {}
    currentInfoWindowAnchor = null;
  }
  try {
    if (window.google?.maps?.event?.clearInstanceListeners) {
      google.maps.event.clearInstanceListeners(marker);
    }
  } catch (_) {}
  try {
    if (typeof marker.setMap === "function") marker.setMap(null);
    marker.map = null;
  } catch (_) {}
}

function buildMapOptions(center, zoom, colorScheme, extra = {}) {
  const options = {
    center,
    zoom,
    mapId: MAP_ID,
    colorScheme,
    mapTypeControl: false,
    streetViewControl: false,
    fullscreenControl: false,
  };
  if (Number.isFinite(extra.heading)) options.heading = extra.heading;
  if (Number.isFinite(extra.tilt)) options.tilt = extra.tilt;
  if (extra.mapTypeId) options.mapTypeId = extra.mapTypeId;
  return options;
}

function bindMapClickListener(targetMap) {
  // Close infoWindow when clicking anywhere else on the map; keep vehicle emphasis while a static route is shown.
  targetMap.addListener("click", () => {
    infoWindow?.close();
    currentInfoWindowAnchor = null;
    activeStaticStopFeature = null;
    activeStaticSegmentGroup = null;
    activeStaticSegmentPosition = null;
    if (!hasStaticRouteOverlay) {
      clearSelectedVehicle();
    }
  });
}

export function setViewportWeatherReporting(enabled) {
  mapWeather.setViewportWeatherReporting(enabled);
}

export function setWeatherTileOverlay(tileUrlTemplate, opacity) {
  mapWeather.setWeatherTileOverlay(tileUrlTemplate, opacity);
}

function setMarkerMap(marker, targetMap) {
  if (!marker) return;
  try {
    if (typeof marker.setMap === "function") {
      marker.setMap(targetMap);
    } else {
      marker.map = targetMap;
    }
  } catch (_) {}
}

function normalizeUserMarkerLabels(labels) {
  if (!labels || typeof labels !== "object") {
    return { ...DEFAULT_USER_MARKER_LABELS };
  }
  const pick = (value, fallback) =>
    typeof value === "string" && value.trim() ? value.trim() : fallback;
  return {
    gps: pick(labels.gps, DEFAULT_USER_MARKER_LABELS.gps),
    pinned: pick(labels.pinned, DEFAULT_USER_MARKER_LABELS.pinned),
    title: pick(labels.title, DEFAULT_USER_MARKER_LABELS.title),
    pinnedTitle: pick(labels.pinnedTitle, DEFAULT_USER_MARKER_LABELS.pinnedTitle),
  };
}

function getMarkerPositionLiteral(marker) {
  if (!marker) return null;
  const raw =
    typeof marker.getPosition === "function"
      ? marker.getPosition()
      : marker.position;
  return toLatLngLiteral(raw);
}

function toggleElementClass(element, className, active) {
  if (!element || !className) return;
  if (element.classList && typeof element.classList.toggle === "function") {
    element.classList.toggle(className, Boolean(active));
    return;
  }
  const tokens = String(element.className || "")
    .split(/\s+/)
    .filter(Boolean);
  const exists = tokens.includes(className);
  if (active && !exists) {
    tokens.push(className);
    element.className = tokens.join(" ");
  } else if (!active && exists) {
    element.className = tokens.filter((t) => t !== className).join(" ");
  }
}

function applyUserMarkerVisualState({
  pinned = userMarkerState.pinned,
  pulse = false,
} = {}) {
  userMarkerState.pinned = Boolean(pinned);
  const label = userMarkerState.pinned
    ? userMarkerState.labels.pinned
    : userMarkerState.labels.gps;
  const title = userMarkerState.pinned
    ? userMarkerState.labels.pinnedTitle
    : userMarkerState.labels.title;

  if (userMarkerContent) {
    updateUserMarkerElement(userMarkerContent, {
      label,
      pinned: userMarkerState.pinned,
      pulse,
      ariaLabel: title,
    });
  }

  if (userMarker) {
    if (typeof userMarker.setTitle === "function") {
      userMarker.setTitle(title);
    } else {
      userMarker.title = title;
    }
    if (typeof userMarker.setLabel === "function") {
      userMarker.setLabel(label);
    }
  }
}

function syncRouteEndpointUserOverlap() {
  const userPos = getMarkerPositionLiteral(userMarker);
  for (const entry of routeEndpointMarkerEntries) {
    if (entry.kind !== "start" && entry.kind !== "both") continue;
    const flagPos = getMarkerPositionLiteral(entry.marker);
    const isCoincident = Boolean(
      userPos &&
        flagPos &&
        distanceMeters(userPos, flagPos) <= USER_START_COINCIDENT_METERS,
    );
    toggleElementClass(
      entry.marker?.content,
      "route-endpoint-flag--above-user",
      isCoincident,
    );
  }
}

export function setUserMarkerLabels(labels) {
  userMarkerState.labels = normalizeUserMarkerLabels(labels);
  applyUserMarkerVisualState({ pinned: userMarkerState.pinned, pulse: false });
}

export async function initGoogleMaps(
  elementId,
  lat,
  lng,
  zoom = 13,
  apiKey,
  dotNetHelper,
  theme = "DARK",
  timeZone,
  userMarkerLabels = null,
) {
  if (map) {
    cleanupMap();
  }
  const currentMapInitSeq = ++mapInitSeq;
  mapThemeSeq++;
  mapElementId = elementId;
  lastMapCenter = { lat, lng };
  lastMapZoom = zoom;
  activeDotNetHelper = dotNetHelper;
  pendingUserPosition = null;
  selectedVehicleKey = null;
  hasStaticRouteOverlay = false;
  activeStaticStopFeature = null;
  renderedSingleRoute = null;
  userMarkerContent = null;
  userMarkerState = {
    pinned: false,
    labels: normalizeUserMarkerLabels(userMarkerLabels),
  };
  currentColorScheme = (theme || "DARK").toUpperCase();
  if (hasAuthFailureForKey(apiKey)) {
    notifyMapAuthError();
    return null;
  }
  await loadGoogleMaps(apiKey);
  if (currentMapInitSeq !== mapInitSeq) {
    return null;
  }
  if (!timeZone) throw new Error("Display time zone not provided.");
  displayTimeZone = timeZone;

  const el = document.getElementById(elementId);
  if (!el) throw new Error(`Element #${elementId} not found.`);

  // Using modern importLibrary pattern
  const [
    { Map, InfoWindow, TransitLayer, ImageMapType },
    { AdvancedMarkerElement },
  ] = await Promise.all([
    google.maps.importLibrary("maps"),
    google.maps.importLibrary("marker"),
  ]);
  cachedImageMapTypeCtor =
    ImageMapType || globalThis.google?.maps?.ImageMapType || null;

  if (
    currentMapInitSeq !== mapInitSeq ||
    hasAuthFailureForKey(apiKey) ||
    (typeof el.isConnected === "boolean" && !el.isConnected)
  ) {
    return null;
  }

  if (pendingUserPosition) {
    lat = pendingUserPosition.lat;
    lng = pendingUserPosition.lng;
    if (
      Number.isFinite(pendingUserPosition.options?.minZoom) &&
      zoom < pendingUserPosition.options.minZoom
    ) {
      zoom = pendingUserPosition.options.minZoom;
    }
    pendingUserPosition = null;
  }
  lastMapCenter = { lat, lng };
  lastMapZoom = zoom;

  map = new Map(el, buildMapOptions({ lat, lng }, zoom, currentColorScheme));

  if (transitLayer) {
    transitLayer.setMap(null);
    transitLayer = null;
  }
  if (TransitLayer) {
    transitLayer = new TransitLayer();
    transitLayer.setMap(map);
  }
  infoWindow = new InfoWindow({ disableAutoPan: true, headerDisabled: true });

  bindMapClickListener(map);
  mapWeather.attachOnMapInit(map);

  userMarkerContent = createUserMarkerElement({
    label: userMarkerState.labels.gps,
    pinned: false,
    pulse: true,
    ariaLabel: userMarkerState.labels.title,
  });

  let latestDragSeq = 0;

  async function handleUserMarkerDragEnd(rawPos) {
    const coords = toLatLngLiteral(rawPos);
    if (!coords || !map || currentMapInitSeq !== mapInitSeq) {
      return;
    }
    applyUserMarkerVisualState({ pinned: true, pulse: false });
    syncRouteEndpointUserOverlap();
    const dragSeq = ++latestDragSeq;
    try {
      if (dotNetHelper) {
        await dotNetHelper.invokeMethodAsync(
          "UpdateUserPosition",
          coords.lat,
          coords.lng,
        );
      }
      const address =
        (await reverseGeocode(coords.lat, coords.lng)) ||
        `${coords.lat.toFixed(5)}, ${coords.lng.toFixed(5)}`;
      if (
        dragSeq !== latestDragSeq ||
        !map ||
        currentMapInitSeq !== mapInitSeq
      ) {
        return;
      }
      if (dotNetHelper) {
        await dotNetHelper.invokeMethodAsync("UpdateOrigin", address);

        // Update the origin autocomplete widget value visually while retaining dragged coordinates
        setAutocompleteValue("origin-input", address, coords);
      }
    } catch (err) {
      console.error("Dragend geocode failed:", err);
    }
  }

  userMarker = createMarkerWithFallback(
    () => {
      const marker = new AdvancedMarkerElement({
        position: { lat, lng },
        map,
        title: userMarkerState.labels.title,
        gmpDraggable: true,
        zIndex: USER_MARKER_Z_INDEX,
        content: userMarkerContent,
      });

      // Add gmp-dragend listener to update origin in Blazor
      addAdvancedMarkerEventListener(marker, "gmp-dragend", () =>
        handleUserMarkerDragEnd(marker.position),
      );
      return marker;
    },
    () => {
      const marker = new google.maps.Marker({
        position: { lat, lng },
        map,
        title: userMarkerState.labels.title,
        draggable: true,
        zIndex: USER_MARKER_Z_INDEX,
        label: userMarkerState.labels.gps,
      });
      marker.addListener("dragend", (e) => handleUserMarkerDragEnd(e?.latLng));
      return marker;
    },
    "Could not create user marker with AdvancedMarkerElement, falling back:",
    "User marker fallback failed:",
  );

  return map;
}

export async function setMapTheme(theme) {
  const nextColorScheme = (theme || "DARK").toUpperCase();
  if (map && nextColorScheme === currentColorScheme) {
    return;
  }

  currentColorScheme = nextColorScheme;
  if (!map || hasAuthFailureForKey()) {
    return;
  }

  const seq = ++mapThemeSeq;
  const initSeqSnapshot = mapInitSeq;
  const el = mapElementId ? document.getElementById(mapElementId) : null;
  if (!el || (typeof el.isConnected === "boolean" && !el.isConnected)) {
    return;
  }

  // Google Maps ignores colorScheme updates in map.setOptions(); recreate Map and TransitLayer, then re-attach overlays.
  const { Map, TransitLayer } = await google.maps.importLibrary("maps");
  if (!map || seq !== mapThemeSeq || initSeqSnapshot !== mapInitSeq) {
    return;
  }

  const oldMap = map;
  const center = toLatLngLiteral(oldMap.getCenter?.()) ||
    lastMapCenter || { lat: 0, lng: 0 };
  const rawZoom =
    typeof oldMap.getZoom === "function" ? oldMap.getZoom() : lastMapZoom;
  const zoom = Number.isFinite(rawZoom) ? rawZoom : lastMapZoom;
  const heading =
    typeof oldMap.getHeading === "function" ? oldMap.getHeading() : undefined;
  const tilt =
    typeof oldMap.getTilt === "function" ? oldMap.getTilt() : undefined;
  const mapTypeId =
    typeof oldMap.getMapTypeId === "function"
      ? oldMap.getMapTypeId()
      : undefined;

  lastMapCenter = center;
  lastMapZoom = zoom;

  const openAnchor = currentInfoWindowAnchor;
  const openStopFeature =
    activeStaticStopFeature && openAnchor === activeStaticStopFeature
      ? activeStaticStopFeature
      : null;
  const openStopPosition = openStopFeature
    ? toLatLngLiteral(infoWindow?.getPosition?.()) ||
      getStaticStopPosition(openStopFeature, null)
    : null;
  const openSegmentGroup =
    activeStaticSegmentGroup && openAnchor === activeStaticSegmentGroup
      ? activeStaticSegmentGroup
      : null;
  const openSegmentPosition = openSegmentGroup
    ? toLatLngLiteral(infoWindow?.getPosition?.()) || activeStaticSegmentPosition
    : null;

  try {
    infoWindow?.close?.();
  } catch (_) {}

  // Detach overlays from oldMap before clearing the container so AdvancedMarkerElement nodes stay intact.
  const hadTransitLayer = !!transitLayer;
  if (transitLayer) {
    transitLayer.setMap(null);
    transitLayer = null;
  }
  mapWeather.detachWeatherTileLayer(oldMap);
  setMarkerMap(userMarker, null);
  for (const key in activeMarkers) {
    setMarkerMap(activeMarkers[key], null);
  }
  staticRouteLayer?.setMap?.(null);
  staticRoutePolylines.forEach((p) => p.setMap?.(null));
  staticRouteEndpointMarkers.forEach((m) => setMarkerMap(m, null));

  const willRedrawMultiRoutes =
    renderedRoutesData.length > 0 && currentActiveRouteId >= 0;
  const willRedrawSingleRoute = !willRedrawMultiRoutes && !!renderedSingleRoute;
  if (!willRedrawMultiRoutes && !willRedrawSingleRoute) {
    routePolylines.forEach((p) => p.setMap?.(null));
    routeMarkers.forEach((m) => setMarkerMap(m, null));
    routeCalloutMarkers.forEach((entry) => setMarkerMap(entry.marker, null));
  }

  try {
    window.google?.maps?.event?.clearInstanceListeners?.(oldMap);
  } catch (_) {}

  if (typeof el.replaceChildren === "function") {
    el.replaceChildren();
  } else if ("innerHTML" in el) {
    el.innerHTML = "";
  }

  map = new Map(
    el,
    buildMapOptions(center, zoom, currentColorScheme, {
      heading,
      tilt,
      mapTypeId,
    }),
  );
  bindMapClickListener(map);
  mapWeather.bindViewportIdleListener(map);

  // TransitLayer caches its initial tile style (TransitFocused vs TransitFocusedDark); recreate it for the new map.
  if (hadTransitLayer && TransitLayer) {
    transitLayer = new TransitLayer();
    transitLayer.setMap(map);
  }
  mapWeather.syncWeatherTileLayer(map);
  setMarkerMap(userMarker, map);
  for (const key in activeMarkers) {
    setMarkerMap(activeMarkers[key], map);
  }
  staticRouteLayer?.setMap?.(map);
  staticRoutePolylines.forEach((p) => p.setMap?.(map));
  staticRouteEndpointMarkers.forEach((m) => setMarkerMap(m, map));

  if (willRedrawMultiRoutes) {
    await renderMultipleRoutes(
      renderedRoutesData,
      currentActiveRouteId,
      activeRouteDotNetRef,
      false,
      isRouteSelectionAnimated,
    );
  } else if (willRedrawSingleRoute) {
    await renderSingleRoute(
      renderedSingleRoute.route,
      renderedSingleRoute.originLoc,
      renderedSingleRoute.destinationLoc,
      renderedSingleRoute.routesTravelMode,
      false,
    );
  } else {
    routePolylines.forEach((p) => p.setMap?.(map));
    routeMarkers.forEach((m) => setMarkerMap(m, map));
    routeCalloutMarkers.forEach((entry) => setMarkerMap(entry.marker, map));
  }

  if (seq !== mapThemeSeq || initSeqSnapshot !== mapInitSeq || !map) {
    return;
  }

  if (infoWindow && openAnchor) {
    if (openStopFeature && openStopPosition) {
      infoWindow.setPosition?.(openStopPosition);
      infoWindow.open?.({ map });
      currentInfoWindowAnchor = openStopFeature;
      activeStaticStopFeature = openStopFeature;
    } else if (openSegmentGroup && openSegmentPosition) {
      infoWindow.setPosition?.(openSegmentPosition);
      infoWindow.open?.({ map });
      currentInfoWindowAnchor = openSegmentGroup;
      activeStaticSegmentGroup = openSegmentGroup;
      activeStaticSegmentPosition = openSegmentPosition;
    } else if (Object.values(activeMarkers).includes(openAnchor)) {
      infoWindow.open?.({ anchor: openAnchor, map });
      currentInfoWindowAnchor = openAnchor;
    }
  }
}

function createMarkerWithFallback(
  createAdvanced,
  createLegacy,
  fallbackDebugMessage,
  fallbackErrorMessage,
) {
  try {
    return createAdvanced();
  } catch (markerErr) {
    if (fallbackDebugMessage) console.debug(fallbackDebugMessage, markerErr);
    try {
      return google.maps.Marker ? createLegacy() : null;
    } catch (fallbackErr) {
      console.warn(fallbackErrorMessage, fallbackErr);
      return null;
    }
  }
}

function attachAutocompleteWidget(container, elementId, methodName, widget) {
  const placeholderText =
    methodName === "UpdateOrigin"
      ? "Enter origin..."
      : methodName === "UpdateDestination"
        ? "Enter destination..."
        : "Search address or place...";
  widget.id = `${elementId}-field`;
  widget.name = `${elementId}-field`;
  widget.setAttribute(
    "aria-label",
    methodName === "UpdateOrigin"
      ? "Origin"
      : methodName === "UpdateDestination"
        ? "Destination"
        : "Address or place",
  );
  widget.setAttribute("aria-labelledby", `${elementId}-label`);
  if ("placeholder" in widget) {
    widget.placeholder = placeholderText;
  } else {
    widget.setAttribute("placeholder", placeholderText);
  }

  container.innerHTML = "";
  container.appendChild(widget);
  autocompletes[elementId] = widget;
  if (Object.hasOwn(pendingAutocompleteValues, elementId)) {
    setAutocompleteValue(
      elementId,
      pendingAutocompleteValues[elementId],
      selectedPlaceLocations[elementId]?.location ?? null,
    );
  }
}

function syncAutocompleteText(elementId, dotNetHelper, methodName, value) {
  pendingAutocompleteValues[elementId] = value;
  if (selectedPlaceLocations[elementId]?.text !== value) {
    delete selectedPlaceLocations[elementId];
  }
  return dotNetHelper?.invokeMethodAsync(methodName, value)?.catch?.(() => {});
}

function mountFallbackAutocompleteInput(elementId, dotNetHelper, methodName) {
  const container = document.getElementById(elementId);
  if (!container) return;
  const existingWidget = autocompletes[elementId];
  if (
    existingWidget &&
    String(existingWidget.tagName).toLowerCase() === "input"
  ) {
    return;
  }

  const current = getAutocompleteValueAndLocation(elementId);
  const fallbackInput = document.createElement("input");
  fallbackInput.type = "text";
  fallbackInput.className = "w-100";
  fallbackInput.style.border = "none";
  fallbackInput.style.background = "transparent";
  fallbackInput.style.outline = "none";
  fallbackInput.style.color = "inherit";
  fallbackInput.style.font = "inherit";
  fallbackInput.style.padding = "0 12px";
  fallbackInput.style.height = "100%";
  fallbackInput.style.minHeight = "44px";
  fallbackInput.addEventListener("input", async (e) => {
    if (autocompletes[elementId] === fallbackInput) {
      await syncAutocompleteText(
        elementId,
        dotNetHelper,
        methodName,
        e?.target?.value ?? "",
      );
    }
  });
  if (current.text && !Object.hasOwn(pendingAutocompleteValues, elementId)) {
    pendingAutocompleteValues[elementId] = current.text;
  }
  attachAutocompleteWidget(container, elementId, methodName, fallbackInput);
}

/**
 * Initializes Autocomplete using the new PlaceAutocompleteElement (replaces legacy Autocomplete widget).
 * The new widget is a custom HTML element appended inside the container identified by elementId.
 */
export async function initAutocomplete(
  elementId,
  dotNetHelper,
  methodName,
  apiKey,
) {
  const container = document.getElementById(elementId);
  if (!container) return;
  const reqSeq = (autocompleteInitSeq[elementId] =
    (autocompleteInitSeq[elementId] || 0) + 1);
  const isStale = () =>
    autocompleteInitSeq[elementId] !== reqSeq ||
    (typeof container.isConnected === "boolean" && !container.isConnected);
  autocompleteConfigs[elementId] = { dotNetHelper, methodName };

  try {
    if (hasAuthFailureForKey(apiKey))
      throw new Error("Google Maps authentication failed.");
    await loadGoogleMaps(apiKey);
    const { PlaceAutocompleteElement } =
      await google.maps.importLibrary("places");
    if (isStale()) return;
    if (hasAuthFailureForKey(apiKey))
      throw new Error("Google Maps authentication failed.");

    // Create the new PlaceAutocompleteElement widget
    const placeAutocomplete = new PlaceAutocompleteElement({
      requestedRegion: "my",
      includedRegionCodes: ["my"],
    });

    // Style the widget to fill its parent container
    placeAutocomplete.style.width = "100%";

    // Clear the container and append the new element
    attachAutocompleteWidget(
      container,
      elementId,
      methodName,
      placeAutocomplete,
    );

    const handlePlacesWidgetError = (err) => {
      if (autocompletes[elementId] !== placeAutocomplete) return;
      console.debug(
        `PlaceAutocompleteElement error on ${elementId}, switching to text input:`,
        err,
      );
      mountFallbackAutocompleteInput(elementId, dotNetHelper, methodName);
    };
    placeAutocomplete.addEventListener("gmp-error", handlePlacesWidgetError);
    placeAutocomplete.addEventListener("error", handlePlacesWidgetError);

    placeAutocomplete.addEventListener("input", (e) => {
      if (autocompletes[elementId] !== placeAutocomplete) return;
      const val =
        typeof e?.target?.value === "string"
          ? e.target.value
          : typeof placeAutocomplete.value === "string"
            ? placeAutocomplete.value
            : null;
      if (val !== null) {
        syncAutocompleteText(elementId, dotNetHelper, methodName, val);
      }
    });

    // Google PlaceAutocompleteElement clears value via its internal clear button without firing "input".
    placeAutocomplete.addEventListener("click", () => {
      Promise.resolve().then(() => {
        if (
          autocompletes[elementId] === placeAutocomplete &&
          placeAutocomplete.value === "" &&
          pendingAutocompleteValues[elementId]
        ) {
          syncAutocompleteText(elementId, dotNetHelper, methodName, "");
        }
      });
    });

    // Listen for place selection via the new gmp-select event
    placeAutocomplete.addEventListener(
      "gmp-select",
      async ({ placePrediction }) => {
        if (!placePrediction) return;
        try {
          const place = placePrediction.toPlace();
          await place.fetchFields({
            fields: ["displayName", "formattedAddress", "location"],
          });

          const displayText =
            place.formattedAddress ||
            formatDisplayName(place.displayName) ||
            "";
          const selectedLoc = toLatLngLiteral(place.location);
          if (displayText && selectedLoc) {
            selectedPlaceLocations[elementId] = {
              text: displayText,
              location: selectedLoc,
            };
          } else {
            delete selectedPlaceLocations[elementId];
          }
          pendingAutocompleteValues[elementId] = displayText;

          if (dotNetHelper && autocompletes[elementId] === placeAutocomplete) {
            dotNetHelper
              .invokeMethodAsync(methodName, displayText)
              ?.catch?.(() => {});

            if (methodName === "UpdateOrigin" && selectedLoc) {
              updateUserMarker(selectedLoc.lat, selectedLoc.lng, {
                pinned: true,
                pulse: false,
              });
              dotNetHelper
                .invokeMethodAsync(
                  "UpdateUserPosition",
                  selectedLoc.lat,
                  selectedLoc.lng,
                )
                ?.catch?.(() => {});
            }
          }
        } catch (err) {
          console.error("Place selection failed:", err);
        }
      },
    );
  } catch (err) {
    if (isStale()) return;
    console.debug(
      `PlaceAutocompleteElement unavailable for ${elementId}, falling back to text input:`,
      err,
    );
    mountFallbackAutocompleteInput(elementId, dotNetHelper, methodName);
  }
}

/**
 * Updates the text value of a PlaceAutocompleteElement widget or fallback input.
 */
export function setAutocompleteValue(elementId, value, location = null) {
  if (
    location &&
    Number.isFinite(Number(location.lat)) &&
    Number.isFinite(Number(location.lng))
  ) {
    selectedPlaceLocations[elementId] = {
      text: value || "",
      location: { lat: Number(location.lat), lng: Number(location.lng) },
    };
  } else {
    delete selectedPlaceLocations[elementId];
  }
  pendingAutocompleteValues[elementId] = value || "";
  const widget = autocompletes[elementId];
  if (widget) {
    if ("value" in widget) {
      widget.value = value || "";
    }

    // Also find the internal input and trigger an input event if needed
    // although setting .value on the web component should suffice for display.
    const internalInput = widget.querySelector
      ? widget.querySelector("input")
      : null;
    if (internalInput) {
      internalInput.value = value || "";
    }
  }
}

function getAutocompleteValueAndLocation(elementId) {
  const cached = selectedPlaceLocations[elementId];
  const widget = autocompletes[elementId];
  const internalInput = widget?.querySelector
    ? widget.querySelector("input")
    : null;
  const text =
    (typeof widget?.value === "string" && widget.value) ||
    (typeof internalInput?.value === "string" && internalInput.value) ||
    pendingAutocompleteValues[elementId] ||
    cached?.text ||
    "";
  const location = cached && cached.text === text ? cached.location : null;
  return { text, location };
}

export function getAutocompleteLocation(elementId, expectedText = null) {
  const cached = selectedPlaceLocations[elementId];
  if (typeof expectedText === "string" && expectedText) {
    return cached && cached.text === expectedText ? cached.location : null;
  }
  return getAutocompleteValueAndLocation(elementId).location;
}

export function swapAutocompleteLocations(firstId, secondId) {
  const first = getAutocompleteValueAndLocation(firstId);
  const second = getAutocompleteValueAndLocation(secondId);
  setAutocompleteValue(firstId, second.text, second.location);
  setAutocompleteValue(secondId, first.text, first.location);
}

export async function updateUserMarker(lat, lng, options = null) {
  pendingUserPosition = { lat, lng, options };
  try {
    await loadGoogleMaps();
    if (hasAuthFailureForKey() || !map || !userMarker) return;
    pendingUserPosition = null;
    try {
      if (typeof userMarker.setPosition === "function") {
        userMarker.setPosition({ lat, lng });
      } else {
        userMarker.position = { lat, lng };
      }
    } catch (posErr) {
      console.debug("Could not update user marker position:", posErr);
    }
    applyUserMarkerVisualState({
      pinned: Boolean(options?.pinned),
      pulse: options?.pulse !== false,
    });
    syncRouteEndpointUserOverlap();
    try {
      map.panTo?.({ lat, lng });
      if (Number.isFinite(options?.minZoom)) {
        const currentZoom =
          typeof map.getZoom === "function" ? map.getZoom() : null;
        if (!Number.isFinite(currentZoom) || currentZoom < options.minZoom) {
          map.setZoom?.(options.minZoom);
        }
      }
    } catch (_) {}
  } catch (err) {
    console.error("updateUserMarker err: " + err);
  }
}

let routeRenderSeq = 0;

function clearRenderedRouteOverlays() {
  routePolylines.forEach((p) => {
    animatedDirectionPolylines.delete(p);
    window.google?.maps?.event?.clearInstanceListeners?.(p);
    p.setMap(null);
  });
  routePolylines = [];
  syncRouteArrowAnimationTimer();
  routeMarkers.forEach(removeAdvancedMarker);
  routeMarkers = [];
  routeEndpointMarkerEntries = [];
  routeCalloutMarkers.forEach((entry) => removeAdvancedMarker(entry.marker));
  routeCalloutMarkers = [];
  routeOptionsMap.clear();
}

/**
 * Clears any previously rendered route polylines, markers, and cached route state.
 */
export function clearRoute() {
  routeRenderSeq++;
  clearRenderedRouteOverlays();
  cachedTransitRoutes.clear();
  renderedRoutesData = [];
  renderedSingleRoute = null;
  activeRouteDotNetRef = null;
  currentActiveRouteId = -1;
  isRouteSelectionAnimated = false;
  mapWeather.clearRouteEndpointWeather();
}

function formatRouteTime(value) {
  const date = toValidDate(value);
  if (!date) return "";
  try {
    return new Intl.DateTimeFormat(undefined, {
      hour: "numeric",
      minute: "2-digit",
      timeZone: displayTimeZone || undefined,
    }).format(date);
  } catch (_) {
    return new Intl.DateTimeFormat(undefined, {
      hour: "numeric",
      minute: "2-digit",
    }).format(date);
  }
}

function createEndpointFlagMarker(
  AdvancedMarkerElement,
  { position, kind, title, clickable = false, onClick = null, zIndex = 150 },
) {
  const pos = toLatLngLiteral(position);
  if (!pos || !map) return null;
  const cfg = getEndpointFlagConfig(kind);
  const resolvedTitle = title || cfg.titlePrefix;
  const hasClick = Boolean(clickable && typeof onClick === "function");

  return createMarkerWithFallback(
    () => {
      if (!AdvancedMarkerElement) {
        throw new Error("AdvancedMarkerElement unavailable");
      }
      const marker = new AdvancedMarkerElement({
        position: pos,
        map,
        content: createEndpointFlagElement(kind, {
          clickable: hasClick,
          ariaLabel: hasClick ? resolvedTitle : "",
        }),
        title: resolvedTitle,
        zIndex,
        gmpClickable: hasClick,
      });
      if (hasClick) {
        addAdvancedMarkerEventListener(marker, "gmp-click", onClick);
      }
      return marker;
    },
    () => {
      const legacy = new google.maps.Marker({
        position: pos,
        map,
        title: resolvedTitle,
        label: cfg.legacyLabel,
        zIndex,
        clickable: hasClick,
      });
      if (hasClick) {
        legacy.addListener("click", onClick);
      }
      return legacy;
    },
    null,
    "Could not create endpoint flag marker:",
  );
}

export function setRouteEndpointWeather(startBadge, endBadge) {
  mapWeather.setRouteEndpointWeather(startBadge, endBadge);
}

async function createRouteEndpointMarkers(startPos, endPos) {
  const start = toLatLngLiteral(startPos);
  const end = toLatLngLiteral(endPos);
  if (!start || !end) return;
  let AdvancedMarkerElement = null;
  try {
    ({ AdvancedMarkerElement } = await google.maps.importLibrary("marker"));
  } catch (_) {}

  if (distanceMeters(start, end) <= ROUTE_ENDPOINT_MERGE_METERS) {
    const marker = createEndpointFlagMarker(AdvancedMarkerElement, {
      position: start,
      kind: "both",
    });
    if (marker) {
      routeMarkers.push(marker);
      routeEndpointMarkerEntries.push({ kind: "both", marker });
    }
    mapWeather.syncRouteEndpointWeatherBadges();
    syncRouteEndpointUserOverlap();
    return;
  }

  const startMarker = createEndpointFlagMarker(AdvancedMarkerElement, {
    position: start,
    kind: "start",
  });
  const endMarker = createEndpointFlagMarker(AdvancedMarkerElement, {
    position: end,
    kind: "end",
  });
  if (startMarker) {
    routeMarkers.push(startMarker);
    routeEndpointMarkerEntries.push({ kind: "start", marker: startMarker });
  }
  if (endMarker) {
    routeMarkers.push(endMarker);
    routeEndpointMarkerEntries.push({ kind: "end", marker: endMarker });
  }
  mapWeather.syncRouteEndpointWeatherBadges();
  syncRouteEndpointUserOverlap();
}

async function addRouteCalloutMarker(
  routeId,
  position,
  durationLabel,
  headwayMinutes,
  isActive,
  onSelect,
  showTransitIcon = true,
) {
  if (!position || !durationLabel) return;
  try {
    const { AdvancedMarkerElement } = await google.maps.importLibrary("marker");
    if (!AdvancedMarkerElement) return;

    const pill = createCalloutPillElement(
      durationLabel,
      headwayMinutes,
      isActive,
      showTransitIcon,
    );
    const marker = new AdvancedMarkerElement({
      position,
      map,
      content: pill,
      title: durationLabel,
      zIndex: isActive ? 200 : 50,
      gmpClickable: typeof onSelect === "function",
    });

    if (typeof onSelect === "function") {
      addAdvancedMarkerEventListener(marker, "gmp-click", () =>
        onSelect(routeId),
      );
    }

    routeCalloutMarkers.push({ routeId, marker, pill });
  } catch (_) {}
}

function buildSegmentPolylineOptions(
  defaultOptions,
  details,
  isActive,
) {
  const base = defaultOptions ? { ...defaultOptions } : {};
  const isWalking = details?.travelMode === "WALKING";
  const baseIcons = Array.isArray(base.icons) ? base.icons : [];
  const isDark = currentColorScheme !== "LIGHT";

  if (isActive) {
    const activeOpts = {
      ...base,
      clickable: true,
      zIndex: isWalking ? 110 : 100,
    };
    if (!isWalking) {
      activeOpts.strokeColor =
        base.strokeColor ||
        normalizeHexColor(
          details?.transitDetails?.transitLine?.color,
          isDark ? "#8ab4f8" : "#1a73e8",
        );
      activeOpts.strokeWeight = Math.max(
        base.strokeWeight || ACTIVE_ROUTE_MIN_STROKE_WEIGHT,
        ACTIVE_ROUTE_MIN_STROKE_WEIGHT,
      );
      activeOpts.strokeOpacity = 1;
    }
    return activeOpts;
  }

  const mutedColor = isDark ? "#7c83b8" : "#7e89a8";
  const inactiveOpts = {
    ...base,
    strokeColor: mutedColor,
    strokeWeight: INACTIVE_ROUTE_STROKE_WEIGHT,
    strokeOpacity: isWalking ? 0 : INACTIVE_ROUTE_STROKE_OPACITY,
    zIndex: 10,
    clickable: true,
  };

  if (baseIcons.length > 0) {
    inactiveOpts.icons = baseIcons.map((entry) => ({
      ...entry,
      icon: entry?.icon
        ? {
            ...entry.icon,
            fillColor: mutedColor,
            strokeColor: mutedColor,
            fillOpacity: INACTIVE_WALK_ICON_OPACITY,
            strokeOpacity: INACTIVE_WALK_ICON_OPACITY,
          }
        : entry?.icon,
    }));
  }

  return inactiveOpts;
}

function pickCalloutPosition(route, fallbackPath, usedPositions) {
  const rawPath =
    Array.isArray(route?.path) && route.path.length > 0
      ? route.path
      : fallbackPath;
  if (!Array.isArray(rawPath) || rawPath.length === 0) return null;

  const points = rawPath.map(toLatLngLiteral).filter(Boolean);
  if (points.length === 0) return null;

  const fractions = [0.5, 0.35, 0.65, 0.25, 0.75, 0.18, 0.82];
  let bestPoint = points[Math.floor(points.length / 2)];
  let bestScore = -1;

  for (const fraction of fractions) {
    const idx = Math.min(
      points.length - 1,
      Math.max(0, Math.floor((points.length - 1) * fraction)),
    );
    const candidate = points[idx];
    if (usedPositions.length === 0) {
      bestPoint = candidate;
      break;
    }
    let minDist = Infinity;
    for (const used of usedPositions) {
      const dist = distanceMeters(candidate, used);
      if (dist < minDist) minDist = dist;
    }
    if (minDist > bestScore) {
      bestScore = minDist;
      bestPoint = candidate;
    }
  }

  usedPositions.push(bestPoint);
  return bestPoint;
}

function getRouteEndpoints(route, fallbackStart, fallbackEnd) {
  const legs = route?.legs;
  if (Array.isArray(legs) && legs.length > 0) {
    const firstLoc = legs[0].startLocation?.latLng || legs[0].startLocation;
    const lastLoc =
      legs[legs.length - 1].endLocation?.latLng ||
      legs[legs.length - 1].endLocation;
    return {
      startPos: firstLoc || fallbackStart,
      endPos: lastLoc || fallbackEnd,
    };
  }
  return { startPos: fallbackStart, endPos: fallbackEnd };
}

async function renderSingleRoute(
  route,
  originLoc,
  destinationLoc,
  routesTravelMode,
  fitViewport = true,
) {
  const currentMapSeq = mapInitSeq;
  const currentRouteSeq = routeRenderSeq;
  const { Polyline } = await google.maps.importLibrary("maps");
  if (!map || currentMapSeq !== mapInitSeq || currentRouteSeq !== routeRenderSeq) {
    return;
  }
  clearRenderedRouteOverlays();
  renderedSingleRoute = {
    route,
    originLoc,
    destinationLoc,
    routesTravelMode,
  };

  const segmentMeta = [];
  routePolylines = route.createPolylines({
    colorScheme: currentColorScheme,
    polylineOptions: (defaultOptions, details) => {
      const isWalking = details?.travelMode === "WALKING";
      const baseIcons = Array.isArray(defaultOptions?.icons)
        ? defaultOptions.icons
        : [];
      segmentMeta.push({ hasDirectionArrows: !isWalking, baseIcons });
      return buildSegmentPolylineOptions(defaultOptions, details, true);
    },
  });
  routePolylines.forEach((polyline, idx) => {
    polyline.setMap(map);
    const meta = segmentMeta[idx];
    const hasArrows = meta
      ? meta.hasDirectionArrows
      : routesTravelMode !== "WALKING";
    if (hasArrows) {
      attachRouteDirectionArrows(
        Polyline,
        polyline,
        true,
        meta?.baseIcons || [],
      );
    }
  });
  syncRouteArrowAnimationTimer();

  const { startPos, endPos } = getRouteEndpoints(
    route,
    originLoc,
    destinationLoc,
  );
  await createRouteEndpointMarkers(startPos, endPos);
  if (!map || currentMapSeq !== mapInitSeq || currentRouteSeq !== routeRenderSeq) {
    clearRenderedRouteOverlays();
    return;
  }

  const durationSec = route.durationMillis
    ? Math.round(route.durationMillis / 1000)
    : 0;
  const durationLabel =
    route.localizedValues?.duration ||
    (durationSec > 0 ? formatDurationLabel(durationSec) : "");
  const pillPos = pickCalloutPosition(route, null, []);
  if (pillPos && durationLabel) {
    await addRouteCalloutMarker(
      0,
      pillPos,
      durationLabel,
      null,
      true,
      null,
      routesTravelMode === "TRANSIT",
    );
    if (!map || currentMapSeq !== mapInitSeq || currentRouteSeq !== routeRenderSeq) {
      clearRenderedRouteOverlays();
      return;
    }
  }

  if (fitViewport && route.viewport) map.fitBounds(route.viewport);
}

/**
 * Computes and renders a route using the new Routes library (Route.computeRoutes).
 * Replaces legacy DirectionsService.route() + DirectionsRenderer.setDirections().
 */
async function showRoute(origin, destination, travelMode = "TRANSIT") {
  const currentMapSeq = mapInitSeq;
  await loadGoogleMaps();
  if (!map || currentMapSeq !== mapInitSeq) throw new Error("Map not initialized.");

  const { Route } = await google.maps.importLibrary("routes");
  if (!map || currentMapSeq !== mapInitSeq) return false;

  clearRoute();
  const currentRouteSeq = ++routeRenderSeq;

  const originLoc = toLatLngLiteral(origin) || origin;
  const destinationLoc = toLatLngLiteral(destination) || destination;

  const routesTravelMode = normalizeRoutesTravelMode(travelMode);
  const request = {
    origin: originLoc,
    destination: destinationLoc,
    travelMode: routesTravelMode,
    fields: [
      "path",
      "durationMillis",
      "distanceMeters",
      "legs",
      "viewport",
      "localizedValues",
    ],
  };

  const { routes } = await Route.computeRoutes(request);
  if (!map || currentMapSeq !== mapInitSeq || currentRouteSeq !== routeRenderSeq) {
    return false;
  }

  if (!routes || routes.length === 0) {
    return false;
  }

  await renderSingleRoute(
    routes[0],
    originLoc,
    destinationLoc,
    routesTravelMode,
    true,
  );
  const { startPos, endPos } = getRouteEndpoints(
    routes[0],
    originLoc,
    destinationLoc,
  );
  const resolvedStart = toLatLngLiteral(startPos) || toLatLngLiteral(originLoc);
  const resolvedEnd = toLatLngLiteral(endPos) || toLatLngLiteral(destinationLoc);
  const durationSeconds = routes[0].durationMillis
    ? Math.round(routes[0].durationMillis / 1000)
    : 0;
  return {
    found: true,
    originLat: resolvedStart?.lat ?? null,
    originLng: resolvedStart?.lng ?? null,
    destinationLat: resolvedEnd?.lat ?? null,
    destinationLng: resolvedEnd?.lng ?? null,
    durationSeconds,
  };
}

async function resolveEndpoint(elementId, placeName) {
  const cached = selectedPlaceLocations[elementId];
  if (cached && cached.text === placeName) {
    return cached.location;
  }
  return toLatLngLiteral(await geocodePlaceName(placeName));
}

async function resolveRouteEndpoints(originName, destinationName) {
  const [originLoc, destinationLoc] = await Promise.all([
    resolveEndpoint("origin-input", originName),
    resolveEndpoint("destination-input", destinationName),
  ]);

  if (!originLoc || !destinationLoc) {
    throw new Error("Unable to resolve origin or destination location.");
  }

  return { originLoc, destinationLoc };
}

export async function showRouteWithEndpointsByName(
  originName,
  destinationName,
  travelMode = "TRANSIT",
) {
  await loadGoogleMaps();
  try {
    const { originLoc, destinationLoc } = await resolveRouteEndpoints(
      originName,
      destinationName,
    );
    const result = await showRoute(originLoc, destinationLoc, travelMode);
    if (!result) {
      return {
        found: false,
        originLat: null,
        originLng: null,
        destinationLat: null,
        destinationLng: null,
        durationSeconds: 0,
      };
    }
    return result;
  } catch (err) {
    console.error("showRouteWithEndpointsByName failed:", err);
    throw err;
  }
}

export async function showRouteByName(
  originName,
  destinationName,
  travelMode = "TRANSIT",
) {
  const outcome = await showRouteWithEndpointsByName(
    originName,
    destinationName,
    travelMode,
  );
  return Boolean(outcome?.found);
}

function extractRouteMetadata(route, fallbackDepartureDate) {
  const transitSteps = [];
  const rawSteps = [];

  if (Array.isArray(route.legs)) {
    route.legs.forEach((leg) => {
      if (!Array.isArray(leg.steps)) return;
      leg.steps.forEach((step) => {
        const stepDurationSec = step.staticDurationMillis
          ? Math.round(step.staticDurationMillis / 1000)
          : 0;
        if (step.transitDetails) {
          const td = step.transitDetails;
          const line = td.transitLine;
          const departureLoc = toLatLngLiteral(td.departureStop?.location);
          const shortName =
            line?.shortName ||
            line?.nameShort ||
            td.tripShortText ||
            line?.name ||
            "";
          const headwayMin =
            Number.isFinite(td.headwayMillis) && td.headwayMillis > 0
              ? Math.round(td.headwayMillis / 60000)
              : null;

          transitSteps.push({
            lineShortName: shortName,
            lineName: line?.name || "",
            departureLat: departureLoc?.lat ?? 0,
            departureLng: departureLoc?.lng ?? 0,
            departureStopName: td.departureStop?.name || "",
          });

          rawSteps.push({
            travelMode: "TRANSIT",
            vehicleType: line?.vehicle?.vehicleType || "",
            lineShortName: shortName,
            lineName: line?.name || "",
            lineColor: normalizeHexColor(line?.color, "#1a73e8"),
            lineTextColor: normalizeHexColor(line?.textColor, "#ffffff"),
            headsign: td.headsign || "",
            departureStopName: td.departureStop?.name || "",
            arrivalStopName: td.arrivalStop?.name || "",
            departureTime: td.departureTime || null,
            arrivalTime: td.arrivalTime || null,
            departureTimeText: formatRouteTime(td.departureTime),
            arrivalTimeText: formatRouteTime(td.arrivalTime),
            durationSeconds: stepDurationSec,
            distanceMeters: step.distanceMeters || 0,
            stopCount: td.stopCount || 0,
            headwayMinutes: headwayMin,
            instructions: step.instructions || "",
          });
        } else {
          rawSteps.push({
            travelMode: step.travelMode || "WALKING",
            vehicleType: "",
            lineShortName: "",
            lineName: "",
            lineColor: "",
            lineTextColor: "",
            headsign: "",
            departureStopName: "",
            arrivalStopName: "",
            departureTime: null,
            arrivalTime: null,
            departureTimeText: "",
            arrivalTimeText: "",
            durationSeconds: stepDurationSec,
            distanceMeters: step.distanceMeters || 0,
            stopCount: 0,
            headwayMinutes: null,
            instructions: step.instructions || "",
          });
        }
      });
    });
  }

  // Merge consecutive WALKING steps into one summary walking segment, matching Google Maps cards.
  const segments = [];
  for (const step of rawSteps) {
    const prev = segments[segments.length - 1];
    if (
      step.travelMode === "WALKING" &&
      prev &&
      prev.travelMode === "WALKING"
    ) {
      prev.durationSeconds += step.durationSeconds;
      prev.distanceMeters += step.distanceMeters;
      if (!prev.instructions && step.instructions)
        prev.instructions = step.instructions;
    } else {
      segments.push({ ...step });
    }
  }

  let departureDate = null;
  let arrivalDate = null;
  let leadingWalkSec = 0;
  for (const seg of segments) {
    if (seg.travelMode === "TRANSIT") {
      const dep = toValidDate(seg.departureTime);
      if (dep) {
        departureDate = new Date(dep.getTime() - leadingWalkSec * 1000);
        break;
      }
    }
    leadingWalkSec += seg.durationSeconds;
  }

  let trailingWalkSec = 0;
  for (let i = segments.length - 1; i >= 0; i--) {
    const seg = segments[i];
    if (seg.travelMode === "TRANSIT") {
      const arr = toValidDate(seg.arrivalTime);
      if (arr) {
        arrivalDate = new Date(arr.getTime() + trailingWalkSec * 1000);
        break;
      }
    }
    trailingWalkSec += seg.durationSeconds;
  }

  const durationSeconds = route.durationMillis
    ? Math.round(route.durationMillis / 1000)
    : 0;
  if (!departureDate && fallbackDepartureDate) {
    departureDate = fallbackDepartureDate;
  }
  if (!arrivalDate && departureDate && durationSeconds > 0) {
    arrivalDate = new Date(departureDate.getTime() + durationSeconds * 1000);
  }

  const firstTransit = segments.find((s) => s.travelMode === "TRANSIT");
  return {
    durationSeconds,
    distanceMeters: route.distanceMeters || 0,
    localizedDuration:
      route.localizedValues?.duration ||
      (durationSeconds > 0 ? formatDurationLabel(durationSeconds) : ""),
    localizedDistance: route.localizedValues?.distance || "",
    departureTimeText: formatRouteTime(departureDate),
    arrivalTimeText: formatRouteTime(arrivalDate),
    departureTimeIso: departureDate ? departureDate.toISOString() : "",
    arrivalTimeIso: arrivalDate ? arrivalDate.toISOString() : "",
    headwayMinutes: firstTransit?.headwayMinutes ?? null,
    transitSteps,
    segments: segments.map(
      ({ departureTime, arrivalTime, ...serializable }) => serializable,
    ),
  };
}

export async function getTransitRoutes(
  originName,
  destinationName,
  options = null,
) {
  await loadGoogleMaps();
  try {
    const { originLoc, destinationLoc } = await resolveRouteEndpoints(
      originName,
      destinationName,
    );

    const { Route } = await google.maps.importLibrary("routes");
    const { encoding } = await google.maps.importLibrary("geometry");

    const request = {
      origin: originLoc,
      destination: destinationLoc,
      travelMode: "TRANSIT",
      computeAlternativeRoutes: true,
      fields: [
        "path",
        "durationMillis",
        "distanceMeters",
        "legs",
        "viewport",
        "localizedValues",
        "routeLabels",
      ],
    };

    let fallbackDeparture = null;
    if (options?.departureMode === "depart" && options.dateTimeIso) {
      const dt = new Date(options.dateTimeIso);
      if (!Number.isNaN(dt.getTime())) {
        request.departureTime = dt;
        fallbackDeparture = dt;
      }
    } else if (options?.departureMode === "arrive" && options.dateTimeIso) {
      const dt = new Date(options.dateTimeIso);
      if (!Number.isNaN(dt.getTime())) {
        request.arrivalTime = dt;
      }
    }

    const { routes } = await Route.computeRoutes(request);

    cachedTransitRoutes.clear();
    if (!routes || routes.length === 0) {
      return [];
    }

    return routes.map((r, index) => {
      let encodedPolyline = "";
      if (r.path) {
        encodedPolyline = encoding.encodePath(r.path);
      }

      const meta = extractRouteMetadata(r, fallbackDeparture);
      const { startPos, endPos } = getRouteEndpoints(
        r,
        originLoc,
        destinationLoc,
      );
      const resolvedStart = toLatLngLiteral(startPos) || originLoc;
      const resolvedEnd = toLatLngLiteral(endPos) || destinationLoc;
      const summary = {
        routeId: index,
        encodedPolyline,
        originLat: resolvedStart?.lat ?? null,
        originLng: resolvedStart?.lng ?? null,
        destinationLat: resolvedEnd?.lat ?? null,
        destinationLng: resolvedEnd?.lng ?? null,
        ...meta,
      };
      cachedTransitRoutes.set(index, { route: r, summary });
      return summary;
    });
  } catch (err) {
    console.error("getTransitRoutes failed:", err);
    throw err;
  }
}

function selectRouteFromMap(routeId, dotNetRef) {
  if (currentActiveRouteId !== routeId || !isRouteSelectionAnimated) {
    setActiveRoute(routeId);
  }
  dotNetRef?.invokeMethodAsync("OnRouteSelected", routeId)?.catch(() => {});
}

async function renderMultipleRoutes(
  routesData,
  activeRouteId,
  dotNetRef,
  fitViewport = true,
  animateActive = false,
) {
  const [{ Polyline }, { LatLngBounds }, { encoding }] = await Promise.all([
    google.maps.importLibrary("maps"),
    google.maps.importLibrary("core"),
    google.maps.importLibrary("geometry"),
  ]);

  clearRenderedRouteOverlays();
  renderedSingleRoute = null;
  renderedRoutesData = routesData.slice();
  activeRouteDotNetRef = dotNetRef;
  currentActiveRouteId = activeRouteId;
  isRouteSelectionAnimated = animateActive;

  const bounds = new LatLngBounds();
  const usedCalloutPositions = [];

  // Draw inactive alternatives first so the active route renders cleanly on top.
  const ordered = [
    ...routesData.filter((r) => r.id !== activeRouteId),
    ...routesData.filter((r) => r.id === activeRouteId),
  ];

  for (const routeData of ordered) {
    const isActive = routeData.id === activeRouteId;
    const cached = cachedTransitRoutes.get(routeData.id);
    const routeObj = cached?.route;
    const segments = [];
    let fallbackPath = null;

    if (routeObj && typeof routeObj.createPolylines === "function") {
      const segmentOptionPairs = [];
      const polylines = routeObj.createPolylines({
        colorScheme: currentColorScheme,
        polylineOptions: (defaultOptions, details) => {
          const activeOpts = buildSegmentPolylineOptions(
            defaultOptions,
            details,
            true,
          );
          const inactiveOpts = buildSegmentPolylineOptions(
            defaultOptions,
            details,
            false,
          );
          const isWalking = details?.travelMode === "WALKING";
          const baseIcons = Array.isArray(defaultOptions?.icons)
            ? defaultOptions.icons
            : [];
          segmentOptionPairs.push({
            activeOpts,
            inactiveOpts,
            hasDirectionArrows: !isWalking,
            baseIcons,
          });
          return isActive ? activeOpts : inactiveOpts;
        },
      });

      polylines.forEach((polyline, idx) => {
        const pair = segmentOptionPairs[idx] || {
          activeOpts: buildSegmentPolylineOptions(null, null, true),
          inactiveOpts: buildSegmentPolylineOptions(null, null, false),
          hasDirectionArrows: true,
          baseIcons: [],
        };
        const segmentPath = pair.hasDirectionArrows
          ? extractPolylinePath(polyline)
          : null;
        const casingPolyline = segmentPath
          ? createActiveRouteCasingPolyline(
              Polyline,
              segmentPath,
              isActive,
              pair.activeOpts.strokeWeight,
            )
          : null;
        if (casingPolyline) {
          routePolylines.push(casingPolyline);
        }
        polyline.addListener("click", () =>
          selectRouteFromMap(routeData.id, dotNetRef),
        );
        polyline.setMap(map);
        routePolylines.push(polyline);

        const arrowInfo = pair.hasDirectionArrows
          ? attachRouteDirectionArrows(
              Polyline,
              polyline,
              isActive,
              pair.baseIcons,
              pair.activeOpts,
              pair.inactiveOpts,
              animateActive,
            )
          : {
              arrowPolyline: null,
              activeArrowOpts: null,
              inactiveArrowOpts: null,
            };
        segments.push({
          polyline,
          casingPolyline,
          ...arrowInfo,
          ...pair,
        });
      });

      if (Array.isArray(routeObj.path)) {
        routeObj.path.forEach((latLng) => bounds.extend(latLng));
      }
    } else {
      if (!routeData.path) continue;
      fallbackPath = encoding.decodePath(routeData.path);
      if (fallbackPath.length === 0) continue;

      const activeOpts = buildSegmentPolylineOptions(
        { strokeColor: "#4285F4", strokeWeight: ACTIVE_ROUTE_MIN_STROKE_WEIGHT },
        null,
        true,
      );
      const inactiveOpts = buildSegmentPolylineOptions(
        null,
        null,
        false,
      );
      const casingPolyline = createActiveRouteCasingPolyline(
        Polyline,
        fallbackPath,
        isActive,
        activeOpts.strokeWeight,
      );
      const polyline = new Polyline({
        path: fallbackPath,
        ...(isActive ? activeOpts : inactiveOpts),
      });
      polyline.addListener("click", () =>
        selectRouteFromMap(routeData.id, dotNetRef),
      );
      polyline.setMap(map);

      const arrowInfo = createRouteArrowOverlay(
        Polyline,
        fallbackPath,
        isActive,
        animateActive,
      );
      if (casingPolyline) {
        routePolylines.push(casingPolyline);
      }
      routePolylines.push(polyline, arrowInfo.arrowPolyline);
      segments.push({
        polyline,
        casingPolyline,
        ...arrowInfo,
        activeOpts,
        inactiveOpts,
        hasDirectionArrows: true,
        baseIcons: [],
      });
      fallbackPath.forEach((latLng) => bounds.extend(latLng));
    }

    let routeBounds = routeObj?.viewport || null;
    if (!routeBounds) {
      const computedBounds = new LatLngBounds();
      if (Array.isArray(routeObj?.path)) {
        routeObj.path.forEach((latLng) => computedBounds.extend(latLng));
      } else if (Array.isArray(fallbackPath)) {
        fallbackPath.forEach((latLng) => computedBounds.extend(latLng));
      }
      if (!computedBounds.isEmpty()) {
        routeBounds = computedBounds;
      }
    }

    routeOptionsMap.set(routeData.id, {
      segments,
      hasLiveBus: routeData.hasLiveBus,
      bounds: routeBounds,
    });

    const durationLabel =
      routeData.localizedDuration ||
      cached?.summary?.localizedDuration ||
      (routeData.durationSeconds > 0
        ? formatDurationLabel(routeData.durationSeconds)
        : "");
    const headwayMinutes =
      routeData.headwayMinutes ?? cached?.summary?.headwayMinutes ?? null;
    const pillPos = pickCalloutPosition(
      routeObj,
      fallbackPath,
      usedCalloutPositions,
    );
    if (pillPos && durationLabel) {
      await addRouteCalloutMarker(
        routeData.id,
        pillPos,
        durationLabel,
        headwayMinutes,
        isActive,
        (id) => selectRouteFromMap(id, dotNetRef),
        true,
      );
    }
  }

  const activeCached = cachedTransitRoutes.get(activeRouteId)?.route;
  if (activeCached) {
    const { startPos, endPos } = getRouteEndpoints(activeCached, null, null);
    await createRouteEndpointMarkers(startPos, endPos);
  }

  if (fitViewport && routesData.length > 0 && !bounds.isEmpty()) {
    map.fitBounds(bounds);
  }
  syncRouteArrowAnimationTimer();
}

export async function drawMultipleRoutes(routesData, activeRouteId, dotNetRef) {
  await loadGoogleMaps();
  if (!map) throw new Error("Map not initialized.");
  await renderMultipleRoutes(routesData, activeRouteId, dotNetRef, true, false);
}

function updateRouteEndpointPositions(startPos, endPos) {
  const start = toLatLngLiteral(startPos);
  const end = toLatLngLiteral(endPos);
  if (!start || !end) return;
  for (const entry of routeEndpointMarkerEntries) {
    const targetPos = entry.kind === "end" ? end : start;
    try {
      if (typeof entry.marker?.setPosition === "function") {
        entry.marker.setPosition(targetPos);
      } else if (entry.marker) {
        entry.marker.position = targetPos;
      }
    } catch (_) {}
  }
  syncRouteEndpointUserOverlap();
}

export function setActiveRoute(routeId) {
  currentActiveRouteId = routeId;
  isRouteSelectionAnimated = true;

  routeOptionsMap.forEach((data, id) => {
    const isActive = id === routeId;
    for (const seg of data.segments || []) {
      seg.polyline.setOptions(isActive ? seg.activeOpts : seg.inactiveOpts);
      if (seg.casingPolyline) {
        seg.casingPolyline.setMap(isActive ? map : null);
      }
      if (seg.arrowPolyline) {
        if (isActive && seg.activeArrowOpts) {
          seg.activeArrowOpts.icons = buildRouteDirectionIconSequences(
            true,
            true,
          );
        }
        seg.arrowPolyline.setOptions(
          isActive ? seg.activeArrowOpts : seg.inactiveArrowOpts,
        );
        if (isActive) {
          animatedDirectionPolylines.set(seg.arrowPolyline, []);
        } else {
          animatedDirectionPolylines.delete(seg.arrowPolyline);
        }
      } else if (seg.hasDirectionArrows) {
        if (isActive) {
          animatedDirectionPolylines.set(seg.polyline, seg.baseIcons || []);
        } else {
          animatedDirectionPolylines.delete(seg.polyline);
        }
      }
    }
  });
  syncRouteArrowAnimationTimer();

  for (const entry of routeCalloutMarkers) {
    const isActive = entry.routeId === routeId;
    if (entry.pill) {
      entry.pill.className = isActive
        ? "route-callout-pill route-callout-pill--active"
        : "route-callout-pill";
    }
    if (entry.marker) {
      entry.marker.zIndex = isActive ? 200 : 50;
    }
  }

  const activeCached = cachedTransitRoutes.get(routeId)?.route;
  if (activeCached) {
    const { startPos, endPos } = getRouteEndpoints(activeCached, null, null);
    updateRouteEndpointPositions(startPos, endPos);
  }

  const activeRoute = routeOptionsMap.get(routeId);
  if (map && activeRoute?.bounds) {
    map.fitBounds(activeRoute.bounds);
  }
}

function getTransportMarker(location) {
  const type =
    typeof location.transportType === "string"
      ? location.transportType.trim().toLowerCase()
      : "";
  return Object.hasOwn(transportMarkerTypes, type)
    ? transportMarkerTypes[type]
    : unknownTransportMarker;
}

const SELECTED_VEHICLE_Z_INDEX = 1000;

function getVehicleMarkerKey(location) {
  const id = location?.vehicleId;
  if (id == null) return null;
  return location.providerName ? `${location.providerName}:${id}` : String(id);
}

function applyMarkerSelection(marker, isSelected) {
  if (!marker) return;
  if (typeof marker.setZIndex === "function") {
    marker.setZIndex(isSelected ? SELECTED_VEHICLE_Z_INDEX : undefined);
  } else {
    marker.zIndex = isSelected ? SELECTED_VEHICLE_Z_INDEX : null;
  }
  if (marker.content && marker.busData) {
    const heading = marker.headingState ? marker.headingState.heading : null;
    updateTransportMarkerElement(
      marker.content,
      marker.busData,
      heading,
      isSelected,
    );
  } else if (typeof marker.setLabel === "function" && marker.busData) {
    const markerType = getTransportMarker(marker.busData);
    marker.setLabel({
      text: marker.busData.icon || markerType.icon,
      fontSize: isSelected ? "28px" : "20px",
    });
  }
}

function selectVehicleMarker(markerKey, marker) {
  if (selectedVehicleKey && selectedVehicleKey !== markerKey) {
    applyMarkerSelection(activeMarkers[selectedVehicleKey], false);
  }
  selectedVehicleKey = markerKey;
  applyMarkerSelection(marker, true);
}

function clearSelectedVehicle() {
  const previousKey = selectedVehicleKey;
  selectedVehicleKey = null;
  if (!previousKey) return;
  const previousMarker = activeMarkers[previousKey];
  if (previousMarker) {
    applyMarkerSelection(previousMarker, false);
    if (currentInfoWindowAnchor === previousMarker) {
      infoWindow?.close();
      currentInfoWindowAnchor = null;
    }
  }
}

function updateTransportMarkerElement(
  element,
  location,
  heading,
  isSelected = false,
) {
  const markerType = getTransportMarker(location);
  const nextClassName = `transport-marker ${markerType.className}`;
  const nextIconText = location.icon || markerType.icon;
  const hasHeading = Number.isFinite(heading);
  const transform = hasHeading ? getIconHeadingTransform(heading) : null;
  const nextHeading = transform ? `${transform.heading}deg` : null;
  const nextTilt =
    transform && markerType.sideFacing ? `${transform.tilt}deg` : null;
  const nextScaleX =
    transform && markerType.sideFacing ? String(transform.scaleX) : null;
  const selected = Boolean(isSelected);

  const cache = element._renderCache;
  if (
    cache &&
    cache.className === nextClassName &&
    cache.iconText === nextIconText &&
    cache.hasHeading === hasHeading &&
    cache.isSelected === selected &&
    cache.heading === nextHeading &&
    cache.tilt === nextTilt &&
    cache.scaleX === nextScaleX
  ) {
    return;
  }

  let icon = element._iconEl || element.querySelector(".transport-marker-icon");
  if (!icon) {
    const arrow = document.createElement("span");
    arrow.className = "transport-marker-arrow";
    icon = document.createElement("span");
    icon.className = "transport-marker-icon";
    element.replaceChildren(arrow, icon);
  }
  element._iconEl = icon;

  const classChanged = !cache || cache.className !== nextClassName;
  if (classChanged) {
    element.className = nextClassName;
  }
  if (!cache || cache.iconText !== nextIconText) {
    icon.textContent = nextIconText;
  }
  if (classChanged || cache.hasHeading !== hasHeading) {
    element.classList.toggle("has-heading", hasHeading);
  }
  if (classChanged || cache.isSelected !== selected) {
    element.classList.toggle("transport-marker--selected", selected);
  }

  if (!cache || cache.heading !== nextHeading) {
    if (nextHeading !== null)
      element.style.setProperty("--heading", nextHeading);
    else element.style.removeProperty?.("--heading");
  }
  if (!cache || cache.tilt !== nextTilt) {
    if (nextTilt !== null) element.style.setProperty("--icon-tilt", nextTilt);
    else element.style.removeProperty?.("--icon-tilt");
  }
  if (!cache || cache.scaleX !== nextScaleX) {
    if (nextScaleX !== null)
      element.style.setProperty("--icon-scale-x", nextScaleX);
    else element.style.removeProperty?.("--icon-scale-x");
  }

  element._renderCache = {
    className: nextClassName,
    iconText: nextIconText,
    hasHeading,
    isSelected: selected,
    heading: nextHeading,
    tilt: nextTilt,
    scaleX: nextScaleX,
  };
}

let markerSyncSeq = 0;
export async function syncMarkers(locations) {
  if (!map || !infoWindow || hasAuthFailureForKey()) return;

  // Safety check for Blazor interop
  if (!locations || !Array.isArray(locations)) {
    console.warn("syncMarkers: locations is not an array", locations);
    return;
  }

  const currentMapSeq = mapInitSeq;
  const currentMarkerSeq = ++markerSyncSeq;
  try {
    await loadGoogleMaps();
    const { AdvancedMarkerElement } = await google.maps.importLibrary("marker");
    if (!map || !infoWindow || currentMapSeq !== mapInitSeq || currentMarkerSeq !== markerSyncSeq) return;
    const currentIds = new Set();

    for (const loc of locations) {
      const id = loc.vehicleId;
      if (
        id == null ||
        !Number.isFinite(loc.lat) ||
        !Number.isFinite(loc.lng)
      ) {
        console.debug("syncMarkers: skipping invalid vehicle location", loc);
        continue;
      }
      const markerKey = getVehicleMarkerKey(loc);
      currentIds.add(markerKey);
      const isSelected = markerKey === selectedVehicleKey;

      const speedKmh = (loc.speed || 0) * 3.6;
      loc.displaySpeed = speedKmh > 0 ? Math.round(speedKmh) : "-";
      const routeLabel = loc.routeShortName || loc.routeId;
      const estimatedSuffix = loc.isEstimated ? " (Estimated)" : "";
      const title = `Route ${routeLabel || "Unknown"} - ${id}${estimatedSuffix}`;

      if (activeMarkers[markerKey]) {
        const marker = activeMarkers[markerKey];
        try {
          const previous = marker.busData;
          if (!isSameVehicleSnapshot(previous, loc)) {
            if (typeof marker.setPosition === "function") {
              marker.setPosition({ lat: loc.lat, lng: loc.lng });
              if (typeof marker.setTitle === "function") marker.setTitle(title);
            } else {
              if (
                !previous ||
                previous.lat !== loc.lat ||
                previous.lng !== loc.lng
              ) {
                marker.position = { lat: loc.lat, lng: loc.lng };
              }
              if (marker.title !== title) {
                marker.title = title;
              }
              marker.headingState = resolveVehicleHeading(
                marker.headingState,
                loc,
              );
              if (marker.content) {
                updateTransportMarkerElement(
                  marker.content,
                  loc,
                  marker.headingState.heading,
                  isSelected,
                );
              }
            }
            marker.busData = loc;
          }
        } catch (updateErr) {
          console.warn(
            "syncMarkers: failed to update marker position:",
            markerKey,
            updateErr,
          );
        }
      } else {
        const pos = { lat: loc.lat, lng: loc.lng };
        let marker = null;
        const toggleInfoWindow = () => {
          const currentKey = getVehicleMarkerKey(marker.busData);
          if (
            currentInfoWindowAnchor === marker ||
            (currentKey !== null && selectedVehicleKey === currentKey)
          ) {
            infoWindow.close();
            currentInfoWindowAnchor = null;
            activeStaticStopFeature = null;
            clearSelectedVehicle();
            notifyVehicleDeselected(marker.busData);
            return;
          }
          selectVehicleMarker(currentKey, marker);
          infoWindow.setContent(buildVehicleInfoContent(id, marker.busData));
          infoWindow.open({ anchor: marker, map });
          currentInfoWindowAnchor = marker;
          activeStaticStopFeature = null;
          notifyVehicleSelected(marker.busData);
        };

        const baseMarkerOpts = { position: pos, map, title };
        if (isSelected) baseMarkerOpts.zIndex = SELECTED_VEHICLE_Z_INDEX;

        marker = createMarkerWithFallback(
          () => {
            const headingState = resolveVehicleHeading(null, loc);
            const el = document.createElement("div");
            updateTransportMarkerElement(
              el,
              loc,
              headingState.heading,
              isSelected,
            );
            el.style.fontSize = "28px";

            const advanced = new AdvancedMarkerElement({
              ...baseMarkerOpts,
              content: el,
              gmpClickable: true,
            });

            advanced.busData = loc;
            advanced.headingState = headingState;
            addAdvancedMarkerEventListener(
              advanced,
              "gmp-click",
              toggleInfoWindow,
            );
            return advanced;
          },
          // Attempt fallback to google.maps.Marker when AdvancedMarkerElement fails
          () => {
            const markerType = getTransportMarker(loc);
            const legacy = new google.maps.Marker({
              ...baseMarkerOpts,
              label: {
                text: loc.icon || markerType.icon,
                fontSize: isSelected ? "28px" : "20px",
              },
            });
            legacy.busData = loc;
            legacy.addListener("click", toggleInfoWindow);
            return legacy;
          },
          null,
          "syncMarkers: both AdvancedMarkerElement and fallback failed:",
        );
        if (marker) activeMarkers[markerKey] = marker;
      }
    }

    // Remove markers absent from the latest complete provider snapshot.
    for (const id in activeMarkers) {
      if (!currentIds.has(id)) {
        removeAdvancedMarker(activeMarkers[id]);
        delete activeMarkers[id];
      }
    }
  } catch (err) {
    console.error("syncMarkers internal error:", err);
  }
}

function getVehicleRouteArgs(busData) {
  if (!activeDotNetHelper || !busData) return null;
  const providerName =
    typeof busData.providerName === "string" ? busData.providerName : "";
  const routeId = typeof busData.routeId === "string" ? busData.routeId : "";
  const routeShortName =
    typeof busData.routeShortName === "string" ? busData.routeShortName : "";
  if (!providerName || (!routeId && !routeShortName)) return null;
  return { providerName, routeId, routeShortName };
}

function notifyVehicleSelected(busData) {
  const args = getVehicleRouteArgs(busData);
  if (!args) return;
  activeDotNetHelper
    .invokeMethodAsync(
      "OnVehicleSelected",
      args.providerName,
      args.routeId,
      args.routeShortName,
    )
    .catch((error) => console.error("Vehicle route selection failed:", error));
}

function notifyVehicleDeselected(busData) {
  const args = getVehicleRouteArgs(busData);
  if (!args) return;
  activeDotNetHelper
    .invokeMethodAsync("OnVehicleDeselected", args.providerName)
    .catch((error) =>
      console.error("Vehicle route deselection failed:", error),
    );
}

function buildVehicleInfoContent(id, location) {
  const content = document.createElement("div");
  content.className = "bus-info-window";

  const header = document.createElement("div");
  header.className = "bus-info-header";
  header.textContent = `${getTransportMarker(location).label} ${id}`;
  content.appendChild(header);

  appendBusInfoRow(
    content,
    "Route",
    location.routeShortName || location.routeId || "N/A",
  );
  if (location.isEstimated) {
    appendBusInfoRow(content, "Status", "Estimated (schedule)");
  }
  appendBusInfoRow(
    content,
    "Speed",
    `${location.displaySpeed}${location.displaySpeed === "-" ? "" : " km/h"}`,
  );
  appendBusInfoRow(
    content,
    "Updated",
    new Date(location.timestamp * 1000).toLocaleTimeString(undefined, {
      timeZone: displayTimeZone,
    }),
  );

  return content;
}

const STOP_PROPERTY_LABELS = {
  stop_id: "Stop ID",
  stop_code: "Code",
  route_short_name: "Route",
  route_id: "Route",
  arrival_times: "Arrival Times",
  stop_sequence: "Sequence",
  platform_code: "Platform",
  stop_desc: "Description",
  zone_id: "Zone",
  message: "Message",
};

const STOP_PROPERTY_ORDER = Object.keys(STOP_PROPERTY_LABELS);

function extractFeatureProperties(feature) {
  const props = Object.create(null);
  if (typeof feature?.forEachProperty === "function") {
    feature.forEachProperty((value, key) => {
      if (key) props[key] = value;
    });
    return props;
  }
  for (const key of [
    "stop_name",
    "frequency_arrivals",
    ...STOP_PROPERTY_ORDER,
  ]) {
    const value = feature?.getProperty?.(key);
    if (value !== undefined) props[key] = value;
  }
  return props;
}

function formatStopPropertyLabel(key) {
  if (Object.hasOwn(STOP_PROPERTY_LABELS, key)) {
    return STOP_PROPERTY_LABELS[key];
  }
  return String(key)
    .replace(/[_-]+/g, " ")
    .replace(/\b\w/g, (ch) => ch.toUpperCase());
}

function formatStopPropertyValue(value) {
  if (value === null || value === undefined) return "";
  if (typeof value === "string") return value.trim();
  if (typeof value === "number" || typeof value === "boolean") {
    return String(value);
  }
  if (Array.isArray(value)) {
    return value
      .map((item) => formatStopPropertyValue(item))
      .filter(Boolean)
      .join(", ");
  }
  try {
    return JSON.stringify(value);
  } catch (_) {
    return String(value);
  }
}

const STOP_TIME_INLINE_LIMIT = 4;
const STOP_TIME_NEXT_LIMIT = 4;
const MAX_FREQUENCY_EXPANSION_STEPS = 2000;
let stopTabGroupSeq = 0;

function recordStopTimeEntry(unique, seconds, departureSeconds = seconds) {
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  const display = `${String(hours).padStart(2, "0")}:${String(minutes).padStart(2, "0")}`;
  const validDeparture =
    Number.isFinite(departureSeconds) && departureSeconds > seconds
      ? departureSeconds
      : seconds;
  const existing = unique.get(display);
  if (!existing) {
    unique.set(display, { seconds, departureSeconds: validDeparture, display });
    return;
  }
  if (seconds < existing.seconds) {
    existing.seconds = seconds;
  }
  if (validDeparture > existing.departureSeconds) {
    existing.departureSeconds = validDeparture;
  }
}

function sortStopTimeEntries(unique) {
  return [...unique.values()].sort(
    (a, b) => a.seconds - b.seconds || a.display.localeCompare(b.display),
  );
}

function expandFrequencyWindows(windows) {
  if (!Array.isArray(windows) || windows.length === 0) return [];
  const unique = new Map();
  for (const w of windows) {
    const start = Number(w?.start);
    const end = Number(w?.end);
    const headway = Number(w?.headway);
    if (
      !Number.isFinite(start) ||
      !Number.isFinite(end) ||
      !Number.isFinite(headway) ||
      headway <= 0 ||
      end < start ||
      (end > start && (end - start) / headway > MAX_FREQUENCY_EXPANSION_STEPS)
    ) {
      continue;
    }
    const dwell =
      Number.isFinite(Number(w?.dwell)) && Number(w.dwell) > 0
        ? Number(w.dwell)
        : 0;
    for (let secs = start; secs <= end; secs += headway) {
      recordStopTimeEntry(unique, secs, secs + dwell);
    }
  }
  return sortStopTimeEntries(unique);
}

function expandFrequencyGroups(windows) {
  if (!Array.isArray(windows) || windows.length === 0) return [];

  const buckets = new Map();
  for (const w of windows) {
    if (!w || typeof w !== "object") continue;
    const direction =
      typeof w.direction === "number" && Number.isFinite(w.direction)
        ? w.direction
        : null;
    const endpoint = typeof w.endpoint === "string" ? w.endpoint.trim() : "";
    const isTerminus = w.is_terminus === true;
    const key = `${isTerminus ? "1" : "0"}|${direction ?? ""}|${endpoint}`;
    let bucket = buckets.get(key);
    if (!bucket) {
      bucket = { direction, endpoint, isTerminus, windows: [] };
      buckets.set(key, bucket);
    }
    bucket.windows.push(w);
  }

  const groups = [];
  for (const bucket of buckets.values()) {
    const entries = expandFrequencyWindows(bucket.windows);
    if (entries.length === 0) continue;
    groups.push({
      direction: bucket.direction,
      endpoint: bucket.endpoint,
      isTerminus: bucket.isTerminus,
      entries,
    });
  }

  groups.sort(
    (a, b) =>
      Number(a.isTerminus) - Number(b.isTerminus) ||
      (a.direction ?? Number.MAX_SAFE_INTEGER) -
        (b.direction ?? Number.MAX_SAFE_INTEGER) ||
      a.endpoint.localeCompare(b.endpoint),
  );
  return groups;
}

function formatDirectionGroupLabels(group) {
  const dirNumber =
    group.direction !== null ? String(group.direction + 1) : "All";
  if (group.isTerminus) {
    return group.endpoint
      ? { prefix: "Terminus \u00b7 From", name: group.endpoint }
      : {
          prefix: "Terminus",
          name: group.direction !== null ? `Direction ${dirNumber}` : "All",
        };
  }
  return group.endpoint
    ? { prefix: "Towards", name: group.endpoint }
    : { prefix: "Direction", name: dirNumber };
}

function splitStopTimeTokens(rawValue) {
  return (
    Array.isArray(rawValue)
      ? rawValue.flatMap((item) =>
          typeof item === "string"
            ? item.split(",")
            : [formatStopPropertyValue(item)],
        )
      : typeof rawValue === "string"
        ? rawValue.split(",")
        : []
  )
    .map((raw) => String(raw ?? "").trim())
    .filter(Boolean);
}

function parseStopTimeToken(token) {
  const match = token.match(/^(\d{1,2}):(\d{2})(?::(\d{2}))?$/);
  if (!match) return null;
  const hours = Number(match[1]);
  const minutes = Number(match[2]);
  const secs = match[3] ? Number(match[3]) : 0;
  if (minutes >= 60 || secs >= 60) return null;
  return hours * 3600 + minutes * 60 + secs;
}

function parseStopTimeList(rawValue, rawDeparturesValue = null) {
  const arrivalTokens = splitStopTimeTokens(rawValue);
  const departureTokens = splitStopTimeTokens(rawDeparturesValue);
  const primaryTokens =
    arrivalTokens.length > 0 ? arrivalTokens : departureTokens;
  const alignedDepartures =
    arrivalTokens.length > 0 && departureTokens.length === arrivalTokens.length
      ? departureTokens
      : null;

  const unique = new Map();
  for (let i = 0; i < primaryTokens.length; i++) {
    const token = primaryTokens[i];
    const parsedSeconds = parseStopTimeToken(token);
    if (parsedSeconds !== null) {
      const parsedDepSeconds = alignedDepartures
        ? parseStopTimeToken(alignedDepartures[i])
        : null;
      recordStopTimeEntry(
        unique,
        parsedSeconds,
        parsedDepSeconds ?? parsedSeconds,
      );
    } else if (!unique.has(token)) {
      unique.set(token, {
        seconds: Number.POSITIVE_INFINITY,
        departureSeconds: Number.POSITIVE_INFINITY,
        display: token,
      });
    }
  }

  return sortStopTimeEntries(unique);
}

function getCurrentTimeOfDaySeconds(now = new Date()) {
  try {
    const parts = new Intl.DateTimeFormat("en-GB", {
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      hourCycle: "h23",
      timeZone: displayTimeZone || undefined,
    }).formatToParts(now);
    const hour = Number(parts.find((p) => p.type === "hour")?.value ?? 0);
    const minute = Number(parts.find((p) => p.type === "minute")?.value ?? 0);
    const second = Number(parts.find((p) => p.type === "second")?.value ?? 0);
    return hour * 3600 + minute * 60 + second;
  } catch (_) {
    return now.getHours() * 3600 + now.getMinutes() * 60 + now.getSeconds();
  }
}

function createStopTimeGrid(entries, nextDisplay, scrollable = false) {
  const grid = document.createElement("div");
  grid.className = scrollable
    ? "bus-info-time-grid bus-info-time-grid--scrollable"
    : "bus-info-time-grid";
  for (const entry of entries) {
    const pill = document.createElement("span");
    pill.className =
      entry.display === nextDisplay
        ? "bus-info-time-pill is-next"
        : "bus-info-time-pill";
    pill.textContent = entry.display;
    grid.appendChild(pill);
  }
  return grid;
}

function appendStopScheduleEntries(container, entries, nowSeconds) {
  const upcoming = entries.filter((entry) => {
    const cutoff = Number.isFinite(entry.departureSeconds)
      ? entry.departureSeconds
      : entry.seconds;
    return Number.isFinite(cutoff) && cutoff >= nowSeconds;
  });
  const nextDisplay = upcoming[0]?.display ?? null;

  if (entries.length <= STOP_TIME_INLINE_LIMIT) {
    container.appendChild(createStopTimeGrid(entries, nextDisplay, false));
    return;
  }

  const nextRow = document.createElement("div");
  nextRow.className = "bus-info-next-row";
  const nextLabel = document.createElement("span");
  nextLabel.className = "bus-info-next-label";
  nextLabel.textContent = "Next";
  nextRow.appendChild(nextLabel);

  if (upcoming.length > 0) {
    nextRow.appendChild(
      createStopTimeGrid(
        upcoming.slice(0, STOP_TIME_NEXT_LIMIT),
        nextDisplay,
        false,
      ),
    );
  } else {
    const empty = document.createElement("span");
    empty.className = "bus-info-time-empty";
    empty.textContent = "None left today";
    nextRow.appendChild(empty);
  }
  container.appendChild(nextRow);

  const details = document.createElement("details");
  details.className = "bus-info-schedule-details";
  const summary = document.createElement("summary");
  summary.className = "bus-info-schedule-summary";
  summary.textContent = `All ${entries.length} times (${entries[0].display} \u2013 ${entries[entries.length - 1].display})`;
  details.appendChild(summary);
  details.appendChild(createStopTimeGrid(entries, nextDisplay, true));
  container.appendChild(details);
}

function appendStopScheduleBlock(container, label, groups, nowSeconds) {
  const block = document.createElement("div");
  block.className = "bus-info-schedule";

  const heading = document.createElement("b");
  heading.className = "bus-info-schedule-label";
  heading.textContent = label;
  block.appendChild(heading);

  if (groups.length === 1) {
    const group = groups[0];
    if (group.endpoint || group.isTerminus) {
      const { prefix, name } = formatDirectionGroupLabels(group);
      const note = document.createElement("div");
      note.className = group.isTerminus
        ? "bus-info-direction-note is-terminus"
        : "bus-info-direction-note";
      note.textContent = `${prefix} ${name}`;
      block.appendChild(note);
    }
    appendStopScheduleEntries(block, group.entries, nowSeconds);
    container.appendChild(block);
    return;
  }

  const tabGroupId = ++stopTabGroupSeq;
  const tabList = document.createElement("div");
  tabList.className = "bus-info-dir-tabs";
  tabList.setAttribute("role", "tablist");
  tabList.setAttribute("aria-label", "Direction");

  const tabs = [];
  const panels = [];
  const selectTab = (activeIdx, moveFocus = false) => {
    tabs.forEach((tab, idx) => {
      const active = idx === activeIdx;
      tab.classList.toggle("is-active", active);
      tab.setAttribute("aria-selected", active ? "true" : "false");
      tab.tabIndex = active ? 0 : -1;
      if (active && moveFocus && typeof tab.focus === "function") {
        tab.focus();
      }
    });
    panels.forEach((panel, idx) => {
      panel.hidden = idx !== activeIdx;
    });
  };

  groups.forEach((group, idx) => {
    const tabId = `stop-dir-tab-${tabGroupId}-${idx}`;
    const panelId = `stop-dir-panel-${tabGroupId}-${idx}`;
    const { prefix, name } = formatDirectionGroupLabels(group);
    const tab = document.createElement("button");
    tab.type = "button";
    tab.id = tabId;
    tab.className = group.isTerminus
      ? "bus-info-dir-tab is-terminus"
      : "bus-info-dir-tab";
    tab.setAttribute("role", "tab");
    tab.setAttribute("aria-controls", panelId);

    const prefixEl = document.createElement("span");
    prefixEl.className = "bus-info-dir-tab-prefix";
    prefixEl.textContent = prefix;

    const nameEl = document.createElement("span");
    nameEl.className = "bus-info-dir-tab-name";
    nameEl.textContent = name;

    tab.append(prefixEl, nameEl);
    tab.addEventListener("click", () => selectTab(idx));
    tab.addEventListener("keydown", (event) => {
      let nextIdx = null;
      if (event.key === "ArrowRight") nextIdx = (idx + 1) % tabs.length;
      else if (event.key === "ArrowLeft")
        nextIdx = (idx - 1 + tabs.length) % tabs.length;
      else if (event.key === "Home") nextIdx = 0;
      else if (event.key === "End") nextIdx = tabs.length - 1;
      if (nextIdx !== null) {
        event.preventDefault?.();
        selectTab(nextIdx, true);
      }
    });
    tabList.appendChild(tab);
    tabs.push(tab);

    const panel = document.createElement("div");
    panel.id = panelId;
    panel.className = "bus-info-dir-panel";
    panel.setAttribute("role", "tabpanel");
    panel.setAttribute("aria-labelledby", tabId);
    appendStopScheduleEntries(panel, group.entries, nowSeconds);
    panels.push(panel);
  });

  block.appendChild(tabList);
  for (const panel of panels) {
    block.appendChild(panel);
  }
  selectTab(0);
  container.appendChild(block);
}

function buildStopInfoContent(feature) {
  const props = extractFeatureProperties(feature);
  const stopName = formatStopPropertyValue(props.stop_name);
  const stopId = formatStopPropertyValue(props.stop_id);

  const content = document.createElement("div");
  content.className = "bus-info-window";

  const header = document.createElement("div");
  header.className = "bus-info-header";
  header.textContent = stopName || stopId || "Stop";
  content.appendChild(header);

  const routeShortName = formatStopPropertyValue(props.route_short_name);
  const expandedGroups = expandFrequencyGroups(props.frequency_arrivals);
  let arrivalGroups = expandedGroups;
  if (arrivalGroups.length === 0) {
    const fallbackEntries = parseStopTimeList(
      props.arrival_times,
      props.departure_times,
    );
    if (fallbackEntries.length > 0) {
      arrivalGroups = [
        { direction: null, endpoint: "", isTerminus: false, entries: fallbackEntries },
      ];
    }
  }
  const nowSeconds =
    arrivalGroups.length > 0 ? getCurrentTimeOfDaySeconds() : 0;

  const seen = new Set([
    "kind",
    "stop_name",
    "trip_ids",
    "departure_times",
    "frequency_arrivals",
  ]);
  const orderedKeys = [
    ...STOP_PROPERTY_ORDER.filter(
      (key) =>
        Object.hasOwn(props, key) ||
        (key === "arrival_times" && arrivalGroups.length > 0),
    ),
    ...Object.keys(props).filter(
      (key) => !seen.has(key) && !STOP_PROPERTY_ORDER.includes(key),
    ),
  ];

  const appendBusynessIfAvailable = () => {
    if (!stopId) return;
    const busynessIndex = activeStaticRouteState?.busynessIndex;
    if (!busynessIndex?.enabled) return;
    const stationBusyness = busynessIndex.stationsByStopId?.get(stopId.toUpperCase());
    if (stationBusyness) {
      appendStopBusynessBlock(
        content,
        stationBusyness,
        busynessIndex.segmentsByStopId?.get(stopId.toUpperCase()) || [],
        busynessIndex,
        busynessIndex.labels,
      );
    }
  };

  for (const key of orderedKeys) {
    if (seen.has(key)) continue;
    seen.add(key);
    if (key === "arrival_times") {
      appendBusynessIfAvailable();
      if (arrivalGroups.length > 0) {
        appendStopScheduleBlock(
          content,
          formatStopPropertyLabel(key),
          arrivalGroups,
          nowSeconds,
        );
      }
      continue;
    }
    const formattedValue = formatStopPropertyValue(props[key]);
    if (!formattedValue) continue;
    if (
      key === "route_id" &&
      routeShortName &&
      formattedValue === routeShortName
    ) {
      continue;
    }
    const label =
      key === "route_id" && routeShortName
        ? "Route ID"
        : formatStopPropertyLabel(key);
    appendBusInfoRow(content, label, formattedValue);
  }

  if (!orderedKeys.includes("arrival_times")) {
    appendBusynessIfAvailable();
  }

  return content;
}

function appendBusInfoRow(container, label, value) {
  const row = document.createElement("div");
  row.className = "bus-info-item";

  const heading = document.createElement("b");
  heading.textContent = label;
  const text = document.createElement("span");
  text.textContent = value;

  row.append(heading, text);
  container.appendChild(row);
}
export function cleanupMap() {
  mapInitSeq++;
  mapThemeSeq++;
  mapElementId = null;
  lastMapCenter = null;
  mapWeather.cleanup(map);
  clearStaticRoute();
  clearRoute();
  activeDotNetHelper = null;
  if (staticRouteLayer) {
    try {
      window.google?.maps?.event?.clearInstanceListeners?.(staticRouteLayer);
    } catch (_) {}
    staticRouteLayer.setMap(null);
    staticRouteLayer = null;
  }
  if (transitLayer) {
    transitLayer.setMap(null);
    transitLayer = null;
  }
  for (const id in activeMarkers) {
    removeAdvancedMarker(activeMarkers[id]);
    delete activeMarkers[id];
  }

  if (infoWindow) {
    infoWindow.close();
    infoWindow = null;
  }
  markerSyncSeq++;
  routeRenderSeq++;
  currentInfoWindowAnchor = null;
  activeStaticStopFeature = null;
  if (userMarker) {
    removeAdvancedMarker(userMarker);
    userMarker = null;
  }
  userMarkerContent = null;
  userMarkerState = {
    pinned: false,
    labels: { ...DEFAULT_USER_MARKER_LABELS },
  };
  pendingUserPosition = null;
  if (map) {
    try {
      window.google?.maps?.event?.clearInstanceListeners?.(map);
    } catch (_) {}
    map = null;
  }

  // Fallback clear all autocompletes
  for (const id of new Set([
    ...Object.keys(autocompletes),
    ...Object.keys(autocompleteConfigs),
  ])) {
    disposeAutocomplete(id);
  }
}

/**
 * Properly disposes of an autocomplete widget and its event listeners
 * to prevent detached DOM memory leaks.
 */
export function disposeAutocomplete(elementId) {
  delete autocompleteInitSeq[elementId];
  delete autocompleteConfigs[elementId];
  delete pendingAutocompleteValues[elementId];
  delete selectedPlaceLocations[elementId];
  if (autocompletes[elementId]) {
    const widget = autocompletes[elementId];
    // By removing the widget from the DOM and deleting the reference,
    // the browser GC will clean it up along with any attached 'gmp-select' listeners.
    if (widget && widget.parentNode) {
      widget.parentNode.removeChild(widget);
    }
    delete autocompletes[elementId];
  }
}
