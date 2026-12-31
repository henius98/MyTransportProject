using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MyTransportAppWASM.Tests;

public class MapWeatherCoordinatorTests
{
  [Fact]
  public async Task LoadPreferencesAsync_DefaultsAllViewsOff_AndPersistsChanges()
  {
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService();
    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);

    var initial = await coordinator.LoadPreferencesAsync();
    Assert.False(initial.AnyEnabled);
    Assert.False(initial.ShowCenterChip);
    Assert.False(initial.ShowRouteWeather);
    Assert.False(initial.ShowRainRadar);

    var updated = initial with { ShowCenterChip = true, ShowRouteWeather = true, ShowRainRadar = true };
    await coordinator.SavePreferencesAsync(updated);

    using var reloadedCoordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    var reloaded = await reloadedCoordinator.LoadPreferencesAsync();
    Assert.True(reloaded.ShowCenterChip);
    Assert.True(reloaded.ShowRouteWeather);
    Assert.True(reloaded.ShowRainRadar);
    Assert.Equal(3, reloaded.ActiveCount);
    Assert.False((new MapWeatherViewPreferences { ShowRainRadar = true }).NeedsViewportUpdates);
  }

  [Fact]
  public async Task RainRadarTileTemplate_ValidatesApiKeyAndLayer_AndTracksMissingKeyState()
  {
    Assert.Null(MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate(null));
    Assert.Null(MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate(""));
    Assert.Null(MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate("__OPENWEATHERMAP_API_KEY__"));
    Assert.Null(MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate("YOUR_OPENWEATHERMAP_API_KEY"));
    Assert.Null(MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate("dummy_key"));

    Assert.Equal(
      "https://tile.openweathermap.org/map/precipitation_new/{z}/{x}/{y}.png?appid=abc123",
      MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate(" abc123 "));
    Assert.Equal(
      "https://tile.openweathermap.org/map/clouds_new/{z}/{x}/{y}.png?appid=key%2B1",
      MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate("key+1", "clouds_new"));
    Assert.Equal(
      "https://tile.openweathermap.org/map/precipitation_new/{z}/{x}/{y}.png?appid=abc123",
      MapWeatherCoordinator.BuildOpenWeatherTileUrlTemplate("abc123", "../bad/layer"));

    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService();

    using var unconfigured = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await unconfigured.SavePreferencesAsync(new MapWeatherViewPreferences { ShowRainRadar = true });
    Assert.False(unconfigured.HasRainRadarTileSource);
    Assert.False(unconfigured.IsRainRadarActiveOnMap);
    Assert.True(unconfigured.IsRainRadarMissingApiKey);
    Assert.Null(unconfigured.GetActiveRainRadarTileUrlTemplate());

    var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["OpenWeatherMap:ApiKey"] = "owm-live-key",
        ["OpenWeatherMap:Layer"] = "precipitation_new"
      })
      .Build();

    using var configured = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance, config);
    await configured.LoadPreferencesAsync();
    Assert.True(configured.HasRainRadarTileSource);
    Assert.True(configured.IsRainRadarActiveOnMap);
    Assert.False(configured.IsRainRadarMissingApiKey);
    Assert.Equal(
      "https://tile.openweathermap.org/map/precipitation_new/{z}/{x}/{y}.png?appid=owm-live-key",
      configured.GetActiveRainRadarTileUrlTemplate());

    await configured.SavePreferencesAsync(new MapWeatherViewPreferences { ShowRainRadar = false });
    Assert.Null(configured.GetActiveRainRadarTileUrlTemplate());
  }

  [Fact]
  public void SnapCoordinate_RoundsToPointZeroFiveGrid()
  {
    Assert.Equal(3.15, MapWeatherCoordinator.SnapCoordinate(3.139), 4);
    Assert.Equal(101.70, MapWeatherCoordinator.SnapCoordinate(101.6869), 4);
  }

  [Fact]
  public async Task RefreshCenterWeatherAsync_PopulatesSnapshot_AndFallsBackToCachedOnFailure()
  {
    var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(8));
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService
    {
      NextHoursResult = new WeatherProviderResult
      {
        Provider = "Open-Meteo",
        Status = "LIVE",
        Tone = WeatherBadgeTone.Live,
        RetrievedAt = now.ToUniversalTime(),
        Periods =
        [
          new WeatherTimeSlice { Time = now, TemperatureC = 31, ProbabilityOfRain = 0.2, Summary = "Partly cloudy", Icon = "bi-cloud-sun-fill" },
          new WeatherTimeSlice { Time = now.AddHours(1), TemperatureC = 32, ProbabilityOfRain = 0.4, Summary = "Slight rain", Icon = "bi-cloud-drizzle-fill" },
          new WeatherTimeSlice { Time = now.AddHours(2), TemperatureC = 29, ProbabilityOfRain = 0.8, Summary = "Thunderstorm", Icon = "bi-cloud-lightning-rain-fill" },
          new WeatherTimeSlice { Time = now.AddHours(3), TemperatureC = 28, ProbabilityOfRain = 0.5, Summary = "Moderate rain", Icon = "bi-cloud-rain-fill" }
        ]
      },
      PlanResult = new WeatherPlanResult
      {
        Query = new WeatherQuery { Latitude = 3.15, Longitude = 101.70, PlaceName = "Kuala Lumpur" },
        Realtime =
        [
          new WeatherProviderResult
          {
            Provider = "MetMalaysia",
            Status = "LIVE",
            Tone = WeatherBadgeTone.Live,
            RetrievedAt = now.ToUniversalTime(),
            Periods = [new WeatherTimeSlice { Time = now, Summary = "Ribut petir di beberapa tempat" }]
          }
        ],
        Outlooks = []
      }
    };

    using var coordinator = new MapWeatherCoordinator(
      planner,
      storage,
      NullLogger<MapWeatherCoordinator>.Instance,
      () => now.AddMinutes(12).ToUniversalTime());

    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowCenterChip = true });
    var live = await coordinator.RefreshCenterWeatherAsync(3.139, 101.6869);

    Assert.NotNull(live);
    Assert.False(live!.IsStaleFallback);
    Assert.Equal("Kuala Lumpur", live.LocationLabel);
    Assert.Equal(31, live.CurrentSlice?.TemperatureC);
    Assert.Equal(3, live.NextHours.Count);
    Assert.NotNull(live.MetMalaysia);
    Assert.False(coordinator.IsCenterUnavailable);

    // Simulate upstream failure: cached snapshot must remain visible with stale flag.
    planner.NextHoursResult = new WeatherProviderResult { Provider = "Open-Meteo", Status = "Unavailable", Tone = WeatherBadgeTone.Error };
    planner.PlanResult = new WeatherPlanResult { Query = new WeatherQuery(), Realtime = [], Outlooks = [] };

    var stale = await coordinator.RefreshCenterWeatherAsync(3.139, 101.6869);
    Assert.NotNull(stale);
    Assert.True(stale!.IsStaleFallback);
    Assert.Equal(31, stale.CurrentSlice?.TemperatureC);
    Assert.False(coordinator.IsCenterUnavailable);
  }

  [Fact]
  public async Task RefreshCenterWeatherAsync_SetsUnavailable_WhenNoCachedDataExists()
  {
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService
    {
      NextHoursResult = new WeatherProviderResult { Provider = "Open-Meteo", Status = "Unavailable", Tone = WeatherBadgeTone.Error },
      PlanResult = new WeatherPlanResult { Query = new WeatherQuery(), Realtime = [], Outlooks = [] }
    };

    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowCenterChip = true });

    var snapshot = await coordinator.RefreshCenterWeatherAsync(3.139, 101.6869);
    Assert.Null(snapshot);
    Assert.True(coordinator.IsCenterUnavailable);
    Assert.True(coordinator.IsAnyActiveViewUnavailable);
  }

  [Fact]
  public async Task RefreshRouteWeatherAsync_SelectsClosestHourlySlices_ForOriginAndDestination()
  {
    var today = MalaysiaTime.Today;
    var depart = MalaysiaTime.At(today.AddHours(14));
    var arrive = MalaysiaTime.At(today.AddHours(16));
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService
    {
      HourlyResult = new WeatherProviderResult
      {
        Provider = "Open-Meteo",
        Status = "FORECAST",
        Tone = WeatherBadgeTone.Live,
        RetrievedAt = DateTimeOffset.UtcNow,
        Periods =
        [
          new WeatherTimeSlice { Time = depart, TemperatureC = 32, ProbabilityOfRain = 0.15, Summary = "Mainly clear", Icon = "bi-sun-fill" },
          new WeatherTimeSlice { Time = arrive, TemperatureC = 28, ProbabilityOfRain = 0.85, Summary = "Thunderstorm", Icon = "bi-cloud-lightning-rain-fill" }
        ]
      }
    };

    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowRouteWeather = true });

    var summary = await coordinator.RefreshRouteWeatherAsync(3.134, 101.686, depart, 3.158, 101.712, arrive);

    Assert.NotNull(summary);
    Assert.Equal(32, summary!.Origin?.Slice.TemperatureC);
    Assert.Equal(28, summary.Destination?.Slice.TemperatureC);

    var startJs = MapWeatherCoordinator.ToJsBadge(summary.Origin, "Depart");
    var endJs = MapWeatherCoordinator.ToJsBadge(summary.Destination, "Arrive");
    Assert.Equal("☀️", startJs?.IconText);
    Assert.Equal("32°", startJs?.TempText);
    Assert.Equal("15%", startJs?.RainText);
    Assert.Equal("⛈️", endJs?.IconText);
    Assert.Equal("85%", endJs?.RainText);
  }

  [Fact]
  public async Task RefreshCenterWeatherAsync_DoesNotReusePreviousCity_WhenOfflineAtNewLocation()
  {
    var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(8));
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService
    {
      NextHoursResult = new WeatherProviderResult
      {
        Provider = "Open-Meteo",
        Status = "LIVE",
        Tone = WeatherBadgeTone.Live,
        RetrievedAt = now.ToUniversalTime(),
        Periods = [new WeatherTimeSlice { Time = now, TemperatureC = 31, Summary = "Clear sky", Icon = "bi-sun-fill" }]
      },
      PlanResult = new WeatherPlanResult
      {
        Query = new WeatherQuery { Latitude = 3.15, Longitude = 101.70, PlaceName = "Kuala Lumpur" },
        Realtime = [],
        Outlooks = []
      }
    };

    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowCenterChip = true });

    var kl = await coordinator.RefreshCenterWeatherAsync(3.139, 101.6869);
    Assert.NotNull(kl);

    // Go offline and pan to Penang (uncached coordinate): must hide chip and mark unavailable, not show KL.
    planner.NextHoursResult = new WeatherProviderResult { Provider = "Open-Meteo", Status = "Unavailable", Tone = WeatherBadgeTone.Error };
    planner.PlanResult = new WeatherPlanResult { Query = new WeatherQuery(), Realtime = [], Outlooks = [] };

    var penang = await coordinator.RefreshCenterWeatherAsync(5.4141, 100.3288);
    Assert.Null(penang);
    Assert.Null(coordinator.CenterSnapshot);
    Assert.True(coordinator.IsCenterUnavailable);
  }

  [Fact]
  public void ResolveTransitWeatherWindow_UsesArriveTargetOnWalkOnlyRoute()
  {
    var now = new DateTimeOffset(2026, 12, 14, 21, 0, 0, TimeSpan.FromHours(8));
    var targetArrivalLocal = new DateTime(2026, 12, 15, 9, 0, 0);
    var walkOnlyRoute = new GoogleRoute
    {
      DurationSeconds = 900,
      DepartureTimeIso = "",
      ArrivalTimeIso = ""
    };

    var (departTime, arriveTime) = Map.ResolveTransitWeatherWindow(walkOnlyRoute, "arrive", targetArrivalLocal, now);

    Assert.Equal(MalaysiaTime.At(targetArrivalLocal), arriveTime);
    Assert.Equal(MalaysiaTime.At(targetArrivalLocal).AddMinutes(-15), departTime);
  }

  [Fact]
  public async Task RefreshRouteWeatherAsync_ReturnsNullWithoutMarkingUnavailable_WhenBeyondForecastHorizon()
  {
    var beyondHorizon = MalaysiaTime.At(MalaysiaTime.Today.AddDays(WeatherForecastLimits.OpenMeteoForecastDays + 5));
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService();
    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowRouteWeather = true });

    var summary = await coordinator.RefreshRouteWeatherAsync(3.134, 101.686, beyondHorizon, 3.158, 101.712, beyondHorizon.AddHours(1));

    Assert.Null(summary);
    Assert.False(coordinator.IsRouteWeatherUnavailable);
    Assert.False(coordinator.IsAnyActiveViewUnavailable);
  }

  [Fact]
  public async Task RefreshRouteWeatherAsync_FallsBackToDailyOutlook_WhenFutureHourlyUnavailable()
  {
    var futureDay = MalaysiaTime.Today.AddDays(3);
    var depart = MalaysiaTime.At(futureDay.AddHours(10));
    var arrive = MalaysiaTime.At(futureDay.AddHours(11));
    var storage = new InMemoryBrowserStorage();
    var planner = new StubWeatherPlannerService
    {
      HourlyResult = new WeatherProviderResult { Provider = "Open-Meteo", Tone = WeatherBadgeTone.Error },
      PlanResult = new WeatherPlanResult
      {
        Query = new WeatherQuery { Latitude = 3.15, Longitude = 101.70 },
        Realtime = [],
        Outlooks =
        [
          new WeatherProviderResult
          {
            Provider = "Open-Meteo",
            Status = "FORECAST",
            Tone = WeatherBadgeTone.Live,
            RetrievedAt = DateTimeOffset.UtcNow,
            Periods = [new WeatherTimeSlice { Time = depart, TemperatureC = 33, ProbabilityOfRain = 0.4, Icon = "bi-cloud-sun-fill" }]
          }
        ]
      }
    };

    using var coordinator = new MapWeatherCoordinator(planner, storage, NullLogger<MapWeatherCoordinator>.Instance);
    await coordinator.SavePreferencesAsync(new MapWeatherViewPreferences { ShowRouteWeather = true });

    var summary = await coordinator.RefreshRouteWeatherAsync(3.134, 101.686, depart, 3.158, 101.712, arrive);

    Assert.NotNull(summary);
    Assert.Equal(33, summary!.Origin?.Slice.TemperatureC);
    Assert.Equal(33, summary.Destination?.Slice.TemperatureC);
  }

  [Fact]
  public async Task ResolveRainRadarTileUrlTemplateAsync_RotatesOn401AndFallsBackToAppsettingsDefault()
  {
    var userSettings = new Mock<IUserSettingsService>();
    var stored = new UserSettings();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(() => stored);
    userSettings.Setup(s => s.UpdateApiKeysAsync(It.IsAny<ApiKeyRotationSettings>()))
      .Callback<ApiKeyRotationSettings>(keys => stored = stored with { ApiKeys = ApiKeyRotationSettings.DeepCopy(keys) })
      .Returns(Task.CompletedTask);

    var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["OpenWeatherMap:ApiKey"] = "default-owm-key",
        ["OpenWeatherMap:Layer"] = "precipitation_new"
      })
      .Build();

    using var rotation = new ApiKeyRotationService(config, userSettings.Object);
    await rotation.AddKeyAsync(ApiKeyProvider.OpenWeatherMap, "User OWM", "bad-user-owm");

    var probedUrls = new List<string>();
    using var probeClient = new HttpClient(new ProbeHandler(req =>
    {
      var url = req.RequestUri!.AbsoluteUri;
      probedUrls.Add(url);
      return url.Contains("bad-user-owm")
        ? new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
        : new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }));

    using var coordinator = new MapWeatherCoordinator(
      new StubWeatherPlannerService(),
      new InMemoryBrowserStorage(),
      NullLogger<MapWeatherCoordinator>.Instance,
      () => DateTimeOffset.UtcNow,
      config,
      rotation,
      probeClient);

    var resolved = await coordinator.ResolveRainRadarTileUrlTemplateAsync();

    Assert.Equal(2, probedUrls.Count);
    Assert.Contains("appid=default-owm-key", resolved);
    Assert.Equal("default-owm-key", await rotation.GetActiveKeyAsync(ApiKeyProvider.OpenWeatherMap));

    // When probeTile is false (radar disabled), ResolveRainRadarTileUrlTemplateAsync makes zero HTTP requests.
    var countBefore = probedUrls.Count;
    var nonProbed = await coordinator.ResolveRainRadarTileUrlTemplateAsync(probeTile: false);
    Assert.Equal(countBefore, probedUrls.Count);
    Assert.Contains("appid=default-owm-key", nonProbed);
  }

  private sealed class ProbeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
      Task.FromResult(responder(request));
  }

  private sealed class InMemoryBrowserStorage : IBrowserStorageService
  {
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public ValueTask<string?> GetStringAsync(string key, CancellationToken cancellationToken = default) =>
      ValueTask.FromResult(_values.TryGetValue(key, out var val) ? val : null);

    public ValueTask SetStringAsync(string key, string value, CancellationToken cancellationToken = default)
    {
      _values[key] = value;
      return ValueTask.CompletedTask;
    }

    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
      _values.Remove(key);
      return ValueTask.CompletedTask;
    }
  }

  private sealed class StubWeatherPlannerService : IWeatherPlannerService
  {
    public WeatherPlanResult PlanResult { get; set; } = new() { Query = new WeatherQuery(), Realtime = [], Outlooks = [] };
    public WeatherProviderResult NextHoursResult { get; set; } = new() { Provider = "Open-Meteo", Tone = WeatherBadgeTone.Error };
    public WeatherProviderResult HourlyResult { get; set; } = new() { Provider = "Open-Meteo", Tone = WeatherBadgeTone.Error };

    public Task<WeatherPlanResult> GetPlanAsync(WeatherQuery query, bool forceRefresh = false, CancellationToken cancellationToken = default) =>
      Task.FromResult(PlanResult);

    public Task<WeatherProviderResult> RefreshProviderAsync(string providerName, WeatherQuery query, bool isOutlook, CancellationToken cancellationToken = default) =>
      Task.FromResult(NextHoursResult);

    public Task<WeatherProviderResult> GetHourlyForecastAsync(WeatherQuery query, DateTime targetDate, bool forceRefresh = false, CancellationToken cancellationToken = default) =>
      Task.FromResult(HourlyResult);

    public Task<WeatherProviderResult> GetNextHoursForecastAsync(WeatherQuery query, int hours = 4, bool forceRefresh = false, CancellationToken cancellationToken = default) =>
      Task.FromResult(NextHoursResult);

    public Task ResolveNearestLocationAsync(WeatherQuery query, bool updatePlaceName = false, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;
  }
}
