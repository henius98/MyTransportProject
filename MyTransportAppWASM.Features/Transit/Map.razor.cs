using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map : FeatureComponentBase, IAsyncDisposable
{
  [Inject] private IJSRuntime JS { get; set; } = default!;
  [Inject] private IConfiguration Config { get; set; } = default!;
  [CascadingParameter] private ThemeService Theme { get; set; } = default!;
  [CascadingParameter] private LanguageService Language { get; set; } = default!;
  [CascadingParameter] private AuthSessionState? AuthState { get; set; }
  [Inject] private ILocationService LocationService { get; set; } = default!;
  [Inject] private IUserSettingsService UserSettings { get; set; } = default!;
  [Inject] private ILogger<Map> Logger { get; set; } = NullLogger<Map>.Instance;

  private TransitMapSession Session => GetFeatureService<TransitMapSession>();
  private IPlaceResolutionService PlaceResolution => GetFeatureService<IPlaceResolutionService>();

  private readonly TransitMapJsAdapter _mapAdapter = new();
  internal TransitMapJsAdapter MapAdapter => _mapAdapter;
  private DotNetObjectReference<Map>? objRef;
  private readonly CancellationTokenSource _cts = new();
  private string origin = "";
  private string destination = "";
  private string plannedOrigin = "";
  private string plannedDestination = "";
  private string mode = "TRANSIT";
  private string departureMode = "now";
  private DateTime departureDateTime = MalaysiaTime.Now.DateTime;
  private string activeTab = "tracker";
  private List<FavoriteRoute> favoriteRoutes = [];
  private HashSet<string> favoriteRouteIds = new(StringComparer.OrdinalIgnoreCase);
  private string favoriteStatusMessage = "";
  private bool isFavoriteErrorStatus;
  private int _favoritesLoadSeq;
  private bool _hasLoadedFavorites;
  private string? _loadedFavoritesUserId;
  private Task<bool>? _favoritesLoadTask;
  private string? _favoritesLoadTaskUserId;
  private int _routeRequestSeq;
  private bool _isDisposed;
  private bool isCollapsed;
  private bool isSearchPanelCollapsed;
  private Task _autocompleteTask = Task.CompletedTask;
  private Task _pollingTask = Task.CompletedTask;

  private sealed record TravelModeOption(string Value, string Icon, string LabelKey);
  private static readonly TravelModeOption[] TravelModeOptions =
  [
    new("TRANSIT", "🚌", "ModeTransit"),
    new("DRIVING", "🚗", "ModeDriving"),
    new("WALKING", "🚶", "ModeWalking"),
    new("BICYCLING", "🚲", "ModeBicycling"),
  ];

  private string MapContainerClass => Theme?.IsDarkMode == true ? "theme-dark" : "theme-light";
  private string MapOverlayClass => $"map-overlay {(isCollapsed ? "collapsed" : "")}".Trim();

  private void ToggleCollapse() => isCollapsed = !isCollapsed;
  private void ExpandSearchPanel() => isSearchPanelCollapsed = false;
  private static readonly string[] OverlayTabOrder = ["tracker", "planner", "favorites"];
  private ElementReference _tabTrackerRef;
  private ElementReference _tabPlannerRef;
  private ElementReference _tabFavoritesRef;
  private readonly Dictionary<string, ElementReference> _travelModeRefs = new(StringComparer.Ordinal);

  private void SelectTab(string tab)
  {
    activeTab = tab;
    ClearFavoriteStatus();
  }

  private async Task HandleTabKeyDown(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e)
  {
    var currentIndex = Array.IndexOf(OverlayTabOrder, activeTab);
    if (currentIndex < 0) currentIndex = 0;

    var nextIndex = e.Key switch
    {
      "ArrowRight" => (currentIndex + 1) % OverlayTabOrder.Length,
      "ArrowLeft" => (currentIndex - 1 + OverlayTabOrder.Length) % OverlayTabOrder.Length,
      "Home" => 0,
      "End" => OverlayTabOrder.Length - 1,
      _ => -1
    };

    if (nextIndex >= 0)
    {
      var nextTab = OverlayTabOrder[nextIndex];
      SelectTab(nextTab);
      var targetRef = nextTab switch
      {
        "planner" => _tabPlannerRef,
        "favorites" => _tabFavoritesRef,
        _ => _tabTrackerRef
      };
      await TryFocusAsync(targetRef);
    }
  }

  private async Task HandleTravelModeKeyDown(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e)
  {
    var currentIndex = Array.FindIndex(TravelModeOptions, opt => string.Equals(opt.Value, mode, StringComparison.Ordinal));
    if (currentIndex < 0) currentIndex = 0;

    var nextIndex = e.Key switch
    {
      "ArrowRight" or "ArrowDown" => (currentIndex + 1) % TravelModeOptions.Length,
      "ArrowLeft" or "ArrowUp" => (currentIndex - 1 + TravelModeOptions.Length) % TravelModeOptions.Length,
      _ => -1
    };

    if (nextIndex >= 0)
    {
      var nextMode = TravelModeOptions[nextIndex].Value;
      await SelectTravelMode(nextMode);
      if (_travelModeRefs.TryGetValue(nextMode, out var radioRef))
      {
        await TryFocusAsync(radioRef);
      }
    }
  }

  private static async Task TryFocusAsync(ElementReference element)
  {
    try
    {
      await element.FocusAsync();
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or InvalidOperationException)
    {
    }
  }

  private void ClearFavoriteStatus()
  {
    favoriteStatusMessage = "";
    isFavoriteErrorStatus = false;
  }

  private string EffectivePlannedOrigin =>
      !string.IsNullOrWhiteSpace(plannedOrigin) ? plannedOrigin : origin;

  private string EffectivePlannedDestination =>
      !string.IsNullOrWhiteSpace(plannedDestination) ? plannedDestination : destination;

  private void SetFavoriteRoutes(IReadOnlyList<FavoriteRoute>? routes)
  {
    favoriteRoutes = routes is null
        ? []
        : routes.Select(route => route with { }).ToList();
    favoriteRouteIds = new HashSet<string>(
        favoriteRoutes.Select(route => route.Id),
        StringComparer.OrdinalIgnoreCase);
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

  private async Task<bool> EnsureFavoritesLoadedAsync()
  {
    if (_isDisposed) return false;
    if (AuthState is { IsInitialized: false }) return false;

    var currentUserId = AuthState?.UserId;
    if (_hasLoadedFavorites && string.Equals(_loadedFavoritesUserId, currentUserId, StringComparison.Ordinal))
    {
      return true;
    }

    return await LoadFavoriteRoutesAsync(currentUserId);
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

      favoriteStatusMessage = string.Format(format, MyTransportAppWASM.Core.Auth.UserSettings.MaxFavoriteRoutes);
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
        if (!_isDisposed) Logger.LogDebug("Autocomplete sync for favorite route failed: {Message}", ex.Message);
      }
    }

    if (_isDisposed || seq != _routeRequestSeq) return;
    await ShowRouteCoreAsync(favorite, seq);
  }

  private async Task PersistFavoriteRoutesAsync(List<FavoriteRoute> updatedRoutes)
  {
    _favoritesLoadSeq++;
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

  private string SearchSummaryText
  {
    get
    {
      var from = origin.Trim();
      var to = destination.Trim();
      if (!string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to))
      {
        return $"{from} → {to}";
      }
      return Language["ExpandSearchPanel"];
    }
  }

  private async Task SelectTravelMode(string nextMode)
  {
    if (string.Equals(mode, nextMode, StringComparison.Ordinal)) return;
    mode = nextMode;
    if (!string.IsNullOrWhiteSpace(origin) && !string.IsNullOrWhiteSpace(destination))
    {
      await ShowRoute();
    }
  }

  private async Task SwapOriginAndDestination()
  {
    (origin, destination) = (destination, origin);
    if (_mapAdapter.IsLoaded && !_isDisposed)
    {
      await _mapAdapter.SwapAutocompleteLocationsAsync("origin-input", "destination-input");
    }
    if (!string.IsNullOrWhiteSpace(origin) && !string.IsNullOrWhiteSpace(destination) && Session.RouteOptions.Count > 0)
    {
      await ShowRoute();
    }
  }

  private Task SelectStaticProvider(ChangeEventArgs args)
  {
    var index = int.TryParse(args.Value?.ToString(), out var parsed) ? parsed : -1;
    return UpdateStaticOverlayAsync(() => Session.SelectStaticProviderAsync(index, _cts.Token));
  }

  private Task SelectStaticRoute(ChangeEventArgs args)
  {
    var routeId = args.Value?.ToString() ?? string.Empty;
    return UpdateStaticOverlayAsync(() => Session.SelectStaticRouteAsync(routeId, _cts.Token));
  }

  private Task SelectStaticDate(ChangeEventArgs args)
  {
    if (!Session.TrySetStaticDate(args.Value?.ToString()) || !Session.HasLoadedStaticMap)
    {
      return Task.CompletedTask;
    }

    return UpdateStaticOverlayAsync(() => Session.ReloadStaticRouteAsync(_cts.Token));
  }

  private int _staticOverlaySeq;

  private async Task UpdateStaticOverlayAsync(Func<Task<string?>> loadGeoJsonAsync, bool preserveSelectedVehicle = false)
  {
    var seq = ++_staticOverlaySeq;
    try
    {
      if (_mapAdapter.IsLoaded && !_isDisposed)
      {
        await _mapAdapter.ClearStaticRouteAsync(preserveSelectedVehicle);
      }

      var geoJson = await loadGeoJsonAsync();
      if (!_isDisposed && _mapAdapter.IsLoaded && seq == _staticOverlaySeq)
      {
        if (geoJson != null)
        {
          await _mapAdapter.ShowStaticRouteAsync(geoJson);
        }
        await SyncMarkersFromCacheAsync();
      }
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed && ex is JSException)
      {
        Logger.LogDebug("Static route map update failed: {Message}", ex.Message);
      }
    }
  }

  [JSInvokable]
  public async Task OnVehicleSelected(string providerName, string routeId, string routeShortName)
  {
    if (_isDisposed || !Session.HasStaticDataForProvider(providerName)) return;
    await UpdateStaticOverlayAsync(
      () => Session.SelectVehicleRouteAsync(providerName, routeId, routeShortName, _cts.Token),
      preserveSelectedVehicle: true);
    if (!_isDisposed) StateHasChanged();
  }

  [JSInvokable]
  public async Task OnVehicleDeselected(string providerName)
  {
    if (_isDisposed || !Session.HasStaticDataForProvider(providerName)) return;
    if (!Session.ClearVehicleRouteSelection(providerName)) return;
    await UpdateStaticOverlayAsync(() => Task.FromResult<string?>(null));
    if (!_isDisposed) StateHasChanged();
  }

  protected override Task OnInitializedAsync()
  {
    Session.ResetAuthFailure();

    if (Theme != null)
    {
      Theme.OnThemeChanged += OnThemeChanged;
    }

    if (UserSettings != null)
    {
      UserSettings.SyncStatusChanged += OnSettingsSyncStatusChanged;
    }

    // Fortune data is optional route decoration and must not delay the map's first render.
    return Task.CompletedTask;
  }

  protected override async Task OnParametersSetAsync()
  {
    if (_isDisposed) return;
    if (AuthState is { IsInitialized: false }) return;

    var currentUserId = AuthState?.UserId;
    if (_hasLoadedFavorites && string.Equals(_loadedFavoritesUserId, currentUserId, StringComparison.Ordinal))
    {
      return;
    }

    await LoadFavoriteRoutesAsync(currentUserId);
  }

  private Task<bool> LoadFavoriteRoutesAsync(string? userId)
  {
    if (_favoritesLoadTask is { IsCompleted: false }
        && string.Equals(_favoritesLoadTaskUserId, userId, StringComparison.Ordinal))
    {
      return _favoritesLoadTask;
    }

    if (!string.Equals(_loadedFavoritesUserId, userId, StringComparison.Ordinal))
    {
      _hasLoadedFavorites = false;
      _loadedFavoritesUserId = null;
      SetFavoriteRoutes(null);
      ClearFavoriteStatus();
    }

    var seq = ++_favoritesLoadSeq;
    _favoritesLoadTaskUserId = userId;
    _favoritesLoadTask = LoadFavoriteRoutesCoreAsync(userId, seq);
    return _favoritesLoadTask;
  }

  private async Task<bool> LoadFavoriteRoutesCoreAsync(string? userId, int seq)
  {
    try
    {
      var settings = await UserSettings.GetSettingsAsync();
      if (_isDisposed || seq != _favoritesLoadSeq) return false;

      _hasLoadedFavorites = true;
      _loadedFavoritesUserId = userId;
      SetFavoriteRoutes(settings?.FavoriteRoutes);
      ClearFavoriteStatus();
      return true;
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed)
      {
        Logger.LogDebug("Could not load favorite routes: {Message}", ex.Message);
      }
      return false;
    }
  }

  private void OnSettingsSyncStatusChanged()
  {
    if (!_isDisposed)
    {
      _ = InvokeAsync(StateHasChanged);
    }
  }

  private void OnThemeChanged()
  {
    if (!_isDisposed)
    {
      _ = InvokeAsync(UpdateMapThemeAsync);
    }
  }

  private async Task UpdateMapThemeAsync()
  {
    if (_mapAdapter.IsLoaded && !_isDisposed)
    {
      try
      {
        await _mapAdapter.SetMapThemeAsync(Theme.IsDarkMode);
      }
      catch (Exception ex)
      {
        if (!_isDisposed) Logger.LogDebug("Theme update failed: {Message}", ex.Message);
      }
    }
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (!firstRender) return;

    try
    {
      objRef = DotNetObjectReference.Create(this);
      // Start GPS/cache lookup concurrently with module loading so initial center is ready sooner
      var locationTask = LocationService.GetCurrentLocationAsync();
      await _mapAdapter.LoadAsync(JS);

      if (_isDisposed)
      {
        await _mapAdapter.DisposeAsync();
        return;
      }

      // Initialize autocomplete concurrently so it's not blocked by GPS loading
      _autocompleteTask = InitializeAutocompleteAsync();
      await InitializeMapOptimisticallyAsync(locationTask);

      if (_isDisposed) return;

      // Start periodic bus refresh using PeriodicTimer (WASM-friendly, no SynchronizationContext issues)
      _pollingTask = RunBusPollingLoopAsync(_cts.Token);
    }
    catch (Exception ex)
    {
      Logger.LogError("Init error: {Message}", ex.Message);
    }
  }

  /// <summary>
  /// Replaces System.Timers.Timer with PeriodicTimer for cleaner cancellation
  /// and no cross-thread marshalling issues in Blazor WASM.
  /// </summary>
  private async Task RunBusPollingLoopAsync(CancellationToken cancellationToken)
  {
    using var timer = new PeriodicTimer(Session.PollingInterval);

    try
    {
      while (await timer.WaitForNextTickAsync(cancellationToken))
      {
        if (await IsPageHiddenAsync())
        {
          continue;
        }
        await InvokeAsync(() => RefreshBusesAsync(force: false));
      }
    }
    catch (OperationCanceledException)
    {
      // Normal shutdown — timer was cancelled via CancellationTokenSource
    }
  }

  private async ValueTask<bool> IsPageHiddenAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed) return false;
    try
    {
      return await _mapAdapter.IsPageHiddenAsync();
    }
    catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
    {
      return false;
    }
  }

  private async Task InitializeMapOptimisticallyAsync(Task<Location?> locationTask)
  {
    if (!_mapAdapter.IsLoaded || _isDisposed) return;

    try
    {
      Session.ResetAuthFailure();
      var apiKey = Config["GoogleMaps:ApiKey"] ?? string.Empty;

      if (!locationTask.IsCompleted && LocationService.LastKnownLocation is null)
      {
        await Task.WhenAny(locationTask, Task.Delay(150));
        if (_isDisposed) return;
      }

      var resolvedEarly = locationTask.IsCompletedSuccessfully ? await locationTask : null;
      var initialLocation = resolvedEarly ?? LocationService.LastKnownLocation;
      var initialLat = initialLocation?.Latitude ?? Session.DefaultLatitude;
      var initialLng = initialLocation?.Longitude ?? Session.DefaultLongitude;

      var initMapTask = _mapAdapter.InitGoogleMapsAsync("map", initialLat, initialLng, 14, apiKey, objRef!,
        Theme.IsDarkMode ? "DARK" : "LIGHT", MalaysiaTime.IanaTimeZone).AsTask();

      if (resolvedEarly is null && !locationTask.IsCompleted)
      {
        Session.ReportGpsLoading();
        StateHasChanged();
      }

      var position = resolvedEarly ?? await locationTask;
      if (_isDisposed) return;

      if (position is not null)
      {
        await initMapTask;
        if (_isDisposed) return;

        var movedFromInitial = Math.Abs(position.Latitude - initialLat) > 1e-6
          || Math.Abs(position.Longitude - initialLng) > 1e-6;
        if (movedFromInitial)
        {
          await _mapAdapter.UpdateUserMarkerAsync(position.Latitude, position.Longitude);
        }

        Session.ReportLiveLocation();
        StateHasChanged();
        await Task.WhenAll(
          UpdateOriginFromLocation(position.Latitude, position.Longitude),
          RefreshBusesAsync()
        );
      }
      else
      {
        await initMapTask;
        if (_isDisposed) return;

        Session.ApplyFallbackLocation(initialLat, initialLng);
        await RefreshBusesAsync();
      }

      StateHasChanged();
    }
    catch (JSException ex)
    {
      Session.ReportMapError();
      Logger.LogWarning("initGoogleMaps failed: {Message}", ex.Message);
      if (!_isDisposed) StateHasChanged();
    }
  }

  private async Task UpdateOriginFromLocation(double lat, double lng)
  {
    if (_isDisposed || !string.IsNullOrEmpty(origin)) return;
    try
    {
      string? resolved = await PlaceResolution.ReverseGeocodeAsync(lat, lng);
      if (_isDisposed || string.IsNullOrEmpty(resolved)) return;
      origin = resolved;
      if (_mapAdapter.IsLoaded)
      {
        await _mapAdapter.SetAutocompleteValueAsync("origin-input", origin, new LatLngCoordinates(lat, lng));
      }
    }
    catch (Exception ex)
    {
      if (_isDisposed) return;
      Logger.LogDebug("Reverse geocode failed: {Message}", ex.Message);
    }
  }

  [JSInvokable]
  public void OnMapAuthError(string message)
  {
    if (_isDisposed) return;
    Session.SetAuthError(message);
    StateHasChanged();
  }

  [JSInvokable]
  public void UpdateOrigin(string value)
  {
    if (_isDisposed) return;
    origin = value;
    StateHasChanged();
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
      catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException) { }
    }
    if (!_isDisposed) StateHasChanged();
  }

  [JSInvokable]
  public void UpdateDestination(string value)
  {
    if (_isDisposed) return;
    destination = value;
    StateHasChanged();
  }

  [JSInvokable]
  public async Task OnRouteSelected(int routeId)
  {
    if (_isDisposed) return;
    if (Session.SetActiveRoute(routeId, announceRoute: true, filterVehicles: true))
    {
      await SyncMarkersFromCacheAsync();
      if (!_isDisposed) StateHasChanged();
    }
  }

  private async Task InitializeAutocompleteAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || objRef is null) return;
    var apiKey = Config["GoogleMaps:ApiKey"] ?? string.Empty;

    try
    {
      await Task.WhenAll(
          _mapAdapter.InitAutocompleteAsync("origin-input", objRef, "UpdateOrigin", apiKey).AsTask(),
          _mapAdapter.InitAutocompleteAsync("destination-input", objRef, "UpdateDestination", apiKey).AsTask()
      );
    }
    catch (Exception ex)
    {
      if (!_isDisposed) Logger.LogDebug("Autocomplete init failed: {Message}", ex.Message);
    }
  }

  private async Task RequestManualLocationUpdate()
  {
    var position = await LocationService.GetCurrentLocationAsync(forceRefresh: true);
    if (_isDisposed || position == null || !_mapAdapter.IsLoaded) return;

    try
    {
      await _mapAdapter.UpdateUserMarkerAsync(position.Latitude, position.Longitude);
      var resolved = await PlaceResolution.ReverseGeocodeAsync(position.Latitude, position.Longitude);
      if (!string.IsNullOrEmpty(resolved)) origin = resolved;

      if (_isDisposed || !_mapAdapter.IsLoaded) return;
      await _mapAdapter.SetAutocompleteValueAsync("origin-input", origin,
        new LatLngCoordinates(position.Latitude, position.Longitude));
      await RefreshBusesAsync();
      StateHasChanged();
    }
    catch (Exception ex)
    {
      if (_isDisposed) return;
      Logger.LogWarning("Manual location update failed: {Message}", ex.Message);
    }
  }

  private async Task ResetRoutesAndRefreshBusesAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.MapAuthFailed) return;
    await ClearAllRoutesForRefreshAsync();
    await RefreshBusesAsync(force: true);
  }

  private async Task RefreshBusesAsync(bool force = true)
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.MapAuthFailed) return;
    var previousStatus = Session.LocationStatus;
    var result = await Session.RefreshVehiclesAsync(force, _cts.Token);
    if (_isDisposed || result == null || !_mapAdapter.IsLoaded || Session.MapAuthFailed) return;

    try
    {
      if (force || result.VehiclesChanged)
      {
        await _mapAdapter.SyncMarkersAsync(result.Vehicles);
      }
      if (!_isDisposed && (force || result.VehiclesChanged || !string.Equals(previousStatus, Session.LocationStatus, StringComparison.Ordinal)))
      {
        StateHasChanged();
      }
    }
    catch (OperationCanceledException) { }
    catch (ObjectDisposedException) { }
    catch (Exception ex)
    {
      if (!_isDisposed) Logger.LogWarning("syncMarkers failed: {Message}", ex.Message);
    }
  }

  private async Task SyncMarkersFromCacheAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.MapAuthFailed) return;
    try
    {
      await _mapAdapter.SyncMarkersAsync(Session.GetDisplayedVehicles());
    }
    catch (OperationCanceledException) { }
    catch (ObjectDisposedException) { }
    catch (Exception ex)
    {
      if (!_isDisposed) Logger.LogWarning("syncMarkers failed: {Message}", ex.Message);
    }
  }

  private Task ShowRoute() => ShowRouteCoreAsync(preferredFavorite: null);

  private async Task ShowRouteCoreAsync(FavoriteRoute? preferredFavorite, int? requestSeq = null)
  {
    if (!_mapAdapter.IsLoaded || _isDisposed) return;

    var seq = requestSeq ?? ++_routeRequestSeq;
    ClearFavoriteStatus();
    var wasFiltered = Session.HasActiveVehicleFilter;
    if (!Session.TryBeginRouteCalculation(origin, destination))
    {
      StateHasChanged();
      return;
    }

    var requestOrigin = origin.Trim();
    var requestDestination = destination.Trim();
    var requestMode = mode;

    try
    {
      StateHasChanged();
      if (wasFiltered)
      {
        await SyncMarkersFromCacheAsync();
        if (_isDisposed || seq != _routeRequestSeq) return;
      }

      if (!string.Equals(requestMode, "TRANSIT", StringComparison.Ordinal))
      {
        plannedOrigin = "";
        plannedDestination = "";
        var routeFound = await _mapAdapter.ShowRouteByNameAsync(requestOrigin, requestDestination, requestMode);
        if (_isDisposed || seq != _routeRequestSeq) return;
        Session.ApplyNonTransitRouteResult(requestMode, routeFound);
        StateHasChanged();
        return;
      }

      TransitRouteRequestOptions? routeOptions = string.Equals(departureMode, "now", StringComparison.Ordinal)
        ? null
        : new TransitRouteRequestOptions(
          departureMode,
          MalaysiaTime.At(departureDateTime).ToString("O"));

      var googleRoutes = await _mapAdapter.GetTransitRoutesAsync(requestOrigin, requestDestination, routeOptions);
      if (_isDisposed || seq != _routeRequestSeq) return;
      var options = await Session.EnrichTransitRoutesAsync(googleRoutes, _cts.Token);
      if (_isDisposed || seq != _routeRequestSeq) return;

      plannedOrigin = requestOrigin;
      plannedDestination = requestDestination;

      if (options.Count > 0)
      {
        var matchedFavorite = preferredFavorite is not null
          ? FavoriteRouteHelper.FindMatchingRoute(options, preferredFavorite)
          : null;
        if (matchedFavorite is not null)
        {
          Session.SetActiveRoute(matchedFavorite.OriginalRoute.RouteId, announceRoute: true, filterVehicles: true);
          isSearchPanelCollapsed = true;
        }

        var routeData = options.Select(r => new RenderedRouteSummary(
          Id: r.OriginalRoute.RouteId,
          Path: r.OriginalRoute.EncodedPolyline,
          HasLiveBus: r.HasLiveBus,
          DurationSeconds: r.OriginalRoute.DurationSeconds,
          LocalizedDuration: r.OriginalRoute.LocalizedDuration,
          HeadwayMinutes: r.OriginalRoute.HeadwayMinutes)).ToList();

        await _mapAdapter.DrawMultipleRoutesAsync(routeData, Session.ActiveRouteId, objRef!);
        if (_isDisposed || seq != _routeRequestSeq) return;
        if (matchedFavorite is not null)
        {
          await SyncMarkersFromCacheAsync();
          if (_isDisposed || seq != _routeRequestSeq) return;
        }
      }

      StateHasChanged();
    }
    catch (Exception ex)
    {
      if (_isDisposed || seq != _routeRequestSeq) return;
      Session.ReportRouteFailure();
      Logger.LogWarning("Route display failed: {Message}", ex.Message);
      StateHasChanged();
    }
  }

  private async Task SelectRoute(EnrichedRoute route)
  {
    if (_isDisposed) return;
    Session.SetActiveRoute(route.OriginalRoute.RouteId, announceRoute: true, filterVehicles: true);
    isSearchPanelCollapsed = true;
    if (!_mapAdapter.IsLoaded)
    {
      StateHasChanged();
      return;
    }

    try
    {
      await _mapAdapter.SetActiveRouteAsync(Session.ActiveRouteId);
      await SyncMarkersFromCacheAsync();
      if (!_isDisposed) StateHasChanged();
    }
    catch (Exception ex)
    {
      Logger.LogWarning("SelectRoute failed: {Message}", ex.Message);
      if (!_isDisposed) StateHasChanged();
    }
  }

  private async Task ClearRoute()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed) return;

    _routeRequestSeq++;
    Session.ClearRoutes();
    plannedOrigin = "";
    plannedDestination = "";
    ClearFavoriteStatus();
    isSearchPanelCollapsed = false;
    await TryInvokeMapCleanupAsync(() => _mapAdapter.ClearRouteAsync(), "Clear route failed");
    if (_isDisposed) return;
    await SyncMarkersFromCacheAsync();
    if (!_isDisposed) StateHasChanged();
  }

  private async Task ClearAllRoutesForRefreshAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.MapAuthFailed) return;

    var wasFiltered = Session.HasActiveVehicleFilter;
    _staticOverlaySeq++;
    _routeRequestSeq++;
    Session.ClearAllRoutes(announce: false);
    plannedOrigin = "";
    plannedDestination = "";
    ClearFavoriteStatus();
    isSearchPanelCollapsed = false;

    await TryInvokeMapCleanupAsync(() => _mapAdapter.ClearStaticRouteAsync(), "Refresh buses static route reset failed");
    await TryInvokeMapCleanupAsync(() => _mapAdapter.ClearRouteAsync(), "Refresh buses route reset failed");
    if (_isDisposed) return;
    if (wasFiltered)
    {
      await SyncMarkersFromCacheAsync();
    }
    if (!_isDisposed) StateHasChanged();
  }

  private async Task TryInvokeMapCleanupAsync(Func<ValueTask> cleanupAction, string failureAction)
  {
    if (!_mapAdapter.IsLoaded || _isDisposed) return;

    try
    {
      await cleanupAction();
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed) Logger.LogWarning("{Action}: {Message}", failureAction, ex.Message);
    }
  }

  public async ValueTask DisposeAsync()
  {
    if (_isDisposed) return;
    _isDisposed = true;

    objRef?.Dispose();
    if (Theme != null)
    {
      Theme.OnThemeChanged -= OnThemeChanged;
    }

    if (UserSettings != null)
    {
      UserSettings.SyncStatusChanged -= OnSettingsSyncStatusChanged;
    }

    await _cts.CancelAsync();
    try
    {
      await Task.WhenAll(_autocompleteTask, _pollingTask);
    }
    catch (Exception)
    {
      // Normal during disposal or cancellation
    }
    _cts.Dispose();
    if (TryGetCachedFeatureService<TransitMapSession>(out var session))
    {
      session.Dispose();
    }

    if (_mapAdapter.IsLoaded)
    {
      try
      {
        await _mapAdapter.CleanupMapAsync();
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException) { }
      await _mapAdapter.DisposeAsync();
    }
  }
}
