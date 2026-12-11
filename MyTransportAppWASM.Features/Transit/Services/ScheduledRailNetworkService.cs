using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
  private readonly Dictionary<string, IReadOnlyList<StaticFrequency>> _providerFrequencies = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _providerFrequenciesRetryAfter = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, ScheduledDayEntry> _scheduledDayEntries = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, DateTimeOffset> _scheduledNetworkRetryAfter = new(StringComparer.OrdinalIgnoreCase);

  public ScheduledRailNetworkService(
    ITransportStaticDataService? staticDataService = null,
    ILogger<ScheduledRailNetworkService>? logger = null)
  {
    _staticDataService = staticDataService;
    _logger = logger ?? NullLogger<ScheduledRailNetworkService>.Instance;
  }

  public void Clear()
  {
    _providerFrequencies.Clear();
    _providerFrequenciesRetryAfter.Clear();
    _scheduledDayEntries.Clear();
    _scheduledNetworkRetryAfter.Clear();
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
        freqProviders.Select(provider => FetchProviderFrequenciesAsync(provider.Name, provider.StaticData!, cancellationToken)));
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

      estimated.AddRange(ScheduledRailPositionEstimator.EstimateVehicles(entry.CompiledNetwork, provider, utcNow));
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
      frequenciesTask = FetchFrequenciesOrEmptyAsync(source, cancellationToken);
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

  private async Task<(TransportStaticData Source, IReadOnlyList<StaticFrequency>? Frequencies)> FetchProviderFrequenciesAsync(
    string providerName,
    TransportStaticData source,
    CancellationToken cancellationToken)
  {
    try
    {
      var frequencies = await _staticDataService!.GetFrequenciesAsync(source, cancellationToken);
      return (source, frequencies);
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogDebug("Static frequencies lookup failed for {Provider}: {Message}", providerName, ex.Message);
      return (source, null);
    }
  }

  private async Task<IReadOnlyList<StaticFrequency>> FetchFrequenciesOrEmptyAsync(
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
      _logger.LogDebug("Static frequencies fetch failed for {BaseUrl}: {Message}", source.BaseUrl, ex.Message);
      return [];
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
      _logger.LogDebug("Scheduled rail map lookup failed for {Provider} ({Date}): {Message}", providerName, serviceDate, ex.Message);
      return (source, null);
    }
  }

  private void PruneStaleEntries(string todayDate)
  {
    if (_scheduledDayEntries.Count == 0) return;

    var suffix = $"|{todayDate}";
    var staleKeys = new List<string>();
    foreach (var key in _scheduledDayEntries.Keys)
    {
      if (!key.EndsWith(suffix, StringComparison.Ordinal))
      {
        staleKeys.Add(key);
      }
    }

    foreach (var key in staleKeys)
    {
      _scheduledDayEntries.Remove(key);
      _scheduledNetworkRetryAfter.Remove(key);
    }
  }

  private static string GetServiceDate(DateTimeOffset utcNow) =>
    MalaysiaTime.Convert(utcNow).Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

  private static string GetFrequencyKey(TransportStaticData source) =>
    $"{source.BaseUrl.Trim()}|{source.FrequenciesPath.Trim()}";

  private static string GetScheduledDayKey(TransportStaticData source, string serviceDate) =>
    $"{source.BaseUrl.Trim()}|{serviceDate}";
}
