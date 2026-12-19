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

  public bool IsLoaded => _module is not null;

  internal void Attach(IJSObjectReference module) => _module = module;

  public async Task LoadAsync(IJSRuntime jsRuntime)
  {
    _module ??= await jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath);
  }

  public ValueTask InitGoogleMapsAsync(
    string elementId,
    double lat,
    double lng,
    int zoom,
    string apiKey,
    object dotNetRef,
    string theme,
    string timeZone) =>
    RequireModule().InvokeVoidAsync("initGoogleMaps", elementId, lat, lng, zoom, apiKey, dotNetRef, theme, timeZone);

  public ValueTask SetMapThemeAsync(bool isDarkMode) =>
    RequireModule().InvokeVoidAsync("setMapTheme", isDarkMode ? "DARK" : "LIGHT");

  public ValueTask<bool> IsPageHiddenAsync() =>
    RequireModule().InvokeAsync<bool>("isPageHidden");

  public ValueTask UpdateUserMarkerAsync(double latitude, double longitude) =>
    RequireModule().InvokeVoidAsync("updateUserMarker", latitude, longitude);

  public ValueTask SyncMarkersAsync(IReadOnlyList<BusLocation> vehicles) =>
    RequireModule().InvokeVoidAsync("syncMarkers", vehicles);

  public ValueTask InitAutocompleteAsync(string elementId, object dotNetRef, string callbackMethod, string apiKey) =>
    RequireModule().InvokeVoidAsync("initAutocomplete", elementId, dotNetRef, callbackMethod, apiKey);

  public ValueTask SetAutocompleteValueAsync(string elementId, string value) =>
    RequireModule().InvokeVoidAsync("setAutocompleteValue", elementId, value);

  public ValueTask SetAutocompleteValueAsync(string elementId, string value, LatLngCoordinates coordinates) =>
    RequireModule().InvokeVoidAsync("setAutocompleteValue", elementId, value, coordinates);

  public ValueTask SwapAutocompleteLocationsAsync(string firstId, string secondId) =>
    RequireModule().InvokeVoidAsync("swapAutocompleteLocations", firstId, secondId);

  public ValueTask ShowStaticRouteAsync(string geoJson) =>
    RequireModule().InvokeVoidAsync("showStaticRoute", geoJson);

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
    var module = _module;
    _module = null;
    if (module is null) return;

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
