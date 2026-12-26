using Bunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using MyTransportAppWASM.Features.Transit.Components;
using MapPage = MyTransportAppWASM.Features.Transit.Map;

namespace MyTransportAppWASM.Tests;

public sealed class MapPanelBehaviorTests : BunitContext
{
  [Fact]
  public async Task ShowRoute_CollapsesSearchPanelWhenRoutesFound_AndKeepsExpandedWhenEmpty()
  {
    var transitRoute = new GoogleRoute
    {
      RouteId = 0,
      DurationSeconds = 1800,
      LocalizedDuration = "30 mins",
      EncodedPolyline = "abc",
      Segments = [new RouteSegment { TravelMode = "TRANSIT", LineShortName = "KJ", DepartureStopName = "KL Sentral" }]
    };
    var enrichedRoute = new EnrichedRoute { OriginalRoute = transitRoute };

    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);
    tracking
      .Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((List<GoogleRoute> routes, CancellationToken _) =>
        routes.Count > 0 ? [enrichedRoute] : []);

    var returnedRoutes = new List<GoogleRoute> { transitRoute };
    var mapModule = new Mock<IJSObjectReference>();
    mapModule
      .Setup(m => m.InvokeAsync<List<GoogleRoute>>("getTransitRoutes", It.IsAny<object?[]?>()))
      .ReturnsAsync(() => returnedRoutes);
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("drawMultipleRoutes", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<IJSVoidResult>());

    var cut = RenderMap(tracking.Object, mapModule.Object);

    await cut.InvokeAsync(() => cut.Instance.UpdateOrigin("KL Sentral"));
    await cut.InvokeAsync(() => cut.Instance.UpdateDestination("KLIA Terminal 1"));

    Assert.Empty(cut.FindAll(".planner-search-panel__collapse"));

    cut.Find("#panel-planner .btn--primary").Click();

    Assert.Contains("planner-search-collapsed", cut.Find("#panel-planner").ClassList);
    Assert.Single(cut.FindAll(".planner-search-summary"));

    // Expanding reveals the manual collapse button while a route is active; clicking it collapses back.
    cut.Find(".planner-search-summary__expand").Click();
    Assert.DoesNotContain("planner-search-collapsed", cut.Find("#panel-planner").ClassList);
    Assert.Single(cut.FindAll(".planner-search-panel__collapse"));

    cut.Find(".planner-search-panel__collapse").Click();
    Assert.Contains("planner-search-collapsed", cut.Find("#panel-planner").ClassList);

    // Expanding and selecting a route on the map also re-collapses the search panel.
    cut.Find(".planner-search-summary__expand").Click();
    Assert.DoesNotContain("planner-search-collapsed", cut.Find("#panel-planner").ClassList);

    await cut.InvokeAsync(() => cut.Instance.OnRouteSelected(0));
    Assert.Contains("planner-search-collapsed", cut.Find("#panel-planner").ClassList);

    // When no transit routes are found, the search panel stays expanded and hides the collapse button.
    returnedRoutes = [];
    cut.Find(".planner-search-summary__expand").Click();
    cut.Find("#panel-planner .btn--primary").Click();
    Assert.DoesNotContain("planner-search-collapsed", cut.Find("#panel-planner").ClassList);
    Assert.Empty(cut.FindAll(".planner-search-panel__collapse"));
  }

  [Fact]
  public async Task ShowRoute_NonTransit_CollapsesSearchPanelOnlyWhenRouteFound()
  {
    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);

    var routeOutcome = new NonTransitRouteOutcome(true, 3.139, 101.6869, 2.7456, 101.7072, 3600);
    var mapModule = new Mock<IJSObjectReference>();
    mapModule
      .Setup(m => m.InvokeAsync<NonTransitRouteOutcome>("showRouteWithEndpointsByName", It.IsAny<object?[]?>()))
      .ReturnsAsync(() => routeOutcome);

    var cut = RenderMap(tracking.Object, mapModule.Object);

    await cut.InvokeAsync(() => cut.Instance.UpdateOrigin("KL Sentral"));
    await cut.InvokeAsync(() => cut.Instance.UpdateDestination("KLIA Terminal 1"));

    // Selecting Driving mode triggers ShowRoute when origin & destination are set.
    cut.FindAll(".travel-mode-btn")[1].Click();
    Assert.Contains("planner-search-collapsed", cut.Find("#panel-planner").ClassList);

    routeOutcome = new NonTransitRouteOutcome(false, null, null, null, null, 0);
    cut.Find(".planner-search-summary__expand").Click();
    cut.Find("#panel-planner .btn--primary").Click();

    Assert.DoesNotContain("planner-search-collapsed", cut.Find("#panel-planner").ClassList);
  }

  [Fact]
  public void RendersSingleSharedStatusFooter_AfterAllTabPanels()
  {
    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);

    var cut = RenderMap(tracking.Object);

    var html = cut.Markup;
    var trackerIndex = html.IndexOf("id=\"panel-tracker\"", StringComparison.Ordinal);
    var plannerIndex = html.IndexOf("id=\"panel-planner\"", StringComparison.Ordinal);
    var favoritesIndex = html.IndexOf("id=\"panel-favorites\"", StringComparison.Ordinal);
    var footerIndex = html.IndexOf("class=\"overlay-status-footer\"", StringComparison.Ordinal);

    Assert.True(trackerIndex >= 0 && plannerIndex > trackerIndex && favoritesIndex > plannerIndex);
    Assert.True(footerIndex > favoritesIndex);
    Assert.Single(cut.FindAll(".overlay-status-footer"));
    Assert.Single(cut.FindAll(".overlay-status-footer .tracker-status"));
  }

  [Fact]
  public void StaticRoutePanel_OmitsStatusElement_WhenStatusIsEmpty()
  {
    var providers = new List<TransportProvider>
    {
      new()
      {
        Name = "Rapid Bus KL",
        StaticData = new TransportStaticData("https://example.com", "routes.json", "map.geojson")
      }
    };

    var cut = Render<StaticRoutePanel>(parameters => parameters
      .Add(p => p.TransportProviders, providers)
      .Add(p => p.SelectedProviderIndex, 0)
      .Add(p => p.HasSelectedStaticData, true)
      .Add(p => p.Status, string.Empty));

    Assert.Empty(cut.FindAll("[role='status']"));
    Assert.Empty(cut.FindAll("[role='alert']"));
  }

  private IRenderedComponent<MapPage> RenderMap(ITransitTrackingService tracking, IJSObjectReference? mapModule = null)
  {
    var session = new TransitMapSession(
      tracking,
      Mock.Of<ITransportStaticDataService>(),
      Mock.Of<ILocationService>(),
      Options.Create(new TransitOptions { Providers = [] }),
      Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(new UserSettings());
    userSettings.Setup(s => s.UpdateFavoriteRoutesAsync(It.IsAny<IReadOnlyList<FavoriteRoute>>())).Returns(Task.CompletedTask);

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(session);
    Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(userSettings.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(_ => new MapWeatherCoordinator(
      Mock.Of<IWeatherPlannerService>(),
      Mock.Of<IBrowserStorageService>(),
      NullLogger<MapWeatherCoordinator>.Instance));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();
    var theme = new ThemeService(JSInterop.JSRuntime, userSettings.Object);

    var cut = Render<MapPage>(parameters => parameters
      .AddCascadingValue(lang)
      .AddCascadingValue(theme));

    if (mapModule is not null)
    {
      cut.Instance.MapAdapter.Attach(mapModule);
    }

    return cut;
  }
}
