using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MyTransportAppWASM.Features.Weather.Components;

public partial class HourlyForecastChart : ComponentBase, IDisposable
{
  private static readonly string ChartViewBox = HourlyForecastChartLayout.ChartViewBox;
  private const double PlotLeft = HourlyForecastChartLayout.PlotLeft;
  private const double PlotRight = HourlyForecastChartLayout.PlotRight;
  private const double PlotTop = HourlyForecastChartLayout.PlotTop;
  private const double PlotBottom = HourlyForecastChartLayout.PlotBottom;
  private const double PlotWidth = HourlyForecastChartLayout.PlotWidth;
  private const double PlotHeight = HourlyForecastChartLayout.PlotHeight;
  private const double PinnedAboveLabelY = HourlyForecastChartLayout.PinnedAboveLabelY;
  private const double PinnedBelowLabelY = HourlyForecastChartLayout.PinnedBelowLabelY;

  [Inject]
  private IServiceProvider Services { get; set; } = default!;

  [CascadingParameter]
  private LanguageService Language { get; set; } = default!;

  [CascadingParameter]
  private AuthSessionState? AuthState { get; set; }

  [Parameter]
  public IReadOnlyList<WeatherTimeSlice> Periods { get; set; } = Array.Empty<WeatherTimeSlice>();

  [Parameter]
  public DateTimeOffset? Sunrise { get; set; }

  [Parameter]
  public DateTimeOffset? Sunset { get; set; }

  [Parameter]
  public string ChartLabelId { get; set; } = "hourly-forecast-chart-label";

  private IUserSettingsService? _userSettings;
  private UserSettingsSubscription? _settingsSubscription;
  private ILogger<HourlyForecastChart>? _logger;
  private IReadOnlyList<WeatherTimeSlice>? lastPeriods;
  private DateTimeOffset? lastSunrise;
  private DateTimeOffset? lastSunset;
  private HourlyForecastChartData _chart = HourlyForecastChartData.Empty;
  private int? selectedIndex;

  private double _comfortTempC = WeatherComfortSettings.DefaultTemperatureC;
  private int _comfortRainPercent = WeatherComfortSettings.DefaultRainChancePercent;
  private string _tempInputText = FormatTempInput(WeatherComfortSettings.DefaultTemperatureC);
  private string _rainInputText = WeatherComfortSettings.DefaultRainChancePercent.ToString(CultureInfo.InvariantCulture);
  private bool _hasLocalEdit;
  private bool _disposed;

  private IReadOnlyList<ChartPoint> points => _chart.Points;
  private IReadOnlyList<YGridTick> yGridTicks => _chart.YGridTicks;
  private IReadOnlyList<SunMarker> sunMarkers => _chart.SunMarkers;
  private string tempPathData => _chart.TempPathData;
  private string rainPathData => _chart.RainPathData;
  private string tempAreaPathData => _chart.TempAreaPathData;
  private string rainAreaPathData => _chart.RainAreaPathData;
  private bool hasTemperatureData => _chart.HasTemperatureData;
  private bool hasRainData => _chart.HasRainData;
  private string? tempSummaryText => _chart.TempSummaryText;
  private string? peakRainText => _chart.PeakRainText;
  private double? tempBaselineY => _chart.TempBaselineY;
  private double? rainBaselineY => _chart.RainBaselineY;
  private BaselinePlacement tempBaselinePlacement => _chart.TempBaselinePlacement;
  private BaselinePlacement rainBaselinePlacement => _chart.RainBaselinePlacement;
  private double? tempExceedZoneHeight => _chart.TempExceedZoneHeight;
  private double? rainExceedZoneHeight => _chart.RainExceedZoneHeight;

  private string TempBaselineInputId => $"{ChartLabelId}-comfort-temp";
  private string RainBaselineInputId => $"{ChartLabelId}-comfort-rain";
  private string TempAreaGradientId => $"{ChartLabelId}-temp-area-grad";
  private string RainAreaGradientId => $"{ChartLabelId}-rain-area-grad";
  private string TempBaselineLabel => $"Comfort ≤ {_comfortTempC.ToString("0.#", CultureInfo.InvariantCulture)}°C";
  private string RainBaselineLabel => $"Comfort ≤ {_comfortRainPercent.ToString(CultureInfo.InvariantCulture)}%";

  private bool IsCustomComfort =>
    Math.Abs(_comfortTempC - WeatherComfortSettings.DefaultTemperatureC) > 0.001
    || _comfortRainPercent != WeatherComfortSettings.DefaultRainChancePercent;

  private ChartPoint? SelectedPoint =>
    selectedIndex is int idx && idx >= 0 && idx < points.Count ? points[idx] : null;

  protected override void OnInitialized()
  {
    _userSettings = Services.GetService<IUserSettingsService>();
    _logger = Services.GetService<ILogger<HourlyForecastChart>>();

    if (_userSettings is not null)
    {
      _settingsSubscription = new UserSettingsSubscription(
        _userSettings,
        HandleUserSettingsChanged,
        _logger,
        "weather comfort settings");
    }
  }

  protected override async Task OnParametersSetAsync()
  {
    if (_disposed) return;

    var periodsChanged = !ReferenceEquals(lastPeriods, Periods);
    if (periodsChanged || lastSunrise != Sunrise || lastSunset != Sunset)
    {
      lastPeriods = Periods;
      lastSunrise = Sunrise;
      lastSunset = Sunset;
      if (periodsChanged)
      {
        selectedIndex = null;
      }
      BuildChart();
    }

    if (_settingsSubscription is not null)
    {
      await _settingsSubscription.EnsureLoadedAsync(
        AuthState,
        onLoaded: settings =>
        {
          if (!_hasLocalEdit)
          {
            ApplyComfortSettings(settings?.WeatherComfort);
          }
        },
        onUserChanged: () => _hasLocalEdit = false);
    }
  }

  private void HandleUserSettingsChanged(UserSettings settings)
  {
    if (_disposed) return;

    _ = InvokeAsync(() =>
    {
      if (_disposed) return;
      ApplyComfortSettings(settings.WeatherComfort);
      StateHasChanged();
    });
  }

  private void ApplyComfortSettings(WeatherComfortSettings? comfort)
  {
    var normalized = WeatherComfortSettings.Normalize(comfort);
    var changed = Math.Abs(_comfortTempC - normalized.TemperatureC) > 0.001
      || _comfortRainPercent != normalized.RainChancePercent;

    _comfortTempC = normalized.TemperatureC;
    _comfortRainPercent = normalized.RainChancePercent;
    _tempInputText = FormatTempInput(_comfortTempC);
    _rainInputText = _comfortRainPercent.ToString(CultureInfo.InvariantCulture);

    if (changed && Periods.Count > 0)
    {
      BuildChart();
    }
  }

  private async Task HandleTempChangeAsync(ChangeEventArgs e)
  {
    _tempInputText = e.Value?.ToString() ?? string.Empty;
    if (!double.TryParse(_tempInputText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
        || !double.IsFinite(parsed))
    {
      _tempInputText = FormatTempInput(_comfortTempC);
      return;
    }

    _comfortTempC = WeatherComfortSettings.NormalizeTemperature(parsed);
    _hasLocalEdit = true;
    _tempInputText = FormatTempInput(_comfortTempC);
    BuildChart();
    await PersistComfortSettingsAsync();
  }

  private async Task HandleRainChangeAsync(ChangeEventArgs e)
  {
    _rainInputText = e.Value?.ToString() ?? string.Empty;
    if (!double.TryParse(_rainInputText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
        || !double.IsFinite(parsed))
    {
      _rainInputText = _comfortRainPercent.ToString(CultureInfo.InvariantCulture);
      return;
    }

    _comfortRainPercent = WeatherComfortSettings.NormalizeRainChance(parsed);
    _hasLocalEdit = true;
    _rainInputText = _comfortRainPercent.ToString(CultureInfo.InvariantCulture);
    BuildChart();
    await PersistComfortSettingsAsync();
  }

  private async Task ResetComfortAsync()
  {
    _hasLocalEdit = true;
    _comfortTempC = WeatherComfortSettings.DefaultTemperatureC;
    _comfortRainPercent = WeatherComfortSettings.DefaultRainChancePercent;
    _tempInputText = FormatTempInput(_comfortTempC);
    _rainInputText = _comfortRainPercent.ToString(CultureInfo.InvariantCulture);
    BuildChart();
    await PersistComfortSettingsAsync();
  }

  private async Task PersistComfortSettingsAsync()
  {
    if (_disposed || _userSettings is null) return;

    try
    {
      await _userSettings.UpdateWeatherComfortAsync(new WeatherComfortSettings
      {
        TemperatureC = _comfortTempC,
        RainChancePercent = _comfortRainPercent
      });
    }
    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or JSException)
    {
      if (!_disposed && ex is JSException && _logger?.IsEnabled(LogLevel.Debug) == true)
      {
        _logger.LogDebug("Could not save weather comfort settings: {Message}", ex.Message);
      }
    }
  }

  private void SelectPoint(int index)
  {
    selectedIndex = selectedIndex == index ? null : index;
  }

  private void HandlePointKeyDown(KeyboardEventArgs e, int index)
  {
    if (e.Key is "Enter" or " ")
    {
      SelectPoint(index);
    }
  }

  private void BuildChart() =>
    _chart = HourlyForecastChartLayout.Build(Periods, _comfortTempC, _comfortRainPercent, Sunrise, Sunset);

  public void Dispose()
  {
    _disposed = true;
    _settingsSubscription?.Dispose();
    GC.SuppressFinalize(this);
  }

  private static string FormatTempInput(double value) =>
    value.ToString("0.#", CultureInfo.InvariantCulture);

  private static double BaselineLabelY(double baselineY) =>
    HourlyForecastChartLayout.BaselineLabelY(baselineY);

  private static string F(double value) =>
    HourlyForecastChartLayout.FormatCoordinate(value);

  private static RenderFragment SvgBaseline(
    string series,
    BaselinePlacement placement,
    double? onScaleY,
    string label,
    bool alignStart) => builder =>
  {
    double lineY;
    double labelY;
    string text;
    bool isPinned;

    switch (placement)
    {
      case BaselinePlacement.OnScale when onScaleY is double y:
        lineY = y;
        labelY = BaselineLabelY(y);
        text = label;
        isPinned = false;
        break;
      case BaselinePlacement.PinnedAbove:
        lineY = PlotTop;
        labelY = PinnedAboveLabelY;
        text = $"↑ {label}";
        isPinned = true;
        break;
      case BaselinePlacement.PinnedBelow:
        lineY = PlotBottom;
        labelY = PinnedBelowLabelY;
        text = $"↓ {label}";
        isPinned = true;
        break;
      default:
        return;
    }

    var lineClass = isPinned
      ? $"hourly-chart-baseline hourly-chart-baseline--{series} is-pinned"
      : $"hourly-chart-baseline hourly-chart-baseline--{series}";
    var labelClass = isPinned
      ? $"hourly-chart-baseline-label hourly-chart-baseline-label--{series} is-pinned"
      : $"hourly-chart-baseline-label hourly-chart-baseline-label--{series}";
    var labelInset = isPinned ? 4 : 6;
    var labelX = alignStart ? PlotLeft + labelInset : PlotRight - labelInset;
    var anchor = alignStart ? "start" : "end";

    builder.OpenElement(0, "line");
    builder.AddAttribute(1, "class", lineClass);
    builder.AddAttribute(2, "x1", F(PlotLeft));
    builder.AddAttribute(3, "y1", F(lineY));
    builder.AddAttribute(4, "x2", F(PlotRight));
    builder.AddAttribute(5, "y2", F(lineY));
    builder.CloseElement();

    SvgText(labelClass, labelX, labelY, anchor, text)(builder);
  };

  private static RenderFragment SvgText(string cssClass, double x, double y, string textAnchor, string content) => builder =>
  {
    builder.OpenElement(0, "text");
    builder.AddAttribute(1, "class", cssClass);
    builder.AddAttribute(2, "x", F(x));
    builder.AddAttribute(3, "y", F(y));
    builder.AddAttribute(4, "text-anchor", textAnchor);
    builder.AddContent(5, content);
    builder.CloseElement();
  };
}
