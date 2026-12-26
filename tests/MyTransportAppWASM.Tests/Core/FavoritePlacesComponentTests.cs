using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyTransportAppWASM.Features.Core.Components;
using MyTransportAppWASM.Features.Transit.Components;
using MyTransportAppWASM.Features.Weather;

namespace MyTransportAppWASM.Tests.Core;

public class FavoritePlacesComponentTests : BunitContext
{
  [Fact]
  public void FavoritePlaceChips_TogglesTargetAndInvokesSelectionAndSetup()
  {
    var places = new List<FavoritePlace>
    {
      new() { Id = "home", Kind = FavoritePlace.KindHome, Label = "Home", Address = "123 Jalan Ampang", Latitude = 3.157, Longitude = 101.712 }
    };

    FavoritePlace? selected = null;
    string? quickSetupKind = null;
    var toggled = false;

    var cut = Render<FavoritePlaceChips>(parameters => parameters
      .Add(p => p.FavoritePlaces, places)
      .Add(p => p.ShowTargetToggle, true)
      .Add(p => p.IsOriginTarget, false)
      .Add(p => p.OnToggleTarget, () => toggled = true)
      .Add(p => p.OnSelectPlace, p => selected = p)
      .Add(p => p.OnQuickSetup, kind => quickSetupKind = kind));

    cut.Find(".favorite-place-chip--target").Click();
    Assert.True(toggled);

    var homeChip = cut.FindAll(".favorite-place-chip").First(el => el.TextContent.Contains("Home", StringComparison.Ordinal));
    homeChip.Click();
    Assert.Equal("home", selected?.Id);

    var workSetupChip = cut.Find(".favorite-place-chip--setup");
    workSetupChip.Click();
    Assert.Equal(FavoritePlace.KindWork, quickSetupKind);
  }

  [Fact]
  public void FavoritePlacesPanel_InvokesRouteToAndRemove()
  {
    var places = new List<FavoritePlace>
    {
      new() { Id = "work", Kind = FavoritePlace.KindWork, Label = "Work", Address = "Menara Maybank", Latitude = 3.147, Longitude = 101.699 }
    };

    FavoritePlace? routedTo = null;
    FavoritePlace? removed = null;

    var cut = Render<FavoritePlacesPanel>(parameters => parameters
      .Add(p => p.FavoritePlaces, places)
      .Add(p => p.OnRouteToPlace, p => routedTo = p)
      .Add(p => p.OnRemovePlace, p => removed = p));

    cut.Find(".favorite-place-card__select").Click();
    Assert.Equal("work", routedTo?.Id);

    var actions = cut.FindAll(".favorite-place-card__action");
    Assert.Equal(2, actions.Count);
    actions[1].Click();
    Assert.Equal("work", removed?.Id);
  }

  [Fact]
  public void Weather_SelectingFavoritePlaceChipLoadsForecastAtSavedCoordinates()
  {
    var savedPlace = new FavoritePlace
    {
      Id = FavoritePlace.KindHome,
      Kind = FavoritePlace.KindHome,
      Label = "Home",
      Address = "George Town, Penang",
      Latitude = 5.4141,
      Longitude = 100.3288
    };

    var queried = new List<WeatherQuery>();
    var planner = new Mock<IWeatherPlannerService>();
    planner
      .Setup(p => p.ResolveNearestLocationAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Callback<WeatherQuery, bool, CancellationToken>((q, _, _) => q.LocationId = "Ds007")
      .Returns(Task.CompletedTask);
    planner
      .Setup(p => p.GetPlanAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((WeatherQuery q, bool _, CancellationToken _) =>
      {
        queried.Add(q with { });
        return new WeatherPlanResult { Query = q with { }, Realtime = [], Outlooks = [] };
      });

    var settings = new Mock<IUserSettingsService>();
    settings
      .Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings { FavoritePlaces = [savedPlace] });

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(planner.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(settings.Object);
    Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();

    var cut = Render<Weather>(parameters => parameters.AddCascadingValue(lang));
    var homeChip = cut.FindAll(".favorite-place-chip").First(el => el.TextContent.Contains("Home", StringComparison.Ordinal));
    homeChip.Click();

    Assert.Single(queried);
    Assert.Equal(5.4141, queried[0].Latitude, 4);
    Assert.Equal(100.3288, queried[0].Longitude, 4);
    Assert.Equal("Ds007", queried[0].LocationId);
  }

  [Fact]
  public async Task FavoritePlaceEditor_ResolvesTypedAddressViaGoogleGeocodeNotForecastSuggestions()
  {
    var placeResolution = new Mock<IPlaceResolutionService>();
    placeResolution
      .Setup(p => p.GeocodeAsync("Menara Maybank", It.IsAny<CancellationToken>()))
      .ReturnsAsync((3.1473, 101.6994, "Menara Maybank, 100 Jalan Tun Perak, Kuala Lumpur"));

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(placeResolution.Object);
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
      new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

    FavoritePlace? saved = null;
    var cut = Render<FavoritePlaceEditor>(parameters => parameters
      .Add(p => p.InitialKind, FavoritePlace.KindWork)
      .Add(p => p.OnSave, p => saved = p));

    await cut.InvokeAsync(() => cut.Instance.OnAddressChanged("Menara Maybank"));
    await cut.Find("form").SubmitAsync();

    Assert.NotNull(saved);
    Assert.Equal(FavoritePlace.KindWork, saved!.Kind);
    Assert.Equal("Menara Maybank, 100 Jalan Tun Perak, Kuala Lumpur", saved.Address);
    Assert.Equal(3.1473, saved.Latitude, 4);
    Assert.Equal(101.6994, saved.Longitude, 4);
    placeResolution.Verify(p => p.GeocodeAsync("Menara Maybank", It.IsAny<CancellationToken>()), Times.Once);
    placeResolution.Verify(p => p.GetSuggestionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task Weather_ClearsPreviousAccountFavoritePlacesImmediatelyOnSignOut()
  {
    var aliceHome = new FavoritePlace
    {
      Id = FavoritePlace.KindHome,
      Kind = FavoritePlace.KindHome,
      Label = "Home",
      Address = "Alice Private Address",
      Latitude = 3.157,
      Longitude = 101.712
    };

    var pendingGuestLoad = new TaskCompletionSource<UserSettings>();
    var settings = new Mock<IUserSettingsService>();
    settings
      .SetupSequence(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings { FavoritePlaces = [aliceHome] })
      .Returns(pendingGuestLoad.Task);

    var planner = new Mock<IWeatherPlannerService>();
    planner
      .Setup(p => p.ResolveNearestLocationAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Returns(Task.CompletedTask);

    var aliceAuth = new AuthSessionState(
      new FirebaseUser { Uid = "alice", DisplayName = "Alice", Email = "alice@example.com" },
      IsInitialized: true);
    var authSource = new Microsoft.AspNetCore.Components.CascadingValueSource<AuthSessionState>(aliceAuth, isFixed: false);

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(planner.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(settings.Object);
    Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));
    Services.AddCascadingValue(_ => authSource);

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();

    var cut = Render<Weather>(parameters => parameters.AddCascadingValue(lang));
    Assert.Contains("Alice Private Address", cut.Markup);

    await cut.InvokeAsync(() => authSource.NotifyChangedAsync(AuthSessionState.Anonymous));

    Assert.DoesNotContain("Alice Private Address", cut.Markup);
    Assert.Empty(cut.FindAll(".favorite-place-chip"));
  }

  [Fact]
  public void FavoriteRoutesPanel_RendersShortPlaceLabelsAndPreservesFullAddressTitles()
  {
    const string fullOrigin = "200, Jalan Ampang, Kampung Datuk Keramat, 50450 Kuala Lumpur, Malaysia";
    const string fullDest = "Suria KLCC, 241, Petronas Twin Tower, Kuala Lumpur City Centre, 50088 Kuala Lumpur, Malaysia";

    var cut = Render<FavoriteRoutesPanel>(parameters => parameters
      .Add(p => p.FavoriteRoutes,
      [
        new FavoriteRoute
        {
          Id = "fav-long",
          Origin = fullOrigin,
          Destination = fullDest,
          TravelMode = "TRANSIT",
          LineSummary = "KJ",
          BoardingStop = "Ampang Park"
        }
      ])
      .Add(p => p.IsAuthenticated, true));

    Assert.Equal("200, Jalan Ampang", cut.Find(".favorite-route-card__origin").TextContent.Trim());
    Assert.Equal("Suria KLCC", cut.Find(".favorite-route-card__dest").TextContent.Trim());
    Assert.Equal(fullOrigin, cut.Find(".favorite-route-card__place--origin").GetAttribute("title"));
    Assert.Equal(fullDest, cut.Find(".favorite-route-card__place--dest").GetAttribute("title"));
    Assert.Equal("Remove favorite 200, Jalan Ampang to Suria KLCC", cut.Find(".favorite-route-card__remove").GetAttribute("aria-label"));
  }

  [Fact]
  public void FavoritePlaceEditor_DisablesOccupiedPresetRadioWhenEditingCustomPlace()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
      new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

    var customPlace = new FavoritePlace
    {
      Id = "place-gym",
      Kind = FavoritePlace.KindCustom,
      Label = "Gym",
      Address = "KLCC",
      Latitude = 3.157,
      Longitude = 101.712
    };

    var cut = Render<FavoritePlaceEditor>(parameters => parameters
      .Add(p => p.EditingPlace, customPlace)
      .Add(p => p.HasHome, true)
      .Add(p => p.HasWork, false));

    var radios = cut.FindAll("button[role='radio']");
    Assert.True(radios[0].HasAttribute("disabled"));
    Assert.False(radios[1].HasAttribute("disabled"));
    Assert.False(radios[2].HasAttribute("disabled"));
  }

  [Fact]
  public void FavoritePlaceEditor_DisablesOccupiedPresetRadioWhenAddingNewPlace()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
      new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

    var cut = Render<FavoritePlaceEditor>(parameters => parameters
      .Add(p => p.EditingPlace, null)
      .Add(p => p.InitialKind, FavoritePlace.KindCustom)
      .Add(p => p.HasHome, true)
      .Add(p => p.HasWork, true));

    var radios = cut.FindAll("button[role='radio']");
    Assert.True(radios[0].HasAttribute("disabled"));
    Assert.True(radios[1].HasAttribute("disabled"));
    Assert.False(radios[2].HasAttribute("disabled"));
  }

  [Fact]
  public void FavoritePlacesPanel_QuickSetupRequestResetsOpenEditorKind()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
      new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

    var cut = Render<FavoritePlacesPanel>(parameters => parameters
      .Add(p => p.FavoritePlaces, Array.Empty<FavoritePlace>())
      .Add(p => p.RequestedEditorKind, FavoritePlace.KindHome)
      .Add(p => p.EditorRequestVersion, 1));

    var radios = cut.FindAll("button[role='radio']");
    Assert.Equal("true", radios[0].GetAttribute("aria-checked"));

    // User switches to Custom inside the already-open editor.
    radios[2].Click();
    Assert.Equal("true", cut.FindAll("button[role='radio']")[2].GetAttribute("aria-checked"));

    // Another + Home quick-setup request remounts the editor pre-selected to Home.
    cut.Render(parameters => parameters
      .Add(p => p.FavoritePlaces, Array.Empty<FavoritePlace>())
      .Add(p => p.RequestedEditorKind, FavoritePlace.KindHome)
      .Add(p => p.EditorRequestVersion, 2));

    Assert.Equal("true", cut.FindAll("button[role='radio']")[0].GetAttribute("aria-checked"));
  }

  [Fact]
  public async Task Weather_DisablesFavoritePlaceChipsWhileForecastIsLoading()
  {
    var home = new FavoritePlace
    {
      Id = FavoritePlace.KindHome,
      Kind = FavoritePlace.KindHome,
      Label = "Home",
      Address = "George Town, Penang",
      Latitude = 5.4141,
      Longitude = 100.3288
    };
    var work = new FavoritePlace
    {
      Id = FavoritePlace.KindWork,
      Kind = FavoritePlace.KindWork,
      Label = "Work",
      Address = "Bayan Lepas, Penang",
      Latitude = 5.2946,
      Longitude = 100.2593
    };

    var inFlightPlan = new TaskCompletionSource<WeatherPlanResult>();
    var queried = new List<WeatherQuery>();
    var planner = new Mock<IWeatherPlannerService>();
    planner
      .Setup(p => p.ResolveNearestLocationAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Returns(Task.CompletedTask);
    planner
      .Setup(p => p.GetPlanAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Returns((WeatherQuery q, bool _, CancellationToken _) =>
      {
        queried.Add(q with { });
        return inFlightPlan.Task;
      });

    var settings = new Mock<IUserSettingsService>();
    settings
      .Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings { FavoritePlaces = [home, work] });

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(planner.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(settings.Object);
    Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();

    var cut = Render<Weather>(parameters => parameters.AddCascadingValue(lang));
    var homeClick = cut.FindAll(".favorite-place-chip")[0].ClickAsync();

    cut.WaitForAssertion(() =>
      Assert.All(cut.FindAll(".favorite-place-chip"), chip => Assert.True(chip.HasAttribute("disabled"))));
    Assert.Single(queried);

    inFlightPlan.SetResult(new WeatherPlanResult { Query = queried[0], Realtime = [], Outlooks = [] });
    await homeClick;

    cut.WaitForAssertion(() =>
      Assert.All(cut.FindAll(".favorite-place-chip"), chip => Assert.False(chip.HasAttribute("disabled"))));
  }

  [Fact]
  public async Task Map_LocateMe_TogglesPinnedState_PreservesOriginWithRoute_AndFallsBackToCoordinates()
  {
    var sampleRoute = new GoogleRoute { RouteId = 0, DurationSeconds = 600, EncodedPolyline = "abc" };
    var tracking = new Mock<ITransitTrackingService>();
    tracking.Setup(t => t.CachedVehicles).Returns([]);
    tracking
      .Setup(t => t.EnrichRoutesAsync(It.IsAny<List<GoogleRoute>>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync([new EnrichedRoute { OriginalRoute = sampleRoute, LiveTotalDurationSeconds = 600 }]);

    var locationService = new Mock<ILocationService>();
    locationService
      .Setup(l => l.GetCurrentLocationAsync(true))
      .ReturnsAsync(new Location(3.139, 101.6869, 12));

    using var session = new MyTransportAppWASM.Features.Transit.Services.TransitMapSession(
      tracking.Object,
      new Mock<ITransportStaticDataService>().Object,
      locationService.Object,
      Microsoft.Extensions.Options.Options.Create(new TransitOptions()),
      Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var placeResolution = new Mock<IPlaceResolutionService>();
    placeResolution
      .SetupSequence(p => p.ReverseGeocodeAsync(3.139, 101.6869, It.IsAny<CancellationToken>()))
      .ReturnsAsync("GPS Street, Kuala Lumpur")
      .ReturnsAsync((string?)null);

    var setOriginValues = new List<string>();
    var mapModule = new Mock<Microsoft.JSInterop.IJSObjectReference>();
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("updateUserMarker", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("setAutocompleteValue", It.IsAny<object?[]?>()))
      .Callback<string, object?[]?>((_, args) =>
      {
        if (args is ["origin-input", string val, ..]) setOriginValues.Add(val);
      })
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());
    mapModule
      .Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("syncMarkers", It.IsAny<object?[]?>()))
      .ReturnsAsync(Mock.Of<Microsoft.JSInterop.Infrastructure.IJSVoidResult>());

    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(new UserSettings());

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(session);
    Services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
      new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
    Services.AddSingleton(locationService.Object);
    Services.AddSingleton(userSettings.Object);
    Services.AddSingleton(placeResolution.Object);
    Services.AddSingleton(new MyTransportAppWASM.Features.Transit.Services.MapWeatherCoordinator(
      Mock.Of<IWeatherPlannerService>(),
      Mock.Of<IBrowserStorageService>(),
      Microsoft.Extensions.Logging.Abstractions.NullLogger<MyTransportAppWASM.Features.Transit.Services.MapWeatherCoordinator>.Instance));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();
    var theme = new ThemeService(JSInterop.JSRuntime, userSettings.Object);

    var cut = Render<MyTransportAppWASM.Features.Transit.Map>(parameters => parameters
      .AddCascadingValue(lang)
      .AddCascadingValue(theme));

    cut.Instance.MapAdapter.Attach(mapModule.Object);

    Assert.DoesNotContain("map-locate-btn--pinned", cut.Find(".map-locate-btn").ClassList);

    // Dragging the user marker invokes UpdateUserPosition -> marks Locate Me button as pinned.
    await cut.InvokeAsync(() => cut.Instance.UpdateUserPosition(3.145, 101.695));
    Assert.Contains("map-locate-btn--pinned", cut.Find(".map-locate-btn").ClassList);

    // With an active planned route, clicking Locate Me resets pinned state and preserves Origin.
    await cut.InvokeAsync(() => cut.Instance.UpdateOrigin("Custom Planned Origin"));
    await session.EnrichTransitRoutesAsync([sampleRoute], CancellationToken.None);
    await cut.Find(".map-locate-btn").ClickAsync();

    Assert.DoesNotContain("map-locate-btn--pinned", cut.Find(".map-locate-btn").ClassList);
    Assert.Empty(setOriginValues);

    // After clearing the route, clicking Locate Me updates Origin to the reverse-geocoded GPS address.
    session.ClearRoutes();
    await cut.Find(".map-locate-btn").ClickAsync();
    Assert.Equal(["GPS Street, Kuala Lumpur"], setOriginValues);

    // When reverse-geocoding returns null, Locate Me falls back to formatted GPS coordinates.
    await cut.Find(".map-locate-btn").ClickAsync();
    Assert.Equal(["GPS Street, Kuala Lumpur", "3.13900, 101.68690"], setOriginValues);
  }
}
