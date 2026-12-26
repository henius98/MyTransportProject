namespace MyTransportAppWASM.Features.Weather;

public partial class Weather
{
  private void InitializeFavoritePlacesSubscription()
  {
    _favoritePlacesSubscription?.Dispose();
    _favoritePlacesSubscription = new UserSettingsSubscription(
      UserSettings,
      HandleUserSettingsChanged,
      Logger,
      "favorite places");
  }

  private void HandleUserSettingsChanged(UserSettings settings)
  {
    if (_isDisposed) return;
    _ = InvokeAsync(() =>
    {
      if (_isDisposed) return;
      favoritePlaces = settings.FavoritePlaces is null
        ? []
        : FavoritePlaceHelper.NormalizeList(settings.FavoritePlaces);
      StateHasChanged();
    });
  }

  private Task EnsureFavoritePlacesLoadedAsync()
  {
    if (_isDisposed) return Task.CompletedTask;
    if (_favoritePlacesSubscription is null)
    {
      InitializeFavoritePlacesSubscription();
    }

    return _favoritePlacesSubscription!.EnsureLoadedAsync(
      AuthState,
      onLoaded: settings =>
      {
        favoritePlaces = settings?.FavoritePlaces is null
          ? []
          : FavoritePlaceHelper.NormalizeList(settings.FavoritePlaces);
      },
      onUserChanged: () =>
      {
        favoritePlaces = [];
      });
  }

  private async Task SelectFavoritePlaceAsync(FavoritePlace place)
  {
    if (_isDisposed || place is null || isLoading || _isSelectingFavoritePlace || _isResettingLocation) return;

    _isSelectingFavoritePlace = true;
    try
    {
      errorMessage = null;
      query.Latitude = place.Latitude;
      query.Longitude = place.Longitude;
      query.PlaceName = place.Address;
      query.LocationId = null;
      query.PendingSearchText = null;
      locationSearchText = place.Address;

      try
      {
        await WeatherPlannerService.ResolveNearestLocationAsync(query, updatePlaceName: false, _cts.Token);
        if (_isDisposed) return;
      }
      catch (OperationCanceledException)
      {
        return;
      }

      await LoadPlanAsync();
    }
    finally
    {
      _isSelectingFavoritePlace = false;
      if (!_isDisposed) StateHasChanged();
    }
  }
}
