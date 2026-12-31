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

  public record UserApiKeyEntry
  {
    public const int MaxIdLength = 64;
    public const int MaxLabelLength = 60;
    public const int MaxKeyLength = 256;

    public string Id { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string Key { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool AuthFailed { get; set; }
    public long? CooldownUntil { get; set; }

    public static string? NormalizeKey(string? raw)
    {
      var normalized = AppOptionsBinder.NormalizeConfiguredApiKey(raw);
      if (string.IsNullOrEmpty(normalized) || normalized.Length > MaxKeyLength)
      {
        return null;
      }

      foreach (var ch in normalized)
      {
        if (ch is '\r' or '\n' || char.IsControl(ch))
        {
          return null;
        }
      }

      return normalized;
    }

    public static string MaskKey(string? key)
    {
      if (string.IsNullOrEmpty(key)) return string.Empty;
      if (key.Length <= 8) return new string('•', key.Length);
      return $"{key[..4]}••••{key[^4..]}";
    }

    public static string CreateUniqueId(ISet<string> existingIds)
    {
      string id;
      do
      {
        id = Guid.NewGuid().ToString("N")[..12];
      } while (!existingIds.Add(id));
      return id;
    }
  }

  public record ApiKeyProviderSettings
  {
    public const string DefaultFallbackId = "default";

    public string? ActiveKeyId { get; set; }
    public List<UserApiKeyEntry>? Entries { get; set; }
  }

  public record ApiKeyRotationSettings
  {
    public const int DefaultMaxKeysPerProvider = 5;

    public ApiKeyProviderSettings? GoogleMaps { get; set; }
    public ApiKeyProviderSettings? OpenWeatherMap { get; set; }
    public ApiKeyProviderSettings? MetMalaysia { get; set; }
    public ApiKeyProviderSettings? SingaporeNea { get; set; }

    public ApiKeyProviderSettings? GetProvider(ApiKeyProvider provider) => provider switch
    {
      ApiKeyProvider.GoogleMaps => GoogleMaps,
      ApiKeyProvider.OpenWeatherMap => OpenWeatherMap,
      ApiKeyProvider.MetMalaysia => MetMalaysia,
      ApiKeyProvider.SingaporeNea => SingaporeNea,
      _ => null
    };

    public ApiKeyRotationSettings WithProvider(ApiKeyProvider provider, ApiKeyProviderSettings? settings) => provider switch
    {
      ApiKeyProvider.GoogleMaps => this with { GoogleMaps = settings },
      ApiKeyProvider.OpenWeatherMap => this with { OpenWeatherMap = settings },
      ApiKeyProvider.MetMalaysia => this with { MetMalaysia = settings },
      ApiKeyProvider.SingaporeNea => this with { SingaporeNea = settings },
      _ => this
    };

    public bool HasAnyEntries() =>
      (GoogleMaps?.Entries?.Count ?? 0) > 0
      || (OpenWeatherMap?.Entries?.Count ?? 0) > 0
      || (MetMalaysia?.Entries?.Count ?? 0) > 0
      || (SingaporeNea?.Entries?.Count ?? 0) > 0;

    public static ApiKeyRotationSettings Normalize(ApiKeyRotationSettings? value, int maxKeysPerProvider = DefaultMaxKeysPerProvider)
    {
      var limit = Math.Clamp(maxKeysPerProvider, 1, DefaultMaxKeysPerProvider);
      if (value is null) return new ApiKeyRotationSettings();

      return new ApiKeyRotationSettings
      {
        GoogleMaps = NormalizeProvider(value.GoogleMaps, limit),
        OpenWeatherMap = NormalizeProvider(value.OpenWeatherMap, limit),
        MetMalaysia = NormalizeProvider(value.MetMalaysia, limit),
        SingaporeNea = NormalizeProvider(value.SingaporeNea, limit)
      };
    }

    public static ApiKeyProviderSettings? NormalizeProvider(ApiKeyProviderSettings? provider, int maxKeysPerProvider)
    {
      if (provider is null) return null;

      var normalizedEntries = new List<UserApiKeyEntry>();
      var seenIds = new HashSet<string>(StringComparer.Ordinal);
      var seenKeys = new HashSet<string>(StringComparer.Ordinal);

      if (provider.Entries is not null)
      {
        foreach (var entry in provider.Entries)
        {
          if (normalizedEntries.Count >= maxKeysPerProvider) break;
          if (entry is null) continue;

          var key = UserApiKeyEntry.NormalizeKey(entry.Key);
          if (key is null || !seenKeys.Add(key)) continue;

          var id = UserSettings.NormalizeText(entry.Id, UserApiKeyEntry.MaxIdLength);
          if (id is null || string.Equals(id, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.OrdinalIgnoreCase) || !seenIds.Add(id))
          {
            id = UserApiKeyEntry.CreateUniqueId(seenIds);
          }

          normalizedEntries.Add(new UserApiKeyEntry
          {
            Id = id,
            Label = UserSettings.NormalizeText(entry.Label, UserApiKeyEntry.MaxLabelLength),
            Key = key,
            Enabled = entry.Enabled,
            AuthFailed = entry.AuthFailed,
            CooldownUntil = entry.CooldownUntil is > 0 ? entry.CooldownUntil : null
          });
        }
      }

      var activeKeyId = UserSettings.NormalizeText(provider.ActiveKeyId, UserApiKeyEntry.MaxIdLength);
      if (activeKeyId is not null
          && !string.Equals(activeKeyId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal)
          && !seenIds.Contains(activeKeyId))
      {
        activeKeyId = null;
      }

      if (normalizedEntries.Count == 0 && activeKeyId is null)
      {
        return null;
      }

      return new ApiKeyProviderSettings
      {
        ActiveKeyId = activeKeyId,
        Entries = normalizedEntries
      };
    }

    public static ApiKeyRotationSettings? DeepCopy(ApiKeyRotationSettings? value)
    {
      if (value is null) return null;

      return new ApiKeyRotationSettings
      {
        GoogleMaps = CloneProvider(value.GoogleMaps),
        OpenWeatherMap = CloneProvider(value.OpenWeatherMap),
        MetMalaysia = CloneProvider(value.MetMalaysia),
        SingaporeNea = CloneProvider(value.SingaporeNea)
      };
    }

    private static ApiKeyProviderSettings? CloneProvider(ApiKeyProviderSettings? provider) =>
      provider is null
        ? null
        : new ApiKeyProviderSettings
        {
          ActiveKeyId = provider.ActiveKeyId,
          Entries = provider.Entries?.Select(e => e with { }).ToList()
        };
  }

  public record UserSettings
  {
    public string? Theme { get; set; }
    public string? Language { get; set; }
    public bool? HasSeenWelcome { get; set; }
    public UserLocation? DefaultLocation { get; set; }
    public List<FavoriteRoute>? FavoriteRoutes { get; set; }
    public List<FavoritePlace>? FavoritePlaces { get; set; }
    public WeatherComfortSettings? WeatherComfort { get; set; }
    public ApiKeyRotationSettings? ApiKeys { get; set; }

    internal static string? NormalizeText(string? value, int maxLength)
    {
      if (string.IsNullOrWhiteSpace(value)) return null;
      var trimmed = value.Trim();
      return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
  }
}
