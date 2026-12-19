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
  public Task OnMapAuthError(string message)
  {
    if (_isDisposed) return Task.CompletedTask;
    Session.SetAuthError(message);
    return InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public Task UpdateOrigin(string value)
  {
    if (_isDisposed) return Task.CompletedTask;
    origin = value;
    return InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task UpdateUserPosition(double lat, double lng)
  {
    if (_isDisposed) return;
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
    return InvokeAsync(StateHasChanged);
  }

  [JSInvokable]
  public async Task OnRouteSelected(int routeId)
  {
    if (_isDisposed) return;
    if (Session.SetActiveRoute(routeId, announceRoute: true, filterVehicles: true))
    {
      await SyncMarkersFromCacheAsync();
      if (MapWeather.Preferences.ShowRouteWeather)
      {
        await RefreshActiveTransitRouteWeatherAsync();
      }
      if (!_isDisposed) await InvokeAsync(StateHasChanged);
    }
  }

  [JSInvokable]
  public async Task OnMapViewportIdle(
    double centerLat,
    double centerLng,
    double south,
    double west,
    double north,
    double east,
    int zoom)
  {
    if (_isDisposed) return;
    if (MapWeather.Preferences.ShowCenterChip)
    {
      await MapWeather.RefreshCenterWeatherAsync(centerLat, centerLng, _cts.Token);
      if (!_isDisposed) await InvokeAsync(StateHasChanged);
    }
  }
}
