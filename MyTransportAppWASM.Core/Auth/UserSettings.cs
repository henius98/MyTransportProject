namespace MyTransportAppWASM.Core.Auth
{
  public record UserLocation
  {
    public double Latitude { get; set; }
    public double Longitude { get; set; }
  }

  public record FavoriteRoute
  {
    public const int MaxIdLength = 128;
    public const int MaxPlaceLength = 300;
    public const int MaxDetailLength = 200;

    public string Id { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public string TravelMode { get; set; } = "TRANSIT";
    public string? LineSummary { get; set; }
    public string? BoardingStop { get; set; }
  }

  public record FavoritePlace
  {
    public const int MaxIdLength = 128;
    public const int MaxLabelLength = 60;
    public const int MaxAddressLength = 300;

    public const string KindHome = "home";
    public const string KindWork = "work";
    public const string KindCustom = "custom";

    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = KindCustom;
    public string Label { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
  }

  public record WeatherComfortSettings
  {
    public const double DefaultTemperatureC = 30.0;
    public const int DefaultRainChancePercent = 30;
    public const double MinTemperatureC = -20.0;
    public const double MaxTemperatureC = 55.0;
    public const int MinRainChancePercent = 0;
    public const int MaxRainChancePercent = 100;

    public double TemperatureC { get; set; } = DefaultTemperatureC;
    public int RainChancePercent { get; set; } = DefaultRainChancePercent;

    public static double NormalizeTemperature(double value) =>
      double.IsFinite(value)
        ? Math.Round(
            Math.Clamp(value, MinTemperatureC, MaxTemperatureC),
            1,
            MidpointRounding.AwayFromZero)
        : DefaultTemperatureC;

    public static int NormalizeRainChance(double value) =>
      double.IsFinite(value)
        ? (int)Math.Round(
            Math.Clamp(value, MinRainChancePercent, MaxRainChancePercent),
            MidpointRounding.AwayFromZero)
        : DefaultRainChancePercent;

    public static WeatherComfortSettings Normalize(WeatherComfortSettings? value)
    {
      if (value is null) return new WeatherComfortSettings();

      return new WeatherComfortSettings
      {
        TemperatureC = NormalizeTemperature(value.TemperatureC),
        RainChancePercent = NormalizeRainChance(value.RainChancePercent)
      };
    }
  }

  public record UserSettings
  {
    public const int MaxFavoriteRoutes = 10;
    public const int MaxFavoritePlaces = 10;

    public string? Theme { get; set; }
    public string? Language { get; set; }
    public bool? HasSeenWelcome { get; set; }
    public UserLocation? DefaultLocation { get; set; }
    public List<FavoriteRoute>? FavoriteRoutes { get; set; }
    public List<FavoritePlace>? FavoritePlaces { get; set; }
    public WeatherComfortSettings? WeatherComfort { get; set; }

    internal static string? NormalizeText(string? value, int maxLength)
    {
      if (string.IsNullOrWhiteSpace(value)) return null;
      var trimmed = value.Trim();
      return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
  }
}
