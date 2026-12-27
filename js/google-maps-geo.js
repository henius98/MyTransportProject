const MIN_HEADING_MOVEMENT_METERS = 15;
const EARTH_RADIUS_METERS = 6371000;
const DEG_TO_RAD = Math.PI / 180;

export function toLatLngLiteral(pos) {
  if (!pos) return null;
  const lat = typeof pos.lat === "function" ? pos.lat() : pos.lat;
  const lng = typeof pos.lng === "function" ? pos.lng() : pos.lng;
  const numLat = Number(lat);
  const numLng = Number(lng);
  return Number.isFinite(numLat) && Number.isFinite(numLng)
    ? { lat: numLat, lng: numLng }
    : null;
}

export function normalizeRoutesTravelMode(mode) {
  const m = (mode || "").toUpperCase();
  if (m === "DRIVING" || m === "DRIVE") return "DRIVING";
  if (m === "WALKING" || m === "WALK") return "WALKING";
  if (m === "BICYCLING" || m === "BICYCLE") return "BICYCLING";
  if (m === "TRANSIT") return "TRANSIT";
  return m || "TRANSIT";
}

export function normalizeHexColor(color, fallback = "#1a73e8") {
  if (typeof color !== "string") return fallback;
  const trimmed = color.trim();
  if (/^#[0-9a-fA-F]{6}$/.test(trimmed)) return trimmed;
  if (/^[0-9a-fA-F]{6}$/.test(trimmed)) return `#${trimmed}`;
  return fallback;
}

export function toValidDate(value) {
  if (!value) return null;
  const ms =
    typeof value.getTime === "function"
      ? value.getTime()
      : new Date(value).getTime();
  return Number.isFinite(ms) ? new Date(ms) : null;
}

export function formatDurationLabel(durationSeconds) {
  const totalMins = Math.max(1, Math.round((durationSeconds || 0) / 60));
  if (totalMins < 60) return `${totalMins} min`;
  const hours = Math.floor(totalMins / 60);
  const mins = totalMins % 60;
  return mins > 0 ? `${hours} hr ${mins} min` : `${hours} hr`;
}

export function distanceMeters(from, to) {
  // Equirectangular approximation is accurate enough for poll-to-poll distances.
  const x =
    (to.lng - from.lng) *
    DEG_TO_RAD *
    Math.cos(((from.lat + to.lat) / 2) * DEG_TO_RAD);
  const y = (to.lat - from.lat) * DEG_TO_RAD;
  return Math.hypot(x, y) * EARTH_RADIUS_METERS;
}

export function headingDegrees(from, to) {
  const lat1 = from.lat * DEG_TO_RAD;
  const lat2 = to.lat * DEG_TO_RAD;
  const dLng = (to.lng - from.lng) * DEG_TO_RAD;
  const y = Math.sin(dLng) * Math.cos(lat2);
  const x =
    Math.cos(lat1) * Math.sin(lat2) -
    Math.sin(lat1) * Math.cos(lat2) * Math.cos(dLng);
  return (Math.atan2(y, x) / DEG_TO_RAD + 360) % 360;
}

// Feed bearing 0 is treated as absent: the parser cannot distinguish an unset field,
// and some feeds (KTMB) send 0 for every vehicle. The anchor only moves when a heading
// is fixed, so slow vehicles still accumulate enough movement across polls.
export function resolveVehicleHeading(state, location) {
  const current = { lat: location.lat, lng: location.lng };
  const bearing = location.bearing;
  if (Number.isFinite(bearing) && bearing > 0 && bearing <= 360) {
    return { heading: bearing % 360, anchor: current };
  }
  const anchor = state?.anchor;
  if (
    anchor &&
    distanceMeters(anchor, current) >= MIN_HEADING_MOVEMENT_METERS
  ) {
    return { heading: headingDegrees(anchor, current), anchor: current };
  }
  return { heading: state?.heading ?? null, anchor: anchor ?? current };
}

// Side-view vehicle emojis face left (270deg). Flip horizontally on eastbound
// headings (0..180deg) so the wheels remain at the bottom while tilting along the route.
export function getIconHeadingTransform(heading) {
  const normalized = ((Math.round(heading) % 360) + 360) % 360;
  const isEast = normalized <= 180;
  return {
    heading: normalized,
    tilt: isEast ? normalized - 90 : normalized - 270,
    scaleX: isEast ? -1 : 1,
  };
}

export function isPageHidden() {
  return typeof document !== "undefined" && document.hidden === true;
}

export function isSameVehicleSnapshot(previous, current) {
  return (
    !!previous &&
    previous.lat === current.lat &&
    previous.lng === current.lng &&
    previous.bearing === current.bearing &&
    previous.icon === current.icon &&
    previous.transportType === current.transportType &&
    previous.routeShortName === current.routeShortName &&
    previous.routeId === current.routeId &&
    previous.speed === current.speed &&
    previous.timestamp === current.timestamp &&
    Boolean(previous.isEstimated) === Boolean(current.isEstimated)
  );
}
