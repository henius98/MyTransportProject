using System.Globalization;
using System.Text.Json;

namespace MyTransportAppWASM.Features.Transit.Services;

internal sealed record CompiledFrequencyWindow(
  int StartSecs,
  int EndSecs,
  int HeadwaySecs);

internal readonly record struct StopScheduleFeature(
  int FeatureIndex,
  string RouteId,
  string? StopName,
  List<string>? TripIds,
  string? ArrivalsRaw,
  string? DeparturesRaw,
  JsonElement? Geometry);

internal static class ScheduledRailMapParser
{
  public const int MinRouteAdjustmentSecs = -3600;
  public const int MaxRouteAdjustmentSecs = 3600;

  public static int CompareFrequencyWindows(CompiledFrequencyWindow a, CompiledFrequencyWindow b)
  {
    var cmp = a.StartSecs.CompareTo(b.StartSecs);
    if (cmp != 0) return cmp;
    cmp = a.EndSecs.CompareTo(b.EndSecs);
    return cmp != 0 ? cmp : a.HeadwaySecs.CompareTo(b.HeadwaySecs);
  }

  public static Dictionary<string, List<CompiledFrequencyWindow>> IndexFrequenciesByTrip(
    IReadOnlyList<StaticFrequency> frequencies)
  {
    var byTrip = new Dictionary<string, List<CompiledFrequencyWindow>>(StringComparer.Ordinal);
    foreach (var freq in frequencies)
    {
      if (string.IsNullOrWhiteSpace(freq.TripId) || freq.HeadwaySecs <= 0)
      {
        continue;
      }

      if (!TryParseGtfsTimeSecs(freq.StartTime, out var startSecs) ||
          !TryParseGtfsTimeSecs(freq.EndTime, out var endSecs) ||
          endSecs <= startSecs)
      {
        continue;
      }

      var tripId = freq.TripId.Trim();
      if (!byTrip.TryGetValue(tripId, out var list))
      {
        list = [];
        byTrip[tripId] = list;
      }
      list.Add(new CompiledFrequencyWindow(startSecs, endSecs, freq.HeadwaySecs));
    }

    foreach (var list in byTrip.Values)
    {
      list.Sort(CompareFrequencyWindows);
    }

    return byTrip;
  }

  public static int ComputeLastWindowDeparture(CompiledFrequencyWindow freq) =>
    freq.StartSecs + ((freq.EndSecs - freq.StartSecs - 1) / freq.HeadwaySecs) * freq.HeadwaySecs;

  public static bool TryComputeShiftedWindowRange(
    CompiledFrequencyWindow freq,
    int offsetSecs,
    out int shiftedStartSecs,
    out int shiftedEndSecs)
  {
    var lastDep = (long)ComputeLastWindowDeparture(freq);
    var start = (long)freq.StartSecs + offsetSecs;
    var end = lastDep + offsetSecs;
    if (end < 0)
    {
      shiftedStartSecs = 0;
      shiftedEndSecs = 0;
      return false;
    }

    if (start < 0)
    {
      var skipSteps = (-start + freq.HeadwaySecs - 1) / freq.HeadwaySecs;
      start += skipSteps * freq.HeadwaySecs;
    }

    if (start > end || end >= int.MaxValue)
    {
      shiftedStartSecs = 0;
      shiftedEndSecs = 0;
      return false;
    }

    shiftedStartSecs = (int)start;
    shiftedEndSecs = (int)end;
    return true;
  }

  public static List<CompiledFrequencyWindow> ShiftFrequencyWindows(
    IReadOnlyList<CompiledFrequencyWindow> windows,
    int adjustmentSecs)
  {
    var shifted = new List<CompiledFrequencyWindow>(windows.Count);
    foreach (var freq in windows)
    {
      if (TryComputeShiftedWindowRange(freq, adjustmentSecs, out var startSecs, out var lastDepSecs))
      {
        shifted.Add(new CompiledFrequencyWindow(startSecs, lastDepSecs + 1, freq.HeadwaySecs));
      }
    }

    return shifted;
  }

  public static void ScanMapFeatures(
    JsonElement features,
    string? routeIdFilter,
    bool collectSchedules,
    Dictionary<string, SortedSet<string>> routeTripIds,
    List<StopScheduleFeature> pendingStops,
    HashSet<int>? includedFeatures = null,
    Action<string, string?, JsonElement, JsonElement, List<string>?>? onRouteFeature = null,
    Dictionary<string, int>? routeAdjustments = null)
  {
    var hasRouteFilter = !string.IsNullOrEmpty(routeIdFilter);
    var featureIndex = 0;

    foreach (var feature in features.EnumerateArray())
    {
      if (feature.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
      {
        var routeId = ReadString(props, "route_id");
        if (hasRouteFilter && !string.Equals(routeId, routeIdFilter, StringComparison.OrdinalIgnoreCase))
        {
          featureIndex++;
          continue;
        }

        includedFeatures?.Add(featureIndex);

        if (collectSchedules)
        {
          var hasGeometry = feature.TryGetProperty("geometry", out var geometry);
          var kind = ReadString(props, "kind");
          if (string.Equals(kind, "route", StringComparison.OrdinalIgnoreCase))
          {
            var featureTripIds = ReadStringArray(props, "trip_ids");
            if (!string.IsNullOrWhiteSpace(routeId) && featureTripIds != null)
            {
              if (!routeTripIds.TryGetValue(routeId, out var set))
              {
                set = new SortedSet<string>(StringComparer.Ordinal);
                routeTripIds[routeId] = set;
              }
              foreach (var tripId in featureTripIds)
              {
                set.Add(tripId);
              }
            }

            if (routeAdjustments != null &&
                !string.IsNullOrWhiteSpace(routeId) &&
                TryReadRouteAdjustmentSecs(props, out var adjustmentSecs))
            {
              routeAdjustments.TryAdd(routeId, adjustmentSecs);
            }

            if (hasGeometry && onRouteFeature != null && !string.IsNullOrWhiteSpace(routeId))
            {
              onRouteFeature(routeId, ReadString(props, "shape_id"), props, geometry, featureTripIds);
            }
          }
          else if (string.Equals(kind, "stop", StringComparison.OrdinalIgnoreCase))
          {
            var arrivalsRaw = ReadString(props, "arrival_times");
            var departuresRaw = ReadString(props, "departure_times");
            if (!string.IsNullOrWhiteSpace(routeId) &&
                (!string.IsNullOrWhiteSpace(arrivalsRaw) || !string.IsNullOrWhiteSpace(departuresRaw)))
            {
              pendingStops.Add(new StopScheduleFeature(
                featureIndex,
                routeId,
                ReadString(props, "stop_name") ?? ReadString(props, "stop_id"),
                ReadStringArray(props, "trip_ids"),
                arrivalsRaw,
                departuresRaw,
                hasGeometry ? geometry : null));
            }
          }
        }
      }

      featureIndex++;
    }
  }

  public static string[] SplitTimeList(string? raw) =>
    string.IsNullOrWhiteSpace(raw)
      ? []
      : raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

  public static bool TryResolveStopTripArrivals(
    string? arrivalsRaw,
    List<string>? stopTripIds,
    string routeId,
    Dictionary<string, SortedSet<string>> routeTripIds,
    ref Dictionary<string, string[]>? sortedRouteTrips,
    out IReadOnlyList<string> alignedTripIds,
    out string[] arrivals)
  {
    alignedTripIds = [];
    arrivals = SplitTimeList(arrivalsRaw);
    if (arrivals.Length == 0)
    {
      return false;
    }

    // Prefer explicit per-stop trip_ids (supports asymmetric/express trips); fall back to sorted route trip_ids when symmetric.
    if (stopTripIds != null && stopTripIds.Count == arrivals.Length)
    {
      alignedTripIds = stopTripIds;
      return true;
    }

    if (stopTripIds == null)
    {
      sortedRouteTrips ??= new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
      if (!sortedRouteTrips.TryGetValue(routeId, out var fallbackTripIds) &&
          routeTripIds.TryGetValue(routeId, out var set))
      {
        fallbackTripIds = set.ToArray();
        sortedRouteTrips[routeId] = fallbackTripIds;
      }

      if (fallbackTripIds != null && fallbackTripIds.Length == arrivals.Length)
      {
        alignedTripIds = fallbackTripIds;
        return true;
      }
    }

    return false;
  }

  public static bool TryResolveStopTripTimes(
    StopScheduleFeature stop,
    Dictionary<string, SortedSet<string>> routeTripIds,
    ref Dictionary<string, string[]>? sortedRouteTrips,
    bool allowDepartureOnlyFallback,
    out IReadOnlyList<string> alignedTripIds,
    out string[] primaryTimes,
    out string[]? departures)
  {
    departures = null;
    var hasArrivals = !string.IsNullOrWhiteSpace(stop.ArrivalsRaw);
    if (!hasArrivals && !allowDepartureOnlyFallback)
    {
      alignedTripIds = [];
      primaryTimes = [];
      return false;
    }

    if (!TryResolveStopTripArrivals(
          hasArrivals ? stop.ArrivalsRaw : stop.DeparturesRaw,
          stop.TripIds,
          stop.RouteId,
          routeTripIds,
          ref sortedRouteTrips,
          out alignedTripIds,
          out primaryTimes))
    {
      return false;
    }

    if (hasArrivals && !string.IsNullOrWhiteSpace(stop.DeparturesRaw))
    {
      var parsedDepartures = SplitTimeList(stop.DeparturesRaw);
      if (parsedDepartures.Length == alignedTripIds.Count)
      {
        departures = parsedDepartures;
      }
    }

    return true;
  }

  public static int ResolveDepartureSecs(string[]? departures, int index, int arrSecs) =>
    departures != null &&
    (uint)index < (uint)departures.Length &&
    TryParseGtfsTimeSecs(departures[index], out var parsedDepSecs) &&
    parsedDepSecs > arrSecs
      ? parsedDepSecs
      : arrSecs;

  public static bool TryParseGtfsTimeSecs(string? raw, out int seconds)
  {
    seconds = 0;
    if (string.IsNullOrWhiteSpace(raw))
    {
      return false;
    }

    var trimmed = raw.AsSpan().Trim();
    var firstColon = trimmed.IndexOf(':');
    if (firstColon <= 0)
    {
      return false;
    }

    var rest = trimmed[(firstColon + 1)..];
    var secondColon = rest.IndexOf(':');
    if (secondColon <= 0)
    {
      return false;
    }

    if (!int.TryParse(trimmed[..firstColon], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
        !int.TryParse(rest[..secondColon], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
        !int.TryParse(rest[(secondColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var secs) ||
        minutes is < 0 or >= 60 ||
        secs is < 0 or >= 60)
    {
      return false;
    }

    seconds = hours * 3600 + minutes * 60 + secs;
    return true;
  }

  public static int InferDirectionId(string tripId, string? shapeId)
  {
    if (TryReadTrailingDigit(tripId, out var tripDir)) return tripDir;
    if (!string.IsNullOrEmpty(shapeId) && TryReadTrailingDigit(shapeId, out var shapeDir)) return shapeDir;
    return 0;
  }

  private static bool TryReadTrailingDigit(string value, out int digit)
  {
    digit = 0;
    var sep = value.LastIndexOf('_');
    if (sep >= 0 && sep == value.Length - 2 && value[^1] is '0' or '1')
    {
      digit = value[^1] - '0';
      return true;
    }
    return false;
  }

  public static bool TryReadRouteAdjustmentSecs(JsonElement element, out int adjustmentSecs)
  {
    adjustmentSecs = 0;
    if (!element.TryGetProperty("adjustment_secs", out var value) ||
        value.ValueKind != JsonValueKind.Number ||
        !value.TryGetInt64(out var raw))
    {
      return false;
    }

    adjustmentSecs = (int)Math.Clamp(raw, MinRouteAdjustmentSecs, MaxRouteAdjustmentSecs);
    return true;
  }

  public static string? ReadString(JsonElement element, string property)
  {
    if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
    {
      return null;
    }

    var trimmed = value.GetString()?.Trim();
    return string.IsNullOrEmpty(trimmed) ? null : trimmed;
  }

  public static List<string>? ReadStringArray(JsonElement element, string property)
  {
    if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    var list = new List<string>(value.GetArrayLength());
    foreach (var item in value.EnumerateArray())
    {
      if (item.ValueKind == JsonValueKind.String)
      {
        var text = item.GetString()?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
          list.Add(text);
        }
      }
    }
    return list;
  }
}
