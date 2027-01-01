using Bunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MyTransportAppWASM.Tests;

public class MapWeatherHudTests : BunitContext
{
  [Fact]
  public void MapWeatherHud_TogglesMenu_AndEmitsPreferenceChanges()
  {
    MapWeatherViewPreferences? received = null;

    var cut = Render<MapWeatherHud>(parameters => parameters
      .Add(p => p.Preferences, new MapWeatherViewPreferences())
      .Add(p => p.IsUnavailable, true)
      .Add(p => p.OnPreferencesChanged, prefs => received = prefs));

    cut.Find(".map-weather-btn").Click();

    Assert.Contains("Weather unavailable", cut.Markup);

    var checkboxes = cut.FindAll("input[type='checkbox']");
    Assert.Equal(3, checkboxes.Count);
    checkboxes[0].Change(true);

    Assert.NotNull(received);
    Assert.True(received!.ShowCenterChip);
    Assert.False(received.ShowRouteWeather);
    Assert.False(received.ShowRainRadar);

    checkboxes[2].Change(true);
    Assert.True(received.ShowRainRadar);
  }

  [Fact]
  public void MapWeatherHud_DisplaysRadarKeyMissingNotice_WhenRadarEnabledWithoutApiKey()
  {
    var cut = Render<MapWeatherHud>(parameters => parameters
      .Add(p => p.Preferences, new MapWeatherViewPreferences { ShowRainRadar = true })
      .Add(p => p.IsRadarKeyMissing, true));

    cut.Find(".map-weather-btn").Click();

    Assert.Equal("1", cut.Find(".map-weather-btn__count").TextContent.Trim());
    Assert.Contains("Rain radar overlay", cut.Markup);
    Assert.Contains("Set OpenWeatherMap API key to show rain radar", cut.Markup);
  }

  [Fact]
  public void Map_TogglesRainRadarViaHudMenu_SyncsOverlayAndRendersLegend()
  {
    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);
    using var session = new TransitMapSession(
      tracking.Object,
      Mock.Of<ITransportStaticDataService>(),
      Mock.Of<ILocationService>(),
      Microsoft.Extensions.Options.Options.Create(new TransitOptions()),
      Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["OpenWeatherMap:ApiKey"] = "owm-test-key",
        ["OpenWeatherMap:Layer"] = "precipitation_new"
      })
      .Build();

    var overlayCalls = new List<string?>();
    var mapModule = new Mock<Microsoft.JSInterop.IJSObjectReference>();
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("setViewportWeatherReporting", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("setRouteEndpointWeather", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("setWeatherTileOverlay", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) => overlayCalls.Add(args is { Length: > 0 } ? args[0] as string : null))
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());

    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(new UserSettings());

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(session);
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(config);
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(userSettings.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(new MapWeatherCoordinator(
      Mock.Of<IWeatherPlannerService>(),
      Mock.Of<IBrowserStorageService>(),
      Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance,
      config));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();
    var theme = new ThemeService(JSInterop.JSRuntime, userSettings.Object);

    var cut = Render<Map>(parameters => parameters
      .AddCascadingValue(lang)
      .AddCascadingValue(theme));

    cut.Instance.MapAdapter.Attach(mapModule.Object);

    Assert.Empty(cut.FindAll(".map-radar-legend"));

    cut.Find(".map-weather-btn").Click();
    cut.FindAll("input[type='checkbox']")[2].Change(true);

    Assert.Single(cut.FindAll(".map-radar-legend"));
    Assert.Equal(
      ["https://tile.openweathermap.org/map/precipitation_new/{z}/{x}/{y}.png?appid=owm-test-key"],
      overlayCalls);

    cut.FindAll("input[type='checkbox']")[2].Change(false);

    Assert.Empty(cut.FindAll(".map-radar-legend"));
    Assert.Equal(2, overlayCalls.Count);
    Assert.Null(overlayCalls[1]);
  }

  [Fact]
  public void MapWeatherHud_ExpandsCenterChip_WithAllProvidersAndWeatherLink()
  {
    var now = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.FromHours(8));
    var snapshot = new MapPointWeatherSnapshot(
      SnappedLat: 1.35,
      SnappedLng: 103.85,
      LocationLabel: "Bishan",
      CurrentSlice: new WeatherTimeSlice { Time = now, TemperatureC = 30, ProbabilityOfRain = 0.6, Summary = "Light rain", Icon = "bi-cloud-drizzle-fill" },
      NextHours: [new WeatherTimeSlice { Time = now.AddHours(1), TemperatureC = 29, Summary = "Rain", Icon = "bi-cloud-rain-fill" }],
      MetMalaysia: new WeatherProviderResult
      {
        Provider = "MetMalaysia",
        Status = "LIVE",
        Tone = WeatherBadgeTone.Live,
        Periods = [new WeatherTimeSlice { Time = now, Summary = "Hujan di beberapa tempat" }]
      },
      SingaporeNea: new WeatherProviderResult
      {
        Provider = "Singapore NEA",
        Status = "LIVE",
        Tone = WeatherBadgeTone.Live,
        Periods = [new WeatherTimeSlice { Label = "Bishan", Time = now, Summary = "Showers" }]
      },
      RetrievedAt: now.ToUniversalTime(),
      IsStaleFallback: false);

    var cut = Render<MapWeatherHud>(parameters => parameters
      .Add(p => p.Preferences, new MapWeatherViewPreferences { ShowCenterChip = true, ShowRouteWeather = true })
      .Add(p => p.CenterSnapshot, snapshot));

    Assert.Equal("2", cut.Find(".map-weather-btn__count").TextContent.Trim());
    Assert.Contains("30°", cut.Markup);
    Assert.Contains("60%", cut.Markup);

    cut.Find(".map-weather-chip__toggle").Click();

    Assert.Contains("MetMalaysia", cut.Markup);
    Assert.Contains("Hujan di beberapa tempat", cut.Markup);
    Assert.Contains("NEA (Bishan)", cut.Markup);
    Assert.Contains("href=\"weather?lat=1.3500&amp;lon=103.8500\"", cut.Markup);
  }

  [Fact]
  public void LiveRouteOptionsList_RendersWeatherSummaryOnlyOnActiveCard()
  {
    var now = DateTimeOffset.UtcNow;
    var route0 = new EnrichedRoute { OriginalRoute = new GoogleRoute { RouteId = 0, DurationSeconds = 1200 } };
    var route1 = new EnrichedRoute { OriginalRoute = new GoogleRoute { RouteId = 1, DurationSeconds = 1500 } };
    var routeWeather = new RouteWeatherSummary(
      Origin: new RouteEndpointWeatherBadge(now, new WeatherTimeSlice { TemperatureC = 31, ProbabilityOfRain = 0.2, Icon = "bi-sun-fill" }, now.AddMinutes(-15), IsStaleFallback: true),
      Destination: new RouteEndpointWeatherBadge(now.AddMinutes(20), new WeatherTimeSlice { TemperatureC = 27, ProbabilityOfRain = 0.7, Icon = "bi-cloud-rain-fill" }, now, IsStaleFallback: false));

    var cut = Render<LiveRouteOptionsList>(parameters => parameters
      .Add(p => p.RouteOptions, [route0, route1])
      .Add(p => p.ActiveRouteId, 0)
      .Add(p => p.ActiveRouteWeather, routeWeather));

    var weatherRows = cut.FindAll(".route-option__weather");
    var row = Assert.Single(weatherRows);
    Assert.Contains("31°C (20%)", row.TextContent);
    Assert.Contains("27°C (70%)", row.TextContent);
    Assert.Contains("15m ago", row.QuerySelector(".map-weather-age")?.TextContent);
  }

  [Fact]
  public void WeatherPage_DeepLinkQueryParams_LoadsTargetLocationAndResetsWhenCleared()
  {
    var planner = new Mock<IWeatherPlannerService>();
    var queriedCoords = new List<(double Lat, double Lon, DateTime? Depart)>();
    planner
      .Setup(p => p.ResolveNearestLocationAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Callback<WeatherQuery, bool, CancellationToken>((q, _, _) =>
      {
        q.PlaceName = "Penang";
        q.LocationId = "Ds001";
      })
      .Returns(Task.CompletedTask);
    planner
      .Setup(p => p.GetPlanAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((WeatherQuery q, bool _, CancellationToken _) =>
      {
        queriedCoords.Add((q.Latitude, q.Longitude, q.Departure.HasValue ? MalaysiaTime.Convert(q.Departure.Value).Date : null));
        return new WeatherPlanResult { Query = q with { }, Realtime = [], Outlooks = [] };
      });

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(planner.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(Mock.Of<IUserSettingsService>(s => s.GetSettingsAsync() == Task.FromResult(new UserSettings())));
    Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));
    var lang = new LanguageService(new HttpClient());

    var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
    var departDate = MalaysiaTime.Today.AddDays(2);
    var departStr = departDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    nav.NavigateTo($"/weather?lat=5.4141&lon=100.3288&depart={departStr}");
    var cut = Render<Weather>(parameters => parameters.AddCascadingValue(lang));

    Assert.Single(queriedCoords);
    Assert.Equal(5.4141, queriedCoords[0].Lat, 4);
    Assert.Equal(100.3288, queriedCoords[0].Lon, 4);
    Assert.Equal(departDate, queriedCoords[0].Depart);

    // Clearing query params resets _appliedQueryKey so revisiting the same deep link loads again.
    nav.NavigateTo("/weather");
    cut.Render();

    nav.NavigateTo($"/weather?lat=5.4141&lon=100.3288&depart={departStr}");
    cut.Render();

    Assert.Equal(2, queriedCoords.Count);
  }
}
