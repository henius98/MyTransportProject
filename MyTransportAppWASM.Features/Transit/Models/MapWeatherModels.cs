namespace MyTransportAppWASM.Features.Transit.Models;

public sealed record MapWeatherViewPreferences
{
  public bool ShowCenterChip { get; init; }
  public bool ShowRouteWeather { get; init; }
  public bool ShowRainRadar { get; init; }

  public int ActiveCount => (ShowCenterChip ? 1 : 0) + (ShowRouteWeather ? 1 : 0) + (ShowRainRadar ? 1 : 0);
  public bool AnyEnabled => ActiveCount > 0;
  public bool NeedsViewportUpdates => ShowCenterChip;
}

public sealed record MapPointWeatherSnapshot(
  double SnappedLat,
  double SnappedLng,
  string? LocationLabel,
  WeatherTimeSlice? CurrentSlice,
  IReadOnlyList<WeatherTimeSlice> NextHours,
  WeatherProviderResult? MetMalaysia,
  WeatherProviderResult? SingaporeNea,
  DateTimeOffset RetrievedAt,
  bool IsStaleFallback);

public sealed record RouteEndpointWeatherBadge(
  DateTimeOffset TargetTime,
  WeatherTimeSlice Slice,
  DateTimeOffset RetrievedAt,
  bool IsStaleFallback);

public sealed record RouteWeatherSummary(
  RouteEndpointWeatherBadge? Origin,
  RouteEndpointWeatherBadge? Destination)
{
  public bool HasAny => Origin is not null || Destination is not null;
}

public sealed record JsEndpointWeatherBadge(
  string IconText,
  string TempText,
  string? RainText,
  string AriaLabel);

public sealed record NonTransitRouteOutcome(
  bool Found,
  double? OriginLat,
  double? OriginLng,
  double? DestinationLat,
  double? DestinationLng,
  int DurationSeconds);
