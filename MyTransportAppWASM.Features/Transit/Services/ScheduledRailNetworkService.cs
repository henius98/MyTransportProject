using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Features.Transit.Services;

/// <summary>
/// Deep module that compiles and caches scheduled rail networks once per Malaysia service day,
/// serving both live vehicle estimation and enriched static route GeoJSON without duplicate fetches.
/// </summary>
public sealed class ScheduledRailNetworkService
{
  private sealed record ScheduledDayEntry(
    string RawGeoJson,
    IReadOnlyList<StaticFrequency> Frequencies,
    ScheduledRailDayNetwork CompiledNetwork);

  private readonly ITransportStaticDataService? _staticDataService;
  private readonly ILogger<ScheduledRailNetworkService> _logger;
  private readonly MapCacheExpirationOptions _mapCacheExpiration;
  private readonly Dictionary<string, IReadOnlyList<StaticFrequency>> _providerFrequencies = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _providerFrequenciesRetryAfter = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, ScheduledDayEntry> _scheduledDayEntries = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _scheduledNetworkRetryAfter = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, RailBusynessResponse> _busynessEntries = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _busynessRetryAfter = new(StringComparer.OrdinalIgnoreCase);

  public ScheduledRailNetworkService(
    ITransportStaticDataService? staticDataService = null,
    ILogger<ScheduledRailNetworkService>? logger = null,
    IOptions<CacheExpirationOptions>? cacheExpiration = null)
  {
    _staticDataService = staticDataService;
    _logger = logger ?? NullLogger<ScheduledRailNetworkService>.Instance;
    _mapCacheExpiration = cacheExpiration?.Value.Map ?? new MapCacheExpirationOptions();
  }

  public void Clear()
  {
    _providerFrequencies.Clear();
    _providerFrequenciesRetryAfter.Clear();
    _scheduledDayEntries.Clear();
    _scheduledNetworkRetryAfter.Clear();
    _busynessEntries.Clear();
    _busynessRetryAfter.Clear();
  }

  public async Task EnsureNetworksAsync(
    IReadOnlyList<TransportProvider> nearbyScheduleProviders,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    if (_staticDataService == null) return;

    var todayDate = GetServiceDate(now);
    PruneStaleEntries(todayDate);

    var freqProviders = new List<TransportProvider>();
    var queuedFreqKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var provider in nearbyScheduleProviders)
    {
      if (!provider.HasFrequencyFeed) continue;
      var freqKey = GetFrequencyKey(provider.StaticData!);
      if (!queuedFreqKeys.Add(freqKey) || _providerFrequencies.ContainsKey(freqKey)) continue;
      if (_providerFrequenciesRetryAfter.TryGetValue(freqKey, out var retryAt) && now < retryAt) continue;
      freqProviders.Add(provider);
    }

    if (freqProviders.Count > 0)
    {
      var freqResults = await Task.WhenAll(
        freqProviders.Select(async provider => (provider.StaticData!, await TryFetchFrequenciesAsync(provider.Name, provider.StaticData!, cancellationToken))));
      foreach (var (source, frequencies) in freqResults)
      {
        var freqKey = GetFrequencyKey(source);
        if (frequencies != null)
        {
          _providerFrequenciesRetryAfter.Remove(freqKey);
          _providerFrequencies[freqKey] = frequencies;
        }
        else
        {
          _providerFrequenciesRetryAfter[freqKey] = now.AddMinutes(1);
        }
      }
    }

    var mapRequests = new List<(TransportProvider Provider, IReadOnlyList<StaticFrequency> Frequencies)>();
    var queuedDayKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var provider in nearbyScheduleProviders)
    {
      if (!provider.HasFrequencyFeed) continue;
      if (!_providerFrequencies.TryGetValue(GetFrequencyKey(provider.StaticData!), out var frequencies) || frequencies.Count == 0) continue;

      var dayKey = GetScheduledDayKey(provider.StaticData!, todayDate);
      if (!queuedDayKeys.Add(dayKey) || _scheduledDayEntries.ContainsKey(dayKey)) continue;
      if (_scheduledNetworkRetryAfter.TryGetValue(dayKey, out var retryAt) && now < retryAt) continue;
      mapRequests.Add((provider, frequencies));
    }

    if (mapRequests.Count == 0) return;

    var dayResults = await Task.WhenAll(
      mapRequests.Select(req => FetchScheduledDayEntryAsync(req.Provider.Name, req.Provider.StaticData!, todayDate, req.Frequencies, cancellationToken)));

    foreach (var (source, entry) in dayResults)
    {
      var dayKey = GetScheduledDayKey(source, todayDate);
      if (entry != null)
      {
        _scheduledNetworkRetryAfter.Remove(dayKey);
        _scheduledDayEntries[dayKey] = entry;
      }
      else
      {
        _scheduledNetworkRetryAfter[dayKey] = now.AddMinutes(1);
      }
    }
  }

  public List<BusLocation> EstimateVehicles(
    IReadOnlyList<TransportProvider> nearbyScheduleProviders,
    DateTimeOffset utcNow)
  {
    if (nearbyScheduleProviders.Count == 0) return [];

    var todayDate = GetServiceDate(utcNow);
    var estimated = new List<BusLocation>();
    foreach (var provider in nearbyScheduleProviders)
    {
      if (!provider.HasFrequencyFeed) continue;

      if (!_scheduledDayEntries.TryGetValue(GetScheduledDayKey(provider.StaticData!, todayDate), out var entry))
      {
        continue;
      }

      estimated.AddRange(ScheduledRailPositionEstimator.EstimateVehicles(
        entry.CompiledNetwork,
        provider,
        utcNow,
        _mapCacheExpiration.StaticDataResetHour));
    }
    return estimated;
  }

  public async Task<string> GetEnrichedRouteMapAsync(
    TransportStaticData source,
    string routeId,
    string serviceDate,
    CancellationToken cancellationToken)
  {
    if (_staticDataService == null) return string.Empty;

    var dayKey = GetScheduledDayKey(source, serviceDate);
    if (_scheduledDayEntries.TryGetValue(dayKey, out var cached))
    {
      return ScheduledRailMapEnricher.Enrich(cached.RawGeoJson, cached.Frequencies, routeId);
    }

    var freqKey = GetFrequencyKey(source);
    var mapTask = _staticDataService.GetMapAsync(source, string.Empty, serviceDate, cancellationToken);
    Task<IReadOnlyList<StaticFrequency>> frequenciesTask;
    if (_providerFrequencies.TryGetValue(freqKey, out var cachedFreqs))
    {
      frequenciesTask = Task.FromResult(cachedFreqs);
    }
    else
    {
      frequenciesTask = TryFetchFrequenciesAsync(source.BaseUrl, source, cancellationToken)
        .ContinueWith(static t => t.Result ?? (IReadOnlyList<StaticFrequency>)[], TaskContinuationOptions.ExecuteSynchronously);
    }

    await Task.WhenAll(mapTask, frequenciesTask);
    var rawGeoJson = await mapTask;
    var frequencies = await frequenciesTask;

    if (frequencies.Count > 0 && !_providerFrequencies.ContainsKey(freqKey))
    {
      _providerFrequencies[freqKey] = frequencies;
    }

    if (string.IsNullOrWhiteSpace(rawGeoJson))
    {
      return string.Empty;
    }

    if (frequencies.Count > 0)
    {
      var compiled = ScheduledRailPositionEstimator.CompileForServiceDay(rawGeoJson, frequencies);
      _scheduledDayEntries[dayKey] = new ScheduledDayEntry(rawGeoJson, frequencies, compiled);
    }

    return ScheduledRailMapEnricher.Enrich(rawGeoJson, frequencies, routeId);
  }

  public async Task<RailBusynessResponse?> TryGetBusynessAsync(
    TransportStaticData source,
    string? serviceDate,
    CancellationToken cancellationToken)
  {
    if (_staticDataService == null ||
        string.IsNullOrWhiteSpace(source.BaseUrl) ||
        string.IsNullOrWhiteSpace(source.BusynessPath))
    {
      return null;
    }

    var now = DateTimeOffset.UtcNow;
    var todayDate = GetServiceDate(now);
    PruneDictionaryBySuffix(_busynessEntries, _busynessRetryAfter, $"|{todayDate}");

    var dayScope = TransportStaticDataService.ResolveBusynessDayScope(serviceDate);
    var busynessKey = GetBusynessKey(source, dayScope, todayDate);
    if (_busynessEntries.TryGetValue(busynessKey, out var cached))
    {
      return cached;
    }

    if (_busynessRetryAfter.TryGetValue(busynessKey, out var retryAt) && now < retryAt)
    {
      return null;
    }

    try
    {
      var response = await _staticDataService.GetBusynessAsync(source, serviceDate, cancellationToken);
      if (response != null && ((response.Stations?.Count ?? 0) > 0 || (response.Segments?.Count ?? 0) > 0))
      {
        _busynessRetryAfter.Remove(busynessKey);
        _busynessEntries[busynessKey] = response;
        return response;
      }

      _busynessRetryAfter[busynessKey] = now.AddMinutes(1);
      return null;
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      _busynessRetryAfter[busynessKey] = now.AddMinutes(1);
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Static busyness fetch failed for {BaseUrl} ({DayScope}): {Message}", source.BaseUrl, dayScope, ex.Message);
      }
      return null;
    }
  }

  private async Task<IReadOnlyList<StaticFrequency>?> TryFetchFrequenciesAsync(
    string label,
    TransportStaticData source,
    CancellationToken cancellationToken)
  {
    try
    {
      return await _staticDataService!.GetFrequenciesAsync(source, cancellationToken);
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Static frequencies fetch failed for {Label}: {Message}", label, ex.Message);
      }
      return null;
    }
  }

  private async Task<(TransportStaticData Source, ScheduledDayEntry? Entry)> FetchScheduledDayEntryAsync(
    string providerName,
    TransportStaticData source,
    string serviceDate,
    IReadOnlyList<StaticFrequency> frequencies,
    CancellationToken cancellationToken)
  {
    try
    {
      var mapGeoJson = await _staticDataService!.GetMapAsync(source, "", serviceDate, cancellationToken);
      if (string.IsNullOrWhiteSpace(mapGeoJson))
      {
        return (source, null);
      }

      var compiled = ScheduledRailPositionEstimator.CompileForServiceDay(mapGeoJson, frequencies);
      return (source, new ScheduledDayEntry(mapGeoJson, frequencies, compiled));
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Scheduled rail map lookup failed for {Provider} ({Date}): {Message}", providerName, serviceDate, ex.Message);
      }
      return (source, null);
    }
  }

  private void PruneStaleEntries(string todayDate)
  {
    var suffix = $"|{todayDate}";
    PruneDictionaryBySuffix(_scheduledDayEntries, _scheduledNetworkRetryAfter, suffix);
    PruneDictionaryBySuffix(_busynessEntries, _busynessRetryAfter, suffix);
  }

  private static void PruneDictionaryBySuffix<T>(
    Dictionary<string, T> entries,
    Dictionary<string, DateTimeOffset> retryAfter,
    string suffix)
  {
    if (entries.Count == 0 && retryAfter.Count == 0) return;

    var staleKeys = new List<string>();
    foreach (var key in entries.Keys)
    {
      if (!key.EndsWith(suffix, StringComparison.Ordinal))
      {
        staleKeys.Add(key);
      }
    }

    foreach (var key in retryAfter.Keys)
    {
      if (!key.EndsWith(suffix, StringComparison.Ordinal))
      {
        staleKeys.Add(key);
      }
    }

    foreach (var key in staleKeys)
    {
      entries.Remove(key);
      retryAfter.Remove(key);
    }
  }

  private string GetServiceDate(DateTimeOffset utcNow) =>
    _mapCacheExpiration.GetStaticDataServiceDay(utcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

  private static string GetFrequencyKey(TransportStaticData source) =>
    $"{source.BaseUrl.Trim()}|{source.FrequenciesPath.Trim()}";

  private static string GetScheduledDayKey(TransportStaticData source, string serviceDate) =>
    $"{source.BaseUrl.Trim()}|{serviceDate}";

  private static string GetBusynessKey(TransportStaticData source, string dayScope, string todayDate) =>
    $"{source.BaseUrl.Trim()}|{source.BusynessPath.Trim()}|{dayScope}|{todayDate}";
}
