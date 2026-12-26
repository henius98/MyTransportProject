namespace MyTransportAppWASM.Features.Weather;

public partial class Weather
{
  private async Task ApplyDeepLinkParametersAsync()
  {
    if (!HasValidDeepLinkCoordinates)
    {
      _appliedQueryKey = null;
      return;
    }

    var key = (QueryLat!.Value, QueryLon!.Value, QueryDepart, QueryReturn);
    if (_appliedQueryKey == key)
    {
      return;
    }

    _appliedQueryKey = key;
    query.Latitude = key.Item1;
    query.Longitude = key.Item2;
    query.LocationId = null;
    query.PlaceName = null;
    query.PendingSearchText = null;

    var minDate = MinimumForecastDate;
    var maxDate = MaximumForecastDate;
    if (DateTime.TryParseExact(QueryDepart, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDepart))
    {
      departureDate = parsedDepart.Date < minDate ? minDate : (parsedDepart.Date > maxDate ? maxDate : parsedDepart.Date);
    }

    if (DateTime.TryParseExact(QueryReturn, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedReturn))
    {
      var clampedReturn = parsedReturn.Date < MinimumReturnDate ? MinimumReturnDate : (parsedReturn.Date > maxDate ? maxDate : parsedReturn.Date);
      returnDate = clampedReturn;
    }
    else if (departureDate.HasValue && (!returnDate.HasValue || returnDate.Value.Date < departureDate.Value.Date))
    {
      var fallbackReturn = departureDate.Value.Date.AddDays(3);
      returnDate = fallbackReturn > maxDate ? maxDate : fallbackReturn;
    }

    try
    {
      await WeatherPlannerService.ResolveNearestLocationAsync(query, updatePlaceName: true, _cts.Token);
      if (_isDisposed) return;
      locationSearchText = query.PlaceName ?? string.Empty;
      await LoadPlanAsync();
    }
    catch (OperationCanceledException)
    {
    }
  }

  private void HandleSearchChanged(string value)
  {
    locationSearchText = value;
    query.PendingSearchText = string.IsNullOrWhiteSpace(value) ? null : value;
    errorMessage = null;
  }

  private void ApplySuggestion(PlaceSuggestion suggestion)
  {
    errorMessage = null;
    query.ApplyPlace(suggestion);
    locationSearchText = suggestion.Name;
  }

  private async Task HandleSuggestionSelected(PlaceSuggestion suggestion)
  {
    ApplySuggestion(suggestion);
    await LoadPlanAsync();
  }

  private void ClearSelectedPlace()
  {
    query.PlaceName = null;
    query.LocationId = null;
    locationSearchText = string.Empty;
    query.PendingSearchText = null;
  }

  private async Task ResetToLocalLocation()
  {
    if (_isResettingLocation || isLoading || _isSelectingFavoritePlace || _isDisposed) return;
    _isResettingLocation = true;
    StateHasChanged();
    try
    {
      errorMessage = null;
      var pos = await LocationService.GetCurrentLocationAsync(forceRefresh: true);
      if (_isDisposed) return;

      if (pos != null)
      {
        query.Latitude = pos.Latitude;
        query.Longitude = pos.Longitude;
        query.LocationId = null;
        var address = await PlaceResolutionService.ReverseGeocodeAsync(pos.Latitude, pos.Longitude, _cts.Token);
        if (_isDisposed) return;

        query.PlaceName = string.IsNullOrWhiteSpace(address) ? Language["CurrentLocationLabel"] : address;
        locationSearchText = query.PlaceName;
        query.PendingSearchText = null;
        try
        {
          await WeatherPlannerService.ResolveNearestLocationAsync(query, updatePlaceName: false, _cts.Token);
        }
        catch (OperationCanceledException)
        {
          return;
        }
      }
      else
      {
        errorMessage = Language["LocationPermissionError"];
        return;
      }

      if (_isDisposed) return;
      await LoadPlanAsync();
    }
    catch (OperationCanceledException)
    {
    }
    finally
    {
      _isResettingLocation = false;
      if (!_isDisposed) StateHasChanged();
    }
  }
}
