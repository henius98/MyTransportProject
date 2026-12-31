using System.Globalization;

namespace MyTransportAppWASM.Features.Transit;

public partial class Map
{
  private int _routeWeatherSeq;
  private NonTransitRouteOutcome? _lastNonTransitRouteOutcome;

  private void ResetRouteWeatherState()
  {
    _routeWeatherSeq++;
    _lastNonTransitRouteOutcome = null;
    MapWeather.ClearRouteWeather();
  }

  private async Task OnMapWeatherPreferencesChangedAsync(MapWeatherViewPreferences next)
  {
    if (_isDisposed) return;

    await MapWeather.SavePreferencesAsync(next);
    if (_isDisposed) return;

    var canSyncMap = _mapAdapter.IsLoaded && !Session.MapAuthFailed;
    var radarTemplate = next.ShowRainRadar
      ? await MapWeather.ResolveRainRadarTileUrlTemplateAsync(probeTile: canSyncMap, cancellationToken: _cts.Token)
      : null;
    if (_isDisposed) return;

    if (canSyncMap)
    {
      await TryInvokeMapCleanupAsync(
        () => _mapAdapter.SetViewportWeatherReportingAsync(next.NeedsViewportUpdates),
        "Update viewport weather reporting failed");

      await TryInvokeMapCleanupAsync(
        () => _mapAdapter.SetWeatherTileOverlayAsync(radarTemplate),
        "Update weather radar overlay failed");

      if (!next.ShowRouteWeather)
      {
        _routeWeatherSeq++;
        await TryInvokeMapCleanupAsync(
          () => _mapAdapter.SetRouteEndpointWeatherAsync(null, null),
          "Clear route endpoint weather failed");
      }
      else if (Session.RouteOptions.Count > 0)
      {
        await RefreshActiveTransitRouteWeatherAsync();
      }
      else if (_lastNonTransitRouteOutcome is { Found: true } nonTransit)
      {
        await RefreshNonTransitRouteWeatherAsync(nonTransit);
      }
    }

    if (!_isDisposed) StateHasChanged();
  }

  private async Task RefreshActiveTransitRouteWeatherAsync()
  {
    if (_isDisposed || !MapWeather.Preferences.ShowRouteWeather) return;

    var active = Session.RouteOptions.FirstOrDefault(r => r.OriginalRoute.RouteId == Session.ActiveRouteId)
      ?? Session.RouteOptions.FirstOrDefault();
    if (active is null)
    {
      _routeWeatherSeq++;
      MapWeather.ClearRouteWeather();
      return;
    }

    var route = active.OriginalRoute;
    if (!route.OriginLat.HasValue || !route.OriginLng.HasValue || !route.DestinationLat.HasValue || !route.DestinationLng.HasValue)
    {
      return;
    }

    var seq = ++_routeWeatherSeq;
    var (departTime, arriveTime) = ResolveTransitWeatherWindow(route, departureMode, departureDateTime, MalaysiaTime.Now);

    var summary = await MapWeather.RefreshRouteWeatherAsync(
      route.OriginLat.Value,
      route.OriginLng.Value,
      departTime,
      route.DestinationLat.Value,
      route.DestinationLng.Value,
      arriveTime,
      _cts.Token);

    if (_isDisposed || seq != _routeWeatherSeq) return;
    await PushRouteEndpointWeatherBadgesAsync(summary, seq);
  }

  internal static (DateTimeOffset DepartTime, DateTimeOffset ArriveTime) ResolveTransitWeatherWindow(
    GoogleRoute route,
    string departureMode,
    DateTime departureDateTime,
    DateTimeOffset now)
  {
    var hasDepart = DateTimeOffset.TryParse(
      route.DepartureTimeIso,
      CultureInfo.InvariantCulture,
      DateTimeStyles.RoundtripKind,
      out var parsedDepart);
    var hasArrive = DateTimeOffset.TryParse(
      route.ArrivalTimeIso,
      CultureInfo.InvariantCulture,
      DateTimeStyles.RoundtripKind,
      out var parsedArrive);

    var durationSec = Math.Max(0, route.DurationSeconds);

    if (hasDepart && hasArrive)
    {
      return (parsedDepart, parsedArrive);
    }

    if (hasDepart)
    {
      return (parsedDepart, parsedDepart.AddSeconds(durationSec));
    }

    if (hasArrive)
    {
      return (parsedArrive.AddSeconds(-durationSec), parsedArrive);
    }

    if (string.Equals(departureMode, "arrive", StringComparison.Ordinal))
    {
      var targetArrive = MalaysiaTime.At(departureDateTime);
      return (targetArrive.AddSeconds(-durationSec), targetArrive);
    }

    var targetDepart = string.Equals(departureMode, "depart", StringComparison.Ordinal)
      ? MalaysiaTime.At(departureDateTime)
      : now;
    return (targetDepart, targetDepart.AddSeconds(durationSec));
  }

  private async Task RefreshNonTransitRouteWeatherAsync(NonTransitRouteOutcome outcome)
  {
    if (_isDisposed || !MapWeather.Preferences.ShowRouteWeather || !outcome.Found) return;
    if (!outcome.OriginLat.HasValue || !outcome.OriginLng.HasValue || !outcome.DestinationLat.HasValue || !outcome.DestinationLng.HasValue)
    {
      return;
    }

    var seq = ++_routeWeatherSeq;
    var now = MalaysiaTime.Now;
    var arriveTime = now.AddSeconds(Math.Max(0, outcome.DurationSeconds));
    var summary = await MapWeather.RefreshRouteWeatherAsync(
      outcome.OriginLat.Value,
      outcome.OriginLng.Value,
      now,
      outcome.DestinationLat.Value,
      outcome.DestinationLng.Value,
      arriveTime,
      _cts.Token);

    if (_isDisposed || seq != _routeWeatherSeq) return;
    await PushRouteEndpointWeatherBadgesAsync(summary, seq);
  }

  private async Task PushRouteEndpointWeatherBadgesAsync(RouteWeatherSummary? summary, int seq)
  {
    if (!_mapAdapter.IsLoaded || _isDisposed || Session.MapAuthFailed || seq != _routeWeatherSeq) return;

    var startBadge = MapWeatherCoordinator.ToJsBadge(summary?.Origin, Language.GetOrDefault("MapWeatherDepartShort", "Depart"));
    var endBadge = MapWeatherCoordinator.ToJsBadge(summary?.Destination, Language.GetOrDefault("MapWeatherArriveShort", "Arrive"));
    await TryInvokeMapCleanupAsync(
      () => _mapAdapter.SetRouteEndpointWeatherAsync(startBadge, endBadge),
      "Update route endpoint weather badges failed");
  }
}
