using System.Text.Json.Serialization;

namespace MyTransportAppWASM.Features.Transit.Models;

public sealed record RailBusynessResponse(
  [property: JsonPropertyName("provider")] string Provider,
  [property: JsonPropertyName("day_scope")] string DayScope,
  [property: JsonPropertyName("data_as_of")] string? DataAsOf,
  [property: JsonPropertyName("stations")] IReadOnlyList<StationBusyness>? Stations = null,
  [property: JsonPropertyName("segments")] IReadOnlyList<SegmentBusyness>? Segments = null);

public sealed record StationBusyness(
  [property: JsonPropertyName("stop_id")] string StopId,
  [property: JsonPropertyName("stop_name")] string? StopName,
  [property: JsonPropertyName("route_id")] string? RouteId,
  [property: JsonPropertyName("stop_lat")] double? StopLat,
  [property: JsonPropertyName("stop_lon")] double? StopLon,
  [property: JsonPropertyName("source_station_code")] string SourceStationCode,
  [property: JsonPropertyName("busy_level")] string BusyLevel,
  [property: JsonPropertyName("busy_score")] int BusyScore,
  [property: JsonPropertyName("avg_daily_entries_30d")] double AvgDailyEntries30d,
  [property: JsonPropertyName("avg_daily_exits_30d")] double AvgDailyExits30d,
  [property: JsonPropertyName("avg_daily_total_30d")] double AvgDailyTotal30d,
  [property: JsonPropertyName("avg_daily_transfers_30d")] double AvgDailyTransfers30d,
  [property: JsonPropertyName("avg_daily_entries_90d")] double AvgDailyEntries90d,
  [property: JsonPropertyName("avg_daily_exits_90d")] double AvgDailyExits90d,
  [property: JsonPropertyName("avg_daily_total_90d")] double AvgDailyTotal90d,
  [property: JsonPropertyName("avg_daily_transfers_90d")] double AvgDailyTransfers90d,
  [property: JsonPropertyName("sample_days_30d")] int SampleDays30d,
  [property: JsonPropertyName("sample_days_90d")] int SampleDays90d);

public sealed record SegmentBusyness(
  [property: JsonPropertyName("route_id")] string RouteId,
  [property: JsonPropertyName("direction_id")] int DirectionId,
  [property: JsonPropertyName("stop_sequence")] int StopSequence,
  [property: JsonPropertyName("from_stop_id")] string FromStopId,
  [property: JsonPropertyName("from_stop_name")] string? FromStopName,
  [property: JsonPropertyName("from_stop_lat")] double? FromStopLat,
  [property: JsonPropertyName("from_stop_lon")] double? FromStopLon,
  [property: JsonPropertyName("to_stop_id")] string ToStopId,
  [property: JsonPropertyName("to_stop_name")] string? ToStopName,
  [property: JsonPropertyName("to_stop_lat")] double? ToStopLat,
  [property: JsonPropertyName("to_stop_lon")] double? ToStopLon,
  [property: JsonPropertyName("direction_headsign")] string DirectionHeadsign,
  [property: JsonPropertyName("busy_level")] string BusyLevel,
  [property: JsonPropertyName("busy_score")] int BusyScore,
  [property: JsonPropertyName("route_busy_score")] int RouteBusyScore,
  [property: JsonPropertyName("avg_daily_onboard_30d")] double AvgDailyOnboard30d,
  [property: JsonPropertyName("avg_daily_onboard_90d")] double AvgDailyOnboard90d,
  [property: JsonPropertyName("avg_train_load_30d")] double AvgTrainLoad30d,
  [property: JsonPropertyName("avg_train_load_90d")] double AvgTrainLoad90d,
  [property: JsonPropertyName("utilization_pct")] double UtilizationPct,
  [property: JsonPropertyName("sample_days_30d")] int SampleDays30d,
  [property: JsonPropertyName("sample_days_90d")] int SampleDays90d);

public sealed record BusynessDirectionOption(int DirectionId, string Headsign);

public sealed record BusynessPanelState(
  bool HasFeed = false,
  bool ShowOverlay = true,
  int? SelectedDirectionId = null,
  IReadOnlyList<BusynessDirectionOption>? DirectionOptions = null,
  bool IsUnavailable = false)
{
  public static BusynessPanelState Empty { get; } = new();
  public IReadOnlyList<BusynessDirectionOption> Options => DirectionOptions ?? [];
}

public sealed record JsBusynessLabels(
  [property: JsonPropertyName("sectionTitle")] string SectionTitle,
  [property: JsonPropertyName("low")] string Low,
  [property: JsonPropertyName("moderate")] string Moderate,
  [property: JsonPropertyName("high")] string High,
  [property: JsonPropertyName("veryHigh")] string VeryHigh,
  [property: JsonPropertyName("lineScore")] string LineScore,
  [property: JsonPropertyName("dailyEntries")] string DailyEntries,
  [property: JsonPropertyName("dailyExits")] string DailyExits,
  [property: JsonPropertyName("dailyTransfers")] string DailyTransfers,
  [property: JsonPropertyName("dailyTransfers90d")] string DailyTransfers90d,
  [property: JsonPropertyName("dailyTotal")] string DailyTotal,
  [property: JsonPropertyName("adjacentSegments")] string AdjacentSegments,
  [property: JsonPropertyName("utilization")] string Utilization,
  [property: JsonPropertyName("avgTrainLoad")] string AvgTrainLoad,
  [property: JsonPropertyName("avgTrainLoad90d")] string AvgTrainLoad90d,
  [property: JsonPropertyName("dailyOnboard")] string DailyOnboard,
  [property: JsonPropertyName("dailyOnboard90d")] string DailyOnboard90d,
  [property: JsonPropertyName("ninetyDaySummary")] string NinetyDaySummary,
  [property: JsonPropertyName("sampleDays")] string SampleDays,
  [property: JsonPropertyName("historicalFootnote")] string HistoricalFootnote,
  [property: JsonPropertyName("dayAll")] string DayAll,
  [property: JsonPropertyName("dayWeekday")] string DayWeekday,
  [property: JsonPropertyName("dayWeekend")] string DayWeekend,
  [property: JsonPropertyName("dayMon")] string DayMon,
  [property: JsonPropertyName("dayTue")] string DayTue,
  [property: JsonPropertyName("dayWed")] string DayWed,
  [property: JsonPropertyName("dayThu")] string DayThu,
  [property: JsonPropertyName("dayFri")] string DayFri,
  [property: JsonPropertyName("daySat")] string DaySat,
  [property: JsonPropertyName("daySun")] string DaySun);

public sealed record JsStaticBusynessPayload(
  [property: JsonPropertyName("enabled")] bool Enabled,
  [property: JsonPropertyName("directionId")] int? DirectionId,
  [property: JsonPropertyName("dayScope")] string DayScope,
  [property: JsonPropertyName("dataAsOf")] string? DataAsOf,
  [property: JsonPropertyName("stations")] IReadOnlyList<StationBusyness> Stations,
  [property: JsonPropertyName("segments")] IReadOnlyList<SegmentBusyness> Segments,
  [property: JsonPropertyName("labels")] JsBusynessLabels Labels);

public sealed record JsStaticBusynessViewOptions(
  [property: JsonPropertyName("enabled")] bool Enabled,
  [property: JsonPropertyName("directionId")] int? DirectionId,
  [property: JsonPropertyName("labels")] JsBusynessLabels? Labels = null);
