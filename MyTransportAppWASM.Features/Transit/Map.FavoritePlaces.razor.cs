using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  [Inject]
  private IServiceProvider Services { get; set; } = default!;

  private UserSettingsOptions UserSettingsConfig =>
    Services.GetService<IOptions<UserSettingsOptions>>()?.Value ?? UserSettingsOptions.Default;

  private async Task<bool> SaveFavoritePlaceAsync(FavoritePlace draft, string? replacingId)
  {
    if (draft is null || !await EnsureFavoritesLoadedAsync()) return false;

    var maxFavoritePlaces = UserSettingsConfig.MaxFavoritePlaces;
    if (!FavoritePlaceHelper.TryUpsert(favoritePlaces, draft, out var updated, out var limitReached, replacingId, maxFavoritePlaces))
    {
      if (limitReached)
      {
        var format = Language.GetOrDefault(
          "FavoritePlacesLimitReachedFormat",
          "You can save up to {0} places. Remove one to add another.");
        favoriteStatusMessage = string.Format(
          CultureInfo.CurrentCulture,
          format,
          maxFavoritePlaces);
        isFavoriteErrorStatus = true;
        StateHasChanged();
      }
      return false;
    }

    ClearFavoriteStatus();
    await PersistFavoritePlacesAsync(updated);
    return true;
  }

  private async Task RemoveFavoritePlaceAsync(FavoritePlace place)
  {
    if (place is null || !await EnsureFavoritesLoadedAsync()) return;

    var remaining = FavoritePlaceHelper.Remove(favoritePlaces, place.Id);
    ClearFavoriteStatus();
    await PersistFavoritePlacesAsync(remaining);
  }

  private async Task PersistFavoritePlacesAsync(List<FavoritePlace> updatedPlaces)
  {
    _favoritesSubscription?.BumpSequence();
    SetFavoritePlaces(updatedPlaces);
    if (!_isDisposed) StateHasChanged();

    try
    {
      await UserSettings.UpdateFavoritePlacesAsync(updatedPlaces);
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed) Logger.LogWarning("Saving favorite places failed: {Message}", ex.Message);
    }

    if (!_isDisposed) StateHasChanged();
  }

  private void OpenPlaceEditorInFavoritesTab(string presetKind)
  {
    requestedPlaceEditorKind = FavoritePlaceHelper.NormalizeKind(presetKind);
    placeEditorRequestVersion++;
    activeTab = "favorites";
    ClearFavoriteStatus();
  }

  private Task ApplyFavoritePlaceChipAsync(FavoritePlace place) =>
    ApplyFavoritePlaceAsync(place, asOrigin: string.Equals(activeDirectionField, "origin", StringComparison.Ordinal));

  private Task RouteToFavoritePlaceAsync(FavoritePlace place) =>
    ApplyFavoritePlaceAsync(place, asOrigin: false);

  private async Task ApplyFavoritePlaceAsync(FavoritePlace place, bool asOrigin)
  {
    if (_isDisposed || place is null) return;

    var seq = ++_routeRequestSeq;
    if (asOrigin)
    {
      origin = place.Address;
      isUserMarkerPinned = true;
    }
    else
    {
      destination = place.Address;
    }

    activeDirectionField = "destination";
    activeTab = "planner";
    isSearchPanelCollapsed = false;
    ClearFavoriteStatus();

    if (_mapAdapter.IsLoaded && !_isDisposed)
    {
      var inputId = asOrigin ? "origin-input" : "destination-input";
      try
      {
        await _mapAdapter.SetAutocompleteValueAsync(
          inputId,
          place.Address,
          new LatLngCoordinates(place.Latitude, place.Longitude));
        if (_isDisposed || !_mapAdapter.IsLoaded) return;
        if (asOrigin)
        {
          await _mapAdapter.UpdateUserMarkerAsync(place.Latitude, place.Longitude, pulse: false, pinned: true);
        }
      }
      catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
      {
        if (!_isDisposed && Logger.IsEnabled(LogLevel.Debug))
        {
          Logger.LogDebug("Autocomplete sync for {Field} place failed: {Message}", asOrigin ? "origin" : "destination", ex.Message);
        }
      }
    }

    if (_isDisposed) return;

    if (asOrigin)
    {
      await UpdateUserPosition(place.Latitude, place.Longitude);
    }

    if (_isDisposed || seq != _routeRequestSeq) return;
    var otherField = asOrigin ? destination : origin;
    if (!string.IsNullOrWhiteSpace(otherField)
        && !string.Equals(origin.Trim(), destination.Trim(), StringComparison.OrdinalIgnoreCase))
    {
      await ShowRouteCoreAsync(preferredFavorite: null, requestSeq: seq);
    }
    else
    {
      StateHasChanged();
    }
  }
}
