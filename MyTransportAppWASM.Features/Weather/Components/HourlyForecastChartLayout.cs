using System.Globalization;
using System.Text;

namespace MyTransportAppWASM.Features.Weather.Components;

internal enum BaselinePlacement
{
  None,
  OnScale,
  PinnedAbove,
  PinnedBelow
}

internal sealed record YGridTick(double Y, string? TempLabel, string? RainLabel);

internal sealed record SunMarker(
  string Kind,
  double X,
  double LabelX,
  string TextAnchor,
  string Label);

internal sealed record ChartPoint(
  WeatherTimeSlice Slice,
  double X,
  double? TempY,
  double? RainY,
  bool IsTempOverComfort,
  bool IsRainOverComfort,
  double HitX,
  double HitWidth,
  string TimeLabel,
  bool ShowXLabel,
  string Tooltip,
  string AriaLabel);

internal sealed record HourlyForecastChartData(
  IReadOnlyList<ChartPoint> Points,
  IReadOnlyList<YGridTick> YGridTicks,
  IReadOnlyList<SunMarker> SunMarkers,
  string TempPathData,
  string RainPathData,
  string TempAreaPathData,
  string RainAreaPathData,
  bool HasTemperatureData,
  bool HasRainData,
  string? TempSummaryText,
  string? PeakRainText,
  double? TempBaselineY,
  double? RainBaselineY,
  BaselinePlacement TempBaselinePlacement,
  BaselinePlacement RainBaselinePlacement,
  double? TempExceedZoneHeight,
  double? RainExceedZoneHeight)
{
  public static HourlyForecastChartData Empty { get; } = new(
    Array.Empty<ChartPoint>(),
    Array.Empty<YGridTick>(),
    Array.Empty<SunMarker>(),
    string.Empty,
    string.Empty,
    string.Empty,
    string.Empty,
    false,
    false,
    null,
    null,
    null,
    null,
    BaselinePlacement.None,
    BaselinePlacement.None,
    null,
    null);
}

internal static class HourlyForecastChartLayout
{
  public const double ChartWidth = 820;
  public const double ChartHeight = 340;
  public static readonly string ChartViewBox = FormattableString.Invariant($"0 0 {ChartWidth:0} {ChartHeight:0}");
  public const double PlotLeft = 44;
  public const double PlotRight = ChartWidth - 42;
  public const double PlotTop = 20;
  public const double PlotBottom = ChartHeight - 36;
  public const double PlotWidth = PlotRight - PlotLeft;
  public const double PlotHeight = PlotBottom - PlotTop;
  public const double PinnedAboveLabelY = 12;
  public const double PinnedBelowLabelY = ChartHeight - 5;

  private static readonly double[] TempNiceSteps = [0.2, 0.5, 1.0, 2.0, 3.0, 5.0, 10.0];
  private static readonly double[] RainNiceSteps = [2.0, 5.0, 10.0, 15.0, 20.0, 25.0];

  private readonly record struct AxisScale(double Min, double Max, BaselinePlacement BaselinePlacement);

  public static HourlyForecastChartData Build(
    IReadOnlyList<WeatherTimeSlice> periods,
    double comfortTempC,
    int comfortRainPercent,
    DateTimeOffset? sunrise = null,
    DateTimeOffset? sunset = null)
  {
    var count = periods.Count;
    if (count == 0)
      return HourlyForecastChartData.Empty;

    var hasTemperatureData = false;
    var hasRainData = false;
    var minTemp = double.MaxValue;
    var maxTemp = double.MinValue;
    var minRain = double.MaxValue;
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
        if (pct < minRain) minRain = pct;
        if (pct > maxRain) maxRain = pct;
      }
    }

    if (!hasTemperatureData && !hasRainData)
      return HourlyForecastChartData.Empty;

    AxisScale tempScale = default;
    string? tempSummaryText = null;
    double? tempBaselineY = null;
    var tempBaselinePlacement = BaselinePlacement.None;
    double? tempExceedZoneHeight = null;
    if (hasTemperatureData)
    {
      tempSummaryText = $"{minTemp:0.#}°C – {maxTemp:0.#}°C";
      tempScale = ComputeAxisScale(
        minTemp,
        maxTemp,
        comfortTempC,
        hardMin: null,
        hardMax: null,
        TempNiceSteps,
        minNearbyMargin: 3.0);
      tempBaselinePlacement = tempScale.BaselinePlacement;
      (tempBaselineY, tempExceedZoneHeight) = ComputeBaselineMetrics(tempScale, comfortTempC);
    }

    AxisScale rainScale = default;
    string? peakRainText = null;
    double? rainBaselineY = null;
    var rainBaselinePlacement = BaselinePlacement.None;
    double? rainExceedZoneHeight = null;
    if (hasRainData)
    {
      peakRainText = $"Peak rain {maxRain:0}%";
      rainScale = ComputeAxisScale(
        minRain,
        maxRain,
        comfortRainPercent,
        hardMin: 0.0,
        hardMax: 100.0,
        RainNiceSteps,
        minNearbyMargin: 15.0);
      rainBaselinePlacement = rainScale.BaselinePlacement;
      (rainBaselineY, rainExceedZoneHeight) = ComputeBaselineMetrics(rainScale, comfortRainPercent);
    }

    // 5 horizontal ticks (0%, 25%, 50%, 75%, 100% of plot height)
    const int tickCount = 4;
    var yGridTicks = new List<YGridTick>(tickCount + 1);
    for (var t = 0; t <= tickCount; t++)
    {
      var ratio = (double)t / tickCount;
      var y = PlotBottom - ratio * PlotHeight;
      string? tempLabel = hasTemperatureData
        ? $"{Math.Round(tempScale.Min + ratio * (tempScale.Max - tempScale.Min), 2):0.#}°"
        : null;
      string? rainLabel = hasRainData
        ? $"{Math.Round(rainScale.Min + ratio * (rainScale.Max - rainScale.Min), 0):0}%"
        : null;
      yGridTicks.Add(new YGridTick(y, tempLabel, rainLabel));
    }

    var stepX = count > 1 ? PlotWidth / (count - 1) : 0;
    var hitWidth = count > 1 ? stepX : PlotWidth;
    var labelStep = count <= 8 ? 1 : count <= 14 ? 2 : 3;

    var points = new List<ChartPoint>(count);
    var tempPath = new StringBuilder();
    var rainPath = new StringBuilder();
    var tempAreaSegments = new List<List<(double X, double Y)>>();
    var rainAreaSegments = new List<List<(double X, double Y)>>();
    List<(double X, double Y)>? currentTempSeg = null;
    List<(double X, double Y)>? currentRainSeg = null;

    for (var i = 0; i < count; i++)
    {
      var slice = periods[i];
      var x = count == 1 ? PlotLeft + PlotWidth / 2.0 : PlotLeft + i * stepX;
      var hitX = count == 1 ? PlotLeft : Math.Max(PlotLeft, x - hitWidth / 2.0);
      var actualHitWidth = count == 1
        ? PlotWidth
        : Math.Min(PlotRight, x + hitWidth / 2.0) - hitX;

      double? tempY = null;
      var isTempOverComfort = false;
      if (slice.TemperatureC is double temp)
      {
        isTempOverComfort = temp > comfortTempC + 1e-9;
        var norm = (temp - tempScale.Min) / (tempScale.Max - tempScale.Min);
        tempY = PlotBottom - norm * PlotHeight;
        tempPath.Append(currentTempSeg is not null ? 'L' : 'M')
                .Append(FormatCoordinate(x)).Append(' ').Append(FormatCoordinate(tempY.Value)).Append(' ');
        if (currentTempSeg is null)
        {
          currentTempSeg = [];
          tempAreaSegments.Add(currentTempSeg);
        }
        currentTempSeg.Add((x, tempY.Value));
      }
      else
      {
        currentTempSeg = null;
      }

      double? rainY = null;
      var isRainOverComfort = false;
      if (slice.ProbabilityOfRain is double rain)
      {
        var pct = Math.Clamp(rain * 100.0, 0.0, 100.0);
        isRainOverComfort = pct > comfortRainPercent + 1e-9;
        var norm = (pct - rainScale.Min) / (rainScale.Max - rainScale.Min);
        rainY = PlotBottom - norm * PlotHeight;
        rainPath.Append(currentRainSeg is not null ? 'L' : 'M')
                .Append(FormatCoordinate(x)).Append(' ').Append(FormatCoordinate(rainY.Value)).Append(' ');
        if (currentRainSeg is null)
        {
          currentRainSeg = [];
          rainAreaSegments.Add(currentRainSeg);
        }
        currentRainSeg.Add((x, rainY.Value));
      }
      else
      {
        currentRainSeg = null;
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
        isTempOverComfort,
        isRainOverComfort,
        hitX,
        actualHitWidth,
        timeLabel,
        showXLabel,
        tooltip,
        ariaLabel));
    }

    var sunMarkers = BuildSunMarkers(periods, points, sunrise, sunset);

    return new HourlyForecastChartData(
      points,
      yGridTicks,
      sunMarkers,
      tempPath.ToString().TrimEnd(),
      rainPath.ToString().TrimEnd(),
      BuildAreaPath(tempAreaSegments),
      BuildAreaPath(rainAreaSegments),
      hasTemperatureData,
      hasRainData,
      tempSummaryText,
      peakRainText,
      tempBaselineY,
      rainBaselineY,
      tempBaselinePlacement,
      rainBaselinePlacement,
      tempExceedZoneHeight,
      rainExceedZoneHeight);
  }

  public static double BaselineLabelY(double baselineY) =>
    baselineY < PlotTop + 14 ? baselineY + 12 : baselineY - 5;

  public static string FormatCoordinate(double value) =>
    value.ToString("0.##", CultureInfo.InvariantCulture);

  private static (double? BaselineY, double? ExceedZoneHeight) ComputeBaselineMetrics(AxisScale scale, double baseline)
  {
    if (scale.BaselinePlacement == BaselinePlacement.OnScale)
    {
      var norm = (baseline - scale.Min) / (scale.Max - scale.Min);
      var y = PlotBottom - norm * PlotHeight;
      return (y, Math.Max(0.0, y - PlotTop));
    }

    return scale.BaselinePlacement == BaselinePlacement.PinnedBelow
      ? (null, PlotHeight)
      : (null, null);
  }

  private static AxisScale ComputeAxisScale(
    double dataMin,
    double dataMax,
    double baseline,
    double? hardMin,
    double? hardMax,
    double[] niceSteps,
    double minNearbyMargin)
  {
    const int tickCount = 4;
    var dataSpan = Math.Max(0.0, dataMax - dataMin);

    // Keep the Y-axis zoomed to the forecast series unless the comfort threshold
    // sits near or within the series range; otherwise pin it at the plot edge.
    var nearbyMargin = Math.Max(minNearbyMargin, dataSpan * 0.75);
    var includeBaseline = baseline >= dataMin - nearbyMargin && baseline <= dataMax + nearbyMargin;

    var targetMin = includeBaseline ? Math.Min(dataMin, baseline) : dataMin;
    var targetMax = includeBaseline ? Math.Max(dataMax, baseline) : dataMax;

    var targetSpan = targetMax - targetMin;
    var pad = targetSpan > 0 ? Math.Max(niceSteps[0] * 0.5, targetSpan * 0.08) : niceSteps[0] * 2;
    var paddedMin = targetMin - pad;
    var paddedMax = targetMax + pad;
    if (hardMin.HasValue) paddedMin = Math.Max(hardMin.Value, paddedMin);
    if (hardMax.HasValue) paddedMax = Math.Min(hardMax.Value, paddedMax);

    var axisMin = paddedMin;
    var axisMax = paddedMax;
    var found = false;

    foreach (var step in niceSteps)
    {
      var totalSpan = step * tickCount;
      double candidateMin;

      if (hardMin.HasValue && hardMax.HasValue && totalSpan >= hardMax.Value - hardMin.Value)
      {
        candidateMin = hardMin.Value;
      }
      else
      {
        var idealMin = (targetMin + targetMax - totalSpan) / 2.0;
        candidateMin = Math.Round(idealMin / step, MidpointRounding.AwayFromZero) * step;

        if (candidateMin > targetMin)
          candidateMin = Math.Floor(targetMin / step) * step;
        if (candidateMin + totalSpan < targetMax)
          candidateMin = Math.Ceiling((targetMax - totalSpan) / step) * step;

        if (hardMin.HasValue && candidateMin < hardMin.Value)
          candidateMin = hardMin.Value;
        if (hardMax.HasValue && candidateMin + totalSpan > hardMax.Value)
          candidateMin = Math.Max(hardMin ?? double.MinValue, hardMax.Value - totalSpan);
      }

      var candidateMax = candidateMin + totalSpan;
      var coversTarget = candidateMin <= targetMin + 1e-9 && candidateMax >= targetMax - 1e-9;
      var coversPaddedMin = candidateMin <= paddedMin + 1e-9
        || (hardMin.HasValue && Math.Abs(candidateMin - hardMin.Value) < 1e-9);
      var coversPaddedMax = candidateMax >= paddedMax - 1e-9
        || (hardMax.HasValue && Math.Abs(candidateMax - hardMax.Value) < 1e-9);

      if (coversTarget && ((coversPaddedMin && coversPaddedMax) || step == niceSteps[^1]))
      {
        axisMin = Math.Round(candidateMin, 4);
        axisMax = Math.Round(candidateMax, 4);
        found = true;
        break;
      }
    }

    if (!found)
    {
      var rawStep = Math.Max(niceSteps[^1], (paddedMax - paddedMin) / tickCount);
      var fallbackStep = Math.Ceiling(rawStep / 5.0) * 5.0;
      axisMin = Math.Round(Math.Floor(targetMin / fallbackStep) * fallbackStep, 4);
      axisMax = Math.Round(axisMin + fallbackStep * tickCount, 4);
      if (axisMax < targetMax - 1e-9)
      {
        fallbackStep = Math.Ceiling((targetMax - axisMin) / tickCount / 5.0) * 5.0;
        axisMax = Math.Round(axisMin + fallbackStep * tickCount, 4);
      }
    }

    var baselinePlacement = baseline > axisMax + 1e-9
      ? BaselinePlacement.PinnedAbove
      : baseline < axisMin - 1e-9
        ? BaselinePlacement.PinnedBelow
        : BaselinePlacement.OnScale;

    return new AxisScale(axisMin, axisMax, baselinePlacement);
  }

  private static List<SunMarker> BuildSunMarkers(
    IReadOnlyList<WeatherTimeSlice> periods,
    IReadOnlyList<ChartPoint> points,
    DateTimeOffset? sunrise,
    DateTimeOffset? sunset)
  {
    var markers = new List<SunMarker>(2);
    TryAddSunMarker(markers, periods, points, sunrise, "sunrise", "Sunrise", preferStart: true);
    TryAddSunMarker(markers, periods, points, sunset, "sunset", "Sunset", preferStart: false);
    return markers;
  }

  private static void TryAddSunMarker(
    List<SunMarker> markers,
    IReadOnlyList<WeatherTimeSlice> periods,
    IReadOnlyList<ChartPoint> points,
    DateTimeOffset? eventTime,
    string kind,
    string labelPrefix,
    bool preferStart)
  {
    if (eventTime is not DateTimeOffset timestamp)
      return;

    var x = TryComputeEventX(periods, points, timestamp);
    if (x is not double markerX)
      return;

    const double edgePadding = 84;
    var alignStart = preferStart
      ? markerX <= PlotRight - edgePadding
      : markerX < PlotLeft + edgePadding;
    var labelX = alignStart ? markerX + 5 : markerX - 5;
    var anchor = alignStart ? "start" : "end";
    var timeText = MalaysiaTime.Convert(timestamp).ToString("HH:mm", CultureInfo.InvariantCulture);

    markers.Add(new SunMarker(kind, markerX, labelX, anchor, $"{labelPrefix} {timeText}"));
  }

  private static double? TryComputeEventX(
    IReadOnlyList<WeatherTimeSlice> periods,
    IReadOnlyList<ChartPoint> points,
    DateTimeOffset eventTime)
  {
    if (periods.Count == 0 || points.Count != periods.Count)
      return null;

    if (periods.Count == 1)
      return eventTime == periods[0].Time ? points[0].X : null;

    for (var i = 0; i < periods.Count - 1; i++)
    {
      var t0 = periods[i].Time;
      var t1 = periods[i + 1].Time;
      if (t1 > t0 && eventTime >= t0 && eventTime <= t1)
      {
        var ratio = (eventTime - t0).TotalMilliseconds / (t1 - t0).TotalMilliseconds;
        return points[i].X + ratio * (points[i + 1].X - points[i].X);
      }
    }

    return null;
  }

  private static string BuildAreaPath(List<List<(double X, double Y)>> segments)
  {
    var sb = new StringBuilder();
    foreach (var segment in segments)
    {
      if (segment.Count < 2) continue;

      sb.Append('M').Append(FormatCoordinate(segment[0].X)).Append(' ').Append(FormatCoordinate(PlotBottom)).Append(' ');
      foreach (var (x, y) in segment)
      {
        sb.Append('L').Append(FormatCoordinate(x)).Append(' ').Append(FormatCoordinate(y)).Append(' ');
      }
      sb.Append('L').Append(FormatCoordinate(segment[^1].X)).Append(' ').Append(FormatCoordinate(PlotBottom)).Append(" Z ");
    }

    return sb.ToString().TrimEnd();
  }
}
