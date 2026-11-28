using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Features.Transit.Services;

public sealed class TransitMapSession : IDisposable
{
  private readonly ITransitTrackingService _transitTracking;
  private readonly ITransportStaticDataService _staticData;
  private readonly ILocationService _locationService;
  private readonly ILogger<TransitMapSession> _logger;
  private int _refreshInProgress;
  private int _staticProviderSeq;
  private int _staticRouteSeq;
  private bool _disposed;

  public TransitMapSession(
    ITransitTrackingService transitTracking,
    ITransportStaticDataService staticData,
    ILocationService locationService,
    IOptions<TransitOptions> transitOptions,
    IOptions<DefaultLocationOptions> defaultLocationOptions,
    ILogger<TransitMapSession>? logger = null)
  {
    _transitTracking = transitTracking;
    _staticData = staticData;
    _locationService = locationService;
    _logger = logger ?? NullLogger<TransitMapSession>.Instance;

    (DefaultLatitude, DefaultLongitude) = defaultLocationOptions.Value.ResolveCoordinates();

    var options = transitOptions.Value;
    Providers = options.Providers;
    PollingInterval = TimeSpan.FromSeconds(Math.Max(5, options.Polling.IntervalSeconds));
  }

  public double DefaultLatitude { get; }
  public double DefaultLongitude { get; }
  public IReadOnlyList<TransportProvider> Providers { get; }
  public TimeSpan PollingInterval { get; }

  public string LocationStatus { get; private set; } = "Initializing...";
  public bool MapAuthFailed { get; private set; }
  public bool IsErrorStatus { get; private set; }

  public int SelectedStaticProviderIndex { get; private set; } = -1;
  public string SelectedStaticRouteId { get; private set; } = string.Empty;
  public string SelectedStaticDate { get; private set; } = DefaultStaticDate();
  public bool HasLoadedStaticMap { get; private set; }
  public List<StaticRoute> StaticRoutes { get; private set; } = [];
  public string StaticStatus { get; private set; } = string.Empty;
  public bool IsStaticErrorStatus { get; private set; }

  private void SetLocationStatus(string status, bool isError = false)
  {
    LocationStatus = status;
    IsErrorStatus = isError;
  }

  private void SetStaticStatus(string status, bool isError = false)
  {
    StaticStatus = status;
    IsStaticErrorStatus = isError;
  }

  public List<EnrichedRoute> RouteOptions { get; private set; } = [];
  public int ActiveRouteId { get; private set; } = -1;
  public bool IsRouteVehicleFilterActive { get; private set; }
  public bool IsStaticRouteVehicleFilterActive { get; private set; }
  public bool HasActiveVehicleFilter => IsRouteVehicleFilterActive || IsStaticRouteVehicleFilterActive;

  public IReadOnlyList<BusLocation> GetDisplayedVehicles() =>
    FilterDisplayedVehicles(_transitTracking.CachedVehicles);

  public TransportStaticData? SelectedStaticData =>
    SelectedStaticProviderIndex >= 0
    && SelectedStaticProviderIndex < Providers.Count
    && Providers[SelectedStaticProviderIndex].HasStaticData
      ? Providers[SelectedStaticProviderIndex].StaticData
      : null;

  public void ResetAuthFailure() => MapAuthFailed = false;

  public void ReportGpsLoading() => SetLocationStatus("Loading GPS...");

  public void ReportLiveLocation() => SetLocationStatus("Live");

  public void ReportMapError() => SetLocationStatus("Map error", isError: true);

  public void ReportRouteFailure() => SetLocationStatus("Route calculation failed.", isError: true);

  public void SetAuthError(string message)
  {
    MapAuthFailed = true;
    SetLocationStatus(message, isError: true);
  }

  public void ApplyFallbackLocation(double initialLat, double initialLng)
  {
    if (_locationService.LastKnownLocation is null)
    {
      _locationService.UpdateLocation(initialLat, initialLng);
      SetLocationStatus("Using default location");
    }
    else
    {
      SetLocationStatus("Using cached location");
    }
  }

  public Task<TransitTrackingResult?> UpdateUserPositionAsync(double lat, double lng, CancellationToken cancellationToken = default)
  {
    _locationService.UpdateLocation(lat, lng);
    return RefreshVehiclesAsync(force: true, cancellationToken);
  }

  public async Task<TransitTrackingResult?> RefreshVehiclesAsync(bool force, CancellationToken cancellationToken = default)
  {
    var pos = _locationService.LastKnownLocation;
    if (_disposed || pos == null || MapAuthFailed || cancellationToken.IsCancellationRequested) return null;

    if (Interlocked.CompareExchange(ref _refreshInProgress, 1, 0) != 0) return null;

    try
    {
      var result = await _transitTracking.RefreshVehiclesAsync(pos.Latitude, pos.Longitude, force, cancellationToken);
      if (_disposed || result is null) return null;
      if (!MapAuthFailed)
      {
        var hasFeedFailure = result.Vehicles.Count == 0 && (result.FailedProviderCount > 0 || result.ExpiredProviderCount > 0);
        SetLocationStatus(result.StatusMessage, hasFeedFailure);
      }
      return result with { Vehicles = FilterDisplayedVehicles(result.Vehicles) };
    }
    catch (OperationCanceledException)
    {
      return null;
    }
    catch (ObjectDisposedException)
    {
      return null;
    }
    catch (Exception ex)
    {
      _logger.LogWarning("RefreshBusPosition failed: {Message}", ex.Message);
      return null;
    }
    finally
    {
      Interlocked.Exchange(ref _refreshInProgress, 0);
    }
  }

  public async Task<string?> SelectStaticProviderAsync(int index, CancellationToken cancellationToken = default)
  {
    var providerSeq = Interlocked.Increment(ref _staticProviderSeq);
    Interlocked.Increment(ref _staticRouteSeq);

    SelectedStaticProviderIndex = index;
    SelectedStaticRouteId = string.Empty;
    HasLoadedStaticMap = false;
    IsStaticRouteVehicleFilterActive = false;
    StaticRoutes = [];

    var source = SelectedStaticData;
    if (source == null)
    {
      SetStaticStatus(string.Empty);
      return null;
    }

    SetStaticStatus("Loading routes...");
    try
    {
      var routes = await _staticData.GetRoutesAsync(source, cancellationToken);
      if (_disposed || providerSeq != Volatile.Read(ref _staticProviderSeq)) return null;

      StaticRoutes = routes;
      SetStaticStatus(StaticRoutes.Count == 0
        ? "No routes available."
        : "Select a route to view its map.");
      return null;
    }
    catch (OperationCanceledException)
    {
      return null;
    }
    catch (Exception ex)
    {
      if (_disposed || providerSeq != Volatile.Read(ref _staticProviderSeq)) return null;
      SetStaticStatus("Static routes unavailable.", isError: true);
      _logger.LogWarning("Static route list failed: {Message}", ex.Message);
      return null;
    }
  }

  public bool HasStaticDataForProvider(string? providerName) =>
    FindStaticProviderIndex(providerName) >= 0;

  public async Task<string?> SelectStaticRouteAsync(string routeId, CancellationToken cancellationToken = default)
  {
    var providerSeq = Volatile.Read(ref _staticProviderSeq);
    var routeSeq = Interlocked.Increment(ref _staticRouteSeq);

    var source = SelectedStaticData;
    if (source == null)
    {
      SelectedStaticRouteId = string.Empty;
      HasLoadedStaticMap = false;
      IsStaticRouteVehicleFilterActive = false;
      SetStaticStatus(string.Empty);
      return null;
    }

    if (string.IsNullOrWhiteSpace(routeId))
    {
      SelectedStaticRouteId = string.Empty;
      HasLoadedStaticMap = true;
      IsStaticRouteVehicleFilterActive = false;
      return await LoadStaticRouteMapAsync(source, string.Empty, providerSeq, routeSeq, cancellationToken);
    }

    var resolvedRouteId = ResolveStaticRouteId(StaticRoutes, routeId, null);
    if (string.IsNullOrEmpty(resolvedRouteId))
    {
      SelectedStaticRouteId = string.Empty;
      HasLoadedStaticMap = false;
      IsStaticRouteVehicleFilterActive = false;
      SetStaticStatus("Static route map unavailable.", isError: true);
      return null;
    }

    SelectedStaticRouteId = resolvedRouteId;
    HasLoadedStaticMap = true;
    IsStaticRouteVehicleFilterActive = true;
    IsRouteVehicleFilterActive = false;

    return await LoadStaticRouteMapAsync(source, resolvedRouteId, providerSeq, routeSeq, cancellationToken);
  }

  public bool TrySetStaticDate(string? serviceDate)
  {
    if (!TryNormalizeStaticDate(serviceDate, out var normalized))
    {
      return false;
    }

    if (string.Equals(SelectedStaticDate, normalized, StringComparison.Ordinal))
    {
      return false;
    }

    SelectedStaticDate = normalized;
    return true;
  }

  public Task<string?> SelectStaticDateAsync(string? serviceDate, CancellationToken cancellationToken = default)
  {
    if (!TrySetStaticDate(serviceDate) || !HasLoadedStaticMap)
    {
      return Task.FromResult<string?>(null);
    }

    return ReloadStaticRouteAsync(cancellationToken);
  }

  public async Task<string?> ReloadStaticRouteAsync(CancellationToken cancellationToken = default)
  {
    var source = SelectedStaticData;
    if (_disposed || source == null || !HasLoadedStaticMap)
    {
      return null;
    }

    var providerSeq = Volatile.Read(ref _staticProviderSeq);
    var routeSeq = Interlocked.Increment(ref _staticRouteSeq);
    return await LoadStaticRouteMapAsync(source, SelectedStaticRouteId, providerSeq, routeSeq, cancellationToken);
  }

  public async Task<string?> SelectVehicleRouteAsync(
    string? providerName,
    string? routeId,
    string? routeShortName = null,
    CancellationToken cancellationToken = default)
  {
    var providerIndex = FindStaticProviderIndex(providerName);
    if (providerIndex < 0) return null;

    var candidateId = routeId?.Trim();
    var candidateShortName = routeShortName?.Trim();
    if (string.IsNullOrEmpty(candidateId) && string.IsNullOrEmpty(candidateShortName)) return null;

    int providerSeq;
    int routeSeq;
    if (SelectedStaticProviderIndex != providerIndex || StaticRoutes.Count == 0)
    {
      providerSeq = Interlocked.Increment(ref _staticProviderSeq);
      routeSeq = Interlocked.Increment(ref _staticRouteSeq);

      SelectedStaticProviderIndex = providerIndex;
      SelectedStaticRouteId = string.Empty;
      HasLoadedStaticMap = false;
      IsStaticRouteVehicleFilterActive = false;
      StaticRoutes = [];
    }
    else
    {
      providerSeq = Volatile.Read(ref _staticProviderSeq);
      routeSeq = Interlocked.Increment(ref _staticRouteSeq);
    }

    var source = SelectedStaticData;
    if (source == null)
    {
      HasLoadedStaticMap = false;
      IsStaticRouteVehicleFilterActive = false;
      SetStaticStatus(string.Empty);
      return null;
    }

    SetStaticStatus("Loading route map...");
    try
    {
      if (StaticRoutes.Count == 0)
      {
        var routes = await _staticData.GetRoutesAsync(source, cancellationToken);
        if (IsStaleStaticRouteSelection(providerSeq, routeSeq)) return null;
        StaticRoutes = routes;
      }

      var resolvedRouteId = ResolveStaticRouteId(StaticRoutes, candidateId, candidateShortName);
      if (string.IsNullOrEmpty(resolvedRouteId))
      {
        SelectedStaticRouteId = string.Empty;
        HasLoadedStaticMap = false;
        IsStaticRouteVehicleFilterActive = false;
        SetStaticStatus("Static route map unavailable.", isError: true);
        return null;
      }

      SelectedStaticRouteId = resolvedRouteId;
      HasLoadedStaticMap = true;
      IsStaticRouteVehicleFilterActive = true;
      IsRouteVehicleFilterActive = false;
      return await LoadStaticRouteMapAsync(source, resolvedRouteId, providerSeq, routeSeq, cancellationToken);
    }
    catch (OperationCanceledException)
    {
      return null;
    }
    catch (Exception ex)
    {
      if (IsStaleStaticRouteSelection(providerSeq, routeSeq)) return null;
      SetStaticStatus("Static route map unavailable.", isError: true);
      _logger.LogWarning("Static route map failed: {Message}", ex.Message);
      return null;
    }
  }

  public bool ClearVehicleRouteSelection(string? providerName = null)
  {
    if (_disposed) return false;

    if (!string.IsNullOrWhiteSpace(providerName))
    {
      var providerIndex = FindStaticProviderIndex(providerName);
      if (providerIndex < 0) return false;
      if (SelectedStaticProviderIndex >= 0 && SelectedStaticProviderIndex != providerIndex) return false;
    }

    Interlocked.Increment(ref _staticRouteSeq);

    SelectedStaticRouteId = string.Empty;
    HasLoadedStaticMap = false;
    IsStaticRouteVehicleFilterActive = false;

    if (SelectedStaticData == null)
    {
      SetStaticStatus(string.Empty);
      return true;
    }

    if (StaticRoutes.Count == 0)
    {
      Interlocked.Increment(ref _staticProviderSeq);
      SelectedStaticProviderIndex = -1;
      SetStaticStatus(string.Empty);
      return true;
    }

    SetStaticStatus("Select a route to view its map.");
    return true;
  }

  private async Task<string?> LoadStaticRouteMapAsync(
    TransportStaticData source,
    string routeId,
    int providerSeq,
    int routeSeq,
    CancellationToken cancellationToken)
  {
    SetStaticStatus("Loading route map...");
    try
    {
      string geoJson;
      if (!string.IsNullOrWhiteSpace(source.FrequenciesPath))
      {
        var serviceDate = string.IsNullOrEmpty(SelectedStaticDate)
          ? DefaultStaticDate()
          : SelectedStaticDate;
        // Request the daily network map without route_id so worker responses include trip_ids and share TransitTrackingService's cache.
        var mapTask = _staticData.GetMapAsync(source, string.Empty, serviceDate, cancellationToken);
        var frequenciesTask = FetchFrequenciesOrEmptyAsync(source, cancellationToken);
        await Task.WhenAll(mapTask, frequenciesTask);
        geoJson = await mapTask;
        var frequencies = await frequenciesTask;
        if (!string.IsNullOrWhiteSpace(geoJson))
        {
          geoJson = ScheduledRailMapEnricher.Enrich(geoJson, frequencies, routeId);
        }
      }
      else
      {
        var serviceDate = string.IsNullOrEmpty(SelectedStaticDate) ? null : SelectedStaticDate;
        geoJson = await _staticData.GetMapAsync(source, routeId, serviceDate, cancellationToken);
      }

      if (IsStaleStaticRouteSelection(providerSeq, routeSeq)) return null;
      if (string.IsNullOrWhiteSpace(geoJson))
      {
        SetStaticStatus("Static route map unavailable.", isError: true);
        return null;
      }
      SetStaticStatus("Select a stop on the map for details.");
      return geoJson;
    }
    catch (OperationCanceledException)
    {
      return null;
    }
    catch (Exception ex)
    {
      if (IsStaleStaticRouteSelection(providerSeq, routeSeq)) return null;
      SetStaticStatus("Static route map unavailable.", isError: true);
      _logger.LogWarning("Static route map failed: {Message}", ex.Message);
      return null;
    }
  }

  private async Task<List<StaticFrequency>> FetchFrequenciesOrEmptyAsync(
    TransportStaticData source,
    CancellationToken cancellationToken)
  {
    try
    {
      return await _staticData.GetFrequenciesAsync(source, cancellationToken);
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogDebug("Static frequencies enrichment skipped: {Message}", ex.Message);
      return [];
    }
  }

  private int FindStaticProviderIndex(string? providerName)
  {
    if (_disposed || string.IsNullOrWhiteSpace(providerName)) return -1;
    var trimmed = providerName.Trim();
    for (var i = 0; i < Providers.Count; i++)
    {
      if (Providers[i].HasStaticData &&
          string.Equals(Providers[i].Name, trimmed, StringComparison.OrdinalIgnoreCase))
      {
        return i;
      }
    }
    return -1;
  }

  private static string? ResolveStaticRouteId(
    IReadOnlyList<StaticRoute> routes,
    string? routeId,
    string? routeShortName)
  {
    if (routes.Count == 0) return null;

    return MatchStaticRouteId(routes, routeId)
      ?? MatchStaticRouteId(routes, routeShortName);
  }

  private static string? MatchStaticRouteId(IReadOnlyList<StaticRoute> routes, string? candidate)
  {
    var trimmed = candidate?.Trim();
    if (string.IsNullOrEmpty(trimmed)) return null;

    var byId = routes.FirstOrDefault(r =>
      !string.IsNullOrWhiteSpace(r.RouteId) &&
      string.Equals(r.RouteId.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    if (byId != null) return byId.RouteId.Trim();

    var byShortName = routes.FirstOrDefault(r =>
      !string.IsNullOrWhiteSpace(r.RouteId) &&
      string.Equals(r.RouteShortName?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    if (byShortName != null) return byShortName.RouteId.Trim();

    var byLongName = routes.FirstOrDefault(r =>
      !string.IsNullOrWhiteSpace(r.RouteId) &&
      string.Equals(r.RouteLongName?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    if (byLongName != null) return byLongName.RouteId.Trim();

    return null;
  }

  private bool IsStaleStaticRouteSelection(int providerSeq, int routeSeq) =>
    _disposed || providerSeq != Volatile.Read(ref _staticProviderSeq) || routeSeq != Volatile.Read(ref _staticRouteSeq);

  public async Task<IReadOnlyList<EnrichedRoute>> EnrichTransitRoutesAsync(List<GoogleRoute>? googleRoutes, CancellationToken cancellationToken = default)
  {
    RouteOptions = [];
    if (googleRoutes == null || googleRoutes.Count == 0)
    {
      SetLocationStatus("No transit routes found.");
      return RouteOptions;
    }

    RouteOptions = await _transitTracking.EnrichRoutesAsync(googleRoutes, cancellationToken);
    if (RouteOptions.Count > 0)
    {
      ActiveRouteId = RouteOptions[0].OriginalRoute.RouteId;
    }
    SetLocationStatus($"Found {RouteOptions.Count} routes.");
    return RouteOptions;
  }

  public bool TryBeginRouteCalculation(string? origin, string? destination)
  {
    if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(destination))
    {
      SetLocationStatus("Please enter origin and destination.");
      return false;
    }

    SetLocationStatus("Calculating live routes...");
    RouteOptions = [];
    ActiveRouteId = -1;
    IsRouteVehicleFilterActive = false;
    IsStaticRouteVehicleFilterActive = false;
    return true;
  }

  public void ApplyNonTransitRouteResult(string mode, bool routeFound)
  {
    ActiveRouteId = -1;
    IsRouteVehicleFilterActive = false;
    IsStaticRouteVehicleFilterActive = false;
    var trimmedMode = string.IsNullOrWhiteSpace(mode) ? "Route" : mode.Trim();
    SetLocationStatus(routeFound
      ? $"{char.ToUpperInvariant(trimmedMode[0])}{trimmedMode[1..].ToLowerInvariant()} route ready."
      : $"No {trimmedMode.ToLowerInvariant()} routes found.");
  }

  public bool SetActiveRoute(int routeId, bool announceRoute = false, bool filterVehicles = false)
  {
    var routeChanged = ActiveRouteId != routeId;
    var filterChanged = filterVehicles && !IsRouteVehicleFilterActive;
    if (!routeChanged && !announceRoute && !filterChanged) return false;

    ActiveRouteId = routeId;
    if (filterVehicles)
    {
      IsRouteVehicleFilterActive = true;
      IsStaticRouteVehicleFilterActive = false;
    }
    if (announceRoute)
    {
      SetLocationStatus($"Showing Route {routeId + 1}");
    }
    return true;
  }

  public void ClearRoutes(bool announce = true)
  {
    RouteOptions = [];
    ActiveRouteId = -1;
    IsRouteVehicleFilterActive = false;
    IsStaticRouteVehicleFilterActive = false;
    if (announce)
    {
      SetLocationStatus("Route cleared.");
    }
  }

  public void ClearAllRoutes(bool announce = true)
  {
    Interlocked.Increment(ref _staticProviderSeq);
    Interlocked.Increment(ref _staticRouteSeq);

    SelectedStaticProviderIndex = -1;
    SelectedStaticRouteId = string.Empty;
    SelectedStaticDate = DefaultStaticDate();
    HasLoadedStaticMap = false;
    StaticRoutes = [];
    SetStaticStatus(string.Empty);

    ClearRoutes(announce);
  }

  private static string DefaultStaticDate() =>
    MalaysiaTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

  private static bool TryNormalizeStaticDate(string? serviceDate, out string normalized)
  {
    if (string.IsNullOrWhiteSpace(serviceDate))
    {
      normalized = string.Empty;
      return true;
    }

    if (DateOnly.TryParseExact(serviceDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
    {
      normalized = parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
      return true;
    }

    normalized = string.Empty;
    return false;
  }

  private IReadOnlyList<BusLocation> FilterDisplayedVehicles(IReadOnlyList<BusLocation> vehicles)
  {
    if (IsRouteVehicleFilterActive)
    {
      var activeRoute = RouteOptions.FirstOrDefault(r => r.OriginalRoute.RouteId == ActiveRouteId);
      return activeRoute is null
        ? vehicles
        : LiveRouting.FilterVehiclesForRoute(activeRoute.OriginalRoute, vehicles);
    }

    if (IsStaticRouteVehicleFilterActive &&
        SelectedStaticProviderIndex >= 0 &&
        SelectedStaticProviderIndex < Providers.Count &&
        !string.IsNullOrWhiteSpace(SelectedStaticRouteId))
    {
      return LiveRouting.FilterVehiclesForStaticRoute(
        Providers[SelectedStaticProviderIndex].Name,
        SelectedStaticRouteId,
        StaticRoutes,
        vehicles);
    }

    return vehicles;
  }

  public void Dispose()
  {
    if (_disposed) return;
    _disposed = true;
    StaticRoutes = [];
    RouteOptions = [];
  }
}
