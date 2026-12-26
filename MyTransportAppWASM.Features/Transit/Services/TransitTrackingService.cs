using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Features.Transit.Services;

public sealed class TransitTrackingService : ITransitTrackingService, IDisposable
{
  private readonly IGtfsService _gtfsService;
  private readonly ITransportStaticDataService? _staticDataService;
  private readonly IReadOnlyList<TransportProvider> _transportProviders;
  private readonly TransitRefreshCoordinator _transitRefresh;
  private readonly SemaphoreSlim _refreshLock = new(1, 1);
  private readonly ILogger<TransitTrackingService> _logger;
  private readonly ScheduledRailNetworkService _scheduledRailNetwork;
  private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _providerRouteMaps = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _staticRouteRetryAfter = new(StringComparer.OrdinalIgnoreCase);
  private readonly Func<DateTimeOffset> _utcNowProvider;
  private readonly MapCacheExpirationOptions _mapCacheExpiration;
  private DateTime? _staticCacheServiceDay;
  private bool _hasEstimatedVehicles;
  private int _disposed;
  private int _lockDisposed;
  private List<BusLocation> _cachedVehicles = [];
  private DateTimeOffset? _lastUpdated;

  public IReadOnlyList<BusLocation> CachedVehicles => _cachedVehicles;

  [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
  public TransitTrackingService(
    IGtfsService gtfsService,
    IOptions<TransitOptions> transitOptions,
    ILogger<TransitTrackingService>? logger = null,
    ITransportStaticDataService? staticDataService = null,
    IOptions<CacheExpirationOptions>? cacheExpiration = null,
    ScheduledRailNetworkService? scheduledRailNetwork = null)
    : this(
        gtfsService,
        transitOptions.Value.Providers,
        transitOptions.Value.Polling.IntervalSeconds,
        transitOptions.Value.Polling.MaximumBackoffSeconds,
        transitOptions.Value.Polling.MaximumSnapshotAgeSeconds,
        logger,
        staticDataService,
        cacheExpiration: cacheExpiration,
        scheduledRailNetwork: scheduledRailNetwork)
  {
  }

  public TransitTrackingService(
    IGtfsService gtfsService,
    IReadOnlyList<TransportProvider> transportProviders,
    int intervalSeconds = 15,
    int maximumBackoffSeconds = 120,
    int maximumSnapshotAgeSeconds = 120,
    ILogger<TransitTrackingService>? logger = null,
    ITransportStaticDataService? staticDataService = null,
    Func<DateTimeOffset>? utcNowProvider = null,
    IOptions<CacheExpirationOptions>? cacheExpiration = null,
    ScheduledRailNetworkService? scheduledRailNetwork = null)
  {
    _gtfsService = gtfsService;
    _staticDataService = staticDataService;
    _scheduledRailNetwork = scheduledRailNetwork ?? new ScheduledRailNetworkService(staticDataService);
    _transportProviders = transportProviders;
    _logger = logger ?? NullLogger<TransitTrackingService>.Instance;
    _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    _mapCacheExpiration = cacheExpiration?.Value.Map ?? new MapCacheExpirationOptions();
    var normalInterval = TimeSpan.FromSeconds(Math.Max(5, intervalSeconds));
    var maxBackoff = TimeSpan.FromSeconds(Math.Max(intervalSeconds, maximumBackoffSeconds));
    var maxSnapshotAge = TimeSpan.FromSeconds(Math.Max(intervalSeconds, maximumSnapshotAgeSeconds));
    _transitRefresh = new TransitRefreshCoordinator(normalInterval, maxBackoff, maxSnapshotAge);
  }

  public async Task<TransitTrackingResult> RefreshVehiclesAsync(
    double latitude,
    double longitude,
    bool force = false,
    CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    await _refreshLock.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      if (Interlocked.Exchange(ref _pendingReset, 0) != 0)
      {
        ResetCore();
      }
      var nearbyRealtimeProviders = _transportProviders.Where(p =>
        p.HasRealtimeFeed &&
        GeoMath.DistanceKilometers(latitude, longitude, p.CenterLat, p.CenterLng) <= p.RadiusKm
      ).ToList();

      var nearbyScheduleProviders = _staticDataService == null
        ? []
        : _transportProviders.Where(p =>
            !p.HasRealtimeFeed &&
            p.HasFrequencyFeed &&
            GeoMath.DistanceKilometers(latitude, longitude, p.CenterLat, p.CenterLng) <= p.RadiusKm
          ).ToList();

      var totalNearbyProviderCount = nearbyRealtimeProviders.Count + nearbyScheduleProviders.Count;

      if (totalNearbyProviderCount == 0)
      {
        var hadVehicles = _cachedVehicles.Count > 0;
        _transitRefresh.Clear();
        _cachedVehicles = [];
        _hasEstimatedVehicles = false;
        return new TransitTrackingResult
        {
          Vehicles = _cachedVehicles,
          StatusMessage = "No live vehicle feeds nearby. Scheduled routes are available in Live Tracker.",
          LastUpdated = _lastUpdated,
          HasNearbyFeeds = false,
          NearbyProviderCount = 0,
          VehiclesChanged = hadVehicles
        };
      }

      var refreshStartedAt = _utcNowProvider();
      ExpireDerivedStaticDataIfReset(refreshStartedAt);
      var providersToRefresh = nearbyRealtimeProviders.Count > 0
        ? _transitRefresh.GetProvidersToRefresh(nearbyRealtimeProviders, refreshStartedAt, force)
        : [];

      var vehicleRefreshTask = providersToRefresh.Count > 0
        ? Task.WhenAll(
            providersToRefresh.Select(provider => FetchProviderVehiclesAsync(
              provider,
              _transitRefresh.HasUsableSnapshot(provider.Endpoint, refreshStartedAt),
              cancellationToken)))
        : Task.FromResult(Array.Empty<ProviderVehicleRefresh>());
      var routeMapRefreshTask = nearbyRealtimeProviders.Count > 0
        ? RefreshMissingRouteMapsAsync(nearbyRealtimeProviders, refreshStartedAt, cancellationToken)
        : Task.CompletedTask;
      var scheduledNetworksTask = nearbyScheduleProviders.Count > 0
        ? _scheduledRailNetwork.EnsureNetworksAsync(nearbyScheduleProviders, refreshStartedAt, cancellationToken)
        : Task.CompletedTask;

      await Task.WhenAll(vehicleRefreshTask, routeMapRefreshTask, scheduledNetworksTask);
      var refreshResults = await vehicleRefreshTask;

      var nowAfterFetch = _utcNowProvider();
      TransitRefreshOutcome outcome;
      if (nearbyRealtimeProviders.Count > 0)
      {
        outcome = _transitRefresh.ApplyResults(nearbyRealtimeProviders, refreshResults, nowAfterFetch);
      }
      else
      {
        _transitRefresh.Clear();
        outcome = new TransitRefreshOutcome([], 0, 0, 0, 0, 0, VehiclesChanged: false);
      }

      var updatedRouteNames = ApplyRouteShortNames(outcome.Vehicles, nearbyRealtimeProviders);
      var estimatedVehicles = _scheduledRailNetwork.EstimateVehicles(nearbyScheduleProviders, nowAfterFetch);

      var combinedVehicles = estimatedVehicles.Count == 0
        ? outcome.Vehicles
        : [.. outcome.Vehicles, .. estimatedVehicles];

      var hadEstimatedVehicles = _hasEstimatedVehicles;
      _hasEstimatedVehicles = estimatedVehicles.Count > 0;

      _cachedVehicles = combinedVehicles;

      var successfulRefreshCount = outcome.AttemptedProviderCount - outcome.FailedProviderCount;
      if (successfulRefreshCount > 0 || estimatedVehicles.Count > 0)
      {
        _lastUpdated = MalaysiaTime.Convert(nowAfterFetch);
      }

      var statusMessage = BuildTransitStatus(outcome, totalNearbyProviderCount, estimatedVehicles.Count > 0);

      return new TransitTrackingResult
      {
        Vehicles = _cachedVehicles,
        StatusMessage = statusMessage,
        LastUpdated = _lastUpdated,
        AttemptedProviderCount = outcome.AttemptedProviderCount,
        FailedProviderCount = outcome.FailedProviderCount,
        StaleProviderCount = outcome.StaleProviderCount,
        ExpiredProviderCount = outcome.ExpiredProviderCount,
        NearbyProviderCount = totalNearbyProviderCount,
        HasNearbyFeeds = true,
        VehiclesChanged = outcome.VehiclesChanged || updatedRouteNames || _hasEstimatedVehicles || hadEstimatedVehicles
      };
    }
    finally
    {
      if (Interlocked.Exchange(ref _pendingReset, 0) != 0)
      {
        ResetCore();
      }
      ReleaseRefreshLockSafe();
    }
  }

  public Task<List<EnrichedRoute>> EnrichRoutesAsync(
    List<GoogleRoute> googleRoutes,
    CancellationToken cancellationToken = default) =>
    Task.FromResult(LiveRouting.EnrichRoutes(googleRoutes, [.. CachedVehicles]));

  private int _pendingReset;

  public void Reset()
  {
    if (Volatile.Read(ref _disposed) != 0) return;
    Task<bool> acquireTask;
    try
    {
      acquireTask = _refreshLock.WaitAsync(0);
    }
    catch (ObjectDisposedException)
    {
      return;
    }

    if (acquireTask.IsCompletedSuccessfully && acquireTask.Result)
    {
      try
      {
        ResetCore();
      }
      finally
      {
        ReleaseRefreshLockSafe();
      }
    }
    else
    {
      Interlocked.Exchange(ref _pendingReset, 1);
    }
  }

  private void ReleaseRefreshLockSafe()
  {
    if (Volatile.Read(ref _disposed) != 0)
    {
      DisposeRefreshLockOnce();
      return;
    }
    try
    {
      _refreshLock.Release();
    }
    catch (ObjectDisposedException)
    {
      return;
    }

    if (Volatile.Read(ref _disposed) != 0)
    {
      TryAcquireAndDisposeRefreshLock();
    }
  }

  private void TryAcquireAndDisposeRefreshLock()
  {
    try
    {
      var acquireTask = _refreshLock.WaitAsync(0);
      if (acquireTask.IsCompletedSuccessfully && acquireTask.Result)
      {
        DisposeRefreshLockOnce();
      }
    }
    catch (ObjectDisposedException)
    {
    }
  }

  private void DisposeRefreshLockOnce()
  {
    if (Interlocked.Exchange(ref _lockDisposed, 1) == 0)
    {
      _refreshLock.Dispose();
    }
  }

  private void ResetCore()
  {
    _transitRefresh.Clear();
    _cachedVehicles = [];
    _hasEstimatedVehicles = false;
    _lastUpdated = null;
    _staticCacheServiceDay = null;
    ClearDerivedStaticData();
  }

  private void ExpireDerivedStaticDataIfReset(DateTimeOffset utcNow)
  {
    var currentServiceDay = _mapCacheExpiration.GetStaticDataServiceDay(utcNow);
    if (_staticCacheServiceDay.HasValue && _staticCacheServiceDay.Value != currentServiceDay)
    {
      ClearDerivedStaticData();
    }
    _staticCacheServiceDay = currentServiceDay;
  }

  private void ClearDerivedStaticData()
  {
    _providerRouteMaps.Clear();
    _staticRouteRetryAfter.Clear();
    _scheduledRailNetwork.Clear();
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
    TryAcquireAndDisposeRefreshLock();
  }

  private async Task<ProviderVehicleRefresh> FetchProviderVehiclesAsync(
    TransportProvider provider,
    bool allowNotModified,
    CancellationToken cancellationToken)
  {
    var result = await _gtfsService.GetBusPositionsAsync(
      provider.Endpoint,
      allowNotModified,
      cancellationToken);

    if (result.Status == GtfsFetchStatus.Failed)
    {
      return new ProviderVehicleRefresh(provider.Endpoint, ProviderVehicleRefreshStatus.Failed);
    }

    if (result.Status == GtfsFetchStatus.NotModified)
    {
      return new ProviderVehicleRefresh(provider.Endpoint, ProviderVehicleRefreshStatus.NotModified);
    }

    if (result.Vehicles is not { } vehicles)
    {
      return new ProviderVehicleRefresh(provider.Endpoint, ProviderVehicleRefreshStatus.Failed);
    }

    foreach (var vehicle in vehicles)
    {
      vehicle.ProviderName = provider.Name;
      vehicle.TransportType = provider.TransportType;
    }

    return new ProviderVehicleRefresh(
      provider.Endpoint,
      ProviderVehicleRefreshStatus.Updated,
      vehicles);
  }

  private async Task RefreshMissingRouteMapsAsync(
    IReadOnlyList<TransportProvider> nearbyProviders,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    if (_staticDataService == null) return;

    var providersToFetch = new List<TransportProvider>();
    var queuedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var provider in nearbyProviders)
    {
      if (!provider.HasStaticData) continue;

      var key = GetRouteMapKey(provider);
      if (!queuedKeys.Add(key) || _providerRouteMaps.ContainsKey(key)) continue;
      if (_staticRouteRetryAfter.TryGetValue(key, out var retryAt) && now < retryAt) continue;

      providersToFetch.Add(provider);
    }

    if (providersToFetch.Count == 0) return;

    var results = await Task.WhenAll(
      providersToFetch.Select(provider => FetchProviderRouteMapAsync(provider, cancellationToken)));

    foreach (var (provider, map) in results)
    {
      var key = GetRouteMapKey(provider);
      if (map != null)
      {
        _staticRouteRetryAfter.Remove(key);
        _providerRouteMaps[key] = map;
      }
      else
      {
        _staticRouteRetryAfter[key] = now.AddMinutes(1);
      }
    }
  }

  private async Task<(TransportProvider Provider, IReadOnlyDictionary<string, string>? Map)> FetchProviderRouteMapAsync(
    TransportProvider provider,
    CancellationToken cancellationToken)
  {
    try
    {
      var routes = await _staticDataService!.GetRoutesAsync(provider.StaticData!, cancellationToken);
      var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (var route in routes)
      {
        var id = route.RouteId?.Trim();
        var name = (string.IsNullOrWhiteSpace(route.RouteShortName) ? route.RouteId : route.RouteShortName)?.Trim();
        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
        {
          map[id] = name;
        }
      }

      return (provider, map);
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Static route lookup failed for {Provider}: {Message}", provider.Name, ex.Message);
      }
      return (provider, null);
    }
  }

  private bool ApplyRouteShortNames(
    List<BusLocation> vehicles,
    IReadOnlyList<TransportProvider> nearbyProviders)
  {
    if (vehicles.Count == 0) return false;

    var routeMapsByProvider = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
    foreach (var provider in nearbyProviders)
    {
      if (provider.HasStaticData && _providerRouteMaps.TryGetValue(GetRouteMapKey(provider), out var map))
      {
        routeMapsByProvider[provider.Name] = map;
      }
    }

    if (routeMapsByProvider.Count == 0) return false;

    var updated = false;
    foreach (var vehicle in vehicles)
    {
      if (!string.IsNullOrWhiteSpace(vehicle.RouteShortName) ||
          string.IsNullOrWhiteSpace(vehicle.RouteId) ||
          string.IsNullOrWhiteSpace(vehicle.ProviderName))
      {
        continue;
      }

      if (routeMapsByProvider.TryGetValue(vehicle.ProviderName, out var routeMap) &&
          routeMap.TryGetValue(vehicle.RouteId.Trim(), out var shortName))
      {
        vehicle.RouteShortName = shortName;
        updated = true;
      }
    }

    return updated;
  }

  private static string GetRouteMapKey(TransportProvider provider) =>
    provider.StaticData!.BaseUrl.Trim();

  private string BuildTransitStatus(TransitRefreshOutcome outcome, int nearbyProviderCount, bool hasEstimatedVehicles)
  {
    if (_cachedVehicles.Count == 0)
    {
      return outcome.FailedProviderCount > 0 || outcome.ExpiredProviderCount > 0
        ? "Live bus data unavailable; retrying with backoff."
        : $"No active vehicles reported ({nearbyProviderCount} source(s)).";
    }

    var staleSuffix = outcome.StaleProviderCount > 0
      ? $", {outcome.StaleProviderCount} temporarily stale"
      : string.Empty;
    var expiredSuffix = outcome.ExpiredProviderCount > 0
      ? $", {outcome.ExpiredProviderCount} expired"
      : string.Empty;
    var estimatedSuffix = hasEstimatedVehicles
      ? ", incl. estimated rail"
      : string.Empty;

    if (!_lastUpdated.HasValue)
    {
      return $"Showing {_cachedVehicles.Count} buses ({nearbyProviderCount} source(s){staleSuffix}{expiredSuffix}{estimatedSuffix})";
    }

    return $"Buses updated: {_lastUpdated:HH:mm:ss} ({nearbyProviderCount} source(s){staleSuffix}{expiredSuffix}{estimatedSuffix})";
  }
}

