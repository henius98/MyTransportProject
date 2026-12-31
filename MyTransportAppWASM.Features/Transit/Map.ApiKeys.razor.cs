using System.Globalization;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  private async ValueTask<string> ResolveGoogleMapsApiKeyAsync()
  {
    if (ApiKeyRotation is not null)
    {
      return await ApiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps, _cts.Token);
    }

    return Config["GoogleMaps:ApiKey"] ?? string.Empty;
  }

  private void HandleApiKeysChanged(ApiKeyProvider? provider)
  {
    if (_isDisposed) return;

    if (provider is null or ApiKeyProvider.GoogleMaps)
    {
      _ = InvokeAsync(CheckGoogleMapsReloadRequiredAsync);
    }

    if (provider is null or ApiKeyProvider.OpenWeatherMap)
    {
      _ = InvokeAsync(RefreshRainRadarOverlayFromKeysAsync);
    }
  }

  private async Task CheckGoogleMapsReloadRequiredAsync()
  {
    if (_isDisposed || ApiKeyRotation is null) return;
    var activeKey = await ApiKeyRotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps, _cts.Token);
    if (_isDisposed) return;

    var requiresReload = ApiKeyRotation.RequiresGoogleMapsReload(activeKey);
    if (requiresReload != showGoogleMapsKeyReloadBanner)
    {
      showGoogleMapsKeyReloadBanner = requiresReload;
      StateHasChanged();
    }
  }

  private async Task RefreshRainRadarOverlayFromKeysAsync()
  {
    if (_isDisposed) return;

    // Only probe a live radar tile when rain radar is actually enabled.
    var shouldProbe = MapWeather.Preferences.ShowRainRadar;
    var template = await MapWeather.ResolveRainRadarTileUrlTemplateAsync(shouldProbe, _cts.Token);
    if (_isDisposed) return;

    if (shouldProbe && _mapAdapter.IsLoaded && !Session.MapAuthFailed)
    {
      await TryInvokeMapCleanupAsync(
        () => _mapAdapter.SetWeatherTileOverlayAsync(template),
        "Update weather radar overlay after key change failed");
    }

    if (!_isDisposed) StateHasChanged();
  }

  private async Task SwitchGoogleMapsKeyAndReloadAsync()
  {
    if (_isDisposed) return;

    if (ApiKeyRotation is not null)
    {
      await ApiKeyRotation.StashMapRouteInputsAsync(new MapRouteReloadStash
      {
        Origin = origin,
        Destination = destination,
        TravelMode = mode,
        DepartureMode = departureMode,
        DepartureDateTimeIso = departureDateTime.ToString("O", CultureInfo.InvariantCulture)
      });
    }

    if (Navigation is not null)
    {
      Navigation.NavigateTo(Navigation.Uri, forceLoad: true);
    }
  }

  private void ApplyStashedRouteInputs(MapRouteReloadStash stash)
  {
    if (!string.IsNullOrWhiteSpace(stash.Origin))
    {
      origin = stash.Origin;
      hasUserInteractedWithRoute = true;
    }

    if (!string.IsNullOrWhiteSpace(stash.Destination))
    {
      destination = stash.Destination;
      hasUserInteractedWithRoute = true;
    }

    if (!string.IsNullOrWhiteSpace(stash.TravelMode))
    {
      mode = stash.TravelMode;
    }

    if (!string.IsNullOrWhiteSpace(stash.DepartureMode))
    {
      departureMode = stash.DepartureMode;
    }

    if (!string.IsNullOrWhiteSpace(stash.DepartureDateTimeIso)
        && DateTime.TryParse(stash.DepartureDateTimeIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
    {
      departureDateTime = parsedDt;
    }

    if (hasUserInteractedWithRoute)
    {
      activeTab = "planner";
    }
  }

  private void OpenGoogleMapsApiKeysModal() => AppState?.RequestShowApiKeys(ApiKeyProvider.GoogleMaps);

  private void OpenOpenWeatherApiKeysModal() => AppState?.RequestShowApiKeys(ApiKeyProvider.OpenWeatherMap);
}
