using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using System.Text.Json;

namespace MyTransportAppWASM.Core.Auth
{
  public sealed class UserSettingsService : IUserSettingsService, IDisposable
  {
    private readonly IBrowserStorageService _localStorage;
    private readonly IAuthSessionService _authSession;
    private readonly FirebaseClientService _firebase;
    private readonly ILogger<UserSettingsService> _logger;

    private UserSettings? _cachedSettings;
    private string? _cachedUserId;
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    public string? SyncError { get; private set; }
    public event Action? SyncStatusChanged;

    public UserSettingsService(
        IBrowserStorageService localStorage,
        IAuthSessionService authSession,
        FirebaseClientService firebase,
        ILogger<UserSettingsService>? logger = null)
    {
      _localStorage = localStorage;
      _authSession = authSession;
      _firebase = firebase;
      _logger = logger ?? NullLogger<UserSettingsService>.Instance;
      _authSession.StateChanged += HandleAuthStateChanged;
    }

    public async Task<UserSettings> GetSettingsAsync()
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      await _settingsLock.WaitAsync(_disposeCts.Token);
      try
      {
        var (_, settings) = await LoadCurrentSettingsAsync();
        return settings with
        {
          DefaultLocation = settings.DefaultLocation is { } location ? location with { } : null,
          FavoriteRoutes = settings.FavoriteRoutes?.Select(route => route with { }).ToList()
        };
      }
      finally
      {
        ReleaseLockSafely();
      }
    }

    private async Task<string?> GetUserIdAsync()
    {
      return (await _authSession.GetStateAsync()).UserId;
    }

    private async Task<(string? Uid, UserSettings Settings)> LoadCurrentSettingsAsync()
    {
      while (true)
      {
        var uid = await GetUserIdAsync();
        var settings = await LoadSettingsAsync(uid);
        if (!string.Equals(uid, await GetUserIdAsync(), StringComparison.Ordinal))
          continue;

        _cachedSettings = settings;
        _cachedUserId = uid;
        return (uid, settings);
      }
    }

    private async Task<UserSettings> LoadSettingsAsync(string? uid)
    {
      if (_cachedSettings != null && string.Equals(_cachedUserId, uid, StringComparison.Ordinal))
        return _cachedSettings;

      if (!string.IsNullOrEmpty(uid))
      {
        try
        {
          var firestoreSettings = await _firebase.GetUserSettingsAsync(uid, TimeSpan.FromSeconds(10));

          if (firestoreSettings != null)
          {
            await SyncToLocalStorage(uid, firestoreSettings);
            SetSyncError(null);
            return firestoreSettings;
          }

          SetSyncError(null);
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException)
        {
          // A failed read must not be treated as a missing document, otherwise stale
          // local settings could overwrite a user's Firestore settings.
          _logger.LogDebug("Could not load cloud settings; using this device's settings: {Message}", ex.Message);
          SetSyncError("Cloud preferences are unavailable. Using settings saved on this device.");
        }
      }

      return await GetLocalSettingsAsync(uid);
    }

    private async Task SaveSettingsForUserAsync(string? uid, UserSettings settings, object? changes = null)
    {
      await SyncToLocalStorage(uid, settings);

      if (!string.IsNullOrEmpty(uid))
      {
        try
        {
          await _firebase.SetUserSettingsAsync(uid, changes ?? settings, TimeSpan.FromSeconds(10));
          if (uid == await GetUserIdAsync()) SetSyncError(null);
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException)
        {
          _logger.LogWarning("Settings were saved on this device but not synced: {Message}", ex.Message);
          if (uid == await GetUserIdAsync())
            SetSyncError("Preferences saved on this device. Cloud sync failed; try changing the preference again when connected.");
        }
      }

      if (uid == await GetUserIdAsync())
      {
        _cachedSettings = settings;
        _cachedUserId = uid;
      }
    }

    public async Task UpdateThemeAsync(string theme)
    {
      await UpdateSettingsAsync(settings => settings with { Theme = theme }, "theme", theme);
    }

    public async Task UpdateLanguageAsync(string language)
    {
      await UpdateSettingsAsync(settings => settings with { Language = language }, "language", language);
    }

    public async Task UpdateHasSeenWelcomeAsync(bool hasSeen)
    {
      await UpdateSettingsAsync(settings => settings with { HasSeenWelcome = hasSeen }, "hasSeenWelcome", hasSeen);
    }

    public async Task UpdateFavoriteRoutesAsync(IReadOnlyList<FavoriteRoute> favoriteRoutes)
    {
      ArgumentNullException.ThrowIfNull(favoriteRoutes);
      var normalized = NormalizeFavoriteRoutes(favoriteRoutes);
      await UpdateSettingsAsync(
          settings => settings with { FavoriteRoutes = normalized },
          "favoriteRoutes",
          normalized);
    }

    private static List<FavoriteRoute> NormalizeFavoriteRoutes(IReadOnlyList<FavoriteRoute> favoriteRoutes)
    {
      var result = new List<FavoriteRoute>(Math.Min(favoriteRoutes.Count, UserSettings.MaxFavoriteRoutes));
      var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      foreach (var route in favoriteRoutes)
      {
        if (result.Count >= UserSettings.MaxFavoriteRoutes) break;
        if (route is null) continue;

        var id = NormalizeRequiredText(route.Id, FavoriteRoute.MaxIdLength);
        var origin = NormalizeRequiredText(route.Origin, FavoriteRoute.MaxPlaceLength);
        var destination = NormalizeRequiredText(route.Destination, FavoriteRoute.MaxPlaceLength);
        if (id is null || origin is null || destination is null || !seenIds.Add(id)) continue;

        result.Add(new FavoriteRoute
        {
          Id = id,
          Origin = origin,
          Destination = destination,
          TravelMode = NormalizeTravelMode(route.TravelMode),
          LineSummary = NormalizeOptionalText(route.LineSummary, FavoriteRoute.MaxDetailLength),
          BoardingStop = NormalizeOptionalText(route.BoardingStop, FavoriteRoute.MaxDetailLength)
        });
      }

      return result;
    }

    private static string? NormalizeRequiredText(string? value, int maxLength)
    {
      if (string.IsNullOrWhiteSpace(value)) return null;
      var trimmed = value.Trim();
      return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? NormalizeOptionalText(string? value, int maxLength)
    {
      if (string.IsNullOrWhiteSpace(value)) return null;
      var trimmed = value.Trim();
      return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string NormalizeTravelMode(string? travelMode) =>
        travelMode?.Trim().ToUpperInvariant() switch
        {
          "DRIVING" => "DRIVING",
          "WALKING" => "WALKING",
          "BICYCLING" => "BICYCLING",
          _ => "TRANSIT"
        };

    private async Task UpdateSettingsAsync(Func<UserSettings, UserSettings> update, string field, object value)
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      var requestedUid = await GetUserIdAsync();
      await _settingsLock.WaitAsync(_disposeCts.Token);
      try
      {
        var (uid, settings) = await LoadCurrentSettingsAsync();
        if (uid != requestedUid) return;
        // Only merge the edited field, so a failed read or another device's changes
        // cannot cause unrelated cloud preferences to be overwritten.
        await SaveSettingsForUserAsync(uid, update(settings), new Dictionary<string, object> { [field] = value });
      }
      finally
      {
        ReleaseLockSafely();
      }
    }

    private static string StorageKey(string? uid) =>
        uid is null ? "preferences:guest" : $"preferences:user:{uid}";

    private async Task<UserSettings> GetLocalSettingsAsync(string? uid)
    {
      var json = await _localStorage.GetStringAsync(StorageKey(uid));
      if (!string.IsNullOrEmpty(json))
      {
        try
        {
          return JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.UserSettings) ?? new UserSettings();
        }
        catch (JsonException)
        {
          // Ignore a corrupt local cache; cloud settings remain the source of truth.
        }
      }

      if (uid is not null) return new UserSettings();

      var settings = new UserSettings();

      // Seed guest preferences from the pre-Blazor theme key once.
      var theme = await _localStorage.GetStringAsync("theme-mode-global");
      if (!string.IsNullOrEmpty(theme)) settings.Theme = theme;

      await SyncToLocalStorage(uid, settings);
      return settings;
    }

    private async Task SyncToLocalStorage(string? uid, UserSettings settings)
    {
      await _localStorage.SetStringAsync(StorageKey(uid),
          JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.UserSettings));
    }

    private void HandleAuthStateChanged(AuthSessionState state)
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      _ = InvalidateCacheAsync();
    }

    private async Task InvalidateCacheAsync()
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      var lockAcquired = false;
      try
      {
        await _settingsLock.WaitAsync(_disposeCts.Token);
        lockAcquired = true;
        if (Volatile.Read(ref _disposed) != 0) return;
        _cachedSettings = null;
        _cachedUserId = null;
        SetSyncError(null);
      }
      catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
      {
      }
      finally
      {
        if (lockAcquired)
        {
          ReleaseLockSafely();
        }
      }
    }

    private void ReleaseLockSafely()
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      try
      {
        _settingsLock.Release();
      }
      catch (ObjectDisposedException)
      {
      }
    }

    private void SetSyncError(string? message)
    {
      if (SyncError == message) return;
      SyncError = message;
      SyncStatusChanged?.Invoke();
    }

    public void Dispose()
    {
      if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
      _authSession.StateChanged -= HandleAuthStateChanged;
      _disposeCts.Cancel();
      _disposeCts.Dispose();
      _settingsLock.Dispose();
    }
  }
}
