import { loadGoogleMaps, formatDisplayName } from "./google-maps-core.js";
import { toLatLngLiteral } from "./google-maps-geo.js";

const autocompletes = Object.create(null);
const autocompleteConfigs = Object.create(null);
const autocompleteInitSeq = Object.create(null);
const pendingAutocompleteValues = Object.create(null);
const selectedPlaceLocations = Object.create(null);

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

export function mountFallbackAutocompleteInput(
  elementId,
  dotNetHelper,
  methodName,
) {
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

export function mountAllFallbackAutocompletes() {
  for (const [elementId, config] of Object.entries(autocompleteConfigs)) {
    if (config) {
      mountFallbackAutocompleteInput(
        elementId,
        config.dotNetHelper,
        config.methodName,
      );
    }
  }
}

/**
 * Initializes Autocomplete using PlaceAutocompleteElement (replaces legacy Autocomplete widget).
 */
export async function initAutocomplete(
  elementId,
  dotNetHelper,
  methodName,
  apiKey,
  options = null,
) {
  const container = document.getElementById(elementId);
  if (!container) return;
  const reqSeq = (autocompleteInitSeq[elementId] =
    (autocompleteInitSeq[elementId] || 0) + 1);
  const isStale = () =>
    autocompleteInitSeq[elementId] !== reqSeq ||
    (typeof container.isConnected === "boolean" && !container.isConnected);
  const hasAuthFailure = options?.hasAuthFailure;
  const onOriginSelected = options?.onOriginSelected;
  autocompleteConfigs[elementId] = { dotNetHelper, methodName };

  try {
    if (hasAuthFailure?.(apiKey))
      throw new Error("Google Maps authentication failed.");
    await loadGoogleMaps(apiKey);
    const { PlaceAutocompleteElement } =
      await google.maps.importLibrary("places");
    if (isStale()) return;
    if (hasAuthFailure?.(apiKey))
      throw new Error("Google Maps authentication failed.");

    const placeAutocomplete = new PlaceAutocompleteElement({
      requestedRegion: "my",
      includedRegionCodes: ["my"],
    });

    placeAutocomplete.style.width = "100%";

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
              onOriginSelected?.(selectedLoc);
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

export function disposeAutocomplete(elementId) {
  delete autocompleteInitSeq[elementId];
  delete autocompleteConfigs[elementId];
  delete pendingAutocompleteValues[elementId];
  delete selectedPlaceLocations[elementId];
  if (autocompletes[elementId]) {
    const widget = autocompletes[elementId];
    if (widget && widget.parentNode) {
      widget.parentNode.removeChild(widget);
    }
    delete autocompletes[elementId];
  }
}

export function disposeAllAutocompletes() {
  for (const id of new Set([
    ...Object.keys(autocompletes),
    ...Object.keys(autocompleteConfigs),
  ])) {
    disposeAutocomplete(id);
  }
}
