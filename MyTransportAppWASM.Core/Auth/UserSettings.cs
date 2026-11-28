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

  public record UserSettings
  {
    public const int MaxFavoriteRoutes = 10;

    public string? Theme { get; set; }
    public string? Language { get; set; }
    public bool? HasSeenWelcome { get; set; }
    public UserLocation? DefaultLocation { get; set; }
    public List<FavoriteRoute>? FavoriteRoutes { get; set; }
  }
}
