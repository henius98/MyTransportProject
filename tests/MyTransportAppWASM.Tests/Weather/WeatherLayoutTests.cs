using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyTransportAppWASM.Features.Weather;

namespace MyTransportAppWASM.Tests;

public class WeatherLayoutTests : BunitContext
{
  [Fact]
  public void LocationPanelToggle_TogglesCollapsedLayoutState()
  {
    var cut = RenderWeather();

    var layout = cut.Find(".weather-layout");
    var toggle = cut.Find(".location-panel-toggle");
    var inputs = cut.Find("#location-panel-inputs");

    Assert.DoesNotContain("weather-layout--collapsed", layout.ClassList);
    Assert.Equal("true", toggle.GetAttribute("aria-expanded"));
    Assert.False(inputs.HasAttribute("hidden"));

    toggle.Click();

    Assert.Contains("weather-layout--collapsed", cut.Find(".weather-layout").ClassList);
    Assert.Equal("false", cut.Find(".location-panel-toggle").GetAttribute("aria-expanded"));
    Assert.True(cut.Find("#location-panel-inputs").HasAttribute("hidden"));

    cut.Find(".location-panel-toggle").Click();

    Assert.DoesNotContain("weather-layout--collapsed", cut.Find(".weather-layout").ClassList);
    Assert.Equal("true", cut.Find(".location-panel-toggle").GetAttribute("aria-expanded"));
    Assert.False(cut.Find("#location-panel-inputs").HasAttribute("hidden"));
  }

  [Fact]
  public void SubmitForecast_CollapsesLayoutIntoSummaryBar()
  {
    var cut = RenderWeather();

    cut.Find(".weather-submit-btn").Click();

    Assert.Contains("weather-layout--collapsed", cut.Find(".weather-layout").ClassList);
    Assert.Equal("false", cut.Find(".location-panel-toggle").GetAttribute("aria-expanded"));
    Assert.True(cut.Find("#location-panel-inputs").HasAttribute("hidden"));
    Assert.NotNull(cut.Find(".weather-summary-chips"));
  }

  private IRenderedComponent<Weather> RenderWeather()
  {
    var planner = new Mock<IWeatherPlannerService>();
    planner
      .Setup(p => p.ResolveNearestLocationAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Callback<WeatherQuery, bool, CancellationToken>((q, _, _) =>
      {
        q.PlaceName = "Kuala Lumpur";
        q.LocationId = "Ds001";
      })
      .Returns(Task.CompletedTask);
    planner
      .Setup(p => p.GetPlanAsync(It.IsAny<WeatherQuery>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((WeatherQuery q, bool _, CancellationToken _) =>
        new WeatherPlanResult { Query = q with { }, Realtime = [], Outlooks = [] });

    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(planner.Object);
    Services.AddSingleton(Mock.Of<IPlaceResolutionService>());
    Services.AddSingleton(Mock.Of<ILocationService>());
    Services.AddSingleton(Mock.Of<IUserSettingsService>(s => s.GetSettingsAsync() == Task.FromResult(new UserSettings())));
    Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new DefaultLocationOptions { Latitude = 3.139, Longitude = 101.6869 }));

    var lang = new LanguageService(new HttpClient());
    lang.LoadDefaultLanguage();

    return Render<Weather>(parameters => parameters.AddCascadingValue(lang));
  }
}
