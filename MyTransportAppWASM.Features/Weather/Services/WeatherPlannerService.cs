using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Features.Weather.Services
{
  public sealed class WeatherPlannerService : IWeatherPlannerService, IDisposable
  {
    internal const int MaxCacheEntries = WeatherResponseCache.DefaultMaxEntries;

    private readonly HttpClient _httpClient;
    private readonly WeatherResponseCache _cache;
    private readonly IPlaceResolutionService? _placeResolutionService;
    private readonly IWeatherStationCatalogService? _stationCatalog;
    private readonly IApiKeyRotationService? _apiKeyRotation;
    private readonly TimeSpan _liveCacheExpiration;
    private readonly TimeSpan _outlookCacheExpiration;
    private readonly TimeSpan _fallbackCacheExpiration;
    private readonly OpenMeteoWeatherAdapter _openMeteo;
    private readonly IReadOnlyList<IWeatherProviderAdapter> _adapters;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public WeatherPlannerService(
      HttpClient httpClient,
      IOptions<CacheExpirationOptions> cacheExpiration,
      IOptions<WeatherOptions> weatherOptions,
      IPlaceResolutionService? placeResolutionService = null,
      IWeatherStationCatalogService? stationCatalog = null,
      Func<DateTimeOffset>? utcNow = null,
      IApiKeyRotationService? apiKeyRotation = null)
    {
      _httpClient = httpClient;
      _cache = new WeatherResponseCache(utcNow ?? (() => DateTimeOffset.UtcNow), MaxCacheEntries);
      var options = weatherOptions.Value ?? new();
      _placeResolutionService = placeResolutionService;
      _stationCatalog = stationCatalog;
      _apiKeyRotation = apiKeyRotation;
      if (_apiKeyRotation is not null)
      {
        _apiKeyRotation.KeysChanged += HandleApiKeysChanged;
      }
      _liveCacheExpiration = GetPositiveDuration(
        cacheExpiration.Value.Weather.LiveSeconds,
        $"{nameof(CacheExpirationOptions.Weather)}:{nameof(WeatherCacheExpirationOptions.LiveSeconds)}");
      _outlookCacheExpiration = GetPositiveDuration(
        cacheExpiration.Value.Weather.OutlookSeconds,
        $"{nameof(CacheExpirationOptions.Weather)}:{nameof(WeatherCacheExpirationOptions.OutlookSeconds)}");
      _fallbackCacheExpiration = GetPositiveDuration(
        cacheExpiration.Value.Weather.FallbackSeconds,
        $"{nameof(CacheExpirationOptions.Weather)}:{nameof(WeatherCacheExpirationOptions.FallbackSeconds)}");

      _openMeteo = new OpenMeteoWeatherAdapter(options.OpenMeteo);
      _adapters =
      [
        new MetMalaysiaWeatherAdapter(options.MetMalaysia),
        _openMeteo,
        new SingaporeNeaWeatherAdapter(options.SingaporeNEA)
      ];
    }

    public async Task<WeatherPlanResult> GetPlanAsync(
      WeatherQuery query,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(query);

      var resolvedQuery = query with { };
      var hasPendingSearch = !string.IsNullOrWhiteSpace(resolvedQuery.PendingSearchText);
      if (!hasPendingSearch && !GeoMath.IsValidCoordinates(resolvedQuery.Latitude, resolvedQuery.Longitude))
      {
        return InvalidPlan(resolvedQuery, "Enter a valid latitude (-90 to 90) and longitude (-180 to 180).");
      }

      var minDate = MalaysiaTime.Today;
      var maxDate = minDate.AddDays(WeatherForecastLimits.OpenMeteoForecastDays - 1);
      var departDate = resolvedQuery.Departure.HasValue ? MalaysiaTime.Convert(resolvedQuery.Departure.Value).Date : (DateTime?)null;
      var returnDate = resolvedQuery.Return.HasValue ? MalaysiaTime.Convert(resolvedQuery.Return.Value).Date : (DateTime?)null;

      if ((departDate.HasValue && (departDate.Value < minDate || departDate.Value > maxDate))
        || (returnDate.HasValue && (returnDate.Value < minDate || returnDate.Value > maxDate)))
      {
        return InvalidPlan(
          resolvedQuery,
          $"Select dates within the {WeatherForecastLimits.OpenMeteoForecastDays}-day forecast window ending {maxDate:dd MMM yyyy}.");
      }

      if (departDate.HasValue && returnDate.HasValue && returnDate.Value < departDate.Value)
      {
        return InvalidPlan(resolvedQuery, "Return date must be on or after the departure date.");
      }

      if (hasPendingSearch)
      {
        var searchText = resolvedQuery.PendingSearchText!.Trim();
        var suggestions = _placeResolutionService != null
          ? await _placeResolutionService.GetSuggestionsAsync(resolvedQuery.PendingSearchText!, cancellationToken)
          : [];
        var exactMatches = suggestions.Where(suggestion =>
          string.Equals(suggestion.Name, searchText, StringComparison.OrdinalIgnoreCase)
          || (!string.IsNullOrWhiteSpace(suggestion.LocationId)
              && string.Equals(suggestion.LocationId, searchText, StringComparison.OrdinalIgnoreCase))).ToList();

        PlaceSuggestion chosen;
        if (exactMatches.Count == 1)
        {
          chosen = exactMatches[0];
        }
        else if (suggestions.Count == 1)
        {
          chosen = suggestions[0];
        }
        else
        {
          var error = suggestions.Count == 0
            ? "Enter a known forecast name or ID, or valid latitude (-90 to 90), longitude (-180 to 180)."
            : "Several forecast locations match. Select a result from the location search.";
          return InvalidPlan(resolvedQuery, error);
        }

        resolvedQuery.ApplyPlace(chosen);
      }

      if (string.IsNullOrWhiteSpace(resolvedQuery.LocationId))
      {
        await ResolveNearestLocationAsync(resolvedQuery, updatePlaceName: false, cancellationToken);
      }

      var realtimeTasks = new List<Task<WeatherProviderResult>>();
      var outlookTasks = new List<Task<WeatherProviderResult>>();

      foreach (var adapter in _adapters)
      {
        if (!adapter.IsEligible(resolvedQuery)) continue;

        realtimeTasks.Add(FetchRealtimeSliceAsync(
          adapter,
          resolvedQuery,
          adapter.BuildEndpoint(resolvedQuery, isOutlook: false),
          forceRefresh,
          cancellationToken));

        if (resolvedQuery.Return.HasValue)
        {
          outlookTasks.Add(FetchOutlookSlicesAsync(
            adapter,
            adapter.BuildEndpoint(resolvedQuery, isOutlook: true),
            adapter.OutlookMaxDays,
            forceRefresh,
            cancellationToken));
        }
      }

      var realtimeAllTask = Task.WhenAll(realtimeTasks);
      var outlookAllTask = Task.WhenAll(outlookTasks);
      await Task.WhenAll(realtimeAllTask, outlookAllTask);

      return new WeatherPlanResult
      {
        Query = resolvedQuery,
        Realtime = (await realtimeAllTask).Where(r => r != null).ToList(),
        Outlooks = (await outlookAllTask).Where(r => r != null).ToList()
      };
    }

    public async Task ResolveNearestLocationAsync(
      WeatherQuery query,
      bool updatePlaceName = false,
      CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(query);
      if (_stationCatalog == null) return;

      var nearest = await _stationCatalog.FindNearestStationAsync(
        query.Latitude,
        query.Longitude,
        cancellationToken);

      query.LocationId = nearest?.LocationId;

      if (updatePlaceName && !string.IsNullOrWhiteSpace(nearest?.LocationName))
      {
        query.PlaceName = nearest.LocationName;
      }
    }

    private static WeatherPlanResult InvalidPlan(WeatherQuery query, string validationError) => new()
    {
      Query = query with { },
      Realtime = Array.Empty<WeatherProviderResult>(),
      Outlooks = Array.Empty<WeatherProviderResult>(),
      ValidationError = validationError
    };

    public async Task<WeatherProviderResult> RefreshProviderAsync(
      string providerName,
      WeatherQuery query,
      bool isOutlook,
      CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(query);

      var adapter = _adapters.FirstOrDefault(a =>
        string.Equals(a.Name, providerName, StringComparison.OrdinalIgnoreCase));
      if (adapter is null)
      {
        throw new ArgumentException($"Unknown weather provider '{providerName}'", nameof(providerName));
      }

      var endpoint = adapter.BuildEndpoint(query, isOutlook);
      return isOutlook
        ? await FetchOutlookSlicesAsync(adapter, endpoint, adapter.OutlookMaxDays, forceRefresh: true, cancellationToken)
        : await FetchRealtimeSliceAsync(adapter, query, endpoint, forceRefresh: true, cancellationToken);
    }

    public async Task<WeatherProviderResult> GetHourlyForecastAsync(
      WeatherQuery query,
      DateTime targetDate,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(query);

      if (!_openMeteo.TryBuildHourlyEndpoint(query, targetDate, out var uri) || uri is null)
      {
        return BuildSample(
          _openMeteo,
          "Unavailable",
          WeatherBadgeTone.Error,
          Array.Empty<WeatherTimeSlice>());
      }

      var result = await FetchProviderDataAsync(_openMeteo, uri, "Outlook", forceRefresh, cancellationToken);

      var periods = result.Periods
        .Where(p => !p.IsPlaceholder && MalaysiaTime.Convert(p.Time).Date == targetDate.Date)
        .OrderBy(p => p.Time)
        .ToList();

      return result with { Periods = periods };
    }

    public async Task<WeatherProviderResult> GetNextHoursForecastAsync(
      WeatherQuery query,
      int hours = 4,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(query);

      if (!_openMeteo.TryBuildNextHoursEndpoint(query, hours, out var uri) || uri is null)
      {
        return BuildSample(
          _openMeteo,
          "Unavailable",
          WeatherBadgeTone.Error,
          Array.Empty<WeatherTimeSlice>());
      }

      var result = await FetchProviderDataAsync(_openMeteo, uri, "Realtime", forceRefresh, cancellationToken);
      var periods = result.Periods
        .Where(p => !p.IsPlaceholder)
        .OrderBy(p => p.Time)
        .Take(Math.Clamp(hours, 1, 24))
        .ToList();

      return result with { Periods = periods };
    }

    private async Task<WeatherProviderResult> FetchRealtimeSliceAsync(
      IWeatherProviderAdapter adapter,
      WeatherQuery query,
      Uri uri,
      bool forceRefresh,
      CancellationToken cancellationToken)
    {
      var result = await FetchProviderDataAsync(adapter, uri, "Realtime", forceRefresh, cancellationToken);

      if (result.Periods.Count > 1)
      {
        result = result with { Periods = adapter.SelectRealtimeSlices(result.Periods, query) };
      }

      return result;
    }

    private async Task<WeatherProviderResult> FetchOutlookSlicesAsync(
      IWeatherProviderAdapter adapter,
      Uri uri,
      int maxDays,
      bool forceRefresh,
      CancellationToken cancellationToken)
    {
      var result = await FetchProviderDataAsync(adapter, uri, "Outlook", forceRefresh, cancellationToken);

      if (result.Periods.Count > 0)
      {
        var today = MalaysiaTime.Today;
        var allowedDates = result.Periods
          .Select(p => MalaysiaTime.Convert(p.Time).Date)
          .Where(date => date >= today)
          .Distinct()
          .OrderBy(date => date)
          .Take(maxDays)
          .ToHashSet();

        var sorted = result.Periods
          .Where(p => allowedDates.Contains(MalaysiaTime.Convert(p.Time).Date))
          .OrderBy(p => p.Time)
          .ToList();
        result = result with { Periods = sorted };
      }

      return result;
    }

    private async Task<WeatherProviderResult> FetchProviderDataAsync(
      IWeatherProviderAdapter adapter,
      Uri endpoint,
      string label,
      bool forceRefresh = false,
      CancellationToken cancellationToken = default)
    {
      var fallback = CreatePlaceholder();
      if (!adapter.Options.Enabled)
      {
        return BuildSample(adapter, "Disabled", WeatherBadgeTone.Muted, fallback, endpoint);
      }

      var isOutlook = IsOutlook(label);
      string cacheKey = $"weather_api_{(isOutlook ? "outlook" : "current")}_{endpoint.AbsoluteUri}";

      if (forceRefresh)
      {
        _cache.Remove(cacheKey);
      }

      Lazy<Task<WeatherProviderResult>>? lazyTask = null;
      try
      {
        var ttl = isOutlook ? _outlookCacheExpiration : _liveCacheExpiration;
        var (entryTask, wasCached) = _cache.GetOrAdd(
          cacheKey,
          ttl,
          () => new Lazy<Task<WeatherProviderResult>>(
            () => FetchProviderDataCoreAsync(adapter, endpoint, label, fallback),
            LazyThreadSafetyMode.ExecutionAndPublication));
        lazyTask = entryTask;

        var cachedResult = await lazyTask.Value.WaitAsync(cancellationToken);

        if (cachedResult.Tone != WeatherBadgeTone.Live)
        {
          // Replace the entry explicitly so transient failures use the shorter fallback lifetime.
          _cache.ApplyFallbackLifetime(cacheKey, lazyTask, _fallbackCacheExpiration);
          return wasCached
            ? cachedResult with { Status = $"{cachedResult.Status} (Cached)", IsCached = true }
            : cachedResult;
        }

        var status = isOutlook ? "FORECAST" : "LIVE";
        if (wasCached) status += " (Cached)";
        return cachedResult with { Status = status, IsCached = wasCached };
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        // The caller only cancelled its wait; the shared request remains useful to
        // other callers and is still bounded by HttpClient.Timeout.
        throw;
      }
      catch (Exception)
      {
        _cache.Remove(cacheKey, lazyTask);
        return BuildSample(adapter, "Unavailable", WeatherBadgeTone.Error, fallback, endpoint);
      }
    }

    private static TimeSpan GetPositiveDuration(int seconds, string name) =>
      seconds > 0
        ? TimeSpan.FromSeconds(seconds)
        : throw new InvalidOperationException($"Cache expiration setting '{name}' must be greater than zero.");

    private static bool IsOutlook(string label) =>
      string.Equals(label, "Outlook", StringComparison.OrdinalIgnoreCase);

    private void HandleApiKeysChanged(ApiKeyProvider? provider)
    {
      if (provider is null or ApiKeyProvider.MetMalaysia or ApiKeyProvider.SingaporeNea)
      {
        _cache.Clear();
      }
    }

    public void Dispose()
    {
      if (_apiKeyRotation is not null)
      {
        _apiKeyRotation.KeysChanged -= HandleApiKeysChanged;
      }
    }

    private async Task<WeatherProviderResult> FetchProviderDataCoreAsync(
      IWeatherProviderAdapter adapter,
      Uri endpoint,
      string label,
      IReadOnlyList<WeatherTimeSlice> fallback)
    {
      var provider = adapter.Options;
      var requestTimeout = _httpClient.Timeout == Timeout.InfiniteTimeSpan
        ? TimeSpan.FromSeconds(15)
        : _httpClient.Timeout;
      using var timeoutCts = new CancellationTokenSource(requestTimeout);
      var requestToken = timeoutCts.Token;

      IReadOnlyList<string> candidates;
      if (adapter.KeyProvider is { } keyProvider && _apiKeyRotation is not null)
      {
        candidates = await _apiKeyRotation.GetOrderedCandidatesAsync(keyProvider, requestToken);
        if (candidates.Count == 0)
        {
          candidates = [string.Empty];
        }
      }
      else
      {
        candidates = [provider.ApiKey ?? string.Empty];
      }

      HttpResponseMessage? lastResponse = null;
      try
      {
        for (var i = 0; i < candidates.Count; i++)
        {
          var candidateKey = candidates[i];
          using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
          adapter.ApplyAuthentication(request, candidateKey);

          // The shared request is bounded by HttpClient.Timeout. Individual callers can
          // cancel their wait without cancelling the request for every coalesced caller.
          var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            requestToken);

          if (response.IsSuccessStatusCode)
          {
            lastResponse?.Dispose();
            lastResponse = response;
            break;
          }

          var isAuthError = response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden;
          var isQuotaError = response.StatusCode == System.Net.HttpStatusCode.TooManyRequests;

          if ((isAuthError || isQuotaError)
              && adapter.KeyProvider is { } activeKeyProvider
              && _apiKeyRotation is not null
              && !string.IsNullOrEmpty(candidateKey))
          {
            await _apiKeyRotation.ReportFailureAsync(
              activeKeyProvider,
              candidateKey,
              isAuthError ? ApiKeyFailureKind.AuthQuarantine : ApiKeyFailureKind.QuotaCooldown,
              CancellationToken.None);

            if (i + 1 < candidates.Count)
            {
              response.Dispose();
              continue;
            }
          }

          lastResponse?.Dispose();
          lastResponse = response;
          break;
        }

        if (lastResponse is null || !lastResponse.IsSuccessStatusCode)
        {
          var statusText = lastResponse is null ? "Unavailable" : $"HTTP {(int)lastResponse.StatusCode}";
          return BuildSample(adapter, statusText, WeatherBadgeTone.Error, fallback, endpoint);
        }

        await using var payload = await lastResponse.Content.ReadAsStreamAsync(requestToken);
        using var document = await JsonDocument.ParseAsync(payload, cancellationToken: requestToken);

        return new WeatherProviderResult
        {
          Provider = adapter.Name,
          Source = provider.Source,
          Status = "LIVE",
          Tone = WeatherBadgeTone.Live,
          RetrievedAt = DateTimeOffset.UtcNow,
          Periods = adapter.ParseSlices(document, fallback, label),
          Endpoint = endpoint
        };
      }
      finally
      {
        lastResponse?.Dispose();
      }
    }

    private static IReadOnlyList<WeatherTimeSlice> CreatePlaceholder() =>
    [
        new()
        {
            Label = "N/A",
            Time = DateTimeOffset.UtcNow,
            Summary = "Pending API data.",
            IsPlaceholder = true
        }
    ];

    private static WeatherProviderResult BuildSample(
      IWeatherProviderAdapter adapter,
      string status,
      WeatherBadgeTone tone,
      IReadOnlyList<WeatherTimeSlice> slices,
      Uri? endpoint = null) => new()
      {
        Provider = adapter.Name,
        Source = adapter.Options.Source ?? "Unknown",
        Status = status,
        Tone = tone,
        RetrievedAt = DateTimeOffset.UtcNow,
        Periods = slices,
        Endpoint = endpoint
      };
  }
}
