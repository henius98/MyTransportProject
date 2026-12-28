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

    // Default view is Chart
    Assert.Empty(cut.FindAll(".hourly-forecast-table"));
    Assert.Single(cut.FindAll(".hourly-chart-svg"));
    Assert.Single(cut.FindAll(".hourly-chart-line--temp"));
    Assert.Single(cut.FindAll(".hourly-chart-line--rain"));
    Assert.Equal("true", cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Chart", StringComparison.Ordinal)).GetAttribute("aria-pressed"));

    // Switch to Table view
    cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Table", StringComparison.Ordinal)).Click();

    Assert.Single(cut.FindAll(".hourly-forecast-table"));
    Assert.Empty(cut.FindAll(".hourly-chart-svg"));
    Assert.Equal("true", cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Table", StringComparison.Ordinal)).GetAttribute("aria-pressed"));

    // Switch back to Chart view
    cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Chart", StringComparison.Ordinal)).Click();

    Assert.Empty(cut.FindAll(".hourly-forecast-table"));
    Assert.Single(cut.FindAll(".hourly-chart-svg"));
    Assert.Equal("true", cut.FindAll(".hourly-view-btn").First(b => b.TextContent.Contains("Chart", StringComparison.Ordinal)).GetAttribute("aria-pressed"));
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
    Assert.Equal(2, cut.FindAll(".hourly-chart-dot--temp.is-comfortable").Count);
    Assert.Single(cut.FindAll(".hourly-chart-dot--rain.is-comfortable"));
    Assert.Single(cut.FindAll(".hourly-chart-dot--rain.is-over-comfort"));
    Assert.Single(cut.FindAll("path.hourly-chart-area--temp"));
    Assert.Single(cut.FindAll("path.hourly-chart-area--rain"));

    // Committed onchange within nearby range keeps baseline on-scale and moves it
    var beforeTempY = cut.Find("line.hourly-chart-baseline--temp").GetAttribute("y1");
    cut.Find("#comfort-chart-comfort-temp").Change("29.5");

    Assert.Equal("Comfort ≤ 29.5°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    Assert.Contains("25°C – 27°C", cut.Find(".hourly-chart-readout").TextContent);
    Assert.NotEqual(beforeTempY, cut.Find("line.hourly-chart-baseline--temp").GetAttribute("y1"));

    // Committed onchange far above forecast max pins baseline above without flattening the zoomed axis
    cut.Find("#comfort-chart-comfort-temp").Change("34");
    Assert.Equal("↑ Comfort ≤ 34°C", cut.Find("text.hourly-chart-baseline-label--temp.is-pinned").TextContent);
    Assert.Empty(cut.FindAll("rect.hourly-chart-zone--temp"));

    // Clearing an input restores the previous committed threshold without saving a partial digit
    persisted = null;
    cut.Find("#comfort-chart-comfort-temp").Change("");
    cut.Find("#comfort-chart-comfort-rain").Change("");
    Assert.Null(persisted);
    Assert.Equal("↑ Comfort ≤ 34°C", cut.Find("text.hourly-chart-baseline-label--temp.is-pinned").TextContent);
    Assert.Equal("Comfort ≤ 25%", cut.Find("text.hourly-chart-baseline-label--rain").TextContent);

    // Committing out-of-range values clamps and persists via UpdateWeatherComfortAsync
    cut.Find("#comfort-chart-comfort-temp").Change("99");
    Assert.NotNull(persisted);
    Assert.Equal(WeatherComfortSettings.MaxTemperatureC, persisted!.TemperatureC);
    Assert.Equal("↑ Comfort ≤ 55°C", cut.Find("text.hourly-chart-baseline-label--temp.is-pinned").TextContent);

    cut.Find("#comfort-chart-comfort-rain").Change("140");
    Assert.Equal(WeatherComfortSettings.MaxRainChancePercent, persisted!.RainChancePercent);
    Assert.Equal("↑ Comfort ≤ 100%", cut.Find("text.hourly-chart-baseline-label--rain.is-pinned").TextContent);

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
      Assert.Single(cut.FindAll(".hourly-chart-dot--temp.is-comfortable"));
      Assert.Single(cut.FindAll(".hourly-chart-dot--temp.is-over-comfort"));
    });
  }

  [Fact]
  public void ChartAutoZoomsNarrowRangesWithCleanTicksAndPinsFarBaselines()
  {
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings
      {
        WeatherComfort = new WeatherComfortSettings { TemperatureC = 46.0, RainChancePercent = 50 }
      });

    Services.AddSingleton(userSettings.Object);
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var periods = new[]
    {
      Hour(0, 24.8, 1.0),
      Hour(6, 23.5, 0.96),
      Hour(14, 27.8, 0.98),
      Hour(23, 24.0, 0.88)
    };

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, periods)
      .Add(p => p.ChartLabelId, "zoomed-chart"));

    // Both axes zoom cleanly to narrow data ranges instead of stretching to 46°C or 0%
    var tempTicks = cut.FindAll("text.hourly-chart-axis-label--temp").Select(el => el.TextContent).ToList();
    var rainTicks = cut.FindAll("text.hourly-chart-axis-label--rain").Select(el => el.TextContent).ToList();
    Assert.Equal(["22°", "24°", "26°", "28°", "30°"], tempTicks);
    Assert.Equal(["80%", "85%", "90%", "95%", "100%"], rainTicks);

    // Far-off comfort baselines pin cleanly above/below the plot
    Assert.Equal("↑ Comfort ≤ 46°C", cut.Find("text.hourly-chart-baseline-label--temp.is-pinned").TextContent);
    Assert.Equal("↓ Comfort ≤ 50%", cut.Find("text.hourly-chart-baseline-label--rain.is-pinned").TextContent);

    // All temp dots are comfortable (below 46°C); all rain dots exceed comfort (above 50%)
    Assert.Equal(4, cut.FindAll(".hourly-chart-dot--temp.is-comfortable").Count);
    Assert.Empty(cut.FindAll(".hourly-chart-dot--temp.is-over-comfort"));
    Assert.Equal(4, cut.FindAll(".hourly-chart-dot--rain.is-over-comfort").Count);
    Assert.Empty(cut.FindAll(".hourly-chart-dot--rain.is-comfortable"));
    Assert.Empty(cut.FindAll("rect.hourly-chart-zone--temp"));
    Assert.Single(cut.FindAll("rect.hourly-chart-zone--rain"));
  }

  [Fact]
  public void ChartUsesExpandedPlotGeometryWithNonOverlappingPinnedLabels()
  {
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync())
      .ReturnsAsync(new UserSettings
      {
        WeatherComfort = new WeatherComfortSettings { TemperatureC = 46.0, RainChancePercent = 50 }
      });

    Services.AddSingleton(userSettings.Object);
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(0, 24.0, 0.95), Hour(12, 28.0, 0.90)])
      .Add(p => p.ChartLabelId, "expanded-chart"));

    var svg = cut.Find(".hourly-chart-svg");
    Assert.Equal("0 0 820 340", svg.GetAttribute("viewBox"));

    var gridlines = cut.FindAll("line.hourly-chart-gridline");
    var gridYValues = gridlines
      .Select(line => double.Parse(line.GetAttribute("y1")!, System.Globalization.CultureInfo.InvariantCulture))
      .ToList();
    var plotHeight = gridYValues.Max() - gridYValues.Min();
    Assert.True(plotHeight >= 280, $"Expected expanded plot height >= 280, got {plotHeight}");

    var xLabelY = double.Parse(
      cut.FindAll("text.hourly-chart-axis-label")
        .First(el => !el.ClassList.Contains("hourly-chart-axis-label--temp") && !el.ClassList.Contains("hourly-chart-axis-label--rain"))
        .GetAttribute("y")!,
      System.Globalization.CultureInfo.InvariantCulture);
    var pinnedAboveY = double.Parse(
      cut.Find("text.hourly-chart-baseline-label--temp.is-pinned").GetAttribute("y")!,
      System.Globalization.CultureInfo.InvariantCulture);
    var pinnedBelowY = double.Parse(
      cut.Find("text.hourly-chart-baseline-label--rain.is-pinned").GetAttribute("y")!,
      System.Globalization.CultureInfo.InvariantCulture);

    Assert.InRange(pinnedAboveY, 8, gridYValues.Min() - 4);
    Assert.InRange(pinnedBelowY, xLabelY + 12, 338);
  }

  [Fact]
  public void ChartWideTemperatureSpanExceeding40DegreesStaysInsidePlotBounds()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(0, -5.0, null), Hour(12, 37.0, null)])
      .Add(p => p.ChartLabelId, "wide-span-chart"));

    var dotYs = cut.FindAll(".hourly-chart-dot--temp")
      .Select(el => double.Parse(el.GetAttribute("cy")!, System.Globalization.CultureInfo.InvariantCulture))
      .ToList();

    Assert.Equal(2, dotYs.Count);
    Assert.All(dotYs, y => Assert.InRange(y, HourlyForecastChartLayout.PlotTop, HourlyForecastChartLayout.PlotBottom));
  }

  [Fact]
  public void ChartPreservesLocalComfortEditWhileSignedInSettingsLoadIsInFlight()
  {
    var settingsTcs = new TaskCompletionSource<UserSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync()).Returns(() => settingsTcs.Task);
    userSettings.Setup(s => s.UpdateWeatherComfortAsync(It.IsAny<WeatherComfortSettings>())).Returns(Task.CompletedTask);

    Services.AddSingleton(userSettings.Object);
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));
    Services.AddCascadingValue(_ => new AuthSessionState(new FirebaseUser { Uid = "uid1" }, IsInitialized: true));

    var periods = new[] { Hour(8, 25.0, 0.1), Hour(12, 31.0, 0.4) };
    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, periods)
      .Add(p => p.ChartLabelId, "inflight-chart"));

    // User edits comfort threshold while GetSettingsAsync is still pending, then parent re-renders.
    cut.Find("#inflight-chart-comfort-temp").Change("27.5");
    cut.Render(parameters => parameters
      .Add(p => p.Periods, periods)
      .Add(p => p.ChartLabelId, "inflight-chart"));

    settingsTcs.SetResult(new UserSettings
    {
      WeatherComfort = new WeatherComfortSettings { TemperatureC = 33.0, RainChancePercent = 50 }
    });

    cut.WaitForAssertion(() =>
    {
      Assert.Equal("Comfort ≤ 27.5°C", cut.Find("text.hourly-chart-baseline-label--temp").TextContent);
    });
    userSettings.Verify(s => s.GetSettingsAsync(), Times.Once);
  }

  [Fact]
  public void ChartRendersInterpolatedSunriseAndSunsetLinesAndSkipsOutOfRangeMarkers()
  {
    Services.AddCascadingValue(_ => new LanguageService(new HttpClient()));

    var fullDay = Enumerable.Range(0, 24).Select(h => Hour(h, 26 + h % 4, 0.25)).ToList();
    var sunrise = MalaysiaTime.At(TargetDate.AddHours(7).AddMinutes(15));
    var sunset = MalaysiaTime.At(TargetDate.AddHours(19).AddMinutes(30));

    var cut = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, fullDay)
      .Add(p => p.Sunrise, sunrise)
      .Add(p => p.Sunset, sunset));

    var sunriseLine = cut.Find("line.hourly-chart-sun-line--sunrise");
    var sunsetLine = cut.Find("line.hourly-chart-sun-line--sunset");
    Assert.Equal("Sunrise 07:15", cut.Find("text.hourly-chart-sun-label--sunrise").TextContent);
    Assert.Equal("Sunset 19:30", cut.Find("text.hourly-chart-sun-label--sunset").TextContent);

    var dots = cut.FindAll("circle.hourly-chart-dot--temp");
    var x7 = double.Parse(dots[7].GetAttribute("cx")!, System.Globalization.CultureInfo.InvariantCulture);
    var x8 = double.Parse(dots[8].GetAttribute("cx")!, System.Globalization.CultureInfo.InvariantCulture);
    var x19 = double.Parse(dots[19].GetAttribute("cx")!, System.Globalization.CultureInfo.InvariantCulture);
    var x20 = double.Parse(dots[20].GetAttribute("cx")!, System.Globalization.CultureInfo.InvariantCulture);

    var sunriseX = double.Parse(sunriseLine.GetAttribute("x1")!, System.Globalization.CultureInfo.InvariantCulture);
    var sunsetX = double.Parse(sunsetLine.GetAttribute("x1")!, System.Globalization.CultureInfo.InvariantCulture);

    Assert.InRange(sunriseX, x7 + (x8 - x7) * 0.25 - 0.1, x7 + (x8 - x7) * 0.25 + 0.1);
    Assert.InRange(sunsetX, x19 + (x20 - x19) * 0.5 - 0.1, x19 + (x20 - x19) * 0.5 + 0.1);

    // Updating Sunrise/Sunset without changing Periods updates the markers
    var updatedSunrise = MalaysiaTime.At(TargetDate.AddHours(6).AddMinutes(45));
    cut.Render(parameters => parameters
      .Add(p => p.Periods, fullDay)
      .Add(p => p.Sunrise, updatedSunrise)
      .Add(p => p.Sunset, sunset));

    Assert.Equal("Sunrise 06:45", cut.Find("text.hourly-chart-sun-label--sunrise").TextContent);

    // Out-of-range and null sunrise/sunset are omitted
    var partial = Render<HourlyForecastChart>(parameters => parameters
      .Add(p => p.Periods, [Hour(10, 29.0, 0.2), Hour(14, 32.0, 0.3)])
      .Add(p => p.Sunrise, sunrise)
      .Add(p => p.Sunset, (DateTimeOffset?)null));

    Assert.Empty(partial.FindAll("line.hourly-chart-sun-line"));
  }

  [Fact]
  public void OpenMeteoDialogPassesSelectedDaySunriseAndSunsetToChart()
  {
    var sunrise = MalaysiaTime.At(TargetDate.AddHours(7).AddMinutes(10));
    var sunset = MalaysiaTime.At(TargetDate.AddHours(19).AddMinutes(20));
    var day = Hour(0, 30.0, 0.4) with
    {
      MaxTemperatureC = 32.0,
      MinTemperatureC = 25.0,
      Sunrise = sunrise,
      Sunset = sunset
    };
    var hourly = Enumerable.Range(0, 24).Select(h => Hour(h, 25.0 + h % 6, 0.3)).ToList();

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

    Assert.Equal("Sunrise 07:10", cut.Find("text.hourly-chart-sun-label--sunrise").TextContent);
    Assert.Equal("Sunset 19:20", cut.Find("text.hourly-chart-sun-label--sunset").TextContent);
  }

  [Fact]
  public void OpenMeteoDialogUsesHourlySunriseAndSunsetWhenOpenedFromRealtimeForecast()
  {
    var sunrise = MalaysiaTime.At(TargetDate.AddHours(7).AddMinutes(8));
    var sunset = MalaysiaTime.At(TargetDate.AddHours(19).AddMinutes(16));
    var realtimeSlice = Hour(14, 31.0, 0.5) with
    {
      Label = "Realtime",
      Sunrise = null,
      Sunset = null
    };
    var hourly = Enumerable.Range(0, 24)
      .Select(h => Hour(h, 25.0 + h % 6, 0.3) with { Sunrise = sunrise, Sunset = sunset })
      .ToList();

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
      .Add(p => p.Result, new WeatherProviderResult { Periods = [realtimeSlice] })
      .Add(p => p.FetchOutlook, false));

    cut.Find(".forecast-realtime-button").Click();

    Assert.Contains("Sunrise 07:08", cut.Find(".hourly-forecast-meta").TextContent);
    Assert.Contains("Sunset 19:16", cut.Find(".hourly-forecast-meta").TextContent);
    Assert.Equal("Sunrise 07:08", cut.Find("text.hourly-chart-sun-label--sunrise").TextContent);
    Assert.Equal("Sunset 19:16", cut.Find("text.hourly-chart-sun-label--sunset").TextContent);
  }
}
