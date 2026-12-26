using System.Buffers;
using System.Text;
using System.Text.Json;

namespace MyTransportAppWASM.Features.Transit.Services;

internal static class ScheduledRailMapEnricher
{
  private readonly record struct TripStopEndpoint(int ArrSecs, string? StopName, int FeatureIndex);
  private readonly record struct StopTripEntry(string TripId, int ArrSecs, int DwellSecs);
  private readonly record struct ParsedStopSchedule(int FeatureIndex, string RouteId, List<StopTripEntry> Entries);

  private sealed class TripEnrichmentMeta
  {
    public string? ShapeId { get; set; }
    public TripStopEndpoint? FirstStop { get; set; }
    public TripStopEndpoint? LastStop { get; set; }
  }

  private sealed record StopFrequencyWindow(
    int StartSecs,
    int EndSecs,
    int HeadwaySecs,
    int DirectionId,
    string Endpoint,
    bool IsTerminus,
    int DwellSecs = 0);

  public static string Enrich(
    string mapGeoJson,
    IReadOnlyList<StaticFrequency> frequencies,
    string? routeIdFilter = null)
  {
    ArgumentNullException.ThrowIfNull(frequencies);

    var trimmedRouteFilter = routeIdFilter?.Trim();
    var hasRouteFilter = !string.IsNullOrEmpty(trimmedRouteFilter);

    if (string.IsNullOrWhiteSpace(mapGeoJson) || (!hasRouteFilter && frequencies.Count == 0))
    {
      return mapGeoJson;
    }

    var freqByTrip = frequencies.Count > 0
      ? ScheduledRailMapParser.IndexFrequenciesByTrip(frequencies)
      : new Dictionary<string, List<CompiledFrequencyWindow>>(StringComparer.Ordinal);
    if (!hasRouteFilter && freqByTrip.Count == 0)
    {
      return mapGeoJson;
    }

    using var document = JsonDocument.Parse(mapGeoJson);
    if (document.RootElement.ValueKind != JsonValueKind.Object ||
        !document.RootElement.TryGetProperty("features", out var features) ||
        features.ValueKind != JsonValueKind.Array)
    {
      return mapGeoJson;
    }

    var routeTripIds = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
    var routeAdjustments = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var tripMeta = new Dictionary<string, TripEnrichmentMeta>(StringComparer.Ordinal);
    var pendingStops = new List<StopScheduleFeature>();
    HashSet<int>? includedFeatures = hasRouteFilter ? [] : null;

    ScheduledRailMapParser.ScanMapFeatures(
      features,
      trimmedRouteFilter,
      collectSchedules: freqByTrip.Count > 0,
      routeTripIds,
      pendingStops,
      includedFeatures,
      onRouteFeature: (_, shapeId, _, _, featureTripIds) =>
      {
        if (featureTripIds == null || string.IsNullOrWhiteSpace(shapeId)) return;
        foreach (var tripId in featureTripIds)
        {
          var meta = GetOrCreateTripMeta(tripMeta, tripId);
          meta.ShapeId ??= shapeId;
        }
      },
      routeAdjustments: routeAdjustments);

    if (!hasRouteFilter && pendingStops.Count == 0)
    {
      return mapGeoJson;
    }

    Dictionary<string, string[]>? sortedRouteTrips = null;
    var parsedStops = new List<ParsedStopSchedule>(pendingStops.Count);

    foreach (var stop in pendingStops)
    {
      if (!ScheduledRailMapParser.TryResolveStopTripTimes(
            stop,
            routeTripIds,
            ref sortedRouteTrips,
            allowDepartureOnlyFallback: false,
            out var alignedTripIds,
            out var arrivals,
            out var departures))
      {
        continue;
      }

      var entries = new List<StopTripEntry>(alignedTripIds.Count);
      for (var i = 0; i < alignedTripIds.Count; i++)
      {
        var tripId = alignedTripIds[i];
        if (!ScheduledRailMapParser.TryParseGtfsTimeSecs(arrivals[i], out var arrSecs))
        {
          continue;
        }

        var depSecs = ScheduledRailMapParser.ResolveDepartureSecs(departures, i, arrSecs);
        entries.Add(new StopTripEntry(tripId, arrSecs, depSecs - arrSecs));

        var meta = GetOrCreateTripMeta(tripMeta, tripId);
        if (meta.FirstStop is not { } firstStop || arrSecs < firstStop.ArrSecs)
        {
          meta.FirstStop = new TripStopEndpoint(arrSecs, stop.StopName, stop.FeatureIndex);
        }

        if (meta.LastStop is not { } lastStop || arrSecs >= lastStop.ArrSecs)
        {
          meta.LastStop = new TripStopEndpoint(arrSecs, stop.StopName, stop.FeatureIndex);
        }
      }

      if (entries.Count > 0)
      {
        parsedStops.Add(new ParsedStopSchedule(stop.FeatureIndex, stop.RouteId, entries));
      }
    }

    var stopWindows = ComputeStopArrivalWindows(parsedStops, freqByTrip, tripMeta, routeAdjustments);

    if (!hasRouteFilter && stopWindows.Count == 0)
    {
      return mapGeoJson;
    }

    return RewriteGeoJson(document.RootElement, features, includedFeatures, stopWindows, mapGeoJson.Length);
  }

  private static TripEnrichmentMeta GetOrCreateTripMeta(
    Dictionary<string, TripEnrichmentMeta> tripMeta,
    string tripId)
  {
    if (!tripMeta.TryGetValue(tripId, out var meta))
    {
      meta = new TripEnrichmentMeta();
      tripMeta[tripId] = meta;
    }
    return meta;
  }

  private static Dictionary<int, List<StopFrequencyWindow>> ComputeStopArrivalWindows(
    List<ParsedStopSchedule> parsedStops,
    Dictionary<string, List<CompiledFrequencyWindow>> freqByTrip,
    Dictionary<string, TripEnrichmentMeta> tripMeta,
    Dictionary<string, int> routeAdjustments)
  {
    var stopWindows = new Dictionary<int, List<StopFrequencyWindow>>();
    foreach (var (index, routeId, entries) in parsedStops)
    {
      var hasFrequencyMatch = false;
      foreach (var entry in entries)
      {
        if (freqByTrip.ContainsKey(entry.TripId))
        {
          hasFrequencyMatch = true;
          break;
        }
      }

      if (!hasFrequencyMatch)
      {
        continue;
      }

      var adjustmentSecs = routeAdjustments.GetValueOrDefault(routeId);
      var arrivalWindows = new List<StopFrequencyWindow>();

      foreach (var (tripId, arrSecs, dwellSecs) in entries)
      {
        tripMeta.TryGetValue(tripId, out var meta);
        var directionId = ScheduledRailMapParser.InferDirectionId(tripId, meta?.ShapeId);
        var firstStop = meta?.FirstStop;
        var lastStop = meta?.LastStop;
        var isTerminus = firstStop is { } first &&
                         lastStop is { } last &&
                         (last.ArrSecs > first.ArrSecs || last.FeatureIndex != first.FeatureIndex) &&
                         index == last.FeatureIndex &&
                         arrSecs == last.ArrSecs;
        var endpoint = isTerminus
          ? (firstStop?.StopName ?? string.Empty)
          : (lastStop?.StopName ?? string.Empty);

        if (freqByTrip.TryGetValue(tripId, out var windows) && firstStop is { } origin)
        {
          var arrOffset = arrSecs - origin.ArrSecs;
          foreach (var freq in windows)
          {
            if (ScheduledRailMapParser.TryComputeShiftedWindowRange(
                  freq,
                  arrOffset + adjustmentSecs,
                  out var arrStart,
                  out var arrEnd))
            {
              arrivalWindows.Add(new StopFrequencyWindow(
                arrStart,
                arrEnd,
                freq.HeadwaySecs,
                directionId,
                endpoint,
                isTerminus,
                dwellSecs));
            }
          }
        }
        else
        {
          arrivalWindows.Add(new StopFrequencyWindow(arrSecs, arrSecs, 1, directionId, endpoint, isTerminus, dwellSecs));
        }
      }

      if (arrivalWindows.Count > 0)
      {
        SortAndDeduplicateWindows(arrivalWindows);
        stopWindows[index] = arrivalWindows;
      }
    }

    return stopWindows;
  }

  private static string RewriteGeoJson(
    JsonElement root,
    JsonElement features,
    HashSet<int>? includedFeatures,
    Dictionary<int, List<StopFrequencyWindow>> stopWindows,
    int initialCapacity)
  {
    var buffer = new ArrayBufferWriter<byte>(initialCapacity);
    using (var writer = new Utf8JsonWriter(buffer))
    {
      writer.WriteStartObject();
      foreach (var rootProp in root.EnumerateObject())
      {
        if (!string.Equals(rootProp.Name, "features", StringComparison.Ordinal))
        {
          rootProp.WriteTo(writer);
          continue;
        }

        writer.WritePropertyName("features");
        writer.WriteStartArray();
        var currentIndex = 0;
        foreach (var feature in features.EnumerateArray())
        {
          if (includedFeatures != null && !includedFeatures.Contains(currentIndex))
          {
            currentIndex++;
            continue;
          }

          if (!stopWindows.TryGetValue(currentIndex, out var windows))
          {
            feature.WriteTo(writer);
          }
          else
          {
            writer.WriteStartObject();
            foreach (var featureProp in feature.EnumerateObject())
            {
              if (!string.Equals(featureProp.Name, "properties", StringComparison.Ordinal) ||
                  featureProp.Value.ValueKind != JsonValueKind.Object)
              {
                featureProp.WriteTo(writer);
                continue;
              }

              writer.WritePropertyName("properties");
              writer.WriteStartObject();
              foreach (var prop in featureProp.Value.EnumerateObject())
              {
                if (prop.Name == "frequency_arrivals")
                {
                  continue;
                }
                prop.WriteTo(writer);
              }
              WriteFrequencyWindowsProperty(writer, "frequency_arrivals", windows);
              writer.WriteEndObject();
            }
            writer.WriteEndObject();
          }
          currentIndex++;
        }
        writer.WriteEndArray();
      }
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(buffer.WrittenSpan);
  }

  private static int CompareStopFrequencyWindows(StopFrequencyWindow a, StopFrequencyWindow b)
  {
    var cmp = a.IsTerminus.CompareTo(b.IsTerminus);
    if (cmp != 0) return cmp;
    cmp = a.DirectionId.CompareTo(b.DirectionId);
    if (cmp != 0) return cmp;
    cmp = string.CompareOrdinal(a.Endpoint, b.Endpoint);
    if (cmp != 0) return cmp;
    cmp = a.StartSecs.CompareTo(b.StartSecs);
    if (cmp != 0) return cmp;
    cmp = a.EndSecs.CompareTo(b.EndSecs);
    if (cmp != 0) return cmp;
    cmp = a.HeadwaySecs.CompareTo(b.HeadwaySecs);
    return cmp != 0 ? cmp : a.DwellSecs.CompareTo(b.DwellSecs);
  }

  private static void SortAndDeduplicateWindows(List<StopFrequencyWindow> windows)
  {
    if (windows.Count <= 1) return;

    windows.Sort(CompareStopFrequencyWindows);

    var write = 1;
    for (var read = 1; read < windows.Count; read++)
    {
      if (windows[read] != windows[write - 1])
      {
        windows[write++] = windows[read];
      }
    }
    if (write < windows.Count)
    {
      windows.RemoveRange(write, windows.Count - write);
    }
  }

  private static void WriteFrequencyWindowsProperty(
    Utf8JsonWriter writer,
    string propertyName,
    List<StopFrequencyWindow> windows)
  {
    if (windows.Count == 0) return;

    writer.WritePropertyName(propertyName);
    writer.WriteStartArray();
    foreach (var window in windows)
    {
      writer.WriteStartObject();
      writer.WriteNumber("start", window.StartSecs);
      writer.WriteNumber("end", window.EndSecs);
      writer.WriteNumber("headway", window.HeadwaySecs);
      writer.WriteNumber("direction", window.DirectionId);
      if (!string.IsNullOrEmpty(window.Endpoint))
      {
        writer.WriteString("endpoint", window.Endpoint);
      }
      writer.WriteBoolean("is_terminus", window.IsTerminus);
      if (window.DwellSecs > 0)
      {
        writer.WriteNumber("dwell", window.DwellSecs);
      }
      writer.WriteEndObject();
    }
    writer.WriteEndArray();
  }
}
