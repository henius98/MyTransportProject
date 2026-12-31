using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MyTransportAppWASM.Features.Transit.Services;

/// <summary>
/// Coordinates weather overlays on the Transit Map (/map): local view preference persistence,
/// 0.05-degree coordinate snapping, multi-provider center chip loading, route endpoint weather
/// slice resolution, OpenWeatherMap precipitation tile URL construction, and stale-cache fallback handling.
/// </summary>
public sealed class MapWeatherCoordinator : IDisposable
{
  public const string PreferencesStorageKey = "map-weather-views-v1";
  public const string DefaultRainRadarLayer = "precipitation_new";
  private const double SnapScale = 20.0; // 0.05 degrees (~5.5 km)
  private const int MaxFallbackEntries = 32;

  private readonly IWeatherPlannerService _weatherPlanner;
  private readonly IBrowserStorageService _storage;
  private readonly ILogger<MapWeatherCoordinator> _logger;
  private readonly Func<DateTimeOffset> _utcNow;
  private readonly IApiKeyRotationService? _apiKeyRotation;
  private readonly HttpClient? _probeClient;
  private readonly string? _openWeatherLayer;
  private string? _rainRadarTileUrlTemplate;

  private readonly BoundedCache<MapPointWeatherSnapshot> _lastCenterSnapshots = new(MaxFallbackEntries);
  private readonly BoundedCache<RouteEndpointWeatherBadge> _lastEndpointBadges = new(MaxFallbackEntries);

  private CancellationTokenSource? _centerCts;
  private CancellationTokenSource? _routeCts;
  private bool _isDisposed;

  public MapWeatherViewPreferences Preferences { get; private set; } = new();
  public MapPointWeatherSnapshot? CenterSnapshot { get; private set; }
  public RouteWeatherSummary? ActiveRouteWeather { get; private set; }
  public string? RainRadarTileUrlTemplate => _rainRadarTileUrlTemplate;
  public bool HasRainRadarTileSource => !string.IsNullOrEmpty(_rainRadarTileUrlTemplate);
  public bool IsRainRadarActiveOnMap => Preferences.ShowRainRadar && HasRainRadarTileSource;
  public bool IsRainRadarMissingApiKey => Preferences.ShowRainRadar && !HasRainRadarTileSource;
  public bool IsCenterUnavailable { get; private set; }
  public bool IsRouteWeatherUnavailable { get; private set; }

  public bool IsAnyActiveViewUnavailable =>
    (Preferences.ShowCenterChip && IsCenterUnavailable && CenterSnapshot is null)
    || (Preferences.ShowRouteWeather && IsRouteWeatherUnavailable && ActiveRouteWeather is not { HasAny: true });

  [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
  public MapWeatherCoordinator(
    IWeatherPlannerService weatherPlanner,
    IBrowserStorageService storage,
    ILogger<MapWeatherCoordinator> logger,
    IConfiguration? configuration = null,
    IApiKeyRotationService? apiKeyRotation = null,
    IAppHttpClientFactory? httpClients = null)
    : this(weatherPlanner, storage, logger, () => DateTimeOffset.UtcNow, configuration, apiKeyRotation, httpClients?.ExternalApi)
  {
  }

  internal MapWeatherCoordinator(
    IWeatherPlannerService weatherPlanner,
    IBrowserStorageService storage,
    ILogger<MapWeatherCoordinator> logger,
    Func<DateTimeOffset> utcNow,
    IConfiguration? configuration = null,
    IApiKeyRotationService? apiKeyRotation = null,
    HttpClient? probeClient = null)
  {
    _weatherPlanner = weatherPlanner;
    _storage = storage;
    _logger = logger;
    _utcNow = utcNow;
    _apiKeyRotation = apiKeyRotation;
    _probeClient = probeClient;
    _openWeatherLayer = configuration?["OpenWeatherMap:Layer"];
    _rainRadarTileUrlTemplate = BuildOpenWeatherTileUrlTemplate(
      configuration?["OpenWeatherMap:ApiKey"],
      _openWeatherLayer);
  }

  public string? GetActiveRainRadarTileUrlTemplate() =>
    IsRainRadarActiveOnMap ? _rainRadarTileUrlTemplate : null;

  public async Task<string?> ResolveRainRadarTileUrlTemplateAsync(
    bool probeTile = true,
    CancellationToken cancellationToken = default)
  {
    if (_apiKeyRotation is null)
    {
      return _rainRadarTileUrlTemplate;
    }

    var candidates = await _apiKeyRotation.GetOrderedCandidatesAsync(ApiKeyProvider.OpenWeatherMap, cancellationToken);
    foreach (var candidate in candidates)
    {
      var template = BuildOpenWeatherTileUrlTemplate(candidate, _openWeatherLayer);
      if (string.IsNullOrEmpty(template)) continue;

      if (probeTile && _probeClient is not null)
      {
        var failureKind = await ProbeOpenWeatherTileAsync(template, cancellationToken);
        if (failureKind is { } kind)
        {
          await _apiKeyRotation.ReportFailureAsync(ApiKeyProvider.OpenWeatherMap, candidate, kind, CancellationToken.None);
          continue;
        }
      }

      _rainRadarTileUrlTemplate = template;
      return template;
    }

    _rainRadarTileUrlTemplate = null;
    return null;
  }

  private async Task<ApiKeyFailureKind?> ProbeOpenWeatherTileAsync(string template, CancellationToken cancellationToken)
  {
    var probeUrl = template
      .Replace("{z}", "6", StringComparison.Ordinal)
      .Replace("{x}", "50", StringComparison.Ordinal)
      .Replace("{y}", "31", StringComparison.Ordinal);

    try
    {
      using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
      using var request = new HttpRequestMessage(HttpMethod.Get, probeUrl);
      using var response = await _probeClient!.SendAsync(
        request,
        HttpCompletionOption.ResponseHeadersRead,
        timeoutCts.Token);

      if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
      {
        return ApiKeyFailureKind.AuthQuarantine;
      }

      if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
      {
        return ApiKeyFailureKind.QuotaCooldown;
      }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
    catch (Exception ex)
    {
      // Offline or transient network failures must not penalize the active key.
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("OpenWeatherMap tile probe skipped due to network error: {Message}", ex.Message);
      }
    }

    return null;
  }

  public static string? BuildOpenWeatherTileUrlTemplate(string? apiKey, string? layer = null)
  {
    var normalizedKey = FeatureOptionsBinder.NormalizeConfiguredApiKey(apiKey);
    if (string.IsNullOrEmpty(normalizedKey))
    {
      return null;
    }

    var normalizedLayer = NormalizeOpenWeatherLayer(layer);
    return $"https://tile.openweathermap.org/map/{normalizedLayer}/{{z}}/{{x}}/{{y}}.png?appid={Uri.EscapeDataString(normalizedKey)}";
  }

  private static string NormalizeOpenWeatherLayer(string? layer)
  {
    var trimmed = layer?.Trim();
    if (string.IsNullOrEmpty(trimmed))
    {
      return DefaultRainRadarLayer;
    }

    foreach (var ch in trimmed)
    {
      if (!char.IsAsciiLetterOrDigit(ch) && ch is not '_' and not '-')
      {
        return DefaultRainRadarLayer;
      }
    }

    return trimmed;
  }

  public static double SnapCoordinate(double value) =>
    Math.Round(value * SnapScale, MidpointRounding.AwayFromZero) / SnapScale;

  public async Task<MapWeatherViewPreferences> LoadPreferencesAsync()
  {
    try
    {
      var json = await _storage.GetStringAsync(PreferencesStorageKey);
      if (!string.IsNullOrWhiteSpace(json))
      {
        var loaded = JsonSerializer.Deserialize(json, FeaturesJsonSerializerContext.Default.MapWeatherViewPreferences);
        if (loaded is not null)
        {
          Preferences = loaded;
          return Preferences;
        }
      }
    }
    catch (Exception ex) when (ex is JsonException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Could not load map weather preferences: {Message}", ex.Message);
      }
    }

    Preferences = new MapWeatherViewPreferences();
    return Preferences;
  }

  public async Task SavePreferencesAsync(MapWeatherViewPreferences preferences)
  {
    Preferences = preferences;
    if (!preferences.ShowCenterChip)
    {
      CancelRequest(ref _centerCts);
      CenterSnapshot = null;
      IsCenterUnavailable = false;
    }

    if (!preferences.ShowRouteWeather)
    {
      CancelRequest(ref _routeCts);
      ActiveRouteWeather = null;
      IsRouteWeatherUnavailable = false;
    }

    try
    {
      var json = JsonSerializer.Serialize(preferences, FeaturesJsonSerializerContext.Default.MapWeatherViewPreferences);
      await _storage.SetStringAsync(PreferencesStorageKey, json);
    }
    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ObjectDisposedException)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Could not save map weather preferences: {Message}", ex.Message);
      }
    }
  }

  public async Task<MapPointWeatherSnapshot?> RefreshCenterWeatherAsync(
    double latitude,
    double longitude,
    CancellationToken parentToken = default)
  {
    if (_isDisposed || !Preferences.ShowCenterChip || !GeoMath.IsValidCoordinates(latitude, longitude))
    {
      return null;
    }

    var snappedLat = SnapCoordinate(latitude);
    var snappedLng = SnapCoordinate(longitude);
    var pointKey = PointCacheKey(snappedLat, snappedLng);

    CancelRequest(ref _centerCts);
    _centerCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
    var token = _centerCts.Token;

    try
    {
      var query = new WeatherQuery
      {
        Latitude = snappedLat,
        Longitude = snappedLng
      };

      var nextHoursTask = _weatherPlanner.GetNextHoursForecastAsync(query, hours: 4, forceRefresh: false, token);
      var planTask = _weatherPlanner.GetPlanAsync(query, forceRefresh: false, token);
      await Task.WhenAll(nextHoursTask, planTask);

      if (token.IsCancellationRequested || _isDisposed) return CenterSnapshot;

      var nextHoursResult = await nextHoursTask;
      var plan = await planTask;

      var openMeteo = plan.GetRealtime("Open-Meteo");
      var metMalaysia = plan.GetRealtime("MetMalaysia");
      var singaporeNea = plan.GetRealtime("Singapore NEA");

      var validHourly = nextHoursResult.Tone == WeatherBadgeTone.Live
        ? nextHoursResult.Periods.Where(p => !p.IsPlaceholder).OrderBy(p => p.Time).ToList()
        : [];

      var currentSlice = (validHourly.Count > 0 ? validHourly[0] : null)
        ?? (openMeteo?.Tone == WeatherBadgeTone.Live ? openMeteo.Periods.FirstOrDefault(p => !p.IsPlaceholder) : null);
      var nextHours = validHourly.Skip(1).Take(3).ToList();

      var hasAnyLiveProvider = currentSlice is not null
        || (metMalaysia?.Tone == WeatherBadgeTone.Live && metMalaysia.Periods.Any(p => !p.IsPlaceholder))
        || (singaporeNea?.Tone == WeatherBadgeTone.Live && singaporeNea.Periods.Any(p => !p.IsPlaceholder));

      if (!hasAnyLiveProvider)
      {
        return ApplyCenterFallback(pointKey);
      }

      var retrievedAt = nextHoursResult.Tone == WeatherBadgeTone.Live
        ? nextHoursResult.RetrievedAt
        : openMeteo?.RetrievedAt ?? _utcNow();
      var locationLabel = !string.IsNullOrWhiteSpace(plan.Query.PlaceName)
        ? plan.Query.PlaceName
        : (singaporeNea is { Periods.Count: > 0 } ? singaporeNea.Periods[0].Label : null);

      var snapshot = new MapPointWeatherSnapshot(
        snappedLat,
        snappedLng,
        locationLabel,
        currentSlice,
        nextHours,
        metMalaysia,
        singaporeNea,
        retrievedAt,
        IsStaleFallback: false);

      _lastCenterSnapshots.Set(pointKey, snapshot);
      CenterSnapshot = snapshot;
      IsCenterUnavailable = false;
      return snapshot;
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested || _isDisposed)
    {
      return CenterSnapshot;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Map center weather refresh failed: {Message}", ex.Message);
      }
      return ApplyCenterFallback(pointKey);
    }
  }

  public async Task<RouteWeatherSummary?> RefreshRouteWeatherAsync(
    double originLat,
    double originLng,
    DateTimeOffset departureTime,
    double destinationLat,
    double destinationLng,
    DateTimeOffset arrivalTime,
    CancellationToken parentToken = default)
  {
    if (_isDisposed || !Preferences.ShowRouteWeather
        || !GeoMath.IsValidCoordinates(originLat, originLng)
        || !GeoMath.IsValidCoordinates(destinationLat, destinationLng))
    {
      ActiveRouteWeather = null;
      IsRouteWeatherUnavailable = false;
      return null;
    }

    var minDate = MalaysiaTime.Today;
    var maxDate = minDate.AddDays(WeatherForecastLimits.OpenMeteoForecastDays - 1);
    var originInHorizon = IsWithinForecastHorizon(departureTime, minDate, maxDate);
    var destInHorizon = IsWithinForecastHorizon(arrivalTime, minDate, maxDate);
    if (!originInHorizon && !destInHorizon)
    {
      CancelRequest(ref _routeCts);
      ActiveRouteWeather = null;
      IsRouteWeatherUnavailable = false;
      return null;
    }

    CancelRequest(ref _routeCts);
    _routeCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
    var token = _routeCts.Token;

    try
    {
      var originTask = originInHorizon
        ? FetchEndpointBadgeAsync(originLat, originLng, departureTime, minDate, maxDate, token)
        : Task.FromResult<RouteEndpointWeatherBadge?>(null);
      var destTask = destInHorizon
        ? FetchEndpointBadgeAsync(destinationLat, destinationLng, arrivalTime, minDate, maxDate, token)
        : Task.FromResult<RouteEndpointWeatherBadge?>(null);
      await Task.WhenAll(originTask, destTask);

      if (token.IsCancellationRequested || _isDisposed) return ActiveRouteWeather;

      var summary = new RouteWeatherSummary(await originTask, await destTask);
      ActiveRouteWeather = summary.HasAny ? summary : null;
      IsRouteWeatherUnavailable = !summary.HasAny;
      return ActiveRouteWeather;
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested || _isDisposed)
    {
      return ActiveRouteWeather;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Route endpoint weather refresh failed: {Message}", ex.Message);
      }
      ActiveRouteWeather = null;
      IsRouteWeatherUnavailable = true;
      return null;
    }
  }

  public void ClearRouteWeather()
  {
    CancelRequest(ref _routeCts);
    ActiveRouteWeather = null;
    IsRouteWeatherUnavailable = false;
  }

  private static bool IsWithinForecastHorizon(DateTimeOffset targetTime, DateTime minDate, DateTime maxDate)
  {
    var localDate = MalaysiaTime.Convert(targetTime).Date;
    return localDate >= minDate && localDate <= maxDate;
  }

  private async Task<RouteEndpointWeatherBadge?> FetchEndpointBadgeAsync(
    double latitude,
    double longitude,
    DateTimeOffset targetTime,
    DateTime minDate,
    DateTime maxDate,
    CancellationToken token)
  {
    var targetLocal = MalaysiaTime.Convert(targetTime);
    if (targetLocal.Date < minDate || targetLocal.Date > maxDate)
    {
      return null;
    }

    var snappedLat = SnapCoordinate(latitude);
    var snappedLng = SnapCoordinate(longitude);
    var cacheKey = $"{PointCacheKey(snappedLat, snappedLng)}_{targetLocal:yyyyMMddHH}";

    var query = new WeatherQuery
    {
      Latitude = snappedLat,
      Longitude = snappedLng
    };

    try
    {
      var hourly = await _weatherPlanner.GetHourlyForecastAsync(query, targetLocal.Date, forceRefresh: false, token);
      var matchedSlice = SelectClosestSlice(hourly, targetTime);

      if (matchedSlice is not null)
      {
        var badge = new RouteEndpointWeatherBadge(targetTime, matchedSlice, hourly.RetrievedAt, IsStaleFallback: false);
        _lastEndpointBadges.Set(cacheKey, badge);
        return badge;
      }

      if (targetLocal.Date == minDate)
      {
        var nextHours = await _weatherPlanner.GetNextHoursForecastAsync(query, hours: 4, forceRefresh: false, token);
        var fallbackSlice = SelectClosestSlice(nextHours, targetTime);
        if (fallbackSlice is not null)
        {
          var badge = new RouteEndpointWeatherBadge(targetTime, fallbackSlice, nextHours.RetrievedAt, IsStaleFallback: false);
          _lastEndpointBadges.Set(cacheKey, badge);
          return badge;
        }
      }
      else
      {
        var outlookQuery = query with { Departure = targetTime, Return = targetTime };
        var plan = await _weatherPlanner.GetPlanAsync(outlookQuery, forceRefresh: false, token);
        var outlook = plan.GetOutlook("Open-Meteo");
        var dailySlice = SelectDailySlice(outlook, targetLocal.Date);
        if (dailySlice is not null && outlook is not null)
        {
          var badge = new RouteEndpointWeatherBadge(targetTime, dailySlice, outlook.RetrievedAt, IsStaleFallback: false);
          _lastEndpointBadges.Set(cacheKey, badge);
          return badge;
        }
      }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested)
    {
      throw;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Endpoint weather lookup failed: {Message}", ex.Message);
      }
    }

    if (_lastEndpointBadges.TryGetValue(cacheKey, out var cached))
    {
      return cached with { IsStaleFallback = true };
    }

    return null;
  }

  private static WeatherTimeSlice? SelectDailySlice(WeatherProviderResult? result, DateTime targetDate)
  {
    if (result is null || result.Tone != WeatherBadgeTone.Live || result.Periods.Count == 0)
    {
      return null;
    }

    foreach (var slice in result.Periods)
    {
      if (!slice.IsPlaceholder && MalaysiaTime.Convert(slice.Time).Date == targetDate)
      {
        return slice;
      }
    }

    return null;
  }

  private MapPointWeatherSnapshot? ApplyCenterFallback(string pointKey)
  {
    if (_lastCenterSnapshots.TryGetValue(pointKey, out var cached))
    {
      CenterSnapshot = cached with { IsStaleFallback = true };
      IsCenterUnavailable = false;
      return CenterSnapshot;
    }

    CenterSnapshot = null;
    IsCenterUnavailable = true;
    return null;
  }

  private sealed class BoundedCache<T>(int maxEntries)
  {
    private readonly Dictionary<string, T> _items = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public bool TryGetValue(string key, out T value) => _items.TryGetValue(key, out value!);

    public void Set(string key, T value)
    {
      if (!_items.ContainsKey(key))
      {
        while (_items.Count >= maxEntries && _order.Count > 0)
        {
          _items.Remove(_order.Dequeue());
        }
        _order.Enqueue(key);
      }

      _items[key] = value;
    }
  }

  private static WeatherTimeSlice? SelectClosestSlice(WeatherProviderResult result, DateTimeOffset targetTime)
  {
    if (result.Tone != WeatherBadgeTone.Live || result.Periods.Count == 0)
    {
      return null;
    }

    WeatherTimeSlice? best = null;
    long bestTicks = long.MaxValue;
    foreach (var slice in result.Periods)
    {
      if (slice.IsPlaceholder) continue;
      var diff = Math.Abs((slice.Time - targetTime).Ticks);
      if (diff < bestTicks)
      {
        bestTicks = diff;
        best = slice;
      }
    }

    return best;
  }

  public static string FormatEndpointSummary(RouteEndpointWeatherBadge badge)
  {
    var emoji = GetWeatherEmoji(badge.Slice.Icon, badge.Slice.Summary);
    var temp = badge.Slice.TemperatureC.HasValue ? $"{Math.Round(badge.Slice.TemperatureC.Value):0}°C" : "--";
    var rain = badge.Slice.ProbabilityOfRain.HasValue ? $" ({Math.Round(badge.Slice.ProbabilityOfRain.Value * 100):0}%)" : string.Empty;
    return $"{emoji} {temp}{rain}";
  }

  public static JsEndpointWeatherBadge? ToJsBadge(RouteEndpointWeatherBadge? badge, string rolePrefix)
  {
    if (badge is null) return null;

    var emoji = GetWeatherEmoji(badge.Slice.Icon, badge.Slice.Summary);
    var tempText = badge.Slice.TemperatureC.HasValue
      ? $"{Math.Round(badge.Slice.TemperatureC.Value):0}°"
      : "--";
    var rainText = badge.Slice.ProbabilityOfRain.HasValue
      ? $"{Math.Round(badge.Slice.ProbabilityOfRain.Value * 100):0}%"
      : null;

    var summary = string.IsNullOrWhiteSpace(badge.Slice.Summary) ? tempText : $"{badge.Slice.Summary}, {tempText}";
    var rainAria = string.IsNullOrWhiteSpace(rainText) ? string.Empty : $", {rainText} rain";
    return new JsEndpointWeatherBadge(
      IconText: emoji,
      TempText: tempText,
      RainText: rainText,
      AriaLabel: $"{rolePrefix} weather: {summary}{rainAria}");
  }

  public static string GetWeatherEmoji(string? iconClass, string? summary)
  {
    var icon = iconClass ?? string.Empty;
    if (icon.Contains("lightning", StringComparison.OrdinalIgnoreCase) || icon.Contains("hail", StringComparison.OrdinalIgnoreCase))
      return "⛈️";
    if (icon.Contains("rain-heavy", StringComparison.OrdinalIgnoreCase))
      return "🌧️";
    if (icon.Contains("rain", StringComparison.OrdinalIgnoreCase))
      return "🌧️";
    if (icon.Contains("drizzle", StringComparison.OrdinalIgnoreCase) || icon.Contains("sleet", StringComparison.OrdinalIgnoreCase))
      return "🌦️";
    if (icon.Contains("snow", StringComparison.OrdinalIgnoreCase))
      return "❄️";
    if (icon.Contains("fog", StringComparison.OrdinalIgnoreCase))
      return "🌫️";
    if (icon.Contains("clouds", StringComparison.OrdinalIgnoreCase))
      return "☁️";
    if (icon.Contains("cloud-sun", StringComparison.OrdinalIgnoreCase))
      return "⛅";
    if (icon.Contains("cloud-moon", StringComparison.OrdinalIgnoreCase))
      return "☁️";
    if (icon.Contains("moon", StringComparison.OrdinalIgnoreCase))
      return "🌙";
    if (icon.Contains("sun", StringComparison.OrdinalIgnoreCase))
      return "☀️";

    var text = summary ?? string.Empty;
    if (text.Contains("thunder", StringComparison.OrdinalIgnoreCase) || text.Contains("ribut petir", StringComparison.OrdinalIgnoreCase))
      return "⛈️";
    if (text.Contains("rain", StringComparison.OrdinalIgnoreCase) || text.Contains("hujan", StringComparison.OrdinalIgnoreCase) || text.Contains("shower", StringComparison.OrdinalIgnoreCase))
      return "🌧️";
    if (text.Contains("clear", StringComparison.OrdinalIgnoreCase) || text.Contains("sunny", StringComparison.OrdinalIgnoreCase) || text.Contains("cerah", StringComparison.OrdinalIgnoreCase) || text.Contains("tiada hujan", StringComparison.OrdinalIgnoreCase))
      return "☀️";

    return "⛅";
  }

  public static string? FormatAgeMinutes(DateTimeOffset retrievedAt, DateTimeOffset nowUtc)
  {
    var elapsed = nowUtc - retrievedAt;
    if (elapsed.TotalMinutes < 1) return null;
    if (elapsed.TotalHours >= 1)
    {
      return $"{(int)elapsed.TotalHours}h";
    }
    return $"{(int)elapsed.TotalMinutes}m";
  }

  public static string BuildWeatherPlannerHref(double lat, double lng)
  {
    var latStr = lat.ToString("F4", CultureInfo.InvariantCulture);
    var lngStr = lng.ToString("F4", CultureInfo.InvariantCulture);
    return $"/weather?lat={latStr}&lon={lngStr}";
  }

  private static string PointCacheKey(double snappedLat, double snappedLng) =>
    $"{snappedLat.ToString("F2", CultureInfo.InvariantCulture)},{snappedLng.ToString("F2", CultureInfo.InvariantCulture)}";

  private static void CancelRequest(ref CancellationTokenSource? slot)
  {
    var cts = slot;
    slot = null;
    if (cts is null) return;
    try { cts.Cancel(); } catch (ObjectDisposedException) { }
    cts.Dispose();
  }

  public void Dispose()
  {
    if (_isDisposed) return;
    _isDisposed = true;
    CancelRequest(ref _centerCts);
    CancelRequest(ref _routeCts);
  }
}
