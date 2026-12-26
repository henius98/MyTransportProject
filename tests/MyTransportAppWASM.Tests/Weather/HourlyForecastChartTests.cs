using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyTransportAppWASM.Features.Weather.Components;

namespace MyTransportAppWASM.Tests;

public class HourlyForecastChartTests : BunitContext
{
  private static readonly DateTime TargetDate = MalaysiaTime.Today.AddDays(1);

  private static WeatherTimeSlice Hour(int hour, double? tempC, double? rainProb, double? precipMm = 0.0, string? wind = "6 km/h", string summary = "Partly cloudy") =>
    new()
    {
      Time = MalaysiaTime.At(TargetDate.AddHours(hour)),
      TemperatureC = tempC,
      ProbabilityOfRain = rainProb,
      PrecipitationMm = precipMm,
      Wind = wind,
      Summary = summary,
      Icon = "bi bi-cloud-sun"
    };

  [Fact]
  public void OpenMeteoCardTogglesHourlyForecastBetweenTableAndLineChart()
  {
    var day = Hour(0, 30.0, 0.4) with { MaxTemperatureC = 32.0, MinTemperatureC = 25.0 };
    var hourly = new[]
    {
      Hour(0, 25.5, 0.2, 0.0, "4 km/h", "Clear sky"),
      Hour(6, 27.0, 0.35, 0.4, "7 km/h", "Cloudy"),
      Hour(12, 32.0, 0.8, 3.2, "12 km/h", "Rain showers")
    };

    var planner = new Mock<IWeatherPlannerService>();
    planner.Setup(s => s.GetHourlyForecastAsync(
        It.IsAny<WeatherQuery>(),
        It.IsAny<DateTime>(),
        It.IsAny<bool>(),
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(new WeatherProviderResult { Periods = hourly });

    Services.AddSingleton(planner.Object);
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));
    JSInterop.Mode = JSRuntimeMode.Loose;

    var cut = Render<OpenMeteoWeatherCard>(parameters => parameters
      .Add(p => p.Query, new WeatherQuery { Latitude = 3.139, Longitude = 101.6869, PlaceName = "Kuala Lumpur" })
      .Add(p => p.Result, new WeatherProviderResult { Periods = [day] })
      .Add(p => p.FetchOutlook, true));

    cut.Find(".forecast-day-button").Click();

    // Default view is Table
    Assert.NotEmpty(cut.FindAll(".hourly-forecast-table"));
    Assert.Empty(cut.FindAll(".hourly-chart-svg"));

    // Switch to Chart view
    cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Chart", StringComparison.Ordinal)).Click();

    Assert.Empty(cut.FindAll(".hourly-forecast-table"));
    Assert.Single(cut.FindAll(".hourly-chart-svg"));
    Assert.Single(cut.FindAll(".hourly-chart-line--temp"));
    Assert.Single(cut.FindAll(".hourly-chart-line--rain"));
    Assert.Equal("true", cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Chart", StringComparison.Ordinal)).GetAttribute("aria-pressed"));

    // Switch back to Table view
    cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Table", StringComparison.Ordinal)).Click();

    Assert.Single(cut.FindAll(".hourly-forecast-table"));
    Assert.Empty(cut.FindAll(".hourly-chart-svg"));
    Assert.Equal("true", cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Table", StringComparison.Ordinal)).GetAttribute("aria-pressed"));
  }

  [Fact]
  public void ChartRendersSeriesAndShowsSelectedHourDetails()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var periods = new[]
    {
      Hour(0, 24.5, 0.1, 0.0, "5 km/h", "Clear sky"),
      Hour(12, 33.2, 0.75, 4.6, "14 km/h", "Thunderstorm"),
      Hour(18, 28.0, 0.4, 1.1, "9 km/h", "Light rain")
    };

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, periods)
      .Add(p => p.ChartLabelId, "test-chart-label"));

    var readout = cut.Find(".hourly-chart-readout").TextContent;
    Assert.Contains("24.5°C – 33.2°C", readout);
    Assert.Contains("Peak rain 75%", readout);

    var tempPath = cut.Find(".hourly-chart-line--temp").GetAttribute("d");
    var rainPath = cut.Find(".hourly-chart-line--rain").GetAttribute("d");
    Assert.False(string.IsNullOrWhiteSpace(tempPath));
    Assert.False(string.IsNullOrWhiteSpace(rainPath));

    // Select the second hour point
    var pointGroups = cut.FindAll(".hourly-chart-point-group");
    Assert.Equal(3, pointGroups.Count);
    pointGroups[1].Click();

    readout = cut.Find(".hourly-chart-readout").TextContent;
    Assert.Contains("12:00", readout);
    Assert.Contains("Thunderstorm", readout);
    Assert.Contains("33.2°C", readout);
    Assert.Contains("75%", readout);
    Assert.Contains("4.6 mm", readout);
    Assert.Contains("14 km/h", readout);
    Assert.Single(cut.FindAll(".hourly-chart-guide"));

    // Clicking the same point again clears selection
    cut.FindAll(".hourly-chart-point-group")[1].Click();
    Assert.Empty(cut.FindAll(".hourly-chart-guide"));
    Assert.Contains("24.5°C – 33.2°C", cut.Find(".hourly-chart-readout").TextContent);
  }

  [Fact]
  public void ChartHandlesSinglePointFlatTemperatureAndEmptyMetrics()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var single = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(9, 30.0, 0.5)]));
    Assert.Single(single.FindAll(".hourly-chart-dot--temp"));
    Assert.Single(single.FindAll(".hourly-chart-dot--rain"));

    var empty = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(9, null, null)]));
    Assert.Empty(empty.FindAll(".hourly-chart-svg"));
    Assert.Contains("No numeric forecast data available", empty.Markup);
  }

  [Fact]
  public void ChartBreaksPathAcrossNullGapsSupportsKeyboardSelectionAndSpaces24HourTicks()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var gapped = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [
        Hour(0, 25.0, 0.2),
        Hour(6, 27.0, null),
        Hour(12, 30.0, 0.6)
      ]));

    var svg = gapped.Find(".hourly-chart-svg");
    Assert.Null(svg.GetAttribute("role"));

    var rainPath = gapped.Find(".hourly-chart-line--rain").GetAttribute("d")!;
    Assert.Equal(2, rainPath.Count(c => c == 'M'));
    Assert.DoesNotContain('L', rainPath);

    gapped.FindAll(".hourly-chart-point-group")[2].KeyDown(Key.Enter);
    Assert.Contains("12:00", gapped.Find(".hourly-chart-readout").TextContent);
    Assert.Contains("30°C", gapped.Find(".hourly-chart-readout").TextContent);

    var fullDay = Enumerable.Range(0, 24).Select(h => Hour(h, 26 + h % 5, 0.3)).ToList();
    var dayChart = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, fullDay));

    var xLabels = dayChart.FindAll("text.hourly-chart-axis-label")
      .Where(el => !el.ClassList.Contains("hourly-chart-axis-label--temp") && !el.ClassList.Contains("hourly-chart-axis-label--rain"))
      .Select(el => el.TextContent)
      .ToList();

    Assert.Equal(["00:00", "03:00", "06:00", "09:00", "12:00", "15:00", "18:00", "21:00"], xLabels);
  }

  [Fact]
  public void ChartRendersDefaultComfortBaselinesAndHidesMissingSeriesBaseline()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(9, 27.0, 0.2), Hour(12, 31.0, 0.6)]));

    Assert.Single(cut.FindAll("line.hourly-chart-baseline--temp"));
    Assert.Single(cut.FindAll("line.hourly-chart-baseline--rain"));
    Assert.Equal("Comfort ≤ 30°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Equal("Comfort ≤ 30%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);
    Assert.Empty(cut.FindAll(".hourly-chart-comfort-reset"));

    var tempOnly = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(9, 27.0, null)]));

    Assert.Single(tempOnly.FindAll("line.hourly-chart-baseline--temp"));
    Assert.Empty(tempOnly.FindAll("line.hourly-chart-baseline--rain"));
    Assert.Single(tempOnly.FindAll(".hourly-chart-comfort-input"));
  }

  [Fact]
  public void ChartUpdatesComfortBaselinesLiveClampsPersistsResetsAndReactsToSettingsChanged()
  {
    WeatherComfortSettings? persisted = null;
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings
      {
        WeatherComfort = new WeatherComfortSettings { TemperatureC = 28.5, RainChancePercent = 25 }
      });
    userSettings.Setup(s => s.UpdateWeatherComfortAsync(It.IsAny<WeatherComfortSettings>()))
      .Callback<WeatherComfortSettings>(c => persisted = c)
      .Returns(Task.CompletedTask);

    Services.AddSingleton(userSettings.Object);
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var periods = new[]
    {
      Hour(8, 25.0, 0.1),
      Hour(12, 27.0, 0.4)
    };

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, periods)
      .Add(p => p.ChartLabelId, "comfort-chart"));

    // Initial saved comfort values are applied from IUserSettingsService
    Assert.Equal("Comfort ≤ 28.5°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Equal("Comfort ≤ 25%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);
    Assert.Single(cut.FindAll(".hourly-chart-comfort-reset"));

    // Committed onchange above forecast max expands temp axis while keeping forecast summary unchanged
    var beforeTempY = cut.Find("line.hourly-chart-baseline--temp").GetAttribute("y1");
    cut.Find("#comfort-chart-comfort-temp").Change("34");

    Assert.Equal("Comfort ≤ 34°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Contains("25°C – 27°C", cut.Find(".hourly-chart-readout").TextContent);
    Assert.NotEqual(beforeTempY, cut.Find("line.hourly-chart-baseline--temp").GetAttribute("y1"));
    var tempTicks = cut.FindAll("text.hourly-chart-axis-label--temp").Select(el => el.TextContent).ToList();
    Assert.Contains("35°", tempTicks);

    // Clearing an input restores the previous committed threshold without saving a partial digit
    persisted = null;
    cut.Find("#comfort-chart-comfort-temp").Change("");
    cut.Find("#comfort-chart-comfort-rain").Change("");
    Assert.Null(persisted);
    Assert.Equal("Comfort ≤ 34°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Equal("Comfort ≤ 25%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);

    // Committing out-of-range values clamps and persists via UpdateWeatherComfortAsync
    cut.Find("#comfort-chart-comfort-temp").Change("99");
    Assert.NotNull(persisted);
    Assert.Equal(WeatherComfortSettings.MaxTemperatureC, persisted!.TemperatureC);
    Assert.Equal("Comfort ≤ 55°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);

    cut.Find("#comfort-chart-comfort-rain").Change("140");
    Assert.Equal(WeatherComfortSettings.MaxRainChancePercent, persisted!.RainChancePercent);
    Assert.Equal("Comfort ≤ 100%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);

    // Reset button restores defaults and persists
    cut.Find(".hourly-chart-comfort-reset").Click();
    Assert.Equal(WeatherComfortSettings.DefaultTemperatureC, persisted!.TemperatureC);
    Assert.Equal(WeatherComfortSettings.DefaultRainChancePercent, persisted!.RainChancePercent);
    Assert.Equal("Comfort ≤ 30°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Equal("Comfort ≤ 30%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);
    Assert.Empty(cut.FindAll(".hourly-chart-comfort-reset"));

    // External SettingsChanged updates baselines reactively
    userSettings.Raise(
      s => s.SettingsChanged += null,
      new UserSettings { WeatherComfort = new WeatherComfortSettings { TemperatureC = 26.0, RainChancePercent = 15 } });

    cut.WaitForAssertion(() =>
    {
      Assert.Equal("Comfort ≤ 26°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
      Assert.Equal("Comfort ≤ 15%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);
    });
  }
}
