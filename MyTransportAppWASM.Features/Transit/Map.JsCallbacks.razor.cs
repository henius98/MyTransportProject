using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  [JSInvokable]
  public async Task OnVehicleSelected(string providerName, string routeId, string routeShortName)
  {
    if (_isDisposed || !Session.HasStaticDataForProvider(providerName)) return;
    await UpdateStaticOverlayAsync(
      () => Session.SelectVehicleRouteAsync(providerName, routeId, routeShortName, _cts.Token),
      preserveSelectedVehicle: true);
    if (!_isDisposed) await InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task OnVehicleDeselected(string providerName)
  {
    if (_isDisposed || !Session.HasStaticDataForProvider(providerName)) return;
    if (!Session.ClearVehicleRouteSelection(providerName)) return;
    await UpdateStaticOverlayAsync(() => Task.FromResult<string?>(null));
    if (!_isDisposed) await InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task OnMapAuthError(string message)
  {
    if (_isDisposed) return;

    if (ApiKeyRotation is not null)
    {
      var hasNext = await ApiKeyRotation.ReportFailureAsync(
        ApiKeyProvider.GoogleMaps,
        _bootstrappedGoogleMapsKey,
        ApiKeyFailureKind.AuthQuarantine,
        CancellationToken.None);
      if (_isDisposed) return;

      if (hasNext)
      {
        var nextKey = await ApiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps, CancellationToken.None);
        if (_isDisposed) return;

        // Auto-reload once on initial boot auth failure; otherwise show non-disruptive switch banner.
        if (!hasUserInteractedWithRoute
            && Navigation is not null
            && !string.Equals(nextKey, _bootstrappedGoogleMapsKey, StringComparison.Ordinal)
            && await ApiKeyRotation.TryConsumeBootAutoReloadSlotAsync(_bootstrappedGoogleMapsKey, nextKey, CancellationToken.None))
        {
          Navigation.NavigateTo(Navigation.Uri, forceLoad: true);
          return;
        }

        showGoogleMapsKeyReloadBanner = true;
      }
    }

    Session.SetAuthError(message);
    await InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public Task UpdateOrigin(string value)
  {
    if (_isDisposed) return Task.CompletedTask;
    origin = value;
    hasUserInteractedWithRoute = true;
    return InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task UpdateUserPosition(double lat, double lng)
  {
    if (_isDisposed) return;
    isUserMarkerPinned = true;
    var result = await Session.UpdateUserPositionAsync(lat, lng, _cts.Token);
    if (_isDisposed) return;
    if (result != null && _mapAdapter.IsLoaded && !Session.MapAuthFailed)
    {
      try
      {
        await _mapAdapter.SyncMarkersAsync(result.Vehicles);
      }
      catch (JSException ex)
      {
        Logger.LogDebug(ex, "Could not sync vehicle markers after user position update.");
      }
      catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }
    if (!_isDisposed) await InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public Task UpdateDestination(string value)
  {
    if (_isDisposed) return Task.CompletedTask;
    destination = value;
    hasUserInteractedWithRoute = true;
    return InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task OnRouteSelected(int routeId)
  {
    if (_isDisposed) return;
    if (Session.SetActiveRoute(routeId, announceRoute: true, filterVehicles: true))
    {
      isSearchPanelCollapsed = true;
      await SyncMarkersFromCacheAsync();
      if (MapWeather.Preferences.ShowRouteWeather)
      {
        await RefreshActiveTransitRouteWeatherAsync();
      }
      if (!_isDisposed) await InvokeAsync(StateHasChanged);
    }
  }

  [JSInvokable]
  public async Task OnMapViewportIdle(double centerLat, double centerLng)
  {
    if (_isDisposed) return;
    if (MapWeather.Preferences.ShowCenterChip)
    {
      await MapWeather.RefreshCenterWeatherAsync(centerLat, centerLng, _cts.Token);
      if (!_isDisposed) await InvokeAsync(StateHasChanged);
    }
  }
}
