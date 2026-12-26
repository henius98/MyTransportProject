using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Transit.Services;

/// <summary>
/// Narrow JS interop adapter over ./js/googleMap.js for the Transit Map seam.
/// Keeps all JS export identifiers, module loading, and safe disposal in one place.
/// </summary>
public sealed class TransitMapJsAdapter : IAsyncDisposable
{
  private const string ModulePath = "./js/googleMap.js";
  private IJSObjectReference? _module;
  private bool _disposed;

  public bool IsLoaded => !_disposed && _module is not null;

  internal void Attach(IJSObjectReference module)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    _module = module;
  }

  public async Task LoadAsync(IJSRuntime jsRuntime, CancellationToken cancellationToken = default)
  {
    if (_disposed || _module is not null) return;

    var loaded = await jsRuntime.InvokeAsync<IJSObjectReference>("import", cancellationToken, ModulePath);
    if (_disposed || _module is not null)
    {
      if (!ReferenceEquals(_module, loaded))
      {
        await DisposeModuleSafelyAsync(loaded);
      }
      return;
    }

    _module = loaded;
  }

  public ValueTask InitGoogleMapsAsync(
    string elementId,
    double lat,
    double lng,
    int zoom,
    string apiKey,
    object dotNetRef,
    string theme,
    string timeZone,
    JsUserMarkerLabels? userMarkerLabels = null) =>
    userMarkerLabels is null
      ? RequireModule().InvokeVoidAsync("initGoogleMaps", elementId, lat, lng, zoom, apiKey, dotNetRef, theme, timeZone)
      : RequireModule().InvokeVoidAsync("initGoogleMaps", elementId, lat, lng, zoom, apiKey, dotNetRef, theme, timeZone, userMarkerLabels);

  public ValueTask SetUserMarkerLabelsAsync(JsUserMarkerLabels labels) =>
    RequireModule().InvokeVoidAsync("setUserMarkerLabels", labels);

  public ValueTask SetMapThemeAsync(bool isDarkMode) =>
    RequireModule().InvokeVoidAsync("setMapTheme", isDarkMode ? "DARK" : "LIGHT");

  public ValueTask<bool> IsPageHiddenAsync() =>
    RequireModule().InvokeAsync<bool>("isPageHidden");

  public ValueTask UpdateUserMarkerAsync(
    double latitude,
    double longitude,
    int? minZoom = null,
    bool pulse = true,
    bool pinned = false) =>
    minZoom is null && pulse && !pinned
      ? RequireModule().InvokeVoidAsync("updateUserMarker", latitude, longitude)
      : RequireModule().InvokeVoidAsync("updateUserMarker", latitude, longitude, new JsUserMarkerOptions(minZoom, pulse, pinned));

  public ValueTask SyncMarkersAsync(IReadOnlyList<BusLocation> vehicles) =>
    RequireModule().InvokeVoidAsync("syncMarkers", vehicles);

  public ValueTask InitAutocompleteAsync(string elementId, object dotNetRef, string callbackMethod, string apiKey) =>
    RequireModule().InvokeVoidAsync("initAutocomplete", elementId, dotNetRef, callbackMethod, apiKey);

  public ValueTask SetAutocompleteValueAsync(string elementId, string value) =>
    RequireModule().InvokeVoidAsync("setAutocompleteValue", elementId, value);

  public ValueTask SetAutocompleteValueAsync(string elementId, string value, LatLngCoordinates coordinates) =>
    RequireModule().InvokeVoidAsync("setAutocompleteValue", elementId, value, coordinates);

  public ValueTask<LatLngCoordinates?> GetAutocompleteLocationAsync(string elementId, string? expectedText = null) =>
    string.IsNullOrEmpty(expectedText)
      ? RequireModule().InvokeAsync<LatLngCoordinates?>("getAutocompleteLocation", elementId)
      : RequireModule().InvokeAsync<LatLngCoordinates?>("getAutocompleteLocation", elementId, expectedText);

  public ValueTask DisposeAutocompleteAsync(string elementId) =>
    RequireModule().InvokeVoidAsync("disposeAutocomplete", elementId);

  public ValueTask SwapAutocompleteLocationsAsync(string firstId, string secondId) =>
    RequireModule().InvokeVoidAsync("swapAutocompleteLocations", firstId, secondId);

  public ValueTask ShowStaticRouteAsync(string geoJson, JsStaticBusynessPayload? busyness = null) =>
    busyness is null
      ? RequireModule().InvokeVoidAsync("showStaticRoute", geoJson)
      : RequireModule().InvokeVoidAsync("showStaticRoute", geoJson, busyness);

  public ValueTask SetStaticBusynessViewAsync(JsStaticBusynessViewOptions options) =>
    RequireModule().InvokeVoidAsync("setStaticBusynessView", options);

  public ValueTask ClearStaticRouteAsync(bool preserveVehicleSelection = false) =>
    preserveVehicleSelection
      ? RequireModule().InvokeVoidAsync("clearStaticRoute", true)
      : RequireModule().InvokeVoidAsync("clearStaticRoute");

  public ValueTask<bool> ShowRouteByNameAsync(string origin, string destination, string travelMode) =>
    RequireModule().InvokeAsync<bool>("showRouteByName", origin, destination, travelMode);

  public ValueTask<NonTransitRouteOutcome> ShowRouteWithEndpointsByNameAsync(string origin, string destination, string travelMode) =>
    RequireModule().InvokeAsync<NonTransitRouteOutcome>("showRouteWithEndpointsByName", origin, destination, travelMode);

  public ValueTask SetViewportWeatherReportingAsync(bool enabled) =>
    RequireModule().InvokeVoidAsync("setViewportWeatherReporting", enabled);

  public ValueTask SetWeatherTileOverlayAsync(string? tileUrlTemplate) =>
    RequireModule().InvokeVoidAsync("setWeatherTileOverlay", tileUrlTemplate);

  public ValueTask SetRouteEndpointWeatherAsync(JsEndpointWeatherBadge? startBadge, JsEndpointWeatherBadge? endBadge) =>
    RequireModule().InvokeVoidAsync("setRouteEndpointWeather", startBadge, endBadge);

  public ValueTask<List<GoogleRoute>> GetTransitRoutesAsync(string origin, string destination, object? routeOptions) =>
    RequireModule().InvokeAsync<List<GoogleRoute>>("getTransitRoutes", origin, destination, routeOptions);

  public ValueTask DrawMultipleRoutesAsync(object routeData, int activeRouteId, object dotNetRef) =>
    RequireModule().InvokeVoidAsync("drawMultipleRoutes", routeData, activeRouteId, dotNetRef);

  public ValueTask SetActiveRouteAsync(int activeRouteId) =>
    RequireModule().InvokeVoidAsync("setActiveRoute", activeRouteId);

  public ValueTask ClearRouteAsync() =>
    RequireModule().InvokeVoidAsync("clearRoute");

  public ValueTask CleanupMapAsync() =>
    RequireModule().InvokeVoidAsync("cleanupMap");

  public async ValueTask DisposeAsync()
  {
    _disposed = true;
    var module = _module;
    _module = null;
    if (module is null) return;

    await DisposeModuleSafelyAsync(module);
  }

  private static async ValueTask DisposeModuleSafelyAsync(IJSObjectReference module)
  {
    try
    {
      await module.DisposeAsync();
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
    }
  }

  private IJSObjectReference RequireModule() =>
    _module ?? throw new InvalidOperationException("TransitMapJsAdapter is not loaded.");
}

public sealed record JsUserMarkerLabels(string Gps, string Pinned, string Title, string PinnedTitle);

public sealed record JsUserMarkerOptions(int? MinZoom, bool Pulse, bool Pinned);
