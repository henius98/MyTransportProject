using System.Globalization;
using Microsoft.Extensions.Logging;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  private List<FavoriteRoute> favoriteRoutes = [];
  private HashSet<string> favoriteRouteIds = new(StringComparer.OrdinalIgnoreCase);
  private List<FavoritePlace> favoritePlaces = [];
  private string favoriteStatusMessage = "";
  private bool isFavoriteErrorStatus;
  private string activeDirectionField = "destination";
  private string? requestedPlaceEditorKind;
  private int placeEditorRequestVersion;
  private UserSettingsSubscription? _favoritesSubscription;

  private void InitializeFavoritesSubscription()
  {
    _favoritesSubscription?.Dispose();
    _favoritesSubscription = new UserSettingsSubscription(
      UserSettings,
      OnUserSettingsChanged,
      Logger,
      "favorites");
  }

  private void SetActiveDirectionField(string field)
  {
    activeDirectionField = string.Equals(field, "origin", StringComparison.Ordinal) ? "origin" : "destination";
  }

  private void ToggleActiveDirectionField()
  {
    activeDirectionField = string.Equals(activeDirectionField, "origin", StringComparison.Ordinal)
      ? "destination"
      : "origin";
  }

  private void ClearFavoriteStatus()
  {
    favoriteStatusMessage = "";
    isFavoriteErrorStatus = false;
  }

  private void SetFavoriteRoutes(IReadOnlyList<FavoriteRoute>? routes)
  {
    favoriteRoutes = routes is null
        ? []
        : routes.Select(route => route with { }).ToList();
    favoriteRouteIds = new HashSet<string>(
        favoriteRoutes.Select(route => route.Id),
        StringComparer.OrdinalIgnoreCase);
  }

  private void SetFavoritePlaces(IReadOnlyList<FavoritePlace>? places)
  {
    favoritePlaces = places is null
        ? []
        : FavoritePlaceHelper.NormalizeList(places);
  }

  private void OnUserSettingsChanged(UserSettings settings)
  {
    if (_isDisposed) return;
    _ = InvokeAsync(() =>
    {
      if (_isDisposed) return;
      SetFavoriteRoutes(settings.FavoriteRoutes);
      SetFavoritePlaces(settings.FavoritePlaces);
      StateHasChanged();
    });
  }

  private bool IsRouteFavorited(EnrichedRoute route)
  {
    var effectiveOrigin = EffectivePlannedOrigin;
    var effectiveDestination = EffectivePlannedDestination;
    if (string.IsNullOrWhiteSpace(effectiveOrigin) || string.IsNullOrWhiteSpace(effectiveDestination))
    {
      return false;
    }

    var candidate = FavoriteRouteHelper.Create(effectiveOrigin, effectiveDestination, route, "TRANSIT");
    return favoriteRouteIds.Contains(candidate.Id);
  }

  private Task<bool> EnsureFavoritesLoadedAsync()
  {
    if (_isDisposed || UserSettings is null) return Task.FromResult(false);
    if (_favoritesSubscription is null)
    {
      InitializeFavoritesSubscription();
    }

    return _favoritesSubscription!.EnsureLoadedAsync(
      AuthState,
      onLoaded: settings =>
      {
        SetFavoriteRoutes(settings?.FavoriteRoutes);
        SetFavoritePlaces(settings?.FavoritePlaces);
        ClearFavoriteStatus();
      },
      onUserChanged: () =>
      {
        SetFavoriteRoutes(null);
        SetFavoritePlaces(null);
        ClearFavoriteStatus();
      });
  }

  private async Task ToggleFavoriteRouteAsync(EnrichedRoute route)
  {
    if (!await EnsureFavoritesLoadedAsync()) return;

    var effectiveOrigin = EffectivePlannedOrigin;
    var effectiveDestination = EffectivePlannedDestination;
    if (string.IsNullOrWhiteSpace(effectiveOrigin) || string.IsNullOrWhiteSpace(effectiveDestination))
    {
      return;
    }

    var candidate = FavoriteRouteHelper.Create(effectiveOrigin, effectiveDestination, route, "TRANSIT");
    if (favoriteRouteIds.Contains(candidate.Id))
    {
      var remaining = favoriteRoutes
          .Where(item => !string.Equals(item.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))
          .ToList();
      ClearFavoriteStatus();
      await PersistFavoriteRoutesAsync(remaining);
      return;
    }

    if (favoriteRoutes.Count >= MyTransportAppWASM.Core.Auth.UserSettings.MaxFavoriteRoutes)
    {
      var format = Language["FavoriteRoutesLimitReachedFormat"];
      if (string.Equals(format, "FavoriteRoutesLimitReachedFormat", StringComparison.Ordinal))
      {
        format = "You can save up to {0} favorite routes. Remove one to add another.";
      }

      favoriteStatusMessage = string.Format(
        CultureInfo.CurrentCulture,
        format,
        MyTransportAppWASM.Core.Auth.UserSettings.MaxFavoriteRoutes);
      isFavoriteErrorStatus = true;
      StateHasChanged();
      return;
    }

    var updated = new List<FavoriteRoute>(favoriteRoutes.Count + 1) { candidate };
    updated.AddRange(favoriteRoutes);
    ClearFavoriteStatus();
    await PersistFavoriteRoutesAsync(updated);
  }

  private async Task RemoveFavoriteRouteAsync(FavoriteRoute favorite)
  {
    if (favorite is null || !await EnsureFavoritesLoadedAsync()) return;
    if (!favoriteRouteIds.Contains(favorite.Id)) return;

    var remaining = favoriteRoutes
        .Where(item => !string.Equals(item.Id, favorite.Id, StringComparison.OrdinalIgnoreCase))
        .ToList();
    ClearFavoriteStatus();
    await PersistFavoriteRoutesAsync(remaining);
  }

  private async Task SelectFavoriteRouteAsync(FavoriteRoute favorite)
  {
    if (_isDisposed || favorite is null) return;

    var seq = ++_routeRequestSeq;
    origin = favorite.Origin;
    destination = favorite.Destination;
    mode = string.IsNullOrWhiteSpace(favorite.TravelMode) ? "TRANSIT" : favorite.TravelMode;
    departureMode = "now";
    activeTab = "planner";
    isSearchPanelCollapsed = false;
    ClearFavoriteStatus();

    if (_mapAdapter.IsLoaded && !_isDisposed)
    {
      try
      {
        await Task.WhenAll(
            _mapAdapter.SetAutocompleteValueAsync("origin-input", origin).AsTask(),
            _mapAdapter.SetAutocompleteValueAsync("destination-input", destination).AsTask());
      }
      catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
      {
        if (!_isDisposed && Logger.IsEnabled(LogLevel.Debug))
        {
          Logger.LogDebug("Autocomplete sync for favorite route failed: {Message}", ex.Message);
        }
      }
    }

    if (_isDisposed || seq != _routeRequestSeq) return;
    await ShowRouteCoreAsync(favorite, seq);
  }

  private async Task PersistFavoriteRoutesAsync(List<FavoriteRoute> updatedRoutes)
  {
    _favoritesSubscription?.BumpSequence();
    SetFavoriteRoutes(updatedRoutes);
    if (!_isDisposed) StateHasChanged();

    try
    {
      await UserSettings.UpdateFavoriteRoutesAsync(updatedRoutes);
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed) Logger.LogWarning("Saving favorite routes failed: {Message}", ex.Message);
    }

    if (!_isDisposed) StateHasChanged();
  }
}
