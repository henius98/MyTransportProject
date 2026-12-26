using System.Globalization;
using System.Text;

namespace MyTransportAppWASM.Features.Weather.Components;

internal sealed record YGridTick(double Y, string? TempLabel, string? RainLabel);

internal sealed record ChartPoint(
  WeatherTimeSlice Slice,
  double X,
  double? TempY,
  double? RainY,
  double HitX,
  double HitWidth,
  string TimeLabel,
  bool ShowXLabel,
  string Tooltip,
  string AriaLabel);

internal sealed record HourlyForecastChartData(
  IReadOnlyList<ChartPoint> Points,
  IReadOnlyList<YGridTick> YGridTicks,
  string TempPathData,
  string RainPathData,
  bool HasTemperatureData,
  bool HasRainData,
  string? TempSummaryText,
  string? PeakRainText,
  double? TempBaselineY,
  double? RainBaselineY)
{
  public static HourlyForecastChartData Empty { get; } = new(
    Array.Empty<ChartPoint>(),
    Array.Empty<YGridTick>(),
    string.Empty,
    string.Empty,
    false,
    false,
    null,
    null,
    null,
    null);
}

internal static class HourlyForecastChartLayout
{
  public const double PlotLeft = 48;
  public const double PlotRight = 632;
  public const double PlotTop = 18;
  public const double PlotBottom = 222;
  public const double PlotWidth = PlotRight - PlotLeft;
  public const double PlotHeight = PlotBottom - PlotTop;

  public static HourlyForecastChartData Build(
    IReadOnlyList<WeatherTimeSlice> periods,
    double comfortTempC,
    int comfortRainPercent)
  {
    var count = periods.Count;
    if (count == 0)
      return HourlyForecastChartData.Empty;

    var hasTemperatureData = false;
    var hasRainData = false;
    var minTemp = double.MaxValue;
    var maxTemp = double.MinValue;
    var maxRain = double.MinValue;

    for (var i = 0; i < count; i++)
    {
      var p = periods[i];
      if (p.TemperatureC is double t)
      {
        hasTemperatureData = true;
        if (t < minTemp) minTemp = t;
        if (t > maxTemp) maxTemp = t;
      }

      if (p.ProbabilityOfRain is double r)
      {
        hasRainData = true;
        var pct = Math.Clamp(r * 100.0, 0.0, 100.0);
        if (pct > maxRain) maxRain = pct;
      }
    }

    if (!hasTemperatureData && !hasRainData)
      return HourlyForecastChartData.Empty;

    double tempAxisMin = 0;
    double tempAxisMax = 40;
    string? tempSummaryText = null;
    double? tempBaselineY = null;
    if (hasTemperatureData)
    {
      tempSummaryText = $"{minTemp:0.#}°C – {maxTemp:0.#}°C";
      var axisMinSource = Math.Min(minTemp, comfortTempC);
      var axisMaxSource = Math.Max(maxTemp, comfortTempC);
      tempAxisMin = Math.Floor(axisMinSource) - 1;
      tempAxisMax = Math.Ceiling(axisMaxSource) + 1;
      if (tempAxisMax - tempAxisMin < 2)
      {
        tempAxisMin -= 1;
        tempAxisMax += 1;
      }

      var tempBaselineNorm = (comfortTempC - tempAxisMin) / (tempAxisMax - tempAxisMin);
      tempBaselineY = PlotBottom - tempBaselineNorm * PlotHeight;
    }

    string? peakRainText = null;
    double? rainBaselineY = null;
    if (hasRainData)
    {
      peakRainText = $"Peak rain {maxRain:0}%";
      var rainBaselineNorm = Math.Clamp(comfortRainPercent, 0, 100) / 100.0;
      rainBaselineY = PlotBottom - rainBaselineNorm * PlotHeight;
    }

    // 5 horizontal ticks (0%, 25%, 50%, 75%, 100% of plot height)
    const int tickCount = 4;
    var yGridTicks = new List<YGridTick>(tickCount + 1);
    for (var t = 0; t <= tickCount; t++)
    {
      var ratio = (double)t / tickCount;
      var y = PlotBottom - ratio * PlotHeight;
      string? tempLabel = hasTemperatureData
        ? $"{tempAxisMin + ratio * (tempAxisMax - tempAxisMin):0.#}°"
        : null;
      string? rainLabel = hasRainData && (t == 0 || t == 2 || t == 4)
        ? $"{ratio * 100:0}%"
        : null;
      yGridTicks.Add(new YGridTick(y, tempLabel, rainLabel));
    }

    var stepX = count > 1 ? PlotWidth / (count - 1) : 0;
    var hitWidth = count > 1 ? stepX : PlotWidth;
    var labelStep = count <= 8 ? 1 : count <= 14 ? 2 : 3;

    var points = new List<ChartPoint>(count);
    var tempPath = new StringBuilder();
    var rainPath = new StringBuilder();
    var tempOpen = false;
    var rainOpen = false;

    for (var i = 0; i < count; i++)
    {
      var slice = periods[i];
      var x = count == 1 ? PlotLeft + PlotWidth / 2.0 : PlotLeft + i * stepX;
      var hitX = count == 1 ? PlotLeft : Math.Max(PlotLeft, x - hitWidth / 2.0);
      var actualHitWidth = count == 1
        ? PlotWidth
        : Math.Min(PlotRight, x + hitWidth / 2.0) - hitX;

      double? tempY = null;
      if (slice.TemperatureC is double temp)
      {
        var norm = (temp - tempAxisMin) / (tempAxisMax - tempAxisMin);
        tempY = PlotBottom - norm * PlotHeight;
        tempPath.Append(tempOpen ? 'L' : 'M')
                .Append(FormatCoordinate(x)).Append(' ').Append(FormatCoordinate(tempY.Value)).Append(' ');
        tempOpen = true;
      }
      else
      {
        tempOpen = false;
      }

      double? rainY = null;
      if (slice.ProbabilityOfRain is double rain)
      {
        var norm = Math.Clamp(rain, 0.0, 1.0);
        rainY = PlotBottom - norm * PlotHeight;
        rainPath.Append(rainOpen ? 'L' : 'M')
                .Append(FormatCoordinate(x)).Append(' ').Append(FormatCoordinate(rainY.Value)).Append(' ');
        rainOpen = true;
      }
      else
      {
        rainOpen = false;
      }

      var timeLabel = MalaysiaTime.Convert(slice.Time).ToString("HH:mm", CultureInfo.InvariantCulture);
      var showXLabel = i % labelStep == 0;

      var tempText = slice.TemperatureC.HasValue ? $"{slice.TemperatureC:0.#}°C" : "-";
      var rainText = slice.ProbabilityOfRain.HasValue ? $"{slice.ProbabilityOfRain * 100:0}%" : "-";
      var precipText = slice.PrecipitationMm.HasValue ? $"{slice.PrecipitationMm:0.#} mm" : "-";
      var tooltip = $"{timeLabel} · {tempText} · Rain {rainText} · {precipText}";
      var ariaLabel = $"{timeLabel}, temperature {tempText}, rain chance {rainText}, precipitation {precipText}";

      points.Add(new ChartPoint(
        slice,
        x,
        tempY,
        rainY,
        hitX,
        actualHitWidth,
        timeLabel,
        showXLabel,
        tooltip,
        ariaLabel));
    }

    return new HourlyForecastChartData(
      points,
      yGridTicks,
      tempPath.ToString().TrimEnd(),
      rainPath.ToString().TrimEnd(),
      hasTemperatureData,
      hasRainData,
      tempSummaryText,
      peakRainText,
      tempBaselineY,
      rainBaselineY);
  }

  public static double BaselineLabelY(double baselineY) =>
    baselineY < PlotTop + 14 ? baselineY + 12 : baselineY - 5;

  public static string FormatCoordinate(double value) =>
    value.ToString("0.##", CultureInfo.InvariantCulture);
}
