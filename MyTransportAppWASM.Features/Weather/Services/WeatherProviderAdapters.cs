using System.Globalization;
using System.Text.Json;

namespace MyTransportAppWASM.Features.Weather.Services;

internal interface IWeatherProviderAdapter
{
  string Name { get; }
  WeatherProviderOptions Options { get; }
  ApiKeyProvider? KeyProvider => null;
  int OutlookMaxDays { get; }
  bool IsEligible(WeatherQuery query);
  Uri BuildEndpoint(WeatherQuery query, bool isOutlook);
  void ApplyAuthentication(HttpRequestMessage request, string? apiKey)
  {
    if (!string.IsNullOrWhiteSpace(apiKey))
    {
      request.Headers.TryAddWithoutValidation("Authorization", apiKey);
    }
  }
  IReadOnlyList<WeatherTimeSlice> ParseSlices(JsonDocument document, IReadOnlyList<WeatherTimeSlice> fallback, string label);
  IReadOnlyList<WeatherTimeSlice> SelectRealtimeSlices(IReadOnlyList<WeatherTimeSlice> periods, WeatherQuery query)
  {
    if (periods.Count <= 1) return periods;
    var now = MalaysiaTime.Now;
    var closest = periods.MinBy(p => Math.Abs((p.Time - now).Ticks));
    return closest is not null ? [closest] : periods;
  }
}

internal static class WeatherProviderTemplates
{
  public static string ResolveName(WeatherProviderOptions options, string defaultName) =>
    string.IsNullOrWhiteSpace(options.Name) ? defaultName : options.Name;

  public static string GetEndpointTemplate(KeyedWeatherProviderOptions options, string endpointKey) =>
    options.BaseUrl + (options.Endpoints.TryGetValue(endpointKey, out var path) ? path : string.Empty);

  public static string ModeKey(bool isOutlook) => isOutlook ? "Outlook" : "Realtime";

  public static string ApplyCommonPlaceholders(
    string template,
    WeatherProviderOptions options,
    WeatherQuery? query = null)
  {
    if (query is not null)
    {
      template = template
        .Replace("{lat}", query.Latitude.ToString("F4", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{lon}", query.Longitude.ToString("F4", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    if (!string.IsNullOrWhiteSpace(options.ApiKey))
    {
      template = template
        .Replace("{key}", options.ApiKey, StringComparison.OrdinalIgnoreCase)
        .Replace("{apiKey}", options.ApiKey, StringComparison.OrdinalIgnoreCase);
    }

    return template;
  }
}

internal sealed class MetMalaysiaWeatherAdapter(MetMalaysiaWeatherProviderOptions options) : IWeatherProviderAdapter
{
  public string Name { get; } = WeatherProviderTemplates.ResolveName(options, "MetMalaysia");
  public WeatherProviderOptions Options => options;
  public ApiKeyProvider? KeyProvider => ApiKeyProvider.MetMalaysia;
  public int OutlookMaxDays => 14;

  public void ApplyAuthentication(HttpRequestMessage request, string? apiKey)
  {
    var trimmed = apiKey?.Trim();
    if (string.IsNullOrEmpty(trimmed)) return;

    // Preserve explicit scheme prefixes (e.g. "Token ...", "METToken ...", "Bearer ...").
    if (trimmed.Contains(' '))
    {
      request.Headers.TryAddWithoutValidation("Authorization", trimmed);
      return;
    }

    var scheme = options.BaseUrl.Contains("api.met.gov.my", StringComparison.OrdinalIgnoreCase)
      ? "METToken"
      : "Token";
    request.Headers.TryAddWithoutValidation("Authorization", $"{scheme} {trimmed}");
  }

  public bool IsEligible(WeatherQuery query) =>
    options.Enabled && !string.IsNullOrWhiteSpace(query.LocationId);

  public Uri BuildEndpoint(WeatherQuery query, bool isOutlook)
  {
    var template = options.BaseUrl + options.Endpoints;

    if (template.Contains("{location_id}", StringComparison.OrdinalIgnoreCase))
    {
      var locId = !string.IsNullOrWhiteSpace(query.LocationId) ? query.LocationId : "Ds058";
      template = template.Replace("{location_id}", Uri.EscapeDataString(locId), StringComparison.OrdinalIgnoreCase);
    }

    if (template.Contains("{date_start}", StringComparison.OrdinalIgnoreCase) ||
        template.Contains("{date_end}", StringComparison.OrdinalIgnoreCase))
    {
      var currentMalaysiaTime = MalaysiaTime.Now;
      var start = isOutlook ? query.Departure ?? currentMalaysiaTime : currentMalaysiaTime;
      var end = isOutlook ? query.Return ?? start.AddDays(7) : currentMalaysiaTime;
      template = template.Replace("{date_start}", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
      template = template.Replace("{date_end}", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    return new Uri(WeatherProviderTemplates.ApplyCommonPlaceholders(template, options), UriKind.Absolute);
  }

  public IReadOnlyList<WeatherTimeSlice> ParseSlices(JsonDocument document, IReadOnlyList<WeatherTimeSlice> fallback, string label) =>
    WeatherShaper.ShapeForecastArray(document.RootElement, label)
    ?? WeatherShaper.ExtractSingleSlice(document.RootElement, fallback, label);
}

internal sealed class OpenMeteoWeatherAdapter(KeyedWeatherProviderOptions options) : IWeatherProviderAdapter
{
  public string Name { get; } = WeatherProviderTemplates.ResolveName(options, "Open-Meteo");
  public WeatherProviderOptions Options => options;
  public int OutlookMaxDays => WeatherForecastLimits.OpenMeteoForecastDays;

  public bool IsEligible(WeatherQuery query) => options.Enabled;

  public Uri BuildEndpoint(WeatherQuery query, bool isOutlook) =>
    BuildOpenMeteoUri(WeatherProviderTemplates.GetEndpointTemplate(options, WeatherProviderTemplates.ModeKey(isOutlook)), query);

  public IReadOnlyList<WeatherTimeSlice> ParseSlices(JsonDocument document, IReadOnlyList<WeatherTimeSlice> fallback, string label) =>
    WeatherShaper.ShapeParallelArrays(document.RootElement, label) ?? fallback;

  public bool TryBuildNextHoursEndpoint(WeatherQuery query, int forecastHours, out Uri? uri)
  {
    if (!options.Endpoints.TryGetValue("Realtime", out var realtimePath))
    {
      uri = null;
      return false;
    }

    var clampedHours = Math.Clamp(forecastHours, 1, 24);
    var template = (options.BaseUrl + realtimePath)
      .Replace("{forecast_hours}", clampedHours.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    uri = BuildOpenMeteoUri(template, query);
    return true;
  }

  public bool TryBuildHourlyEndpoint(WeatherQuery query, DateTime date, out Uri? uri)
  {
    if (!options.Endpoints.TryGetValue("Hourly", out var hourlyPath))
    {
      uri = null;
      return false;
    }

    var template = (options.BaseUrl + hourlyPath)
      .Replace("{date}", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
      .Replace("{timezone}", Uri.EscapeDataString(MalaysiaTime.IanaTimeZone), StringComparison.OrdinalIgnoreCase);
    uri = BuildOpenMeteoUri(template, query);
    return true;
  }

  private Uri BuildOpenMeteoUri(string template, WeatherQuery query)
  {
    var formatted = WeatherProviderTemplates.ApplyCommonPlaceholders(template, options, query);

    if (formatted.Contains("{forecast_hours}", StringComparison.OrdinalIgnoreCase))
    {
      // Default to 4 hours so GetPlanAsync and GetNextHoursForecastAsync share one HTTP call and cache entry.
      formatted = formatted.Replace("{forecast_hours}", "4", StringComparison.OrdinalIgnoreCase);
    }

    if (formatted.Contains("{forecast_days}", StringComparison.OrdinalIgnoreCase))
    {
      var days = 7;
      if (query.Return.HasValue)
      {
        var timeSpan = MalaysiaTime.Convert(query.Return.Value).Date - MalaysiaTime.Today;
        days = Math.Max(1, Math.Min(WeatherForecastLimits.OpenMeteoForecastDays, timeSpan.Days + 2));
      }
      formatted = formatted.Replace("{forecast_days}", days.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    return new Uri(formatted, UriKind.Absolute);
  }
}

internal sealed class SingaporeNeaWeatherAdapter(KeyedWeatherProviderOptions options) : IWeatherProviderAdapter
{
  public string Name { get; } = WeatherProviderTemplates.ResolveName(options, "Singapore NEA");
  public WeatherProviderOptions Options => options;
  public ApiKeyProvider? KeyProvider => ApiKeyProvider.SingaporeNea;
  public int OutlookMaxDays => 4;

  public void ApplyAuthentication(HttpRequestMessage request, string? apiKey)
  {
    var trimmed = apiKey?.Trim();
    if (!string.IsNullOrEmpty(trimmed))
    {
      request.Headers.TryAddWithoutValidation("x-api-key", trimmed);
    }
  }

  public bool IsEligible(WeatherQuery query) =>
    options.Enabled && IsNearSingapore(query.Latitude, query.Longitude);

  public Uri BuildEndpoint(WeatherQuery query, bool isOutlook)
  {
    var formatted = WeatherProviderTemplates.ApplyCommonPlaceholders(
      WeatherProviderTemplates.GetEndpointTemplate(options, WeatherProviderTemplates.ModeKey(isOutlook)),
      options,
      query);
    return new Uri(formatted, UriKind.Absolute);
  }

  public IReadOnlyList<WeatherTimeSlice> ParseSlices(JsonDocument document, IReadOnlyList<WeatherTimeSlice> fallback, string label)
  {
    if (string.Equals(label, "Realtime", StringComparison.OrdinalIgnoreCase))
    {
      var slices = WeatherShaper.ShapeSingaporeNeaAreaSlices(document.RootElement, label);
      if (slices.Count > 0)
      {
        return slices;
      }
    }

    return WeatherShaper.ExtractSingleSlice(document.RootElement, fallback, label);
  }

  public IReadOnlyList<WeatherTimeSlice> SelectRealtimeSlices(IReadOnlyList<WeatherTimeSlice> periods, WeatherQuery query) =>
    WeatherShaper.SelectNearestAreaSlice(periods, query.Latitude, query.Longitude);

  public static bool IsNearSingapore(double lat, double lon) =>
    lat >= 1.15 && lat <= 1.50 && lon >= 103.55 && lon <= 104.15;
}
