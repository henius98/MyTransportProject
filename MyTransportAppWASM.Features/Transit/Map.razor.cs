using Microsoft.Extensions.Logging;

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
  [Inject] private ILogger<Map> Logger { get; set; } = default!;

  private NavigationManager? Navigation => GetOptionalService<NavigationManager>();
  private IApiKeyRotationService? ApiKeyRotation => GetOptionalService<IApiKeyRotationService>();
  private AppStateService? AppState => GetOptionalService<AppStateService>();
  private TransitMapSession Session => GetFeatureService<TransitMapSession>();
  private MapWeatherCoordinator MapWeather => GetFeatureService<MapWeatherCoordinator>();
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
  private int _routeRequestSeq;
  private bool _isDisposed;
  private bool isCollapsed;
  private bool isSearchPanelCollapsed;
  private bool isUserMarkerPinned;
  private bool isLocatingUser;
  private bool showGoogleMapsKeyReloadBanner;
  private bool hasUserInteractedWithRoute;
  private string _bootstrappedGoogleMapsKey = string.Empty;
  private const int MinLocateZoom = 15;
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
  private bool HasActivePlannedRoute => Session.RouteOptions.Count > 0 || _lastNonTransitRouteOutcome is { Found: true };
  private string LocateMeAriaLabel => isUserMarkerPinned
    ? Language.GetOrDefault("LocateMePinnedHint", "Reset to my live GPS location")
    : Language.GetOrDefault("MyLocationBtn", "My Location");

  private JsUserMarkerLabels BuildUserMarkerLabels() =>
    new(
      Language.GetOrDefault("UserMarkerYou", "YOU"),
      Language.GetOrDefault("UserMarkerPinned", "PINNED"),
      Language.GetOrDefault("MyLocationBtn", "My Location"),
      Language.GetOrDefault("UserMarkerPinnedTitle", "Pinned origin — drag or tap My Location to reset to GPS"));

  private void ToggleCollapse() => isCollapsed = !isCollapsed;
  private void ExpandSearchPanel() => isSearchPanelCollapsed = false;
  private void CollapseSearchPanel()
  {
    if (HasActivePlannedRoute)
    {
      isSearchPanelCollapsed = true;
    }
  }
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

  private string EffectivePlannedOrigin =>
      !string.IsNullOrWhiteSpace(plannedOrigin) ? plannedOrigin : origin;

  private string EffectivePlannedDestination =>
      !string.IsNullOrWhiteSpace(plannedDestination) ? plannedDestination : destination;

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
      if (_isDisposed) return;

      if (!string.IsNullOrWhiteSpace(origin))
      {
        try
        {
          var swappedOrigin = await _mapAdapter.GetAutocompleteLocationAsync("origin-input", origin);
          if (_isDisposed) return;
          if (swappedOrigin is not null && GeoMath.IsValidCoordinates(swappedOrigin.Lat, swappedOrigin.Lng))
          {
            isUserMarkerPinned = true;
            await _mapAdapter.UpdateUserMarkerAsync(swappedOrigin.Lat, swappedOrigin.Lng, pulse: false, pinned: true);
            if (_isDisposed) return;
            await UpdateUserPosition(swappedOrigin.Lat, swappedOrigin.Lng);
            if (_isDisposed) return;
          }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
        {
          if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
          {
            Logger.LogDebug("User marker sync after swap failed: {Message}", ex.Message);
          }
        }
      }
    }
    if (!string.IsNullOrWhiteSpace(origin) && !string.IsNullOrWhiteSpace(destination) && HasActivePlannedRoute)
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
          await _mapAdapter.ShowStaticRouteAsync(geoJson, BuildStaticBusynessPayload());
        }
        await SyncMarkersFromCacheAsync();
      }
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Static route map update failed: {Message}", ex.Message);
      }
    }
  }

  protected override Task OnInitializedAsync()
  {
    Session.ResetAuthFailure();

    if (Theme != null)
    {
      Theme.OnThemeChanged += OnThemeChanged;
    }

    if (Language != null)
    {
      Language.OnLanguageChanged += OnLanguageChanged;
    }

    if (UserSettings != null)
    {
      UserSettings.SyncStatusChanged += OnSettingsSyncStatusChanged;
      InitializeFavoritesSubscription();
    }

    // Fortune data is optional route decoration and must not delay the map's first render.
    return Task.CompletedTask;
  }

  protected override async Task OnParametersSetAsync()
  {
    if (_isDisposed) return;
    await EnsureFavoritesLoadedAsync();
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

  private void OnLanguageChanged()
  {
    if (!_isDisposed)
    {
      _ = InvokeAsync(SyncUserMarkerLabelsAsync);
    }
  }

  private async Task SyncUserMarkerLabelsAsync()
  {
    if (_mapAdapter.IsLoaded && !_isDisposed && !Session.MapAuthFailed)
    {
      try
      {
        await _mapAdapter.SetUserMarkerLabelsAsync(BuildUserMarkerLabels());
        await SyncStaticBusynessViewAsync();
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
      {
        if (!_isDisposed && ex is JSException && Logger.IsEnabled(LogLevel.Debug))
        {
          Logger.LogDebug("User marker label sync failed: {Message}", ex.Message);
        }
      }
    }
    if (!_isDisposed) StateHasChanged();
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
        if (!_isDisposed && Logger.IsEnabled(LogLevel.Debug))
        {
          Logger.LogDebug("Theme update failed: {Message}", ex.Message);
        }
      }
    }
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (!firstRender) return;

    try
    {
      objRef = DotNetObjectReference.Create(this);
      if (ApiKeyRotation is not null)
      {
        ApiKeyRotation.KeysChanged += HandleApiKeysChanged;
      }

      // Restore route planner inputs if we just reloaded to switch Google Maps keys mid-session.
      var stashedRoute = ApiKeyRotation is not null
        ? await ApiKeyRotation.ConsumeMapRouteInputsAsync(_cts.Token)
        : null;
      if (!_isDisposed && stashedRoute is not null)
      {
        ApplyStashedRouteInputs(stashedRoute);
      }

      // Start GPS/cache lookup concurrently with module loading so initial center is ready sooner
      var locationTask = LocationService.GetCurrentLocationAsync();
      var weatherPrefsTask = MapWeather.LoadPreferencesAsync();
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

      if (stashedRoute is not null)
      {
        await _autocompleteTask;
        if (!_isDisposed && _mapAdapter.IsLoaded)
        {
          if (!string.IsNullOrEmpty(origin))
          {
            await _mapAdapter.SetAutocompleteValueAsync("origin-input", origin);
          }
          if (!string.IsNullOrEmpty(destination))
          {
            await _mapAdapter.SetAutocompleteValueAsync("destination-input", destination);
          }
        }
      }

      await weatherPrefsTask;
      if (!_isDisposed && _mapAdapter.IsLoaded && !Session.MapAuthFailed)
      {
        if (MapWeather.Preferences.NeedsViewportUpdates)
        {
          await TryInvokeMapCleanupAsync(
            () => _mapAdapter.SetViewportWeatherReportingAsync(true),
            "Enable viewport weather reporting failed");
        }

        if (MapWeather.Preferences.ShowRainRadar)
        {
          var radarTemplate = await MapWeather.ResolveRainRadarTileUrlTemplateAsync(cancellationToken: _cts.Token);
          if (!_isDisposed && !string.IsNullOrEmpty(radarTemplate))
          {
            await TryInvokeMapCleanupAsync(
              () => _mapAdapter.SetWeatherTileOverlayAsync(radarTemplate),
              "Enable weather radar overlay failed");
          }
        }

        if (!_isDisposed && MapWeather.Preferences.AnyEnabled)
        {
          StateHasChanged();
        }
      }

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
      var apiKey = await ResolveGoogleMapsApiKeyAsync();
      if (_isDisposed) return;
      _bootstrappedGoogleMapsKey = apiKey;
      ApiKeyRotation?.RecordGoogleMapsBootstrapped(apiKey);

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
        Theme.IsDarkMode ? "DARK" : "LIGHT", MalaysiaTime.IanaTimeZone, BuildUserMarkerLabels()).AsTask();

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
      if (Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Reverse geocode failed: {Message}", ex.Message);
      }
    }
  }

  private async Task InitializeAutocompleteAsync()
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || objRef is null) return;
    var apiKey = await ResolveGoogleMapsApiKeyAsync();
    if (_isDisposed) return;

    try
    {
      await Task.WhenAll(
          _mapAdapter.InitAutocompleteAsync("origin-input", objRef, "UpdateOrigin", apiKey).AsTask(),
          _mapAdapter.InitAutocompleteAsync("destination-input", objRef, "UpdateDestination", apiKey).AsTask()
      );
    }
    catch (Exception ex)
    {
      if (!_isDisposed && Logger.IsEnabled(LogLevel.Debug))
      {
        Logger.LogDebug("Autocomplete init failed: {Message}", ex.Message);
      }
    }
  }

  private async Task RequestManualLocationUpdate()
  {
    if (isLocatingUser || _isDisposed) return;

    isLocatingUser = true;
    StateHasChanged();

    try
    {
      var position = await LocationService.GetCurrentLocationAsync(forceRefresh: true);
      if (_isDisposed || position == null || !_mapAdapter.IsLoaded) return;

      LocationService.UpdateLocation(position.Latitude, position.Longitude, position.Accuracy);
      await _mapAdapter.UpdateUserMarkerAsync(position.Latitude, position.Longitude, minZoom: MinLocateZoom, pulse: true);
      if (_isDisposed) return;
      isUserMarkerPinned = false;

      if (!HasActivePlannedRoute)
      {
        var resolved = await PlaceResolution.ReverseGeocodeAsync(position.Latitude, position.Longitude, _cts.Token);
        if (_isDisposed || !_mapAdapter.IsLoaded) return;
        origin = !string.IsNullOrWhiteSpace(resolved)
          ? resolved
          : FormattableString.Invariant($"{position.Latitude:F5}, {position.Longitude:F5}");

        await _mapAdapter.SetAutocompleteValueAsync("origin-input", origin,
          new LatLngCoordinates(position.Latitude, position.Longitude));
      }

      await RefreshBusesAsync();
    }
    catch (Exception ex)
    {
      if (_isDisposed) return;
      Logger.LogWarning("Manual location update failed: {Message}", ex.Message);
    }
    finally
    {
      isLocatingUser = false;
      if (!_isDisposed) StateHasChanged();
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
    ResetRouteWeatherState();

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
        var outcome = await _mapAdapter.ShowRouteWithEndpointsByNameAsync(requestOrigin, requestDestination, requestMode);
        if (_isDisposed || seq != _routeRequestSeq) return;
        _lastNonTransitRouteOutcome = outcome.Found ? outcome : null;
        Session.ApplyNonTransitRouteResult(requestMode, outcome.Found);
        isSearchPanelCollapsed = outcome.Found;
        if (outcome.Found && MapWeather.Preferences.ShowRouteWeather)
        {
          await RefreshNonTransitRouteWeatherAsync(outcome);
          if (_isDisposed || seq != _routeRequestSeq) return;
        }
        else
        {
          _routeWeatherSeq++;
          MapWeather.ClearRouteWeather();
        }
        StateHasChanged();
        return;
      }

      _lastNonTransitRouteOutcome = null;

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
        isSearchPanelCollapsed = true;
        var matchedFavorite = preferredFavorite is not null
          ? FavoriteRouteHelper.FindMatchingRoute(options, preferredFavorite)
          : null;
        if (matchedFavorite is not null)
        {
          Session.SetActiveRoute(matchedFavorite.OriginalRoute.RouteId, announceRoute: true, filterVehicles: true);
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
        if (MapWeather.Preferences.ShowRouteWeather)
        {
          await RefreshActiveTransitRouteWeatherAsync();
          if (_isDisposed || seq != _routeRequestSeq) return;
        }
      }
      else
      {
        isSearchPanelCollapsed = false;
      }

      StateHasChanged();
    }
    catch (Exception ex)
    {
      if (_isDisposed || seq != _routeRequestSeq) return;
      isSearchPanelCollapsed = false;
      Session.ReportRouteFailure();
      Logger.LogWarning("Route display failed: {Message}", ex.Message);

      if (ex is JSException jsEx
          && ApiKeyRotation is not null
          && PlaceResolutionService.TryClassifyGoogleMapsFailure(jsEx.Message, out var failureKind))
      {
        var hasNext = await ApiKeyRotation.ReportFailureAsync(
          ApiKeyProvider.GoogleMaps,
          _bootstrappedGoogleMapsKey,
          failureKind,
          CancellationToken.None);
        if (!_isDisposed && hasNext)
        {
          showGoogleMapsKeyReloadBanner = true;
        }
      }

      if (!_isDisposed) StateHasChanged();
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
      if (MapWeather.Preferences.ShowRouteWeather)
      {
        await RefreshActiveTransitRouteWeatherAsync();
      }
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
    ResetRouteWeatherState();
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
    ResetRouteWeatherState();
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

    if (Language != null)
    {
      Language.OnLanguageChanged -= OnLanguageChanged;
    }

    if (UserSettings != null)
    {
      UserSettings.SyncStatusChanged -= OnSettingsSyncStatusChanged;
    }

    if (ApiKeyRotation is not null)
    {
      ApiKeyRotation.KeysChanged -= HandleApiKeysChanged;
    }
    _favoritesSubscription?.Dispose();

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

    if (TryGetCachedFeatureService<MapWeatherCoordinator>(out var mapWeather))
    {
      mapWeather.Dispose();
    }

    if (_mapAdapter.IsLoaded)
    {
      try
      {
        await _mapAdapter.CleanupMapAsync();
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException) { }
    }
    await _mapAdapter.DisposeAsync();

    GC.SuppressFinalize(this);
  }
}
