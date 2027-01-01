using System.Globalization;

namespace MyTransportAppWASM.Core.Models
{
  internal static class AppOptionsBinder
  {
    public static CacheExpirationOptions BindCacheExpirationOptions(IConfigurationSection section)
    {
      var weather = section.GetSection("Weather");
      var map = section.GetSection("Map");
      return new CacheExpirationOptions
      {
        Weather = new WeatherCacheExpirationOptions
        {
          LiveSeconds = ParsePositiveInt(weather["LiveSeconds"], 600),
          OutlookSeconds = ParsePositiveInt(weather["OutlookSeconds"], 10800),
          FallbackSeconds = ParsePositiveInt(weather["FallbackSeconds"], 30)
        },
        Map = new MapCacheExpirationOptions
        {
          GeolocationSeconds = ParsePositiveInt(map["GeolocationSeconds"], 60),
          StaticDataResetHour = Math.Clamp(
            ParseInt(map["StaticDataResetHour"], MapCacheExpirationOptions.DefaultStaticDataResetHour),
            0,
            23)
        }
      };
    }

    public static DefaultLocationOptions BindDefaultLocationOptions(IConfigurationSection section) => new()
    {
      Latitude = ParseNullableDouble(section["Latitude"]),
      Longitude = ParseNullableDouble(section["Longitude"])
    };

    public static UserSettingsOptions BindUserSettingsOptions(IConfigurationSection section)
    {
      var defaults = UserSettingsOptions.Default;
      return new UserSettingsOptions
      {
        MaxFavoriteRoutes = ParsePositiveInt(section["MaxFavoriteRoutes"], defaults.MaxFavoriteRoutes),
        MaxFavoritePlaces = ParsePositiveInt(section["MaxFavoritePlaces"], defaults.MaxFavoritePlaces),
        MaxApiKeysPerProvider = Math.Clamp(
          ParsePositiveInt(section["MaxApiKeysPerProvider"], defaults.MaxApiKeysPerProvider),
          1,
          ApiKeyRotationSettings.DefaultMaxKeysPerProvider)
      };
    }

    public static string NormalizeConfiguredApiKey(string? raw)
    {
      var trimmed = raw?.Trim() ?? string.Empty;
      return IsPlaceholderApiKey(trimmed) ? string.Empty : trimmed;
    }

    public static bool IsPlaceholderApiKey(string? value) =>
      string.IsNullOrWhiteSpace(value)
      || string.Equals(value, "dummy_key", StringComparison.OrdinalIgnoreCase)
      || (value.StartsWith("__", StringComparison.Ordinal) && value.EndsWith("__", StringComparison.Ordinal))
      || value.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);

    public static FirebaseOptions BindFirebaseOptions(IConfigurationSection section) => new()
    {
      ApiKey = section["apiKey"],
      AuthDomain = section["authDomain"],
      ProjectId = section["projectId"],
      StorageBucket = section["storageBucket"],
      MessagingSenderId = section["messagingSenderId"],
      AppId = section["appId"],
      MeasurementId = section["measurementId"],
      GoogleClientId = section["googleClientId"],
      WebPushVapidKey = section["webPushVapidKey"],
      AppCheckSiteKey = section["appCheckSiteKey"]
    };

    internal static int ParseInt(string? value, int fallback) =>
      int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    internal static int ParsePositiveInt(string? value, int fallback) =>
      int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : fallback;

    internal static double ParseDouble(string? value, double fallback) =>
      double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    internal static double? ParseNullableDouble(string? value) =>
      double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    internal static bool ParseBool(string? value) =>
      bool.TryParse(value, out var parsed) && parsed;
  }
}
