
namespace MyTransportAppWASM.Core.Auth
{
  public interface IUserSettingsService
  {
    string? SyncError { get; }
    event Action? SyncStatusChanged;
    event Action<UserSettings>? SettingsChanged;
    Task<UserSettings> GetSettingsAsync();
    Task UpdateThemeAsync(string theme);
    Task UpdateLanguageAsync(string language);
    Task UpdateHasSeenWelcomeAsync(bool hasSeen);
    Task UpdateFavoriteRoutesAsync(IReadOnlyList<FavoriteRoute> favoriteRoutes);
    Task UpdateFavoritePlacesAsync(IReadOnlyList<FavoritePlace> favoritePlaces);
    Task UpdateWeatherComfortAsync(WeatherComfortSettings weatherComfort);
    Task UpdateApiKeysAsync(ApiKeyRotationSettings apiKeys);
    Task<bool> HasGuestApiKeysAsync();
    Task<bool> ImportGuestApiKeysAsync();
  }
}
