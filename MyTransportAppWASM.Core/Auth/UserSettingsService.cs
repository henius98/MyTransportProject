using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using System.Text.Json;

namespace MyTransportAppWASM.Core.Auth
{
  public sealed class UserSettingsService : IUserSettingsService, IAsyncDisposable, IDisposable
  {
    private const string ConnectivityModulePath = "./js/browser-connectivity.js";
    private const string CloudReadUnavailableError =
        "Cloud preferences are unavailable. Using settings saved on this device.";
    private const string CloudWriteFailedError =
        "Preferences saved on this device. Cloud sync failed; changes will sync automatically when connected.";

    private sealed record SyncField(
        Func<UserSettings, bool> HasValue,
        Func<UserSettings, UserSettings, UserSettings> ApplyFrom,
        Func<UserSettings, object?> ReadPatchValue);

    private static readonly Dictionary<string, SyncField> SyncFields = new(StringComparer.Ordinal)
    {
      ["theme"] = new(
          s => s.Theme is not null,
          (target, source) => target with { Theme = source.Theme },
          s => s.Theme),
      ["language"] = new(
          s => s.Language is not null,
          (target, source) => target with { Language = source.Language },
          s => s.Language),
      ["hasSeenWelcome"] = new(
          s => s.HasSeenWelcome is not null,
          (target, source) => target with { HasSeenWelcome = source.HasSeenWelcome },
          s => s.HasSeenWelcome),
      ["favoriteRoutes"] = new(
          s => s.FavoriteRoutes is not null,
          (target, source) => target with { FavoriteRoutes = CloneFavoriteRoutes(source.FavoriteRoutes) },
          s => CloneFavoriteRoutes(s.FavoriteRoutes)),
      ["favoritePlaces"] = new(
          s => s.FavoritePlaces is not null,
          (target, source) => target with { FavoritePlaces = CloneFavoritePlaces(source.FavoritePlaces) },
          s => CloneFavoritePlaces(s.FavoritePlaces)),
      ["weatherComfort"] = new(
          s => s.WeatherComfort is not null,
          (target, source) => target with { WeatherComfort = CloneWeatherComfort(source.WeatherComfort) },
          s => CloneWeatherComfort(s.WeatherComfort)),
      ["apiKeys"] = new(
          s => s.ApiKeys is not null,
          (target, source) => target with { ApiKeys = ApiKeyRotationSettings.DeepCopy(source.ApiKeys) },
          s => ApiKeyRotationSettings.DeepCopy(s.ApiKeys))
    };

    private readonly IBrowserStorageService _localStorage;
    private readonly IAuthSessionService _authSession;
    private readonly FirebaseClientService _firebase;
    private readonly JsModuleLoader _connectivityModule;
    private readonly UserSettingsOptions _userSettingsOptions;
    private readonly ILogger<UserSettingsService> _logger;

    private UserSettings? _cachedSettings;
    private string? _cachedUserId;
    private DotNetObjectReference<UserSettingsService>? _onlineDotNetRef;
    private bool _onlineListenerAttached;
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    public string? SyncError { get; private set; }
    public event Action? SyncStatusChanged;
    public event Action<UserSettings>? SettingsChanged;

    public UserSettingsService(
        IBrowserStorageService localStorage,
        IAuthSessionService authSession,
        FirebaseClientService firebase,
        IJSRuntime jsRuntime,
        IOptions<UserSettingsOptions>? userSettingsOptions = null,
        ILogger<UserSettingsService>? logger = null)
    {
      _localStorage = localStorage;
      _authSession = authSession;
      _firebase = firebase;
      _connectivityModule = new JsModuleLoader(jsRuntime, ConnectivityModulePath);
      _userSettingsOptions = userSettingsOptions?.Value ?? UserSettingsOptions.Default;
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
        return CloneSettings(settings);
      }
      finally
      {
        ReleaseLockSafely();
      }
    }

    [JSInvokable]
    public void OnBrowserOnline()
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      _ = RunSerializedBackgroundAsync(SyncPendingChangesCoreAsync);
    }

    private async Task SyncPendingChangesCoreAsync()
    {
      var uid = await GetUserIdAsync();
      if (string.IsNullOrEmpty(uid))
      {
        await DetachOnlineListenerAsync();
        return;
      }

      var pendingFields = await GetPendingFieldsAsync(uid);
      if (pendingFields.Count == 0)
      {
        await DetachOnlineListenerAsync();
        return;
      }

      // Force a fresh cloud read + pending-field merge + flush for the active account.
      _cachedSettings = null;
      _cachedUserId = null;
      var (_, merged) = await LoadCurrentSettingsAsync();
      NotifySettingsChanged(merged);
    }

    private void NotifySettingsChanged(UserSettings settings)
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      SettingsChanged?.Invoke(CloneSettings(settings));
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
        var pendingFields = await GetPendingFieldsAsync(uid);

        try
        {
          var firestoreSettings = await _firebase.GetUserSettingsAsync(uid, TimeSpan.FromSeconds(10));

          if (pendingFields.Count > 0)
          {
            if (await ResolvePendingLocalSettingsAsync(uid, pendingFields) is { } localSettings)
            {
              var merged = firestoreSettings != null
                  ? ApplyPendingFields(firestoreSettings, localSettings, pendingFields)
                  : localSettings;

              await SyncToLocalStorage(uid, merged);
              await TryFlushPendingAsync(uid, merged, pendingFields);
              return merged;
            }

            // Local settings are missing or corrupt; clear orphaned pending markers
            // instead of overwriting cloud preferences with nulls.
            await SavePendingFieldsAsync(uid, []);
          }

          if (firestoreSettings != null)
          {
            await SyncToLocalStorage(uid, firestoreSettings);
            await DetachOnlineListenerAsync();
            if (uid == await GetUserIdAsync()) SetSyncError(null);
            return firestoreSettings;
          }

          await DetachOnlineListenerAsync();
          if (uid == await GetUserIdAsync()) SetSyncError(null);
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException)
        {
          // A failed read must not be treated as a missing document, otherwise stale
          // local settings could overwrite a user's Firestore settings.
          if (_logger.IsEnabled(LogLevel.Debug))
          {
            _logger.LogDebug("Could not load cloud settings; using this device's settings: {Message}", ex.Message);
          }
          if (pendingFields.Count > 0)
          {
            await EnsureOnlineListenerAsync();
          }

          if (string.Equals(uid, await GetUserIdAsync(), StringComparison.Ordinal))
            SetSyncError(CloudReadUnavailableError);
        }
      }
      else
      {
        await DetachOnlineListenerAsync();
      }

      return await GetLocalSettingsAsync(uid);
    }

    private async Task SaveSettingsForUserAsync(string? uid, UserSettings settings, string editedField)
    {
      HashSet<string>? pendingFields = null;

      if (!string.IsNullOrEmpty(uid))
      {
        pendingFields = await GetPendingFieldsAsync(uid);
        pendingFields.Remove(editedField);
        if (await ResolvePendingLocalSettingsAsync(uid, pendingFields) is { } localSettings)
        {
          settings = ApplyPendingFields(settings, localSettings, pendingFields);
        }
      }

      await SyncToLocalStorage(uid, settings);

      if (!string.IsNullOrEmpty(uid))
      {
        pendingFields!.Add(editedField);
        await SavePendingFieldsAsync(uid, pendingFields);
        await TryFlushPendingAsync(uid, settings, pendingFields);
      }

      if (uid == await GetUserIdAsync())
      {
        _cachedSettings = settings;
        _cachedUserId = uid;
        NotifySettingsChanged(settings);
      }
    }

    private async Task TryFlushPendingAsync(string uid, UserSettings settings, HashSet<string> pendingFields)
    {
      if (pendingFields.Count == 0) return;

      try
      {
        if (!string.Equals(uid, await GetUserIdAsync(), StringComparison.Ordinal)) return;

        var patch = BuildPatch(settings, pendingFields);
        await _firebase.SetUserSettingsAsync(uid, patch, TimeSpan.FromSeconds(10));
        await SavePendingFieldsAsync(uid, []);
        await DetachOnlineListenerAsync();
        if (uid == await GetUserIdAsync()) SetSyncError(null);
      }
      catch (Exception ex) when (ex is JSException or OperationCanceledException)
      {
        _logger.LogWarning("Settings were saved on this device but not synced: {Message}", ex.Message);
        if (uid == await GetUserIdAsync())
        {
          await EnsureOnlineListenerAsync();
          SetSyncError(CloudWriteFailedError);
        }
      }
    }

    public async Task UpdateThemeAsync(string theme)
    {
      await UpdateSettingsAsync(settings => settings with { Theme = theme }, "theme");
    }

    public async Task UpdateLanguageAsync(string language)
    {
      await UpdateSettingsAsync(settings => settings with { Language = language }, "language");
    }

    public async Task UpdateHasSeenWelcomeAsync(bool hasSeen)
    {
      await UpdateSettingsAsync(settings => settings with { HasSeenWelcome = hasSeen }, "hasSeenWelcome");
    }

    public async Task UpdateFavoriteRoutesAsync(IReadOnlyList<FavoriteRoute> favoriteRoutes)
    {
      ArgumentNullException.ThrowIfNull(favoriteRoutes);
      var normalized = NormalizeFavoriteRoutes(favoriteRoutes);
      await UpdateSettingsAsync(
          settings => settings with { FavoriteRoutes = normalized },
          "favoriteRoutes");
    }

    public async Task UpdateFavoritePlacesAsync(IReadOnlyList<FavoritePlace> favoritePlaces)
    {
      ArgumentNullException.ThrowIfNull(favoritePlaces);
      var normalized = FavoritePlaceHelper.NormalizeList(favoritePlaces, _userSettingsOptions.MaxFavoritePlaces);
      await UpdateSettingsAsync(
          settings => settings with { FavoritePlaces = normalized },
          "favoritePlaces");
    }

    public async Task UpdateWeatherComfortAsync(WeatherComfortSettings weatherComfort)
    {
      ArgumentNullException.ThrowIfNull(weatherComfort);
      var normalized = WeatherComfortSettings.Normalize(weatherComfort);
      await UpdateSettingsAsync(
          settings => settings with { WeatherComfort = normalized },
          "weatherComfort");
    }

    public async Task UpdateApiKeysAsync(ApiKeyRotationSettings apiKeys)
    {
      ArgumentNullException.ThrowIfNull(apiKeys);
      var normalized = ApiKeyRotationSettings.Normalize(apiKeys, _userSettingsOptions.MaxApiKeysPerProvider);
      await UpdateSettingsAsync(
          settings => settings with { ApiKeys = normalized },
          "apiKeys");
    }

    public async Task<bool> HasGuestApiKeysAsync()
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      var uid = await GetUserIdAsync();
      if (string.IsNullOrEmpty(uid)) return false;

      var guestSettings = await TryReadStoredLocalSettingsAsync(null);
      if (guestSettings?.ApiKeys is null) return false;

      var normalized = ApiKeyRotationSettings.Normalize(guestSettings.ApiKeys, _userSettingsOptions.MaxApiKeysPerProvider);
      return normalized.HasAnyEntries();
    }

    public async Task<bool> ImportGuestApiKeysAsync()
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      var requestedUid = await GetUserIdAsync();
      if (string.IsNullOrEmpty(requestedUid)) return false;

      await _settingsLock.WaitAsync(_disposeCts.Token);
      try
      {
        var (uid, settings) = await LoadCurrentSettingsAsync();
        if (string.IsNullOrEmpty(uid) || uid != requestedUid) return false;

        var guestSettings = await TryReadStoredLocalSettingsAsync(null);
        if (guestSettings?.ApiKeys is null) return false;

        var limit = _userSettingsOptions.MaxApiKeysPerProvider;
        var normalizedGuest = ApiKeyRotationSettings.Normalize(guestSettings.ApiKeys, limit);
        if (!normalizedGuest.HasAnyEntries()) return false;

        var merged = MergeApiKeys(settings.ApiKeys, normalizedGuest, limit);
        await SaveSettingsForUserAsync(uid, settings with { ApiKeys = merged }, "apiKeys");

        // Clear guest API keys on this device after successful import.
        await SyncToLocalStorage(null, guestSettings with { ApiKeys = null });
        return true;
      }
      finally
      {
        ReleaseLockSafely();
      }
    }

    private static ApiKeyRotationSettings MergeApiKeys(
        ApiKeyRotationSettings? target,
        ApiKeyRotationSettings source,
        int maxKeysPerProvider)
    {
      var merged = ApiKeyRotationSettings.Normalize(target, maxKeysPerProvider);
      foreach (var provider in new[]
               {
                 ApiKeyProvider.GoogleMaps,
                 ApiKeyProvider.OpenWeatherMap,
                 ApiKeyProvider.MetMalaysia,
                 ApiKeyProvider.SingaporeNea
               })
      {
        var sourceProvider = source.GetProvider(provider);
        if (sourceProvider?.Entries is not { Count: > 0 }) continue;

        var targetProvider = merged.GetProvider(provider);
        var combined = targetProvider?.Entries is { Count: > 0 }
          ? targetProvider.Entries.Select(e => e with { }).ToList()
          : new List<UserApiKeyEntry>();
        var existingKeys = new HashSet<string>(combined.Select(e => e.Key), StringComparer.Ordinal);
        var existingIds = new HashSet<string>(combined.Select(e => e.Id), StringComparer.Ordinal);

        foreach (var entry in sourceProvider.Entries)
        {
          if (combined.Count >= maxKeysPerProvider) break;
          if (!existingKeys.Add(entry.Key)) continue;

          var id = entry.Id;
          if (string.IsNullOrEmpty(id) || !existingIds.Add(id))
          {
            id = UserApiKeyEntry.CreateUniqueId(existingIds);
          }

          combined.Add(entry with { Id = id });
        }

        var activeId = targetProvider?.ActiveKeyId;
        if (string.IsNullOrEmpty(activeId) || string.Equals(activeId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal))
        {
          activeId = sourceProvider.ActiveKeyId;
        }

        merged = merged.WithProvider(
          provider,
          ApiKeyRotationSettings.NormalizeProvider(
            new ApiKeyProviderSettings { ActiveKeyId = activeId, Entries = combined },
            maxKeysPerProvider));
      }

      return merged;
    }

    private List<FavoriteRoute> NormalizeFavoriteRoutes(IReadOnlyList<FavoriteRoute> favoriteRoutes)
    {
      var limit = _userSettingsOptions.MaxFavoriteRoutes;
      var result = new List<FavoriteRoute>(Math.Min(favoriteRoutes.Count, limit));
      var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      foreach (var route in favoriteRoutes)
      {
        if (result.Count >= limit) break;
        if (route is null) continue;

        var id = UserSettings.NormalizeText(route.Id, FavoriteRoute.MaxIdLength);
        var origin = UserSettings.NormalizeText(route.Origin, FavoriteRoute.MaxPlaceLength);
        var destination = UserSettings.NormalizeText(route.Destination, FavoriteRoute.MaxPlaceLength);
        if (id is null || origin is null || destination is null || !seenIds.Add(id)) continue;

        result.Add(new FavoriteRoute
        {
          Id = id,
          Origin = origin,
          Destination = destination,
          TravelMode = NormalizeTravelMode(route.TravelMode),
          LineSummary = UserSettings.NormalizeText(route.LineSummary, FavoriteRoute.MaxDetailLength),
          BoardingStop = UserSettings.NormalizeText(route.BoardingStop, FavoriteRoute.MaxDetailLength)
        });
      }

      return result;
    }

    private static string NormalizeTravelMode(string? travelMode) =>
        travelMode?.Trim().ToUpperInvariant() switch
        {
          "DRIVING" => "DRIVING",
          "WALKING" => "WALKING",
          "BICYCLING" => "BICYCLING",
          _ => "TRANSIT"
        };

    private static List<FavoriteRoute>? CloneFavoriteRoutes(List<FavoriteRoute>? routes) =>
        routes?.Select(route => route with { }).ToList();

    private static List<FavoritePlace>? CloneFavoritePlaces(List<FavoritePlace>? places) =>
        places?.Select(place => place with { }).ToList();

    private static WeatherComfortSettings? CloneWeatherComfort(WeatherComfortSettings? comfort) =>
        comfort is null ? null : WeatherComfortSettings.Normalize(comfort);

    private static UserSettings CloneSettings(UserSettings settings) =>
        settings with
        {
          DefaultLocation = settings.DefaultLocation is { } location ? location with { } : null,
          FavoriteRoutes = CloneFavoriteRoutes(settings.FavoriteRoutes),
          FavoritePlaces = CloneFavoritePlaces(settings.FavoritePlaces),
          WeatherComfort = CloneWeatherComfort(settings.WeatherComfort),
          ApiKeys = ApiKeyRotationSettings.DeepCopy(settings.ApiKeys)
        };

    private async Task<UserSettings?> ResolvePendingLocalSettingsAsync(string uid, HashSet<string> pendingFields)
    {
      if (pendingFields.Count == 0) return null;

      var localSettings = await TryReadStoredLocalSettingsAsync(uid);
      if (localSettings is null)
      {
        pendingFields.Clear();
        return null;
      }

      pendingFields.RemoveWhere(field =>
          !SyncFields.TryGetValue(field, out var descriptor) || !descriptor.HasValue(localSettings));
      return pendingFields.Count > 0 ? localSettings : null;
    }

    private static UserSettings ApplyPendingFields(
        UserSettings target,
        UserSettings source,
        IEnumerable<string> pendingFields)
    {
      var merged = CloneSettings(target);
      foreach (var field in pendingFields)
      {
        if (SyncFields.TryGetValue(field, out var descriptor))
        {
          merged = descriptor.ApplyFrom(merged, source);
        }
      }

      return merged;
    }

    private static Dictionary<string, object?> BuildPatch(UserSettings settings, IEnumerable<string> fields)
    {
      var patch = new Dictionary<string, object?>(StringComparer.Ordinal);
      foreach (var field in fields)
      {
        if (SyncFields.TryGetValue(field, out var descriptor))
        {
          patch[field] = descriptor.ReadPatchValue(settings);
        }
      }

      return patch;
    }

    private async Task UpdateSettingsAsync(Func<UserSettings, UserSettings> update, string field)
    {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      var requestedUid = await GetUserIdAsync();
      await _settingsLock.WaitAsync(_disposeCts.Token);
      try
      {
        var (uid, settings) = await LoadCurrentSettingsAsync();
        if (uid != requestedUid) return;
        // Only merge edited/pending fields, so a failed read or another device's changes
        // cannot cause unrelated cloud preferences to be overwritten.
        await SaveSettingsForUserAsync(uid, update(settings), field);
      }
      finally
      {
        ReleaseLockSafely();
      }
    }

    private static string StorageKey(string? uid) =>
        uid is null ? "preferences:guest" : $"preferences:user:{uid}";

    private static string PendingStorageKey(string uid) =>
        $"preferences:pending:user:{uid}";

    private async Task<HashSet<string>> GetPendingFieldsAsync(string uid)
    {
      var json = await _localStorage.GetStringAsync(PendingStorageKey(uid));
      var pending = new HashSet<string>(StringComparer.Ordinal);
      if (string.IsNullOrEmpty(json)) return pending;

      try
      {
        var parsed = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListString);
        if (parsed is not null)
        {
          foreach (var field in parsed)
          {
            if (SyncFields.ContainsKey(field))
            {
              pending.Add(field);
            }
          }
        }
      }
      catch (JsonException)
      {
        // Ignore a corrupt pending list; future writes will re-establish pending state.
      }

      return pending;
    }

    private async Task SavePendingFieldsAsync(string uid, HashSet<string> pendingFields)
    {
      if (pendingFields.Count == 0)
      {
        await _localStorage.RemoveAsync(PendingStorageKey(uid));
        return;
      }

      await _localStorage.SetStringAsync(
          PendingStorageKey(uid),
          JsonSerializer.Serialize(pendingFields.ToList(), AppJsonSerializerContext.Default.ListString));
    }

    private async Task<UserSettings?> TryReadStoredLocalSettingsAsync(string? uid)
    {
      var json = await _localStorage.GetStringAsync(StorageKey(uid));
      if (string.IsNullOrEmpty(json)) return null;

      try
      {
        return JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.UserSettings);
      }
      catch (JsonException)
      {
        // Ignore a corrupt local cache; cloud settings remain the source of truth.
        return null;
      }
    }

    private async Task<UserSettings> GetLocalSettingsAsync(string? uid)
    {
      if (await TryReadStoredLocalSettingsAsync(uid) is { } stored)
        return stored;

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

    private async Task EnsureOnlineListenerAsync()
    {
      if (_onlineListenerAttached || Volatile.Read(ref _disposed) != 0) return;
      try
      {
        _onlineDotNetRef ??= DotNetObjectReference.Create(this);
        var module = await _connectivityModule.GetAsync();
        await module.InvokeVoidAsync("onOnline", _onlineDotNetRef);
        _onlineListenerAttached = true;
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
      {
      }
    }

    private async Task DetachOnlineListenerAsync()
    {
      if (!_onlineListenerAttached) return;
      _onlineListenerAttached = false;
      try
      {
        if (_connectivityModule.LoadedModule is not { } module) return;
        await module.InvokeVoidAsync("disposeOnlineListener");
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
      {
      }
    }

    private void HandleAuthStateChanged(AuthSessionState state)
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      _ = RunSerializedBackgroundAsync(InvalidateCacheCoreAsync);
    }

    private async Task InvalidateCacheCoreAsync()
    {
      _cachedSettings = null;
      _cachedUserId = null;
      await DetachOnlineListenerAsync();
      SetSyncError(null);
    }

    private async Task RunSerializedBackgroundAsync(Func<Task> action)
    {
      if (Volatile.Read(ref _disposed) != 0) return;
      var lockAcquired = false;
      try
      {
        await _settingsLock.WaitAsync(_disposeCts.Token);
        lockAcquired = true;
        if (Volatile.Read(ref _disposed) != 0) return;
        await action();
      }
      catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
      {
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Background user settings sync failed.");
      }
      finally
      {
        if (lockAcquired)
        {
          ReleaseLockSafely();
        }
      }
    }

    private async Task DisposeConnectivityAsync(bool detachListener)
    {
      try
      {
        if (detachListener && _connectivityModule.LoadedModule is { } module)
        {
          await module.InvokeVoidAsync("disposeOnlineListener");
        }
      }
      catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
      {
      }
      finally
      {
        await _connectivityModule.DisposeAsync();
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

    public async ValueTask DisposeAsync()
    {
      if (!BeginDispose(out var detachListener)) return;
      if (detachListener || _connectivityModule.LoadedModule is not null)
      {
        await DisposeConnectivityAsync(detachListener);
      }

      ReleaseManagedResources();
    }

    public void Dispose()
    {
      if (!BeginDispose(out var detachListener)) return;
      if (detachListener || _connectivityModule.LoadedModule is not null)
      {
        _ = DisposeConnectivityAsync(detachListener);
      }

      ReleaseManagedResources();
    }

    private bool BeginDispose(out bool detachListener)
    {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
        detachListener = false;
        return false;
      }

      _authSession.StateChanged -= HandleAuthStateChanged;
      detachListener = _onlineListenerAttached;
      _onlineListenerAttached = false;
      return true;
    }

    private void ReleaseManagedResources()
    {
      _onlineDotNetRef?.Dispose();
      _onlineDotNetRef = null;
      _disposeCts.Cancel();
      _disposeCts.Dispose();
      _settingsLock.Dispose();
    }
  }
}
