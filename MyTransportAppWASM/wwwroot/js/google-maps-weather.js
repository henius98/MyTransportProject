import { toLatLngLiteral } from "./google-maps-geo.js";
import { applyEndpointWeatherBadge } from "./google-maps-dom.js";

const VIEWPORT_WEATHER_DEBOUNCE_MS = 800;
const DEFAULT_WEATHER_TILE_OPACITY = 0.85;

export function buildWeatherTileUrl(template, coord, zoom) {
  if (!template || !coord || !Number.isInteger(zoom) || zoom < 0 || zoom > 19) {
    return null;
  }
  const scale = 2 ** zoom;
  if (!Number.isFinite(coord.x) || !Number.isFinite(coord.y)) {
    return null;
  }
  if (coord.y < 0 || coord.y >= scale) {
    return null;
  }
  const normalizedX = ((Math.trunc(coord.x) % scale) + scale) % scale;
  const normalizedY = Math.trunc(coord.y);
  return template
    .replace("{z}", String(zoom))
    .replace("{x}", String(normalizedX))
    .replace("{y}", String(normalizedY));
}

export function combineRoundTripWeatherBadge(startBadge, endBadge) {
  if (!startBadge) return endBadge;
  if (!endBadge) return startBadge;
  const startPart = [startBadge.iconText, startBadge.tempText]
    .filter(Boolean)
    .join(" ");
  const endPart = [endBadge.iconText, endBadge.tempText]
    .filter(Boolean)
    .join(" ");
  const ariaLabel = [startBadge.ariaLabel, endBadge.ariaLabel]
    .filter(Boolean)
    .join("; ");
  return {
    iconText: "",
    tempText: `${startPart} → ${endPart}`,
    rainText: null,
    ariaLabel,
  };
}

export function createMapWeatherController({
  getMap,
  getDotNetHelper,
  getImageMapTypeCtor,
  getEndpointEntries,
}) {
  let viewportWeatherReportingEnabled = false;
  let viewportIdleListener = null;
  let viewportIdleTimerId = null;
  let weatherTileLayer = null;
  let weatherTileUrlTemplate = null;
  let weatherTileOpacity = DEFAULT_WEATHER_TILE_OPACITY;
  let routeEndpointWeatherState = { startBadge: null, endBadge: null };

  function clearViewportIdleTimer() {
    if (viewportIdleTimerId !== null) {
      clearTimeout(viewportIdleTimerId);
      viewportIdleTimerId = null;
    }
  }

  function emitCurrentMapViewport() {
    const targetMap = getMap();
    const dotNetHelper = getDotNetHelper();
    if (!viewportWeatherReportingEnabled || !targetMap || !dotNetHelper) return;
    const center = toLatLngLiteral(targetMap.getCenter?.());
    if (!center) return;

    dotNetHelper
      .invokeMethodAsync("OnMapViewportIdle", center.lat, center.lng)
      ?.catch(() => {});
  }

  function detachViewportIdleListener() {
    clearViewportIdleTimer();
    if (viewportIdleListener) {
      try {
        if (typeof viewportIdleListener.remove === "function") {
          viewportIdleListener.remove();
        } else {
          window.google?.maps?.event?.removeListener?.(viewportIdleListener);
        }
      } catch (_) {}
      viewportIdleListener = null;
    }
  }

  function bindViewportIdleListener(targetMap = getMap()) {
    detachViewportIdleListener();
    if (!viewportWeatherReportingEnabled || !targetMap) return;
    viewportIdleListener = targetMap.addListener("idle", () => {
      if (!viewportWeatherReportingEnabled) return;
      clearViewportIdleTimer();
      viewportIdleTimerId = setTimeout(() => {
        viewportIdleTimerId = null;
        emitCurrentMapViewport();
      }, VIEWPORT_WEATHER_DEBOUNCE_MS);
    });
  }

  function setViewportWeatherReporting(enabled) {
    viewportWeatherReportingEnabled = Boolean(enabled);
    if (!viewportWeatherReportingEnabled) {
      detachViewportIdleListener();
      return;
    }
    const targetMap = getMap();
    if (targetMap) {
      bindViewportIdleListener(targetMap);
      emitCurrentMapViewport();
    }
  }

  function attachOnMapInit(targetMap) {
    syncWeatherTileLayer(targetMap);
    if (viewportWeatherReportingEnabled) {
      bindViewportIdleListener(targetMap);
      emitCurrentMapViewport();
    }
  }

  function detachWeatherTileLayer(targetMap = getMap()) {
    const overlays = targetMap?.overlayMapTypes;
    if (overlays && weatherTileLayer) {
      if (
        typeof overlays.getLength === "function" &&
        typeof overlays.getAt === "function" &&
        typeof overlays.removeAt === "function"
      ) {
        for (let i = overlays.getLength() - 1; i >= 0; i--) {
          if (overlays.getAt(i) === weatherTileLayer) {
            overlays.removeAt(i);
          }
        }
      } else if (Array.isArray(overlays)) {
        for (let i = overlays.length - 1; i >= 0; i--) {
          if (overlays[i] === weatherTileLayer) {
            overlays.splice(i, 1);
          }
        }
      }
    }
    weatherTileLayer = null;
  }

  function syncWeatherTileLayer(targetMap = getMap()) {
    detachWeatherTileLayer(targetMap);
    if (!targetMap || !weatherTileUrlTemplate) {
      return;
    }
    const overlays = targetMap.overlayMapTypes;
    if (!overlays || typeof overlays.push !== "function") {
      return;
    }
    const ImageMapTypeCtor =
      getImageMapTypeCtor() ||
      globalThis.window?.google?.maps?.ImageMapType ||
      globalThis.google?.maps?.ImageMapType;
    if (typeof ImageMapTypeCtor !== "function") {
      return;
    }
    const SizeCtor =
      globalThis.window?.google?.maps?.Size || globalThis.google?.maps?.Size;
    const tileSize =
      typeof SizeCtor === "function"
        ? new SizeCtor(256, 256)
        : { width: 256, height: 256 };
    const template = weatherTileUrlTemplate;
    weatherTileLayer = new ImageMapTypeCtor({
      name: "WeatherRadar",
      tileSize,
      opacity: weatherTileOpacity,
      minZoom: 0,
      maxZoom: 19,
      getTileUrl: (coord, zoom) => buildWeatherTileUrl(template, coord, zoom),
    });
    overlays.push(weatherTileLayer);
  }

  function setWeatherTileOverlay(
    tileUrlTemplate,
    opacity = DEFAULT_WEATHER_TILE_OPACITY,
  ) {
    const nextTemplate =
      typeof tileUrlTemplate === "string" && tileUrlTemplate.trim()
        ? tileUrlTemplate.trim()
        : null;
    const nextOpacity = Number.isFinite(opacity)
      ? Math.min(1, Math.max(0, opacity))
      : DEFAULT_WEATHER_TILE_OPACITY;
    const targetMap = getMap();
    if (
      nextTemplate === weatherTileUrlTemplate &&
      nextOpacity === weatherTileOpacity &&
      Boolean(weatherTileLayer) === Boolean(targetMap && nextTemplate)
    ) {
      return;
    }
    weatherTileUrlTemplate = nextTemplate;
    weatherTileOpacity = nextOpacity;
    syncWeatherTileLayer(targetMap);
  }

  function syncRouteEndpointWeatherBadges() {
    for (const entry of getEndpointEntries()) {
      const content = entry.marker?.content;
      if (!content) continue;
      if (entry.kind === "start") {
        applyEndpointWeatherBadge(content, routeEndpointWeatherState.startBadge);
      } else if (entry.kind === "end") {
        applyEndpointWeatherBadge(content, routeEndpointWeatherState.endBadge);
      } else if (entry.kind === "both") {
        applyEndpointWeatherBadge(
          content,
          combineRoundTripWeatherBadge(
            routeEndpointWeatherState.startBadge,
            routeEndpointWeatherState.endBadge,
          ),
        );
      }
    }
  }

  function setRouteEndpointWeather(startBadge, endBadge) {
    routeEndpointWeatherState = {
      startBadge: startBadge || null,
      endBadge: endBadge || null,
    };
    syncRouteEndpointWeatherBadges();
  }

  function clearRouteEndpointWeather() {
    routeEndpointWeatherState = { startBadge: null, endBadge: null };
  }

  function cleanup(targetMap = getMap()) {
    viewportWeatherReportingEnabled = false;
    detachViewportIdleListener();
    weatherTileUrlTemplate = null;
    weatherTileOpacity = DEFAULT_WEATHER_TILE_OPACITY;
    detachWeatherTileLayer(targetMap);
    clearRouteEndpointWeather();
  }

  return {
    attachOnMapInit,
    bindViewportIdleListener,
    setViewportWeatherReporting,
    detachWeatherTileLayer,
    syncWeatherTileLayer,
    setWeatherTileOverlay,
    syncRouteEndpointWeatherBadges,
    setRouteEndpointWeather,
    clearRouteEndpointWeather,
    cleanup,
  };
}
