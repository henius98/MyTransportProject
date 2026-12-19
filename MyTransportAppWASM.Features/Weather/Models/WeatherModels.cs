
namespace MyTransportAppWASM.Features.Weather.Models
{
  public static class WeatherForecastLimits
  {
    public const int OpenMeteoForecastDays = 16;
  }

  public enum WeatherBadgeTone
  {
    Muted,
    Live,
    Error
  }

  public record WeatherQuery
  {
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string? PlaceName { get; set; }
    public string? LocationId { get; set; }
    public string? PendingSearchText { get; set; }
    public DateTimeOffset? Departure { get; set; }
    public DateTimeOffset? Return { get; set; }

    internal void ApplyPlace(PlaceSuggestion suggestion)
    {
      PlaceName = suggestion.Name;
      Latitude = suggestion.Lat;
      Longitude = suggestion.Lng;
      PendingSearchText = null;
      LocationId = string.IsNullOrWhiteSpace(suggestion.LocationId) ? null : suggestion.LocationId.Trim();
    }
  }

  public record WeatherTimeSlice
  {
    public string Label { get; init; } = string.Empty;
    public DateTimeOffset Time { get; init; }
    public double? TemperatureC { get; init; }
    public double? MinTemperatureC { get; init; }
    public double? MaxTemperatureC { get; init; }
    public double? PrecipitationMm { get; init; }
    public double? ProbabilityOfRain { get; init; }
    public string? Wind { get; init; }
    public double? UvIndex { get; init; }
    public DateTimeOffset? Sunrise { get; init; }
    public DateTimeOffset? Sunset { get; init; }
    public string? Summary { get; init; }
    public string? Icon { get; init; }
    public bool IsPlaceholder { get; init; }
    internal double? AreaLatitude { get; init; }
    internal double? AreaLongitude { get; init; }
  }

  public record SingaporeNeaAreaForecast(
    string AreaName,
    double Latitude,
    double Longitude,
    WeatherTimeSlice Slice);

  public record WeatherProviderResult
  {
    public string Provider { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public WeatherBadgeTone Tone { get; init; } = WeatherBadgeTone.Muted;
    public bool IsCached { get; init; }
    public DateTimeOffset RetrievedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<WeatherTimeSlice> Periods { get; init; } = Array.Empty<WeatherTimeSlice>();
    public Uri? Endpoint { get; init; }
  }

  public record WeatherPlanResult
  {
    public required WeatherQuery Query { get; init; }
    public required IReadOnlyList<WeatherProviderResult> Realtime { get; init; }
    public required IReadOnlyList<WeatherProviderResult> Outlooks { get; init; }
    public string? ValidationError { get; init; }
    public bool IsValid => string.IsNullOrEmpty(ValidationError);

    public WeatherProviderResult? GetRealtime(string provider) =>
      Realtime.FirstOrDefault(r => string.Equals(r.Provider, provider, StringComparison.OrdinalIgnoreCase));

    public WeatherProviderResult? GetOutlook(string provider) =>
      Outlooks.FirstOrDefault(o => string.Equals(o.Provider, provider, StringComparison.OrdinalIgnoreCase));
  }

  public record WeatherProviderOptions
  {
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public bool Enabled { get; set; }
  }

  public record MetMalaysiaWeatherProviderOptions : WeatherProviderOptions
  {
    public string Endpoints { get; set; } = string.Empty;
  }

  public record KeyedWeatherProviderOptions : WeatherProviderOptions
  {
    public Dictionary<string, string> Endpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
  }

  public sealed class WeatherOptions
  {
    public MetMalaysiaWeatherProviderOptions MetMalaysia { get; set; } = new();
    public KeyedWeatherProviderOptions OpenMeteo { get; set; } = new();
    public KeyedWeatherProviderOptions SingaporeNEA { get; set; } = new();
  }
}
