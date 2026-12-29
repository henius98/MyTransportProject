using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using MyTransportAppWASM.Features;
using MapPage = MyTransportAppWASM.Features.Transit.Map;

namespace MyTransportAppWASM.Tests;

public class MapComponentRenderingTests
{
  [Fact]
  public async Task LiveRouteOptionsList_RendersRouteDetailsAndBadges()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var routes = new List<EnrichedRoute>
        {
            new()
            {
                OriginalRoute = new GoogleRoute
                {
                    RouteId = 0,
                    DurationSeconds = 1200,
                    EncodedPolyline = "abc"
                },
                HasLiveBus = true,
                LiveTotalDurationSeconds = 900,
                NearestBuses =
                [
                    new LiveBusInfo
                    {
                        RouteId = "T801",
                        DistanceToStopMeters = 350
                    }
                ]
            },
            new()
            {
                OriginalRoute = new GoogleRoute
                {
                    RouteId = 1,
                    DurationSeconds = 1800,
                    EncodedPolyline = "def"
                },
                HasLiveBus = false
            }
        };

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<LiveRouteOptionsList>(
              ParameterView.FromDictionary(new Dictionary<string, object?>
              {
                [nameof(LiveRouteOptionsList.RouteOptions)] = routes,
                [nameof(LiveRouteOptionsList.ActiveRouteId)] = 0
              }));
      return component.ToHtmlString();
    });

    Assert.Contains("Option 1", html);
    Assert.Contains("Option 2", html);
    Assert.Contains("Live", html);
    Assert.Contains("Scheduled", html);
    Assert.Contains("Live ETA: 15 mins", html);
    Assert.Contains("Base ETA: 20 mins", html);
    Assert.Contains("Bus <strong>T801</strong> is 350m away", html);
    Assert.Contains("border-primary", html);
  }

  [Fact]
  public async Task LiveRouteOptionsList_RendersGoogleStyleScheduleSegmentsAndSanitizesColors()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var routes = new List<EnrichedRoute>
        {
            new()
            {
                OriginalRoute = new GoogleRoute
                {
                    RouteId = 0,
                    DurationSeconds = 1860,
                    LocalizedDuration = "31 min",
                    DepartureTimeText = "9:47 AM",
                    ArrivalTimeText = "10:18 AM",
                    HeadwayMinutes = 10,
                    Segments =
                    [
                        new RouteSegment
                        {
                            TravelMode = "WALKING",
                            DurationSeconds = 360,
                            Instructions = "Walk to Aeon Maluri 1"
                        },
                        new RouteSegment
                        {
                            TravelMode = "TRANSIT",
                            VehicleType = "BUS",
                            LineShortName = "400",
                            LineName = "Damai Perdana",
                            LineColor = "#1565c0",
                            LineTextColor = "javascript:alert(1)",
                            Headsign = "Hab Lebuh Pudu",
                            DepartureStopName = "Aeon Maluri 1 (Opp)",
                            ArrivalStopName = "Bukit Bintang",
                            DepartureTimeText = "9:53 AM",
                            ArrivalTimeText = "10:12 AM",
                            DurationSeconds = 1140,
                            StopCount = 6
                        }
                    ]
                },
                HasLiveBus = false
            }
        };

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<LiveRouteOptionsList>(
              ParameterView.FromDictionary(new Dictionary<string, object?>
              {
                [nameof(LiveRouteOptionsList.RouteOptions)] = routes,
                [nameof(LiveRouteOptionsList.ActiveRouteId)] = 0
              }));
      return component.ToHtmlString();
    });

    Assert.Contains("9:47 AM—10:18 AM", html);
    Assert.Contains("31 min", html);
    Assert.Contains("400", html);
    Assert.Contains("#1565c0", html);
    Assert.DoesNotContain("javascript:alert(1)", html);
    Assert.Contains("9:53 AM from Aeon Maluri 1 (Opp)", html);
    Assert.Contains("every 10 min", html);
    Assert.Contains("Details", html);
  }

  [Fact]
  public async Task LiveRouteOptionsList_RendersNothingWhenEmpty()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<LiveRouteOptionsList>(
              ParameterView.FromDictionary(new Dictionary<string, object?>
              {
                [nameof(LiveRouteOptionsList.RouteOptions)] = (IReadOnlyList<EnrichedRoute>)Array.Empty<EnrichedRoute>(),
                [nameof(LiveRouteOptionsList.ActiveRouteId)] = -1
              }));
      return component.ToHtmlString();
    });

    Assert.Empty(html.Trim());
  }

  [Fact]
  public async Task StaticRoutePanel_RendersProvidersAndDepartures()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var providers = new List<TransportProvider>
        {
            new()
            {
                Name = "Rapid Bus KL",
                StaticData = new TransportStaticData("https://example.com", "routes.json", "map.geojson")
            },
            new()
            {
                Name = "KTMB",
                StaticData = null
            }
        };

    var routes = new List<StaticRoute>
        {
            new("route-1", "R1", "Route One")
        };

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<StaticRoutePanel>(
              ParameterView.FromDictionary(new Dictionary<string, object?>
              {
                [nameof(StaticRoutePanel.TransportProviders)] = providers,
                [nameof(StaticRoutePanel.SelectedProviderIndex)] = 0,
                [nameof(StaticRoutePanel.HasSelectedStaticData)] = true,
                [nameof(StaticRoutePanel.SelectedRouteId)] = "route-1",
                [nameof(StaticRoutePanel.SelectedDate)] = "2026-11-28",
                [nameof(StaticRoutePanel.Routes)] = routes,
                [nameof(StaticRoutePanel.Status)] = "Select a stop on the map for details."
              }));
      return component.ToHtmlString();
    });

    Assert.Contains("Rapid Bus KL", html);
    Assert.DoesNotContain("value=\"1\">KTMB", html);
    Assert.Contains("All routes", html);
    Assert.Contains("R1 (Route One)", html);
    Assert.Contains("class=\"static-routes-controls\"", html);
    Assert.Contains("id=\"static-date-input\"", html);
    Assert.Contains("type=\"date\"", html);
    Assert.Contains("value=\"2026-11-28\"", html);
    Assert.True(html.IndexOf("id=\"static-date-input\"", StringComparison.Ordinal) < html.IndexOf("id=\"static-provider-select\"", StringComparison.Ordinal));
    Assert.Contains("Select a stop on the map for details.", html);
    Assert.DoesNotContain("tracker-status--error", html);
  }

  [Fact]
  public async Task StaticRoutePanel_RendersAlertStyle_WhenIsErrorStatusIsTrue()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var providers = new List<TransportProvider>
        {
            new()
            {
                Name = "Rapid Bus KL",
                StaticData = new TransportStaticData("https://example.com", "routes.json", "map.geojson")
            }
        };

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<StaticRoutePanel>(
              ParameterView.FromDictionary(new Dictionary<string, object?>
              {
                [nameof(StaticRoutePanel.TransportProviders)] = providers,
                [nameof(StaticRoutePanel.SelectedProviderIndex)] = 0,
                [nameof(StaticRoutePanel.HasSelectedStaticData)] = true,
                [nameof(StaticRoutePanel.SelectedRouteId)] = "route-1",
                [nameof(StaticRoutePanel.Routes)] = new List<StaticRoute> { new("AG", "AGL", "Ampang Line"), new("B2", null, "Downtown"), new("route-1", "Route One") },
                [nameof(StaticRoutePanel.Status)] = "Static route map unavailable.",
                [nameof(StaticRoutePanel.IsErrorStatus)] = true
              }));
      return component.ToHtmlString();
    });

    Assert.Contains("AGL (Ampang Line)", html);
    Assert.Contains("B2 (Downtown)", html);
    Assert.Contains(">Route One</option>", html);
    Assert.Contains("tracker-status--error", html);
    Assert.Contains("role=\"alert\"", html);
    Assert.Contains("bi-exclamation-triangle-fill", html);
    Assert.Contains("Static route map unavailable.", html);
  }

  [Fact]
  public async Task Map_CollapsesSearchPanelAndFiltersVehicles_WhenSuggestedRouteSelected()
  {
    var allVehicles = new List<BusLocation>
        {
            new() { VehicleId = "bus-200", RouteId = "200", TransportType = "Bus" },
            new() { VehicleId = "bus-400", RouteId = "400", TransportType = "Bus" },
            new() { VehicleId = "ktmb-pk", RouteId = "Port Klang", TransportType = "KTMB" },
            new() { VehicleId = "erl-37", RouteId = "KLIA Ekspres 37", TransportType = "Rail" }
        };
    var route = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 3,
        DurationSeconds = 20400,
        Segments =
            [
                new RouteSegment { TravelMode = "TRANSIT", VehicleType = "BUS", LineShortName = "200" },
                    new RouteSegment { TravelMode = "TRANSIT", VehicleType = "HEAVY_RAIL", LineShortName = "Port Klang Line" },
                    new RouteSegment { TravelMode = "TRANSIT", VehicleType = "HEAVY_RAIL", LineShortName = "KLIA Ekspres 37" }
            ]
      }
    };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(allVehicles);
    tracking.Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync([route]);

    var staticData = new Mock<ITransportStaticDataService>();
    var location = new Mock<ILocationService>();
    var session = new TransitMapSession(
        tracking.Object,
        staticData.Object,
        location.Object,
        Options.Create(new TransitOptions()),
        Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));
    await session.EnrichTransitRoutesAsync([route.OriginalRoute]);

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    mapModule
        .Setup(m => m.InvokeAsync<object>("syncMarkers", It.IsAny<object?[]?>()))
        .Callback<string, object?[]?>((_, args) =>
        {
          syncedVehicles = args?[0] as IReadOnlyList<BusLocation>;
        })
        .ReturnsAsync((object)null!);

    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
        .AddLogging()
        .AddSingleton(js.Object)
        .AddSingleton(session)
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
        .AddSingleton(location.Object)
        .AddSingleton(userSettings.Object)
        .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
        .AddSingleton<IComponentActivator>(activator)
        .AddCascadingValue(_ => new LanguageService(new HttpClient()))
        .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
        .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var root = await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);
      typeof(MapPage).GetField("origin", BindingFlags.Instance | BindingFlags.NonPublic)!
              .SetValue(mapComponent, "UIAM Gombak");
      typeof(MapPage).GetField("destination", BindingFlags.Instance | BindingFlags.NonPublic)!
              .SetValue(mapComponent, "KLIA Terminal 1");

      var initialHtml = root.ToHtmlString();
      Assert.DoesNotContain("planner-search-collapsed", initialHtml);
      Assert.DoesNotContain("planner-search-summary", initialHtml);

      var selectRoute = typeof(MapPage).GetMethod("SelectRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)selectRoute.Invoke(mapComponent, [route])!;

      var collapsedHtml = root.ToHtmlString();
      Assert.Contains("planner-search-collapsed", collapsedHtml);
      Assert.Contains("planner-search-summary", collapsedHtml);
      Assert.Contains("UIAM Gombak → KLIA Terminal 1", System.Net.WebUtility.HtmlDecode(collapsedHtml));
      Assert.Contains("Showing Route 4", collapsedHtml);
      Assert.NotNull(syncedVehicles);
      Assert.Equal(["bus-200", "ktmb-pk", "erl-37"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());

      var expandSearch = typeof(MapPage).GetMethod("ExpandSearchPanel", BindingFlags.Instance | BindingFlags.NonPublic)!;
      var stateHasChanged = typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
      expandSearch.Invoke(mapComponent, null);
      stateHasChanged.Invoke(mapComponent, null);
      var expandedHtml = root.ToHtmlString();
      Assert.DoesNotContain("planner-search-collapsed", expandedHtml);
      Assert.DoesNotContain("planner-search-summary", expandedHtml);

      // Re-collapse via SelectRoute, then clear via ClearRoute to restore all vehicles and expand search.
      await (Task)selectRoute.Invoke(mapComponent, [route])!;
      var clearRoute = typeof(MapPage).GetMethod("ClearRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)clearRoute.Invoke(mapComponent, null)!;

      var clearedHtml = root.ToHtmlString();
      Assert.DoesNotContain("planner-search-collapsed", clearedHtml);
      Assert.NotNull(syncedVehicles);
      Assert.Equal(4, syncedVehicles!.Count);
    });

    session.Dispose();
  }

  [Fact]
  public async Task Map_FiltersAndRestoresVehicles_WhenStaticRouteSelectedAndCleared()
  {
    var staticSource = new TransportStaticData("https://worker.example/rapid", "/routes", "/map");
    var providers = new[]
    {
            new TransportProvider("Rapid Bus KL", "https://feed.test/kl", 3.139, 101.6869, 30, "Bus", staticSource),
            new TransportProvider("KTMB National Rail", "https://feed.test/ktmb", 3.1344, 101.6865, 500, "KTMB")
        };
    var allVehicles = new List<BusLocation>
        {
            new() { VehicleId = "kl-401", ProviderName = "Rapid Bus KL", RouteId = "30000019", RouteShortName = "401", TransportType = "Bus" },
            new() { VehicleId = "kl-420", ProviderName = "Rapid Bus KL", RouteId = "U4200", RouteShortName = "420", TransportType = "Bus" },
            new() { VehicleId = "ktmb-1", ProviderName = "KTMB National Rail", RouteId = "Port Klang", TransportType = "KTMB" }
        };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(allVehicles);

    var staticData = new Mock<ITransportStaticDataService>();
    staticData.Setup(s => s.GetRoutesAsync(staticSource, It.IsAny<CancellationToken>()))
        .ReturnsAsync([new StaticRoute("30000019", "401"), new StaticRoute("U4200", "420")]);
    staticData.Setup(s => s.GetMapAsync(staticSource, It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync("""{"type":"FeatureCollection","features":[]}""");

    var location = new Mock<ILocationService>();
    var session = new TransitMapSession(
        tracking.Object,
        staticData.Object,
        location.Object,
        Options.Create(new TransitOptions { Providers = providers }),
        Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    mapModule
        .Setup(m => m.InvokeAsync<object>("syncMarkers", It.IsAny<object?[]?>()))
        .Callback<string, object?[]?>((_, args) =>
        {
          syncedVehicles = args?[0] as IReadOnlyList<BusLocation>;
        })
        .ReturnsAsync((object)null!);

    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
        .AddLogging()
        .AddSingleton(js.Object)
        .AddSingleton(session)
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
        .AddSingleton(location.Object)
        .AddSingleton(userSettings.Object)
        .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
        .AddSingleton<IComponentActivator>(activator)
        .AddCascadingValue(_ => new LanguageService(new HttpClient()))
        .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
        .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      var selectProvider = typeof(MapPage).GetMethod("SelectStaticProvider", BindingFlags.Instance | BindingFlags.NonPublic)!;
      var selectRoute = typeof(MapPage).GetMethod("SelectStaticRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      var selectDate = typeof(MapPage).GetMethod("SelectStaticDate", BindingFlags.Instance | BindingFlags.NonPublic)!;

      await (Task)selectProvider.Invoke(mapComponent, [new ChangeEventArgs { Value = "0" }])!;
      Assert.NotNull(syncedVehicles);
      Assert.Equal(3, syncedVehicles!.Count);

      // Picking a date before selecting a route updates the session date without calling GetMapAsync.
      await (Task)selectDate.Invoke(mapComponent, [new ChangeEventArgs { Value = "2026-12-03" }])!;
      Assert.Equal("2026-12-03", session.SelectedStaticDate);
      staticData.Verify(s => s.GetMapAsync(staticSource, It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);

      await (Task)selectRoute.Invoke(mapComponent, [new ChangeEventArgs { Value = "30000019" }])!;
      Assert.NotNull(syncedVehicles);
      Assert.Equal(["kl-401"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());
      staticData.Verify(s => s.GetMapAsync(staticSource, "30000019", "2026-12-03", It.IsAny<CancellationToken>()), Times.Once);

      // Changing the date while a route is active reloads the map with the new date parameter.
      await (Task)selectDate.Invoke(mapComponent, [new ChangeEventArgs { Value = "2026-12-04" }])!;
      staticData.Verify(s => s.GetMapAsync(staticSource, "30000019", "2026-12-04", It.IsAny<CancellationToken>()), Times.Once);

      await (Task)selectRoute.Invoke(mapComponent, [new ChangeEventArgs { Value = "" }])!;
      Assert.NotNull(syncedVehicles);
      Assert.Equal(3, syncedVehicles!.Count);
      staticData.Verify(s => s.GetMapAsync(staticSource, "", "2026-12-04", It.IsAny<CancellationToken>()), Times.Once);
    });

    session.Dispose();
  }

  [Fact]
  public async Task Map_ShowsAndClearsFullRoute_WhenVehicleSelectedThenDeselected()
  {
    var staticSource = new TransportStaticData("https://worker.example/rapid", "/routes", "/map");
    var providers = new[]
    {
            new TransportProvider("Rapid Bus KL", "https://feed.test/kl", 3.139, 101.6869, 30, "Bus", staticSource),
            new TransportProvider("KTMB National Rail", "https://feed.test/ktmb", 3.1344, 101.6865, 500, "KTMB")
        };
    var allVehicles = new List<BusLocation>
        {
            new() { VehicleId = "kl-401", ProviderName = "Rapid Bus KL", RouteId = "30000019", RouteShortName = "401", TransportType = "Bus" },
            new() { VehicleId = "kl-420", ProviderName = "Rapid Bus KL", RouteId = "U4200", RouteShortName = "420", TransportType = "Bus" },
            new() { VehicleId = "ktmb-1", ProviderName = "KTMB National Rail", RouteId = "Port Klang", TransportType = "KTMB" }
        };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(allVehicles);

    var staticData = new Mock<ITransportStaticDataService>();
    staticData.Setup(s => s.GetRoutesAsync(staticSource, It.IsAny<CancellationToken>()))
        .ReturnsAsync([new StaticRoute("30000019", "401"), new StaticRoute("U4200", "420")]);
    staticData.Setup(s => s.GetMapAsync(staticSource, "U4200", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync("""{"type":"FeatureCollection","features":[]}""");

    var location = new Mock<ILocationService>();
    var session = new TransitMapSession(
        tracking.Object,
        staticData.Object,
        location.Object,
        Options.Create(new TransitOptions { Providers = providers }),
        Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    var clearCalls = 0;
    var preserveClearCalls = 0;
    var showCalls = 0;
    mapModule
        .Setup(m => m.InvokeAsync<IJSVoidResult>("clearStaticRoute", It.IsAny<object?[]?>()))
        .Callback<string, object?[]?>((_, args) =>
        {
          clearCalls++;
          if (args is { Length: > 0 } && args[0] is true)
          {
            preserveClearCalls++;
          }
        })
        .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
        .Setup(m => m.InvokeAsync<IJSVoidResult>("showStaticRoute", It.IsAny<object?[]?>()))
        .Callback(() => showCalls++)
        .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
        .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
        .Callback<string, object?[]?>((_, args) =>
        {
          syncedVehicles = args?[0] as IReadOnlyList<BusLocation>;
        })
        .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
        .AddLogging()
        .AddSingleton(js.Object)
        .AddSingleton(session)
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
        .AddSingleton(location.Object)
        .AddSingleton(userSettings.Object)
        .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
        .AddSingleton<IComponentActivator>(activator)
        .AddCascadingValue(_ => new LanguageService(new HttpClient()))
        .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
        .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      await mapComponent.OnVehicleSelected("Rapid Bus KL", "U4200", "420");
      Assert.Equal(1, clearCalls);
      Assert.Equal(1, preserveClearCalls);
      Assert.Equal(1, showCalls);
      Assert.Equal(["kl-420"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());

      await mapComponent.OnVehicleDeselected("Rapid Bus KL");
      Assert.Equal(2, clearCalls);
      Assert.Equal(1, preserveClearCalls);
      Assert.Equal(1, showCalls);
      Assert.Equal(3, syncedVehicles!.Count);
    });

    session.Dispose();
  }

  [Fact]
  public async Task Map_RefreshBuses_ClearsAllRoutesAndFetchesLatestVehicles()
  {
    var staticSource = new TransportStaticData("https://worker.example/rapid", "/routes", "/map");
    var providers = new[]
    {
      new TransportProvider("Rapid Bus KL", "https://feed.test/kl", 3.139, 101.6869, 30, "Bus", staticSource)
    };
    var initialVehicles = new List<BusLocation>
    {
      new() { VehicleId = "kl-401", ProviderName = "Rapid Bus KL", RouteId = "30000019", RouteShortName = "401", TransportType = "Bus" },
      new() { VehicleId = "kl-420", ProviderName = "Rapid Bus KL", RouteId = "U4200", RouteShortName = "420", TransportType = "Bus" }
    };
    var refreshedVehicles = new List<BusLocation>
    {
      new() { VehicleId = "kl-401", ProviderName = "Rapid Bus KL", RouteId = "30000019", RouteShortName = "401", TransportType = "Bus" },
      new() { VehicleId = "kl-420", ProviderName = "Rapid Bus KL", RouteId = "U4200", RouteShortName = "420", TransportType = "Bus" },
      new() { VehicleId = "kl-770", ProviderName = "Rapid Bus KL", RouteId = "U7700", RouteShortName = "770", TransportType = "Bus" }
    };
    var plannedRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 0,
        DurationSeconds = 1200,
        Segments = [new RouteSegment { TravelMode = "TRANSIT", VehicleType = "BUS", LineShortName = "401" }]
      }
    };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(initialVehicles);
    tracking.Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync([plannedRoute]);
    tracking.Setup(t => t.RefreshVehiclesAsync(3.139, 101.6869, true, It.IsAny<CancellationToken>()))
      .ReturnsAsync(new TransitTrackingResult
      {
        Vehicles = refreshedVehicles,
        VehiclesChanged = true,
        StatusMessage = "Live"
      });

    var staticData = new Mock<ITransportStaticDataService>();
    staticData.Setup(s => s.GetRoutesAsync(staticSource, It.IsAny<CancellationToken>()))
      .ReturnsAsync([new StaticRoute("30000019", "401"), new StaticRoute("U4200", "420")]);
    staticData.Setup(s => s.GetMapAsync(staticSource, "U4200", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync("""{"type":"FeatureCollection","features":[]}""");

    var location = new Mock<ILocationService>();
    location.Setup(l => l.LastKnownLocation).Returns(new Location(3.139, 101.6869));

    var session = new TransitMapSession(
      tracking.Object,
      staticData.Object,
      location.Object,
      Options.Create(new TransitOptions { Providers = providers }),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));
    await session.EnrichTransitRoutesAsync([plannedRoute.OriginalRoute]);

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    var clearStaticCalls = 0;
    var clearRouteCalls = 0;

    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("clearStaticRoute", It.IsAny<object?[]?>()))
      .Callback(() => clearStaticCalls++)
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("clearRoute", It.IsAny<object?[]?>()))
      .Callback(() => clearRouteCalls++)
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) =>
      {
        syncedVehicles = args?[0] as IReadOnlyList<BusLocation>;
      })
      .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(location.Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var root = await renderer.RenderComponentAsync<MapPage>();
      Assert.Contains("RefreshBusesBtn", root.ToHtmlString());

      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      var selectRoute = typeof(MapPage).GetMethod("SelectRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)selectRoute.Invoke(mapComponent, [plannedRoute])!;
      await mapComponent.OnVehicleSelected("Rapid Bus KL", "U4200", "420");

      var clearStaticCallsBeforeRefresh = clearStaticCalls;
      var refreshBuses = typeof(MapPage).GetMethod("ResetRoutesAndRefreshBusesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)refreshBuses.Invoke(mapComponent, null)!;

      var htmlAfterRefresh = root.ToHtmlString();
      Assert.DoesNotContain("planner-search-collapsed", htmlAfterRefresh);
      Assert.Equal(clearStaticCallsBeforeRefresh + 1, clearStaticCalls);
      Assert.Equal(1, clearRouteCalls);
      Assert.Equal(-1, session.SelectedStaticProviderIndex);
      Assert.Equal(string.Empty, session.SelectedStaticRouteId);
      Assert.Empty(session.RouteOptions);
      Assert.Equal(-1, session.ActiveRouteId);
      Assert.False(session.HasActiveVehicleFilter);
      Assert.NotNull(syncedVehicles);
      Assert.Equal(["kl-401", "kl-420", "kl-770"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());
    });

    tracking.Verify(t => t.RefreshVehiclesAsync(3.139, 101.6869, true, It.IsAny<CancellationToken>()), Times.Once);
    session.Dispose();
  }

  [Fact]
  public async Task Map_RefreshBuses_PreservesAuthErrorStatus_WhenMapAuthFailed()
  {
    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);
    var location = new Mock<ILocationService>();
    location.Setup(l => l.LastKnownLocation).Returns(new Location(3.139, 101.6869));

    using var session = new TransitMapSession(
      tracking.Object,
      new Mock<ITransportStaticDataService>().Object,
      location.Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(location.Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      await mapComponent.OnMapAuthError("Google Maps auth failed");
      var refreshBuses = typeof(MapPage).GetMethod("ResetRoutesAndRefreshBusesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)refreshBuses.Invoke(mapComponent, null)!;
    });

    Assert.True(session.MapAuthFailed);
    Assert.True(session.IsErrorStatus);
    Assert.Equal("Google Maps auth failed", session.LocationStatus);
    mapModule.Verify(m => m.InvokeAsync<IJSVoidResult>("clearStaticRoute", It.IsAny<object?[]?>()), Times.Never);
    mapModule.Verify(m => m.InvokeAsync<IJSVoidResult>("clearRoute", It.IsAny<object?[]?>()), Times.Never);
    tracking.Verify(t => t.RefreshVehiclesAsync(It.IsAny<double>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task Map_RefreshBuses_ClearsSessionFilterAndRefreshesAllBuses_WhenClearStaticRouteThrows()
  {
    var vehicles = new List<BusLocation>
    {
      new() { VehicleId = "kl-401", ProviderName = "Rapid Bus KL", RouteId = "30000019", RouteShortName = "401", TransportType = "Bus" },
      new() { VehicleId = "kl-420", ProviderName = "Rapid Bus KL", RouteId = "U4200", RouteShortName = "420", TransportType = "Bus" }
    };
    var plannedRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 0,
        DurationSeconds = 1200,
        Segments = [new RouteSegment { TravelMode = "TRANSIT", VehicleType = "BUS", LineShortName = "401" }]
      }
    };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(vehicles);
    tracking.Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync([plannedRoute]);
    tracking.Setup(t => t.RefreshVehiclesAsync(3.139, 101.6869, true, It.IsAny<CancellationToken>()))
      .ReturnsAsync(new TransitTrackingResult { Vehicles = vehicles, VehiclesChanged = true, StatusMessage = "Live" });

    var location = new Mock<ILocationService>();
    location.Setup(l => l.LastKnownLocation).Returns(new Location(3.139, 101.6869));

    using var session = new TransitMapSession(
      tracking.Object,
      new Mock<ITransportStaticDataService>().Object,
      location.Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));
    await session.EnrichTransitRoutesAsync([plannedRoute.OriginalRoute]);

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    var clearRouteCalls = 0;

    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("clearStaticRoute", It.IsAny<object?[]?>()))
      .Throws(new JSException("overlay teardown failed"));
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("clearRoute", It.IsAny<object?[]?>()))
      .Callback(() => clearRouteCalls++)
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) => syncedVehicles = args?[0] as IReadOnlyList<BusLocation>)
      .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var activator = new MapActivator();
    var userSettings = CreateUserSettingsMock();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(location.Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      var selectRoute = typeof(MapPage).GetMethod("SelectRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)selectRoute.Invoke(mapComponent, [plannedRoute])!;
      Assert.True(session.HasActiveVehicleFilter);

      var refreshBuses = typeof(MapPage).GetMethod("ResetRoutesAndRefreshBusesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)refreshBuses.Invoke(mapComponent, null)!;
    });

    Assert.Equal(1, clearRouteCalls);
    Assert.False(session.HasActiveVehicleFilter);
    Assert.Empty(session.RouteOptions);
    Assert.NotNull(syncedVehicles);
    Assert.Equal(["kl-401", "kl-420"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());
  }

  [Fact]
  public async Task Map_DisposeAsync_BeforeInitialization_DoesNotResolveSessionOrThrow()
  {
    var host = new FeatureServiceHost();
    await host.DisposeAsync();

    var services = new ServiceCollection()
      .AddSingleton(host)
      .BuildServiceProvider();

    var map = new MapPage();
    typeof(FeatureComponentBase)
      .GetProperty("Services", BindingFlags.Instance | BindingFlags.NonPublic)!
      .SetValue(map, services);

    await map.DisposeAsync();
  }

  [Fact]
  public async Task LiveRouteOptionsList_RendersSaveAndSavedButtons_WhenOnToggleFavoriteProvided()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var savedRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute { RouteId = 0, DurationSeconds = 900 }
    };
    var unsavedRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute { RouteId = 1, DurationSeconds = 1200 }
    };

    var html = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<LiveRouteOptionsList>(
          ParameterView.FromDictionary(new Dictionary<string, object?>
          {
            [nameof(LiveRouteOptionsList.RouteOptions)] = new List<EnrichedRoute> { savedRoute, unsavedRoute },
            [nameof(LiveRouteOptionsList.ActiveRouteId)] = 0,
            [nameof(LiveRouteOptionsList.IsFavoriteRoute)] = (Func<EnrichedRoute, bool>)(r => r.OriginalRoute.RouteId == 0),
            [nameof(LiveRouteOptionsList.OnToggleFavorite)] = EventCallback.Factory.Create<EnrichedRoute>(this, _ => Task.CompletedTask)
          }));
      return component.ToHtmlString();
    });

    Assert.Contains("route-option__favorite-btn--saved", html);
    Assert.Contains("Saved", html);
    Assert.Contains("Save", html);
    Assert.Contains("aria-pressed=\"true\"", html);
    Assert.Contains("aria-pressed=\"false\"", html);
  }

  [Fact]
  public async Task FavoriteRoutesPanel_RendersEmptyAndSavedStates()
  {
    var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    var emptyHtml = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<FavoriteRoutesPanel>(
          ParameterView.FromDictionary(new Dictionary<string, object?>
          {
            [nameof(FavoriteRoutesPanel.FavoriteRoutes)] = (IReadOnlyList<FavoriteRoute>)Array.Empty<FavoriteRoute>(),
            [nameof(FavoriteRoutesPanel.IsAuthenticated)] = false
          }));
      return component.ToHtmlString();
    });

    Assert.Contains("No favorite routes yet", emptyHtml);
    Assert.Contains("Sign in with Google to sync favorite routes across devices.", emptyHtml);

    var savedHtml = await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var component = await renderer.RenderComponentAsync<FavoriteRoutesPanel>(
          ParameterView.FromDictionary(new Dictionary<string, object?>
          {
            [nameof(FavoriteRoutesPanel.FavoriteRoutes)] = new List<FavoriteRoute>
            {
              new()
              {
                Id = "fav-1",
                Origin = "KL Sentral",
                Destination = "KLCC",
                TravelMode = "TRANSIT",
                LineSummary = "KJ → 400",
                BoardingStop = "KL Sentral Station"
              }
            },
            [nameof(FavoriteRoutesPanel.IsAuthenticated)] = true,
            [nameof(FavoriteRoutesPanel.SyncError)] = "Cloud sync failed."
          }));
      return component.ToHtmlString();
    });

    Assert.Contains("KL Sentral", savedHtml);
    Assert.Contains("KLCC", savedHtml);
    Assert.Contains("KJ", savedHtml);
    Assert.Contains("400", savedHtml);
    Assert.Contains("KL Sentral Station", savedHtml);
    Assert.Contains("Cloud sync failed.", savedHtml);
    Assert.DoesNotContain("Sign in with Google", savedHtml);
  }

  [Fact]
  public void FavoriteRouteHelper_CreatesDeterministicIdsAndMatchesPreferredOption()
  {
    var optionA = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 0,
        Segments =
        [
          new RouteSegment { TravelMode = "WALKING", DurationSeconds = 180 },
          new RouteSegment { TravelMode = "TRANSIT", LineShortName = "400", DepartureStopName = "Maluri" }
        ]
      }
    };
    var optionB = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 1,
        Segments =
        [
          new RouteSegment { TravelMode = "TRANSIT", LineShortName = "KJ", DepartureStopName = "KL Sentral" },
          new RouteSegment { TravelMode = "TRANSIT", LineShortName = "T801", DepartureStopName = "KLCC" }
        ]
      }
    };

    var fav1 = FavoriteRouteHelper.Create("  KL Sentral ", "KLCC", optionB);
    var fav2 = FavoriteRouteHelper.Create("kl   sentral", "klcc", optionB);

    Assert.Equal(fav1.Id, fav2.Id);
    Assert.Equal("KJ → T801", fav1.LineSummary);
    Assert.Equal("KL Sentral", fav1.BoardingStop);

    var matched = FavoriteRouteHelper.FindMatchingRoute([optionA, optionB], fav1);
    Assert.Same(optionB, matched);

    // Line-only fallback matches when boarding stop name changes slightly.
    var shiftedStopFavorite = fav1 with { BoardingStop = "KL Sentral Platform 2" };
    var fallbackMatched = FavoriteRouteHelper.FindMatchingRoute([optionA, optionB], shiftedStopFavorite);
    Assert.Same(optionB, fallbackMatched);
  }

  [Theory]
  [InlineData(null, "")]
  [InlineData("   ", "")]
  [InlineData("KL Sentral", "KL Sentral")]
  [InlineData("Suria KLCC, 241, Petronas Twin Tower, Kuala Lumpur City Centre, 50088 Kuala Lumpur, Malaysia", "Suria KLCC")]
  [InlineData("200, Jalan Ampang, Kampung Datuk Keramat, 50450 Kuala Lumpur, Malaysia", "200, Jalan Ampang")]
  [InlineData("No. 15, Jalan Tun Razak, 50400 Kuala Lumpur", "No. 15, Jalan Tun Razak")]
  [InlineData("Lot 123, Jalan Ampang, 50450 Kuala Lumpur", "Lot 123, Jalan Ampang")]
  [InlineData("Unit 8, Jalan Sultan Ismail, Kuala Lumpur", "Unit 8, Jalan Sultan Ismail")]
  [InlineData("12A, Jalan Bukit Bintang, 55100 Kuala Lumpur", "12A, Jalan Bukit Bintang")]
  [InlineData("3.1390, 101.6869", "3.1390, 101.6869")]
  public void FavoriteRouteHelper_FormatPlaceLabel_SimplifiesLongAddresses(string? input, string expected)
  {
    Assert.Equal(expected, FavoriteRouteHelper.FormatPlaceLabel(input));
  }

  [Fact]
  public async Task Map_SaveSelectAndRemoveFavoriteRoute_PersistsAndAutoSelectsMatchingOption()
  {
    var vehicles = new List<BusLocation>
    {
      new() { VehicleId = "bus-400", RouteId = "400", TransportType = "Bus" },
      new() { VehicleId = "lrt-kj", RouteId = "KJ", TransportType = "LRT" }
    };
    var route400 = new GoogleRoute
    {
      RouteId = 0,
      DurationSeconds = 1800,
      EncodedPolyline = "poly-400",
      Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "400", DepartureStopName = "Pasar Seni" }]
    };
    var routeKj = new GoogleRoute
    {
      RouteId = 1,
      DurationSeconds = 1200,
      EncodedPolyline = "poly-kj",
      Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "KJ", DepartureStopName = "KL Sentral" }]
    };
    var enriched400 = new EnrichedRoute { OriginalRoute = route400, LiveTotalDurationSeconds = 1800 };
    var enrichedKj = new EnrichedRoute { OriginalRoute = routeKj, LiveTotalDurationSeconds = 1200 };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns(vehicles);
    tracking.Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync([enriched400, enrichedKj]);

    using var session = new TransitMapSession(
      tracking.Object,
      new Mock<ITransportStaticDataService>().Object,
      new Mock<ILocationService>().Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    List<FavoriteRoute> persistedFavorites = [];
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(() => new UserSettings { FavoriteRoutes = persistedFavorites.Select(r => r with { }).ToList() });
    userSettings.Setup(s => s.UpdateFavoriteRoutesAsync(It.IsAny<IReadOnlyList<FavoriteRoute>>()))
      .Callback<IReadOnlyList<FavoriteRoute>>(routes => persistedFavorites = routes.Select(r => r with { }).ToList())
      .Returns(Task.CompletedTask);

    var js = new Mock<IJSRuntime>();
    var mapModule = new Mock<IJSObjectReference>();
    IReadOnlyList<BusLocation>? syncedVehicles = null;
    var autocompleteCalls = new List<(string Id, string Value)>();
    int? drawnActiveRouteId = null;

    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("setAutocompleteValue", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) =>
      {
        autocompleteCalls.Add(((string)args![0]!, (string)args[1]!));
      })
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<List<GoogleRoute>>("getTransitRoutes", It.IsAny<object?[]?>()))
      .ReturnsAsync([route400, routeKj]);
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("drawMultipleRoutes", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) =>
      {
        drawnActiveRouteId = (int)args![1]!;
      })
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) =>
      {
        syncedVehicles = args?[0] as IReadOnlyList<BusLocation>;
      })
      .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var authState = new AuthSessionState(new FirebaseUser { Uid = "alice", DisplayName = "Alice" }, IsInitialized: true);
    var activator = new MapActivator();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(new Mock<ILocationService>().Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .AddCascadingValue(_ => authState)
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var root = await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);
      typeof(MapPage).GetField("origin", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "KL Sentral");
      typeof(MapPage).GetField("destination", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "KLCC");

      Assert.Contains("tab-favorites", root.ToHtmlString());

      var showRoute = typeof(MapPage).GetMethod("ShowRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)showRoute.Invoke(mapComponent, null)!;

      var toggleFavorite = typeof(MapPage).GetMethod("ToggleFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)toggleFavorite.Invoke(mapComponent, [enrichedKj])!;

      Assert.Single(persistedFavorites);
      var savedFavorite = persistedFavorites[0];
      Assert.Equal("KL Sentral", savedFavorite.Origin);
      Assert.Equal("KLCC", savedFavorite.Destination);
      Assert.Equal("KJ", savedFavorite.LineSummary);
      Assert.Equal("KL Sentral", savedFavorite.BoardingStop);

      var selectFavorite = typeof(MapPage).GetMethod("SelectFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)selectFavorite.Invoke(mapComponent, [savedFavorite])!;

      Assert.Contains(("origin-input", "KL Sentral"), autocompleteCalls);
      Assert.Contains(("destination-input", "KLCC"), autocompleteCalls);
      Assert.Equal(1, session.ActiveRouteId);
      Assert.Equal(1, drawnActiveRouteId);
      Assert.NotNull(syncedVehicles);
      Assert.Equal(["lrt-kj"], syncedVehicles!.Select(v => v.VehicleId ?? "").ToArray());
      Assert.Contains("planner-search-collapsed", root.ToHtmlString());

      var removeFavorite = typeof(MapPage).GetMethod("RemoveFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      await (Task)removeFavorite.Invoke(mapComponent, [savedFavorite])!;

      Assert.Empty(persistedFavorites);
    });
  }

  [Fact]
  public async Task Map_ToggleFavoriteWhileInitialLoadPending_PreservesExistingCloudFavorites()
  {
    var existing1 = new FavoriteRoute { Id = "fav-existing-1", Origin = "Pasar Seni", Destination = "KLCC", TravelMode = "TRANSIT", LineSummary = "KJ" };
    var existing2 = new FavoriteRoute { Id = "fav-existing-2", Origin = "Ampang Park", Destination = "Mid Valley", TravelMode = "TRANSIT", LineSummary = "KTM" };
    var newRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 0,
        Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "400", DepartureStopName = "KL Sentral" }]
      }
    };

    var loadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseLoad = new TaskCompletionSource<UserSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
    List<FavoriteRoute>? persistedFavorites = null;

    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .Returns(() =>
      {
        loadStarted.TrySetResult();
        return releaseLoad.Task;
      });
    userSettings.Setup(s => s.UpdateFavoriteRoutesAsync(It.IsAny<IReadOnlyList<FavoriteRoute>>()))
      .Callback<IReadOnlyList<FavoriteRoute>>(routes => persistedFavorites = routes.Select(r => r with { }).ToList())
      .Returns(Task.CompletedTask);

    using var session = new TransitMapSession(
      new Mock<ITransitTrackingService>().Object,
      new Mock<ITransportStaticDataService>().Object,
      new Mock<ILocationService>().Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var js = new Mock<IJSRuntime>();
    var authState = new AuthSessionState(new FirebaseUser { Uid = "alice", DisplayName = "Alice" }, IsInitialized: true);
    var activator = new MapActivator();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(new Mock<ILocationService>().Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .AddCascadingValue(_ => authState)
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var renderTask = renderer.RenderComponentAsync<MapPage>();
      await loadStarted.Task;

      var mapComponent = activator.Component!;
      typeof(MapPage).GetField("plannedOrigin", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "KL Sentral");
      typeof(MapPage).GetField("plannedDestination", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "Bukit Bintang");

      var toggleFavorite = typeof(MapPage).GetMethod("ToggleFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      var toggleTask = (Task)toggleFavorite.Invoke(mapComponent, [newRoute])!;

      Assert.Null(persistedFavorites);

      releaseLoad.SetResult(new UserSettings { FavoriteRoutes = [existing1, existing2] });
      await Task.WhenAll(renderTask, toggleTask);
    });

    Assert.NotNull(persistedFavorites);
    Assert.Equal(3, persistedFavorites!.Count);
    Assert.Equal("KL Sentral", persistedFavorites[0].Origin);
    Assert.Equal("fav-existing-1", persistedFavorites[1].Id);
    Assert.Equal("fav-existing-2", persistedFavorites[2].Id);
    userSettings.Verify(s => s.GetSettingsAsync(), Times.Once);
  }

  [Fact]
  public async Task Map_ToggleFavoriteRoute_EnforcesLimitWithoutDuplicateAlert_AndTogglesExistingOff()
  {
    var existingRoutes = Enumerable.Range(1, UserSettingsOptions.Default.MaxFavoriteRoutes)
      .Select(i =>
      {
        var route = new EnrichedRoute
        {
          OriginalRoute = new GoogleRoute
          {
            RouteId = i,
            Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = $"L{i}", DepartureStopName = $"Stop {i}" }]
          }
        };
        return FavoriteRouteHelper.Create("KL Sentral", $"Dest {i}", route);
      })
      .ToList();

    var extraRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 99,
        Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "L99", DepartureStopName = "Stop 99" }]
      }
    };
    var firstRoute = new EnrichedRoute
    {
      OriginalRoute = new GoogleRoute
      {
        RouteId = 1,
        Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "L1", DepartureStopName = "Stop 1" }]
      }
    };

    List<FavoriteRoute>? persistedFavorites = null;
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings { FavoriteRoutes = existingRoutes.Select(r => r with { }).ToList() });
    userSettings.Setup(s => s.UpdateFavoriteRoutesAsync(It.IsAny<IReadOnlyList<FavoriteRoute>>()))
      .Callback<IReadOnlyList<FavoriteRoute>>(routes => persistedFavorites = routes.Select(r => r with { }).ToList())
      .Returns(Task.CompletedTask);

    using var session = new TransitMapSession(
      new Mock<ITransitTrackingService>().Object,
      new Mock<ITransportStaticDataService>().Object,
      new Mock<ILocationService>().Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var js = new Mock<IJSRuntime>();
    var activator = new MapActivator();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(new Mock<ILocationService>().Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .AddCascadingValue(_ => new AuthSessionState(new FirebaseUser { Uid = "alice" }, IsInitialized: true))
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      var root = await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      var toggleFavorite = typeof(MapPage).GetMethod("ToggleFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

      typeof(MapPage).GetField("plannedOrigin", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "KL Sentral");
      typeof(MapPage).GetField("plannedDestination", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "Dest 99");

      await (Task)toggleFavorite.Invoke(mapComponent, [extraRoute])!;

      Assert.Null(persistedFavorites);
      var html = root.ToHtmlString();
      var limitText = $"You can save up to {UserSettingsOptions.Default.MaxFavoriteRoutes} favorite routes. Remove one to add another.";
      Assert.Equal(1, html.Split(limitText, StringSplitOptions.None).Length - 1);
      Assert.Equal(1, html.Split("role=\"alert\"", StringSplitOptions.None).Length - 1);

      typeof(MapPage).GetField("plannedDestination", BindingFlags.Instance | BindingFlags.NonPublic)!
        .SetValue(mapComponent, "Dest 1");

      await (Task)toggleFavorite.Invoke(mapComponent, [firstRoute])!;

      Assert.NotNull(persistedFavorites);
      Assert.Equal(UserSettingsOptions.Default.MaxFavoriteRoutes - 1, persistedFavorites!.Count);
      Assert.DoesNotContain(persistedFavorites, r => r.Id == existingRoutes[0].Id);
      Assert.DoesNotContain(limitText, root.ToHtmlString());
    });
  }

  [Fact]
  public async Task Map_SelectFavoriteRoute_IgnoresStaleRouteResponseAfterClear()
  {
    var staleRoute = new GoogleRoute
    {
      RouteId = 0,
      DurationSeconds = 900,
      EncodedPolyline = "poly-stale",
      Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "KJ", DepartureStopName = "KL Sentral" }]
    };
    var enrichedStale = new EnrichedRoute { OriginalRoute = staleRoute, LiveTotalDurationSeconds = 900 };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);
    tracking.Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync([enrichedStale]);

    using var session = new TransitMapSession(
      tracking.Object,
      new Mock<ITransportStaticDataService>().Object,
      new Mock<ILocationService>().Object,
      Options.Create(new TransitOptions()),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var routesRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseRoutes = new TaskCompletionSource<List<GoogleRoute>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var drawCalls = 0;

    var mapModule = new Mock<IJSObjectReference>();
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("setAutocompleteValue", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<List<GoogleRoute>>("getTransitRoutes", It.IsAny<object?[]?>()))
      .Returns(() =>
      {
        routesRequested.TrySetResult();
        return new ValueTask<List<GoogleRoute>>(releaseRoutes.Task);
      });
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("drawMultipleRoutes", It.IsAny<object?[]?>()))
      .Callback(() => drawCalls++)
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("clearRoute", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var userSettings = CreateUserSettingsMock();
    var js = new Mock<IJSRuntime>();
    var activator = new MapActivator();
    var services = new ServiceCollection()
      .AddLogging()
      .AddSingleton(js.Object)
      .AddSingleton(session)
      .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
      .AddSingleton(new Mock<ILocationService>().Object)
      .AddSingleton(userSettings.Object)
      .AddSingleton(new Mock<IPlaceResolutionService>().Object)
        .AddSingleton(_ => new MapWeatherCoordinator(
          Mock.Of<IWeatherPlannerService>(),
          Mock.Of<IBrowserStorageService>(),
          Microsoft.Extensions.Logging.Abstractions.NullLogger<MapWeatherCoordinator>.Instance))
      .AddSingleton<IComponentActivator>(activator)
      .AddCascadingValue(_ => new LanguageService(new HttpClient()))
      .AddCascadingValue(_ => new ThemeService(js.Object, userSettings.Object))
      .BuildServiceProvider();

    await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

    await renderer.Dispatcher.InvokeAsync(async () =>
    {
      await renderer.RenderComponentAsync<MapPage>();
      var mapComponent = activator.Component!;
      mapComponent.MapAdapter.Attach(mapModule.Object);

      var favorite = new FavoriteRoute { Id = "fav-1", Origin = "KL Sentral", Destination = "KLCC", TravelMode = "TRANSIT", LineSummary = "KJ" };
      var selectFavorite = typeof(MapPage).GetMethod("SelectFavoriteRouteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
      var clearRoute = typeof(MapPage).GetMethod("ClearRoute", BindingFlags.Instance | BindingFlags.NonPublic)!;

      var selectTask = (Task)selectFavorite.Invoke(mapComponent, [favorite])!;
      await routesRequested.Task;

      await (Task)clearRoute.Invoke(mapComponent, null)!;
      releaseRoutes.SetResult([staleRoute]);
      await selectTask;

      var plannedOrigin = (string)typeof(MapPage).GetField("plannedOrigin", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(mapComponent)!;
      Assert.Equal("", plannedOrigin);
    });

    Assert.Equal(0, drawCalls);
    Assert.Empty(session.RouteOptions);
  }

  private static Mock<IUserSettingsService> CreateUserSettingsMock()
  {
    var mock = new Mock<IUserSettingsService>();
    mock.Setup(s => s.GetSettingsAsync()).ReturnsAsync(new UserSettings());
    mock.Setup(s => s.UpdateFavoriteRoutesAsync(It.IsAny<IReadOnlyList<FavoriteRoute>>())).Returns(Task.CompletedTask);
    return mock;
  }

  private sealed class MapActivator : IComponentActivator
  {
    public MapPage? Component { get; private set; }

    public IComponent CreateInstance(Type componentType)
    {
      var instance = (IComponent)Activator.CreateInstance(componentType)!;
      if (instance is MapPage map) Component = map;
      return instance;
    }
  }
}
