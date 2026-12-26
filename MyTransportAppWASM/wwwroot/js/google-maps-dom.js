const SVG_NS = "http://www.w3.org/2000/svg";

const ENDPOINT_FLAG_CONFIG = {
  start: {
    label: "START",
    titlePrefix: "Start",
    legacyLabel: "S",
    className: "route-endpoint-flag--start",
    svgPaths: [
      // Solid start pennant flag
      { fill: "currentColor", d: "M4 2l9.5 3.4L4 8.8V2z" },
    ],
  },
  end: {
    label: "END",
    titlePrefix: "End",
    legacyLabel: "E",
    className: "route-endpoint-flag--end",
    svgPaths: [
      // Checkered finish flag
      {
        fill: "none",
        stroke: "currentColor",
        strokeWidth: "1.2",
        d: "M4 2.2h9.5v6.6H4z",
      },
      {
        fill: "currentColor",
        d: "M4.5 2.7h3v2.8h-3zM10.5 2.7h2.5v2.8h-2.5zM7.5 5.5h3v2.8h-3z",
      },
    ],
  },
  both: {
    label: "START / END",
    titlePrefix: "Start / End",
    legacyLabel: "S/E",
    className: "route-endpoint-flag--both",
    svgPaths: [
      // Split pennant + checkered terminus flag
      {
        fill: "currentColor",
        d: "M4 2h9.5l-2 3.4 2 3.4H4V2zm1.5 1.4v4h3v-2h2.2l-.9-2H5.5z",
      },
    ],
  },
};

export function getEndpointFlagConfig(kind) {
  return ENDPOINT_FLAG_CONFIG[kind] || ENDPOINT_FLAG_CONFIG.start;
}

export function createEndpointFlagSvg(kind) {
  const cfg = getEndpointFlagConfig(kind);
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("viewBox", "0 0 16 16");
  svg.setAttribute("width", "12");
  svg.setAttribute("height", "12");
  svg.setAttribute("aria-hidden", "true");

  // Flagpole shared by start, end, and combined flags
  const pole = document.createElementNS(SVG_NS, "path");
  pole.setAttribute("fill", "currentColor");
  pole.setAttribute("d", "M2.5 1.5h1.5v13H2.5z");
  svg.appendChild(pole);

  for (const spec of cfg.svgPaths) {
    const path = document.createElementNS(SVG_NS, "path");
    if (spec.fill) path.setAttribute("fill", spec.fill);
    if (spec.stroke) path.setAttribute("stroke", spec.stroke);
    if (spec.strokeWidth) path.setAttribute("stroke-width", spec.strokeWidth);
    path.setAttribute("d", spec.d);
    svg.appendChild(path);
  }

  return svg;
}

export function createEndpointFlagElement(
  kind,
  { clickable = false, ariaLabel = "" } = {},
) {
  const cfg = getEndpointFlagConfig(kind);
  const root = document.createElement(clickable ? "button" : "div");
  if (clickable) {
    root.type = "button";
  }
  root.className = clickable
    ? `route-endpoint-flag ${cfg.className} route-endpoint-flag--clickable`
    : `route-endpoint-flag ${cfg.className}`;
  root.setAttribute("data-endpoint-kind", kind);
  if (ariaLabel) {
    root.setAttribute("aria-label", ariaLabel);
  }

  const badge = document.createElement("span");
  badge.className = "route-endpoint-flag__badge";

  const iconWrap = document.createElement("span");
  iconWrap.className = "route-endpoint-flag__icon";
  iconWrap.setAttribute("aria-hidden", "true");
  iconWrap.appendChild(createEndpointFlagSvg(kind));

  const label = document.createElement("span");
  label.className = "route-endpoint-flag__label";
  label.textContent = cfg.label;

  badge.appendChild(iconWrap);
  badge.appendChild(label);

  const stem = document.createElement("span");
  stem.className = "route-endpoint-flag__stem";
  stem.setAttribute("aria-hidden", "true");

  root.appendChild(badge);
  root.appendChild(stem);
  return root;
}

export function applyEndpointWeatherBadge(flagElement, weatherBadge) {
  if (!flagElement) return;
  const existing = flagElement.querySelector?.(".route-endpoint-flag__weather");
  if (existing && existing.parentNode) {
    existing.parentNode.removeChild(existing);
  }

  if (!weatherBadge || (!weatherBadge.iconText && !weatherBadge.tempText)) {
    return;
  }

  const chip = document.createElement("span");
  chip.className = "route-endpoint-flag__weather";
  if (weatherBadge.ariaLabel) {
    chip.setAttribute("aria-label", weatherBadge.ariaLabel);
    chip.title = weatherBadge.ariaLabel;
  }

  if (weatherBadge.iconText) {
    const icon = document.createElement("span");
    icon.className = "route-endpoint-flag__weather-icon";
    icon.setAttribute("aria-hidden", "true");
    icon.textContent = weatherBadge.iconText;
    chip.appendChild(icon);
  }

  if (weatherBadge.tempText) {
    const temp = document.createElement("span");
    temp.className = "route-endpoint-flag__weather-temp";
    temp.textContent = weatherBadge.tempText;
    chip.appendChild(temp);
  }

  if (weatherBadge.rainText) {
    const rain = document.createElement("span");
    rain.className = "route-endpoint-flag__weather-rain";
    rain.textContent = weatherBadge.rainText;
    chip.appendChild(rain);
  }

  const stem = flagElement.querySelector?.(".route-endpoint-flag__stem");
  if (stem && stem.parentNode === flagElement) {
    flagElement.insertBefore(chip, stem);
  } else {
    flagElement.appendChild(chip);
  }
}

export function createTransitCalloutSvg() {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("width", "14");
  svg.setAttribute("height", "14");
  svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(SVG_NS, "path");
  path.setAttribute("fill", "currentColor");
  path.setAttribute(
    "d",
    "M12 2c-4 0-8 .5-8 4v9.5C4 17.43 5.57 19 7.5 19L6 20.5v.5h2l2-2h4l2 2h2v-.5L16.5 19c1.93 0 3.5-1.57 3.5-3.5V6c0-3.5-4-4-8-4zM7.5 17c-.83 0-1.5-.67-1.5-1.5S6.67 14 7.5 14s1.5.67 1.5 1.5S8.33 17 7.5 17zm3.5-7H6V6h5v4zm5.5 7c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm1.5-7h-5V6h5v4z",
  );
  svg.appendChild(path);
  return svg;
}

export function createCalloutPillElement(
  durationLabel,
  headwayMinutes,
  isActive,
  showTransitIcon = true,
) {
  const pill = document.createElement("button");
  pill.type = "button";
  pill.className = isActive
    ? "route-callout-pill route-callout-pill--active"
    : "route-callout-pill";

  if (showTransitIcon) {
    const iconWrap = document.createElement("span");
    iconWrap.className = "route-callout-icon";
    iconWrap.appendChild(createTransitCalloutSvg());
    pill.appendChild(iconWrap);
  }

  const textWrap = document.createElement("span");
  textWrap.className = "route-callout-text";

  const durationEl = document.createElement("span");
  durationEl.className = "route-callout-duration";
  durationEl.textContent = durationLabel;
  textWrap.appendChild(durationEl);

  if (Number.isFinite(headwayMinutes) && headwayMinutes > 0) {
    const subEl = document.createElement("span");
    subEl.className = "route-callout-sub";
    subEl.textContent = `every ${headwayMinutes} min`;
    textWrap.appendChild(subEl);
  }

  pill.appendChild(textWrap);
  return pill;
}

function buildUserMarkerClassName(pinned, pulse) {
  const classes = [
    "user-location-marker",
    pinned ? "user-location-marker--pinned" : "user-location-marker--gps",
  ];
  if (pulse) {
    classes.push("user-location-marker--pulse");
  }
  return classes.join(" ");
}

export function createUserMarkerElement({
  label = "YOU",
  pinned = false,
  pulse = false,
  ariaLabel = "",
} = {}) {
  const root = document.createElement("div");
  root.className = buildUserMarkerClassName(pinned, pulse);
  root.setAttribute("data-user-marker-state", pinned ? "pinned" : "gps");
  if (ariaLabel) {
    root.setAttribute("aria-label", ariaLabel);
  }

  const labelChip = document.createElement("span");
  labelChip.className = "user-location-marker__label";
  labelChip.textContent = label || (pinned ? "PINNED" : "YOU");

  const halo = document.createElement("span");
  halo.className = "user-location-marker__halo";
  halo.setAttribute("aria-hidden", "true");

  const icon = document.createElement("span");
  icon.className = "user-location-marker__icon";
  icon.setAttribute("aria-hidden", "true");
  icon.textContent = "🚶";

  root.appendChild(labelChip);
  root.appendChild(halo);
  root.appendChild(icon);
  return root;
}

export function updateUserMarkerElement(
  element,
  { label, pinned = false, pulse = false, ariaLabel } = {},
) {
  if (!element) return;

  // Reset pulse class first so repeated Locate Me taps replay the two-pulse animation.
  element.className = buildUserMarkerClassName(pinned, false);
  if (pulse) {
    if (typeof element.offsetWidth === "number") {
      void element.offsetWidth;
    }
    element.className = buildUserMarkerClassName(pinned, true);
  }

  element.setAttribute("data-user-marker-state", pinned ? "pinned" : "gps");
  if (typeof ariaLabel === "string" && ariaLabel) {
    element.setAttribute("aria-label", ariaLabel);
  }

  const labelChip = element.querySelector?.(".user-location-marker__label");
  if (labelChip && typeof label === "string" && label) {
    labelChip.textContent = label;
  }
}
